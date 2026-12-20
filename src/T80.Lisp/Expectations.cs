using System.Text.Json;
using DotCL;
using T80.Analysis;

namespace T80.Lisp;

// Lisp owns identity, equality and permission. Neither the wire protocol
// nor the display interprets an identifier or compares a printed value.
internal static class Expectations
{
    private sealed record Reading(string Id, string Status, string Change,
        int? BeforeIndex, string? Before, int? AfterIndex, string? After,
        [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        ExpectProjection? Projection);

    private sealed record Check(string Kind, string Id, string? Property, string? Expected,
        string Status, string Presence, string? Actual, int? AfterIndex);

    private static readonly JsonSerializerOptions Wire = new() { PropertyNamingPolicy = JsonNamingPolicy.KebabCaseLower };

    internal static object? Report(object?[] args, Action<string>? emit, ViInvocation? editor)
    {
        if (args is ["observing"]) return emit != null ? true : null;
        if (args is ["editing"]) return editor != null ? true : null;
        if (args is not [string action, LispVector { Rank: 1 } data, LispVector { Rank: 1 } criteria]
            || data.Length > 65536 || criteria.Length > 65536)
            throw new ArgumentException("Expected up to 65536 EXPECT records and 65536 requirements.");
        int budget = 4 * 1024 * 1024;
        string Text(LispObject v)
        {
            if (v is not LispString text) throw new ArgumentException("Expected a display string.");
            if ((budget -= text.Value.Length) < 0) throw new ArgumentException("EXPECT evidence exceeds 4M characters.");
            return text.Value;
        }

        static int? IndexOf(LispObject v) => v switch
        {
            Nil => null,
            Fixnum { Value: > 0 and <= int.MaxValue } i => (int)i.Value,
            _ => throw new ArgumentException("Expected a positive record index.")
        };

        ExpectAxis Axis(LispObject v, int maximum)
        {
            if (v is not LispVector { Rank: 1, Length: 2 } pair || IndexOf(pair[0]) is not int index || index > maximum)
                throw new ArgumentException("Expected an axis position and label.");
            return new(index, Text(pair[1]));
        }

        int propertyCount = 0, allowed = 0, violations = 0;
        ExpectProjection? Project(LispVector row)
        {
            if (row[6] is Nil && row[7] is Nil && row[8] is Nil) return null;
            ExpectAxis? x = null, y = null;
            if (row[6] is not Nil || row[7] is not Nil)
            {
                x = Axis(row[6], data.Length);
                y = Axis(row[7], data.Length);
            }
            if (row[8] is Nil) return new(x, y, null);
            if (row[8] is not LispVector { Rank: 1 } values || values.Length > 262144 - propertyCount)
                throw new ArgumentException("Expected up to 262144 property readings.");
            propertyCount += values.Length;
            var properties = new ExpectProperty[values.Length];
            for (int j = 0; j < properties.Length; j++)
            {
                if (values[j] is not LispVector { Rank: 1, Length: 4 } p)
                    throw new ArgumentException("Invalid EXPECT property.");
                string status = Text(p[1]);
                if (status == "permitted") allowed++;
                else if (status == "unexpected") violations++;
                else if (status != "same") throw new ArgumentException("Invalid EXPECT property disposition.");
                properties[j] = new(Axis(p[0], 262144), status,
                    p[2] is Nil ? null : Text(p[2]), p[3] is Nil ? null : Text(p[3]));
            }
            return new(x, y, properties);
        }

        var rows = new Reading[data.Length];
        int same = 0, permitted = 0, unexpected = 0;
        for (int i = 0; i < data.Length; i++)
        {
            if (data[i] is not LispVector { Rank: 1, Length: 9 } row)
                throw new ArgumentException("Invalid EXPECT record.");
            string id = Text(row[0]), status = Text(row[1]);
            int? a = IndexOf(row[2]), b = IndexOf(row[4]);
            if (a == null && b == null) throw new ArgumentException("Missing both sides.");
            switch (status)
            {
                case "same" when a != null && b != null: same++; break;
                case "permitted": permitted++; break;
                case "unexpected": unexpected++; break;
                default: throw new ArgumentException("Invalid EXPECT disposition.");
            }
            string change = a == null ? "added" : b == null ? "removed" : status == "same" ? "same" : "changed";
            rows[i] = new(id, status, change, a, a == null ? null : Text(row[3]), b, b == null ? null : Text(row[5]), Project(row));
        }

        if (rows.Any(r => (r.Projection?.X != null) != (rows[0].Projection?.X != null)
            || (r.Projection?.Properties != null) != (rows[0].Projection?.Properties != null)))
            throw new ArgumentException("Inconsistent EXPECT projection.");

        var checks = new Check[criteria.Length];
        for (int i = 0; i < criteria.Length; i++)
        {
            if (criteria[i] is not LispVector { Rank: 1, Length: 8 } entry)
                throw new ArgumentException("Invalid EXPECT postcondition.");
            checks[i] = new(Text(entry[0]), Text(entry[1]), entry[2] is Nil ? null : Text(entry[2]),
                entry[3] is Nil ? null : Text(entry[3]), Text(entry[4]), Text(entry[5]),
                entry[6] is Nil ? null : Text(entry[6]), IndexOf(entry[7]));
        }

        if (action == "emit" && emit != null)
        {
            var output = new Dictionary<string, object>
            {
                ["instrument"] = "expect", ["total"] = rows.Length, ["same"] = same,
                ["permitted"] = permitted, ["unexpected"] = unexpected
            };
            if (rows.Any(r => r.Projection?.Properties != null))
                output["property-counts"] = new { total = propertyCount, same = propertyCount - allowed - violations,
                    permitted = allowed, unexpected = violations };
            if (checks.Length > 0)
            {
                output["required"] = checks.Length;
                output["failed"] = checks.Count(c => c.Status == "failed");
                output["postconditions"] = checks;
            }
            output["rows"] = rows;
            emit(JsonSerializer.Serialize(output, Wire));
        }
        else if (action == "show" && editor != null && (rows.Length > 0 || checks.Length > 0))
        {
            static Cell Side(int? ordinal, string? value) =>
                new(ordinal == null ? "absent" : "present", [], value, Ordinal: ordinal);
            var findings = rows.Select(r => new Observation(r.Id,
                [Side(r.BeforeIndex, r.Before), Side(r.AfterIndex, r.After)], r.Status, Projection: r.Projection)).ToArray();
            // Preserve the operator's axes when every requirement addresses a
            // measured position. Missing records can have no coordinates.
            var positions = rows.Where(r => r.AfterIndex != null && r.Projection?.X != null)
                .ToDictionary(r => r.AfterIndex!.Value, r => r.Projection! with { Properties = null });
            bool located = checks.All(c => c.AfterIndex is int index && positions.ContainsKey(index));
            var requirements = checks.Select((c, i) => new Observation(
                c.Property == null ? c.Id : c.Id + "  " + c.Property,
                [new("required", [], c.Expected ?? "[" + c.Kind + "]", Ordinal: i + 1),
                 new(c.Presence, [], c.Actual ?? "[" + c.Presence.Replace('-', ' ') + "]", Ordinal: c.AfterIndex)],
                c.Status == "passed" ? "same" : "unexpected",
                Projection: located ? positions[c.AfterIndex!.Value] : null)).ToArray();
            var required = requirements.Length == 0 ? null :
                new Report("expect", ["REQUIRED", "AFTER"], requirements, [], requirements.Length);
            editor.ShowTrials(findings.Length == 0 ? new(required!, []) :
                new(new("expect", ["BEFORE", "AFTER"], findings, [], findings.Length), [], Requirements: required));
        }
        else throw new ArgumentException("Invalid EXPECT destination.");
        return null;
    }
}
