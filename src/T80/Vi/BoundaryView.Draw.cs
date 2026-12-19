using T80.Analysis;
using T80.Correlation;
using static T80.VgaSurface;

namespace T80.Vi;

internal sealed partial class BoundaryView
{
    private int[] pixels = [], baseImage = [];
    private (int Parent, int Child)[] bands = [];
    private (Size Size, double Left, double Top, double Zoom, double Gain, bool Field) rendered;
    private (int Row, int Col, int Item) marked = (-1, -1, -1);

    internal void Draw(VgaSurface font, Rectangle area, string? error, long? ticks = null)
    {
        int w = font.CellWidth, h = lineHeight = font.CellHeight;
        if (area.Width < 8 * w || area.Height < h * 3) { fade.Reset(); return; }
        var strip = new Rectangle(area.X, area.Bottom - h, area.Width, h);
        area.Height -= h;
        font.Fill(strip, White);
        font.Print(" " + (error ?? Describe()), strip.X, strip.Y, strip.Width, Black, White);
        if (Map != null) { Map.Draw(font, area, Lines, ticks); return; }
        if (Rows == 0)
        {
            font.Print(report.Selector, area.X, area.Y, area.Width);
            foreach (var issue in report.Diagnostics.Take(area.Height / h - 1))
                font.Print(issue, area.X, area.Y += h, area.Width, Dim);
            return;
        }
        int width = Math.Min(area.Width / 2, Math.Max(area.Width / 3, area.Width - w * 46));
        int left = area.X + width + w, right = area.Right - left;
        camera.Place(new(area.X, area.Y + h, width, area.Height - h));
        fade.Begin(camera, field ? 1 : 0, gain, pixels, (row, column), ticks);
        Render();
        fade.Blit(font, Plot, pixels);
        // Fixed provider strip. Horizontal position is commit order, not elapsed time.
        for (int c = 0; c < Columns; c++)
        {
            int x = Plot.X + (int)((c * Units - camera.Left) / camera.StepX);
            if (x < Plot.Left || x >= Plot.Right) continue;
            int rise = report.Timeline[c].ProviderEdited ? 7 : 2;
            font.Fill(new Rectangle(x, area.Y + h - rise, 1, rise), c == column ? White : Dim);
            if (c == column) font.Fill(new Rectangle(x, area.Y + 1, Math.Min(Plot.Right - x, Math.Max(1, (int)(Units / camera.StepX))), 1), White);
        }
        int lines = area.Height / h, count = Math.Min(Rows, Math.Max(1, lines / 3));
        listFirst = Math.Clamp(row - count / 2, 0, Rows - count);
        list = new(left, area.Y, right, count * h);
        fade.Highlight('L', list.Y + (row - listFirst) * h);
        int y = list.Top;
        for (int r = listFirst; r < listFirst + count; r++, y += h)
        {
            var entry = report.Rows[r];
            var cell = entry.Cells[column];
            int paper = fade.Paper('L', y), ink = row == r ? Black : White;
            if (paper != Black) font.Fill(new Rectangle(left, y, right, h), paper);
            string measure = Commit.Available ? "." : "?";
            if (cell.Changes.Length != 0)
            {
                string state = cell.Changes[r == row ? item : 0].State;
                string mark = state switch { "added" => "+", "removed" => "-", "changed" => "~",
                    "rebound" => "!", "unknown" => "?", _ => "=" };
                measure = mark + cell.Changes.Count(change => change.State == state);
            }
            string label = Path.GetFileNameWithoutExtension(entry.Path);
            int room = Math.Max(0, right / w - 9);
            if (label.Length > room && room > 2) label = "~" + label[^(room - 1)..];
            font.Print($"{r + 1,3} {label}", left, y, Math.Max(0, right - 5 * w), ink, paper);
            if (right >= 5 * w)
                font.Print(measure.PadLeft(5), area.Right - 5 * w, y, 5 * w, row == r ? Black : Dim, paper);
        }
        int remain = lines - count;
        void Note(string line)
        {
            if (remain-- <= 0) return;
            font.Print(line, left, y, right, Dim);
            y += h;
        }
        Note(Commit.Subject);
        if (Site is not { } site) { Note(Commit.Available ? Consumer.Path : "UNAVAILABLE"); return; }
        int before = Cell.Changes.Count(x => x.Before is int b && report.Sites[b].Diagnostic == null);
        int after = Cell.Changes.Count(x => x.After is int a && report.Sites[a].Diagnostic == null);
        Note($"{before} > {after}   {(Cell.Edited ? "EDITED" : "UNTOUCHED")}   {(Change!.DeclarationChanged ? "DECL CHANGED" : "")}" +
            (site.Declarations.Length > 1 ? $"   {declaration + 1}/{site.Declarations.Length}" : ""));
        string symbol = site.Symbol.Split('(')[0];
        Note(site.Diagnostic ?? (site.Kind.ToUpperInvariant() + "  " + site.Symbol[(symbol.LastIndexOf('.') + 1)..]));
        if (remain < 1) return;
        int top = Target == null || remain < 4 ? remain : remain / 2;
        Excerpt(site.Use, 'X', top);
        if (Target is { } target && remain > top) Excerpt(target, 'Y', remain - top);

        void Excerpt(SourceLocation loc, char axis, int height)
        {
            var source = Lines(loc);
            int at = loc.Line - 1;
            int lo = Math.Max(0, at - height);
            SourcePoint[] points = [.. Enumerable.Range(lo, Math.Min(source.Length, at + height) - lo)
                .Select(i => new SourcePoint(loc.Path, i + 1, source[i], default))];
            CorrelationView.Excerpt(font, new(left, y, right, height * h), axis, loc.Path, points, at - lo, fade);
            y += height * h;
        }
    }

