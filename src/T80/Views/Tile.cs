using T80.Stl;
using T80.Study;

namespace T80.Views;

// Each occurrence in the transcript has its own camera, even for the same file.
internal sealed class Tile(string path, string? address = null) : IDisposable
{
    private static readonly SemaphoreSlim Decoders = new(2);
    private StlView? model;
    private ImageView? image;
    private TextViewport? text;
    private MarkdownPreview? markdown;
    private bool wrap;
    private bool disposed;
    internal int? TriangleCount => model?.TriangleCount;
    internal bool Zooming => image?.Animating == true;
    internal bool IsImage => image != null;
    internal bool IsModel => model != null;
    internal OperatorView? Operator { get; private set; }
    internal Lisp.Result? Result { get; init; }
    internal bool Loaded => image != null || model != null || text != null || Operator != null || Result != null;
    internal int? ImageHeight => image?.NaturalHeight;
    internal int? TextRows => markdown?.PreferredRows ?? text?.LineCount ?? Result?.Rows;
    public bool IsText => text != null;
    internal bool CanRenderMarkdown => markdown != null;
    internal bool Markdown
    {
        get => markdown?.Rendered == true;
        set { if (markdown != null) markdown.Rendered = value; }
    }

    internal bool Wrap
    {
        get => wrap;
        set
        {
            wrap = value;
            if (text != null) text.Wrap = value;
        }
    }

    internal void BeginPress(bool doubleClick)
    {
        if (doubleClick) image?.DoubleClick();
        else image?.StopZoom();
    }

