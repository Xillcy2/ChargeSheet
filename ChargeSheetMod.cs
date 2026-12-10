using System.Reflection;
using System.Runtime.CompilerServices;
using ChargeSheet.Core;
using ChargeSheet.Game;
using Meitou.Data.Fcs;
using Meitou.Modding;
using Meitou.Simulation;

namespace ChargeSheet;

/// <summary>
/// Charge Sheet: every member of the player's faction carries a paper that explains their bounties, why they were attacked, their arrests and jail
/// time, and how factions came to dislike them. See README.txt and the spec (Kenshi Modding/MeitouClient Notes/charge-sheet/spec.md).
/// </summary>
/// <remarks>
/// Meitou makes this class (meitou.json "entry"). The data phase adds the paper's ITEM record; Initialize registers everything else once per session.
/// A missing game member switches a part off, never throws.
/// </remarks>
public sealed class ChargeSheetMod : IMod, IModDataPhase
{
    internal const string Id = "ChargeSheet";

    /// <summary>The context, for code on other threads that logs.</summary>
    internal static ModContext? Context;

    static readonly HashSet<string> s_faults = [];
    static string s_health = "not ready";

    /// <summary>The paper (spec 4.1): the vanilla notes' look (Memo From Moll), weight 0, value 0, a book (function 13), not wearable (slot 7).</summary>
    public void EditData(ModDataContext d)
    {
        if (d.Data.Find(SheetSystem.Paper) is not null) return;
        var words = Strings.Load(d.Folder, Meitou.Localisation.Loc.Language.Code).Words;
        FillPaper(d.Add(SheetSystem.Paper, FcsRecordType.Item, words.Has("item.name") ? words["item.name"] : "Charge Sheet"), words);
    }

    /// <summary>The paper's fields (the check program fills its own copy of the record with this too).</summary>
    internal static void FillPaper(FcsRecord r, Strings words)
    {
        r.Bools["artifact"] = false;
        r.Bools["auto icon image"] = false;
        r.Bools["food crop"] = false;
        r.Bools["has collision"] = true;
        r.Bools["trade item"] = false;
        r.Floats["charges"] = 1;
        r.Floats["icon offset H"] = 0;
        r.Floats["icon offset pitch"] = 0;
        r.Floats["icon offset roll"] = 0;
        r.Floats["icon offset V"] = -8;
        r.Floats["icon offset yaw"] = 90;
        r.Floats["icon zoom"] = 2.7f;
        r.Floats["profitability"] = 0;
        r.Floats["quality"] = 1;
        r.Floats["weight kg"] = 0;
        r.Ints["inventory footprint height"] = 1;
        r.Ints["inventory footprint width"] = 1;
        r.Ints["inventory sound"] = 2;
        r.Ints["item function"] = 13;
        r.Ints["persistent"] = 0;
        r.Ints["production time"] = 4;
        r.Ints["slot"] = 7;
        r.Ints["stackable"] = 1;
        r.Ints["value"] = 0;
        r.Strings["description"] = words.Has("item.description") ? words["item.description"] : "A record of this person's trouble with the law.";
        r.Filenames["ground mesh"] = "";
        r.Filenames["icon"] = ".\\data\\items\\icons\\Letter.png";
        r.Filenames["mesh"] = ".\\data\\items\\meshes\\Item_Parchment.mesh";
        r.Filenames["physics file"] = ".\\data\\items\\meshes\\Item_Generic.xml";
        r.References["material"] = [new FcsReference("5263-lanterns_otto.mod", 0, 0, 0)];
    }

    public void Initialize(ModContext c)
    {
        Context = c;
        var on = new List<string>();
        var off = new List<string>();

        var (words, read, problems) = Strings.Load(c.Folder, c.Language);
        Strings.Current = words;
        foreach (string problem in problems) c.LogError($"strings: {problem}");
        if (!words.Has("sheet.title")) off.Add("text (strings/en.txt missing: entries show their keys)");

        var settings = new ChargeSheetSettings();
        var group = c.AddSettings(settings);
        Options.Current = settings.ToOptions();
        group.Changed += _ => Options.Current = settings.ToOptions();

        c.AddSystem(SheetSystem.Name, b => new SheetSystem(b.Data), SystemAnchor.End);
        c.AddItemUse(SheetSystem.Paper, use => use.World.SystemOf<SheetSystem>() is { } system && system.Open(use.World, use.Item));

        foreach (var hook in Hooks.All)
        {
            if (Hooks.Problem(hook) is { } problem)
            {
                off.Add($"{hook.Name} ({problem})");
                continue;
            }

            try
            {
                c.Harmony.Patch(hook.Find()!, hook.Prefix, hook.Postfix);
                on.Add(hook.Name);
            }
            catch (Exception e)
            {
                off.Add($"{hook.Name} (patch refused: {e.GetBaseException().Message})");
            }
        }

        Ui.SheetUi.Register(c);
        c.AddDebugCommand("Charge Sheet: status", _ => Status());
        c.AddConsoleCommand("chargesheet", "chargesheet", "Charge Sheet: whether it works and how many sheets this world keeps", _ => Status());

        s_health = $"{c.Manifest.Version}, strings {string.Join("+", read)}, off: {Join(off)}";
        c.Log($"ready {c.Manifest.Version}: {Options.Current.Describe()}; strings {string.Join("+", read)}; on: {Join(on)}; off: {Join(off)}");
        WarmUp();
    }

