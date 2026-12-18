using UI.Controls;
using ScrollbarMode = UI.Structures.ScrollbarMode;

namespace T80.Lisp;

internal sealed class InstrumentView : IDisposable
{
    // One box per snapshot node. Text fixes its row count. Only a branch
    // containing graphics participates in the distribution of spare rows.
    private sealed class Node : Box
    {
        internal readonly Panel Panel;

        internal Node(Panel panel) : base(panel.Kind == "row"
            ? UI.Structures.Orientation.Horizontal : UI.Structures.Orientation.Vertical)
        {
            Panel = panel;
            HorizontalScrollbar.Mode = VerticalScrollbar.Mode = ScrollbarMode.Hidden;
            Expand.Horizontal = true;
            Expand.Vertical = panel.Kind is "plot" or "scope";
            if (panel.Kind is "text" or "dim")
                UserMinSize.Height = panel.Lines?.Length ?? 0;
            if (panel.Kind is not ("row" or "stack") || panel.Children == null) return;

            foreach (var part in panel.Children)
            {
                if (panel.Kind == "row" && Children.Count > 0)
                {
                    // Grow a gutter inside this row's allocation. A hard
                    // minimum would also widen the row in its parent.
                    var gap = new BoxHorizontal { ExpandMain = true };
                    gap.UserMaxSize.Width = 1;
                    Pack(gap);
                }
                var child = new Node(part);
                Expand.Vertical |= child.Expand.Vertical;
                Pack(child);
            }
        }
    }

    private Node? tree;
    private Rectangle visible;
    private readonly List<ScopeRenderer> scopes = [];
    private readonly System.Diagnostics.Stopwatch clock = new();
    private int used;
    private double seconds;
    internal bool Animating { get; private set; }
    private readonly List<(Rectangle Bounds, string Name, int Width, int Height)> hits = [];

    private Node Tree(Panel root)
    {
        if (tree == null || !ReferenceEquals(tree.Panel, root))
        {
            tree = new Node(root);
            tree.SetMinSizes();
        }
        return tree;
    }

    internal int? PreferredRows(Panel root)
    {
        var node = Tree(root);
        return node.Expand.Vertical ? null : node.Min.Height;
    }

    internal void Draw(VgaSurface surface, Rectangle area, Panel root)
    {
        hits.Clear();
        Animating = false;
        used = 0;
        seconds = clock.Elapsed.TotalSeconds;
        visible = Rectangle.Intersect(area, new Rectangle(Point.Empty, surface.Size));
        if (visible.Width <= 0 || visible.Height <= 0) return;
        surface.Fill(visible, VgaSurface.Black);
        int columns = area.Width / surface.CellWidth;
        int rows = area.Height / surface.CellHeight;
        if (columns <= 0 || rows <= 0) return;

        var node = Tree(root);
        if (!node.LayoutSize.Equals(columns, rows)) node.Layout(columns, rows);
        Paint(surface, node, new Rectangle(area.X, area.Y, columns * surface.CellWidth, rows * surface.CellHeight));
        ReleaseUnused();
    }

    private void ReleaseUnused()
    {
        while (scopes.Count > used)
        {
            scopes[^1].Dispose();
            scopes.RemoveAt(scopes.Count - 1);
        }
    }

    public void Dispose()
    {
        used = 0;
        ReleaseUnused();
    }

    private void Paint(VgaSurface surface, Node node, Rectangle bounds)
    {
        if (!bounds.IntersectsWith(visible) || bounds.Width <= 0 || bounds.Height <= 0) return;

        int cw = surface.CellWidth, ch = surface.CellHeight;
        int x = bounds.X, y = bounds.Y;
        var panel = node.Panel;
        if (panel.Kind is "row" or "stack")
        {
            foreach (var child in node.Children)
            {
                if (child is not Node part) continue;
                var rect = new Rectangle(x + part.LayoutPosition.X * cw, y + part.LayoutPosition.Y * ch,
                    part.LayoutSize.Width * cw, part.LayoutSize.Height * ch);
                Paint(surface, part, Rectangle.Intersect(bounds, rect));
            }
        }
        else if (panel.Kind == "scope" && panel.Layers != null && panel.Width > 0 && panel.Height > 0)
        {
            var fitted = Fit(bounds, panel.Width, panel.Height);
            if (!fitted.IntersectsWith(visible)) return;
            if (!clock.IsRunning) clock.Start();
            if (used == scopes.Count) scopes.Add(new ScopeRenderer());
            var renderer = scopes[used++];
            surface.Blit(fitted, renderer.Render(panel, fitted.Size, seconds));
            Animating |= renderer.Animated;
            hits.Add((fitted, panel.Name, panel.Width, panel.Height));
        }
        else if (panel.Kind == "plot" && panel.Pixels is { } pixels &&
                 panel.Width > 0 && panel.Height > 0 && (long)panel.Width * panel.Height == pixels.Length)
        {
            var fitted = Fit(bounds, panel.Width, panel.Height);
            surface.Mono(fitted, pixels, panel.Width, panel.Height);
            hits.Add((fitted, panel.Name, panel.Width, panel.Height));
        }
        else if (panel.Kind is "text" or "dim" && panel.Lines is { } lines)
        {
            int ink = panel.Kind == "dim" ? VgaSurface.Dim : VgaSurface.White;
            int count = Math.Min(lines.Length, bounds.Height / ch);
            for (int i = Math.Max(0, (visible.Top - y) / ch); i < count && y + i * ch < visible.Bottom; i++)
                surface.Print(lines[i], x, y + i * ch, bounds.Width, ink);
            bounds.Height = count * ch;
            hits.Add((bounds, panel.Name, bounds.Width / cw, count));
        }
    }

    private static Rectangle Fit(Rectangle area, int width, int height)
    {
        double scale = Math.Min((double)area.Width / width, (double)area.Height / height);
        int w = Math.Max(1, (int)Math.Round(width * scale));
        int h = Math.Max(1, (int)Math.Round(height * scale));
        return new(area.X + (area.Width - w) / 2, area.Y + (area.Height - h) / 2, w, h);
    }

    internal (string Part, int X, int Y) Hit(Point client)
    {
        if (visible.Contains(client))
            foreach (var (bounds, name, width, height) in hits)
                if (bounds.Contains(client))
                    return (name, (int)((long)(client.X - bounds.X) * width / bounds.Width),
                        (int)((long)(client.Y - bounds.Y) * height / bounds.Height));
        return ("", 0, 0);
    }
}
