using System.Numerics;
using Silk.NET.OpenGL;

namespace T80.Stl;

// Share one device, shader and set of render targets on the painting thread.
// Geometry stays on the GPU. Only a changed pane is read back into its cached bitmap.
internal sealed unsafe class GlRenderer : IDisposable
{
    [ThreadStatic] private static GlRenderer? shared;
    private readonly WglContext context = new();
    private GL Gl => context.Api;
    private readonly uint program;
    private readonly int viewLocation, projectionLocation, viewportLocation;
    private uint msaa, color, depth, resolved, output;
    private Size size;
    private int users;

    private GlRenderer()
    {
        try
        {
            using var scope = context.Bind();
            var gl = Gl;
            program = gl.CreateProgram();
            Compile(ShaderType.VertexShader, VertexShader);
            Compile(ShaderType.FragmentShader, FragmentShader);
            gl.LinkProgram(program);
            gl.GetProgram(program, ProgramPropertyARB.LinkStatus, out int linked);
            if (linked == 0) throw new InvalidOperationException(gl.GetProgramInfoLog(program));
            gl.UseProgram(program);
            viewLocation = gl.GetUniformLocation(program, "view");
            projectionLocation = gl.GetUniformLocation(program, "projection");
            viewportLocation = gl.GetUniformLocation(program, "viewport");
            gl.Enable(EnableCap.DepthTest);
            gl.Enable(EnableCap.Multisample);
            gl.Disable(EnableCap.CullFace);
            gl.ClearColor(0, 0, 0, 1);
            Check();
        }
        catch
        {
            context.Dispose();
            throw;
        }
    }

    private void Compile(ShaderType kind, string source)
    {
        uint shader = Gl.CreateShader(kind);
        Gl.ShaderSource(shader, source);
        Gl.CompileShader(shader);
        Gl.GetShader(shader, ShaderParameterName.CompileStatus, out int ok);
        if (ok == 0) throw new InvalidOperationException(Gl.GetShaderInfoLog(shader));
        Gl.AttachShader(program, shader);
        Gl.DeleteShader(shader);
    }

    private void Check()
    {
        var error = Gl.GetError();
        if (error != GLEnum.NoError) throw new InvalidOperationException("OpenGL: " + error);
    }

    private void Resize(Size value)
    {
        if (size == value) return;
        ReleaseTargets();
        var gl = Gl;
        uint w = (uint)value.Width, h = (uint)value.Height;
        uint Attachment(FramebufferAttachment attachment, InternalFormat format, uint samples)
        {
            uint buffer = gl.GenRenderbuffer();
            gl.BindRenderbuffer(RenderbufferTarget.Renderbuffer, buffer);
            gl.RenderbufferStorageMultisample(RenderbufferTarget.Renderbuffer, samples, format, w, h);
            gl.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, attachment, RenderbufferTarget.Renderbuffer, buffer);
            return buffer;
        }

