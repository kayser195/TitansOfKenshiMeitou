using System.Numerics;
using System.Runtime.CompilerServices;
using Meitou.Data.Fcs;
using Meitou.Data.World;
using Meitou.Game.Ui;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Items;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Population;

namespace TitansOfKenshiMeitou;

/// <summary>
/// Old Marrow's place in the world: exactly one lies on the Leviathan Coast, always at the same spot. When it dies its loot lies in its remains; the pearls in the
/// well of the shrine call the next one, which is there once nobody of the player's is near. All of it goes into the save.
/// </summary>
public sealed class HomeSystem : IWorldReady, IModSaveData, IStateHashed, IContainerSource, IOffscreenFightRule, IRemovalVeto
{
    /// <summary>Where it lies, and where the shrine stands (<c>leveldata/zone.14.0.zone</c>, made by <c>tools/Zone</c>): its middle on the ground under the well.</summary>
    public static readonly Vector3 Spot = new(-72700, 166.9f, -119500), Shrine = new(-78865, 113.3f, -145520);

    public const string Well = "TitansOfKenshiMeitou:well", Remains = "TitansOfKenshiMeitou:remains";

    /// <summary>What a kill leaves, and what the well takes for the next one.</summary>
    public const int Pearls = 20, Polearms = 5, Swords = 5, Price = 50;

    const string Mod = "TitansOfKenshiMeitou", Mine = "home", Pearl = "42338-changes_otto.mod";

    /// <summary>In world units: how far off everybody of the player's must be for it to come back, and for the first one in a running game.</summary>
    const float Area = 2500, First = 250;

    /// <summary>The kinds one of which is a Meitou in every kill, and those of the Edge weapons.</summary>
    public static readonly string[] Poles = ["52301-rebirth.mod", "52307-rebirth.mod", "52308-rebirth.mod", "52309-rebirth.mod", "52302-rebirth.mod"];
    static readonly string[] s_swords = ["476-gamedata.base", "923-gamedata.base", "922-gamedata.base", "903-gamedata.base", "52287-rebirth.mod", "52304-rebirth.mod", "52305-rebirth.mod", "52306-rebirth.mod"];
    const string Meitou = "52293-rebirth.mod";
    static readonly (string Grade, float Share)[] s_edges = [("1068-gamedata.base", 0.5f), ("1071-gamedata.base", 0.3f), ("1069-gamedata.base", 0.2f)];

    /// <summary>From the shrine's middle: where three pearls lie on its floor.</summary>
    static readonly Vector3[] s_floor = [new(-19, 2, -10), new(20, 2, -19), new(17, 2, 17)];

    /// <summary>It is alive; dead; or called, and waits for everybody of the player's to be gone.</summary>
    enum State : byte { Alive, Dead, Called }

    static readonly ConditionalWeakTable<World, HomeSystem> s_worlds = new();

    readonly PopulationSystem _population;
    readonly PopulationData _data;
    readonly LifeSystem _lives;
    readonly Action<string> _log;
    byte[]? _saved;
    bool _ready;

    State _state = State.Called;
    /// <summary>No leviathan was here before: the first one does not need the whole area empty.</summary>
    bool _first = true;
    bool _floorLaid;
    /// <summary>The leviathan's lasting number (0: it has not been in the world yet).</summary>
    ulong _key;
    /// <summary>How many there were, and what the next one's loot is rolled from: settled as the hill appears.</summary>
    int _count;
    ulong _roll;
    readonly Inventory _well = new(18, 9) { StackBonusMinimum = 5 };
    Inventory _remains = Heap();
    /// <summary>Where it died.</summary>
    Vector3 _at;
    float _yaw;
    CharacterId _body = CharacterId.None;
    int _missing;
    long _clear;
    Fixture? _wellFixture, _remainsFixture;

    static Inventory Heap() => new(20, 20) { StackBonusMinimum = 5 };

    public HomeSystem(PopulationSystem population, PopulationData data, LifeSystem lives, Action<string> log)
    {
        (_population, _data, _lives, _log) = (population, data, lives, log);
        lives.AtHome = Here;
    }

    #region The world

    public void Ready(World world, bool fromSave)
    {
        s_worlds.AddOrUpdate(world, this);
        bool known = _saved is { } data && Load(world, data);
        _saved = null;
        if (known && _floorLaid) Claim(world);
        else
        {
            Adopt(world);
            _old = fromSave;
        }
        if (_old) Sweep(world);
        _ready = true;
        Step(world);
        Show(world);
    }

