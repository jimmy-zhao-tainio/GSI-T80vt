namespace T80.Correlation;

// The index and the live documents have different lifetimes. Only paths and
// source coordinates are used to enter Vi. No copy of the input is editable.
internal sealed class CorrelationView : IDisposable
{
    internal Recipe Recipe { get; }
    internal SourceIndex X { get; }
    internal SourceIndex Y { get; }
    internal Gap[] Gaps { get; }
    internal MatrixCamera Camera { get; }
    internal SourcePoint Column => X.Points[Camera.X];
    internal SourcePoint Row => Y.Points[Camera.Y];
    internal int Skipped => X.Skipped + (X == Y ? 0 : Y.Skipped);
    internal bool Accelerated => renderer?.Accelerated == true;
    internal double GainDb { get; private set; }
    private readonly FeatureScale across, down;
    private readonly (string Name, Weights Compare)[] modes;
    private int mode, gap = -1;
    private CorrelationRenderer? renderer;
    private readonly PlotFade fade = new();
    internal bool Animating => fade.Animating;
    private int[] pixels = [];
    private (int Size, double Left, double Top, double Zoom, int Mode, double Gain) rendered;
    private Point? drag;

    internal CorrelationView(CorrelationSnapshot snapshot)
    {
        var (recipe, x, y, gaps, horizontal, vertical) = snapshot;
        if (x.Points.Length == 0 || y.Points.Length == 0) throw new IOException("No source lines");
        Recipe = recipe;
        GainDb = recipe.GainDb;
        X = x;
        Y = y;
        Gaps = gaps;
        (across, down) = (horizontal, vertical);
        Camera = new(x.Points.Length, y.Points.Length);
        (string Name, Weights Compare)[] choices =
        [
            ("STRUCTURE", Weights.Structure),
            ("TOKENS", new(1, 0, 0, 0)),
            ("SHAPE", new(0, 1, 0, 0)),
            ("CONTEXT", new(0, 0, 1, 0)),
            ("NAMES", new(0, 0, 0, 1))
        ];
        string? known = choices.FirstOrDefault(c => c.Compare == recipe.Compare).Name;
        modes = [(known ?? (recipe.Compare.Table != null ? "LISP" : "MIX"), recipe.Compare),
            .. choices.Where(c => c.Compare != recipe.Compare)];
        if (gaps.Length != 0 && recipe.Background) NextGap(1);
    }

    internal static CorrelationView Build(Recipe recipe, CancellationToken token) =>
        new(CorrelationSnapshot.Read(recipe, token));

    internal void NextGap(int direction)
    {
        if (Gaps.Length == 0) return;
        gap = gap < 0 ? (direction < 0 ? Gaps.Length - 1 : 0) :
            (gap + direction + Gaps.Length) % Gaps.Length;
        var item = Gaps[gap];
        Camera.Locate(item.X, item.Y, center: true);
    }

    internal void Press(Point point)
    {
        if (!Camera.Bounds.Contains(point)) return;
        drag = point;
        Camera.Pick(point);
    }

    internal void Release() => drag = null;

    internal bool Move(Point point)
    {
        int x = Camera.X, y = Camera.Y;
        if (drag is Point last)
        {
            Camera.Pan(point.X - last.X, point.Y - last.Y);
            drag = point;
        }
        Camera.Pick(point);
        return drag.HasValue || x != Camera.X || y != Camera.Y;
    }

    internal void Scroll(Point point, bool horizontal, int delta)
    {
        if (!Camera.Bounds.Contains(point)) return;
        if (horizontal)
        {
            Camera.Pan(-delta, 0);
            Camera.Pick(point);
        }
        else Camera.Magnify(-delta / 300d, point);
    }

    internal void Gain(double delta) =>
        GainDb = Math.Clamp(GainDb + delta, Recipe.MinimumGain, Recipe.MaximumGain);

