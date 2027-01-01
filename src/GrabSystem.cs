using System.Reflection;
using System.Globalization;
using Meitou.Data.Gameplay;
using System.Numerics;
using System.Runtime.CompilerServices;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Gameplay.Combat;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Carriers;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Movement;

namespace TitansOfKenshiMeitou;

/// <summary>
/// The grab: whom the leviathan holds in its mouth, the throw, the landing. When and at whom it bites is the body's (<see cref="BodySystem"/>). The one it holds
/// is only drawn in the mouth; for the game he stays on the ground under it, so that a save at any moment, or a mod that is gone, leaves him where he can walk.
/// </summary>
public sealed class GrabSystem(AimSystem aims, GameConstants constants, BodyOptions options, CombatConstants fight, Action<string> log) : IWorldReady, IModSaveData, IStateHashed, ICombatEngageFilter
{
    /// <summary>In ticks into the clip: the jaws reach out for somebody, have closed round him, let him go.</summary>
    public const int Bite = 47, Shut = 57, Free = 132;

    /// <summary>In ticks: how long he still flies as he was drawn, from the swing of the head into the throw, before he goes limp.</summary>
    const int Glide = 6;

    /// <summary>In world units: how far before its middle and beside it somebody may stand whom it bites at, and how near that place somebody still is caught.</summary>
    public const float From = 178, To = 280, Beside = 40, Caught = 25;

    /// <summary>In world units: the length of the throw, how far its way must be free, and how much higher or lower it may end.</summary>
    const float Thrown = 150, Clear = 200, Level = 40;

    /// <summary>The speed of the throw, along the ground and up, in world units a second; how long the one thrown is out, and one who only drops, in seconds.</summary>
    const float Speed = 135, Lift = -12, Out = 4, Dropped = 2;

    /// <summary>In world units: from a person's feet to where the jaws hold; and up to how high one who is let go simply stands.</summary>
    const float Chest = 12.5f, Low = 14;

    /// <summary>A movement of the game's own: arms and legs beat as in the water.</summary>
    const string Struggle = "swim idle";

    static readonly CharacterHold s_hold = Seat(new(CarrierId.Of("TitansOfKenshiMeitou", 1)));

    /// <summary>
    /// Held as if in a seat: a broken arm or leg does not dangle on its own then. Its bodies would lie on the ground under him, and pull him down from the mouth
    /// as he is thrown. The game keeps that switch to itself; a version without it only throws those with a broken limb less far.
    /// </summary>
    static CharacterHold Seat(CharacterHold hold)
    {
        try { typeof(CharacterHold).GetProperty("Seated", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.SetValue(hold, true); }
        catch (Exception e) when (e is ArgumentException or MemberAccessException or TargetInvocationException) { }
        return hold;
    }

    static readonly ConditionalWeakTable<World, GrabSystem> s_worlds = new();

    /// <summary>Whether <paramref name="who"/> hangs in a mouth.</summary>
    public static bool Held(CharacterCold who) => ReferenceEquals(who.ModHold, s_hold);

    #region The mouth

    /// <summary>The middle of the jaws at each tick of the two clips, then the middle of their tips; in the model's units, as the files have it.</summary>
    static readonly Vector3[][] s_mouth = Read();

    static Vector3[][] Read()
    {
        using var file = new StreamReader(typeof(GrabSystem).Assembly.GetManifestResourceStream("mouth.txt") ?? throw new InvalidOperationException("mouth.txt is missing"));
        return [.. file.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Split(' ')[1..].Select(p => p.Split(',').Select(v => float.Parse(v, CultureInfo.InvariantCulture)).ToArray())
            .Select(v => new Vector3(v[0], v[1], v[2])).ToArray())];
    }

