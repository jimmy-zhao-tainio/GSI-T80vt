using System.Numerics;

namespace T80.Lisp;

// Per occurrence, just like the camera of an image or model. Only unhandled
// keys reach Lisp. Pointer motion, projection and simulation stay on this side.
internal sealed partial class NetworkView : IDisposable
{
    internal readonly NetworkLayout Layout = new();
    private readonly ScopeRenderer renderer = new();
    private Rectangle plot;
    private double? previous;
    private Vector2 center, origin;
    private float scale, zoom = 1;
    private bool automatic = true, paused, pressed;
    private readonly Dictionary<NetworkMode, bool> linkStyles = [];
    internal bool Curved => mode != NetworkMode.Bundle &&
        linkStyles.GetValueOrDefault(mode, Layout.Scene.Curved ?? mode is NetworkMode.Force or NetworkMode.Hops);
    private float bend;
    private int gain;
    private float displayGain, isolation;
    private string? selected, held;
    private Point pointer;
    private NetworkMode mode;
    private NetworkMap? map;
    private string? rootId;
    private bool rebuild, external;
    internal bool External => mode == NetworkMode.Bundle && external && Layout.Groups.Length >= 2;
    private float transition = 1;
    private Vector2[] departure = [];
    private readonly Dictionary<NetworkMode, (Vector2 Center, float Scale, float Zoom)> cameras = [];
    internal NetworkMode Mode => mode;
    internal NetworkMap? Map => map;

    private void Switch(NetworkMode next)
    {
        if (next == mode) return;
        Release();
        if (automatic || plot.Height <= 0) cameras.Remove(mode);
        else cameras[mode] = (center, scale / plot.Height, zoom);
        mode = next;
        automatic = !cameras.TryGetValue(mode, out var saved);
        zoom = automatic ? 1 : saved.Zoom;
        scale = saved.Scale * plot.Height;
        center = saved.Center;
        if (mode == NetworkMode.Hops && selected != null) rootId = selected;
        rebuild = true;
    }

    private void Arrange(Rectangle area)
    {
        if (screen.Length != 0 && !plot.IsEmpty && plot.Size == area.Size)
        {
            departure = (Vector2[])screen.Clone();
            transition = 0;
        }
        else transition = 1;
        map = mode == NetworkMode.Force ? null :
            new NetworkMap(Layout, mode, (float)area.Width / area.Height, rootId);
        if (map is { Root: >= 0 } && Layout.IndexOf(rootId) < 0)
            rootId = map.Scene.Nodes[map.Root].Id;
        rebuild = false;
    }

    internal bool Animating { get; private set; }
    internal string? Selected => selected;
    internal string? FallbackReason => renderer.FallbackReason;
    internal bool Contains(Point p) => plot.Contains(p);

    private Vector2 Project(Vector2 position) => origin + (position - center) * scale;
    internal Vector2 World(Point client) =>
        center + (new Vector2(client.X - plot.X, client.Y - plot.Y) - origin) / scale;

    private void Camera(Rectangle area, double dt)
    {
        bool resized = area.Size != plot.Size;
        if (resized && !automatic && plot.Height > 0) scale *= (float)area.Height / plot.Height;
        plot = area;
        origin = new Vector2(area.Width, area.Height) * .5f;
        if (!automatic || pressed && !resized && scale > 0) return;
        if (map != null)
        {
            Vector2 low = new(-1), high = new(1);
            if (mode == NetworkMode.Fan && map.Positions.Length > 0) low = high = map.Positions[0];
            foreach (var p in map.Positions)
            {
                low = Vector2.Min(low, p);
                high = Vector2.Max(high, p);
            }
            center = (low + high) / 2;
            var extent = Vector2.Max(high - low, new Vector2(.01f));
            scale = (mode == NetworkMode.Bundle ? .84f : .91f) *
                    Math.Min(area.Width / extent.X, area.Height / extent.Y);
            return;
        }
        var nodes = Layout.Bodies;
        var lo = nodes.Length == 0 ? Vector2.Zero : nodes[0].Position;
        var hi = lo;
        foreach (var b in nodes)
        {
            lo = Vector2.Min(lo, b.Position);
            hi = Vector2.Max(hi, b.Position);
        }
        var span = Vector2.Max(hi - lo, new Vector2(90));
        float fit = .88f * Math.Min(area.Width / span.X, area.Height / span.Y);
        float blend = resized || scale == 0 ? 1 : 1 - MathF.Exp(-7 * (float)dt);
        center = Vector2.Lerp(center, (hi + lo) * .5f, blend);
        scale += (fit - scale) * blend;
    }

    internal void Wheel(Point at, double steps)
    {
        if (scale <= 0) return;
        var before = World(at);
        float next = Math.Clamp(zoom * MathF.Pow(1.2f, (float)steps), .125f, 128);
        scale *= next / zoom;
        center += before - World(at);
        zoom = next;
        automatic = false;
    }

    internal void Press(Point at, bool pan, bool twice)
    {
        pointer = at;
        pressed = true;
        held = null;
        if (pan) return;
        var p = new Vector2(at.X - plot.Left, at.Y - plot.Top);
        float best = 100;
        int target = -1;
        for (int i = 0; i < Layout.Bodies.Length; i++)
        {
            float d = Vector2.DistanceSquared(p, screen[i]);
            if (d >= best) continue;
            best = d;
            target = i;
        }
        selected = target >= 0 ? Layout.Bodies[target].Id : null;
        if (twice && target >= 0) Toggle(target);
        else held = selected;
    }

