using System.Drawing.Drawing2D;
using static System.Math;
using static T80.VgaSurface;

namespace T80.Audio;

internal sealed partial class ListenView
{
    internal void ShowReport(StereoSweepReport result,SampleTape[] recordings,float[] excitation,MicCalibration? calibration)
    {
        ClearInference();
        takes=recordings;
        inferenceSignal=excitation;
        inferenceCalibration=calibration;
        Stereo=result.WithTarget(roomTarget);
        CombinedOnly=result.CombinedOnly;
        channel=CombinedOnly?0:2;
        showNoise=false;
        if (smoothing>=Stereo.Profiles.Length) smoothing=0;
        showTrace=rebuilding=false;
        probe=null;
    }

    private void DrawResponse(VgaSurface font,Rectangle area)
    {
        var data=Report!;
        var stereo=Stereo!;
        var profile=stereo.Profiles[smoothing];
        string width=stereo.Profiles.Length==1?"1/12":Widths[smoothing];
        bool combined=channel==2;
        int cell=font.CellWidth,row=font.CellHeight,scale=font.Scale,columns=area.Width/cell;
        int bottom=area.Bottom-row;
        int rows=(bottom-area.Top)/row;
        int notes=columns>=56 && rows>=12 ? Clamp(columns/4,21,28) : 0;
        int left=area.Left+5*cell, right=area.Right-(notes+2)*cell;
        int top=area.Top+row/2;
        int height=bottom-2*row-top;
        bool surface=!showNoise && !relativeDecay && data.Measurement?.Waterfall.Length>1;
        int split=data.Decay.Length>1 && rows>=11 ? height*(surface?59:55)/100 : 0;
        spectrum=split>0 ? Rectangle.FromLTRB(left,top,right,top+split) : Rectangle.Empty;
        field=Rectangle.FromLTRB(left,split>0?spectrum.Bottom+row:top,right,bottom-2*row);
        double high=data.Fine[^1].Hz;
        float Xhz(double hz)=>field.Left+(float)(Log(hz/20)/Log(high/20)*(field.Width-1));
        float Ydb(double db)=>field.Top+(float)((1-db/profile.Range)*.5*(field.Height-1));
        double end=Min(high,16000);
        int column=-1;
        if (probe is { } p && (field.Contains(p) || spectrum.Contains(p)))
        {
            double hz=20*Pow(high/20,XFraction(p.X));
            column=Enumerable.Range(0,data.Fine.Length).MinBy(i=>Abs(Log(hz/data.Fine[i].Hz)));
        }
        int slice=-1;
        if (showNoise)
            DrawQuality(font,area,notes,rows,column,Xhz);
        else if (split>0)
        {
            if (surface) slice=DrawWaterfall(font,data,ref column);
            else slice=DrawDecay(font,data,column,Xhz);
        }
        SweepReport.Band? cursor=column<0 ? null : data.Fine[column];
        if (!showNoise && notes>0) DrawReadings(font,data,area,notes,rows,cursor);

        using (var g=font.DrawingContext())
        {
            g.SetClip(field);
            g.SmoothingMode=SmoothingMode.AntiAlias;
            using var shade=new SolidBrush(Color.FromArgb(36,36,36));
            using var zero=new Pen(Color.FromArgb(95,95,95),scale);
            using var line=new Pen(Color.White,scale);
            using var dot=new SolidBrush(Color.White);
            if (!combined)
            {
                double offset=data.ReferenceDb-stereo.ReferenceDb;
                double[] edges=[50,160,250,2000,end];
                PointF Limit(double hz,double db)=>new(Xhz(hz),Ydb(db+data.TargetAt(hz)+offset));
                g.FillPolygon(shade,edges.Select(h=>Limit(h,3)).Concat(edges.Reverse().Select(h=>Limit(h,SweepReport.Lower(h)))).ToArray());
            }
            g.DrawLine(zero,field.Left,Ydb(0),field.Right,Ydb(0));
            void Curve(int pass,Pen ink)
            {
                var run=new List<PointF>();
                for(int i=0;i<=data.Fine.Length;i++)
                {
                    if(i<data.Fine.Length && double.IsFinite(profile.Levels[pass][i]))
                        run.Add(new(Xhz(data.Fine[i].Hz),Ydb(profile.Levels[pass][i])));
                    else
                    {
                        if(run.Count>1) g.DrawLines(ink,run.ToArray());
                        run.Clear();
                    }
                }
            }
            if (combined)
            {
                using var rightPen=new Pen(Color.FromArgb(155,155,155),scale){DashStyle=DashStyle.Dash};
                Curve(0,zero);
                Curve(1,rightPen);
            }
            Curve(channel,line);
            for(int i=0;i<data.Thirds.Length;i++)
            {
                var b=data.Thirds[i];
                if (!double.IsFinite(b.Db)) continue;
                float x=Xhz(b.Hz),y=Ydb(stereo.ThirdLevels[channel][i]),r=2*scale;
                if (combined ? stereo.ThirdInteraction[i]<=-3 : b.Excess>1e-8)
                {
                    double length=combined ? stereo.ThirdInteraction[i] : CopySign(b.Excess,b.Db-b.Target);
                    g.DrawLine(zero,x,y,x,Ydb(stereo.ThirdLevels[channel][i]-length));
                    g.DrawEllipse(line,x-2*r,y-2*r,4*r,4*r);
                }
                if (!combined) g.FillEllipse(dot,x-r,y-r,2*r,2*r);
            }
            if (cursor is { } c)
            {
                float x=Xhz(c.Hz);
                g.DrawLine(zero,x,field.Top,x,field.Bottom);
                if (double.IsFinite(profile.Levels[channel][column]))
                    g.DrawLine(zero,field.Left,Ydb(profile.Levels[channel][column]),field.Right,Ydb(profile.Levels[channel][column]));
            }
        }
        int dbStep=Max(1,(int)Ceiling(2*profile.Range*row*1.35/field.Height/6))*6;
        for(int db=0;db<=profile.Range;db+=dbStep)
        {
            void Tick(int level)
            {
                int y=(int)Round(Ydb(level));
                font.Print(level==0?"0dB":$"{level,3:+0;-0}",area.Left,y-row/2,4*cell,level==0?White:Dim);
                font.Fill(new(field.Left-cell,y,cell/2,scale),Dim);
            }
            Tick(db);
            if (db!=0) Tick(-db);
        }
        int lastLabel=area.Left;
        foreach(int hz in new[]{20,30,50,80,100,160,250,400,630,1000,1600,2500,4000,6300,10000,16000,20000})
        {
            if (hz>high) break;
            int x=(int)Round(Xhz(hz));
            font.Fill(new(x,field.Bottom,scale,3*scale),Dim);
            string label=hz<1000 ? hz.ToString() : $"{hz/1000d:0.#}k";
            int start=x-label.Length*cell/2;
            if (start<lastLabel || start+label.Length*cell>right+2*cell) continue;
            font.Print(label,start,field.Bottom+5*scale,label.Length*cell,Dim);
            lastLabel=start+(label.Length+1)*cell;
        }

        string status=$" {TakeName(channel)}  {width}";
        bool limited=!showNoise && split>0 && data.Measurement?.LimitedDecay==true;
        if (limited && cursor==null)
            status+=$"  LOW MARGIN  DECAY FROM {ListenSweep.LimitedLow} Hz";
        if (SweepStartHz==10) status+="  10 Hz IN";
        if (notes==0 && !combined && !CombinedOnly) status+="  "+data.Grade;
        if (cursor is { } bin)
        {
            status+=$"  {bin.Hz:0.#} Hz  "+Level(profile.Levels[channel][column]);
            if (combined) status+="  MIX "+Level(profile.Interaction[column]);
            if (sweepFile==null && data.Measurement is { } m)
                status+="  MARGIN "+Margin(m.Margins[column]);
            if (slice>=0)
            {
                var ridges=surface?data.Measurement!.Waterfall:data.Decay;
                status+=$"   {slice*300/(ridges.Length-1)} ms  "+Level(ridges[slice][column]);
            }
        }
        else
        {
            status+=roomTarget?"  ROOM +3 dB":"  FLAT";
            if (combined && notes==0) status+=$"  L {stereo.Channels[0].Grade}  R {stereo.Channels[1].Grade}";
            else if (showNoise) status+="  MARGIN 1/12   GATE 10 dB";
            else if (split>0) status+=surface?"  WATERFALL  300 ms":"  REL DECAY  300 ms";
            string legend=combined?"   L SOLID   R DASH   L+R WHITE":$"   RESPONSE  20 Hz - {high/1000:0.##} kHz";
            if (status.Length+legend.Length<columns) status+=legend;
        }
        font.Fill(new(area.Left,bottom,area.Width,row),White);
        font.Print(status,area.Left,bottom,area.Width,Black,White);
        string cal=sweepFile??(route?.Calibration is { } path?"CAL  "+Path.GetFileName(path):"UNCALIBRATED");
        bool showCalibration=status.Length+cal.Length+3<=columns;
        if (showCalibration)
            font.Print(cal,area.Right-(cal.Length+1)*cell,bottom,cal.Length*cell,Black,White);
        DrawStatusKeys(font,area,status.Length,showCalibration ? cal.Length+3 : 0);
    }

