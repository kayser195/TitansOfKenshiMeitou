using System.Numerics;
using System.Runtime.CompilerServices;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Population;
using Meitou.Modding;

namespace TitansOfKenshiMeitou;

/// <summary>What a leviathan is at: it lies in the ground as a hill, comes out of it, roars, or is awake.</summary>
public enum Phase : byte { Hill, Waking, Roaring, Awake }

/// <summary>All the mod knows of one leviathan. It stays the same while the game keeps the leviathan off the screen, and goes into the save.</summary>
sealed class Life(LastingId key)
{
    public readonly LastingId Key = key;
    /// <summary>Who it is in the world now; none while the game keeps it off the screen.</summary>
    public CharacterId Id = CharacterId.None;
    public Phase State = Phase.Awake;
    /// <summary>The tick at which the present <see cref="State"/> began.</summary>
    public long Since;
    /// <summary>When somebody last fought it, by the game's own hours.</summary>
    public double Fought;
    /// <summary>Its name while it is awake; and where it lies as a hill, was last or lies dead.</summary>
    public string Name = "";
    public Vector3 At;
    public float Yaw;
    /// <summary>What each part of its body had left when the last fight stopped: without a fight nothing heals before all of it does.</summary>
    public float[] Wounds = [];
    /// <summary>A blow of the player's has landed on the hill.</summary>
    public bool Hit;
    /// <summary>Since when it could become a hill again but for somebody who might see it (0: it could not); when it was last seen.</summary>
    public long Due, Seen = -100000;
    public FallSystem.Titan Falls = new();
    public BodySystem.Body Body = new();

    /// <summary>It lies in the ground or comes out of it: nothing hurts it much, and none of its legs breaks.</summary>
    public bool Covered => State is Phase.Hill or Phase.Waking;
    public bool Awake => State == Phase.Awake;
    /// <summary>A hill, or not on its legs yet.</summary>
    public bool Buried(long tick) => State == Phase.Hill || State == Phase.Waking && tick - Since < LifeSystem.Stands;
}

/// <summary>
/// The lives of the leviathans: the hill each starts as, its waking, its healing when nobody has fought it for half a day, and the save. It runs before the
/// mod's other systems, which get what they know of a leviathan from here.
/// </summary>
public sealed class LifeSystem(Action<string> log) : ITickSystem, IWorldReady, IModSaveData, IStateHashed
{
    /// <summary>In ticks: one breath of the hill; from the first blow until it stands on its feet, and until it is ready; the roar after that.</summary>
    public const int Breath = 180, Stands = 105, Wakes = 216, Roar = 138;

    /// <summary>In game hours: how long nobody must have fought it before it heals and lies down again.</summary>
    public const double Heals = 12;

    /// <summary>In world units: how far off the player's people must be then.</summary>
    const float Away = 330;

    const string Cap = "TitansOfKenshiMeitou hill";
    public const string HillName = "Strange hill";

    static readonly ConditionalWeakTable<World, LifeSystem> s_worlds = new();

    readonly SortedDictionary<ulong, Life> _lives = [];
    CharacterId[] _met = [];
    World? _world;
    internal World? World => _world;
    byte[]? _saved;
    double _purged;

    /// <summary>Whether a leviathan is the one that has its own place on the coast (<see cref="HomeSystem"/>); null: nobody knows.</summary>
    internal Func<CharacterCold, bool>? AtHome;

    /// <summary>The leviathans that are in the world.</summary>
    internal IEnumerable<Life> Here => _lives.Values.Where(l => !l.Id.IsNone);

    internal static IEnumerable<(CharacterId Id, Life Life)> Of(World world) => s_worlds.TryGetValue(world, out var system) ? system.Here.Select(l => (l.Id, l)) : [];

    #region For the drawing

    /// <summary>The leviathans that lie as hills, and those that wait to be out of sight to become one: written by the tick, read by the picture.</summary>
    public static volatile HashSet<CharacterId> Hills = [], Waiting = [];

    /// <summary>Those of <see cref="Waiting"/> the last picture showed: written by the picture.</summary>
    public static volatile HashSet<CharacterId> InSight = [];

