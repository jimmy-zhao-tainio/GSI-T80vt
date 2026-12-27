using System.Drawing.Drawing2D;
using static System.Math;
using static T80.VgaSurface;

namespace T80.Audio;

internal sealed partial class ListenView
{
    private float[]? inferenceSignal;
    private MicCalibration? inferenceCalibration;
    private CancellationTokenSource? inferenceJob;
    private readonly ModeFit?[] fits=new ModeFit?[3];
    private string? inferenceError;

    internal bool ShowingInference { get; private set; }
    internal bool Inferring=>inferenceJob!=null;
    internal ModeFit? Inference=>ShowingInference ? fits[channel] : null;

    private void CloseInference()
    {
        ShowingInference=false;
        var job=inferenceJob;
        inferenceJob=null;
        job?.Cancel();
        inferenceError=null;
        probe=null;
    }

    private void ClearInference()
    {
        CloseInference();
        Array.Clear(fits);
        inferenceSignal=null;
        inferenceCalibration=null;
    }

    private void OpenInference()
    {
        CloseInference();
        if (disposed || inferenceSignal==null || channel>=takes.Length) return;
        ShowingInference=true;
        showTrace=rebuilding=false;
        CancelGesture();
        if (fits[channel]==null) _=Infer(channel,inferenceSignal,takes[channel],inferenceCalibration);
    }

    // Work from the signed pass, independent of target, smoothing and display gain.
    private async Task Infer(int pass,float[] drive,SampleTape take,MicCalibration? calibration)
    {
        using var job=new CancellationTokenSource();
        inferenceJob=job;
        var token=job.Token;
        try
        {
            var fit=await Task.Run(()=>ModeInference.Estimate(drive,take.Slice(0,take.End),take.Rate,calibration,token),token);
            if (inferenceJob==job) fits[pass]=fit;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or ArgumentException or InvalidOperationException or ArithmeticException)
        {
            if (inferenceJob==job) inferenceError=ex.Message;
        }
        finally
        {
            if (inferenceJob==job)
            {
                inferenceJob=null;
                if (!disposed) redraw();
            }
        }
    }