    /// <summary>The name the mod had while it was tried out, and whether a save with it may still have its people in it.</summary>
    const string OldMod = "TitansPrototype";
    bool _old;

    /// <summary>
    /// Takes the old mod's leviathan and Old Man out of a save. The game does not know their records any more and makes a person of each, under the same name.
    /// </summary>
    void Sweep(World world)
    {
        _old = false;
        foreach (var p in world.Platoons.All.Where(p => p.TemplateId?.EndsWith("-" + OldMod + ".mod") == true || p.ModTags.ContainsKey(OldMod)).ToArray())
            if (_population.DespawnPlatoon(world, p.Id)) _log($"home: squad {p.Id} of {OldMod} is taken out, tick {world.Tick}");
            else if (p.Faction < 0 || p.Faction != world.Player.Faction) _old = true;   // it is just coming into the world: again in the next step
        var table = world.Characters;
        for (int s = 0; s < table.HighWater; s++)   // a dead one has no squad any more
            if (table.Next[s].Alive && table.Cold(s) is { IsPlayer: false, SquadId: < 0, Medical.Dead: true, Name: Titans.Name } cold && cold.RecordId != Titans.C) table.Remove(table.IdOf(s));
    }

    /// <summary>In a save of an older version of the mod: the living one of the test starts is the one that has its place here.</summary>
    void Adopt(World world)
    {
        foreach (var p in world.Platoons.All)
        {
            if (p.TemplateId != Titans.SquadC || p.Dead || p.Faction >= 0 && p.Faction == world.Player.Faction) continue;
            if (p.SquadId >= 0 ? !world.Characters.TryResolveNext(Member(world, p.SquadId), out int s) || world.Characters.Cold(s) is not { Medical.Dead: false } : p.Stored is { Members.Count: 0 }) continue;
            p.ModTags[Mod] = Mine;
            (_state, _first, _count) = (State.Alive, false, 1);
            _roll = Rng.Mix(world.Seed ^ (ulong)BitConverter.DoubleToInt64Bits(world.GameHours) ^ (ulong)world.Tick << 20 ^ 1);
            _log($"home: the leviathan of squad {p.Id} belongs here from now on");
            return;
        }
    }

    static CharacterId Member(World world, int squad)
    {
        var table = world.Characters;
        if (squad >= 0)
            for (int s = 0; s < table.HighWater; s++)
                if (table.Next[s].Alive && table.Cold(s) is { } cold && cold.SquadId == squad && cold.RecordId == Titans.C) return table.IdOf(s);
        return CharacterId.None;
    }

    static Platoon? Squad(World world) => world.Platoons.FindByTag(Mod, Mine);

    /// <summary>Whether <paramref name="cold"/> is the leviathan that has its place here.</summary>
    bool Here(CharacterCold cold) => _state == State.Alive && !cold.IsPlayer && cold.RecordId == Titans.C && _lives.World is { } world
        && (Squad(world) is { } p && p.SquadId >= 0 ? p.SquadId == cold.SquadId : _lives.By(_key) is { } life && world.Characters.TryResolveNext(life.Id, out int s) && ReferenceEquals(world.Characters.Cold(s), cold));

    /// <summary>The leviathan of this place, if it is in the world and lives.</summary>
    public static CharacterId Titan(World world) =>
        s_worlds.TryGetValue(world, out var s) && s._state == State.Alive && s._lives.By(s._key) is { } life ? life.Id : CharacterId.None;

    /// <summary>Whether Old Marrow has been killed and no other has come yet; null while nobody knows.</summary>
    public static bool? Dead(World world) => s_worlds.TryGetValue(world, out var s) && s._ready ? s._state != State.Alive && s._at != default : null;

    public void SlowWorld(World world)
    {
        if (!_ready) return;
        if (_old) Sweep(world);
        Step(world);
        if (world.Tick % 10 == 0) Show(world);
    }

    void Step(World world)
    {
        switch (_state)
        {
            case State.Alive: Alive(world); break;
            case State.Dead:
                Leave(world);
                if (world.Tick % 10 == 0 && Count(_well) >= Price) Offer(world);
                break;
            case State.Called:
                Leave(world);
                if (world.Tick % 30 == 0) Return(world);
                break;
        }
        if (!_floorLaid && world.ActiveZones is { } zones && zones.Contains(WorldLayout.ZoneOf(Shrine.X, Shrine.Z))) LayFloor(world);
        if (_floorLaid && world.Tick % 30 == 0) Lift(world);
    }