    internal async Task Load()
    {
        await Decoders.WaitAsync();
        try
        {
            if (disposed) return;
            var content = await Task.Run(() => Decode(path, address));
            if (disposed)
            {
                (content as IDisposable)?.Dispose();
                return;
            }
            switch (content)
            {
                case OperatorView workspace:
                    Operator = workspace;
                    break;
                case StlView mesh:
                    model = mesh;
                    break;
                case ImageView raster:
                    image = raster;
                    break;
                case MarkdownPreview preview:
                    markdown = preview;
                    text = preview.Raw;
                    text.Wrap = wrap;
                    break;
                case string[] lines:
                    markdown = null;
                    text = new TextViewport(lines) { Wrap = wrap };
                    break;
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
            or ArgumentException or Microsoft.Data.Sqlite.SqliteException
            or System.Runtime.InteropServices.ExternalException or OutOfMemoryException)
        {
            markdown = null;
            text = new TextViewport([$"{Path.GetFileName(path)}   {ex.Message}"]) { Wrap = wrap };
        }
        finally { Decoders.Release(); }
    }

    private static object Decode(string path, string? address)
    {
        string extension = Path.GetExtension(path).ToLowerInvariant();
        switch (extension)
        {
            case ".gsi": return new OperatorView(path, address);
            case ".stl": return StlView.Load(path);
            case ".png": case ".bmp": case ".jpg": case ".jpeg": case ".gif":
                return ImageView.Load(path);
            default:
                using (var file = File.OpenRead(path))
                {
                    if (file.Length > 2 * 1024 * 1024) throw new InvalidDataException("Text preview limit is 2 MiB.");
                    using var reader = new StreamReader(file);
                    var text = reader.ReadToEnd();
                    if (text.Contains('\0')) throw new InvalidDataException("Unsupported binary format.");
                    string source = text.ReplaceLineEndings("\n");
                    return extension is ".md" or ".markdown" ? new MarkdownPreview(source) : source.Split('\n');
                }
        }
    }

    internal void Reset()
    {
        text?.Reset();
        markdown?.Reset();
        Operator?.Reset();
        image?.Reset();
        model?.Reset();
    }

    internal void Wheel(Rectangle bounds, Point cursor, double notches, int cellHeight)
    {
        image?.Zoom(bounds, cursor, notches);
        model?.Zoom(notches);
        Operator?.Move(0, -(int)Math.Round(notches));
        ScrollText(bounds, 0, -(int)Math.Round(notches * 3), cellHeight);
    }

    internal void ScrollText(Rectangle bounds, int dx, int dy, int cellHeight)
    {
        if (text == null) return;
        if (Markdown && dy == 0) return;
        if (PlaceText(bounds, cellHeight, dy) != null) return;
        text.Scroll(bounds, dx, dy, cellHeight);
        if (dy != 0 || !text.Wrap && dx != 0) markdown?.ReadRaw();
    }

    internal void RightClick() => image?.ToggleActualSize();
    internal void Drag(Size size, int dx, int dy, bool right)
    {
        image?.Pan(size, dx, dy);
        if (right) model?.Pan(dx, dy);
        else model?.Orbit(dx, dy);
    }

    internal void DrawText(VgaSurface surface, Rectangle area)
    {
        Result?.Draw(surface, area);
        Operator?.Draw(surface, area);
        if (text == null || area.Width < surface.CellWidth || area.Height < surface.CellHeight) return;
        if (PlaceText(area, surface.CellHeight, 0) is { } layout)
            layout.Page.Draw(surface, area, layout.Top);
        else text.Draw(surface, area);
    }

    private (MarkdownPage Page, int Top)? PlaceText(Rectangle area, int cellHeight, int delta)
    {
        if (markdown == null) return null;
        if (markdown.Rendered && markdown.TryLayout(area, cellHeight, delta) is { } layout)
            return layout;
        markdown.PositionRaw(area, cellHeight);
        // On a failed parse, keep the raw viewport and release the source
        // index. Repaints and resizes must not retry an over-budget file.
        if (markdown.Rendered) markdown = null;
        return null;
    }

    internal void Draw(Graphics g, Rectangle area)
    {
        if (area.Width < 1 || area.Height < 1) return;
        image?.Draw(g, area);
        model?.Draw(g, area);
    }

    public void Dispose()
    {
        disposed = true;
        markdown = null;
        text = null;
        Result?.Dispose();
        model?.Dispose();
        image?.Dispose();
    }

    // Keep the source position of the last scroll independent of layout.
    // Repeated resizes and mode changes must not round it to earlier rows.
    private sealed class MarkdownPreview
    {
        private readonly string source;
        private readonly int[] starts;
        private MarkdownPage? page;
        private int columns, anchor;
        private (int Width, int Top) scrolled;
        private bool positionRaw;
        internal TextViewport Raw { get; }
        internal bool Rendered { get; set; } = true;
        internal int PreferredRows { get; }

        internal MarkdownPreview(string source)
        {
            this.source = source;
            var lines = source.Split('\n');
            Raw = new TextViewport(lines);
            starts = new int[lines.Length];
            // Estimate at the gallery's minimum 38 content columns. The
            // actual page is only built when the tile has a display width.
            for (int i = 0; i < lines.Length; i++)
            {
                if (i > 0) starts[i] = starts[i - 1] + lines[i - 1].Length + 1;
                PreferredRows += Math.Max(1, (lines[i].Length + 37) / 38);
            }
        }

        internal void Reset()
        {
            scrolled = default;
            anchor = 0;
            positionRaw = false;
        }

        internal (MarkdownPage Page, int Top)? TryLayout(Rectangle area, int cellHeight, int delta)
        {
            int width = Math.Max(1, area.Width / Math.Max(1, cellHeight / 2));
            int rows = Math.Max(1, area.Height / Math.Max(1, cellHeight));
            if (page == null || columns != width)
            {
                page = MarkdownPage.TryCreate(source, width);
                if (page == null) return null;
                columns = width;
            }
            // Spacer rows may have no source glyph. At the original width
            // the exact visual row is more precise than a source lookup.
            int top = width == scrolled.Width ? scrolled.Top : anchor == 0 ? 0 : page.RowAt(anchor);
            int last = Math.Max(0, page.Count - rows);
            int visible = Math.Clamp(top, 0, last);
            if (delta != 0 && page.Count > 0)
            {
                visible = (int)Math.Clamp((long)visible + delta, 0, last);
                scrolled = (width, visible);
                anchor = Math.Clamp(page[visible].Source, 0, source.Length);
                positionRaw = true;
            }
            return (page, visible);
        }

        internal void PositionRaw(Rectangle area, int cellHeight)
        {
            if (!positionRaw) return;
            int i = Array.BinarySearch(starts, anchor);
            int line = i >= 0 ? i : ~i - 1;
            Raw.Reset();
            Raw.Scroll(area, 0, 0, cellHeight);
            var (row, column) = Raw.Locate(line, anchor - starts[line]);
            Raw.Scroll(column < Raw.Columns ? 0 : column, row);
            positionRaw = false;
        }

        internal void ReadRaw()
        {
            var (line, index) = Raw.Position(Raw.Top, Raw.Left);
            anchor = starts[line] + index;
            scrolled = default;
        }
    }
}
