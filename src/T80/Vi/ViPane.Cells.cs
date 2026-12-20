using T80.Lisp;

namespace T80.Vi;

internal sealed partial class ViPane
{
    private long cellRevision;
    private VgaSurface? cellSurface;
    internal bool CellAnimating { get; private set; }
    internal bool InCell { get; set; }
    private int CellColumns => columns - 2 * MarkdownPage.PageMargin(columns);

    internal MdSlot? CellSlot(int at)
    {
        if (!Document.HasCells || !EnsurePage()) return null;
        return page!.Slots.FirstOrDefault(s => at >= s.Fence.Start && at < s.Fence.End);
    }

    internal void RevealCell(MdSlot slot, bool preserveScroll = false)
    {
        Caret = slot.Fence.Start;
        if (preserveScroll) AnchorPage();
        else if (slot.Row < pageTop || slot.Row + slot.Height > pageTop + Rows)
            SetPageTop(slot.Row - Math.Max(0, Rows - slot.Height) / 2);
    }

    internal Rectangle CellArea(MdSlot slot) => new(
        Bounds.X + page!.Margin * pageCellWidth, Bounds.Y + (slot.Row - pageTop) * pageCellHeight,
        (columns - 2 * page.Margin) * pageCellWidth, slot.Height * pageCellHeight);

    internal MdSlot? CellHit(Point point)
    {
        if (!Bounds.Contains(point) || !Document.HasCells || !EnsurePage()) return null;
        return page!.Slots.FirstOrDefault(slot => CellArea(slot).Contains(point));
    }

    private void DrawCells(VgaSurface font)
    {
        CellAnimating = false;
        if (page!.Slots.Count == 0) { ReleaseSurface(); return; }
        foreach (var slot in page.Slots)
        {
            if (slot.Row + slot.Height <= pageTop) continue;
            if (slot.Row >= pageTop + Rows) break;
            if (Document.Cell(slot.Fence) is not { } result) continue;
            var area = CellArea(slot);
            // The instrument sees its full local viewport even with one row
            // on screen. Copy only the visible rows, never over a split bar.
            if (cellSurface == null || cellSurface.Scale != font.Scale || cellSurface.Size.Width != area.Width ||
                cellSurface.Size.Height < area.Height)
            {
                ReleaseSurface();
                cellSurface = new VgaSurface(area.Size, font.Scale);
            }
            cellSurface.Fill(new Rectangle(Point.Empty, area.Size), VgaSurface.Black);
            result.Draw(cellSurface, new Rectangle(Point.Empty, area.Size));
            font.Blit(area, cellSurface, Bounds);
            CellAnimating |= result.Animating;
        }
    }

    private void ReleaseSurface()
    {
        cellSurface?.Dispose();
        cellSurface = null;
    }
}
