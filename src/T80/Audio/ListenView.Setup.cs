using static T80.VgaSurface;

namespace T80.Audio;

internal sealed partial class ListenView
{
    private SweepSetup? route;
    private Rectangle setupBounds;
    private bool SettingUp=>measuring && Report==null && measurement==null;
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
            if (route.Calibration is { } path) _=MicCalibration.Read(path);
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
        FitSweep(9);
    }

    private void DrawSetup(VgaSurface font,Rectangle area)
    {
        int row=font.CellHeight,cell=font.CellWidth;
        setupBounds=new(area.Left,area.Top,area.Width,4*row);
        void Draw(int line,string label,string value,bool online)
        {
            int y=area.Top+line*row;
            int indent=area.Width>=38*cell?13:5;
            if (indent==5) label=label[..3];
            font.Print(label,area.Left+cell,y,(indent-1)*cell,Dim);
            int room=area.Width/cell-indent;
            if (!online) value="OFFLINE  "+value;
            if (value.Length>room) value=value[..(room-1)]+"~";
            font.Print(value,area.Left+indent*cell,y,room*cell,White);
        }
        Draw(0,"PLAYBACK",route!.Output?.Name??"",route.OutputOnline);
        Draw(1,"MICROPHONE",route.Mic?.Name??"",route.MicOnline);
        Draw(2,"CALIBRATION",Path.GetFileName(route.Calibration)??"None",true);
        Draw(3,"PASSES",CombinedOnly?"1    L+R":"3    LEFT   RIGHT   L+R",true);
    }
}