    internal void Key(string key)
    {
        switch (key)
        {
            case "[": Gain(-3); break;
            case "]": Gain(3); break;
            case "g": GainDb = 0; break;
            case "0" or "<Home>": Camera.Fit(); break;
            case "+" or "=" or " ": Camera.Magnify(1); break;
            case "-" or "_": Camera.Magnify(-1); break;
            case "<Tab>": mode = (mode + 1) % modes.Length; break;
            case "n": NextGap(1); break;
            case "N": NextGap(-1); break;
            case "h" or "<Left>": Camera.Locate(Camera.X - 1, Camera.Y); break;
            case "l" or "<Right>": Camera.Locate(Camera.X + 1, Camera.Y); break;
            case "k" or "<Up>": Camera.Locate(Camera.X, Camera.Y - 1); break;
            case "j" or "<Down>": Camera.Locate(Camera.X, Camera.Y + 1); break;
        }
    }

    internal string Describe()
    {
        float score = CorrelationRenderer.Score(Column.Print, Row.Print, modes[mode].Compare);
        string hit = gap >= 0 && Gaps[gap].X == Camera.X && Gaps[gap].Y == Camera.Y
            ? $"GAP {gap + 1}/{Gaps.Length}  x{Gaps[gap].Support}" : Gaps.Length == 1 ? "1 GAP" : $"{Gaps.Length} GAPS";
        return $"{modes[mode].Name}  {score * 100:F1}%  {GainDb:+0.#;-0.#;0} dB   {hit}   {X.Points.Length} x {Y.Points.Length}   " +
            $"{Camera.Zoom:F2}x" + (renderer == null ? "" : Accelerated ? "   GL" : "   CPU") +
            (Skipped == 0 ? "" : $"   {Skipped} SKIPPED");
    }

    internal void Draw(VgaSurface font, Rectangle area, string? error, long? ticks = null)
    {
        int w = font.CellWidth, h = font.CellHeight;
        if (area.Height < 2 * h || area.Width < 2 * w) { fade.Reset(); return; }
        var strip = new Rectangle(area.X, area.Bottom - h, area.Width, h);
        area.Height -= h;

        // A square first. Wide windows expose the two live source excerpts
        // down the right. Tall windows put them underneath the instrument.
        bool side = area.Width >= area.Height + 28 * w;
        int span = side ? area.Height :
            Math.Min(area.Width, Math.Max(area.Height / 2, area.Height - 8 * h));
        span = Math.Max(1, Math.Min(4096, span));
        var matrix = new Rectangle(area.X + (side ? 0 : (area.Width - span) / 2), area.Y, span, span);
        Camera.Place(matrix);
        fade.Begin(Camera, mode, GainDb, pixels, null, ticks);
        var key = (span, Camera.Left, Camera.Top, Camera.Zoom, mode, GainDb);
        if (rendered != key)
        {
            renderer ??= new CorrelationRenderer();
            if (pixels.Length != span * span) pixels = new int[span * span];
            var x = across.At(Camera.StepX);
            var y = down.At(Camera.StepY);
            renderer.Render(pixels, matrix.Size, x.Values, y.Values, modes[mode].Compare,
                Camera.Left / x.Stride, Camera.Top / y.Stride, Camera.StepX / x.Stride, Camera.StepY / y.Stride, GainDb);
            rendered = key;
        }
        fade.Blit(font, matrix, pixels);
        var p = Camera.Cursor;
        if (matrix.Contains(p))
        {
            for (int i = 0; i < span; i += 4 * font.Scale)
            {
                if (Math.Abs(matrix.X + i - p.X) > 3 * font.Scale && pixels[(p.Y - matrix.Y) * span + i] < VgaSurface.Dim)
                    font.Fill(new Rectangle(matrix.X + i, p.Y, 1, 1), VgaSurface.Dim);
                if (Math.Abs(matrix.Y + i - p.Y) > 3 * font.Scale && pixels[i * span + p.X - matrix.X] < VgaSurface.Dim)
                    font.Fill(new Rectangle(p.X, matrix.Y + i, 1, 1), VgaSurface.Dim);
            }
            foreach (int d in new[] { -1, 1 })
            {
                int offset = d * 4 * font.Scale;
                font.Fill(Rectangle.Intersect(matrix, new(p.X + offset, p.Y, font.Scale, font.Scale)), VgaSurface.White);
                font.Fill(Rectangle.Intersect(matrix, new(p.X, p.Y + offset, font.Scale, font.Scale)), VgaSurface.White);
            }
        }

        if (side)
        {
            int left = matrix.Right + w, height = area.Height / (2 * h) * h;
            Excerpt(font, new(left, area.Y, area.Right - left, height), 'X', Recipe.X, X, Camera.X);
            Excerpt(font, new(left, area.Y + height, area.Right - left, area.Height - height), 'Y', Recipe.Y, Y, Camera.Y);
        }
        else
        {
            int width = (area.Width - w) / (2 * w) * w;
            Excerpt(font, new(area.X, matrix.Bottom, width, area.Bottom - matrix.Bottom), 'X', Recipe.X, X, Camera.X);
            Excerpt(font, new(area.Right - width, matrix.Bottom, width, area.Bottom - matrix.Bottom), 'Y', Recipe.Y, Y, Camera.Y);
        }

        font.Fill(strip, VgaSurface.White);
        font.Print(" " + (error ?? Describe()), strip.X, strip.Y, strip.Width, VgaSurface.Black, VgaSurface.White);
    }

