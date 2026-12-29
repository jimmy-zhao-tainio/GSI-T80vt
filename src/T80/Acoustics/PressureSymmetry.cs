namespace T80.Acoustics;

// Scalar pressure is invariant under rigid transformations of the entire
// exterior which leave the monopole fixed. Find such transformations on
// the observation lattice, without relying on names or angular tolerances.
internal static class PressureSymmetry
{
    // Round one half of the grid, then use an exact subtraction for its
    // reflection. Opposite cell centres therefore add exactly to extent.
    internal static double Center(int index,int count,double extent) =>
        index<count/2 ? extent-(count-index-.5)/count*extent : (index+.5)/count*extent;

    private readonly record struct Axis(int From,bool Flip);

    // Every index appears once, including masked and unpaired points.
    // The first member is the representative. x varies fastest.
    internal static int[][] Groups(StudioField field,int nx,int ny,int nz,CancellationToken token=default)
    {
        int count=checked(nx*ny*nz);
        int[][] Singles()=>Enumerable.Range(0,count).Select(i=>new[]{i}).ToArray();
        if (field.DiffractionOrder!=2 || field.Sources.Length!=1 || field.World is not { } world ||
            world.Mirrors.Any(m=>m.Composite)) return Singles();

        var source=field.Sources[0];
        var direct=new Beam(source.Position);
        var reflections=world.Mirrors.Select(m=>new Beam(direct,m)).ToArray();
        double range=StudioField.C*(field.Duration-source.Delay);
        int[] size=[nx,ny,nz];
        double[] extent=[field.Box.X,field.Box.Y,field.Box.Z];
        var vertices=world.Faces.SelectMany(f=>f.Vertices).Distinct().ToArray();
        var sides=world.Mirrors.Select(m=>vertices.Any(p=>m.Plane.Side(p)>PlaneFace.Epsilon) ? -1 : 1).ToArray();
        bool Front(int i,Metres p)=>sides[i]*world.Mirrors[i].Plane.Side(p)>PlaneFace.Epsilon;
        var maps=new List<(Axis[] Axes,int[] Faces)>();
        int[][] permutations=[[0,1,2],[0,2,1],[1,0,2],[1,2,0],[2,0,1],[2,1,0]];
        foreach(var order in permutations)
        for(int flips=0;flips<8;flips++)
        {
            token.ThrowIfCancellationRequested();
            if (order==permutations[0] && flips==0) continue;
            var axes=order.Select((from,i)=>new Axis(from,(flips&(1<<i))!=0)).ToArray();
            if (axes.Where((a,i)=>extent[a.From]!=extent[i] || size[a.From]!=size[i]).Any()) continue;

            double Map(Metres p,int i)
            {
                var a=axes[i];
                double x=a.From==0 ? p.X : a.From==1 ? p.Y : p.Z;
                if (!a.Flip) return x;
                // With x in [0,b], at least one of the two subtractions
                // is exact. Reject even one-bit reflection mismatches.
                double b=extent[i],y=b-x;
                return x>=0 && x<=b && b-y==x ? y : double.NaN;
            }
            Metres Apply(Metres p)=>new(Map(p,0),Map(p,1),Map(p,2));
            if (Apply(source.Position)!=source.Position) continue;
            var faces=new int[world.Faces.Length];
            int i=0;
            for(;i<faces.Length;i++)
            {
                var transformed=world.Faces[i].Vertices.Select(Apply).ToArray();
                int j=Array.FindIndex(world.Faces,f=>SameRing(transformed,f.Vertices));
                if (j<0 || Front(i,source.Position)!=Front(j,source.Position)) break;
                faces[i]=j;
            }
            if (i==faces.Length) maps.Add((axes,faces));
        }
        if (maps.Count==0) return Singles();

        int Coordinate(int index,int axis)=>axis==0 ? index%nx : axis==1 ? index/nx%ny : index/(nx*ny);
        int Project(int index,Axis axis)
        {
            int k=Coordinate(index,axis.From);
            return axis.Flip ? size[axis.From]-1-k : k;
        }
        Metres Point(int i)=>new(Center(i%nx,nx,extent[0]),Center(i/nx%ny,ny,extent[1]),
                                 Center(i/(nx*ny),nz,extent[2]));

        // Check the actual visibility decisions as well. If a rounded
        // contact changes ownership near a rim, keep separate responses.
        bool Visible(Beam path,Metres p)=>(path.Image-p).Length<range && world.Visible(path,p);
        bool Skip(Metres p)=>!field.Exterior.Supports(p) || (p-source.Position).Length<1e-10;
        bool SamePaths(Metres p,Metres q,int[] faces)
        {
            if (Skip(p)!=Skip(q)) return false;
            if (Skip(p)) return true;
            if (Visible(direct,p)!=Visible(direct,q)) return false;
            for(int i=0;i<faces.Length;i++)
            {
                int j=faces[i];
                if (Front(i,p)!=Front(j,q)) return false;
                if (Front(i,p) && Front(i,source.Position) &&
                    Visible(reflections[i],p)!=Visible(reflections[j],q)) return false;
            }
            return true;
        }

        var groups=new List<int[]>();
        var taken=new bool[count];
        for(int i=0;i<count;i++)
        {
            if (taken[i]) continue;
            token.ThrowIfCancellationRequested();
            taken[i]=true;
            var p=Point(i);
            var group=new List<int>{i};
            foreach(var (a,faces) in maps)
            {
                int j=Project(i,a[0])+nx*(Project(i,a[1])+ny*Project(i,a[2]));
                if (taken[j] || !SamePaths(p,Point(j),faces)) continue;
                taken[j]=true;
                group.Add(j);
            }
            groups.Add(group.ToArray());
        }
        return groups.ToArray();
    }

    private static bool SameRing(Metres[] a,Metres[] b)
    {
        if (a.Length!=b.Length) return false;
        int n=a.Length,start=Array.IndexOf(b,a[0]);
        if (start<0) return false;
        int step=b[(start+1)%n]==a[1] ? 1 : n-1;
        for(int i=1;i<n;i++)
            if (a[i]!=b[(start+i*step)%n]) return false;
        return true;
    }
}
