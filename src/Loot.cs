using System.Globalization;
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

    /// <summary>One thing a line can give: its id, how often it comes against the others of its pick, the weapon grade it comes in (none: an Edge grade by
    /// luck), and the quality of armour, crossbows and robot limbs (80 where the file says none, nothing for the rest).</summary>
    internal sealed record Thing(string Item, float Weight, WeaponGradeInfo? Grade, float Quality);

    /// <summary>A line of another mod's file: the chance in percent, and where its luck comes from. Of <see cref="Things"/> one comes, chosen by weight.</summary>
    internal sealed record Extra(string Mod, Thing[] Things, float Chance, int Amount, ulong Luck);

    static Extra[] s_extras = [];

    #region Before the game starts

    /// <summary>Finds the weapons and the other mods' files. <paramref name="dataDirectory"/>: the game's own, null where there is none.</summary>
    public static void Prepare(GameDatabase data, string? dataDirectory, Action<string> log)
    {
        var excluded = new Dictionary<string, string[]>();
        try
        {
            s_extras = dataDirectory is null ? [] : Files(data, dataDirectory, excluded, log);
        }
        catch (Exception e)
        {
            log($"loot: the other mods' folders cannot be looked through ({e.Message}): nothing is added");
        }
        try
        {
            var sold = Sold(data);
            (Poles, Blades) = (Class(data, sold, s_poleClasses, s_plainPoles), Class(data, sold, s_swordClasses, s_plainSwords));
            Exclude(excluded, log);
            log($"loot: {Poles.Length} polearms and {Blades.Length} swords to choose from");
        }
        catch (Exception e)
        {
            log($"loot: the weapons cannot be looked through ({e.Message}): only those of the plain game");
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

    /// <summary>Takes the weapons the other mods' files keep for themselves (<c>"exclude"</c>) out of the titan's own, by mod.</summary>
    static void Exclude(Dictionary<string, string[]> excluded, Action<string> log)
    {
        if (excluded.Count == 0) return;
        var all = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (mod, weapons) in excluded)
        {
            log($"loot: {mod} keeps {weapons.Count(w => Poles.Contains(w) || Blades.Contains(w))} weapons out of the titan's own");
            all.UnionWith(weapons);
        }
        (Poles, Blades) = (Without(Poles, all, s_plainPoles), Without(Blades, all, s_plainSwords));
    }

    /// <summary>
    /// <paramref name="from"/> without <paramref name="excluded"/>. Where nothing would be left, the plain game's weapons without them, and where that too would be
    /// empty, the plain game's: the titan always has something to give.
    /// </summary>
    internal static string[] Without(string[] from, IReadOnlySet<string> excluded, string[] plain)
    {
        foreach (var list in new[] { from, plain })
            if (list.Where(w => !excluded.Contains(w)).ToArray() is { Length: > 0 } left) return left;
        return plain;
    }

    static Extra[] Files(GameDatabase data, string dataDirectory, Dictionary<string, string[]> excluded, Action<string> log)
    {
        var install = GameInstall.Open(Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(dataDirectory))!);
        var mods = new Dictionary<string, ModInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in ModList.Discover(install)) mods.TryAdd(mod.Name, mod);
        var all = new List<Extra>();
        foreach (string name in ModList.ReadEnabled(install))
        {
            if (!mods.TryGetValue(name, out var mod) || Path.Combine(mod.Folder, FileName) is var file && !File.Exists(file)) continue;
            try
            {
                var (lines, exclude) = Read(mod.Name, File.ReadAllText(file), data, log);
                all.AddRange(lines);
                if (exclude.Length > 0) excluded[mod.Name] = exclude;
                log($"loot: {mod.Name} adds {lines.Length}");
            }
            catch (Exception e)
            {
                log($"loot: {mod.Name}: {FileName} cannot be read ({e.Message})");
                log($"loot: {mod.Name} adds 0");
            }
        }
        return [.. all];
    }

    /// <summary>More of one thing than this a line cannot give.</summary>
    const int Most = 100;

    /// <summary>Whether a line's <c>"boss"</c> means the leviathan: its name, or <c>"*"</c> for every titan.</summary>
    internal static bool ForBoss(string? boss) => boss == "*" || Boss.Equals(boss, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// What one mod's file adds, and the weapons it keeps out of the titan's own. A line or a weapon with a mistake is left out with a line in the log, a wrong
    /// grade, maker or quality alone is ignored with one; a file that is no JSON, or has neither <c>"loot"</c> nor <c>"exclude"</c>, throws.
    /// </summary>
    internal static (Extra[] Lines, string[] Exclude) Read(string mod, string text, GameDatabase data, Action<string> log)
    {
        using var file = JsonDocument.Parse(text, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        var root = file.RootElement;
        JsonElement lines = default, exclude = default;
        bool hasLoot = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("loot", out lines);
        bool hasExclude = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("exclude", out exclude);
        if (!hasLoot && !hasExclude || hasLoot && lines.ValueKind != JsonValueKind.Array) throw new JsonException("it has no list \"loot\"");
        return (hasLoot ? Lines(mod, lines, data, log) : [], hasExclude ? Excluded(mod, exclude, data, log) : []);
    }

    static Extra[] Lines(string mod, JsonElement lines, GameDatabase data, Action<string> log)
    {
        var into = new List<Extra>();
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
            // Its luck hangs on what it says, not on where it stands: an entry before it changes nothing for it. A pick says all it can give, with weights.
            string what = line.TryGetProperty("pick", out _) ? "pick:" + string.Join(",", found.Things.Select(t => $"{t.Item}*{t.Weight.ToString(CultureInfo.InvariantCulture)}")) : found.Things[0].Item;
            string says = $"{mod}|{what}|{found.Chance}|{found.Amount}";
            int again = same[says] = same.GetValueOrDefault(says) + 1;
            ulong luck = 14695981039346656037;
            foreach (byte b in Encoding.UTF8.GetBytes($"{says}|{again}")) luck = (luck ^ b) * 1099511628211;
            into.Add(new(mod, found.Things, found.Chance, found.Amount, luck));
        }
        return [.. into];

        string? Wrong(JsonElement line, out (Thing[] Things, float Chance, int Amount) found)
        {
            found = ([], 100, 1);
            if (line.ValueKind != JsonValueKind.Object) return "it is not in { }";
            string? boss = Text(line, "boss");
            if (!ForBoss(boss)) return boss is null ? "it names no boss" : $"there is no boss \"{boss}\"";
            float chance = 100;
            int amount = 1;
            if (line.TryGetProperty("chance", out var c) && (c.ValueKind != JsonValueKind.Number || !c.TryGetSingle(out chance) || !(chance > 0 && chance <= 100))) return "the chance must be a number above 0 and up to 100";
            if (line.TryGetProperty("amount", out var a) && (a.ValueKind != JsonValueKind.Number || !a.TryGetInt32(out amount) || amount is < 1 or > Most)) return $"the amount must be a whole number from 1 to {Most}";
            Thing[] things;
            if (line.TryGetProperty("pick", out var pick))
            {
                if (line.TryGetProperty("item", out _)) return "it has both \"item\" and \"pick\"";
                if (pick.ValueKind != JsonValueKind.Array || pick.GetArrayLength() == 0) return "\"pick\" must be a list of { } with an item each";
                var kept = new List<Thing>();
                int k = 0;
                foreach (var entry in pick.EnumerateArray())
                {
                    k++;
                    if (Bad(entry, true, $"entry {n}, pick {k}", out var thing) is { } bad) log($"loot: {mod}: entry {n}, pick {k} is left out: {bad}");
                    else kept.Add(thing);
                }
                if (kept.Count == 0) return "nothing in its pick can be given";
                things = [.. kept];
            }
            else if (Bad(line, false, $"entry {n}", out var thing) is { } bad) return bad;
            else things = [thing];
            found = (things, chance, amount);
            return null;
        }

        // An item with what the file says of it: its grade and maker if it is a weapon, its quality if it is armour, a crossbow or a robot limb, and in a pick its weight.
        string? Bad(JsonElement entry, bool weighted, string where, out Thing thing)
        {
            thing = new("", 1, null, 0);
            if (entry.ValueKind != JsonValueKind.Object) return "it is not in { }";
            if (Text(entry, "item") is not { Length: > 0 } item) return "it names no item";
            if (data.Find(item) is not { } record) return $"no item has the id \"{item}\"";
            if (record.Type is not (FcsRecordType.Item or FcsRecordType.Weapon or FcsRecordType.Armour or FcsRecordType.Crossbow or FcsRecordType.Container or FcsRecordType.LimbReplacement or FcsRecordType.MapItem or FcsRecordType.Research))
                return $"\"{item}\" ({record.Name}) is no item";
            float weight = 1;
            if (weighted && entry.TryGetProperty("weight", out var w) && (w.ValueKind != JsonValueKind.Number || !w.TryGetSingle(out weight) || !(weight > 0 && float.IsFinite(weight)))) return "the weight must be a number above 0";
            bool graded = record.Type is FcsRecordType.Armour or FcsRecordType.Crossbow or FcsRecordType.LimbReplacement;
            float quality = graded ? 80 : 0;
            if (entry.TryGetProperty("quality", out var q))
            {
                if (!graded) Ignored(where, $"\"{item}\" ({record.Name}) has no quality: only armour, crossbows and robot limbs have one");
                else if (q.ValueKind == JsonValueKind.Number && q.TryGetSingle(out float own) && own is >= 0 and <= 100) quality = own;
                else Ignored(where, "the quality must be a number from 0 to 100; it comes in 80");
            }
            thing = new(item, weight, Grade(entry, item, record, where), quality);
            return null;
        }

        // The grade the file gives a weapon, or none. What cannot be had is ignored with a line in the log: the weapon still comes, as it does without.
        WeaponGradeInfo? Grade(JsonElement entry, string item, GameRecord record, string where)
        {
            bool hasGrade = entry.TryGetProperty("grade", out _), hasMaker = entry.TryGetProperty("maker", out _);
            if (!hasGrade && !hasMaker) return null;
            if (record.Type != FcsRecordType.Weapon)
            {
                Ignored(where, $"\"{item}\" ({record.Name}) is no weapon: only a weapon has a grade and a maker");
                return null;
            }
            if (Text(entry, "grade") is not { Length: > 0 } model || !WeaponGrades.TryResolve(data, model, out var usual))
            {
                Ignored(where, (!hasGrade ? "a maker needs a grade" : Text(entry, "grade") is { Length: > 0 } unknown ? $"there is no weapon grade \"{unknown}\"" : "the grade must be a text, such as \"Edge Type 3\"")
                    + "; it comes in an Edge grade by luck");
                return null;
            }
            if (!hasMaker) return usual;
            if (Text(entry, "maker") is { Length: > 0 } maker && WeaponGrades.TryResolve(data, maker, model, out var made)) return made;
            Ignored(where, (Text(entry, "maker") is { Length: > 0 } other ? $"no maker \"{other}\" makes \"{model}\"" : "the maker must be a text") + "; the usual maker is taken");
            return usual;
        }

        void Ignored(string where, string why) => log($"loot: {mod}: {where}: {why}");
    }

    /// <summary>A file's <c>"exclude"</c>: ids of its mod's own weapons. Any other is left out with a line in the log.</summary>
    static string[] Excluded(string mod, JsonElement list, GameDatabase data, Action<string> log)
    {
        if (list.ValueKind != JsonValueKind.Array)
        {
            log($"loot: {mod}: \"exclude\" is left out: it must be a list of weapon ids");
            return [];
        }
        var weapons = new List<string>();
        int n = 0;
        foreach (var id in list.EnumerateArray())
        {
            n++;
            if (id.ValueKind != JsonValueKind.String || id.GetString() is not { Length: > 0 } weapon) log($"loot: {mod}: exclude {n} is left out: it is no text");
            else if (data.Find(weapon)?.Type != FcsRecordType.Weapon) log($"loot: {mod}: exclude {n} is left out: no weapon has the id \"{weapon}\"");
            else if (!Own(mod, weapon)) log($"loot: {mod}: exclude {n} is left out: \"{weapon}\" is not a weapon of this mod");
            else weapons.Add(weapon);
        }
        return [.. weapons];
    }

    /// <summary>Whether <paramref name="mod"/> made the record: an id ends in the name of the file that made it (<c>30-MyMod.mod</c>).</summary>
    internal static bool Own(string mod, string id) => id[(id.IndexOf('-') + 1)..].Equals(mod + ".mod", StringComparison.OrdinalIgnoreCase);

    static string? Text(JsonElement line, string name) => line.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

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

    /// <summary>The one of <paramref name="things"/> that <paramref name="chance"/> gives, each as often as its weight says.</summary>
    internal static Thing Choose(Thing[] things, float chance)
    {
        float at = chance * things.Sum(t => t.Weight);
        foreach (var thing in things)
            if ((at -= thing.Weight) < 0) return thing;
        return things[^1];
    }

    /// <summary>The grade the file gives <paramref name="thing"/>, or else an Edge grade by <paramref name="chance"/>.</summary>
    static WeaponGradeInfo? GradeOf(GameDatabase db, Thing thing, float chance) =>
        thing.Grade ?? (WeaponGrades.TryResolve(db, Edge(chance), out var edge) ? edge : null);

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
            var thing = Choose(extra.Things, Chance(luck, Most + 1));
            for (int i = 0; i < extra.Amount; i++)
            {
                // What has a grade is as good as the rest: a weapon of an Edge grade, armour and the like of the second best, unless the file says otherwise.
                var item = data.Items.Create(thing.Item, 1, thing.Quality);
                if (item is null || item.Type == FcsRecordType.Weapon && !(GradeOf(data.Db, thing, Chance(luck, i + 1)) is { } grade && WeaponGrades.Apply(item, grade)))
                {
                    log(i == 0 ? $"home: {thing.Item} of {extra.Mod} cannot be made and is left out" : $"home: {thing.Item} of {extra.Mod} cannot be made after {i} of {extra.Amount}: the rest is left out");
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
