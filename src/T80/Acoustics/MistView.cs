using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Numerics;

namespace T80.Acoustics;

internal abstract class MistDisplay(string recipe) : LiveView("mist", recipe)
{
    protected readonly Stl.ModelNavigation Navigation = new();
    internal abstract void Wheel(Point point, double steps);
    internal abstract void Press(Point point, bool twice, bool right = false);
    internal abstract void Drag(Point point, Point last, bool right);
}

internal sealed class MistView : MistDisplay
{
    internal const string Recipe = """
        (let ((mode 1)
              (period-ms 6000)
              (side-mm 3000)
              (gain-db 0))
          (format nil "~D ~D ~D ~D" mode period-ms side-mm gain-db))
        """;

    internal MistView() : base(Recipe) { }

    private readonly Stopwatch clock = Stopwatch.StartNew();
    private double phase;
    private const float DiagonalYaw = -MathF.PI / 4;
    private static readonly float DiagonalPitch = -MathF.Asin(1 / MathF.Sqrt(3));
    private float yaw = DiagonalYaw, pitch = DiagonalPitch;
    private FluxLines? paths;
    private bool flux = true;
    private byte[] illuminated = [];
    private Rectangle section;
    private Vector3 probe = new(.5f);
    private bool pinned, paused, inspecting, disposed, cpu, focused = true;
    private int sense = 1;
    private MistGl? gl;
    private byte[] image = [];
    private ViewFrame? cached;
    internal MistPlan Plan { get; private set; } = new(1, 6000, 3000, 0);
    internal Quantity What { get; private set; }
    internal Vector3 Probe => probe;
    internal int Sense => sense;
    internal bool Software => cpu;
    internal override bool IsDisposed => disposed;
    internal override bool Animating => focused && !disposed && !paused && (What == Quantity.Pulse || flux);

    private void Advance()
    {
        if (Animating) phase = (phase + Math.Tau * clock.Elapsed.TotalMilliseconds / Plan.PeriodMs) % Math.Tau;
        clock.Restart();
    }

    internal override void SetFocus(bool active)
    {
        Advance();
        focused = active;
        if (!active)
        {
            gl?.Dispose();
            gl = null;
            paths = null;
            illuminated = [];
        }
    }

    internal override void ApplySource(string source, string value)
    {
        if (disposed) throw new IOException("Mist block closed");
        var plan = MistPlan.Parse(value);
        Advance();
        Plan = plan;
        Source = source;
    }

    private void Depth(float z)
    {
        z = Math.Clamp(z, 0, 1);
        probe = pinned ? new(probe.X, probe.Y, z) : new(z);
    }

    internal override void Key(Keys key)
    {
        Advance();
        switch (key)
        {
            case Keys.D1:
            case Keys.D2:
            case Keys.D3:
            case Keys.D4:
                What = (Quantity)(key - Keys.D1); break;
            case Keys.R:
                // Conjugating both mode weights and the time factor preserves
                // the instantaneous pressure as the direction changes.
                sense = -sense;
                phase = (Math.Tau - phase) % Math.Tau;
                break;
            case Keys.I: flux = !flux; break;
            case Keys.D: yaw = DiagonalYaw; pitch = DiagonalPitch; Navigation.Reset(); break;
            case Keys.Space: paused = !paused; break;
            case Keys.Left:
            case Keys.Right:
                paused = true;
                phase = (phase + Math.Tau + (key == Keys.Right ? 1 : -1) * Math.PI / 60) % Math.Tau;
                break;
            case Keys.Up: case Keys.Down: Depth(probe.Z + (key == Keys.Up ? .01f : -.01f)); break;
            case Keys.F: pinned = false; Depth(probe.Z); break;
            case Keys.OemOpenBrackets:
            case Keys.OemCloseBrackets:
                Plan = Plan with { Gain = Math.Clamp(Plan.Gain + (key == Keys.OemOpenBrackets ? -3 : 3), -24, 24) };
                break;
            case Keys.G: Plan = Plan with { Gain = 0 }; break;
            case Keys.D0: yaw = .68f; pitch = .44f; Navigation.Reset(); break;
        }
    }

    internal override void Wheel(Point point, double steps)
    {
        if (section.Contains(point)) Depth(probe.Z + (float)steps * .035f);
        else Navigation.Zoom(steps);
    }

    private void Read(Point point)
    {
        pinned = true;
        float x = Math.Clamp((point.X + .5f - section.X) / section.Width, 0, 1);
        float y = Math.Clamp((point.Y + .5f - section.Y) / section.Height, 0, 1);
        probe = new(x, 1 - y, probe.Z);
    }

