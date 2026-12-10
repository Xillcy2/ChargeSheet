using System.Reflection;
using ChargeSheet.Core;
using HarmonyLib;
using Meitou.Data.Gameplay.Dialogue;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Dialogue;

namespace ChargeSheet.Game;

/// <summary>A hostile dialogue line said to a player character, with why it was said to them (data only).</summary>
internal sealed record SaidLine(long Tick, CharacterId Speaker, int SpeakerSquad, Person SpeakerWho, CharacterId Target, Person TargetWho,
    string Root, string Line, string Quote, int[] Effects, List<Clause> Clauses)
{
    /// <summary>Game hours, set when the system takes it in.</summary>
    internal double Hours { get; init; }
}

/// <summary>
/// The dialogue part (spec 5.3, m0-findings.md): a postfix on the engine's private <c>DialogueSystem.RunEffects</c>, which every said line goes
/// through (window lines, the player's replies, bubbles). It reads the conversation as it stands when the line's effects ran (the target, the
/// root) and hands the system data: a hostile line with the filters that made it be said to this squad, a line that opens the next talk
/// (<c>interrupt</c>), a line that sets a bounty. It changes nothing; it runs on the thread driving the world (a tick's serial step, or between
/// ticks while paused), never in a parallel phase.
/// </summary>
/// <remarks>
/// Every line any NPC says goes through it, most of them to other NPCs: those cost two reads of the character table and nothing else (no
/// allocation, no reflection: the conversation's fields are read through compiled accessors).
/// </remarks>
internal static class Lines
{
    /// <summary>The effects that make a line hostile to its listener.</summary>
    internal static readonly int[] Hostile =
    [
        DialogueActions.AttackChaseForever, DialogueActions.AttackStayNearHome, DialogueActions.AttackIfNoCoexist, DialogueActions.FlagTempEnemy,
        DialogueActions.MassiveAlarm, DialogueActions.ArrestTarget, DialogueActions.DeclareWar,
    ];

    /// <summary>Conversation's fields (a private nested class): found by name once, read through compiled accessors.</summary>
    static FieldInfo? s_npc, s_player, s_root;
    static AccessTools.FieldRef<object, CharacterId>? s_npcRef, s_playerRef;
    static AccessTools.FieldRef<object, DialogueNode>? s_rootRef;

    /// <summary>The words the last line was said with, per thread: set by the postfix on the engine's <c>Line</c>, read in RunEffects' postfix.</summary>
    [ThreadStatic] static DialogueNode? t_lastLine;
    [ThreadStatic] static string? t_lastSaid;

    internal static Type? ConversationType => AccessTools.Inner(typeof(DialogueSystem), "Conversation");

    internal static MethodBase? RunEffectsTarget() => ConversationType is { } conv
        ? AccessTools.Method(typeof(DialogueSystem), "RunEffects", [typeof(World), conv, typeof(DialogueNode), typeof(CharacterId)]) : null;

    internal static MethodBase? WordsTarget() => ConversationType is { } conv
        ? AccessTools.Method(typeof(DialogueSystem), "Line",
            [typeof(World), conv, typeof(DialogueNode), typeof(CharacterId), typeof(CharacterId), typeof(CharacterId)]) : null;

    /// <summary>The members the postfix reads, or null when all are there.</summary>
    internal static string? Missing()
    {
        var conv = ConversationType;
        if (conv is null) return "DialogueSystem.Conversation (nested class)";
        s_npc = AccessTools.Field(conv, "Npc");
        s_player = AccessTools.Field(conv, "Player");
        s_root = AccessTools.Field(conv, "Root");
        if (s_npc?.FieldType != typeof(CharacterId)) return "DialogueSystem.Conversation.Npc";
        if (s_player?.FieldType != typeof(CharacterId)) return "DialogueSystem.Conversation.Player";
        if (s_root?.FieldType != typeof(DialogueNode)) return "DialogueSystem.Conversation.Root";
        s_npcRef = AccessTools.FieldRefAccess<CharacterId>(conv, "Npc");
        s_playerRef = AccessTools.FieldRefAccess<CharacterId>(conv, "Player");
        s_rootRef = AccessTools.FieldRefAccess<DialogueNode>(conv, "Root");
        return null;
    }

    /// <summary>Postfix on <c>Line(world, c, line, who, me, other)</c>: keeps the words just picked for the line about to run its effects.</summary>
    public static void AfterWords(DialogueNode line, (string Said, string Shown) __result)
    {
        t_lastLine = line;
        t_lastSaid = __result.Said;
    }