    void Alive(World world)
    {
        if (_lives.By(_key) is not { } life)
        {
            if (Squad(world) is { SquadId: >= 0 } squad)
                foreach (var l in _lives.Here)
                    if (world.Characters.TryResolveNext(l.Id, out int s) && world.Characters.Cold(s)?.SquadId == squad.SquadId)
                    {
                        _key = l.Key.Value;
                        _log($"home: leviathan {_count} is {l.Id}, tick {world.Tick}");
                        return;
                    }
        }
        else if (!life.Id.IsNone && world.Characters.TryResolveNext(life.Id, out int slot) && world.Characters.Cold(slot) is { Medical.Dead: true } cold)
        {
            Fall(world, life.Id, slot, cold);
            return;
        }
        if (world.Tick % 300 != 0) return;
        // It is there or its squad is: else something took it out of the world, and there would never be another.
        _missing = Squad(world) is null && (_lives.By(_key) is not { } l2 || l2.Id.IsNone) ? _missing + 1 : 0;
        if (_missing < 3) return;
        _log($"home: leviathan {_count} is gone without having died, tick {world.Tick}");
        (_missing, _state) = (0, State.Called);
    }

    #endregion

    #region The loot

    /// <summary>What it leaves: made as it dies, nothing of it is in the world before.</summary>
    void Fall(World world, CharacterId id, int slot, CharacterCold cold)
    {
        var hot = world.Characters.Next[slot];
        (_state, _body, _at, _yaw) = (State.Dead, id, OnGround(world, hot.Position), hot.Yaw);
        cold.Inventory?.Items.Clear();
        _remains = Loot(_data, _roll, _log);
        (_remainsFixture, _clear) = (null, 0);
        _log($"home: leviathan {_count} died at {_at}, tick {world.Tick}, loot {Say(_remains)}");
        Show(world);
    }

    static Vector3 OnGround(World world, Vector3 at) => at with { Y = world.Walkability.GroundHeight(at.X, at.Z, at.Y) };

    static float Chance(ulong roll, int n) => Rng.Float(Rng.Mix(roll + 0x9E3779B97F4A7C15UL * (ulong)(n + 1)));

    static T Pick<T>(T[] from, float chance) => from[Math.Min((int)(chance * from.Length), from.Length - 1)];

    /// <summary>The kind of the Meitou that <paramref name="roll"/> gives.</summary>
    public static string MeitouOf(ulong roll) => Pick(Poles, Chance(roll, 0));

    static Inventory Loot(PopulationData data, ulong roll, Action<string> log)
    {
        var heap = Heap();
        int n = 1;
        Weapon(MeitouOf(roll), Meitou);
        for (int i = 0; i < Polearms; i++) Weapon(Pick(Poles, Chance(roll, n++)), Edge());
        for (int i = 0; i < Swords; i++) Weapon(Pick(s_swords, Chance(roll, n++)), Edge());
        for (int i = 0; i < Pearls; i++)
            if (data.Items.Create(Pearl) is not { } pearl || !heap.AddTo("main", pearl)) log("home: a pearl is missing in the loot");
        return heap;

        string Edge()
        {
            float chance = Chance(roll, n++);
            foreach (var (grade, share) in s_edges)
                if ((chance -= share) < 0) return grade;
            return s_edges[^1].Grade;
        }

        void Weapon(string kind, string model)
        {
            if (data.Items.Create(kind) is not { } item || !WeaponGrades.TryResolve(data.Db, model, out var grade) || !WeaponGrades.Apply(item, grade) || !heap.AddTo("main", item))
                log($"home: a weapon is missing in the loot ({kind}, {model})");
        }
    }

    static int Count(Inventory of) => of.Items.Where(i => i.Record == Pearl).Sum(i => i.Quantity);

    static string Say(Inventory of) => $"{Count(of)} pearls, " + string.Join(", ", of.Items.Where(i => i.Type == FcsRecordType.Weapon).GroupBy(i => i.MaterialId).Select(g => $"{g.Count()} of {g.Key.Split('-')[0]}"))
        + (of.Items.FirstOrDefault(i => i.MaterialId == Meitou) is { } m ? $", Meitou {m.Record}" : "");

