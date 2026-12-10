namespace ChargeSheet.Core;

/// <summary>
/// What an entry is about. Saved as a number: append new kinds, never renumber or reuse one.
/// </summary>
internal enum EntryKind : ushort
{
    None = 0,
    /// <summary>A crime set on the character (CrimeEventKind.Pending). Later events fill in the witness, the goods and "nobody saw it".</summary>
    Crime = 1,
    /// <summary>A bounty raised (Booked).</summary>
    Bounty = 2,
    /// <summary>A bounty that ended (Expired or Cleared).</summary>
    BountyEnded = 3,
    /// <summary>A bounty the character already had when its sheet started (a load of a save made without the mod, a recruit).</summary>
    BountyAtStart = 4,
    /// <summary>Goods taken by hand that no crime entry took in.</summary>
    Goods = 5,
    /// <summary>An NPC attacked the character; <see cref="Entry.Code"/> is the <see cref="Reason"/>.</summary>
    Attack = 6,
    /// <summary>Knocked out and carried off.</summary>
    Carried = 7,
    /// <summary>Put in a cage (or taken captive by a faction that keeps no jail).</summary>
    Caged = 8,
    /// <summary>Out of a cage: <see cref="Entry.Code"/> is the engine's HeldCause.</summary>
    Released = 9,
    /// <summary>Enslaved (a slave owner set).</summary>
    Enslaved = 10,
    /// <summary>No longer a slave.</summary>
    Freed = 11,
    /// <summary>Executed while caged (the blow).</summary>
    Executed = 12,
    /// <summary>Died: <see cref="Entry.Code"/> is the death site, <see cref="Entry.Number"/> the medical cause.</summary>
    Died = 13,
    /// <summary>A faction likes the player less because of the character.</summary>
    RelationDrop = 14,
    /// <summary>A faction became hostile (a threshold crossed).</summary>
    NowHostile = 15,
    /// <summary>War declared on or by the player's faction (<see cref="Entry.Code"/> 1) or ended (0).</summary>
    War = 16,
    /// <summary>The character claimed a bounty on someone (the player was paid).</summary>
    ClaimedBounty = 17,
    /// <summary>The character's sheet started (first entry of a new sheet).</summary>
    Started = 18,
    /// <summary>Escaped (left a cage without being let out; <see cref="Entry.Code"/> 1: ran away from slavery).</summary>
    Escaped = 19,
    /// <summary>A raid the character fought in ended: <see cref="Entry.Code"/> is the engine's RaidOutcome.</summary>
    RaidEnded = 20,
}

/// <summary>Why an NPC attacked (the spec's table, section 5.2). Saved as a number: never renumber.</summary>
internal enum Reason : int
{
    Unknown = 14,
    Arrest = 1,
    BountyHunters = 2,
    CaughtInCrime = 3,
    DisguiseSeen = 4,
    EscapedSlave = 5,
    Conversation = 6,
    Raid = 7,
    Hired = 8,
    FirstStrike = 9,
    Defending = 10,
    Bandits = 11,
    HostileFaction = 12,
    Animal = 13,
    EscapedPrisoner = 15,
    Campaign = 16,
}

/// <summary>A character as an entry remembers it: lasting id (0 when none), record and the name the game gave it then.</summary>
internal readonly record struct Person(ulong Lasting, string Record, string Name)
{
    internal static readonly Person None = new(0, "", "");
    internal bool IsNone => Record.Length == 0 && Name.Length == 0;
}

/// <summary>
/// One filter that made a dialogue line be said, and who it matched: a race list (<see cref="Ids"/> = RACE ids), a condition (<see cref="Code"/>
/// = the condition code, <see cref="Value"/> its compare value), a faction rule. Saved as data.
/// </summary>
internal sealed record Clause(ClauseKind Kind, int Code, int Compare, int Value, string[] Ids, Person Matched)
{
    internal static Clause Of(ClauseKind kind, int code = 0, int compare = 0, int value = 0, string[]? ids = null, Person matched = default) =>
        new(kind, code, compare, value, ids ?? [], matched == default ? Person.None : matched);

    /// <summary>Records compare by value: two clauses with the same race list are the same clause.</summary>
    public bool Equals(Clause? other) => other is not null && Kind == other.Kind && Code == other.Code && Compare == other.Compare
        && Value == other.Value && Matched == other.Matched && Ids.AsSpan().SequenceEqual(other.Ids);

    public override int GetHashCode() => HashCode.Combine(Kind, Code, Compare, Value, Ids.Length, Matched);
}

