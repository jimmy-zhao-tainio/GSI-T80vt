using System.Text;

namespace T80.Lisp;

// A leaf keeps its input index. Moving the cursor changes only its ink,
// never the ordering of the strips or their hit regions.
internal sealed class InspectionMap
{
    private readonly record struct Tile(int Index, Rectangle Box, int Paper, string Label, int TextWidth);
    private readonly List<Tile> tiles = [];
    private IReadOnlyList<decimal>? values;
    private IReadOnlyList<string>? names;
    private Rectangle bounds;
    private int scale;

    // Squarify descending weights along the short side of the open field.
    // Work in continuous pixels and round shared edges only once. Even a
    // subpixel strip advances the partition, without borrowing from its peers.
    internal static IEnumerable<(int Index, Rectangle Box)> Layout(Size size, IReadOnlyList<decimal> weights)
    {
        if (size.Width <= 0 || size.Height <= 0) yield break;
        var order = new List<int>(weights.Count);
        double total = 0;
        for (int i = 0; i < weights.Count; i++)
        {
            if (weights[i] <= 0) continue;
            order.Add(i);
            total += (double)weights[i];
        }
        if (order.Count == 0) yield break;

        double scale = (double)size.Width * size.Height / total;
        double Area(int i) => (double)weights[order[i]] * scale;
        double x = 0, y = 0;
        int left = 0, top = 0;
        for (int first = 0; first < order.Count && left < size.Width && top < size.Height;)
        {
            bool vertical = size.Width - x >= size.Height - y;
            double side = vertical ? size.Height - y : size.Width - x;
            double largest = Area(first);
            // At a given strip thickness the largest and smallest tiles
            // determine the worst aspect ratio of any tile in this strip.
            double Worst(double sum, double smallest)
            {
                double thickness = sum / side;
                double square = thickness * thickness;
                return Math.Max(largest / square, square / smallest);
            }

            int end = first + 1;
            double sum = largest, worst = Worst(sum, largest);
            while (end < order.Count)
            {
                double next = Area(end);
                double ratio = Worst(sum + next, next);
                if (ratio > worst) break;
                sum += next;
                worst = ratio;
                end++;
            }

            double origin = vertical ? y : x;
            if (vertical) x = end == order.Count ? size.Width : Math.Min(size.Width, x + sum / side);
            else y = end == order.Count ? size.Height : Math.Min(size.Height, y + sum / side);
            int right = vertical ? (int)Math.Round(x) : size.Width;
            int bottom = vertical ? size.Height : (int)Math.Round(y);
            int start = vertical ? top : left;
            double used = 0;
            for (int i = first; i < end; i++)
            {
                used += Area(i);
                int edge = (int)Math.Round(origin + side * (used / sum));
                if (edge > start && right > left && bottom > top)
                {
                    var box = vertical ? Rectangle.FromLTRB(left, start, right, edge)
                                       : Rectangle.FromLTRB(start, top, edge, bottom);
                    yield return (order[i], box);
                }
                start = edge;
            }
            if (vertical) left = right;
            else top = bottom;
            first = end;
        }
    }

    private static string Caption(string name, int columns)
    {
        if (columns < 3) return "";
        if (name.Length <= columns) return name;
        // A shared path prefix often occupies the entire label. Keep as
        // many complete trailing components as fit, down to the leaf.
        string path = name.TrimEnd('/', '\\');
        int separator = path.LastIndexOfAny(['/', '\\']);
        if (separator >= 0)
        {
            if (path.Length <= columns) return path;
            int first = path.Length - columns - 1;
            int from = path.AsSpan(first).IndexOfAny('/', '\\');
            if (from >= 0) return path[(first + from + 1)..];
            name = path[(separator + 1)..];
        }
        if (name.Length <= columns) return name;
        int extension = name.LastIndexOf('.');
        if (extension > 0 && extension <= columns && name.Length - extension <= 6) return name[..extension];
        return "";
    }

    private void Prepare(VgaSurface font, Size size, IReadOnlyList<string> labels, IReadOnlyList<decimal> weights)
    {
        tiles.Clear();
        double maximum = 0;
        foreach (var (index, box) in Layout(size, weights))
        {
            var tile = box;
            if (tile.Width > 1 && tile.Right < size.Width) tile.Width--;
            if (tile.Height > 1 && tile.Bottom < size.Height) tile.Height--;
            if (maximum == 0) maximum = (double)weights[index];
            double strength = Math.Min(1, (double)weights[index] / maximum);
            int level = 25 + (int)Math.Round(75 * Math.Pow(strength, .32));
            int paper = VgaSurface.Black | level * 0x010101;
            string label = tile.Height >= 2 * font.CellHeight && index < labels.Count
                ? Caption(labels[index], tile.Width / font.CellWidth - 2) : "";
            tiles.Add(new Tile(index, tile, paper, label, label.EnumerateRunes().Count() * font.CellWidth));
        }
    }

    internal void Draw(VgaSurface font, Rectangle area, IReadOnlyList<string> labels,
        IReadOnlyList<decimal> weights, int selected)
    {
        if (area.Size != bounds.Size || scale != font.Scale ||
            !ReferenceEquals(names, labels) || !ReferenceEquals(values, weights))
        {
            Prepare(font, area.Size, labels, weights);
            names = labels;
            values = weights;
            scale = font.Scale;
        }
        bounds = area;
        font.Fill(area, VgaSurface.Black);
        foreach (var tile in tiles)
        {
            var box = tile.Box;
            box.Offset(area.Location);
            bool active = tile.Index == selected;
            int paper = active ? VgaSurface.White : tile.Paper;
            font.Fill(box, paper);
            if (tile.TextWidth == 0) continue;
            int x = box.Left + (box.Width - tile.TextWidth) / 2;
            int y = box.Top + (box.Height - font.CellHeight) / 2;
            font.Print(tile.Label, x, y, tile.TextWidth, active ? VgaSurface.Black : VgaSurface.White, paper);
        }
    }

    internal int Hit(Point point)
    {
        if (bounds.Contains(point))
        {
            var local = new Point(point.X - bounds.X, point.Y - bounds.Y);
            foreach (var tile in tiles)
                if (tile.Box.Contains(local)) return tile.Index;
        }
        return -1;
    }
}
