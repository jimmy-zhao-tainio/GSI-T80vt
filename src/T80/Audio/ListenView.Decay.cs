using System.Drawing.Drawing2D;
using static System.Math;
using static T80.VgaSurface;

namespace T80.Audio;

internal sealed partial class ListenView
{
    // Frequency is registered to the plot below. Every ridge starts from
    // its own time tick on the left. A falling level moves it down.
    private int DrawDecay(VgaSurface font,SweepReport data,int column,Func<double,float> xHz)
    {
        int cell=font.CellWidth,row=font.CellHeight,scale=font.Scale;
        var db=data.Decay;
        int last=db.Length-1;
        float depth=(spectrum.Height-1)*.58f;
        float unit=(spectrum.Height-1-depth)/72;
        float Zero(int i)=>spectrum.Top+unit*8+depth*i/last;
        float Y(int i,int b)=>Zero(i)-unit*(float)Clamp(db[i][b],-64,8);
        var xs=data.Fine.Select(b=>xHz(b.Hz)).ToArray();
        int picked=-1;
        if (column>=0 && probe is { } p && spectrum.Contains(p))
        {
            float best=float.PositiveInfinity;
            for (int i=0;i<=last;i++)
            {
                float distance=Abs(p.Y-Y(i,column));
                if (distance<=Max(6*scale,2*depth/last) && distance<=best) { best=distance; picked=i; }
            }
        }
        using (var g=font.DrawingContext())
        {
            g.SetClip(spectrum);
            g.SmoothingMode=SmoothingMode.AntiAlias;
            using var shade=new SolidBrush(Color.Black);
            using var trace=new Pen(Color.White,scale) { LineJoin=LineJoin.Round };
            var points=new List<PointF>(xs.Length+2);
            void Ridge(int i,bool highlight)
            {
                int grey=highlight ? 255 : (i==0 ? 110 : 220-120*i/last);
                trace.Color=Color.FromArgb(grey,grey,grey);
                for (int b=0;b<=xs.Length;b++)
                {
                    if (b<xs.Length && double.IsFinite(db[i][b]))
                    {
                        points.Add(new(xs[b],Y(i,b)));
                        continue;
                    }
                    // Break at every unmeasured bin, including the fill.
                    if (points.Count>1)
                    {
                        if (!highlight)
                        {
                            points.Add(new(points[^1].X,spectrum.Bottom));
                            points.Add(new(points[0].X,spectrum.Bottom));
                            g.FillPolygon(shade,points.ToArray());
                            points.RemoveRange(points.Count-2,2);
                        }
                        g.DrawLines(trace,points.ToArray());
                    }
                    else if (points.Count==1)
                        g.DrawLine(trace,points[0].X,points[0].Y,points[0].X+scale,points[0].Y);
                    points.Clear();
                }
            }
            for (int i=0;i<=last;i++) Ridge(i,false);
            if (column>=0)
            {
                trace.Color=Color.FromArgb(110,110,110);
                float x=xs[column];
                g.DrawLine(trace,x,spectrum.Top,x,spectrum.Bottom);
                if (picked>=0)
                {
                    Ridge(picked,true);
                    int r=3*scale;
                    g.DrawEllipse(trace,x-r,Y(picked,column)-r,2*r,2*r);
                }
            }
        }
        int stride=depth>=6*row?5:depth>=3*row?10:last;
        for (int i=0;i<=last;i++)
        {
            int y=(int)Round(Zero(i));
            bool major=i%stride==0;
            font.Fill(new(spectrum.Left-cell,y,major?cell/2:2*scale,scale),Dim);
            if (major) font.Print(i==0?"0ms":$"{i*ListenSweep.StepMs,3}",spectrum.Left-5*cell,y-row/2,3*cell,Dim);
        }
        return picked;
    }
}
