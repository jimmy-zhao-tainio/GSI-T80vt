using T80.Analysis;
using T80.Correlation;
using T80.Lisp;
using T80.Vi;
using Xunit;

namespace T80.Tests;

public sealed class ObservationFieldTests
{
    [Fact]
    public async Task FlowFromLispOpensGuardAndContinuationAndRestoresSelection()
    {
        var dir = Directory.CreateTempSubdirectory("flow ");
        try
        {
            string file = Path.Combine(dir.FullName, "Pair.cs");
            File.WriteAllText(file, """
                class Pair {
                    bool Read(int a, int b, out int x) { x = 0; return false; }
                    int Visit(int key, int fallback) {
                        if (Read(key, fallback, out var item)) return item;
                        return key + fallback;
                    }
                    void Batch(int[] values) {
                        int n = 0;
                        foreach(var value in values)
                            n += value;
                    }
                    void Two(int[] values) {
                        int n = 0;
                        int m = 1;
                        foreach(var value in values)
                            n += m * value;
                    }
                    int Solo(int id) {
                        if (Read(id, 0, out var item)) return item;
                        return id;
                    }
                }
                """);
            using var image = new LispSession();
            using var vi = new ViDesk(image, () => { });
            vi.Open(file);
            async Task Ex(string command)
            {
                foreach (char c in ":" + command) vi.Type(c);
                vi.Key(Keys.Enter);
                await vi.Pending.WaitAsync(TimeSpan.FromSeconds(60));
            }
            await Ex("runtime vi-flow");
            await Ex("fork .");
            var view = Assert.IsType<ObservationField>(vi.Field);
            Assert.Equal("Visit", view.Selected);
            Assert.Contains("SANKEY", view.Describe());
            using var font = new VgaSurface(new Size(1000, 496), 1);
            var area = new Rectangle(0, 0, 1000, 496);
            view.Draw(font, area, null);
            var original = view.Targets();
            vi.Type(']');
            vi.Type('+');
            var camera = view.Camera;
            vi.Type('v');
            Assert.False(view.Chart);
            view.Draw(font, area, null);
            vi.Type('v');
            Assert.True(view.Chart);
            Assert.Same(camera, view.Camera);
            Assert.Equal(2, view.Camera.Zoom);
            Assert.Equal(3, view.GainDb);
            Assert.Equal(original, view.Targets());
            vi.Type('j');
            Assert.Equal("Solo", view.Selected);
            Assert.False(view.HasPlot);
            Assert.Equal((19, 20), (view.Targets().First!.Line, view.Targets().Second!.Line));
            vi.Type('k');
            Assert.True(view.Chart);
            Assert.Equal(original, view.Targets());
            vi.Key(Keys.Enter);
            Assert.Equal([4, 5], vi.Panes.All.Select(p => p.Document.Text.LineAt(p.Caret) + 1));
            await Ex("corr");
            Assert.Same(view, vi.Field);
            vi.Type('q');
            await Ex("carry . | 1 | 0");
            var carry = Assert.IsType<ObservationField>(vi.Field);
            Assert.Equal("Batch", carry.Selected);
            Assert.False(carry.HasPlot);
            Assert.DoesNotContain("dB", carry.Describe());
            font.Clear();
            carry.Draw(font, area, null);
            Assert.Equal((9, 10), (carry.Targets().First!.Line, carry.Targets().Second!.Line));
            using var bitmap = new Bitmap(1000, 496);
            using (var g = Graphics.FromImage(bitmap)) font.Present(g);
            // Both neighbouring sites share one excerpt. Check the right edge
            // beyond the text for one header and two adjacent inverse lines.
            var papers = Enumerable.Range(3, 26).Select(row => bitmap.GetPixel(998, row * 16).ToArgb()).ToList();
            Assert.Single(papers, c => c == VgaSurface.Dim);
            Assert.Equal(2, papers.Count(c => c == VgaSurface.White));
            Assert.Equal(1, papers.LastIndexOf(VgaSurface.White) - papers.IndexOf(VgaSurface.White));
            vi.Type('v');
            Assert.False(carry.Chart);
            vi.Type('j');
            Assert.Equal("Two", carry.Selected);
            Assert.Contains("RIBBON", carry.Describe());
            carry.Draw(font, area, null);
            // The first ribbon links the declaration to its use.
            Assert.True(carry.Press(new Point(264, 201)));
            carry.Release();
            var picked = carry.Targets();
            Assert.Equal(13, picked.First!.Line);
            Assert.Equal(16, picked.Second!.Line);
            vi.Type('v');
            carry.Draw(font, area, null);
            Assert.Equal(picked, carry.Targets());
            vi.Type('v');
            carry.Draw(font, new(0, 0, 320, 160), null);
            Assert.Equal(picked, carry.Targets());
            vi.Key(Keys.Enter);
            Assert.Equal([13, 16], vi.Panes.All.Select(p => p.Document.Text.LineAt(p.Caret) + 1));
            await Ex("fork . | 3");
            Assert.False(vi.Correlating);
            Assert.Contains("1 file", vi.Message);
        }
        finally { dir.Delete(true); }
    }

