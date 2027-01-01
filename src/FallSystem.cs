using System.Numerics;
using System.Runtime.CompilerServices;
using Meitou.Simulation;
using Meitou.Simulation.Combat;

namespace TitansOfKenshiMeitou;

/// <summary>How a leviathan holds itself: its parts are elsewhere in each.</summary>
public enum Posture : byte { Standing, Lying, Collapsed, Hill }

/// <summary>
/// The falls. When a leg gives out the leviathan stops fighting and moving, lies down (the game's own lying-down clip, slowed to its size), stays down and gets
/// up (the same clip backwards). Each leg brings it down once: after the second it roars as it is up again, after the third it stays down longer, and the
/// fourth it does not get up from.
/// </summary>
public sealed class FallSystem(CombatSystem combat, LifeSystem lives, Action<string> log) : IWorldReady, IStateHashed, ICombatEngageFilter, IBlowReactionFilter
{
    public const string LieDown = "4024-gamedata.base", Asleep = "4023-gamedata.base";
    const string Cap = "TitansOfKenshiMeitou";

    /// <summary>In ticks, 30 a second: lying down, staying down, staying down after the third leg, one breath of the sleep clip, getting up, the roar, a breath of the collapsed one.</summary>
    const int Drop = 90, Down = Balance.Down, LongDown = Balance.LongDown, Breath = 180, Rise = 120, Roar = 138, Gasp = 120;

    static readonly ConditionalWeakTable<World, FallSystem> s_worlds = new();

    /// <summary>One leviathan: the legs that have brought it down, and the fall under way (<see cref="Start"/> <see cref="Titan.Never"/>: its last swing still ends).</summary>
    internal sealed class Titan
    {
        /// <summary>No time. Not 0 or less: a loaded world counts its ticks from 0 again, so that whatever began before the save has a time below that.</summary>
        public const long Never = long.MinValue / 4;

        /// <summary>The leviathan it belongs to.</summary>
        public Life? Life;

        public int Used, Broken;
        public bool Falling;
        public long Start = Never;
        /// <summary>When it was up again after its last fall.</summary>
        public long Rose = -100000;

        /// <summary>Since when it is dying; <see cref="Never"/>: it is not.</summary>
        public long Dying = Never;

        public bool Collapsed => Falling && Broken >= Shape.Legs;
        public int Lies => Broken == 3 ? LongDown : Down;
        public int Whole => Drop + Lies + Rise + (Broken == 2 ? Roar : 0);

        public const int BeforeRoar = Drop + Down + Rise;

        /// <summary>In the ground, or on its way out of it.</summary>
        public bool Covered => Life is { Covered: true };
        /// <summary>A hill, or not on its legs yet.</summary>
        public bool Buried(long tick) => Life is { } l && l.Buried(tick);

        /// <summary>Whole again.</summary>
        public void Clear() => (Used, Broken, Falling, Start, Rose, Dying) = (0, 0, false, Never, -100000, Never);

        public void Write(BinaryWriter writer, long now)
        {
            writer.Write((byte)Used);
            writer.Write((byte)Broken);
            writer.Write(Falling);
            writer.Write(Start == Never ? -1 : now - Start);
            writer.Write(now - Rose);
            writer.Write(Dying == Never ? -1 : now - Dying);
        }

        /// <summary>A fall whose last swing had still to end begins at once: no swing is loaded.</summary>
        public static Titan Read(BinaryReader reader, long now) => new()
        {
            Used = reader.ReadByte(), Broken = reader.ReadByte(), Falling = reader.ReadBoolean(), Start = reader.ReadInt64() is var s && s < 0 ? Never : now - s, Rose = now - reader.ReadInt64(),
            Dying = reader.ReadInt64() is var d && d < 0 ? Never : now - d,
        };
    }

    readonly SortedDictionary<int, (CharacterId Id, Titan Titan)> _titans = [];

