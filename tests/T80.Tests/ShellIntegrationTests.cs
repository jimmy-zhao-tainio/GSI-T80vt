using System.Collections.Concurrent;
using System.Text;
using T80.ConPty;
using T80.Screen;
using T80.Terminal;
using Xunit;

namespace T80.Tests;

// The real shell waits for the test runner to acknowledge each ConPTY
// marker. Keep CPU-intensive field compilations outside that timed exchange.
[CollectionDefinition(nameof(ShellClock), DisableParallelization = true)]
public sealed class ShellClock;

[Collection(nameof(ShellClock))]
public sealed class ShellIntegrationTests
{
    [Fact]
    public async Task RoomSelectsTheModelOrALiteralFolder()
    {
        var requests = new ConcurrentQueue<ViewRequest>();
        using var pipe = new ViewPipe(requests.Enqueue);
        var shell = Shell.PowerShell(pipe.Name, noProfile: true);
        var temp = Directory.CreateTempSubdirectory("Room levels ");
        try
        {
            string path = temp.CreateSubdirectory("A [3] $(1)").FullName;
            await RunShell(shell, temp.FullName, pipe, new TerminalScreen(100, 30), """
                room
                room '.\A [3] $(1)'
                room -Setup
                room -Setup '.\B [2] $(3)'
                room -Flex
                room -Flex '.\C [3] $(4)'
                try { room -Flex -Simulate; exit 1 } catch {}
                room -Simulate
                room -Simulate -Subs 1
                room -Simulate -Subs 4
                room -Simulate -Subs 6
                try { room -Simulate -Subs 7; exit 1 } catch {}
                try { room -Subs 3 } catch { exit 17 }
                exit 1
                """);
            Assert.Equal(["demo", path, Path.Combine(temp.FullName, "living-room"), Path.Combine(temp.FullName, "B [2] $(3)")],
                requests.Take(4).Select(r => r.Room));
            Assert.Equal([false, false, true, true], requests.Take(4).Select(r => r.Setup));
            Assert.Equal([Path.Combine(temp.FullName, "room-flex"), Path.Combine(temp.FullName, "C [3] $(4)")],
                requests.Skip(4).Take(2).Select(r => r.Room));
            Assert.All(requests.Skip(4).Take(2), request => Assert.True(request.Setup && request.Flex));
            Assert.Equal(new int?[] { null, 1, 4, 6 }, requests.Skip(6).Select(r => r.ReplaySubs));
            Assert.All(requests.Skip(6), simulation =>
            {
                Assert.True(simulation.RunLisp);
                Assert.Equal(Path.Combine(AppContext.BaseDirectory, "samples", "room-replay.lisp"),
                             Assert.Single(simulation.Paths));
            });
            Assert.False(Directory.Exists(Path.Combine(temp.FullName, "living-room")));
        }
        finally { temp.Delete(true); }
    }

    [Fact]
    public async Task PulseInvokesTheModelOrPassesOneLiteralImpulsePath()
    {
        var requests = new ConcurrentQueue<ViewRequest>();
        using var pipe = new ViewPipe(requests.Enqueue);
        var shell = Shell.PowerShell(pipe.Name, noProfile: true);
        var temp = Directory.CreateTempSubdirectory("T80 pulse ");
        try
        {
            string path = Path.Combine(temp.FullName, "sub [2] $(3).wav");
            File.WriteAllBytes(path, []);
            await RunShell(shell, temp.FullName, pipe, new TerminalScreen(100, 30), """
                pulse
                pulse '.\sub [2] $(3).wav'
                exit 17
                """);
            Assert.Equal(["demo", path], requests.Select(r => r.Pulse));
        }
        finally { temp.Delete(true); }
    }