    internal override void Press(Point point, bool twice, bool right = false)
    {
        inspecting = section.Contains(point);
        if (twice) Key(inspecting ? Keys.F : Keys.D0);
        else if (inspecting && !right) Read(point);
    }

    internal override void Drag(Point point, Point last, bool right)
    {
        if (inspecting)
        {
            if (right) Depth(probe.Z - (point.Y - last.Y) * .003f);
            else if (section.Width > 0) Read(point);
        }
        else if (right) Navigation.Pan(point.X - last.X, point.Y - last.Y);
        else
        {
            yaw += (point.X - last.X) * .008f;
            pitch = Math.Clamp(pitch + (point.Y - last.Y) * .008f, -1.57f, 1.57f);
        }
    }

    internal override void Draw(VgaSurface font, Rectangle area)
    {
        int row = font.CellHeight, cell = font.CellWidth;
        if (disposed || area.Height < row * 2 || area.Width < cell * 4) return;
        Advance();
        int w = area.Width, h = area.Height - row;
        int inset = 2 * cell;
        int side = Math.Min((int)(w * .396), h - 4 * row);
        if (side < 25 * cell) side = 0;
        var slice = side == 0 ? Rectangle.Empty : new Rectangle(w - side, (h - side - 3 * row) / 2, side, side);
        section = slice;
        if (side > 0) section.Offset(area.Location);
        var volume = new Rectangle(0, 0, side == 0 ? w : slice.Left - inset, h);
        var frame = new ViewFrame(volume, slice, yaw, pitch, (float)Navigation.Scale, probe, What, Plan,
            (float)phase, sense, Navigation.Offset);
        var rect = new Rectangle(area.X, area.Y, w, h);
        if (image.Length != w * h) image = new byte[checked(w * h)];
        var density = What == Quantity.Pulse ? frame : frame with { Phase = 0, Sense = 1 };
        if (density != cached || cachedSize != rect.Size)
        {
            if (!cpu)
            {
                try { (gl ??= new()).Render(frame, rect.Size, image); }
                catch (Exception e) when (e is NotSupportedException or InvalidOperationException or
                    System.ComponentModel.Win32Exception or EntryPointNotFoundException or DllNotFoundException)
                {
                    gl?.Dispose(); gl = null;
                    cpu = true;
                }
            }
            if (cpu) MistSoftware.Render(frame, rect.Size, image);
            cached = density;
            cachedSize = rect.Size;
        }
        if (flux && focused)
        {
            if (illuminated.Length != image.Length) illuminated = new byte[image.Length];
            image.CopyTo(illuminated, 0);
            if (paths?.Mode != Plan.Mode) paths = new FluxLines(Plan.Mode);
            paths.Draw(frame, w, illuminated);
            font.Blit(rect, illuminated);
        }
        else font.Blit(rect, image);
        using (var g = font.DrawingContext())
        {
            g.SetClip(rect);
            g.TranslateTransform(rect.X, rect.Y);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Overlay(g, frame, row);
        }
        Reading r = Cube.At(probe, Plan.Mode, sense);
        if (side > 0)
        {
            int y = section.Bottom + row / 2;
            void Row(string s, int ink)
            {
                font.Print(s, section.X, y, side, ink);
                y += row;
            }
            Row(FormattableString.Invariant($"X {probe.X:F3}  Y {probe.Y:F3}  Z {probe.Z:F3}"), VgaSurface.Dim);
            Row(FormattableString.Invariant($"P {r.Pressure:F3}  V {Math.Sqrt(r.SpeedSquared):F3}  E {r.Energy:F3}"), VgaSurface.White);
            static double Trim(float v) => Math.Abs(v) < .0005 ? 0 : v;
            Row(FormattableString.Invariant($"I {Trim(r.Intensity.X),6:F3} {Trim(r.Intensity.Y),6:F3} {Trim(r.Intensity.Z),6:F3}"), VgaSurface.Dim);
        }
        string name = What switch { Quantity.Pulse => "|P(t)|", Quantity.Pressure => "|P|", Quantity.Speed => "|V|", _ => "ENERGY" };
        string motion = What == Quantity.Pulse || flux ? (paused ? " HOLD" : " LIVE") : "";
        var text = FormattableString.Invariant($" MIST  {name}  {Plan.Mode}  {Plan.Hertz:F2} Hz  {(sense > 0 ? "+120" : "-120")}  Z {probe.Z:F3}  {Plan.Gain:+0;-0;0} dB{motion}{(flux ? "  I" : "")}  {phase * 180 / Math.PI:000}  {(cpu ? "CPU" : "GL")}");
        font.Fill(new(area.Left, area.Bottom - row, w, row), VgaSurface.White);
        font.Print(text, area.Left, area.Bottom - row, w, VgaSurface.Black, VgaSurface.White);
    }
    private Size cachedSize;