    [Fact]
    public async Task PairTracksLiteralTrialsAndReturnsToTheSameReading()
    {
        var dir = Directory.CreateTempSubdirectory("pair ");
        try
        {
            string file = Path.Combine(dir.FullName, "two paths.tsv");
            File.WriteAllText(file, "family\tinput\tA\tB\n" +
                "one\tfirst\tsame\tsame\nTwo\tother\t\t\n" +
                "one\tcase\ta\tA\none\tempty\t\t \n");
            using var image = new LispSession();
            using var vi = new ViDesk(image, () => { });
            vi.Open(file);
            async Task Ex(string command)
            {
                foreach (char c in ":" + command) vi.Type(c);
                vi.Key(Keys.Enter);
                await vi.Pending.WaitAsync(TimeSpan.FromSeconds(60));
            }
            await Ex("runtime vi-flow");
            await Ex("pair two paths.tsv");
            var view = Assert.IsType<ObservationField>(vi.Field);
            Assert.Contains("PAIR   one   2/3   2 DIFFER", view.Describe());
            Assert.Equal("case", view.Selected);
            using var font = new VgaSurface(new Size(900, 496), 1);
            var area = new Rectangle(0, 0, 900, 496);
            view.Draw(font, area, null);
            using var bitmap = new Bitmap(900, 496);
            using (var g = Graphics.FromImage(bitmap)) font.Present(g);
            Assert.Equal(VgaSurface.White, bitmap.GetPixel(0, 481).ToArgb());
            Assert.True(view.Move(new Point(41, 56)));
            Assert.Equal("first", view.Selected);
            vi.Key(Keys.Right);
            Assert.Contains("Two   1/1   0 DIFFER", view.Describe());
            view.Draw(font, area, null);
            vi.Type(' ');
            Assert.Equal("other", view.Selected);
            vi.Key(Keys.Left);
            vi.Type(' ');
            Assert.Equal("empty", view.Selected);
            Assert.Equal("one\tempty\t\t ", view.Targets().First?.Text);
            vi.Type('N');
            Assert.Equal("case", view.Selected);
            vi.Key(Keys.Tab);
            Assert.Equal("empty", view.Selected);
            vi.Key(Keys.Shift | Keys.Tab);
            Assert.Equal("case", view.Selected);
            vi.Type(']');
            vi.Key(Keys.Enter);
            Assert.Equal(4, vi.Panes.Current.Document.Text.LineAt(vi.Panes.Current.Caret) + 1);
            await Ex("corr");
            Assert.Same(view, vi.Field);
            Assert.Equal("case", view.Selected);
            Assert.Contains("2 DISTINCT MISMATCHES", view.Describe());
            Assert.Equal(4, view.Targets().First!.Line);
        }
        finally { dir.Delete(true); }
    }

