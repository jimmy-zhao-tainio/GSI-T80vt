using System.Drawing.Drawing2D;

namespace T80.Acoustics;

internal sealed partial class StudioView
{
    private byte[] pixels = [];
    private StudioCamera? drawn;
    private PressureBody? body;
    private string? renderError;
    private Size lastSize;
    private StudioVolume? lastVolume;
    private (int Frame, Metres Point, StudioReading Reading)? probeCache;
    internal StudioCamera Camera(StudioField field,Rectangle port,Rectangle slice) =>
        StudioCamera.ForField(port,slice,field,StudioCamera.InitialYaw,StudioCamera.InitialPitch,
            (float)Navigation.Scale,MathF.Pow(10,gain/20f),Navigation.Offset)
            with { Rotation=Navigation.Rotation };

    internal override void Draw(VgaSurface font, Rectangle area)
    {
        if (disposed || area.Height<2*font.CellHeight || area.Width<8*font.CellWidth) return;
        Update();
        int cell=font.CellWidth, row=font.CellHeight;
        int w=area.Width;
        int readRows=probe && outline!=null && area.Height>=row*5 ? (scene!.Field.PointSampling || w>=128*cell?1:2) : 0;
        int h=area.Height-(1+readRows)*row;
        var rect=new Rectangle(area.X,area.Y,w,h);
        font.Fill(new(area.X,area.Y,w,h+readRows*row),VgaSurface.Black);
        string status=opening!=null?"READ":sampling!=null?"RECEIVERS":"FIELD";
        graphs=section=Rectangle.Empty;
        if (scene is { } s)
        {
            var field=s.Field;
            var b=field.Box;
            int panel=w>=62*cell && h>=12*row ? (int)(.345*w):0;
            int inset=panel>0 ? 2*cell:0;
            int port=w-panel-inset;
            var axes=Study==null ? b : SectionCoordinates(b);
            int sh=Math.Min(h-9*row,(int)Math.Round(panel*axes.Y/axes.X));
            int sw=panel==0?0:Math.Min(panel,(int)Math.Round(sh*axes.X/axes.Y));
            var slice=panel==0 || sw<cell || sh<cell ? Rectangle.Empty : new Rectangle(w-(panel+sw)/2,row/2,sw,sh);
            if (Study==null && !slice.IsEmpty) { section=slice; section.Offset(rect.Location); }
            var view=Camera(field,new(0,0,port,h),slice);
            int at=volume?.Frame??frame;
            if (volume is { } v)
            {
                if (v!=lastVolume || drawn!=view || lastSize!=rect.Size)
                {
                    if (pixels.Length!=w*h) pixels=new byte[checked(w*h)];
                    if (renderError==null)
                    {
                        try
                        {
                            (gl??=new(Study!=null)).Render(v,view,rect.Size,pixels,body);
                        }
                        catch (Exception e) when (e is NotSupportedException or InvalidOperationException or
                            System.ComponentModel.Win32Exception or EntryPointNotFoundException or DllNotFoundException)
                        {
                            gl?.Dispose();
                            gl=null;
                            renderError="GL ERROR  "+e.GetBaseException().Message.ReplaceLineEndings(" ");
                        }
                    }
                    lastVolume=v; drawn=view; lastSize=rect.Size;
                }
                if (renderError!=null)
                {
                    font.Fill(new(area.Left,area.Bottom-row,w,row),VgaSurface.White);
                    font.Print(" "+renderError,area.Left,area.Bottom-row,w,VgaSurface.Black,VgaSurface.White);
                    return;
                }
                font.Blit(rect,pixels);
            }
            if (volume!=null || outline!=null)
            {
                using var g=font.DrawingContext();
                g.SetClip(rect);
                g.TranslateTransform(rect.X,rect.Y);
                g.SmoothingMode=SmoothingMode.AntiAlias;
                Overlay(g,view,s,Pair);
            }
            if (panel>0 && Take is { } take)
            {
                int top=slice.Bottom+row;
                graphs=new(area.X+w-panel+3*cell,area.Y+top,panel-3*cell,h-top-row);
                Traces(font,take,at,s.Sweep);
            }
            if (Study!=null) status=StudyStatus(Study);
            else
            {
                string motion=sampling!=null?"RECEIVERS":samplingCloud!=null?"CALC":playing?"RUN":"HOLD";
                string position=FormattableString.Invariant(
                    $"XYZ {Pair.Center.X*1000:F1} {Pair.Center.Y*1000:F1} {Pair.Center.Z*1000:F1} mm");
                int advance=Math.Max(1,(int)Math.Round(field.Rate*speed/60));
                string time=FormattableString.Invariant($"{1000d*at/field.Rate:F3} ms");
                string target=samplingCloud!=null && frame!=at
                    ? FormattableString.Invariant($"  -> {1000d*frame/field.Rate:F2} ms") : "";
                string renderer="GL";
                int size=volume==null ? Resolution : Math.Max(volume.Nx,Math.Max(volume.Ny,volume.Nz));
                string head;
                if (field.PointSampling)
                {
                    // Long calculations should be visible even on short status lines.
                    if (sampling!=null) motion="MIC";
                    if (sampling!=null || samplingCloud!=null)
                    {
                        char tick="|/-\\"[(int)((Environment.TickCount64/140)&3)];
                        motion+=$" {tick}";
                    }
                    string pending=samplingCloud!=null && size!=Resolution ? $"->{Resolution}" : "";
                    string mode=field.Curves!=null ? $"CURVE 1  {field.Curves.Pitch*1000:G3}mm" :
                        field.Diffracting?"EDGE 1":"FIR";
                    head=$"{mode}  {motion}  {size}{pending}  {time}{target}  {position}";
                }
                else
                {
                    head=$"STEREO  {time}  {position}  {motion}";
                    renderer=$"{size} {renderer}";
                }
                status=FormattableString.Invariant($"{head}  {Pair.Spacing*1000:F0} mm  {gain:+0;-0;0} dB  {renderer}  dt {advance} smp  {field.Rate} Hz  +/-{TraceScale:G3} Pa");
                if (readRows>0 && volume!=null && Take!=null)
                    ProbeReadout(font,field,at,new(area.X,rect.Bottom,w,row*readRows));
                if (!field.PointSampling) status+=target;
            }
            if (output!=null) status="PLAY  "+status;
        }
        font.Fill(new(area.Left,area.Bottom-row,w,row),VgaSurface.White);
        font.Print(" "+(message.Length>0?message:status),area.Left,area.Bottom-row,w,VgaSurface.Black,VgaSurface.White);
    }

