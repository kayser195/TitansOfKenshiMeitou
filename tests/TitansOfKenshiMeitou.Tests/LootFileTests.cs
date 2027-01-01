using System.Text;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Simulation.Items;

namespace TitansOfKenshiMeitou.Tests;

/// <summary><c>titans-loot.json</c> as <see cref="Loot.Read"/> takes it, on a small game of made-up records.</summary>
public class LootFileTests
{
    const string Mod = "Test";
    const string Sword = "1-Test.mod", Spear = "2-Test.mod", GameSword = "7-gamedata.base", OtherSword = "8-Other.mod", Plate = "3-test", Bread = "4-test", Arm = "5-test", Bow = "6-test";
    const string Edge3 = "10-test", MeitouModel = "11-test", Edgewalkers = "20-test", Smiths = "21-test";

    static FcsRecord Rec(string id, FcsRecordType type, string name, Action<FcsRecord>? fill = null)
    {
        var r = new FcsRecord { StringId = id, Flags = 0x10, Name = name, RecordType = type };
        fill?.Invoke(r);
        return r;
    }

    /// <summary>Two weapons of the mod, one of the game and one of another mod, armour, bread, a robot arm and a crossbow; the grades "Edge Type 3" and "Meitou", made by the Edgewalkers, and Edge 3 by the smiths too.</summary>
    static GameDatabase Game()
    {
        var file = new FcsFile();
        file.Records.AddRange(
        [
            Rec(Sword, FcsRecordType.Weapon, "Sword"),
            Rec(Spear, FcsRecordType.Weapon, "Spear"),
            Rec(GameSword, FcsRecordType.Weapon, "Game sword"),
            Rec(OtherSword, FcsRecordType.Weapon, "Other sword"),
            Rec(Plate, FcsRecordType.Armour, "Plate"),
            Rec(Bread, FcsRecordType.Item, "Bread"),
            Rec(Arm, FcsRecordType.LimbReplacement, "Arm"),
            Rec(Bow, FcsRecordType.Crossbow, "Bow"),
            Rec(Edge3, FcsRecordType.MaterialSpecsWeapon, "Edge Type 3"),
            Rec(MeitouModel, FcsRecordType.MaterialSpecsWeapon, "Meitou"),
            Rec(Edgewalkers, FcsRecordType.WeaponManufacturer, "Edgewalkers", r =>
            {
                r.Floats["overall level"] = 10;
                r.References["weapon models"] = [new FcsReference(Edge3, 70, 0, 0), new FcsReference(MeitouModel, 90, 0, 0)];
            }),
            Rec(Smiths, FcsRecordType.WeaponManufacturer, "Smiths", r => r.References["weapon models"] = [new FcsReference(Edge3, 50, 0, 0)]),
        ]);
        var db = new GameDatabase();
        db.Apply(file, "test.mod");
        return db;
    }

    static readonly GameDatabase s_game = Game();

    static (Loot.Extra[] Lines, string[] Exclude, List<string> Log) Read(string json)
    {
        var log = new List<string>();
        var (lines, exclude) = Loot.Read(Mod, json, s_game, log.Add);
        return (lines, exclude, log);
    }

    static Loot.Extra One(string line)
    {
        var (lines, _, log) = Read($$"""{ "loot": [ {{line}} ] }""");
        Assert.True(lines.Length == 1, string.Join("\n", log));
        return lines[0];
    }

    static string Refused(string line)
    {
        var (lines, _, log) = Read($$"""{ "loot": [ {{line}} ] }""");
        Assert.Empty(lines);
        return Assert.Single(log);
    }

    /// <summary>The one thing of a line with a part that is ignored, and the one line of the log that says so.</summary>
    static (Loot.Thing Thing, string Log) Ignored(string line)
    {
        var (lines, _, log) = Read($$"""{ "loot": [ {{line}} ] }""");
        return (Assert.Single(Assert.Single(lines).Things), Assert.Single(log));
    }

    /// <summary>The luck a line had before grades and picks: from its mod, item, chance, amount and how often the same came before.</summary>
    static ulong OldLuck(string item, float chance, int amount, int again = 1)
    {
        ulong luck = 14695981039346656037;
        foreach (byte b in Encoding.UTF8.GetBytes($"{Mod}|{item}|{chance}|{amount}|{again}")) luck = (luck ^ b) * 1099511628211;
        return luck;
    }

    #region Files as they were

