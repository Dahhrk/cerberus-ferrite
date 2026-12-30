using System.Reflection;

namespace Cerberus.Ferrite;

internal static class GameState
{
    public readonly struct Snapshot
    {
        public int? Players { get; init; }
        public int? Entities { get; init; }
        public int? Sleepers { get; init; }
        public long? Deaths { get; init; }
        public long? Spawns { get; init; }
        public long? PositionChanges { get; init; }
        public int? CollidersDisabled { get; init; }
        public int? BehavioursDisabled { get; init; }
        public IReadOnlyDictionary<string, int>? EntitiesByType { get; init; }
    }

    private static FieldInfo? _activePlayers;
    private static FieldInfo? _sleepingPlayers;
    private static FieldInfo? _saveList;
    private static FieldInfo? _deaths;
    private static FieldInfo? _spawns;
    private static FieldInfo? _positionChanges;
    private static FieldInfo? _collidersDisabled;
    private static FieldInfo? _behavioursDisabled;
    private static bool _resolved;

    public static Snapshot Read()
    {
        if (!_resolved)
            Resolve();
        return new Snapshot
        {
            Players = ReadCount(_activePlayers),
            Entities = ReadCount(_saveList),
            Sleepers = ReadCount(_sleepingPlayers),
            Deaths = ReadLong(_deaths),
            Spawns = ReadLong(_spawns),
            PositionChanges = ReadLong(_positionChanges),
            CollidersDisabled = ReadInt(_collidersDisabled),
            BehavioursDisabled = ReadInt(_behavioursDisabled),
            EntitiesByType = ReadEntitiesByType(),
        };
    }

    private static IReadOnlyDictionary<string, int>? ReadEntitiesByType()
    {
        if (_saveList == null)
            return null;
        try
        {
            var collection = _saveList.GetValue(null);
            if (collection is not System.Collections.IEnumerable enumerable)
                return null;
            var counts = new Dictionary<string, int>(256);
            foreach (var entity in enumerable)
            {
                if (entity == null)
                    continue;
                var name = entity.GetType().Name;
                counts.TryGetValue(name, out var current);
                counts[name] = current + 1;
            }
            return counts;
        }
        catch
        {
            return null;
        }
    }

    private static void Resolve()
    {
        try
        {
            var gameAssembly = AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(a => a.GetName().Name == "Assembly-CSharp");
            if (gameAssembly == null)
                return;

            const BindingFlags statics = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
            var basePlayer = gameAssembly.GetType("BasePlayer");
            var baseEntity = gameAssembly.GetType("BaseEntity");
            var serverPerformance = gameAssembly.GetType("ServerPerformance");
            var networkSleep = gameAssembly.GetType("NetworkSleep");
            _activePlayers = basePlayer?.GetField("activePlayerList", statics);
            _sleepingPlayers = basePlayer?.GetField("sleepingPlayerList", statics);
            _saveList = baseEntity?.GetField("saveList", statics);
            _deaths = serverPerformance?.GetField("deaths", statics);
            _spawns = serverPerformance?.GetField("spawns", statics);
            _positionChanges = serverPerformance?.GetField("position_changes", statics);
            _collidersDisabled = networkSleep?.GetField("totalCollidersDisabled", statics);
            _behavioursDisabled = networkSleep?.GetField("totalBehavioursDisabled", statics);
            _resolved = _activePlayers != null || _saveList != null;
            AgentState.Context?.Log("game state resolved: players=" + (_activePlayers != null)
                + " entities=" + (_saveList != null)
                + " sleepers=" + (_sleepingPlayers != null)
                + " perf_counters=" + (_deaths != null)
                + " network_sleep=" + (_collidersDisabled != null));
        }
        catch (Exception ex)
        {
            AgentState.Context?.LogError("game state resolution failed: " + ex.Message);
        }
    }

    private static int? ReadCount(FieldInfo? field)
    {
        if (field == null)
            return null;
        try
        {
            var collection = field.GetValue(null);
            if (collection == null)
                return null;
            var countProp = collection.GetType().GetProperty("Count");
            return countProp?.GetValue(collection) as int?;
        }
        catch
        {
            return null;
        }
    }

    private static int? ReadInt(FieldInfo? field)
    {
        try
        {
            if (field?.GetValue(null) is int value)
                return value;
        }
        catch
        {
        }
        return null;
    }

    private static long? ReadLong(FieldInfo? field)
    {
        try
        {
            var value = field?.GetValue(null);
            if (value is ulong u)
                return (long)u;
            if (value is long l)
                return l;
            if (value is int i)
                return i;
        }
        catch
        {
        }
        return null;
    }
}