/// <summary>Saved as a number: append only.</summary>
internal enum ClauseKind : ushort
{
    /// <summary>The line is said only to these races; <see cref="Clause.Matched"/> = the squad member who is one.</summary>
    TargetRace = 1,
    /// <summary>A dialogue condition on the listener's side.</summary>
    ListenerCondition = 2,
    /// <summary>A dialogue condition on the speaker's side.</summary>
    SpeakerCondition = 3,
    /// <summary>The factions cannot coexist (DA 57).</summary>
    NoCoexist = 4,
    /// <summary>The line is said only by these factions (the speaker's side).</summary>
    SpeakerFaction = 5,
    /// <summary>The conversation was opened by an earlier line (an interrupt): <see cref="Clause.Ids"/>[0] = that line, [1] = its conversation.</summary>
    OpenedBy = 6,
    /// <summary>The player's reply just before the hostile line: <see cref="Clause.Ids"/>[0] = the reply's line id.</summary>
    Reply = 7,
}

/// <summary>
/// One entry: data only, never shown text (records, saves and the state hash keep the game's data; text is built when shown). The fields a kind
/// does not use stay empty. Built and changed only in the system's serial step.
/// </summary>
internal sealed class Entry
{
    internal long Tick;
    /// <summary>Game hours when it happened.</summary>
    internal double Hours;
    internal EntryKind Kind;
    /// <summary>The kind's code: the attack reason, the crime event's end reason, the death site, the held cause...</summary>
    internal int Code;
    /// <summary>A second number the kind uses (the engine's crime code, the death cause, a relation threshold).</summary>
    internal int Number;
    /// <summary>Where: a town's record id, or "".</summary>
    internal string Town = "";
    internal string Faction = "";
    internal string Faction2 = "";
    /// <summary>The crime (the engine's code name, e.g. "Assault"), or "".</summary>
    internal string Crime = "";
    internal string Item = "";
    internal long Count;
    internal long Amount;
    internal long Total;
    /// <summary>Game hours: a bounty's length (negative: never expires), a sentence.</summary>
    internal double Duration;
    internal long Bail;
    /// <summary>The other party: attacker, witness, booker, carrier, killer, speaker.</summary>
    internal Person Other = Person.None;
    /// <summary>A crime's or deed's victim; for an attack by first strike, the squad member who struck first.</summary>
    internal Person Victim = Person.None;
    /// <summary>A building robbed (record id), or "".</summary>
    internal string Building = "";
    /// <summary>Dialogue: the hostile line's id and the conversation's root id.</summary>
    internal string Line = "";
    internal string Root = "";
    /// <summary>Flags the kind uses (see <see cref="EntryFlags"/>).</summary>
    internal EntryFlags Flags;
    internal List<Clause> Clauses = [];
    /// <summary>Other members of the attacking squad who joined within the hour.</summary>
    internal List<Person> Also = [];
    /// <summary>The engine's own cause text of a deferred attack order (English), for reason 14; or "".</summary>
    internal string Note = "";
    /// <summary>The words a dialogue line was said with, as the speaker said them (the game's text); or "".</summary>
    internal string Quote = "";
    /// <summary>Dialogue: who said the line, and to whom (the listener can be another member of the squad).</summary>
    internal Person Speaker = Person.None;
    internal Person Listener = Person.None;
    /// <summary>A third party: the squad member who struck first, an employer, the character whose deed made a faction hostile.</summary>
    internal Person Third = Person.None;

    internal Entry Clone()
    {
        var e = (Entry)MemberwiseClone();
        e.Clauses = [.. Clauses];
        e.Also = [.. Also];
        return e;
    }
}

[Flags]
internal enum EntryFlags : uint
{
    None = 0,
    /// <summary>Crime: nobody saw it (lapsed with no witness).</summary>
    Unseen = 1,
    /// <summary>Crime: a witness reacted.</summary>
    Witnessed = 2,
    /// <summary>Bounty: booked by a dialogue line (the speaker is <see cref="Entry.Other"/>).</summary>
    ByDialogue = 4,
    /// <summary>Bounty: never expires (10,000 cats or more).</summary>
    NeverExpires = 8,
    /// <summary>Crime: booked (a bounty came of it).</summary>
    Booked = 16,
    /// <summary>Caged: the faction keeps no jail (taken captive, no bail).</summary>
    Captive = 32,
    /// <summary>Attack: the fight started without the engine's start ask (found by the first blow).</summary>
    FromBlow = 64,
    /// <summary>Died: off screen.</summary>
    OffScreen = 128,
    /// <summary>Relation drop entries merged into one.</summary>
    Grouped = 256,
    /// <summary>Bounty: booked by a mod (no witness, no crime).</summary>
    ByMod = 512,
    /// <summary>War: by the other faction (declared on the player).</summary>
    OnPlayer = 1024,
    /// <summary>Attack: during a raid on a player town.</summary>
    Raid = 2048,
}
