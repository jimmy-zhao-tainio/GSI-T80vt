using T80.Acoustics;
using System.Diagnostics;
using System.IO.Compression;
internal sealed partial class Doorway
{
    internal void Render(string path, int refine)
    {
        const int W = 350, N = 550;
        float[] data = new float[5 * W * N];
        var timer = Stopwatch.StartNew();
        Parallel.For(0, N, new ParallelOptions { MaxDegreeOfParallelism = Math.Min(Environment.ProcessorCount, 8) }, j =>
        {
            for (int i = 0; i < W; i++)
            {
                var p = new Metres(plane + (i + .5) * .008, 4.4 - (j + .5) * .008, H);
                var (g, d, b, s) = Layers(p);
                double extra = Pairs(p, refine);
                if (!double.IsFinite(g + d + b + s + extra)) throw new ArithmeticException("Invalid pressure");
                int pos = j * W + i;
                data[pos] = (float)g;
                data[pos + W * N] = (float)d;
                data[pos + 2 * W * N] = (float)b;
                data[pos + 3 * W * N] = (float)s;
                data[pos + 4 * W * N] = (float)extra;
            }
        });
        Console.WriteLine($"Computed {W} x {N} section in {timer.Elapsed.TotalSeconds:F2}s");
        using var buffer = new MemoryStream();
        using (var g = new GZipStream(buffer, CompressionLevel.SmallestSize, true))
        using (var writer = new BinaryWriter(g)) foreach (float x in data) writer.Write(x);
        using var reader = new StreamReader(typeof(Doorway).Assembly.GetManifestResourceStream("display")!);
        var text = reader.ReadToEnd().Replace("DATA_HERE", Convert.ToBase64String(buffer.ToArray()));
        File.WriteAllText(path, text);
    }
}