    /// <summary>
    /// Where it holds him: as the jaws close he is between them, and by the time the head is up he has slipped to their tips, or nothing of him would be seen.
    /// </summary>
    static Vector3 Mouth(bool left, long t)
    {
        int n = (int)Math.Clamp(t, 0, s_mouth[0].Length - 1);
        var (middle, tips) = (s_mouth[left ? 0 : 1][n], s_mouth[left ? 2 : 3][n]);
        return Vector3.Lerp(middle, tips + (tips - middle) * Past, Eased(Math.Clamp((t - Shut) / 20f, 0, 1)));
    }

    /// <summary>How far before the tips his chest is, in half lengths of the jaws.</summary>
    const float Past = 1.05f;

    static Vector3 Turn(Vector3 local, float yaw)
    {
        var p = Shape.Turned(yaw, local.X, local.Z);
        return new(p.X, local.Y, p.Y);
    }

    #endregion

    /// <summary>Somebody in a mouth: since the tick of the bite; where he stood and how he looked then; where he is drawn.</summary>
    sealed class Grip
    {
        public required CharacterId Who, Titan;
        public required LastingId Key;
        public required bool Left;
        /// <summary>When the clip began.</summary>
        public required long Start;
        public required Vector3 Stood;
        public required float Yaw;
        public Vector3 At;
        public float Face;
        public (CharacterId Target, int Part)? Order;
        /// <summary>His way in the last tick, and the throw he goes over into once it is chosen.</summary>
        public Vector3 Way;
        public Vector3? Thrown;
    }

    /// <summary>Somebody thrown: until he has landed, is up again and has his order back.</summary>
    sealed class Flight
    {
        public CharacterId Who;
        public required LastingId Key;
        public required long Start;
        public bool Landed, Threw;
        public long Stands;
        public float Moved;
        public LastingId Target;
        public int Part;
        public Vector3 From;
    }

    readonly SortedDictionary<int, Grip> _grips = [];
    readonly SortedDictionary<ulong, Flight> _flights = [];
    long _beat;
    World? _world;

    /// <summary>What its damage is multiplied by, from the body.</summary>
    internal float Harm = 1;

    #region The bite

    /// <summary>Whether it can take this one: on his feet, a person, and nobody else's just now.</summary>
    public static bool Takes(World world, int s) => world.Characters.Next[s].Alive && world.Characters.Cold(s) is
    { ModHold: null, InSomething: HeldState.None, Gunning: null, Aboard: null, IsImprisoned: false, Medical: { Dead: false, Incapacitated: false }, Fighter.IsAnimal: false } cold
        && cold.CarriedBy.IsNone && cold.Carrying.IsNone && !Titans.Is(cold.RecordId) && !CharacterFacts.GettingUp(cold, world.Tick);

    /// <summary>
    /// The side to throw to and the way (an angle from straight ahead, to its left): of the ways that are free and end on level ground the one with the fewest
    /// people in it; null: none is.
    /// </summary>
    internal static (bool Left, float Way)? Plan(World world, Vector3 at, float yaw, float size, IEnumerable<Vector3> others, bool? side = null)
    {
        (bool, float)? best = null;
        int least = int.MaxValue;
        var people = others.Select(p => new Vector2(p.X, p.Z)).ToArray();
        foreach (float degrees in (ReadOnlySpan<float>)[50, 30, 70, 90, 12])
            foreach (bool left in (ReadOnlySpan<bool>)[true, false])
            {
                if (side is { } only && only != left) continue;
                float way = degrees * MathF.PI / 180 * (left ? 1 : -1);
                var from = at + Turn(Mouth(left, Free) * size, yaw);
                var f = Shape.Forward(yaw + way);
                if (Ground(world, from, at.Y) is not { } start || MathF.Abs(start.Y - at.Y) > Level) continue;
                if (Ground(world, from + new Vector3(f.X, 0, f.Y) * Thrown, start.Y) is not { } end || MathF.Abs(end.Y - start.Y) > Level || Ground(world, from + new Vector3(f.X, 0, f.Y) * Clear, end.Y) is not { } past
                    || MathF.Abs(past.Y - start.Y) > Level || !world.Walkability.LineOfSight(start, end) || !world.Walkability.LineOfSight(end, past)) continue;
                int n = people.Count(p => { var d = p - new Vector2(from.X, from.Z); float along = Math.Clamp(Vector2.Dot(d, f), 0, Clear); return (d - f * along).Length() < 60; });
                if (n < least) (best, least) = ((left, way), n);
            }
        return best;
    }