        msaa = gl.GenFramebuffer();
        gl.BindFramebuffer(FramebufferTarget.Framebuffer, msaa);
        color = Attachment(FramebufferAttachment.ColorAttachment0, InternalFormat.Rgba8, 4);
        depth = Attachment(FramebufferAttachment.DepthAttachment, InternalFormat.DepthComponent24, 4);
        var status = gl.CheckFramebufferStatus(FramebufferTarget.Framebuffer);
        resolved = gl.GenFramebuffer();
        gl.BindFramebuffer(FramebufferTarget.Framebuffer, resolved);
        output = Attachment(FramebufferAttachment.ColorAttachment0, InternalFormat.Rgba8, 0);
        if (status != GLEnum.FramebufferComplete ||
            gl.CheckFramebufferStatus(FramebufferTarget.Framebuffer) != GLEnum.FramebufferComplete)
            throw new InvalidOperationException("Incomplete STL framebuffer");
        gl.Viewport(0, 0, w, h);
        gl.Uniform2(viewportLocation, (float)w, (float)h);
        Check();
        size = value;
    }

    private void ReleaseTargets()
    {
        if (msaa == 0) return;
        Gl.DeleteFramebuffer(msaa);
        Gl.DeleteFramebuffer(resolved);
        Gl.DeleteRenderbuffer(color);
        Gl.DeleteRenderbuffer(depth);
        Gl.DeleteRenderbuffer(output);
        msaa = resolved = color = depth = output = 0;
        size = Size.Empty;
    }

    public void Dispose()
    {
        shared = null;
        using (context.Bind())
        {
            ReleaseTargets();
            Gl.DeleteProgram(program);
        }
        context.Dispose();
    }

    internal sealed class Model : IDisposable
    {
        private readonly GlRenderer device;
        private readonly uint vao, buffer, count;
        private bool disposed;

        internal Model(Mesh mesh)
        {
            device = shared ??= new GlRenderer();
            device.users++;
            try
            {
                using var scope = device.context.Bind();
                var gl = device.Gl;
                count = (uint)mesh.VertexCount;
                vao = gl.GenVertexArray();
                buffer = gl.GenBuffer();
                gl.BindVertexArray(vao);
                gl.BindBuffer(BufferTargetARB.ArrayBuffer, buffer);
                fixed (Vertex* ptr = mesh.Vertices)
                    gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(sizeof(Vertex) * count), ptr, BufferUsageARB.StaticDraw);
                gl.EnableVertexAttribArray(0);
                gl.EnableVertexAttribArray(1);
                gl.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, (uint)sizeof(Vertex), (void*)0);
                gl.VertexAttribPointer(1, 3, VertexAttribPointerType.Float, false, (uint)sizeof(Vertex), (void*)12);
                device.Check();
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        internal void Render(int[] pixels, Size size, Matrix4x4 view, Matrix4x4 projection)
        {
            using var scope = device.context.Bind();
            device.Resize(size);
            var gl = device.Gl;
            gl.BindFramebuffer(FramebufferTarget.Framebuffer, device.msaa);
            gl.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);
            gl.UniformMatrix4(device.viewLocation, 1, false, (float*)&view);
            gl.UniformMatrix4(device.projectionLocation, 1, false, (float*)&projection);
            gl.BindVertexArray(vao);
            gl.DrawArrays(PrimitiveType.Triangles, 0, count);

            int w = size.Width, h = size.Height;
            gl.BindFramebuffer(FramebufferTarget.DrawFramebuffer, device.resolved);
            gl.BlitFramebuffer(0, 0, w, h, 0, 0, w, h, ClearBufferMask.ColorBufferBit, BlitFramebufferFilter.Nearest);
            gl.BindFramebuffer(FramebufferTarget.ReadFramebuffer, device.resolved);
            if (pixels.Length < checked(w * h)) throw new ArgumentException("Insufficient surface area.");
            fixed (int* target = pixels)
                gl.ReadPixels(0, 0, (uint)w, (uint)h, Silk.NET.OpenGL.PixelFormat.Bgra,
                    PixelType.UnsignedByte, target);
            device.Check();
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            using (device.context.Bind())
            {
                device.Gl.DeleteBuffer(buffer);
                device.Gl.DeleteVertexArray(vao);
            }
            if (--device.users == 0) device.Dispose();
        }
    }

    // Same view-space light, double-sided facet shading and tone curve as
    // o-VT's ShaderSources and Scene3DSettings. Fold the radial pass into it.
    private const string VertexShader = """
        #version 330 core
        layout(location=0) in vec3 position;
        layout(location=1) in vec3 normal;
        uniform mat4 view, projection;
        flat out vec3 face;
        void main() {
            face = normalize(mat3(view) * normal);
            gl_Position = projection * view * vec4(position,1);
            gl_Position.y = -gl_Position.y; // bitmap rows start at the top
        }
        """;
    private const string FragmentShader = """
        #version 330 core
        flat in vec3 face;
        uniform vec2 viewport;
        out vec4 pixel;
        void main() {
            vec3 light = normalize(vec3(0.2,0.35,1.0));
            float value = 0.62 + 0.32 * abs(dot(normalize(face), light));
            float tone = pow(clamp(value,0.0,1.0),1.10);
            float radius = length((gl_FragCoord.xy - 0.5 * viewport) / viewport.y);
            float shade = 1.0 - 0.10 * smoothstep(0.55,0.95,radius);
            pixel = vec4(vec3(tone*shade),1.0);
        }
        """;
}
