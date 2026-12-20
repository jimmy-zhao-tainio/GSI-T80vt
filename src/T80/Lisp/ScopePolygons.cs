namespace T80.Lisp;

// Composite the fills along each scanline before integrating pixel coverage.
// Adjacent polygons then share an edge without losing light to a dark seam.
internal static class ScopePolygons
{
    private const int Samples = 16;
    private readonly record struct Edge(int Start, int Stop, double X, double Slope, int Fill);
    private readonly record struct Crossing(double X, int Fill);

    internal static void Paint(ScopeFill[] fills, int width, int height, float sx, float sy, byte[] pixels)
    {
        var edges = new List<Edge>();
        int last = 0;
        int Row(double y) => (int)Math.Clamp(Math.Ceiling(y * Samples - .5), 0, height * Samples);
        for (int id = 0; id < fills.Length; id++)
        {
            var fill = fills[id];
            if (fill.Alpha == 0 || (fill.Alpha == null && fill.Ink <= 0)) continue;
            var xy = fill.Vertices;
            for (int i = 0, j = xy.Length - 2; i < xy.Length; j = i, i += 2)
            {
                double ax = xy[j] * sx, ay = xy[j + 1] * sy, bx = xy[i] * sx, by = xy[i + 1] * sy;
                if (ay > by) { (ax, bx) = (bx, ax); (ay, by) = (by, ay); }
                int start = Row(ay), stop = Row(by);
                if (start >= stop) continue;
                double slope = (bx - ax) / (by - ay);
                edges.Add(new(start, stop, ax + ((start + .5) / Samples - ay) * slope, slope / Samples, id));
                last = Math.Max(last, stop);
            }
        }
        if (edges.Count == 0) return;
        edges.Sort(static (a, b) => a.Start.CompareTo(b.Start));
        var active = new List<Edge>();
        var crossings = new List<Crossing>();
        var inside = new List<int>();
        var changes = new double[width];
        int next = 0;
        for (int row = edges[0].Start; row < last; row++)
        {
            while (next < edges.Count && edges[next].Start == row) active.Add(edges[next++]);
            crossings.Clear();
            for (int i = active.Count - 1; i >= 0; i--)
            {
                var e = active[i];
                if (row >= e.Stop)
                {
                    active[i] = active[^1];
                    active.RemoveAt(active.Count - 1);
                    continue;
                }
                double x = e.X + e.Slope * (row - e.Start);
                if (x < width) crossings.Add(new(Math.Max(0, x), e.Fill));
            }
            crossings.Sort(static (a, b) => a.X.CompareTo(b.X));
            inside.Clear();
            double previous = 0;
            for (int i = 0; i < crossings.Count;)
            {
                // Even-odd membership, in the order the operator drew the fills.
                double x = crossings[i].X;
                do
                {
                    int id = crossings[i++].Fill;
                    int at = inside.BinarySearch(id);
                    if (at >= 0) inside.RemoveAt(at);
                    else inside.Insert(~at, id);
                } while (i < crossings.Count && crossings[i].X == x);
                double shade = 0;
                foreach (int id in inside)
                {
                    var fill = fills[id];
                    shade = fill.Alpha is float alpha
                        ? shade + (fill.Ink - shade) * alpha
                        : Math.Max(shade, fill.Ink);
                }

                // A step at x affects the remaining fraction of this pixel
                // and all subsequent pixels. Sum the steps once per output row.
                int column = (int)x;
                double fraction = x - column, delta = shade - previous;
                changes[column] += delta * (1 - fraction);
                if (column + 1 < width) changes[column + 1] += delta * fraction;
                previous = shade;
            }
            if ((row + 1) % Samples != 0 && row + 1 != last) continue;
            int offset = row / Samples * width;
            double sum = 0;
            for (int x = 0; x < width; x++)
            {
                sum += changes[x];
                changes[x] = 0;
                int ink = (int)(sum * (255d / Samples) + .5);
                pixels[offset + x] = (byte)Math.Clamp(ink, pixels[offset + x], 255);
            }
        }
    }
}
