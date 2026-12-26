namespace T80.Acoustics;

// A specular pressure law. Each control point is a signed causal FIR at the
// scene clock. Interpolate coefficients (the complex response, not dB).
// The l1 bound also holds between rows, so |R(f,mu)| <= 1 at every frequency.
internal sealed class StudioMaterial
{
    internal readonly record struct Row(double Cosine, double[] Taps);
    internal readonly Row[] Rows;
    private static readonly double[] Unit = [1];

    internal StudioMaterial(Row[] rows)
    {
        if (rows.Length is < 1 or > 65 || rows[^1].Cosine != 1 || rows.Length>1 && rows[0].Cosine!=0)
            throw new IOException("Use one REFLECT at cosine 1, or 2-65 rows from 0 to 1");
        double last=-1;
        foreach (var row in rows)
        {
            if (!(row.Cosine>last && row.Cosine<=1) || row.Taps.Length is < 1 or > 256 ||
                !(row.Taps.Sum(Math.Abs)<=1+1e-12))
                throw new IOException("REFLECT requires increasing cosines and 1-256 taps with absolute sum <= 1");
            last=row.Cosine;
        }
        Rows=rows;
    }

    internal (double[] a,double[] b,double w) Bracket(double cosine)
    {
        if (Rows.Length==1) return (Rows[0].Taps,Rows[0].Taps,0);
        int i=1;
        while (Rows[i].Cosine<cosine) i++;
        var a=Rows[i-1];
        var b=Rows[i];
        return (a.Taps,b.Taps,(cosine-a.Cosine)/(b.Cosine-a.Cosine));
    }

    private double[] At(double cosine)
    {
        var (a,b,w)=Bracket(cosine);
        if (w==0) return a;
        var taps=new double[Math.Max(a.Length,b.Length)];
        for(int j=0;j<a.Length;j++) taps[j]=(1-w)*a[j];
        for(int j=0;j<b.Length;j++) taps[j]+=w*b[j];
        return taps;
    }

    private static double[] Multiply(double[] a,double[] b,int limit)
    {
        int size=Math.Min(limit,a.Length+b.Length-1);
        var result=new double[size];
        for(int i=0;i<Math.Min(a.Length,size);i++)
        {
            if (a[i]==0) continue;
            int n=Math.Min(b.Length,size-i);
            for(int j=0;j<n;j++) result[i+j]+=a[i]*b[j];
        }
        return result;
    }

    // Repeated encounters at the same angle have response ((1-w)A+wB)^n.
    // Reuse the products A^(n-j) B^j across rays, without rounding angles.
    // This bounded scratch bank lives for one compilation. When full, use
    // ordinary convolution for any new products.
    internal sealed class Powers
    {
        private readonly Dictionary<(double[],double[],int),double[][]> basis=[];
        private int remaining=2_000_000;

        private double[][]? Terms(double[] a,double[] b,int n)
        {
            if (basis.TryGetValue((a,b,n),out var cached)) return cached;
            bool single=a==b;
            if (n==1) return single ? [a] : [a,b];
            var lower=Terms(a,b,n-1);
            int count=single?1:n+1;
            int cost=count*(1+n*(Math.Max(a.Length,b.Length)-1));
            if (lower==null || cost>remaining) return null;
            remaining-=cost;
            var terms=new double[count][];
            for(int j=0;j<lower.Length;j++) terms[j]=Multiply(lower[j],a,int.MaxValue);
            if (!single) terms[n]=Multiply(lower[n-1],b,int.MaxValue);
            return basis[(a,b,n)]=terms;
        }

        internal double[]? Product(StudioMaterial m,double cosine,int n)
        {
            var (a,b,w)=m.Bracket(cosine);
            if (a.Length==1 && b.Length==1) return [Math.Pow((1-w)*a[0]+w*b[0],n)];
            if (n>32 || Terms(a,b,n) is not { } terms) return null;
            if (terms.Length==1) return terms[0];
            var taps=new double[1+n*(Math.Max(a.Length,b.Length)-1)];
            double binomial=1;
            for(int j=0;j<=n;j++)
            {
                double coefficient=binomial*Math.Pow(w,j)*Math.Pow(1-w,n-j);
                var term=terms[j];
                for(int k=0;k<term.Length;k++) taps[k]+=coefficient*term[k];
                binomial=binomial*(n-j)/(j+1);
            }
            return taps;
        }
    }

    // Successive bounces multiply transfer functions. Keep the unrounded
    // flight time separate, applying the cubic interpolant only once.
    internal static double[] Cascade(StudioMaterial?[] materials, SurfaceHit[] hits, int samples,Powers? powers=null)
    {
        var taps=Unit;
        double gain=1;
        for(int index=0;index<hits.Length;index++)
        {
            var hit=hits[index];
            if (materials[hit.FaceIndex] is not { } m) continue;
            int count=1;
            if (powers!=null)
                while(index+count<hits.Length && hits[index+count]==hit) count++;
            var next=count>1 ? powers!.Product(m,hit.Cosine,count) : null;
            if (next!=null) index+=count-1;
            else next=m.At(hit.Cosine);
            if (next.Length==1) { gain*=next[0]; continue; }
            if (taps==Unit) { taps=next; continue; }
            taps=Multiply(taps,next,samples);
        }
        if (gain==1) return taps;
        if (taps==Unit) return [gain];
        var scaled=new double[taps.Length];
        for (int i=0;i<taps.Length;i++) scaled[i]=gain*taps[i];
        return scaled;
    }

    internal static void Deposit(double[] h,double delay,double weight,StudioMaterial?[] materials,SurfaceHit[] hits,Powers? powers=null)
    {
        if (delay>=h.Length) return;
        var taps=Cascade(materials,hits,h.Length-(int)delay,powers);
        for (int i=0;i<taps.Length && delay+i<h.Length;i++)
            StudioField.Deposit(h,delay+i,weight*taps[i]);
    }
}
