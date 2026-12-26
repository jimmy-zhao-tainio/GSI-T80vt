using System.Collections.Concurrent;
using System.Diagnostics;
using static System.Math;

namespace T80.Acoustics;

// A read-only cost probe. Never deposit sampled arrivals, populate a cache,
// change a boundary or submit a reduced horizon to the recording engine.
internal sealed record StudioEstimate(string Engine, string Status, double ElapsedMs,
    double? SearchMs, int Completed, int Total, double? RelativeError, string Detail)
{
    internal static StudioEstimate Run(StudioScene scene, string? directory, int budgetMs, CancellationToken token)
    {
        if (budgetMs is < 1 or > 600_000) throw new ArgumentOutOfRangeException(nameof(budgetMs), "Use 1-600000 ms");
        token.ThrowIfCancellationRequested();
        var clock = Stopwatch.StartNew();
        var field = scene.Field;
        var mic = scene.Mic;
        field.Check(mic);
        var box = field.World == null || StudioRecording.BoxFaces(field) != null;
        var axial = box ? null : AxialPaths.Create(field);
        string engine = box ? "box" : field.Curves != null ? "curved" : field.Diffracting ? "diffraction" :
                        axial != null ? "axial" : "general";
        double Now() => clock.Elapsed.TotalMilliseconds;
        if (directory != null && StudioCache.Verified(directory, StudioRecording.Specification(scene),
                                                       field.Sources.Length, field.Length))
            return new(engine, "cached", Now(), 0, 0, 0, null, "Verified transfer. No search required.");

        // Fast cases get an actual timing. Leave most of the budget for
        // sampling when the production search is likely to run for minutes.
        bool canSample = axial != null || engine == "general";
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(Max(1, (int)((canSample ? Min(350, budgetMs * .2) : budgetMs) - Now())));
            try
            {
                double started = Now();
                _ = new StudioRecording(scene, null, deadline.Token);
                double ms = Now() - started;
                return new(engine, "measured", Now(), ms, 1, 1, null, "Timed one complete transfer build. Result discarded.");
            }
            catch (OperationCanceledException) when (deadline.IsCancellationRequested)
            {
                token.ThrowIfCancellationRequested();
            }

            var receivers = mic.Left == mic.Right ? new[] { mic.Left } : new[] { mic.Left, mic.Right };
            if (canSample && Now() < budgetMs)
            {
                using var sampler = CancellationTokenSource.CreateLinkedTokenSource(token);
                sampler.CancelAfter(Max(1, (int)(budgetMs - Now())));
                var report = axial != null ? axial.Probe(receivers, clock, sampler.Token) :
                    General(field, receivers, clock, sampler.Token);
                token.ThrowIfCancellationRequested();
                return report;
            }
            return new(engine, "unknown", Now(), null, 0, 1, null, "Transfer still running at the probe deadline.");
        }
        catch (IOException ex)
        {
            token.ThrowIfCancellationRequested();
            return new(engine, "limit", Now(), null, 0, 0, null, ex.Message);
        }
    }

    internal static double? Scatter(IEnumerable<double> observations)
    {
        var samples = observations.ToArray();
        double mean = samples.Average();
        return samples.Length < 2 || mean <= 0 ? null :
            Sqrt(samples.Sum(v => (v - mean) * (v - mean)) / (samples.Length * (samples.Length - 1d))) / mean;
    }

    // At each depth keep a uniform reservoir of children from the sampled
    // parents. Multiply the next level's weight by the reciprocal inclusion
    // probability. Multiple survivors reduce sensitivity to one rare branch.
    // Count children with exactly the same pruning as ReceiverPaths.
    internal static StudioEstimate General(StudioField f, Metres[] receivers, Stopwatch clock, CancellationToken token)
    {
        var world = f.World!;
        var jobs = (from r in receivers from s in f.Sources where f.Duration > s.Delay
                    select (r, s, range: (f.Duration - s.Delay) * StudioField.C,
                        walls: world.Mirrors.Where(m => !m.Silent(f.Materials))
                            .Select(m => (m, back: Sqrt(m.Bounds.DistanceSquared(r)))).ToArray())).ToArray();
        if (jobs.Length == 0) return new("general", "measured", clock.Elapsed.TotalMilliseconds,
            0, 0, 0, null, "Every emission follows the horizon.");
        var rng = new Random(7241);
        var times = new List<double>();
        var nodes = new double[jobs.Length];
        const int rounds = 512;
        const int width = 32;
        List<SurfaceHit> hits = [];
        bool overflow = false;
        while (times.Count < rounds && !token.IsCancellationRequested)
        {
            double cost = 0;
            var visits = new double[jobs.Length];
            for (int j = 0; j < jobs.Length; j++)
            {
                var (receiver, src, range, active) = jobs[j];
                var level = new List<Beam> { new(src.Position) };
                var next = new List<Beam>(width);
                double weight = 1;
                while (level.Count > 0)
                {
                    if (token.IsCancellationRequested) goto done;
                    long start = Stopwatch.GetTimestamp();
                    visits[j] += weight * level.Count;
                    int children = 0;
                    foreach (var path in level)
                    {
                        var d = receiver - path.Image;
                        if (d.Dot(d) > (range + Beam.Pad) * (range + Beam.Pad)) continue;
                        hits.Clear();
                        if (d.Dot(d) <= range * range && path.Admits(receiver)) world.Trace(path, receiver, hits);
                        foreach (var (wall, back) in active)
                        {
                            if (PlanarWorld.ReceiverChild(path, wall, back, range, receiver) is not { } child) continue;
                            children++;
                            if (children <= width) next.Add(child);
                            else
                            {
                                int slot = rng.Next(children);
                                if (slot < width) next[slot] = child;
                            }
                        }
                    }
                    cost += weight * Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                    if (children > width) weight *= (double)children / width;
                    if (weight > 1e18) { overflow = true; goto done; }
                    (level, next) = (next, level);
                    next.Clear();
                }
            }
            for (int j = 0; j < jobs.Length; j++) nodes[j] += visits[j];
            times.Add(cost);
        }
    done:
        var elapsed = clock.Elapsed.TotalMilliseconds;
        if (overflow || times.Count < 16)
            return new("general", "unknown", elapsed, null, times.Count, rounds, null,
                overflow ? "Extreme branching. High risk of exceeding the per-pair visit limit." : "Too few complete rounds.");
        double? scatter = Scatter(times);
        double peak = nodes.Max() / times.Count;
        if (peak > PlanarWorld.ReceiverLimit)
            return new("general", "unknown", elapsed, null, times.Count, rounds, scatter,
                $"Projected visits exceed {PlanarWorld.ReceiverLimit} per source/capsule. Completion uncertain.");
        if (scatter is not < .35)
            return new("general", "unknown", elapsed, null, times.Count, rounds, scatter, "Tree samples vary too widely.");
        return new("general", "estimated", elapsed, times.Average(), times.Count, rounds, scatter,
            "Search only. Sampled trees per source and capsule. Rare branches may dominate.");
    }
}

