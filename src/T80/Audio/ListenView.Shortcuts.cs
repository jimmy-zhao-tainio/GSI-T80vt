using static T80.VgaSurface;

namespace T80.Audio;

internal sealed partial class ListenView
{
    // Use spare cells in the status line. The plot and its mouse coordinates
    // stay put when the focus, selection or available commands change.
    internal string StatusKeys(int space)
    {
        if (!focused || Sweeping || measurement != null || EnteringBand || bandStart != null || space <= 0)
            return "";
        string keys;
        if (SettingUp)
            keys = error != null || phase == "OFFLINE" ? "R Refresh  Backspace" : "Space Start  <> Test  Backspace";
        else if (error != null)
            keys = measuring ? "Backspace" : "M Source  T Test";
        else if (ShowingInference)
            keys = "I Report";
        else if (ShowResponse)
            keys = showNoise ? "N Return" : relativeDecay ? "W Waterfall  I Inference" : "I Inference  S Signal  W Decay";
        else if (Report != null)
            keys = sweepFile != null ? "S Report  B Band" : "S Report  V Save  B Band";
        else if (listening)
            keys = (input == ListenSource.Mic ? "M Playback" : "M Mic") + "  T Test  S Sweep  Space Hold";
        else if (playing || rendering != null)
            keys = input == ListenSource.Demo ? "Space Stop" : "P Stop";
        else if (ToneResult)
            keys = (ShowingTone ? "S Signal" : "S THD") + "  T Test  V Save  Backspace  Space Repeat";
        else if (TestHeld)
            keys = "T Test  V Save  Backspace  Space Repeat";
        else if (input == ListenSource.Demo)
            keys = "Space Play  B Band";
        else
            keys = Selection == null ? "V Save  Space Resume  T Test  M Source" : "P Play  V Save  Z Zoom  T Test";

        while (keys.Length > space)
        {
            int end = keys.LastIndexOf("  ", StringComparison.Ordinal);
            if (end < 0) return "";
            keys = keys[..end];
        }
        return keys;
    }

    private void DrawStatusKeys(VgaSurface font, Rectangle area, int used, int reserved = 0)
    {
        int cell = font.CellWidth;
        string keys = StatusKeys(area.Width / cell - used - reserved - 4);
        if (keys.Length == 0) return;
        int x = area.Right - (reserved + keys.Length + 1) * cell;
        font.Print(keys, x, area.Bottom - font.CellHeight, keys.Length * cell, Black, White);
    }
}