    /// <summary>What the player may read of each leviathan: whether its head, chest and stomach are exposed, and which parts it has.</summary>
    static volatile Dictionary<CharacterId, (bool Exposed, bool[] Has)> s_shown = [];

    /// <summary>The name of a part with its state, for the interface; null: that leviathan has no such part.</summary>
    public static string? Label(CharacterId id, int part)
    {
        string name = Titans.Parts[part].Name;
        if (!s_shown.TryGetValue(id, out var shown)) return name;
        return !shown.Has[part] ? null : !Parts.Vital(part) ? name : name + (shown.Exposed ? " (exposed)" : " (protected)");
    }

    void Show(World world)
    {
        var shown = new Dictionary<CharacterId, (bool, bool[])>();
        foreach (var (id, titan) in _titans.Values)
            if (world.Characters.TryResolveNext(id, out int s) && world.Characters.Cold(s)?.Medical is { } body)
                shown[id] = (Exposed(id, titan, world), [.. Enumerable.Range(0, Parts.Count).Select(part => Parts.Index(body, part) >= 0)]);
        s_shown = shown;
    }

    public void Ready(World world, bool fromSave) => s_worlds.AddOrUpdate(world, this);

    public void Inputs(World world, IReadOnlyList<SimCommand> commands)
    {
        foreach (var command in commands.OfType<TitanCommand>())
        {
            if (command.Do == TitanDo.Fall && Find(command.Target) is { } titan && (command.Value > 0 || !titan.Falling))
            {
                for (int leg = 0; leg < Shape.Legs; leg++)
                    if (command.Value > 0 && (command.Value & 1 << leg) != 0 && world.Characters.TryResolveNext(command.Target, out int it) && world.Characters.Cold(it)?.Medical is { } its && Parts.Index(its, leg) is >= 0 and var at)
                    {
                        its.Parts[at].Flesh = MathF.Min(its.Parts[at].Flesh, -10);
                        titan.Used |= 1 << leg;
                    }
                Begin(world, command.Target, titan);
            }
        }
        Take(world);
        foreach (var (id, titan) in _titans.Values)
        {
            if (!world.Characters.TryResolveNext(id, out int s) || world.Characters.Cold(s)?.Medical is not { Dead: false } body) continue;
            bool open = Open(titan, world);
            Guard.Feed(body);
            if (!open) Guard.Keep(body);
            Guard.Watch(body, open);
        }
    }

    /// <summary>
    /// How long it sinks down before it is dead, in ticks. The game's limp body must start from a pose its joints allow, which the poses it fights in on the
    /// ground are not: from those it is thrown about in a single step.
    /// </summary>
    const int Sinking = 20;

    /// <summary>
    /// The death, between the step's poses and the game's limp bodies, so that the limp one starts in the pose it died in. A step later the game would lay it
    /// into a pose of its own first.
    /// </summary>
    public sealed class EndSystem : ITickSystem
    {
        public void SlowWorld(World world)
        {
            if (!s_worlds.TryGetValue(world, out var system)) return;
            foreach (var (id, titan) in system._titans.Values)
            {
                if (!world.Characters.TryResolveNext(id, out int s) || world.Characters.Cold(s)?.Medical is not { Dead: false } body) continue;
                if (titan.Dying == Titan.Never && Open(titan, world) && Guard.Spent(body)) titan.Dying = world.Tick;
                if (titan.Dying != Titan.Never && world.Tick - titan.Dying >= Sinking) body.Kill();
            }
        }
    }

