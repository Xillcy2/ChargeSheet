using System.Collections.Frozen;
using ChargeSheet.Core;
using ChargeSheet.Game;
using ChargeSheet.Ui;
using Meitou.Data.Ui;

namespace ChargeSheetCheck;

static partial class Checks
{
    sealed class StubNames : INames
    {
        public string Of(char kind, string id) => id.Length == 0 ? "" : kind switch { 'p' => "the Bar", 'l' => "Some line.", _ => "<" + id + ">" };
    }

    /// <summary>Every kind, reason, code and clause through the words: no missing key, no unfilled placeholder.</summary>
    internal static void WordsCover()
    {
        var w = Strings.Current;
        var n = new StubNames();
        var bad = new List<string>();
        int texts = 0;
        var people = new[] { Person.None, new Person(1, "r", "Paladin") };
        foreach (var kind in Enum.GetValues<EntryKind>().Where(k => k != EntryKind.None))
            foreach (int code in Enumerable.Range(0, 17))
                foreach (int number in new[] { 0, 1, 2, 3, 4, 5, 6, 144, 21 })
                    foreach (string faction in new[] { "", "f" })
                        foreach (var other in people)
                            foreach (long amount in new long[] { 0, 500 })
                            {
                                var e = new Entry
                                {
                                    Kind = kind, Code = code, Number = number, Faction = faction, Faction2 = faction, Other = other, Victim = other, Third = other,
                                    Amount = amount, Total = amount, Crime = amount > 0 ? "Theft" : "", Item = amount > 0 ? "i" : "", Count = amount > 0 ? 2 : 0,
                                    Town = faction, Building = faction, Duration = number == 0 ? -1 : 12, Bail = amount, Hours = 50,
                                    Flags = (EntryFlags)(code % 2 == 0 ? 0xFFF : 0), Note = number == 1 ? "an arrest" : "",
                                    Line = number == 2 ? "l" : "", Quote = number == 3 ? "Heretic!" : "", Speaker = other, Listener = other,
                                    Also = amount > 0 ? [new Person(2, "r", "Samurai")] : [],
                                    Clauses = number != 4 ? [] :
                                    [
                                        Clause.Of(ClauseKind.OpenedBy, ids: ["l1", "d1", "Stop!", "Paladin", "r"]),
                                        Clause.Of(ClauseKind.Reply, ids: ["l2"], matched: other),
                                        Clause.Of(ClauseKind.TargetRace, 1, ids: ["a", "b", "c", "d", "e", "f", "g", "h", "hive"], matched: other),
                                        Clause.Of(ClauseKind.TargetRace, ids: ["a"]),
                                        Clause.Of(ClauseKind.TargetRace, 2, ids: ["a", "b", "human"], matched: other),
                                        Clause.Of(ClauseKind.NoCoexist, ids: ["f1", "f2"]),
                                        Clause.Of(ClauseKind.SpeakerFaction, ids: ["f1"]),
                                        .. Words.Conditions.SelectMany(c => new[]
                                        {
                                            Clause.Of(ClauseKind.ListenerCondition, c, 1, 1, ["x"], other), Clause.Of(ClauseKind.ListenerCondition, c, 0, 0, ["x"], other),
                                        }),
                                    ],
                                };
                                foreach (string text in Words.Body(w, n, e).Prepend(Words.Headline(w, n, e)))
                                {
                                    texts++;
                                    if (text.Contains('[') || text.Contains('{') || text.Length == 0) bad.Add($"{kind}/{code}/{number}: {text}");
                                }
                            }

        T.Ok(bad.Count == 0, $"words: {texts} texts from every kind, reason, code and clause, none with a missing key or unfilled placeholder"
            + (bad.Count > 0 ? $"; {bad.Count} bad, first: {string.Join(" | ", bad.Distinct().Take(6))}" : ""));

        bad.Clear();
        foreach (var kind in Enum.GetValues<SheetStatusKind>())
        {
            var view = new SheetView(1, 1, "Fearful", new SheetStatus(kind, "Holy Nation", "Blister Hill", "Paladin", 12, 4000),
                [new BountyView("Holy Nation", 3000, "Assault", 40), new BountyView("United Cities", 20000, "", -1)], [], 1);
            var header = Words.Header(w, view);
            if (header.Any(h => h.Contains('[') || h.Contains('{'))) bad.Add("header " + kind);
        }

        T.Ok(bad.Count == 0, "words: every status and bounty line of the header");
        T.Ok(Words.When(w, 0) == "Day 0, 00:00" && Words.When(w, 24 * 4 + 13.9) == "Day 4, 13:54" && Words.When(w, 36 + 8 / 60.0) == "Day 1, 12:08", "words: game hours as the HUD shows them (Day = hours / 24, as GameClock.Day)");
        T.Ok(!Words.NoticeGroup(EntryKind.Started).HasValue && !Words.NoticeGroup(EntryKind.BountyAtStart).HasValue
            && Words.NoticeGroup(EntryKind.Attack) != Words.NoticeGroup(EntryKind.Crime), "words: notice groups (none for the sheet's start)");
    }

