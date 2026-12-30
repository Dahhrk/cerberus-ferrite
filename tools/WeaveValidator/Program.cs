using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;

var patchedPath = args.Length > 0 ? args[0] : null;
if (args.Length >= 4 && args[0] == "ildump")
{
    Cerberus.Ferrite.Tools.IlDump.Dump(args[1], args[2], args[3]);
    return 0;
}
if (patchedPath == null || !File.Exists(patchedPath))
{
    Console.WriteLine("usage: WeaveValidator <patched-assembly-path> [type-filter]");
    Console.WriteLine("       WeaveValidator ildump <assembly> <type> <method>");
    return 2;
}

var serverBin = @"C:\rust-ferrite\bin";
var preloadFolder = @"C:\rust-ferrite\preload";
var typeFilter = args.Length > 1 ? args[1] : "ServerMgr";

var alc = new AssemblyLoadContext("validation", isCollectible: false);
alc.Resolving += (_, name) =>
{
    foreach (var dir in new[] { serverBin, preloadFolder, Path.GetDirectoryName(patchedPath)! })
    {
        var candidate = Path.Combine(dir, name.Name + ".dll");
        if (File.Exists(candidate))
            return alc.LoadFromAssemblyPath(candidate);
    }
    return null;
};

Assembly assembly;
try
{
    assembly = alc.LoadFromAssemblyPath(patchedPath);
    Console.WriteLine("loaded " + assembly.FullName);
}
catch (Exception ex)
{
    Console.WriteLine("LOAD FAILED: " + ex.Message);
    return 1;
}

var failures = 0;
var checkedCount = 0;
var skipped = 0;

foreach (var type in assembly.GetTypes())
{
    if (!type.Name.Contains(typeFilter, StringComparison.Ordinal))
        continue;
    foreach (var method in type.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
    {
        if (method.IsAbstract || method.ContainsGenericParameters)
        {
            skipped++;
            continue;
        }
        checkedCount++;
        try
        {
            RuntimeHelpers.PrepareMethod(method.MethodHandle);
        }
        catch (Exception ex)
        {
            failures++;
            Console.WriteLine("INVALID: " + type.Name + "." + method.Name + " -> " + ex.GetType().Name + ": " + ex.Message.Split('\n')[0]);
        }
    }
}

Console.WriteLine("checked " + checkedCount + ", skipped " + skipped + ", invalid " + failures);
return failures > 0 ? 1 : 0;
