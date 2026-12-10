using System.Globalization;
using System.Text;

namespace ChargeSheet.Core;

/// <summary>Game names for ids: <c>f</c> faction, <c>t</c> town, <c>g</c> any record (items, races, campaigns), <c>p</c> a place (or ""),
/// <c>l</c> a dialogue line's game text, <c>c</c> a crime (the engine's code name).</summary>
internal interface INames
{
    string Of(char kind, string id);
}

/// <summary>
/// Entries to text, from <see cref="Strings"/> and game names only (pure: the check program runs it with no game). Engine enums are stored as their
/// numbers; the values below mirror the engine's and the check program compares them with the engine's own enums.
/// </summary>
/// <summary>One line of the paper's tooltip: a label, an optional value (the date), and whether it warns (red).</summary>
internal readonly record struct HoverLine(string Label, string? Value = null, bool Warn = false);

internal static class Words
{
    // Engine enum values (checked against the engine by ChargeSheetCheck "mirror").
    internal static readonly string[] DeathSites = ["other", "melee", "bolt", "execution", "butchered", "eaten", "rack", "offscreen"];
    internal static readonly string[] DeathCauses = ["none", "wound", "bleeding", "starved", "butchered", "eaten"];
    internal static readonly string[] HeldCauses = ["other", "released", "bought", "lifted", "gotout", "bailed", "laidin"];
    internal static readonly string[] EndReasons = ["other", "pardoned", "dialogue", "fine", "bail", "served", "released", "debug", "expired", "replaced", "dropped"];
    internal static readonly string[] CauseTypes = ["deed", "crime", "trade", "dialogue", "war", "peace", "debug"];
    internal static readonly string[] RaidOutcomes = ["defeated", "retreated", "wonopen", "timedout", "home", "noassault", "won"];
    internal static readonly (int Value, string Key)[] Deeds = [(1, "hit"), (2, "knockout"), (3, "knockout"), (4, "killblow"), (5, "killed"), (8, "firstaid"), (12, "caged")];

    /// <summary>The dialogue conditions a sheet names (DC codes, as docs/game/dialogue.md lists them).</summary>
    internal static readonly int[] Conditions = [1, 4, 5, 14, 25, 40, 45, 46, 47, 59, 61, 62, 64, 65, 69, 71, 79];


    static string Key<T>(T[] keys, int index, string fallback) => index >= 0 && index < keys.Length ? keys[index]!.ToString()! : fallback;

    /// <summary>Calls <paramref name="need"/> with every (kind, id) the entry's text names, so the serial step can look the names up first.</summary>
    internal static void Ids(Entry e, Action<char, string> need)
    {
        need('f', e.Faction);
        need('f', e.Faction2);
        need('t', e.Town);
        need('g', e.Item);
        need('p', e.Building);
        need('l', e.Line);
        foreach (string crime in Split(e.Crime)) need('c', crime);
        foreach (var c in e.Clauses)
        {
            switch (c.Kind)
            {
                case ClauseKind.TargetRace:
                    foreach (string race in c.Ids) need('g', race);
                    break;
                case ClauseKind.SpeakerFaction or ClauseKind.NoCoexist:
                    foreach (string f in c.Ids) need('f', f);
                    break;
                case ClauseKind.ListenerCondition when c.Code is 45 or 65:
                    foreach (string race in c.Ids) need('g', race);
                    break;
                case ClauseKind.ListenerCondition:
                    foreach (string f in c.Ids) need('f', f);
                    break;
                case ClauseKind.Reply:
                    if (c.Ids.Length > 0) need('l', c.Ids[0]);
                    break;
            }
        }
    }

    static string[] Split(string list) => list.Length == 0 ? [] : list.Split(',', StringSplitOptions.RemoveEmptyEntries);

    static string Num(long n) => n.ToString("N0", CultureInfo.InvariantCulture);

    static string Hours(double h) => h < 1 && h > 0 ? "<1" : Math.Round(h).ToString("N0", CultureInfo.InvariantCulture);

    /// <summary>A moment as the game's clock shows it: its day count (the HUD's "Day", floor of hours / 24, from 0) and the time of day.</summary>
    internal static string When(Strings w, double hours)
    {
        long minutes = (long)Math.Floor(hours * 60 + 1e-6);
        long day = Math.DivRem(minutes, 24 * 60, out long rest);
        if (rest < 0)
        {
            rest += 24 * 60;
            day--;
        }

        return w.Fill("sheet.when", ("day", day.ToString("N0", CultureInfo.InvariantCulture)),
            ("hour", (rest / 60).ToString("00", CultureInfo.InvariantCulture)), ("minute", (rest % 60).ToString("00", CultureInfo.InvariantCulture)));
    }