    private void Render()
    {
        int width = Plot.Width, height = Plot.Height;
        var state = (Plot.Size, camera.Left, camera.Top, camera.Zoom, gain, field);
        double scale = Math.Pow(10, gain / 20);
        int X(int c) => (int)Math.Floor((c + .5 - camera.Left) / camera.StepX);
        int Y(int lane) => (int)Math.Floor((lane + .5 - camera.Top) / camera.StepY);

        int Ink(int tone) => Black | Math.Min(255, (int)(tone * scale)) * 0x10101;

        // A maximum preserves a rare event when many lanes map to one pixel.
        void Dot(int x, int y, int ink)
        {
            if ((uint)x >= width || (uint)y >= height) return;
            int at = y * width + x;
            baseImage[at] = Math.Max(baseImage[at], Ink(ink));
        }

        if (rendered != state)
        {
            if (baseImage.Length != width * height) { baseImage = new int[width * height]; pixels = new int[width * height]; }
            if (bands.Length != height) bands = new (int, int)[height];
            Array.Fill(baseImage, Black);
            // Only continuing relationships get a floor in SPECTRUM. Cap it
            // before high gain can hide a faint trace in a bright rectangle.
            int floor = Math.Min(Ink(10), Black | 0x0a0a0a);
            int span = Math.Max(0, (int)(.5 * Units / camera.StepX));
            int radius = Math.Clamp(Math.Min(span / 2, (int)(.27 / camera.StepY)), 1, 5);
            for (int c = 0; c < Columns; c++)
            {
                int left = X(c * Units), right = X((c + 1) * Units - 1);
                if (right < 0 || left >= width) continue;
                int middle = X(c * Units + Units / 2);
                int gap = Math.Min(3, (right - left) / 16);
                Array.Clear(bands);
                for (int r = 0; r < Rows; r++)
                {
                    var cell = report.Rows[r].Cells[c];
                    for (int i = 0; i < cell.Changes.Length; i++)
                    {
                        var change = cell.Changes[i];
                        int x = field ? middle : X(positions[r][c][i]);
                        int y = Y(lanes[r][c][i]);
                        if (y < -radius || y >= height + radius) continue;
                        if (change.State == "unknown")
                        {
                            for (int k = -radius; k <= radius; k++) { Dot(x + k, y + k, 91); Dot(x - k, y + k, 91); }
                            continue;
                        }
                        int tone = change.DeclarationChanged ? 126 : cell.Edited ? 72 : 40;
                        // Pool by pixel before filling wide spans. A rebound
                        // belongs to the new target's lane only on the right.
                        if ((uint)y < height && (field || change.State is "retained" or "changed"))
                        {
                            ref var band = ref bands[y];
                            if (change.State is not ("added" or "rebound"))
                                band.Parent = Math.Max(band.Parent, tone);
                            if (change.State != "removed")
                                band.Child = Math.Max(band.Child, tone);
                        }
                        if (!field)
                        {
                            int tail = Math.Clamp(span / 2, 1, 44);
                            int start = change.State == "added" ? x : Math.Max(left, x - tail);
                            int end = change.State == "removed" ? x : Math.Min(right, x + tail);
                            for (int j = Math.Max(0, start); j <= Math.Min(width - 1, end); j++)
                            {
                                int intensity = tone * (tail - Math.Abs(x - j)) / tail;
                                Dot(j, y, intensity * intensity / tone);
                            }
                        }
                        int pulse = change.DeclarationChanged ? 179 : cell.Edited ? 122 : 78;
                        Dot(x, y, pulse);
                        if (change.State == "retained") continue;
                        for (int k = -radius; k <= radius; k++)
                        {
                            int d = radius - Math.Abs(k);
                            if (change.State == "added") { Dot(x, y + k, 226); Dot(x + k, y, 226); }
                            else if (change.State == "removed") { Dot(x + k, y + d, 175); Dot(x + k, y - d, 175); }
                            else if (change.State == "rebound") { Dot(x - 1, y + k, 238); Dot(x + 1, y + k, 238); }
                            else for (int j = -d; j <= d; j++) Dot(x + k, y + j, 240);
                        }
                    }
                }
                int startX = Math.Max(0, left + gap), endX = Math.Min(width - 1, right - gap);
                for (int y = 0; y < height; y++)
                {
                    var (parent, child) = bands[y];
                    if (parent == 0 && child == 0) continue;
                    int oldInk = field ? Ink(parent) : floor, newInk = field ? Ink(child) : floor;
                    for (int x = startX, at = y * width + x; x <= endX; x++, at++)
                        baseImage[at] = Math.Max(baseImage[at], x < middle ? oldInk : newInk);
                }
            }
            rendered = state;
            marked = (-1, -1, -1);
        }
        if (marked == (row, column, item)) return;
        marked = (row, column, item);
        baseImage.CopyTo(pixels, 0);
        int sx = X(Position), sy = Y(Lane);
        for (int i = -7; i <= 7; i++)
        {
            if (Math.Abs(i) < 3) continue;
            if ((uint)(sx + i) < width && (uint)sy < height) pixels[sy * width + sx + i] = White;
            if ((uint)sx < width && (uint)(sy + i) < height) pixels[(sy + i) * width + sx] = White;
        }
    }
}
