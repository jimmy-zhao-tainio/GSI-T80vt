using T80.Analysis;
using static T80.VgaSurface;

namespace T80.Correlation;

internal sealed partial class ObservationField
{
    private readonly FlowSeries[][]? series;
    private readonly MatrixCamera flowCamera = new(Units, Units);
    private bool showChart;
    private int partner = -1, focus = -1;
    // A single input is already identified by its name and source pair.
    private bool HasFlow => series?[Index].Length > 0 && report.Rows[Index].Inputs is { Length: > 1 };
    internal bool Chart => showChart && HasFlow;
    private readonly record struct Band(int Input, int Line, float X, float Y, float H,
        float End, float To, float Height, bool Node = false);
    private readonly record struct Tag(float X, float Y, string Text, int Align, int Input);
    private readonly List<Band> bands = [];
    private readonly List<Tag> tags = [];
    private int layout = -1;
    private (int Size, double X, double Y, double Zoom, double Gain, int Row, int Member, int Focus, int Partner) flowFrame;
    private int Gate => report.Rows[Index].Cells[0].Sites[0].Line;
    private FlowInput[] Inputs => report.Rows[Index].Inputs!;

    private void ChangeView()
    {
        showChart = !showChart;
        drag = null;
        frame = default;
        flowFrame = default;
        selection = -2;
        fade.Reset();
    }

    private void LayoutFlow()
    {
        if (layout == Index) return;
        layout = Index;
        bands.Clear();
        tags.Clear();
        if (Instrument == "fork") Sankey(series![Index]);
        else Ribbon(series![Index]);
    }

    // One path per input, route and source line. A unit is a reference,
    // including multiple occurrences on the same line.
    private void Sankey(FlowSeries[] paths)
    {
        int n = paths.Length;
        var ids = Enumerable.Range(0, n).ToArray();
        var groups = new[] {
            ids.GroupBy(i => paths[i].Input).OrderBy(g => g.Key).ToArray(),
            ids.GroupBy(i => paths[i].Route).OrderBy(g => g.Key).ToArray(),
            ids.GroupBy(i => paths[i].Lines[0]).OrderBy(g => g.Key).ToArray()
        };
        int count = groups.Max(g => g.Length);
        float gap = Math.Min(.066f, .52f / count);
        float unit = Math.Min(.112f, (.86f - gap * (count - 1)) / paths.Sum(p => (float)p.Weights[0]));
        float[] xs = [.18f, .53f, .91f];
        var y = new float[n, 3];
        for (int j = 0; j < 3; j++)
        {
            var level = groups[j];
            float total = unit * paths.Sum(p => (float)p.Weights[0]);
            float top = .5f - (total + gap * (level.Length - 1)) / 2;
            foreach (var group in level)
            {
                float start = top;
                foreach (int i in group.OrderBy(i => j == 1 ? paths[i].Lines[0] : paths[i].Route))
                {
                    float h = paths[i].Weights[0] * unit;
                    y[i, j] = top + h / 2;
                    top += h;
                }
                int key = group.Key;
                string label = j switch { 0 => Inputs[key].Name, 1 => key == 0 ? "GUARD" : "CONTINUE", _ => key.ToString() };
                tags.Add(new(xs[j] + (j - 1) * .014f, j == 1 ? start - .023f : (start + top) / 2,
                    label, j - 1, j == 0 ? key : -1));
                top += gap;
            }
        }
        foreach (int i in ids)
        {
            var p = paths[i];
            float h = p.Weights[0] * unit;
            for (int j = 0; j < 2; j++)
                bands.Add(new(p.Input, p.Lines[0], xs[j], y[i, j], h, xs[j+1], y[i, j+1], h));
            for (int j = 0; j < 3; j++)
                bands.Add(new(p.Input, p.Lines[0], xs[j] - .004f, y[i, j], h, xs[j] + .004f, y[i, j], h, true));
        }
    }

