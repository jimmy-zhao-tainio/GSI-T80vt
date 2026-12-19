using System.Numerics;
using System.Runtime.InteropServices;
using Silk.NET.OpenGL;
using T80.Stl;

namespace T80.Correlation;

// Only the two sampled axes cross the driver boundary. The matrix itself is
// computed at the requested display resolution, even for very large sources.
internal sealed class CorrelationRenderer : IDisposable
{
    // Three RGBA32UI texels: four 64-bit masks, then four population counts.
    // The sentinel must remain distinct from an in-bounds empty line.
    [StructLayout(LayoutKind.Sequential)]
    internal readonly record struct Sample(Fingerprint Bits, int Tokens, int Shape, int Context, int Names)
    {
        internal Sample(Fingerprint b) : this(b, BitOperations.PopCount(b.Tokens), BitOperations.PopCount(b.Shape),
            BitOperations.PopCount(b.Context), BitOperations.PopCount(b.Names)) { }
        internal static readonly Sample Outside = new(default, -1, 0, 0, 0);
    }

    private Sample[] axes = [];
    private Device? gpu;
    private bool disposed;
    internal bool Accelerated => gpu != null;
    internal string? FallbackReason { get; private set; }

    internal CorrelationRenderer(bool software = false)
    {
        if (software) FallbackReason = "Software requested";
    }

    internal static float Score(Fingerprint a, Fingerprint b, Weights weights) =>
        Compare(new Sample(a), new Sample(b), weights);

    // D = 2 * intersection / (count A + count B). A pair of absent
    // features contributes no evidence to the weighted mean.
    internal static float Compare(in Sample a, in Sample b, in Weights w)
    {
        int t = BitOperations.PopCount(a.Bits.Tokens & b.Bits.Tokens), dt = a.Tokens + b.Tokens;
        int s = BitOperations.PopCount(a.Bits.Shape & b.Bits.Shape), ds = a.Shape + b.Shape;
        int c = BitOperations.PopCount(a.Bits.Context & b.Bits.Context), dc = a.Context + b.Context;
        int n = BitOperations.PopCount(a.Bits.Names & b.Bits.Names), dn = a.Names + b.Names;
        if (w.Table is { } table)
        {
            // Round Dice * 8 to nearest, ties up, without a floating-point boundary.
            static int Bin(int matched, int count) => count == 0 ? 8 : (16 * matched + count / 2) / count;
            int index = ((Bin(t, dt) * 9 + Bin(s, ds)) * 9 + Bin(c, dc)) * 9 + Bin(n, dn);
            return table[index] / 255f;
        }
        float weight = 0, sum = 0;
        void Add(int matched, int count, int channel)
        {
            if (count == 0 || channel == 0) return;
            weight += channel;
            sum += channel * (2f * matched / count);
        }
        Add(t, dt, w.Tokens);
        Add(s, ds, w.Shape);
        Add(c, dc, w.Context);
        Add(n, dn, w.Names);
        return weight == 0 ? 1f : sum / weight;
    }

    internal void Render(int[] pixels, Size size, Fingerprint[] x, Fingerprint[] y, Weights weights,
        double left, double top, double stepX, double stepY, double gainDb = 0)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        int width = size.Width, height = size.Height;
        if (width <= 0 || height <= 0) return;
        int count = checked(width * height);
        float gain = (float)Math.Pow(10, gainDb / 20);
        if (pixels.Length < count) throw new ArgumentException("Insufficient surface area.", nameof(pixels));
        if (weights.Table is { Length: not 6561 }) throw new ArgumentException("Invalid comparison table.", nameof(weights));
        int length = checked(width + height);
        if (axes.Length < length) axes = new Sample[length];
        // Use the same double-precision pixel centres on both paths. At deep
        // zoom a float coordinate can drift across a source-line boundary.
        SampleAxis(axes.AsSpan(0, width), x, left, stepX);
        SampleAxis(axes.AsSpan(width, height), y, top, stepY);

