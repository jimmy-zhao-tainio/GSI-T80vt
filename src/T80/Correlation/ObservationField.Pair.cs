using T80.Analysis;
using static T80.VgaSurface;

namespace T80.Correlation;

internal sealed partial class ObservationField
{
    // One contiguous range per family, in first-seen order. A group is
    // an ordered pair of literal outcomes. Its members stay in input order.
    private int firstRow, trialCount, differences, mismatchGroups;
    private int[][] transitions = [];
    private int[] transitionOf = [];
    private int Transition => transitionOf[Index - firstRow];
    private int[] Members => transitions[Transition];
    private Rectangle summary, trials;
    private int summaryFirst, trialsFirst, trackWidth, trialHeight;
    private static bool Different(Observation row) => row.Cells[0].Detail != row.Cells[1].Detail;

    private string TrialStatus()
    {
        var source = sites[rows[Index][0]].Evidence;
        return $"PAIR   {report.Rows[Index].Detail}   {Index - firstRow + 1}/{trialCount}   {differences} DIFFER   " +
            $"{mismatchGroups} DISTINCT MISMATCH{(mismatchGroups == 1 ? "" : "ES")}   " +
            $"{Array.IndexOf(Members, Index) + 1}/{Members.Length} IN GROUP   {Path.GetFileName(source.Path)}:{source.Line}";
    }

    private void LoadTrials(int index)
    {
        string? family = report.Rows[index].Detail;
        while (index > 0 && report.Rows[index - 1].Detail == family) index--;
        firstRow = index;
        differences = 0;
        int start = -1;
        while (index < Count && report.Rows[index].Detail == family)
        {
            if (Different(report.Rows[index]))
            {
                if (start < 0) start = index;
                differences++;
            }
            index++;
        }
        trialCount = index - firstRow;
        transitions = Enumerable.Range(firstRow, trialCount)
            .GroupBy(i => (report.Rows[i].Cells[0].Detail, report.Rows[i].Cells[1].Detail))
            .OrderByDescending(g => g.Key.Item1 != g.Key.Item2)
            .ThenByDescending(g => g.Count())
            .Select(g => g.ToArray()).ToArray();
        mismatchGroups = transitions.Count(group => Different(report.Rows[group[0]]));
        transitionOf = new int[trialCount];
        for (int k = 0; k < transitions.Length; k++)
            foreach (int i in transitions[k]) transitionOf[i - firstRow] = k;
        summary = trials = Rectangle.Empty;
        summaryFirst = 0;
        trialsFirst = -1;
        fade.Reset();
        Select(start < 0 ? firstRow : start);
    }

    private void StepTransition(int direction)
        => Select(transitions[(Transition + transitions.Length + direction) % transitions.Length][0]);

    private void TrialKey(string key)
    {
        switch (key)
        {
            case "h" or "<Left>": LoadTrials((firstRow + Count - 1) % Count); break;
            case "l" or "<Right>": LoadTrials((firstRow + trialCount) % Count); break;
            case "<Tab>" or "<S-Tab>": StepTransition(key == "<Tab>" ? 1 : -1); break;
            case "[" or "]":
                int step = key == "]" ? 1 : -1;
                Select(Members[(Array.IndexOf(Members, Index) + step + Members.Length) % Members.Length]);
                break;
            case "n" or "N" or " ":
                if (differences == 0) break;
                for (int d = 1; d <= trialCount; d++)
                {
                    int i = firstRow + (Index - firstRow + trialCount + (key == "N" ? -d : d)) % trialCount;
                    if (Different(report.Rows[i])) { Select(i); break; }
                }
                break;
            case "j" or "<Down>": Select(firstRow + (Index - firstRow + 1) % trialCount); break;
            case "k" or "<Up>": Select(firstRow + (Index - firstRow + trialCount - 1) % trialCount); break;
            case "<PageDown>": Select(Index + Math.Max(1, trials.Height / Math.Max(1, trialHeight) - 1)); break;
            case "<PageUp>": Select(Index - Math.Max(1, trials.Height / Math.Max(1, trialHeight) - 1)); break;
            case "<Home>" or "0": Select(firstRow); break;
            case "<End>": Select(firstRow + trialCount - 1); break;
        }
    }

    private void TrialScroll(Point pt, bool horizontal, int delta)
    {
        if (delta == 0 || horizontal) return;
        if (summary.Contains(pt)) StepTransition(Math.Sign(delta));
        else if (trials.Contains(pt)) Select(Index + Math.Sign(delta));
    }

    // One slot per input, shared across every transition. Text selects a
    // group. Only the marks themselves select individual trials by pointer.
    private int MarkX(int i) => summary.Left + (2 * (i - firstRow) + 1) * trackWidth / (2 * trialCount);
    private int MarkRadius => Math.Min(trialHeight / 4, trackWidth / trialCount / 3);
    private int HitTrial(Point pt, bool click)
    {
        if (click && trials.Contains(pt)) return trialsFirst + (pt.Y - trials.Top) / trialHeight;
        if (!summary.Contains(pt)) return -1;
        var group = transitions[summaryFirst + (pt.Y - summary.Top) / trialHeight];
        if (pt.X >= summary.Left + trackWidth) return click ? group[0] : -1;
        int closest = group.MinBy(i => Math.Abs(MarkX(i) - pt.X));
        return Math.Abs(MarkX(closest) - pt.X) <= MarkRadius + 1 ? closest : -1;
    }

