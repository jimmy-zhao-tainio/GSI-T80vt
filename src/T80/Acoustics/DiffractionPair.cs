using static System.Math;
using Polar = T80.Acoustics.DiffractionPaths.Polar;

namespace T80.Acoustics;

// Svensson, Fred & Vanderkooy (1999), Eq. 22. For P and Q on edges of
// the same face, deposit D1(S,P,Q) D2(P,Q,R) dP dQ / (2 m n l) at
// (m+n+l)/c. The shared baffle contributes the 1/2. Neither directivity
// can be integrated first and treated as an omnidirectional source.
internal sealed class DiffractionPair
{
    internal sealed class Leg(Metres a,Metres axis,Metres inward,double length,double angle,Polar p,Metres? end=null)
    {
        internal readonly Parameters Values=new(length,angle,p);
        internal readonly Metres A=a, B=end??a+axis*length, Axis=axis, Inward=inward;
        internal readonly double Length=length;
        internal readonly double Radius=p.Radius, Z=p.Axial;
        internal readonly double Minimum=Sqrt(p.Radius*p.Radius+Pow(p.Axial-Clamp(p.Axial,0,length),2));
        private readonly double halfNu=PI/(2*angle);
        private readonly Term plus=new(PI/(2*angle)*(PI+p.Angle));
        private readonly Term minus=new(PI/(2*angle)*(PI-p.Angle));
        internal double Width => Min(plus.Width,minus.Width)/halfNu;

        // Middle ray at azimuth zero. The four angular terms collapse
        // into two equal pairs. Half angles avoid cosh(eta)-cos(phi)
        // cancellation at a shadow boundary.
        private readonly struct Term(double q)
        {
            internal readonly double Width=Abs(Sin(q));
            private readonly double sc=Sin(q)*Cos(q);
            internal double At(double u) => sc/(Width*Width+u);
        }

        internal double D(double eta)
        {
            double sh=Sinh(halfNu*eta), u=sh*sh;
            return -halfNu/PI*(plus.At(u)+minus.At(u));
        }
    }

    // Congruent pairs can share the complete integral. Compare all scalar
    // arguments exactly, without rounding directions, distances or delays.
    internal readonly record struct Parameters(
        double Length,double Angle,Polar Point);
    private readonly record struct Arguments(Parameters First,Parameters Last,
        double Along,double Across,double Offset,double Normal,double Cosine,double Slope,double Reverse);
    private Arguments Key => new(outer.Values,inner.Values,along,across,offset,normal,cosine,slope,reverse);
    private int multiplicity=1;
    private readonly Leg outer,inner;
    private readonly double along,across,offset,normal,cosine,slope,reverse;

    internal DiffractionPair(Leg first,Leg last)
    {
        // Reciprocity lets the narrowest angular transition use the
        // inner integration, where we know the peak position analytically.
        (outer,inner)=first.Width>=last.Width ? (first,last) : (last,first);
        var d=outer.A-inner.A;
        along=d.Dot(inner.Axis);
        across=d.Dot(inner.Inward);
        offset=-d.Dot(outer.Axis);
        normal=-d.Dot(outer.Inward);
        cosine=outer.Axis.Dot(inner.Axis);
        slope=outer.Axis.Dot(inner.Inward);
        reverse=inner.Axis.Dot(outer.Inward);
    }

