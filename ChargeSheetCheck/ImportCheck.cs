using ChargeSheet.Core;
using ChargeSheet.Game;
using Meitou.Data.Gameplay;
using Meitou.Data.Save;
using Meitou.Simulation;
using Meitou.Simulation.Player;
using Meitou.Simulation.Population;
using Meitou.Simulation.Saving;
using SimWorld = Meitou.Simulation.World;

namespace ChargeSheetCheck;

/// <summary>
/// The sheets survive "Import game" (spec 3, the Own Colours 0.1.2 method): a game is started, saved and imported through Meitou's own code
/// (SaveCapture, SaveImport.Filter, SaveLoader, World.TellReady), as GameSaves.BeginImport does, on an invented town. The sidecar is written as the
/// game writes it (an MTMD file with the system's entry); the import drops it and gives every character a new lasting id.
/// </summary>
static class ImportCheck
{
    static readonly OpenGroundWalkability Walk = new(SyntheticTown.Ground);

    public static void Run()
    {
        if (Strings.Current["item.name"].StartsWith('[')) Strings.Current = Strings.Load(Checks.FindFolder(), "en").Words;
        var db = SyntheticTown.Database();
        var data = SyntheticTown.Data(db);
        string root = Path.Combine(Path.GetTempPath(), "ChargeSheetImportCheck-" + Guid.NewGuid().ToString("N"));
        try
        {
            Run(db, data, root);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    static void Run(Meitou.Data.GameDatabase db, PopulationData data, string root)
    {
        var systems = SyntheticTown.Standard(data, Walk);
        var sheets = new SheetSystem(data);
        using var start = new SimWorld(new WorldSettings { Seed = 11, PublishSnapshots = false }, Walk, [.. systems.Systems, sheets]);
        var squad = systems.Population!.StartPlayer(start, NewGameStart.From(db.Find("40-t")!));
        start.TellReady(new WorldStart(WorldStartKind.NewGame));
        sheets.SlowWorld(start);
        var members = squad.Members.ToList();
        T.Ok(members.Count >= 3 && members.All(m => sheets.SheetOf(m) is not null), $"import: the started squad's {members.Count} members have sheets");
        var marked = members[1];
        var markedSheet = sheets.SheetOf(marked)!;
        sheets.Write(start, markedSheet, new Entry { Kind = EntryKind.Bounty, Faction = "20-t", Amount = 777, Total = 777, Duration = 31 });
        int number = markedSheet.Number, copy = markedSheet.Copy, entries = markedSheet.Entries.Count;
        ulong markedId = start.Characters.Cold(marked.Slot)!.LastingId.Value;

        string saved = Path.Combine(root, "played");
        SaveCapture.Capture(start, data, new SaveClock(1, 12, 0)).Write(saved);
        var ids = SaveLastingIds.Read(File.ReadAllBytes(Path.Combine(saved, SaveFolder.LastingIdsName.Replace('/', Path.DirectorySeparatorChar))))!.Value;
        var hand = ids.Entries.Single(e => e.Id == markedId).Hand;
        using (var bytes = new MemoryStream())
        {
            sheets.Write(bytes);
            Directory.CreateDirectory(Path.Combine(saved, "meitou-mods"));
            File.WriteAllBytes(Path.Combine(saved, "meitou-mods", "ChargeSheet.dat"), Checks.MakeModData([(SheetSystem.Name, bytes.ToArray())]));
        }

        // A normal load: the game hands the system its sidecar entry (IModSaveData.Read) and gives the characters their saved lasting ids back.
        var (plain, _) = Open(saved, data, imported: false);
        using (plain)
        {
            var system = plain.Systems.OfType<SheetSystem>().Single();
            var entry = SheetSystem.ModData(File.ReadAllBytes(Path.Combine(saved, "meitou-mods", "ChargeSheet.dat")))[SheetSystem.Name];
            system.Read(new MemoryStream(entry));
            plain.TellReady(new WorldStart(WorldStartKind.Load, saved));
            system.SlowWorld(plain);
            var same = Members(plain).FirstOrDefault(c => c.Save?.Source.Handle == hand);
            var back = same is null ? null : system.SheetOf(plain.LastingIds.Find(same.LastingId));
            T.Ok(back is { } b && b.Number == number && b.Copy == copy && b.Entries.Count == entries && Members(plain).Count == members.Count,
                $"load: a normal load keeps every sheet as it was ({back?.Entries.Count ?? 0} entries, copy {back?.Copy})");
            var h1 = new StateHasher();
            system.Hash(ref h1);
            var h0 = new StateHasher();
            sheets.Hash(ref h0);
            T.Ok(h0.Value == h1.Value, "load: the loaded sheets hash as the saved ones");
        }

        foreach (var options in new[] { ImportOptions.Default, ImportOptions.Default | ImportOptions.ResetPositions })
        {
            var (world, loaded) = Open(saved, data, imported: true, options);
            using (world)
            {
                var system = world.Systems.OfType<SheetSystem>().Single();
                T.Ok(system.Published.Sheets.Count == 0, $"import ({options}): control: nothing before World Ready (Meitou drops the sidecar)");
                world.TellReady(new WorldStart(WorldStartKind.Import, saved));
                system.SlowWorld(world);
                var same = Members(world).FirstOrDefault(c => c.Save?.Source.Handle == hand);
                var back = same is null ? null : system.SheetOf(world.LastingIds.Find(same.LastingId));
                T.Ok(back is not null && back.Number == number && back.Entries.Count >= entries && back.Entries.Any(e => e.Kind == EntryKind.Bounty && e.Amount == 777),
                    $"import ({options}): the same squadmate has the same sheet with its entries ({back?.Entries.Count ?? 0} entries)");
                T.Ok(back is not null && back.Copy == copy && same!.Inventory!.All().Count(i => i.Record == SheetSystem.Paper) == 1
                    && same.Inventory.All().Single(i => i.Record == SheetSystem.Paper).TagOf(SheetSystem.TagKey) == $"{number}:{copy}",
                    $"import ({options}): its paper is still the current copy (no VOID copies after an import)");
                T.Ok(Members(world).All(c => system.SheetOf(world.LastingIds.Find(c.LastingId)) is not null), $"import ({options}): every squadmate has a sheet");
                _ = loaded;
            }
        }

        // A save without the sidecar or with a damaged one: fresh sheets, no throw.
        string damaged = Path.Combine(root, "damaged");
        CopyDirectory(saved, damaged);
        File.WriteAllText(Path.Combine(damaged, "meitou-mods", "ChargeSheet.dat"), "junk");
        var (bad, _) = Open(damaged, data, imported: true);
        using (bad)
        {
            bad.TellReady(new WorldStart(WorldStartKind.Import, damaged));
            var system = bad.Systems.OfType<SheetSystem>().Single();
            system.SlowWorld(bad);
            T.Ok(system.Published.Sheets.Count >= 3 && system.Published.Sheets.Values.All(v => v.Entries.All(e => e.Kind != EntryKind.Bounty)),
                "import: a damaged sidecar starts fresh sheets without a throw");
        }
    }

    static (SimWorld World, LoadedSave Loaded) Open(string folder, PopulationData data, bool imported, ImportOptions options = ImportOptions.Default)
    {
        var world = new SimWorld(new WorldSettings { Seed = 11, PublishSnapshots = false }, Walk, [new PlayerSystem(), new SheetSystem(data)]);
        var save = SaveGame.Load(folder);
        var loaded = SaveLoader.Load(world, imported ? SaveImport.Filter(save, options, data) : save, data,
            new SaveLoadOptions { ResetRelations = imported && (options & ImportOptions.Relations) == 0 });
        return (world, loaded);
    }

    static List<CharacterCold> Members(SimWorld world)
    {
        var table = world.Characters;
        var list = new List<CharacterCold>();
        for (int slot = 0; slot < table.HighWater; slot++)
            if (table.Cold(slot) is { IsPlayer: true } cold) list.Add(cold);
        return list;
    }

    static void CopyDirectory(string from, string to)
    {
        foreach (string file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }
}