    private static void Overlay(Graphics g, ViewFrame f, int row)
    {
        using var wire = new Pen(Color.FromArgb(110, 185, 185, 185));
        using var plane = new Pen(Color.FromArgb(145, 208, 208, 208));
        using var axis = new Pen(Color.FromArgb(178, 240, 240, 240)) { DashPattern = [2, 6] };
        using var bright = new Pen(Color.White, 1.2f);
        using var black = new Pen(Color.Black, 3);
        var saved = g.Save();
        g.SetClip(f.Volume, CombineMode.Intersect);
        for (int layer = 0; layer <= 2; layer++)
        {
            float z = layer < 2 ? layer : f.Probe.Z;
            Pen pen = layer == 2 ? plane : wire;
            for (int i = 0; i < 2; i++)
            {
                g.DrawLine(pen, f.Project(new(i, 0, z)), f.Project(new(i, 1, z)));
                g.DrawLine(pen, f.Project(new(0, i, z)), f.Project(new(1, i, z)));
                if (pen == wire) g.DrawLine(wire, f.Project(new(z, i, 0)), f.Project(new(z, i, 1)));
            }
        }
        g.DrawLine(axis, f.Project(Vector3.Zero), f.Project(Vector3.One));
        void Ring(float x, float y)
        {
            g.DrawEllipse(black, x - 4, y - 4, 8, 8);
            g.DrawEllipse(bright, x - 4, y - 4, 8, 8);
        }
        PointF p = f.Project(f.Probe);
        Ring(p.X, p.Y);
        g.Restore(saved);
        var a = f.Section;
        if (a.Width == 0) return;
        int count = Math.Clamp(a.Width / 19, 9, 36);
        float step = a.Width / (float)count;
        using var ink = new Pen(Color.FromArgb(220, 244, 244, 244));
        using var dark = new Pen(Color.FromArgb(200, 24, 24, 24));
        for (int j = 0; j < count; j++)
            for (int i = 0; i < count; i++)
            {
                float x = (i + .5f) * step, y = (j + .5f) * step;
                var r = Cube.At(new(x / a.Width, 1 - y / a.Height, f.Probe.Z), f.Plan.Mode, f.Sense);
                var v = new Vector2(r.Intensity.X, -r.Intensity.Y);
                float length = v.Length() * step * .39f;
                if (length < 1.6f) continue;
                var pen = r.Level(f.What, f.Phase) * f.Gain > .7 ? dark : ink;
                v = Vector2.Normalize(v);
                var end = new Vector2(a.X + x, a.Y + y) + .5f * length * v;
                var start = end - length * v;
                var wing = Math.Min(3, length * .42f);
                g.DrawLine(pen, start.X, start.Y, end.X, end.Y);
                for (int d = -1; d <= 1; d += 2)
                {
                    var t = end - v * wing + new Vector2(-v.Y, v.X) * (.63f * wing * d);
                    g.DrawLine(pen, t.X, t.Y, end.X, end.Y);
                }
            }
        Ring(a.X + f.Probe.X * a.Width, a.Bottom - f.Probe.Y * a.Height);
        // The small velocity locus is a projection perpendicular to the
        // diagonal. At the central pressure node this is an exact circle.
        if (a.Width < row * 17) return;
        PointF Velocity(double angle)
        {
            var v = Cube.Velocity(f.Probe, f.Plan.Mode, f.Sense, angle);
            return new(a.Right - 1.6f * row + .70710678f * row * (v.X - v.Y),
                       a.Bottom + 2 * row + .40824829f * row * (v.X + v.Y - 2 * v.Z));
        }
        var first = Velocity(0);
        for (int i = 1; i <= 48; i++)
        {
            var next = Velocity(i * Math.Tau / 48);
            g.DrawLine(plane, first, next);
            first = next;
        }
        var point = Velocity(f.Phase);
        g.DrawLine(bright, a.Right - 1.6f * row, a.Bottom + 2 * row, point.X, point.Y);
        g.FillEllipse(Brushes.White, point.X - 2, point.Y - 2, 4, 4);
    }

    public override void Dispose()
    {
        disposed = true;
        gl?.Dispose();
        gl = null;
        image = illuminated = [];
        paths = null;
    }
}
