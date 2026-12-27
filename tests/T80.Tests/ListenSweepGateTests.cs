using System.Numerics;
using T80.Audio;
using Xunit;
using Xunit.Abstractions;

namespace T80.Tests;

// One direct arrival and a 20 Hz mode. Assess the signed pressure before
// magnitude, row-zero normalization or smoothing can conceal a phase error.
public sealed class ListenSweepGateTests(ITestOutputHelper output)
{
    private const int Rate = 48000, Ramp = 2880, End = 24000, Bin = 14, Size = 32768;
    private const double Omega = 2 * Math.PI * 20 / Rate;
    private static readonly Complex Pole = Complex.FromPolarCoordinates(Math.Exp(-10d / Rate), Omega);

    // Inverse transform of a low-pass with a raised-cosine edge [a,b].
    // The two removable limits occur at n=0 and |n|=Rate/(2*(b-a)).
    private static double LowPass(int n, int a, int b)
    {
        if (n == 0) return (a + b) / (double)Rate;
        double t = (double)n / Rate, x = (b-a)*t;
        double factor = 2*(b-a)*Math.Abs(n) == Rate ? Math.PI/4 :
            Math.Cos(Math.PI*x) / (1-4*x*x);
        return Math.Sin(Math.PI*(a+b)*t) / (Math.PI*n) * factor;
    }

    // Independent time-domain prediction of B h. Integrate the mode from
    // -2 s to include the filter's pre-ringing (20 decay constants).
    // No FFT, inverse sweep or production window code in the reference.
    private static double[] Filtered(int sign)
    {
        var pressure = new double[Ramp + End];
        Complex state = 0;
        for (int n = -2*Rate; n < End; n++)
        {
            double direct = LowPass(n,19200,20000) - LowPass(n,10,18);
            state = Pole*state + direct;
            if (n >= -Ramp) pressure[n+Ramp] = direct + sign * (20d/Rate) * state.Imaginary;
        }
        return pressure;
    }

    private static double Field(int n, int sign) => n < 0 ? 0 : n == 0 ? 1 :
        sign * (20d/Rate) * Math.Exp(-10d*n/Rate) * Math.Sin(Omega*n);

    private static double Rise(int i) => i <= 0 ? 0 : i >= Ramp ? 1 :
        Math.Pow(Math.Sin(Math.PI*i/(2*Ramp)), 2);

    private sealed record Reading(Complex Reference, Complex Error, double ReferenceNorm,
        double ErrorNorm, double BeforeFraction, double[]? ErrorSamples);

