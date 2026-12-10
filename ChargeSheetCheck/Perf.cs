using System.Diagnostics;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using ChargeSheet.Game;
using HarmonyLib;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Dialogue;
using Meitou.Simulation;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Items;

namespace ChargeSheetCheck;

/// <summary>
/// What the mod costs the game in a busy world (not part of "all": run it with the argument "perf"). The same scenario runs on any version of the mod,
/// so two builds can be compared: 40 of the player's people with full inventories and 6 of the player's animals, 1,500 NPCs, 4,000 items on the
/// ground; two quiet game hours, then a game hour of fighting (30 attackers, your animals in the fight, joiners, relation drops), then dialogue lines.
/// Times are the mod's own work: its serial step and its observers (the game calls them inside its own systems). "Text refreshes" counts the times the
/// mod would ask the game to ask every text source again (the game then rebuilds its research, craft, machine and smith views and every shown text),
/// at most once per real second at 1x speed (30 ticks), as the mod's frame does.
/// </summary>
static class Perf
{
    const double HoursPerTick = 1.0 / 30 / (1200.0 / 11);

    internal static void Run()
    {
        GameWarmUp();
        if (Environment.GetEnvironmentVariable("CS_PERF_PRACTICE") == "1") Practice();
        using var lab = Bench.Make();
        var w = lab.World;
        var rng = new Random(11);
        var tick = typeof(World).GetField("<Tick>k__BackingField", Bench.Any)!;
        long t = w.Tick;
        void Advance()
        {
            tick.SetValue(w, ++t);
            w.GameHours += HoursPerTick;
        }

        int uc = Bench.Faction("United Cities"), hn = Bench.Faction("The Holy Nation");
        int hostile = Enumerable.Range(0, Bench.Data.Factions.Count).First(f => f != Bench.Data.PlayerFaction && Bench.Data.Relations.Contains(f)
            && Bench.Data.Relations.IsHostile(f, Bench.Data.PlayerFaction) && Bench.Data.Factions[f].FundamentalType != FundamentalType.Bandit);
        string filler = Bench.Db.OfType(FcsRecordType.Item).First(r => r.StringId != SheetSystem.Paper && r.GetInt("inventory footprint width", 1) == 1
            && r.GetInt("inventory footprint height", 1) == 1).StringId;

        var people = new List<CharacterId>();
        for (int s = 0; s < 4; s++)
        {
            var squad = lab.Squad(lab.Player);
            for (int i = 0; i < 10; i++)
            {
                var id = lab.Spawn($"Mine{s}-{i}", lab.Player, true, "17-gamedata.quack", squad);
                for (int k = 0; k < 30; k++) if (Bench.Data.Items.Create(filler) is { } item) lab.Cold(id).Inventory!.AddTo("main", item);
                people.Add(id);
            }
        }

        var animals = new List<CharacterId>();
        var pack = lab.Squad(lab.Player);
        for (int i = 0; i < 6; i++)
        {
            var id = lab.Spawn($"Dog{i}", lab.Player, true, squad: pack);
            lab.Cold(id).Fighter = AnimalFighter();
            animals.Add(id);
        }

        var npcs = new List<CharacterId>();
        int[] factions = [uc, hn, hostile, uc, hn];
        for (int s = 0; s < 150; s++)
        {
            var squad = lab.Squad(factions[s % factions.Length]);
            for (int i = 0; i < 10; i++) npcs.Add(lab.Spawn($"Npc{s}-{i}", squad.Faction, false, "17-gamedata.quack", squad));
        }

        for (int i = 0; i < 4000; i++)
            if (Bench.Data.Items.Create(filler) is { } item) w.GroundItems.Drop(item, new Vector3(i % 200 * 3, 0, i / 200 * 3), 0);

        Advance();
        lab.Step();
        T.Ok(lab.Sheets.Published.Sheets.Count == people.Count, $"perf: setup ({people.Count} sheets, {animals.Count} animals, {npcs.Count} NPCs, {w.GroundItems.All.Count} ground items)");

        // The mod's own warm-up at load (0.1.2 on), as Initialize starts it; then a few quiet ticks.
        if (typeof(ChargeSheet.ChargeSheetMod).GetMethod("WarmUp", Bench.Any)?.Invoke(null, null) is Thread warm) warm.Join();
        Measure(lab, 200, Advance, () => { });

        // Quiet: two game hours of nothing happening.
        var quiet = Measure(lab, 2 * 3300, Advance, () => { });
        Report("quiet (2 game hours)", quiet);

        // A fight: 5 hostile squads (30 attackers) on 20 of your people and your 6 animals; your people and animals hit back. The first fight of a
        // session also pays for compiling the mod's fight code; the second (other squads, an hour later) is the steady state.
        var defenders = people.Take(20).ToList();
        Result Fight(List<CharacterId> attackers)
        {
            int n = 0;
            return Measure(lab, 3300, Advance, () =>
            {
                n++;
                for (int k = 0; k < 4; k++)
                    lab.Sheets.HitResolved(w, Checks.Hit(CombatHitSource.Melee, Pick(rng, attackers), Pick(rng, defenders), w.Tick));
                lab.Sheets.HitResolved(w, Checks.Hit(CombatHitSource.Melee, Pick(rng, defenders), Pick(rng, attackers), w.Tick));
                lab.Sheets.HitResolved(w, Checks.Hit(CombatHitSource.Melee, Pick(rng, animals), Pick(rng, attackers), w.Tick));
                lab.Sheets.HitResolved(w, Checks.Hit(CombatHitSource.Melee, Pick(rng, attackers), Pick(rng, animals), w.Tick));
                if (n % 20 == 0)
                {
                    var target = n % 40 == 0 ? Pick(rng, animals) : Pick(rng, defenders);
                    lab.Sheets.Allows(w, new EngageAsk(w.Tick, Pick(rng, attackers), target, EngageKind.Start, false, false));
                }

                for (int k = 0; k < 8; k++) lab.Sheets.Allows(w, new EngageAsk(w.Tick, Pick(rng, attackers), Pick(rng, defenders), EngageKind.Choice, false, false));
                if (n % 200 == 0)
                {
                    var cause = new RelationCause(RelationCauseType.Deed, RelationEventKind.Hit, Pick(rng, defenders), Pick(rng, attackers));
                    lab.Sheets.RelationChanged(w, new RelationChange(w.Tick, hostile, lab.Player, -60 - n / 200, -61 - n / 200, cause));
                }
            });
        }

        Report("first fight (1 game hour)", Fight(npcs.Where((_, i) => i / 10 % 5 == 2).Take(30).ToList()));
        Report("second fight (1 game hour, other squads)", Fight(npcs.Where((_, i) => i / 10 % 5 == 2).Skip(200).Take(30).ToList()));

        Dialogue(lab, people, npcs);
    }

