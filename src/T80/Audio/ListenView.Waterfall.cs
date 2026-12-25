using System.Drawing.Drawing2D;
using static System.Math;
using static T80.VgaSurface;

namespace T80.Audio;

internal sealed partial class ListenView
{
    // A row is one trailing spectrum. Project the log-frequency axis and
    // time separately, so a mouse reading still names an actual FFT band.
    private int DrawWaterfall(VgaSurface font,SweepReport data,ref int column)
    {
        var levels=data.Measurement!.Waterfall;
        int n=levels.Length-1,bins=data.Fine.Length;
        int cell=font.CellWidth,row=font.CellHeight,scale=font.Scale;
        float dx=Min(spectrum.Width*.20f,spectrum.Height*.74f);
        float dy=spectrum.Height*.34f;
        float span=spectrum.Width-1-dx,height=spectrum.Height-1-dy;
        const float floor=-48,ceiling=18;
        float Left(int i)=>spectrum.Left+dx*i/n;
        float Base(int i)=>spectrum.Top+height+dy*i/n;
        float Rise(double db)=>(float)(Clamp(db-floor,0,ceiling-floor)*height/(ceiling-floor));
        PointF PointAt(int i,int j)=>new(Left(i)+span*j/(bins-1),Base(i)-Rise(levels[i][j]));
        int picked=-1;
        if (probe is { } p && spectrum.Contains(p))
        {
            column=-1;
            // Keep the frontmost visible ridge when projections overlap.
            float top=spectrum.Bottom,best=Max(5*scale,2*dy/n);
            for (int i=n;i>=0;i--)
            {
                double position=(p.X-Left(i))*(bins-1)/span;
                if (position<0 || position>bins-1) continue;
                int a=(int)position,b=Min(bins-1,a+1);
                float y0=PointAt(i,a).Y,y1=PointAt(i,b).Y;
                float y=y0+(float)(position-a)*(y1-y0);
                if (!float.IsFinite(y) || y>=top) continue;
                top=y;
                if (Abs(p.Y-y)>best) continue;
                best=Abs(p.Y-y);
                picked=i;
                column=(int)Round(position);
            }
        }
        using (var g=font.DrawingContext())
        {
            g.SetClip(spectrum);
            g.SmoothingMode=SmoothingMode.AntiAlias;
            using var line=new Pen(Color.White,scale){LineJoin=LineJoin.Round};
            var path=new List<PointF>(bins+2);
            for(int i=0;i<=n;i++)
            {
                var box=new RectangleF(spectrum.Left-1,Base(i)-height-2,spectrum.Width+2,height+5);
                using var face=new LinearGradientBrush(box,Color.FromArgb(86,86,86),Color.Black,LinearGradientMode.Vertical);
                using var rim=new LinearGradientBrush(box,Color.White,Color.FromArgb(42,42,42),LinearGradientMode.Vertical);
                line.Brush=rim;
                for(int j=0;j<=bins;j++)
                {
                    if(j<bins && double.IsFinite(levels[i][j]))
                    {
                        path.Add(PointAt(i,j));
                        continue;
                    }
                    if(path.Count>1)
                    {
                        path.Add(new(path[^1].X,Base(i)));
                        path.Add(new(path[0].X,Base(i)));
                        g.FillPolygon(face,path.ToArray());
                        path.RemoveRange(path.Count-2,2);
                        g.DrawLines(line,path.ToArray());
                    }
                    path.Clear();
                }
            }
            if(column>=0)
            {
                line.Color=Color.White;
                int first=picked>=0?picked:0,end=picked>=0?picked:n;
                for(int i=first;i<=end;i++)
                {
                    var q=PointAt(i,column);
                    if(!float.IsFinite(q.Y)) continue;
                    if (picked>=0)
                    {
                        float r=3*scale;
                        g.DrawEllipse(line,q.X-r,q.Y-r,2*r,2*r);
                    }
                    else g.DrawLine(line,q.X,q.Y,q.X+scale,q.Y);
                }
            }
        }
        int step=height>=7*row ? 12 : 24;
        for(int db=step==12?12:0;db>=floor;db-=step)
        {
            int y=(int)Round(Base(0)-Rise(db));
            font.Print(db==0?"0dB":$"{db,3:+0;-0}",spectrum.Left-5*cell,y-row/2,4*cell,db==0?White:Dim);
            font.Fill(new(spectrum.Left-cell,y,cell/2,scale),Dim);
        }
        if (dy>=2*row && dx>6*cell)
        {
            int every=dy>=4*row?100:dy>=3*row?150:300;
            for(int t=every;t<=300;t+=every)
            {
                int i=t*n/300;
                string label=t==300?"300ms":t.ToString();
                font.Print(label,(int)Left(i)-(label.Length+1)*cell,(int)Base(i)-row,label.Length*cell,Dim);
            }
        }
        return picked;
    }
}
