using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Gameplay;
using Meitou.Modding;

namespace TitansOfKenshiMeitou;

/// <summary>The leviathan: the game's own, 1.5 times as big and with a narrower body (a RACE of its own).</summary>
public static class Titans
{
    const string Leviathan = "3967-gamedata.base", LeviathanRace = "3966-gamedata.base", Loner = "4010-gamedata.base", LieDown = "4024-gamedata.base";

    public const string C = "12-TitansOfKenshiMeitou.mod";
    public const string SquadC = "22-TitansOfKenshiMeitou.mod";
    public const string RaceC = "30-TitansOfKenshiMeitou.mod";

    const string ClipFile = "41-TitansOfKenshiMeitou.mod";

    /// <summary>The clips of <c>tok_leviathan_clips.skeleton</c>; <see cref="Clip"/>: the record that plays one.</summary>
    public static readonly string[] Clips =
        ["tok_stomp_l", "tok_stomp_r", "tok_hind_l", "tok_hind_r", "tok_sweep", "tok_slam", "tok_turn28_l", "tok_turn28_r", "tok_turn14_l", "tok_turn14_r",
         "tok_charge_1", "tok_charge_2", "tok_charge_3", "tok_charge_4", "tok_down_fall", "tok_down_idle", "tok_down_sweep", "tok_down_thrash", "tok_rage", "tok_jump", "tok_rampage",
         "tok_crawl", "tok_crawl_l", "tok_crawl_r", "tok_lunge", "tok_crawl_turn_l", "tok_crawl_turn_r", "tok_hill", "tok_wake", "tok_grab_l", "tok_grab_r", "tok_stand"];

    /// <summary>Where in <see cref="Clips"/> the charges begin (four, each longer than the last), and the others that are asked for by name.</summary>
    public const int Charge = 10, DownFall = 14, DownIdle = 15, DownSweep = 16, DownThrash = 17, Rage = 18, Jump = 19, Rampage = 20, Crawl = 21, Lunge = 24, CrawlTurn = 25, Hill = 27, Wake = 28, Grab = 29, Stand = 31;

    public static string Clip(int i) => 50 + i + "-TitansOfKenshiMeitou.mod";

    /// <summary>What it multiplies the leviathan's size by. The game's adult is already drawn at 1.5.</summary>
    public const float Size = 1.5f;

    /// <summary>Its body: the footprint the fighters stand off from (the leviathan's own is 40) and the hull's X and Z (its own 75), both before scaling.</summary>
    public const float Footprint = 18, Hull = 75;

    /// <summary>
    /// The body parts a player may order, with the game's own record of each (<see cref="TitansOfKenshiMeitou.Parts"/> finds them in a body, whatever other mods made of
    /// them) and the names the player reads. The game's "arms" are the leviathan's front legs.
    /// </summary>
    public static readonly (string Id, string Name, bool Leg)[] Parts =
    [
        ("28-gamedata.quack", "left front leg", true), ("29-gamedata.quack", "right front leg", true), ("30-gamedata.quack", "left hind leg", true),
        ("31-gamedata.quack", "right hind leg", true), ("32-gamedata.quack", "head", false), ("101-gamedata.quack", "chest", false),
        ("100-gamedata.quack", "stomach", false),
    ];

    /// <summary>What it is called, once it is out of the ground.</summary>
    public const string Name = "Old Marrow";

    public static bool Is(string record) => record == C;

    /// <summary>Whether <paramref name="id"/> is falling, down or getting up.</summary>
    public static bool Falling(Meitou.Simulation.World world, Meitou.Simulation.CharacterId id) => FallSystem.Falling(world, id);