    #endregion

    #region The world

    public void Ready(World world, bool fromSave)
    {
        s_worlds.AddOrUpdate(world, this);
        _world = world;
        if (_saved is { } data) Load(world, data);
        _saved = null;
        Meet(world);
    }

    /// <summary>Finds whoever has come into the world since the last look.</summary>
    void Meet(World world)
    {
        var table = world.Characters;
        if (_met.Length < table.HighWater) Array.Resize(ref _met, table.HighWater + 64);
        for (int s = 0; s < table.HighWater; s++)
        {
            if (!table.Next[s].Alive || table.Cold(s) is not { } cold) continue;
            var id = table.IdOf(s);
            if (_met[s] == id) continue;
            if (!Titans.Is(cold.RecordId))
            {
                _met[s] = id;
                continue;
            }
            if (cold.Medical is not { } body) continue;
            _met[s] = id;
            Meet(world, s, id, cold, body);
        }
    }

    void Meet(World world, int slot, CharacterId id, CharacterCold cold, MedicalState body)
    {
        var key = world.LastingIds.GetOrGive(id);
        bool known = _lives.TryGetValue(key.Value, out var life);
        if (!known) _lives[key.Value] = life = new Life(key) { Since = world.Tick, Fought = world.GameHours, Name = cold.Name };
        life!.Id = life.Body.Id = id;
        if (!known)
        {
            if (cold.RecordId == Titans.C && !cold.IsPlayer && !body.Dead) Bury(world, life, slot, cold, body, 100);
        }
        else if (body.Dead) life.State = Phase.Awake;
        else if (life.Awake)
        {
            if (world.GameHours - life.Fought >= Heals && !cold.IsPlayer && cold.RecordId == Titans.C) Bury(world, life, slot, cold, body, 100);
            else
            {
                Keep(life, body);
                // Out of a jump, a lunge or a pull it may have been left where nobody can stand.
                var at = world.Characters.Next[slot].Position;
                if (!world.Walkability.IsWalkable(at.X, at.Z, at.Y) && Meitou.Simulation.Movement.CharacterPlacement.WalkableNear(world, new(at.X, at.Z), key.Value) is { } near)
                    world.Characters.Place(slot, new Vector3(near.X, world.Walkability.GroundHeight(near.X, near.Y, at.Y), near.Y), life.Body.Yaw);
            }
        }
        Call(life, cold, world.Tick);
        Stay(world, cold);
        life.Body.Rest(world.Tick, world.Characters.Next[slot].Yaw);
        log($"leviathan {id} {(known ? "is back" : "is new")} at tick {world.Tick}: {life.State}, broken legs {life.Falls.Used:X}, last fought {world.GameHours - life.Fought:0.0} hours ago");
        Show();
    }

    /// <summary>
    /// Its name: a hill until it stands on its feet, then the one it has. One of an older version of the mod, whose save has another name for it, gets it too; the
    /// name the player gave to one of his own stays.
    /// </summary>
    static void Call(Life life, CharacterCold cold, long tick)
    {
        if (cold.RecordId != Titans.C) return;
        bool buried = life.Buried(tick);
        if (!cold.IsPlayer) life.Name = Titans.Name;
        else if (!buried && cold.Name != HillName) return;
        string name = buried ? HillName : life.Name;
        if (name.Length > 0 && cold.Name != name) cold.Name = name;
    }

    /// <summary>Off the screen the game sends every roaming squad about: a leviathan stays where it lies or was left. The game keeps that in its save.</summary>
    void Stay(World world, CharacterCold cold)
    {
        if (cold.IsPlayer || cold.RecordId != Titans.C || cold.SquadId < 0) return;
        foreach (var platoon in world.Platoons.All)
            if (platoon.SquadId == cold.SquadId)
            {
                bool held = PopulationSystem.HoldPlatoon(world, platoon.Id, "TitansOfKenshiMeitou", true);
                if (!held) log($"leviathan: squad {platoon.Id} cannot be kept at its place");
                return;
            }
        log("leviathan: it has no squad that could be kept at its place");
    }