    public void SlowWorld(World world)
    {
        var table = world.Characters;
        Take(world);
        foreach (var (id, titan) in _titans.Values.ToArray())
        {
            if (!table.TryResolveNext(id, out int slot) || table.Cold(slot) is not { Medical: { } body } cold)
            {
                _titans.Remove(id.Slot);
                continue;
            }

            Guard.Watch(body, Open(titan, world));

            if (titan.Life is { Awake: false }) cold.SpeedCaps.Remove(Cap);
            // A save of a build with stronger legs.
            for (int leg = 0; leg < Shape.Legs; leg++)
                if (Parts.Index(body, leg) is >= 0 and var strong && body.Parts[strong] is var its && its.Flesh > its.MaxHp) its.Flesh = its.MaxHp;

            // A leg that brought it down stays broken until it has healed altogether (LifeSystem.Bury); the game would heal it in a minute, or as it is loaded, and
            // its bruises alone let it show a little above nothing.
            for (int leg = 0; leg < Shape.Legs; leg++)
                if ((titan.Used & 1 << leg) != 0 && Parts.Index(body, leg) is >= 0 and var at && body.Parts[at] is var broken) broken.Flesh = MathF.Min(broken.Flesh, -1);

            for (int leg = 0; leg < Shape.Legs; leg++)
                if (Held(world, titan, leg) && Parts.Index(body, leg) is >= 0 and var held) Guard.Hold(body.Parts[held]);

            if (titan.Dying != Titan.Never) continue;
            if (titan.Falling) Step(world, id, titan, cold);
            else if (!titan.Covered && !body.Incapacitated && !BodySystem.InTheAir(world, id))   // one that is in the air lands first
            {
                for (int leg = 0; leg < Shape.Legs; leg++)
                {
                    if ((titan.Used & 1 << leg) != 0) continue;
                    if (Parts.Index(body, leg) is not (>= 0 and var part) || !body.Parts[part].IsDown) continue;
                    titan.Used |= 1 << leg;
                    Begin(world, id, titan);
                    cold.SpeedCaps.Set(Cap, 0);
                    break;
                }
            }
        }
        if (world.Tick % 5 == 0) Show(world);
    }

    /// <summary>Takes over the leviathans that came into the world.</summary>
    void Take(World world)
    {
        foreach (var life in lives.Here)
        {
            if (Find(life.Id) is { } known && ReferenceEquals(known, life.Falls)) continue;
            life.Falls.Life = life;
            _titans[life.Id.Slot] = (life.Id, life.Falls);
            if (world.Characters.Cold(life.Id.Slot)?.Medical is not { } body) continue;
            Guard.Watch(body, false);
            Missing(body);
        }
    }

    /// <summary>Takes its own hold off a body.</summary>
    internal static void Free(CharacterCold cold) => cold.SpeedCaps.Remove(Cap);

    /// <summary>The parts it has none of: one line with every part it has, one word to the player. The orders on them are not offered.</summary>
    void Missing(Meitou.Simulation.Bodies.MedicalState body)
    {
        var gone = Enumerable.Range(0, Parts.Count).Where(part => Parts.Index(body, part) < 0).ToArray();
        if (gone.Length == 0) return;
        string names = string.Join(", ", gone.Select(part => Titans.Parts[part].Name));
        log($"no {names} found on the leviathan; its parts: {Parts.Describe(body)}");
        Patches.Tell($"{Titans.Name} has no {names} the mod can find, so that cannot be ordered. Another mod may have changed its body.");
    }

    void Begin(World world, CharacterId id, Titan titan)
    {
        titan.Falling = true;
        titan.Start = Titan.Never;
        titan.Broken = BitOperations.PopCount((uint)titan.Used);
        if (titan.Life is { State: Phase.Roaring } life) (life.State, life.Since) = (Phase.Awake, world.Tick);
        world.Defer(new StopCommand([id]) { Tick = world.Tick + 1 });
    }

    void Step(World world, CharacterId id, Titan titan, CharacterCold cold)
    {
        cold.SpeedCaps.Set(Cap, 0);   // a cap does nothing in a fight, so the fight is ended too, and Allows keeps it ended
        if (titan.Start == Titan.Never)
        {
            if (combat.ModMoveBlockOf(world, id) == ModMoveBlock.None) titan.Start = world.Tick;
            return;
        }

        if (titan.Collapsed || world.Tick - titan.Start < titan.Whole) return;
        titan.Falling = false;
        titan.Rose = world.Tick;
        cold.SpeedCaps.Remove(Cap);
    }

