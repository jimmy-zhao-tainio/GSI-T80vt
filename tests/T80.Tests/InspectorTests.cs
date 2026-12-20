using T80.Lisp;
using T80.Vi;
using Xunit;

namespace T80.Tests;

public sealed class InspectorTests
{
    private static InspectionData Files => new(["DirectoryName", "Name", "Length", "Other"],
    [
        [@"sD:\west", "sone.bin", "n42", "btrue"],
        [@"sD:\east", "stwo.bin", "n100", "bfalse"],
        [@"sD:\west", "sthree.bin", "n10", null],
        [@"sD:\east", "s#.(error \"reader\")\n```", "n5.125", "s"]
    ]);

    [Fact]
    public void GroupSumSortFilterDrillAndBackPreserveTheSelectedRecord()
    {
        using var image = new LispSession();
        using var result = image.Inspect(Files);
        var view = result.Inspector!;
        var m = view.Model;
        view.Key("G");
        Assert.Equal(2, m.Entries.Length);
        Assert.Equal(2, m.Entries[0].Count);
        view.Key("A");
        Assert.Equal("Length", m.Plan.Sum);
        Assert.Equal(157.125m, m.Total);
        Assert.Equal(105.125m, m.Entries[0].Weight);
        Assert.Equal(1, m.Selected);
        view.Key("T");
        Assert.Equal([105.125m, 52m], m.Weights);
        Assert.Equal(@"D:\west", m.Labels[m.Rank]);
        view.Key("S");
        Assert.Equal(0, m.Selected);
        Assert.Equal(1, m.Rank);
        view.Key("ENTER");
        Assert.Equal(2, m.Count);
        Assert.Equal(52m, m.Total);
        Assert.Equal("one.bin", m.Entries[0].Label);
        view.Key("DOWN");
        view.Key("ENTER");
        Assert.True(m.Plan.Detail);
        Assert.Equal("sthree.bin", m.Row[1]);
        view.Key("BACK");
        view.Key("BACK");
        Assert.Equal(3, m.Plan.Row);
        Assert.Equal(@"D:\west", m.Entries[m.Selected].Label);
        view.Key("F");
        foreach (char c in "east") view.Type(c);
        Assert.Single(m.Entries);
        Assert.Equal(2, m.Count);
        view.Key("ESCAPE");
        Assert.Equal(3, m.Plan.Row);
        Assert.Equal(4, m.Count);
        view.Key("T");
        view.Key("G");
        Assert.Equal(3, m.Plan.Row);
        Assert.Equal(4, m.Entries.Length);
    }

    [Fact]
    public void MapHitAndListPointToTheSameRowsAtNonzeroOffsets()
    {
        using var image = new LispSession();
        using var result = image.Inspect(Files);
        using var surface = new VgaSurface(new Size(1080, 592), 1);
        var view = result.Inspector!;
        var area = new Rectangle(24, 16, 1024, 528);
        view.Key("G");
        view.Key("A");
        view.Key("T");
        result.Draw(surface, area);
        view.Key("CLICK", new(42, 44));
        Assert.Equal(0, view.Model.Selected);
        view.Key("DOUBLE", new(900, 16 + 32));
        Assert.Equal(@"D:\west", view.Model.GroupKey);
        view.Key("T");
        result.Draw(surface, new(40, 35, 8, 16));
        result.Draw(surface, new(0, 0, 240, 160));
        view.Key("ENTER");
        result.Draw(surface, area);
        Assert.True(view.Model.Plan.Detail);
    }

    [Fact]
    public void NumericSortAndGroupingDistinguishNullEmptyAndTypedValues()
    {
        InspectionData data = new(["Key", "Size"], [[null, "n10"], ["s", "n2"], ["n1", "n-1"], ["s1", null]]);
        var m = new Inspection(data, new("test", Group: "Key", Sum: "Size", Map: true));
        Assert.Equal(4, m.Entries.Length);
        Assert.Equal(11, m.Total);
        Assert.Equal([10m, 2m, 0m, 0m], m.Weights);
        m.ToggleGroup();
        m.SelectField(1);
        m.Sort();
        Assert.Equal([0, 1, 2, 3], m.Entries.Select(e => e.Index).ToArray());
        m.Sort();
        Assert.Equal([3, 2, 1, 0], m.Entries.Select(e => e.Index).ToArray());
        Assert.Throws<InvalidDataException>(() => new Inspection(data, new("", Sum: "Key")));
        var typed = new Inspection(new(["Key"], [["n1.0"], ["n1"], ["s1"]]), new("test", Group: "Key"));
        Assert.Equal(2, typed.Entries.Length);
        typed.Enter();
        Assert.Equal(2, typed.Count);
    }

    [Fact]
    public async Task RecipesExecuteAsLispAndThePortableDocumentWorksInAFreshImage()
    {
        using var image = new LispSession();
        using var source = image.Inspect(Files);
        var view = source.Inspector!;
        foreach (string key in new[] { "G", "A", "T", "HOME", "ENTER", "DOWN" }) view.Key(key);
        var model = view.Model;
        var recipe = model.Recipe(false);
        var replay = await image.Ask(new("eval", recipe));
        Assert.Null(replay.Error);
        using var result = new Result(image, image.Generation, replay, recipe);
        Assert.Equal(model.Plan, result.Inspector!.Model.Plan);
        string form = $"(reduce #'+ (data-column (capture \"{model.Plan.Capture}\") \"Length\"))";
        var check = await image.Ask(new("eval", $"(let ((n {form})) (if (and (rationalp n) (= n 1257/8)) 1 0))"));
        Assert.Null(check.Error);
        Assert.Equal("1", check.Value);
        using var fresh = new LispSession();
        using var vi = new ViDesk(fresh, () => { });
        Assert.True(vi.OpenRecipe(view, true, Path.GetTempPath()));
        var doc = vi.Panes.Current.Document;
        string md = doc.Text.ToString();
        Assert.DoesNotContain(model.Plan.Capture, md);
        Assert.True(doc.Dirty);
        vi.Key(Keys.F5);
        await vi.Pending.WaitAsync(TimeSpan.FromSeconds(45));
        Assert.Null(vi.Message);
        var fence = MarkdownPage.FenceAt(md, 0)!;
        var copy = doc.Cell(fence)!.Inspector!.Model;
        Assert.Equal(model.Plan with { Capture = copy.Plan.Capture }, copy.Plan);
        Assert.Equal(model.Data.Columns, copy.Data.Columns);
        Assert.Equal(model.Data.Rows, copy.Data.Rows);
        Assert.Equal(105.125m, copy.Total);
    }
}