    /// <summary>
    /// Adds the records, after every other mod made its changes, so that the copies have them. Nothing of the game's own is changed.
    /// </summary>
    public static void Add(ModDataContext context)
    {
        var race = Copy(context.Data, LeviathanRace, RaceC, "Leviathan");
        race.Floats["pathfind footprint radius"] = Footprint;
        race.Floats["hull size X"] = race.Floats["hull size Z"] = Hull;
        race.Floats["min blood"] = race.Floats.GetValueOrDefault("min blood", 75) * Balance.Blood;
        race.Floats["max blood"] = race.Floats.GetValueOrDefault("max blood", 150) * Balance.Blood;
        // Without the mod's own rule for who may strike, five fighters at a time, whatever the player's setting.
        if (!StandSystem.OwnTurns) race.Ints["extra attack slots"] = 4;
        FrontLegs(context, race);
        // The same hide, sharper: at its size the game's picture is soft up close.
        race.Filenames["body texture male"] = race.Filenames["body texture female"] = "tok_leviathan_d.dds";
        race.Filenames["nm male"] = race.Filenames["nm female"] = "tok_leviathan_n.dds";
        // The clips of its attacks and turning steps are in a skeleton file of this mod's own, linked to this race only.
        var file = context.Add(ClipFile, FcsRecordType.AnimationFile, "Titan clips");
        file.Filenames["male animation"] = file.Filenames["female animation"] = "tok_leviathan_clips.skeleton";
        race.References["animation files"] = [new FcsReference(ClipFile, 0, 0, 0)];
        context.Apply(race);
        for (int i = 0; i < Clips.Length; i++)
        {
            var clip = Copy(context.Data, LieDown, Clip(i), "Titan " + Clips[i]);
            clip.Strings["anim name"] = Clips[i];
            context.Apply(clip);
        }

        Shell(context);
        Variant(context, C, SquadC, Name, Size, RaceC);
        Shrine(context);
    }

    #region The shrine

    /// <summary>The shrine stands in the world by <c>leveldata/zone.14.0.zone</c>. The other two buildings stand nowhere: the windows of the well and the remains have their names from them, and the remains are drawn as the second.</summary>
    public const string ShrineId = "92-TitansOfKenshiMeitou.mod", WellId = "93-TitansOfKenshiMeitou.mod", RemainsId = "94-TitansOfKenshiMeitou.mod";

    public const string WellName = "Old well", RemainsName = "Remains of Old Marrow";

    static void Shrine(ModDataContext context)
    {
        var stone = context.Add("95-TitansOfKenshiMeitou.mod", FcsRecordType.MaterialSpec, "Shrine stone");
        stone.Filenames["texture map"] = "tok_shrine_d.dds";
        stone.Filenames["normal map"] = "tok_shrine_n.dds";
        stone.Ints["material type"] = 0;
        (stone.Floats["tile X"], stone.Floats["tile Y"], stone.Floats["specular mult"]) = (1, 1, 1);
        var plates = context.Add("99-TitansOfKenshiMeitou.mod", FcsRecordType.MaterialSpec, "Old plates");
        plates.Filenames["texture map"] = "tok_ancient_shell_d.dds";
        plates.Filenames["normal map"] = "tok_ancient_shell_n.dds";
        plates.Ints["material type"] = 0;
        (plates.Floats["tile X"], plates.Floats["tile Y"], plates.Floats["specular mult"]) = (1, 1, 1);

        Part("96-TitansOfKenshiMeitou.mod", "Shrine walls", "tok_shrine_base", "95-TitansOfKenshiMeitou.mod", 0);
        Part("97-TitansOfKenshiMeitou.mod", "Shrine roof", "tok_shrine_roof", "95-TitansOfKenshiMeitou.mod", 1).Bools["is unwalkable roof"] = true;
        Part("98-TitansOfKenshiMeitou.mod", "Shrine room", "tok_shrine_room", null, 0);
        Part("40-TitansOfKenshiMeitou.mod", "Old plates", "tok_ancient_shell", "99-TitansOfKenshiMeitou.mod", 0).Filenames.Remove("xml collision");
        context.Add("42-TitansOfKenshiMeitou.mod", FcsRecordType.BuildingPart, "Shrine interior");

        var shrine = Building(ShrineId, "Old shrine", ["96-TitansOfKenshiMeitou.mod", "97-TitansOfKenshiMeitou.mod"]);
        shrine.References["interior"] = [new FcsReference("42-TitansOfKenshiMeitou.mod", 0, 0, 0)];
        shrine.References["interior mask"] = [new FcsReference("98-TitansOfKenshiMeitou.mod", 0, 0, 0)];
        shrine.Ints["interior ambience"] = 2;
        shrine.Ints["path mode"] = 3;
        // The game's window of a container says STORAGE, and has a line of its own only for a storage of certain things.
        var store = context.Add("43-TitansOfKenshiMeitou.mod", FcsRecordType.BuildingFunctionality, "Named store");
        store.Ints["function"] = 2;
        foreach (var named in new[] { Building(WellId, WellName, ["96-TitansOfKenshiMeitou.mod"]), Building(RemainsId, RemainsName, ["40-TitansOfKenshiMeitou.mod"]) })
        {
            named.References["functionality"] = [new FcsReference("43-TitansOfKenshiMeitou.mod", 0, 0, 0)];
            named.References["limit inventory"] = [new FcsReference("42338-changes_otto.mod", 0, 0, 0), new FcsReference("52301-rebirth.mod", 0, 0, 0)];
            named.Strings["inventory content name"] = named.Name;
        }

        FcsRecord Part(string id, string name, string file, string? material, int floor)
        {
            var part = context.Add(id, FcsRecordType.BuildingPart, name);
            part.Filenames["phs or mesh"] = file + ".mesh";
            part.Filenames["xml collision"] = file + "_col.xml";
            part.Ints["building floor"] = floor;
            part.Ints["material match chance"] = 100;
            part.Floats["density"] = 1;
            if (material is not null) part.References["material"] = [new FcsReference(material, 0, 0, 0)];
            return part;
        }

        FcsRecord Building(string id, string name, string[] parts)
        {
            var building = context.Add(id, FcsRecordType.Building, name);
            building.Floats["scale"] = 1;
            building.Ints["path mode"] = 0;
            building.Ints["max operators"] = -1;
            building.References["parts"] = [.. parts.Select(p => new FcsReference(p, 0, 100, 0))];
            return building;
        }
    }

