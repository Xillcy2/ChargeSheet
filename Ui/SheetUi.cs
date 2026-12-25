using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using ChargeSheet.Core;
using ChargeSheet.Game;
using Meitou.Data.Ui;
using Meitou.Game.Ui;
using Meitou.Localisation;
using Meitou.Modding;

namespace ChargeSheet.Ui;

/// <summary>
/// The paper's text and the sheet's window (spec 1, 4.3, 4.5). Window thread and tooltip threads: everything here reads only the running world's
/// <see cref="Snapshot"/> and never touches a world.
/// </summary>
internal static class SheetUi
{
    internal const string WindowId = "sheet";
    internal const string Screen = "mod:" + ChargeSheetMod.Id + ":" + WindowId;
    const string Root = "CsRoot", Text = "CsText";
    const float Width = 760, Height = 660, InsideWidth = 754, InsideHeight = 616;
    /// <summary>The game draws a scrolling box's text in its own dark ink unless the text has its own colour.</summary>
    const string Light = "#E0D6BD", Quiet = "#AA9E85", Gold = "#E8BD66";

    static ModContext? s_context;
    static volatile UiRegistration? s_registration;
    static SheetSystem? s_system;
    static long s_seenOpen, s_refreshed = -1, s_refreshedAt;
    static int s_number;
    static (long Serial, int Number, string Text) s_windowText;
    static readonly ConcurrentDictionary<int, (long Serial, UiItemTooltipLine[] Lines)> s_hover = new();

    internal static Snapshot Now => SheetSystem.Current?.Published ?? Snapshot.Empty;

    internal static void Register(ModContext c)
    {
        ModWindowStyling.MeitouWindowTheme.Install(c, Screen);
        s_context = c;
        c.AddWindow(WindowId, MyGuiReader.ParseLayout(Layout()), Bind);
        c.AddFrame(_ => Frame());
        c.AddUi(new Extension());
    }

    /// <summary>
    /// The text source: the paper's name (an old copy's says VOID; its tag picks the sheet) and description. The game asks a record's description
    /// without the item's tag, the same for every paper, so the sheet itself is in the tooltip lines (<see cref="Lines"/>).
    /// </summary>
    internal static string? Source(ShownTextContext asked)
    {
        if (asked.Kind != ShownTextKind.Record || asked.Key != SheetSystem.Paper) return null;
        var w = Strings.Current;
        if (asked.Field == "description") return w.Has("item.description") ? w["item.description"] : null;
        if (asked.Field != "name") return null;
        bool current = SheetSystem.ReadTag(asked.TagOf(SheetSystem.TagKey)) is not { } tag
            || Now.Sheets.TryGetValue(tag.Number, out var view) && view.Copy == tag.Copy;
        string key = current ? "item.name" : "item.name.void";
        return w.Has(key) ? w[key] : null;
    }

    /// <summary>The paper's tooltip lines: its sheet's, or VOID, or "no longer kept"; none for any other item or a paper without a tag.</summary>
    internal static IEnumerable<UiItemTooltipLine> Lines(UiItemTooltipContext item) =>
        item.Record == SheetSystem.Paper && SheetSystem.ReadTag(item.TagOf(SheetSystem.TagKey)) is { } tag ? Hover(Now, tag.Number, tag.Copy) : [];

    internal static readonly UiLineStyle Warn = new(Label: new System.Numerics.Vector4(0.86f, 0.32f, 0.26f, 1f));

    /// <summary>The tooltip lines of one paper (kept until shown text changes).</summary>
    internal static UiItemTooltipLine[] Hover(Snapshot snap, int number, int copy)
    {
        var w = Strings.Current;
        if (!snap.Sheets.TryGetValue(number, out var view)) return Shown(Words.GoneLines(w));
        if (view.Copy != copy) return Shown(Words.VoidLines(w));
        if (s_hover.TryGetValue(number, out var kept) && kept.Serial == snap.TextSerial) return kept.Lines;
        var lines = Shown(Words.HoverLines(w, snap, view));
        s_hover[number] = (snap.TextSerial, lines);
        return lines;
    }

    static UiItemTooltipLine[] Shown(List<HoverLine> lines) =>
        [.. lines.Select(l => new UiItemTooltipLine(l.Label, l.Value) { Style = l.Warn ? Warn : null })];

