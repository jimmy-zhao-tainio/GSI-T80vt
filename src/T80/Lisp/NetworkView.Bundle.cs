using System.Numerics;

namespace T80.Lisp;

internal sealed partial class NetworkView
{
    // Bend each connection toward its sector. Local wiring stays near the
    // perimeter while inter-group paths run further into the field.
    private void Bundle(int a, int b, bool direct, float ink, float ease)
    {
        var circle = map!;
        var start = screen[a];
        var end = screen[b];
        if (start == end) return;
        int u = circle.Index[a], v = circle.Index[b];
        var left = circle.Scene.Nodes[u].Group;
        bool local = left.Length != 0 && left == circle.Scene.Nodes[v].Group && Layout.Groups.Length > 1;
        float radius = local ? .74f : .42f;
        var first = Vector2.Lerp(Vector2.Lerp(start, end, 1f / 3), Project(radius * circle.Handles[u]), ease);
        var second = Vector2.Lerp(Vector2.Lerp(start, end, 2f / 3), Project(radius * circle.Handles[v]), ease);
        // Subdivide in screen space, capping the total geometry on dense frames.
        float bend = Math.Max((start - 2 * first + second).Length(), (first - 2 * second + end).Length());
        int limit = Math.Clamp(750000 / Layout.Scene.Links.Length, 12, 72);
        int pieces = Math.Clamp((int)MathF.Ceiling(MathF.Sqrt(bend * 3)), 2, limit);
        var prior = start;
        for (int j = 1; j <= pieces; j++)
        {
            float t = (float)j / pieces, s = 1 - t;
            var next = (s * s * s) * start + (3 * s * s * t) * first +
                       (3 * s * t * t) * second + (t * t * t) * end;
            Stroke(direct ? 1 : 0, prior, next, ink);
            prior = next;
        }
    }

    private void SectorLabels(VgaSurface surface)
    {
        int cw = surface.CellWidth, ch = surface.CellHeight;
        foreach (var (name, axis, count) in map!.Sectors)
        {
            if (labels.Count >= 64) break;
            if (count == 1 && Layout.Bodies.Length <= 24) continue;
            int w = Math.Min(18, name.Length) * cw;
            var p = Project(axis * 1.09f);
            int x = plot.X + (int)p.X, y = plot.Y + (int)p.Y;
            if (axis.X < -.3f) x -= w;
            else if (axis.X <= .3f) x -= w / 2;
            var r = new Rectangle(x, y - ch / 2, w, ch);
            if (!plot.Contains(r) || labels.Any(l => l.IntersectsWith(r))) continue;
            labels.Add(Rectangle.Inflate(r, cw, 2));
            surface.Print(name, r.X, r.Y, w, VgaSurface.Dim);
        }
    }
}
