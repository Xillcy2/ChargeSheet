namespace ChargeSheet.Core;

/// <summary>One sheet as the window thread sees it (immutable copies: entries are cloned when a sheet changes).</summary>
internal sealed record SheetView(int Number, int Copy, string Name, SheetStatus Status, IReadOnlyList<BountyView> Bounties, IReadOnlyList<Entry> Entries,
    long Version);

internal enum SheetStatusKind { Unknown, Free, Dead, Carried, Caged, Captive, Enslaved, Escaping, ExSlave }

internal sealed record SheetStatus(SheetStatusKind Kind, string Faction = "", string Town = "", string Who = "", double Hours = 0, long Bail = 0);

internal sealed record BountyView(string Faction, long Amount, string Crimes, double HoursLeft);