    /// <summary>The body goes as any body does; its squad would bring it back into the world, so it goes too once nobody is there to see it.</summary>
    void Leave(World world)
    {
        if (!_body.IsNone && !world.Characters.TryResolveNext(_body, out _)) _body = CharacterId.None;
        if (_body.IsNone && world.Tick % 10 == 0) _body = Corpse(world);   // after a load
        if (world.Tick % 30 != 0) return;
        // It may slide a little as it falls.
        if (!_body.IsNone && world.Characters.TryResolveNext(_body, out int s) && Vector2.Distance(new(_at.X, _at.Z), new(world.Characters.Next[s].Position.X, world.Characters.Next[s].Position.Z)) > 10)
            (_at, _yaw, _remainsFixture) = (OnGround(world, world.Characters.Next[s].Position), world.Characters.Next[s].Yaw, null);
        if (Squad(world) is not { } p) return;
        if (p.State == PlatoonState.Unloaded && world.RequestedZones is { } zones && !zones.Contains(WorldLayout.ZoneOf(_at.X, _at.Z))) _population.DespawnPlatoon(world, p.Id);
    }

    /// <summary>Its body: a save brings it back only if somebody of the player's was close, and then without its squad.</summary>
    CharacterId Corpse(World world)
    {
        var table = world.Characters;
        for (int s = 0; s < table.HighWater; s++)
            if (table.Next[s].Alive && table.Cold(s) is { RecordId: Titans.C, IsPlayer: false, Medical.Dead: true } && Vector3.DistanceSquared(table.Next[s].Position, _at) < 1000f * 1000) return table.IdOf(s);
        return CharacterId.None;
    }

    #endregion

    #region The ritual

    void Offer(World world)
    {
        int left = Price;
        foreach (var item in _well.Items.Where(i => i.Record == Pearl).ToArray())
        {
            int take = Math.Min(left, item.Quantity);
            left -= take;
            if ((item.Quantity -= take) <= 0) _well.Items.Remove(item);
            if (left == 0) break;
        }
        (_state, _first, _clear) = (State.Called, false, 0);
        world.Post($"The {Price} pearls in the well are gone. {Titans.Name} comes back to his place once nobody of yours is near it." +
            (_remains.Items.Count > 0 ? " What still lies in his remains will be lost then." : ""));
        _log($"home: {Price} pearls taken, {Count(_well)} left in the well, tick {world.Tick}");
        Show(world);
    }

    /// <summary>The next one lies down at the same place, once nobody can see it appear.</summary>
    void Return(World world)
    {
        if (LifeSystem.Somebody(world, Spot, _first ? First : Area) || !_first && s_seen)
        {
            _clear = 0;
            return;
        }
        if (_clear == 0) _clear = world.Tick;
        if (!_first && world.Tick - _clear < 90) return;
        if (Squad(world) is { } old && !_population.DespawnPlatoon(world, old.Id)) return;
        if (!_first && Corpse(world) is { IsNone: false } corpse) world.Characters.Remove(corpse);
        var at = new Vector2(Spot.X, Spot.Z);
        int home = _data.Sites.OrderBy(s => Vector2.DistanceSquared(new(s.Position.X, s.Position.Z), at)).First().Index;
        int id = _population.SpawnPlatoon(world, _data.WildlifeFaction, Titans.SquadC, home, at, 0, 100);
        if (id < 0)
        {
            if (world.Tick % 3000 == 0) _log($"home: no room for the leviathan, tick {world.Tick}");
            return;
        }
        world.Platoons.Find(id)!.ModTags[Mod] = Mine;
        PopulationSystem.HoldPlatoon(world, id, Mod, true);
        (_state, _first, _key, _body, _clear) = (State.Alive, false, 0, CharacterId.None, 0);
        _roll = Rng.Mix(world.Seed ^ (ulong)BitConverter.DoubleToInt64Bits(world.GameHours) ^ (ulong)world.Tick << 20 ^ (ulong)++_count);
        _remains = Heap();
        _remainsFixture = null;
        _log($"home: leviathan {_count} lies at its place (squad {id}), tick {world.Tick}");
        Show(world);
    }

