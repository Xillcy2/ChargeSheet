using ChargeSheet.Core;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Ai;
using Meitou.Simulation;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Crime;
using Meitou.Simulation.Dialogue;
using Meitou.Simulation.Factions;

namespace ChargeSheet.Game;

/// <summary>Why an NPC attacked (spec 5.2), and the dialogue lines and first strikes that explain it.</summary>
internal sealed partial class SheetSystem
{
    const double OpenerHours = 2, ReplyHours = 0.1, LineHours = 1, StrikeHours = 6, GroupHours = 1, CarrierHours = 12;
    /// <summary>Game seconds an allowed start may take to become the attacker's fight.</summary>
    const float ConfirmSeconds = 6;

    /// <summary>This tick's deferred attack orders on player characters, by (attacker, target): goal fights and arrest orders carry a cause.</summary>
    readonly Dictionary<(CharacterId, CharacterId), AttackOrder> _orders = [];
    /// <summary>Allowed starts waiting to become fights, already explained.</summary>
    readonly List<Waiting> _waiting = [];
    /// <summary>Hostile lines said to player squads (from the dialogue postfix), newest last.</summary>
    readonly List<SaidLine> _lines = [];
    readonly Dictionary<CharacterId, Opener> _openers = [];
    readonly Dictionary<CharacterId, Reply> _replies = [];
    /// <summary>The first blow a player character landed on each NPC squad (key: squad id, or -1 - slot without a squad).</summary>
    readonly Dictionary<int, Strike> _strikes = [];
    /// <summary>The entry each attacking squad has on each sheet for the hour: later attackers of the squad join it.</summary>
    readonly Dictionary<(ulong Sheet, int Squad), Entry> _attacks = [];
    /// <summary>Who last carried each player character (lasting id): the caging entry names the carrier.</summary>
    readonly Dictionary<ulong, (Person Who, string Faction, double Hours)> _carriers = [];

    internal sealed record Waiting(CharacterId Attacker, CharacterId Target, Entry Entry, int Squad, long Until);
    internal sealed record Strike(double Hours, Person Striker, Person Struck);

    static int SquadKey(CharacterCold c, CharacterId id) => c.SquadId >= 0 ? c.SquadId : -1 - id.Slot;

