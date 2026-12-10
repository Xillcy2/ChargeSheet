using ChargeSheet;
using ChargeSheet.Core;
using ChargeSheet.Game;
using Meitou.Data.Gameplay;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Carrying;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Crime;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Population;

namespace ChargeSheetCheck;

static partial class Checks
{
    static string Text(Bench.Lab lab, Entry e) =>
        string.Join(" / ", Words.Body(Strings.Current, lab.Sheets.NamesFor(lab.World, e), e).Prepend(Words.Headline(Strings.Current, lab.Sheets.NamesFor(lab.World, e), e)));

    static Entry Last(Bench.Lab lab, CharacterId id, EntryKind kind) => lab.Sheet(id).Entries.Last(e => e.Kind == kind);

    static bool Has(Bench.Lab lab, CharacterId id, EntryKind kind) => lab.Sheet(id).Entries.Any(e => e.Kind == kind);

    internal static void Crimes()
    {
        using var lab = Bench.Make();
        var w = lab.World;
        int hn = Bench.Faction("The Holy Nation"), uc = Bench.Faction("United Cities");
        var beep = lab.Spawn("Beep", lab.Player, true, "17-gamedata.quack");
        var wanted = lab.Spawn("Wanted", lab.Player, true, "17-gamedata.quack");
        var guard = lab.Spawn("Guard", uc, false);
        int before = lab.Crimes.AssignBounty(w, wanted, uc, 3000);
        lab.Step();
        T.Ok(Has(lab, beep, EntryKind.Started) && lab.Sheets.Published.Sheets.Count == 2, "crimes: every player character gets a sheet that starts with 'Sheet started'");
        T.Ok(!Has(lab, wanted, EntryKind.Bounty), "crimes: a booking already counted in the bounty a sheet starts with is not written twice");
        T.Ok(before == 3000 && Has(lab, wanted, EntryKind.BountyAtStart) && Text(lab, Last(lab, wanted, EntryKind.BountyAtStart)).Contains("3,000"),
            $"crimes: a bounty already there when the sheet starts is written ({Text(lab, Last(lab, wanted, EntryKind.BountyAtStart))})");

        lab.Sheets.CrimeNoted(w, new CrimeEvent(w.Tick, CrimeEventKind.Pending, beep, CrimeCode.Theft, uc, 0, CharacterId.None) { VictimFaction = uc });
        lab.Sheets.GoodsTaken(w, new GoodsTaken(w.Tick, beep, uc, CharacterId.None, "", Item(), 2, true));
        lab.Sheets.CrimeNoted(w, new CrimeEvent(w.Tick, CrimeEventKind.Witnessed, beep, CrimeCode.Theft, uc, 0, guard));
        lab.Sheets.CrimeNoted(w, new CrimeEvent(w.Tick, CrimeEventKind.Booked, beep, CrimeCode.Theft, uc, 300, guard));
        lab.Step();
        var crime = Last(lab, beep, EntryKind.Crime);
        T.Ok((crime.Flags & (EntryFlags.Witnessed | EntryFlags.Booked)) == (EntryFlags.Witnessed | EntryFlags.Booked) && crime.Count == 2 && crime.Other.Name == "Guard",
            $"crimes: Pending, goods, Witnessed and Booked fill one crime entry ({Text(lab, crime)})");
        var booked = Last(lab, beep, EntryKind.Bounty);
        T.Ok(booked.Amount == 300 && booked.Total == 300 && booked.Duration > 0 && Text(lab, booked).Contains("Lasts"), $"crimes: the bounty with its length ({Text(lab, booked)})");

        // The game's order: AssignBounty tells the crime observers inside RunEffects, before the dialogue postfix notes the line.
        lab.Sheets.CrimeNoted(w, new CrimeEvent(w.Tick, CrimeEventKind.Booked, beep, CrimeCode.None, uc, 10300, CharacterId.None));
        lab.Sheets.NoteBountyLine(guard, beep, w.Tick);
        lab.Step();
        var big = Last(lab, beep, EntryKind.Bounty);
        T.Ok((big.Flags & (EntryFlags.ByDialogue | EntryFlags.NeverExpires)) == (EntryFlags.ByDialogue | EntryFlags.NeverExpires) && big.Amount == 10000
            && big.Other.Name == "Guard", $"crimes: a booking by a dialogue line names the speaker; 10,000 or more never expires ({Text(lab, big)})");

        lab.Sheets.CrimeNoted(w, new CrimeEvent(w.Tick, CrimeEventKind.Pending, beep, CrimeCode.Assault, hn, 0, CharacterId.None) { VictimFaction = hn });
        lab.Sheets.CrimeNoted(w, new CrimeEvent(w.Tick, CrimeEventKind.Booked, beep, CrimeCode.Assault, uc, 10800, CharacterId.None) { VictimFaction = hn });
        lab.Step();
        T.Ok(Last(lab, beep, EntryKind.Bounty).Faction2 == Bench.Data.FactionId(hn) && Text(lab, Last(lab, beep, EntryKind.Bounty)).Contains("books bounties for"),
            $"crimes: a booking under another faction's law says so ({Text(lab, Last(lab, beep, EntryKind.Bounty))})");

        lab.Sheets.CrimeNoted(w, new CrimeEvent(w.Tick, CrimeEventKind.Pending, beep, CrimeCode.Trespassing, hn, 0, CharacterId.None) { VictimFaction = hn });
        lab.Sheets.CrimeNoted(w, new CrimeEvent(w.Tick, CrimeEventKind.Lapsed, beep, CrimeCode.Trespassing, hn, 0, CharacterId.None) { EndReason = CrimeEndReason.TimerElapsed });
        lab.Step();
        T.Ok((Last(lab, beep, EntryKind.Crime).Flags & EntryFlags.Unseen) != 0 && Text(lab, Last(lab, beep, EntryKind.Crime)).Contains("Nobody saw it"),
            $"crimes: a crime nobody saw lapses with 'no bounty' ({Text(lab, Last(lab, beep, EntryKind.Crime))})");

        var reasons = Enum.GetValues<CrimeEndReason>();
        foreach (var why in reasons)
            lab.Sheets.CrimeNoted(w, new CrimeEvent(w.Tick, CrimeEventKind.Cleared, beep, CrimeCode.None, uc, 700, CharacterId.None) { EndReason = why });
        lab.Sheets.CrimeNoted(w, new CrimeEvent(w.Tick, CrimeEventKind.Expired, beep, CrimeCode.None, uc, 700, CharacterId.None));
        lab.Step();
        var ended = lab.Sheet(beep).Entries.Where(e => e.Kind == EntryKind.BountyEnded).ToList();
        T.Ok(ended.Count == reasons.Length + 1 && ended.Select(e => e.Code).Distinct().Count() == reasons.Length
            && ended.All(e => !Text(lab, e).Contains('[')), $"crimes: every end reason and expiry written ({string.Join(" | ", ended.Take(3).Select(e => Text(lab, e)))} ...)");

        lab.Sheets.BountyPaid(w, new BountyPayment(w.Tick, beep, guard, uc, 1500));
        lab.Sheets.GoodsTaken(w, new GoodsTaken(w.Tick, beep, hn, CharacterId.None, "", Item(), 1, false));
        lab.Sheets.GoodsTaken(w, new GoodsTaken(w.Tick, beep, hn, CharacterId.None, "", Item(), 3, false));
        lab.Step();
        T.Ok(Has(lab, beep, EntryKind.ClaimedBounty) && Last(lab, beep, EntryKind.Goods).Count == 4,
            $"crimes: a bounty claimed; goods taken in the hour add up ({Text(lab, Last(lab, beep, EntryKind.Goods))})");

        var messages = lab.Messages().Where(m => m.Contains("charge sheet")).ToList();
        T.Ok(messages.Count is > 0 and <= 2 && messages.All(m => !m.Contains('[')), $"crimes: notices, at most one per kind per hour ({messages.Count}: {messages.FirstOrDefault()})");

        Options.Current = new Options { Kept = 20 };
        for (int i = 0; i < 40; i++)
            lab.Sheets.CrimeNoted(w, new CrimeEvent(w.Tick, CrimeEventKind.Pending, beep, CrimeCode.Trespassing, hn, 0, CharacterId.None) { VictimFaction = hn });
        lab.Step();
        Options.Current = new Options();
        var kept = lab.Sheet(wanted);
        T.Ok(lab.Sheet(beep).Entries.Count == 20, $"crimes: a sheet keeps the newest entries it is set to keep ({lab.Sheet(beep).Entries.Count})");
        T.Ok(kept.Entries.Any(e => e.Kind == EntryKind.BountyAtStart), "crimes: entries about an open bounty are kept");

        // 1 and 4 threads, and the mod off.
        var (one, four) = (Scenario(1), Scenario(4));
        T.Ok(one == four && one != 0, $"threads: the same events give the same sheets with 1 and 4 threads ({one:X16})");
    }