    private static string Level(double db) => double.IsFinite(db)?$"{db:+0.0;-0.0;0.0} dB":"--";
    private static string ShortHz(double hz) => hz>=1000?$"{hz/1000:0.##}k":$"{hz:0.#}";

    private void DrawReadings(VgaSurface font,SweepReport data,Rectangle area,int notes,int rows,
        SweepReport.Band? cursor)
    {
        int cell=font.CellWidth,row=font.CellHeight;
        int width=(notes-1)*cell,x=area.Right-notes*cell;
        int gap=rows>=17?row:0;
        int step=Min(5*row,((rows-2)*row-gap)/5);
        int y=area.Top+((rows-2)*row-5*step)/2;
        void Text(string text,int line=0,int ink=White) => font.Print(text,x,y+line*row,width,ink);
        void Header(string title,string? suffix=null,bool active=false)
        {
            Text(title,0,active?White:Dim);
            if (suffix!=null && (title.Length+suffix.Length+1)*cell<=width)
                font.Print(suffix,x+width-suffix.Length*cell,y,suffix.Length*cell,Dim);
        }
        if(channel==2)
        {
            for(int i=0;i<2;i++)
            {
                var pass=Stereo!.Channels[i];
                Text($"{Channels[i],-7}"+(pass.Valid<pass.Thirds.Length?Missing(pass):pass.Grade),i);
            }
        }
        else
        {
            Header(sweepFile!=null?"SIM CH1":CombinedOnly?"L+R ONLY":data.Grade,"RESPONSE",true);
            string coverage=data.Measurement?.LimitedDecay==true?$"{data.Valid} response bands":
                sweepFile!=null?"All bands resolved":"All bands measured";
            Text(data.Valid==data.Thirds.Length?CombinedOnly?coverage:$"{data.Inside} of {data.Valid} in range":Missing(data),1);
        }
        for(int n=0;n<data.Regions.Length;n++)
        {
            var region=data.Regions[n];
            y+=step;
            bool active=cursor is { } c && c.Hz>=region.Low*.89 && c.Hz<region.High*1.1225;
            Header(region.Name,$"{ShortHz(region.Low)}-{ShortHz(region.High)}",active);
            if (channel==2)
            {
                var (kind,i)=Stereo!.Readings[n];
                string hz=i<0?"":ShortHz(data.Thirds[i].Hz)+" Hz";
                Text(kind switch
                {
                    StereoSweepReport.Finding.Loss=>"Cancel at "+hz,
                    StereoSweepReport.Finding.SharedDip=>"Both dip at "+hz,
                    StereoSweepReport.Finding.LeftDip=>"Left dip at "+hz,
                    StereoSweepReport.Finding.RightDip=>"Right dip at "+hz,
                    StereoSweepReport.Finding.Adds=>"Reinforce throughout",
                    StereoSweepReport.Finding.Mixed=>"No large loss",
                    StereoSweepReport.Finding.CheckLevels=>"Check levels",
                    _=>"Incomplete"
                },1);
                if (step>=4*row && i>=0) Text("Mix "+Level(Stereo.ThirdInteraction[i])+" @ "+ShortHz(data.Thirds[i].Hz),2,Dim);
            }
            else if (region.Outside is { } b)
            {
                bool high=b.Db>b.Target+3;
                string frequency=b.Hz>=1000?$"{b.Hz/1000:0.##} kHz":$"{b.Hz} Hz";
                Text($"{(high?"Peak":"Dip")} at {frequency}",1);
                if (step>=4*row)
                    Text($"{(b.Excess<.05?"<0.1":b.Excess.ToString("0.0"))} dB {(high?"above":"below")} limit",2,Dim);
            }
            else Text(region.Complete?"In range":"Incomplete",1);
        }
        y+=step;
        Header("BASS TAIL","100-300 ms");
        Text(data.BassTailDb is double tail ? $"{Abs(tail):0.0} dB {(tail>0?"up":"down")}" : "No clear reading",1);
    }
}