    private static ObservationField Synthetic()
    {
        const string file = "unloaded.cs";
        Evidence At(int line) => new(file, line, "text");
        Cell Cell(params int[] lines) => new("present", lines.Select(At).ToArray());
        var report = new Report("procedures", ["A", "B"],
        [
            new("One", [Cell(1, 2), Cell(3)]),
            new("Two", [new("absent", []), Cell(4)]),
            new("Three", [Cell(1), Cell(3)]),
            new("None", [new("absent", []), new("absent", [])])
        ], [], 4);
        return new(new FieldReport(report, [
            new(file, 1, "X();"), new(file, 2, "Y();"),
            new(file, 3, "Z();"), new(file, 4, "Y(1);")]));
    }

    [Fact]
    public void SharedNamesDoNotInventLinksAndTheFullWidthListKeepsBothSourceTargets()
    {
        var chart = Synthetic();
        Assert.Equal(4, chart.PointCount);
        Assert.Equal(0, chart.Connections);
        Assert.False(chart.HasPlot);
        Assert.Equal("Two", chart.Selected);
        Assert.Null(chart.Targets().Second);
        using var font = new VgaSurface(new Size(1000, 496), 1);
        chart.Draw(font, new(0, 0, 1000, 496), null);
        Assert.True(chart.Press(new Point(0, 22)));
        Assert.Equal("One", chart.Selected);
        Assert.Equal((1, 3), (chart.Targets().First!.Line, chart.Targets().Second!.Line));
        chart.Key("<Tab>");
        Assert.Equal((1, 3), (chart.Targets().First!.Line, chart.Targets().Second!.Line));
        chart.Key("<Right>");
        Assert.Equal((3, 2), (chart.Targets().First!.Line, chart.Targets().Second!.Line));
        chart.Key("N");
        Assert.Equal("None", chart.Selected);
        Assert.Null(chart.Targets().First);
        chart.Draw(font, new(0, 0, 1000, 496), null);
        Assert.False(chart.Move(new Point(100, 100)));
        Assert.Null(chart.Targets().First);
        chart.Scroll(new Point(100, 100), false, -300);
        chart.Key("]");
        chart.Key("+");
        Assert.Equal(0, chart.GainDb);
        Assert.Equal(1, chart.Camera.Zoom);
        chart.Key("<Home>");
        Assert.Equal("One", chart.Selected);
        chart.Key("<End>");
        Assert.Equal("None", chart.Selected);
        chart.Draw(font, new(0, 0, 640, 480), null);
        chart.Key("0");
        Assert.Equal(1, chart.Camera.Zoom);
        chart.Draw(font, new(0, 0, 128, 80), null);
    }

    [Fact]
    public void DecisionSpansKeepThePairCameraAndGainOnTab()
    {
        const string file = "decisions.cs";
        var lines = new FieldLine[] {
            new(file, 3, "if (x)"), new(file, 7, "  if (x)"),
            new(file, 9, "if (y)")
        };
        var sites = lines.Select(line => new Evidence(file, line.Line, line.Text)).ToArray();
        var report = new Report("duplicates", [file], [new("Condition", [new("present", sites)])], [], 1);
        var chart = new ObservationField(new(report, lines));
        using var font = new VgaSurface(new Size(900, 496), 1);
        chart.Key("<Right>");
        chart.Key("]");
        chart.Draw(font, new(0, 0, 900, 496), null);
        Assert.StartsWith("SPAN ", chart.Describe());
        Assert.Equal(3, chart.Connections);
        chart.Key("+");
        var camera = (chart.Camera.Left, chart.Camera.Top, chart.Camera.Zoom);
        chart.Key("<Tab>");
        chart.Draw(font, new(0, 0, 900, 496), null);
        Assert.StartsWith("SPAN ", chart.Describe());
        Assert.Equal(camera, (chart.Camera.Left, chart.Camera.Top, chart.Camera.Zoom));
        Assert.Equal(3, chart.GainDb);
        Assert.Equal((7, 9), (chart.Targets().First!.Line, chart.Targets().Second!.Line));
        chart.Key("<Left>");
        Assert.Equal((3, 7), (chart.Targets().First!.Line, chart.Targets().Second!.Line));
    }

