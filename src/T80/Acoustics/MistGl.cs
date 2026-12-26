using Silk.NET.OpenGL;
using T80.Stl;

namespace T80.Acoustics;

// Sample the analytic modes on the ray. No voxel field, temporal history or
// solver data depend on the camera. The two trigonometric seeds advance all
// three mode cosines by a rotation at each uniform midpoint.
internal sealed class MistGl : IDisposable
{
    private readonly WglContext context = new();
    private readonly int camera, vertical, window, section, wave, exposure;
    private Size size;

    internal MistGl()
    {
        try
        {
            using var binding = context.Bind();
            var gl = context.Api;
            uint program = Lisp.ScopeGl.Link(gl, Vertex, Fragment);
            gl.UseProgram(program);
            camera = gl.GetUniformLocation(program, "camera");
            vertical = gl.GetUniformLocation(program, "vertical");
            window = gl.GetUniformLocation(program, "windowSize");
            section = gl.GetUniformLocation(program, "section");
            wave = gl.GetUniformLocation(program, "wave");
            exposure = gl.GetUniformLocation(program, "exposure");
            gl.BindVertexArray(gl.GenVertexArray());
            gl.BindFramebuffer(FramebufferTarget.Framebuffer, gl.GenFramebuffer());
            uint target = gl.GenRenderbuffer();
            gl.BindRenderbuffer(RenderbufferTarget.Renderbuffer, target);
            gl.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0,
                RenderbufferTarget.Renderbuffer, target);
            gl.Disable(EnableCap.Dither);
            gl.PixelStore(PixelStoreParameter.PackAlignment, 1);
        }
        catch { context.Dispose(); throw; }
    }

    internal void Render(ViewFrame f, Size frame, byte[] output)
    {
        using var binding = context.Bind();
        var gl = context.Api;
        uint w = (uint)frame.Width, h = (uint)frame.Height;
        if (size != frame)
        {
            gl.RenderbufferStorage(RenderbufferTarget.Renderbuffer, InternalFormat.R8, w, h);
            if (gl.CheckFramebufferStatus(FramebufferTarget.Framebuffer) != GLEnum.FramebufferComplete)
                throw new InvalidOperationException("Mist framebuffer unavailable");
            gl.Viewport(0, 0, w, h);
            size = frame;
        }
        gl.Uniform3(camera, f.Right);
        gl.Uniform3(vertical, f.Up);
        gl.Uniform4(window, (float)f.Volume.Width, f.Center.X, f.Center.Y, f.Scale);
        gl.Uniform4(section, (float)f.Section.Left, f.Section.Top, f.Section.Width, f.Probe.Z);
        gl.Uniform4(wave, MathF.PI * f.Plan.Mode, MathF.Cos(f.Phase), f.Sense * MathF.Sin(f.Phase), (float)f.What);
        gl.Uniform1(exposure, f.Gain);
        gl.DrawArrays(PrimitiveType.Triangles, 0, 3);
        gl.ReadPixels(0, 0, w, h, Silk.NET.OpenGL.PixelFormat.Red, PixelType.UnsignedByte, output.AsSpan());
        if (gl.GetError() != GLEnum.NoError) throw new InvalidOperationException("Mist readback failed");
    }

    public void Dispose() => context.Dispose();

    private const string Vertex = """
        #version 330 core
        void main() {
            gl_Position = vec4(gl_VertexID == 1 ? 3 : -1, gl_VertexID == 2 ? 3 : -1, 0, 1);
        }
        """;

    private const string Fragment = """
        #version 330 core
        uniform vec3 camera, vertical;
        uniform vec4 wave, section, windowSize; // port width, panned center (x,y), scale
        uniform float exposure;
        out float value;

        float level(vec3 c) {
            vec2 p = vec2(c.x-.5*(c.y+c.z), .866025403784*(c.y-c.z));
            if (wave.w < .5) return abs(dot(p,wave.yz))*.5;
            if (wave.w < 1.5) return .5*length(p);
            float speed2 = max(0.,3.-dot(c,c));
            if (wave.w < 2.5) return sqrt(speed2/3.);
            return .25*(speed2+dot(p,p));
        }

        void main() {
            // Fragment y=0 is the first row read into the VGA surface.
            vec2 px = gl_FragCoord.xy;
            if (px.x >= windowSize.x) {
                vec2 uv = (px-section.xy)/max(1.,section.z);
                float t = level(cos(wave.x*vec3(uv.x,1.-uv.y,section.w)));
                float width = max(.0001,fwidth(t));
                if (section.z<=0. || any(lessThan(uv,vec2(0))) || any(greaterThan(uv,vec2(1)))) {
                    value=0.; return;
                }
                float band = abs(fract(10.*t+.5)-.5)*.1/width;
                value = .025+min(.58,.55*exposure*t)+.23*exp(-band*band*1.6);
                return;
            }
            vec2 offset = (px-windowSize.yz)/windowSize.w;
            vec3 o = offset.x*camera-offset.y*vertical;
            vec3 d = cross(camera,vertical);
            vec3 id = mix(vec3(-1.),vec3(1.),greaterThanEqual(d,vec3(0)))/max(vec3(1.e-7),abs(d));
            vec3 a = (-.5-o)*id, b = (.5-o)*id, lo=min(a,b), hi=max(a,b);
            float entry = max(lo.x,max(lo.y,lo.z)), exitT = min(hi.x,min(hi.y,hi.z));
            if (entry>=exitT) { value=0.; return; }
            int steps = int(clamp(ceil((exitT-entry)*(68.+wave.x*5.)),12.,208.));
            float dt = (exitT-entry)/float(steps);
            vec3 start = (vec3(.5)+o+d*(entry+.5*dt))*wave.x;
            vec3 stepAngle = d*(wave.x*dt);
            vec3 c = cos(start), s = sin(start), C = cos(stepAngle), S = sin(stepAngle);
            float integral=0.;
            for (int i=0;i<steps;i++) {
                float t = level(c);
                float a2 = t*t;
                // Optical transfer only. Two narrow density bands reveal
                // internal level surfaces, with a continuous background.
                vec2 r = (vec2(t)-vec2(.36,.69))*vec2(44.,37.);
                vec2 b2 = 1./(1.+r*r);
                integral += .28*a2 + 3.3*a2*a2 + dot(b2*b2,vec2(.62,1.25));
                vec3 next = c*C-s*S;
                s = s*C+c*S;
                c = next;
            }
            value=1.-exp(-integral*dt*exposure*1.48);
        }
        """;
}
