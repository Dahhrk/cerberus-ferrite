using Mono.Cecil;
using Mono.Cecil.Cil;

namespace Cerberus.Ferrite.Tools;

public static class IlDump
{
    public static void Dump(string assemblyPath, string typeName, string methodName)
    {
        var assembly = AssemblyDefinition.ReadAssembly(assemblyPath);
        foreach (var module in assembly.Modules)
        {
            foreach (var type in module.Types)
            {
                if (type.Name != typeName)
                    continue;
                foreach (var method in type.Methods)
                {
                    if (method.Name != methodName || !method.HasBody)
                        continue;
                    Console.WriteLine("== " + type.Name + "." + method.Name + " ==");
                    var regions = method.Body.ExceptionHandlers
                        .Select(h => h.TryStart + ".." + h.HandlerEnd + " " + h.HandlerType)
                        .ToList();
                    foreach (var instr in method.Body.Instructions)
                    {
                        var marks = "";
                        foreach (var h in method.Body.ExceptionHandlers)
                        {
                            if (h.TryStart == instr) marks += " [TRY-START]";
                            if (h.TryEnd == instr) marks += " [TRY-END]";
                            if (h.HandlerStart == instr) marks += " [HANDLER-START]";
                            if (h.HandlerEnd == instr) marks += " [HANDLER-END]";
                            if (h.FilterStart == instr) marks += " [FILTER-START]";
                        }
                        Console.WriteLine(instr + marks);
                    }
                    Console.WriteLine("regions: " + regions.Count);
                    return;
                }
            }
        }
        Console.WriteLine("method not found");
    }
}
