using ChargeSheet.Core;
using Meitou.Simulation;
using Meitou.Simulation.Crime;

namespace ChargeSheet.Game;

/// <summary>Crimes, bounties, bounty claims and goods taken (spec 5.1).</summary>
internal sealed partial class SheetSystem
{
    /// <summary>Bounty lines said this tick and the last (an AssignBounty effect): the booking that follows names the speaker.</summary>
    readonly List<BountyLine> _bountyLines = [];

    void Crime(World world, CrimeEvent c)
    {
        if (SheetOf(c.Culprit) is not { } sheet) return;
        switch (c.Kind)
        {
            case CrimeEventKind.Pending:
            {
                var e = new Entry
                {
                    Kind = EntryKind.Crime, Crime = CrimeName(c.Code), Faction = FactionId(c.VictimFaction >= 0 ? c.VictimFaction : c.Faction),
                    Victim = c.Victim.IsNone ? Person.None : Who(world, c.Victim), Building = c.VictimHolder ?? "",
                };
                Write(world, sheet, e);
                sheet.OpenCrime = e;
                break;
            }
            case CrimeEventKind.Witnessed:
            {
                var witness = c.Witness.IsNone ? Person.None : Who(world, c.Witness);
                if (sheet.OpenCrime is { } open && open.Crime == CrimeName(c.Code) && (open.Flags & EntryFlags.Witnessed) == 0)
                {
                    open.Flags |= EntryFlags.Witnessed;
                    open.Other = witness;
                    open.Faction2 = FactionId(c.Faction);
                    Changed(sheet);
                }
                else if (sheet.OpenCrime is not { } same || same.Crime != CrimeName(c.Code))
                {
                    var e = new Entry
                    {
                        Kind = EntryKind.Crime, Crime = CrimeName(c.Code), Faction = FactionId(c.VictimFaction), Other = witness,
                        Faction2 = FactionId(c.Faction), Flags = EntryFlags.Witnessed,
                        Victim = c.Victim.IsNone ? Person.None : Who(world, c.Victim), Building = c.VictimHolder ?? "",
                    };
                    Write(world, sheet, e);
                    sheet.OpenCrime = e;
                }

                break;
            }
            case CrimeEventKind.Booked:
            {
                string faction = FactionId(c.Faction);
                long before = sheet.Totals.GetValueOrDefault(faction);
                sheet.Totals[faction] = c.Amount;
                // Nothing new (the sheet started this step with this bounty already on it): the total is noted, no entry.
                if (c.Amount <= before)
                {
                    Changed(sheet);
                    break;
                }

                var e = new Entry
                {
                    Kind = EntryKind.Bounty, Faction = faction, Amount = Math.Max(0, c.Amount - before), Total = c.Amount, Crime = CrimeName(c.Code),
                    Duration = Lifetime(c.Amount), Other = c.Witness.IsNone ? Person.None : Who(world, c.Witness),
                };
                if (c.Amount >= CrimeTable.Notorious) e.Flags |= EntryFlags.NeverExpires;

                // Booked under another faction's legal system ("booked by the United Cities for the Traders Guild").
                string victim = sheet.OpenCrime is { } open && open.Crime == e.Crime ? open.Faction : FactionId(c.VictimFaction);
                if (victim.Length > 0 && victim != faction) e.Faction2 = victim;

                // A dialogue line's AssignBounty: the speaker booked it.
                if (_bountyLines.FindLast(b => b.Target == c.Culprit && c.Tick - b.Tick <= 2) is { } line)
                {
                    _bountyLines.Remove(line);
                    e.Flags |= EntryFlags.ByDialogue;
                    e.Other = Who(world, line.Speaker);
                }
                else if (c.Witness.IsNone && c.Code == CrimeCode.None)
                {
                    e.Flags |= EntryFlags.ByMod;
                }

                if (sheet.OpenCrime is { } crime && crime.Crime == e.Crime && e.Crime.Length > 0)
                {
                    crime.Flags |= EntryFlags.Booked;
                    crime.Faction2 = faction;
                }

                Write(world, sheet, e);
                break;
            }
            case CrimeEventKind.Expired or CrimeEventKind.Cleared:
            {
                string faction = FactionId(c.Faction);
                sheet.Totals.Remove(faction);
                var why = c.Kind == CrimeEventKind.Expired ? CrimeEndReason.TimerElapsed : c.EndReason;
                Write(world, sheet, new Entry
                {
                    Kind = EntryKind.BountyEnded, Faction = faction, Code = (int)why, Number = c.Kind == CrimeEventKind.Expired ? 1 : 0,
                    Total = c.Amount, Town = TownOf(world, c.EndTown),
                });
                break;
            }
            case CrimeEventKind.Lapsed:
            {
                if (c.EndReason == CrimeEndReason.TimerElapsed && sheet.OpenCrime is { } open && open.Crime == CrimeName(c.Code)
                    && (open.Flags & (EntryFlags.Witnessed | EntryFlags.Booked)) == 0)
                {
                    open.Flags |= EntryFlags.Unseen;
                    Changed(sheet);
                }

                if (sheet.OpenCrime is { } ended && ended.Crime == CrimeName(c.Code)) sheet.OpenCrime = null;
                break;
            }
        }
    }

    void Payment(World world, BountyPayment p)
    {
        if (SheetOf(p.Claimant) is not { } sheet) return;
        Write(world, sheet, new Entry
        {
            Kind = EntryKind.ClaimedBounty, Other = Who(world, p.Target), Faction = FactionId(p.PayingFaction), Amount = p.Amount,
        });
    }

    /// <summary>
    /// Goods taken by hand: added to the character's open theft (same owner, within the game hour), else one "took" entry per owner and place per game
    /// hour that adds up what was taken.
    /// </summary>
    void Goods(World world, GoodsTaken g)
    {
        if (SheetOf(g.Taker) is not { } sheet || g.Units <= 0) return;
        string owner = FactionId(g.OwnerFaction);
        string place = g.Site ?? "";
        if (sheet.OpenCrime is { } open && world.GameHours - open.Hours <= 1 && (open.Faction == owner || owner.Length == 0)
            && (open.Item.Length == 0 || open.Item == g.Record))
        {
            open.Item = g.Record;
            open.Count += g.Units;
            if (open.Building.Length == 0) open.Building = place;
            Changed(sheet);
            return;
        }

        for (int i = sheet.Entries.Count - 1; i >= 0; i--)
        {
            var e = sheet.Entries[i];
            if (world.GameHours - e.Hours > 1) break;
            if (e.Kind != EntryKind.Goods || e.Faction != owner || e.Building != place || e.Item != g.Record) continue;
            e.Count += g.Units;
            if (g.Caught) e.Flags |= EntryFlags.Witnessed;
            Changed(sheet);
            return;
        }

        Write(world, sheet, new Entry
        {
            Kind = EntryKind.Goods, Faction = owner, Building = place, Item = g.Record, Count = g.Units,
            Victim = g.Owner.IsNone ? Person.None : Who(world, g.Owner), Flags = g.Caught ? EntryFlags.Witnessed : EntryFlags.None,
        }, notice: g.Caught);
    }
}
