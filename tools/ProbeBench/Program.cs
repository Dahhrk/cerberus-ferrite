using System.Diagnostics;

namespace ProbeBench;

internal static class Program
{
    private const int MaxProbes = 4096;
    private const int BucketCount = 13;
    private static readonly long[] Counts = new long[MaxProbes];
    private static readonly long[] Ticks = new long[MaxProbes];
    private static readonly long[] Histograms = new long[MaxProbes * BucketCount];
    private static readonly long[] BucketBoundsTicks = new long[12];

    static Program()
    {
        double[] bounds = { 0.0005, 0.001, 0.0025, 0.005, 0.01, 0.025, 0.05, 0.1, 0.25, 0.5, 1.0, 2.5 };
        for (var i = 0; i < bounds.Length; i++)
            BucketBoundsTicks[i] = (long)(bounds[i] * Stopwatch.Frequency);
    }

    private static long Enter(int id)
    {
        if ((uint)id < MaxProbes)
            Interlocked.Increment(ref Counts[id]);
        return Stopwatch.GetTimestamp();
    }

    private static void Exit(int id, long startTimestamp)
    {
        if ((uint)id >= MaxProbes)
            return;
        var elapsed = Stopwatch.GetTimestamp() - startTimestamp;
        Interlocked.Add(ref Ticks[id], elapsed);
        var bucket = BucketCount - 1;
        for (var i = 0; i < BucketBoundsTicks.Length; i++)
        {
            if (elapsed <= BucketBoundsTicks[i])
            {
                bucket = i;
                break;
            }
        }
        Interlocked.Increment(ref Histograms[id * BucketCount + bucket]);
    }

    private static int Main(string[] args)
    {
        var iterations = args.Length > 0 ? long.Parse(args[0]) : 20_000_000;

        RunSingle(iterations, probeId: 0, label: "single-thread, single probe");
        RunSingle(iterations, spread: true, label: "single-thread, rotating across 64 probes");

        foreach (var threads in new[] { 2, 4, 8 })
        {
            RunParallel(iterations / threads, threads, sharedProbe: true);
            RunParallel(iterations / threads, threads, sharedProbe: false);
        }
        return 0;
    }

    private static void RunSingle(long iterations, int probeId = 0, bool spread = false, string label = "")
    {
        for (var i = 0; i < 100_000; i++)
        {
            var w = Enter(0);
            Exit(0, w);
        }

        var sw = Stopwatch.StartNew();
        for (long i = 0; i < iterations; i++)
        {
            var id = spread ? (int)(i % 64) : probeId;
            var start = Enter(id);
            Exit(id, start);
        }
        sw.Stop();
        var nsPerPair = sw.Elapsed.TotalMilliseconds * 1_000_000 / iterations;
        Console.WriteLine((label.Length > 0 ? label : "single-thread") + ": " + nsPerPair.ToString("F1") + " ns per Enter/Exit pair (" + iterations.ToString("N0") + " pairs)");
    }

    private static void RunParallel(long iterationsPerThread, int threads, bool sharedProbe)
    {
        var sw = Stopwatch.StartNew();
        var workers = new Thread[threads];
        for (var t = 0; t < threads; t++)
        {
            var threadId = t;
            workers[t] = new Thread(() =>
            {
                var id = sharedProbe ? 0 : threadId % MaxProbes;
                for (long i = 0; i < iterationsPerThread; i++)
                {
                    var start = Enter(id);
                    Exit(id, start);
                }
            });
            workers[t].Start();
        }
        foreach (var worker in workers)
            worker.Join();
        sw.Stop();
        var total = iterationsPerThread * threads;
        var nsPerPair = sw.Elapsed.TotalMilliseconds * 1_000_000 / total;
        var mode = sharedProbe ? "shared probe (cache-line contention)" : "per-thread probe (no contention)";
        Console.WriteLine(threads + " threads, " + mode + ": " + nsPerPair.ToString("F1") + " ns per pair");
    }
}
