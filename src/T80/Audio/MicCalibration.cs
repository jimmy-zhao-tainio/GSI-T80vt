using System.Globalization;
using System.Numerics;

namespace T80.Audio;

// The same text convention as samples/room-cal.lisp. The second column
// describes the mic's response. Sensitivity and phase do not enter LISTEN.
internal sealed class MicCalibration
{
    private readonly (double Hz, double Db)[] points;
    private MicCalibration((double Hz, double Db)[] points) => this.points = points;

    internal static MicCalibration Read(string path)
    {
        var rows = new List<(double Hz, double Db)>();
        int line = 0;
        try
        {
            foreach (string raw in File.ReadLines(path))
            {
                line++;
                string text = raw.Trim(' ', '\t', '\r');
                if (text.Length == 0 || text[0] is '"' or ';' or '*' or '#' ||
                    rows.Count == 0 && text.StartsWith("Sens Factor", StringComparison.OrdinalIgnoreCase))
                    continue;

                // Require a space after commas to reject decimal-comma input.
                for (int i = 0; i < text.Length; i++)
                    if (text[i] == ',' && (i == 0 || i + 1 == text.Length ||
                        char.IsWhiteSpace(text[i - 1]) || text[i + 1] is not (' ' or '\t')))
                        throw Invalid();
                var fields = text.Split([' ', '\t', ','], StringSplitOptions.RemoveEmptyEntries);
                if (fields.Length is < 2 or > 3) throw Invalid();
                double hz = Number(fields[0]), db = Number(fields[1]);
                if (fields.Length == 3) Number(fields[2]);
                if (hz <= 0 || rows.Count > 0 && hz <= rows[^1].Hz || db is < -60 or > 60)
                    throw Invalid();
                rows.Add((hz, db));
            }
        }
        catch (Exception e) when (e is UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new IOException("Cannot open microphone calibration", e);
        }
        if (rows.Count < 2 || rows[0].Hz > 20 || rows[^1].Hz < 20000)
            throw new IOException("Mic calibration must span 20 through 20000 Hz");
        return new(rows.ToArray());

        IOException Invalid() => new($"Check mic calibration line {line} for rising Hz and gain in dB");
        double Number(string s)
        {
            const NumberStyles style = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
            if (s.Count(char.IsAsciiDigit) is < 1 or > 32 ||
                !double.TryParse(s, style, CultureInfo.InvariantCulture, out double value) || !double.IsFinite(value))
                throw Invalid();
            return value;
        }
    }

    // Positive mic gain calls for attenuation. Apply the same real factor on
    // both sides of DC so the inverse remains real and no delay is introduced.
    internal void Correct(Complex[] spectrum, int rate, CancellationToken token, int startHz = 20)
    {
        int upper = 1, n = spectrum.Length;
        int start = (int)Math.Ceiling((double)startHz * n / rate);
        int end = (int)Math.Floor(Math.Min(20000, rate * .45) * n / rate);
        for (int k = start; k <= end; k++)
        {
            if ((k & 4095) == 0) token.ThrowIfCancellationRequested();
            // Below the first calibrated frequency hold its gain. A step
            // at 20 Hz would introduce another edge in the guard octave.
            double hz = Math.Max(points[0].Hz, k * (double)rate / n);
            while (upper < points.Length - 1 && points[upper].Hz < hz) upper++;
            var a = points[upper - 1];
            var b = points[upper];
            double t = Math.Log(hz / a.Hz) / Math.Log(b.Hz / a.Hz);
            double multiplier = Math.Pow(10, -(a.Db + t * (b.Db - a.Db)) / 20);
            spectrum[k] *= multiplier;
            spectrum[n - k] *= multiplier;
        }
    }
}