    // Bound scratch to one trace per active pair. Reduction in declaration
    // order makes a bank independent of thread scheduling.
    internal static void Deposit(List<DiffractionPair> pairs,double[] result,int rate,double delay,CancellationToken token,bool parallel=true)
    {
        if (pairs.Count==0) return;
        var distinct=new Dictionary<Arguments,DiffractionPair>();
        foreach (var pair in pairs)
            if (!distinct.TryAdd(pair.Key,pair)) distinct[pair.Key].multiplicity++;
        var jobs=distinct.Values.ToArray();
        if (!parallel || jobs.Length==1)
        {
            var scratch=new double[result.Length];
            foreach(var job in jobs)
            {
                Array.Clear(scratch);
                job.Integrate(scratch,rate,delay,token);
                for(int j=0;j<result.Length;j++) result[j]+=job.multiplicity*scratch[j];
            }
            return;
        }
        int workers=Min(jobs.Length,Min(8,Environment.ProcessorCount));
        var buffers=new double[workers][];
        for(int i=0;i<workers;i++) buffers[i]=new double[result.Length];
        var options=new ParallelOptions { CancellationToken=token, MaxDegreeOfParallelism=workers };
        try
        {
            for(int start=0;start<jobs.Length;start+=workers)
            {
                int count=Min(workers,jobs.Length-start);
                Parallel.For(0,count,options,i=>{
                    Array.Clear(buffers[i]);
                    jobs[start+i].Integrate(buffers[i],rate,delay,token);
                });
                for(int i=0;i<count;i++)
                    for(int j=0;j<result.Length;j++) result[j]+=jobs[start+i].multiplicity*buffers[i][j];
            }
        }
        catch (AggregateException ex) when (ex.Flatten().InnerExceptions.All(e=>e is IOException))
        {
            throw ex.Flatten().InnerExceptions[0];
        }
    }

    private static readonly (double X,double W)[] gauss=[
        (-.9602898564975363,.1012285362903763),(-.7966664774136267,.2223810344533745),
        (-.5255324099163290,.3137066458778873),(-.1834346424956498,.3626837833783620),
        ( .1834346424956498,.3626837833783620),( .5255324099163290,.3137066458778873),
        ( .7966664774136267,.2223810344533745),( .9602898564975363,.1012285362903763)];

    private static readonly (double X,double W)[] smooth=[
        (-.8611363115940526,.3478548451374539),(-.3399810435848563,.6521451548625461),
        ( .3399810435848563,.6521451548625461),( .8611363115940526,.3478548451374539)];