    public void Inputs(World world, IReadOnlyList<SimCommand> commands)
    {
        Meet(world);
        foreach (var command in commands.OfType<TitanCommand>())
            if (command.Do is TitanDo.Bury or TitanDo.Wake && Of(command.Target) is { } life && world.Characters.TryResolveNext(command.Target, out int s) && world.Characters.Cold(s) is { Medical: { Dead: false } body } cold)
            {
                if (command.Do == TitanDo.Bury) Bury(world, life, s, cold, body, command.Value);
                else Up(world, life, cold);
            }
    }

    public void SlowWorld(World world)
    {
        Meet(world);
        GrabSystem.Loose(world, log);
        var table = world.Characters;
        long tick = world.Tick;
        bool changed = false;
        foreach (var life in _lives.Values)
        {
            if (life.Id.IsNone) continue;
            if (!table.TryResolveNext(life.Id, out int slot) || table.Cold(slot) is not { Medical: { } body } cold)
            {
                life.Id = CharacterId.None;
                changed = true;
                continue;
            }
            if (body.Dead)
            {
                if (!life.Awake) Up(world, life, cold);
                Lie(world, life, slot);
                continue;
            }
            var (was, since) = (life.State, life.Since);
            if (life.State == Phase.Hill && life.Hit) Turn(life, Phase.Waking, tick);
            else if (life.State == Phase.Waking && tick - life.Since >= Wakes) Turn(life, Phase.Roaring, tick);
            else if (life.State == Phase.Roaring && tick - life.Since >= Roar) Up(world, life, cold);
            changed |= was != life.State;
            Call(life, cold, tick);
            if (was == Phase.Hill && life.State != was)
            {
                log($"leviathan {life.Id} wakes at tick {tick}, {(tick - since) % Breath} ticks into a breath");
            }

            if (!life.Awake)
            {
                cold.SpeedCaps.Set(Cap, 0);
                ref var hot = ref table.Next[slot];
                (hot.Position, hot.Yaw, hot.Velocity) = (life.At, life.Yaw, Vector3.Zero);
                if (life.State != Phase.Hill) life.Fought = world.GameHours;
                continue;
            }
            (life.At, life.Yaw) = (table.Next[slot].Position, table.Next[slot].Yaw);
            if (BodySystem.Fights(world, life.Id))
            {
                life.Fought = world.GameHours;
                Note(life, body);
            }
            else Keep(life, body);
            changed |= Settle(world, life, slot, cold, body);
        }
        if (changed) Show();
        if (world.GameHours - _purged > 24) Purge(world);
    }

    /// <summary>A dead one stays where it died: the game would take it along with a limp body that nobody sees (<see cref="Remains"/>).</summary>
    static void Lie(World world, Life life, int slot)
    {
        ref var hot = ref world.Characters.Next[slot];
        // A save of an older version of the mod does not know the place.
        if (Vector2.Distance(new(life.At.X, life.At.Z), new(hot.Position.X, hot.Position.Z)) > 150)
            (life.At, life.Yaw) = (hot.Position with { Y = world.Walkability.GroundHeight(hot.Position.X, hot.Position.Z, hot.Position.Y) }, hot.Yaw);
        (hot.Position, hot.Yaw, hot.Velocity) = (life.At, life.Yaw, Vector3.Zero);
    }

    static void Turn(Life life, Phase to, long tick) => (life.State, life.Since, life.Hit) = (to, tick, false);

    /// <summary>It is awake from now on.</summary>
    void Up(World world, Life life, CharacterCold cold)
    {
        // Within the tick the game has turned it to whom it is after already: it begins as it lay, and turns no faster than it may.
        if (!life.Awake && !cold.Medical!.Dead)
        {
            ref var hot = ref world.Characters.Next[life.Id.Slot];
            (hot.Position, hot.Yaw) = (life.At, life.Yaw);
        }
        Turn(life, Phase.Awake, world.Tick);
        cold.SpeedCaps.Remove(Cap);
        Call(life, cold, world.Tick);
        life.Body.Yaw = world.Characters.Next[life.Id.Slot].Yaw;
        life.Fought = world.GameHours;
        Show();
    }

