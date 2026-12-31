using System.Diagnostics;

namespace Cerberus.Ferrite;

public static class Probes
{
    private const int MaxProbes = 4096;
    public const int BucketCount = 13;

    private static readonly double[] BucketBoundsSeconds =
        { 0.0005, 0.001, 0.0025, 0.005, 0.01, 0.025, 0.05, 0.1, 0.25, 0.5, 1.0, 2.5 };

    private static readonly long[] BucketBoundsTicks = new long[BucketBoundsSeconds.Length];

    private const int SpikeCapacity = 256;

    private static readonly string?[] Names = new string?[MaxProbes];
    private static readonly long[] Counts = new long[MaxProbes];
    private static readonly long[] Ticks = new long[MaxProbes];
    private static readonly long[] Histograms = new long[MaxProbes * BucketCount];
    private static int _nextId = -1;

    private static readonly int[] SpikeIds = new int[SpikeCapacity];
    private static readonly long[] SpikeElapsed = new long[SpikeCapacity];
    private static readonly long[] SpikeUtcTicks = new long[SpikeCapacity];
    private static long _spikeWrites;
    private static long _spikeTotal;
    private static readonly long SpikeThresholdTicks;

    static Probes()
    {
        for (var i = 0; i < BucketBoundsSeconds.Length; i++)
            BucketBoundsTicks[i] = (long)(BucketBoundsSeconds[i] * Stopwatch.Frequency);
        var thresholdMs = 50.0;
        var env = Environment.GetEnvironmentVariable("CERBERUS_SPIKE_MS");
        if (!string.IsNullOrEmpty(env) && double.TryParse(env, out var parsed) && parsed > 0)
            thresholdMs = parsed;
        SpikeThresholdTicks = (long)(thresholdMs / 1000.0 * Stopwatch.Frequency);
    }

    public static double BucketUpperBoundSeconds(int index)
    {
        return index < BucketBoundsSeconds.Length ? BucketBoundsSeconds[index] : double.PositiveInfinity;
    }

    public static int Register(string name)
    {
        var id = Interlocked.Increment(ref _nextId);
        if (id >= MaxProbes)
            throw new InvalidOperationException("probe capacity exhausted");
        Names[id] = name;
        return id;
    }

    public static long Enter(int id, string name)
    {
        if ((uint)id < MaxProbes)
        {
            if (Names[id] == null)
                Names[id] = name;
            Interlocked.Increment(ref Counts[id]);
        }
        return Stopwatch.GetTimestamp();
    }

    public static void Exit(int id, long startTimestamp)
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

        if (elapsed >= SpikeThresholdTicks)
        {
            var slot = (int)(Interlocked.Increment(ref _spikeWrites) - 1) & (SpikeCapacity - 1);
            SpikeIds[slot] = id;
            SpikeElapsed[slot] = elapsed;
            SpikeUtcTicks[slot] = DateTime.UtcNow.Ticks;
            Interlocked.Increment(ref _spikeTotal);
        }
    }

    public static long SpikeTotal => Interlocked.Read(ref _spikeTotal);

    public static IEnumerable<(string Name, double DurationMs, DateTime AtUtc)> RecentSpikes(int max = 50)
    {
        var writes = Interlocked.Read(ref _spikeWrites);
        var available = (int)Math.Min(writes, SpikeCapacity);
        var results = new List<(string, double, DateTime)>();
        for (var i = 1; i <= available && results.Count < max; i++)
        {
            var slot = (int)((writes - i) & (SpikeCapacity - 1));
            var id = SpikeIds[slot];
            if ((uint)id >= MaxProbes || Names[id] is not { } name)
                continue;
            var elapsed = SpikeElapsed[slot];
            var utc = SpikeUtcTicks[slot];
            results.Add((name, elapsed / (double)Stopwatch.Frequency * 1000, new DateTime(utc, DateTimeKind.Utc)));
        }
        return results;
    }

    public static IEnumerable<(int Id, string Name, long Count, long TotalTicks)> All()
    {
        for (var i = 0; i < MaxProbes; i++)
        {
            if (Names[i] is { } name)
                yield return (i, name, Interlocked.Read(ref Counts[i]), Interlocked.Read(ref Ticks[i]));
        }
    }

    public static long HistogramCount(int id, int bucket)
    {
        return Interlocked.Read(ref Histograms[id * BucketCount + bucket]);
    }
}
