using T80.Lisp;
using Xunit;

namespace T80.Tests;

public sealed class RoomTests
{
    private static Task<Reply> Ask(LispSession image, string form) =>
        image.Ask(new("eval", form)).WaitAsync(TimeSpan.FromSeconds(60));

    private static async Task Check(LispSession image, string form)
    {
        Reply result = await Ask(image, $$"""
            (flet ((near (x y) (< (abs (- x y)) 1d-7)))
              (if {{form}} 1 0))
            """);
        Assert.Null(result.Error);
        Assert.Equal("1", result.Value);
    }

    [Fact]
    public async Task PressureAdditionRetainsClockGainPolarityAndFilterPhase()
    {
        using var image = new LispSession();
        // An impulse delayed by 120 samples at 48 kHz is a quarter cycle
        // late at 100 Hz. Inverting it gives +i. All three paths keep gain.
        await Check(image, """
            (let* ((m (make-array 121 :initial-element 0))
                   (a (copy-seq m)) (b (copy-seq m)) (s (copy-seq m)))
              (setf (aref m 0) 1 (aref a 120) 2 (aref b 0) 3
                    (aref s 0) 4 (aref s 120) 2)
              (let* ((site (room:site "X" :fit m a b s))
                     (p (room:plan :a '(-5/2 0 1) :b '(0 0 -1)))
                     (r (room:settings p))
                     (filtered (room:plan :cuts '((100 -6 4)))))
                (and (near (aref (room:predict site (room:plan)) 80) #c(4 -2))
                     (< (getf site :closure-db) -120)
                     (near (aref (room:predict site p) 80) 0)
                     (= 5/2 (getf r :main-ms)) (equal (getf r :sub1) '(0 0 1))
                     (near (aref (room:predict site filtered) 80)
                           (+ 1 (* #c(3 -2) (expt 10d0 -.3d0)))))))
            """);
        foreach (var form in new[] {
            "(room:plan :a '(15 0 1) :b '(-16 0 1))",
            "(room:plan :b '(0 1 1))", "(room:plan :a '(.01d0 0 1))",
            "(room:plan :cuts '((60 2 3)))", "(room:prepare nil)",
            "(room:site \"bad\" :fit #(1) #(1 2) #(1) #(3))"
        }) Assert.NotNull((await Ask(image, form)).Error);
    }

    [Fact]
    public async Task IndependentSumAndRepeatExposeFaultsWhileCheckPositionsStayOutOfFit()
    {
        using var image = new LispSession();
        await Check(image, """
            (let* ((train (room:site "centre" :fit #(1) #(2) #(1) #(2) #(1)))
                   (held (room:site "outside" :check #(15) #(12) #(8) #(35)))
                   (alone (room:prepare (list train))) (both (room:prepare (list held train)))
                   (p (room:fit alone :sections 1)))
              (and (near (getf train :closure-db) 0)
                   (near (getf train :repeat-db) -6.02059991328d0)
                   (equalp (getf both :target) (getf alone :target))
                   (near (- (aref (getf both :target) 0) (aref (getf both :target) 140)) 3)
                   (equalp p (room:fit both :sections 1))
                   (= 2 (length (room:report both p)))))
            """);
    }

    [Fact]
    public async Task RealWaveLayoutPreservesCommonTimeZeroAndLoadsOptionalRepeat()
    {
        using var image = new LispSession();
        var directory = Directory.CreateTempSubdirectory("Room [A] ");
        try
        {
            var set = directory.CreateSubdirectory("fit-centre-L");
            void Write(string name, float gain) => File.WriteAllBytes(Path.Combine(set.FullName, name + ".wav"),
                WaveInputTests.Wave(3, 32, BitConverter.GetBytes(gain)));
            Write("main", 0.25f);
            Write("sub1", 0.125f);
            Write("sub2", 0.125f);
            string folder = directory.FullName.Replace('\\', '/');
            Assert.NotNull((await Ask(image, $"(room:read-sites \"{folder}\")")).Error);
            Write("sum", .5f);
            Write("repeat", .25f);
            await Check(image, $$"""
                (let* ((sets (room:read-sites "{{folder}}")) (s (first sets)))
                  (and (= 1 (length sets)) (eq :fit (getf s :role))
                       (equal "fit-centre-L" (getf s :name))
                       (< (getf s :closure-db) -120)
                       (near (getf s :repeat-db) -6.02059991328d0)))
                """);
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task InteractionMaintainsSelectionAcrossMeasurementPlanAndOutputSheet()
    {
        using var image = new LispSession();
        var live = await Ask(image, "(bass-room)");
        static string Status(Reply result)
        {
            Assert.Null(result.Error);
            return Assert.Single(Assert.Single(result.View!.Children!, p => p.Kind == "inverse").Lines!);
        }
        async Task<string> Key(string key) =>
            Status(await image.Ask(new("event", Handle: live.Handle, Key: key)));
        Assert.Contains("SIM  PLAN", Status(live));
        Assert.Contains("5/5 REAR  TEST", await Key("UP"));
        Assert.Contains("69 Hz", await Key("RIGHT"));
        Assert.Contains("SUM  5/5 REAR", await Key("C"));
        Assert.Contains("PLAN  5/5 REAR", await Key("A"));
        Assert.Contains("69 Hz   S2", await Key("D2"));
        Assert.Contains("FLEX  5/5 REAR", await Key("P"));
    }
}