    void LayFloor(World world)
    {
        Claim(world);   // those that lie there already
        for (int i = 0; i < s_floor.Length; i++)
            if (!world.GroundItems.All.Any(g => g.Slot == Slot(i)) && _data.Items.Create(Pearl) is { } pearl) world.GroundItems.Place(pearl, Shrine + s_floor[i], i * 2, Slot(i), -1);
        _floorLaid = true;
        _log($"home: {s_floor.Length} pearls laid on the shrine's floor, tick {world.Tick}");
    }

    static string Slot(int i) => Mod + ":floor" + i;

    /// <summary>A save does not keep the slots of the three pearls, and without them they would go as soon as their zone does.</summary>
    void Claim(World world)
    {
        for (int i = 0; i < s_floor.Length; i++)
            if (world.GroundItems.All.FirstOrDefault(g => g.Slot is null && g.Item.Record == Pearl && Vector3.DistanceSquared(g.Position, Shrine + s_floor[i]) < 36) is { } g) world.GroundItems.Claim(g.Id, Slot(i), -1);
    }

    /// <summary>After a load a pearl can sink through the floor before the shrine is there: back onto it.</summary>
    static void Lift(World world)
    {
        for (int i = 0; i < s_floor.Length; i++)
        {
            string slot = Slot(i);
            if (world.GroundItems.All.FirstOrDefault(g => g.Slot == slot) is { } g && Vector3.DistanceSquared(g.Position, Shrine + s_floor[i]) > .25f) world.GroundItems.Move(g.Id, Shrine + s_floor[i], g.Rotation);
        }
    }

    #endregion

    #region The well and the remains as containers

    public Fixture? Container(World world, string site) => site switch
    {
        Well => _wellFixture ??= Box(Well, Titans.WellId, Shrine + new Vector3(0, 2, 20), _well),
        Remains when _state != State.Alive && _at != default => _remainsFixture ??= Box(Remains, Titans.RemainsId, Beside(world), _remains),
        _ => null,
    };

    Fixture Box(string key, string record, Vector3 at, Inventory contents) =>
        new() { Id = key, Building = key, Kind = FixtureKind.Container, RecordId = record, Position = at, Owner = _lives.World?.Player.Faction ?? -1, Contents = contents };

    /// <summary>Where one walks to for the remains: beside its shoulder.</summary>
    Vector3 Beside(World world)
    {
        foreach (var (x, z) in (ReadOnlySpan<(float, float)>)[(65, 45), (-65, 45), (0, 125), (70, -20), (-70, -20), (0, -110)])
        {
            var to = Shape.Local(_at, _yaw, x * Titans.Size, z * Titans.Size);
            float y = world.Walkability.GroundHeight(to.X, to.Y, _at.Y);
            if (MathF.Abs(y - _at.Y) < 20 && world.Walkability.IsWalkable(to.X, to.Y, y)) return new(to.X, y, to.Y);
        }
        return _at;
    }

    /// <summary>The remains from anywhere at the body, the well from all round it.</summary>
    public bool Reaches(World world, int slot, string site)
    {
        var at = world.Characters.Next[slot].Position;
        if (site == Well) return MathF.Abs(at.Y - Shrine.Y) < 12 && Vector2.Distance(new(at.X, at.Z), new(Shrine.X, Shrine.Z)) < 26;
        if (site != Remains || _state == State.Alive || MathF.Abs(at.Y - _at.Y) > 25) return false;
        var (from, to) = (Shape.Local(_at, _yaw, 0, -70 * Titans.Size), Shape.Local(_at, _yaw, 0, 80 * Titans.Size));
        var line = to - from;
        var me = new Vector2(at.X, at.Z);
        return Vector2.Distance(me, from + line * Math.Clamp(Vector2.Dot(me - from, line) / line.LengthSquared(), 0, 1)) < 75;
    }

    public string? Refuses(World world, in ContainerSectionAsk ask) => ask.Refusal ?? (ask.Use != StorageUse.Put ? null : ask.Site switch
    {
        Well when ask.Item.Record != Pearl => "The well does not take this.",
        Remains => "Nothing can be put into the remains.",
        _ => null,
    });

    #endregion

    #region Rules of the game

    /// <summary>Nobody fights it while it is off the screen.</summary>
    public OffscreenFightVerdict Judge(World world, Platoon first, Platoon second) =>
        first.TemplateId == Titans.SquadC || second.TemplateId == Titans.SquadC ? OffscreenFightVerdict.Skip : OffscreenFightVerdict.Fight;

