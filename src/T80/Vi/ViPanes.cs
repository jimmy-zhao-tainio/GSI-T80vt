using UI.Controls;
using Orientation = UI.Structures.Orientation;
using ScrollbarMode = UI.Structures.ScrollbarMode;

namespace T80.Vi;

internal sealed class ViPanes : IDisposable
{
    // Layout in whole VGA cells. Each branch has two arbitrary subtrees
    // and one fixed gutter, whose centre pixel is the only chrome.
    private sealed class Branch : Box
    {
        internal Branch(bool vertical, Box first, Box second)
            : base(vertical ? Orientation.Horizontal : Orientation.Vertical)
        {
            ExpandBoth = true;
            HorizontalScrollbar.Mode = VerticalScrollbar.Mode = ScrollbarMode.Hidden;
            var gap = new Box(Orientation) { ExpandCross = true };
            gap.HorizontalScrollbar.Mode = gap.VerticalScrollbar.Mode = ScrollbarMode.Hidden;
            gap.UserMinSize.Main = 1;
            Pack(first);
            Pack(gap);
            Pack(second);
        }

        internal Branch? ParentOf(Box child)
        {
            if (Children.Contains(child)) return this;
            return (Children[0] as Branch)?.ParentOf(child) ?? (Children[2] as Branch)?.ParentOf(child);
        }
    }

    private readonly List<ViPane> panes;
    private readonly List<Rectangle> dividers = [];
    private readonly Dictionary<ViPane, Rectangle> bars = [];
    private bool statusLine;
    private Box root;
    private int cw = 8, ch = 16;
    private Rectangle area = new(0, 0, 640, 384);
    internal ViPane Current { get; private set; }
    internal IReadOnlyList<ViPane> All => panes;

    internal ViPanes(Document doc)
    {
        root = Current = new ViPane(doc);
        panes = [Current];
        Arrange();
    }

    private void Replace(Box old, Box replacement)
    {
        if (root == old) root = replacement;
        else
        {
            var children = ((Branch)root).ParentOf(old)!.Children;
            children[children.IndexOf(old)] = replacement;
        }
    }

    internal void Split(bool vertical, Document? document = null)
    {
        var next = document == null || document == Current.Document
            ? Current.Copy() : new ViPane(document) { SoftWrap = Current.SoftWrap };
        Replace(Current, new Branch(vertical, Current, next));
        panes.Insert(panes.IndexOf(Current) + 1, next);
        Current = next;
        Arrange();
    }

    internal void Close()
    {
        if (root is not Branch branch) return;
        var parent = branch.ParentOf(Current)!;
        bool first = parent.Children[0] == Current;
        Replace(parent, parent.Children[first ? 2 : 0]);
        int index = panes.IndexOf(Current);
        panes.RemoveAt(index);
        Current.Dispose();
        Current = panes[first ? index : index - 1];
        Arrange();
    }

    internal void Only()
    {
        foreach (var pane in panes)
            if (pane != Current) pane.Dispose();
        panes.Clear();
        panes.Add(Current);
        root = Current;
        Arrange();
    }

    internal void SetDocument(Document doc) => Current.SetDocument(doc);

    internal void Switch(int direction)
    {
        Activate(panes[(panes.IndexOf(Current) + Math.Sign(direction) + panes.Count) % panes.Count]);
    }

    internal void Activate(ViPane pane)
    {
        Current = pane;
        if (Current.Bounds.IsEmpty) Arrange();
    }

    internal void Focus(string direction)
    {
        var here = Current.Bounds;
        bool horizontal = direction is "left" or "right";
        int bestGap = int.MaxValue, bestOverlap = 0;
        foreach (var pane in panes)
        {
            var r = pane.Bounds;
            if (r.IsEmpty) continue;
            int gap = direction switch
            {
                "left" => here.Left - r.Right,
                "right" => r.Left - here.Right,
                "up" => here.Top - r.Bottom,
                "down" => r.Top - here.Bottom,
                _ => -1
            };
            int overlap = horizontal ? Math.Min(here.Bottom, r.Bottom) - Math.Max(here.Top, r.Top)
                : Math.Min(here.Right, r.Right) - Math.Max(here.Left, r.Left);
            if (gap < 0 || overlap <= 0 || gap > bestGap || (gap == bestGap && overlap <= bestOverlap)) continue;
            Current = pane;
            bestGap = gap;
            bestOverlap = overlap;
        }
    }

    internal ViPane? Hit(Point point) => panes.Find(pane => pane.Bounds.Contains(point));
    internal ViPane? StatusAt(Point point)
    {
        foreach (var (pane, bounds) in bars)
            if (bounds.Contains(point)) return pane;
        return null;
    }

    internal void Pick(Point point)
    {
        if (Hit(point) is not { } pane)
        {
            if (StatusAt(point) is { } tab) Current = tab;
            return;
        }
        var r = pane.Bounds;
        Current = pane;
        pane.Pick((point.X - r.X) / cw, (point.Y - r.Y) / ch);
    }