    /// <summary>
    /// Compiles the mod's own code on a background thread while the game starts. The game compiles its own code ahead (JitWarmup) but not a mod's,
    /// and it runs without tiered compilation, so the first fight, line or window would otherwise stop the game while the mod's code for it is
    /// compiled: a 33 ms tick at the first fight in ChargeSheetCheck "perf", more on a slower machine. Touches no world; a method that cannot be
    /// compiled ahead is left for the game to compile when it is first used, as before. Same rules as the game's own warm-up (Meitou.Game.Host.JitWarmup):
    /// normal priority (a starved thread below it stalls every garbage collection), no generic methods, nothing the runtime itself implements.
    /// </summary>
    internal static Thread WarmUp()
    {
        var thread = new Thread(() =>
        {
            const BindingFlags all = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            int compiled = 0, failed = 0;
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            try
            {
                // The mod's methods, then the collections its fields hold (Dictionary<(ulong, int), Entry> and the like): over a value type a
                // collection's code is the mod's alone, so nothing else compiles it ahead.
                var collections = new HashSet<Type>();
                foreach (var type in typeof(ChargeSheetMod).Assembly.GetTypes())
                {
                    if (type.ContainsGenericParameters || type.IsInterface) continue;
                    foreach (var method in type.GetMethods(all).Cast<MethodBase>().Concat(type.GetConstructors(all)))
                        Count(Prepare(method, null));
                    foreach (var field in type.GetFields(all))
                        if (field.FieldType is { IsConstructedGenericType: true } held && held.Namespace?.StartsWith("System.Collections", StringComparison.Ordinal) == true)
                            collections.Add(held);
                }

                foreach (var held in collections)
                {
                    var instantiation = held.GetGenericArguments().Select(a => a.TypeHandle).ToArray();
                    foreach (var method in held.GetMethods(all).Cast<MethodBase>().Concat(held.GetConstructors(all)))
                        Count(Prepare(method, instantiation));
                }
            }
            catch (Exception e)
            {
                Note($"warm-up stopped: {e.Message}");
            }

            string failures = failed > 0 ? $", {failed} could not be (compiled at first use instead)" : "";
            Note($"warm-up: {compiled} methods compiled ahead in {System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds:F0} ms (background){failures}");

            void Count(bool? done)
            {
                if (done == true) compiled++;
                else if (done == false) failed++;
            }

            // Null: nothing to compile (abstract, generic, runtime-implemented).
            static bool? Prepare(MethodBase method, RuntimeTypeHandle[]? instantiation)
            {
                if (method.IsAbstract || method.ContainsGenericParameters || method.IsStatic && method.IsConstructor
                    || (method.MethodImplementationFlags & (MethodImplAttributes.InternalCall | MethodImplAttributes.Runtime)) != 0
                    || (method.Attributes & MethodAttributes.PinvokeImpl) != 0) return null;
                try
                {
                    if (instantiation is null) RuntimeHelpers.PrepareMethod(method.MethodHandle);
                    else RuntimeHelpers.PrepareMethod(method.MethodHandle, instantiation);
                    return true;
                }
                catch (Exception)
                {
                    return false;
                }
            }
        })
        {
            IsBackground = true,
            Priority = ThreadPriority.Normal,
            Name = "Charge Sheet warm-up",
        };
        thread.Start();
        return thread;
    }

    /// <summary>The F10 row and the console command. Any thread: reads only the published snapshot.</summary>
    internal static string Status()
    {
        var snap = SheetSystem.Current?.Published;
        string sheets = snap is null ? "no world yet" : $"{snap.Sheets.Count} sheets, {snap.Sheets.Values.Sum(v => v.Entries.Count)} entries";
        string papers = SheetSystem.Current?.PaperMissing == true ? "; the paper record is missing (no data phase ran)" : "";
        return $"Charge Sheet {s_health}; {sheets}{papers}";
    }

    /// <summary>A log line (the check program reads them through <see cref="Trace"/>).</summary>
    internal static void Note(string message)
    {
        if (Context is { } c) c.Log(message);
        else Trace?.Invoke(message);
    }

    internal static Action<string>? Trace;

    /// <summary>Logs a fault once per part (a throw in a patch or the step must never reach the game).</summary>
    internal static void Fault(string part, Exception e)
    {
        lock (s_faults)
            if (!s_faults.Add(part)) return;
        string text = $"{part}: {e.GetType().Name}: {e.Message}\n{e.StackTrace}";
        if (Context is { } c) c.LogError(text);
        else Trace?.Invoke("ERROR " + text);
    }

    static string Join(List<string> parts) => parts.Count == 0 ? "none" : string.Join(", ", parts);
}