    /// <summary>Postfix on <c>RunEffects(world, c, line, me)</c>. A line said by the player's side, or to someone not of it, is left at once.</summary>
    public static void AfterEffects(World world, object c, DialogueNode line, CharacterId me)
    {
        var said = t_lastLine;
        string? words = t_lastSaid;
        t_lastLine = null;
        t_lastSaid = null;
        try
        {
            var table = world.Characters;
            if (!table.TryResolveNext(me, out int ms) || table.Cold(ms) is not { IsPlayer: false }) return;
            var target = s_playerRef!(c);
            if (!table.TryResolveNext(target, out int ts) || table.Cold(ts) is not { IsPlayer: true }) return;
            if (world.SystemOf<SheetSystem>() is not { } system || !system.On) return;
            string quote = ReferenceEquals(said, line) ? words ?? "" : "";
            Look(world, system, s_rootRef!(c), line, me, s_npcRef!(c), target, quote);
        }
        catch (Exception e)
        {
            ChargeSheetMod.Fault("dialogue", e);
        }
    }

    /// <summary>
    /// Everything the postfix does, apart from finding the conversation's fields: the check program calls it with lines from the base data.
    /// </summary>
    internal static void Look(World world, SheetSystem system, DialogueNode? root, DialogueNode line, CharacterId me, CharacterId npc,
        CharacterId target, string quote)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(me, out int ms) || table.Cold(ms) is not { } mc || mc.IsPlayer) return;
        if (!table.TryResolveNext(target, out int ts) || table.Cold(ts) is not { IsPlayer: true } tc) return;

        var data = system.Data;
        string rootId = root?.StringId ?? "";
        if (quote.Length > 300) quote = quote[..300];

        // A line that opens the speaker's next talk: kept with its own reasons, for a hostile line in that talk.
        if (line.Interrupt is { Length: > 0 } interrupt)
        {
            var path = Path(root, line);
            system.NoteOpener(me, new Opener(world.Tick, world.GameHours, interrupt, line.StringId, rootId, quote,
                Reasons(world, data, path, ms, mc, ts, tc, opener: true), Who(world, target)) { Speaker = Who(world, me) });
        }

        bool assigns = false;
        List<int>? found = null;
        foreach (var e in line.Effects)
        {
            if (e.Action == DialogueActions.AssignBounty) assigns = true;
            if (Array.IndexOf(Hostile, e.Action) >= 0 && Applied(world, system, e, mc, me, tc, target) && found?.Contains(e.Action) != true)
                (found ??= []).Add(e.Action);
        }

        if (assigns) system.NoteBountyLine(me, target, world.Tick);
        if (found is null) return;
        int[] hostile = [.. found];

        var clauses = Reasons(world, data, Path(root, line), ms, mc, ts, tc, opener: false);
        if (system.OpenerFor(me, npc, rootId, world.GameHours) is { } o)
        {
            clauses.Insert(0, Clause.Of(ClauseKind.OpenedBy, ids: [o.Line, o.Root, o.Quote, o.Speaker.Name, o.Speaker.Record],
                matched: o.Listener));
            foreach (var reason in o.Reasons) if (!clauses.Contains(reason)) clauses.Add(reason);
        }

        if (system.ReplyBefore(npc, world.GameHours) is { } reply)
            clauses.Add(Clause.Of(ClauseKind.Reply, ids: [reply.Line], matched: reply.Who));

        // A reply the player's character says (the engine runs a reply's effects with the NPC as "me"): shown as said by the character to the
        // NPC; the attack it starts is still the NPC's (matched by its id and squad).
        bool byPlayer = line.Speaker is not Talker.Me;
        system.NoteHostile(new SaidLine(world.Tick, me, mc.SquadId, byPlayer ? Who(world, target) : Who(world, me), target,
            byPlayer ? Who(world, me) : Who(world, target), rootId, line.StringId, quote, hostile, clauses));
    }

    /// <summary>
    /// Whether a hostile effect really happened (the engine skips some): an attack leaves the speaker's order or its squad's TEMP_ENEMY flag; "no
    /// coexist" only acts when the factions cannot coexist; the others are taken as said.
    /// </summary>
    static bool Applied(World world, SheetSystem system, DialogueEffect effect, Meitou.Simulation.CharacterCold mc, CharacterId me,
        Meitou.Simulation.CharacterCold tc, CharacterId target)
    {
        switch (effect.Action)
        {
            case DialogueActions.AttackIfNoCoexist:
                return !system.Data.Relations.Coexists(mc.Faction, tc.Faction);
            case DialogueActions.AttackChaseForever or DialogueActions.AttackStayNearHome:
                return mc.OrderQueue.Front is { Row: Meitou.Data.Gameplay.Ai.TaskType.DefeatSquad or Meitou.Data.Gameplay.Ai.TaskType.DefeatSquadLimitChaseRange } f
                    && f.Target == target || TempEnemy(world, mc, target);
            case DialogueActions.FlagTempEnemy:
                return TempEnemy(world, mc, target);
            default:
                return true;
        }
    }

    static bool TempEnemy(World world, Meitou.Simulation.CharacterCold mc, CharacterId target) =>
        mc.SquadId >= 0 && world.SystemOf<DialogueSystem>()?.Memory.HasShort(world, mc.SquadId, target, MemoryTag.TempEnemy) == true;

    /// <summary>
    /// The lines from the conversation's root down to <paramref name="line"/>, root first (lines know their children, not their parent: a
    /// search from the root, the first path found). A line not under the root (or no root) is its own path.
    /// </summary>
    internal static List<DialogueNode> Path(DialogueNode? root, DialogueNode line)
    {
        if (root is null || ReferenceEquals(root, line)) return root is null ? [line] : [root];
        var seen = new HashSet<DialogueNode>(ReferenceEqualityComparer.Instance);
        var path = new List<DialogueNode>();
        return Find(root) ? path : [root, line];

        bool Find(DialogueNode at)
        {
            if (!seen.Add(at)) return false;
            path.Add(at);
            if (ReferenceEquals(at, line)) return true;
            foreach (var child in at.Children)
                if (Find(child)) return true;
            path.RemoveAt(path.Count - 1);
            return false;
        }
    }

    /// <summary>
    /// The filters along a path that made its lines be said to this listener's squad, in path order, each once: race lists (with the squad member
    /// who is of a listed race: the engine passes a race list when ANY member the speaker knows is one), the listener-side conditions a person
    /// would call a reason, "cannot coexist", and the speaker's own faction limit last (said only when nothing else explains the line).
    /// </summary>
    internal static List<Clause> Reasons(World world, Meitou.Simulation.Population.PopulationData data, List<DialogueNode> path, int ms,
        Meitou.Simulation.CharacterCold mc, int ts, Meitou.Simulation.CharacterCold tc, bool opener)
    {
        var found = new List<Clause>();
        var speakerSide = new List<Clause>();
        string meFaction = data.FactionId(mc.Faction) ?? "";
        foreach (var node in path)
        {
            if (node.TargetRace.Count > 0)
            {
                // Code 1: the last id is the matched member's own race (the listed races come first, sorted). Code 2: the member's race is not
                // listed but is in a listed race's race group (the engine counts the group): the last two ids are its race and the group.
                var (member, race) = RaceMember(world, data, node.TargetRace, ms, ts, tc);
                var listed = node.TargetRace.Order(StringComparer.Ordinal);
                var group = race.Length > 0 && !node.TargetRace.Contains(race) ? data.Dialogue.RaceGroupOf(race)?.Group : null;
                Add(group is { Length: > 0 }
                    ? Clause.Of(ClauseKind.TargetRace, code: 2, ids: [.. listed, race, group], matched: member)
                    : Clause.Of(ClauseKind.TargetRace, code: 1, ids: [.. listed, race], matched: member));
            }

            foreach (var dc in node.Conditions)
            {
                if (dc.Who == 0) continue;
                if (Interesting(dc) is not { } ids) continue;
                Add(Clause.Of(ClauseKind.ListenerCondition, dc.Condition, dc.CompareBy, dc.Value,
                    ids.Length == 0 ? [meFaction] : ids, Matched(world, data, dc, mc, ms, ts, tc)));

                string[]? Interesting(DialogueCondition c) => c.Condition switch
                {
                    45 or 65 => [mc.Race?.StringId ?? ""],
                    59 or 61 or 62 or 64 or 71 or 79 or 14 or 4 or 5 or 46 or 69 when c.Value > 0 => [],
                    25 when c.Value > 0 => [],
                    1 when c.CompareBy == 1 => [],
                    40 or 47 when c.Value > 0 || c.CompareBy != 1 => [],
                    _ => null,
                };
            }

            if (node.MyFaction.Count > 0)
            {
                var c = Clause.Of(ClauseKind.SpeakerFaction, ids: node.MyFaction.Order(StringComparer.Ordinal).ToArray());
                if (!speakerSide.Contains(c)) speakerSide.Add(c);
            }

            if (node.Effects.Any(e => e.Action == DialogueActions.AttackIfNoCoexist) && !data.Relations.Coexists(mc.Faction, tc.Faction))
                Add(Clause.Of(ClauseKind.NoCoexist, ids: [meFaction, data.FactionId(tc.Faction) ?? ""]));
        }

        if (found.Count == 0 && !opener) found.AddRange(speakerSide);
        return found;

        void Add(Clause c)
        {
            if (!found.Contains(c)) found.Add(c);
        }
    }

    /// <summary>
    /// The squad member a race list matched, as the engine finds one: the listener when it is of a listed race (its own or one of its race
    /// group), else the first member of the listener's squad the speaker knows who is. None when nobody matches (the list passed for another
    /// reason the mod cannot see).
    /// </summary>
    static (Person Member, string Race) RaceMember(World world, Meitou.Simulation.Population.PopulationData data, IReadOnlySet<string> races, int ms,
        int ts, Meitou.Simulation.CharacterCold tc)
    {
        var dialogue = data.Dialogue;
        if (tc.Race is { } own && dialogue.RaceMatches(own.StringId, races)) return (Who(world, world.Characters.IdOf(ts)), own.StringId);
        var table = world.Characters;
        var target = table.IdOf(ts);
        var me = table.IdOf(ms);
        foreach (var m in SquadOf(world, target, tc))
        {
            if (m != target && m != me && !CharacterFacts.Knows(world, ms, m)) continue;
            if (!table.TryResolveNext(m, out int s) || table.Cold(s)?.Race is not { } race) continue;
            if (races.Any(listed => dialogue.RaceMatches(race.StringId, listed))) return (Who(world, m), race.StringId);
        }

        return (Person.None, "");
    }

    /// <summary>
    /// Who a listener-side condition was about. The engine tested it on whoever was the target when that line was picked, which an earlier line
    /// may since have moved to another member: for the conditions about one person's body or state, the listener when it holds for them, else the
    /// first member the speaker knows for whom it holds (None when nobody: the condition is then said without a name). Conditions about factions,
    /// bounties and what is carried name the listener.
    /// </summary>
    static Person Matched(World world, Meitou.Simulation.Population.PopulationData data, DialogueCondition dc, Meitou.Simulation.CharacterCold mc,
        int ms, int ts, Meitou.Simulation.CharacterCold tc)
    {
        var table = world.Characters;
        var target = table.IdOf(ts);
        if (Holds(data, dc, mc, tc) is not false) return Who(world, target);
        foreach (var m in SquadOf(world, target, tc))
        {
            if (m == target || !CharacterFacts.Knows(world, ms, m) || !table.TryResolveNext(m, out int s) || table.Cold(s) is not { } c) continue;
            if (Holds(data, dc, mc, c) == true) return Who(world, m);
        }

        return Person.None;
    }

    /// <summary>The engine's own test of a condition about one person (DialogueSystem.Conditions.cs), or null for those this does not test.</summary>
    internal static bool? Holds(Meitou.Simulation.Population.PopulationData data, DialogueCondition dc, Meitou.Simulation.CharacterCold mc,
        Meitou.Simulation.CharacterCold s)
    {
        bool? computed = dc.Condition switch
        {
            45 => s.Appearance?.Female == true,
            71 => s.Medical is { } fed && fed.Hunger < 1.7f,
            79 => s.Race?.IsRobot == true || (s.Medical?.Parts.Any(p => p.Limb == LimbState.Replaced) ?? false),
            59 => s.SlaveState is 1 or 2,
            61 => s.SlaveState is 1 or 2 && s.SlaveOwner >= 0 && s.SlaveOwner == mc.Faction,
            62 => s.SlaveState > 1,
            64 => Meitou.Simulation.Locks.LockSystem.WornShackles(s) is not null,
            65 => s.Race is not null && mc.Race is not null
                && data.Dialogue.RaceGroupOf(s.Race.StringId)?.Group == data.Dialogue.RaceGroupOf(mc.Race.StringId)?.Group,
            14 => s.IsImprisoned,
            _ => null,
        };
        return computed is { } c ? c == (dc.Value > 0) : null;
    }

    internal static IEnumerable<CharacterId> SquadOf(World world, CharacterId who, Meitou.Simulation.CharacterCold cold) =>
        cold.SquadId >= 0 && world.Squads.Find(cold.SquadId) is { } squad ? squad.Members : [who];

    /// <summary>A character as entries remember it. Its lasting id is read, never given here (the mod gives player characters theirs).</summary>
    internal static Person Who(World world, CharacterId id)
    {
        if (!world.Characters.TryResolveNext(id, out int s) || world.Characters.Cold(s) is not { } c) return Person.None;
        return new Person(c.LastingId.IsNone ? 0 : c.LastingId.Value, c.RecordId ?? "", c.Name ?? "");
    }
}

/// <summary>A line that opened the speaker's next talk (an <c>interrupt</c>), with its reasons.</summary>
internal sealed record Opener(long Tick, double Hours, string Interrupt, string Line, string Root, string Quote, List<Clause> Reasons, Person Listener)
{
    internal Person Speaker { get; init; } = Person.None;
}

/// <summary>The player's last reply in a conversation (from <see cref="IDialogueChoiceObserver"/>).</summary>
internal sealed record Reply(long Tick, double Hours, string Line, Person Who);