        if (FallbackReason == null)
        {
            try
            {
                gpu ??= new Device();
                gpu.Render(pixels, size, axes.AsSpan(0, length), weights, gain);
                return;
            }
            catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException
                or System.ComponentModel.Win32Exception or EntryPointNotFoundException or DllNotFoundException)
            {
                FallbackReason = ex.Message;
                System.Diagnostics.Trace.WriteLine("Correlation software fallback: " + ex.Message);
                gpu?.Dispose();
                gpu = null;
            }
        }

        void Row(int row)
        {
            const int black = unchecked((int)0xff000000);
            int start = row * width;
            ref readonly Sample b = ref axes[width + row];
            if (b.Tokens < 0) { Array.Fill(pixels, black, start, width); return; }
            for (int col = 0; col < width; col++)
            {
                ref readonly Sample a = ref axes[col];
                // Gain precedes quantization. Saturation is intentional.
                float v = a.Tokens < 0 ? 0 : MathF.Pow(Compare(a, b, weights), 1.7f);
                int ink = (int)(255 * Math.Min(1, gain * v) + .5f);
                pixels[start + col] = black | ink * 0x010101;
            }
        }
        if (count >= 65536) Parallel.For(0, height, Row);
        else for (int r = 0; r < height; r++) Row(r);
    }

    private static void SampleAxis(Span<Sample> samples, Fingerprint[] source, double origin, double step)
    {
        for (int i = 0; i < samples.Length; i++)
        {
            double at = origin + (i + .5) * step;
            samples[i] = at >= 0 && at < source.Length ? new Sample(source[(int)at]) : Sample.Outside;
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        gpu?.Dispose();
        gpu = null;
        axes = [];
    }

    // One private, reusable context per live instrument. Destroying the
    // context releases its program, buffers, textures and framebuffer together.
    private sealed class Device : IDisposable
    {
        private readonly WglContext context = new();
        private readonly int widthLocation, weightsLocation, customLocation, gainLocation, maxTexels;
        private readonly uint samples, curve;
        private Size frame;

        internal Device()
        {
            try
            {
                using var scope = context.Bind();
                GL gl = context.Api;
                uint program = gl.CreateProgram();
                void Compile(ShaderType kind, string source)
                {
                    uint shader = gl.CreateShader(kind);
                    gl.ShaderSource(shader, source);
                    gl.CompileShader(shader);
                    gl.GetShader(shader, ShaderParameterName.CompileStatus, out int ok);
                    if (ok == 0) throw new InvalidOperationException(gl.GetShaderInfoLog(shader));
                    gl.AttachShader(program, shader);
                    gl.DeleteShader(shader);
                }
                Compile(ShaderType.VertexShader, Vertex);
                Compile(ShaderType.FragmentShader, Fragment);
                gl.LinkProgram(program);
                gl.GetProgram(program, ProgramPropertyARB.LinkStatus, out int linked);
                if (linked == 0) throw new InvalidOperationException(gl.GetProgramInfoLog(program));
                gl.UseProgram(program);
                gl.BindVertexArray(gl.GenVertexArray());
                widthLocation = gl.GetUniformLocation(program, "width");
                weightsLocation = gl.GetUniformLocation(program, "weights");
                customLocation = gl.GetUniformLocation(program, "custom");
                gainLocation = gl.GetUniformLocation(program, "gain");
                maxTexels = gl.GetInteger(GLEnum.MaxTextureBufferSize);

                uint Attach(string name, int unit)
                {
                    gl.Uniform1(gl.GetUniformLocation(program, name), unit);
                    gl.ActiveTexture(TextureUnit.Texture0 + unit);
                    gl.BindTexture(TextureTarget.TextureBuffer, gl.GenTexture());
                    return gl.GenBuffer();
                }
                samples = Attach("axes", 0);
                curve = Attach("curve", 1);
                // Keep both samplers complete on the first draw. Some drivers
                // otherwise continue sampling zero after switching to a curve.
                gl.BindBuffer(BufferTargetARB.TextureBuffer, curve);
                gl.BufferData<byte>(BufferTargetARB.TextureBuffer, [0], BufferUsageARB.StaticDraw);
                gl.TexBuffer(TextureTarget.TextureBuffer, SizedInternalFormat.R8ui, curve);
                gl.BindFramebuffer(FramebufferTarget.Framebuffer, gl.GenFramebuffer());
                uint color = gl.GenRenderbuffer();
                gl.BindRenderbuffer(RenderbufferTarget.Renderbuffer, color);
                gl.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0,
                    RenderbufferTarget.Renderbuffer, color);
                Check();
            }
            catch { context.Dispose(); throw; }
        }

        private void Check()
        {
            var error = context.Api.GetError();
            if (error != GLEnum.NoError) throw new InvalidOperationException("OpenGL: " + error);
        }

        internal void Render(Span<int> pixels, Size size, ReadOnlySpan<Sample> data, Weights w, float gain)
        {
            using var scope = context.Bind();
            GL gl = context.Api;
            uint width = (uint)size.Width, height = (uint)size.Height;
            if (size != frame)
            {
                gl.RenderbufferStorage(RenderbufferTarget.Renderbuffer, InternalFormat.R32ui, width, height);
                if (gl.CheckFramebufferStatus(FramebufferTarget.Framebuffer) != GLEnum.FramebufferComplete)
                    throw new InvalidOperationException("Incomplete correlation framebuffer");
                gl.Viewport(0, 0, width, height);
                gl.Uniform1(widthLocation, size.Width);
                frame = size;
            }
            if (data.Length > maxTexels / 3) throw new NotSupportedException("Viewport exceeds texture buffer");
            gl.ActiveTexture(TextureUnit.Texture0);
            gl.BindBuffer(BufferTargetARB.TextureBuffer, samples);
            gl.BufferData(BufferTargetARB.TextureBuffer, data, BufferUsageARB.StreamDraw);
            gl.TexBuffer(TextureTarget.TextureBuffer, SizedInternalFormat.Rgba32ui, samples);
            if (w.Table != null)
            {
                gl.ActiveTexture(TextureUnit.Texture1);
                gl.BindBuffer(BufferTargetARB.TextureBuffer, curve);
                gl.BufferData<byte>(BufferTargetARB.TextureBuffer, w.Table, BufferUsageARB.StreamDraw);
                gl.TexBuffer(TextureTarget.TextureBuffer, SizedInternalFormat.R8ui, curve);
            }
            gl.Uniform1(customLocation, w.Table == null ? 0 : 1);
            gl.Uniform1(gainLocation, gain);
            gl.Uniform4(weightsLocation, (float)w.Tokens, w.Shape, w.Context, w.Names);
            gl.DrawArrays(PrimitiveType.Triangles, 0, 3);
            // The first framebuffer row is also row zero of the top-down bitmap.
            gl.ReadPixels(0, 0, width, height, Silk.NET.OpenGL.PixelFormat.RedInteger, PixelType.UnsignedInt, pixels);
            Check();
        }

        public void Dispose() => context.Dispose();

        private const string Vertex = """
            #version 330 core
            void main() {
                vec2 corner = vec2((gl_VertexID << 1) & 2, gl_VertexID & 2);
                gl_Position = vec4(corner * 2.0 - 1.0, 0.0, 1.0);
            }
            """;

        private const string Fragment = """
            #version 330 core
            uniform usamplerBuffer axes, curve;
            uniform int width;
            uniform vec4 weights;
            uniform float gain;
            uniform bool custom;
            out uint pixel;

            // Parallel 32-bit population counts, including GL 3.3 without bitCount.
            uvec4 pop(uvec4 v) {
                v -= (v >> 1u) & 0x55555555u;
                v = (v & 0x33333333u) + ((v >> 2u) & 0x33333333u);
                v = (v + (v >> 4u)) & 0x0f0f0f0fu;
                return (v * 0x01010101u) >> 24u;
            }
            void main() {
                int x = 3 * int(gl_FragCoord.x), y = 3 * (width + int(gl_FragCoord.y));
                uvec4 a = texelFetch(axes, x + 2), b = texelFetch(axes, y + 2);
                if (a.x == 0xffffffffu || b.x == 0xffffffffu) {
                    pixel = 0xff000000u;
                    return;
                }
                uvec4 lo = pop(texelFetch(axes, x) & texelFetch(axes, y));
                uvec4 hi = pop(texelFetch(axes, x + 1) & texelFetch(axes, y + 1));
                uvec4 hits = uvec4(lo.xz, hi.xz) + uvec4(lo.yw, hi.yw);
                uvec4 count = a + b;
                uvec4 activeChannels = min(count, uvec4(1u));
                float score;
                if (custom) {
                    uvec4 bins = (16u * hits + count / 2u) / max(count, uvec4(1u))
                        + 8u * (1u - activeChannels);
                    uint index = ((bins.x * 9u + bins.y) * 9u + bins.z) * 9u + bins.w;
                    score = float(texelFetch(curve, int(index)).r) / 255.0;
                } else {
                    vec4 dice = 2.0 * vec4(hits) / vec4(max(count, uvec4(1u)));
                    float total = dot(vec4(activeChannels), weights);
                    score = total == 0.0 ? 1.0 : dot(dice, weights) / total;
                }
                float v = pow(clamp(score, 0.0, 1.0), 1.7);
                uint ink = uint(255.0 * min(1.0, gain * v) + 0.5);
                pixel = 0xff000000u | (0x010101u * ink);
            }
            """;
    }
}
