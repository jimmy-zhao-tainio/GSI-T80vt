using Microsoft.Win32;
using Xunit;

namespace T80.Tests;

public sealed class EditorRegistrationTests : IDisposable
{
    private const string Classes = @"Software\Classes";
    private const string ProgId = "GSI.T80vt.Text";
    private const string Program = Classes + @"\" + ProgId;
    private const string Application = Classes + @"\Applications\t80.exe";
    private const string Registered = @"Software\RegisteredApplications";
    private const string Name = "GSI-T80vt";
    private static readonly string[] Extensions = [".txt", ".log", ".ini", ".md", ".lisp"];
    private static readonly string Exe = Path.Combine(Path.GetTempPath(), "Éditeur & outils", "t80.exe");

    // Every path, including Software\Classes, is relative to this private root.
    private readonly string sandbox = $@"Software\T80.EditorRegistrationTests-{Guid.NewGuid():N}";
    private readonly RegistryKey root;

    public EditorRegistrationTests() => root = Registry.CurrentUser.CreateSubKey(sandbox);

    public void Dispose()
    {
        root.Dispose();
        Registry.CurrentUser.DeleteSubKeyTree(sandbox, throwOnMissingSubKey: false);
    }

    private object? Read(string key, string? name = null)
    {
        using var sub = root.OpenSubKey(key);
        return sub?.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
    }

    private void Put(string key, string? name, string value)
    {
        using var sub = root.CreateSubKey(key);
        sub.SetValue(name, value, RegistryValueKind.String);
    }