    private void ProbeReadout(VgaSurface font,StudioField field,int at,Rectangle bounds)
    {
        // Evaluate the physical field at the exact midpoint. Never sample
        // the display texture or substitute the arithmetic channel average.
        var point=Pair.Center;
        if (field.PointSampling)
        {
            if (pressureText==null && pressureProbe==null)
            {
                probeJob=new();
                var token=probeJob.Token;
                pressureProbe=Task.Run(()=>field.PressureAt(point,(double)at/field.Rate,token),token);
            }
            font.Print(pressureText??" P ...",bounds.Left,bounds.Top,bounds.Width,VgaSurface.White);
            return;
        }
        if (probeCache is not { } last || last.Point!=point || last.Frame!=at)
            probeCache=(at,point,field.At(point,(double)at/field.Rate));
        var r=probeCache.Value.Reading;
        static string Components(Metres p)=>FormattableString.Invariant($"{p.X:G3} {p.Y:G3} {p.Z:G3}");
        string pv=FormattableString.Invariant($" P {r.Pressure:G4} Pa  V {Components(r.Velocity)} m/s");
        string ei=FormattableString.Invariant($" E {r.Energy:G4} J/m3  I {Components(r.Intensity)} W/m2");
        if (bounds.Height==font.CellHeight)
            font.Print(pv+"  "+ei,bounds.Left,bounds.Top,bounds.Width,VgaSurface.White);
        else
        {
            font.Print(pv,bounds.Left,bounds.Top,bounds.Width,VgaSurface.White);
            font.Print(ei,bounds.Left,bounds.Top+font.CellHeight,bounds.Width,VgaSurface.White);
        }
    }

