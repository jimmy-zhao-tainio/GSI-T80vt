namespace T80.Vi;

internal sealed partial class ViPane
{
    private MarkdownPage? page;
    private long pageRevision;
    private int pageWidth, pageTop;
    private (int Width, int Row) scrolledPage;
    internal bool Markdown => page != null;
    internal int ReadingRow => pageTop;
    internal int ReadingRows => page?.Count ?? 0;

    // Keep source anchors even while showing formatted text, so sibling
    // edits track the same passage and no view has a copy to save back.
    internal bool ShowMarkdown()
    {
        if (Markdown) return true;
        scrolledPage = default;
        if (!BuildPage()) return false;
        PositionPage();
        return true;
    }

    private bool BuildPage()
    {
        var doc = Document;
        page = doc.Text.Length > MarkdownPage.MaxLength ? null :
            MarkdownPage.TryCreate(doc.Text.ToString(), columns,
                doc.HasCells ? fence => doc.Cell(fence)?.InlineRows(CellColumns) ?? 0 : null);
        if (cellRevision != doc.CellRevision) scrolledPage = default;
        cellRevision = doc.CellRevision;
        pageWidth = columns;
        pageRevision = doc.Revision;
        if (page == null) return false;
        pageTop = page.RowAt(manualTop ?? top);
        return true;
    }

    internal void ShowSource(bool reveal)
    {
        if (page == null) return;
        page = null;
        ReleaseSurface();
        if (reveal) Reveal();
        else if (manualTop != null)
        {
            // Respect the original source wrap setting, including the
            // horizontal location of a passage inside a long paragraph.
            if (!wrap)
            {
                int line = Document.Text.LineAt(top);
                var map = Map(line);
                left = Math.Clamp(map.ColumnAt(top - Document.Text.Start(line)), 0, Math.Max(0, map.Columns - columns));
            }
        }
    }

    private void PositionPage()
    {
        if (page == null) return;
        if (manualTop is int offset)
        {
            // A rule or an empty row can share an offset with its text.
            // Keep the precise visual position while reflowing around it.
            pageTop = columns == scrolledPage.Width ? scrolledPage.Row : page.RowAt(offset);
        }
        else
        {
            int target = page.RowAt(caret);
            pageTop = Math.Clamp(pageTop, Math.Max(0, target - Rows + 1), target);
        }
        SetPageTop(pageTop);
    }

    private void AnchorPage()
    {
        manualTop = top;
        scrolledPage = (columns, pageTop);
    }

    private void SetPageTop(long row)
    {
        pageTop = (int)Math.Clamp(row, 0, Math.Max(0, page!.Count - Rows));
        top = Math.Clamp(page[pageTop].Source, 0, Document.Text.Length);
    }

    private bool EnsurePage() => page != null &&
        (pageWidth == columns && pageRevision == Document.Revision && cellRevision == Document.CellRevision || BuildPage());

    private bool DrawPage(VgaSurface font, bool cursor, int lo, int hi, MdVisual? reading)
    {
        if (!EnsurePage()) return false;
        PositionPage();
        page!.Draw(font, Bounds, pageTop, lo, hi, cursor && !InCell ? caret : -1, reading);
        DrawCells(font);
        return true;
    }

    internal (int Start, string Text) CopyReading(MdVisual selection) =>
        EnsurePage() ? page!.Copy(selection) : (caret, "");

    internal (int Start, int End)? ReadingWord(bool large, bool around, int count) =>
        EnsurePage() ? page!.Word(caret, large, around, count) : null;

    internal void ReadingMotion(string action, int count, int delta, bool selecting, ref int preferred)
    {
        if (!EnsurePage()) return;
        var p = page!.Locate(caret);
        if (p.Row < 0) return;
        if (!selecting && (p.Row < pageTop || p.Row >= pageTop + Rows))
            p = page.Nearest(pageTop, 0);
        if (delta != 0)
        {
            if (preferred < 0) preferred = p.X;
            // Keep the reading scroll keys, but extend a selection in place
            // until its moving endpoint reaches a viewport edge.
            if (!selecting) Scroll(delta);
            int row = (int)Math.Clamp((long)p.Row + delta, 0, page.Count - 1);
            p = page.Nearest(row, preferred, Math.Sign(delta));
        }
        else
        {
            preferred = -1;
            p = action switch
            {
                "home" or "first" => page.Nearest(p.Row, 0),
                "end" => page.Nearest(p.Row, int.MaxValue),
                "top" => page.Nearest(0, 0),
                "bottom" => page.Nearest(page.Count - 1, int.MaxValue, -1),
                "visual" or "visual-line" => p,
                _ => page.Move(p, action, count)
            };
        }
        Caret = page.Source(p);
        if (delta != 0 && !selecting) AnchorPage();
        else if (action is "top" or "bottom")
        {
            SetPageTop(action == "top" ? 0 : page.Count - 1);
            AnchorPage();
        }
    }

    internal string? LinkAt(Point point)
    {
        if (page == null || !Bounds.Contains(point)) return null;
        return page.CellAt(pageTop + (point.Y - Bounds.Y) / pageCellHeight, (point.X - Bounds.X) / pageCellWidth)?.Link;
    }

    private int pageCellWidth = 8, pageCellHeight = 16;
}
