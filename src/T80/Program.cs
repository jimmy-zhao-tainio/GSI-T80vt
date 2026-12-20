using T80.Terminal;

namespace T80;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        ApplicationConfiguration.Initialize();
        if (args is ["-Tab", ..])
        {
            try { TerminalWindow.RunTab(args[1..]); }
            catch (Exception ex) { Console.Error.WriteLine(ex.Message); Environment.ExitCode = 1; }
            return;
        }
        try
        {
            if (EditorRegistration.Handle(args)) return;
            using var window = new TerminalWindow(args, T80.Vi.ViHistoryStore.Local);
            Application.Run(window);
        }
        catch (Exception ex)
        {
            Environment.ExitCode = 1;
            MessageBox.Show(ex.Message, string.Empty, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
    }

    internal static Shell Command(string[] args, string pipe)
    {
        if (args is []) return Shell.PowerShell(pipe, false);
        if (Lisp(args) || Vi(args)) return Shell.PowerShell(pipe, noProfile: true);
        if (Demo(args)) return Shell.PowerShell(pipe, noProfile: true, demo: true);
        if (args.Length == 2 && args[0].Equals("-Open", StringComparison.OrdinalIgnoreCase))
            return Shell.PowerShell(pipe, noProfile: true, open: Path.GetFullPath(args[1]));
        if (args is [var flag] && string.Equals(flag, "-NoProfile", StringComparison.OrdinalIgnoreCase))
            return Shell.PowerShell(pipe, true);
        if (args is ["--", var application, .. var parameters])
            return new Shell(application, parameters);
        throw new ArgumentException("Invalid launch arguments.");
    }

    internal static bool Vi(string[] args) => Vi(args, out _);

    internal static bool Vi(string[] args, out string? file)
    {
        // Explorer's Open With supplies the file as one argument. Keep it
        // literal and out of the shell command, exactly like -Vi file.
        if (args is [var path] && !string.IsNullOrWhiteSpace(path) && path[0] is not ('-' or '/'))
        {
            file = path;
            return true;
        }
        bool editor = args.Length is 1 or 2 && (args[0].Equals("-Vi", StringComparison.OrdinalIgnoreCase) ||
            args[0].Equals("-Vim", StringComparison.OrdinalIgnoreCase));
        file = editor && args.Length == 2 ? args[1] : null;
        return editor;
    }

    internal static bool Lisp(string[] args) =>
        (args.Length is 1 or 2 && args[0].Equals("-Lisp", StringComparison.OrdinalIgnoreCase)) ||
        (args.Length == 2 && args[0].Equals("-Run", StringComparison.OrdinalIgnoreCase));

    internal static bool Demo(string[] args) =>
        args is [var flag] && string.Equals(flag, "-Demo", StringComparison.OrdinalIgnoreCase);
}
