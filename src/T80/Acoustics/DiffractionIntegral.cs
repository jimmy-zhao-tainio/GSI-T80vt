using static System.Math;
using Polar = T80.Acoustics.DiffractionPaths.Polar;

namespace T80.Acoustics;

// Time-domain rigid wedge, Svensson, Fred & Vanderkooy (1999).
// v = nu/2 [asinh((z-zs)/rs) + asinh((z-zr)/rr)], nu = pi / air angle.
// With m and l the incident and outgoing distances, dz/(m l) = 2 dv/(nu L),
// L = m+l. Distance is even in v and has its minimum at v = 0.
internal sealed class DiffractionIntegral(int rate,Radiator source,double time,double[]? kernel,
                                         bool integral,CancellationToken token)
{
    internal double Value { get; private set; }
    private readonly double scale=rate/StudioField.C;
    private readonly double samples=(time-source.Delay)*rate;
    private static readonly (double X,double W)[] nodes=[
        (-.9602898564975363,.1012285362903763),(-.7966664774136267,.2223810344533745),
        (-.5255324099163290,.3137066458778873),(-.1834346424956498,.3626837833783620),
        ( .1834346424956498,.3626837833783620),( .5255324099163290,.3137066458778873),
        ( .7966664774136267,.2223810344533745),( .9602898564975363,.1012285362903763)];

    private readonly struct Term(double angle)
    {
        private readonly double s=Abs(Sin(angle))<1e-13 ? 0 : Sin(angle);
        private readonly double c=Cos(angle);
        internal bool Pole => s==0;
        internal double Width => Pole ? 1 : Abs(s);
        internal double Weight(double u) => s==0 ? 0 : s*c/(s*s+u);
        internal double Primitive(double t) => s==0 ? 0 : Atan(t*c/s);
    }

    private void Put(double length,double weight)
    {
        double value=weight/length;
        if (kernel!=null)
            StudioField.Deposit(kernel,source.Delay*rate+length*scale,value);
        else
        {
            double at=samples-length*scale;
            Value+=value*(integral ? source.Drive.Integral(at)/rate : source.Drive.At(at));
        }
    }

    internal void Add(double angle,Polar s,Polar r,double lo,double hi)
    {
        double rs=s.Radius,rr=r.Radius,zs=s.Axial,zr=r.Axial;
        double radial=rs+rr,z=zs-zr;
        double L0=Sqrt(radial*radial+z*z);
        double start=samples-L0*scale;
        if (start<=0) return;
        double nearest=Clamp((rs*zr+rr*zs)/radial,lo,hi);
        double LengthAt(double a) => Sqrt(rs*rs+(a-zs)*(a-zs))+Sqrt(rr*rr+(a-zr)*(a-zr));
        if (nearest==lo || nearest==hi)
            if (LengthAt(nearest)*scale>=samples) return;
        int support=source.Drive.Data.Length+4;
        bool compact=kernel==null && !integral;
        if (compact && start>support && Max(LengthAt(lo),LengthAt(hi))*scale<=samples-support) return;

        double nu=PI/angle, k=4*rs*rr;
        double V(double a) => .5*nu*(Asinh((a-zs)/rs)+Asinh((a-zr)/rr));
        double Span(double n)
        {
            double extra=n/scale;
            return nu*Asinh(Sqrt(extra*(2*L0+extra)/k));
        }
        double Length(double v)
        {
            double sh=Sinh(v/nu);
            return Sqrt(L0*L0+k*sh*sh);
        }

        double a=V(lo),b=V(hi);
        double end=Span(start),begin=compact && start>support ? Span(start-support) : 0;
        double plus=s.Angle+r.Angle,minus=s.Angle-r.Angle;
        Term TermAt(double arg) => new(IEEERemainder(.5*nu*arg,PI));
        var t1=TermAt(PI+plus); var t2=TermAt(PI-plus);
        var t3=TermAt(PI+minus); var t4=TermAt(PI-minus);

        // At an optical boundary use the symmetric limit. The specular
        // tracer includes hits on closed rims, blocks straight-through
        // grazing, and excludes coincident nonorthogonal bounces.
        if (a<=1e-12 && b>=-1e-12 && (t1.Pole||t2.Pole||t3.Pole||t4.Pole))
        {
            double half=Abs(a)<1e-12 || Abs(b)<1e-12 ? .25 : .5;
            if (t1.Pole) Put(L0,Abs(plus-(2*angle-PI))<1e-11 ? -half : half);
            if (t2.Pole) Put(L0,Abs(plus-PI)<1e-11 ? -half : half);
            if (t3.Pole) Put(L0,half);
            if (t4.Pole) Put(L0,half);
        }
        double width=Min(Min(t1.Width,t2.Width),Min(t3.Width,t4.Width));
        Branch(Max(a,begin),Min(b,end));
        Branch(Max(-b,begin),Min(-a,end));

        double Primitive(double v)
        {
            double t=Tanh(v);
            return t1.Primitive(t)+t2.Primitive(t)+t3.Primitive(t)+t4.Primitive(t);
        }
        void Branch(double left,double right)
        {
            if (right<=left) return;
            // Each panel stays within one polynomial of the cubic source
            // basis. Near a pole take the constant multiplier analytically
            // and resolve the remaining variation on its own angular scale.
            double first=start-Floor(samples-Length(left)*scale);
            if (first<=0) first+=1;
            double next=Span(first);
            int steps=0;
            while (left<right)
            {
                if ((steps++ & 63)==0) token.ThrowIfCancellationRequested();
                if (next<=left+1e-14)
                {
                    if (first>=start) break;
                    next=Span(++first);
                    continue;
                }
                double stop=Min(right,Min(next,left+Min(.4,width+left)));
                double h=(stop-left)*.5;
                double total=0;
                foreach(var (x,w) in nodes)
                {
                    double v=left+h*(1+x);
                    double sh=Sinh(v),u=sh*sh;
                    double beta=t1.Weight(u)+t2.Weight(u)+t3.Weight(u)+t4.Weight(u);
                    double weight=-h*w*beta/Tau;
                    total+=weight;
                    Put(Length(v),weight);
                }
                if (left<width*2 && width<.25)
                    Put(Length(left),-(Primitive(stop)-Primitive(left))/Tau-total);
                left=stop;
            }
        }
    }
}