    void Show()
    {
        Hills = [.. Here.Where(l => l.State == Phase.Hill).Select(l => l.Id)];
        Waiting = [.. Here.Where(l => l.Due > 0).Select(l => l.Id)];
    }

    /// <summary>Forgets those that are gone for good.</summary>
    void Purge(World world)
    {
        _purged = world.GameHours;
        var kept = world.LastingIds.KeptIds();
        foreach (var gone in _lives.Values.Where(l => l.Id.IsNone && !kept.Contains(l.Key)).ToArray()) _lives.Remove(gone.Key.Value);
    }

    internal Life? By(ulong key) => _lives.GetValueOrDefault(key);

    Life? Of(CharacterId id) => _lives.Values.FirstOrDefault(l => l.Id == id);

    #endregion

    #region Wounds and the hill

    /// <summary>What it has left as long as the fight goes on.</summary>
    static void Note(Life life, MedicalState body)
    {
        if (life.Wounds.Length != body.Parts.Count) life.Wounds = new float[body.Parts.Count];
        for (int i = 0; i < life.Wounds.Length; i++) life.Wounds[i] = body.Parts[i].Flesh;
    }

    /// <summary>No fight: whoever walks away and comes back finds the same wounds.</summary>
    static void Keep(Life life, MedicalState body)
    {
        if (life.Wounds.Length != body.Parts.Count)
        {
            Note(life, body);
            return;
        }
        for (int i = 0; i < life.Wounds.Length; i++)
            if (body.Parts[i].Flesh > life.Wounds[i]) body.Parts[i].Flesh = life.Wounds[i];
            else life.Wounds[i] = body.Parts[i].Flesh;
    }

    /// <summary>After half a day without a fight it becomes a hill again as soon as nobody of the player's is near and no picture shows it.</summary>
    bool Settle(World world, Life life, int slot, CharacterCold cold, MedicalState body)
    {
        bool was = life.Due > 0;
        if (world.GameHours - life.Fought < Heals || cold.RecordId != Titans.C || cold.IsPlayer)
        {
            life.Due = 0;
            return was;
        }
        if (life.Due == 0) (life.Due, life.Seen) = (world.Tick, -100000);
        if (InSight.Contains(life.Id)) life.Seen = world.Tick;
        if (world.Tick - Math.Max(life.Due, life.Seen) < 90 || Somebody(world, world.Characters.Next[slot].Position, Away)
            || AtHome?.Invoke(cold) == true && Somebody(world, HomeSystem.Spot, Away)) return !was;
        Bury(world, life, slot, cold, body, 150);
        return true;
    }

    /// <summary>Its own place, always the same one and the same way round; the nearest flat ground if somebody has built there.</summary>
    static (Vector3 At, float Yaw)? Home(World world, float size)
    {
        var at = HomeSystem.Spot;
        at.Y = world.Walkability.GroundHeight(at.X, at.Z, at.Y);
        return Lies(world, at, 0, size) ? (at, 0) : Flat(world, at, 0, 300, size);
    }

    internal static bool Somebody(World world, Vector3 at, float near)
    {
        var table = world.Characters;
        for (int s = 0; s < table.HighWater; s++)
            if (table.Next[s].Alive && table.Cold(s) is { IsPlayer: true } && Vector3.DistanceSquared(table.Next[s].Position, at) < near * near) return true;
        return false;
    }