    /// <summary>
    /// The game compiles its own code ahead on background threads (Meitou.Game.Host.JitWarmup); this check's runtime would otherwise compile the
    /// game's code at first use too and blame it on the mod. Run here as the game runs it, and waited for.
    /// </summary>
    static void GameWarmUp()
    {
        var type = Type.GetType("Meitou.Game.Host.JitWarmup, MeitouClient");
        var running = type?.GetField("s_running", Bench.Any);
        var compiled = type?.GetField("s_compiled", Bench.Any);
        if (type?.GetMethod("Start", Bench.Any) is not { } start || running is null || compiled is null)
        {
            Console.WriteLine("PERF (the game's warm-up is not there: the first fight also pays for compiling the game's code)");
            return;
        }

        var watch = Stopwatch.StartNew();
        start.Invoke(null, [false]);
        while (watch.Elapsed.TotalSeconds < 180 && ((int)compiled.GetValue(null)! == 0 || (int)running.GetValue(null)! > 0)) Thread.Sleep(100);
        Console.WriteLine($"PERF the game's own warm-up: {compiled.GetValue(null)} methods in {watch.Elapsed.TotalSeconds:F1} s");
    }

    /// <summary>Experiment only (CS_PERF_PRACTICE=1): a short fight in another world first, so the measured one pays no first-use costs.</summary>
    static void Practice()
    {
        using var lab = Bench.Make();
        var w = lab.World;
        int hostile = Enumerable.Range(0, Bench.Data.Factions.Count).First(f => f != Bench.Data.PlayerFaction && Bench.Data.Relations.Contains(f)
            && Bench.Data.Relations.IsHostile(f, Bench.Data.PlayerFaction) && Bench.Data.Factions[f].FundamentalType != FundamentalType.Bandit);
        var mine = lab.Spawn("P", lab.Player, true, "17-gamedata.quack", lab.Squad(lab.Player));
        var theirs = lab.Squad(hostile);
        var a = lab.Spawn("A", hostile, false, "17-gamedata.quack", theirs);
        var b = lab.Spawn("B", hostile, false, "17-gamedata.quack", theirs);
        lab.Step();
        lab.Sheets.Allows(w, new EngageAsk(w.Tick, a, mine, EngageKind.Start, false, false));
        lab.Sheets.HitResolved(w, Checks.Hit(CombatHitSource.Melee, a, mine, w.Tick));
        lab.Sheets.HitResolved(w, Checks.Hit(CombatHitSource.Melee, b, mine, w.Tick));
        lab.Sheets.HitResolved(w, Checks.Hit(CombatHitSource.Melee, mine, a, w.Tick));
        lab.Sheets.RelationChanged(w, new RelationChange(w.Tick, hostile, lab.Player, -60, -61, new RelationCause(RelationCauseType.Deed, RelationEventKind.Hit, mine, a)));
        lab.Step();
        w.GameHours += 0.02;
        lab.Step();
        Console.WriteLine("PERF (practice fight done)");
    }

