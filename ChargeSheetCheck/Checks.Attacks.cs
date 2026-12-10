using ChargeSheet.Core;
using ChargeSheet.Game;
using HarmonyLib;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Ai;
using Meitou.Data.Gameplay.Dialogue;
using Meitou.Simulation;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Crime;
using Meitou.Simulation.Dialogue;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Population;

namespace ChargeSheetCheck;

static partial class Checks
{
    sealed record Case(Reason Expect, string Name, Action<Bench.Lab, CharacterId, CharacterId, Squad>? Setup, Func<CharacterId, CharacterId, AttackOrder?>? Order,
        bool Defensive = false, int Faction = -2);

    /// <summary>
    /// Each reason of spec 5.2, by the deferred path (an attack order arrives in Inputs, as goal fights and arrests do) and by the direct path (no
    /// order: an assault started straight away, as rows 101 and 248 are), in fresh worlds.
    /// </summary>
    internal static void Attacks()
    {
        int uc = Bench.Faction("United Cities"), hn = Bench.Faction("The Holy Nation");
        int hunters = Enumerable.Range(0, Bench.Data.Factions.Count).FirstOrDefault(f => new CrimeSystem(Bench.Data.Relations).Factions.Hunts(f), -1);
        int hostile = Enumerable.Range(0, Bench.Data.Factions.Count).FirstOrDefault(f => f != Bench.Data.PlayerFaction
            && Bench.Data.Relations.Contains(f) && Bench.Data.Relations.IsHostile(f, Bench.Data.PlayerFaction) && Bench.Data.Factions[f].FundamentalType != FundamentalType.Bandit, -1);
        int neutral = Enumerable.Range(0, Bench.Data.Factions.Count).FirstOrDefault(f => f != Bench.Data.PlayerFaction
            && Bench.Data.Relations.Contains(f) && !Bench.Data.Relations.IsHostile(f, Bench.Data.PlayerFaction), -1);
        T.Ok(hunters >= 0 && hostile >= 0 && neutral >= 0, $"attacks: base data has a bounty-hunting faction ({Name(hunters)}), a hostile one ({Name(hostile)}) and a neutral one ({Name(neutral)})");

        var cases = new List<Case>
        {
            new(Reason.Arrest, "an arrest (order, or the arrest system's own list)", (lab, a, t, _) =>
            {
                lab.Crimes.AssignBounty(lab.World, t, uc, 4000);
                ((List<Arrest>)AccessTools.Field(typeof(ArrestSystem), "_arrests").GetValue(lab.Arrests)!).Add(new Arrest { Guard = a, Target = t, Faction = uc });
            }, (a, t) => Order(a, t, "an arrest"), Faction: uc),
            new(Reason.BountyHunters, "bounty hunters (order's goal, or the mind's fight goal)", (lab, a, t, s) =>
            {
                lab.Crimes.AssignBounty(lab.World, t, uc, 6000);
                lab.Cold(a).Ai = new AiMind { Squad = s, FightGoal = TaskType.HuntBounties, FightTarget = t };
            }, (a, t) => Order(a, t, $"its goal Hunt bounties ({(int)TaskType.HuntBounties})"), Faction: hunters),
            new(Reason.CaughtInCrime, "caught in a crime", (lab, a, t, _) => lab.Cold(t).Pending = new PendingCrime { Code = CrimeCode.Theft, VictimFaction = uc, Witnessed = true },
                null, Faction: uc),
            new(Reason.DisguiseSeen, "a disguise seen through", (lab, a, t, _) => { lab.Cold(t).DisguiseFaction = uc; lab.Cold(t).RecentlyWanted = 30; }, null, Faction: uc),
            new(Reason.EscapedSlave, "an escaped slave", (lab, a, t, _) => { lab.Cold(t).SlaveState = 2; lab.Cold(t).SlaveOwner = uc; }, null, Faction: uc),
            new(Reason.EscapedPrisoner, "an escaped prisoner", (lab, a, t, _) =>
            {
                lab.Sheets.Write(lab.World, lab.Sheet(t), new Entry { Kind = EntryKind.Caged, Faction = Bench.Data.FactionId(uc)! });
                lab.Cold(t).Escaped = true;
            }, null, Faction: uc),
            new(Reason.Raid, "a raid", (lab, a, t, s) => s.War = new WarTargets(uc, false, CampaignTown.None), null, Faction: uc),
            new(Reason.Hired, "hired", (lab, a, t, s) =>
            {
                var board = new Blackboard([]);
                Bench.SetPrivate(board, "MissionEmployer", lab.Spawn("Employer", neutral, false));
                s.Ai = board;
            }, null, Faction: neutral),
            new(Reason.FirstStrike, "the player's squad struck first", (lab, a, t, s) =>
            {
                var friend = lab.Spawn("Friend", neutral, false, squad: s);
                lab.Sheets.HitResolved(lab.World, Hit(CombatHitSource.Melee, t, friend, lab.World.Tick));
                lab.Dialogue.Memory.Flag(lab.World, s.Id, t, MemoryTag.TempEnemy);
            }, null, Faction: neutral),
            new(Reason.Defending, "defending", null, (a, t) => Order(a, t, "defending the character it follows") with { Defensive = true }, Defensive: true, Faction: neutral),
            new(Reason.Bandits, "bandits", (lab, a, t, _) => lab.Cold(a).NpcClass = FundamentalType.Bandit, null, Faction: neutral),
            new(Reason.HostileFaction, "a hostile faction", null, null, Faction: hostile),
            new(Reason.Animal, "an animal", (lab, a, t, _) => lab.Cold(a).Fighter = AnimalFighter(), null, Faction: neutral),
            new(Reason.Unknown, "no reason found", null, (a, t) => Order(a, t, "an attack job of its list"), Faction: neutral),
        };

        foreach (var c in cases)
            foreach (bool deferred in new[] { true, false })
            {
                if (deferred && c.Order is null && c.Expect is not (Reason.CaughtInCrime or Reason.HostileFaction)) { }
                using var lab = Bench.Make();
                var w = lab.World;
                var target = lab.Spawn("Fearful", lab.Player, true, "18960-gamedata.base");
                var squad = lab.Squad(c.Faction);
                var attacker = lab.Spawn("Attacker", c.Faction, false, squad: squad);
                lab.Step();
                c.Setup?.Invoke(lab, attacker, target, squad);
                var order = deferred ? c.Order?.Invoke(attacker, target) ?? Order(attacker, target, "its goal Attack enemies (16)") : null;
                if (order is not null) lab.Sheets.Inputs(w, [order]);
                lab.Sheets.Allows(w, new EngageAsk(w.Tick, attacker, target, EngageKind.Start, false, c.Defensive));
                lab.Cold(attacker).Running = new RunningTask(CharacterTask.Attack, deferred ? TaskType.MeleeAttack : TaskType.DefeatSquad,
                    deferred ? TaskSource.Goal : TaskSource.Order, -1, target, null, w.Tick);
                lab.Step();
                var e = lab.Sheet(target).Entries.LastOrDefault(x => x.Kind == EntryKind.Attack);
                bool ok = e is not null && e.Code == (int)c.Expect;
                // With its order, the unknown and defending cases say the order's cause; without one, what started the fight (the action log's words).
                if (ok && c.Expect is Reason.Unknown or Reason.Defending)
                {
                    string want = deferred ? $"The game's note: {order!.Cause}." : "The game's note: started by an order as";
                    ok = Text(lab, e!).Contains(want, StringComparison.Ordinal);
                }

                T.Ok(ok, $"attacks: {c.Name}, {(deferred ? "deferred" : "direct")}: {(e is null ? "no entry" : ((Reason)e.Code) + " - " + Text(lab, e))}");
            }

        // 0.1.1: a fight the game gives no reason for says what the attacker's own record says: the goal that picked it, in the event log's words.
        using (var lab = Bench.Make())
        {
            var w = lab.World;
            var target = lab.Spawn("Fearful", lab.Player, true);
            var squad = lab.Squad(neutral);
            var attacker = lab.Spawn("Drifter", neutral, false, squad: squad);
            lab.Step();
            lab.Cold(attacker).Ai = new AiMind { Squad = squad, FightGoal = TaskType.AttackEnemies, FightTarget = target };
            lab.Sheets.Allows(w, new EngageAsk(w.Tick, attacker, target, EngageKind.Start, false, false));
            lab.Cold(attacker).Running = new RunningTask(CharacterTask.Attack, TaskType.MeleeAttack, TaskSource.Goal, -1, target, null, w.Tick);
            lab.Step();
            var e = lab.Sheet(target).Entries.LastOrDefault(x => x.Kind == EntryKind.Attack);
            string text = e is null ? "no entry" : Text(lab, e);
            T.Ok(e is { Code: (int)Reason.Unknown } && text.Contains("The game's note: its goal Attacking enemies (16).", StringComparison.Ordinal),
                $"attacks: an unexplained fight names the goal that picked it ({text})");
            T.Ok(SheetSystem.GameCause(lab.Cold(attacker), lab.Spawn("Someone else", lab.Player, true)) == "",
                "attacks: nothing is said about a fight on another target");
        }

        // 0.1.1: a hostile faction's attack names the deed that made them hostile, also when that deed crossed into hostility (its own entry) and
        // when it was a crime rather than a blow.
        foreach (var (cause, deed, word) in new (RelationCauseType, RelationEventKind, string)[]
                 {
                     (RelationCauseType.Deed, RelationEventKind.Hit, "a blow"), (RelationCauseType.Crime, 0, "a crime"),
                 })
        {
            using var lab = Bench.Make();
            var w = lab.World;
            var beep = lab.Spawn("Beep", lab.Player, true);
            var target = lab.Spawn("Fearful", lab.Player, true);
            var squad = lab.Squad(hostile);
            var victim = lab.Spawn("Victim", hostile, false, squad: lab.Squad(hostile));
            var attacker = lab.Spawn("Avenger", hostile, false, squad: squad);
            lab.Step();
            lab.Sheets.RelationChanged(w, new RelationChange(w.Tick, hostile, lab.Player, -10, -45, new RelationCause(cause, deed, beep, victim)));
            lab.Step();
            lab.Sheets.Allows(w, new EngageAsk(w.Tick, attacker, target, EngageKind.Start, false, false));
            lab.Cold(attacker).Running = new RunningTask(CharacterTask.Attack, TaskType.DefeatSquad, TaskSource.Order, -1, target, null, w.Tick);
            lab.Step();
            var e = lab.Sheet(target).Entries.LastOrDefault(x => x.Kind == EntryKind.Attack);
            string text = e is null ? "no entry" : Text(lab, e);
            T.Ok(Has(lab, beep, EntryKind.NowHostile) && e is { Code: (int)Reason.HostileFaction }
                && text.Contains($"The last drop on record: {word} by Beep", StringComparison.Ordinal),
                $"attacks: a hostile faction's attack names the last drop's deed, {word} ({text})");
        }

        // One entry per attacking squad per hour; a start the attacker never makes its fight writes nothing; the first blow explains the rest.
        using (var lab = Bench.Make())
        {
            var w = lab.World;
            var target = lab.Spawn("Fearful", lab.Player, true);
            var squad = lab.Squad(hostile);
            var a1 = lab.Spawn("Samurai", hostile, false, squad: squad);
            var a2 = lab.Spawn("Samurai Captain", hostile, false, squad: squad);
            var a3 = lab.Spawn("Slowpoke", hostile, false);
            lab.Step();
            foreach (var a in new[] { a1, a2, a3 })
                lab.Sheets.Allows(w, new EngageAsk(w.Tick, a, target, EngageKind.Start, false, false));
            foreach (var a in new[] { a1, a2 })
                lab.Cold(a).Running = new RunningTask(CharacterTask.Attack, TaskType.MeleeAttack, TaskSource.Goal, -1, target, null, w.Tick);
            lab.Step();
            var attacks = lab.Sheet(target).Entries.Where(x => x.Kind == EntryKind.Attack).ToList();
            T.Ok(attacks.Count == 1 && attacks[0].Also.Select(p => p.Name).SequenceEqual(["Samurai Captain"]),
                $"attacks: one fight, one entry; later attackers of the squad join it ({Text(lab, attacks[0])})");
            for (int i = 0; i < 400; i++) w.RunTick();
            T.Ok(lab.Sheet(target).Entries.Count(x => x.Kind == EntryKind.Attack) == 1, "attacks: an allowed start that never becomes the attacker's fight leaves no entry");

            var turret = lab.Spawn("Gunner", hostile, false);
            lab.Sheets.HitResolved(w, Hit(CombatHitSource.Projectile, turret, target, w.Tick));
            lab.Step();
            var blow = lab.Sheet(target).Entries.Last(x => x.Kind == EntryKind.Attack);
            T.Ok((blow.Flags & EntryFlags.FromBlow) != 0 && blow.Other.Name == "Gunner", $"attacks: a fight the start ask never saw is explained from the first blow ({Text(lab, blow)})");
        }
    }