    /// <summary>Its body lies as long as there is something in the remains and somebody is about; its squad is never dropped while it lives.</summary>
    public bool Keep(World world, in RemovalAsk ask) => ask.Kind switch
    {
        RemovalKind.CorpseDecayed => _state != State.Alive && ask.Character == _body && _remains.Items.Count > 0,
        RemovalKind.PlatoonDespawned or RemovalKind.PlatoonOrphaned => _state == State.Alive && Squad(world)?.Id == ask.Platoon,
        _ => false,
    };

    /// <summary>Nobody builds where it lies nor at the shrine.</summary>
    public static string? Refuse(PlacementAsk ask) =>
        Vector2.Distance(new(ask.Position.X, ask.Position.Z), new(Spot.X, Spot.Z)) < 350 || Vector2.Distance(new(ask.Position.X, ask.Position.Z), new(Shrine.X, Shrine.Z)) < 120 ? "Nothing can be built here." : null;

    #endregion

    #region The picture

    /// <summary>What the picture needs: whose body the remains are (none: a heap is drawn), and where.</summary>
    sealed record View(bool Loot, CharacterId Body, bool Heap, Vector3 At, float Yaw);

    static volatile View s_view = new(false, CharacterId.None, false, default, 0);

    /// <summary>For other mods: where the well and the remains are on the screen.</summary>
    public static string Pixels() => $"{Text(Shrine + new Vector3(0, 13, 0))} {Text(s_view.At + new Vector3(0, 40, 0))} heap {s_view.Heap} body {s_view.Body} loot {s_view.Loot}";

    /// <summary>Whether the last picture showed the place where it comes back.</summary>
    static volatile bool s_seen;

    void Show(World world)
    {
        bool loot = _state != State.Alive && _remains.Items.Count > 0;
        s_view = new(loot, loot ? _body : CharacterId.None, loot && _body.IsNone && Squad(world) is null, _at, _yaw);
    }

    /// <summary>The remains as a heap of its plates, deep in the sand.</summary>
    static Matrix4x4 HeapAt(View v) => Matrix4x4.CreateScale(Titans.Size) * Matrix4x4.CreateRotationY(v.Yaw) * Matrix4x4.CreateTranslation(v.At - new Vector3(0, HeapDeep * Titans.Size, 0));

    const float HeapDeep = 112;

    public static void Frame(ModFrame frame, ModMeshes meshes)
    {
        s_frame = frame;
        var v = s_view;
        if (v.Heap && Vector3.DistanceSquared(frame.CameraEye, v.At) < 10000f * 10000) meshes.DrawBuilding("remains", Titans.RemainsId, HeapAt(v));
        s_seen = Vector3.DistanceSquared(frame.CameraEye, Spot) < 8000f * 8000 && PointSystem.InSight(frame, Spot);
    }

    static string Text(Vector3 at) => s_frame?.Project(at) is { } p ? $"{p.X:0},{p.Y:0}" : "-";

    static ModFrame? s_frame;

    public static UiWorldObject? Pick(UiPickContext context, ModInterface ui)
    {
        if (context.Purpose != UiPickPurpose.Target || context.Selected.Count == 0) return null;
        if (Vector3.DistanceSquared(context.Origin, Shrine) < 3000f * 3000)
        {
            var foot = Shrine + new Vector3(0, 6, 0);
            if (Shape.Enter(context.Origin, context.Direction, foot, foot + new Vector3(0, 1, 0), 13) is { } t && !context.Obscured(t))
                return new UiWorldObject("well", Titans.WellName, Shrine + new Vector3(0, 8, 0), t) { Quick = () => ui.OpenContainer(Well) };
        }
        var v = s_view;
        if (!v.Loot) return null;
        float? met = null;
        if (v.Heap)
        {
            var (a, b) = (Shape.Local(v.At, v.Yaw, 0, -70 * Titans.Size), Shape.Local(v.At, v.Yaw, 0, 0));
            met = Shape.Enter(context.Origin, context.Direction, new(a.X, v.At.Y, a.Y), new(b.X, v.At.Y, b.Y), 45 * Titans.Size);
        }
        else if (!v.Body.IsNone) met = PointSystem.MeetBody(context, v.Body);
        return met is { } d && !context.Obscured(d) ? new UiWorldObject("remains", Titans.RemainsName, v.At, v.Heap ? d : -1) { Quick = () => ui.OpenContainer(Remains) } : null;
    }

