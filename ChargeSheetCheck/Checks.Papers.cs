using System.Numerics;
using System.Reflection;
using ChargeSheet;
using ChargeSheet.Core;
using ChargeSheet.Game;
using ChargeSheet.Ui;
using HarmonyLib;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Carrying;
using Meitou.Simulation.Items;
using Meitou.Simulation.Kidnap;

namespace ChargeSheetCheck;

static partial class Checks
{
    static List<ItemInstance> PapersIn(Inventory inv) => inv.All().Where(i => i.Record == SheetSystem.Paper).ToList();

    static void NextMinute(Bench.Lab lab)
    {
        lab.World.GameHours += 1.0 / 60 + 0.0001;
        lab.Step();
    }

    internal static void Papers()
    {
        using var lab = Bench.Make();
        var w = lab.World;
        var beep = lab.Spawn("Beep", lab.Player, true);
        var other = lab.Spawn("Other", lab.Player, true);
        lab.Step();
        var inv = lab.Cold(beep).Inventory!;
        var sheet = lab.Sheet(beep);
        var first = PapersIn(inv);
        T.Ok(first.Count == 1 && first[0].Section == "main" && first[0].TagOf(SheetSystem.TagKey) == $"{sheet.Number}:1" && sheet.Copy == 1,
            $"papers: each player character gets one paper in the main grid, tagged with its sheet and copy ({first.FirstOrDefault()?.TagOf(SheetSystem.TagKey)})");
        T.Ok(!lab.Sheets.PaperMissing && Bench.Db.Find(SheetSystem.Paper) is { } rec && rec.GetInt("item function") == 13 && rec.GetInt("slot") == 7
            && rec.GetFloat("weight kg") == 0 && rec.GetInt("value") == 0 && !rec.GetBool("trade item"), "papers: the record is a weightless, worthless book that cannot be worn or sold");
        T.Ok(first[0].Lock is null, "papers: never locked (a locked item counts as shackles)");
        T.Ok(SheetUi.Hover(lab.Sheets.Published, sheet.Number, 1)[0].Label == "CHARGE SHEET: Beep", "papers: the current copy's tooltip lines show its sheet");

        // Dropped: replaced; the dropped copy is void, and deleted from the ground.
        inv.Remove(first[0]);
        w.GroundItems.Drop(first[0], Vector3.Zero, 0);
        T.Ok(w.GroundItems.All.Any(g => g.Item.Record == SheetSystem.Paper), "papers: (the dropped paper lies on the ground)");
        NextMinute(lab);
        T.Ok(sheet.Copy == 2 && PapersIn(inv).Single().TagOf(SheetSystem.TagKey) == $"{sheet.Number}:2" && !w.GroundItems.All.Any(g => g.Item.Record == SheetSystem.Paper),
            "papers: a dropped paper is replaced next game minute, and the old copy on the ground is deleted");
        T.Ok(SheetUi.Hover(lab.Sheets.Published, sheet.Number, 1)[0].Label.StartsWith("VOID"), "papers: the old copy's tooltip reads VOID");

        // Given to a squadmate: deleted there, replaced here.
        var paper = PapersIn(inv).Single();
        inv.Remove(paper);
        lab.Cold(other).Inventory!.AddTo("main", paper);
        NextMinute(lab);
        T.Ok(sheet.Copy == 3 && PapersIn(lab.Cold(other).Inventory!).Count == 1 && PapersIn(lab.Cold(other).Inventory!)[0].TagOf(SheetSystem.TagKey).StartsWith(lab.Sheet(other).Number + ":"),
            "papers: a paper given to a squadmate is deleted there and replaced here");

        // Being dragged: left alone.
        var held = PapersIn(inv).Single();
        inv.Remove(held);
        w.Player.Held = new HeldItem { Item = held, From = new ItemOwner(default, beep, ""), Section = "main", Grid = inv };
        NextMinute(lab);
        T.Ok(sheet.Copy == 3 && PapersIn(inv).Count == 0, "papers: no new copy while the player drags the paper");
        w.Player.Held = null;
        inv.AddTo("main", held);

        // A full grid: tried again once a cell frees up; the record loses nothing meanwhile.
        inv.Remove(held);
        string filler = Bench.Db.OfType(FcsRecordType.Item).First(r => r.StringId != SheetSystem.Paper && r.GetInt("inventory footprint width", 1) == 1
            && r.GetInt("inventory footprint height", 1) == 1 && r.GetInt("stackable", 1) == 1).StringId;
        var fillers = new List<ItemInstance>();
        while (lab.Bench_Create(filler) is { } item && inv.AddTo("main", item)) fillers.Add(item);
        NextMinute(lab);
        T.Ok(PapersIn(inv).Count == 0 && sheet.Copy == 3, $"papers: a full grid ({fillers.Count} items) gets no paper, and the copy number waits");
        inv.Remove(fillers[^1]);
        NextMinute(lab);
        T.Ok(PapersIn(inv).Count == 1 && sheet.Copy == 4, "papers: the paper arrives once a cell frees up");
        foreach (var f in fillers.Take(fillers.Count - 1)) inv.Remove(f);

        // Controls first, without the patches: the game's strip and loot really take a paper.
        {
            var spare = new Inventory();
            var copy = lab.Bench_Create(SheetSystem.Paper)!;
            spare.AddTo("main", copy);
            var slaverCold = new CharacterCold { Faction = Bench.Faction("Slave Traders"), Inventory = new Inventory(), Name = "Slaver" };
            var strip0 = StripPatch.Target()!;
            strip0.Invoke(new CaptiveSystem(Bench.Data, null), [w, Vector3.Zero, spare, slaverCold,
                Activator.CreateInstance(strip0.GetParameters()[4].ParameterType)!, Array.Empty<string>()]);
            T.Ok(PapersIn(spare).Count == 0, "papers: control: without the patch, slaver processing takes the paper");

            var victim = lab.Spawn("Victim", lab.Player, true);
            var grabber = lab.Spawn("Grabber", Bench.Faction("United Cities"), false);
            var paper0 = lab.Bench_Create(SheetSystem.Paper)!;
            lab.Cold(victim).Inventory!.AddTo("main", paper0);
            TakePatch.Target()!.Invoke(new CarrySystem(GameConstants.Default, new BodyOptions()), [lab.Cold(grabber), lab.Cold(victim), new List<ItemInstance>([paper0])]);
            T.Ok(PapersIn(lab.Cold(grabber).Inventory!).Count == 1, "papers: control: without the patch, an NPC looter takes the paper");
        }

        // Slaver strip and NPC looting keep the paper (the mod's patches, applied for real).
        var harmony = new Harmony("chargesheet.check.papers");
        harmony.Patch(StripPatch.Target()!, new HarmonyMethod(typeof(StripPatch), nameof(StripPatch.Prefix)), new HarmonyMethod(typeof(StripPatch), nameof(StripPatch.Postfix)));
        harmony.Patch(TakePatch.Target()!, new HarmonyMethod(typeof(TakePatch), nameof(TakePatch.Prefix)));
        try
        {
            var junk = lab.Bench_Create(filler)!;
            inv.AddTo("main", junk);
            var slaver = new CharacterCold { Faction = Bench.Faction("Slave Traders"), Inventory = new Inventory(), Name = "Slaver" };
            var strip = StripPatch.Target()!;
            var captives = new CaptiveSystem(Bench.Data, null);
            object stolen = Activator.CreateInstance(strip.GetParameters()[4].ParameterType)!;
            strip.Invoke(captives, [w, Vector3.Zero, inv, slaver, stolen, Array.Empty<string>()]);
            T.Ok(PapersIn(inv).Count == 1 && !inv.Items.Contains(junk), "papers: slaver processing strips the other items and leaves the paper");

            var looter = lab.Spawn("Looter", Bench.Faction("United Cities"), false);
            var loot = lab.Bench_Create(filler)!;
            inv.AddTo("main", loot);
            var carry = new CarrySystem(GameConstants.Default, new BodyOptions());
            var take = TakePatch.Target()!;
            take.Invoke(carry, [lab.Cold(looter), lab.Cold(beep), new List<ItemInstance>([PapersIn(inv).Single(), loot])]);
            T.Ok(PapersIn(inv).Count == 1 && PapersIn(lab.Cold(looter).Inventory!).Count == 0 && lab.Cold(looter).Inventory!.All().Contains(loot),
                "papers: an NPC looting the body takes other things, never the paper");
        }
        finally
        {
            harmony.UnpatchAll("chargesheet.check.papers");
        }

    }

    static ItemInstance? Bench_Create(this Bench.Lab lab, string record) => Bench.Data.Items.Create(record);
}
