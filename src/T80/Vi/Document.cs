namespace T80.Vi;

// The document owns history. Each view tracks its own offsets through Changed.
// A mixed file has one additional character per line break in a parallel rope.
internal sealed partial class Document
{
    private static int nextId;
    internal int Id { get; } = Interlocked.Increment(ref nextId);
    internal object RunKey { get; } = new();
    internal string? Status { get; set; }
    private sealed record State(Rope Text, Rope? Endings = null);
    private readonly record struct Delta(State Before, State After, int Start, int Removed, int Inserted);

    private sealed class Group(int caret)
    {
        internal readonly int Before = caret;
        internal int After;
        internal readonly List<Delta> Edits = [];

        internal void Add(Delta edit, int after)
        {
            After = after;
            if (Edits.Count > 0)
            {
                // Consecutive typing and erasing need only the two endpoint
                // roots. Keep disjoint edits separate for accurate mark shifts.
                var prev = Edits[^1];
                if (prev.Removed == 0 && edit.Removed == 0 && edit.Start == prev.Start + prev.Inserted)
                {
                    Edits[^1] = prev with { After = edit.After, Inserted = prev.Inserted + edit.Inserted };
                    return;
                }
                if (prev.Inserted == 0 && edit.Inserted == 0 &&
                    (edit.Start == prev.Start || edit.Start + edit.Removed == prev.Start))
                {
                    Edits[^1] = prev with { After = edit.After, Start = edit.Start, Removed = prev.Removed + edit.Removed };
                    return;
                }
            }
            Edits.Add(edit);
        }
    }

    private readonly Stack<Group> undo = [], redo = [];
    private State current, saved;

    internal Document() => current = saved = new State(Rope.From(""));

    internal string? HistoricalName { get; private init; }
    internal string? HistoricalRevision { get; private init; }
    internal static Document Snapshot(string name, string revision, string text)
    {
        var doc = new Document { HistoricalName = name, HistoricalRevision = revision };
        doc.current = doc.saved = new State(Rope.From(Normalize(text)));
        return doc;
    }

    internal bool IsAnswer { get; private init; }
    internal static Document Answer(string text)
    {
        var doc = new Document { IsAnswer = true };
        doc.current = doc.saved = new State(Rope.From(Normalize(text)));
        return doc;
    }

    internal Rope Text => current.Text;
    internal bool Dirty => current != saved;
    internal long Revision { get; private set; }
    internal event Action<int, int, int>? Changed;

    internal static int Track(int offset, int start, int removed, int inserted)
    {
        if (offset < start) return offset;
        return start + inserted + Math.Max(0, offset - start - removed);
    }

    private static string Normalize(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');

    internal void Replace(int start, int count, string text, int before, int after, bool join = false)
    {
        if (text.Contains('\0')) throw new InvalidDataException("Text contains a NUL character.");
        string value = Normalize(text);
        var next = Text.Replace(start, count, value);
        if (ReferenceEquals(next, Text)) return;

        var endings = current.Endings;
        if (endings != null && Text.Lines != next.Lines)
        {
            int line = Text.LineAt(start);
            int removed = Text.LineAt(start + count) - line;
            int delta = next.Lines - Text.Lines;
            // Keep the style of corresponding breaks in a multiline edit.
            endings = delta > 0
                ? endings.Replace(line + removed, 0, new string(newline, delta))
                : endings.Replace(line + removed + delta, -delta, "");
        }

        if (!join || undo.Count == 0 || redo.Count > 0 || !Dirty)
            undo.Push(new Group(Math.Clamp(before, 0, Text.Length)));
        redo.Clear();
        var edit = new Delta(current, new State(next, endings), start, count, value.Length);
        undo.Peek().Add(edit, Math.Clamp(after, 0, next.Length));
        Apply(edit.After, start, count, value.Length);
    }

    private void Apply(State state, int start, int removed, int inserted)
    {
        current = state;
        Status = null;
        Revision++;
        TrackCells(start, removed, inserted);
        Changed?.Invoke(start, removed, inserted);
    }

    internal int? Undo()
    {
        if (!undo.TryPop(out var group)) return null;
        redo.Push(group);
        for (int i = group.Edits.Count - 1; i >= 0; i--)
        {
            var edit = group.Edits[i];
            Apply(edit.Before, edit.Start, edit.Inserted, edit.Removed);
        }
        return group.Before;
    }

    internal int? Redo()
    {
        if (!redo.TryPop(out var group)) return null;
        undo.Push(group);
        foreach (var edit in group.Edits)
            Apply(edit.After, edit.Start, edit.Removed, edit.Inserted);
        return group.After;
    }
}
