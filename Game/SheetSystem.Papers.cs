using System.Text;
using ChargeSheet.Core;
using Meitou.Data.Save;
using SaveFile = ChargeSheet.Core.SaveFile;
using Meitou.Simulation;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Crime;
using Meitou.Simulation.Items;
using Meitou.Simulation.Locks;

namespace ChargeSheet.Game;

/// <summary>The papers (spec 4.2), the save (6), the import (3) and the snapshot the window thread reads (2).</summary>
internal sealed partial class SheetSystem
{
    internal const string Paper = "charge-sheet-paper";
    internal const string TagKey = "ChargeSheet";

    /// <summary>The paper record is missing (a run without the data phase, such as mod-check): papers are not given, sheets still kept.</summary>
    internal bool PaperMissing { get; private set; }

    /// <summary>A paper's tag: "sheet number:copy". Null for a paper without one (made by hand).</summary>
    internal static (int Number, int Copy)? ReadTag(string tag)
    {
        int colon = tag.IndexOf(':');
        if (colon <= 0 || !int.TryParse(tag.AsSpan(0, colon), out int number) || !int.TryParse(tag.AsSpan(colon + 1), out int copy)) return null;
        return (number, copy);
    }

    internal static string MakeTag(int number, int copy) => $"{number}:{copy}";

    /// <summary>Papers on the ground are looked for again: a copy was replaced, a sheet ended, a load.</summary>
    bool _groundDue = true;
    /// <summary>The ground items' revision at the last look (it moves with every drop and pick-up in the world).</summary>
    long _groundRevision = -1;
    readonly List<(int Slot, CharacterId Id, ulong Lasting)> _paperOrder = [];
    readonly List<ItemInstance> _extra = [];

    /// <summary>
    /// Once a game minute: every player character without its current paper in its own inventory gets a new copy in its main grid (a full grid is
    /// tried again next time); other copies in the player's inventories and on the ground are deleted. Not while the player drags that paper. The
    /// ground is looked at only when something lies or was picked up there since the last look, or a copy went out of date.
    /// </summary>
    void Papers(World world)
    {
        if (PaperMissing) return;
        var held = world.Player.Held?.Item is { Record: Paper } h ? ReadTag(h.TagOf(TagKey)) : null;
        var table = world.Characters;
        _paperOrder.Clear();
        foreach (var (id, lasting) in _bySlot) _paperOrder.Add((id.Slot, id, lasting));
        _paperOrder.Sort(static (a, b) => a.Slot.CompareTo(b.Slot));
        foreach (var (_, id, lasting) in _paperOrder)
        {
            if (!_sheets.TryGetValue(lasting, out var sheet) || !table.TryResolveNext(id, out int s) || table.Cold(s)?.Inventory is not { } inv) continue;
            bool has = false;
            _extra.Clear();
            foreach (var item in inv.All())
            {
                if (item.Record != Paper) continue;
                if (!has && ReadTag(item.TagOf(TagKey)) is { } tag && tag.Number == sheet.Number && tag.Copy == sheet.Copy) has = true;
                else _extra.Add(item);
            }

            foreach (var item in _extra) inv.Remove(item);
            if (has || held is { } dragged && dragged.Number == sheet.Number) continue;

            if (Data.Items.Create(Paper) is not { } paper)
            {
                PaperMissing = true;
                ChargeSheetMod.Context?.LogError($"the paper record '{Paper}' is not in the game data: no papers this world (the sheets are still kept)");
                return;
            }

            paper.SetTag(TagKey, MakeTag(sheet.Number, sheet.Copy + 1));
            if (!inv.AddTo("main", paper)) continue;
            sheet.Copy++;
            Changed(sheet);
            _groundDue = true;
        }

        _extra.Clear();
        var ground = world.GroundItems;
        if (!_groundDue && ground.Revision == _groundRevision) return;
        _groundDue = false;
        List<int>? stray = null;
        foreach (var g in ground.All)
        {
            if (g.Item.Record != Paper) continue;
            if (ReadTag(g.Item.TagOf(TagKey)) is not { } tag || CopyOf(tag.Number) != tag.Copy) (stray ??= []).Add(g.Id);
        }

        if (stray is not null) foreach (int id in stray) ground.Take(id);
        _groundRevision = ground.Revision;
    }

    /// <summary>The current copy of sheet <paramref name="number"/>, or -1 when no sheet has that number.</summary>
    int CopyOf(int number)
    {
        foreach (var sheet in _sheets.Values)
            if (sheet.Number == number) return sheet.Copy;
        return -1;
    }

    // ------------------------------------------------------------------ save and hash