    static string Item() => Bench.Db.OfType(Meitou.Data.Fcs.FcsRecordType.Item).First(r => r.Name == "Hashish").StringId;

    static ulong Scenario(int threads)
    {
        using var lab = Bench.Make(threads: threads);
        var w = lab.World;
        var a = lab.Spawn("A", lab.Player, true);
        var b = lab.Spawn("B", Bench.Faction("United Cities"), false);
        lab.Step();
        lab.Sheets.CrimeNoted(w, new CrimeEvent(w.Tick, CrimeEventKind.Pending, a, CrimeCode.Theft, 1, 0, CharacterId.None));
        lab.Sheets.Allows(w, new EngageAsk(w.Tick, b, a, EngageKind.Start, false, false));
        lab.Cold(b).Running = new Meitou.Simulation.Ai.RunningTask(CharacterTask.Attack, Meitou.Data.Gameplay.Ai.TaskType.DefeatSquad,
            Meitou.Simulation.Ai.TaskSource.Order, -1, a, null, w.Tick);
        lab.Step();
        var h = new StateHasher();
        lab.Sheets.Hash(ref h);
        return h.Value;
    }

    internal static void Body()
    {
        using var lab = Bench.Make();
        var w = lab.World;
        int uc = Bench.Faction("United Cities");
        var beep = lab.Spawn("Beep", lab.Player, true);
        var other = lab.Spawn("Other", lab.Player, true);
        var samurai = lab.Spawn("Samurai", uc, false);
        lab.Step();

        lab.Sheets.CarryChanged(w, new CarryChange(w.Tick, samurai, beep, true));
        lab.Step();
        T.Ok(Has(lab, beep, EntryKind.Carried) && Text(lab, Last(lab, beep, EntryKind.Carried)).Contains("Samurai"), $"body: carried off ({Text(lab, Last(lab, beep, EntryKind.Carried))})");

        lab.Cold(beep).SentenceLength = 30;
        lab.Sheets.HeldStateChanged(w, new HeldStateChange(w.Tick, beep, HeldState.None, HeldState.Imprisoned, null));
        lab.Step();
        var caged = Last(lab, beep, EntryKind.Caged);
        T.Ok(caged.Other.Name == "Samurai" && (caged.Flags & EntryFlags.Captive) != 0, $"body: caged, brought by the carrier; a cage of no faction is captivity ({Text(lab, caged)})");

        lab.Sheets.HeldStateChanged(w, new HeldStateChange(w.Tick, beep, HeldState.Imprisoned, HeldState.None, null) { Cause = HeldCause.Bailed });
        lab.Sheets.HeldStateChanged(w, new HeldStateChange(w.Tick, other, HeldState.Imprisoned, HeldState.None, null) { Cause = HeldCause.GotOut });
        lab.Step();
        T.Ok(Last(lab, beep, EntryKind.Released).Code == (int)HeldCause.Bailed && Has(lab, other, EntryKind.Escaped),
            $"body: let out (bail) and got out alone ({Text(lab, Last(lab, beep, EntryKind.Released))} | {Text(lab, Last(lab, other, EntryKind.Escaped))})");

        var c = lab.Cold(beep);
        (c.SlaveState, c.SlaveOwner) = (1, uc);
        lab.Step();
        (c.SlaveState, c.SlaveOwner) = (2, uc);
        lab.Step();
        (c.SlaveState, c.SlaveOwner) = (3, -1);
        lab.Step();
        T.Ok(Has(lab, beep, EntryKind.Enslaved) && Last(lab, beep, EntryKind.Escaped).Code == 1 && Has(lab, beep, EntryKind.Freed),
            "body: enslaved, ran away, free again (read from the slave state each step)");

        lab.Sheets.HitResolved(w, Hit(CombatHitSource.Execution, samurai, beep, w.Tick));
        lab.Sheets.Died(w, new CharacterDeath(w.Tick, beep, "rec-Beep", lab.Player, 0, DeathCause.VitalPart, DeathSite.Execution, samurai, uc));
        lab.Sheets.CarryChanged(w, new CarryChange(w.Tick, samurai, other, true));
        lab.Sheets.Died(w, new CharacterDeath(w.Tick, other, "rec-Other", lab.Player, 0, DeathCause.Eaten, DeathSite.Eaten, CharacterId.None, -1));
        lab.Step();
        T.Ok(Has(lab, beep, EntryKind.Executed) && Text(lab, Last(lab, beep, EntryKind.Died)).Contains("Executed by Samurai")
            && Text(lab, Last(lab, other, EntryKind.Died)).Contains("Eaten by Samurai"),
            $"body: executed while caged; eaten while down names who carried it off ({Text(lab, Last(lab, other, EntryKind.Died))})");

        var off = lab.Spawn("Far", lab.Player, true);
        lab.Step();
        lab.Sheets.Died(w, new CharacterDeath(w.Tick, off, "rec-Far", lab.Player, 0, DeathCause.VitalPart, DeathSite.OffScreenFight, CharacterId.None, uc));
        lab.Step();
        T.Ok(Text(lab, Last(lab, off, EntryKind.Died)).Contains("off screen"), $"body: died off screen ({Text(lab, Last(lab, off, EntryKind.Died))})");

        lab.Sheets.FactionChanged(w, new FactionChange(w.Tick, other, lab.Player, uc));
        lab.Sheets.Removed(w, new CharacterRemoved(w.Tick, off, "rec-Far", lab.Player, 0, true));
        lab.Step();
        T.Ok(lab.Sheets.SheetOf(other) is null && lab.Sheets.SheetOf(off) is null && lab.Sheets.Published.Sheets.Count == 1,
            "body: a character who left the faction and a body removed lose their sheets");

        // The roster runs first in a step and a character who left is no longer on it: its event, taken in after, still ends its sheet.
        // (In the bench the earlier events left those characters' table rows as they were: make them what the game would.)
        lab.Cold(other).IsPlayer = false;
        lab.Cold(off).IsPlayer = false;
        var gone = lab.Spawn("Gone", lab.Player, true);
        Bench.SetPrivate(lab.Sheets, "_rosterDue", true);
        lab.Step();
        T.Ok(lab.Sheets.SheetOf(gone) is not null, "body: (a new squadmate has a sheet)");
        lab.Cold(gone).IsPlayer = false;
        lab.Cold(gone).Faction = uc;
        Bench.SetPrivate(lab.Sheets, "_rosterDue", true);
        lab.Sheets.FactionChanged(w, new FactionChange(w.Tick, gone, lab.Player, uc));
        lab.Step();
        int count = lab.Sheets.Published.Sheets.Count;
        lab.Step();
        T.Ok(count == 1 && lab.Sheets.Published.Sheets.Count == 1 && lab.Sheets.SheetOf(gone) is null && !lab.Sheets.Published.Sheets.Values.Any(v => v.Name == "Gone"),
            "body: a character the roster dropped before its faction change was taken in still loses its sheet");
    }

