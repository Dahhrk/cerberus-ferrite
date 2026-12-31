using System.Security.Cryptography;
using System.Text;
using Mono.Cecil;

if (args.Length < 2)
{
    Console.WriteLine("usage: BuildDiff <old.dll> <new.dll> [--check Type:Method,Type2:Method2] [--verbose]");
    Console.WriteLine("compares two builds of a managed assembly, reports what breaks weavers and mods");
    return 1;
}

var oldAsm = AssemblyDefinition.ReadAssembly(args[0]);
var newAsm = AssemblyDefinition.ReadAssembly(args[1]);
var verbose = args.Contains("--verbose");
var checkArg = args.SkipWhile(a => a != "--check").Skip(1).FirstOrDefault();

var oldTypes = AllTypes(oldAsm).ToDictionary(t => t.FullName, t => t);
var newTypes = AllTypes(newAsm).ToDictionary(t => t.FullName, t => t);

var removedTypes = oldTypes.Keys.Except(newTypes.Keys).OrderBy(x => x).ToList();
var addedTypes = newTypes.Keys.Except(oldTypes.Keys).OrderBy(x => x).ToList();

Console.WriteLine($"types: {oldTypes.Count} old, {newTypes.Count} new, {removedTypes.Count} removed, {addedTypes.Count} added");

var methodsRemoved = new List<string>();
var methodsAdded = new List<string>();
var methodsSigChanged = new List<string>();
var methodsBodyChanged = new List<string>();

foreach (var typeName in oldTypes.Keys.Intersect(newTypes.Keys))
{
    var oldMethods = oldTypes[typeName].Methods.Where(m => m.HasBody || !m.IsAbstract).GroupBy(m => m.FullName).ToDictionary(g => g.Key, g => g.First());
    var newMethods = newTypes[typeName].Methods.Where(m => m.HasBody || !m.IsAbstract).GroupBy(m => m.FullName).ToDictionary(g => g.Key, g => g.First());

    foreach (var gone in oldMethods.Keys.Except(newMethods.Keys))
        methodsRemoved.Add(gone);
    foreach (var added in newMethods.Keys.Except(oldMethods.Keys))
    {
        var shortName = newMethods[added].Name;
        if (oldTypes[typeName].Methods.Any(m => m.Name == shortName))
            methodsSigChanged.Add(added + " (signature changed?)");
        else
            methodsAdded.Add(added);
    }
    foreach (var common in oldMethods.Keys.Intersect(newMethods.Keys))
    {
        if (!verbose)
            continue;
        var oldHash = BodyHash(oldMethods[common]);
        var newHash = BodyHash(newMethods[common]);
        if (oldHash != newHash)
            methodsBodyChanged.Add(common);
    }
}

Console.WriteLine($"methods: {methodsRemoved.Count} removed, {methodsAdded.Count} added, {methodsSigChanged.Count} possibly signature-changed" + (verbose ? $", {methodsBodyChanged.Count} body-changed" : " (pass --verbose for body comparison)"));

if (methodsRemoved.Count > 0)
{
    Console.WriteLine();
    Console.WriteLine("removed methods (breaks weavers targeting them):");
    foreach (var m in methodsRemoved.Take(40))
        Console.WriteLine("  - " + m);
    if (methodsRemoved.Count > 40)
        Console.WriteLine($"  ... and {methodsRemoved.Count - 40} more");
}

if (methodsSigChanged.Count > 0)
{
    Console.WriteLine();
    Console.WriteLine("possible signature changes:");
    foreach (var m in methodsSigChanged.Take(20))
        Console.WriteLine("  ~ " + m);
}

if (checkArg != null)
{
    Console.WriteLine();
    Console.WriteLine("probe target check against new assembly:");
    var missing = 0;
    foreach (var spec in checkArg.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
    {
        var parts = spec.Split(':', 2);
        if (parts.Length != 2)
        {
            Console.WriteLine($"  ? {spec} - malformed, want Type:Method");
            continue;
        }
        var typeMatch = newTypes.Values.FirstOrDefault(t => t.Name == parts[0] && !t.IsNested);
        if (typeMatch == null)
        {
            Console.WriteLine($"  MISSING type  {parts[0]}");
            missing++;
            continue;
        }
        if (parts[1] == "*")
        {
            Console.WriteLine($"  ok    {spec} ({typeMatch.Methods.Count(m => m.HasBody)} methods)");
            continue;
        }
        var direct = typeMatch.Methods.Any(m => m.Name == parts[1] && m.HasBody);
        var stateMachine = typeMatch.NestedTypes.Any(n => n.Name.StartsWith("<" + parts[1] + ">"));
        if (direct)
            Console.WriteLine($"  ok    {spec}" + (stateMachine ? " (+state machine)" : ""));
        else
        {
            Console.WriteLine($"  MISSING method  {spec}");
            missing++;
        }
    }
    Console.WriteLine(missing == 0 ? "all targets survive the update" : $"{missing} targets broken by the update");
    return missing == 0 ? 0 : 2;
}
return 0;

static IEnumerable<TypeDefinition> AllTypes(AssemblyDefinition asm)
{
    foreach (var type in asm.MainModule.Types)
    {
        foreach (var t in Flatten(type))
            yield return t;
    }
}

static IEnumerable<TypeDefinition> Flatten(TypeDefinition type)
{
    yield return type;
    foreach (var nested in type.NestedTypes)
    {
        foreach (var t in Flatten(nested))
            yield return t;
    }
}

static string BodyHash(MethodDefinition method)
{
    if (!method.HasBody)
        return "nobody";
    var sha = SHA256.Create();
    var stream = new MemoryStream();
    var writer = new BinaryWriter(stream);
    foreach (var instr in method.Body.Instructions)
    {
        writer.Write((short)instr.OpCode.Value);
        writer.Write(instr.Operand?.ToString() ?? "");
    }
    stream.Position = 0;
    return Convert.ToHexString(sha.ComputeHash(stream));
}