    static void Frame()
    {
        if (s_context is not { } c) return;
        var system = SheetSystem.Current;
        var snap = system?.Published ?? Snapshot.Empty;
        if (!ReferenceEquals(system, s_system))
        {
            // Another world (a load, a new game, the title): nothing it asked before may open, and the window shows nothing of the old one. The
            // papers' names the game kept were answered for the old world's sheets: asked again.
            s_system = system;
            s_seenOpen = snap.OpenSerial;
            s_hover.Clear();
            s_refreshed = -1;
            if (c.Interface.IsWindowOpen(WindowId)) c.Interface.CloseWindow(WindowId);
        }

        if (snap.OpenSerial != s_seenOpen)
        {
            s_seenOpen = snap.OpenSerial;
            if (snap.Sheets.ContainsKey(snap.OpenNumber))
            {
                s_number = snap.OpenNumber;
                if (!c.Interface.IsWindowOpen(WindowId)) c.Interface.OpenWindow(WindowId);
            }
        }
        else if (c.Interface.IsWindowOpen(WindowId) && !snap.Sheets.ContainsKey(s_number))
        {
            c.Interface.CloseWindow(WindowId);
        }

        // The papers' names again, after a copy was replaced or a sheet started or ended, at most once a real second. Nothing else the game keeps
        // comes from this mod (the tooltip lines are asked each time a tooltip shows), and a refresh is not free: the game then asks every mod's
        // text source again for every text it shows and builds its research, craft and machine panels again. Up to 0.1.1 it was asked after every
        // change to any sheet, about once every few real seconds in a fight.
        long now = Environment.TickCount64;
        if (snap.NameSerial != s_refreshed && now - s_refreshedAt >= 1000 && s_registration is { } r)
        {
            s_refreshed = snap.NameSerial;
            s_refreshedAt = now;
            r.RefreshText();
        }
    }

    static void Bind(UiWindowBind w)
    {
        var (width, height) = Size(w.ScreenSize.X, w.ScreenSize.Y, w.UiScale);
        w.Bindings.Positions[Root] = new UiRect(0, 0, width, height);
        var snap = Now;
        if (!snap.Sheets.TryGetValue(s_number, out var view))
        {
            w.Bindings.Hidden.Add(Root);
            return;
        }

        w.Bindings.Text[Root] = Words.Plain(Strings.Current.Fill("sheet.title", ("name", view.Name)));
        if (s_windowText.Serial != snap.TextSerial || s_windowText.Number != s_number)
            s_windowText = (snap.TextSerial, s_number, Words.Window(Strings.Current, snap, view, Light, Quiet, Gold));
        w.Bindings.Text[Text] = s_windowText.Text;
    }

    /// <summary>Esc closes the sheet when it is the front window.</summary>
    static bool Key(UiKeyInput key)
    {
        if (!key.Cancel || s_context is not { } c || !c.Interface.IsWindowOpen(WindowId)) return false;
        if (key.OpenScreens.Count == 0 || key.OpenScreens[^1] != Screen) return false;
        c.Interface.CloseWindow(WindowId);
        return true;
    }

    /// <summary>The window's size on this screen, smaller when the screen is too small (the game keeps 24 pixels free).</summary>
    internal static (float Width, float Height) Size(float screenWidth, float screenHeight, float scale)
    {
        scale = MathF.Max(0.1f, scale);
        float side = (Width - InsideWidth) * scale, bar = (Height - InsideHeight) * scale;
        float fit = MathF.Min(1, MathF.Min((screenWidth - 24 - side) / (InsideWidth * scale), (screenHeight - 24 - bar) / (InsideHeight * scale)));
        return (MathF.Floor(InsideWidth * scale * fit + side), MathF.Floor(InsideHeight * scale * fit + bar));
    }

    internal static string Layout()
    {
        static string F(float v) => (v).ToString("0.######", CultureInfo.InvariantCulture);
        var x = new StringBuilder();
        x.Append("<MyGUI type=\"Layout\" version=\"3.2.0\">\n");
        x.Append($"<Widget type=\"Window\" skin=\"Kenshi_WindowCX\" position=\"0 0 {F(Width)} {F(Height)}\" layer=\"Window\" name=\"{Root}\">\n");
        float left = 16, top = 10, w = InsideWidth - 32, h = InsideHeight - 20;
        x.Append($"<Widget type=\"EditBox\" skin=\"Kenshi_EditBoxStrechEmpty\" position_real=\"{F(left / InsideWidth)} {F(top / InsideHeight)} {F(w / InsideWidth)} {F(h / InsideHeight)}\" name=\"{Text}\">\n");
        foreach (string key in (string[])["MultiLine", "Static", "ReadOnly", "WordWrap", "VisibleVScroll"]) x.Append($"<Property key=\"{key}\" value=\"true\"/>\n");
        x.Append("<Property key=\"TextColour\" value=\"0.88 0.84 0.74\"/>\n");
        x.Append("</Widget>\n</Widget>\n</MyGUI>\n");
        return x.ToString();
    }

    /// <summary>The game makes one interface per world and asks each extension to register again: the newest registration is the one refreshed.</summary>
    internal sealed class Extension : IUiExtension
    {
        public string Id => ChargeSheetMod.Id + ".sheet";

        public void Register(UiRegistration registration)
        {
            s_registration = registration;
            registration.AddText(Source);
            registration.AddItemTooltipLines(Lines);
            registration.AddKeyInput(Key);
        }
    }
}