    public static IReadOnlyList<UiMenuVerb> Rows(UiMenuTargetContext menu, ModInterface ui) =>
        menu.Target.Kind != UiMenuTargetKind.ModObject || menu.Target.Record != Mod ? [] : menu.Target.Id switch
        {
            "well" => [new UiMenuVerb("Open", () => ui.OpenContainer(Well))],
            "remains" => [new UiMenuVerb("Search", () => ui.OpenContainer(Remains))],
            _ => [],
        };

    #endregion

    #region The save

    const int Version = 1;

    public void Write(Stream stream)
    {
        using var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, true);
        w.Write(Version);
        w.Write((byte)_state);
        w.Write(_first);
        w.Write(_floorLaid);
        w.Write(_key);
        w.Write(_count);
        w.Write(_roll);
        w.Write(_at.X);
        w.Write(_at.Y);
        w.Write(_at.Z);
        w.Write(_yaw);
        w.Write(ContainerSave.Write(_well) ?? "");
        w.Write(ContainerSave.Write(_remains) ?? "");
    }

    public void Read(Stream stream)
    {
        using var all = new MemoryStream();
        stream.CopyTo(all);
        _saved = all.ToArray();
    }

    bool Load(World world, byte[] data)
    {
        try
        {
            using var r = new BinaryReader(new MemoryStream(data));
            if (r.ReadInt32() is var version && version != Version)
            {
                _log($"home: the save's data is of version {version}, not {Version}: it starts anew");
                return false;
            }
            _state = (State)r.ReadByte();
            _first = r.ReadBoolean();
            _floorLaid = r.ReadBoolean();
            _key = r.ReadUInt64();
            _count = r.ReadInt32();
            _roll = r.ReadUInt64();
            _at = new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
            _yaw = r.ReadSingle();
            if (r.ReadString() is { Length: > 0 } well) ContainerSave.Read(well, _well, _data.Items, _data.FactionIndex);
            if (r.ReadString() is { Length: > 0 } remains) ContainerSave.Read(remains, _remains, _data.Items, _data.FactionIndex);
            _log($"home: {Of()}, tick {world.Tick}");
            return true;
        }
        catch (Exception e) when (e is IOException or ArgumentException or OverflowException)
        {
            _log($"home: the save's data cannot be read ({e.Message}): it starts anew");
            (_state, _first, _key) = (State.Called, true, 0);
            return false;
        }
    }

    #endregion

    #region For other mods

    string Of() => $"leviathan {_count} {_state}, key {_key}, floor {(_floorLaid ? "laid" : "not laid")}, Meitou {MeitouOf(_roll)}, well {Count(_well)}, remains {Say(_remains)} at {_at}";

    public static string Of(World world) => s_worlds.TryGetValue(world, out var s)
        ? $"{s.Of()}, body {s._body}, squads {string.Join(' ', world.Platoons.All.Where(p => p.TemplateId == Titans.SquadC).Select(p => $"{p.Id}:{p.State}:{p.Position.X:0},{p.Position.Y:0}{(p.Dead ? ":dead" : "")}"))}, living {Living(world)}, floor pearls {world.GroundItems.All.Count(g => g.Slot?.StartsWith(Mod) == true)}" : "none";

    static int Living(World world) => Enumerable.Range(0, world.Characters.HighWater).Count(s => world.Characters.Next[s].Alive && world.Characters.Cold(s) is { RecordId: Titans.C, IsPlayer: false, Medical.Dead: false });

    /// <summary>The number of a kill's roll as the mod makes it, for counting the luck.</summary>
    public static string Rolls(ulong seed, int many) => string.Join(' ', Enumerable.Range(1, many).Select(n => MeitouOf(Rng.Mix(seed ^ (ulong)(n * 7919) << 20 ^ (ulong)n))).GroupBy(k => k).OrderBy(g => g.Key).Select(g => $"{g.Key}={g.Count() * 100.0 / many:0.0}%"));

    #endregion

    public void Hash(ref StateHasher hasher)
    {
        hasher.Add((int)_state);
        hasher.Add(_key);
        hasher.Add(_roll);
        hasher.Add(_floorLaid);
        hasher.Add(Count(_well));
        hasher.Add(_remains.Items.Count);
    }
}
