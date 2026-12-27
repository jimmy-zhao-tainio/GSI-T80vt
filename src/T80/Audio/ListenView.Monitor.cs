namespace T80.Audio;

internal sealed partial class ListenView
{
    // Keep recordings separate across source changes. Returning to a held
    // recording restores the selection and zoom as well as the raw samples.
    private sealed record Monitor(ListenSource Source, SampleTape Tape, ListenPlan Plan,
        bool Live, Passage? Selection, long From, long To, double Lower, double Upper, double Pin);

    private Monitor? previousInput, beforeTest;
    internal Stimulus Signal { get; private set; }
    private bool RawTest => Signal != Stimulus.Sweep;
    private int burstHz = 63, toneHz = 1000, driveChannel = 2;
    private static readonly int[] TestFrequencies = [63, 100, 125, 250, 500, 1000, 2000];
    internal int TestHz => Signal == Stimulus.Burst ? burstHz : toneHz;
    private string TestLabel => Signal is Stimulus.Burst or Stimulus.Tone
        ? $"{Signal.Label()} {TestHz} Hz" : Signal.Label();
    private void CycleFrequency(int direction)
    {
        int count = TestFrequencies.Length;
        int next = TestFrequencies[(Array.IndexOf(TestFrequencies, TestHz) + direction + count) % count];
        if (Signal == Stimulus.Burst) burstHz = next;
        else toneHz = next;
    }

    private int emission;
    internal ListenReading? Reading { get; private set; }
    private long capturePeak => Reading?.Cursor ?? 0;
    internal bool TestHeld { get; private set; }

    private Monitor PauseMonitor()
    {
        bool live = listening;
        BeforeEdit();
        return new(input, tape, Plan, live, Selection, from, to, lower, upper, pinnedHz);
    }

    private void RestoreMonitor(Monitor? saved, ListenSource source)
    {
        route = null;
        measuring = false;
        Signal = Stimulus.Sweep;
        error = null;
        input = saved?.Source ?? source;
        Plan = saved?.Plan ?? new ListenPlan(Gain: displayGains.Read(input));
        Load(saved?.Tape ?? new SampleTape(48000));
        if (saved == null) Fit(12);
        else
        {
            Selection = saved.Selection;
            from = saved.From;
            to = saved.To;
            lower = saved.Lower;
            upper = saved.Upper;
            pinnedHz = saved.Pin;
        }
        if (saved?.Live != false) Start();
    }

    private void SwitchInput()
    {
        var current = PauseMonitor();
        RestoreMonitor(previousInput, input == ListenSource.Playback ? ListenSource.Mic : ListenSource.Playback);
        previousInput = current;
    }

    private void BeginTest(Stimulus signal)
    {
        Signal = signal;
        input = ListenSource.Mic;
        measuring = true;
        Plan = new ListenPlan(Gain: displayGains.Read(ListenSource.Sweep), Range: 70);
        route ??= setup ?? SweepSetup.Local();
        ConfigureSweep(Keys.R);
    }

    private void SelectTest(Stimulus signal)
    {
        if (signal == Signal) return;
        // A raw signal change leaves both endpoints and the live preview alone.
        if (RawTest && signal != Stimulus.Sweep) Signal = signal;
        else BeginTest(signal);
    }

    private void CycleTest(int step)
    {
        var choices = ListenStimulus.Choices;
        int next = (Array.IndexOf(choices, Signal) + step + choices.Length) % choices.Length;
        SelectTest(choices[next]);
    }

    private void ReturnToMonitor()
    {
        BeforeEdit();
        ClearMeasurement();
        RestoreMonitor(beforeTest, ListenSource.Playback);
        beforeTest = null;
    }
}
