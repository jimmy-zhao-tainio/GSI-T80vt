using System.Numerics;
using T80.Analysis;

namespace T80.Correlation;

internal sealed partial class ObservationField
{
    // One contiguous range per family, in first-seen order.
    private int firstRow;
    private int VisibleRows => Instrument == "pair" ? traces.Length : Count;
    private int differences;
    private static bool Different(Observation row) => row.Cells[0].Detail != row.Cells[1].Detail;

    private string TrialStatus() =>
        $"PAIR   {report.Rows[Index].Detail}   {Index - firstRow + 1}/{VisibleRows}   {differences} DIFFER   " +
        $"{GainDb:+0.#;-0.#;0} dB   {Camera.Zoom:F2}x";

    private bool TrialKey(string key)
    {
        switch (key)
        {
            case "h" or "<Left>": LoadTrials((firstRow + Count - 1) % Count); break;
            case "l" or "<Right>": LoadTrials((firstRow + VisibleRows) % Count); break;
            case " " or "n" or "N":
                if (differences == 0) break;
                for (int d = 1; d <= VisibleRows; d++)
                {
                    int i = firstRow + (Index - firstRow + VisibleRows + (key == "N" ? -d : d)) % VisibleRows;
                    if (Different(report.Rows[i])) { Select(i); break; }
                }
                break;
            default: return false;
        }
        return true;
    }

    private void LoadTrials(int index)
    {
        var family = report.Rows[index].Detail;
        while (index > 0 && report.Rows[index - 1].Detail == family) index--;
        firstRow = index;
        var values = new Dictionary<string, int>(StringComparer.Ordinal);
        int start = -1;
        differences = 0;
        while (index < Count && report.Rows[index].Detail == family)
        {
            var trial = report.Rows[index];
            foreach (var c in trial.Cells) values.TryAdd(c.Detail!, values.Count);
            if (Different(trial))
            {
                if (start < 0) start = index;
                differences++;
            }
            index++;
        }
        int count = index - firstRow;
        traces = new Trace[count];
        upper.Lines = new SourcePoint[count];
        lower.Lines = new SourcePoint[count];
        static float Height(int rank, int total) => .025f + .95f * (rank + .5f) / total;
        for (int i = 0; i < count; i++)
        {
            int row = firstRow + i, site = rows[row][0];
            var source = sites[site].Source!;
            var trial = report.Rows[row];
            string a = trial.Cells[0].Detail!, b = trial.Cells[1].Detail!;
            upper.Lines[i] = new(source.Path, source.Line, a, default);
            lower.Lines[i] = new(source.Path, source.Line, b, default);

            // Two cubics meet at the trial's centre tick. Both margins
            // use the same ordinal scale, including the empty string.
            float left = Height(values[a], values.Count), right = Height(values[b], values.Count);
            float mid = Height(i, count);
            var points = new Vector2[129];
            for (int k = 0; k <= 64; k++)
            {
                float t = k / 64f, u = 1 - t;
                float x = .48f * (3 * u * u * t * .48f + 3 * u * t * t * .52f + t * t * t);
                float y = t * t * (3 - 2 * t);
                if (k < 64) points[k] = new(.02f + x, left + (mid - left) * y);
                points[k + 64] = new(.5f + x, mid + (right - mid) * y);
            }
            traces[i] = new(row, 0, site, site) { Samples = points };
        }
        frame = default;
        Array.Clear(hitMap);
        fade.Reset();
        Select(start < 0 ? firstRow : start);
    }
}