    static string Name(int f) => f >= 0 ? Bench.Data.Factions[f].Name : "none";

    static AttackOrder Order(CharacterId attacker, CharacterId target, string cause) => new([attacker], target) { Tick = 0, Cause = cause, Source = TaskSource.Goal };

    static Fighter AnimalFighter() => (Fighter)AccessTools.CreateInstance(typeof(Fighter)) is var f && Set(f) ? f : f;

    static bool Set(Fighter f)
    {
        Bench.SetPrivate(f, "IsAnimal", true);
        return true;
    }

    /// <summary>
    /// The prejudice line on the real base data (spec 5.3, m0-findings.md): a Holy Nation paladin speaks to Ruka, a Greenlander; Fearful, a hive worker
    /// drone, is in Ruka's squad. The line's race list matches Fearful, not Ruka, and the sheet says so. Then the two-conversation stop: the line that
    /// opened the hostile talk (an interrupt) carries its own race limits.
    /// </summary>
    internal static void Lines()
    {
        var d = Bench.Data.Dialogue;
        var root = d.Node("19055-Dialogue.mod");
        var line = d.Node("19056-Dialogue.mod");
        var stopRoot = d.Node("15154-Dialogue.mod");
        var opener = d.Node("43413-Dialogue.mod");
        var talk = d.Node("19085-Dialogue.mod");
        T.Ok(root is not null && line is not null && stopRoot is not null && opener is not null && talk is not null, "lines: the Holy Nation's lines are in the base data");
        if (root is null || line is null || stopRoot is null || opener is null || talk is null) return;

        int hn = Bench.Faction("The Holy Nation");
        T.Ok(line.TargetRace.Count == 5 && Bench.Data.Dialogue.RaceMatches("17-gamedata.quack", line.TargetRace),
            "lines: (vanilla: the list names five races, and a Greenlander matches it through the Human race group with Scorchlanders)");
        using (var lab = Bench.Make())
        {
            // The game has already moved the talk to Fearful (RaceFound retargets to the member who matches): the sheet names Fearful's race.
            var w = lab.World;
            var mine = lab.Squad(lab.Player);
            var ruka = lab.Spawn("Ruka", lab.Player, true, "17-gamedata.quack", mine);
            var fearful = lab.Spawn("Fearful", lab.Player, true, "18960-gamedata.base", mine);
            var theirs = lab.Squad(hn);
            var paladin = lab.Spawn("Paladin", hn, false, "17-gamedata.quack", theirs);
            lab.Step();
            lab.Dialogue.Memory.Flag(w, theirs.Id, fearful, MemoryTag.TempEnemy);
            ChargeSheet.Game.Lines.Look(w, lab.Sheets, root, line, paladin, paladin, fearful, "Heretic! Seize him!");
            lab.Sheets.Allows(w, new EngageAsk(w.Tick, paladin, fearful, EngageKind.Start, false, false));
            lab.Cold(paladin).Running = new RunningTask(CharacterTask.Attack, TaskType.DefeatSquad, TaskSource.Order, -1, fearful, null, w.Tick);
            lab.Step();
            var e = lab.Sheet(fearful).Entries.LastOrDefault(x => x.Kind == EntryKind.Attack);
            var race = e?.Clauses.FirstOrDefault(c => c.Kind == ClauseKind.TargetRace);
            string text = e is null ? "no entry" : Text(lab, e);
            T.Ok(e is { Code: (int)Reason.Conversation } && race?.Matched.Name == "Fearful" && text.Contains("Fearful is a Hive Worker Drone"),
                $"lines: a prejudice line names the member and race it was said for ({text})");
            T.Ok(text.Contains("Heretic! Seize him!") && text.Contains("said to Fearful") && text.Contains("not of their kind (Greenlander)"),
                "lines: the sheet quotes the line, says who it was said to, and the conversation's own limit (not the speaker's own people)");
        }

        using (var lab = Bench.Make())
        {
            var w = lab.World;
            var mine = lab.Squad(lab.Player);
            var ruka = lab.Spawn("Ruka", lab.Player, true, "17-gamedata.quack", mine);
            var fearful = lab.Spawn("Fearful", lab.Player, true, "18960-gamedata.base", mine);
            var theirs = lab.Squad(hn);
            var paladin = lab.Spawn("Paladin", hn, false, "17-gamedata.quack", theirs);
            lab.Step();
            ChargeSheet.Game.Lines.Look(w, lab.Sheets, stopRoot, opener, paladin, paladin, ruka, "You, there! Speak with me!");
            lab.Step();
            var hostile = Find(talk, n => n.Effects.Any(x => x.Action is DialogueActions.AttackChaseForever or DialogueActions.ArrestTarget or DialogueActions.AttackStayNearHome), []);
            T.Ok(hostile is not null, $"lines: the talk the stop opens ({talk.StringId}) has a hostile line ({hostile?.StringId})");
            if (hostile is null) return;
            var reply = Find(talk, n => n.Speaker is not Talker.Me && n.Children.Count > 0 && n != talk, []);
            lab.Sheets.ChoicePicked(w, new DialogueChoiceEvent(w.Tick, ruka, paladin, reply?.StringId ?? "", "No.", 0, false));
            lab.Step();
            lab.Dialogue.Memory.Flag(w, theirs.Id, ruka, MemoryTag.TempEnemy);
            ChargeSheet.Game.Lines.Look(w, lab.Sheets, talk, hostile, paladin, paladin, ruka, "Then die, heretic!");
            lab.Sheets.Allows(w, new EngageAsk(w.Tick, paladin, fearful, EngageKind.Start, false, false));
            lab.Cold(paladin).Running = new RunningTask(CharacterTask.Attack, TaskType.DefeatSquad, TaskSource.Order, -1, fearful, null, w.Tick);
            lab.Step();
            var e = lab.Sheet(fearful).Entries.LastOrDefault(x => x.Kind == EntryKind.Attack);
            string text = e is null ? "no entry" : Text(lab, e);
            bool opened = e?.Clauses.Any(c => c.Kind == ClauseKind.OpenedBy && c.Ids[0] == opener.StringId) == true;
            bool hiver = e?.Clauses.Any(c => c.Kind == ClauseKind.TargetRace && c.Matched.Name == "Fearful") == true;
            T.Ok(opened && hiver && text.Contains("said to Ruka") && text.Contains("Fearful is a Hive Worker Drone"),
                $"lines: the hostile line is said to Ruka, and the sheet names the hiver whose race started it, from the line that opened the talk ({text})");
        }
    }

    static DialogueNode? Find(DialogueNode at, Func<DialogueNode, bool> want, HashSet<DialogueNode> seen)
    {
        if (!seen.Add(at)) return null;
        if (want(at)) return at;
        foreach (var child in at.Children)
            if (Find(child, want, seen) is { } found) return found;
        return null;
    }
}
