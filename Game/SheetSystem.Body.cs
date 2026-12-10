using ChargeSheet.Core;
using Meitou.Data.Gameplay;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Carrying;
using Meitou.Simulation.Crime;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Population;

namespace ChargeSheet.Game;

/// <summary>Carried off, caged, let out, enslaved, executed, dead; relation drops, wars, raids (spec 5.4, 5.5).</summary>
internal sealed partial class SheetSystem
{
    void Carry(World world, CarryChange c)
    {
        if (SheetOf(c.Carried) is not { } sheet) return;
        var carrier = Who(world, c.Carrier);
        string faction = world.Characters.TryResolveNext(c.Carrier, out int s) && world.Characters.Cold(s) is { } cc ? FactionId(cc.Faction) : "";
        _carriers[sheet.Lasting] = (carrier, faction, world.GameHours);
        if (sheet.Entries.LastOrDefault(e => e.Kind == EntryKind.Carried) is { } last && world.GameHours - last.Hours <= GroupHours && last.Other == carrier)
            return;

        var e = new Entry { Kind = EntryKind.Carried, Other = carrier, Faction = faction };
        // The reason the carrier's squad attacked, when one of its members did within six hours.
        if (world.Characters.TryResolveNext(c.Carrier, out int k) && world.Characters.Cold(k) is { } kc
            && _attacks.TryGetValue((sheet.Lasting, SquadKey(kc, c.Carrier)), out var attack) && world.GameHours - attack.Hours <= GroupHours)
            e.Number = attack.Code;
        else if (sheet.Entries.LastOrDefault(x => x.Kind == EntryKind.Attack && x.Faction == faction && world.GameHours - x.Hours <= StrikeHours) is { } same)
            e.Number = same.Code;
        Write(world, sheet, e);
    }

    void Held(World world, HeldStateChange h)
    {
        if (SheetOf(h.Character) is not { } sheet) return;
        if (!world.Characters.TryResolveNext(h.Character, out int s) || world.Characters.Cold(s) is not { } tc) return;
        var cage = h.Fixture is { } id ? world.Fixtures.Find(id) : null;
        Person by = h.By.IsNone ? Person.None : Who(world, h.By);

        if (h.After == HeldState.Imprisoned)
        {
            int owner = cage?.Owner ?? -1;
            if (by.IsNone && _carriers.TryGetValue(sheet.Lasting, out var carried) && world.GameHours - carried.Hours <= CarrierHours) by = carried.Who;
            var e = new Entry
            {
                Kind = EntryKind.Caged, Code = (int)h.Cause, Faction = FactionId(owner), Other = by,
                Town = cage is { Site: >= 0 } c && c.Site < Data.Sites.Count ? Data.Sites[c.Site].Town.Id : "",
            };
            int booking = world.SystemOf<CrimeSystem>()?.Factions.BookingOf(owner) ?? -1;
            if (owner < 0 || booking < 0) e.Flags |= EntryFlags.Captive;
            if (owner >= 0 && tc.Bounties?.BookedFor(Data.Relations, owner) is { Amount: > 0 } b)
            {
                e.Amount = b.Amount;
                e.Crime = CrimeList(b.Crimes);
            }

            e.Duration = tc.SentenceLength >= FixtureRegistry.LifeSentence ? -1 : tc.SentenceLength;
            if ((e.Flags & EntryFlags.Captive) == 0) e.Bail = world.SystemOf<ArrestSystem>()?.BailFor(world, tc) ?? 0;
            Write(world, sheet, e);
            return;
        }

        string jail = cage is { Owner: >= 0 } f ? FactionId(f.Owner) : sheet.Entries.LastOrDefault(x => x.Kind == EntryKind.Caged)?.Faction ?? "";
        bool escaped = h.Cause == HeldCause.GotOut || h.Cause == HeldCause.Lifted && tc.Escaped;
        Write(world, sheet, escaped
            ? new Entry { Kind = EntryKind.Escaped, Code = 0, Faction = jail, Other = by }
            : new Entry { Kind = EntryKind.Released, Code = (int)h.Cause, Faction = jail, Other = by });
    }

    void Death(World world, CharacterDeath d)
    {
        var sheet = SheetOf(d.Victim);
        if (sheet is null && d.Victim.IsNone)
            sheet = _sheets.Values.Where(x => !x.Dead && x.Platoon == d.Platoon && x.Record == d.Record).OrderBy(x => x.Number).FirstOrDefault();
        if (sheet is null) return;

        var e = new Entry
        {
            Kind = EntryKind.Died, Code = (int)d.Site, Number = (int)d.Cause, Faction = FactionId(d.KillerFaction),
            Other = d.Killer.IsNone ? Person.None : Who(world, d.Killer),
        };
        if (d.OffScreen) e.Flags |= EntryFlags.OffScreen;
        if (e.Other.IsNone && d.Site is DeathSite.Eaten && _carriers.TryGetValue(sheet.Lasting, out var carrier)
            && world.GameHours - carrier.Hours <= CarrierHours)
        {
            e.Other = carrier.Who;
            if (e.Faction.Length == 0) e.Faction = carrier.Faction;
        }

        sheet.Dead = true;
        Write(world, sheet, e);
    }

