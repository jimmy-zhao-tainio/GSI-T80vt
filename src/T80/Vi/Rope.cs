using System.Buffers;

namespace T80.Vi;

// A persistent AVL tree of UTF-16 chunks. Internal nodes count code units
// and LF characters, so neither positioning nor editing scans earlier lines.
internal sealed class Rope
{
    private const int ChunkSize = 512;
    private static readonly Rope Empty = new("");
    private readonly string? leaf;
    private readonly Rope? left, right;
    private readonly int height, breaks;

    internal int Length { get; }
    internal int Lines => breaks + 1;

    private Rope(string text)
    {
        leaf = text;
        height = 1;
        Length = text.Length;
        breaks = text.AsSpan().Count('\n');
    }

    private Rope(Rope a, Rope b)
    {
        left = a;
        right = b;
        height = Math.Max(a.height, b.height) + 1;
        Length = checked(a.Length + b.Length);
        breaks = a.breaks + b.breaks;
    }

    internal static Rope From(string text)
    {
        Rope Build(int offset, int count)
        {
            if (count <= ChunkSize) return new Rope(text.Substring(offset, count));
            int half = count / 2;
            return new Rope(Build(offset, half), Build(offset + half, count - half));
        }

        return text.Length == 0 ? Empty : Build(0, text.Length);
    }

    private static Rope Join(Rope a, Rope b)
    {
        if (a.Length == 0) return b;
        if (b.Length == 0) return a;
        if (a.height > b.height + 1) return Balance(a.left!, Join(a.right!, b));
        if (b.height > a.height + 1) return Balance(Join(a, b.left!), b.right!);
        if (a.leaf != null && b.leaf != null && a.Length + b.Length <= ChunkSize)
            return new Rope(a.leaf + b.leaf);
        return new Rope(a, b);
    }

    // Joining along the taller spine can add at most one level.
    private static Rope Balance(Rope a, Rope b)
    {
        if (a.height > b.height + 1)
        {
            var l = a.left!;
            var r = a.right!;
            return l.height >= r.height
                ? new Rope(l, new Rope(r, b))
                : new Rope(new Rope(l, r.left!), new Rope(r.right!, b));
        }
        if (b.height > a.height + 1)
        {
            var l = b.left!;
            var r = b.right!;
            return r.height >= l.height
                ? new Rope(new Rope(a, l), r)
                : new Rope(new Rope(a, l.left!), new Rope(l.right!, r));
        }
        return new Rope(a, b);
    }

    internal Rope Replace(int start, int count, string text)
    {
        CheckRange(start, count);
        if (count == text.Length && Matches(start, text)) return this;
        return Edit(start, count, text);
    }

    private Rope Edit(int start, int count, string text)
    {
        if (count == Length) return From(text);
        if (leaf != null)
        {
            if (text.Length > ChunkSize * 2)
                return Join(Join(From(leaf[..start]), From(text)), From(leaf[(start + count)..]));
            string value = string.Concat(leaf.AsSpan(0, start), text, leaf.AsSpan(start + count));
            if (value.Length <= 2 * ChunkSize) return new Rope(value);
            int half = value.Length / 2;
            return Join(From(value[..half]), From(value[half..]));
        }

        int cut = left!.Length;
        if (start >= cut) return Join(left, right!.Edit(start - cut, count, text));
        if (start + count <= cut) return Join(left.Edit(start, count, text), right!);
        return Join(left.Edit(start, cut - start, text), right!.Edit(0, start + count - cut, ""));
    }

    private void CheckRange(int start, int count)
    {
        if ((uint)start > (uint)Length) throw new ArgumentOutOfRangeException(nameof(start));
        if ((uint)count > (uint)(Length - start)) throw new ArgumentOutOfRangeException(nameof(count));
    }

    internal char this[int offset] => Chunk(offset)[0];

    // The returned span is valid for this immutable root, even after an edit.
    internal ReadOnlySpan<char> Chunk(int offset)
    {
        if ((uint)offset >= (uint)Length) throw new ArgumentOutOfRangeException(nameof(offset));
        var node = this;
        while (node.leaf == null)
        {
            var l = node.left!;
            if (offset < l.Length) node = l;
            else { offset -= l.Length; node = node.right!; }
        }
        return node.leaf.AsSpan(offset);
    }