    internal void Drag(Point at)
    {
        if (!pressed || scale <= 0 || at == pointer) return;
        automatic = false;
        Vector2 delta = new Vector2(at.X - pointer.X, at.Y - pointer.Y) / scale;
        pointer = at;
        int i = Layout.IndexOf(held);
        if (i < 0 || mode != NetworkMode.Force) center -= delta;
        else Layout.Move(i, delta);
    }

    internal void Release()
    {
        held = null;
        pressed = false;
    }

    private void Toggle(int i)
    {
        if (i < 0 || Layout.Bodies[i].Group is not { } g) return;
        g.Closed = !g.Closed;
        if (map != null) rebuild = true;
    }

    internal bool Key(string key)
    {
        switch (key)
        {
            case "D1": case "NUMPAD1": Switch(NetworkMode.Force); break;
            case "D2": case "NUMPAD2": Switch(NetworkMode.Fan); break;
            case "D3": case "NUMPAD3": Switch(NetworkMode.Bundle); break;
            case "D4": case "NUMPAD4": Switch(NetworkMode.Hops); break;
            case "X" when mode == NetworkMode.Bundle:
                external = !external;
                break;
            case "H" when mode == NetworkMode.Hops && selected != null:
                rootId = selected;
                automatic = true;
                zoom = 1;
                rebuild = true;
                break;
            case "B" when mode != NetworkMode.Bundle: linkStyles[mode] = !Curved; break;
            case "SPACE": paused = !paused; break;
            case "C": Toggle(Layout.IndexOf(selected)); break;
            case "G":
                bool close = Layout.Groups.Any(g => !g.Closed);
                foreach (var g in Layout.Groups) g.Closed = close;
                if (map != null) rebuild = true;
                break;
            case "LEFT": case "RIGHT":
                if (Layout.Bodies.Length == 0) break;
                int index = Layout.IndexOf(selected);
                int n = Layout.Bodies.Length;
                int step = key == "LEFT" ? -1 : 1;
                if (index < 0 && step < 0) index = 0;
                do { index = (index + step + n) % n; }
                while (Layout.Bodies[index].Group is { Closed: true } g && index != g.First);
                selected = Layout.Bodies[index].Id;
                break;
            case "OEM4": case "OEMOPENBRACKETS": gain = Math.Max(-24, gain - 3); break;
            case "OEM6": case "OEMCLOSEBRACKETS": gain = Math.Min(24, gain + 3); break;
            case "D0": case "NUMPAD0": case "R":
                zoom = 1;
                automatic = true;
                scale = 0;
                selected = null;
                if (key == "R") gain = 0;
                break;
            default: return false;
        }
        return true;
    }

    internal void Draw(VgaSurface surface, Rectangle bounds, NetworkScene scene, double seconds)
    {
        int bar = bounds.Height >= 2 * surface.CellHeight ? surface.CellHeight : 0;
        var field = bounds with { Height = bounds.Height - bar };
        if (field.Width < 1 || field.Height < 1) return;
        double dt = Math.Clamp(seconds - (previous ?? seconds), 0, .067);
        if (!ReferenceEquals(scene, Layout.Scene))
        {
            var old = Layout.Scene;
            if (old.Curved != scene.Curved) linkStyles.Clear();
            if (old.Layout != scene.Layout)
                Switch(scene.Layout switch
                {
                    "fan" => NetworkMode.Fan, "bundle" => NetworkMode.Bundle,
                    "hops" => NetworkMode.Hops, _ => NetworkMode.Force
                });
            var prior = Layout.Bodies;
            Layout.Update(scene);
            if (Layout.IndexOf(selected) < 0) selected = null;
            if (Layout.IndexOf(held) < 0) Release();
            if (!ReferenceEquals(prior, Layout.Bodies) || batches[0].Segments == null)
            {
                Resize(scene, old, map != null || mode != NetworkMode.Force);
                if (map != null) rebuild = true;
            }
        }
        if (previous == null) bend = Curved ? 1 : 0;
        previous = seconds;
        if (rebuild || mode == NetworkMode.Fan && plot.Size != field.Size) Arrange(field);
        if (transition < 1) transition = Math.Min(1, transition + (float)dt / .42f);
        Animating = Layout.Advance(dt, paused || map != null, Layout.IndexOf(held)) || transition < 1;
        float goalBend = Curved ? 1 : 0;
        float step = (float)dt * 5;
        bend += Math.Clamp(goalBend - bend, -step, step);
        Animating |= bend != goalBend;
        // Change exposure in place, keeping projections and hit tests current.
        float Approach(float value, float goal)
        {
            if (Math.Abs(goal - value) < .01f) return goal;
            Animating = true;
            return goal + (value - goal) * MathF.Exp(-38 * (float)dt);
        }
        if (scene.Nodes.Length == 0)
        {
            displayGain = gain;
            isolation = 0;
        }
        else
        {
            displayGain = Approach(displayGain, gain);
            int pick = Layout.IndexOf(selected);
            bool root = map is { Root: >= 0 } && pick >= 0 && map.Index[pick] == map.Root;
            isolation = Approach(isolation, pick < 0 || root ? 0 : 1);
        }
        Camera(field, dt);
        Paint(surface, bar);
    }

    public void Dispose() => renderer.Dispose();
}
