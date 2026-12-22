using T80.Lisp;
using Xunit;

namespace T80.Tests;

public sealed class RoomArrayTests
{
    private static Task<Reply> Ask(LispSession image, string form) =>
        image.Ask(new("eval", form)).WaitAsync(TimeSpan.FromSeconds(90));

    private static async Task Check(LispSession image, string expression)
    {
        Reply result = await Ask(image, $$"""
            (flet ((near (x y) (< (abs (- x y)) 1d-7)))
              (if {{expression}} 1 0))
            """);
        Assert.Null(result.Error);
        Assert.Equal("1", result.Value);
    }

    [Fact]
    public async Task SingleAndSixSubSumsRetainPhaseAndTimingOnTheLastOutput()
    {
        using var image = new LispSession();
        // 2.5 ms at 100 Hz is one quarter cycle. The last output also inverts.
        await Check(image, """
            (let* ((s (room:site-set "Six" :fit #(1) '(#(1) #(2) #(3) #(4) #(5) #(6)) #(22)))
                   (one (room:site-set "One" :fit #(2) '(#(-1)) #(1)))
                   (p (room:plan :subs '((0 0 1) (0 0 1) (0 0 1) (0 0 1) (0 0 1) (5/2 0 -1))))
                   (q (room:plan :subs '((0 0 1))))
                   (loss (room:cancellation one q)))
              (and (< (getf s :closure-db) -120)
                   (near (aref (room:predict s p) 80) #c(16 6))
                   (near (aref (room:predict one q) 80) 1)
                   (near (aref (getf loss :subs) 80) 0)
                   (near (aref (getf loss :cross) 80) 9.5424250944d0)
                   (equal (sixth (getf (room:settings p) :subs)) '(5/2 0 -1))
                   (not (ignore-errors (room:predict one p)))
                   (not (ignore-errors (room:predict s q)))
                   (not (ignore-errors (room:prepare (list one s))))))
            """);
        foreach (var form in new[] {
            "(room:plan :subs nil)", "(room:plan :subs '((0 0 1)) :a '(0 0 1))",
            "(room:plan :subs '((0 0 1) (0 0 1) (0 1 1)))",
            "(room:plan :subs '((0 0 1) (20 0 1) (-11 0 1)))",
            "(room:site-set \"empty\" :fit #(1) nil #(1))"
        }) Assert.NotNull((await Ask(image, form)).Error);
    }

    [Fact]
    public async Task ReaderRejectsMissingIntermediateOrConfiguredSubAndUnequalSets()
    {
        using var image = new LispSession();
        var directory = Directory.CreateTempSubdirectory("Room Array ");
        try
        {
            string root = directory.FullName.Replace('\\', '/');
            var set = directory.CreateSubdirectory("fit-M1-L");
            void Write(DirectoryInfo dir, string name, float gain) =>
                File.WriteAllBytes(Path.Combine(dir.FullName, name + ".wav"),
                    WaveInputTests.Wave(3, 32, BitConverter.GetBytes(gain)));
            string read = $"(room:read-sites \"{root}\")";
            Write(set, "main", .25f);
            Write(set, "sub1", .125f);
            Write(set, "sum", .75f);
            await Check(image, $"(= (length (getf (first {read}) :subs)) 1)");
            Write(set, "sub3", .125f);
            Assert.NotNull((await Ask(image, read)).Error);
            Write(set, "sub2", .125f);
            string config = Path.Combine(root, "room.txt");
            File.WriteAllText(config, "T80 ROOM 2\nrender\ncapture\n\n2\n4\n");
            Assert.NotNull((await Ask(image, read)).Error);
            Write(set, "sub4", .125f);
            await Check(image, $"(< (getf (first {read}) :closure-db) -120)");
            // The Windows editor may have rewritten a saved setup with CRLF.
            File.WriteAllText(config, "T80 ROOM 3\r\nBASS\r\nLR24\r\n80\r\nLR24\r\n80\r\nLOCK\r\n" +
                "80\r\n160\r\n20\r\nSUMMATION\r\n3\r\nrender\r\ncapture\r\n\r\n2\r\n4\r\n");
            await Check(image, $"(eq :summation (getf (first (room:project-design \"{root}\")) :focus))");
            await Check(image, $"(< (getf (first {read}) :closure-db) -120)");
            File.Delete(config);
            var held = directory.CreateSubdirectory("check-M2-L");
            Write(held, "main", .25f);
            Write(held, "sub1", .25f);
            Write(held, "sum", .5f);
            Assert.NotNull((await Ask(image, read)).Error);
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public async Task FourOutputFitIncludesTheLastPathAndIgnoresHeldOutMeasurements()
    {
        using var image = new LispSession();
        // The target pressure 10 is attainable only with all four outputs
        // contributing at full level, the last with its sign reversed.
        await Check(image, """
            (let* ((s (room:site-set "Seat" :fit #(2) '(#(1) #(1) #(2) #(-4)) #(2)))
                   (held (room:site-set "Test" :check #(2) '(#(1) #(1) #(2) #(4)) #(10)))
                   (lab (room:prepare (list held s) :rise 0 :reference-db 20))
                   (p (room:fit lab :sections 0))
                   (rows (room:report lab p)))
              (and (near (getf (second rows) :trial-rms) 0)
                   (> (getf (first rows) :trial-rms) 10)
                   (equalp (getf (room:settings p) :subs)
                           '((0 0 1) (0 0 1) (0 0 1) (0 0 -1)))
                   (near (getf (room:cancellation s p) :mean-db) 0)))
            """);
    }

    [Fact]
    public async Task PathsAndSettingsExposeEachOutputAndManualControlsStayOnTheirOwnLeg()
    {
        using var image = new LispSession();
        var live = await Ask(image, """
            (let* ((subs '(#(1) #(2) #(3) #(4) #(5) #(6)))
                   (s (room:site-set "fit-M1-L" :fit #(1) subs #(22)))
                   (r (room:site-set "fit-M1-R" :fit #(2) subs #(23)))
                   (lab (room:prepare (list s r)))
                   (p (room::flat-plan 6))
                   (curves (room::path-series lab s p (getf s :sum) (room:predict s p))))
              (assert (= 8 (length (first curves))))
              (assert (= 7 (length (second curves))))
              (room:display lab))
            """);
        Assert.Null(live.Error);
        async Task<Reply> Step(string key, int x = 0, int y = 0)
        {
            Reply reply = await image.Ask(new("event", Handle: live.Handle, Key: key, X: x, Y: y, Part: "room"));
            Assert.Null(reply.Error);
            return reply;
        }
        static string Status(Reply reply) =>
            Assert.Single(Assert.Single(reply.View!.Children!, p => p.Kind == "inverse").Lines!);
        Assert.Contains("PATHS", Status(await Step("F")));
        Assert.Contains("S6", Status(await Step("CLICK", 1050, 141)));
        await Step("I");
        await Step("H");
        await Step("PAGEUP");
        await Step("D4");
        Assert.Contains("S4", Status(await Step("DOWN")));
        var sheet = await Step("P");
        var lines = sheet.View!.Children![0].Children![0].Lines!;
        Assert.Contains(lines, line => line.Contains("SUB 6") && line.Contains("0.10 ms -1 dB -"));
        Assert.Contains(lines, line => line.Contains("SUB 4") && line.Contains("0.00 ms 0 dB +"));
        Assert.Equal(6, lines.Count(line => line.Contains("SUB ") && line.Contains(" ms ")));
        await Step("P");
        Assert.Contains("CANCEL", Status(await Step("V")));
        Assert.Contains("S4", Status(await Step("R")));
    }
}