    /// <summary>An allowed start: explained now (the attacker's state is as it was when it decided), written once it is really the attacker's fight.</summary>
    void Ask(World world, EngageAsk ask)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(ask.Attacker, out int a) || table.Cold(a) is not { } ac) return;
        if (!table.TryResolveNext(ask.Target, out int t) || table.Cold(t) is not { IsPlayer: true } tc) return;
        if (SheetOf(ask.Target) is not { } sheet) return;
        int squad = SquadKey(ac, ask.Attacker);
        if (_attacks.TryGetValue((sheet.Lasting, squad), out var known) && world.GameHours - known.Hours <= GroupHours)
        {
            Join(sheet, known, Who(world, ask.Attacker));
            return;
        }

        if (WaitingIndex(ask.Attacker, ask.Target) >= 0) return;
        var entry = Explain(world, ask.Attacker, ac, ask.Target, tc, sheet, _orders.GetValueOrDefault((ask.Attacker, ask.Target)), ask.Defensive);
        long until = world.Tick + Math.Max(1, (long)Math.Ceiling(ConfirmSeconds / Math.Max(0.001f, world.TickSeconds)));
        _waiting.Add(new Waiting(ask.Attacker, ask.Target, entry, squad, until));
    }

    /// <summary>Writes the starts that became fights; drops those that did not in time (the target out of reach, the start refused).</summary>
    void Confirm(World world)
    {
        if (_waiting.Count == 0) return;
        var combat = world.SystemOf<CombatSystem>();
        var table = world.Characters;
        for (int i = 0; i < _waiting.Count; i++)
        {
            var w = _waiting[i];
            bool fighting = table.TryResolveNext(w.Attacker, out int a) && table.Cold(a) is { } ac
                && (ac.Running is { } r && r.Target == w.Target
                    || combat is not null && combat.TargetOf(w.Attacker.Slot, w.Attacker.Generation) == (w.Target.Slot, w.Target.Generation));
            if (fighting) WriteAttack(world, w);
            if (fighting || world.Tick > w.Until) _waiting.RemoveAt(i--);
        }
    }

    int WaitingIndex(CharacterId attacker, CharacterId target)
    {
        for (int i = 0; i < _waiting.Count; i++)
            if (_waiting[i].Attacker == attacker && _waiting[i].Target == target) return i;
        return -1;
    }

    void WriteAttack(World world, Waiting w)
    {
        if (SheetOf(w.Target) is not { } sheet) return;
        if (_attacks.TryGetValue((sheet.Lasting, w.Squad), out var known) && world.GameHours - known.Hours <= GroupHours)
        {
            Join(sheet, known, w.Entry.Other);
            return;
        }

        Write(world, sheet, w.Entry);
        _attacks[(sheet.Lasting, w.Squad)] = w.Entry;
    }

    void Join(Sheet sheet, Entry e, Person who)
    {
        if (who.IsNone || who == e.Other || e.Also.Contains(who) || e.Also.Count >= 12) return;
        e.Also.Add(who);
        Changed(sheet);
    }

    void HitSeen(World world, Hit h)
    {
        var table = world.Characters;
        if (h.ByPlayer)
        {
            // A player character's blow on an NPC: the first one on that squad is kept for "your squad hit one of theirs first".
            if (!table.TryResolveNext(h.Victim, out int v) || table.Cold(v) is not { } vc) return;
            int key = SquadKey(vc, h.Victim);
            if (_strikes.TryGetValue(key, out var old) && world.GameHours - old.Hours <= StrikeHours) return;
            _strikes[key] = new Strike(world.GameHours, Who(world, h.Attacker), Who(world, h.Victim));
            return;
        }

        if (SheetOf(h.Victim) is not { } sheet) return;
        if (!table.TryResolveNext(h.Attacker, out int a) || table.Cold(a) is not { } ac) return;
        if (h.Source == CombatHitSource.Execution)
        {
            if (sheet.Entries.LastOrDefault(e => e.Kind == EntryKind.Executed) is { } done && world.GameHours - done.Hours <= GroupHours) return;
            Write(world, sheet, new Entry { Kind = EntryKind.Executed, Other = Who(world, h.Attacker), Faction = FactionId(ac.Faction) });
            return;
        }

        int index = WaitingIndex(h.Attacker, h.Victim);
        if (index >= 0)
        {
            WriteAttack(world, _waiting[index]);
            _waiting.RemoveAt(index);
            return;
        }

        int squad = SquadKey(ac, h.Attacker);
        if (_attacks.TryGetValue((sheet.Lasting, squad), out var known) && world.GameHours - known.Hours <= GroupHours)
        {
            Join(sheet, known, Who(world, h.Attacker));
            return;
        }

        // A fight the start ask never saw (a switch of target, a turret, a fight already running): explained from the first blow.
        if (!table.TryResolveNext(h.Victim, out int t) || table.Cold(t) is not { } tc) return;
        var entry = Explain(world, h.Attacker, ac, h.Victim, tc, sheet, null, false);
        entry.Flags |= EntryFlags.FromBlow;
        Write(world, sheet, entry);
        _attacks[(sheet.Lasting, squad)] = entry;
    }

    /// <summary>
    /// The reason, first match wins (spec 5.2's table; animals are tested before bandits and hostile factions, which every animal would match). A
    /// hostile line the attacker's squad said to the target's squad within the hour is added to the entry whatever the reason.
    /// </summary>
    internal Entry Explain(World world, CharacterId attacker, CharacterCold ac, CharacterId target, CharacterCold tc, Sheet sheet, AttackOrder? order,
        bool defensive)
    {
        var e = new Entry { Kind = EntryKind.Attack, Other = Who(world, attacker), Faction = FactionId(ac.Faction), Note = order?.Cause ?? "" };
        var crimes = world.SystemOf<CrimeSystem>();
        var arrests = world.SystemOf<ArrestSystem>();
        var relations = Data.Relations;
        var memory = world.SystemOf<DialogueSystem>()?.Memory;
        var mind = ac.Ai;
        TaskType goal = mind is { FightTarget: var ft } && ft == target ? mind.FightGoal : mind?.Goal?.Task.Type ?? 0;
        var running = ac.Running;
        bool has(int tag) => memory is not null && ac.SquadId >= 0 && memory.HasShort(world, ac.SquadId, target, tag);
        int booking(int f) => crimes?.Factions.BookingOf(f) ?? -1;

        AttachLine(world, e, attacker, ac, target, tc);

        // 1. An arrest.
        var arrest = arrests?.Arrests.FirstOrDefault(x => x.Guard == attacker && x.Target == target);
        if (order?.Cause == "an arrest" || arrest is not null
            || running is { Row: TaskType.MeleeAttack or TaskType.RangedAttack } && arrests?.Arrests.Any(x => x.Guard == attacker) == true)
        {
            int f = arrest?.Faction ?? ac.Faction;
            e.Code = (int)Reason.Arrest;
            e.Faction = FactionId(f);
            if (tc.Bounties?.BookedFor(relations, f) is { Amount: > 0 } b)
            {
                e.Amount = b.Amount;
                e.Crime = CrimeList(b.Crimes);
                if (b.Faction != f) e.Faction2 = FactionId(b.Faction);
            }

            return e;
        }

        // 2. Bounty hunters.
        if ((goal == TaskType.HuntBounties || e.Note.EndsWith($"({(int)TaskType.HuntBounties})", StringComparison.Ordinal))
            && crimes?.Factions.Hunts(ac.Faction) == true)
        {
            e.Code = (int)Reason.BountyHunters;
            var b = tc.Bounties?.Of(booking(ac.Faction)) is { Claimed: false, Amount: > 0 } own ? own
                : tc.Bounties?.Entries.Where(x => !x.Claimed && x.Amount > 0).OrderByDescending(x => x.Amount).ThenBy(x => x.Faction).FirstOrDefault();
            if (b is not null)
            {
                e.Amount = b.Amount;
                e.Faction2 = FactionId(b.Faction);
                e.Crime = CrimeList(b.Crimes);
            }

            return e;
        }

        // 3. Caught committing a crime just now.
        if (tc.Pending is { } pending && (pending.Witnessed || pending.Booked) || has(MemoryTag.Criminal) || goal == TaskType.AttackTroubleMakers)
        {
            e.Code = (int)Reason.CaughtInCrime;
            if (tc.Pending is { } p)
            {
                e.Crime = CrimeName(p.Code);
                e.Faction2 = FactionId(p.VictimFaction);
            }
            else if (sheet.OpenCrime is { } open)
            {
                e.Crime = open.Crime;
            }

            return e;
        }

        // 4. A disguise seen through: the character wore the attacker's side's uniform and has just been recognised.
        if (tc.DisguiseFaction >= 0 && tc.RecentlyWanted > 0
            && (tc.DisguiseFaction == ac.Faction || booking(tc.DisguiseFaction) >= 0 && booking(tc.DisguiseFaction) == booking(ac.Faction)))
        {
            e.Code = (int)Reason.DisguiseSeen;
            e.Faction2 = FactionId(tc.DisguiseFaction);
            return e;
        }

        // 5. An escaped slave (the owner's side), or an escaped prisoner (the jail's side).
        if (tc.SlaveState == 2 && tc.SlaveOwner >= 0 && (tc.SlaveOwner == ac.Faction || booking(tc.SlaveOwner) >= 0 && booking(tc.SlaveOwner) == booking(ac.Faction)))
        {
            e.Code = (int)Reason.EscapedSlave;
            e.Faction2 = FactionId(tc.SlaveOwner);
            return e;
        }

        if (tc.Escaped && sheet.Entries.LastOrDefault(x => x.Kind == EntryKind.Caged) is { } caged && FactionIndex(caged.Faction) is var jail and >= 0
            && (jail == ac.Faction || booking(jail) >= 0 && booking(jail) == booking(ac.Faction)))
        {
            e.Code = (int)Reason.EscapedPrisoner;
            e.Faction2 = caged.Faction;
            return e;
        }

        // 6. A conversation.
        if (e.Line.Length > 0)
        {
            e.Code = (int)Reason.Conversation;
            return e;
        }

        // 7. A raid or an army on the march.
        var squad = ac.SquadId >= 0 ? world.Squads.Find(ac.SquadId) : null;
        if (squad is { War.IsSet: true } && squad.War is var war)
        {
            e.Code = (int)Reason.Raid;
            e.Town = TownOf(world, war.Town);
            e.Faction2 = FactionId(war.Faction >= 0 ? war.Faction : ac.Faction);
            if (war.Town.PlayerTown > 0) e.Flags |= EntryFlags.Raid;
            return e;
        }

        if (CharacterFacts.Campaign(world, ac) is { } campaign)
        {
            e.Code = (int)Reason.Campaign;
            e.Faction2 = FactionId(campaign.Faction);
            e.Item = campaign.CampaignId;
            return e;
        }

        // 8. Hired.
        if (squad?.Ai is { } board && (board.Contract is not null || !board.MissionEmployer.IsNone))
        {
            e.Code = (int)Reason.Hired;
            if (!board.MissionEmployer.IsNone) e.Third = Who(world, board.MissionEmployer);
            if (board.Contract is { } contract) e.Item = contract.Id;
            return e;
        }

        // 9. The player's squad struck first.
        if ((has(MemoryTag.TempEnemy) || has(MemoryTag.Aggressor)) && _strikes.TryGetValue(SquadKey(ac, attacker), out var strike)
            && world.GameHours - strike.Hours <= StrikeHours)
        {
            e.Code = (int)Reason.FirstStrike;
            e.Third = strike.Striker;
            e.Victim = strike.Struck;
            e.Duration = world.GameHours - strike.Hours;
            return e;
        }

        // 10. Defending.
        if (defensive || order?.Defensive == true
            || goal is TaskType.ProtectAllies or TaskType.ProtectOwnSquad or TaskType.ProtectAlliesStayInTown or TaskType.SelfPreservation)
        {
            e.Code = (int)Reason.Defending;
            e.Number = (int)goal;
            if (e.Note.Length == 0) e.Note = GameCause(ac, target);
            return e;
        }

        // 13. An animal.
        if (SquadRegistry.IsAnimal(ac))
        {
            e.Code = (int)Reason.Animal;
            e.Number = (int)goal;
            e.Item = ac.Race?.StringId ?? "";
            return e;
        }

        // 11. Bandits.
        if (ac.NpcClass == FundamentalType.Bandit)
        {
            e.Code = (int)Reason.Bandits;
            return e;
        }

        // 12. A faction hostile to the player (or at war).
        int seen = ArrestSystem.SeenFaction(tc);
        if (ac.Faction >= 0 && seen >= 0 && relations.Contains(ac.Faction) && relations.Contains(seen)
            && (relations.IsHostile(ac.Faction, seen) || relations.AtWar(ac.Faction, seen)))
        {
            e.Code = (int)Reason.HostileFaction;
            e.Total = (long)Math.Round(relations.Get(ac.Faction, seen));
            e.Count = relations.AtWar(ac.Faction, seen) ? 1 : 0;
            if (LastDrop(e.Faction) is { } drop)
            {
                // The deed (Number) and the kind of cause (Amount: a deed, a crime, trade, a conversation...), as the drop entry keeps them.
                e.Third = drop.Who;
                e.Number = drop.Entry.Code;
                e.Amount = drop.Entry.Number;
                e.Duration = drop.Entry.Hours;
            }

            return e;
        }

        // 14. Unknown: the engine's own cause, when the fight was a deferred order; else what the attacker's own record says about the fight.
        e.Code = (int)Reason.Unknown;
        if (e.Note.Length == 0) e.Note = GameCause(ac, target);
        return e;
    }

    /// <summary>
    /// Why the game itself says the attacker took up this fight, in the words its own logs use: the event log's cause of an AI fight ("its goal
    /// Attacking enemies (16)") or the action log's start ("started by a job as Attacking (4)"). "" when the attacker's record says nothing about a
    /// fight on this target. English, like the engine's cause of a deferred order (<see cref="Entry.Note"/>).
    /// </summary>
    internal static string GameCause(CharacterCold ac, CharacterId target)
    {
        var mind = ac.Ai;
        if (mind is { FightGoal: not TaskType.None } && mind.FightTarget == target) return GoalCause(mind.FightGoal);
        if (ac.Running is not { } run || run.Target != target) return "";
        if (run.Source == TaskSource.Goal && mind?.Goal?.Task.Type is TaskType goal && goal != TaskType.None) return GoalCause(goal);
        return $"started by {SourceText(run.Source)} as {RowText(run.Row)}";
    }

    /// <summary>The engine's cause of a goal's fight (AiSystem.MakeGoalCause): the goal row, with its number.</summary>
    static string GoalCause(TaskType goal) =>
        goal == TaskType.SelfPreservation ? "self preservation: it was threatened" : $"its goal {RowText(goal)}";

    /// <summary>A task row as the game's logs name it: "Attacking enemies (16)".</summary>
    static string RowText(TaskType row) =>
        TaskDataTable.Of(row) is { Text.Length: > 0 } data ? $"{data.Text} ({(int)row})" : $"{row} ({(int)row})";

    /// <summary>What started a task, as the action log says it.</summary>
    static string SourceText(TaskSource source) => source switch
    {
        TaskSource.Order => "an order",
        TaskSource.Goal => "a goal",
        TaskSource.Job => "a job",
        TaskSource.Reaction => "an answer to an attack",
        TaskSource.Npc => "the engine (NPC)",
        _ => source.ToString(),
    };

    /// <summary>The newest relation drop (or hostile crossing) with <paramref name="faction"/> on any sheet, and whose sheet it is.</summary>
    (Entry Entry, Person Who)? LastDrop(string faction)
    {
        (Entry Entry, Person Who)? best = null;
        foreach (var sheet in _sheets.Values)
            for (int i = sheet.Entries.Count - 1; i >= 0; i--)
            {
                var e = sheet.Entries[i];
                if (e.Kind is not (EntryKind.RelationDrop or EntryKind.NowHostile) || e.Faction != faction) continue;
                if (best is null || e.Tick > best.Value.Entry.Tick) best = (e, new Person(sheet.Lasting, sheet.Record, sheet.Name));
                break;
            }

        return best;
    }

    /// <summary>
    /// The newest hostile line the attacker (or its squad) said to the target (or a member of the target's squad) within the hour: the line, its
    /// words, who said it to whom, and why it was said to them.
    /// </summary>
    void AttachLine(World world, Entry e, CharacterId attacker, CharacterCold ac, CharacterId target, CharacterCold tc)
    {
        for (int i = _lines.Count - 1; i >= 0; i--)
        {
            var l = _lines[i];
            if (world.GameHours - l.Hours > LineHours) break;
            bool bySide = l.Speaker == attacker || ac.SquadId >= 0 && l.SpeakerSquad == ac.SquadId;
            bool toSide = l.Target == target || tc.SquadId >= 0 && world.Characters.TryResolveNext(l.Target, out int s)
                && world.Characters.Cold(s)?.SquadId == tc.SquadId;
            if (!bySide || !toSide) continue;
            e.Line = l.Line;
            e.Root = l.Root;
            e.Quote = l.Quote;
            e.Speaker = l.SpeakerWho;
            e.Listener = l.TargetWho;
            e.Clauses = [.. l.Clauses];
            return;
        }
    }

    /// <summary>
    /// Once a game minute: drops what is too old to explain anything. Every reader checks the age itself, so a minute's delay changes nothing; it only
    /// keeps the lists short. (A dictionary may lose entries while it is walked.)
    /// </summary>
    void Forget(World world)
    {
        double now = world.GameHours;
        int old = 0;
        while (old < _lines.Count && now - _lines[old].Hours > LineHours * 2) old++;
        if (old > 0) _lines.RemoveRange(0, old);
        foreach (var (k, v) in _openers) if (now - v.Hours > OpenerHours) _openers.Remove(k);
        foreach (var (k, v) in _replies) if (now - v.Hours > 1) _replies.Remove(k);
        foreach (var (k, v) in _strikes) if (now - v.Hours > StrikeHours) _strikes.Remove(k);
        foreach (var (k, v) in _attacks) if (now - v.Hours > GroupHours) _attacks.Remove(k);
        foreach (var (k, v) in _carriers) if (now - v.Hours > CarrierHours) _carriers.Remove(k);
        foreach (var (k, v) in _noticed) if (now - v > 1) _noticed.Remove(k);
        long tick = world.Tick;
        for (int i = _bountyLines.Count - 1; i >= 0; i--)
            if (tick - _bountyLines[i].Tick > 2) _bountyLines.RemoveAt(i);
    }
}
