using System.Globalization;
using Microsoft.Data.Sqlite;
using T80.Dml;

namespace T80.Study;

// A view owns a selection, never a writer. A refresh grabs a new cut explicitly.
// A late read must not move the cursor back after another user action.
internal sealed class OperatorView
{
    private readonly string path, identity;
    private FleetView map;
    private string[]? details;
    private int generation;

    internal string? Address => map.Selected == null ? null : $"{map.Pin}/{map.Watch}/{map.Selected}";

    internal OperatorView(string path, string? address)
    {
        this.path = path;
        using var db = Workspace.Open(path);
        identity = db.Id;
        var parts = (address ?? "main").Split('/', 3);
        if (parts.Length == 2) throw new InvalidDataException("Expected a branch, a cut, or a full observation address.");
        map = new FleetView(db.ReadFleet(parts[0]));
        if (parts.Length == 3) map.Locate(parts[1], parts[2]);
    }

    private void LeaveDetails()
    {
        details = null;
        generation++;
    }

    internal void Pick(Rectangle area, Point point, int scale)
    {
        LeaveDetails();
        map.Pick(area, point, scale);
    }

    internal void Reset() { LeaveDetails(); map.Reset(); }
    internal void Move(int dx, int dy) { LeaveDetails(); map.Move(dx, dy); }
    internal void Cycle(int direction) { LeaveDetails(); map.Cycle(direction); }

    internal async Task Read(Keys key)
    {
        if (key == Keys.D && details != null) { LeaveDetails(); return; }
        int request = ++generation;
        string pin = map.Pin;
        string? watch = map.Watch, subject = map.Selected;
        if (key == Keys.D && subject == null) return;
        try
        {
            var result = await Task.Run<(FleetView? Map, string[]? Details)>(() =>
            {
                using var db = Workspace.Open(path);
                if (db.Id != identity) throw new InvalidDataException("The file now identifies a different workspace.");
                if (key == Keys.D) return (null, Evidence(db, pin, watch!, subject!));
                var (branch, revision) = db.Resolve(pin);
                string target = branch.Name;
                if (key == Keys.B)
                {
                    var choices = db.Branches().Where(b => b.FrozenAt == null || b.FrozenAt >= revision).ToArray();
                    int next = (Array.FindIndex(choices, b => b.Name == branch.Name) + 1) % choices.Length;
                    target = $"{choices[next].Name}@{revision}";
                }
                var fleet = db.ReadFleet(target);
                var view = new FleetView(fleet);
                if (subject != null)
                    view.Locate(watch != null && fleet.Watches.Contains(watch) ? watch : fleet.Watches[0], subject);
                return (view, null);
            });
            if (request != generation) return;
            if (result.Map != null) map = result.Map;
            details = result.Details;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or SqliteException or UnauthorizedAccessException)
        {
            if (request == generation) details = [pin, ex.Message];
        }
    }

    private static string[] Evidence(Workspace db, string pin, string watch, string subject)
    {
        var window = db.Explain(pin, watch, subject);
        var def = window.Program;
        var rule = window.Rule;
        var rows = new List<string> { $"{pin}/{watch}/{subject}", "" };
        string rhs = rule.Right == null ? "" : $"{rule.Right} * {rule.Factor.ToString("R", CultureInfo.InvariantCulture)} + ";
        rows.Add(FormattableString.Invariant($"{rule.Left} {rule.Op} {rhs}{rule.Offset:R}    x{rule.Consecutive}"));
        if (window.First is { } hit)
        {
            rows.Add($"onset {hit.Onset}    confirmed {hit.Confirmed}    batch {hit.Revision}");
            if (!window.HasPredecessor) rows.Add("preceding step unobserved");
        }
        else rows.Add($"unconfirmed    last {window.LastStep}    gaps {window.Gaps}    partial rows {window.Unknown}");
        rows.Add("");
        rows.Add("    step   batch" + string.Concat(def.Signals.Select(s => $"{s.Name + "[" + s.Unit + "]",18}")));
        foreach (var e in window.Rows)
            rows.Add($"{e.Step,8}{e.Revision,8}" +
                string.Concat(e.Values.Select(v => (v?.ToString("R", CultureInfo.InvariantCulture) ?? "?").PadLeft(18))));
        if (window.Truncated) rows.Add($"... through {window.First!.Confirmed}");
        return rows.ToArray();
    }

    internal void Draw(VgaSurface surface, Rectangle area)
    {
        if (details == null) { map.Draw(surface, area); return; }
        int width = area.Width - 2 * surface.CellWidth;
        int n = Math.Min(details.Length, area.Height / surface.CellHeight);
        for (int i = 0; i < n; i++)
            surface.Print(details[i], area.Left + surface.CellWidth, area.Top + i * surface.CellHeight,
                width, i == 0 || i > 5 ? VgaSurface.White : VgaSurface.Dim);
    }
}