    [Fact]
    public async Task MistResolvesNamedScenesBesideTheInstallationAndExplicitFilesInTheShell()
    {
        var requests = new ConcurrentQueue<ViewRequest>();
        using var pipe = new ViewPipe(request =>
        {
            if (request.Paths is [var file] && !File.Exists(file)) return Task.FromResult(false);
            requests.Enqueue(request);
            return Task.FromResult(true);
        });
        var shell = Shell.PowerShell(pipe.Name, noProfile: true);
        var temp = Directory.CreateTempSubdirectory("MIST launch ");
        try
        {
            string local = Path.Combine(temp.FullName, "scene [2] $(3).LISP");
            string wav = Path.Combine(temp.FullName, "voice [4] $(5).wav");
            File.WriteAllText(local, MistFixtures.Script("pulse").Lisp);
            File.WriteAllText(wav, "(error \"This WAV is data\")");
            var shadow = temp.CreateSubdirectory("samples");
            File.WriteAllText(Path.Combine(shadow.FullName, "mist-pulse.lisp"), "(error \"wrong default\")");
            File.WriteAllText(Path.Combine(shadow.FullName, "mist-cube.lisp"), "(error \"wrong cube\")");
            File.WriteAllText(Path.Combine(shadow.FullName, "mist-local-only.lisp"), "(error \"wrong root\")");
            File.WriteAllText(Path.Combine(temp.FullName, "local-only.lisp"), "(error \"no implicit local files\")");
            await RunShell(shell, temp.FullName, pipe, new TerminalScreen(100, 30), """
                mist
                mist -Scene CuBe
                mist -Scene Pulse
                mist -Scene Geometry
                mist -Scene Materials
                mist -Scene Vault
                mist -Scene Solids
                mist -Scene Double-Diffraction
                mist -Scene '.\scene [2] $(3).LISP'
                mist '.\voice [4] $(5).wav' -Start 31 -Gain 2
                try { mist -Scene local-only; exit 1 } catch {}
                try { mist -Scene '..\Cube'; exit 1 } catch {}
                try { mist -Scene '.\voice [4] $(5).wav'; exit 1 } catch {}
                try { mist -Scene Pulse -Start 3; exit 1 } catch {}
                try { mist -Pulse; exit 1 } catch {}
                exit 17
                """);
            string[] names = ["pulse", "cube", "pulse", "geometry", "materials", "vault", "solids", "double-diffraction"];
            Assert.All(requests, r => Assert.True(r.Mist && !r.RunLisp));
            Assert.Equal(names.Select(MistFixtures.FileName).Append(local), requests.SkipLast(1).Select(r =>
            {
                Assert.Null(r.Stereo);
                return Assert.Single(r.Paths);
            }));
            var audio = requests.Last();
            Assert.Empty(audio.Paths);
            var recipe = Assert.IsType<Acoustics.StudioRecipe>(audio.Stereo);
            Assert.Equal(wav, recipe.Path);
            Assert.Equal(31, recipe.Start);
            Assert.Equal(2, recipe.Gain);
            Assert.False(recipe.NeedsLisp);
        }
        finally { temp.Delete(true); }
    }

    [Fact]
    public async Task ListenSweepFilePassesOneLiteralWavWithoutADeviceRequest()
    {
        var requests = new ConcurrentQueue<ViewRequest>();
        using var pipe = new ViewPipe(requests.Enqueue);
        var shell = Shell.PowerShell(pipe.Name, noProfile: true);
        var temp = Directory.CreateTempSubdirectory("Listen virtual ");
        try
        {
            string path = Path.Combine(temp.FullName, "seat [1] $(3).wav");
            File.WriteAllBytes(path, []);
            await RunShell(shell, temp.FullName, pipe, new TerminalScreen(100, 30), """
                listen -SweepFile '.\seat [1] $(3).wav'
                try { listen -SweepFile '.\missing.wav'; exit 1 } catch {}
                try { listen -SweepFile '.\seat [1] $(3).wav' -Sweep } catch { exit 17 }
                exit 1
                """);
            var request = Assert.Single(requests);
            Assert.Equal(path,request.SweepFile);
            Assert.Null(request.Listen);
            Assert.Empty(request.Paths);
        }
        finally { temp.Delete(true); }
    }

    [Fact]
    public async Task ListenExplicitlyChoosesPlaybackMicrophoneOrCalibration()
    {
        var requests = new ConcurrentQueue<ViewRequest>();
        using var pipe = new ViewPipe(requests.Enqueue);
        var shell = Shell.PowerShell(pipe.Name, noProfile: true);
        await RunShell(shell, Environment.CurrentDirectory, pipe, new TerminalScreen(100, 30), """
            listen
            listen -Demo
            listen -Mic
            listen -Sweep
            listen
            try { listen -Mic -Demo } catch { exit 17 }
            exit 1
            """);
        Assert.Equal([Audio.ListenSource.Playback, Audio.ListenSource.Demo, Audio.ListenSource.Mic,
            Audio.ListenSource.Sweep, Audio.ListenSource.Playback],
            requests.Select(r => r.Listen));
        Assert.All(requests, r => Assert.Empty(r.Paths));
    }

