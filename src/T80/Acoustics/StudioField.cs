namespace T80.Acoustics;

// SI units. Never quantize physical coordinates to a view transform or sample grid.
internal readonly record struct Metres(double X, double Y, double Z)
{
    internal double Dot(Metres b) => X*b.X + Y*b.Y + Z*b.Z;
    internal Metres Cross(Metres b) => new(Y*b.Z-Z*b.Y, Z*b.X-X*b.Z, X*b.Y-Y*b.X);
    internal bool Finite => double.IsFinite(X) && double.IsFinite(Y) && double.IsFinite(Z);
    internal double Length => Math.Sqrt(Dot(this));
    public static Metres operator +(Metres a, Metres b) => new(a.X+b.X, a.Y+b.Y, a.Z+b.Z);
    public static Metres operator -(Metres a, Metres b) => new(a.X-b.X, a.Y-b.Y, a.Z-b.Z);
    public static Metres operator *(Metres a, double s) => new(a.X*s, a.Y*s, a.Z*s);
}

internal readonly record struct StudioReading(double Pressure, Metres Velocity)
{
    internal Metres Intensity => Velocity * Pressure;
    internal double Energy => .5 * (Pressure * Pressure / (StudioField.Rho * StudioField.C * StudioField.C)
        + StudioField.Rho * Velocity.Dot(Velocity));
    internal double Flux(Metres orientedArea) => Intensity.Dot(orientedArea);
}

internal readonly record struct Capsules(Metres Center, Metres Axis, double Spacing)
{
    internal Metres Left => Center - Axis * (.5 * Spacing / Axis.Length);
    internal Metres Right => Center + Axis * (.5 * Spacing / Axis.Length);
}

// Continuous compact cubic reconstruction of zero-extended, already filtered
// sample data. The two-sample latency gives even the leading lobe causal support.
internal sealed class StudioSignal
{
    private readonly record struct Cubic(double A, double B, double C, double D, double Prefix)
    {
        internal double At(double t) => A+t*(B+t*(C+t*D));
        internal double Slope(double t) => B+t*(2*C+3*D*t);
        internal double Integral(double t) => Prefix+t*(A+t*(.5*B+t*(C/3+t*.25*D)));
    }

    private readonly Cubic[] pieces;
    internal readonly double[] Data;
    internal StudioSignal(double[] samples)
    {
        Data = samples;
        double X(int n) => (uint)n < samples.Length ? samples[n] : 0;
        pieces = new Cubic[samples.Length+4];
        double sum = 0;
        for (int i = 0; i < pieces.Length; i++)
        {
            double a = X(i-3), b = X(i-2), c = X(i-1), d = X(i);
            pieces[i] = new(b, .5*(c-a), a-2.5*b+2*c-.5*d, .5*(d-a+3*(b-c)), sum);
            sum = pieces[i].Integral(1);
        }
    }

    internal double At(double sample)
    {
        if (sample < 0 || sample >= pieces.Length) return 0;
        int n = (int)sample;
        return pieces[n].At(sample-n);
    }

    internal double Slope(double sample)
    {
        if (sample < 0 || sample >= pieces.Length) return 0;
        int n=(int)sample;
        return pieces[n].Slope(sample-n);
    }

    internal double Integral(double sample)
    {
        if (sample <= 0) return 0;
        if (sample >= pieces.Length) return pieces[^1].Integral(1);
        int n = (int)sample;
        return pieces[n].Integral(sample-n);
    }
}

internal sealed record Radiator(Metres Position, double Delay, StudioSignal Drive);
internal sealed record StudioTake(double[] Left, double[] Right)
{
    internal double Peak => Math.Max(Left.Max(Math.Abs), Right.Max(Math.Abs));
}

// An unfolded image is one complete family of specular paths. Restrict
// enumeration by the back light cone of the receiver set, never by amplitude.
internal sealed class StudioField
{
    internal const double C = 343, Rho = 1.2;
    internal readonly Metres Box;
    internal readonly int Rate, Length;
    internal readonly Radiator[] Sources;
    internal PlanarWorld World { get; }
    internal PlanarDisplay Display { get; }
    internal CurvedField? Curves { get; }
    internal double Duration => (double)Length / Rate;

