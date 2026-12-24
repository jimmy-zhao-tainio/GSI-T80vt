using System.Numerics;
using Silk.NET.OpenGL;
using T80.Stl;

namespace T80.Lisp;

// Retained paths have their own instance buffers. Moving network edges and
// nodes share a stream buffer, independent of the retained geometry cache.
internal sealed class ScopeGl : IDisposable
{
    private readonly WglContext context = new();
    private readonly uint program;
    private uint remap, triangle, texture;
    private int count, centers;
    private ScopeBatch? cached;
    private readonly int viewport, transform, radius, intensity, additive;
    private readonly Dictionary<ScopeSegment[], (uint Array, uint Buffer)> geometry = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<ScopeSegment[]> active = new(ReferenceEqualityComparer.Instance);
    private (uint Array, uint Buffer) stream;
    private Size frame;
    private bool disposed;
    internal int Uploads { get; private set; }

    internal ScopeGl()
    {
        try
        {
            using var scope = context.Bind();
            var gl = context.Api;
            program = Link(gl, Vertex, Fragment);
            gl.UseProgram(program);
            viewport = gl.GetUniformLocation(program, "viewport");
            transform = gl.GetUniformLocation(program, "transform");
            radius = gl.GetUniformLocation(program, "radius");
            intensity = gl.GetUniformLocation(program, "intensity");
            additive = gl.GetUniformLocation(program, "additive");

            gl.BindFramebuffer(FramebufferTarget.Framebuffer, gl.GenFramebuffer());
            uint color = gl.GenRenderbuffer();
            gl.BindRenderbuffer(RenderbufferTarget.Renderbuffer, color);
            gl.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0,
                RenderbufferTarget.Renderbuffer, color);
            gl.Disable(EnableCap.Dither);
            gl.Enable(EnableCap.Blend);
            gl.BlendFunc(BlendingFactor.One, BlendingFactor.One);
            gl.BlendEquation(GLEnum.Max);
            gl.PixelStore(PixelStoreParameter.PackAlignment, 1);
            Check();
        }
        catch { context.Dispose(); throw; }
    }

    internal static uint Link(GL gl, string vertex, string fragment)
    {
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
        Compile(ShaderType.VertexShader, vertex);
        Compile(ShaderType.FragmentShader, fragment);
        gl.LinkProgram(program);
        gl.GetProgram(program, ProgramPropertyARB.LinkStatus, out int linked);
        if (linked == 0) throw new InvalidOperationException(gl.GetProgramInfoLog(program));
        return program;
    }

    private void Check()
    {
        var error = context.Api.GetError();
        if (error != GLEnum.NoError) throw new InvalidOperationException("OpenGL: " + error);
    }

    private (uint Array, uint Buffer) CreateInstances()
    {
        var gl = context.Api;
        uint array = gl.GenVertexArray(), buffer = gl.GenBuffer();
        gl.BindVertexArray(array);
        gl.BindBuffer(BufferTargetARB.ArrayBuffer, buffer);
        const uint stride = 5 * sizeof(float);
        gl.EnableVertexAttribArray(0);
        gl.EnableVertexAttribArray(1);
        gl.VertexAttribPointer(0, 4, VertexAttribPointerType.Float, false, stride, 0);
        gl.VertexAttribPointer(1, 1, VertexAttribPointerType.Float, false, stride, 4 * sizeof(float));
        gl.VertexAttribDivisor(0, 1);
        gl.VertexAttribDivisor(1, 1);
        return (array, buffer);
    }

    private uint Instances(ScopeBatch layer, bool streaming)
    {
        var gl = context.Api;
        if (streaming)
        {
            if (stream.Array == 0) stream = CreateInstances();
            gl.BindBuffer(BufferTargetARB.ArrayBuffer, stream.Buffer);
            gl.BufferData<ScopeSegment>(BufferTargetARB.ArrayBuffer, layer.Strokes, BufferUsageARB.StreamDraw);
            Uploads++;
            return stream.Array;
        }
        if (geometry.TryGetValue(layer.Segments, out var prior)) return prior.Array;
        var item = CreateInstances();
        gl.BufferData<ScopeSegment>(BufferTargetARB.ArrayBuffer, layer.Segments, BufferUsageARB.StaticDraw);
        Check();
        geometry.Add(layer.Segments, item);
        Uploads++;
        return item.Array;
    }

    internal void Draw(int width, int height, ScopeBatch[] layers, byte[] output, ReadOnlySpan<Vector3> points,
        bool streaming = false)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (width <= 0 || height <= 0) return;
        if (output.Length < checked(width * height))
            throw new ArgumentException("Insufficient surface area.", nameof(output));

        using var scope = context.Bind();
        var gl = context.Api;
        active.Clear();
        if (!streaming)
            foreach (var layer in layers) active.Add(layer.Segments);
        foreach (var (segments, item) in geometry)
        {
            if (active.Contains(segments)) continue;
            gl.DeleteVertexArray(item.Array);
            gl.DeleteBuffer(item.Buffer);
            geometry.Remove(segments);
        }

        uint w = (uint)width, h = (uint)height;
        if (frame.Width != width || frame.Height != height)
        {
            gl.RenderbufferStorage(RenderbufferTarget.Renderbuffer, InternalFormat.R8, w, h);
            if (gl.CheckFramebufferStatus(FramebufferTarget.Framebuffer) != GLEnum.FramebufferComplete)
                throw new InvalidOperationException("Incomplete scope framebuffer");
            gl.Viewport(0, 0, w, h);
            gl.Uniform2(viewport, (float)width, (float)height);
            Check();
            frame = new(width, height);
            cached = null;
        }
        gl.Clear(ClearBufferMask.ColorBufferBit);
        if (points.IsEmpty) cached = null;
        else
        {
            if (remap == 0)
            {
                remap = Link(gl, Screen, Deflection);
                count = gl.GetUniformLocation(remap, "count");
                centers = gl.GetUniformLocation(remap, "centers[0]");
                triangle = gl.GenVertexArray();
                texture = gl.GenTexture();
                gl.BindTexture(TextureTarget.Texture2D, texture);
                gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)GLEnum.LinearMipmapLinear);
                gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapS, (int)GLEnum.ClampToBorder);
                gl.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureWrapT, (int)GLEnum.ClampToBorder);
            }
            // Keep the source plane in texture memory while the field moves.
            if (cached != layers[0])
            {
                Stroke(layers[0]);
                gl.CopyTexImage2D(TextureTarget.Texture2D, 0, InternalFormat.R8, 0, 0, w, h, 0);
                gl.GenerateMipmap(TextureTarget.Texture2D);
                gl.Clear(ClearBufferMask.ColorBufferBit);
                cached = layers[0];
            }
            gl.UseProgram(remap);
            gl.Uniform1(count, points.Length);
            gl.Uniform3(centers, System.Runtime.InteropServices.MemoryMarshal.Cast<Vector3, float>(points));
            gl.BindVertexArray(triangle);
            gl.DrawArrays(PrimitiveType.Triangles, 0, 3);
            gl.UseProgram(program);
        }
        for (int i = points.IsEmpty ? 0 : 1; i < layers.Length; i++) Stroke(layers[i]);

        void Stroke(ScopeBatch layer)
        {
            int instances = layer.Strokes.Length;
            if (instances == 0) return;
            gl.BindVertexArray(Instances(layer, streaming));
            var m = layer.Transform;
            // Matrix3x2's rows form the three columns of the GLSL matrix.
            ReadOnlySpan<float> matrix = [m.M11, m.M12, m.M21, m.M22, m.M31, m.M32];
            gl.UniformMatrix3x2(transform, false, matrix);
            gl.Uniform1(radius, layer.Width * .5f);
            gl.Uniform1(intensity, layer.Intensity);
            gl.Uniform1(additive, layer.Additive ? 1 : 0);
            if (layer.Additive) gl.BlendEquation(GLEnum.FuncAdd);
            gl.DrawArraysInstanced(PrimitiveType.TriangleStrip, 0, 4, (uint)instances);
            if (layer.Additive) gl.BlendEquation(GLEnum.Max);
        }
        // Map screen y=0 to the first GL row so the readback is already top-down.
        gl.ReadPixels(0, 0, w, h, Silk.NET.OpenGL.PixelFormat.Red, PixelType.UnsignedByte, output.AsSpan());
        Check();
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        geometry.Clear();
        active.Clear();
        context.Dispose(); // The private context owns all remaining GL resources.
    }

    private const string Screen = """
        #version 330 core
        void main() {
            vec2 p = vec2((gl_VertexID << 1) & 2, gl_VertexID & 2);
            gl_Position = vec4(2.0 * p - 1.0, 0.0, 1.0);
        }
        """;

    private const string Deflection = """
        #version 330 core
        uniform sampler2D plane;
        uniform vec3 centers[8];
        uniform int count;
        out float pixel;
        void main() {
            vec2 source = gl_FragCoord.xy;
            bool pole = false;
            for (int i = 0; i < count; ++i) {
                vec2 d = gl_FragCoord.xy - centers[i].xy;
                float r2 = dot(d, d);
                if (r2 == 0.0 && centers[i].z != 0.0) pole = true;
                source -= d * (centers[i].z / max(r2, 1e-20));
            }
            pixel = texture(plane, source / vec2(textureSize(plane, 0))).r;
            if (pole || any(lessThan(source, vec2(-0.5))) ||
                any(greaterThan(source, vec2(textureSize(plane, 0)) + 0.5))) pixel = 0.0;
        }
        """;

    private const string Vertex = """
        #version 330 core
        layout(location=0) in vec4 endpoints;
        layout(location=1) in float ink;
        uniform mat3x2 transform;
        uniform vec2 viewport;
        uniform float radius, intensity;
        flat out vec2 start, delta;
        flat out float level;

        void main() {
            start = transform * vec3(endpoints.xy, 1.0);
            vec2 finish = transform * vec3(endpoints.zw, 1.0);
            delta = finish - start;
            level = ink * intensity;

            // A tight oriented quad avoids shading the entire bounding box of
            // a diagonal trace. A dot uses the same strip with a fixed basis.
            float span = length(delta);
            vec2 axis = span > 0.0 ? delta / span : vec2(1.0, 0.0);
            vec2 normal = vec2(-axis.y, axis.x);
            bool last = (gl_VertexID & 1) != 0;
            vec2 corner = (last ? axis : -axis) + ((gl_VertexID & 2) != 0 ? normal : -normal);
            vec2 p = (last ? finish : start) + corner * (radius + 1.0);
            gl_Position = vec4(p * (2.0 / viewport) - 1.0, 0.0, 1.0);
        }
        """;

    private const string Fragment = """
        #version 330 core
        uniform float radius;
        uniform bool additive;
        flat in vec2 start, delta;
        flat in float level;
        out float pixel;

        void main() {
            vec2 offset = gl_FragCoord.xy - start;
            float length2 = dot(delta, delta);
            float t = dot(offset, delta) / max(length2, 1e-20);
            float extent = 1.0;
            if (additive && length2 > 0.0) {
                // A shared endpoint contributes one pixel's worth of light in total.
                float len = sqrt(length2);
                extent = clamp(t * len + .5, 0.0, 1.0) - clamp((t - 1.0) * len + .5, 0.0, 1.0);
            } else t = clamp(t, 0.0, 1.0);
            float distancePx = length(offset - t * delta);
            // A subpixel stroke cannot cover more than its own width.
            float coverage = clamp(radius + 0.5 - distancePx, 0.0, min(1.0, 2.0 * radius));
            pixel = pow(coverage, 1.0 / 2.2) * level * extent;
        }
        """;
}