    private void DrawInference(VgaSurface font,Rectangle area)
    {
        int row=font.CellHeight,cell=font.CellWidth,scale=font.Scale,bottom=area.Bottom-row;
        int rows=(bottom-area.Top)/row,columns=area.Width/cell;
        string status=$" INFERENCE  {TakeName(channel)}  ";
        void Status(string text)
        {
            font.Fill(new(area.Left,bottom,area.Width,row),White);
            font.Print(status+text,area.Left,bottom,area.Width,Black,White);
            DrawStatusKeys(font,area,status.Length+text.Length);
        }

        field=spectrum=Rectangle.Empty;
        var fit=Inference;
        if (fit==null)
        {
            if (Inferring)
            {
                DrawResponse(font,area);
                Status("FITTING  "+"|/-\\"[(int)(Environment.TickCount64/120%4)]);
            }
            else Status("ERROR  "+inferenceError);
            return;
        }
        int count=fit.Modes.Length;
        string verdict=fit.Conclusive ? count==1?"1 MODE":$"{count} MODES" : "INCONCLUSIVE";
        var bins=fit.Bins;
        if (bins.Length<2 || !(bins[^1].Hz>bins[0].Hz))
        {
            DrawResponse(font,area);
            Status(verdict+"  "+fit.Reason);
            return;
        }
        int notes=columns>=58 && rows>=12 ? Clamp(columns/4,23,29) : 0;
        int left=area.Left+5*cell,right=area.Right-(notes+2)*cell,top=area.Top+row/2;
        bool tail=count>0 && rows>=21;
        int end=bottom-2*row-(tail ? rows*row/3:0);
        bool phasePlot=rows>=11;
        if (phasePlot) spectrum=Rectangle.FromLTRB(left,top,right,top+(end-top-row)*3/5);
        field=Rectangle.FromLTRB(left,phasePlot?spectrum.Bottom+row:top,right,end);
        Rectangle levels=phasePlot?spectrum:field;
        double low=bins[0].Hz,span=Log(bins[^1].Hz/low);
        float X(double hz)=>left+(float)(Log(hz/low)/span*(right-left-1));
        static double Db(double amplitude)=>20*Log10(amplitude);
        double peak=bins.Max(b=>Max(b.Measured.Magnitude,Max(b.Predicted.Magnitude,(b.Measured-b.Predicted).Magnitude)));
        int ceiling=peak>0 ? 3*(int)Ceiling((Db(peak)+.5)/3) : 0;
        int range=fit.ResidualDb < -60 ? 24 : 48;
        if (bins.Any(b=>Db(b.Measured.Magnitude)<ceiling-range)) range=48;
        int angle=bins.Max(b=>Max(Abs(b.Measured.Phase),Abs(b.Predicted.Phase))) switch
        {
            <= PI/4 => 45, <= PI/2 => 90, _ => 180
        };
        float Y(double amplitude)=>levels.Top+(float)(Clamp(ceiling-Db(amplitude),0,range)/range*(levels.Height-1));
        float Angle(double radians)=>field.Top+(float)((.5-radians*90/(PI*angle))*(field.Height-1));
        int cursor=-1;
        if (probe is { } p && (field.Contains(p) || spectrum.Contains(p)))
        {
            double hz=low*Exp(span*XFraction(p.X));
            cursor=Enumerable.Range(0,bins.Length).MinBy(i=>Abs(hz-bins[i].Hz));
        }
        using (var g=font.DrawingContext())
        {
            g.SmoothingMode=SmoothingMode.AntiAlias;
            using var shade=new SolidBrush(Color.FromArgb(36,36,36));
            using var faint=new Pen(Color.FromArgb(88,88,88),scale);
            using var measured=new Pen(Color.FromArgb(160,160,160),scale);
            using var model=new Pen(Color.White,scale);
            var residual=bins.Select(b=>new PointF(X(b.Hz),Y((b.Measured-b.Predicted).Magnitude))).ToArray();
            g.SetClip(levels);
            PointF[] fill=[..residual,new(right,levels.Bottom),new(left,levels.Bottom)];
            g.FillPolygon(shade,fill);
            g.DrawLines(faint,residual);
            if (count>0)
            {
                // Isolate the signed contribution of the modes by removing
                // the direct path before taking the magnitude.
                g.DrawLines(faint,bins.Select(b=>new PointF(X(b.Hz),Y((b.Predicted-fit.Direct).Magnitude))).ToArray());
            }
            if (phasePlot)
            {
                g.SetClip(field);
                g.DrawLine(faint,left,Angle(0),right,Angle(0));
            }
            void Trace(bool phase,bool observed)
            {
                var rect=phase?field:levels;
                g.SetClip(rect);
                if (observed && cursor>=0)
                {
                    float x=X(bins[cursor].Hz);
                    g.DrawLine(faint,x,rect.Top,x,rect.Bottom);
                }
                var run=new List<PointF>();
                void Flush()
                {
                    if (run.Count>1) g.DrawLines(observed?measured:model,run.ToArray());
                    run.Clear();
                }
                double last=0;
                foreach(var bin in bins)
                {
                    var v=observed?bin.Measured:bin.Predicted;
                    // Phase is undefined at zero. Never join across a wrap.
                    if (phase && (v.Magnitude==0 || Abs(v.Phase-last)>PI)) Flush();
                    if (phase && v.Magnitude==0) continue;
                    last=v.Phase;
                    run.Add(new(X(bin.Hz),phase?Angle(v.Phase):Y(v.Magnitude)));
                }
                Flush();
            }
            Trace(false,true);
            Trace(false,false);
            if (phasePlot) { Trace(true,true); Trace(true,false); }
        }
        void Tick(string label,int y)
        {
            font.Print(label.PadLeft(4),area.Left,y-row/2,4*cell,Dim);
            font.Fill(new(left-cell,y,cell/2,scale),Dim);
        }
        int step=range/(levels.Height>=10*row?8:levels.Height>=5*row?4:levels.Height>=3*row?2:1);
        for(int d=0;d<=range;d+=step)
            Tick($"{ceiling-d:0}",levels.Top+(levels.Height-1)*d/range);
        if (phasePlot)
        {
            Tick("+"+angle,field.Top);
            Tick("0deg",(int)Angle(0));
            Tick("-"+angle,field.Bottom-1);
        }
        int next=left;
        foreach(double hz in new[]{10,12,16,20,25,31.5,40,50,63,80,100,125,160,200})
        {
            if (hz<low-.2 || hz>bins[^1].Hz) continue;
            int x=Max(left,(int)Round(X(hz)));
            if (x<next) continue;
            next=x+4*cell;
            string label=ShortHz(hz);
            font.Fill(new(x,end,scale,3*scale),Dim);
            font.Print(label,x-label.Length*cell/2,end+row/2,label.Length*cell,Dim);
        }
        if (tail) DrawModalTail(font,Rectangle.FromLTRB(left,end+2*row,right,bottom-2*row),fit.Modes);
        string modelName=fit.Conclusive?"FIT":"DIRECT";
        if (notes>0) DrawModes(font,area,notes,rows,fit);
        status+=verdict+"  ";
        if (cursor>=0)
        {
            var b=bins[cursor];
            Status($"{b.Hz:0.##} Hz  OBS {Level(Db(b.Measured.Magnitude))} {b.Measured.Phase*180/PI:0}deg  "+
                $"{modelName} {Level(Db(b.Predicted.Magnitude))} {b.Predicted.Phase*180/PI:0}deg  ERR {Level(Db((b.Measured-b.Predicted).Magnitude))}");
        }
        else if (notes==0)
            Status(fit.Conclusive ? string.Join("  ",fit.Modes.Select(m=>$"{m.Hz:0.##} Hz")) : fit.Reason);
        else Status($"OBS GRAY  {modelName} WHITE  "+(count>0?"MODES DIM  ":"")+"ERROR FILL  Hz  dB"+(phasePlot?"  deg":""));
    }

