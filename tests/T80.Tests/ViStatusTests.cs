using T80.Vi;
using T80.Lisp;
using Xunit;

namespace T80.Tests;

public sealed class ViStatusTests : IDisposable
{
    private readonly LispSession image = new();
    private readonly ViDesk vi;
    private ViPane Pane => vi.Panes.Current;

    public ViStatusTests()
    {
        vi = new ViDesk(image, () => { });
        vi.Open();
    }

    private void Feed(string input)
    {
        foreach (char ch in input)
            if (ch == '\n') vi.Key(Keys.Enter);
            else if (ch == '\e') vi.Key(Keys.Escape);
            else vi.Type(ch);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void AStableRowForStatusPromptsAndMessagesAcrossSplits(int scale)
    {
        int w = 8 * scale, h = 16 * scale;
        using var font = new VgaSurface(new Size(111 * w, 10 * h), scale);
        var area = new Rectangle(Point.Empty, font.Size);
        using var bitmap = new Bitmap(area.Width, area.Height);
        using var g = Graphics.FromImage(bitmap);
        void Draw()
        {
            font.Clear();
            vi.Draw(font, area, true);
            font.Present(g);
        }
        Draw();
        Assert.Equal(9, Pane.Rows);
        Assert.Equal(9 * h, Pane.Bounds.Bottom);
        Feed(":vsplit\n");
        Draw();
        var left = vi.Panes.All[0];
        var right = Pane;
        Assert.Equal(9, right.Rows);
        Assert.Equal(9, left.Rows);
        int Ink(ViPane p) => bitmap.GetPixel(p.Bounds.Right - 1, p.Bounds.Bottom).ToArgb();
        Assert.Equal(VgaSurface.White, Ink(right));
        Assert.Equal(VgaSurface.Dim, Ink(left));
        vi.Key(Keys.Control | Keys.W);
        Feed("h");
        Draw();
        Assert.Equal(VgaSurface.White, Ink(left));
        Assert.Equal(VgaSurface.Dim, Ink(right));
        vi.Pick(new Point(right.Bounds.X + 2 * w, right.Bounds.Bottom + h / 2));
        Assert.Same(right, Pane);
        Assert.Equal(0, Pane.Caret);
        Feed(":bogus");
        Draw();
        Assert.Equal(9, Pane.Rows);
        Assert.Equal(VgaSurface.Black, Ink(right));
        Feed("\n");
        Draw();
        Assert.Contains("Unknown", vi.Message);
        Assert.Equal(9, Pane.Rows);
        Feed("\e:set nostatusline\n");
        Draw();
        Assert.Equal(10, Pane.Rows);
        Feed(":set statusline\n");
        Draw();
        Assert.Equal(9, Pane.Rows);
    }

    [Fact]
    public void TheBarShowsModeDirtyFileLispStatusAndLogicalPosition()
    {
        Feed("ione\n");
        vi.Key(Keys.Tab);
        Feed("word");
        Pane.Document.Status = "TODO 2/5";
        using var font = new VgaSurface(new Size(80 * 8, 8 * 16), 1);
        using var actual = new Bitmap(640, 128);
        using var expected = new Bitmap(640, 128);
        font.Clear();
        vi.Draw(font, new(Point.Empty, font.Size), true);
        using (var g = Graphics.FromImage(actual)) font.Present(g);
        font.Clear();
        int y = 112;
        font.Fill(new Rectangle(0, y, 640, 16), VgaSurface.White);
        font.Fill(new Rectangle(8, y, 64, 16), VgaSurface.Black);
        font.Print("INSERT", 16, y, 48, VgaSurface.White);
        font.Print("+ [scratch]", 80, y, 200, VgaSurface.Black, VgaSurface.White);
        const string fields = "TODO 2/5  2:13  100% ";
        font.Print(fields, 640 - fields.Length * 8, y, 640, VgaSurface.Black, VgaSurface.White);
        using (var g = Graphics.FromImage(expected)) font.Present(g);
        for (int row = y; row < 128; row++)
            for (int x = 0; x < 640; x++)
                Assert.Equal(expected.GetPixel(x, row), actual.GetPixel(x, row));
    }

    [Fact]
    public void HorizontalSplitsKeepAtLeastOneTextRowEvenInTinyWindows()
    {
        Feed(":split\n");
        using var font = new VgaSurface(new Size(640, 320), 1);
        for (int rows = 1; rows <= 14; rows++)
        {
            font.Clear();
            vi.Draw(font, new(0, 0, 640, rows * 16), true);
            Assert.InRange(Pane.Rows, 1, rows);
            Assert.False(Pane.Bounds.IsEmpty);
            if (rows == 13)
                Assert.All(vi.Panes.All, pane => Assert.Equal(5, pane.Rows));
        }
    }

    public void Dispose()
    {
        vi.Dispose();
        image.Dispose();
    }
}
