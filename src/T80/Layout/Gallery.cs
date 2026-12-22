using T80.Views;
using UI.Controls;
using UI.Structures;

namespace T80.Layout;

internal readonly record struct Placement(Tile Tile, Rectangle Body)
{
    internal Placement At(int x, int y)
    {
        var body = Body;
        body.Offset(x, y);
        return new(Tile, body);
    }
}

// Pack horizontally in pixels and vertically in terminal rows. The box engine
// distributes the available rows between wrapped lines using their requests.
internal sealed class Gallery(long beforeLine, string[] paths) : IDisposable
{
    internal long BeforeLine { get; set; } = beforeLine;
    internal Tile[] Tiles { get; } = paths.Select(path => new Tile(path)).ToArray();
    internal Gallery(long beforeLine, Lisp.Result result) : this(beforeLine, Array.Empty<string>()) =>
        Tiles = [new Tile("") { Result = result }];
    internal Gallery(long beforeLine, Weather.WeatherView weather) : this(beforeLine, Array.Empty<string>()) =>
        Tiles = [new Tile("") { Weather = weather }];
    internal int Height { get; private set; }
    internal Placement[] Children { get; private set; } = [];
    private (int, int, int, int?)? previous;

    internal void Arrange(int width, int height, int unit)
    {
        // A live text instrument may grow into a plot or shrink back to a
        // single line in response to an event, without a window resize.
        var request = (width, height, unit, Tiles.Length == 1 ? Tiles[0].Result?.Rows : null);
        if (previous == request) return;
        // A decoded image or text file can change its request without a resize.
        previous = Tiles.All(t => t.Loaded) ? request : null;

        int row = 16 * unit;
        // Keep the command and prompt on the grid. Leave one row above the
        // gallery and one after each packed line, sharing the gap at wraps.
        // On short screens keep at least one row of content.
        int capacity = Math.Max(1, height / row - 2);
        int leading = capacity > 1 ? 1 : 0;
        int available = capacity - leading;
        int gap = available > 1 ? 1 : 0;
        int limit = available - gap;
        // Keep tall previews usable when more than two lines wrap. Additional
        // lines stay in scrollback instead of shrinking every pane to a strip.
        int minimum = Math.Max(1, available / 2 - gap);
        int tileWidth = Math.Min(width, 40 * 8 * unit);
        var root = new BoxHorizontal { Wrap = true };
        root.HorizontalScrollbar.Mode = root.VerticalScrollbar.Mode = ScrollbarMode.Hidden;
        foreach (var item in Tiles)
        {
            int rows = Math.Clamp(item.TextRows ?? (item.Loaded ? limit : minimum), 1, limit);
            var tile = new BoxVertical { ExpandCross = true };
            var body = new Viewport(item, rows, row, Tiles.Length > 1 && item.IsModel);
            body.UserMinSize.Width = tileWidth;
            body.UserMinSize.Height = Math.Min(body.RowsAt(tileWidth), minimum);
            tile.Pack(body);
            if (gap != 0)
            {
                var space = new BoxHorizontal();
                space.UserMinSize.Height = gap;
                tile.Pack(space);
            }
            root.Pack(tile);
        }

        root.Layout(width, available);
        Height = (leading + root.ContentSize.Height) * row;
        Children = new Placement[Tiles.Length];
        for (int i = 0; i < Tiles.Length; i++)
        {
            var parent = root.Children[i];
            var body = parent.Children[0];
            int w = Math.Max(1, body.LayoutSize.Width - row);
            int h = body.LayoutSize.Height * row;
            // Only the following terminal line rounds up to the grid.
            if (Tiles[i].ImageHeight(w) is int pixels) h = Math.Min(h, pixels);
            Children[i] = new(Tiles[i], new Rectangle(
                parent.LayoutPosition.X + body.LayoutPosition.X + 8 * unit,
                (leading + parent.LayoutPosition.Y + body.LayoutPosition.Y) * row,
                w, h));
        }
    }

    private sealed class Viewport : BoxHorizontal
    {
        private readonly Tile item;
        private readonly int requestedRows, cellHeight;
        private readonly bool square;

        internal Viewport(Tile item, int requestedRows, int cellHeight, bool square)
        {
            this.item = item;
            this.requestedRows = requestedRows;
            this.cellHeight = cellHeight;
            this.square = square;
            ExpandMain = true;
            HorizontalScrollbar.Mode = VerticalScrollbar.Mode = ScrollbarMode.Hidden;
        }

        internal int RowsAt(int width)
        {
            // Two cell-wide margins together occupy one cell height.
            if (item.ImageHeight(Math.Max(1, width - cellHeight)) is int pixels)
                return Math.Min(requestedRows, (pixels + cellHeight - 1) / cellHeight);
            return requestedRows;
        }

        protected override UI.Structures.Size MeasureContent(int width, int height)
        {
            // A model's scale is limited by the shorter axis of its pane.
            int preferred = square ? Math.Min(requestedRows, Math.Max(1, width / cellHeight - 1)) : RowsAt(width);
            return new(UserMinSize.Width, preferred);
        }
    }

    public void Dispose()
    {
        foreach (var tile in Tiles) tile.Dispose();
    }
}