    private void Excerpt(VgaSurface font, Rectangle rect, char axis, string root, SourceIndex index, int cursor)
        => Excerpt(font, rect, axis, root, index.Points, cursor, fade);

    internal static void Excerpt(VgaSurface font, Rectangle rect, char axis, string root, SourcePoint[] lines, int cursor,
        PlotFade fade, string? revision = null, int companion = -1)
    {
        int w = font.CellWidth, h = font.CellHeight;
        if (rect.Height < h || rect.Width < 3 * w) return;
        var here = lines[cursor];
        string name = root == here.Path ? Path.GetFileName(root) : Path.GetRelativePath(root, here.Path);
        string file = revision == null ? $"{name}:{here.Line}" : $"{name}:{here.Line}  {revision}";
        if (companion >= 0) file += $"   Y {lines[companion].Line}";
        int room = rect.Width / w - 3;
        if (file.Length > room && room > 1) file = "~" + file[^(room - 1)..];
        font.Fill(new(rect.X, rect.Y, rect.Width, h), VgaSurface.Dim);
        font.Print($" {axis} {file}", rect.X, rect.Y, rect.Width, VgaSurface.Black, VgaSurface.Dim);
        int count = rect.Height / h - 1;
        if (count < 1) return;
        int center = companion < 0 ? cursor : (cursor + companion + 1) / 2;
        int first = center, end = center + 1;
        while (first > 0 && center - first < count / 2 && lines[first - 1].Path == here.Path) first--;
        while (end < lines.Length && end - first < count && lines[end].Path == here.Path) end++;
        while (first > 0 && end - first < count && lines[first - 1].Path == here.Path) first--;
        int digits = lines[end - 1].Line.ToString().Length;
        fade.Highlight(axis, rect.Y + (1 + cursor - first) * h);
        if (companion >= 0) fade.Highlight('Y', rect.Y + (1 + companion - first) * h);
        int indent = int.MaxValue;
        for (int i = first; i < end; i++)
            if (!string.IsNullOrWhiteSpace(lines[i].Text))
                indent = Math.Min(indent, lines[i].Text.Length - lines[i].Text.AsSpan().TrimStart().Length);
        for (int i = first; i < end; i++)
        {
            int y = rect.Y + (1 + i - first) * h;
            bool match = i == cursor || i == companion;
            int paper = fade.Paper(i == companion ? 'Y' : axis, y);
            if (paper != VgaSurface.Black) font.Fill(new(rect.X, y, rect.Width, h), paper);
            font.Print(lines[i].Line.ToString().PadLeft(digits), rect.X, y, rect.Width,
                match ? VgaSurface.Black : VgaSurface.Dim, paper);
            int margin = (digits + 1) * w;
            var raw = lines[i].Text.AsSpan(Math.Min(indent, lines[i].Text.Length));
            int limit = Math.Max(0, (rect.Width - margin) / w);
            string source = raw[..Math.Min(raw.Length, limit * 2)].ToString().Replace("\t", "    ");
            font.Print(source, rect.X + margin, y, rect.Width - margin,
                match ? VgaSurface.Black : VgaSurface.White, paper);
        }
    }

    public void Dispose() => renderer?.Dispose();
}
