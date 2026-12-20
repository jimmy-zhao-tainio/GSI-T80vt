using System.Numerics;
using static T80.VgaSurface;

namespace T80.Correlation;

internal sealed partial class ObservationField
{
    // Keep report order for navigation. The plot can put the earlier endpoint
    // first without reversing the two source excerpts in the editor.
    private sealed class Trace(int row, int occurrence, int a, int b)
    {
        public readonly int Row = row, Member = occurrence, A = a, B = b;
        public Vector2[] Samples = [];
    }
    private Trace[] traces = [];
    private string Style => Chart ? Kind + (Instrument == "fork" ? "  SANKEY" : "  RIBBON") :
        traces.Length == 0 ? Kind : "SPAN";
    private Trace? Current => traces.FirstOrDefault(t => t.Row == Index && (rows[Index].Length == 2 || t.Member == member));

    private Trace[] BuildSpans()
    {
        var pairs = new List<Trace>();
        for (int i = 0; i < rows.Length; i++)
        {
            var ids = rows[i];
            if (ids.Length < 2) continue;
            // A decision supplies up to three examples. Two sites make one
            // trace, three sites make a triangle with one trace per pair.
            for (int j = 0; j < (ids.Length == 2 ? 1 : ids.Length); j++)
            {
                int a = ids[j], b = ids[(j + 1) % ids.Length];
                if (sites[a].X > sites[b].X) (a, b) = (b, a);
                pairs.Add(new Trace(i, j, a, b));
            }
        }
        if (pairs.Count == 0) return [];

        string FileOf(int id) => sites[id].Evidence.Path;
        string FolderOf(int id) => Path.GetDirectoryName(FileOf(id)) ?? "";
        var pos = new float[sites.Length];
        float extent = 0;
        int last = -1;
        foreach (int id in Enumerable.Range(0, sites.Length).OrderBy(n => sites[n].X))
        {
            if (last >= 0)
                extent += FolderOf(last) != FolderOf(id) ? 5 : FileOf(last) != FileOf(id) ? 1.8f : 1;
            pos[id] = extent;
            last = id;
        }
        for (int i = 0; i < pos.Length; i++) pos[i] = (pos[i] + .5f) / (extent + 1);

        foreach (var trace in pairs)
        {
            int a = trace.A, b = trace.B;
            bool exact = string.Equals(sites[a].Source?.Text.Trim(), sites[b].Source?.Text.Trim(), StringComparison.Ordinal);
            float d = .47f * (pos[b] - pos[a]), mid = .5f + .47f * (pos[b] + pos[a] - 1);
            float h = MathF.Sqrt(.46f * d);
            var vertices = trace.Samples = new Vector2[129];
            for (int i = 0; i < vertices.Length; i++)
            {
                float t = i / 128f;
                vertices[i] = new(mid - d * MathF.Cos(MathF.PI * t), .5f + (exact ? -h : h) * MathF.Sin(MathF.PI * t));
            }
        }
        return [.. pairs];
    }

    private Vector2 Projected(Vector2 p) => new((float)((p.X * Units - Camera.Left) / Camera.StepX),
        (float)((p.Y * Units - Camera.Top) / Camera.StepY));
    private bool tracking;
    private void AimAtPair()
    {
        if (tracking || Current is not { } pair) return;
        var mid = pair.Samples[64];
        Camera.Locate((int)(mid.X * Units), (int)(mid.Y * Units));
    }

    private int[] hitMap = [];
    private void PickCurve(Point p)
    {
        float closest = 100;
        int target = -1, side = Camera.Bounds.Width;
        if (hitMap.Length != side * side) return;
        int x = p.X - Camera.Bounds.X, y = p.Y - Camera.Bounds.Y;
        for (int i = -8; i <= 8; i++)
            for (int j = -8; j <= 8; j++)
            {
                if ((uint)(x + i) >= side || (uint)(y + j) >= side || i * i + j * j >= closest) continue;
                int slot = hitMap[(y + j) * side + x + i] - 1;
                if (slot < 0 || slot >= traces.Length) continue;
                closest = i * i + j * j;
                target = slot;
            }
        if (target < 0) return;
        var trace = traces[target];
        if (Index == trace.Row && member == trace.Member) return;
        tracking = true;
        try { Select(trace.Row, trace.Member); } finally { tracking = false; }
    }