    internal static CombatHit Hit(CombatHitSource source, CharacterId attacker, CharacterId victim, long tick) =>
        new(tick, source, attacker, victim, 0, 0, 0, default, default, default, default, 0, 0, false, true, true, false);

    internal static void Relations()
    {
        using var lab = Bench.Make();
        var w = lab.World;
        int uc = Bench.Faction("United Cities");
        var beep = lab.Spawn("Beep", lab.Player, true);
        var other = lab.Spawn("Other", lab.Player, true);
        var noble = lab.Spawn("Noble", uc, false);
        lab.Step();
        var hit = new RelationCause(RelationCauseType.Deed, RelationEventKind.Hit, beep, noble);
        lab.Sheets.RelationChanged(w, new RelationChange(w.Tick, uc, lab.Player, 0, -10, hit));
        lab.Sheets.RelationChanged(w, new RelationChange(w.Tick, uc, lab.Player, -10, -25, hit));
        lab.Sheets.RelationChanged(w, new RelationChange(w.Tick, uc, lab.Player, -25, -35, hit));
        lab.Step();
        var drop = Last(lab, beep, EntryKind.RelationDrop);
        T.Ok(drop.Count == 3 && drop.Amount == 0 && drop.Total == -35 && (drop.Flags & EntryFlags.Grouped) != 0,
            $"relations: drops within the hour add up into one entry ({Text(lab, drop)})");
        T.Ok(Has(lab, beep, EntryKind.NowHostile) && !Has(lab, other, EntryKind.RelationDrop), "relations: crossing into hostility is its own entry; only the doer's sheet");

        lab.Sheets.RelationChanged(w, new RelationChange(w.Tick, uc, lab.Player, -35, -40, new RelationCause(RelationCauseType.WarDeclared, 0, CharacterId.None, CharacterId.None)));
        lab.Step();
        T.Ok(Has(lab, beep, EntryKind.War) && Has(lab, other, EntryKind.War), "relations: a war goes on every sheet");

        Options.Current = new Options { Relations = false };
        w.GameHours += 2;
        lab.Sheets.RelationChanged(w, new RelationChange(w.Tick, uc, lab.Player, -40, -50, hit));
        lab.Step();
        Options.Current = new Options();
        T.Ok(lab.Sheet(beep).Entries.Count(e => e.Kind == EntryKind.RelationDrop) == 1, "relations: the setting switches relation drops off");
    }
}