    /// <summary>Heals it and lays it into the ground, where it is or on flatter ground no farther off than <paramref name="within"/>.</summary>
    void Bury(World world, Life life, int slot, CharacterCold cold, MedicalState body, float within)
    {
        foreach (var part in body.Parts) (part.Flesh, part.Stun, part.Bandage) = (part.MaxHp, 0, 0);
        if (cold.Race is { } race) body.Blood = MedicalState.BloodCapacity(race, cold.Stats?[StatsEnumerated.Strength] ?? 0, true, body.ScaleK, body.ScaleZ);
        body.Hunger = MedicalState.MaxHunger;
        var hot = world.Characters.Next[slot];
        FallSystem.Free(cold);
        life.Falls.Clear();
        life.Body.Clear(world.Tick, hot.Yaw);
        Turn(life, Phase.Hill, world.Tick);
        (life.Due, life.Wounds) = (0, []);
        if (cold.Name != HillName) life.Name = cold.Name;
        cold.Name = HillName;
        (life.At, life.Yaw) = (hot.Position, hot.Yaw);
        if (AtHome?.Invoke(cold) == true && Home(world, Shape.Size(cold)) is { } home) (life.At, life.Yaw) = (home.At, home.Yaw);
        else if (Flat(world, hot.Position, hot.Yaw, within, Shape.Size(cold)) is { } spot) (life.At, life.Yaw) = (spot.At, spot.Yaw);
        else log($"leviathan {life.Id}: no flat ground within {within:0} of {hot.Position}");
        Meitou.Simulation.Movement.CharacterPlacement.Place(world, [life.Id], life.At);   // ends its fight too
        world.Characters.Place(slot, life.At, life.Yaw);
        life.Body.Yaw = life.Yaw;
        cold.SpeedCaps.Set(Cap, 0);
        log($"leviathan {life.Id} lies as a hill at {life.At} yaw {life.Yaw:0.00}, tick {world.Tick}");
        Show();
    }

    #endregion

    #region The ground

    /// <summary>
    /// In the model's units: how far to each side the ground is looked at. Before it the head lies only 3 units deep, so the ground there may not be lower than its
    /// middle by more than that.
    /// </summary>
    static readonly (float X, float Z, bool Head)[] s_ground =
    [
        .. from x in new[] { -30f, -15, 0, 15, 30 } from z in new[] { 30f, 45, 60, 75, 90, 105 } select (x, z, true),
        .. from x in new[] { -62f, -31, 31, 62 } from z in new[] { -70f, -45, -20, 5 } select (x, z, false),
    ];

    /// <summary>
    /// The nearest place (and the way to lie there) with the head in the ground and the body over it, all of it on ground one can walk on; null: there is none.
    /// </summary>
    public static (Vector3 At, float Yaw)? Flat(World world, Vector3 near, float yaw, float within, float size)
    {
        const float step = 50;
        int reach = (int)(within / step);
        var spots = from x in Enumerable.Range(-reach, 2 * reach + 1) from z in Enumerable.Range(-reach, 2 * reach + 1)
                    let d = MathF.Sqrt(x * x + z * z) * step where d <= within orderby d, x, z select new Vector2(near.X + x * step, near.Z + z * step);
        foreach (var spot in spots)
        {
            var at = new Vector3(spot.X, world.Walkability.GroundHeight(spot.X, spot.Y, near.Y), spot.Y);
            if (!world.Walkability.IsWalkable(at.X, at.Z, at.Y) || at.Y < Meitou.Data.World.WorldWater.Height + 5) continue;
            for (int n = 0; n < 16; n++)
            {
                float way = yaw + (n + 1) / 2 * (n % 2 == 1 ? 1 : -1) * MathF.Tau / 16;
                if (Lies(world, at, way, size)) return (at, way);
            }
        }
        return null;
    }

    static bool Lies(World world, Vector3 at, float yaw, float size)
    {
        foreach (var (x, z, head) in s_ground)
        {
            var p = Shape.Local(at, yaw, x * size, z * size);
            float y = world.Walkability.GroundHeight(p.X, p.Y, at.Y) - at.Y;
            if (y < (head ? -2.2f * size : -5 * size) || y > (head ? 8 : 5) * size || !world.Walkability.IsWalkable(p.X, p.Y, at.Y + y)) return false;
        }
        return true;
    }

    #endregion

    #region The clip

    /// <summary>The clip of the hill, the waking and the roar; null: it is awake.</summary>
    internal static CombatMove? Move(Life life, long tick)
    {
        long t = Math.Max(0, tick - life.Since);
        return life.State switch
        {
            Phase.Hill => CombatMove.Clip(Titans.Clip(Titans.Hill), t % Breath / (float)Breath),
            Phase.Waking => CombatMove.Clip(Titans.Clip(Titans.Wake), Math.Min(1, t / (float)Wakes)),
            Phase.Roaring => CombatMove.Clip(Titans.Clip(Titans.Rage), Math.Min(1, t / (float)Roar)),
            _ => null,
        };
    }