    internal StudioField(Metres box, int rate, int length, Radiator[] sources, PlaneFace[] faces,
                         CurvedSurface[]? curves = null, double pitch = 0)
    {
        Box = box;
        Rate = rate;
        Length = length;
        Sources = sources;
        if (!(box.X > 0 && box.Y > 0 && box.Z > 0) || rate <= 0 || length <= 0 || sources.Length == 0)
            throw new IOException("Invalid view, clock or empty source list");
        foreach (var s in sources)
            if (!Inside(s.Position) || !(s.Delay >= 0) || !double.IsFinite(s.Delay))
                throw new IOException("Place each source strictly inside and use a nonnegative delay");
        World=new(faces,Duration,sources,curves?.Select(c=>c.Shape).ToArray());
        if (curves is {Length:>0}) Curves=new(this,curves,pitch);
        Display=new(this);
        if (sources.Any(s=>World.OnSurface(s.Position))) throw new IOException("Keep sources off the surfaces");
    }

    internal StudioMaterial?[]? Materials { get; init; }
    internal double Decay { get; init; }
    internal bool Filtered => Materials!=null || Decay>0;
    internal bool PointSampling => Materials!=null || Diffracting || Curves!=null;
    internal double Spreading(double r) => Decay==0 ? 1/r : Math.Exp(-Decay*(r/C))/r;

    internal bool Diffracting => DiffractionOrder!=0;
    internal int DiffractionOrder { get; }
    private readonly DiffractionExterior? exterior;
    internal DiffractionExterior Exterior => exterior ?? throw new IOException("Observation planes require DIFFRACTION 2");
    private readonly DiffractionPaths? diffraction;

    private StudioField(StudioField origin,int order)
    {
        Box=origin.Box;
        Rate=origin.Rate;
        Length=origin.Length;
        Sources=origin.Sources;
        World=origin.World;
        if (order is <0 or >2) throw new ArgumentOutOfRangeException(nameof(order));
        if (order>0 && origin.Curves!=null)
            throw new IOException("Edge diffraction requires a planar scene");
        if (order>0 && origin.Filtered)
            throw new IOException("Edge diffraction requires rigid faces and zero distributed loss");
        DiffractionOrder=order;
        if (order==1) diffraction=new(World,Rate,Duration);
        if (order==2) exterior=new(World,Rate,Duration);
        Display=new(this);
    }

    internal StudioField WithDiffraction(bool enable) =>
        WithDiffraction(enable ? 1 : 0);

    internal StudioField WithDiffraction(int order) =>
        order==DiffractionOrder ? this : new(this,order);

    private bool Inside(Metres p) => p.X > 0 && p.Y > 0 && p.Z > 0 && p.X < Box.X && p.Y < Box.Y && p.Z < Box.Z;
    internal bool CanPlace(Capsules pair)
    {
        bool Clear(Metres x)=>Inside(x) && !Sources.Any(s=>(x-s.Position).Length<1e-10) &&
            !World.OnSurface(x);
        return pair.Spacing>=0 && pair.Axis.Length>0 && Clear(pair.Left) && Clear(pair.Right) &&
            Clear(pair.Center);
    }

    internal void Check(Capsules pair)
    {
        if (!CanPlace(pair)) throw new IOException("Keep the microphone inside VIEW and clear of sources and faces");
    }

    // One trace, evaluated directly at any real time. a = rho Q'/(4 pi).
    internal double PressureAt(Metres x,double t,CancellationToken token=default) =>
        Read(x,t,false,token).Pressure;

