namespace T80.Correlation;

// A continuous source coordinate lies at the top/left edge of a cell.
// Sampling and picking both refer to the centre of a physical pixel.
internal sealed class MatrixCamera(int columns, int rows)
{
    internal int X { get; private set; } = (columns - 1) / 2;
    internal int Y { get; private set; } = (rows - 1) / 2;
    internal double Left { get; private set; }
    internal double Top { get; private set; }
    internal double Zoom { get; private set; } = 1;
    internal Rectangle Bounds { get; private set; } = new(0, 0, 1, 1);
    internal double StepX => columns / (Zoom * Bounds.Width);
    internal double StepY => rows / (Zoom * Bounds.Height);
    internal Point Cursor => new(Bounds.Left + (int)Math.Floor((X + .5 - Left) / StepX),
        Bounds.Top + (int)Math.Floor((Y + .5 - Top) / StepY));

    internal void Place(Rectangle rect) => Bounds = rect;

    internal void Fit()
    {
        Zoom = 1;
        Left = Top = 0;
    }

    private void Origin(double x, double y)
    {
        Left = Math.Clamp(x, 0, columns - columns / Zoom);
        Top = Math.Clamp(y, 0, rows - rows / Zoom);
    }

    internal void Pick(Point pt)
    {
        if (!Bounds.Contains(pt)) return;
        X = Math.Clamp((int)(Left + (pt.X - Bounds.X + .5) * StepX), 0, columns - 1);
        Y = Math.Clamp((int)(Top + (pt.Y - Bounds.Y + .5) * StepY), 0, rows - 1);
    }

    internal void Magnify(double stops, Point? at = null)
    {
        double x = at is { } p ? p.X - Bounds.X + .5 : (X + .5 - Left) / StepX;
        double y = at is { } q ? q.Y - Bounds.Y + .5 : (Y + .5 - Top) / StepY;
        double anchorX = Left + x * StepX, anchorY = Top + y * StepY;
        Zoom = Math.Clamp(Zoom * Math.Pow(2, stops), 1,
            Math.Max(16, 64.0 * Math.Max(columns, rows) / Bounds.Width));
        Origin(anchorX - x * StepX, anchorY - y * StepY);
        if (at is { } pt) Pick(pt);
    }

    internal void Pan(int dx, int dy) => Origin(Left - dx * StepX, Top - dy * StepY);

    internal void Locate(int x, int y, bool center = false)
    {
        X = Math.Clamp(x, 0, columns - 1);
        Y = Math.Clamp(y, 0, rows - 1);
        if (center || !Bounds.Contains(Cursor))
            Origin(X + .5 - columns / (2 * Zoom), Y + .5 - rows / (2 * Zoom));
    }
}
