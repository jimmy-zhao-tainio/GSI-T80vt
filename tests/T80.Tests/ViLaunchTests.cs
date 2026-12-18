using T80.Terminal;
using Xunit;

namespace T80.Tests;

[Collection(nameof(LinkIsolation))]
public sealed class ViLaunchTests
{
    [Theory]
    [InlineData(@"C:\src\Åsa's $(1+2); [#6] & review.lisp")]
    [InlineData(@"\\server\share\one file.ps1")]
    [InlineData(@".\-Run")]
    [InlineData("draft.txt")]
    public void BareFileUsesTheCleanEditorShellWithoutPassingThePathToPowerShell(string path)
    {
        Assert.True(Program.Vi([path], out var file));
        Assert.Equal(path, file);
        var shell = Program.Command([path], "test-pipe");
        var expected = Shell.PowerShell("test-pipe", noProfile: true);
        Assert.Equal(expected.Executable, shell.Executable);
        Assert.Equal(expected.Arguments, shell.Arguments);
        Assert.False(Program.Lisp([path]));
    }

    [Theory]
    [InlineData("-Unknown")]
    [InlineData("/Unknown")]
    [InlineData("-Run")]
    [InlineData("-Open")]
    [InlineData("--")]
    [InlineData("")]
    [InlineData("  ")]
    public void InvalidLaunchDoesNotBecomeAFile(string option) =>
        Assert.Throws<ArgumentException>(() => Program.Command([option], "test-pipe"));

    [Fact]
    public void ExplicitModesAndCustomCommandsKeepTheirArguments()
    {
        const string file = "one file.lisp";
        Assert.DoesNotContain("-NoProfile", Program.Command([], "test-pipe").Arguments);
        Assert.True(Program.Lisp(["-Run", file]));
        Assert.True(Program.Lisp(["-Lisp"]));
        Assert.True(Program.Demo(["-Demo"]));
        Assert.False(Program.Vi(["-NoProfile"]));
        Assert.True(Program.Vi(["-Vi"], out var scratch));
        Assert.Null(scratch);
        Assert.True(Program.Vi(["-Vim", "-option-like-name"], out var name));
        Assert.Equal("-option-like-name", name);
        var custom = Program.Command(["--", "helper.exe", file, "-Vi"], "test-pipe");
        Assert.Equal("helper.exe", custom.Executable);
        Assert.Equal([file, "-Vi"], custom.Arguments);
        Assert.Throws<ArgumentException>(() => Program.Command([file, "second.txt"], "test-pipe"));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("-NoLink")]
    [InlineData("-Link")]
    public async Task ExplorerPathOpensLiteralSourceInTheHiddenWindow(string? linkOption)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                using var ui = new WindowsFormsSynchronizationContext();
                SynchronizationContext.SetSynchronizationContext(ui);
                OpenLiteral(linkOption);
                done.SetResult();
            }
            catch (Exception ex) { done.SetException(ex); }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await done.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    private static void OpenLiteral(string? linkOption)
    {
        var folder = Directory.CreateTempSubdirectory("t80 vi ");
        try
        {
            string path = Path.Combine(folder.FullName, "Åsa's $(1+2); [#6] & review.lisp");
            const string text = "#.(error \"must not be read\")\n(error \"must not run\")\n";
            File.WriteAllText(path, text);
            using var window = new TerminalWindow(linkOption == null ? [path] : [linkOption, path]);
            window.StartSession();
            Assert.True(window.ShowIcon);
            Assert.NotNull(window.Icon);
            Assert.Empty(window.Text);
            Assert.True(window.Editor.Visible);
            Assert.False(window.Desk.Visible);
            Assert.Null(window.Editor.Message);
            var document = window.Editor.Panes.Current.Document;
            Assert.Equal(path, document.Path);
            Assert.Equal(text, document.Text.ToString());
            Assert.False(document.Dirty);
        }
        finally { folder.Delete(true); }
    }
}
