using DotCL;
using static DotCL.DotclHost;

namespace T80.Lisp;

// A callback stays in the image. Its handle expires as soon as the binding
// changes, so an old key request cannot run a newly installed function.
internal sealed class ViBindings
{
    private readonly Dictionary<(bool Command, string Key), string> bindings = [];
    private sealed record Interactive(LispFunction Function);
    private readonly Dictionary<string, object> functions = [];
    private readonly Dictionary<(bool, string), ViBinding> updates = [];
    private readonly HashSet<(bool, string)> primitives = [];
    private int next;
    private bool loading;

    internal void Install(string defaults)
    {
        Register("%vi-bind", args => Bind(false, args));
        Register("%vi-command", args => Bind(true, args));
        Register("%vi-interactive", args => args is [LispFunction fn]
            ? new Interactive(fn) : throw new ArgumentException("Expected a function."));
        Register("%vi-interactive-function", args => args is [Interactive action] ? action.Function : null);
        loading = true;
        EvalString(defaults);
        loading = false;
    }

    private object? Bind(bool command, object?[] args)
    {
        if (args.Length is not (1 or 2) || args[0] is not string { Length: > 0 and <= 64 } key ||
            key.Any(char.IsControl) || (command && key.Any(c => c is ':' or '!' || char.IsWhiteSpace(c))))
            throw new ArgumentException("Expected a key sequence or command name of 1 to 64 characters.");

        var id = (command, key);
        bindings.TryGetValue(id, out var previous);
        if (args.Length == 1)
            return previous != null && functions.TryGetValue(previous, out var fn) ? fn : previous;

        string? action;
        switch (args[1])
        {
            case null:
                action = null;
                break;
            case string name:
                if (loading) primitives.Add((command, name));
                else if (!primitives.Contains((command, name)))
                    throw new ArgumentException($"Unknown vi action '{name}'.");
                action = name;
                break;
            case Interactive interactive:
                action = $"lisp:interactive:{++next}";
                functions.Add(action, interactive);
                break;
            case LispFunction transform:
                action = $"lisp:{++next}";
                functions.Add(action, transform);
                break;
            default:
                throw new ArgumentException("Expected a vi action string, function or NIL.");
        }

        if (previous != null) functions.Remove(previous);
        if (action == null) bindings.Remove(id);
        else bindings[id] = action;
        if (!loading) updates[id] = new ViBinding(command, key, action);
        return key;
    }

    internal ViBinding[]? TakeChanges()
    {
        if (updates.Count == 0) return null;
        var changes = updates.Values.ToArray();
        updates.Clear();
        return changes;
    }

    internal object? Invoke(string action)
    {
        if (functions.GetValueOrDefault(action) is not Interactive interactive)
            throw new InvalidOperationException("The vi binding has changed.");
        return ToClr(Call("funcall", interactive.Function));
    }

    internal string Transform(string action, string source)
    {
        if (functions.GetValueOrDefault(action) is not LispFunction fn)
            throw new InvalidOperationException("The vi binding has changed.");
        return ToClr(Call("funcall", fn, source)) as string
            ?? throw new InvalidOperationException("A vi transform must return a string.");
    }
}