    #endregion

    #region The shell

    public const string ShellId = "90-TitansOfKenshiMeitou.mod", ShellMaterial = "91-TitansOfKenshiMeitou.mod";

    static readonly Type[] s_build = [typeof(GameDatabase), typeof(string), typeof(GameRecord), typeof(GameRecord), typeof(GameRecord)];

    static System.Reflection.MethodInfo? Builds => HarmonyLib.AccessTools.Method(typeof(CharacterAppearance), nameof(CharacterAppearance.BuildAnimal), s_build);

    /// <summary>
    /// The shell of the ancient leviathan, plates with old weapons in them. It is drawn as a pack animal's bags are, on the body's own bones, but it is part of
    /// the look only (<see cref="Dress"/>) and no thing anybody carries: so nobody can take it off, and no window shows it.
    /// </summary>
    static void Shell(ModDataContext context)
    {
        var look = context.Add(ShellMaterial, FcsRecordType.MaterialSpecsClothing, "Ancient shell");
        look.Filenames["texture map"] = "tok_ancient_shell_d.dds";
        look.Filenames["normal map"] = "tok_ancient_shell_n.dds";
        look.Ints["material type"] = 2;
        var shell = context.Add(ShellId, FcsRecordType.Container, "Ancient shell");
        shell.Filenames["mesh"] = "tok_ancient_shell.mesh";
        shell.References["material"] = [new FcsReference(ShellMaterial, 0, 0, 0)];
    }

    /// <summary>Puts the shell on every leviathan that is drawn.</summary>
    public static void Dress(HarmonyLib.Harmony harmony) =>
        harmony.Patch(Builds ?? throw new MissingMethodException("CharacterAppearance.BuildAnimal"), prefix: new HarmonyLib.HarmonyMethod(typeof(Titans), nameof(Wear)));

    static void Wear(GameDatabase db, GameRecord animal, ref GameRecord? backpack)
    {
        if (animal.StringId == C) backpack ??= db.Find(ShellId);
    }

    #endregion

