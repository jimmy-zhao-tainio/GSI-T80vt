using System.Text;

namespace T80.Vi;

// One hardware row per pane. The right edge stays fixed while names and
// optional fields yield space in progressively narrower splits.
internal readonly record struct ViStatus(string Mode, char Recorder, bool Busy, string? Ai = null, string? Scan = null)
{
    internal const int FrameMs = 140;

    internal void Draw(VgaSurface font, Rectangle strip, ViPane pane, bool active, long? ticks = null)
    {
        int w = font.CellWidth, columns = strip.Width / w;
        if (columns == 0) return;
        int paper = active ? VgaSurface.White : VgaSurface.Dim;
        font.Fill(strip, paper);
        string? spinner = null;
        string? activity = Ai == "AI" ? "AI" : Busy ? "LISP" : null;
        if (active && activity != null)
        {
            // Repainting for input or scrolling must not advance the spinner.
            char frame = "|/-\\"[(int)(((ticks ?? Environment.TickCount64) / FrameMs) & 3)];
            spinner = columns >= activity.Length + 2 ? $"{activity} {frame}" : frame.ToString();
            if (columns < spinner.Length + 5)
            {
                font.Print(spinner, strip.X + (columns - spinner.Length) / 2 * w, strip.Y, strip.Width,
                    VgaSurface.Black, paper);
                return;
            }
        }
        var doc = pane.Document;
        int line = doc.Text.LineAt(pane.Caret) + 1;
        string mode = Mode;
        if (pane.InCell) mode = "LIVE";
        else if (pane.Markdown) mode = Mode.StartsWith('V') ? "MD " + Mode : "MD";
        if (active && columns < 32) mode = mode[..1];
        int x = strip.X + w;
        if (active && columns >= 5)
        {
            string tag = " " + mode + " ";
            font.Fill(new Rectangle(x, strip.Y, tag.Length * w, strip.Height), VgaSurface.Black);
            font.Print(tag, x, strip.Y, strip.Width - w, VgaSurface.White);
            x += (tag.Length + 1) * w;
        }

        string position = pane.Markdown ? $"{pane.ReadingRow + 1}/{pane.ReadingRows}" : $"{line}:{pane.Column + 1}";
        int room = (strip.Right - x) / w;
        string tail = room >= position.Length + 6 ? position + " " : "";
        if (room >= 34)
        {
            int lines = doc.Text.Lines - (doc.Text.Length > 0 && doc.Text[doc.Text.Length - 1] == '\n' ? 1 : 0);
            long percent = pane.Markdown ? (pane.ReadingRow + pane.Rows) * 100L / pane.ReadingRows : line * 100L / lines;
            tail += $"{Math.Min(100, percent),4}% ";
        }
        void Add(string? label)
        {
            if (string.IsNullOrEmpty(label) || label.Length > room * 2) return;
            if (Cells(tail) + Cells(label) + 12 <= room) tail = label + "  " + tail;
        }
        if (spinner != null)
            tail = room >= tail.Length + spinner.Length + 2 ? spinner + "  " + tail : spinner + " ";
        if (active && Recorder != 0) Add("REC @" + Recorder);
        if (active && Ai != "AI") Add(Ai);
        if (active) Add(Scan);
        if (active && Busy && Ai == "AI") Add("LISP");
        if (pane.Markdown && !active) Add("MD");
        if (!pane.Markdown && pane.SoftWrap) Add("WRAP");
        Add(doc.Status);
        int right = strip.Right - Cells(tail) * w;
        font.Print(tail, right, strip.Top, strip.Right - right, VgaSurface.Black, paper);

        string name = doc.Path is string path ? Path.GetFileName(path) : doc.HistoricalName ??
            (doc.LiveOp != null ? doc.LiveOp + ".lisp" : doc.IsAnswer ? "[ai]" : "[scratch]");
        int available = (right - x) / w - 1;
        if (doc.Dirty && available > 0)
        {
            font.Print("+", x, strip.Top, w, VgaSurface.Black, paper);
            x += 2 * w;
            available -= 2;
        }
        if (available < 1) return;
        if (Cells(name) > available && available >= 5)
        {
            int start = name.Length;
            for (int i = 1; i < available; i++)
                start -= start >= 2 && char.IsSurrogatePair(name, start - 2) ? 2 : 1;
            name = "~" + name[start..];
        }
        font.Print(name, x, strip.Top, available * w, VgaSurface.Black, paper);
    }

    private static int Cells(string text) => text.EnumerateRunes().Count();
}
