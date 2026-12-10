using ChargeSheet.Core;
using Meitou.Data.Gameplay;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Carrying;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Crime;
using Meitou.Simulation.Dialogue;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Population;

namespace ChargeSheet.Game;

/// <summary>
/// The sheets of one world (spec sections 3 to 6). Observers and the engage filter only copy what they are told into <see cref="_inbox"/>; every
/// read of the world and every change happens in <see cref="SlowWorld"/>, a serial step, in the order things were told (the engine tells them
/// serially and in a fixed order, so 1 and 4 threads give the same sheets).
/// </summary>
/// <remarks>
/// Cost (0.1.2, ChargeSheetCheck "perf"): the step runs every tick (30 a game second), so a tick with nothing told does no work and allocates
/// nothing; the roster, the papers, the clean-up and the snapshot run once a game minute (about 55 ticks). Blows are kept as values, not objects.
/// </remarks>
internal sealed partial class SheetSystem : ITickSystem, IWorldReady, IModSaveData, IStateHashed, ICrimeObserver, IBountyPaymentObserver,
    IGoodsTakenObserver, IRelationChangeObserver, ICombatEngageFilter, ICombatHitObserver, ICharacterDeathObserver, IHeldStateObserver,
    ICarryObserver, IFactionChangeObserver, IRecruitObserver, ICharacterRemovedObserver, IRaidObserver, IDialogueChoiceObserver
{
    /// <summary>The system's name: also its save entry (<c>meitou-mods/ChargeSheet.dat</c>, entry <c>sheets</c>).</summary>
    internal const string Name = "sheets";

    /// <summary>The system of the world made last (the running one, in the game). The window thread reads only its <see cref="Published"/>.</summary>
    internal static volatile SheetSystem? Current;

    internal readonly PopulationData Data;
    internal bool On = true;
    Options _options = Options.Current;

    /// <summary>Sheets by the character's lasting id (saved).</summary>
    readonly SortedDictionary<ulong, Sheet> _sheets = [];
    /// <summary>The next sheet number to give (saved; numbers are never reused).</summary>
    int _nextNumber = 1;
    /// <summary>Bumped on every change to saved state: the state hash is cached by it.</summary>
    long _version;
    (long Version, ulong Hash) _hashed = (-1, 0);

    /// <summary>What observers told, in the order told. Locked: cheap, and safe if the engine ever calls an observer off its serial step.</summary>
    List<Told> _inbox = [];
    /// <summary>The step's batch: swapped with <see cref="_inbox"/> under the lock, emptied after the step (both lists keep their room).</summary>
    List<Told> _work = [];
    readonly Lock _gate = new();
    /// <summary>The step's start asks, reused.</summary>
    readonly List<EngageAsk> _asks = [];

    /// <summary>The player characters' ids as last seen (an observer that names a character no longer in the table finds its sheet here).</summary>
    readonly Dictionary<CharacterId, ulong> _bySlot = [];
    long _lastSweepDay = long.MinValue;
    long _lastPaperMinute = long.MinValue;
    bool _ready;
    bool _rosterDue = true;

    public SheetSystem(PopulationData data)
    {
        Data = data;
        Current = this;
    }

    // ------------------------------------------------------------------ observers (copy only)

    /// <summary>One thing told: an event (boxed), or a blow kept as a value (most of what a fight tells).</summary>
    internal readonly record struct Told(object? What, Hit Hit);

    void Tell(object what)
    {
        lock (_gate) _inbox.Add(new Told(what, default));
    }

    void TellHit(in Hit hit)
    {
        lock (_gate) _inbox.Add(new Told(null, hit));
    }

    static bool IsPlayer(World world, CharacterId id) =>
        !id.IsNone && world.Characters.TryResolveNext(id, out int s) && world.Characters.Cold(s) is { IsPlayer: true };

    /// <summary>A player character who has a sheet when on the roster: the player's, and not an animal (animals have none).</summary>
    static bool IsPerson(World world, CharacterId id) =>
        !id.IsNone && world.Characters.TryResolveNext(id, out int s) && world.Characters.Cold(s) is { IsPlayer: true } c && !SquadRegistry.IsAnimal(c);

    public void CrimeNoted(World world, in CrimeEvent crime)
    {
        if (On && IsPlayer(world, crime.Culprit)) Tell(crime);
    }

    public void BountyPaid(World world, in BountyPayment payment)
    {
        if (On && IsPlayer(world, payment.Claimant)) Tell(payment);
    }

    public void GoodsTaken(World world, in GoodsTaken take)
    {
        if (On && IsPlayer(world, take.Taker)) Tell(take);
    }

    public void RelationChanged(World world, in RelationChange change)
    {
        int player = world.Player.Faction;
        if (On && player >= 0 && (change.Faction == player || change.Towards == player) && change.Faction != change.Towards) Tell(change);
    }

    /// <summary>
    /// Always allows. A Start ask (serial, once the game's own tests pass) on a player character by a character that is not one is copied for the
    /// next serial step; a Choice ask (any thread) is answered at once and copied nowhere.
    /// </summary>
    public bool Allows(World world, in EngageAsk ask)
    {
        if (ask.Kind == EngageKind.Start && On && IsPerson(world, ask.Target) && !IsPlayer(world, ask.Attacker)) Tell(ask);
        return true;
    }

    /// <summary>A blow between the player's side and another: a blow on one of the player's animals is not kept (an animal has no sheet).</summary>
    public void HitResolved(World world, in CombatHit hit)
    {
        if (!On) return;
        bool byPlayer = IsPlayer(world, hit.Attacker), onPlayer = IsPlayer(world, hit.Victim);
        if (byPlayer == onPlayer || onPlayer && !IsPerson(world, hit.Victim)) return;
        TellHit(new Hit(hit.Tick, hit.Source, hit.Attacker, hit.Victim, byPlayer));
    }

    public void Died(World world, in CharacterDeath death)
    {
        if (On && (IsPerson(world, death.Victim) || death.Victim.IsNone && death.Faction == world.Player.Faction)) Tell(death);
    }

    public void HeldStateChanged(World world, in HeldStateChange change)
    {
        if (On && (change.Before == HeldState.Imprisoned || change.After == HeldState.Imprisoned) && IsPlayer(world, change.Character)) Tell(change);
    }

    public void CarryChanged(World world, in CarryChange change)
    {
        if (On && change.PickedUp && IsPerson(world, change.Carried) && !IsPlayer(world, change.Carrier)) Tell(change);
    }

    /// <summary>Only changes into or out of the player's faction matter (the game reports every recruit, slave sale and defection).</summary>
    public void FactionChanged(World world, in FactionChange change)
    {
        int player = world.Player.Faction;
        if (On && player >= 0 && (change.Before == player || change.After == player)) Tell(change);
    }

    public void RecruitChanged(World world, in RecruitChange change)
    {
        if (On && change.Joined) Tell(change);
    }

    public void Removed(World world, in CharacterRemoved removed)
    {
        if (On && (_bySlot.ContainsKey(removed.Character) || _dropped.ContainsKey(removed.Character))) Tell(removed);
    }

    public void RaidEnded(World world, in RaidEnd raid)
    {
        if (On && raid.FoughtPlayer) Tell(raid);
    }

    public void ChoicePicked(World world, in DialogueChoiceEvent choice)
    {
        // Stored at once: the NPC's answer runs in the same call (DialogueSystem.Choose), before the slow world would take an inbox entry.
        if (On && !choice.Leave && choice.LineId.Length > 0)
            _replies[choice.Npc] = new Reply(choice.Tick, world.GameHours, choice.LineId, Lines.Who(world, choice.Player));
    }

    /// <summary>From the dialogue postfix (serial dialogue step).</summary>
    internal void NoteHostile(SaidLine line) => Tell(line);

    internal void NoteBountyLine(CharacterId speaker, CharacterId target, long tick) => Tell(new BountyLine(tick, speaker, target));

    internal void NoteOpener(CharacterId speaker, Opener opener) => Tell(new OpenerNote(speaker, opener));

    /// <summary>The opener of the speaker's current talk, when the talk's root is the conversation that opener set (read in the dialogue step).</summary>
    internal Opener? OpenerFor(CharacterId speaker, CharacterId npc, string root, double hours)
    {
        foreach (var who in (ReadOnlySpan<CharacterId>)[speaker, npc])
            if (_openers.TryGetValue(who, out var o) && o.Interrupt == root && hours - o.Hours <= OpenerHours) return o;
        return null;
    }

    /// <summary>The player's last reply to <paramref name="npc"/> within a few game minutes (read in the dialogue step).</summary>
    internal Reply? ReplyBefore(CharacterId npc, double hours) =>
        _replies.TryGetValue(npc, out var r) && hours - r.Hours <= ReplyHours ? r : null;

    internal readonly record struct Hit(long Tick, CombatHitSource Source, CharacterId Attacker, CharacterId Victim, bool ByPlayer);
    internal sealed record BountyLine(long Tick, CharacterId Speaker, CharacterId Target);
    internal sealed record OpenerNote(CharacterId Speaker, Opener Opener);

    // ------------------------------------------------------------------ steps

    public void Inputs(World world, IReadOnlyList<SimCommand> commands)
    {
        _options = Options.Current;
        _orders.Clear();
        if (!On) return;
        foreach (var command in commands)
        {
            if (command is not AttackOrder order || order.Tick > world.Tick || !IsPlayer(world, order.Target)) continue;
            foreach (var attacker in order.Attackers)
                if (!IsPlayer(world, attacker)) _orders[(attacker, order.Target)] = order;
        }
    }

    public void Ready(World world, bool fromSave)
    {
        if (world.Start is { Kind: WorldStartKind.Import, SaveFolder: { } folder }) Import(world, folder);
        _ready = true;
        _rosterDue = true;
        _groundDue = true;
    }

    public void SlowWorld(World world)
    {
        if (!On) return;
        try
        {
            Step(world);
        }
        catch (Exception e)
        {
            // A throw here would stop the system for the rest of the world: log once, drop this step's events, go on.
            ChargeSheetMod.Fault("step", e);
            _work.Clear();
        }
    }

    void Step(World world)
    {
        _options = Options.Current;
        long minute = (long)Math.Floor(world.GameHours * 60);
        bool minuteDue = _rosterDue || minute != _lastPaperMinute;
        if (minuteDue) Roster(world, quiet: !_ready || _lastPaperMinute == long.MinValue);

        // The batch: the two lists swap places, so a tick with nothing told copies and allocates nothing.
        lock (_gate)
        {
            if (_inbox.Count > 0) (_inbox, _work) = (_work, _inbox);
        }

        if (_work.Count > 0) Take(world);
        Confirm(world);
        Slavery(world);
        if (minuteDue)
        {
            Papers(world);
            Forget(world);
            PostHeldNotices(world);
            _lastPaperMinute = minute;
            _rosterDue = false;
        }

        long day = (long)Math.Floor(world.GameHours / 24);
        if (day != _lastSweepDay)
        {
            if (_lastSweepDay != long.MinValue) Sweep(world);
            _lastSweepDay = day;
        }

        Publish(world);
    }

    /// <summary>Takes in this step's batch, in the order told.</summary>
    void Take(World world)
    {
        // A player character the roster has not seen yet (joined without a recruit event this minute): the roster first, so nothing told is lost.
        // Animals are never on the roster (they have no sheet), so they never ask for it.
        foreach (var t in _work)
        {
            var id = Mentioned(t);
            if (id.IsNone || _bySlot.ContainsKey(id) || !IsPerson(world, id)) continue;
            Roster(world, quiet: false);
            break;
        }

        // A dialogue line's booking reaches the crime observer before the line itself is noted (both inside RunEffects): the lines first.
        foreach (var t in _work)
            if (t.What is BountyLine b) _bountyLines.Add(b);

        _asks.Clear();
        foreach (var t in _work)
        {
            switch (t.What)
            {
                case null: HitSeen(world, t.Hit); break;
                case CrimeEvent c: Crime(world, c); break;
                case BountyPayment p: Payment(world, p); break;
                case GoodsTaken g: Goods(world, g); break;
                case RelationChange r: Relation(world, r); break;
                case EngageAsk a: _asks.Add(a); break;
                case CharacterDeath d: Death(world, d); break;
                case HeldStateChange h: Held(world, h); break;
                case CarryChange c: Carry(world, c); break;
                case FactionChange f: Left(world, f); break;
                case RecruitChange: _rosterDue = true; break;
                case CharacterRemoved r: Gone(r); break;
                case RaidEnd r: Raid(world, r); break;
                case SaidLine l: _lines.Add(l with { Hours = world.GameHours }); break;
                case OpenerNote o: _openers[o.Speaker] = o.Opener; break;
            }
        }

        _work.Clear();
        SortAsks(_asks);
        foreach (var a in _asks) Ask(world, a);
    }

    /// <summary>The start asks by tick, attacker slot and target slot, keeping the told order among equals (a stable insertion sort: a step has few).</summary>
    static void SortAsks(List<EngageAsk> asks)
    {
        for (int i = 1; i < asks.Count; i++)
        {
            var a = asks[i];
            int j = i - 1;
            while (j >= 0 && Compare(asks[j], a) > 0)
            {
                asks[j + 1] = asks[j];
                j--;
            }

            asks[j + 1] = a;
        }

        static int Compare(in EngageAsk x, in EngageAsk y) =>
            x.Tick != y.Tick ? x.Tick.CompareTo(y.Tick) : x.Attacker.Slot != y.Attacker.Slot ? x.Attacker.Slot.CompareTo(y.Attacker.Slot) : x.Target.Slot.CompareTo(y.Target.Slot);
    }

    /// <summary>The player-side character an event is about (none for the others).</summary>
    static CharacterId Mentioned(in Told t) => t.What switch
    {
        null => t.Hit.ByPlayer ? t.Hit.Attacker : t.Hit.Victim,
        CrimeEvent c => c.Culprit,
        BountyPayment p => p.Claimant,
        GoodsTaken g => g.Taker,
        RelationChange r => r.Cause.Actor,
        EngageAsk a => a.Target,
        CharacterDeath d => d.Victim,
        HeldStateChange h => h.Character,
        CarryChange c => c.Carried,
        _ => CharacterId.None,
    };

    // ------------------------------------------------------------------ the roster: one sheet per player character

    /// <summary>
    /// Every player character (alive, or dead with its body in the world; animals have no sheet) has a sheet: a new one starts with the bounties
    /// the character already has.
    /// </summary>
    void Roster(World world, bool quiet)
    {
        var table = world.Characters;
        // Characters no longer on the roster (left the faction, removed, gone before their event was taken in) stay findable for a while, so
        // the events about them that arrive later still find their sheet.
        foreach (var (id, lasting) in _bySlot) _dropped[id] = (lasting, world.Tick);
        _bySlot.Clear();
        for (int s = 0; s < table.HighWater; s++)
        {
            if (table.Cold(s) is not { IsPlayer: true } c || SquadRegistry.IsAnimal(c)) continue;
            var id = table.IdOf(s);
            if (!table.TryResolveNext(id, out _)) continue;
            ulong lasting = world.LastingIds.GetOrGive(id).Value;
            _bySlot[id] = lasting;
            if (!_sheets.TryGetValue(lasting, out var sheet))
            {
                sheet = new Sheet { Lasting = lasting, Number = _nextNumber++, Copy = 0, SlaveState = c.SlaveState, SlaveOwner = FactionId(c.SlaveOwner) };
                _sheets[lasting] = sheet;
                Write(world, sheet, new Entry { Kind = EntryKind.Started }, notice: false);
                if (c.Bounties is { } ledger)
                {
                    foreach (var b in ledger.Entries)
                    {
                        if (b.Amount <= 0) continue;
                        string faction = FactionId(b.Faction);
                        sheet.Totals[faction] = b.Amount;
                        Write(world, sheet, new Entry
                        {
                            Kind = EntryKind.BountyAtStart, Faction = faction, Amount = b.Amount, Total = b.Amount, Crime = CrimeList(b.Crimes),
                            Duration = Lifetime(b.Amount), Flags = b.Amount >= CrimeTable.Notorious ? EntryFlags.NeverExpires : EntryFlags.None,
                        }, notice: false);
                    }
                }
            }

            if (sheet.Record != (c.RecordId ?? "") || sheet.Name != (c.Name ?? "") || sheet.Platoon != PlatoonOf(world, c)
                || sheet.Dead != (c.Medical?.Dead == true))
            {
                sheet.Record = c.RecordId ?? "";
                sheet.Name = c.Name ?? "";
                sheet.Platoon = PlatoonOf(world, c);
                sheet.Dead = c.Medical?.Dead == true;
                Changed(sheet);
            }
        }

        foreach (var id in _bySlot.Keys) _dropped.Remove(id);
        foreach (var (id, d) in _dropped)
            if (world.Tick - d.Tick > DroppedTicks) _dropped.Remove(id);
        _ = quiet;
    }

    /// <summary>Characters dropped from the roster, with when: findable by <see cref="TryLasting"/> for <see cref="DroppedTicks"/>.</summary>
    readonly Dictionary<CharacterId, (ulong Lasting, long Tick)> _dropped = [];

    const long DroppedTicks = 30 * 60 * 2;

    /// <summary>The lasting id of a player character on the roster, or of one dropped from it lately.</summary>
    bool TryLasting(CharacterId id, out ulong lasting)
    {
        if (_bySlot.TryGetValue(id, out lasting)) return true;
        if (_dropped.TryGetValue(id, out var d)) { lasting = d.Lasting; return true; }
        return false;
    }

    /// <summary>
    /// Once a game day: a sheet whose character is neither on the roster nor still kept by the game, or is kept but no longer the player's, ends
    /// (a missed event never leaves a sheet behind for good).
    /// </summary>
    void Sweep(World world)
    {
        var onRoster = _bySlot.Values.ToHashSet();
        HashSet<LastingId>? kept = null;
        foreach (var lasting in _sheets.Keys.Where(l => !onRoster.Contains(l)).ToList())
        {
            var id = world.LastingIds.Find(new LastingId(lasting));
            bool gone;
            if (!id.IsNone) gone = !world.Characters.TryResolveNext(id, out int s) || world.Characters.Cold(s) is not { IsPlayer: true };
            else gone = !(kept ??= world.LastingIds.KeptIds()).Contains(new LastingId(lasting));
            if (gone && _sheets.Remove(lasting))
            {
                Bump();
                _groundDue = true;
            }
        }
    }

    static int PlatoonOf(World world, CharacterCold c) => c.SquadId >= 0 && world.Squads.Find(c.SquadId) is { } squad ? squad.PlatoonId : -1;

    /// <summary>A character left the player's faction: its sheet ends (its paper reads "No longer kept").</summary>
    void Left(World world, FactionChange f)
    {
        int player = world.Player.Faction;
        if (f.After == player) { _rosterDue = true; return; }
        if (f.Before != player || !TryLasting(f.Character, out ulong lasting)) return;
        if (_sheets.Remove(lasting))
        {
            Bump();
            _groundDue = true;
        }

        _bySlot.Remove(f.Character);
        _dropped.Remove(f.Character);
    }

    /// <summary>The body is gone: the sheet ends. A living player character leaving the world ends its sheet too.</summary>
    void Gone(CharacterRemoved r)
    {
        if (!TryLasting(r.Character, out ulong lasting)) return;
        if (_sheets.Remove(lasting))
        {
            Bump();
            _groundDue = true;
        }

        _bySlot.Remove(r.Character);
        _dropped.Remove(r.Character);
    }

    internal Sheet? SheetOf(CharacterId id) => TryLasting(id, out ulong lasting) && _sheets.TryGetValue(lasting, out var s) ? s : null;

    // ------------------------------------------------------------------ writing entries

    /// <summary>Notices: the last game hour a character got one, per kind of notice.</summary>
    readonly Dictionary<(ulong, int), long> _noticed = [];
    /// <summary>Notices posted this game minute, per kind: past <see cref="NoticesPerMinute"/> they are folded into one line at the minute's end.</summary>
    readonly Dictionary<int, int> _postedThisMinute = [];
    /// <summary>The names whose notices were folded this game minute, in order.</summary>
    readonly List<string> _heldNotices = [];

    /// <summary>Notices of one kind shown one by one in a game minute (a raid on the whole squad would otherwise fill the screen).</summary>
    internal const int NoticesPerMinute = 2;

    /// <summary>Adds an entry (newest last), keeps the sheet's size, and posts its notice.</summary>
    internal void Write(World world, Sheet sheet, Entry e, bool notice = true)
    {
        e.Tick = world.Tick;
        e.Hours = world.GameHours;
        sheet.Entries.Add(e);
        Trim(world, sheet);
        Changed(sheet);
        if (notice) Notice(world, sheet, e);
    }

    /// <summary>A change to an entry already written (an attacker joining, a witness, goods): the sheet's text is rebuilt.</summary>
    internal void Changed(Sheet sheet)
    {
        sheet.Version++;
        Bump();
    }

    void Bump() => _version++;

    void Trim(World world, Sheet sheet)
    {
        int keep = Math.Clamp(_options.Kept, 20, 200);
        if (sheet.Entries.Count <= keep) return;
        var open = new HashSet<string>(StringComparer.Ordinal);
        if (world.LastingIds.Find(new LastingId(sheet.Lasting)) is { IsNone: false } id && world.Characters.TryResolveNext(id, out int s)
            && world.Characters.Cold(s)?.Bounties is { } ledger)
            foreach (var b in ledger.Entries)
                if (b.Amount > 0) open.Add(FactionId(b.Faction));
        sheet.Trim(keep, open);
    }

    void Notice(World world, Sheet sheet, Entry e)
    {
        if (!_options.Notices || Words.NoticeGroup(e.Kind) is not { } group) return;
        long hour = (long)Math.Floor(world.GameHours);
        if (_noticed.TryGetValue((sheet.Lasting, group), out long last) && last == hour) return;
        _noticed[(sheet.Lasting, group)] = hour;
        int posted = _postedThisMinute.GetValueOrDefault(group);
        if (posted >= NoticesPerMinute)
        {
            if (!_heldNotices.Contains(sheet.Name)) _heldNotices.Add(sheet.Name);
            return;
        }

        _postedThisMinute[group] = posted + 1;
        var words = Strings.Current;
        world.Post(words.Fill("sheet.notice", ("name", sheet.Name), ("line", Words.Headline(words, NamesFor(world, e), e))));
    }

    /// <summary>At the end of a game minute: one line for the notices folded in it ("Also new on the charge sheets of A, B, C and 9 others.").</summary>
    void PostHeldNotices(World world)
    {
        _postedThisMinute.Clear();
        if (_heldNotices.Count == 0) return;
        world.Post(Words.HeldNotice(Strings.Current, _heldNotices));
        _heldNotices.Clear();
    }

    // ------------------------------------------------------------------ helpers

    internal string FactionId(int index) => index >= 0 ? Data.FactionId(index) ?? "" : "";

    internal int FactionIndex(string id) => id.Length == 0 ? -1 : Data.FactionIndex(id);

    static double Lifetime(int amount) => amount >= CrimeTable.Notorious ? -1 : CrimeTable.LifetimeHours(amount);

    /// <summary>A crime mask as the engine's code names ("Murder,Assault"): stable words, turned into the game's names when shown.</summary>
    internal static string CrimeList(int mask)
    {
        var names = new List<string>();
        foreach (var code in Enum.GetValues<CrimeCode>())
            if (code != CrimeCode.None && (mask & (1 << (int)code)) != 0) names.Add(code.ToString());
        return string.Join(',', names);
    }

    internal static string CrimeName(CrimeCode code) => code == CrimeCode.None ? "" : code.ToString();

    /// <summary>A town as a name id: a placed town's record id, a player town's name (<c>=</c> first: a name, not an id), or "".</summary>
    internal string TownOf(World world, CampaignTown t)
    {
        if (t.Site >= 0 && t.Site < Data.Sites.Count) return Data.Sites[t.Site].Town.Id;
        if (t.PlayerTown > 0 && world.Buildings.FindTown(t.PlayerTown)?.Name is { Length: > 0 } name) return "=" + name;
        return "";
    }

    internal Person Who(World world, CharacterId id) => Lines.Who(world, id);
}
