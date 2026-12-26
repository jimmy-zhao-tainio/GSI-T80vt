using System.Numerics;

namespace T80.Stl;

// Pan in device pixels. Wheel magnification leaves the panned model center
// fixed on the screen, independent of the model's projection or rotation.
internal sealed class ModelNavigation
{
    internal double Scale { get; private set; } = 1;
    internal Vector2 Offset { get; private set; }

    internal void Reset()
    {
        Scale = 1;
        Offset = Vector2.Zero;
    }

    internal void Pan(int dx, int dy)
    {
        Offset = Vector2.Clamp(Offset + new Vector2(dx, dy), new(-1_000_000), new(1_000_000));
    }

    internal void Zoom(double wheelNotches)
    {
        if (double.IsFinite(wheelNotches))
            Scale = Math.Clamp(Scale * Math.Exp(.10 * wheelNotches), .05, 64);
    }
}
