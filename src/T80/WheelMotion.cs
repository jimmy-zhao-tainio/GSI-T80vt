namespace T80;

// Keep the signed fraction of each step. A precision touchpad can emit
// many packets per detent, interleaved across the two axes.
internal sealed class WheelMotion
{
    private readonly WeakReference<object> target = new(null!);
    private int x, y;

    internal int Take(object receiver, bool horizontal, int delta, int units)
    {
        if (!target.TryGetTarget(out var previous) || previous != receiver)
        {
            target.SetTarget(receiver);
            x = y = 0;
        }
        ref int remainder = ref (horizontal ? ref x : ref y);
        int total = remainder + delta * units;
        remainder = total % 120;
        return total / 120;
    }
}