    [Fact]
    public void WithoutAnObservationThereAreNoDecorativeEdges()
    {
        var report = new Report("contracts", ["A", "B"],
            [new("Term", [new("absent", []), new("unknown", [], Partial: true)])], [], 1);
        var chart = new ObservationField(new(report, []));
        using var font = new VgaSurface(new Size(900, 496), 1);
        font.Clear();
        chart.Draw(font, new(0, 0, 900, 496), null);
        Assert.Contains("PARTIAL", chart.Describe());
        Assert.False(chart.Move(new Point(40, 100)));
        Assert.Equal(0, chart.Connections);
        using var image = new Bitmap(900, 496);
        using (var g = Graphics.FromImage(image)) font.Present(g);
        Assert.Equal(VgaSurface.White, image.GetPixel(380, 20).ToArgb());
        for (int y = 32; y < 480; y += 7)
        for (int x = 0; x < 900; x += 7)
            Assert.Equal(VgaSurface.Black, image.GetPixel(x, y).ToArgb());
        Assert.Equal(VgaSurface.White, image.GetPixel(0, 481).ToArgb());
    }

    [Fact]
    public async Task MovingTheCaretDuringF5KeepsTheGraphAndPreservesTheNewPosition()
    {
        using var sample = new PlotSample();
        var vi = sample.Vi;
        using var font = new VgaSurface(new Size(900, 496), 1);
        vi.Draw(font, new(0, 0, 900, 496), true);
        var pane = vi.Panes.Current;
        for (int attempt = 0; attempt < 2; attempt++)
        {
            int before = pane.Caret;
            vi.Key(Keys.F5);
            Assert.True(vi.StatusAnimating);
            if (attempt == 0) vi.Key(Keys.Down);
            else
            {
                vi.Pick(new Point(pane.Bounds.Left + 20, pane.Bounds.Top + 4));
                vi.ReleaseSelection();
            }
            int moved = pane.Caret;
            Assert.NotEqual(before, moved);
            await vi.Pending.WaitAsync(TimeSpan.FromSeconds(60));
            Assert.False(vi.StatusAnimating);
            Assert.Equal("Validate", vi.Field?.Selected);
            vi.Type('q');
            Assert.Equal(moved, pane.Caret);
            Assert.False(vi.Dirty);
        }
    }

    [Fact]
    public async Task AFinishedGraphWaitsForRecallWhileTypingOrSelecting()
    {
        using var sample = new PlotSample();
        var vi = sample.Vi;
        vi.Key(Keys.F5);
        vi.Type('i');
        vi.Type('x');
        await vi.Pending.WaitAsync(TimeSpan.FromSeconds(60));
        Assert.False(vi.Correlating);
        Assert.True(vi.Inserting);
        vi.Type('y');
        vi.Key(Keys.Escape);
        Assert.StartsWith("xy", vi.Panes.Current.Document.Text.ToString());
        sample.Ex("corr");
        Assert.Equal("Validate", vi.Field?.Selected);
        vi.Type('q');
        vi.Type('u');
        sample.Ex("corrstop");
        vi.Key(Keys.F5);
        vi.Type('v');
        vi.Key(Keys.Right);
        await vi.Pending.WaitAsync(TimeSpan.FromSeconds(60));
        Assert.False(vi.Correlating);
        vi.Key(Keys.Escape);
        sample.Ex("corr");
        Assert.Equal("Validate", vi.Field?.Selected);
    }