    private void Traces(VgaSurface font,StudioTake take,int at,bool sweep)
    {
        int n=take.Left.Length, h=graphs.Height/3, cell=font.CellWidth;
        int x=graphs.X, w=graphs.Width;
        double scale=.43*h/Math.Max(TraceScale,1e-30);
        // In a pulse experiment the clock is also the acquisition head.
        // Never include a future sample in the last visible min/max bin.
        int available=sweep ? at+1 : n;
        // For short records draw the actual samples with straight segments,
        // aligning the first and last sample with the scrub range.
        bool spread=Study!=null && n<=w;
        float X(int i)=>x+(float)i*(w-1)/(n-1);
        int cursor=spread?(int)Math.Round(X(at)):x+(int)((long)at*w/n);
        // Coincident capsules give three identical L/R/M traces. Use
        // incident, scattered and total pressure at that point instead.
        var incident=Study?.Current.Incident;
        string labels=incident==null ? "LRM" : "IST";
        double Value(int channel,int i)=>incident!=null
            ? channel switch {0=>incident[i],1=>take.Left[i]-incident[i],_=>take.Left[i]}
            : channel switch {0=>take.Left[i],1=>take.Right[i],_=>(take.Left[i]+take.Right[i])*.5};
        float Height(double p) => (float)(Study==null ? p*scale : Math.Clamp(p*scale,-.45*h,.45*h));
        using (var g=font.DrawingContext())
        {
            g.SetClip(graphs);
            g.SmoothingMode=SmoothingMode.AntiAlias;
            using var axis=new Pen(Color.FromArgb(62,62,62));
            using var rule=new Pen(Color.FromArgb(155,155,155));
            g.DrawLine(rule,cursor,graphs.Y,cursor,graphs.Bottom);
            for (int j=0;j<3;j++)
            {
                int mid=graphs.Y+j*h+h/2;
                g.DrawLine(axis,x,mid,graphs.Right,mid);
                // Min/max envelope at each pixel preserves both polarities
                // of a short arrival and uses one common pressure scale.
                PointF prior=new(x,mid);
                if (spread)
                {
                    for (int i=1;i<available;i++)
                        g.DrawLine(Pens.White,X(i-1),mid-Height(Value(j,i-1)),X(i),mid-Height(Value(j,i)));
                }
                else for (int k=0;k<w;k++)
                {
                    if (sweep && x+k>cursor) break;
                    int a=(int)((long)k*n/w);
                    int end=Math.Min(available,Math.Max(a+1,(int)((long)(k+1)*n/w)));
                    if (a>=end) break;
                    double low=Value(j,a), high=low;
                    for (int i=a+1;i<end;i++)
                    {
                        double u=Value(j,i);
                        low=Math.Min(low,u); high=Math.Max(high,u);
                    }
                    var first=new PointF(x+k,mid-Height(Value(j,a)));
                    if (k>0) g.DrawLine(Pens.White,prior,first);
                    if (low<high) g.DrawLine(Pens.White,x+k,mid-Height(low),x+k,mid-Height(high));
                    prior=new(x+k,mid-Height(Value(j,end-1)));
                }
                float y=mid-Height(Value(j,at));
                g.FillEllipse(Brushes.Black,cursor-3,y-3,6,6);
                g.DrawEllipse(Pens.White,cursor-3,y-3,6,6);
            }
        }
        for (int i=0;i<3;i++)
            font.Print(labels[i].ToString(),x-3*cell,graphs.Y+i*h+h/2-font.CellHeight/2,cell,VgaSurface.White);
        int digits=w<cell*36 ? 2:4;
        string Read(int channel) => Value(channel,at).ToString("G"+digits,System.Globalization.CultureInfo.InvariantCulture);
        var reading=$"{labels[0]} {Read(0)}  {labels[1]} {Read(1)}  {labels[2]} {Read(2)} Pa";
        font.Print(reading,x-3*cell,graphs.Bottom,w+3*cell);
    }

