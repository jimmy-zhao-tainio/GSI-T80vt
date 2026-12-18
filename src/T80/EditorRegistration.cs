using Microsoft.Win32;
using System.Runtime.InteropServices;

namespace T80;

// Offer this executable as a text editor. Windows owns the user's choice.
internal static class EditorRegistration
{
    private const string Name = "GSI-T80vt";
    private const string Id = "GSI.T80vt.Text";
    private const string Classes = @"Software\Classes\";
    private const string Application = Classes + @"Applications\t80.exe";
    private const string Capabilities = @"Software\GSI-T80vt\Capabilities";
    private const string Registered = @"Software\RegisteredApplications";
    private static readonly string[] Extensions = [".txt", ".log", ".md", ".ini", ".lisp"];

    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int change, uint flags, nint first, nint second);

    internal static bool Handle(string[] args)
    {
        if (args is not [var option]) return false;
        bool install = option.Equals("-RegisterEditor", StringComparison.OrdinalIgnoreCase);
        if (!install && !option.Equals("-UnregisterEditor", StringComparison.OrdinalIgnoreCase)) return false;
        var exe = Environment.ProcessPath!;
        if (!Path.GetFileName(exe).Equals("t80.exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Run the editor registration from t80.exe.");
        if (install) Install(Registry.CurrentUser, exe);
        else Remove(Registry.CurrentUser, exe);
        SHChangeNotify(0x08000000, 0, 0, 0); // SHCNE_ASSOCCHANGED
        return true;
    }

    // Install and remove use the same list of application-owned values.
    private readonly record struct Entry(string Key, string Name, string Value);
    // Older installations used a publisher subkey. Keep their existing
    // registration in place so the new executable can also remove it.
    private static string CapabilitiesPath(RegistryKey root)
    {
        using var registered = root.OpenSubKey(Registered);
        if (registered?.GetValue(Name) is string path &&
            path.Split('\\') is ["Software", { Length: > 0 }, Name, "Capabilities"])
        {
            using var app = root.OpenSubKey(path);
            if (app?.GetValue("ApplicationName") as string == Name) return path;
        }
        return Capabilities;
    }

    private static IEnumerable<Entry> Entries(string exe, string capabilities)
    {
        string icon = $"\"{exe}\",0";
        string command = $"\"{exe}\" -Vi \"%1\"";
        yield return new(capabilities, "ApplicationIcon", icon);
        yield return new(capabilities, "ApplicationName", Name);
        yield return new(capabilities, "ApplicationDescription", "Type 80 video terminal and text editor");
        yield return new(Classes + Id, "", "Type 80 text document");
        yield return new(Classes + Id + @"\Application", "ApplicationName", Name);
        yield return new(Classes + Id + @"\Application", "ApplicationIcon", icon);
        yield return new(Application, "FriendlyAppName", Name);
        foreach (var key in new[] { Classes + Id, Application })
        {
            yield return new(key + @"\DefaultIcon", "", icon);
            yield return new(key + @"\shell\open\command", "", command);
        }
        // A sole entry in an extension's OpenWithProgids can become its
        // effective default. Keep all the file types on the application.
        foreach (string ext in Extensions)
        {
            yield return new(Application + @"\SupportedTypes", ext, "");
            yield return new(capabilities + @"\FileAssociations", ext, Id);
        }
        yield return new(Registered, Name, capabilities);
    }

    internal static void Install(RegistryKey root, string exe)
    {
        exe = Path.GetFullPath(exe);
        string capabilities = CapabilitiesPath(root);
        // Reinstalling from a moved build is fine. Don't redirect a different
        // program that happens to have the same executable name.
        using (var app = root.OpenSubKey(Application + @"\shell\open\command"))
        using (var existing = root.OpenSubKey(capabilities))
        {
            if (app?.GetValue("") is string command && command != $"\"{exe}\" -Vi \"%1\"" &&
                existing?.GetValue("ApplicationName") as string != Name)
                throw new IOException("Another t80.exe is already registered for this account.");
        }
        foreach (var entry in Entries(exe, capabilities))
        {
            using var key = root.CreateSubKey(entry.Key);
            key.SetValue(entry.Name, entry.Value, RegistryValueKind.String);
        }
    }

    internal static void Remove(RegistryKey root, string exe)
    {
        exe = Path.GetFullPath(exe);
        string capabilities = CapabilitiesPath(root);
        using (var owner = root.OpenSubKey(capabilities))
            if (!string.Equals(owner?.GetValue("ApplicationIcon") as string, $"\"{exe}\",0",
                StringComparison.OrdinalIgnoreCase)) return;

        var entries = Entries(exe, capabilities).ToArray();
        foreach (var entry in entries.Reverse())
        {
            using var key = root.OpenSubKey(entry.Key, writable: true);
            if (key == null) continue;
            var stored = key.GetValue(entry.Name) as string;
            if (string.Equals(entry.Value, stored, StringComparison.OrdinalIgnoreCase))
                key.DeleteValue(entry.Name, throwOnMissingValue: false);
        }

        // Prune empty keys only within our own registrations. Explorer and
        // other editors can have their own values under the shared keys.
        foreach (var branch in new[] { Application, Classes + Id, capabilities })
        {
            var keys = entries.Select(e => e.Key).Where(k => k.StartsWith(branch, StringComparison.Ordinal));
            foreach (var key in keys.Distinct().OrderByDescending(k => k.Length))
                for (string part = key; part.Length >= branch.Length; part = part[..part.LastIndexOf('\\')])
                {
                    using (var node = root.OpenSubKey(part))
                    {
                        if (node == null) continue;
                        if (node.ValueCount != 0 || node.SubKeyCount != 0) break;
                    }
                    root.DeleteSubKey(part, throwOnMissingSubKey: false);
                }
        }
    }
}