    // The full probe is evaluated only on request. For angle-dependent laws,
    // distributed loss or diffraction, differentiate the time integral of
    // the same pressure, including the movement of visibility limits.
    internal StudioReading At(Metres x,double t)
    {
        var result=Read(x,t,false,default);
        if ((!Diffracting && !Filtered && Curves==null) || t==0) return result;
        double Derivative(Metres axis)
        {
            double h=Math.Min(1e-4,C/Rate*.01);
            double Slope(double step) =>
                (Read(x-axis*step,t,true,default).Pressure-Read(x+axis*step,t,true,default).Pressure)/(2*step*Rho);
            double coarse=Slope(h);
            for (int i=0;i<4;i++)
            {
                h*=.5;
                double fine=Slope(h);
                if (Math.Abs(coarse-fine)<1e-9+.002*Math.Abs(fine)) return (4*fine-coarse)/3;
                coarse=fine;
            }
            throw new IOException("Velocity unresolved at this point");
        }
        return new(result.Pressure,new(Derivative(new(1,0,0)),Derivative(new(0,1,0)),Derivative(new(0,0,1))));
    }

    private StudioReading Read(Metres x,double t,bool integral,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (exterior!=null) throw new IOException("DIFFRACTION 2 requires compiled impulse responses");
        if (!(t >= 0 && t <= Duration && x.X >= 0 && x.X <= Box.X && x.Y >= 0 && x.Y <= Box.Y &&
              x.Z >= 0 && x.Z <= Box.Z)) throw new ArgumentOutOfRangeException();
        if (World.OnSurface(x)) throw new ArgumentException("Point lies on a surface");
        double pressure = 0;
        Metres v = default;
        foreach (var s in Sources)
        {
            if (s.Position == x) throw new ArgumentException("Point monopole singularity");
            if (Curves!=null) pressure+=Curves.Evaluate(s,x,t,token,integral);
            if (Materials!=null)
            {
                foreach (var path in World.SurfacePaths(s,x,t,token))
                {
                    double distance=(x-path.Image).Length;
                    double u=(t-s.Delay-distance/C)*Rate;
                    if (u<=0) continue;
                    var taps=StudioMaterial.Cascade(Materials,path.Hits,Length);
                    double sum=0;
                    for(int i=0;i<taps.Length && i<u;i++)
                        sum+=taps[i]*(integral?s.Drive.Integral(u-i)/Rate:s.Drive.At(u-i));
                    pressure+=sum*Spreading(distance);
                }
                continue;
            }
            foreach (var image in World.Images(s,x,t,token))
            {
                var delta = x-image;
                double r = delta.Length, u = (t-s.Delay-r/C)*Rate;
                if (u <= 0) continue;
                if (integral)
                {
                    pressure+=s.Drive.Integral(u)*Spreading(r)/Rate;
                    continue;
                }
                double p = s.Drive.At(u)*Spreading(r);
                pressure += p;
                v += delta * ((p/C+s.Drive.Integral(u)/(Rate*r*r))/(Rho*r));
            }
            if (diffraction!=null) pressure+=diffraction.Evaluate(s,x,t,token,integral:integral);
        }
        return new(pressure,v);
    }

    // Midpoint quadrature over a regular parametrized surface, with u,v
    // in [0,1]. dS is the oriented cross product of its two derivatives.
    // These are observations only. No unknowns live at the quadrature points.
    internal double Power(double t, Func<double,double,(Metres x, Metres dS)> surface,
        int nu, int nv, CancellationToken token = default)
    {
        if (nu<=0 || nv<=0) throw new ArgumentOutOfRangeException();
        double watts = 0;
        for (int j=0; j<nv; j++)
            for (int i=0; i<nu; i++)
            {
                token.ThrowIfCancellationRequested();
                var (x,normal)=surface((i+.5)/nu,(j+.5)/nv);
                watts += At(x,t).Flux(normal);
            }
        return watts/(nu*(double)nv);
    }

    // Deposit the four samples of an even cardinal basis, independently for
    // each receiver. Keeping the fractional delay in the kernel lets the
    // source use its original sample clock without a second interpolation.
    internal static void Deposit(double[] h,double d,double weight)
    {
        if (d>=h.Length) return;
        int k=(int)d+2;
        double f=d-(int)d, g=1-f;
        void Put(int n,double a) { if ((uint)n<h.Length) h[n]+=a; }
        Put(k-1,-.5*f*g*g*weight);
        Put(k,(1-f*f*(2.5-1.5*f))*weight);
        Put(k+1,(1-g*g*(2.5-1.5*g))*weight);
        Put(k+2,-.5*g*f*f*weight);
    }

