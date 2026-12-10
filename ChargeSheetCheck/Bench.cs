using System.Reflection;
using ChargeSheet;
using ChargeSheet.Core;
using ChargeSheet.Game;
using HarmonyLib;
using Meitou.Content;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Simulation;
using Meitou.Simulation.Crime;
using Meitou.Simulation.Dialogue;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Items;
using Meitou.Simulation.Population;

namespace ChargeSheetCheck;

/// <summary>
/// Real game data without the game's window: the Kenshi base data (gamedata.base, Newwworld, Dialogue, rebirth) and the paper's record made with the
/// mod's own field list, then small worlds holding only the systems the mod reads (crime, arrests, dialogue memory) and its own.
/// </summary>
static class Bench
{
    internal const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
    internal static GameDatabase Db = null!;
    internal static PopulationData Data = null!;
    internal static string ModFolder = "";

    internal static void Setup()
    {
        ModFolder = FindModFolder();
        var (words, _, problems) = Strings.Load(ModFolder, "en");
        if (problems.Count > 0) throw new InvalidDataException(string.Join("; ", problems));
        Strings.Current = words;
        var install = GameInstall.Locate() ?? throw new DirectoryNotFoundException("Kenshi folder not found");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Db = GameDatabase.Load(LoadOrder.BaseGame(install), db =>
        {
            var paper = new FcsRecord { StringId = SheetSystem.Paper, Flags = 0x10, Name = "Charge Sheet", RecordType = FcsRecordType.Item };
            ChargeSheetMod.FillPaper(paper, words);
            var file = new FcsFile();
            file.Records.Add(paper);
            db.Apply(file, "ChargeSheet.mod");
        });
        Data = PopulationData.Create(Db, []);
        Console.WriteLine($"base data: {Db.Records.Count} records, {Data.Factions.Count} factions ({watch.Elapsed.TotalSeconds:F1} s)");
    }

    /// <summary>The mod's source folder (strings/en.txt), found upward from the check's own folder.</summary>
    static string FindModFolder()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "strings", "en.txt")) && File.Exists(Path.Combine(dir.FullName, "meitou.json"))) return dir.FullName;
        throw new DirectoryNotFoundException("the mod folder (strings/en.txt) was not found above " + AppContext.BaseDirectory);
    }

    internal sealed record Lab(World World, SheetSystem Sheets, CrimeSystem Crimes, ArrestSystem Arrests, DialogueSystem Dialogue) : IDisposable
    {
        public void Dispose() => World.Dispose();

        internal int Player => World.Player.Faction;

        /// <summary>A character made by hand (no body): faction, player or not, race, squad.</summary>
        internal CharacterId Spawn(string name, int faction, bool player, string? race = null, Squad? squad = null)
        {
            var cold = new CharacterCold { Faction = faction, IsPlayer = player, Inventory = new Inventory(), Name = name, RecordId = "rec-" + name };
            if (race is not null && Db.Find(race) is { } r) cold.Race = RaceData.From(r, Db);
            var id = World.Characters.Spawn(new CharacterHot { Health = 100 }, cold, World.Tick);
            if (squad is not null)
            {
                cold.SquadId = squad.Id;
                squad.Members.Add(id);
            }

            return id;
        }

        internal CharacterCold Cold(CharacterId id) => World.Characters.TryResolveNext(id, out int s) ? World.Characters.Cold(s)! : throw new KeyNotFoundException();

        internal Squad Squad(int faction)
        {
            var squad = new Squad { Id = World.Squads.NextId(), TemplateId = "check", Faction = faction };
            World.Squads.Add(squad);
            return squad;
        }

        /// <summary>The system's serial step (and the roster/papers pass due).</summary>
        internal void Step() => Sheets.SlowWorld(World);

        internal Sheet Sheet(CharacterId id) => Sheets.SheetOf(id) ?? throw new InvalidOperationException("no sheet for " + Cold(id).Name);

        internal List<string> Messages() => [.. World.TakeMessages()];
    }

    internal static Lab Make(ulong seed = 7, int threads = 1)
    {
        var crimes = new CrimeSystem(Data.Relations);
        var arrests = new ArrestSystem(crimes, GameConstants.Default);
        var dialogue = new DialogueSystem(Data);
        var sheets = new SheetSystem(Data);
        var world = new World(new WorldSettings { Seed = seed, Threads = threads, PublishSnapshots = false }, new OpenGroundWalkability((_, _) => 0),
            [crimes, arrests, dialogue, sheets]);
        world.Player.Faction = Data.PlayerFaction;
        world.GameHours = 24 * 3 + 10;
        return new Lab(world, sheets, crimes, arrests, dialogue);
    }

    internal static int Faction(string name) =>
        Enumerable.Range(0, Data.Factions.Count).First(i => Data.Factions[i].Name == name);

    internal static void SetPrivate(object target, string name, object? value)
    {
        var type = target.GetType();
        if (AccessTools.Property(type, name) is { } p) { p.SetValue(target, value); return; }
        var field = AccessTools.Field(type, name) ?? AccessTools.Field(type, "<" + name + ">k__BackingField")
            ?? throw new MissingFieldException(type.Name, name);
        field.SetValue(target, value);
    }
}
