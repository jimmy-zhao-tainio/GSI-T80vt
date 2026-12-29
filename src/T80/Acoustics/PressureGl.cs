using System.Numerics;

namespace T80.Acoustics;

// Immutable GL input, shared by every view of one experiment. The exterior
// compiler already proved convexity and oriented the physical faces.
internal sealed record PressureBody(Vector4[] Faces, Vector4[] Ends, Vector4 Bound)
{
    internal static readonly PressureBody Empty=new([],[],default);
    internal static PressureBody From(StudioField field)
    {
        var planes=field.Exterior.SupportPlanes;
        if (planes.Length==0) return Empty;
        var faces=new Vector4[planes.Length];
        static Vector3 Vec(Metres p)=>new((float)p.X,(float)p.Y,(float)p.Z);
        var centre=field.Box*.5;
        for(int i=0;i<faces.Length;i++)
        {
            var p=planes[i];
            faces[i]=new(Vec(p.Normal),(float)p.Normal.Dot(p.Origin-centre));
        }
        var b=Extent.Of(field.World!.Faces.SelectMany(f=>f.Vertices));
        var ends=new List<Vector4>();
        foreach(var (a,z,i,j) in field.Exterior.Edges)
        {
            ends.Add(new(Vec(a-centre),i));
            ends.Add(new(Vec(z-centre),j));
        }
        return new(faces,ends.ToArray(),new(Vec((b.Lo+b.Hi)*.5-centre),(float)(.5*(b.Hi-b.Lo).Length)));
    }
}

