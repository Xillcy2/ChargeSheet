namespace ChargeSheet.Core;

/// <summary>
/// One character's sheet: who it is about, the paper's copy number and the entries. Keyed by the character's lasting id in the system. Changed only
/// in the system's serial step; the window thread sees copies (<see cref="SheetView"/>).
/// </summary>
internal sealed class Sheet
{
    /// <summary>The character's lasting id (the key).</summary>
    internal ulong Lasting;
    /// <summary>The mod's own number for this sheet, written on its papers (it survives an import, where lasting ids are given anew).</summary>
    internal int Number;
    /// <summary>The copy now valid: a paper with another copy number is void.</summary>
    internal int Copy;
    /// <summary>The character's record and name as last seen (names for papers whose owner is not in the world).</summary>
    internal string Record = "";
    internal string Name = "";
    /// <summary>The platoon the character was last seen in (an off-screen death names the platoon and the record, not the character).</summary>
    internal int Platoon = -1;
    internal bool Dead;
    /// <summary>Slavery as last seen, to notice a change (no observer reports it).</summary>
    internal byte SlaveState;
    internal string SlaveOwner = "";
    /// <summary>The owner's faction index the slavery check last saw (not saved: after a load the first check compares the names once).</summary>
    internal int SlaveOwnerSeen = int.MinValue;
    /// <summary>Each booking faction's bounty total as last seen: a booking's raise is the new total less this.</summary>
    internal SortedDictionary<string, long> Totals = new(StringComparer.Ordinal);
    /// <summary>Oldest first.</summary>
    internal List<Entry> Entries = [];

    /// <summary>Bumped when anything shown changes (not saved): the text cache is keyed by it.</summary>
    internal long Version;

    /// <summary>The crime set on the character that later events fill in (not saved: a load starts with none; the next crime starts a new entry).</summary>
    internal Entry? OpenCrime;

    /// <summary>
    /// Drops the oldest entries past <paramref name="keep"/>, never one about a bounty that is still open (<paramref name="open"/>: the booking
    /// factions the character is wanted by now), however old.
    /// </summary>
    internal void Trim(int keep, IReadOnlySet<string> open)
    {
        int extra = Entries.Count - keep;
        if (extra <= 0) return;
        var kept = new List<Entry>(Entries.Count);
        foreach (var e in Entries)
        {
            if (extra > 0 && !AboutOpenBounty(e, open))
            {
                extra--;
                if (ReferenceEquals(e, OpenCrime)) OpenCrime = null;
                continue;
            }

            kept.Add(e);
        }

        Entries = kept;
    }

    internal static bool AboutOpenBounty(Entry e, IReadOnlySet<string> open) => e.Kind switch
    {
        EntryKind.Bounty or EntryKind.BountyAtStart => open.Contains(e.Faction),
        EntryKind.Crime => (e.Flags & EntryFlags.Booked) != 0 && open.Contains(e.Faction2),
        _ => false,
    };
}
