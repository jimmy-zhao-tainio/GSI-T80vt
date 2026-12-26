using System.Globalization;
using System.Numerics;

namespace T80.Acoustics;

internal enum Quantity { Pulse, Pressure, Speed, Energy }

internal readonly record struct MistPlan(int Mode, int PeriodMs, int SideMm, int Gain)
{
    internal static MistPlan Parse(string value)
    {
        var fields = value.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        Span<int> v = stackalloc int[4];
        if (fields.Length != v.Length) throw new IOException("Expected mode, period, side, gain");
        for (int i = 0; i < fields.Length; i++)
            if (!int.TryParse(fields[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out v[i]))
                throw new IOException("Expected integer settings");
        if (v[0] is < 1 or > 5 || v[1] is < 300 or > 60000 ||
            v[2] is < 100 or > 100000 || v[3] is < -24 or > 24)
            throw new IOException("Mode 1-5, period 300-60000 ms, side 100-100000 mm, gain -24..24 dB");
        return new(v[0], v[1], v[2], v[3]);
    }

    internal double Hertz => 171500d * Mode / SideMm;
}

// Peak phasors with exp(-i omega t). Coordinates in side lengths, pressure
// in P, velocity in P/(rho c), mean energy in P²/(4K), intensity in P²/(2 rho c).
internal readonly record struct Reading(double Real, double Imaginary, double SpeedSquared, Vector3 Intensity)
{
    internal double Pressure => Math.Sqrt(Real * Real + Imaginary * Imaginary);
    internal double Energy => Real * Real + Imaginary * Imaginary + SpeedSquared;
    internal double Instant(double phase) => Real * Math.Cos(phase) + Imaginary * Math.Sin(phase);
    internal double Level(Quantity what, double phase) => what switch
    {
        Quantity.Pulse => Math.Abs(Instant(phase)) / 2,
        Quantity.Pressure => Pressure / 2,
        Quantity.Speed => Math.Sqrt(SpeedSquared / 3),
        _ => Energy / 4
    };
}

internal static class Cube
{
    internal static Vector3 Velocity(Vector3 p, int mode, int sense, double phase)
    {
        double k = Math.PI * mode, angle = sense * Math.Tau / 3;
        return new((float)(Math.Sin(k * p.X) * Math.Sin(phase)),
                   (float)(Math.Sin(k * p.Y) * Math.Sin(phase - angle)),
                   (float)(Math.Sin(k * p.Z) * Math.Sin(phase + angle)));
    }

    internal static Reading At(Vector3 p, int mode, int sense)
    {
        double k = Math.PI * mode, q = Math.Sqrt(.75) * sense;
        var (u, a) = Math.SinCos(k * p.X);
        var (v, b) = Math.SinCos(k * p.Y);
        var (w, c) = Math.SinCos(k * p.Z);
        return new(a - (b + c) * .5, q * (b - c), u * u + v * v + w * w,
            new((float)(q * u * (b - c)), (float)(q * v * (c - a)), (float)(q * w * (a - b))));
    }
}

internal readonly record struct ViewFrame(Rectangle Volume, Rectangle Section, float Yaw, float Pitch,
    float Zoom, Vector3 Probe, Quantity What, MistPlan Plan, float Phase, int Sense, Vector2 Offset = default)
{
    internal Vector2 Center => new Vector2(Volume.Width * .5f, Volume.Height * .5f) + Offset;
    internal Vector3 Right => new(MathF.Cos(Yaw), MathF.Sin(Yaw), 0);
    internal Vector3 Up => new(-MathF.Sin(Yaw) * MathF.Sin(Pitch), MathF.Cos(Yaw) * MathF.Sin(Pitch), MathF.Cos(Pitch));
    internal Vector3 Eye => Vector3.Cross(Right, Up);
    // A unit cube seen along its body diagonal spans sqrt(2) by
    // sqrt(8/3). Keep the opening scale at every orbit angle.
    internal float Scale => .935f * Zoom * Math.Min(Volume.Width / MathF.Sqrt(2),
        Volume.Height / MathF.Sqrt(8f / 3));
    internal float Gain => MathF.Pow(10, Plan.Gain / 20f);

    internal PointF Project(Vector3 unit)
    {
        var p = unit - new Vector3(.5f);
        return new(Center.X + Scale * Vector3.Dot(p, Right), Center.Y - Scale * Vector3.Dot(p, Up));
    }
}
