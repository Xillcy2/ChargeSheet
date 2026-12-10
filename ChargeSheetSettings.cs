using Meitou.Modding;

namespace ChargeSheet;

/// <summary>
/// The settings group on Esc > Settings > Mods (spec 7). The game's rules (docs/modding.md "Settings"): public get/set properties marked [Setting], in
/// declaration order; bool = Off/On switch, int = slider (Min and Max required). One bad setting refuses the whole mod, so ChargeSheetCheck builds this
/// group offline. The player's values live in meitou.user.json, so an update keeps them; the values below are the defaults.
/// </summary>
public sealed class ChargeSheetSettings
{
    [Setting("Notices", Hint = "A line at the top of the screen when something is written on a charge sheet (at most one an hour per person and kind; when many people get one at once, one line names them).")]
    public bool Notices { get; set; } = true;

    [Setting("Record relation drops", Hint = "Write on the sheet when a faction likes you less because of what this person did.")]
    public bool Relations { get; set; } = true;

    [Setting("Entries kept", Min = 20, Max = 200, Step = 10,
        Hint = "How many entries each sheet keeps (the oldest go first). Entries about a bounty that is still open are always kept.")]
    public int Kept { get; set; } = 60;

    internal Options ToOptions() => new() { Notices = Notices, Relations = Relations, Kept = Math.Clamp(Kept, 20, 200) };
}

/// <summary>The settings as the mod reads them: replaced whole on a change, read anywhere through <see cref="Current"/>.</summary>
internal sealed record Options
{
    internal static volatile Options Current = new();

    public bool Notices { get; init; } = true;
    public bool Relations { get; init; } = true;
    public int Kept { get; init; } = 60;

    internal string Describe() => $"notices {(Notices ? "on" : "off")}, relation drops {(Relations ? "on" : "off")}, {Kept} entries kept";
}
