using System.Globalization;
using System.Text;
using Markdig.Syntax;

namespace T80;

// Each line is a number followed by its label. Validate the entire series
// before drawing so one bad sample cannot silently change the scale.
internal static class MdBars
{
    private sealed record Sample(double Value, MdCell[] Number, MdCell[] Label);
    private const MdStyle Art = MdStyle.Decoration;

    internal static IEnumerable<MdRow>? Layout(FencedCodeBlock block, int width)
    {
        if (block.Lines.Count is < 1 or > 128 || block.ClosingFencedCharCount == 0 ||
            !string.IsNullOrWhiteSpace(block.Arguments) || width < 6) return null;
        var samples = new List<Sample>();
        for (int i = 0; i < block.Lines.Count; i++)
        {
            var slice = block.Lines.Lines[i].Slice;
            if (slice.Length is < 3 or > 256) return null;
            var line = slice.AsSpan().TrimEnd();
            int end = slice.Start + line.Length;
            line = line.TrimStart();
            int split = line.IndexOfAny(' ', '\t');
            const NumberStyles style = NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint;
            if (split is < 1 or > 32 || line[..split].Contains('\0') ||
                !double.TryParse(line[..split], style, CultureInfo.InvariantCulture, out double value) ||
                !double.IsFinite(value)) return null;
            var label = line[split..].TrimStart();
            if (label.IsEmpty) return null;
            var name = new List<MdCell>();
            int at = end - label.Length;
            foreach (Rune glyph in label.EnumerateRunes())
            {
                if (Rune.IsControl(glyph)) return null;
                name.Add(new(glyph, at));
                at += glyph.Utf16SequenceLength;
            }
            var number = new MdCell[split];
            for (int j = 0; j < split; j++)
                number[j] = new(line[j], end - line.Length + j, MdStyle.Strong);
            samples.Add(new(value, number, name.ToArray()));
        }
        return Render(samples, width);
    }

    private static IEnumerable<MdRow> Render(List<Sample> samples, int width)
    {
        int text = samples.Max(s => s.Label.Length) + 1 + samples.Max(s => s.Number.Length);
        bool stacked = width < text + 2 + 9;
        int room = width - 1 - (stacked ? 0 : text + 2);
        double negative = Math.Max(0, -samples.Min(s => s.Value));
        double positive = Math.Max(0, samples.Max(s => s.Value));
        // Choose the grid column allowing the largest common scale. Simply
        // rounding the origin can clip one side of two equal opposites.
        int axis = room / 2;
        double scale = 0;
        if (negative > 0 || positive > 0)
        {
            for (int x = 0; x <= room; x++)
            {
                double left = negative > 0 ? x / negative : double.PositiveInfinity;
                double right = positive > 0 ? (room - x) / positive : double.PositiveInfinity;
                double fit = Math.Min(left, right);
                if (fit > scale) { axis = x; scale = fit; }
            }
        }
        for (int i = 0; i < samples.Count; i++)
        {
            var sample = samples[i];
            int at = sample.Number[0].Source;
            MdCell space = new(' ', at, Art);
            var row = new List<MdCell>();
            if (text > width)
            {
                foreach (var line in MdFlow.Wrap([.. sample.Number, space, .. sample.Label], width))
                    yield return new(line[0].Source, line);
            }
            else
            {
                row.AddRange(sample.Label);
                while (row.Count < text - sample.Number.Length) row.Add(space);
                row.AddRange(sample.Number);
                if (stacked)
                {
                    yield return new(at, row.ToArray());
                    row.Clear();
                }
                else { row.Add(space); row.Add(space); }
            }

            int sign = Math.Sign(sample.Value);
            int halves = sign == 0 ? 0 : Math.Max(1, (int)Math.Round(2 * scale * Math.Abs(sample.Value)));
            MdStyle ink = i % 2 == 0 ? Art : Art | MdStyle.Strong;
            for (int x = 0; x <= room; x++)
            {
                if (x == axis) row.Add(new('│', at, Art | MdStyle.Dim));
                else
                {
                    int distance = sign * (x - axis);
                    if (distance <= 0 || distance * 2 > halves + 1) row.Add(space);
                    else row.Add(new(distance * 2 <= halves ? '█' : sign < 0 ? '▐' : '▌', at, ink));
                }
            }
            yield return new(at, row.ToArray());
        }
    }
}
