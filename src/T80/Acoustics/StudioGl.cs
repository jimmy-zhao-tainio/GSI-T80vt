using System.Numerics;
using Silk.NET.OpenGL;
using T80.Stl;

namespace T80.Acoustics;

internal sealed class StudioGl : IDisposable
{
    private readonly WglContext context = new();
    private readonly int camera, vertical, window, section, box, exposure, eyeDistance;
    private Size size;

    private readonly int faceCount, bound;
    private readonly bool pressure;
    private PressureBody? lastBody;

    internal StudioGl(bool pressure=false)
    {
        try
        {
            using var binding = context.Bind();
            var gl = context.Api;
            this.pressure=pressure;
            uint program = Lisp.ScopeGl.Link(gl, Vertex, pressure ? PressureGl.Fragment : Fragment);
            gl.UseProgram(program);
            camera = gl.GetUniformLocation(program, "camera");
            vertical = gl.GetUniformLocation(program, "vertical");
            window = gl.GetUniformLocation(program, "windowSize");
            section = gl.GetUniformLocation(program, "section");
            box = gl.GetUniformLocation(program, "box");
            gl.Uniform1(gl.GetUniformLocation(program, "cloud"),0);
            gl.Uniform1(gl.GetUniformLocation(program, "plane"),1);
            void Texture(TextureUnit unit, TextureTarget target)
            {
                gl.ActiveTexture(unit);
                gl.BindTexture(target,gl.GenTexture());
                gl.TexParameter(target,TextureParameterName.TextureMinFilter,(int)GLEnum.Linear);
                gl.TexParameter(target,TextureParameterName.TextureMagFilter,(int)GLEnum.Linear);
                foreach (var p in new[] {TextureParameterName.TextureWrapS,TextureParameterName.TextureWrapT,TextureParameterName.TextureWrapR})
                    gl.TexParameter(target,p,(int)GLEnum.ClampToEdge);
            }
            Texture(TextureUnit.Texture0,TextureTarget.Texture3D);
            Texture(TextureUnit.Texture1,TextureTarget.Texture2D);
            if (pressure)
            {
                Texture(TextureUnit.Texture2,TextureTarget.Texture2D);
                gl.Uniform1(gl.GetUniformLocation(program,"faces"),2);
                faceCount=gl.GetUniformLocation(program,"faceCount");
                bound=gl.GetUniformLocation(program,"bound");
            }
            eyeDistance = gl.GetUniformLocation(program, "eyeDistance");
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

    private StudioVolume? last;

    internal unsafe void Render(StudioVolume v, StudioCamera f, Size frame, byte[] output,PressureBody? body=null)
    {
        if (pressure!=(body!=null)) throw new InvalidOperationException("MIST GL study mode mismatch");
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
        if (!ReferenceEquals(last,v))
        {
            gl.ActiveTexture(TextureUnit.Texture0);
            fixed (float* data=v.Cloud)
                gl.TexImage3D(TextureTarget.Texture3D,0,InternalFormat.R32f,(uint)v.Nx,(uint)v.Ny,(uint)v.Nz,
                    0,PixelFormat.Red,PixelType.Float,data);
            gl.ActiveTexture(TextureUnit.Texture1);
            fixed (float* data=v.Slice)
                gl.TexImage2D(TextureTarget.Texture2D,0,InternalFormat.R32f,(uint)v.SectionWidth,(uint)v.SectionHeight,
                    0,PixelFormat.Red,PixelType.Float,data);
            last=v;
        }
        // The GL program clips rays to the true supporting planes. Geometry
        // changes only with the experiment, never with the camera or clock.
        if (body!=null && body!=lastBody)
        {
            gl.ActiveTexture(TextureUnit.Texture2);
            Vector4[] mesh=[..body.Faces,..body.Ends];
            fixed (Vector4* data=mesh)
                gl.TexImage2D(TextureTarget.Texture2D,0,InternalFormat.Rgba32f,
                    (uint)Math.Max(1,mesh.Length),1,0,PixelFormat.Rgba,PixelType.Float,data);
            gl.Uniform1(faceCount,body.Faces.Length);
            gl.Uniform4(bound,body.Bound.X,body.Bound.Y,body.Bound.Z,body.Bound.W);
            lastBody=body;
        }
        gl.Uniform3(camera, f.Right);
        gl.Uniform3(vertical, f.Up);
        gl.Uniform4(window, (float)f.Port.Width, f.Center.X, f.Center.Y, f.Scale);
        gl.Uniform4(section, (float)f.Slice.Left, f.Slice.Top, f.Slice.Width, f.Slice.Height);
        gl.Uniform3(box,f.Box);
        gl.Uniform1(eyeDistance,f.Distance);
        gl.Uniform1(exposure, f.Exposure*(float)v.Scale);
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
        uniform vec3 camera,vertical,box;
        uniform vec4 section,windowSize; // port width, panned center (x,y), scale
        uniform sampler3D cloud;
        uniform sampler2D plane;
        uniform float exposure,eyeDistance;
        out float value;

        void main() {
            vec2 px=gl_FragCoord.xy;
            if (px.x>=windowSize.x) {
                vec2 uv=(px-section.xy)/max(section.zw,vec2(1.));
                float a=texture(plane,vec2(uv.x,1.-uv.y)).x*exposure;
                float z=abs(a);
                float lines=4.*log(1.+z);
                float band=abs(fract(lines+.5)-.5)/max(.005,fwidth(lines));
                value=.012+.63*(1.-exp(-z*1.35))+.22*exp(-band*band*1.6)*smoothstep(.12,.25,z)*(1.-smoothstep(.15,.55,fwidth(lines)));
                if (section.z<=0. || any(lessThan(uv,vec2(0))) || any(greaterThan(uv,vec2(1)))) value=0.;
                return;
            }
            vec2 q=(px-windowSize.yz)/windowSize.w;
            vec3 o=q.x*camera-q.y*vertical;
            vec3 d=normalize(eyeDistance*cross(camera,vertical)-o);
            vec3 id=mix(vec3(-1.),vec3(1.),greaterThanEqual(d,vec3(0)))/max(vec3(1.e-7),abs(d));
            vec3 s=(-box*.5-o)*id,e=(box*.5-o)*id,lo=min(s,e),hi=max(s,e);
            float a=max(max(lo.x,lo.y),lo.z),b=min(min(hi.x,hi.y),hi.z);
            if (a>=b) { value=0.; return; }
            const int steps=128;
            float dt=(b-a)/float(steps);
            vec3 uv=.5+(o+d*(a+dt*.5))/box,stepv=dt*d/box;
            float total=0.;
            for (int i=0;i<steps;i++) {
                float p=abs(texture(cloud,uv).r)*exposure;
                vec2 delta=(p-vec2(.36,.79))*vec2(38.,22.);
                vec2 band=1./(1.+delta*delta);
                total+=min(p*p,4.)*.52+dot(band*band,vec2(.42,1.3));
                uv+=stepv;
            }
            value=1.-exp(-dt*total);
        }
        """;
}
