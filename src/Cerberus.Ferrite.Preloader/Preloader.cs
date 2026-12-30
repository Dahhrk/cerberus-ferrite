using Ferrite.Mods;
using Mono.Cecil;
using Mono.Cecil.Cil;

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
        context.PatchAssembly("Assembly-CSharp", PatchGameAssembly, "cerberus-probes-v1");
        MetricsServer.Start(context);
    }

    private static void PatchGameAssembly(AssemblyDefinition assembly)
    {
        var woven = 0;
        foreach (var type in assembly.MainModule.Types)
        {
            if (type.Name is not ("ServerMgr" or "Bootstrap"))
                continue;
            foreach (var method in type.Methods)
            {
                if (!method.HasBody || method.IsConstructor)
                    continue;
                if (type.Name == "ServerMgr" && method.Name is not ("Initialize" or "Update" or "FrameUpdate" or "Tick" or "FixedUpdate" or "LateUpdate"))
                    continue;
                if (type.Name == "Bootstrap" && method.Name is not ("Init_Tier0" or "StartServer"))
                    continue;

                var id = Probes.Register(type.Name + "." + method.Name);
                WeaveEntryProbe(assembly.MainModule, method, id);
                woven++;
                AgentState.Context?.Log("woven probe into " + type.Name + "." + method.Name);
            }
        }
        AgentState.Context?.Log("patch complete: " + woven + " probes woven");
    }

    private static void WeaveEntryProbe(ModuleDefinition module, MethodDefinition method, int probeId)
    {
        var hitMethod = typeof(Probes).GetMethod(nameof(Probes.Hit))!;
        var hitRef = module.ImportReference(hitMethod);
        var il = method.Body.GetILProcessor();
        var first = method.Body.Instructions[0];
        il.InsertBefore(first, il.Create(OpCodes.Ldc_I4, probeId));
        il.InsertBefore(first, il.Create(OpCodes.Call, hitRef));
    }
}

internal static class AgentState
{
    public static PreloadContext? Context;
    public static volatile bool GameStarted;
    public static readonly DateTime StartedUtc = DateTime.UtcNow;
}
