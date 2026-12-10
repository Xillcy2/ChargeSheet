// Adapted from MeitouClient v0.27.0 tests/Meitou.Tests/Simulation/SyntheticTown.cs (GPL-3.0-or-later).
// A small invented game database with one town, so the check can start a game, save it and import it without the Kenshi install.
// Only the parts the import check needs are kept, plus Charge Sheet's paper record. Not shipped with the mod.
using System.Numerics;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Population;
using ChargeSheet;
using ChargeSheet.Core;
using ChargeSheet.Game;

namespace ChargeSheetCheck;

static class SyntheticTown
{
    const uint New = 0x10;
    public static readonly Vector3 Centre = new(1000, 300, 2000);

    static FcsRecord Rec(string id, FcsRecordType type, string name) =>
        new() { StringId = id, Flags = New, Name = name, RecordType = type };

    static FcsReference Ref(string id, int v0 = 0, int v1 = 0, int v2 = 0) => new(id, v0, v1, v2);

    /// <summary>
    /// The race, a guard and a boss of it, a town with patrols, the Nameless faction and the new game start (the boss and three guards).
    /// </summary>
    public static GameDatabase Database()
    {
        var race = Rec("1-t", FcsRecordType.Race, "Testers");
        race.Ints["speed min skill"] = 70;
        race.Ints["speed max skill"] = 120;
        race.Floats["walk speed"] = 15;
        var guard = Rec("2-t", FcsRecordType.Character, "Guard");
        guard.References["race"] = [Ref("1-t", 100)];
        var boss = Rec("3-t", FcsRecordType.Character, "Boss");
        boss.References["race"] = [Ref("1-t", 100)];

        var patrol = Rec("10-t", FcsRecordType.SquadTemplate, "Patrol");
        patrol.References["leader"] = [Ref("3-t", 1)];
        patrol.References["squad"] = [Ref("2-t", 2, 4)];
        var folk = Rec("12-t", FcsRecordType.SquadTemplate, "Faction folk");
        folk.References["squad"] = [Ref("2-t", 3)];

        var faction = Rec("20-t", FcsRecordType.Faction, "Testfolk");
        faction.Ints["default relation"] = 0;
        faction.References["residents"] = [Ref("12-t", 1, 0)];

        var town = Rec("30-t", FcsRecordType.Town, "Testville");
        town.Ints["type"] = 2;
        town.Floats["size radius"] = 300;
        town.Floats["town radius mult"] = 1;
        town.References["faction"] = [Ref("20-t")];
        town.References["residents"] = [Ref("10-t", 3, 0)];

        var nameless = Rec("204-gamedata.base", FcsRecordType.Faction, "Nameless");
        nameless.Ints["default relation"] = 0;
        var startoff = Rec("40-t", FcsRecordType.NewGameStartoff, "Test start");
        startoff.Ints["money"] = 500;
        startoff.Ints["start pos X"] = 4000;
        startoff.Ints["start pos Z"] = 4000;
        startoff.References["squad"] = [Ref("3-t"), Ref("12-t")];
        startoff.References["town"] = [Ref("30-t")];

        var paper = Rec(SheetSystem.Paper, FcsRecordType.Item, "Charge Sheet");
        ChargeSheetMod.FillPaper(paper, Strings.Current);
        var file = new FcsFile();
        file.Records.AddRange([race, guard, boss, patrol, folk, faction, town, nameless, startoff, paper]);
        var db = new GameDatabase();
        db.Apply(file, "test.mod");
        return db;
    }

    public static PopulationData Data(GameDatabase db) => PopulationData.Create(db, [new TownPlacement("inst", "30-t", Centre, null)]);

    public static float Ground(float x, float z) => 300;

    /// <summary>
    /// The game's system order (<see cref="StandardSystems"/>) for the population, the player's commands and movement.
    /// </summary>
    public static StandardSystemSet Standard(PopulationData data, IWalkability walk) =>
        StandardSystems.Build(data, walk, new StandardSystemOptions
        {
            Parts = StandardParts.Population | StandardParts.Player | StandardParts.Movement,
            Population = new PopulationSettings { CheckEveryTicks = 1 },
            SynchronousPaths = true,
        });
}