    internal static void Window()
    {
        var w = Strings.Current;
        var n = new StubNames();
        var layout = MyGuiReader.ParseLayout(SheetUi.Layout());
        T.Ok(layout.Roots.Count == 1 && layout.Roots[0].Children.Count == 1 && layout.Roots[0].Name == "CsRoot", "window: the layout reads as the game reads it");
        var (width, height) = SheetUi.Size(1280, 720, 1);
        T.Ok(width <= 1280 - 24 + 6 && height <= 720 - 24 + 44 && width > 300, $"window: fits a small screen ({width} x {height} at 1280 x 720)");

        var many = Enumerable.Range(0, 200).Select(i => new Entry
        {
            Kind = EntryKind.Attack, Code = 6, Hours = i, Other = new Person(1, "r", "Paladin"), Quote = new string('x', 300), Faction = "f",
            Clauses = [Clause.Of(ClauseKind.TargetRace, 1, ids: ["a", "hive"], matched: new Person(2, "r", "Fearful"))],
        }).ToList();
        var view = new SheetView(4, 2, "Fearful", new SheetStatus(SheetStatusKind.Free), [], many, 1);
        var hover = Words.HoverLines(w, n, view);
        T.Ok(hover.Count <= 7 && hover[^1].Label == w["sheet.right.click"] && hover.Skip(2).Take(4).All(l => l.Label.Length <= Words.HoverWidth && l.Value is null)
                && hover.All(l => l.Label.Length + (l.Value?.Length ?? 0) <= 80),
            $"window: the tooltip has at most 7 lines (8 for all mods), each within the game's 80 characters, and ends with how to open the sheet ({hover.Count}: {string.Join(" | ", hover.Select(l => l.Label + (l.Value is null ? "" : " / " + l.Value)))})");
        string text = Words.Window(w, n, view, "#E0D6BD", "#AA9E85", "#E8BD66");
        T.Ok(text.Contains("#E8BD66") && text.Split('\n').Length > 600, "window: every kept entry, coloured, newest first");
        T.Ok(Words.Plain("a #b  c") == "a ##b c", "window: a # in a name is doubled and spaces made single");

        var snap = new Snapshot(5, 50, new Dictionary<int, SheetView> { [4] = view }.ToFrozenDictionary(), FrozenDictionary<string, string>.Empty, 0, 0) { TextSerial = 3 };
        T.Ok(SheetUi.Hover(snap, 4, 1)[0].Label.StartsWith("VOID") && SheetUi.Hover(snap, 5, 1)[0].Label == w["sheet.gone.short"] && SheetUi.Hover(snap, 4, 2)[0].Label.StartsWith("CHARGE SHEET")
            && SheetUi.Hover(snap, 4, 1)[0].Style is not null,
            "window: an old copy reads VOID, a paper whose sheet is gone reads No longer kept, the current copy its sheet");
    }
}
