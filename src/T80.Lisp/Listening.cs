using System.Buffers.Binary;
using System.Text.Json;
using DotCL;
using static DotCL.DotclHost;

namespace T80.Lisp;

// Only an explicit Listen evaluation supplies audio. The image retains one
// packed selection and materializes Lisp numbers only for the requested span.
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

    internal void Install()
    {
        Register("%listen-plan", a => JsonSerializer.Serialize(new
        {
            Size = ViSearch.Index(a[0]), Gain = Numerics.Real(a[1]), Range = Numerics.Real(a[2]),
            Speed = Numerics.Real(a[3]), Harmonics = Convert.ToInt32(a[4]) == 1
        }));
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
