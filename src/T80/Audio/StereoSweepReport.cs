using static System.Math;

namespace T80.Audio;

// The same signal level drives each active channel on every pass.
// Undo both per-take offsets before comparing L, R and measured L+R.
internal sealed class StereoSweepReport
{
    internal SweepReport[] Channels { get; }
    internal double[][] Levels { get; }
    internal double[][] ThirdLevels { get; }
    internal double[] Interaction { get; }
    internal double[] ThirdInteraction { get; }
    internal sealed record Profile(double[][] Levels,double[] Interaction,double Range);
    internal Profile[] Profiles { get; }
    internal double Range { get; }
    internal double ReferenceDb { get; }
    internal enum Finding { Incomplete,Adds,Mixed,Loss,SharedDip,LeftDip,RightDip,CheckLevels }
    internal readonly record struct Reading(Finding Kind,int Index);
    internal Reading[] Readings { get; }

    internal bool CombinedOnly=>Channels.Length==1;
    internal StereoSweepReport WithTarget(bool room)=>Channels[0].RoomTarget==room ? this :
        CombinedOnly ? new(Channels[0].WithTarget(room)) :
            new(Channels[0].WithTarget(room),Channels[1].WithTarget(room),Channels[2]);

    internal StereoSweepReport(SweepReport both) : this([both]) { }
    internal StereoSweepReport(SweepReport left,SweepReport right,SweepReport both) : this([left,right,both]) { }

    private StereoSweepReport(SweepReport[] channels)
    {
        Channels = channels;
        var left=channels[0];
        double reference = ReferenceDb = CombinedOnly?left.ReferenceDb:(left.ReferenceDb+channels[1].ReferenceDb)/2;
        Levels = Align(r => r.Fine);
        ThirdLevels = Align(r => r.Thirds);
        Interaction = Compare(Levels);
        ThirdInteraction = Compare(ThirdLevels);
        Readings=CombinedOnly ? [] : left.Regions.Select(Describe).ToArray();
        double extent = Levels.SelectMany(a => a).Where(double.IsFinite).Select(Abs).DefaultIfEmpty().Max();
        Range = Max(12, 6 * Ceiling((extent + 1) / 6));

        var original=new Profile(Levels,Interaction,Range);
        Profiles=Channels.All(c=>c.Measurement!=null) ?
            Enumerable.Range(0,5).Select(mode=>
            {
                if (mode==2) return original;
                var curves=Channels.Select(c=>
                {
                    var take=c.Measurement!;
                    return take.Curves[mode].Select(db=>db+take.MedianDb-reference).ToArray();
                }).ToArray();
                double peak=curves.SelectMany(row=>row).Where(double.IsFinite).Select(Abs).DefaultIfEmpty().Max();
                return new Profile(curves,Compare(curves),Max(Range,6*Ceiling((peak+1)/6)));
            }).ToArray() : [original];

        double[][] Align(Func<SweepReport, SweepReport.Band[]> read)
        {
            var axis = read(left);
            return Channels.Select(channel =>
            {
                var bands = read(channel);
                if (bands.Length != axis.Length || bands.Where((b, i) => b.Hz != axis[i].Hz).Any())
                    throw new IOException("Sweep frequencies changed between passes");
                double offset = channel.ReferenceDb - reference;
                return bands.Select(b => b.Db + offset).ToArray();
            }).ToArray();
        }
    }

    // Do not call a depression common to both speakers a stereo loss.
    // Read the same third-octave bands as the channel reports.
    private Reading Describe(SweepReport.Region region)
    {
        var l=Channels[0].Thirds;
        var r=Channels[1].Thirds;
        var bands=Enumerable.Range(0,l.Length).Where(i=>l[i].Hz>=region.Low && l[i].Hz<=region.High).ToArray();
        var valid=bands.Where(i=>double.IsFinite(ThirdInteraction[i])).ToArray();
        if (valid.Length==0) return new(Finding.Incomplete,-1);
        int strongest=valid.MaxBy(i=>ThirdInteraction[i]);
        // Even two identical coherent signals add only 3.01 dB above
        // their power sum. Allow half a dB for repeatability.
        if (ThirdInteraction[strongest]>10*Log10(2)+.5) return new(Finding.CheckLevels,strongest);
        int weakest=valid.MinBy(i=>ThirdInteraction[i]);
        if (ThirdInteraction[weakest]<=-3) return new(Finding.Loss,weakest);

        static double Dip(SweepReport.Band b)=>SweepReport.Lower(b.Hz)+b.Target-b.Db;
        int common=valid.MaxBy(i=>Min(Dip(l[i]),Dip(r[i])));
        if (Min(Dip(l[common]),Dip(r[common]))>1e-8) return new(Finding.SharedDip,common);
        int single=valid.MaxBy(i=>Max(Dip(l[i]),Dip(r[i])));
        if (Max(Dip(l[single]),Dip(r[single]))>1e-8)
            return new(Dip(l[single])>Dip(r[single])?Finding.LeftDip:Finding.RightDip,single);
        if (valid.Length<bands.Length) return new(Finding.Incomplete,-1);
        return new(ThirdInteraction[weakest]>=0?Finding.Adds:Finding.Mixed,weakest);
    }

    // Interaction is measured combined power relative to the incoherent
    // sum of the two individual powers. The common reference cancels.
    private static double[] Compare(double[][] levels)
    {
        if (levels.Length==1) return [];
        double[] result = new double[levels[0].Length];
        for (int i = 0; i < result.Length; i++)
        {
            double l = levels[0][i], r = levels[1][i], both = levels[2][i];
            if (!double.IsFinite(l) || !double.IsFinite(r) || !double.IsFinite(both))
            {
                result[i] = double.NaN;
                continue;
            }
            double sum = Max(l, r) + 10 * Log10(1 + Pow(10, -Abs(l - r) / 10));
            result[i] = both - sum;
        }
        return result;
    }
}