    private bool TrialPress(Point pt)
    {
        int i = HitTrial(pt, true);
        if (i < 0) return false;
        Select(i);
        return true;
    }

    private bool TrialMove(Point pt)
    {
        int i = HitTrial(pt, false);
        if (i < 0 || i == Index) return false;
        Select(i);
        return true;
    }

    // Quote empty fields, significant edge whitespace and quotes. Compare
    // unmodified strings above. For long results show the first difference.
    private static string Literal(string s) =>
        s.Length == 0 || char.IsWhiteSpace(s[0]) || char.IsWhiteSpace(s[^1]) || s.Contains('"')
            ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;

    private static string Segment(string s, int width, int offset)
    {
        if (width < 3) return s;
        if (offset > 0) s = "~" + s[Math.Min(offset, s.Length)..];
        return s.Length <= width ? s : s[..(width - 1)] + "~";
    }

    private void DrawTrials(VgaSurface font, Rectangle area, string? error, long? ticks)
    {
        int w = font.CellWidth, h = trialHeight = font.CellHeight;
        int columns = area.Width / w, lines = area.Height / h - 1;
        summary = trials = Rectangle.Empty;
        if (lines < 1 || columns < 8) { fade.Reset(); return; }
        var bar = new Rectangle(area.Left, area.Bottom - h, area.Width, h);
        font.Fill(bar, White);
        font.Print(" " + (error ?? TrialStatus()), bar.X, bar.Y, bar.Width, Black, White);
        int groupRows = lines < 5 ? 0 : Math.Min(transitions.Length, (lines - 2) / 2);
        int entries = Math.Min(trialCount, lines - groupRows - (groupRows == 0 ? 0 : 1) - (lines >= 2 ? 1 : 0));
        int split = Math.Max(5, columns / 3);
        trackWidth = columns < 48 ? 0 : (split - 6) * w;
        int resultCols = (columns - split - 3) / 2;
        int a = split + 2, b = a + resultCols + 1;
        int y = area.Y;
        fade.Begin(Camera, 0, 0, [], null, ticks);

        void Print(string value, int col, int width, int ink, int paper = Black) =>
            font.Print(value, area.X + col * w, y, width * w, ink, paper);

        void Header(string title)
        {
            font.Fill(new(area.X, y, area.Width, h), Dim);
            Print(title, 0, split, Black, Dim);
            Print("A", a, resultCols, Black, Dim);
            Print("B", b, resultCols, Black, Dim);
            y += h;
        }

        void Outcome(int i, int paper)
        {
            var row = report.Rows[i];
            bool differs = Different(row);
            int ink = paper != Black && i == Index ? Black : differs ? White : Dim;
            string x = Literal(row.Cells[0].Detail!), z = Literal(row.Cells[1].Detail!);
            int prefix = differs ? x.AsSpan().CommonPrefixLength(z) : 0;
            int offset = Math.Max(x.Length, z.Length) > resultCols ? Math.Max(0, prefix - resultCols / 3) : 0;
            Print(differs ? "!" : "=", split, 1, ink, paper);
            Print(Segment(x, resultCols, offset), a, resultCols, ink, paper);
            Print(Segment(z, resultCols, offset), b, resultCols, ink, paper);
        }

        static int Fit(int top, int selection, int start, int count, int visible)
        {
            if (top < start || selection < top || selection >= top + visible) top = selection - visible / 2;
            return Math.Clamp(top, start, start + count - visible);
        }

        if (groupRows > 0)
        {
            Header((trackWidth == 0 ? "" : " INPUT ORDER").PadRight(split - 2) + "N");
            summaryFirst = Fit(summaryFirst, Transition, 0, transitions.Length, groupRows);
            summary = new(area.X, y, area.Width, groupRows * h);
            fade.Highlight('X', y + (Transition - summaryFirst) * h);
            for (int t = summaryFirst; t < summaryFirst + groupRows; t++, y += h)
            {
                int paper = fade.Paper('X', y), ink = t == Transition ? Black : White;
                var group = transitions[t];
                if (paper != Black) font.Fill(new(area.X + trackWidth, y, area.Width - trackWidth, h), paper);
                Print($"{group.Length,3}", split - 4, 3, ink, paper);
                Outcome(t == Transition ? Index : group[0], paper);
                if (trackWidth == 0) continue;
                foreach (int i in group)
                {
                    int height = i == Index ? h : h / 2;
                    int light = i == Index ? White : Different(report.Rows[i]) ? Dim : Black | 0x555555;
                    font.Fill(new(MarkX(i) - MarkRadius, y + (h - height) / 2, 2 * MarkRadius + 1, height), light);
                }
            }
        }
        if (lines >= 2) Header(" LINE  INPUT");
        trialsFirst = Fit(trialsFirst, Index, firstRow, trialCount, entries);
        trials = new(area.X, y, area.Width, entries * h);
        fade.Highlight('Y', y + (Index - trialsFirst) * h);
        for (int i = trialsFirst; i < trialsFirst + entries; i++, y += h)
        {
            int paper = fade.Paper('Y', y), ink = i == Index ? Black : White;
            if (paper != Black) font.Fill(new(area.X, y, area.Width, h), paper);
            Print($"{sites[rows[i][0]].Evidence.Line,5}", 0, 5, i == Index ? Black : Dim, paper);
            if (split > 8) Print(Segment(Literal(report.Rows[i].Label), split - 8, 0), 7, split - 8, ink, paper);
            Outcome(i, paper);
        }
    }
}