    internal bool Drag(Point point, bool scroll)
    {
        var r = Current.Bounds;
        int x = Math.Clamp(point.X, r.Left, r.Right - 1);
        int y = Math.Clamp(point.Y, r.Top, r.Bottom - 1);
        int dx = Current.SoftWrap || Current.Markdown ? 0 : point.X - x, dy = point.Y - y;
        // Advance on timer ticks, independent of how many mouse moves
        // Windows delivers. Distance beyond the edge sets the speed.
        static int Step(int distance, int cell) =>
            Math.Sign(distance) * Math.Min(8, 1 + Math.Abs(distance) / (2 * cell));
        if (scroll && dy != 0) Current.Scroll(Step(dy, ch));
        if (scroll && dx != 0) Current.ScrollHorizontal(Step(dx, cw));
        Current.Pick((x - r.X) / cw, (y - r.Y) / ch);
        return dx != 0 || dy != 0;
    }

    internal void Scroll(int rows) => Current.Scroll(rows);

    private void Arrange()
    {
        dividers.Clear();
        bars.Clear();
        root.Layout(area.Width / cw, area.Height / ch);
        Place(root, area.X, area.Y);
        if (!panes.Any(p => p.Bounds.Width < cw || p.Bounds.Height < ch)) return;
        // A very small viewport can be narrower than the gutters alone.
        // Keep the tree intact for resize, showing only the active leaf.
        dividers.Clear();
        bars.Clear();
        foreach (var pane in panes) PlacePane(pane, pane == Current ? area : Rectangle.Empty);
    }

    private void PlacePane(ViPane pane, Rectangle bounds)
    {
        if (statusLine && bounds.Height >= 3 * ch)
        {
            bounds.Height -= ch;
            bars[pane] = new Rectangle(bounds.Left, bounds.Bottom, bounds.Width, ch);
        }
        pane.Place(bounds, cw, ch);
    }

    private void Place(Box box, int x, int y)
    {
        x += box.LayoutPosition.X * cw;
        y += box.LayoutPosition.Y * ch;
        int w = box.LayoutSize.Width * cw, h = box.LayoutSize.Height * ch;
        if (box is ViPane pane) PlacePane(pane, new Rectangle(x, y, w, h));
        else if (box is Branch)
        {
            foreach (var child in box.Children) Place(child, x, y);
        }
        else
        {
            int stroke = cw / 8;
            dividers.Add(box.Orientation == Orientation.Horizontal
                ? new Rectangle(x + w / 2, y, stroke, h)
                : new Rectangle(x, y + h / 2, w, stroke));
        }
    }

    internal void Draw(VgaSurface font, Rectangle area, bool cursor, bool insert, string? prompt, string? message,
        int selectionStart, int selectionEnd, ViStatus? status = null, int promptCaret = -1, MdVisual? reading = null)
    {
        bool command = !string.IsNullOrEmpty(prompt);
        string? text = command ? prompt : message;
        int height = font.CellHeight;
        var strip = new Rectangle(area.X, area.Bottom - height, area.Width, height);
        bool showText = !string.IsNullOrEmpty(text) && area.Height >= height;
        if (showText && !status.HasValue && area.Height > height) area.Height -= height;
        if (this.area != area || cw != font.CellWidth || ch != height || status.HasValue != statusLine)
        {
            statusLine = status.HasValue;
            this.area = area;
            cw = font.CellWidth;
            ch = height;
            Arrange();
        }
        foreach (var divider in dividers) font.Fill(divider, VgaSurface.Dim);
        foreach (var pane in panes)
        {
            pane.Draw(font, pane == Current, cursor && !command, insert, selectionStart, selectionEnd, reading);
            if (status is { } bar && bars.TryGetValue(pane, out var bounds))
                bar.Draw(font, bounds, pane, pane == Current);
        }
        if (showText)
        {
            // Prompts and transient messages borrow the bottom row. Never
            // resize splits or move a scrolled paragraph to display one.
            DrawPrompt(font, strip, cursor, text!, promptCaret, command);
        }
    }

    internal static void DrawPrompt(VgaSurface font, Rectangle area, bool cursor, string text,
        int caret, bool command = true)
    {
        int cw = font.CellWidth, height = font.CellHeight;
        if (area.Height < height) return;
        var strip = new Rectangle(area.X, area.Bottom - height, area.Width, height);
        font.Fill(strip, VgaSurface.Black);
        int start = 0, column = 0;
        if (command)
        {
            start = caret < 0 ? text.Length : caret;
            while (start > 0 && column + 1 < strip.Width / cw)
            {
                start -= start >= 2 && char.IsSurrogatePair(text, start - 2) ? 2 : 1;
                column++;
            }
        }
        font.Print(text[start..], strip.X, strip.Y, strip.Width, command ? VgaSurface.White : VgaSurface.Dim);
        if (command && cursor && strip.Width >= cw)
            ViPane.DrawInsertCaret(font, strip.X + column * cw, strip.Y);
    }

    public void Dispose()
    {
        foreach (var pane in panes) pane.Dispose();
    }
}