    public void Write(Stream stream)
    {
        byte[] bytes = SaveFile.Write(_nextNumber, _sheets.Values);
        stream.Write(bytes);
    }

    public void Read(Stream stream)
    {
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        var (state, problem) = SaveFile.Read(copy.ToArray());
        if (state is null)
        {
            ChargeSheetMod.Note($"saved sheets not read ({problem}): starting fresh");
            return;
        }

        Load(state);
    }

    void Load(SaveFile.State state)
    {
        _sheets.Clear();
        foreach (var sheet in state.Sheets) _sheets[sheet.Lasting] = sheet;
        _nextNumber = Math.Max(state.NextNumber, _sheets.Count == 0 ? 1 : _sheets.Values.Max(s => s.Number) + 1);
        Bump();
        _rosterDue = true;
        _groundDue = true;
    }

    /// <summary>The saved bytes' digest: what is hashed is exactly what is saved (entries as data, never shown text).</summary>
    public void Hash(ref StateHasher hasher)
    {
        if (_hashed.Version != _version)
        {
            ulong h = 14695981039346656037UL;
            foreach (byte b in SaveFile.Write(_nextNumber, _sheets.Values)) h = (h ^ b) * 1099511628211UL;
            _hashed = (_version, h);
        }

        hasher.Add(_hashed.Hash);
    }

    /// <summary>
    /// An imported save: Meitou drops the sidecar and gives every character a new lasting id. The old sheets are read from the imported save's
    /// folder and matched to characters as Meitou matches them: by the save handle and record the old ids file names (the Own Colours method).
    /// </summary>
    void Import(World world, string folder)
    {
        try
        {
            string dat = Path.Combine(folder, "meitou-mods", ChargeSheetMod.Id + ".dat");
            string ids = Path.Combine(folder, SaveFolder.LastingIdsName.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(dat) || !File.Exists(ids)) return;
            if (!ModData(File.ReadAllBytes(dat)).TryGetValue(Name, out byte[]? entry)) return;
            var (state, problem) = SaveFile.Read(entry);
            if (state is null)
            {
                ChargeSheetMod.Note($"imported sheets not read ({problem})");
                return;
            }

            var old = new Dictionary<(Hand, string), ulong>();
            foreach (var e in SaveLastingIds.Read(File.ReadAllBytes(ids))?.Entries ?? []) old.TryAdd((e.Hand, e.Record), e.Id);
            var byLasting = state.Sheets.ToDictionary(s => s.Lasting);
            var table = world.Characters;
            int kept = 0;
            _sheets.Clear();
            for (int slot = 0; slot < table.HighWater; slot++)
            {
                if (table.Cold(slot) is not { IsPlayer: true, Save.Source: { Handle.IsNull: false } saved }) continue;
                if (!old.TryGetValue((saved.Handle, saved.RecordId), out ulong was) || !byLasting.Remove(was, out var sheet)) continue;
                sheet.Lasting = world.LastingIds.GetOrGive(table.IdOf(slot)).Value;
                _sheets[sheet.Lasting] = sheet;
                kept++;
            }

            _nextNumber = Math.Max(Math.Max(state.NextNumber, _nextNumber), _sheets.Count == 0 ? 1 : _sheets.Values.Max(s => s.Number) + 1);
            Bump();
            _groundDue = true;
            ChargeSheetMod.Note($"import: {kept} of {state.Sheets.Count} sheets kept");
        }
        catch (Exception e)
        {
            ChargeSheetMod.Fault("import", e);
        }
    }

    /// <summary>A mod's sidecar file (docs/formats/save.md "Mod data"): "MTMD", format 1, then name, length and data per system.</summary>
    internal static Dictionary<string, byte[]> ModData(byte[] file)
    {
        var entries = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        using var r = new BinaryReader(new MemoryStream(file), Encoding.UTF8);
        if (file.Length < 12 || r.ReadUInt32() != 0x444D544D || r.ReadInt32() != 1) return entries;
        int count = r.ReadInt32();
        for (int i = 0; i < count && i < 1000; i++)
        {
            string name = r.ReadString();
            int length = r.ReadInt32();
            if (length < 0 || length > r.BaseStream.Length - r.BaseStream.Position) break;
            entries[name] = r.ReadBytes(length);
        }

        return entries;
    }

    // ------------------------------------------------------------------ the snapshot

    /// <summary>What the window thread reads: one reference, swapped after a change.</summary>
    internal volatile Snapshot Published = Snapshot.Empty;