    [Fact]
    public void An_old_file_reads_as_before()
    {
        var (lines, exclude, log) = Read($$"""
            {
              // a comment
              "loot": [
                { "boss": "leviathan", "item": "{{Sword}}", "chance": 25 },
                { "boss": "Leviathan", "item": "{{Plate}}", "chance": 100, "amount": 3 },
                { "boss": "leviathan", "item": "{{Bread}}" },
                { "boss": "leviathan", "item": "{{Sword}}", "chance": 25 },
              ]
            }
            """);
        Assert.Empty(log);
        Assert.Empty(exclude);
        Assert.Equal(4, lines.Length);
        Assert.Equal(new Loot.Thing(Sword, 1, null, 0), Assert.Single(lines[0].Things));
        Assert.Equal(new Loot.Thing(Plate, 1, null, 80), Assert.Single(lines[1].Things));
        Assert.Equal(new Loot.Thing(Bread, 1, null, 0), Assert.Single(lines[2].Things));
        Assert.Equal((25f, 1), (lines[0].Chance, lines[0].Amount));
        Assert.Equal((100f, 3), (lines[1].Chance, lines[1].Amount));
        Assert.Equal((100f, 1), (lines[2].Chance, lines[2].Amount));
        Assert.Equal(OldLuck(Sword, 25, 1), lines[0].Luck);
        Assert.Equal(OldLuck(Plate, 100, 3), lines[1].Luck);
        Assert.Equal(OldLuck(Bread, 100, 1), lines[2].Luck);
        Assert.Equal(OldLuck(Sword, 25, 1, again: 2), lines[3].Luck);
    }

    [Fact]
    public void Armour_crossbows_and_robot_limbs_are_80_by_default()
    {
        Assert.Equal(80, One($$"""{ "boss": "leviathan", "item": "{{Bow}}" }""").Things[0].Quality);
        Assert.Equal(80, One($$"""{ "boss": "leviathan", "item": "{{Arm}}" }""").Things[0].Quality);
    }

    [Fact]
    public void Old_mistakes_are_still_left_out()
    {
        Assert.Contains("no boss", Refused($$"""{ "item": "{{Sword}}" }"""));
        Assert.Contains("no boss \"dragon\"", Refused($$"""{ "boss": "dragon", "item": "{{Sword}}" }"""));
        Assert.Contains("names no item", Refused("""{ "boss": "leviathan" }"""));
        Assert.Contains("no item has the id", Refused("""{ "boss": "leviathan", "item": "99-nothing" }"""));
        Assert.Contains("chance", Refused($$"""{ "boss": "leviathan", "item": "{{Sword}}", "chance": 0 }"""));
        Assert.Contains("amount", Refused($$"""{ "boss": "leviathan", "item": "{{Sword}}", "amount": 101 }"""));
        Assert.Contains("is no item", Refused($$"""{ "boss": "leviathan", "item": "{{Edge3}}" }"""));
    }

