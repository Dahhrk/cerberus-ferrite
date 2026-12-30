namespace Cerberus.Ferrite;

public static class Probes
{
    private const int MaxProbes = 4096;
    private static readonly string?[] Names = new string?[MaxProbes];
    private static readonly long[] Counts = new long[MaxProbes];
    private static int _nextId = -1;

    public static int Register(string name)
    {
        var id = Interlocked.Increment(ref _nextId);
        if (id >= MaxProbes)
            throw new InvalidOperationException("probe capacity exhausted");
        Names[id] = name;
        return id;
    }

    public static void Hit(int id)
    {
        if ((uint)id < MaxProbes)
            Interlocked.Increment(ref Counts[id]);
    }

    public static IEnumerable<(int Id, string Name, long Count)> All()
    {
        var max = Math.Min(_nextId + 1, MaxProbes);
        for (var i = 0; i < max; i++)
        {
            if (Names[i] is { } name)
                yield return (i, name, Interlocked.Read(ref Counts[i]));
        }
    }
}
