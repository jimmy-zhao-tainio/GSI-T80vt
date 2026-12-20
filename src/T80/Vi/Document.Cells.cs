using T80.Lisp;

namespace T80.Vi;

// A retained answer belongs to this buffer, outside both the rope and its
// undo tree. An edit above a fence moves its anchor, even for identical cells.
internal sealed partial class Document
{
    private readonly Dictionary<int, (MdFence Fence, Result Value)> cells = [];
    internal long CellRevision { get; private set; }
    internal bool HasCells => cells.Count != 0;

    internal Result? Cell(MdFence fence) =>
        cells.TryGetValue(fence.Start, out var cell) && cell.Fence == fence ? cell.Value : null;

    internal void SetCell(MdFence fence, Result? result)
    {
        if (cells.Remove(fence.Start, out var old)) old.Value.Dispose();
        if (result != null) cells.Add(fence.Start, (fence, result));
        CellRevision++;
    }

    internal void ClearCells()
    {
        if (!HasCells) return;
        foreach (var cell in cells.Values) cell.Value.Dispose();
        cells.Clear();
        CellRevision++;
    }

    private void TrackCells(int at, int removed, int inserted)
    {
        if (!HasCells) return;
        var before = cells.Values.ToArray();
        cells.Clear();
        foreach (var (original, result) in before)
        {
            var fence = original;
            if (at + removed <= fence.Start)
            {
                int delta = inserted - removed;
                fence = fence with { Start = fence.Start + delta, End = fence.End + delta };
            }
            else if (at < fence.End)
            {
                // An edited program needs a new, explicit evaluation.
                result.Dispose();
                continue;
            }
            cells.Add(fence.Start, (fence, result));
        }
    }
}
