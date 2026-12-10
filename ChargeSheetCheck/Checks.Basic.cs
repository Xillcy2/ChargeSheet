using System.Reflection;
using ChargeSheet;
using ChargeSheet.Core;
using ChargeSheet.Game;
using HarmonyLib;
using Meitou.Data.Gameplay;
using Meitou.Modding;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Crime;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Population;

namespace ChargeSheetCheck;

static partial class Checks
{
    internal static void Hooks()
    {
        var harmony = new Harmony("chargesheet.check.hooks");
        foreach (var hook in ChargeSheet.Hooks.All)
        {
            string? problem = ChargeSheet.Hooks.Problem(hook);
            T.Ok(problem is null, $"{hook.Name}: {problem ?? Describe(hook.Find()!)}");
            if (problem is not null) continue;
            try
            {
                harmony.Patch(hook.Find()!, hook.Prefix, hook.Postfix);
                T.Ok(true, $"{hook.Name}: patch applied");
            }
            catch (Exception e)
            {
                T.Ok(false, $"{hook.Name}: patch refused: {e.GetBaseException().Message}");
            }
        }

        harmony.UnpatchAll("chargesheet.check.hooks");
    }

    static string Describe(MethodBase m) => $"{m.DeclaringType?.Name}.{m.Name}({string.Join(", ", m.GetParameters().Select(p => p.ParameterType.Name))})";

    internal static void Settings()
    {
        try
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            object?[] arguments = [ChargeSheetMod.Id, "Charge Sheet", new ChargeSheetSettings()];
            var group = (ModSettingsGroup)Activator.CreateInstance(typeof(ModSettingsGroup), flags, null, arguments, null)!;
            T.Ok(group.Settings.Count == 3, $"settings: {group.Settings.Count} accepted: {string.Join(" | ", group.Settings.Select(s => $"{s.Label} [{s.Kind}]"))}");
        }
        catch (Exception e)
        {
            T.Ok(false, $"settings refused: {e.GetBaseException().Message}");
        }

