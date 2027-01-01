using System.Text;
using System.Text.Json;
using Meitou.Content;
using Meitou.Data;
using Meitou.Data.Fcs;
using Meitou.Simulation;
using Meitou.Simulation.Items;
using Meitou.Simulation.Population;

namespace TitansOfKenshiMeitou;

/// <summary>
/// What a kill leaves. The weapons come from everything of their class that people can get in this game, other mods' weapons among them; and any other mod
/// may add things of its own with a small file in its folder (<see cref="FileName"/>, described in the README). What is rolled lies in the remains as
/// finished things, so a later change of the mods does not change it.
/// </summary>
public static class Loot
{
    public const int Pearls = 20, Polearms = 5, Swords = 5;
    public const string Pearl = "42338-changes_otto.mod", Meitou = "52293-rebirth.mod";

    /// <summary>The file another mod adds loot with, and what Old Marrow is called in it: no name that tells who he is.</summary>
    public const string FileName = "titans-loot.json", Boss = "leviathan";

    /// <summary>The weapons a plain game has for it, where a class is empty: for the Meitou and the Edge polearms, and for the other Edge weapons.</summary>
    static readonly string[] s_plainPoles = ["52301-rebirth.mod", "52302-rebirth.mod", "52307-rebirth.mod", "52308-rebirth.mod", "52309-rebirth.mod"];
    static readonly string[] s_plainSwords = ["476-gamedata.base", "923-gamedata.base", "922-gamedata.base", "903-gamedata.base", "52287-rebirth.mod", "52304-rebirth.mod", "52305-rebirth.mod", "52306-rebirth.mod"];

    /// <summary>In <c>skill category</c>: katanas, sabres and hackers; polearms.</summary>
    static readonly int[] s_swordClasses = [0, 1, 4], s_poleClasses = [8];

    static readonly (string Grade, float Share)[] s_edges = [("1068-gamedata.base", 0.5f), ("1071-gamedata.base", 0.3f), ("1069-gamedata.base", 0.2f)];

    public static string[] Poles { get; private set; } = s_plainPoles;
    public static string[] Blades { get; private set; } = s_plainSwords;

    /// <summary>A line of another mod's file: the chance in percent, and where its luck comes from.</summary>
    sealed record Extra(string Mod, string Item, float Chance, int Amount, ulong Luck);

    static Extra[] s_extras = [];

    #region Before the game starts

    /// <summary>Finds the weapons and the other mods' files. <paramref name="dataDirectory"/>: the game's own, null where there is none.</summary>
    public static void Prepare(GameDatabase data, string? dataDirectory, Action<string> log)
    {
        try
        {
            var sold = Sold(data);
            (Poles, Blades) = (Class(data, sold, s_poleClasses, s_plainPoles), Class(data, sold, s_swordClasses, s_plainSwords));
            log($"loot: {Poles.Length} polearms and {Blades.Length} swords to choose from");
        }
        catch (Exception e)
        {
            log($"loot: the weapons cannot be looked through ({e.Message}): only those of the plain game");
        }
        try
        {
            s_extras = dataDirectory is null ? [] : Files(data, dataDirectory, log);
        }
        catch (Exception e)
        {
            log($"loot: the other mods' folders cannot be looked through ({e.Message}): nothing is added");
        }
    }