    internal double[] Kernel(Radiator source, Metres x, CancellationToken token = default)
    {
        if (exterior!=null) return exterior.Kernel(source,x,Length,token);
        var h=new double[Length];
        Curves?.Evaluate(source,x,Duration,token,kernel:h);
        if (Materials!=null)
        {
            foreach (var path in World.SurfacePaths(source,x,Duration,token))
            {
                double r=(x-path.Image).Length, d=(source.Delay+r/C)*Rate;
                StudioMaterial.Deposit(h,d,Spreading(r),Materials,path.Hits);
            }
            return h;
        }
        foreach (var image in World.Images(source,x,Duration,token))
        {
            token.ThrowIfCancellationRequested();
            double r=(x-image).Length;
            if (r==0) throw new ArgumentException("Point monopole singularity");
            Deposit(h,(source.Delay+r/C)*Rate,Spreading(r));
        }
        diffraction?.Evaluate(source,x,Duration,token,h);
        return h;
    }

    // Live and offline takes use the same receiver search. A microphone
    // needs no full-volume tree, even when the display is still at rest.
    internal StudioTransfer Compile(Capsules pair, CancellationToken token = default)
    {
        Check(pair);
        if (Curves!=null || Diffracting) return CompileForward(pair,token);
        var search=AxialPaths.Create(this);
        var left=At(pair.Left);
        var right=pair.Left==pair.Right?null:At(pair.Right);
        return new(left.Select((h,i)=>new StudioTake(h,right==null?(double[])h.Clone():right[i])).ToArray());

        double[][] At(Metres receiver)
        {
            var keys=search?.Search(receiver,token);
            return Sources.Select((source,i)=>KernelAt(source,receiver,keys?[i])).ToArray();
        }

        double[] KernelAt(Radiator source,Metres receiver,HashSet<string>? keys)
        {
            var h=new double[Length];
            var paths=keys!=null ? search!.Fold(keys,source,receiver,Duration,token)
                : World.ReceiverPaths(source,receiver,Duration,Materials,token);
            foreach(var path in paths)
            {
                double distance=(receiver-path.Image).Length;
                double delay=(source.Delay+distance/StudioField.C)*Rate;
                double strength=Spreading(distance);
                if (Materials==null) StudioField.Deposit(h,delay,strength);
                else StudioMaterial.Deposit(h,delay,strength,Materials,path.Hits);
            }
            return h;
        }
    }

    internal StudioTransfer CompileForward(Capsules pair, CancellationToken token = default)
    {
        Check(pair);
        var left=pair.Left;
        var right=pair.Right;
        return new(Sources.Select(s =>
        {
            var h=Kernel(s,left,token);
            return new StudioTake(h,left==right ? (double[])h.Clone() : Kernel(s,right,token));
        }).ToArray());
    }
}

internal sealed class StudioTransfer(StudioTake[] kernels)
{
    internal StudioTake[] Kernels => kernels;

    internal StudioTake Render(StudioSignal[] signals) =>
        Render(signals.Select(s=>s.Data).ToArray(),kernels[0].Left.Length);

    internal StudioTake Render(double[][] signals,int length,CancellationToken token=default)
    {
        if (signals.Length != kernels.Length) throw new ArgumentException("Expected one drive per source");
        var result = new StudioTake(new double[length],new double[length]);
        for (int i=0; i<signals.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            var l = StudioAudio.Convolve(signals[i],kernels[i].Left,length,token);
            var r = StudioAudio.Convolve(signals[i],kernels[i].Right,length,token);
            for (int j=0; j<length; j++) { result.Left[j] += l[j]; result.Right[j] += r[j]; }
        }
        return result;
    }
}
