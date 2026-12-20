using DotCL;
using static DotCL.DotclHost;

namespace T80.Lisp;

internal static class Instruments
{
    private sealed record Live(object Paint, object? Receive);
    private sealed record Box(string Kind, object?[] Parts);

    public static bool IsView(object? obj) => obj is Live or Box or Panel;

    public static void Register()
    {
        RegisterDrawing();
        Scopes.RegisterDrawing();
        DotclHost.Register("%network", a => Networks.Create(a[0], a[1], a[2], a[3], a[4]));
        DotclHost.Register("%text", a => new Panel((string)a[0]!, a.Skip(1).Cast<string>().ToArray()));
        DotclHost.Register("%box", a => new Box((string)a[0]!, a[1..]));
        DotclHost.Register("%live", a => new Live(a[0]!, a[1]));
        DotclHost.Register("%snapshot", a => Freeze(Render(a[0])));
        DotclHost.Register("%operate", a =>
        {
            Operate(a[0], (string)a[1]!, Convert.ToInt32(a[2]), Convert.ToInt32(a[3]), (string)a[4]!);
            return null;
        });
        DotclHost.Register("%describe-panel", a => Describe(Render(a[0])));
        DotclHost.Register("%viewp", a => IsView(a[0]) ? true : null);
    }

    private static Panel Freeze(Panel p) => p with
    {
        Pixels = p.Pixels?.ToArray(),
        Layers = p.Layers?.Select(layer => layer with
        {
            Commands = layer.Commands.ToArray(), Transform = layer.Transform?.ToArray()
        }).ToArray(),
        Children = p.Children?.Select(Freeze).ToArray()
    };

    private static object Describe(Panel p) => ToLispList(new object[] {
        p.Kind, p.Name, p.Width, p.Height, ToLispList(p.Lines ?? []),
        ToLispList((p.Children ?? []).Select(Describe).ToArray())
    });

    public static void Operate(object? obj, string key, int x, int y, string part)
    {
        if (obj is Live { Receive: { } receive })
            Call("funcall", receive, key, x, y, part);
        else if (obj is Box box)
            foreach (var child in box.Parts) Operate(child, key, x, y, part);
    }

    public static Panel Render(object? value)
    {
        int count = 0, bytes = 0;
        var scopes = new Scopes.Budget();
        var networks = new Networks.Budget();
        Panel Visit(object? o, int depth)
        {
            if (++count > 512 || depth >= 20) throw new InvalidOperationException("Instrument exceeds layout limit.");
            switch (o)
            {
                case Live live: return Visit(ToClr(Call("funcall", live.Paint)), depth + 1);
                case Box box:
                    return new Panel(box.Kind, Children: box.Parts.Select(v => Visit(v, depth + 1)).ToArray());
                case Panel p:
                    bytes = checked(bytes + (p.Pixels?.Length ?? 0) + (p.Lines?.Sum(s => s.Length) ?? 0));
                    if (p.Layers != null) bytes = checked(bytes + scopes.Measure(p.Layers));
                    if (p.Network != null) bytes = checked(bytes + networks.Measure(p.Network));
                    if (p.Fills != null)
                        foreach (var fill in p.Fills)
                        {
                            scopes.Add(fill.Vertices.Length / 2, fill.Vertices.Length);
                            bytes = checked(bytes + sizeof(float) * fill.Vertices.Length);
                        }
                    if (p.Labels != null) bytes = checked(bytes + p.Labels.Sum(label => label.Text.Length));
                    if (bytes > 4_194_304) throw new InvalidOperationException("Instrument exceeds frame limit.");
                    return p with { Children = p.Children?.Select(v => Visit(v, depth + 1)).ToArray() };
                case string s: return Visit(new Panel("text", [s]), depth + 1);
                default: throw new ArgumentException("Expected a text, plot, scope, network, box or live instrument.");
            }
        }
        return Visit(value, 0);
    }

    private static void RegisterDrawing()
    {
        static int N(object? value) => Convert.ToInt32(value);
        static Panel Target(object? o) => o is Panel { Pixels: not null } p ? p : throw new ArgumentException("Expected a plot.");
        DotclHost.Register("%plot", a =>
        {
            int w = N(a[0]), h = N(a[1]);
            if (w is < 1 or > 4096 || h is < 1 or > 4096 || w * h > 4_194_304)
                throw new ArgumentException("Invalid plot size.");
            return new Panel("plot", Width: w, Height: h, Pixels: new byte[w * h], Name: (string)a[2]!);
        });
        DotclHost.Register("%dot", a =>
        {
            var p = Target(a[0]);
            Put(p, N(a[1]), N(a[2]), Convert.ToByte(a[3]));
            return p;
        });
        DotclHost.Register("%line", a =>
        {
            var p = Target(a[0]);
            Line(p, N(a[1]), N(a[2]), N(a[3]), N(a[4]), Convert.ToByte(a[5]));
            return p;
        });
    }

    private static void Put(Panel p, int x, int y, byte ink)
    {
        if ((uint)x < (uint)p.Width && (uint)y < (uint)p.Height)
            p.Pixels![y * p.Width + x] = ink;
    }

    // Clip the parameter interval before rasterization. Even a very distant
    // endpoint takes at most one screen's worth of work.
    private static void Line(Panel p, int x, int y, int u, int v, byte ink)
    {
        double a = 0, b = 1, dx = (double)u - x, dy = (double)v - y;
        bool Clip(double origin, double step, int limit)
        {
            if (step == 0) return origin >= 0 && origin < limit;
            double near = -origin / step, far = (limit - 1 - origin) / step;
            a = Math.Max(a, Math.Min(near, far));
            b = Math.Min(b, Math.Max(near, far));
            return a <= b;
        }
        if (!Clip(x, dx, p.Width) || !Clip(y, dy, p.Height)) return;
        int n = (int)Math.Ceiling((b - a) * Math.Max(Math.Abs(dx), Math.Abs(dy)));
        for (int i = 0; i <= n; i++)
        {
            double t = a + i * (b - a) / Math.Max(1, n);
            Put(p, (int)Math.Round(x + t * dx), (int)Math.Round(y + t * dy), ink);
        }
    }
}
