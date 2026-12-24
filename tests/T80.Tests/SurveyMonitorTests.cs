using System.Buffers.Binary;
using System.Diagnostics;
using T80.Lisp;
using Xunit;

namespace T80.Tests;

// This suite interrupts a 333 ms simulated take across two processes.
// Starting several other Lisp images at the same time can leave the test
// runner unscheduled until the entire recording has been delivered.
[CollectionDefinition(nameof(SurveyClock), DisableParallelization = true)]
public sealed class SurveyClock;

[Collection(nameof(SurveyClock))]
public sealed class SurveyMonitorTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(60);
    // Signed, exactly representable samples with a short final packet.
    private const int Count = 16003;
    private const string Instrument = """
        (let ((mic (make-array 16003)) (takes 0))
          (dotimes (i (length mic))
            (setf (aref mic i) (/ (- i 8000) 262144d0)))
          (live (lambda () (text takes))
                (lambda (key x y part)
                  (declare (ignore key x y part))
                  (cl-user::%survey-preview mic "S1")
                  (incf takes))))
        """;

    private static void Check(Reply reply, string takes)
    {
        Assert.Null(reply.Error);
        Assert.Null(reply.Sweep);
        Assert.Equal(takes, Assert.Single(reply.View!.Lines!));
    }

    [Fact]
    public async Task RepeatedEventsStreamContiguousSamplesAndOnlyPublishTheirFinalReply()
    {
        using var session = new LispSession();
        var live = await session.Ask(new("eval", Instrument)).WaitAsync(Timeout);
        Check(live, "0");
        var key = new Request("event", Handle: live.Handle, Key: "S");
        List<Reply> replies = [];
        session.Replied += replies.Add;
        List<SweepFrame> frames = [];
        foreach (string take in new[] { "1", "2" })
        {
            var answer = await session.Ask(key, monitor: frames.Add).WaitAsync(Timeout);
            Check(answer, take);
            Assert.Same(answer, Assert.Single(replies));
            Assert.True(frames.Count > 1);
            int next = 0;
            foreach (var frame in frames)
            {
                Assert.Equal("S1", frame.Label);
                Assert.True(frame.Simulated);
                Assert.Equal(Count, frame.Total);
                Assert.Equal(next, frame.Offset);
                Assert.NotEmpty(frame.Samples);
                Assert.Equal(0, frame.Samples.Length % sizeof(float));
                for (int i = 0; i < frame.Samples.Length; i += sizeof(float))
                    Assert.Equal((next++ - 8000) / 262144f,
                        BinaryPrimitives.ReadSingleLittleEndian(frame.Samples.AsSpan(i)));
            }
            Assert.Equal(Count, next);
            frames.Clear();
            replies.Clear();
        }
        var silent = await session.Ask(key).WaitAsync(Timeout);
        Check(silent, "3");
        Assert.Same(silent, Assert.Single(replies));
        Assert.Empty(frames);
    }

    [Fact]
    public async Task InterruptDuringPreviewDrainsTheWorkerAndKeepsTheLiveHandle()
    {
        using var session = new LispSession();
        using var stop = new CancellationTokenSource();
        var live = await session.Ask(new("eval", Instrument)).WaitAsync(Timeout);
        Check(live, "0");
        var key = new Request("event", Handle: live.Handle, Key: "S");
        var stopped = await session.Ask(key, token: stop.Token, monitor: _ => stop.Cancel()).WaitAsync(Timeout);
        Assert.True(stop.IsCancellationRequested);
        Assert.NotNull(stopped.Error);
        Assert.Null(stopped.Sweep);
        List<SweepFrame> frames = [];
        Check(await session.Ask(key, monitor: frames.Add).WaitAsync(Timeout), "1");
        Assert.Equal(0, frames.First().Offset);
        Assert.Equal(Count, frames.Sum(f => f.Samples.Length / sizeof(float)));
    }

    [Fact]
    public async Task HeadlessPlaybackWritesOnlyTheTwoPanelStates()
    {
        string file = Path.GetTempFileName();
        try
        {
            File.WriteAllText(file, Instrument);
            using var child = Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "lisp", "t80-lisp.exe"))
            {
                CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true,
                RedirectStandardError = true, ArgumentList = { "--run", file, "S" }
            })!;
            var output = child.StandardOutput.ReadToEndAsync();
            var error = child.StandardError.ReadToEndAsync();
            try { await child.WaitForExitAsync().WaitAsync(Timeout); }
            finally { if (!child.HasExited) child.Kill(entireProcessTree: true); }
            Assert.True(child.ExitCode == 0, await error);
            Assert.Equal("EVAL\t0\ttext\t0\nS\t0\ttext\t1\n", (await output).ReplaceLineEndings("\n"));
        }
        finally { File.Delete(file); }
    }
}