    // The inferred causal pressure per second of excitation. The direct
    // impulse is excluded. Its delta has no finite continuous peak.
    private static void DrawModalTail(VgaSurface font,Rectangle area,DecayMode[] modes)
    {
        int row=font.CellHeight,cell=font.CellWidth;
        double ms=50*Ceiling(Min(1000,4000/modes.Min(m=>m.Alpha))/50);
        double max=modes.Sum(m=>m.Amplitude);
        int n=Max(area.Width, (int)Ceiling(12*ms*modes.Max(m=>m.Hz)/1000));
        var trace=new PointF[n+1];
        var envelope=new PointF[n+1];
        double centre=area.Top+area.Height*.5;
        for (int i=0;i<=n;i++)
        {
            double t=ms*i/(n*1000),v=0,bound=0;
            foreach(var m in modes)
            {
                double amp=m.Amplitude*Exp(-m.Alpha*t);
                v+=amp*Sin(Tau*m.Hz*t+m.Phase);
                bound+=amp;
            }
            float x=area.Left+(float)i*(area.Width-1)/n;
            float Y(double value)=>(float)(centre-area.Height*.48*value/max);
            trace[i]=new(x,Y(v));
            envelope[i]=new(x,Y(bound));
        }
        using (var g=font.DrawingContext())
        {
            g.SetClip(area);
            g.SmoothingMode=SmoothingMode.AntiAlias;
            using var ink=new Pen(Color.White,font.Scale);
            using var dim=new Pen(Color.FromArgb(86,86,86),font.Scale);
            g.DrawLines(dim,envelope);
            for (int i=0;i<=n;i++) envelope[i].Y=(float)(2*centre-envelope[i].Y);
            g.DrawLines(dim,envelope);
            g.DrawLines(ink,trace);
        }
        font.Print("ms",area.Left-4*cell,area.Bottom+row/2,3*cell,Dim);
        double step=Step(ms*7*cell/area.Width);
        for (double t=0;t<=ms;t+=step)
        {
            int x=area.Left+(int)Round((area.Width-1)*t/ms);
            string label=$"{t:0}";
            font.Fill(new(x,area.Bottom,font.Scale,3*font.Scale),Dim);
            font.Print(label,x-label.Length*cell/2,area.Bottom+row/2,label.Length*cell,Dim);
        }
    }

    private static void DrawModes(VgaSurface font,Rectangle area,int notes,int rows,ModeFit fit)
    {
        int cell=font.CellWidth,row=font.CellHeight,x=area.Right-notes*cell,width=(notes-1)*cell;
        int y=area.Top+(rows>=22?row:0);
        void Text(string line,int ink=Dim)
        {
            if (y+row<=area.Bottom-row) font.Print(line,x,y,width,ink);
            y+=row;
        }
        Text($"ONSET    {fit.DelayMs:0.00} ms");
        Text($"DIRECT   {fit.Direct:G4}");
        Text("RESIDUAL "+Level(fit.ResidualDb),White);
        if (!fit.Conclusive)
        {
            y+=row;
            Text("INCONCLUSIVE",White);
            string line="";
            foreach(string word in fit.Reason.Split(' ',StringSplitOptions.RemoveEmptyEntries))
            {
                if (line.Length+word.Length>=notes-1) { Text(line); line=""; }
                line=line.Length>0?line+" "+word:word;
            }
            Text(line);
            return;
        }
        int room=(rows-(y-area.Top)/row)/Max(1,fit.Modes.Length);
        foreach(var m in fit.Modes)
        {
            y+=room>=10?2*row:room>=5?row:0;
            Text($"MODE     {m.Hz:0.00} Hz",White);
            Text($"ALPHA    {m.Alpha:0.00} /s");
            if (room>=6) Text($"TAU      {m.TauMs:0.0} ms");
            if (room>=7) Text($"T60      {m.T60Ms:0.0} ms");
            if (room>=11) Text($"RATE     {m.DbPerSecond:0.00} dB/s");
            if (room>=8) Text($"AMP      {m.Amplitude:G4}");
            if (room>=9) Text($"PHASE    {m.Phase*180/PI:0.0} deg");
            Text("SUBSET SPREAD");
            static string Spread(double value)=>value<.001?"<0.001":value.ToString("0.000");
            Text($"{Spread(m.HzSpread)} Hz  {Spread(m.AlphaSpread)} /s",White);
        }
    }
}