    /// <summary>
    /// The game counts the front legs as arms, and a creature without a working arm stops fighting. This race has its own copies of whichever front legs it
    /// has, that do not go limp (<c>collapses</c>) and are the same otherwise, and the health <see cref="Balance"/> gives.
    /// </summary>
    static void FrontLegs(ModDataContext context, FcsRecord race)
    {
        if (!race.References.TryGetValue("combat anatomy", out var anatomy)) return;
        var parts = anatomy.Select(e => context.Data.Find(e.TargetStringId) is { Type: FcsRecordType.LocationalDamage } r ? BodyPartTemplate.From(r) : new BodyPartTemplate { StringId = "", Name = "" }).ToArray();
        var at = TitansOfKenshiMeitou.Parts.Find(parts);
        var list = anatomy.ToList();
        for (int leg = 0; leg < at.Length; leg++)
        {
            if (at[leg] is not (>= 0 and var i)) continue;
            string id = list[i].TargetStringId;
            if (leg < 2)
            {
                var part = Copy(context.Data, id, id = LegPart(leg), parts[i].Name);
                Patches.Detail($"{parts[i].Name}: goes limp when broken = {part.Bools.GetValueOrDefault("collapses")} in the game's own part, off in this mod's copy");
                part.Bools["collapses"] = false;
                context.Apply(part);
            }
            list[i] = new FcsReference(id, list[i].Value0, (int)MathF.Round(list[i].Value1 * (leg < Shape.Legs ? Balance.LegHealth : leg == TitansOfKenshiMeitou.Parts.Head ? Balance.HeadHealth : Balance.BodyHealth)), list[i].Value2);
        }
        race.References["combat anatomy"] = list;
    }

    /// <summary>Its own copies of the front legs: only a leviathan of <see cref="RaceC"/> has them.</summary>
    public static string LegPart(int leg) => 31 + leg + "-TitansOfKenshiMeitou.mod";

    #region The way of a charge or a crawl

    /// <summary>
    /// By charge clip, then the crawl's and the lunge's (<see cref="CrawlWay"/>, <see cref="LungeWay"/>) and the wide turn's: how far ahead the leviathan is, in the model's units, at each time. The game draws an animal's clip with the way of its root bone in it
    /// and would move the body by it as well, so the clips run on the spot and the mod moves the body by these.
    /// </summary>
    static readonly (float[] Times, float[] Ahead)[] s_ways = ReadWays();

    public const int CrawlWay = 4, LungeWay = 5, TurnWay = 6;

    static (float[], float[])[] ReadWays()
    {
        using var file = new StreamReader(typeof(Titans).Assembly.GetManifestResourceStream("ways.txt") ?? throw new InvalidOperationException("ways.txt is missing"));
        return [.. file.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Split(' ')[1..].Select(k => k.Split(':')
            .Select(v => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray()).ToArray()).Select(k => (k.Select(x => x[0]).ToArray(), k.Select(x => x[1]).ToArray()))];
    }

    /// <summary>How far ahead of its start a leviathan of <paramref name="size"/> is <paramref name="ticks"/> into charge, crawl or lunge <paramref name="n"/>.</summary>
    public static float Way(int n, float ticks, float size)
    {
        var (times, ahead) = s_ways[n];
        float t = ticks / 30;
        int k = Array.BinarySearch(times, t);
        if (k >= 0) return ahead[k] * size;
        k = ~k;
        if (k == 0) return ahead[0] * size;
        return k >= times.Length ? ahead[^1] * size : float.Lerp(ahead[k - 1], ahead[k], (t - times[k - 1]) / (times[k] - times[k - 1])) * size;
    }

    #endregion

    static void Variant(ModDataContext context, string id, string squadId, string name, float size, string? race)
    {
        var animal = Copy(context.Data, Leviathan, id, name);
        animal.Floats["scale min"] *= size;
        animal.Floats["scale max"] *= size;
        animal.References.Remove("death items");   // the one pearl of a normal leviathan: HomeSystem makes what this one leaves
        if (race is not null) animal.References["race"] = [new FcsReference(race, 100, 0, 0)];
        context.Apply(animal);

        // One adult (age 1 = 110 / 100 - 0.1, no roll), and no patrol: it stays where it is put.
        var squad = Copy(context.Data, Loner, squadId, name);
        squad.Floats["animal age random"] = 0;
        squad.Bools["dont multiply"] = true;
        squad.Bools["regenerates"] = false;
        squad.References["animals"] = [new FcsReference(id, 1, 1, 110)];
        squad.References.Remove("AI packages");
        squad.References.Remove("dialog animal");
        context.Apply(squad);
    }

    static FcsRecord Copy(GameDatabase data, string from, string id, string name)
    {
        var record = (data.Find(from) ?? throw new InvalidOperationException($"the game data has no record {from}")).ToFcsRecord();
        record.StringId = id;
        record.Name = name;
        return record;
    }
}
