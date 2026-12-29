using System.Diagnostics;
using T80.Acoustics;
using T80.Lisp;
using Xunit;

namespace T80.Tests;

public sealed class PressureViewTests
{
    private const string Free="""
        PLANES 5 Empty
        TONES 2000
        VIEW 686 400 400 3
        MIC 514.5 200 200 1 0 0 0
        DIFFRACTION 2
        PULSE 171.5 200 200 0 1 24
        """;

    [Fact]
    public void FreeFieldHasCausalArrivalSignedSpreadingAndNoScatteredPressure()
    {
        var study=PressureStudy.Read(Free);
        var c=study.Current;
        var x=c.Planes[0];
        Assert.True(float.IsPositiveInfinity(x.Snapshot(34,0)[12]));
        Assert.Throws<OperationCanceledException>(()=>study.Compile(c.Planes,new(true)));
        study.Compile(c.Planes,default);
        var take=c.Capture(c.Drive,default);
        // 171.5 mm and 343 mm at c=343 give exactly 24 and 48 samples.
        // Add two samples for MIST's cubic basis and eight to pulse peak.
        for(int i=0;i<24;i++) Assert.Equal(0,x.Value(12,i,0));
        Assert.Equal(1/.1715,x.Snapshot(34,0)[12],5);
        Assert.Equal(-1/.1715,x.Value(12,42,0),5);
        Assert.Equal(1/.343,take.Left[58],11);
        Assert.Equal(-1/.343,c.Probe(66,0),11);
        for(int i=0;i<144;i++)
        {
            Assert.Equal(x.Value(12,i,0),x.Value(12,i,1));
            Assert.Equal(0,x.Value(12,i,2));
            Assert.Equal(0,x.Value(12,i,5));
            Assert.Equal(0,x.Value(12,i,6));
            Assert.Equal(x.Value(8,i,0),x.Value(16,i,0));
        }
        float pulse=x.Snapshot(32,0)[12];
        c.Excite(1);
        Assert.NotEqual(pulse,x.Snapshot(32,0)[12]);
        Assert.Equal(1/.1715,x.Snapshot(32,0)[12],5);
        Assert.True(c.Move(0,.1715));
        study.Compile(c.Planes,default);
        Assert.True(float.IsNaN(c.Planes[0].Value(12,32,0)));
        Assert.Equal(1,c.Masked);
        Assert.Equal(0,x.Value(12,0,0));
        Assert.True(x.Value(12,32,0)>0);
        Assert.True(x.Value(12,44,0)<0);
    }

    [Fact]
    public void NumericMidpointIsIndependentOfTheStereoChannels()
    {
        var c=PressureStudy.Read(Free.Replace("200 200 1 0 0 0","200 200 1 0 0 171.5")).Current;
        var take=c.Capture(c.Drive,default);
        // Capsule distances span 36 and 60 samples, midpoint 48.
        Assert.Equal(1/.25725,take.Left[46],10);
        Assert.Equal(1/.42875,take.Right[70],10);
        Assert.Equal(1/.343,c.Probe(58,0),10);
        Assert.NotEqual(c.Probe(58,0),(take.Left[58]+take.Right[58])*.5);
    }

    [Fact]
    public void InvalidStudiesFailBeforeFieldCalculation()
    {
        foreach(string value in new[]{ Free.Replace("5 Empty","3 Empty"), Free.Replace("TONES 2000","TONES 24000"),
            Free.Replace("DIFFRACTION 2","DIFFRACTION 1"),Free+"\nPULSE 100 200 200 0 1 24",
            Free.Replace("5 Empty","96 Empty").Replace("400 3","400 500"), "EXPERIMENTS 1\n"+Free })
            Assert.Throws<IOException>(()=>PressureStudy.Read(value));
    }

    private static void Finish(StudioView view)
    {
        var sw=Stopwatch.StartNew();
        while (view.Animating && sw.Elapsed.TotalSeconds<90)
        {
            view.Update();
            Thread.Sleep(2);
        }
        Assert.True(view.Status=="",view.Status);
        Assert.False(view.Animating);
        Assert.NotNull(view.Take);
        Assert.NotNull(view.Cloud);
        var c=view.Study!.Current;
        Assert.Equal(c.Count,c.Completed);
    }

    [Fact]
    public void VolumeDetailCanBeCancelledAndSwitchedWithoutMovingTheReceiver()
    {
        string free=Free.Replace("TONES 2000","TONES 2000\nVOLUME 12");
        using var v=new StudioView(StudioRecipe.Script("test").WithInitial(free));
        Finish(v);
        var original=v.Cloud!;
        var take=v.Take;
        var point=v.Microphone;
        int at=v.Frame;
        Assert.Equal((12,7,7),(original.Nx,original.Ny,original.Nz));
        v.Key(Keys.D);
        v.Key(Keys.D);
        v.Update();
        Assert.Same(original,v.Cloud);
        v.Key(Keys.D);
        Finish(v);
        Assert.Equal((18,11,11),(v.Cloud!.Nx,v.Cloud.Ny,v.Cloud.Nz));
        Assert.Equal(original.Slice,v.Cloud.Slice);
        Assert.Same(take,v.Take);
        Assert.Equal(at,v.Frame);
        Assert.Equal(point,v.Microphone);
        v.Key(Keys.D);
        v.Update();
        Assert.Same(original,v.Cloud);
        Assert.Same(take,v.Take);
    }