    [Fact]
    public async Task AStoppedPlotOrStaleEditorTransactionDoesNotReplaceTheGraph()
    {
        using var sample = new PlotSample();
        var vi = sample.Vi;
        vi.Key(Keys.F5);
        sample.Ex("corrstop");
        await vi.Pending.WaitAsync(TimeSpan.FromSeconds(60));
        Assert.False(vi.Correlating);
        sample.Ex("corr");
        Assert.Null(vi.Field);
        sample.Ex("corrstop");
        vi.Type('G');
        vi.Type('A');
        vi.Paste("\n(vi-insert \"stale\")");
        vi.Key(Keys.Escape);
        string before = vi.Panes.Current.Document.Text.ToString();
        vi.Key(Keys.F5);
        vi.Key(Keys.Up);
        await vi.Pending.WaitAsync(TimeSpan.FromSeconds(60));
        Assert.Equal(before, vi.Panes.Current.Document.Text.ToString());
        Assert.False(vi.Correlating);
        sample.Ex("corr");
        Assert.Null(vi.Field);
    }

    private sealed class PlotSample : IDisposable
    {
        private readonly DirectoryInfo root = Directory.CreateTempSubdirectory("t80-f5-");
        private readonly LispSession image = new();
        internal ViDesk Vi { get; }

        internal PlotSample()
        {
            const string text = "class B {\n    void Two() {\n        Validate(item);\n    }\n}\n";
            File.WriteAllText(Path.Combine(root.FullName, "A.cs"), text.Replace("Two", "One"));
            File.WriteAllText(Path.Combine(root.FullName, "B.cs"), text);
            var path = Path.Combine(root.FullName, "plot.lisp");
            File.WriteAllText(path, "(sleep 0.1)\n(asymmetry \"A.cs\" \"One\" \"Two\" :against \"B.cs\")\n(vi-findings)");
            Vi = new ViDesk(image, () => { });
            Vi.Open(path);
        }

        internal void Ex(string command)
        {
            foreach (char c in ":" + command) Vi.Type(c);
            Vi.Key(Keys.Enter);
        }

        public void Dispose()
        {
            Vi.Dispose();
            image.Dispose();
            root.Delete(true);
        }
    }

    [Fact]
    public async Task VisitsUseBothFrozenLinesAndRefuseStaleDiskWithoutDisturbingUnsavedWork()
    {
        var dir = Directory.CreateTempSubdirectory("field ");
        try
        {
            string left = Path.Combine(dir.FullName, "A.cs"), right = Path.Combine(dir.FullName, "B.cs");
            const string text = "class B {\n    void Two() {\n        Validate(item);\n    }\n}\n";
            File.WriteAllText(left, text.Replace("Two", "One"));
            File.WriteAllText(right, text);
            using var image = new LispSession();
            using var vi = new ViDesk(image, () => { });
            vi.Open(directory: dir.FullName);
            async Task Ex(string command)
            {
                foreach (char c in ":" + command) vi.Type(c);
                vi.Key(Keys.Enter);
                await vi.Pending.WaitAsync(TimeSpan.FromSeconds(60));
            }
            vi.Type('i');
            vi.Paste("work");
            vi.Key(Keys.Escape);
            await Ex("eval (asymmetry \"A.cs\" \"One\" \"Two\" :against \"B.cs\") (vi-findings)");
            var view = Assert.IsType<ObservationField>(vi.Field);
            Assert.Equal("Validate", view.Selected);
            File.WriteAllText(right, text.Replace("Validate", "Save"));
            vi.Key(Keys.Enter);
            Assert.Contains("Source changed", vi.Message);
            Assert.Single(vi.Panes.All);
            Assert.Same(view, vi.Field);
            File.WriteAllText(right, text);
            vi.Key(Keys.Enter);
            Assert.False(vi.Correlating);
            Assert.Equal(3, vi.Panes.All.Count);
            Assert.Equal("work", vi.Panes.All[0].Document.Text.ToString());
            Assert.Equal([left, right], vi.Panes.All.Skip(1).Select(p => p.Document.Path));
            Assert.All(vi.Panes.All.Skip(1), pane => Assert.Equal(2, pane.Document.Text.LineAt(pane.Caret)));
            await Ex("corr");
            Assert.Same(view, vi.Field);
            vi.Type('q');
            await Ex("eval (vi-findings)");
            Assert.False(vi.Correlating);
            Assert.Contains("this invocation", vi.Message);
        }
        finally { dir.Delete(true); }
    }
}
