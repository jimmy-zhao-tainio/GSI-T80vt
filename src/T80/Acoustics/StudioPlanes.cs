namespace T80.Acoustics;

internal sealed partial class StudioView
{
    internal PressureStudy? Study { get; private set; }
    internal int Frame => frame;
    private Task? preparing;
    private int selectedAxis,component;
    private bool guide;
    private PressureGrid? grid,dense;
    private PressureGrid? DisplayGrid => dense is { Complete:true } ? dense : grid;
    private PressurePlane? detail;
    private PlanarOutline? sectionOutline;

    private void SelectExperiment(int index,int at,int tone)
    {
        var study=Study!;
        var previous=study.Current;
        study.Index=index;
        var current=study.Current;
        // Hold each section fixed while comparing equal-sized views.
        if (previous!=current && previous.Extents.SequenceEqual(current.Extents))
            for(int i=0;i<3;i++) current.Move(i,previous.Planes[i].Position);
        current.Excite(tone<=current.Tones.Length ? tone : 0);
        scene=current.Scene;
        placement=scene.Mic;
        playing=moved=false;
        message="";
        outline=null;
        dense=null;
        grid=study.SelectGrid();
        body=PressureBody.From(scene.Field);
        sectionOutline=null;
        volume=lastVolume=null;
        Seek(at);
        Capture();
        PreparePlanes();
    }

    private void PreparePlanes()
    {
        displayJob.Cancel();
        displayJob.Dispose();
        displayJob=new();
        var token=displayJob.Token;
        var study=Study!;
        // Freeze both the target objects and priority before leaving the UI.
        var planes=study.Current.Planes.Where(p=>!p.Complete)
            .OrderByDescending(p=>p.Axis==selectedAxis).ToArray();
        var bank=grid!;
        var high=dense;
        var active=detail=study.SelectDetail(study.Current.Planes[selectedAxis]);
        preparing=planes.Length==0 && bank.Complete && active is not { Complete:false }
            && high is not { Complete:false } ? null
            : Task.Run(()=>study.Compile(planes,token,bank,active,high),token);
    }

    private bool StudyKey(Keys key)
    {
        var study=Study!;
        var current=study.Current;
        switch(key)
        {
            case Keys.B: case Keys.N:
                int count=study.Cases.Length;
                if (count>1)
                    SelectExperiment((study.Index+(key==Keys.N?1:-1)+count)%count,frame,current.Tone);
                break;
            case Keys.T:
                if (current.Tones.Length>0)
                {
                    current.Excite((current.Tone+1)%(current.Tones.Length+1));
                    Capture();
                }
                break;
            case Keys.E: component=component switch { 3=>4,4=>0,_=>3 }; break;
            case Keys.C: component=(component+1)%PressureResponse.Components.Length; break;
            case Keys.X: case Keys.Y: case Keys.Z:
                if (selectedAxis!=key-Keys.X)
                {
                    selectedAxis=key-Keys.X;
                    sectionOutline=null;
                    PreparePlanes();
                }
                break;
            case Keys.V: guide=!guide; break;
            case Keys.Up: case Keys.Down:
                double step=current.Extents[selectedAxis]/current.Size;
                if (current.Move(selectedAxis,current.Planes[selectedAxis].Position+(key==Keys.Up ? step : -step)))
                    PreparePlanes();
                break;
            case Keys.F:
                bool changed=false;
                for(int i=0;i<3;i++) changed|=current.Move(i,.5*current.Extents[i]);
                guide=true;
                if (changed || preparing==null) PreparePlanes();
                break;
            case Keys.D:
                dense=dense==null ? study.CreateDenseGrid(grid!) : null;
                PreparePlanes();
                break;
            case Keys.M: case Keys.I:
                // Fixed independent probe.
                break;
            default: return false;
        }
        return true;
    }

    private string StudyStatus(PressureStudy study)
    {
        var c=study.Current;
        var plane=c.Planes[selectedAxis];
        double offset=1000*(plane.Position-.5*c.Extents[selectedAxis]);
        string drive=c.Tone==0 ? "PULSE" : FormattableString.Invariant($"{c.Tones[c.Tone-1]:F1} Hz");
        string mid=Take==null?"...":FormattableString.Invariant($"{c.Probe(frame,component):G5}");
        var bank=grid!;
        string state;
        if (!bank.Complete || c.Completed<c.Count)
            state=preparing==null ? "INCOMPLETE" :
                $"{(bank.Preview ? "PREVIEW" : "CALC")} {c.Completed+bank.Completed}/{c.Count+bank.Count}";
        else if (detail is { Complete:false })
            state=preparing==null ? "INCOMPLETE" : $"SECTION {detail.Completed}/{detail.Count}";
        else if (dense is { Complete:false })
            state=preparing==null ? "INCOMPLETE" : $"VOLUME {dense.Completed}/{dense.Count}";
        else state=sampling!=null ? "MIC" : playing ? "RUN" : "HOLD";
        string shape=volume is {Nx:>1} v ? $"  {v.Nx}x{v.Ny}x{v.Nz}  CUT {v.SectionWidth}" : "";
        string zeros=c.Silent>0 ? $"  {c.Silent} zero IRs" : "";
        return FormattableString.Invariant($"{study.Index:00} {c.Name.ToUpperInvariant()}  GL  {PressureResponse.Components[component]}  {drive}  {1000d*frame/c.Scene.Field.Rate:F3} ms  {state}  MID {mid} Pa  {"XYZ"[selectedAxis]} {offset:+0.0;-0.0;0} mm  {gain:+0;-0;0} dB{shape}  +/-{TraceScale:G3} Pa{zeros}");
    }

    // Orient the selected measurement as (horizontal, vertical, normal).
    // Only its perimeter is superimposed on the cloud.
    private Metres SectionCoordinates(Metres p) => selectedAxis switch
    {
        0=>new(p.Y,p.Z,p.X), 1=>new(p.X,p.Z,p.Y), _=>p
    };

    private void Guide(Graphics g,StudioCamera view,Pen pen,Metres extent)
    {
        var c=Study!.Current;
        var b=SectionCoordinates(extent);
        double n=c.Planes[selectedAxis].Position;
        PointF Corner(double u,double v)=>view.Project(selectedAxis switch
        {
            0=>new(n,u,v), 1=>new(u,n,v), _=>new(u,v,n)
        });
        g.DrawPolygon(pen,new PointF[]{Corner(0,0),Corner(b.X,0),Corner(b.X,b.Y),Corner(0,b.Y)});
    }

    private void SectionEdges(Graphics g,Rectangle slice,Func<Metres,PointF> project)
    {
        var c=Study!.Current;
        sectionOutline??=new PlanarOutline(c.Scene.Field.World!.Mirrors
            .Select(m=>m.Aperture.Select(SectionCoordinates).ToArray()));
        var edges=sectionOutline.Section(c.Planes[selectedAxis].Position);
        if (edges.Length==0) return;
        var save=g.Save();
        g.SetClip(slice,System.Drawing.Drawing2D.CombineMode.Intersect);
        using var wire=new Pen(Color.FromArgb(195,195,195));
        foreach(var edge in edges) g.DrawLine(wire,project(edge.A),project(edge.B));
        g.Restore(save);
    }
}