    /// <summary>
    /// Whether that leg cannot break now: from one fall until a minute after it is up again every hit on the other legs counts, but none gives out. So two falls
    /// never come right after each other.
    /// </summary>
    public static bool Held(World world, CharacterId id, int leg) => s_worlds.TryGetValue(world, out var system) && system.Find(id) is { } t && system.Held(world, t, leg);

    bool Held(World world, Titan t, int leg) =>
        leg is >= 0 and < Shape.Legs && t.Covered || leg is >= 0 and < Shape.Legs && t.Used != 0 && (t.Used & 1 << leg) == 0 && (t.Falling || world.Tick - t.Rose < Balance.LegsHold);

    /// <summary>When it was up again after its last fall; long ago when it never fell.</summary>
    public static long Rose(World world, CharacterId id) => Find(world, id)?.Rose ?? -100000;

    Titan? Find(CharacterId id) => _titans.TryGetValue(id.Slot, out var t) && t.Id == id ? t.Titan : null;

    static Titan? Find(World world, CharacterId id) => s_worlds.TryGetValue(world, out var system) ? system.Find(id) : null;

    /// <summary>A leviathan that is down or in the ground starts no fight, and a hill is attacked by nobody but the player's people, and by them only on an order.</summary>
    public bool Allows(World world, in EngageAsk ask)
    {
        if (Find(ask.Attacker) is { } own && (own.Falling || own.Life is { Awake: false })) return false;
        return Find(ask.Target)?.Life is not { Awake: false } life || (ask.Picked || life.State != Phase.Hill) && world.Characters.Cold(ask.Attacker.Slot) is { IsPlayer: true };
    }

    /// <summary>Hits do not stagger it while it is down (a stagger would cut the clip).</summary>
    public BlowReactionKind Reaction(World world, in BlowReactionAsk ask) => Find(ask.Victim) is { } t && (t.Falling || t.Life is { Awake: false }) ? BlowReactionKind.None : ask.Kind;

    /// <summary>The clip of a leviathan that is falling, down or getting up; asked on any thread, from state the last tick left.</summary>
    public static CombatMove? Move(World world, CharacterId id, long tick)
    {
        if (Find(world, id) is not { } titan) return null;
        if (titan is not { Falling: true, Start: not Titan.Never }) return titan.Falling || titan.Life is not { Awake: false } life ? null : LifeSystem.Move(life, tick);
        if (titan.Dying != Titan.Never) return CombatMove.Clip(Asleep, 0);
        long t = tick - titan.Start;
        if (titan.Collapsed)
            return t < Drop ? CombatMove.Clip(Titans.Clip(Titans.DownFall), t / (float)Drop)
                : BodySystem.Ground(world, id, tick) ?? CombatMove.Clip(Titans.Clip(Titans.DownIdle), (t - Drop) % Gasp / (float)Gasp);
        if (t < Drop) return CombatMove.Clip(LieDown, t / (float)Drop);
        t -= Drop;
        if (t < titan.Lies) return CombatMove.Clip(Asleep, t % Breath / (float)Breath);
        t -= titan.Lies;
        return t < Rise ? CombatMove.Clip(LieDown, 1 - t / (float)Rise) : CombatMove.Clip(Titans.Clip(Titans.Rage), Math.Clamp((t - Rise) / (float)Roar, 0, 1));
    }

    /// <summary>Whether <paramref name="id"/> is falling, down, getting up or roaring, or down for good.</summary>
    public static bool Falling(World world, CharacterId id) => Find(world, id) is { Falling: true };