    private string AssertInstalled(string exe)
    {
        foreach (string key in new[] { Program, Application })
        {
            Assert.Equal($"\"{exe}\" -Vi \"%1\"", Read(key + @"\shell\open\command"));
            Assert.Equal($"\"{exe}\",0", Read(key + @"\DefaultIcon"));
        }

        string capabilities = Assert.IsType<string>(Read(Registered, Name));
        Assert.StartsWith(@"Software\", capabilities, StringComparison.OrdinalIgnoreCase);
        Assert.EndsWith(@"\Capabilities", capabilities, StringComparison.OrdinalIgnoreCase);
        Assert.Equal($"\"{exe}\",0", Read(capabilities, "ApplicationIcon"));
        foreach (string ext in Extensions)
        {
            // Windows resolves a sole OpenWithProgids entry as the default
            // for a previously unassigned extension. Advertise via the app.
            Assert.Null(Read($@"{Classes}\{ext}\OpenWithProgids", ProgId));
            Assert.Equal("", Read(Application + @"\SupportedTypes", ext));
            Assert.Equal(ProgId, Read(capabilities + @"\FileAssociations", ext));
        }
        return capabilities;
    }

    private void AssertRemoved(string capabilities)
    {
        Assert.Null(Read(Registered, Name));
        Assert.Null(Read(capabilities, "ApplicationIcon"));
        foreach (string key in new[] { Program, Application })
        {
            Assert.Null(Read(key + @"\shell\open\command"));
            Assert.Null(Read(key + @"\DefaultIcon"));
        }
        foreach (string ext in Extensions)
        {
            Assert.Null(Read($@"{Classes}\{ext}\OpenWithProgids", ProgId));
            Assert.Null(Read(Application + @"\SupportedTypes", ext));
            Assert.Null(Read(capabilities + @"\FileAssociations", ext));
        }
    }

    [Fact]
    public void RepeatedInstallAndRemovalLeaveTheChoiceOfDefaultToWindows()
    {
        EditorRegistration.Install(root, Exe);
        string capabilities = AssertInstalled(Exe);
        EditorRegistration.Install(root, Exe);
        Assert.Equal(capabilities, AssertInstalled(Exe));
        foreach (string ext in Extensions)
        {
            using var extension = root.OpenSubKey($@"{Classes}\{ext}");
            Assert.Null(extension);
        }

        EditorRegistration.Remove(root, Exe);
        AssertRemoved(capabilities);
        EditorRegistration.Remove(root, Exe);
        AssertRemoved(capabilities);
    }

    [Fact]
    public void UpgradeRespectsAnExistingPublisherSubkey()
    {
        const string previous = @"Software\Previous\GSI-T80vt\Capabilities";
        Put(Registered, Name, previous);
        Put(previous, "ApplicationName", Name);
        EditorRegistration.Install(root, Exe);
        Assert.Equal(previous, AssertInstalled(Exe));
        EditorRegistration.Remove(root, Exe);
        AssertRemoved(previous);
    }

    [Fact]
    public void RemovingThePreviousCopyCannotUnregisterAMovedEditor()
    {
        string moved = Path.Combine(Path.GetTempPath(), "Second location", "t80.exe");
        EditorRegistration.Install(root, Exe);
        EditorRegistration.Install(root, moved);
        string capabilities = AssertInstalled(moved);
        EditorRegistration.Remove(root, Exe);
        Assert.Equal(capabilities, AssertInstalled(moved));
        EditorRegistration.Remove(root, moved);
        AssertRemoved(capabilities);
    }

    [Fact]
    public void DifferentCasingOfTheSamePathRemovesCommandsAndIconsTogether()
    {
        string directory = Path.GetTempPath();
        string installed = Path.Combine(directory, "TYPE80", "t80.exe");
        EditorRegistration.Install(root, installed);
        string capabilities = AssertInstalled(installed);
        EditorRegistration.Remove(root, Path.Combine(directory, "Type80", "t80.exe"));
        AssertRemoved(capabilities);
    }

    [Fact]
    public void AnUnrelatedT80ExecutableCannotBeTakenOverByInstallation()
    {
        const string key = Application + @"\shell\open\command";
        const string other = "\"C:\\Another app\\t80.exe\" \"%1\"";
        Put(key, null, other);
        Assert.Throws<IOException>(() => EditorRegistration.Install(root, Exe));
        Assert.Equal(other, Read(key));
        Assert.Null(Read(Registered, Name));
        Assert.Null(Read(Program + @"\shell\open\command"));
    }

    [Fact]
    public void RemovalLeavesValuesEditedAfterRegistrationAlone()
    {
        const string icon = Program + @"\DefaultIcon";
        const string openWith = Classes + @"\.log\OpenWithProgids";
        EditorRegistration.Install(root, Exe);
        Put(icon, null, "custom.ico,0");
        Put(openWith, ProgId, "changed");
        EditorRegistration.Remove(root, Exe);
        Assert.Equal("custom.ico,0", Read(icon));
        Assert.Equal("changed", Read(openWith, ProgId));
        Assert.Null(Read(Registered, Name));
        Assert.Null(Read(Application + @"\shell\open\command"));
    }

    [Fact]
    public void OtherAssociationsAndExtraSubkeysSurviveInstallAndRemoval()
    {
        const string explorer = @"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts\.txt";
        var entries = new List<(string Key, string? Name, string Value)>
        {
            (Registered, "Other editor", @"Software\Other\Capabilities"),
            (explorer + @"\UserChoice", "ProgId", "Other.Editor"),
            (explorer + @"\OpenWithList", "a", "other.exe"),
            (Application + @"\SupportedTypes", ".other", ""),
            (Application + @"\shell\print\command", null, "other print"),
            (Program + @"\shell\open\command", "ExtraValue", "keep"),
            (Program + @"\shell\open\extra\child", null, "keep child")
        };
        foreach (string ext in Extensions)
        {
            entries.Add(($@"{Classes}\{ext}", null, "Other.Editor"));
            entries.Add(($@"{Classes}\{ext}\OpenWithProgids", "Other.Editor", "keep"));
        }

        void AssertPreserved()
        {
            foreach (var (key, name, value) in entries) Assert.Equal(value, Read(key, name));
        }

        foreach (var (key, name, value) in entries) Put(key, name, value);
        EditorRegistration.Install(root, Exe);
        string capabilities = AssertInstalled(Exe);
        AssertPreserved();
        entries.Add((capabilities + @"\FileAssociations", ".other", "Other.Editor"));
        Put(capabilities + @"\FileAssociations", ".other", "Other.Editor");

        EditorRegistration.Remove(root, Exe);
        AssertRemoved(capabilities);
        AssertPreserved();
    }
}