internal static class PressureGl
{
    internal const string Fragment = """
        #version 330 core
        uniform vec3 camera,vertical,box;
        uniform vec4 section,windowSize,bound;
        uniform sampler3D cloud;
        uniform sampler2D plane,faces;
        uniform int faceCount;
        uniform float exposure,eyeDistance;
        out float value;

        // Compute pressure and its screen gradient from the same four signed
        // samples. The contour pen is measured in screen pixels. Do not mix
        // over an unsupported point or take derivatives of a wrapped phase.
        float cut(vec2 uv) {
            ivec2 n=textureSize(plane,0);
            vec2 p=clamp(uv*vec2(n)-.5,vec2(0.),vec2(n-1));
            ivec2 lo=ivec2(p),hi=min(lo+1,n-1);
            vec4 r=vec4(texelFetch(plane,lo,0).x,texelFetch(plane,ivec2(hi.x,lo.y),0).x,
                        texelFetch(plane,ivec2(lo.x,hi.y),0).x,texelFetch(plane,hi,0).x);
            if (any(isnan(r)) || any(isinf(r))) return 0.;
            vec2 f=fract(p);
            vec2 row=mix(r.xz,r.yw,f.x);
            float a=exposure*mix(row.x,row.y,f.y);
            float z=abs(a);
            vec2 grad=vec2(mix(r.y-r.x,r.w-r.z,f.y),row.y-row.x)*vec2(n)/section.zw;
            float width=4.*exposure*length(grad)/(1.+z);
            float level=4.*log(1.+z);
            float distance=abs(level-round(level))/max(.001,width);
            float pen=exp(-1.6*distance*distance)*smoothstep(.12,.25,z)*(1.-smoothstep(.15,.55,width));
            return .63*(1.-exp(-1.35*z))+(a<0.?-.22:.22)*pen;
        }

        // MIST's optical transfer, with the density at equilibrium removed.
        const vec2 centre=vec2(.36,.79), k=vec2(38.,22.), weight=vec2(.42,1.3);
        float density(float p) {
            vec2 u=(p-centre)*k;
            vec2 g=1./(1.+u*u);
            return .52*min(p*p,4.)+dot(weight,g*g);
        }

        // Odd primitive of the even density. The integral of 1/(1+u^2)^2
        // is (atan(u)+u/(1+u^2))/2. Integrate along a signed pressure ramp
        // so a thin contour crossing between ray samples cannot be skipped.
        vec2 bands(vec2 u) { return atan(u)+u/(1.+u*u); }
        float integral(float p) {
            float a=abs(p),q=min(a,2.);
            float base=.52*(q*q*q/3.+4.*(a-q));
            vec2 band=(bands((a-centre)*k)-bands(-centre*k))*(.5/k);
            return sign(p)*(base+dot(weight,band)-a*density(0.));
        }
        float mist(vec3 o,vec3 d,float a,float b,float back) {
            if (a>=b) return back;
            const int steps=128;
            float dt=(b-a)/float(steps);
            vec3 uv=.5+(o+d*a)/box,stepv=dt*d/box;
            float total=0.,prev=0.,previousArea=0.;
            bool ready=false;
            for (int i=0;i<=steps;i++) {
                float p=textureLod(cloud,uv,0.).x*exposure;
                uv+=stepv;
                if (isnan(p) || isinf(p)) { ready=false; continue; }
                float area=integral(p);
                if (ready) {
                    float change=p-prev;
                    total+=abs(change)<.001 ? density(.5*abs(p+prev))-density(0.)
                                             : (area-previousArea)/change;
                }
                ready=true;
                prev=p;
                previousArea=area;
            }
            return 1.-(1.-back)*exp(-10.*dt*max(0.,total));
        }

        // +d points towards the pinhole. The least upper bound is the
        // front surface. Parallel planes can reject a ray but never cap it.
        vec4 surface(vec3 o,vec3 d,vec3 axis) {
            vec3 c=bound.xyz-o;
            if (faceCount==0 || length(c-d*dot(c,d))>bound.w+2./windowSize.w)
                return vec4(0.);
            vec3 eye=eyeDistance*axis;
            float t=1.e30,farSide=-1.e30;
            vec3 normal=vec3(0.);
            bool inside=true;
            const float tangent=1.e-6;
            for(int i=0;i<faceCount;i++) {
                vec4 f=texelFetch(faces,ivec2(i,0),0);
                float v=dot(f.xyz,d),h=f.w-dot(f.xyz,o);
                if (abs(v)<=tangent) { inside=inside && h>=0.; continue; }
                float z=h/v;
                if (v<0.) farSide=max(farSide,z);
                else if (z<t) { t=z; normal=f.xyz; }
            }
            inside=inside && t>=farSide;

            // Distance to finite segments gives a one-pixel stroke with
            // round joins even at an acute or nearly edge-on vertex. In a
            // convex exterior the eye must lie in front of at least one
            // incident plane. Measure the stroke in the projected image.
            float boundary=1.e20,crease=1.e20,edgeDepth=0.;
            int end=textureSize(faces,0).x;
            for(int i=faceCount;i<end;i+=2) {
                vec4 x=texelFetch(faces,ivec2(i,0),0);
                vec4 y=texelFetch(faces,ivec2(i+1,0),0);
                vec4 fa=texelFetch(faces,ivec2(int(x.w),0),0);
                vec4 fb=texelFetch(faces,ivec2(int(y.w),0),0);
                bool left=dot(fa.xyz,eye)>fa.w;
                bool right=dot(fb.xyz,eye)>fb.w;
                if (!left && !right) continue;
                float za=eyeDistance-dot(x.xyz,axis),zb=eyeDistance-dot(y.xyz,axis);
                vec3 u=(x.xyz-axis*dot(x.xyz,axis))*(eyeDistance/za)-o;
                vec3 v=(y.xyz-axis*dot(y.xyz,axis))*(eyeDistance/zb)-o-u;
                float k0=clamp(-dot(u,v)/max(dot(v,v),1.e-20),0.,1.);
                float dist=windowSize.w*length(u+k0*v);
                if (left==right) crease=min(crease,dist);
                else if (dist<boundary) {
                    boundary=dist;
                    // Undo the perspective divide before clipping the cloud.
                    float k3=k0*za/mix(zb,za,k0);
                    edgeDepth=dot(mix(x.xyz,y.xyz,k3)-o,d);
                }
            }
            if (!inside && boundary>=1.) return vec4(0.);
            vec3 light=normalize(.52*axis+.78*vertical-.34*camera);
            float fill=.045+.14*abs(dot(normal,light));
            float rim=1.-smoothstep(0.,1.,min(crease,boundary));
            float cover=smoothstep(-.6,.6,inside?boundary:-boundary);
            return vec4(inside?t:edgeDepth,fill,cover,rim);
        }

        void main() {
            vec2 px=gl_FragCoord.xy;
            if (px.x>=windowSize.x) {
                vec2 uv=(px-section.xy)/max(section.zw,vec2(1.));
                value=0.;
                if (section.z>0. && all(greaterThanEqual(uv,vec2(0.))) && all(lessThan(uv,vec2(1.))))
                    value=.25*(cut(vec2(uv.x,1.-uv.y)+vec2(-.25,-.25)/section.zw)
                              +cut(vec2(uv.x,1.-uv.y)+vec2( .25,-.25)/section.zw)
                              +cut(vec2(uv.x,1.-uv.y)+vec2(-.25, .25)/section.zw)
                              +cut(vec2(uv.x,1.-uv.y)+vec2( .25, .25)/section.zw));
                return;
            }
            vec2 q=(px-windowSize.yz)/windowSize.w;
            vec3 o=q.x*camera-q.y*vertical, axis=cross(camera,vertical);
            vec3 d=normalize(eyeDistance*axis-o);
            vec3 id=mix(vec3(-1.),vec3(1.),greaterThanEqual(d,vec3(0)))/max(vec3(1.e-7),abs(d));
            vec3 s=(-box*.5-o)*id,e=(box*.5-o)*id,lo=min(s,e),hi=max(s,e);
            float a=max(max(lo.x,lo.y),lo.z),b=min(min(hi.x,hi.y),hi.z);
            vec4 wall=surface(o,d,axis);
            // Feather the final intensities, never interpolate depth across
            // the silhouette. Only boundary pixels need a second ray.
            float alpha=wall.z+(1.-wall.z)*wall.w;
            if (alpha<=0.) { value=mist(o,d,a,b,0.); return; }
            float face=mix(wall.y,.88,wall.w/alpha);
            value=mist(o,d,max(a,wall.x),b,face);
            if (alpha<1.) value=mix(mist(o,d,a,b,0.),value,alpha);
        }
        """;
}