    /// <summary>Each sheet's view as last published (its entries are copies), kept while nothing about the sheet changes.</summary>
    readonly Dictionary<int, SheetView> _views = [];
    readonly Dictionary<string, string> _names = new(StringComparer.Ordinal);
    /// <summary>The names as last published (a copy: <see cref="_names"/> only grows, so a new copy is made only when it grew).</summary>
    IReadOnlyDictionary<string, string> _publishedNames = Snapshot.Empty.Names;
    int _publishedNameCount;
    long _publishedVersion = -1, _publishedMinute = long.MinValue, _serial, _textSerial, _nameSerial;
    (long Version, long Hour, int Statuses) _textKey = (-1, long.MinValue, 0);
    ulong _nameKey;
    (int Number, long Serial) _open;

    /// <summary>Right-click on a paper (its world's serial step): a current copy opens its sheet; a void one opens nothing.</summary>
    internal bool Open(World world, ItemInstance paper)
    {
        if (ReadTag(paper.TagOf(TagKey)) is not { } tag) return true;
        if (_sheets.Values.FirstOrDefault(s => s.Number == tag.Number) is not { } sheet || sheet.Copy != tag.Copy) return true;
        _open = (sheet.Number, _open.Serial + 1);
        Publish(world, force: true);
        return true;
    }

    /// <summary>
    /// A new snapshot after a change, and once a game minute (statuses and hours left move with time). A sheet whose data did not change keeps its
    /// copied entries; its status is read again once a minute, or at once when the sheet changed.
    /// </summary>
    void Publish(World world, bool force = false)
    {
        long minute = (long)Math.Floor(world.GameHours * 60);
        bool newMinute = minute != _publishedMinute;
        if (!force && _version == _publishedVersion && !newMinute) return;
        _publishedVersion = _version;
        _publishedMinute = minute;

        var views = new Dictionary<int, SheetView>(_sheets.Count);
        ulong nameKey = 14695981039346656037UL;
        foreach (var sheet in _sheets.Values)
        {
            _views.TryGetValue(sheet.Number, out var old);
            IReadOnlyList<Entry> entries;
            if (old is not null && old.Version == sheet.Version) entries = old.Entries;
            else
            {
                var copy = new Entry[sheet.Entries.Count];
                for (int i = 0; i < copy.Length; i++)
                {
                    copy[i] = sheet.Entries[i].Clone();
                    Words.Ids(copy[i], _resolve ??= (kind, id) => Resolve(kind, id));
                }

                entries = copy;
            }

            SheetView view;
            if (old is not null && !newMinute && !force && old.Version == sheet.Version && old.Copy == sheet.Copy && old.Name == sheet.Name) view = old;
            else
            {
                var (status, bounties) = StatusOf(world, sheet);
                view = new SheetView(sheet.Number, sheet.Copy, sheet.Name, status, bounties, entries, sheet.Version);
            }

            views[sheet.Number] = view;
            nameKey = (nameKey ^ (uint)sheet.Number) * 1099511628211UL;
            nameKey = (nameKey ^ (uint)sheet.Copy) * 1099511628211UL;
        }

        _views.Clear();
        foreach (var (number, view) in views) _views[number] = view;

        // Shown text changes with the data or the game hour (hours left are shown whole): the window and the tooltips are built again then.
        // A status can change with no entry (put down after being carried): the statuses are part of the key (UI only: never saved or hashed).
        int statuses = 0;
        foreach (var v in views.Values)
            statuses = HashCode.Combine(statuses, v.Number, v.Status.Kind, v.Status.Who, v.Status.Faction, v.Status.Town, (long)Math.Floor(v.Status.Hours),
                v.Status.Bail);
        var textKey = (_version, (long)Math.Floor(world.GameHours), statuses);
        if (textKey != _textKey)
        {
            _textKey = textKey;
            _textSerial++;
        }

        // The paper's NAME ("Charge Sheet" or "Charge Sheet (VOID)") is the only text the game keeps from the mod's text source, and it depends
        // only on which sheets exist and their current copies: the game is asked to ask again only when those change (see SheetUi.Frame).
        if (nameKey != _nameKey || _nameSerial == 0)
        {
            _nameKey = nameKey;
            _nameSerial++;
        }

        if (_names.Count != _publishedNameCount)
        {
            _publishedNames = new Dictionary<string, string>(_names, StringComparer.Ordinal);
            _publishedNameCount = _names.Count;
        }

        Published = new Snapshot(++_serial, world.GameHours, views, _publishedNames, _open.Number, _open.Serial)
            { TextSerial = _textSerial, NameSerial = _nameSerial };
    }

    /// <summary><see cref="Resolve"/> as the callback <see cref="Words.Ids"/> takes (made once).</summary>
    Action<char, string>? _resolve;

