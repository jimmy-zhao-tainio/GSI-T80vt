namespace T80.Acoustics;

// Display only. The view bounds are a sampling window, not extra reflectors.
// Intersect the actual polygons with the microphone plane, including multiple
// disjoint spans through concave faces. Camera motion reuses both lists.
internal sealed class PlanarOutline
{
    internal readonly record struct Segment(Metres A,Metres B);
    private readonly Metres[][] faces;
    private readonly CurvedPatch[] curves;
    internal readonly Segment[] Edges;
    private double height = double.NaN;
    private Segment[] section = [];

    internal PlanarOutline(IEnumerable<Metres[]> polygons,IEnumerable<CurvedPatch>? patches=null)
    {
        curves=patches?.ToArray()??[];
        faces=polygons.ToArray();
        var edges=new HashSet<Segment>();
        foreach (var face in faces)
            for (int i=0;i<face.Length;i++)
                Add(edges,face[i],face[(i+1)%face.Length]);
        foreach(var patch in curves)
            foreach(var edge in patch.Outline()) Add(edges,edge.A,edge.B);
        Edges=edges.ToArray();
    }

    private static void Add(HashSet<Segment> edges,Metres a,Metres b)
    {
        if (a!=b && !edges.Contains(new(b,a))) edges.Add(new(a,b));
    }

    internal Segment[] Section(double z)
    {
        if (z==height) return section;
        var edges=new HashSet<Segment>();
        var hits=new List<Metres>();
        // Allow sub-nanometre roundoff after stepping the microphone.
        int Side(Metres p)=>Math.Abs(p.Z-z)<1e-10 ? 0 : Math.Sign(p.Z-z);
        foreach (var face in faces)
        {
            hits.Clear();
            for (int i=0;i<face.Length;i++)
            {
                var a=face[i];
                var b=face[(i+1)%face.Length];
                int u=Side(a), v=Side(b);
                if (u==0 && v==0) Add(edges,a,b);
                // Half-open crossing rule. A tangent either contributes no
                // points or contributes the same point twice.
                if ((u>0)==(v>0)) continue;
                hits.Add(u==0?a:v==0?b:a+(b-a)*((z-a.Z)/(b.Z-a.Z)));
            }
            if (hits.Count>2)
            {
                bool sortX=hits.Max(p=>p.X)-hits.Min(p=>p.X)>hits.Max(p=>p.Y)-hits.Min(p=>p.Y);
                hits.Sort((a,b)=>sortX?a.X.CompareTo(b.X):a.Y.CompareTo(b.Y));
            }
            for (int i=1;i<hits.Count;i+=2)
                Add(edges,hits[i-1],hits[i]);
        }
        foreach(var patch in curves)
            foreach(var edge in patch.Outline(z)) Add(edges,edge.A,edge.B);
        height=z;
        return section=edges.ToArray();
    }
}