    private bool Matches(int start, ReadOnlySpan<char> text)
    {
        while (!text.IsEmpty)
        {
            var part = Chunk(start);
            int n = Math.Min(text.Length, part.Length);
            if (!part[..n].SequenceEqual(text[..n])) return false;
            start += n;
            text = text[n..];
        }
        return true;
    }

    internal int Start(int line)
    {
        if ((uint)line > (uint)breaks) throw new ArgumentOutOfRangeException(nameof(line));
        int offset = 0;
        var node = this;
        while (node.leaf == null)
        {
            var l = node.left!;
            if (line <= l.breaks) node = l;
            else
            {
                offset += l.Length;
                line -= l.breaks;
                node = node.right!;
            }
        }
        var rest = node.leaf.AsSpan();
        while (line-- > 0)
        {
            int advance = rest.IndexOf('\n') + 1;
            rest = rest[advance..];
            offset += advance;
        }
        return offset;
    }

    internal int End(int line)
    {
        if ((uint)line > (uint)breaks) throw new ArgumentOutOfRangeException(nameof(line));
        return line == breaks ? Length : Start(line + 1) - 1;
    }

    internal int LineAt(int offset)
    {
        if ((uint)offset > (uint)Length) throw new ArgumentOutOfRangeException(nameof(offset));
        var node = this;
        int line = 0;
        while (node.leaf == null)
        {
            var l = node.left!;
            if (offset < l.Length) node = l;
            else
            {
                offset -= l.Length;
                line += l.breaks;
                node = node.right!;
            }
        }
        return line + node.leaf.AsSpan(0, offset).Count('\n');
    }

    private void Copy(int start, Span<char> destination)
    {
        if (leaf != null)
        {
            leaf.AsSpan(start, destination.Length).CopyTo(destination);
            return;
        }
        int cut = left!.Length;
        if (start >= cut) right!.Copy(start - cut, destination);
        else if (start + destination.Length <= cut) left.Copy(start, destination);
        else
        {
            left.Copy(start, destination[..(cut - start)]);
            right!.Copy(0, destination[(cut - start)..]);
        }
    }

    internal string Slice(int start, int count)
    {
        CheckRange(start, count);
        if (leaf != null) return leaf.Substring(start, count);
        return string.Create(count, (tree: this, start), static (span, part) => part.tree.Copy(part.start, span));
    }

    // Scan blocks of candidate starts. The extra query.Length - 1 code units
    // preserve matches spanning leaves, including ordinal Unicode case pairs.
    internal int Find(string query, int from, bool backwards, bool ignoreCase = false,
        Predicate<char>? continuesWord = null)
    {
        if (query.Length > Length) return -1;
        int last = Length - query.Length;
        int first = backwards ? 0 : Math.Max(0, from);
        if (backwards) last = Math.Min(last, from);
        if (first > last) return -1;
        if (query.Length == 0) return backwards ? last : first;
        var comparison = ignoreCase ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        int size = Math.Min(Math.Max(4096, query.Length), last - first + 1);
        char[] buffer = ArrayPool<char>.Shared.Rent(size + query.Length - 1);
        try
        {
            while (first <= last)
            {
                int n = Math.Min(size, last - first + 1);
                int start = backwards ? last - n + 1 : first;
                var block = buffer.AsSpan(0, n + query.Length - 1);
                Copy(start, block);
                ReadOnlySpan<char> candidates = block;
                int offset = 0;
                while (candidates.Length >= query.Length)
                {
                    int found = backwards ? candidates.LastIndexOf(query, comparison) : candidates.IndexOf(query, comparison);
                    if (found < 0) break;
                    int i = offset + found, end = i + query.Length;
                    if (continuesWord == null ||
                        (start + i == 0 || !continuesWord(i > 0 ? block[i - 1] : this[start - 1])) &&
                        (start + end == Length || !continuesWord(end < block.Length ? block[end] : this[start + end])))
                        return start + i;

                    // The entire query is one word class. Overlapping hits
                    // would also be embedded. Keep scanning the copied block.
                    if (backwards) candidates = block[..i];
                    else { offset = end; candidates = block[end..]; }
                }
                if (backwards) last -= n;
                else first += n;
            }
            return -1;
        }
        finally { ArrayPool<char>.Shared.Return(buffer); }
    }

    public override string ToString() => Slice(0, Length);
}