    /// <summary>Slavery has no observer: each step compares the slave state and owner with what the sheet last saw (cheaply: see below).</summary>
    void Slavery(World world)
    {
        var table = world.Characters;
        foreach (var (id, lasting) in _bySlot)
        {
            if (!_sheets.TryGetValue(lasting, out var sheet) || !table.TryResolveNext(id, out int s) || table.Cold(s) is not { } c) continue;
            byte now = c.SlaveState;
            // Every tick for every sheet: the owner's index is compared first, its name only when it moved.
            if (now == sheet.SlaveState && c.SlaveOwner == sheet.SlaveOwnerSeen) continue;
            sheet.SlaveOwnerSeen = c.SlaveOwner;
            string owner = FactionId(c.SlaveOwner);
            if (now == sheet.SlaveState && owner == sheet.SlaveOwner) continue;

            byte was = sheet.SlaveState;
            string before = sheet.SlaveOwner;
            sheet.SlaveState = now;
            sheet.SlaveOwner = owner;
            Changed(sheet);
            if (now == 1 && (was != 1 || owner != before))
                Write(world, sheet, new Entry { Kind = EntryKind.Enslaved, Faction = owner, Faction2 = was == 1 ? before : "" });
            else if (now == 2 && was == 1)
                Write(world, sheet, new Entry { Kind = EntryKind.Escaped, Code = 1, Faction = before });
            else if (now is 0 or 3 && was is 1 or 2)
                Write(world, sheet, new Entry { Kind = EntryKind.Freed, Faction = before });
        }
    }

    /// <summary>
    /// A drop of a faction's relation with the player that a player character's deed caused goes on that character's sheet, one entry per faction
    /// per game hour (added up); crossing into hostility is its own entry; wars go on every sheet.
    /// </summary>
    void Relation(World world, RelationChange r)
    {
        int player = world.Player.Faction;
        int other = r.Faction == player ? r.Towards : r.Faction;
        string faction = FactionId(other);
        if (faction.Length == 0) return;

        if (r.Cause.Type is RelationCauseType.WarDeclared or RelationCauseType.WarEnded)
        {
            int code = r.Cause.Type == RelationCauseType.WarDeclared ? 1 : 0;
            foreach (var sheet in _sheets.Values)
            {
                if (sheet.Entries.LastOrDefault(e => e.Kind == EntryKind.War && e.Faction == faction) is { } last && last.Code == code
                    && world.GameHours - last.Hours <= GroupHours) continue;
                Write(world, sheet, new Entry { Kind = EntryKind.War, Code = code, Faction = faction });
            }

            return;
        }

        if (!_options.Relations || r.After >= r.Before || SheetOf(r.Cause.Actor) is not { } owner) return;
        long before = (long)Math.Round(r.Before), after = (long)Math.Round(r.After);
        bool grouped = false;
        for (int i = owner.Entries.Count - 1; i >= 0; i--)
        {
            var e = owner.Entries[i];
            if (world.GameHours - e.Hours > GroupHours) break;
            if (e.Kind != EntryKind.RelationDrop || e.Faction != faction) continue;
            e.Total = after;
            e.Count++;
            e.Flags |= EntryFlags.Grouped;
            Changed(owner);
            grouped = true;
            break;
        }

        if (!grouped && before != after)
            Write(world, owner, new Entry
            {
                Kind = EntryKind.RelationDrop, Faction = faction, Amount = before, Total = after, Code = (int)r.Cause.Deed, Number = (int)r.Cause.Type,
                Victim = r.Cause.Target.IsNone ? Person.None : Who(world, r.Cause.Target), Count = 1,
            });

        // The crossing keeps the deed that made it (a hostile faction's attack names the newest of these entries, and this one comes last).
        if (r.Before > FactionRelations.HostileThreshold && r.After <= FactionRelations.HostileThreshold)
            Write(world, owner, new Entry
            {
                Kind = EntryKind.NowHostile, Faction = faction, Total = after, Code = (int)r.Cause.Deed, Number = (int)r.Cause.Type,
                Victim = r.Cause.Target.IsNone ? Person.None : Who(world, r.Cause.Target),
            });
    }

    /// <summary>A raid that fought the player ended: said on the sheets of those it attacked within two days.</summary>
    void Raid(World world, RaidEnd r)
    {
        string faction = FactionId(r.Faction);
        foreach (var sheet in _sheets.Values)
        {
            if (!sheet.Entries.Any(e => e.Kind == EntryKind.Attack && e.Code == (int)Reason.Raid && (e.Faction == faction || e.Faction2 == faction)
                    && world.GameHours - e.Hours <= 48)) continue;
            Write(world, sheet, new Entry { Kind = EntryKind.RaidEnded, Code = (int)r.Outcome, Faction = faction, Town = TownOf(world, r.Town) });
        }
    }
}