    static Vector3? Ground(World world, Vector3 at, float near)
    {
        float y = world.Walkability.GroundHeight(at.X, at.Z, near);
        return world.Walkability.IsWalkable(at.X, at.Z, y) && y > Meitou.Data.World.WorldWater.Height - 5 ? new Vector3(at.X, y, at.Z) : null;
    }

    /// <summary>The jaws close: whoever is nearest to the place they went for is held; null: nobody is there.</summary>
    internal LastingId? Close(World world, CharacterId titan, bool left, long start, Vector2 place, LastingId last)
    {
        var table = world.Characters;
        int best = -1;
        float near = Caught;
        float y = table.Next[titan.Slot].Position.Y;
        for (int s = 0; s < table.HighWater; s++)
        {
            if (!Takes(world, s) || MathF.Abs(table.Next[s].Position.Y - y) > Level) continue;
            float d = Vector2.Distance(place, new(table.Next[s].Position.X, table.Next[s].Position.Z));
            if (d < near && world.LastingIds.GetOrGive(table.IdOf(s)) != last) (best, near) = (s, d);
        }
        if (best < 0) return null;
        var who = table.IdOf(best);
        var key = world.LastingIds.GetOrGive(who);
        var hot = table.Next[best];
        (CharacterId, int)? order = null;
        foreach (var (by, target, part) in aims.Orders)
            if (by == who) order = (target, part);
        CharacterPlacement.Place(world, [who], hot.Position);   // ends his fight and what else he was doing
        _grips[best] = new Grip { Who = who, Titan = titan, Key = key, Left = left, Start = start, Stood = hot.Position, Yaw = hot.Yaw, At = hot.Position, Face = hot.Yaw, Order = order };
        _flights.Remove(key.Value);
        table.Cold(best)!.ModHold = s_hold;
        return key;
    }

    #endregion

    #region Holding

    public void Inputs(World world, IReadOnlyList<SimCommand> commands)
    {
        _beat = world.Tick;
        foreach (var grip in _grips.Values.ToArray())
            if (!Check(world, grip)) continue;
            else if (world.Tick - grip.Start is var t && t < Free) Carry(world, grip);
            else if (t < Free + Glide) Swing(world, grip, t);
            else Throw(world, grip);
        foreach (var flight in _flights.Values.ToArray()) Follow(world, flight);
    }

