using T80.Analysis;

namespace T80.Correlation;

// A sparse grid. Equal keys share a cell, including keys whose readings
// disagree. Never overwrite an earlier observation with a later one.
internal sealed partial class ObservationField
{
    private sealed class ExpectGrid
    {
        internal readonly record struct Mark(int Row, int? Property, int X, int Y, int Level);
        private readonly Mark[][] marks;
        private readonly Dictionary<Point, List<int>> groups = [];
        internal readonly string[] Columns, Lines;
        internal readonly bool Matrix;
        internal int Width => Columns.Length;
        internal int Height => Lines.Length;

        private ExpectGrid(int count, int width, int height, bool matrix)
        {
            marks = new Mark[count][];
            Columns = new string[width];
            Lines = new string[height];
            Matrix = matrix;
        }

        private static int Level(string? state) => state switch { "same" => 1, "permitted" => 2, _ => 3 };

        internal static ExpectGrid ByRecord(Observation[] rows)
        {
            bool axes = rows[0].Projection?.X != null;
            int width = axes ? rows.Max(r => r.Projection!.X!.Index) : (int)Math.Ceiling(Math.Sqrt(rows.Length));
            int height = axes ? rows.Max(r => r.Projection!.Y!.Index) : (rows.Length + width - 1) / width;
            var grid = new ExpectGrid(rows.Length, width, height, false);
            var positions = new Dictionary<Point, int>();
            for (int i = 0; i < rows.Length; i++)
            {
                var cell = rows[i].Projection;
                int x = axes ? cell!.X!.Index - 1 : i % width;
                int y = axes ? cell!.Y!.Index - 1 : i / width;
                grid.marks[i] = [new(i, null, x, y, Level(rows[i].Detail))];
                if (!axes) continue;
                grid.Columns[x] = cell!.X!.Label;
                grid.Lines[y] = cell.Y!.Label;
                Point p = new(x, y);
                if (positions.TryAdd(p, i)) continue;
                if (!grid.groups.TryGetValue(p, out var group))
                    grid.groups.Add(p, group = [positions[p]]);
                group.Add(i);
            }
            return grid;
        }

        internal static ExpectGrid ByProperty(Observation[] rows)
        {
            int width = rows.SelectMany(r => r.Projection!.Properties!).Max(p => p.Name.Index);
            bool empty = rows.Any(r => r.Projection!.Properties!.Length == 0);
            var grid = new ExpectGrid(rows.Length, width + (empty ? 1 : 0), rows.Length, true);
            if (empty) grid.Columns[width] = "RECORD";
            for (int i = 0; i < rows.Length; i++)
            {
                var values = rows[i].Projection!.Properties!;
                grid.Lines[i] = (i + 1).ToString();
                grid.marks[i] = values.Length == 0 ? [new(i, null, width, i, Level(rows[i].Detail))] : new Mark[values.Length];
                for (int j = 0; j < values.Length; j++)
                {
                    int x = values[j].Name.Index - 1;
                    grid.Columns[x] = values[j].Name.Label;
                    grid.marks[i][j] = new(i, j, x, i, Level(values[j].Status));
                }
            }
            return grid;
        }

        internal List<int>? Group(int row)
        {
            var m = marks[row][0];
            return groups.GetValueOrDefault(new(m.X, m.Y));
        }

        // Keep all 262144 possible columns distinct even before zooming.
        internal const int Scale = 1 << 20;
        private const double Margin = .05, Extent = .92;
        private static int At(int slot, int n) => (int)(Scale * (Margin + Extent * (slot + .5) / n));
        internal Point Position(int index, int member)
        {
            var m = marks[index][Matrix ? member : 0];
            return new(At(m.X, Width), At(m.Y, Height));
        }

        internal double PitchX(MatrixCamera camera) => Extent * Scale / (camera.StepX * Width);
        internal double PitchY(MatrixCamera camera) => Extent * Scale / (camera.StepY * Height);
        internal float X(MatrixCamera camera, int slot) => (float)((At(slot, Width) + .5 - camera.Left) / camera.StepX - .5);
        internal float Y(MatrixCamera camera, int slot) => (float)((At(slot, Height) + .5 - camera.Top) / camera.StepY - .5);
        internal Mark[][] Marks => marks;

        // A compressed pixel can cover several readings. Pick the strongest
        // visible one, then the closest. Zoom separates coincident pixels.
        internal Mark? Pick(MatrixCamera camera, Point pt, int current)
        {
            int px = pt.X - camera.Bounds.X, py = pt.Y - camera.Bounds.Y;
            double dx = Math.Max(.55, PitchX(camera) / 2), dy = Math.Max(.55, PitchY(camera) / 2);
            Mark? best = null;
            double distance = double.MaxValue;
            int min = 0, max = marks.Length - 1;
            if (Matrix)
            {
                double y = ((camera.Top + (py + .5) * camera.StepY) / Scale - Margin) * Height / Extent;
                int reach = 2 + (int)(Math.Max(1.5, dy) / PitchY(camera));
                min = Math.Max(0, (int)y - reach);
                max = Math.Min(max, (int)y + reach);
            }
            for (int i = min; i <= max; i++)
            foreach (var m in marks[i])
            {
                double u = X(camera, m.X) - px, v = Y(camera, m.Y) - py;
                double halfHeight = Matrix && m.Level == 3 ? Math.Max(1.5, dy) : dy;
                if (Math.Abs(u) > dx || Math.Abs(v) > halfHeight) continue;
                double d = u * u + v * v;
                if (best is { } b && (b.Level > m.Level || b.Level == m.Level && d >= distance)) continue;
                best = m;
                distance = d;
            }
            var here = marks[current][0];
            if (!Matrix && best is { } hit && hit.X == here.X && hit.Y == here.Y)
                return null;
            return best;
        }
    }
}