    static string Crimes(INames n, string list) => string.Join(", ", Split(list).Select(c => n.Of('c', c)).Where(c => c.Length > 0));

    static string Faction(Strings w, INames n, string id) => id.Length == 0 ? w["word.nobody"] : n.Of('f', id);

    static string Person(Strings w, Person p) => p.Name.Length > 0 ? p.Name : p.Record.Length > 0 ? p.Record : w["word.someone"];

    /// <summary>The notice group of a kind (one notice per character per group per game hour), or null for none.</summary>
    internal static int? NoticeGroup(EntryKind kind) => kind switch
    {
        EntryKind.Crime or EntryKind.Bounty or EntryKind.BountyEnded or EntryKind.Goods or EntryKind.ClaimedBounty => 1,
        EntryKind.Attack or EntryKind.Carried or EntryKind.RaidEnded => 2,
        EntryKind.Caged or EntryKind.Released or EntryKind.Escaped or EntryKind.Enslaved or EntryKind.Freed or EntryKind.Executed => 3,
        EntryKind.RelationDrop or EntryKind.NowHostile or EntryKind.War => 4,
        EntryKind.Died => 5,
        _ => null,
    };

    /// <summary>The entry's first line: what happened.</summary>
    internal static string Headline(Strings w, INames n, Entry e)
    {
        string f = Faction(w, n, e.Faction);
        string other = Person(w, e.Other);
        switch (e.Kind)
        {
            case EntryKind.Started:
                return w["started"];
            case EntryKind.Crime:
            {
                string crime = Crimes(n, e.Crime);
                if (e.Faction.Length == 0) return w.Fill("crime.committed.nobody", ("crime", crime));
                if (!e.Victim.IsNone) return w.Fill("crime.committed.victim", ("crime", crime), ("faction", f), ("victim", Person(w, e.Victim)));
                string place = n.Of('p', e.Building);
                return place.Length > 0
                    ? w.Fill("crime.committed.building", ("crime", crime), ("faction", f), ("place", place))
                    : w.Fill("crime.committed", ("crime", crime), ("faction", f));
            }
            case EntryKind.Bounty:
                return w.Fill("bounty.booked", ("faction", f), ("amount", Num(e.Amount)), ("total", Num(e.Total)));
            case EntryKind.BountyEnded:
            {
                string why = w["bounty.why." + Key(EndReasons, e.Code, "other")];
                string town = n.Of('t', e.Town);
                return town.Length > 0
                    ? w.Fill("bounty.ended.town", ("faction", f), ("why", why), ("town", town))
                    : w.Fill("bounty.ended", ("faction", f), ("why", why));
            }
            case EntryKind.BountyAtStart:
                return w.Fill("bounty.at.start", ("faction", f), ("total", Num(e.Total)));
            case EntryKind.Goods:
            {
                string place = n.Of('p', e.Building);
                string item = n.Of('g', e.Item);
                return place.Length > 0
                    ? w.Fill("goods.taken.from", ("count", Num(e.Count)), ("item", item), ("place", place))
                    : w.Fill("goods.taken", ("count", Num(e.Count)), ("item", item), ("faction", f));
            }
            case EntryKind.Attack:
                return e.Faction.Length > 0 ? w.Fill("attack.by", ("name", other), ("faction", f)) : w.Fill("attack.by.nofaction", ("name", other));
            case EntryKind.Carried:
                return e.Faction.Length > 0 ? w.Fill("carried", ("name", other), ("faction", f)) : w.Fill("carried.nofaction", ("name", other));
            case EntryKind.Caged:
            {
                string none = e.Faction.Length == 0 ? ".nofaction" : "";
                if ((e.Flags & EntryFlags.Captive) != 0) return w.Fill("caged.captive" + none, ("faction", f));
                string town = n.Of('t', e.Town);
                return town.Length > 0 ? w.Fill("caged.town" + none, ("faction", f), ("town", town)) : w.Fill("caged" + none, ("faction", f));
            }
            case EntryKind.Released:
                return w.Fill("released." + Key(HeldCauses, e.Code, "other") + (e.Faction.Length == 0 ? ".nofaction" : ""), ("faction", f), ("name", other));
            case EntryKind.Escaped:
                return e.Code == 1 ? w.Fill("escaped.slave", ("faction", f))
                    : e.Faction.Length > 0 ? w.Fill("escaped", ("faction", f)) : w["escaped.nofaction"];
            case EntryKind.Enslaved:
                return e.Faction2.Length > 0 ? w.Fill("enslaved.sold", ("from", Faction(w, n, e.Faction2)), ("faction", f)) : w.Fill("enslaved", ("faction", f));
            case EntryKind.Freed:
                return w["freed"];
            case EntryKind.Executed:
                return e.Faction.Length > 0 ? w.Fill("executed", ("name", other), ("faction", f)) : w.Fill("executed.nofaction", ("name", other));
            case EntryKind.Died:
                return Died(w, n, e);
            case EntryKind.RelationDrop:
                return w.Fill("relation.drop", ("faction", f), ("before", e.Amount.ToString(CultureInfo.InvariantCulture)),
                    ("after", e.Total.ToString(CultureInfo.InvariantCulture)));
            case EntryKind.NowHostile:
                return w.Fill("relation.hostile", ("faction", f), ("value", e.Total.ToString(CultureInfo.InvariantCulture)));
            case EntryKind.War:
                return w.Fill(e.Code == 1 ? "relation.war" : "relation.peace", ("faction", f));
            case EntryKind.ClaimedBounty:
                return w.Fill("bounty.claimed", ("name", other), ("amount", Num(e.Amount)), ("faction", f));
            case EntryKind.RaidEnded:
            {
                string town = n.Of('t', e.Town);
                string outcome = w["raid.outcome." + Key(RaidOutcomes, e.Code, "other")];
                return town.Length > 0
                    ? w.Fill("raid.ended.town", ("faction", f), ("town", town), ("outcome", outcome))
                    : w.Fill("raid.ended", ("faction", f), ("outcome", outcome));
            }
            default:
                return w["word.unknown"];
        }
    }