    /// <summary>Whether it still holds him: if anything has come between, he is let go at once.</summary>
    bool Check(World world, Grip grip)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(grip.Who, out int s) || table.Cold(s) is not { Medical: { } body } cold || !Held(cold))
        {
            _grips.Remove(grip.Who.Slot);
            return false;
        }
        string? why = body.Dead ? "dead" : body.Incapacitated ? "knocked out" : !cold.CarriedBy.IsNone ? "carried" : !table.TryResolveNext(grip.Titan, out int t) || table.Cold(t) is not { Medical: { Dead: false, Incapacitated: false } } ? "the leviathan is gone"
            : FallSystem.Busy(world, grip.Titan) ? "it falls" : BodySystem.AttackOf(world, grip.Titan).Start != grip.Start ? "it stopped" : null;
        if (why is null) return true;
        Drop(world, grip, s, cold, body, why);
        return false;
    }

    /// <summary>Checks once more, and before the game's limp bodies are made, so that whoever is let go falls from where he was drawn.</summary>
    public sealed class EarlySystem : ITickSystem
    {
        public void SlowWorld(World world)
        {
            if (!s_worlds.TryGetValue(world, out var system)) return;
            foreach (var grip in system._grips.Values.ToArray()) system.Check(world, grip);
        }
    }

    public void SlowWorld(World world)
    {
        foreach (var grip in _grips.Values.ToArray()) Check(world, grip);
    }

    /// <summary>A tick in the mouth.</summary>
    static void Carry(World world, Grip grip)
    {
        var table = world.Characters;
        ref var hot = ref table.Next[grip.Who.Slot];
        var cold = table.Cold(grip.Who.Slot)!;
        var titan = table.Next[grip.Titan.Slot];
        float size = Shape.Size(table.Cold(grip.Titan.Slot)!);
        long t = world.Tick - grip.Start;
        var mouth = titan.Position + Turn(Mouth(grip.Left, t) * size, titan.Yaw);

        // His legs lag behind the head's way; he hangs straight again when it lets go.
        var way = Turn((Mouth(grip.Left, t + 2) - Mouth(grip.Left, t - 2)) * (size / 4), titan.Yaw) with { Y = 0 };
        float fast = way.Length(), lean = MathF.Min(0.8f, fast * 0.05f) * Math.Clamp((t - Shut) / 8f, 0, 1) * Math.Clamp((Free - t) / 6f, 0, 1);
        float drawn = Eased(Math.Clamp((t - Bite + 1) / (float)(Shut - Bite), 0, 1));
        grip.Face = grip.Yaw + MathF.IEEERemainder(titan.Yaw + MathF.PI - grip.Yaw, MathF.Tau) * drawn;
        var turned = Quaternion.CreateFromAxisAngle(Vector3.UnitY, grip.Face);
        if (fast > 0.1f && lean > 0) turned = Quaternion.CreateFromAxisAngle(Vector3.Normalize(Vector3.Cross(Vector3.UnitY, way)), lean) * turned;
        var before = grip.At;
        grip.At = Vector3.Lerp(grip.Stood, mouth - Vector3.Transform(new Vector3(0, Chest, 0), turned), drawn);
        grip.Way = grip.At - before;
        Draw(world, grip, ref hot, cold, turned, titan.Position.Y);
    }

    /// <summary>Draws him in the air, and has him stand on the ground under it.</summary>
    static void Draw(World world, Grip grip, ref CharacterHot hot, CharacterCold cold, Quaternion turned, float level)
    {
        cold.ModHold = s_hold;
        cold.ModClip = new ModClip(Struggle, world.Tick) { Start = grip.Start + Bite, Rate = 1, Drawn = new ModClipPose(grip.At, turned) };
        hot.Yaw = grip.Face;
        if (Ground(world, grip.At, level) is { } under && MathF.Abs(under.Y - level) < Level) hot.Position = under;
    }

    /// <summary>A tick between the mouth and the free flight: his way goes over from the head's into the throw's.</summary>
    void Swing(World world, Grip grip, long t)
    {
        var (table, s) = (world.Characters, grip.Who.Slot);
        var titan = table.Next[grip.Titan.Slot];
        if (grip.Thrown is null)
        {
            var others = Enumerable.Range(0, table.HighWater).Where(o => o != s && o != grip.Titan.Slot && table.Next[o].Alive && Vector3.DistanceSquared(table.Next[o].Position, titan.Position) < 600 * 600).Select(o => table.Next[o].Position);
            if (Plan(world, titan.Position, titan.Yaw, Shape.Size(table.Cold(grip.Titan.Slot)!), others, grip.Left) is not { } plan)
            {
                Drop(world, grip, s, table.Cold(s)!, table.Cold(s)!.Medical!, "no way to throw is free any more");
                return;
            }
            var f = Shape.Forward(titan.Yaw + plan.Way);
            grip.Thrown = new Vector3(f.X * Speed, Lift, f.Y * Speed);
            Patches.Detail($"GRAB throws {table.Cold(s)!.Name} at tick {world.Tick} from {grip.At:0} to {plan.Way * 180 / MathF.PI:0} degrees; {string.Join('/', table.Cold(s)!.Medical!.Parts.Select(p => p.IsDown ? "down" : "ok"))}, crawls {table.Cold(s)!.Medical!.Prone}");
        }
        float u = (t - Free + 1) / (float)Glide;
        grip.Way = Vector3.Lerp(grip.Way, grip.Thrown.Value / 30, u);
        grip.At += grip.Way;
        Draw(world, grip, ref table.Next[s], table.Cold(s)!, Quaternion.CreateFromAxisAngle(Vector3.UnitY, grip.Face), titan.Position.Y);
    }

    static float Eased(float u) => u * u * (3 - 2 * u);

    /// <summary>The end of the hold: he goes limp where he is drawn, and flies <paramref name="speed"/>.</summary>
    static void Limp(World world, Grip grip, MedicalState body, CharacterCold cold, float seconds, Vector3? speed)
    {
        ref var hot = ref world.Characters.Next[grip.Who.Slot];
        cold.ModHold = null;
        cold.ModClip = new ModClip(Struggle, world.Tick) { Start = grip.Start + Bite, Rate = 1 };
        (hot.Position, hot.Yaw, hot.Velocity) = (grip.At, grip.Face, Vector3.Zero);
        if (!body.Dead && !body.Incapacitated)
        {
            TaskStart.Stand(world.Characters, grip.Who.Slot);
            body.KnockOut(seconds);
        }
        if (speed is { } launch) cold.Launch = launch;
    }

    void Throw(World world, Grip grip)
    {
        _grips.Remove(grip.Who.Slot);
        var cold = world.Characters.Cold(grip.Who.Slot)!;
        Limp(world, grip, cold.Medical!, cold, Out, grip.Thrown);
        Fly(world, grip, true);
    }

    /// <summary>Lets him go without a throw.</summary>
    void Drop(World world, Grip grip, int s, CharacterCold cold, MedicalState body, string why)
    {
        _grips.Remove(grip.Who.Slot);
        var hot = world.Characters.Next[s];
        bool high = grip.At.Y - world.Walkability.GroundHeight(grip.At.X, grip.At.Z, hot.Position.Y) > Low;
        if (high) Limp(world, grip, body, cold, Dropped, null);
        else (cold.ModHold, cold.ModClip) = (null, null);
        Fly(world, grip, high);
        Patches.Detail($"GRAB lets {grip.Who} go at tick {world.Tick}, {world.Tick - grip.Start} into it, {grip.At.Y - hot.Position.Y:0} up: {why}");
        if (high && _flights.TryGetValue(grip.Key.Value, out var flight)) flight.Threw = false;
    }

    void Fly(World world, Grip grip, bool falls) => _flights[grip.Key.Value] = new Flight
    {
        Who = grip.Who, Key = grip.Key, Start = world.Tick, Landed = !falls, Threw = true, From = grip.At, Part = grip.Order?.Part ?? 0,
        Target = grip.Order is { } order && world.Characters.TryResolveNext(order.Target, out _) ? world.LastingIds.GetOrGive(order.Target) : default,
    };

    /// <summary>If this system has stopped, nobody stays in a mouth: another system of the mod asks for it.</summary>
    internal static void Loose(World world, Action<string> log)
    {
        if (!s_worlds.TryGetValue(world, out var system) || system._grips.Count == 0 || world.Tick - system._beat < 3) return;
        foreach (var grip in system._grips.Values)
            if (world.Characters.TryResolveNext(grip.Who, out int s) && world.Characters.Cold(s) is { } cold && Held(cold)) (cold.ModHold, cold.ModClip) = (null, null);
        system._grips.Clear();
        log("GRAB lets everybody go: the mod's own step has stopped");
    }

    #endregion

    #region The landing

    /// <summary>Until he has hit the ground, is up again and back at what he was told to do.</summary>
    void Follow(World world, Flight flight)
    {
        var table = world.Characters;
        long t = world.Tick - flight.Start;
        if (flight.Who.IsNone) flight.Who = world.LastingIds.Find(flight.Key);
        if (!table.TryResolveNext(flight.Who, out int s) || table.Cold(s) is not { Medical: { Dead: false } body } cold)
        {
            if (!flight.Who.IsNone || t > 900) _flights.Remove(flight.Key.Value);
            return;
        }
        ref var hot = ref table.Next[s];
        if (!flight.Landed)
        {
            float high = hot.Position.Y - world.Walkability.GroundHeight(hot.Position.X, hot.Position.Z, hot.Position.Y);
            if ((t < 6 || high > 9) && t < 150) return;
            flight.Landed = true;
            Hurt(world, flight.Who, cold, body, flight.Threw ? Balance.Throw : Balance.Drop);
            Patches.Detail($"GRAB {cold.Name} lands at tick {world.Tick} after {t}, {Vector2.Distance(new(hot.Position.X, hot.Position.Z), new(flight.From.X, flight.From.Z)):0} off, parts {string.Join('/', body.Parts.Select(p => $"{p.Flesh - p.Stun:0}"))} out {body.Incapacitated}");
            return;
        }
        if (!cold.CarriedBy.IsNone || cold.InSomething != HeldState.None || t > 1200)
        {
            _flights.Remove(flight.Key.Value);
            return;
        }
        // With nobody of his still on his feet he would lie on, playing dead, until told to get up. In a one-on-one he is up as soon as after any other fall.
        if (body.PlayingDead || Alone.On && body.Unconscious && t >= KnockSystem.Lies && body.WakesWithin(KnockSystem.Out))
        {
            body.WakeUp();
            return;   // the game notices in its own step that he woke, and holds him then until he stands
        }
        if (body.Incapacitated) return;
        if (CharacterFacts.GettingUp(cold, world.Tick))
        {
            if (Alone.On) KnockSystem.Hurry(world, ref flight.Stands, ref flight.Moved, cold);
            return;
        }
        _flights.Remove(flight.Key.Value);
        KnockSystem.Stood(world, flight.Who);
        bool walks = world.Walkability.IsWalkable(hot.Position.X, hot.Position.Z, hot.Position.Y);
        Patches.Detail($"GRAB {cold.Name} is up at tick {world.Tick} at {hot.Position:0}{(walks ? "" : ", where nobody can walk")}");
        if (!walks && CharacterPlacement.WalkableNear(world, new(hot.Position.X, hot.Position.Z), flight.Key.Value) is { } near)
            table.Place(s, new Vector3(near.X, world.Walkability.GroundHeight(near.X, near.Y, hot.Position.Y), near.Y), hot.Yaw);
        // Back to his order, if nobody has told him anything else.
        if (!flight.Target.IsNone && cold.IsPlayer && hot.Task == (byte)CharacterTask.Idle && world.LastingIds.Find(flight.Target) is { IsNone: false } target)
            world.Defer(new TitanCommand(TitanDo.Attack, [flight.Who], target, flight.Part) { Tick = world.Tick + 1 });
    }

    /// <summary>The same blow on every part of the body. It takes no limb and kills nobody.</summary>
    void Hurt(World world, CharacterId who, CharacterCold cold, MedicalState body, (float Blunt, float Cut) blow)
    {
        if (cold.Race is not { } race) return;
        float tough = cold.Stats?.ScaledToughness ?? 0, by = Harm * (1 - HitResolver.ToughnessResistance(tough, fight));
        var ctx = new MedicalContext(constants, options, race) { Toughness = tough, Strength = cold.Stats?.Strength ?? 50, HasStats = cold.Stats is not null, Seed = world.Seed, CharacterKey = Rng.Key(who) };
        bool was = body.Incapacitated;
        for (int i = 0; i < body.Parts.Count; i++)
        {
            var part = body.Parts[i];
            if (!AimSystem.CanBeHit(body, i)) continue;
            // What is left until the part would be lost.
            float left = MathF.Max(0, MathF.Min(part.Flesh, part.Flesh - part.Stun) + part.MaxHp - 5), all = (blow.Blunt + blow.Cut) * by, share = all > left ? left / all : 1;
            body.ApplyHit(i, new HitDamage(blow.Cut * by * share, blow.Blunt * by * share, 0), ctx);
        }
        if (body.Incapacitated && !was) TaskStart.Stand(world.Characters, who.Slot);
    }

    #endregion

    /// <summary>Nobody fights from a mouth, or anybody in one.</summary>
    public bool Allows(World world, in EngageAsk ask) => _grips.Count == 0 || !In(ask.Attacker) && !In(ask.Target);

    bool In(CharacterId id) => _grips.TryGetValue(id.Slot, out var g) && g.Who == id;

    /// <summary>Whether this step of the mod still runs.</summary>
    internal bool Runs(World world) => world.Tick - _beat < 3;

    /// <summary>Whether he was thrown and is not up again yet.</summary>
    internal static bool Lies(World world, CharacterId who) => s_worlds.TryGetValue(world, out var system) && system._flights.Values.Any(f => f.Who == who);

    /// <summary>For other mods: who is held and where he is drawn.</summary>
    public static (CharacterId Who, Vector3 At, long T)? HeldBy(World world, CharacterId titan) =>
        s_worlds.TryGetValue(world, out var system) && system._grips.Values.FirstOrDefault(g => g.Titan == titan) is { } g ? (g.Who, g.At, world.Tick - g.Start) : null;

    #region The save

    byte[]? _saved;

    public void Ready(World world, bool fromSave)
    {
        s_worlds.AddOrUpdate(world, this);
        _world = world;
        if (_saved is not { } data) return;
        _saved = null;
        try
        {
            using var reader = new BinaryReader(new MemoryStream(data));
            if (reader.ReadInt32() != 1) return;
            for (int n = reader.ReadInt32(); n > 0; n--)
            {
                var flight = new Flight { Key = new(reader.ReadUInt64()), Start = world.Tick - reader.ReadInt64(), Landed = reader.ReadBoolean(), Threw = reader.ReadBoolean(), Target = new(reader.ReadUInt64()), Part = reader.ReadSByte() };
                _flights[flight.Key.Value] = flight;
            }
        }
        catch (Exception e) when (e is IOException)
        {
            log($"the save's thrown people cannot be read: {e.Message}");
        }
    }

    /// <summary>Whoever is in a mouth stands on the ground once it is loaded: he only gets his order back.</summary>
    public void Write(Stream stream)
    {
        using var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, true);
        long now = _world?.Tick ?? 0;
        writer.Write(1);
        writer.Write(_grips.Count + _flights.Count);
        foreach (var g in _grips.Values)
            Put(g.Key, 0, true, false, g.Order is { } order && _world!.Characters.TryResolveNext(order.Target, out int t) ? _world.Characters.Cold(t)?.LastingId ?? default : default, g.Order?.Part ?? 0);
        foreach (var f in _flights.Values) Put(f.Key, now - f.Start, f.Landed, f.Threw, f.Target, f.Part);

        void Put(LastingId who, long since, bool landed, bool threw, LastingId target, int part)
        {
            writer.Write(who.Value);
            writer.Write(since);
            writer.Write(landed);
            writer.Write(threw);
            writer.Write(target.Value);
            writer.Write((sbyte)part);
        }
    }

    public void Read(Stream stream)
    {
        using var all = new MemoryStream();
        stream.CopyTo(all);
        _saved = all.ToArray();
    }

    #endregion

    public void Hash(ref StateHasher hasher)
    {
        foreach (var g in _grips.Values)
        {
            hasher.Add(g.Who);
            hasher.Add(g.Start);
        }
        foreach (var f in _flights.Values)
        {
            hasher.Add(f.Key.Value);
            hasher.Add(f.Start);
            hasher.Add(f.Landed);
        }
    }
}
