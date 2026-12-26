using System.Numerics;

namespace T80.Acoustics;

// A lower sampling budget for machines without GL 3.3. This changes only
// rendering. The probe always evaluates the same analytic field directly.
internal static class MistSoftware
{
    internal static void Render(ViewFrame f, Size frame, byte[] output)
    {
        Array.Clear(output);
        var r = f.Right / f.Scale;
        var u = f.Up / f.Scale;
        var d = f.Eye;
        var center = f.Center;
        float gain = f.Gain;
        float k = MathF.PI * f.Plan.Mode;
        float cp = MathF.Cos(f.Phase), sp = MathF.Sin(f.Phase) * f.Sense;
        static float Inv(float a) => MathF.CopySign(1 / Math.Max(Math.Abs(a), 1e-7f), a);
        var inv = new Vector3(Inv(d.X), Inv(d.Y), Inv(d.Z));
        int stride = Math.Max(1, (f.Volume.Width + 319) / 320);
        Parallel.For(0, (frame.Height + stride - 1) / stride, j =>
        {
            int y = j * stride;
            for (int x = 0; x < f.Volume.Width; x += stride)
            {
                var o = (x + .5f * stride - center.X) * r - (y + .5f * stride - center.Y) * u;
                var a = (-new Vector3(.5f) - o) * inv;
                var b = (new Vector3(.5f) - o) * inv;
                var lo = Vector3.Min(a, b);
                var hi = Vector3.Max(a, b);
                float from = Math.Max(lo.X, Math.Max(lo.Y, lo.Z)), to = Math.Min(hi.X, Math.Min(hi.Y, hi.Z));
                if (to <= from) continue;
                float sum = 0;
                int steps = 32 + 10 * f.Plan.Mode;
                float dt = (to - from) / steps;
                for (int m = 0; m < steps; m++)
                {
                    var p = o + d * (from + (m + .5f) * dt) + new Vector3(.5f);
                    float cx = MathF.Cos(p.X * k), cy = MathF.Cos(p.Y * k), cz = MathF.Cos(p.Z * k);
                    float real = cx - .5f * (cy + cz), im = .8660254f * (cy - cz), v2 = Math.Max(0, 3 - cx * cx - cy * cy - cz * cz);
                    float t = f.What switch
                    {
                        Quantity.Pulse => .5f * Math.Abs(cp * real + sp * im),
                        Quantity.Pressure => .5f * MathF.Sqrt(real * real + im * im),
                        Quantity.Speed => MathF.Sqrt(v2 / 3),
                        _ => .25f * (real * real + im * im + v2)
                    };
                    static float Band(float x) { float b = 1 / (1 + x * x); return b * b; }
                    sum += .28f * t * t + 3.3f * t * t * t * t + .62f * Band((t - .36f) * 44) + 1.25f * Band((t - .69f) * 37);
                }
                byte gray = (byte)(255 * (1 - MathF.Exp(-1.48f * gain * sum * dt)));
                for (int l = y; l < Math.Min(frame.Height, y + stride); l++)
                    output.AsSpan(l * frame.Width + x, Math.Min(f.Volume.Width - x, stride)).Fill(gray);
            }
        });
        var area = f.Section;
        for (int j = 0; j < area.Height; j++)
            for (int i = 0; i < area.Width; i++)
            {
                var p = new Vector3((i + .5f) / area.Width, 1 - (j + .5f) / area.Height, f.Probe.Z);
                var t = Cube.At(p, f.Plan.Mode, f.Sense).Level(f.What, f.Phase);
                output[(area.Y + j) * frame.Width + area.X + i] = (byte)(255 * (.025 + Math.Min(.58, .55 * gain * t)));
            }
    }
}
