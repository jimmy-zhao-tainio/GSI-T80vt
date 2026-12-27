using static System.Math;

namespace T80.Audio;

// Single-seat channel response. Only the envelope comes from BS.1116-3,
// Fig. 2. The descriptive grades and coverage checks are T80 conventions.
internal sealed class SweepReport
{
    internal readonly record struct Band(double Hz,double Db,double Target=0)
    {
        internal double Excess => Max(0,Max(Db-Target-3,Lower(Hz)+Target-Db));
    }

    internal readonly record struct Region(string Name, int Low, int High, bool Complete, Band? Outside);
    internal required Region[] Regions { get; init; }
    internal required double[][] Decay { get; init; }

    private static readonly int[] centres=[50,63,80,100,125,160,200,250,315,400,500,630,800,
        1000,1250,1600,2000,2500,3150,4000,5000,6300,8000,10000,12500,16000];
    internal static double Lower(double hz) => -3-2*Max(0,Log2(250/hz))-Max(0,Log2(hz/2000))*1.5;
    // Same 3 dB rise from 160 to 20 Hz as ROOM's reference trial.
    // Center the target over the graded bands so toggling it moves only
    // the envelope. Neither a measurement nor the stereo comparison moves.
    private static double Rise(double hz)=>Clamp(Log2(160/hz),0,3);
    private static readonly double meanRise=centres.Average(h=>Rise(h));
    internal bool RoomTarget { get; private init; }
    internal double TargetAt(double hz)=>RoomTarget?Rise(hz)-meanRise:0;

    internal required Band[] Fine { get; init; }
    internal required Band[] Thirds { get; init; }
    internal required string Grade { get; init; }
    internal required int Inside { get; init; }
    internal required int Valid { get; init; }
    internal required double Range { get; init; }
    internal sealed record Evidence(double[][] Curves, double[] Margins, double PeakDb, double MedianDb, double[][] Waterfall, bool LimitedDecay=false);
    internal Evidence? Measurement { get; private init; }
    internal double ReferenceDb { get; init; }
    internal double? BassTailDb { get; init; }
    internal Band? Worst { get; init; }

    internal static SweepReport Read((double Hz,double Db)[] points,double? tail,double[][]? decay=null,double medianDb=0,Evidence? measurement=null)
    {
        // Approximate third-octave levels by averaging linear powers on
        // the fine log axis. Missing evidence is never treated as silence.
        var bands=new Band[centres.Length];
        for (int i=0;i<bands.Length;i++)
        {
            double centre=Pow(10,1.7+.1*i);
            var all=points.Where(b=>Abs(Log10(b.Hz/centre))<=.05).ToArray();
            var valid=all.Where(b=>double.IsFinite(b.Db)).ToArray();
            double level=valid.Length>=6 && 4*valid.Length>=3*all.Length && points[^1].Hz>=centre*Pow(10,.05)
                ? 10*Log10(valid.Average(b=>Pow(10,b.Db/10))) : double.NaN;
            bands[i]=new(centres[i],level);
        }
        var measured=bands.Where(b=>double.IsFinite(b.Db)).ToArray();
        double reference=measured.Length==0?0:measured.Average(b=>b.Db);
        var fine=points.Select(b=>new Band(b.Hz,b.Db-reference)).ToArray();
        var thirds=bands.Select(b=>new Band(b.Hz,b.Db-reference)).ToArray();
        return GradeBands(fine,thirds,tail,decay??[],medianDb+reference,false,measurement);
    }

    internal SweepReport WithTarget(bool room)
    {
        if (RoomTarget==room) return this;
        var bands=Thirds.Select(b=>b with { Target=room?Rise(b.Hz)-meanRise:0 }).ToArray();
        return GradeBands(Fine,bands,BassTailDb,Decay,ReferenceDb,room,Measurement);
    }

    private static SweepReport GradeBands(Band[] fine,Band[] thirds,double? tail,double[][] decay,double reference,bool room,Evidence? measurement)
    {
        var usable=thirds.Where(b=>double.IsFinite(b.Db)).ToArray();
        int inside=usable.Count(b=>b.Excess<=1e-8);
        Band? worst=usable.Length>inside ? usable.MaxBy(b=>b.Excess) : null;
        double over=worst?.Excess??0;
        string grade=usable.Length!=thirds.Length ? "UNRATED" :
            inside==26 ? "STUDIO" :
            inside>=24 && over<=3 ? "EXCELLENT" :
            inside>=20 && over<=6 ? "GOOD" :
            inside>=13 && over<=10 ? "AVERAGE" : "POOR";
        // The four readings partition the same bands used for the grade.
        // A missing band prevents a clean bill for its region.
        Region Describe(string name,int first,int last)
        {
            var group=thirds[first..last];
            bool complete=group.All(b=>double.IsFinite(b.Db));
            var outside=group.Where(b=>b.Excess>1e-8).OrderByDescending(b=>b.Excess).ToArray();
            return new(name,centres[first],centres[last-1],complete,outside.Length>0?outside[0]:null);
        }
        Region[] regions=[Describe("BASS",0,6), Describe("LOW MIDS",6,11),
            Describe("MIDRANGE",11,17), Describe("TREBLE",17,centres.Length)];
        double extent=fine.Where(b=>double.IsFinite(b.Db)).Select(b=>Abs(b.Db)).DefaultIfEmpty().Max();
        return new SweepReport { Measurement=measurement, Fine=fine, Thirds=thirds, Regions=regions, Decay=decay, RoomTarget=room, Grade=grade, Valid=usable.Length,
            Inside=inside, Worst=worst, ReferenceDb=reference, BassTailDb=tail, Range=Max(12,6*Ceiling((extent+1)/6)) };
    }
}