    /// <summary>The weapons somebody sells, makes or learns to make. One that only a certain person carries, or an animal, a turret or a test, is not among them.</summary>
    static HashSet<string> Sold(GameDatabase data)
    {
        var sold = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (type, list) in new[] { (FcsRecordType.VendorList, "weapons"), (FcsRecordType.Research, "enable weapon type"), (FcsRecordType.WeaponManufacturer, "weapon types") })
            foreach (var record in data.OfType(type))
                foreach (var weapon in record.GetReferences(list)) sold.Add(weapon.TargetStringId);
        return sold;
    }

    /// <summary>By their ids, so that the order of the mods does not change a roll.</summary>
    static string[] Class(GameDatabase data, HashSet<string> sold, int[] classes, string[] plain)
    {
        string[] all = [.. data.OfType(FcsRecordType.Weapon).Where(w => sold.Contains(w.StringId) && classes.Contains(w.GetInt("skill category", -1))).Select(w => w.StringId).Order(StringComparer.Ordinal)];
        return all.Length > 0 ? all : plain;
    }

    static Extra[] Files(GameDatabase data, string dataDirectory, Action<string> log)
    {
        var install = GameInstall.Open(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(dataDirectory))!);
        var mods = new Dictionary<string, ModInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in ModList.Discover(install)) mods.TryAdd(mod.Name, mod);
        var all = new List<Extra>();
        foreach (string name in ModList.ReadEnabled(install))
        {
            if (!mods.TryGetValue(name, out var mod) || Path.Combine(mod.Folder, FileName) is var file && !File.Exists(file)) continue;
            int before = all.Count;
            try
            {
                Read(mod.Name, File.ReadAllText(Path.Combine(mod.Folder, FileName)), data, all, log);
            }
            catch (Exception e)
            {
                log($"loot: {mod.Name}: {FileName} cannot be read ({e.Message})");
            }
            log($"loot: {mod.Name} adds {all.Count - before}");
        }
        return [.. all];
    }

    /// <summary>More of one thing than this a line cannot give.</summary>
    const int Most = 100;

    static void Read(string mod, string text, GameDatabase data, List<Extra> into, Action<string> log)
    {
        using var file = JsonDocument.Parse(text, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        if (file.RootElement.ValueKind != JsonValueKind.Object || !file.RootElement.TryGetProperty("loot", out var lines) || lines.ValueKind != JsonValueKind.Array) throw new JsonException("it has no list \"loot\"");
        var same = new Dictionary<string, int>();
        int n = 0;
        foreach (var line in lines.EnumerateArray())
        {
            n++;
            if (Wrong(line, out var found) is { } wrong)
            {
                log($"loot: {mod}: entry {n} is left out: {wrong}");
                continue;
            }
            // Its luck hangs on what it says, not on where it stands: an entry before it changes nothing for it.
            string says = $"{mod}|{found.Item}|{found.Chance}|{found.Amount}";
            int again = same[says] = same.GetValueOrDefault(says) + 1;
            ulong luck = 14695981039346656037;
            foreach (byte b in Encoding.UTF8.GetBytes($"{says}|{again}")) luck = (luck ^ b) * 1099511628211;
            into.Add(new(mod, found.Item, found.Chance, found.Amount, luck));
        }

        string? Wrong(JsonElement line, out (string Item, float Chance, int Amount) found)
        {
            found = ("", 100, 1);
            if (line.ValueKind != JsonValueKind.Object) return "it is not in { }";
            string? boss = Text(line, "boss");
            if (!Boss.Equals(boss, StringComparison.OrdinalIgnoreCase)) return boss is null ? "it names no boss" : $"there is no boss \"{boss}\"";
            if (Text(line, "item") is not { Length: > 0 } item) return "it names no item";
            if (data.Find(item) is not { } record) return $"no item has the id \"{item}\"";
            if (record.Type is not (FcsRecordType.Item or FcsRecordType.Weapon or FcsRecordType.Armour or FcsRecordType.Crossbow or FcsRecordType.Container or FcsRecordType.LimbReplacement or FcsRecordType.MapItem or FcsRecordType.Research))
                return $"\"{item}\" ({record.Name}) is no item";
            float chance = 100;
            int amount = 1;
            if (line.TryGetProperty("chance", out var c) && (c.ValueKind != JsonValueKind.Number || !c.TryGetSingle(out chance) || !(chance > 0 && chance <= 100))) return "the chance must be a number above 0 and up to 100";
            if (line.TryGetProperty("amount", out var a) && (a.ValueKind != JsonValueKind.Number || !a.TryGetInt32(out amount) || amount is < 1 or > Most)) return $"the amount must be a whole number from 1 to {Most}";
            found = (item, chance, amount);
            return null;
        }

        static string? Text(JsonElement line, string name) => line.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    #endregion

    #region A kill

    static float Chance(ulong roll, int n) => Rng.Float(Rng.Mix(roll + 0x9E3779B97F4A7C15UL * (ulong)(n + 1)));

    static T Pick<T>(T[] from, float chance) => from[Math.Min((int)(chance * from.Length), from.Length - 1)];

    /// <summary>The kind of the Meitou that <paramref name="roll"/> gives.</summary>
    public static string MeitouOf(ulong roll) => Pick(Poles, Chance(roll, 0));

    static string Edge(float chance)
    {
        foreach (var (grade, share) in s_edges)
            if ((chance -= share) < 0) return grade;
        return s_edges[^1].Grade;
    }

    /// <summary>Everything one kill leaves.</summary>
    public static List<ItemInstance> Roll(PopulationData data, ulong roll, Action<string> log)
    {
        var all = new List<ItemInstance>();
        int n = 1;
        Weapon(Poles, s_plainPoles, MeitouOf(roll), Meitou, 1000);
        for (int i = 0; i < Polearms; i++) Weapon(Poles, s_plainPoles, Pick(Poles, Chance(roll, n++)), Edge(Chance(roll, n++)), 2000 + 10 * i);
        for (int i = 0; i < Swords; i++) Weapon(Blades, s_plainSwords, Pick(Blades, Chance(roll, n++)), Edge(Chance(roll, n++)), 3000 + 10 * i);
        for (int i = 0; i < Pearls; i++)
            if (data.Items.Create(Pearl) is { } pearl) all.Add(pearl);
            else log("home: a pearl is missing in the loot");
        foreach (var extra in s_extras)
        {
            ulong luck = Rng.Mix(roll ^ extra.Luck);
            if (Chance(luck, 0) * 100 >= extra.Chance) continue;
            for (int i = 0; i < extra.Amount; i++)
            {
                // What has a grade is as good as the rest: a weapon of an Edge grade, armour and the like of the second best.
                var item = data.Items.Create(extra.Item, 1, data.Db.Find(extra.Item)?.Type is FcsRecordType.Armour or FcsRecordType.Crossbow or FcsRecordType.LimbReplacement ? 80 : 0);
                if (item is null || item.Type == FcsRecordType.Weapon && !(WeaponGrades.TryResolve(data.Db, Edge(Chance(luck, i + 1)), out var grade) && WeaponGrades.Apply(item, grade)))
                {
                    log($"home: {extra.Item} of {extra.Mod} cannot be made and is left out");
                    break;
                }
                all.Add(item);
            }
        }
        return all;

        // One that does not take its grade is rolled again, and at last one of the plain game's comes.
        void Weapon(string[] from, string[] plain, string kind, string model, int again)
        {
            for (int k = 0; k < 10 + plain.Length; k++)
            {
                if (data.Items.Create(kind) is { } item && WeaponGrades.TryResolve(data.Db, model, out var grade) && WeaponGrades.Apply(item, grade))
                {
                    all.Add(item);
                    return;
                }
                kind = k < 9 ? Pick(from, Chance(roll, again + k)) : plain[k % plain.Length];
            }
            log($"home: a weapon is missing in the loot ({kind}, {model})");
        }
    }

    /// <summary>The sizes the remains can have, in cells: the first that holds everything. The game's window grows with them and does not scroll.</summary>
    static readonly (int Wide, int High)[] s_sizes = [(20, 20), (26, 22), (32, 26), (40, 30), (40, 60), (60, 120)];

    public static Inventory Heap(int wide = 20, int high = 20) => new(wide, high) { StackBonusMinimum = 5 };

    public static Inventory Lay(PopulationData data, ulong roll, Action<string> log)
    {
        foreach (var (wide, high) in s_sizes)
        {
            var heap = Heap(wide, high);
            bool last = (wide, high) == s_sizes[^1], fits = true;
            foreach (var item in Roll(data, roll, last ? log : _ => { }))   // made anew for each: a heap takes them apart into stacks
                if (!(fits &= heap.AddTo("main", item)) && !last) break;
            if (!fits && !last) continue;
            if (!fits) log("home: not everything found room in the remains");
            return heap;
        }
        return Heap();
    }

    #endregion
}