    static string Died(Strings w, INames n, Entry e)
    {
        string site = Key(DeathSites, e.Code, "other");
        bool killer = !e.Other.IsNone;
        string f = Faction(w, n, e.Faction);
        if (site == "offscreen" || (e.Flags & EntryFlags.OffScreen) != 0)
            return e.Faction.Length > 0 ? w.Fill("died.offscreen", ("faction", f)) : w["died.offscreen.nofaction"];
        if (site is "melee" or "bolt" or "execution" or "eaten" or "butchered" && killer)
            return w.Fill(e.Faction.Length > 0 ? $"died.{site}" : $"died.{site}.nofaction", ("name", Person(w, e.Other)), ("faction", f));
        if (site == "rack") return w["died.rack"];
        string cause = Key(DeathCauses, e.Number, "none");
        if (cause is "bleeding" or "starved" or "wound" or "eaten" or "butchered") return w["died.cause." + cause];
        return killer ? w.Fill(e.Faction.Length > 0 ? "died.killer" : "died.killer.nofaction", ("name", Person(w, e.Other)), ("faction", f)) : w["died.other"];
    }

    /// <summary>The explanation under the first line.</summary>
    internal static List<string> Body(Strings w, INames n, Entry e)
    {
        var lines = new List<string>();
        string f = Faction(w, n, e.Faction);
        switch (e.Kind)
        {
            case EntryKind.Crime:
                if (e.Item.Length > 0 && e.Count > 0) lines.Add(w.Fill("crime.goods", ("count", Num(e.Count)), ("item", n.Of('g', e.Item))));
                if ((e.Flags & EntryFlags.Witnessed) != 0)
                    lines.Add(e.Faction2.Length > 0
                        ? w.Fill("crime.witnessed", ("name", Person(w, e.Other)), ("faction", Faction(w, n, e.Faction2)))
                        : w.Fill("crime.witnessed.nofaction", ("name", Person(w, e.Other))));
                if ((e.Flags & EntryFlags.Unseen) != 0) lines.Add(w["crime.unseen"]);
                if ((e.Flags & EntryFlags.Booked) != 0) lines.Add(w.Fill("crime.booked", ("faction", Faction(w, n, e.Faction2))));
                break;
            case EntryKind.Bounty:
                if (e.Crime.Length > 0) lines.Add(w.Fill("bounty.for", ("crime", Crimes(n, e.Crime))));
                if (e.Faction2.Length > 0) lines.Add(w.Fill("bounty.under", ("faction", f), ("victim", Faction(w, n, e.Faction2))));
                if ((e.Flags & EntryFlags.ByDialogue) != 0) lines.Add(w.Fill("bounty.by.dialogue", ("name", Person(w, e.Other))));
                else if ((e.Flags & EntryFlags.ByMod) != 0) lines.Add(w["bounty.by.mod"]);
                else if (!e.Other.IsNone) lines.Add(w.Fill("bounty.by.witness", ("name", Person(w, e.Other))));
                lines.Add(Lasts(w, e));
                break;
            case EntryKind.BountyAtStart:
                if (e.Crime.Length > 0) lines.Add(w.Fill("bounty.for", ("crime", Crimes(n, e.Crime))));
                lines.Add(w["bounty.at.start.note"]);
                lines.Add(Lasts(w, e));
                break;
            case EntryKind.BountyEnded:
                if (e.Total > 0) lines.Add(w.Fill("bounty.ended.was", ("total", Num(e.Total))));
                break;
            case EntryKind.Goods:
                lines.Add(w[(e.Flags & EntryFlags.Witnessed) != 0 ? "goods.caught" : "goods.unnoticed"]);
                if (!e.Victim.IsNone) lines.Add(w.Fill("goods.owner", ("name", Person(w, e.Victim))));
                break;
            case EntryKind.Attack:
                lines.AddRange(Attack(w, n, e));
                break;
            case EntryKind.Carried:
                if (w.Has("reason.short." + e.Number.ToString(CultureInfo.InvariantCulture)) && e.Number > 0)
                    lines.Add(w.Fill("carried.reason", ("reason", w["reason.short." + e.Number.ToString(CultureInfo.InvariantCulture)])));
                break;
            case EntryKind.Caged:
                if (!e.Other.IsNone) lines.Add(w.Fill("caged.by", ("name", Person(w, e.Other))));
                if ((e.Flags & EntryFlags.Captive) != 0)
                {
                    lines.Add(w["caged.captive.note"]);
                    break;
                }

                lines.Add(e.Amount > 0
                    ? w.Fill("caged.bounty", ("amount", Num(e.Amount)), ("crime", Crimes(n, e.Crime)))
                    : w["caged.nobounty"]);
                if (e.Duration < 0) lines.Add(w["caged.life"]);
                else if (e.Duration > 0) lines.Add(w.Fill("caged.sentence", ("hours", Hours(e.Duration))));
                if (e.Bail > 0) lines.Add(w.Fill("caged.bail", ("bail", Num(e.Bail))));
                break;
            case EntryKind.Released or EntryKind.Escaped:
                if (!e.Other.IsNone && e.Kind == EntryKind.Escaped) lines.Add(w.Fill("escaped.by", ("name", Person(w, e.Other))));
                break;
            case EntryKind.RelationDrop:
            {
                string deed = DeedText(w, e);
                lines.Add(e.Victim.IsNone ? w.Fill("relation.because", ("deed", deed)) : w.Fill("relation.because.victim", ("deed", deed), ("victim", Person(w, e.Victim))));
                if ((e.Flags & EntryFlags.Grouped) != 0) lines.Add(w.Fill("relation.grouped", ("count", Num(e.Count))));
                break;
            }
        }

        return lines;
    }

