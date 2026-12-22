using System.Runtime.InteropServices;
using System.Text.Json;
using T80.Lisp;
using Xunit;

namespace T80.Tests;

public sealed class ListenLispTests
{
    private static ListenInput Record(params float[] values) =>
        new(8000, 1800, 2200, Convert.ToBase64String(MemoryMarshal.AsBytes(values.AsSpan())));

    private static Task<Reply> Ask(LispSession image, string form, ListenInput? audio = null) =>
        image.Ask(new(audio == null ? "eval" : "listen", form, Audio: audio)).WaitAsync(TimeSpan.FromSeconds(45));

    [Fact]
    public async Task ListenEvaluatesTheEmbeddedProgramAndUsesTheCurrentSelection()
    {
        using var image = new LispSession();
        using var source = new StreamReader(typeof(LispSession).Assembly.GetManifestResourceStream("listen.lisp")!);
        var defaults = await Ask(image, await source.ReadToEndAsync(), Record());
        Assert.Null(defaults.Error);
        using var plan = JsonDocument.Parse(defaults.Value);
        var p = plan.RootElement;
        Assert.Equal(4096, p.GetProperty("Size").GetInt32());
        Assert.Equal(0d, p.GetProperty("Gain").GetDouble());
        Assert.Equal(90d, p.GetProperty("Range").GetDouble());
        Assert.Equal(1d, p.GetProperty("Speed").GetDouble());
        Assert.False(p.GetProperty("Harmonics").GetBoolean());

        var custom = await Ask(image, """
            (ear:listen :size (* 1024 (ear:sample-count)) :speed 1/2
                        :gain -12 :range 72 :harmonics (= (ear:rate) 8000))
            """, Record(0, .5f));
        Assert.Null(custom.Error);
        using var next = JsonDocument.Parse(custom.Value);
        p = next.RootElement;
        Assert.Equal(2048, p.GetProperty("Size").GetInt32());
        Assert.Equal(-12d, p.GetProperty("Gain").GetDouble());
        Assert.Equal(72d, p.GetProperty("Range").GetDouble());
        Assert.Equal(.5d, p.GetProperty("Speed").GetDouble());
        Assert.True(p.GetProperty("Harmonics").GetBoolean());
        foreach (var form in new[] { "42", "(ear:listen :size 3000)", "(ear:listen :gain -61)",
                     "(ear:listen :speed 0)", "(ear:listen :range 121)" })
            Assert.NotNull((await Ask(image, form, Record())).Error);
    }

    [Fact]
    public async Task SnapshotRemainsAvailableAsRealSamplesAndFiltersBothSidesOfTheSpectrum()
    {
        using var image = new LispSession();
        Assert.NotNull((await Ask(image, "(ear:samples)")).Error);
        // Half-scale 2 kHz sine plus a quarter-scale 4 kHz cosine.
        var audio = Record(.25f, .25f, .25f, -.75f, .25f, .25f, .25f, -.75f);
        Assert.Null((await Ask(image, "(ear:listen)", audio)).Error);
        var result = await Ask(image, """
            (flet ((near (x y) (< (abs (- x y)) 1d-9)))
              (let* ((raw (ear:samples))
                     (filtered (ear:bandpass raw (ear:low-hz) (ear:high-hz))))
                (setf (aref raw 0) 99)
                (if (and (= (ear:sample-count) 8)
                         (= (ear:low-hz) 1800) (= (ear:high-hz) 2200)
                         (= (aref (ear:samples) 0) 1/4)
                         (equalp (ear:samples :start 3 :end 5) #(-3/4 1/4))
                         (every #'near filtered #(0 1/2 0 -1/2 0 1/2 0 -1/2))
                         (near (aref (fft filtered) 2) #c(0 -2))
                         (every #'near (ear:bandpass (ear:samples) 4000 4000)
                                #(1/4 -1/4 1/4 -1/4 1/4 -1/4 1/4 -1/4)))
                    1 0)))
            """);
        Assert.Null(result.Error);
        Assert.Equal("1", result.Value);
        Assert.NotNull((await Ask(image, "(ear:samples :end 9)")).Error);
        Assert.NotNull((await Ask(image, "(ear:bandpass (ear:samples) 0 4001)")).Error);
        Assert.NotNull((await Ask(image, "(ear:listen)", audio with { Samples = "AQ==" })).Error);
        Assert.Equal("8", (await Ask(image, "(ear:sample-count)")).Value);
    }
}
