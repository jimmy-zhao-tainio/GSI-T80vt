using System.Buffers.Binary;
using System.Text.Json;
using DotCL;
using static DotCL.DotclHost;

namespace T80.Lisp;

// Live selections remain packed until requested. Offline inference reads
// one WAV independently and never replaces the current selection.
internal sealed class Listening
{
    private sealed record Selection(int Rate, double Low, double High, byte[] Bytes)
    {
        internal int Count => Bytes.Length / sizeof(float);
        internal float Sample(int i) => BinaryPrimitives.ReadSingleLittleEndian(Bytes.AsSpan(i * sizeof(float)));
    }

    private Selection? selected;
    private Selection Current => selected ?? throw new InvalidOperationException("No Listen selection");

    internal void Select(ListenInput input)
    {
        if (input.Rate < 1 || !(input.LowHz >= 0 && input.LowHz <= input.HighHz && input.HighHz <= input.Rate / 2d))
            throw new ArgumentException("Invalid Listen frequency range");
        var next = new Selection(input.Rate, input.LowHz, input.HighHz, Convert.FromBase64String(input.Samples));
        if (next.Bytes.Length % sizeof(float) != 0 || next.Count > 60L * input.Rate)
            throw new ArgumentException("Invalid Listen sample count");
        for (int i = 0; i < next.Count; i++)
            if (!float.IsFinite(next.Sample(i))) throw new ArgumentException("Invalid Listen sample");
        selected = next;
    }

    internal void Install(Func<CancellationToken> cancellation)
    {
        Register("%listen-plan", a => JsonSerializer.Serialize(new
        {
            Size = ViSearch.Index(a[0]), Gain = Numerics.Real(a[1]), Range = Numerics.Real(a[2]),
            Speed = Numerics.Real(a[3]), Harmonics = Convert.ToInt32(a[4]) == 1
        }));
        Register("%listen-infer-sweep", a =>
        {
            if (a is not [string path, _]) throw new ArgumentException("Expected a LISTEN sweep WAV.");
            var token = cancellation();
            token.ThrowIfCancellationRequested();
            var (samples, rate, startHz) = Acoustics.StudioAudio.ReadSweep(path);
            token.ThrowIfCancellationRequested();
            var drive = Audio.SweepSignal.Create(rate, out _, startHz);
            var fit = Audio.ModeInference.Estimate(drive, Array.ConvertAll(samples, x => (float)x), rate, token: token);
            static LispObject Number(double x) => double.IsFinite(x) ? new DoubleFloat(x) : Nil.Instance;
            var modes = Array.ConvertAll<Audio.DecayMode, LispObject>(fit.Modes, m => new LispVector([
                Number(m.Hz), Number(m.Alpha), Number(m.Amplitude), Number(m.Phase),
                Number(m.TauMs), Number(m.DbPerSecond), Number(m.T60Ms),
                Number(m.HzSpread), Number(m.AlphaSpread)]));
            LispObject bins = Nil.Instance;
            if (Convert.ToInt32(a[1]) == 1)
                bins = new LispVector(Array.ConvertAll<Audio.ModeBin, LispObject>(fit.Bins, b => new LispVector([
                    Number(b.Hz), new DoubleComplex(b.Measured.Real, b.Measured.Imaginary),
                    new DoubleComplex(b.Predicted.Real, b.Predicted.Imaginary), Number(b.DrivePower)])));
            return new LispVector([Fixnum.Make(fit.Conclusive ? 1 : 0), new LispString(fit.Reason),
                Number(fit.Direct), Number(fit.DelayMs), Number(fit.ResidualDb), new LispVector(modes), bins]);
        });
        Register("%listen-rate", _ => Current.Rate);
        Register("%listen-count", _ => Current.Count);
        Register("%listen-low", _ => Current.Low);
        Register("%listen-high", _ => Current.High);
        Register("%listen-samples", a =>
        {
            var selection = Current;
            int start = ViSearch.Index(a[0]), end = a[1] == null ? selection.Count : ViSearch.Index(a[1]);
            if (start > end || end > selection.Count) throw new ArgumentException("Outside the Listen selection");
            var result = new LispObject[end - start];
            for (int i = start; i < end; i++) result[i - start] = new DoubleFloat(selection.Sample(i));
            return new LispVector(result);
        });
        Register("%listen-bandpass", a => Numerics.Bandpass(a[0], Current.Rate, Current.Count,
            Numerics.Real(a[1]), Numerics.Real(a[2])));
    }
}