    static string Lasts(Strings w, Entry e)
    {
        if (e.Duration < 0 || (e.Flags & EntryFlags.NeverExpires) != 0) return w["bounty.never"];
        double end = e.Hours + e.Duration;
        return w.Fill("bounty.lasts", ("hours", Hours(e.Duration)), ("until", When(w, end)));
    }

    internal static string DeedText(Strings w, Entry e) => DeedText(w, e.Number, e.Code);

    /// <summary>What a relation drop was for: the kind of cause (a crime, trade, a conversation...) or, for a deed, the deed (a blow, a knockout...).</summary>
    internal static string DeedText(Strings w, int type, int deed)
    {
        string kind = Key(CauseTypes, type, "deed");
        if (kind != "deed") return w["deed.type." + kind];
        foreach (var (value, key) in Deeds) if (value == deed) return w["deed." + key];
        return w["deed.other"];
    }

    /// <summary>Why the attack: the reason, the other attackers, the line said before it and why that line was said to them.</summary>
    static IEnumerable<string> Attack(Strings w, INames n, Entry e)
    {
        string f2 = Faction(w, n, e.Faction2);
        string code = e.Code.ToString(CultureInfo.InvariantCulture);
        string target = Person(w, e.Listener.IsNone ? e.Victim : e.Listener);
        var reason = (Reason)e.Code;
        switch (reason)
        {
            case Reason.Arrest:
                yield return e.Amount <= 0 ? w.Fill("attack.reason.1.nobounty", ("faction", Faction(w, n, e.Faction)))
                    : w.Fill(e.Crime.Length > 0 ? "attack.reason.1" : "attack.reason.1.nocrime", ("amount", Num(e.Amount)),
                        ("faction", e.Faction2.Length > 0 ? f2 : Faction(w, n, e.Faction)), ("crime", Crimes(n, e.Crime)));
                break;
            case Reason.BountyHunters:
                yield return e.Amount > 0 ? w.Fill("attack.reason.2", ("amount", Num(e.Amount)), ("faction", f2)) : w["attack.reason.2.nobounty"];
                break;
            case Reason.CaughtInCrime:
                yield return e.Crime.Length > 0 ? w.Fill("attack.reason.3", ("crime", Crimes(n, e.Crime))) : w["attack.reason.3.nocrime"];
                break;
            case Reason.DisguiseSeen:
                yield return w.Fill("attack.reason.4", ("faction", f2));
                break;
            case Reason.EscapedSlave:
                yield return w.Fill("attack.reason.5", ("faction", f2));
                break;
            case Reason.EscapedPrisoner:
                yield return w.Fill("attack.reason.15", ("faction", f2));
                break;
            case Reason.Conversation:
                break;
            case Reason.Raid:
            {
                string town = n.Of('t', e.Town);
                yield return town.Length > 0 ? w.Fill("attack.reason.7", ("town", town), ("faction", f2)) : w.Fill("attack.reason.7.notown", ("faction", f2));
                break;
            }
            case Reason.Campaign:
                yield return w.Fill("attack.reason.16", ("faction", f2), ("campaign", n.Of('g', e.Item)));
                break;
            case Reason.Hired:
                yield return !e.Third.IsNone ? w.Fill("attack.reason.8", ("name", Person(w, e.Third))) : w["attack.reason.8.nobody"];
                break;
            case Reason.FirstStrike:
                yield return w.Fill("attack.reason.9", ("striker", Person(w, e.Third)), ("struck", Person(w, e.Victim)), ("ago", Ago(w, e.Duration)));
                break;
            case Reason.Defending:
                yield return w["attack.reason.10"];
                if (e.Note.Length > 0) yield return w.Fill("attack.reason.14.note", ("note", e.Note));
                break;
            case Reason.Bandits:
                yield return w["attack.reason.11"];
                break;
            case Reason.HostileFaction:
                yield return e.Count > 0
                    ? w.Fill("attack.reason.12.war", ("faction", Faction(w, n, e.Faction)))
                    : w.Fill("attack.reason.12", ("faction", Faction(w, n, e.Faction)), ("value", e.Total.ToString(CultureInfo.InvariantCulture)));
                if (!e.Third.IsNone)
                    yield return w.Fill("attack.reason.12.drop", ("name", Person(w, e.Third)), ("deed", DeedText(w, (int)e.Amount, e.Number)),
                        ("when", When(w, e.Duration)));
                break;
            case Reason.Animal:
            {
                string animal = n.Of('g', e.Item);
                if (animal.Length == 0) animal = Person(w, e.Other);
                yield return e.Number switch
                {
                    144 => w.Fill("attack.reason.13.territory", ("animal", animal)),
                    21 => w.Fill("attack.reason.13.hunting", ("animal", animal)),
                    _ => w.Fill("attack.reason.13", ("animal", animal)),
                };
                break;
            }
            default:
                yield return w["attack.reason.14"];
                if (e.Note.Length > 0) yield return w.Fill("attack.reason.14.note", ("note", e.Note));
                break;
        }

        if (e.Line.Length > 0 || e.Quote.Length > 0)
            foreach (string line in LineWords(w, n, e, target)) yield return line;
        else if (reason == Reason.Conversation)
            yield return w["attack.reason.6.noline"];

        if (e.Also.Count > 0) yield return w.Fill("attack.also", ("names", string.Join(", ", e.Also.Select(p => Person(w, p)))));
        if ((e.Flags & EntryFlags.FromBlow) != 0) yield return w["attack.fromblow"];
    }

