using System.Runtime.InteropServices;
using System.Text;
using T80.Acoustics;
using T80.Audio;
using T80.Terminal;
using Xunit;

namespace T80.Tests;

public sealed class ListenSweepFileTests
{
    private sealed class Sentinel : IListenDevice
    {
        public int Opens;
        public int Start(ListenSource source,Action<float[]> receive,Action<string> error,string? endpointId=null)
        {
            Opens++;
            return 8000;
        }
        public void Play(float[] mono,int rate,Action<string?> ended,string? endpointId=null) => Opens++;
        public void PlaySweep(float[] stereo,int rate,Action<string?> ended,string endpointId) => Opens++;
        public void Stop() { }
        public void Dispose() { }
    }

    private static async Task WaitForFit(ListenView view)
    {
        while(view.Inferring) await Task.Delay(10);
    }

    [Theory]
    [InlineData("sweep-file","relative.wav")]
    [InlineData("sweep-file",@"C:\room\script.lisp")]
    [InlineData("sweep",@"C:\room\capture.wav")]
    [InlineData("sweep-file","C:\\room\\capture\n.wav")]
    public async Task BadFileRequestsCannotBecomeLiveSweeps(string mode,string path)
    {
        using var packet=new MemoryStream();
        using var writer=new BinaryWriter(packet,Encoding.UTF8,true);
        writer.Write((byte)'A');
        writer.Write(2);
        foreach (string value in new[]{mode,path})
        {
            var bytes=Encoding.UTF8.GetBytes(value);
            writer.Write(bytes.Length);
            writer.Write(bytes);
        }
        packet.Position=0;
        await Assert.ThrowsAsync<InvalidDataException>(()=>ViewPipe.ReadRequest(packet,default));
    }

    [Theory]
    [InlineData(false,20)]
    [InlineData(false,10)]
    [InlineData(true,20)]
    public async Task FileNeverOpensHardwareIncludingAfterFailure(bool malformed,int startHz)
    {
        var folder=Directory.CreateTempSubdirectory("SIM ");
        try
        {
            string path=Path.Combine(folder.FullName,"two capsules.wav");
            const int rate=8000;
            var input=new ListenSweep(rate,startHz:startHz);
            var first=new double[8*rate+rate/5-1];
            for(int i=0;i<input.Signal.Length;i++)
            {
                first[i+rate*6/10]+=.2*input.Signal[i];
                first[i+rate]+=.02*input.Signal[i]; // 400 ms after direct
            }
            if (malformed) File.WriteAllBytes(path,[1,2,3]);
            else StudioAudio.Save(path,rate,first,first.Select(x=>-x).ToArray(),startHz==10?10:null);

            var device=new Sentinel();
            var setup=new SweepSetup(Path.Combine(folder.FullName,"unused"),()=>throw new InvalidOperationException());
            using var view=new ListenView(()=>{},device,device,setup);
            using var screen=new VgaSurface(new Size(960,480),1);
            void Exercise()
            {
                foreach(var k in new[]{Keys.Space,Keys.P,Keys.A,Keys.I,Keys.I,Keys.L,Keys.M,Keys.O,Keys.C,Keys.R,Keys.Delete,Keys.D2})
                    view.Key(k);
                view.Draw(screen,new(Point.Empty,screen.Size));
                view.Press(new(75,90),false,false);
                view.Release(new(75,90),false);
            }
            var load=view.OpenSweepFile(path);
            Exercise();
            await load;
            Exercise();
            if (malformed) Assert.Null(view.Report);
            else
            {
                var report=Assert.IsType<SweepReport>(view.Report);
                Assert.True(view.CombinedOnly);
                Assert.Equal(startHz,view.SweepStartHz);
                Assert.Equal(first.Select(x=>(float)x),MemoryMarshal.Cast<byte,float>(
                    Convert.FromBase64String(view.AudioInput().Samples)).ToArray());
                var m=report.Measurement!;
                Assert.Equal(61,m.Waterfall.Length);
                int bin=Enumerable.Range(0,report.Fine.Length).MinBy(i=>Math.Abs(report.Fine[i].Hz-1000));
                Assert.InRange(m.Waterfall[^1][bin]+m.MedianDb,20*Math.Log10(.02)-.4,20*Math.Log10(.02)+.4);
                view.Key(Keys.I);
                Assert.True(view.ShowingInference);
                await WaitForFit(view).WaitAsync(TimeSpan.FromSeconds(15));
                var fit=Assert.IsType<ModeFit>(view.Inference);
                Assert.False(fit.Conclusive); // Discrete echo, outside the oscillator model.
                Assert.Empty(fit.Modes);
                Assert.NotEmpty(fit.Bins);
                view.Draw(screen,new(Point.Empty,screen.Size));
                var plot = view.Field;
                view.Key(Keys.F1);
                view.Draw(screen,new(Point.Empty,screen.Size));
                Assert.True(view.Field.Bottom < plot.Bottom);
                Assert.Same(fit, view.Inference);
                view.Key(Keys.F1);
                view.Key(Keys.I);
                Assert.False(view.ShowingInference);
                Assert.Same(report,view.Report);
                view.Key(Keys.I);
                Assert.Same(fit,view.Inference);
                view.Key(Keys.F);
                Assert.False(view.ShowingInference);
                view.Key(Keys.W);
                view.Key(Keys.T);
                Assert.True(view.Report!.RoomTarget);
                view.Key(Keys.S);
                Exercise();
                view.Key(Keys.S);
                Exercise();
                Assert.True(view.Report!.RoomTarget);
            }
            Assert.Equal(0,device.Opens);
        }
        finally { folder.Delete(true); }
    }
}
