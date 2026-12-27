using static T80.VgaSurface;

namespace T80.Audio;

internal sealed partial class ListenView
{
    private SweepSetup? route;
    private Rectangle setupBounds;
    private readonly List<(Rectangle Bounds, Stimulus Signal)> signalChoices = [];
    private bool SettingUp=>measuring && !TestHeld && Report==null && measurement==null;
    private static bool SetupError(Exception ex)=>ex is IOException or UnauthorizedAccessException or ArgumentException;

    private void ConfigureSweep(Keys key,int direction=1)
    {
        if (route==null || measurement!=null) return;
        try
        {
            route.Refresh();
            switch (key)
            {
                case Keys.M: case Keys.O:
                    route.Cycle(key==Keys.M,direction);
                    break;
                case Keys.C:
                    using (var picker=new OpenFileDialog
                    {
                        Title="Microphone calibration",
                        Filter="Calibration (*.txt, *.cal)|*.txt;*.cal",
                        RestoreDirectory=true,CheckFileExists=true,
                        InitialDirectory=Path.GetDirectoryName(route.Calibration)??""
                    })
                    {
                        if (picker.ShowDialog(Form.ActiveForm)!=DialogResult.OK) return;
                        route.SetCalibration(picker.FileName);
                    }
                    break;
                case Keys.Delete: route.SetCalibration(null); break;
            }
            if (!RawTest && route.Calibration is { } path) _=MicCalibration.Read(path);
            Ready(null);
        }
        catch (Exception ex) when (SetupError(ex)) { Ready(ex.Message); }
    }

    private void Ready(string? failure)
    {
        Freeze();
        StopSound();
        CancelGesture();
        ClearMeasurement();
        Load(new SampleTape(Rate));
        error=failure;
        phase="READY";
        if (route!.MicOnline && route.OutputOnline && error==null) Start();
        else phase="OFFLINE";
        FitSweep(RawTest ? 6 : 9);
    }

    private void DrawSetup(VgaSurface font,Rectangle area)
    {
        int row=font.CellHeight,cell=font.CellWidth;
        setupBounds=new(area.Left,area.Top,area.Width,5*row);
        int indent=area.Width>=38*cell?13:5;
        void Draw(int line,string label,string value,bool online)
        {
            int y=area.Top+line*row;
            if (indent==5) label=label[..3];
            font.Print(label,area.Left+cell,y,(indent-1)*cell,Dim);
            int room=area.Width/cell-indent;
            if (!online) value="OFFLINE  "+value;
            if (value.Length>room) value=value[..(room-1)]+"~";
            font.Print(value,area.Left+indent*cell,y,room*cell,White);
        }
        Draw(0,indent==5?"OUT":"O PLAYBACK",route!.Output?.Name??"",route.OutputOnline);
        Draw(1,indent==5?"MIC":"M INPUT",route.Mic?.Name??"",route.MicOnline);
        if (RawTest)
        {
            string settings = Signal switch
            {
                Stimulus.Tone => $"{TestHz} Hz    2 s    H2-H5",
                Stimulus.Burst => $"{TestHz} Hz    6 cycles",
                Stimulus.Pulse => $"20 ms    {Math.Min(12000, Rate * .4):0} Hz cutoff",
                _ => $"3 s    20-{SweepHigh:0} Hz"
            };
            Draw(2,Signal is Stimulus.Burst or Stimulus.Tone ? "F FREQUENCY" : "SIGNAL",settings,true);
            string reading = Signal switch
            {
                Stimulus.Tone => "Harmonic distortion",
                Stimulus.Burst or Stimulus.Pulse => "Transient response",
                _ => "Average spectrum"
            };
            Draw(3,"B CHANNEL",Channels[driveChannel] + "    " + reading,true);
        }
        else
        {
            Draw(2,"C CALIBRATE",Path.GetFileName(route.Calibration)??"None",true);
            Draw(3,"B PASSES",CombinedOnly?"1    L+R":"3    LEFT   RIGHT   L+R",true);
        }

        // A single row selects the next emitted signal. It never starts it.
        int x=area.Left+indent*cell, y=area.Top+4*row;
        font.Print(indent==5?"TST":"TEST",area.Left+cell,y,(indent-1)*cell,Dim);
        signalChoices.Clear();
        var choices=ListenStimulus.Choices;
        int need=choices.Sum(s=>s.Label().Length+3)-1;
        if (area.Right-x<need*cell)
        {
            string label="< "+Signal.Label()+" >";
            font.Print(label,x,y,label.Length*cell,Black,White);
            return;
        }
        foreach (var item in choices)
        {
            string label=" "+item.Label()+" ";
            var box=new Rectangle(x,y,label.Length*cell,row);
            signalChoices.Add((box,item));
            if (item==Signal) font.Print(label,x,y,box.Width,Black,White);
            else font.Print(label,x,y,box.Width,Dim);
            x+=box.Width+cell;
        }
    }
}