    /// <summary>The game's name for an id, kept for the window thread (serial step: the game's text lookups run here, not in the tooltip).</summary>
    internal string Resolve(char kind, string id)
    {
        if (id.Length == 0) return "";
        string key = kind + ":" + id;
        if (_names.TryGetValue(key, out string? known)) return known;
        string name = Names.Of(Data, kind, id);
        _names[key] = name;
        return name;
    }

    /// <summary>A name lookup for text built in the serial step (notices).</summary>
    internal INames NamesFor(World world, Entry e)
    {
        Words.Ids(e, (k, id) => Resolve(k, id));
        return new LiveNames(this);
    }

    sealed class LiveNames(SheetSystem system) : INames
    {
        public string Of(char kind, string id) => system.Resolve(kind, id);
    }

    (SheetStatus Status, IReadOnlyList<BountyView> Bounties) StatusOf(World world, Sheet sheet)
    {
        var none = (new SheetStatus(sheet.Dead ? SheetStatusKind.Dead : SheetStatusKind.Unknown), (IReadOnlyList<BountyView>)[]);
        var id = world.LastingIds.Find(new LastingId(sheet.Lasting));
        if (id.IsNone || !world.Characters.TryResolveNext(id, out int s) || world.Characters.Cold(s) is not { } c) return none;

        var bounties = new List<BountyView>();
        foreach (var line in CrimeSystem.Lines(c, world.Tick, world.TickSeconds))
            if (line.Amount > 0) bounties.Add(new BountyView(line.Faction, line.Amount, line.Crimes, double.IsInfinity(line.HoursLeft) ? -1 : line.HoursLeft));

        SheetStatus status;
        if (c.Medical?.Dead == true) status = new SheetStatus(SheetStatusKind.Dead);
        else if (!c.CarriedBy.IsNone)
            status = new SheetStatus(SheetStatusKind.Carried, Who: world.Characters.NameOf(c.CarriedBy),
                Faction: world.Characters.TryResolveNext(c.CarriedBy, out int k) && world.Characters.Cold(k) is { } kc ? FactionName(kc.Faction) : "");
        else if (c.IsImprisoned)
        {
            var cage = c.InWhat is { } w ? world.Fixtures.Find(w) : null;
            int owner = cage?.Owner ?? -1;
            int booking = world.SystemOf<CrimeSystem>()?.Factions.BookingOf(owner) ?? -1;
            string town = cage is { Site: >= 0 } f && f.Site < Data.Sites.Count ? Resolve('t', Data.Sites[f.Site].Town.Id) : "";
            double left = c.SentenceLength <= 0 ? 0 : c.SentenceLength >= FixtureRegistry.LifeSentence ? -1
                : Math.Max(0, c.SentenceLength - (world.GameHours - c.SentenceStart));
            status = owner < 0 || booking < 0
                ? new SheetStatus(SheetStatusKind.Captive, Faction: FactionName(owner), Town: town)
                : new SheetStatus(SheetStatusKind.Caged, Faction: FactionName(owner), Town: town, Hours: left,
                    Bail: world.SystemOf<ArrestSystem>()?.BailFor(world, c) ?? 0);
        }
        else if (c.SlaveState == 1) status = new SheetStatus(SheetStatusKind.Enslaved, Faction: FactionName(c.SlaveOwner));
        else if (c.SlaveState == 2) status = new SheetStatus(SheetStatusKind.Escaping, Faction: FactionName(c.SlaveOwner));
        else if (c.SlaveState == 3) status = new SheetStatus(SheetStatusKind.ExSlave);
        else status = new SheetStatus(SheetStatusKind.Free);
        return (status, bounties);
    }

    string FactionName(int index) => index < 0 ? "" : Resolve('f', FactionId(index));
}

/// <summary>Everything the window thread may read about one world's sheets (never changed once published).</summary>
internal sealed record Snapshot(long Serial, double Hours, IReadOnlyDictionary<int, SheetView> Sheets, IReadOnlyDictionary<string, string> Names, int OpenNumber,
    long OpenSerial) : INames
{
    internal static readonly Snapshot Empty = new(0, 0, new Dictionary<int, SheetView>(), new Dictionary<string, string>(), 0, 0);

    /// <summary>Bumped only when shown text may have changed (the window and the papers' tooltip lines are rebuilt on it).</summary>
    internal long TextSerial { get; init; }

    /// <summary>Bumped only when a paper's name may have changed (a sheet started or ended, a copy replaced): the game's text is refreshed on it.</summary>
    internal long NameSerial { get; init; }

    public string Of(char kind, string id) => id.Length == 0 ? "" : Names.TryGetValue(kind + ":" + id, out string? n) ? n : Names_Fallback(kind, id);

    static string Names_Fallback(char kind, string id) => kind == 't' && id.StartsWith('=') ? id[1..] : kind is 'l' or 'p' ? "" : id;
}