    [Fact]
    public async Task WeatherSendsTownNamesAndCoordinatesWithoutResolvingThemAsFiles()
    {
        var requests = new ConcurrentQueue<ViewRequest>();
        using var pipe = new ViewPipe(requests.Enqueue);
        var shell = Shell.PowerShell(pipe.Name, noProfile: true);
        await RunShell(shell, Environment.CurrentDirectory, pipe, new TerminalScreen(100, 30), """

            $ErrorActionPreference = 'Stop'
            $env:T80_WEATHER = $null
            weather
            weather New York
            $env:T80_WEATHER = 'Borlänge, SE'
            weather
            weather '59.33,18.07'
            exit 17
            """);
        Assert.Equal(["", "New York", "Borlänge, SE", "59.33,18.07"], requests.Select(r => r.Weather));
        Assert.All(requests, r => Assert.Empty(r.Paths));
    }

    [Fact]
    public async Task OpenInspectsOneLiteralFileAtStartup()
    {
        var directory = Directory.CreateTempSubdirectory("T80 open ");
        try
        {
            string path = Path.Combine(directory.FullName, "entry [1] & 'map' $(1+2).md");
            File.WriteAllText(path, "# Map");
            var requests = new ConcurrentQueue<ViewRequest>();
            using var pipe = new ViewPipe(requests.Enqueue);
            var shell = Program.Command(["-Open", path], pipe.Name);
            var screen = new TerminalScreen(100, 30);
            await RunShell(shell, directory.FullName, pipe, screen, "\r\nexit 17");

            var request = Assert.Single(requests);
            Assert.True(request.Inspect);
            Assert.False(request.Edit);
            Assert.Equal(path, Assert.Single(request.Paths));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task PowerShellGroupsPipelineFilesThenInspectsOneInTheSameSession()
    {
        var directory = Directory.CreateTempSubdirectory("T80 view ");
        try
        {
            string first = Path.Combine(directory.FullName, "a.txt");
            string second = Path.Combine(directory.FullName, "b blå.txt");
            File.WriteAllText(first, "one");
            File.WriteAllText(second, "two");
            var requests = new ConcurrentQueue<ViewRequest>();
            var screen = new TerminalScreen(100, 30);
            var anchors = new ConcurrentQueue<(int Row, int Column)>();
            using var pipe = new ViewPipe(request =>
            {
                anchors.Enqueue((screen.CursorY, screen.CursorX));
                requests.Enqueue(request);
            });
            var shell = Shell.PowerShell(pipe.Name, noProfile: true);
            await RunShell(shell, directory.FullName, pipe, screen, """

                $ErrorActionPreference = 'Stop'
                if (Get-Command Set-PSReadLineOption -ErrorAction SilentlyContinue) {
                    Set-PSReadLineOption -HistorySaveStyle SaveNothing
                }
                Write-Host 'two files'
                Get-ChildItem -File *.txt | Sort-Object Name | view
                Write-Host 'one file'
                inspect 'b blå.txt'
                exit 17
                """, delay: 1500);
            Assert.Equal(new[] { (1, 0), (2, 0) }, anchors);

            Assert.Collection(requests,
                gallery =>
                {
                    Assert.False(gallery.Inspect);
                    Assert.Equal(new[] { first, second }, gallery.Paths);
                },
                inspect =>
                {
                    Assert.True(inspect.Inspect);
                    Assert.Equal(second, Assert.Single(inspect.Paths));
                });
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static async Task RunShell(Shell shell, string directory, ViewPipe pipe, TerminalScreen screen,
        string commands, int delay = 0)
    {
        // Extend the real bootstrap. Never submit input to the user's command history.
        shell.Arguments[^1] += commands;
        using var session = PtySession.Start(shell.Executable, shell.Arguments, directory, 100, 30);
        async Task Drain()
        {
            // A busy UI may receive the pipe message before reading any terminal output.
            await Task.Delay(delay);
            using var reader = new StreamReader(session.Output, Encoding.UTF8, leaveOpen: true);
            char[] buffer = new char[29];
            int n;
            while ((n = await reader.ReadAsync(buffer)) > 0)
            {
                screen.Feed(buffer.AsSpan(0, n));
                pipe.AfterOutput(screen);
            }
        }
        await Task.WhenAll(Drain(), session.ExitCode).WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Equal(17, await session.ExitCode);
    }
}
