using System.Reflection;

namespace Cerberus.Ferrite;

internal static class GameState
{
    private static FieldInfo? _activePlayers;
    private static FieldInfo? _saveList;
    private static bool _resolved;

    public static (int? Players, int? Entities) Read()
    {
        if (!_resolved)
            Resolve();
        return (ReadCount(_activePlayers), ReadCount(_saveList));
    }

    private static void Resolve()
    {
        try
        {
            var gameAssembly = AppDomain.CurrentDomain.GetAssemblies()
                .FirstOrDefault(a => a.GetName().Name == "Assembly-CSharp");
            if (gameAssembly == null)
                return;

            var basePlayer = gameAssembly.GetType("BasePlayer");
            var baseEntity = gameAssembly.GetType("BaseEntity");
            _activePlayers = basePlayer?.GetField("activePlayerList", BindingFlags.Public | BindingFlags.Static);
            _saveList = baseEntity?.GetField("saveList", BindingFlags.Public | BindingFlags.Static);
            _resolved = _activePlayers != null || _saveList != null;
            AgentState.Context?.Log("game state resolved: players=" + (_activePlayers != null) + " entities=" + (_saveList != null));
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
}