    #endregion

    #region The save

    /// <summary>The first number of the data; other versions of the mod may write others.</summary>
    const int Version = 1;

    public void Write(Stream stream)
    {
        using var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, true);
        long now = _world?.Tick ?? 0;
        writer.Write(Version);
        writer.Write(_lives.Count);
        foreach (var life in _lives.Values)
        {
            writer.Write(life.Key.Value);
            writer.Write((byte)life.State);
            writer.Write(now - life.Since);
            writer.Write(life.Fought);
            writer.Write(life.Name);
            writer.Write(life.At.X);
            writer.Write(life.At.Y);
            writer.Write(life.At.Z);
            writer.Write(life.Yaw);
            writer.Write(life.Wounds.Length);
            foreach (float w in life.Wounds) writer.Write(w);
            life.Falls.Write(writer, now);
            life.Body.Write(writer, now);
        }
        // Added in 1.1, after all that 1.0 reads.
        foreach (var life in _lives.Values) writer.Write(now - life.Body.Melee);
    }

    public void Read(Stream stream)
    {
        using var all = new MemoryStream();
        stream.CopyTo(all);
        _saved = all.ToArray();   // the times in it are counted from the tick the loaded world begins at: Ready
    }

    void Load(World world, byte[] data)
    {
        try
        {
            using var reader = new BinaryReader(new MemoryStream(data));
            long now = world.Tick;
            if (reader.ReadInt32() is var version && version != Version)
            {
                log($"the save's leviathans are of version {version}, not {Version}: they start anew");
                return;
            }
            int count = reader.ReadInt32();
            var read = new List<Life>();
            for (int n = 0; n < count; n++)
            {
                var life = new Life(new LastingId(reader.ReadUInt64())) { State = (Phase)reader.ReadByte(), Since = now - reader.ReadInt64(), Fought = reader.ReadDouble(), Name = reader.ReadString() };
                life.At = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                life.Yaw = reader.ReadSingle();
                life.Wounds = new float[reader.ReadInt32()];
                for (int i = 0; i < life.Wounds.Length; i++) life.Wounds[i] = reader.ReadSingle();
                life.Falls = FallSystem.Titan.Read(reader, now);
                life.Body = BodySystem.Body.Read(reader, now);
                _lives[life.Key.Value] = life;
                read.Add(life);
            }
            if (reader.BaseStream.Length - reader.BaseStream.Position >= 8L * count) foreach (var life in read) life.Body.Melee = now - reader.ReadInt64();
            log($"{count} leviathan(s) in the save, tick {now}");
        }
        catch (Exception e) when (e is IOException or ArgumentException or OverflowException)
        {
            log($"the save's leviathans cannot be read ({e.Message}): they start anew");
            _lives.Clear();
        }
    }

    #endregion

    /// <summary>For other mods: how the leviathan <paramref name="id"/> starts.</summary>
    public static void Start(World world, CharacterId id, bool awake, float within = 300) =>
        world.Defer(new TitanCommand(awake ? TitanDo.Wake : TitanDo.Bury, [], id, (int)within) { Tick = world.Tick + 1 });

    /// <summary>For other mods: wakes it as a hit would.</summary>
    public static void Rouse(World world, CharacterId id) => FallSystem.Rouse(world, id);

    internal static Life? Find(World world, CharacterId id) => s_worlds.TryGetValue(world, out var s) ? s.Of(id) : null;

    public static string Of(World world, CharacterId id) => Find(world, id) is { } l
        ? $"{l.State} since {world.Tick - l.Since} fought {world.GameHours - l.Fought:0.00} h ago used {l.Falls.Used:X} falling {l.Falls.Falling} due {l.Due > 0} seen {world.Tick - l.Seen}" : "none";

    public void Hash(ref StateHasher hasher)
    {
        foreach (var l in _lives.Values)
        {
            hasher.Add(l.Key.Value);
            hasher.Add((int)l.State);
            hasher.Add(l.Since);
        }
    }
}
