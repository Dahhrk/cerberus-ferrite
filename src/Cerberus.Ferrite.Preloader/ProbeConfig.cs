namespace Cerberus.Ferrite;

internal sealed class TargetRule
{
    public bool All;
    public readonly HashSet<string> Methods = new(StringComparer.Ordinal);

    public bool Matches(string methodName)
    {
        return All || Methods.Contains(methodName);
    }
}

internal static class ProbeConfig
{
    private static readonly (string Type, string Method)[] Defaults =
    {
        ("ServerMgr", "*"),
        ("Bootstrap", "Init_Tier0"),
        ("Bootstrap", "StartServer"),
        ("SaveRestore", "Save"),
        ("SaveRestore", "Load"),
        ("SaveRestore", "SaveToStream"),
        ("SaveRestore", "DoAutomatedSave"),
        ("SaveRestore", "ProcessStreamRequests"),
        ("SaveRestore", "SaveRegularly"),
        ("SaveRestore", "WarmUpEntityCaches"),
        ("BaseEntity", "Spawn"),
        ("BaseEntity", "DoServerDestroy"),
        ("BaseEntity", "ServerInit"),
        ("BaseEntity", "SpawnAsMapEntity"),
    };

    public static byte[]? RawBytes { get; private set; }

    private static Dictionary<string, TargetRule>? _cached;

    public static Dictionary<string, TargetRule> Load()
    {
        if (_cached != null)
            return _cached;
        var lines = ResolveLines();
        var rules = new Dictionary<string, TargetRule>(StringComparer.Ordinal);
        foreach (var (typeName, methodName) in lines)
        {
            if (!rules.TryGetValue(typeName, out var rule))
            {
                rule = new TargetRule();
                rules[typeName] = rule;
            }
            if (methodName == "*")
                rule.All = true;
            else
                rule.Methods.Add(methodName);
        }
        AgentState.Context?.Log("probe targets: " + rules.Count + " types" + (RawBytes != null ? " (from config file)" : " (built-in defaults)"));
        _cached = rules;
        return rules;
    }

    private static IEnumerable<(string Type, string Method)> ResolveLines()
    {
        var path = FindConfigFile();
        if (path == null)
            return Defaults;
        try
        {
            RawBytes = File.ReadAllBytes(path);
            var parsed = new List<(string, string)>();
            foreach (var raw in File.ReadAllLines(path))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith('#'))
                    continue;
                var split = line.Split(':', 2);
                if (split.Length != 2 || split[0].Trim().Length == 0 || split[1].Trim().Length == 0)
                {
                    AgentState.Context?.LogError("cerberus-probes.txt: ignoring malformed line: " + line);
                    continue;
                }
                parsed.Add((split[0].Trim(), split[1].Trim()));
            }
            AgentState.Context?.Log("probe config loaded from " + path + ": " + parsed.Count + " rules");
            return parsed.Count > 0 ? parsed : Defaults;
        }
        catch (Exception ex)
        {
            AgentState.Context?.LogError("probe config read failed: " + ex.Message);
            return Defaults;
        }
    }

    private static string? FindConfigFile()
    {
        var env = Environment.GetEnvironmentVariable("CERBERUS_PROBES_FILE");
        if (!string.IsNullOrEmpty(env) && File.Exists(env))
            return env;
        if (File.Exists("cerberus-probes.txt"))
            return Path.GetFullPath("cerberus-probes.txt");
        var inPreload = Path.Combine("preload", "cerberus-probes.txt");
        if (File.Exists(inPreload))
            return Path.GetFullPath(inPreload);
        return null;
    }
}