    private void Overlay(Graphics g,StudioCamera view,StudioScene s,Capsules pair)
    {
        var b=s.Field.Box;
        using var wire=new Pen(Color.FromArgb(142,145,145,145));
        using var faint=new Pen(Color.FromArgb(155,220,220,220)){ DashPattern=[2,5] };
        using var ink=new Pen(Color.White,1.3f);
        using var shadow=new Pen(Color.Black,3);
        void Ring(PointF p,float r)
        {
            g.DrawEllipse(shadow,p.X-r,p.Y-r,2*r,2*r);
            g.DrawEllipse(ink,p.X-r,p.Y-r,2*r,2*r);
        }
        void Mark(Func<Metres,PointF> project,PressurePlane? plane=null)
        {
            bool Included(Metres p)=>plane==null || Math.Abs(SectionCoordinates(p).Z-plane.Position)<1e-10;
            foreach (var source in s.Field.Sources)
            {
                if (!Included(source.Position)) continue;
                var p=project(source.Position);
                g.FillEllipse(Brushes.Black,p.X-4,p.Y-4,8,8);
                g.DrawLine(ink,p.X-4,p.Y,p.X+4,p.Y);
                g.DrawLine(ink,p.X,p.Y-4,p.X,p.Y+4);
            }
            var l=project(pair.Left);
            var r=project(pair.Right);
            if (Included(pair.Left) && Included(pair.Right))
            {
                g.DrawLine(shadow,l,r);
                g.DrawLine(ink,l,r);
            }
            if (Included(pair.Left)) Ring(l,4);
            if (Included(pair.Right)) Ring(r,4);
        }
        var save=g.Save();
        g.SetClip(view.Port,CombineMode.Intersect);
        if (outline!=null)
        {
            foreach (var edge in outline.Edges)
                g.DrawLine(wire,view.Project(edge.A),view.Project(edge.B));
            foreach (var edge in outline.Section(pair.Center.Z))
                g.DrawLine(faint,view.Project(edge.A),view.Project(edge.B));
        }
        else
        {
            // A study shows the sampling window around its solid.
            void Boundary(double z)
            {
                var c=new Metres(0,0,z);
                var x=new Metres(b.X,0,0);
                var y=new Metres(0,b.Y,0);
                g.DrawPolygon(wire,new PointF[]{view.Project(c),view.Project(c+x),view.Project(c+x+y),view.Project(c+y)});
            }
            Boundary(0); Boundary(b.Z);
            if (guide) Guide(g,view,faint,b);
            foreach (var x in new[] {0,b.X})
                foreach (var y in new[] {0,b.Y})
                    g.DrawLine(wire,view.Project(new(x,y,0)),view.Project(new(x,y,b.Z)));
        }
        Mark(view.Project);
        g.Restore(save);
        var slice=view.Slice;
        if (slice.IsEmpty) return;
        if (outline==null)
        {
            var axes=SectionCoordinates(b);
            PointF InSection(Metres p)=>new(slice.X+(float)(p.X/axes.X*slice.Width),
                slice.Bottom-(float)(p.Y/axes.Y*slice.Height));
            SectionEdges(g,slice,InSection);
            Mark(p=>InSection(SectionCoordinates(p)),Study!.Current.Planes[selectedAxis]);
            return;
        }
        // Keep walls exactly on the edge of the observation window visible.
        PointF InPlane(Metres p)=>new(
            slice.X+Math.Clamp((float)(p.X/b.X*slice.Width)-.5f,0,slice.Width-1),
            slice.Y+Math.Clamp((float)((1-p.Y/b.Y)*slice.Height)-.5f,0,slice.Height-1));
        using var sectionInk=new Pen(Color.FromArgb(220,220,220));
        using var sectionShadow=new Pen(Color.FromArgb(130,0,0,0),3);
        foreach (var edge in outline.Section(pair.Center.Z))
        {
            var a=InPlane(edge.A);
            var d=InPlane(edge.B);
            g.DrawLine(sectionShadow,a,d);
            g.DrawLine(sectionInk,a,d);
        }
        Mark(InPlane);
    }
}