    private (int, int) shown = (-1, -1);
    private void PaintTraces(Rectangle plot)
    {
        int side = plot.Width;
        var state = (side, Camera.Left, Camera.Top, Camera.Zoom, GainDb);
        if (frame != state)
        {
            if (pixels.Length != side * side)
            {
                pixels = new int[side * side]; selectedPixels = new int[side * side];
                light = new float[side * side];
            }
            if (hitMap.Length != side * side) hitMap = new int[side * side];
            Array.Clear(light); Array.Clear(hitMap);
            float gain = (float)Math.Pow(10, GainDb / 20);
            float ink = gain * .86f;
            for (int i = 0; i < traces.Length; i++)
            {
                float level = Instrument != "pair" ? ink : gain * (Different(report.Rows[traces[i].Row]) ? 1.18f : .29f);
                PaintTrace(i, level, false);
            }
            for (int i = 0; i < pixels.Length; i++)
            {
                float value = light[i];
                pixels[i] = Black | ((int)(255 * value / (1 + value) + .5f) * 0x10101);
            }
            frame = state;
            shown = (-1, -1);
        }
        if (shown != (Index, member))
        {
            shown = (Index, member);
            pixels.CopyTo(selectedPixels, 0);
            Array.Clear(light);
            if (Current is { } pair) PaintTrace(Array.IndexOf(traces, pair), Instrument == "pair" ? 2.5f : 1.85f, true);
        }
    }

    private void PaintTrace(int index, float intensity, bool highlight)
    {
        var line = traces[index].Samples;
        int side = Camera.Bounds.Width;
        void Hit(int x, int y, float weight)
        {
            if ((uint)x >= side || (uint)y >= side || weight <= .0001f) return;
            int p = y * side + x;
            if (highlight)
            {
                light[p] += weight;
                int c = (int)Math.Min(255, light[p] * 255);
                selectedPixels[p] = Math.Max(selectedPixels[p], Black | (c * 0x10101));
            }
            else
            {
                if (weight >= .09f * intensity || hitMap[p] == 0) hitMap[p] = index + 1;
                light[p] += weight;
            }
        }
        void End(Vector2 pt)
        {
            int x = (int)MathF.Round(pt.X), y = (int)MathF.Round(pt.Y);
            int radius = highlight ? 3 : 1;
            for (int j = -radius; j <= radius; j++) for (int k = -radius; k <= radius; k++)
                {
                    float amount = Math.Clamp(radius + .45f - MathF.Sqrt(j * j + k * k), 0, 1);
                    Hit(x + j, y + k, amount * (highlight ? 2f : 1.75f));
                }
        }
        if (Instrument == "pair")
        {
            var mid = Projected(line[64]);
            int radius = highlight ? 6 : Different(report.Rows[traces[index].Row]) ? 3 : 0;
            for (int i = -radius; i <= radius; i++)
                Hit((int)MathF.Round(mid.X) + i, (int)MathF.Round(mid.Y), radius == 0 ? .8f : 5);
        }
        var prev = Projected(line[0]);
        End(prev);
        for (int i = 1; i < line.Length; i++)
        {
            Vector2 pt = Projected(line[i]);
            var a = prev;
            prev = pt;
            float dx = pt.X - a.X, dy = pt.Y - a.Y;
            if (Math.Min(a.X, pt.X) > side || Math.Min(a.Y, pt.Y) > side || Math.Max(a.X, pt.X) < -1 || Math.Max(a.Y, pt.Y) < -1) continue;
            bool vertical = Math.Abs(dy) > Math.Abs(dx);
            if (vertical) { (a.X, a.Y) = (a.Y, a.X); (pt.X, pt.Y) = (pt.Y, pt.X); }
            if (a.X > pt.X) (a, pt) = (pt, a);
            float dist = pt.X - a.X;
            if (dist < .00001f) continue;
            float m = (pt.Y - a.Y) / dist;
            float strength = intensity * MathF.Sqrt(1 + m * m);
            int from = Math.Max(0, (int)MathF.Floor(a.X + .5f));
            int to = Math.Min(side - 1, (int)MathF.Floor(pt.X + .5f));
            for (int x = from; x <= to; x++)
            {
                float cover = Math.Min(pt.X, x + .5f) - Math.Max(a.X, x - .5f);
                float y = a.Y + (Math.Clamp(x, a.X, pt.X) - a.X) * m;
                int yy = (int)MathF.Floor(y);
                float f = y - yy;
                float z = cover * strength;
                if (vertical) { Hit(yy, x, z * (1 - f)); Hit(yy + 1, x, z * f); }
                else { Hit(x, yy, z * (1 - f)); Hit(x, yy + 1, z * f); }
            }
        }
        End(prev);
    }
}