    private void Integrate(double[] h,int rate,double delay,CancellationToken token)
    {
        double scale=rate/StudioField.C, start=delay*rate;
        double range=(h.Length-start)/scale;
        double width=Min(1,outer.Width), innerWidth=Min(1,inner.Width);
        double r=inner.Radius, z=inner.Z;
        bool ox=outer.A==inner.A || outer.A==inner.B;
        bool ex=outer.B==inner.A || outer.B==inner.B;
        bool oy=inner.A==outer.A || inner.A==outer.B;
        bool ey=inner.B==outer.A || inner.B==outer.B;
        long panels=0;
        Outer(0,outer.Length,0);

        static IOException Budget() => new("Double diffraction quadrature budget exceeded. Reduce rate or horizon.");

        // At a shared vertex n tends to zero with both coordinates.
        // Only on a terminal panel incident to that exact vertex, use
        // distance = length*u^4, u in (0,1). Weight by 4u^3. This grades
        // nodes towards the integrable singularity without recursive
        // bisection all the way to machine precision. Unrelated grazing
        // crossings keep their original refinement. Inner panels never
        // straddle a change of cubic delay basis.
        void Outer(double lo,double hi,int depth)
        {
            token.ThrowIfCancellationRequested();
            if (++panels>20_000_000) throw Budget();
            double half=.5*(hi-lo), mid=lo+half;
            double m0=Sqrt(outer.Radius*outer.Radius+(mid-outer.Z)*(mid-outer.Z));
            double b0=across+slope*mid;
            if (m0+b0+inner.Minimum-2*half>=range) return;
            // A grazing peak may leave a finite edge in the middle of
            // this outer panel. For either end e, (center-e)*(b+r)
            // is affine in x. Resolve the crossing AND both tails.
            bool Crosses(double e)
            {
                double f=r*(along+cosine*mid-e)+b0*(z-e);
                double change=half*Abs(r*cosine+slope*(z-e));
                return change>.4*(Abs(f)+innerWidth*b0*r);
            }
            int vertex=lo==0 && ox ? 1 : hi==outer.Length && ex ? -1 : 0;
            bool graded=vertex!=0 && half*scale<.08 && half<.04*width*Min(m0,r)
                && !Crosses(oy ? inner.Length : 0);
            if (!graded && depth<40 && (half*scale>.75 || half>.35*Min(width*m0,b0)
                || Crosses(0) || Crosses(inner.Length)))
            {
                Outer(lo,mid,depth+1);
                Outer(mid,hi,depth+1);
                return;
            }
            foreach (var (node,weight) in gauss)
            {
                double x=mid+half*node;
                double jac=1;
                if (graded)
                {
                    double u=.5*(1+node);
                    double dist=2*half*u*u*u*u;
                    x=vertex==1?dist:outer.Length-dist;
                    jac=4*u*u*u;
                }
                double b=across+slope*x, t=along+cosine*x;
                double m=Sqrt(outer.Radius*outer.Radius+(x-outer.Z)*(x-outer.Z));
                double dz=z-t, sum=b+r, min2=sum*sum+dz*dz;
                if (m+Sqrt(min2)>=range) continue;
                if (b<=0) throw new IOException("Unresolved common-face edge separation");
                double eta=Asinh((x-outer.Z)/outer.Radius);
                double factor=.5*weight*half*jac/m;
                double center=t+dz*b/sum;
                double peak=innerWidth*b*r/sum;
                Branch(-1,Max(0,center-inner.Length),center);
                Branch(1,Max(0,-center),inner.Length-center);

                // n+l is monotone on each side of its Fermat point.
                // Invert it at successive sample boundaries. On each
                // panel all contributions stay in one cubic delay basis.
                void Branch(int sign,double left,double end)
                {
                    if (left>=end) return;
                    double y=center+sign*left;
                    double L=Sqrt(b*b+(y-t)*(y-t))+Sqrt(r*r+(y-z)*(y-z));
                    int frame=(int)Floor(start+(m+L)*scale);
                    while (left<end && frame<h.Length)
                    {
                        double target=(++frame-start)/scale-m;
                        double diff=target*target-min2;
                        if (diff<=0) continue;
                        double radial=diff+sum*sum;
                        double span=(target*Sqrt(diff*(diff+4*b*r))+sign*dz*diff*(r-b)/sum)/(2*radial);
                        double right=Min(end,span);
                        if (right<=left) continue;
                        Panel(left,right,0);
                        left=right;
                    }

                    void Panel(double a,double c,int level)
                    {
                        if ((++panels & 1023)==0)
                        {
                            token.ThrowIfCancellationRequested();
                            if (panels>20_000_000) throw Budget();
                        }
                        double len=c-a, v=a+.5*len;
                        double q=center+sign*v;
                        double nq=Sqrt(b*b+(q-t)*(q-t));
                        double lq=Sqrt(r*r+(q-z)*(q-z));
                        double radialQ=normal+reverse*q;
                        double size=Min(peak+v,Min(lq,Min(nq*width,radialQ)));
                        bool begins=oy && (sign<0 ? c==center : a==-center);
                        bool ends=ey && (sign<0 ? a==center-inner.Length : c==inner.Length-center);
                        int corner=begins ? 1 : ends ? -1 : 0;
                        bool power=corner!=0 && len<.1*Min(peak+v,Min(lq,nq*width));
                        if (!power && level<42 && len>1e-13*inner.Length && len>.6*size)
                        {
                            Panel(a,v,level+1);
                            Panel(v,c,level+1);
                            return;
                        }
                        foreach(var (u,w) in len<.08*size ? smooth : gauss)
                        {
                            double yy=center+sign*(v+.5*len*u);
                            double j=1;
                            if(power)
                            {
                                double f=.5*(1+u), d=len*f*f*f*f;
                                yy=corner==1 ? d : inner.Length-d;
                                j=4*f*f*f;
                            }
                            double n=Sqrt(b*b+(yy-t)*(yy-t));
                            double l=Sqrt(r*r+(yy-z)*(yy-z));
                            double away=normal+reverse*yy;
                            double eta1=eta+Asinh((x-offset-cosine*yy)/away);
                            double eta2=Asinh((yy-t)/b)+Asinh((yy-z)/r);
                            double gain=factor*(.5*len*w*j)*outer.D(eta1)*inner.D(eta2)/(n*l);
                            StudioField.Deposit(h,start+(m+n+l)*scale,gain);
                        }
                    }
                }
            }
        }
    }
}