    // Rank by remaining references at each source line. Zero width ends a
    // ribbon. The enumeration is a source site, not a sampled runtime event.
    private void Ribbon(FlowSeries[] tracks)
    {
        var lines = tracks[0].Lines;
        int n = lines.Length;
        float pitch = .80f / (n - 1);
        float unit = Math.Min(.16f, .72f / tracks.Sum(p => (float)p.Weights.Max()));
        var prev = new float[tracks.Length];
        for (int j = 0; j < n; j++)
        {
            float x = .13f + pitch * j;
            var order = Enumerable.Range(0, tracks.Length).OrderByDescending(i => tracks[i].Weights[j]).ToArray();
            float top = .5f - tracks.Sum(p => p.Weights[j] * unit) / 2;
            int line = lines[j];
            tags.Add(new(x, .954f, line.ToString(), 0, line == Gate ? -2 : -1));
            if (line == Gate) tags.Add(new(x, .045f, "FOREACH", 0, -2));
            foreach (int i in order)
            {
                var t = tracks[i];
                float h = t.Weights[j] * unit, mid = top + h / 2;
                float prior = j == 0 ? 0 : t.Weights[j-1] * unit;
                if (prior > 0 || h > 0)
                {
                    // Each strand terminates at the reference that contributes
                    // its width. Picking it visits that exact use.
                    int before = j == 0 ? 0 : t.Weights[j-1], now = t.Weights[j];
                    var uses = Inputs[t.Input].Uses;
                    for (int k = 0; k < Math.Max(before, now); k++)
                    {
                        int target = uses[uses.Length - 1 - k];
                        float to = mid + (k + .5f - now * .5f) * unit;
                        float from = prev[i] + (k + .5f - before * .5f) * unit;
                        if (j > 0)
                            bands.Add(new(t.Input, target, x - pitch, before == 0 ? mid : from,
                                k < before ? unit : 0, x, k < now ? to : top + h, k < now ? unit : 0));
                        if (k < now)
                        {
                            float width = Math.Min(pitch * .12f, line == Gate ? .0055f : .002f);
                            bands.Add(new(t.Input, target, x - width, to, unit, x + width, to, unit, true));
                        }
                    }
                    if (h > 0)
                    {
                        if (prior == 0) tags.Add(new(x - .012f, mid, Inputs[t.Input].Name, -1, t.Input));
                    }
                }
                prev[i] = mid;
                top += h;
            }
        }
    }

    private int SourceId(int line) => Array.FindIndex(rows[Index], id => sites[id].Evidence.Line == line);
    private void PickFlow(Point pt)
    {
        int size = Camera.Bounds.Width;
        if (hitMap.Length != size * size || layout != Index || flowFrame.Size != size) return;
        int b = hitMap[(pt.Y - Camera.Bounds.Y) * size + pt.X - Camera.Bounds.X] - 1;
        if ((uint)b >= bands.Count) return;
        var band = bands[b];
        var symbol = Inputs[band.Input];
        int x = SourceId(Instrument == "carry" ? symbol.Origin : Gate);
        int y = SourceId(band.Line == Gate && Instrument == "fork" ? symbol.Uses[0] : band.Line);
        if (x < 0 || y < 0) return;
        int other = rows[Index][y];
        if (x != member || partner != other || focus != band.Input)
            Select(Index, x, other, band.Input);
    }

    private void AimFlow()
    {
        if (focus >= 0 || Primary < 0) return;
        LayoutFlow();
        int line = sites[Primary].Evidence.Line;
        var band = bands.FirstOrDefault(b => b.Line == line || Inputs[b.Input].Origin == line);
        if (band.End > 0) Camera.Locate((int)(band.End * Units), (int)(band.To * Units));
        else Camera.Locate(Units / 2, Units / 2);
    }