    private Dictionary<int,Reading> Measure(int sign)
    {
        var sweep = new ListenSweep(Rate, startHz: 10);
        var capture = new float[8 * Rate];
        Complex state = 0;
        int lead = 3 * Rate / 5;
        for (int i = 0; i + lead < capture.Length; i++)
        {
            double x = i < sweep.Signal.Length ? sweep.Signal[i] : 0;
            state = state * Pole + x;
            capture[i+lead] = (float)(x + sign * (20d/Rate) * state.Imaginary);
        }

        // At this clock the 20 Hz column overlaps only bin 14 (20.5078125 Hz).
        // Reference phase to the arrival rather than the FFT's buffer origin.
        var filtered = Filtered(sign);
        var rows = new Dictionary<int,Reading>();
        var rotation = Complex.FromPolarCoordinates(1, Math.Tau*Bin*Ramp/Size);
        var basis = Enumerable.Range(0, Ramp+End).Select(i =>
            Complex.FromPolarCoordinates(1, -Math.Tau*Bin*(i-Ramp)/Size)).ToArray();
        void Inspect(int ms, int origin, ReadOnlySpan<double> pressure, ReadOnlySpan<Complex> spectrum)
        {
            Assert.Equal(Ramp, origin);
            Assert.Equal(Ramp+End, pressure.Length);
            Assert.Equal(Size, spectrum.Length);
            int delay = ms * Rate / 1000;
            var errors = ms == 60 ? new double[pressure.Length] : null;
            Complex reference = 0;
            double norm = 0, error = 0, before = 0, residual = 0;
            for (int i = 0; i < pressure.Length; i++)
            {
                double w = Rise(i-delay) * Rise(pressure.Length-1-i);
                double field = w * Field(i-origin, sign);
                reference += basis[i] * field;
                double e = pressure[i]-field, r = pressure[i]-w*filtered[i];
                if (errors != null) errors[i] = e;
                norm += field*field;
                error += e*e;
                if (i-origin < delay) before += e*e;
                residual += r*r;
            }
            // Absolute L2 tolerance covers the float capture and the small
            // difference between the periodic DFT and the infinite kernel.
            Assert.InRange(Math.Sqrt(residual), 0, 1e-7);
            var delta = spectrum[Bin]*rotation - reference;
            rows.Add(ms, new(reference, delta, Math.Sqrt(norm), Math.Sqrt(error), before/error, errors));
            if (ms is 0 or 55 or 60 or 200)
                output.WriteLine($"sign {sign,2}  {ms,3} ms  signed error {delta:G9}  |e| {Math.Sqrt(error):G9}  |FIELD| {Math.Sqrt(norm):G9}");
        }
        sweep.Analyze(capture, inspect: Inspect, inversion: ListenSweep.Inversion.ReferenceV1);
        Assert.Equal(61, rows.Count);
        return rows;
    }

    [Fact]
    public void SixtyMillisecondGateSeparatesDirectLeakageFromModeDistortion()
    {
        var direct = Measure(0);
        var plus = Measure(1);
        var minus = Measure(-1);
        var d = direct[60];
        var p = plus[60];
        var m = minus[60];
        // The dry FIELD vanishes here. Keep errors in absolute units, then
        // use the gated mode as the common reference for the two components.
        Assert.Equal(0d, d.ReferenceNorm);
        Assert.Equal(-p.Reference, m.Reference);
        var modeError = (p.Error - m.Error) / 2;
        var modeSamples = p.ErrorSamples!.Zip(m.ErrorSamples!, (a, b) => (a-b)/2);
        double modeNorm = Math.Sqrt(modeSamples.Sum(x => x*x));
        Assert.InRange(((p.Error + m.Error)/2 - d.Error).Magnitude, 0, 1e-7);
        Assert.InRange((d.Error - new Complex(.082417488,-.029403131)).Magnitude, 0, 1e-7);
        Assert.InRange((modeError - new Complex(.021826144,-.007063079)).Magnitude, 0, 1e-7);
        Assert.Equal(.003920039, d.ErrorNorm, 1e-8);
        Assert.Equal(.001076970, modeNorm, 1e-8);
        output.WriteLine($"60 ms  direct {d.Error:G9}  mode {modeError:G9}  |mode error| {modeNorm:G9}  FIELD {p.Reference:G9}");

        // Independent two-pole frequency-domain control, with the direct
        // impulse held fixed and the sine reversed before measurement.
        Assert.InRange((p.Error/p.Reference - new Complex(-.00795858,.15538262)).Magnitude, 0, 1e-6);
        Assert.InRange((m.Error/m.Reference - new Complex(.00313362,-.09092513)).Magnitude, 0, 1e-6);
        Assert.Equal(.78911322, p.BeforeFraction, 1e-6);
        Assert.Equal(.424100556, plus[0].ErrorNorm, 1e-8);
        Assert.Equal(.009343090, plus[55].ErrorNorm, 1e-8);
        Assert.Equal(.020031799, plus[55].ReferenceNorm, 1e-8);
        Assert.Equal(.004956759, p.ErrorNorm, 1e-8);
        Assert.Equal(.010024635, p.ReferenceNorm, 1e-8);
        Assert.Equal(.002912675, m.ErrorNorm, 1e-8);
    }
}