    /// <summary>Whether it cannot fight: <see cref="Falling"/>, in the ground, coming out of it or roaring after that.</summary>
    public static bool Busy(World world, CharacterId id) => Find(world, id) is { } t && (t.Falling || t.Life is { Awake: false });

    /// <summary>Whether it lies in the ground or comes out of it, all of it protected.</summary>
    public static bool Covered(World world, CharacterId id) => Find(world, id) is { Covered: true };

    /// <summary>A hit on it by one of the player's people wakes it.</summary>
    internal static void Rouse(World world, CharacterId id)
    {
        if (Find(world, id)?.Life is { State: Phase.Hill } life) life.Hit = true;
    }

    /// <summary>Whether the second leg has brought it down and it does not roar yet.</summary>
    public static bool BeforeRoar(World world, CharacterId id) =>
        Find(world, id) is { Falling: true, Broken: 2 } t && (t.Start == Titan.Never || world.Tick - t.Start < Titan.BeforeRoar);

    /// <summary>How many legs have brought it down.</summary>
    public static int Broken(World world, CharacterId id) => Find(world, id) is { } t ? BitOperations.PopCount((uint)t.Used) : 0;

    /// <summary>Since when it lies for good, awake; <see cref="Titan.Never"/>: it does not.</summary>
    public static long Grounded(World world, CharacterId id) => Find(world, id) is { Collapsed: true, Start: not Titan.Never, Dying: Titan.Never } t && world.Tick - t.Start >= Drop && !Out(world, id) ? t.Start + Drop : Titan.Never;

    /// <summary>Whether it is knocked out, which lays it down too.</summary>
    static bool Out(World world, CharacterId id) => world.Characters.TryResolveNext(id, out int s) && world.Characters.Cold(s)?.Medical is { Incapacitated: true };

    /// <summary>
    /// On its way down or lying its head, chest and belly are in reach; not once it gets up.
    /// </summary>
    public static Posture PostureOf(World world, CharacterId id)
    {
        if (Out(world, id)) return Posture.Lying;
        if (Find(world, id) is not { } t) return Posture.Standing;
        if (t.Buried(world.Tick)) return Posture.Hill;
        if (!t.Falling) return Posture.Standing;
        return t.Collapsed ? Posture.Collapsed : t.Start == Titan.Never || world.Tick - t.Start < Drop + t.Lies ? Posture.Lying : Posture.Standing;
    }

    public static bool Low(World world, CharacterId id) => PostureOf(world, id) != Posture.Standing;

    /// <summary>Whether its head, once <see cref="Low"/>, is down far enough to be struck.</summary>
    public static bool Struck(World world, CharacterId id) => Out(world, id) || Find(world, id) is { } h && h.Buried(world.Tick) || Find(world, id) is { Falling: true, Start: not Titan.Never } t && world.Tick - t.Start > (t.Collapsed ? Drop / 3 : Drop * 4 / 5);

    /// <summary>Whether its head, chest and stomach take full harm: from the moment it falls until it stands on its legs again.</summary>
    public static bool Exposed(World world, CharacterId id) => s_worlds.TryGetValue(world, out var system) && system.Find(id) is { } t ? system.Exposed(id, t, world) : Out(world, id);

    bool Exposed(CharacterId id, Titan t, World world) => Out(world, id) || Open(t, world);

    static bool Open(Titan t, World world) => t.Dying != Titan.Never || t is { Falling: true, Start: not Titan.Never } && (t.Collapsed || world.Tick - t.Start < Drop + t.Lies + Rise);

    public void Hash(ref StateHasher hasher)
    {
        foreach (var (id, titan) in _titans.Values)
        {
            hasher.Add(id);
            hasher.Add(titan.Used);
            hasher.Add(titan.Broken);
            hasher.Add(titan.Falling);
            hasher.Add(titan.Start);
            hasher.Add(titan.Rose);
            hasher.Add(titan.Dying);
        }
    }
}