    private void FlowLabels(VgaSurface font, Rectangle plot)
    {
        int w = font.CellWidth, h = font.CellHeight;
        var drawn = new List<Rectangle>();
        foreach (var tag in tags.OrderByDescending(t => t.Input == -2 || t.Input >= 0 && t.Input == focus))
        {
            var p = Projected(new(tag.X, tag.Y));
            if (p.X < 0 || p.X >= plot.Width || p.Y < 0 || p.Y >= plot.Height) continue;
            int width = Math.Min(tag.Text.Length * w, plot.Width);
            int x = plot.X + (int)p.X - (1 - tag.Align) * width / 2;
            x = Math.Clamp(x, plot.Left, plot.Right - width);
            var box = new Rectangle(x, plot.Top + (int)p.Y - h / 2, width, h);
            if (!plot.Contains(box) || drawn.Any(r => r.IntersectsWith(box))) continue;
            drawn.Add(box);
            font.Print(tag.Text, x, box.Y, width, tag.Input == -2 || tag.Input >= 0 && tag.Input == focus ? White : Dim);
        }
    }

    private void PaintFlow(Rectangle plot)
    {
        int side = plot.Width;
        var state = (side, Camera.Left, Camera.Top, Camera.Zoom, GainDb, Index, member, focus, partner);
        if (flowFrame == state) return;
        LayoutFlow();
        if (selectedPixels.Length != side * side || light.Length != side * side)
        {
            selectedPixels = new int[side * side];
            light = new float[selectedPixels.Length];
        }
        if (hitMap.Length != selectedPixels.Length) hitMap = new int[selectedPixels.Length];
        Array.Clear(light);
        Array.Clear(hitMap);
        int line = Primary < 0 ? -1 : sites[Primary].Evidence.Line;
        int marked = (partner >= 0 || line == Gate) && Secondary >= 0 ? sites[Secondary].Evidence.Line : line;
        for (int i = 0; i < bands.Count; i++)
        {
            var b = bands[i];
            bool hot = focus >= 0 ? b.Input == focus : line != Gate && (line == b.Line || Inputs[b.Input].Origin == line);
            var p = Projected(new(b.X, b.Y));
            var q = Projected(new(b.End, b.To));
            float span = Math.Max(.01f, q.X - p.X);
            float scale = (float)(Units / Camera.StepY);
            bool selected = b.Line == marked && (focus < 0 || hot);
            float strength = selected ? 3f : hot ? 1.65f : focus >= 0 ? .44f : 1f;
            float body = strength * (b.Node ? 1.65f : .07f + .035f * (b.Input * 7 % 5));
            int left = Math.Max(0, (int)Math.Floor(p.X)), right = Math.Min(side, (int)Math.Ceiling(q.X));
            for (int x = left; x < right; x++)
            {
                float t = Math.Clamp((x + .5f - p.X) / span, 0, 1);
                float slope = 6 * t * (1 - t) / span;
                t = t * t * (3 - 2 * t);
                float y = p.Y + (q.Y - p.Y) * t;
                float r = .5f * scale * (b.H + (b.Height - b.H) * t);
                float dr = (b.Height - b.H) * scale * .5f;
                float lo = slope * (q.Y - p.Y - dr), hi = slope * (q.Y - p.Y + dr);
                lo = MathF.Sqrt(1 + lo * lo);
                hi = MathF.Sqrt(1 + hi * hi);
                int first = Math.Max(0, (int)(y - r - lo)), last = Math.Min(side, (int)(y + r + hi + 1));
                for (int k = first; k < last; k++)
                {
                    float d = (r - MathF.Abs(k + .5f - y)) / (k + .5f < y ? lo : hi);
                    if (d < -1) continue;
                    int at = k * side + x;
                    float rim = Math.Max(0, 1 - MathF.Abs(d));
                    light[at] += body * Math.Clamp(d + .5f, 0, 1) + rim * strength * .76f;
                    if (d >= -.5f && (hitMap[at] == 0 || b.Node || hot)) hitMap[at] = i + 1;
                }
            }
        }
        float gain = (float)Math.Pow(10, GainDb / 20);
        for (int i = 0; i < light.Length; i++)
        {
            float a = light[i] * gain;
            selectedPixels[i] = Black | (int)(255 * a / (1 + a) + .5f) * 0x10101;
        }
        flowFrame = state;
    }
}
