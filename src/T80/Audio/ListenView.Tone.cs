using System.Drawing.Drawing2D;
using static T80.VgaSurface;

namespace T80.Audio;

internal sealed partial class ListenView
{
    private bool toneTrace;
    private bool ToneResult => TestHeld && Reading?.ToneSpectrum != null;
    private bool ShowingTone => ToneResult && !toneTrace;

    private void DrawTone(VgaSurface font, Rectangle area)
    {
        var result = Reading!;
        int cell = font.CellWidth, row = font.CellHeight, scale = font.Scale;
        int bottom = area.Bottom - row, cols = area.Width / cell;
        int wave = area.Height >= 16*row && cols >= 50 ? 6*row : 0;
        int left = area.Left + (cols >= 36 ? 5 : 1)*cell;
        int right = area.Right - cell;
        int top = area.Top + row;
        int end = bottom - wave - row;
        var plot = Rectangle.FromLTRB(left, top, right, end);
        spectrum = plot;
        field = Rectangle.Empty;
        rebuilding = false;

        double hz = result.Frequency;
        double high = Math.Min(Nyquist, 5.65 * hz);
        var bins = result.ToneSpectrum!;
        double step = Nyquist / (bins.Length-1);
        float Xhz(double freq) => (float)(left + freq / high * (plot.Width-1));
        float Ydb(double db) => top + (float)(Math.Clamp(-db/120, 0, 1) * (plot.Height-1));
        double Bin(double[] levels, int x)
        {
            double at = (x-left) * high / ((plot.Width-1) * step);
            double half = .5 * high / ((plot.Width-1) * step);
            int k = Math.Clamp((int)Math.Round(at),0,levels.Length-1);
            double db = levels[k];
            for (int i = Math.Max(0,(int)Math.Ceiling(at-half)); i <= at+half && i < levels.Length; i++)
                db = Math.Max(db, levels[i]);
            return db;
        }
        using (var g = font.DrawingContext())
        {
            g.SetClip(plot);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            void TraceSpectrum(double[] values, int brightness, bool fill)
            {
                var points = new PointF[plot.Width];
                for (int i=0;i<points.Length;i++) points[i] = new(left+i,Ydb(Bin(values,left+i)));
                if (fill)
                {
                    using var shade = new LinearGradientBrush(plot,Color.FromArgb(86,86,86),Color.Black,90f);
                    PointF[] polygon = [..points,new PointF(right,end),new PointF(left,end)];
                    g.FillPolygon(shade,polygon);
                }
                using var pen = new Pen(Color.FromArgb(brightness,brightness,brightness), scale);
                g.DrawLines(pen, points);
            }
            TraceSpectrum(bins,255,true);
            TraceSpectrum(result.QuietSpectrum!,100,false);
            using var mark = new Pen(Color.White,scale);
            for (int i=1;i<=5;i++)
            {
                float x = Xhz(i*hz);
                if (i > 1 && result.HarmonicDb![i-2] == null) continue;
                float y = Ydb(i == 1 ? 0 : result.HarmonicDb![i-2]!.Value);
                if (i > 1) g.DrawEllipse(mark,x-3*scale,y-3*scale,6*scale,6*scale);
            }
            if (probe is { } p && plot.Contains(p))
            {
                using var cursor = new Pen(Color.FromArgb(170,170,170), scale);
                g.DrawLine(cursor,p.X,top,p.X,end);
            }
        }
        if (cols >= 36)
        {
            font.Print("dBc",area.Left,area.Top,4*cell);
            int d = plot.Height >= 8*row ? 20 : 60;
            for (int db = 0; db >= -120; db -= d)
                font.Print($"{db,4}",area.Left,Math.Clamp((int)Ydb(db)-row/2,top,end-row),4*cell);
        }
        for (int i=1;i<=5;i++)
        {
            int x = (int)Math.Round(Xhz(i*hz));
            string label = i==1 ? "F0" : $"H{i}";
            font.Print(label,x-cell,area.Top,2*cell,i==1 || result.HarmonicDb![i-2]!=null ? White : Dim);
            string frequency = $"{Math.Round(i*hz):0}";
            if (cols >= 42) font.Print(frequency,x-frequency.Length*cell/2,end,frequency.Length*cell);
        }
        if (cols >= 42) font.Print("Hz",area.Left+cell,end,2*cell);
        if (wave > 0)
        {
            // Show the full take. The two markers bound the actual analysis interval.
            var raw = new Rectangle(area.Left, bottom-wave, area.Width-Math.Max(19*cell,area.Width/4)-cell, wave);
            Waveform(font,raw,0,tape.End);
            foreach (long at in new[] { capturePeak - Rate/2, capturePeak - Rate/2 + Rate })
            {
                int x = raw.Left + (int)(at*(raw.Width-1)/tape.End);
                font.Fill(new(x,raw.Top,scale,raw.Height),Dim);
            }
            spectrum = new Rectangle(raw.Right+cell,raw.Top,area.Right-raw.Right-cell,wave);
            DrawReadings(font,raw.Top,wave);
            spectrum = plot;
        }

        string thd = result.ThdPercent is double pcent ? pcent < .001 ? "<0.001%" : $"{pcent:0.###}%" : "UNRESOLVED";
        string text = $" {TestLabel}  {Channels[driveChannel]}  THD {thd}";
        if (probe is { } mouse && plot.Contains(mouse))
            text += $"  {(mouse.X-left)*high/(plot.Width-1):0.0} Hz  {Bin(bins,mouse.X):0.0} dBc";
        else if (cols >= 100) text += $"  {result.LevelDb:0.0} dBFS RMS";
        if (error != null) text = " " + error;
        font.Fill(new(area.Left,bottom,area.Width,row),White);
        font.Print(text,area.Left,bottom,area.Width,Black,White);
        DrawStatusKeys(font,area,text.Length);
    }
}