    [Fact]
    public void A_file_without_loot_or_exclude_cannot_be_read()
    {
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => Read("""{ "things": [] }"""));
        Assert.ThrowsAny<System.Text.Json.JsonException>(() => Read("""{ "loot": {} }"""));
    }

    #endregion

    #region Grades, makers and quality

    [Fact]
    public void A_weapon_takes_a_grade_by_name_or_id()
    {
        var byName = One($$"""{ "boss": "leviathan", "item": "{{Sword}}", "grade": "meitou" }""").Things[0].Grade;
        Assert.Equal(new(Edgewalkers, MeitouModel, 100), byName);
        var byId = One($$"""{ "boss": "leviathan", "item": "{{Sword}}", "grade": "{{Edge3}}" }""").Things[0].Grade;
        Assert.Equal(new(Edgewalkers, Edge3, 80), byId);
    }

    [Fact]
    public void A_maker_chooses_who_made_the_grade()
    {
        var grade = One($$"""{ "boss": "leviathan", "item": "{{Sword}}", "grade": "Edge Type 3", "maker": "Smiths" }""").Things[0].Grade;
        Assert.Equal(new(Smiths, Edge3, 50), grade);
        Assert.Equal(new(Smiths, Edge3, 50), One($$"""{ "boss": "leviathan", "item": "{{Sword}}", "grade": "Edge Type 3", "maker": "{{Smiths}}" }""").Things[0].Grade);
    }

    [Fact]
    public void A_wrong_grade_or_maker_is_ignored_and_the_weapon_still_comes()
    {
        void Same(string rest, string item, WeaponGradeInfo? grade, float quality, string says)
        {
            var (thing, log) = Ignored($$"""{ "boss": "leviathan", "item": "{{item}}", {{rest}} }""");
            Assert.Equal(new Loot.Thing(item, 1, grade, quality), thing);
            Assert.Contains(says, log);
        }
        Same("\"grade\": \"Rusty\"", Sword, null, 0, "no weapon grade \"Rusty\"");
        Same("\"grade\": 3", Sword, null, 0, "grade must be a text");
        Same("\"maker\": \"Smiths\"", Sword, null, 0, "a maker needs a grade");
        Same("\"grade\": \"Meitou\", \"maker\": \"Smiths\"", Sword, new(Edgewalkers, MeitouModel, 100), 0, "no maker \"Smiths\" makes \"Meitou\"");
        Same("\"grade\": \"Meitou\", \"maker\": \"Nobody\"", Sword, new(Edgewalkers, MeitouModel, 100), 0, "no maker \"Nobody\"");
        Same("\"grade\": \"Meitou\", \"maker\": 3", Sword, new(Edgewalkers, MeitouModel, 100), 0, "maker must be a text");
        Same("\"grade\": \"Meitou\"", Plate, null, 80, "is no weapon");
    }

    [Fact]
    public void Armour_takes_a_quality_from_0_to_100()
    {
        Assert.Equal(100, One($$"""{ "boss": "leviathan", "item": "{{Plate}}", "quality": 100 }""").Things[0].Quality);
        Assert.Equal(0, One($$"""{ "boss": "leviathan", "item": "{{Arm}}", "quality": 0 }""").Things[0].Quality);
        Assert.Equal(55.5f, One($$"""{ "boss": "leviathan", "item": "{{Bow}}", "quality": 55.5 }""").Things[0].Quality);
        Wrong(Plate, 80, "\"quality\": 101", "quality must be a number");
        Wrong(Plate, 80, "\"quality\": \"high\"", "quality must be a number");
        Wrong(Sword, 0, "\"quality\": 50", "has no quality");
        Wrong(Bread, 0, "\"quality\": 50", "has no quality");

        // A wrong one is ignored: the thing comes as it does without.
        void Wrong(string item, float quality, string rest, string says)
        {
            var (thing, log) = Ignored($$"""{ "boss": "leviathan", "item": "{{item}}", {{rest}} }""");
            Assert.Equal(new Loot.Thing(item, 1, null, quality), thing);
            Assert.Contains(says, log);
        }
    }

    #endregion

    #region Picks

    [Fact]
    public void A_pick_keeps_its_things_and_weights()
    {
        var line = One($$"""
            { "boss": "leviathan", "chance": 10, "amount": 2, "pick": [
                { "item": "{{Sword}}", "weight": 3, "grade": "Meitou" },
                { "item": "{{Plate}}", "quality": 95 },
                { "item": "{{Bread}}", "weight": 0.5 } ] }
            """);
        Assert.Equal((10f, 2), (line.Chance, line.Amount));
        Assert.Equal(
            [new Loot.Thing(Sword, 3, new(Edgewalkers, MeitouModel, 100), 0), new Loot.Thing(Plate, 1, null, 95), new Loot.Thing(Bread, 0.5f, null, 0)],
            line.Things);
    }

    [Fact]
    public void A_wrong_entry_of_a_pick_is_left_out_alone()
    {
        var (lines, _, log) = Read($$"""
            { "loot": [ { "boss": "leviathan", "pick": [ { "item": "{{Sword}}", "weight": 0 }, { "item": "99-nothing" }, { "item": "{{Plate}}" } ] } ] }
            """);
        Assert.Equal(Plate, Assert.Single(Assert.Single(lines).Things).Item);
        Assert.Equal(2, log.Count);
        Assert.Contains("entry 1, pick 1 is left out: the weight", log[0]);
        Assert.Contains("entry 1, pick 2 is left out: no item", log[1]);
    }

    [Fact]
    public void A_pick_with_nothing_left_is_left_out()
    {
        var (lines, _, log) = Read("""{ "loot": [ { "boss": "leviathan", "pick": [ { "item": "99-nothing" } ] } ] }""");
        Assert.Empty(lines);
        Assert.Contains("entry 1 is left out: nothing in its pick", log[^1]);
        Assert.Contains("must be a list", Refused("""{ "boss": "leviathan", "pick": [] }"""));
        Assert.Contains("both", Refused($$"""{ "boss": "leviathan", "item": "{{Sword}}", "pick": [ { "item": "{{Plate}}" } ] }"""));
    }

    [Fact]
    public void A_pick_chooses_by_weight()
    {
        Loot.Thing[] things = [new("a", 1, null, 0), new("b", 3, null, 0)];
        Assert.Equal("a", Loot.Choose(things, 0).Item);
        Assert.Equal("a", Loot.Choose(things, 0.24f).Item);
        Assert.Equal("b", Loot.Choose(things, 0.25f).Item);
        Assert.Equal("b", Loot.Choose(things, 0.999999f).Item);
        int a = Enumerable.Range(0, 10000).Count(i => Loot.Choose(things, i / 10000f).Item == "a");
        Assert.Equal(2500, a);
    }

    [Fact]
    public void One_thing_comes_whatever_the_luck()
    {
        Loot.Thing[] one = [new("a", 7, null, 0)];
        Assert.All(new[] { 0f, 0.5f, 0.9999f }, c => Assert.Equal("a", Loot.Choose(one, c).Item));
    }

    [Fact]
    public void The_luck_of_a_pick_hangs_on_what_it_can_give_not_on_other_lines()
    {
        string pick = $$"""{ "boss": "leviathan", "pick": [ { "item": "{{Sword}}" }, { "item": "{{Plate}}", "weight": 2 } ] }""";
        var alone = One(pick);
        var (after, _, _) = Read($$"""{ "loot": [ { "boss": "leviathan", "item": "{{Bread}}" }, {{pick}} ] }""");
        Assert.Equal(alone.Luck, after[1].Luck);
        var otherWeight = One($$"""{ "boss": "leviathan", "pick": [ { "item": "{{Sword}}" }, { "item": "{{Plate}}", "weight": 3 } ] }""");
        Assert.NotEqual(alone.Luck, otherWeight.Luck);
        Assert.NotEqual(OldLuck(Sword, 100, 1), One($$"""{ "boss": "leviathan", "pick": [ { "item": "{{Sword}}" } ] }""").Luck);
    }

    #endregion

    #region Bosses

    [Fact]
    public void A_star_means_every_titan()
    {
        Assert.True(Loot.ForBoss("*"));
        Assert.True(Loot.ForBoss("leviathan"));
        Assert.True(Loot.ForBoss("LEVIATHAN"));
        Assert.False(Loot.ForBoss("dragon"));
        Assert.False(Loot.ForBoss(null));
        Assert.False(Loot.ForBoss("**"));
        Assert.Equal(Sword, One($$"""{ "boss": "*", "item": "{{Sword}}" }""").Things[0].Item);
    }

    #endregion

    #region Exclusions

    [Fact]
    public void Exclude_names_weapons_only()
    {
        var (lines, exclude, log) = Read($$"""{ "exclude": [ "{{Sword}}", "{{Plate}}", "99-nothing", 5, "{{Spear}}" ] }""");
        Assert.Empty(lines);
        Assert.Equal([Sword, Spear], exclude);
        Assert.Equal(3, log.Count);
        Assert.Contains("exclude 2 is left out: no weapon", log[0]);
        Assert.Contains("exclude 4 is left out: it is no text", log[2]);
    }

    [Fact]
    public void A_mod_excludes_only_its_own_weapons()
    {
        var (_, exclude, log) = Read($$"""{ "exclude": [ "{{GameSword}}", "{{OtherSword}}", "{{Sword}}" ] }""");
        Assert.Equal([Sword], exclude);
        Assert.Equal(2, log.Count);
        Assert.All(log, l => Assert.Contains("is not a weapon of this mod", l));
        Assert.True(Loot.Own("my-mod", "12-My-Mod.mod"));
        Assert.False(Loot.Own("Mod", "12-My-Mod.mod"));
    }

    [Fact]
    public void Exclude_that_is_no_list_is_left_out_and_the_loot_stays()
    {
        var (lines, exclude, log) = Read($$"""{ "exclude": "{{Sword}}", "loot": [ { "boss": "leviathan", "item": "{{Bread}}" } ] }""");
        Assert.Single(lines);
        Assert.Empty(exclude);
        Assert.Contains("\"exclude\" is left out", Assert.Single(log));
    }

    [Fact]
    public void Excluded_weapons_leave_the_pool()
    {
        var excluded = new HashSet<string> { "b", "x" };
        Assert.Equal(["a", "c"], Loot.Without(["a", "b", "c"], excluded, ["p", "q"]));
    }

    [Fact]
    public void An_empty_pool_falls_back_to_the_plain_game()
    {
        Assert.Equal(["q"], Loot.Without(["a"], new HashSet<string> { "a", "p" }, ["p", "q"]));
        Assert.Equal(["p"], Loot.Without(["a"], new HashSet<string> { "a", "p" }, ["p"]));
    }

    #endregion
}
