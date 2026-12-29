using T80.Acoustics;

namespace MistVoice;

// Rectangular image reference for the voice example and regression tests.
// Only the time basis, SI quantities and audio rendering are shared with MIST.
internal sealed class ChamberReference(Metres size,int rate,int length,Radiator[] sources)
{
    internal int Length => length;
    internal double Duration => (double)length/rate;

    internal IEnumerable<Metres> Images(Radiator source,double time)
    {
        if (time<source.Delay) yield break;
        double radius=(time-source.Delay)*StudioField.C;
        // Cell i spans [i L,(i+1) L]. Negative odd cells are reflected too.
        // The gap is a lower bound for every receiver in the chamber.
        static (double x,double gap2)[] Axis(double width,double origin,double r)
        {
            int m=checked(1+(int)(r/width));
            var a=new List<(double,double)>();
            for(int i=-m;i<=m;i++)
            {
                double x=i*width+((i&1)==0 ? origin : width-origin);
                double gap=Math.Max(0,Math.Max(-x,x-width));
                if (gap<=r) a.Add((x,gap*gap));
            }
            return a.ToArray();
        }
        var xs=Axis(size.X,source.Position.X,radius);
        var ys=Axis(size.Y,source.Position.Y,radius);
        var zs=Axis(size.Z,source.Position.Z,radius);
        double r2=radius*radius;
        foreach(var z in zs)
            foreach(var y in ys)
                if (z.gap2+y.gap2<=r2)
                    foreach(var x in xs)
                        if (x.gap2+y.gap2+z.gap2<=r2) yield return new(x.x,y.x,z.x);
    }

    // The image series also gives the limiting values directly on a wall.
    internal StudioReading At(Metres point,double time)
    {
        double pressure=0;
        Metres velocity=default;
        foreach(var source in sources)
        foreach(var image in Images(source,time))
        {
            var delta=point-image;
            double r=delta.Length,u=(time-source.Delay-r/StudioField.C)*rate;
            if (r==0) throw new ArgumentException("Point monopole singularity");
            if (u<=0) continue;
            double p=source.Drive.At(u)*(1/r);
            pressure+=p;
            velocity+=delta*((p/StudioField.C+source.Drive.Integral(u)/(rate*r*r))/(StudioField.Rho*r));
        }
        return new(pressure,velocity);
    }

    internal double[] Kernel(Radiator source,Metres point)
    {
        var h=new double[length];
        foreach(var image in Images(source,Duration))
        {
            double r=(point-image).Length;
            if (r==0) throw new ArgumentException("Point monopole singularity");
            StudioField.Deposit(h,(source.Delay+r/StudioField.C)*rate,1/r);
        }
        return h;
    }

    internal StudioTransfer Compile(Capsules pair)
    {
        var left=pair.Left;
        var right=pair.Right;
        return new(sources.Select(s=>
        {
            var h=Kernel(s,left);
            return new StudioTake(h,left==right ? (double[])h.Clone() : Kernel(s,right));
        }).ToArray());
    }
}
