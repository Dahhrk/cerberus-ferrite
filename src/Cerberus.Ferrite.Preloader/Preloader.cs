using Ferrite.Mods;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

[assembly: Preloader(typeof(Cerberus.Ferrite.AgentPreloader))]

namespace Cerberus.Ferrite;

public sealed class AgentPreloader : IPreloader
{
    public void Preload(PreloadContext context)
    {
        AgentState.Context = context;
        context.Log("cerberus-ferrite alive, build " + context.Build);
        context.GameStarting += () =>
        {
            AgentState.GameStarted = true;
            context.Log("game starting");
        };
        context.BeforeSceneLoad += () => context.Log("before scene load");
        ProbeConfig.Load();
        var cacheKey = "cerberus-probes-v6";
        var configBytes = ProbeConfig.RawBytes;
        if (configBytes != null)
        {
            var hash = System.Security.Cryptography.SHA256.HashData(configBytes);
            cacheKey += "-" + Convert.ToHexString(hash)[..12].ToLowerInvariant();
        }
        context.PatchAssembly("Assembly-CSharp", PatchGameAssembly, cacheKey);
        MetricsServer.Start(context);
    }

    private static void PatchGameAssembly(AssemblyDefinition assembly)
    {
        var rules = ProbeConfig.Load();
        var woven = 0;
        foreach (var type in assembly.MainModule.Types)
        {
            if (!rules.TryGetValue(type.Name, out var rule))
                continue;
            foreach (var method in type.Methods)
            {
                if (!method.HasBody || method.IsConstructor)
                    continue;
                if (!rule.Matches(method.Name))
                    continue;
                woven += WeaveOne(assembly, type, method);
            }
            foreach (var nested in type.NestedTypes)
            {
                var owner = StateMachineOwner(nested.Name);
                if (owner == null || !rule.Matches(owner))
                    continue;
                foreach (var method in nested.Methods)
                {
                    if (method.Name != "MoveNext" || !method.HasBody)
                        continue;
                    woven += WeaveOne(assembly, nested, method);
                }
            }
        }
        AgentState.Context?.Log("patch complete: " + woven + " timing probes woven");
    }

    private static int WeaveOne(AssemblyDefinition assembly, TypeDefinition type, MethodDefinition method)
    {
        var probeName = ProbeName(type, method);
        var id = Probes.Register(probeName);
        if (WeaveTimingProbe(assembly.MainModule, method, id, probeName))
        {
            AgentState.Context?.Log("woven timing probe into " + probeName);
            return 1;
        }
        return 0;
    }

    private static string? StateMachineOwner(string nestedName)
    {
        if (!nestedName.StartsWith('<'))
            return null;
        var close = nestedName.IndexOf('>');
        if (close <= 1 || !nestedName.Contains("d__"))
            return null;
        return nestedName[1..close];
    }

    private static string ProbeName(TypeDefinition type, MethodDefinition method)
    {
        if (type.IsNested && type.DeclaringType != null)
            return type.DeclaringType.Name + "." + type.Name + "." + method.Name;
        return type.Name + "." + method.Name;
    }

    private static bool WeaveTimingProbe(ModuleDefinition module, MethodDefinition method, int probeId, string probeName)
    {
        try
        {
            method.Body.SimplifyMacros();
            var enterRef = module.ImportReference(typeof(Probes).GetMethod(nameof(Probes.Enter))!);
            var exitRef = module.ImportReference(typeof(Probes).GetMethod(nameof(Probes.Exit))!);

            var timestampLocal = new VariableDefinition(module.TypeSystem.Int64);
            method.Body.Variables.Add(timestampLocal);
            method.Body.InitLocals = true;

            var il = method.Body.GetILProcessor();
            var first = method.Body.Instructions[0];
            il.InsertBefore(first, il.Create(OpCodes.Ldc_I4, probeId));
            il.InsertBefore(first, il.Create(OpCodes.Ldstr, probeName));
            il.InsertBefore(first, il.Create(OpCodes.Call, enterRef));
            il.InsertBefore(first, il.Create(OpCodes.Stloc, timestampLocal));

            var rets = method.Body.Instructions.Where(i => i.OpCode == OpCodes.Ret).ToList();
            foreach (var ret in rets)
            {
                var probeStart = il.Create(OpCodes.Ldc_I4, probeId);
                il.InsertBefore(ret, probeStart);
                il.InsertBefore(ret, il.Create(OpCodes.Ldloc, timestampLocal));
                il.InsertBefore(ret, il.Create(OpCodes.Call, exitRef));
                RetargetReferences(method, ret, probeStart);
            }
            return rets.Count > 0;
        }
        catch (Exception ex)
        {
            AgentState.Context?.LogError("failed to weave " + method.FullName + ": " + ex.Message);
            return false;
        }
    }

    private static void RetargetReferences(MethodDefinition method, Instruction original, Instruction replacement)
    {
        foreach (var instr in method.Body.Instructions)
        {
            if (instr.Operand == original)
                instr.Operand = replacement;
            else if (instr.Operand is Instruction[] targets)
            {
                for (var i = 0; i < targets.Length; i++)
                {
                    if (targets[i] == original)
                        targets[i] = replacement;
                }
            }
        }
        foreach (var handler in method.Body.ExceptionHandlers)
        {
            if (handler.TryStart == original) handler.TryStart = replacement;
            if (handler.TryEnd == original) handler.TryEnd = replacement;
            if (handler.HandlerStart == original) handler.HandlerStart = replacement;
            if (handler.HandlerEnd == original) handler.HandlerEnd = replacement;
            if (handler.FilterStart == original) handler.FilterStart = replacement;
        }
    }
}

internal static class AgentState
{
    public static PreloadContext? Context;
    public static volatile bool GameStarted;
    public static readonly DateTime StartedUtc = DateTime.UtcNow;
}