    static string Ago(Strings w, double hours)
    {
        if (hours >= 1) return w.Fill(Math.Round(hours) == 1 ? "ago.hour" : "ago.hours", ("n", Hours(hours)));
        int minutes = Math.Max(1, (int)Math.Round(hours * 60));
        return w.Fill(minutes == 1 ? "ago.minute" : "ago.minutes", ("n", minutes.ToString(CultureInfo.InvariantCulture)));
    }

    /// <summary>
    /// The line said before the attack: who stopped them first (an earlier conversation's line that opened this one), what the player answered, the
    /// line itself, and each filter that made those lines be said to this squad.
    /// </summary>
    static IEnumerable<string> LineWords(Strings w, INames n, Entry e, string target)
    {
        var opened = e.Clauses.FirstOrDefault(c => c.Kind == ClauseKind.OpenedBy);
        if (opened is { Ids.Length: >= 3 })
        {
            string who = opened.Ids.Length >= 4 && opened.Ids[3].Length > 0 ? opened.Ids[3] : Person(w, e.Speaker);
            yield return w.Fill("line.opened", ("speaker", who), ("quote", Quote(opened.Ids[2], n.Of('l', opened.Ids[0]))));
        }

        var reply = e.Clauses.FirstOrDefault(c => c.Kind == ClauseKind.Reply);
        string quote = Quote(e.Quote, n.Of('l', e.Line));
        string speaker = Person(w, e.Speaker.IsNone ? e.Other : e.Speaker);
        if (reply is { Ids.Length: > 0 } && n.Of('l', reply.Ids[0]) is { Length: > 0 } answer)
            yield return w.Fill("line.reply", ("name", Person(w, reply.Matched.IsNone ? e.Listener : reply.Matched)), ("answer", answer));
        yield return quote.Length > 0
            ? w.Fill("line.said", ("speaker", speaker), ("listener", target), ("quote", quote))
            : w.Fill("line.said.noquote", ("speaker", speaker), ("listener", target));

        foreach (var c in e.Clauses)
        {
            switch (c.Kind)
            {
                case ClauseKind.TargetRace:
                {
                    int tail = c.Code == 2 && c.Ids.Length >= 2 ? 2 : c.Code == 1 && c.Ids.Length >= 1 ? 1 : 0;
                    string races = RaceList(w, n, c.Ids[..^tail]);
                    string race = tail > 0 ? n.Of('g', c.Ids[^tail]) : "";
                    string group = tail == 2 ? n.Of('g', c.Ids[^1]) : "";
                    yield return c.Matched.IsNone ? w.Fill("line.race.nomatch", ("races", races))
                        : race.Length == 0 ? w.Fill("line.race.norace", ("races", races), ("name", Person(w, c.Matched)))
                        : group.Length > 0 ? w.Fill("line.race.group", ("races", races), ("name", Person(w, c.Matched)), ("race", race), ("group", group))
                        : w.Fill("line.race", ("races", races), ("name", Person(w, c.Matched)), ("race", race));
                    break;
                }
                case ClauseKind.ListenerCondition:
                    if (Condition(w, n, c) is { Length: > 0 } text) yield return text;
                    break;
                case ClauseKind.NoCoexist:
                    yield return w.Fill("line.nocoexist", ("speaker", Faction(w, n, c.Ids.ElementAtOrDefault(0) ?? "")),
                        ("faction", Faction(w, n, c.Ids.ElementAtOrDefault(1) ?? "")));
                    break;
                case ClauseKind.SpeakerFaction:
                    yield return w.Fill("line.speaker.faction", ("factions", string.Join(", ", c.Ids.Select(id => Faction(w, n, id)))));
                    break;
            }
        }
    }