    sealed record Result(int Ticks, double Ms, double WorstMs, int WorstAt, double P99Ms, double MinuteMs, long Bytes, int Refreshes, int Publishes, int Entries, int Gen0);

    static Result Measure(Bench.Lab lab, int ticks, Action advance, Action events)
    {
        var w = lab.World;
        var times = new double[ticks];
        var minuteTimes = new List<double>();
        long minute = (long)Math.Floor(w.GameHours * 60);
        GC.Collect();
        int gen0 = GC.CollectionCount(0);
        long bytes0 = GC.GetAllocatedBytesForCurrentThread();
        int entries0 = lab.Sheets.Published.Sheets.Values.Sum(v => v.Entries.Count);
        int refreshes = 0, publishes = 0;
        long refreshedKey = RefreshKey(lab.Sheets.Published), refreshedAt = 0;
        object published = lab.Sheets.Published;
        for (int i = 0; i < ticks; i++)
        {
            advance();
            long start = Stopwatch.GetTimestamp();
            events();
            lab.Step();
            times[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            long m = (long)Math.Floor(w.GameHours * 60);
            if (m != minute)
            {
                minute = m;
                minuteTimes.Add(times[i]);
            }
            var snap = lab.Sheets.Published;
            if (!ReferenceEquals(snap, published))
            {
                publishes++;
                published = snap;
            }

            long key = RefreshKey(snap);
            if (key != refreshedKey && i - refreshedAt >= 30)
            {
                refreshes++;
                refreshedKey = key;
                refreshedAt = i;
            }
        }

        long bytes = GC.GetAllocatedBytesForCurrentThread() - bytes0;
        int collections = GC.CollectionCount(0) - gen0;
        int entries = lab.Sheets.Published.Sheets.Values.Sum(v => v.Entries.Count) - entries0;
        var sorted = times.Order().ToArray();
        return new Result(ticks, times.Sum(), sorted[^1], Array.IndexOf(times, sorted[^1]), sorted[(int)(ticks * 0.99)], minuteTimes.Count == 0 ? 0 : minuteTimes.Average(), bytes, refreshes, publishes,
            entries, collections);
    }

    /// <summary>What the mod's frame refreshes the game's text on: the snapshot's NameSerial (0.1.2 on), else its TextSerial (0.1.0, 0.1.1).</summary>
    static long RefreshKey(object snap)
    {
        var type = snap.GetType();
        var p = type.GetProperty("NameSerial", Bench.Any) ?? type.GetProperty("TextSerial", Bench.Any);
        return Convert.ToInt64(p!.GetValue(snap));
    }

    static void Report(string what, Result r) =>
        Console.WriteLine($"PERF {what}: {r.Ms / r.Ticks * 1000:F1} us per tick, 99% of ticks under {r.P99Ms * 1000:F0} us, game-minute ticks {r.MinuteMs * 1000:F0} us, "
            + $"worst {r.WorstMs * 1000:F0} us (tick {r.WorstAt}); {r.Bytes / r.Ticks:N0} bytes allocated per tick ({r.Gen0} gen-0 collections); {r.Refreshes} text refreshes, "
            + $"{r.Publishes} snapshots, {r.Entries} new entries");

    /// <summary>The dialogue postfix on lines NPCs say to NPCs (most lines in a town) and friendly lines said to the player's people.</summary>
    static void Dialogue(Bench.Lab lab, List<CharacterId> people, List<CharacterId> npcs)
    {
        var w = lab.World;
        var type = Lines.ConversationType!;
        Lines.Missing();
        var root = Bench.Data.Dialogue.Node("19055-Dialogue.mod")!;
        var line = Bench.Data.Dialogue.Node("19056-Dialogue.mod")!;
        var friendly = root.Children.FirstOrDefault(c => !c.Effects.Any(e => Lines.Hostile.Contains(e.Action))) ?? root;
        var postfix = typeof(Lines).GetMethod(nameof(Lines.AfterEffects), Bench.Any)!;

        object Talk(CharacterId npc, CharacterId to)
        {
            object c = RuntimeHelpers.GetUninitializedObject(type);
            AccessTools.Field(type, "Npc").SetValue(c, npc);
            AccessTools.Field(type, "Player").SetValue(c, to);
            AccessTools.Field(type, "Root").SetValue(c, root);
            return c;
        }

        var npcTalk = Talk(npcs[0], npcs[1]);
        var toMine = Talk(npcs[2], people[0]);
        var run = (Action<World, object, DialogueNode, CharacterId>)Delegate.CreateDelegate(typeof(Action<World, object, DialogueNode, CharacterId>), postfix);
        for (int i = 0; i < 2000; i++) run(w, npcTalk, friendly, npcs[0]);

        foreach (var (what, conv, said, me) in new[] { ("NPC to NPC", npcTalk, friendly, npcs[0]), ("NPC to your people, friendly", toMine, friendly, npcs[2]) })
        {
            long bytes0 = GC.GetAllocatedBytesForCurrentThread();
            var watch = Stopwatch.StartNew();
            const int Count = 200_000;
            for (int i = 0; i < Count; i++) run(w, conv, said, me);
            watch.Stop();
            long bytes = GC.GetAllocatedBytesForCurrentThread() - bytes0;
            Console.WriteLine($"PERF dialogue line, {what}: {watch.Elapsed.TotalMilliseconds * 1_000_000 / Count:F0} ns per line, {bytes / Count} bytes per line");
        }

        T.Ok(true, "perf: dialogue lines measured");
    }

    static CharacterId Pick(Random rng, List<CharacterId> list) => list[rng.Next(list.Count)];

    static Meitou.Simulation.Combat.Fighter AnimalFighter()
    {
        var f = (Meitou.Simulation.Combat.Fighter)AccessTools.CreateInstance(typeof(Meitou.Simulation.Combat.Fighter));
        Bench.SetPrivate(f, "IsAnimal", true);
        return f;
    }
}