internal sealed partial class AxialPaths
{
    internal StudioEstimate Probe(Metres[] receivers, Stopwatch clock, CancellationToken token)
    {
        // Subdivide long searches only in the probe. More sectors improve
        // coverage in a short pilot but add work along subdivision edges.
        int grid = Divisions >= 16 ? Divisions * 4 : Divisions;
        var parts = (from r in receivers from sector in Sectors(grid) select (r, sector)).ToArray();
        new Random(7241).Shuffle(parts);
        var times = new double[parts.Length];
        double setupMs = clock.Elapsed.TotalMilliseconds;
        var options = new ParallelOptions { CancellationToken = token, MaxDegreeOfParallelism = Workers };
        try
        {
            var order = Partitioner.Create(Enumerable.Range(0, parts.Length), EnumerablePartitionerOptions.NoBuffering);
            Parallel.ForEach(order, options, i =>
            {
                var job = parts[i];
                var work = new Traversal(this, job.r, token);
                long start = Stopwatch.GetTimestamp();
                work.Run(job.sector);
                times[i] = Max(.000001, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            });
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (AggregateException ex) when (ex.Flatten().InnerExceptions.All(e => e is IOException))
        {
            throw new IOException(ex.Flatten().InnerExceptions[0].Message, ex);
        }
        // Parallel work finishes out of order. Use the uninterrupted random
        // prefix. Ignoring gaps would preferentially count cheap sectors.
        int n = Array.FindIndex(times, x => x == 0);
        if (n < 0) n = times.Length;
        var elapsed = clock.Elapsed.TotalMilliseconds;
        if (n == times.Length)
            return new("axial", grid == Divisions ? "measured" : "estimated", elapsed, elapsed - setupMs, n, n, null,
                "Timed every probe sector. Excludes final path checks and impulse synthesis.");
        if (n < 8)
            return new("axial", "unknown", elapsed, null, n, times.Length, null,
                "Too few complete sectors. Increase the probe budget.");
        var sample = times.Take(n).ToArray();
        var error = StudioEstimate.Scatter(sample) * Sqrt((times.Length - n) / (times.Length - 1d));
        if (error is not < .50)
            return new("axial", "unknown", elapsed, null, n, times.Length, error,
                "Uneven sector costs. Increase the probe budget.");
        return new("axial", "estimated", elapsed, sample.Average() * times.Length / Workers,
            n, times.Length, error, "Pilot of sector search only. Uneven load and partition overhead affect timing.");
    }
}