    static string Quote(string said, string data) => (said.Length > 0 ? said : data).Replace('\n', ' ').Replace('\r', ' ').Trim();

    /// <summary>A race list as names: at most six, then "and N more".</summary>
    static string RaceList(Strings w, INames n, string[] ids)
    {
        var names = ids.Select(id => n.Of('g', id)).Where(s => s.Length > 0).Distinct(StringComparer.Ordinal).ToList();
        if (names.Count <= 6) return string.Join(", ", names);
        return string.Join(", ", names.Take(6)) + w.Fill("line.race.list.more", ("n", (names.Count - 6).ToString(CultureInfo.InvariantCulture)));
    }

    /// <summary>One listener-side condition as a plain sentence about who it matched, or "" when the sheet does not name it.</summary>
    static string Condition(Strings w, INames n, Clause c)
    {
        string name = Person(w, c.Matched);
        bool yes = c.Value > 0;
        return c.Code switch
        {
            45 => w.Fill(yes ? "line.cond.female" : "line.cond.male", ("name", name)),
            59 => w.Fill(yes ? "line.cond.slave" : "line.cond.notslave", ("name", name)),
            61 => w.Fill("line.cond.slaveofmine", ("name", name)),
            62 => w.Fill("line.cond.escapedslave", ("name", name)),
            64 => w.Fill("line.cond.shackles", ("name", name)),
            65 => n.Of('g', c.Ids.ElementAtOrDefault(0) ?? "") is { Length: > 0 } race
                ? w.Fill(yes ? "line.cond.samerace" : "line.cond.otherrace", ("name", name), ("race", race))
                : w.Fill(yes ? "line.cond.samerace.norace" : "line.cond.otherrace.norace", ("name", name)),
            71 => w.Fill("line.cond.starving", ("name", name)),
            79 => w.Fill(yes ? "line.cond.robot" : "line.cond.notrobot", ("name", name)),
            25 => w.Fill("line.cond.enemy", ("name", name)),
            1 => w.Fill(c.Compare == 1 ? "line.cond.relation.below" : "line.cond.relation.above", ("name", name),
                ("value", c.Value.ToString(CultureInfo.InvariantCulture))),
            4 or 5 or 46 => w.Fill("line.cond.carrying", ("name", name)),
            40 or 47 => w.Fill("line.cond.bounty", ("name", name)),
            69 => w.Fill("line.cond.illegal", ("name", name)),
            14 => w.Fill("line.cond.imprisoned", ("name", name)),
            _ => "",
        };
    }

