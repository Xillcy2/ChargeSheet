using System.Numerics;
using System.Runtime.CompilerServices;
using ChargeSheet;
using ChargeSheet.Core;
using ChargeSheet.Game;
using HarmonyLib;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Dialogue;
using Meitou.Simulation;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Movement;
using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Dialogue;
using Meitou.Simulation.Items;

namespace ChargeSheetCheck;

/// <summary>
/// 0.1.2, after "watch the performance" (Discord): the cheaper ways the mod does its work give the same sheets. The timings themselves are the "perf"
/// part (not in "all").
/// </summary>
static partial class Checks
{
    internal static void Costs()
    {
        int uc = Bench.Faction("United Cities"), hn = Bench.Faction("The Holy Nation");
        int hostile = Enumerable.Range(0, Bench.Data.Factions.Count).First(f => f != Bench.Data.PlayerFaction && Bench.Data.Relations.Contains(f)
            && Bench.Data.Relations.IsHostile(f, Bench.Data.PlayerFaction) && Bench.Data.Factions[f].FundamentalType != FundamentalType.Bandit);

        // The game's text is refreshed only when a paper's name can change: not for an ordinary entry, yes for a replaced copy or a new sheet.
        using (var lab = Bench.Make())
        {
            var w = lab.World;
            var beep = lab.Spawn("Beep", lab.Player, true);
            var npc = lab.Spawn("Bandit", hostile, false, squad: lab.Squad(hostile));
            lab.Step();
            long names = lab.Sheets.Published.NameSerial, texts = lab.Sheets.Published.TextSerial;
            lab.Sheets.HitResolved(w, Hit(CombatHitSource.Melee, npc, beep, w.Tick));
            lab.Step();
            bool entry = lab.Sheet(beep).Entries.Any(e => e.Kind == EntryKind.Attack);
            T.Ok(entry && lab.Sheets.Published.TextSerial != texts && lab.Sheets.Published.NameSerial == names,
                "costs: an attack written changes the sheet's text (tooltip, window) but not the paper's name: the game's text is not refreshed");

            var paper = PapersIn(lab.Cold(beep).Inventory!).Single();
            lab.Cold(beep).Inventory!.Remove(paper);
            NextMinute(lab);
            long afterCopy = lab.Sheets.Published.NameSerial;
            T.Ok(afterCopy != names, "costs: a replaced copy (the old one now VOID) changes the paper's name: the game's text is refreshed");

            lab.Spawn("Recruit", lab.Player, true);
            Bench.SetPrivate(lab.Sheets, "_rosterDue", true);
            lab.Step();
            T.Ok(lab.Sheets.Published.NameSerial != afterCopy, "costs: a new sheet changes it too (its paper's name was asked before it had a sheet)");
        }

        // Your animals: a blow on one is not kept (no sheet), a blow by one is ("your squad hit theirs first"), and neither asks for the roster again.
        using (var lab = Bench.Make())
        {
            var w = lab.World;
            var pack = lab.Squad(lab.Player);
            var dog = lab.Spawn("Dog", lab.Player, true, squad: pack);
            lab.Cold(dog).Fighter = AnimalFighter();
            var beep = lab.Spawn("Beep", lab.Player, true, squad: pack);
            var theirs = lab.Squad(uc);
            var guard = lab.Spawn("Guard", uc, false, squad: theirs);
            lab.Step();
            lab.Sheets.HitResolved(w, Hit(CombatHitSource.Melee, guard, dog, w.Tick));
            T.Ok(Inbox(lab) == 0 && lab.Sheets.SheetOf(dog) is null, "costs: a blow on your animal is not kept (an animal has no sheet)");
            lab.Sheets.Allows(w, new EngageAsk(w.Tick, guard, dog, EngageKind.Start, false, false));
            lab.Sheets.CarryChanged(w, new Meitou.Simulation.Carrying.CarryChange(w.Tick, guard, dog, true));
            T.Ok(Inbox(lab) == 0, "costs: nor is a fight start or a carry on your animal");
            lab.Sheets.HitResolved(w, Hit(CombatHitSource.Melee, dog, guard, w.Tick));
            T.Ok(Inbox(lab) == 1, "costs: a blow by your animal is kept (it can be the first strike)");
            // Beep taken off the roster by hand: a roster pass would put Beep back, so Beep's absence after the step says none ran.
            var bySlot = (Dictionary<CharacterId, ulong>)AccessTools.Field(typeof(SheetSystem), "_bySlot").GetValue(lab.Sheets)!;
            bySlot.Remove(beep);
            lab.Step();
            T.Ok(!bySlot.ContainsKey(beep), "costs: the animal's blow does not make the step walk the whole character table again (the roster waits for its minute)");
            Bench.SetPrivate(lab.Sheets, "_rosterDue", true);
            lab.Step();
            var strikes = (System.Collections.IDictionary)AccessTools.Field(typeof(SheetSystem), "_strikes").GetValue(lab.Sheets)!;
            T.Ok(strikes.Count == 1, "costs: the animal's first strike is kept");
        }

        // Notices: two of a kind one by one in a game minute, the rest folded into one line at the minute's end.
        using (var lab = Bench.Make())
        {
            var w = lab.World;
            var mine = Enumerable.Range(0, 6).Select(i => lab.Spawn($"Mine{i}", lab.Player, true)).ToList();
            var theirs = lab.Squad(hostile);
            var raider = lab.Spawn("Raider", hostile, false, squad: theirs);
            lab.Step();
            lab.Messages();
            foreach (var m in mine) lab.Sheets.HitResolved(w, Hit(CombatHitSource.Melee, raider, m, w.Tick));
            lab.Step();
            var first = lab.Messages().Where(m => m.Contains("charge sheet")).ToList();
            NextMinute(lab);
            var folded = lab.Messages().Where(m => m.Contains("charge sheet")).ToList();
            T.Ok(first.Count == 2 && folded.Count == 1 && folded[0] == "Also new on the charge sheets of Mine2, Mine3, Mine4 and one other.",
                $"costs: six people attacked at once give two notices and one line for the rest ({first.Count}; {string.Join(" | ", folded)})");
            foreach (var m in mine) lab.Sheets.CrimeNoted(w, new Meitou.Simulation.Crime.CrimeEvent(w.Tick, Meitou.Simulation.Crime.CrimeEventKind.Pending, m,
                Meitou.Simulation.Crime.CrimeCode.Trespassing, uc, 0, CharacterId.None) { VictimFaction = uc });
            lab.Step();
            T.Ok(lab.Messages().Count(m => m.Contains("charge sheet")) == 2, "costs: the next minute starts counting again, per kind");
        }

        // A stray copy on the ground still goes within the game minute (the ground is looked at again because something was dropped there).
        using (var lab = Bench.Make())
        {
            var w = lab.World;
            var beep = lab.Spawn("Beep", lab.Player, true);
            lab.Step();
            NextMinute(lab);
            var stray = Bench.Data.Items.Create(SheetSystem.Paper)!;
            stray.SetTag(SheetSystem.TagKey, SheetSystem.MakeTag(999, 1));
            w.GroundItems.Drop(stray, new Vector3(5, 0, 5), 0);
            NextMinute(lab);
            T.Ok(!w.GroundItems.All.Any(g => g.Item.Record == SheetSystem.Paper), "costs: a paper of no sheet dropped on the ground is gone the next game minute");
        }

        // The dialogue postfix through its compiled field accessors, on a conversation object as the game passes it (the other checks call Look).
        using (var lab = Bench.Make())
        {
            var w = lab.World;
            var root = Bench.Data.Dialogue.Node("19055-Dialogue.mod")!;
            var line = Bench.Data.Dialogue.Node("19056-Dialogue.mod")!;
            var mine = lab.Squad(lab.Player);
            var ruka = lab.Spawn("Ruka", lab.Player, true, "17-gamedata.quack", mine);
            var fearful = lab.Spawn("Fearful", lab.Player, true, "18960-gamedata.base", mine);
            var theirs = lab.Squad(hn);
            var paladin = lab.Spawn("Paladin", hn, false, "17-gamedata.quack", theirs);
            var other = lab.Spawn("Monk", hn, false, "17-gamedata.quack", theirs);
            lab.Step();
            lab.Dialogue.Memory.Flag(w, theirs.Id, fearful, MemoryTag.TempEnemy);
            T.Ok(ChargeSheet.Game.Lines.Missing() is null, "costs: the conversation's fields are found");
            var type = ChargeSheet.Game.Lines.ConversationType!;
            object Talk(CharacterId npc, CharacterId to)
            {
                object c = RuntimeHelpers.GetUninitializedObject(type);
                AccessTools.Field(type, "Npc").SetValue(c, npc);
                AccessTools.Field(type, "Player").SetValue(c, to);
                AccessTools.Field(type, "Root").SetValue(c, root);
                return c;
            }

            ChargeSheet.Game.Lines.AfterWords(line, ("Heretic! Seize them!", "Heretic! Seize them!"));
            ChargeSheet.Game.Lines.AfterEffects(w, Talk(paladin, other), line, paladin);
            T.Ok(Inbox(lab) == 0, "costs: a line said to an NPC is left at once");
            ChargeSheet.Game.Lines.AfterWords(line, ("Heretic! Seize him!", "Heretic! Seize him!"));
            ChargeSheet.Game.Lines.AfterEffects(w, Talk(paladin, fearful), line, paladin);
            lab.Sheets.Allows(w, new EngageAsk(w.Tick, paladin, fearful, EngageKind.Start, false, false));
            lab.Cold(paladin).Running = new RunningTask(CharacterTask.Attack, TaskType.DefeatSquad, TaskSource.Order, -1, fearful, null, w.Tick);
            lab.Step();
            var e = lab.Sheet(fearful).Entries.LastOrDefault(x => x.Kind == EntryKind.Attack);
            T.Ok(e is { Code: (int)Reason.Conversation } && e.Quote == "Heretic! Seize him!" && e.Root == root.StringId,
                $"costs: the postfix reads the conversation's target and root and quotes the words said ({(e is null ? "no entry" : Text(lab, e))})");
        }

        // The warm-up compiles the mod's code and its collections without a failure.
        var lines = new List<string>();
        var trace = ChargeSheetMod.Trace;
        ChargeSheetMod.Trace = lines.Add;
        ChargeSheetMod.WarmUp().Join();
        ChargeSheetMod.Trace = trace;
        T.Ok(lines.Count == 1 && lines[0].StartsWith("warm-up: ") && int.Parse(lines[0].Split(' ')[1]) > 2000 && !lines[0].Contains("could not"),
            $"costs: {string.Join(" | ", lines)}");
    }

    static int Inbox(Bench.Lab lab) => ((System.Collections.ICollection)AccessTools.Field(typeof(SheetSystem), "_inbox").GetValue(lab.Sheets)!).Count;
}
