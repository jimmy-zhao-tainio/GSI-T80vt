using T80.Audio;
using Xunit;

namespace T80.Tests;

public sealed class SweepSetupTests : IDisposable
{
    private readonly string root=Directory.CreateTempSubdirectory("listen-").FullName;
    private static readonly SweepEndpoint mic=new("external","UMIK-1"), output=new("usb","Flex HT");
    private static readonly SweepEndpoint laptop=new("built-in","Microphone"), speakers=new("internal","Speakers");
    private SweepDevices devices=new([laptop,mic],[speakers,output]);
    private SweepSetup Setup()=>new(Path.Combine(root,"settings"),()=>devices);
    private string CalFile()
    {
        string path=Path.Combine(root,"measurement 90deg.txt");
        File.WriteAllText(path,"\"Sens Factor =-0.1dB\"\n10 -1.2\n1000 0\n20000 -4.8");
        return path;
    }

    [Fact]
    public void CalibrationFollowsTheEndpointAcrossRestartsButNotAnotherMicrophone()
    {
        var setup=Setup();
        setup.Refresh();
        Assert.Equal(mic,setup.Mic);
        Assert.Equal(output,setup.Output);
        string file=CalFile();
        setup.SetCalibration(file);
        setup.Cycle(true,1);
        Assert.Equal(laptop,setup.Mic);
        Assert.Null(setup.Calibration);
        var next=Setup();
        next.Refresh();
        Assert.Equal(laptop,next.Mic);
        next.Cycle(true,-1);
        Assert.Equal(mic,next.Mic);
        Assert.Equal(file,next.Calibration);
        Assert.NotNull(next.Prepare());
        next.SetCalibration(null);
        Assert.Null(Setup().Prepare());
    }

    [Fact]
    public void MissingCalibrationOrOfflineEndpointBlocksPlaybackUntilRestored()
    {
        var setup=Setup();
        setup.Refresh();
        string file=CalFile();
        setup.SetCalibration(file);
        devices=new([laptop],[speakers]);
        setup=Setup();
        Assert.Throws<IOException>(()=>setup.Prepare());
        Assert.False(setup.MicOnline);
        Assert.False(setup.OutputOnline);
        Assert.Equal(file,setup.Calibration);
        devices=new([mic],[output]);
        File.Delete(file);
        Assert.ThrowsAny<IOException>(()=>setup.Prepare());
        File.WriteAllText(file,"20 1\n160 -1\n");
        Assert.Throws<IOException>(()=>setup.Prepare());
        CalFile();
        Assert.NotNull(setup.Prepare());
    }

    [Fact]
    public void SweepUsesOnlyFrontChannelsAndReadsMicChannelOne()
    {
        Assert.Equal(new float[]{.25f,-.5f,0,0,0,0,0,0,.4f,.6f,0,0,0,0,0,0},
            PlaybackAudio.FrontPair([.25f,-.5f,.4f,.6f],8));
        float[] mono=new float[2];
        PlaybackAudio.Mix([1,-1,.3f,1],2,mono,true);
        Assert.Equal(new float[]{1,.3f},mono);
    }

    public void Dispose()=>Directory.Delete(root,true);
}