    /// <summary>The header: name, status and current bounties.</summary>
    internal static List<string> Header(Strings w, SheetView v)
    {
        var lines = new List<string> { w.Fill("sheet.title", ("name", v.Name)) };
        var s = v.Status;
        string status = s.Kind switch
        {
            SheetStatusKind.Dead => w["status.dead"],
            SheetStatusKind.Carried => s.Faction.Length > 0 ? w.Fill("status.carried", ("name", s.Who), ("faction", s.Faction)) : w.Fill("status.carried.nofaction", ("name", s.Who)),
            SheetStatusKind.Caged => s.Hours < 0
                ? w.Fill("status.caged.life", ("faction", s.Faction), ("town", Town(w, s.Town)), ("bail", Num(s.Bail)))
                : w.Fill("status.caged", ("faction", s.Faction), ("town", Town(w, s.Town)), ("hours", Hours(s.Hours)), ("bail", Num(s.Bail))),
            SheetStatusKind.Captive => w.Fill("status.captive", ("faction", s.Faction)),
            SheetStatusKind.Enslaved => s.Faction.Length > 0 ? w.Fill("status.enslaved", ("faction", s.Faction)) : w["status.enslaved.nobody"],
            SheetStatusKind.Escaping => w.Fill("status.escaping", ("faction", s.Faction)),
            SheetStatusKind.ExSlave => w["status.exslave"],
            SheetStatusKind.Free => w["status.free"],
            _ => w["status.unknown"],
        };
        lines.Add(w.Fill("status.label", ("status", status)));
        if (v.Bounties.Count == 0) lines.Add(w["bounties.none"]);
        else
        {
            lines.Add(w["bounties.label"]);
            foreach (var b in v.Bounties)
                lines.Add(w.Fill("bounty.line", ("faction", b.Faction), ("amount", Num(b.Amount)),
                    ("crimes", b.Crimes.Length > 0 ? b.Crimes : w["bounty.unknown.crimes"]),
                    ("left", b.HoursLeft < 0 ? w["bounty.never.short"] : w.Fill("bounty.left", ("hours", Hours(b.HoursLeft))))));
        }

        return lines;
    }

    static string Town(Strings w, string town) => town.Length > 0 ? town : w["word.somewhere"];

