using System.Drawing.Drawing2D;
using static System.Math;
using static T80.VgaSurface;

namespace T80.Audio;

internal sealed partial class ListenView
{
    private static string Margin(double db)=>double.IsPositiveInfinity(db)?"No floor":
        double.IsNegativeInfinity(db)?"No signal":double.IsFinite(db)?$"{db:0.0} dB":"--";

    internal static string Missing(SweepReport report)
    {
        var missing=report.Thirds.Where(b=>!double.IsFinite(b.Db)).ToArray();
        if (missing.Length==0) return "Complete";
        return ShortHz(missing[0].Hz)+" missing"+(missing.Length>1?$" +{missing.Length-1}":"");
    }

    private void DrawQuality(VgaSurface font,Rectangle area,int notes,int rows,int column,Func<double,float> xHz)
    {
        int cell=font.CellWidth,row=font.CellHeight,scale=font.Scale;
        var passes=Stereo!.Channels;
        if (!spectrum.IsEmpty)
        {
            // Fixed scale across all passes. Keep rejected centres visible
            // here even though their response values have been withheld.
            float Y(double value)=>spectrum.Bottom-1-(float)((Clamp(value,-10,60)+10)/70*(spectrum.Height-1));
            using (var g=font.DrawingContext())
            {
                g.SetClip(spectrum);
                g.SmoothingMode=SmoothingMode.AntiAlias;
                using var shadow=new SolidBrush(Color.FromArgb(38,38,38));
                using var pen=new Pen(Color.Gray,scale);
                g.FillRectangle(shadow,spectrum.Left,Y(10),spectrum.Width,spectrum.Bottom-Y(10));
                g.DrawLine(pen,spectrum.Left,Y(10),spectrum.Right,Y(10));
                void Trace(int i,Color color,DashStyle style)
                {
                    var pass=passes[i];
                    var levels=pass.Measurement!.Margins;
                    pen.Color=color;
                    pen.DashStyle=style;
                    var run=new List<PointF>();
                    for(int j=0;j<=levels.Length;j++)
                    {
                        if (j<levels.Length && !double.IsNaN(levels[j]))
                            run.Add(new(xHz(pass.Fine[j].Hz),Y(levels[j])));
                        else
                        {
                            if (run.Count>1) g.DrawLines(pen,run.ToArray());
                            run.Clear();
                        }
                    }
                }
                if(channel==2)
                {
                    Trace(0,Color.Gray,DashStyle.Solid);
                    Trace(1,Color.Silver,DashStyle.Dash);
                }
                Trace(channel,Color.White,DashStyle.Solid);
                if(column>=0)
                {
                    float x=xHz(Report!.Fine[column].Hz);
                    pen.Color=Color.Gray;
                    g.DrawLine(pen,x,spectrum.Top,x,spectrum.Bottom);
                }
            }
            int[] ticks=spectrum.Height>=8*row ? [-10,0,10,20,30,40,50,60] : [10,30,60];
            foreach(int db in ticks)
            {
                int y=(int)Round(Y(db));
                font.Print($"{db,3}",area.Left,y-row/2,3*cell,db==10?White:Dim);
                font.Fill(new(spectrum.Left-cell,y,cell/2,scale),Dim);
            }
        }
        if(notes==0) return;
        int x0=area.Right-notes*cell,w=(notes-1)*cell;
        int step=Min(8,rows/3);
        for(int i=0;i<passes.Length;i++)
        {
            var pass=passes[i];
            var m=pass.Measurement!;
            int y=area.Top+(rows-passes.Length*step)*row/2+i*step*row;
            void Text(int line,string text,int color=White)=>font.Print(text,x0,y+line*row,w,color);
            Text(0,$"{TakeName(i),-7}{pass.Valid}/{pass.Thirds.Length} bands",i==channel?White:Dim);
            int k=column;
            if(k<0)
                k=Enumerable.Range(0,pass.Fine.Length)
                    .Where(b=>pass.Fine[b].Hz is >=50 and <=16000 && !double.IsNaN(m.Margins[b]))
                    .DefaultIfEmpty(-1).MinBy(b=>b<0?double.PositiveInfinity:m.Margins[b]);
            if (k>=0)
                Text(1,$"{Margin(m.Margins[k])} @ {ShortHz(pass.Fine[k].Hz)}");
            else Text(1,"No floor reading");
            Text(2,Missing(pass),pass.Valid==pass.Thirds.Length?Dim:White);
            if(step>=5) Text(3,$"Peak {m.PeakDb:0.0} dBFS",Dim);
            if(step>=6 && pass.Valid<pass.Thirds.Length)
            {
                var j=Array.FindIndex(pass.Thirds,b=>!double.IsFinite(b.Db));
                double mid=Pow(10,1.7+.1*j);
                bool low=Enumerable.Range(0,pass.Fine.Length)
                    .Any(b=>Abs(Log10(pass.Fine[b].Hz/mid))<=.05 && m.Margins[b]<=10);
                Text(4,pass.Fine[^1].Hz<mid*Pow(10,.05)?"Above sweep range":low?"Low margin":"Weak signal",Dim);
            }
        }
    }
}
