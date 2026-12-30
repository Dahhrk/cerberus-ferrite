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
        context.PatchAssembly("Assembly-CSharp", PatchGameAssembly, "cerberus-probes-v5");
        MetricsServer.Start(context);
    }

    private static void PatchGameAssembly(AssemblyDefinition assembly)
    {
        var woven = 0;
        foreach (var type in assembly.MainModule.Types.SelectMany(AllTypes))
        {
            if (!IsTargetType(type))
                continue;
            foreach (var method in type.Methods)
            {
                if (!method.HasBody || method.IsConstructor)
                    continue;
                if (!IsTargetMethod(type, method))
                    continue;

                var probeName = ProbeName(type, method);
                var id = Probes.Register(probeName);
                if (WeaveTimingProbe(assembly.MainModule, method, id, probeName))
                {
                    woven++;
                    AgentState.Context?.Log("woven timing probe into " + probeName);
                }
            }
        }
        AgentState.Context?.Log("patch complete: " + woven + " timing probes woven");
    }

    private static IEnumerable<TypeDefinition> AllTypes(TypeDefinition type)
    {
        yield return type;
        foreach (var nested in type.NestedTypes)
        {
            foreach (var t in AllTypes(nested))
                yield return t;
        }
    }

    private static bool IsTargetType(TypeDefinition type)
    {
        if (type.Name is "ServerMgr" or "Bootstrap" or "SaveRestore" or "BaseEntity")
            return true;
        return type.IsNested && type.DeclaringType?.Name == "SaveRestore";
    }

    private static bool IsTargetMethod(TypeDefinition type, MethodDefinition method)
    {
        if (type.IsNested && type.DeclaringType?.Name == "SaveRestore")
            return method.Name == "MoveNext";
        return type.Name switch
        {
            "ServerMgr" => true,
            "Bootstrap" => method.Name is "Init_Tier0" or "StartServer",
            "SaveRestore" => method.Name is "Save" or "Load" or "SaveToStream",
            "BaseEntity" => method.Name is "Spawn" or "DoServerDestroy" or "ServerInit" or "SpawnAsMapEntity",
            _ => false,
        };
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
