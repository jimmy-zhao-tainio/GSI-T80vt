using T80.Acoustics;
using T80.Lisp;
using Xunit;

namespace T80.Tests;

public sealed class SolidPreviewTests
{
    [Fact]
    public async Task BundledExperimentsShareOneSourceClockRadiusAndObservationGeometry()
    {
        using var image=new LispSession();
        var program=File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"samples","mist-solids.lisp"));
        var reply=await image.Ask(new("mist",program)).WaitAsync(TimeSpan.FromSeconds(45));
        Assert.Null(reply.Error);
        var study=PressureStudy.Read(reply.Value);
        Assert.Equal(2,study.Index);
        (string Name,int V,int E,int F,int Front)[] expected=[
            ("Empty space",0,0,0,0), ("Tetrahedron",4,6,4,2), ("Cube",8,12,6,4),
            ("Octahedron",6,12,8,1), ("Dodecahedron",20,30,12,2), ("Icosahedron",12,30,20,2)];
        Assert.Equal(expected.Length,study.Cases.Length);
        using var renderer=new StudioGl(pressure:true);
        for(int i=0;i<expected.Length;i++)
        {
            var c=study.Cases[i];
            var field=c.Scene.Field;
            var (name,v,e,f,front)=expected[i];
            Assert.Equal(name,c.Name);
            Assert.Equal(24,c.Size);
            Assert.Equal(3,c.Detail);
            Assert.Equal(new[]{343000d/260,343000d/130,343000d/65},c.Tones);
            Assert.Equal(48000,field.Rate);
            Assert.Equal(144,field.Length);
            Assert.Equal(2,field.DiffractionOrder);
            Assert.False(field.Filtered);
            Assert.Equal(new Metres(.48,.32,.32),field.Box);
            var s=Assert.Single(field.Sources);
            Assert.Equal(new Metres(.07,.16,.16),s.Position);
            Assert.Equal(0,s.Delay);
            Assert.Equal(25,s.Drive.Data.Length);
            Assert.Equal(1,s.Drive.Data[8],12);
            Assert.Equal(new Metres(.41,.16,.16),c.Scene.Mic.Center);
            Assert.Equal(0,c.Scene.Mic.Spacing);

            var faces=field.World!.Faces;
            Assert.Equal(f,faces.Length);
            // Exercise every body in the same context at rest. The projected
            // vertices independently bound the non-black GL silhouette.
            var body=PressureBody.From(field);
            var zero=new StudioVolume(0,4,4,4,new float[64],new float[16],1,1);
            var pixels=new byte[320*240];
            foreach(var (yaw,pitch) in new[]{ (0f,0f),(.71f,.42f),(-1.48f,-.79f) })
            {
                var camera=new StudioCamera(new(0,0,320,240),Rectangle.Empty,new(.48f,.32f,.32f),yaw,pitch,1,1);
                renderer.Render(zero,camera,new(320,240),pixels,body);
                if (f==0)
                {
                    Assert.True(Array.TrueForAll(pixels,p=>p==0));
                    continue;
                }
                var visible=Enumerable.Range(0,pixels.Length).Where(k=>pixels[k]!=0).ToArray();
                var projected=faces.SelectMany(p=>p.Vertices).Select(camera.Project).ToArray();
                Assert.True(pixels[320*120+160]>0);
                Assert.InRange(Math.Abs(visible.Min(k=>k%320)+.5-projected.Min(p=>p.X)),0,2);
                Assert.InRange(Math.Abs(visible.Max(k=>k%320)+.5-projected.Max(p=>p.X)),0,2);
                Assert.InRange(Math.Abs(visible.Min(k=>k/320)+.5-projected.Min(p=>p.Y)),0,2);
                Assert.InRange(Math.Abs(visible.Max(k=>k/320)+.5-projected.Max(p=>p.Y)),0,2);
            }
            if (f==0) continue;
            var origin=field.Box*.5;
            var vertices=faces.SelectMany(p=>p.Vertices).Distinct().ToArray();
            Assert.Equal(v,vertices.Length);
            Assert.All(vertices,p=>Assert.Equal(.065,(p-origin).Length,12));
            // The nearest feature on the -X side is a vertex, edge or face.
            var near=vertices.Where(p=>p.X==vertices.Min(q=>q.X)).ToArray();
            Assert.Equal(front,near.Length);
            Assert.Equal(origin.Y,near.Average(p=>p.Y),12);
            Assert.Equal(origin.Z,near.Average(p=>p.Z),12);
            var edges=new HashSet<(Metres A,Metres B)>();
            foreach(var face in faces)
            {
                Assert.Equal(2*e/f,face.Vertices.Length);
                Assert.True(face.Plane.Side(origin)<0);
                Assert.True(Math.Abs(face.Plane.Side(s.Position))>PlaneFace.Epsilon);
                Assert.True(Math.Abs(face.Plane.Side(c.Scene.Mic.Center))>PlaneFace.Epsilon);
                var a=face.Vertices[^1];
                foreach(var b in face.Vertices)
                {
                    Assert.True(edges.Add((a,b)));
                    a=b;
                }
            }
            Assert.Equal(2*e,edges.Count);
            var first=edges.First();
            foreach(var (a,b) in edges)
            {
                Assert.Contains((b,a),edges);
                Assert.Equal((first.A-first.B).Length,(a-b).Length,12);
            }
        }

        // Clipping the source segment against the half-spaces and
        // counting face adjacencies independently gives at least three
        // crossings for these eight valid icosahedron observations.
        var ico=study.Cases[5];
        foreach(var (axis,index) in new[]{ (1,279),(1,303),(2,230),(2,254),
                                          (2,279),(2,303),(2,326),(2,350) })
        {
            var plane=ico.Planes[axis];
            plane.Compute(index,default);
            Assert.Contains(Enumerable.Range(0,144),i=>Math.Abs(plane.Value(index,i,1))>1);
            for(int i=0;i<144;i++)
            {
                Assert.Equal(0,plane.Value(index,i,0));
                Assert.Equal(-plane.Value(index,i,1),plane.Value(index,i,2));
            }
        }
        Assert.Equal(0,ico.Masked);
        Assert.Equal(8,ico.Silent);
    }
}