    /// <summary>
    /// The paper's tooltip lines (the game shows a record's description the same for every item, so the sheet goes into the lines mods add to an
    /// item's tooltip, at most 8 for all mods together, each cut at 80 characters): name and status, the bounty, the four newest entries and how
    /// to open the window.
    /// </summary>
    internal static List<HoverLine> HoverLines(Strings w, INames n, SheetView v)
    {
        var lines = new List<HoverLine> { new(w.Fill("sheet.title", ("name", v.Name)), StatusShort(w, v.Status.Kind)) };
        if (v.Bounties.Count == 0) lines.Add(new(w["bounty.short.none"]));
        else
        {
            var top = v.Bounties.MaxBy(b => b.Amount)!;
            lines.Add(new(v.Bounties.Count == 1
                ? w.Fill("bounty.short.one", ("faction", top.Faction), ("amount", Num(top.Amount)))
                : w.Fill("bounty.short.more", ("faction", top.Faction), ("amount", Num(top.Amount)), ("n", Num(v.Bounties.Count - 1)))));
        }

        int shown = 0;
        // The date goes in the label, not the value column: a long label runs into the value (seen in the live run).
        for (int i = v.Entries.Count - 1; i >= 0 && shown < 4; i--, shown++)
            lines.Add(new(Cut(w.Fill("sheet.hover.entry", ("when", When(w, v.Entries[i].Hours)), ("line", Headline(w, n, v.Entries[i]))), HoverWidth)));
        if (v.Entries.Count == 0) lines.Add(new(w["sheet.empty"]));
        lines.Add(new(w["sheet.right.click"]));
        return lines;
    }

    /// <summary>
    /// The line for the notices folded in a game minute (past two of a kind): "Also new on the charge sheets of A, B, C and 9 others." Names in the
    /// order their notices came, at most three by name.
    /// </summary>
    internal static string HeldNotice(Strings w, IReadOnlyList<string> names)
    {
        const int Named = 3;
        string named = string.Join(", ", names.Take(Named).Select(n => n.Length > 0 ? n : w["word.someone"]));
        if (names.Count == Named + 1) named = w.Fill("sheet.notice.other", ("names", named));
        else if (names.Count > Named) named = w.Fill("sheet.notice.others", ("names", named), ("n", Num(names.Count - Named)));
        return w.Fill("sheet.notice.more", ("names", named));
    }

    /// <summary>The lines of a paper that is not the current copy (VOID), or whose sheet is no longer kept.</summary>
    internal static List<HoverLine> VoidLines(Strings w) => [new(w["sheet.void.short"], Warn: true), new(w["sheet.void.line2"])];

    internal static List<HoverLine> GoneLines(Strings w) => [new(w["sheet.gone.short"], Warn: true), new(w["sheet.gone.line2"])];

    /// <summary>The longest entry line shown in a tooltip (the game cuts a line at 80 characters; a shorter line keeps the tooltip narrow).</summary>
    internal const int HoverWidth = 72;

    static string Cut(string text, int max) => text.Length <= max ? text : text[..(max - 1)].TrimEnd() + "…";

    static string StatusShort(Strings w, SheetStatusKind kind) => w["status.short." + kind.ToString().ToLowerInvariant()];

    /// <summary>The window's text: header, then every kept entry newest first, with the game's colour marks (a # in a name doubled).</summary>
    internal static string Window(Strings w, INames n, SheetView v, string light, string quiet, string gold)
    {
        var b = new StringBuilder();
        foreach (string line in Header(w, v)) b.Append(light).Append(Plain(line)).Append('\n');
        b.Append('\n').Append(quiet).Append(Plain(w.Fill("sheet.window.entries", ("count", Num(v.Entries.Count))))).Append('\n');
        for (int i = v.Entries.Count - 1; i >= 0; i--)
        {
            var e = v.Entries[i];
            string place = n.Of('t', e.Town);
            b.Append('\n').Append(quiet).Append(Plain(place.Length > 0 ? w.Fill("sheet.where", ("when", When(w, e.Hours)), ("place", place)) : When(w, e.Hours)))
                .Append('\n');
            b.Append(gold).Append(Plain(Headline(w, n, e))).Append('\n');
            foreach (string line in Body(w, n, e)) b.Append(light).Append(Plain(line)).Append('\n');
        }

        if (v.Entries.Count == 0) b.Append(light).Append(Plain(w["sheet.empty"]));
        return b.ToString();
    }

    /// <summary>A # starts a colour in the game's texts, so one in a name is doubled; runs of spaces are made single (they break wrapped colours).</summary>
    internal static string Plain(string text) => string.Join(' ', text.Replace("#", "##", StringComparison.Ordinal).Split(' ', StringSplitOptions.RemoveEmptyEntries));

    /// <summary>The window's text for a paper that is not the current copy, or whose sheet is gone.</summary>
    internal static string Void(Strings w) => w["sheet.void"];

    internal static string Gone(Strings w) => w["sheet.gone"];
}