        var o = new ChargeSheetSettings { Kept = 500 }.ToOptions();
        T.Ok(o.Kept == 200 && new ChargeSheetSettings { Kept = 3 }.ToOptions().Kept == 20, "settings: entries kept held to 20-200");
    }

    internal static void StringsFile()
    {
        string folder = FindFolder();
        var (words, read, problems) = Strings.Load(folder, "en_GB");
        T.Ok(problems.Count == 0 && read.SequenceEqual(["en"]), $"strings: en.txt read with no problems ({words.Keys.Count()} keys)");
        T.Ok(Strings.Files("de_DE").SequenceEqual(["en", "de_DE", "de"]) && Strings.Files("en_US").SequenceEqual(["en"]),
            "strings: a language reads English first, then its full code, then its language part");

        string temp = Path.Combine(Path.GetTempPath(), "ChargeSheetStrings-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(Path.Combine(temp, "strings"));
            File.Copy(Path.Combine(folder, "strings", "en.txt"), Path.Combine(temp, "strings", "en.txt"));
            File.WriteAllText(Path.Combine(temp, "strings", "de.txt"), "# test\nstatus.free = Frei\nbroken line\n");
            var (de, deRead, deProblems) = Strings.Load(temp, "de_DE");
            T.Ok(de["status.free"] == "Frei" && de["status.dead"] == words["status.dead"] && deRead.SequenceEqual(["en", "de"]) && deProblems.Count == 1,
                "strings: a translation overrides its keys, keeps English for the rest, and a bad line is reported, not thrown");
        }
        finally
        {
            Directory.Delete(temp, true);
        }

        var t = Strings.FromText("a = Hello {name}, {other}\\nbye");
        T.Ok(t.Fill("a", ("name", "Fearful")) == "Hello Fearful, {other}\nbye" && t["missing"] == "[missing]",
            "strings: placeholders filled, an unknown one left as is, \\n a new line, a missing key shows in brackets");
    }

    internal static string FindFolder()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "strings", "en.txt")) && File.Exists(Path.Combine(dir.FullName, "meitou.json"))) return dir.FullName;
        throw new DirectoryNotFoundException("mod folder");
    }

    /// <summary>The engine enums the sheet stores as numbers: the words' tables must follow the engine's order.</summary>
    internal static void Mirror()
    {
        Same<DeathSite>(["Other", "Melee", "Bolt", "Execution", "Butchered", "Eaten", "Rack", "OffScreenFight"], Words.DeathSites.Length);
        Same<DeathCause>(["None", "VitalPart", "BloodLoss", "Starvation", "Butchered", "Eaten"], Words.DeathCauses.Length);
        Same<HeldCause>(["Other", "Released", "Bought", "Lifted", "GotOut", "Bailed", "LaidIn"], Words.HeldCauses.Length);
        Same<CrimeEndReason>(["None", "Pardoned", "Dialogue", "PaidFine", "Bailed", "SentenceServed", "Released", "Debug", "TimerElapsed", "Replaced", "Dropped"],
            Words.EndReasons.Length);
        Same<RelationCauseType>(["Deed", "Crime", "Trade", "Dialogue", "WarDeclared", "WarEnded", "Debug"], Words.CauseTypes.Length);
        Same<RaidOutcome>(["Defeated", "Retreated", "WonWithOpenDefences", "AssaultTimedOut", "ReturnedHome", "NoAssault", "Won"], Words.RaidOutcomes.Length);
        var deeds = new (string Name, int Value)[] { ("Hit", 1), ("KnockoutMinor", 2), ("Knockout", 3), ("KillingBlow", 4), ("Killed", 5), ("FirstAid", 8), ("Caged", 12) };
        T.Ok(deeds.All(d => (int)Enum.Parse<RelationEventKind>(d.Name) == d.Value) && Words.Deeds.Select(d => d.Value).SequenceEqual(deeds.Select(d => d.Value)),
            "mirror: RelationEventKind values");
        T.Ok(Enum.GetValues<CrimeCode>().All(c => c == CrimeCode.None || Enum.GetName(c) is { Length: > 0 }), "mirror: crime codes are stored by their names");

        static void Same<TEnum>(string[] names, int ours) where TEnum : struct, Enum
        {
            bool ok = names.Length == ours && Enum.GetValues<TEnum>().Length == names.Length
                && names.Select((n, i) => Convert.ToInt32(Enum.Parse<TEnum>(n)) == i).All(x => x);
            T.Ok(ok, $"mirror: {typeof(TEnum).Name} has {Enum.GetValues<TEnum>().Length} values in the order the words expect ({ours})");
        }
    }

    /// <summary>A sheet with every field set, as the save writes it.</summary>
    internal static Sheet FullSheet(int number)
    {
        var sheet = new Sheet { Lasting = 900 + (ulong)number, Number = number, Copy = 3, Record = "rec", Name = "Fearful", Platoon = 4, SlaveState = 1, SlaveOwner = "f1" };
        sheet.Totals["f1"] = 1234;
        foreach (var kind in Enum.GetValues<EntryKind>().Where(k => k != EntryKind.None))
        {
            sheet.Entries.Add(new Entry
            {
                Tick = 10 + (int)kind, Hours = 99.5, Kind = kind, Code = 6, Number = 2, Town = "t", Faction = "f", Faction2 = "g", Crime = "Theft,Assault", Item = "i",
                Count = 3, Amount = 400, Total = 900, Duration = 36, Bail = 2000, Other = new Person(1, "r1", "Paladin"), Victim = new Person(0, "r2", "Bob"),
                Building = "b", Line = "19056-Dialogue.mod", Root = "19055-Dialogue.mod", Flags = EntryFlags.Witnessed | EntryFlags.Booked,
                Clauses = [Clause.Of(ClauseKind.TargetRace, 1, 0, 0, ["a", "b", "c"], new Person(5, "r5", "Fearful")), Clause.Of(ClauseKind.ListenerCondition, 45, 0, 1, ["x"])],
                Also = [new Person(7, "r7", "Samurai")], Note = "an arrest", Quote = "Heretic! Seize him!", Speaker = new Person(1, "r1", "Paladin"),
                Listener = new Person(2, "r2", "Bob"), Third = new Person(3, "r3", "Ruka"),
            });
        }

        return sheet;
    }

    internal static void Save()
    {
        var sheets = new[] { FullSheet(1), FullSheet(2) };
        byte[] first = SaveFile.Write(3, sheets);
        var (state, problem) = SaveFile.Read(first);
        T.Ok(state is not null && SaveFile.Write(state.NextNumber, state.Sheets).AsSpan().SequenceEqual(first),
            $"save: write, read, write gives the same {first.Length} bytes ({problem ?? "read"})");
        T.Ok(SaveFile.Read([1, 2, 3]).State is null && SaveFile.Read([]).State is null, "save: junk starts fresh with a reason, never throws");
        var other = (byte[])first.Clone();
        other[4] = 9;
        T.Ok(SaveFile.Read(other).Problem?.Contains("format 9") == true, "save: another format is refused (no migration)");
        T.Ok(SaveFile.Read(first[..^1]).State is null, "save: cut-short bytes refused");
        {
            var twin = new Sheet { Lasting = 77, Number = 1, Name = "Twin" };
            var (dup, why) = SaveFile.Read(SaveFile.Write(5, [new Sheet { Lasting = 76, Number = 1, Name = "A" }, twin]));
            T.Ok(dup is null && why is not null, $"save: two sheets with one number start fresh, never break the papers ({why})");
        }
        var mtmd = SheetSystem.ModData(MakeModData([("sheets", first), ("other", [1])]));
        T.Ok(mtmd.TryGetValue("sheets", out var back) && back.AsSpan().SequenceEqual(first), "save: the sidecar file's entry 'sheets' is read back");
    }

    /// <summary>A mod data file as the game writes it (ModSaveFile: "MTMD", format 1, entries).</summary>
    internal static byte[] MakeModData(IEnumerable<(string Name, byte[] Data)> entries)
    {
        using var stream = new MemoryStream();
        using (var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, true))
        {
            var list = entries.ToList();
            w.Write(0x444D544Du);
            w.Write(1);
            w.Write(list.Count);
            foreach (var (name, data) in list)
            {
                w.Write(name);
                w.Write(data.Length);
                w.Write(data);
            }
        }

        return stream.ToArray();
    }
}
