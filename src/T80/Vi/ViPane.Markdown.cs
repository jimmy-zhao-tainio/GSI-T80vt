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
            MarkdownPage.TryCreate(doc.Text.ToString(), columns);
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
        (pageWidth == columns && pageRevision == Document.Revision || BuildPage());

    private bool DrawPage(VgaSurface font, int lo, int hi)
    {
        if (!EnsurePage()) return false;
        PositionPage();
        page!.Draw(font, Bounds, pageTop, lo, hi);
        return true;
    }

    internal string? LinkAt(Point point)
    {
        if (page == null || !Bounds.Contains(point)) return null;
        return page.CellAt(pageTop + (point.Y - Bounds.Y) / pageCellHeight, (point.X - Bounds.X) / pageCellWidth)?.Link;
    }

    private int pageCellWidth = 8, pageCellHeight = 16;
}