    [Fact]
    public async Task CubePreviewUsesCompiledPathsAndPreservesMeasurementsAcrossViewChanges()
    {
        using var image=new LispSession();
        var program=File.ReadAllText(Path.Combine(AppContext.BaseDirectory,"samples","mist-solids.lisp"));
        var result=await image.Ask(new("mist",program)).WaitAsync(TimeSpan.FromSeconds(45));
        Assert.Null(result.Error);
        using var view=new StudioView(StudioRecipe.Script(program).WithInitial(result.Value));
        Finish(view);
        var study=view.Study!;
        var cube=study.Current;
        Assert.Equal("Cube",cube.Name);
        var original=view.Cloud!;
        Assert.Equal((36,24,24),(original.Nx,original.Ny,original.Nz));
        Assert.Equal(20736,original.Cloud.Length);
        Assert.Equal(216,original.Cloud.Count(float.IsNaN));
        Assert.Equal(84,cube.Masked);
        Assert.Equal(0,cube.Silent);
        Assert.Equal(Math.Pow(10,.6),view.TraceScale,10);
        var field=cube.Scene.Field;
        // A reflected pair of grid points well away from every section.
        // Confirm the optimized grid against independent point compilation.
        var bank=study.SelectGrid();
        foreach(int i in new[]{ 26+36*(4+24*5),26+36*(19+24*18) })
        {
            var p=bank.Point(i);
            Assert.Equal(.48*26.5/36,p.X,12);
            var expected=StudioAudio.Convolve(cube.Drive,field.Kernel(field.Sources[0],p),field.Length);
            Assert.True(Math.Abs(expected[view.Frame])>.001);
            Assert.Equal(expected[view.Frame],original.Cloud[i],5);
        }
        var take=view.Take!;
        Assert.Equal(cube.Scene.Capture(view.Microphone).Left,take.Left);
        Assert.True(take.Peak>0);
        // The aligned rear probe has no geometric or single-edge arrival.
        for(int i=0;i<field.Length;i++)
        {
            Assert.Equal(0,cube.Probe(i,4));
            Assert.Equal(take.Left[i],cube.Probe(i,6),11);
        }

        var planes=cube.Planes.ToArray();
        var z=planes[2];
        Assert.True(float.IsNaN(z.Value(12*24+12,58,0)));
        // A visible point off the centre line. Check both cumulative
        // orders against separate runs, including their sign and latency.
        int index=6*24+4;
        for(int order=0;order<=2;order++)
        {
            var f=field.WithDiffraction(order);
            var expected=StudioAudio.Convolve(cube.Drive,f.Kernel(f.Sources[0],z.Point(index)),field.Length);
            for(int i=0;i<expected.Length;i++)
                Assert.Equal(expected[i],z.Value(index,i,order==2?0:order+3),5);
        }

        // Geometric shadow boundaries use a denser independent section.
        // Compare both the shadow and lit specular side against the ordinary
        // image-source kernel, including the mask and signed cubic delay.
        var fine=study.SelectDetail(z)!;
        var cut=fine.Cut!;
        Assert.Equal(504,cut.Size);
        var geometric=field.WithDiffraction(0);
        var source=field.Sources.Single();
        foreach(int tick in new[]{24,58,77})
        {
            var values=cut.Read(cube.Drive,tick,3);
            int lit=0,shadow=0;
            for(int y=3;y<cut.Size;y+=29)
            for(int x=5;x<cut.Size;x+=23)
            {
                int i=y*cut.Size+x;
                var point=cut.Point(i);
                if (!field.Exterior.Supports(point))
                {
                    Assert.True(float.IsNaN(values[i]));
                    continue;
                }
                var ir=geometric.Kernel(source,point);
                var expected=StudioAudio.Convolve(cube.Drive,ir,field.Length);
                Assert.Equal((float)expected[tick],values[i],5);
                if (ir.All(a=>a==0)) shadow++; else lit++;
            }
            Assert.True(shadow>0 && lit>0);
        }
        foreach(int term in new[]{1,3})
        {
            var dense=cut.Read(cube.Drive,view.Frame,term);
            for(int i=0;i<fine.Count;i++)
            {
                int j=7*(i%72)+3+504*(7*(i/72)+3);
                Assert.Equal(fine.Point(i),cut.Point(j));
                Assert.Equal(fine.Value(i,view.Frame,term),dense[j],5);
            }
        }
        using var screen=new VgaSurface(new(1200,624),1);
        void Draw()=>view.Draw(screen,new(0,0,1200,624));
        Draw();
        Assert.True(view.GlActive);
        Assert.Equal("",view.Status);
        Assert.Equal((72,72),(original.SectionWidth,original.SectionHeight));
        var before=screen.Pixels.ToArray();
        Assert.True(before.Take(1200*16).Count(p=>p==VgaSurface.White)<1200,
            "The volume must not have a white header");
        Assert.True(before.TakeLast(1200*16).Count(p=>p==VgaSurface.White)>12000);
        Assert.True(before.All(p=>(p&255)==((p>>8)&255) && (p&255)==((p>>16)&255)),
            "MIST must use a monochrome surface");
        // No visible volume contribution from the far side of the solid.
        var viewCamera=new StudioCamera(new(0,0,320,240),Rectangle.Empty,new(.48f,.32f,.32f),0,0,1,1);
        var body=PressureBody.From(field);
        Assert.Equal(6,body.Faces.Length);
        Assert.All(body.Faces,f=>Assert.Equal((float)(.065/Math.Sqrt(3)),f.W,6));
        // A uniform cloud has an independently known optical path length
        // at the face centre, with only 160 mm minus the half-side visible.
        using (var renderer=new StudioGl(pressure:true))
        {
            var pixels=new byte[320*240];
            var flat=original with {Cloud=Enumerable.Repeat(.4f,original.Cloud.Length).ToArray()};
            renderer.Render(flat,viewCamera,new(320,240),pixels,body);
            double fill=.045+.14*.52/Math.Sqrt(.52*.52+.78*.78+.34*.34);
            double density=.52*.16+.42/Math.Pow(1+Math.Pow(.04*38,2),2)+1.3/Math.Pow(1+Math.Pow(.39*22,2),2)-.000026019;
            double expected=255*(1-(1-fill)*Math.Exp(-10*(.16-.065/Math.Sqrt(3))*density));
            Assert.InRange((double)pixels[120*320+160],expected-1,expected+1);
            Assert.Equal(0,pixels[0]);
        }
        view.Press(new(60,40),false);
        view.Drag(new(80,60),new(60,40),false);
        view.Wheel(new(1,1),2);
        Draw();
        Assert.False(before.AsSpan().SequenceEqual(screen.Pixels));
        view.Key(Keys.D0);
        Draw();
        Assert.True(before.AsSpan().SequenceEqual(screen.Pixels));
        Assert.Same(original,view.Cloud);
        view.Key(Keys.Home);
        view.Key(Keys.Right);
        Assert.Equal(1,view.Frame);
        view.Press(new(screen.Size.Width-1,550),false);
        Assert.Equal(143,view.Frame);
        view.Key(Keys.Space);
        Assert.Equal(0,view.Frame);
        Assert.True(view.Animating);
        view.Key(Keys.Space);
        view.Key(Keys.C);
        view.Key(Keys.E);
        view.Key(Keys.OemCloseBrackets);
        view.Key(Keys.V);
        view.Draw(screen,new(15,-27,610,372));
        view.Draw(screen,new(0,0,220,150));
        Assert.False(view.Animating);
        Assert.Same(take,view.Take);
        view.Key(Keys.T);
        Finish(view);
        Assert.Equal(1,cube.Tone);
        Assert.Equal(planes,cube.Planes);
        Assert.Equal(StudioAudio.Convolve(cube.Drive,field.Kernel(field.Sources[0],z.Point(index)),field.Length)[41],
            z.Value(index,41,0),5);
        view.Key(Keys.B);
        view.Key(Keys.B);
        Finish(view);
        Assert.Equal("Empty space",study.Current.Name);
        Assert.Equal(Math.Pow(10,.45),view.TraceScale,10);
        Assert.Equal(1,study.Current.Tone);
        view.Key(Keys.N);
        view.Key(Keys.N);
        Finish(view);
        Assert.Same(cube,study.Current);
        Assert.Equal(planes,cube.Planes);
        var tone=view.Take;
        view.Key(Keys.X);
        view.Key(Keys.Up);
        view.Key(Keys.Up);
        Finish(view);
        Assert.Same(tone,view.Take);
        // E selected geometric sound above. Only the two edge-free
        // components use the dense visibility cut.
        Assert.Equal((504,504),(view.Cloud!.SectionWidth,view.Cloud.SectionHeight));
        view.Key(Keys.E);
        Draw();
        Assert.Same(tone,view.Take);
        Assert.Equal(72,view.Cloud!.SectionWidth);
        Assert.Equal(72,view.Cloud.SectionHeight);
        Assert.NotSame(planes[0],cube.Planes[0]);
        Assert.Equal(.28,cube.Planes[0].Position,10);
        Assert.Same(planes[1],cube.Planes[1]);
        Assert.Same(planes[2],cube.Planes[2]);
        view.Key(Keys.B);
        view.Key(Keys.B);
        Finish(view);
        Assert.Equal(.28,study.Current.Planes[0].Position,10);
        view.Key(Keys.F);
        Assert.Equal(.24,study.Current.Planes[0].Position,10);
        view.ApplySource("replaced",Free);
        Finish(view);
        Assert.Equal("Empty",view.Study!.Current.Name);
        Assert.Throws<IOException>(()=>view.ApplySource("bad",Free.Replace("5 Empty","2 Empty")));
        Assert.Equal("replaced",view.Source);
        view.ApplySource("ordinary",MistFixtures.Pulse.Initial);
        Assert.Null(view.Study);
    }
}
