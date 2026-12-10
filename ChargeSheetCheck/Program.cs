using System.Reflection;
using ChargeSheetCheck;

// Offline checks of Charge Sheet against the game it was built for (see ChargeSheetCheck.csproj). Exit code = the number of failures.
string gameDir = typeof(T).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "GameDir")?.Value ?? "";
Console.WriteLine($"game: {gameDir}");
AppDomain.CurrentDomain.AssemblyResolve += (_, e) => T.FromGame(gameDir, e.Name);

string mode = args.FirstOrDefault() ?? "all";
ChargeSheet.ChargeSheetMod.Trace = line => Console.WriteLine("  mod: " + line);
var parts = new (string Name, Action Run, bool Data)[]
{
    ("hooks", Checks.Hooks, false), ("settings", Checks.Settings, false), ("strings", Checks.StringsFile, false), ("mirror", Checks.Mirror, false),
    ("save", Checks.Save, false), ("words", Checks.WordsCover, true), ("crimes", Checks.Crimes, true), ("attacks", Checks.Attacks, true),
    ("lines", Checks.Lines, true), ("body", Checks.Body, true), ("relations", Checks.Relations, true), ("papers", Checks.Papers, true),
    ("window", Checks.Window, true), ("import", ImportCheck.Run, false), ("costs", Checks.Costs, true),
    ("perf", Perf.Run, true),
};

bool loaded = false;
foreach (var (name, run, data) in parts)
{
    if (mode != "all" && mode != name || mode == "all" && name == "perf") continue;
    if (data && !loaded)
    {
        Bench.Setup();
        loaded = true;
    }

    Console.WriteLine($"--- {name}");
    try
    {
        run();
    }
    catch (Exception e)
    {
        T.Ok(false, $"{name}: threw {e.GetType().Name}: {e.Message}\n{e.StackTrace}");
    }
}

Console.WriteLine(T.Failures == 0 ? $"ALL PASS ({T.Passes})" : $"{T.Failures} FAILED, {T.Passes} passed");
return T.Failures;

static class T
{
    internal static int Failures, Passes;

    internal static void Ok(bool ok, string what)
    {
        Console.WriteLine((ok ? "PASS " : "FAIL ") + what);
        if (ok) Passes++;
        else Failures++;
    }

    internal static Assembly? FromGame(string gameDir, string name)
    {
        string file = Path.Combine(gameDir, new AssemblyName(name).Name + ".dll");
        return File.Exists(file) ? Assembly.LoadFrom(file) : null;
    }
}
