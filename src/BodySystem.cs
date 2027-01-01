using System.Numerics;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Meitou.Data.Gameplay;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;

namespace TitansOfKenshiMeitou;

/// <summary>
/// The leviathan's own fight. After each attack it looks who stands where and starts an attack that already reaches somebody; only when none does it
/// takes a turning step, and looks again; only when nobody is near it walks up to them. Every attack gives a warning first and then hits whoever still
/// stands in its area. A broken leg costs it none of them. People who shoot at it from out of reach it runs down; and when its fourth leg has given out it
/// crawls after them and strikes from the ground.
/// </summary>
public sealed class BodySystem(CombatSystem combat, LifeSystem lives, RulesSystem rules, GrabSystem grabs, KnockSystem knocks) : ITickSystem, IWorldReady, IStateHashed, IBlowReactionFilter, ICombatHitFilter, ICombatEngageFilter
{
    #region Its attacks

    /// <summary>
    /// An attack: its clip (<see cref="Titans.Clips"/>), its length and when it hits, in ticks (30 a second), and the damage it does (blunt wears off, cuts
    /// stay).
    /// </summary>
    public sealed record Attack(string Name, int Clip, int Ticks, int Blow, int BlowEnd, float Blunt, float Cut);

    public const int Sweep = 4, Slam = 5, GroundSweep = 6, Thrash = 7, Jump = 8, Rampage = 9, Crawl = 10, CrawlLeft = 11, CrawlRight = 12, Lunge = 13, WideLeft = 14, WideRight = 15, GrabLeft = 16, GrabRight = 17;

    /// <summary>How many of <see cref="Attacks"/> it chooses from as it stands; the jump and the rampage come by rules of their own, the others from the ground.</summary>
    const int Standing = 6;

    static bool FromGround(int attack) => attack is GroundSweep or Thrash or (>= Crawl and <= WideRight);

    /// <summary>The bite that lifts somebody up and throws him, to its left or to its right (<see cref="GrabSystem"/>).</summary>
    public static bool Grabs(int attack) => attack is GrabLeft or GrabRight;

    /// <summary>The wide turns of the crawl: nearly on the spot, and they hurt nobody.</summary>
    public static bool Broad(int attack) => attack is WideLeft or WideRight;

    /// <summary>Whether it moves the body: a pull of the crawl or a lunge.</summary>
    public static bool Pulls(int attack) => attack is >= Crawl and <= WideRight;

    public static readonly Attack[] Attacks =
    [
        new("left stomp", 0, 120, 60, 60, Balance.Stomp.Blunt, Balance.Stomp.Cut), new("right stomp", 1, 120, 60, 60, Balance.Stomp.Blunt, Balance.Stomp.Cut), new("left hind stomp", 2, 114, 57, 57, Balance.Stomp.Blunt, Balance.Stomp.Cut),
        new("right hind stomp", 3, 114, 57, 57, Balance.Stomp.Blunt, Balance.Stomp.Cut), new("sweep", 4, 126, 66, 75, Balance.Sweep.Blunt, Balance.Sweep.Cut), new("slam", 5, 162, 90, 90, Balance.Slam.Blunt, Balance.Slam.Cut),
        new("ground sweep", Titans.DownSweep, 120 + LowWarning, 47 + LowWarning, 56 + LowWarning, Balance.GroundSweep.Blunt, Balance.GroundSweep.Cut), new("thrash", Titans.DownThrash, 138, 60, 60, Balance.Thrash.Blunt, Balance.Thrash.Cut),
        new("jump", Titans.Jump, 210, 135, 135, Balance.Jump.Blunt, Balance.Jump.Cut), new("rampage", Titans.Rampage, 408, 92, 242, Balance.Rampage.Blunt, Balance.Rampage.Cut),
        new("crawl", Titans.Crawl, 114, 22, 106, Balance.Crawl.Blunt, Balance.Crawl.Cut), new("crawl left", Titans.Crawl + 1, 114, 22, 106, Balance.Crawl.Blunt, Balance.Crawl.Cut),
        new("crawl right", Titans.Crawl + 2, 114, 22, 106, Balance.Crawl.Blunt, Balance.Crawl.Cut), new("lunge", Titans.Lunge, 138, 54, 84, Balance.Lunge.Blunt, Balance.Lunge.Cut),
        new("wide turn left", Titans.CrawlTurn, 114, 0, 0, 0, 0), new("wide turn right", Titans.CrawlTurn + 1, 114, 0, 0, 0, 0),
        new("grab left", Titans.Grab, 192, GrabSystem.Bite, GrabSystem.Bite, 0, 0), new("grab right", Titans.Grab + 1, 192, GrabSystem.Bite, GrabSystem.Bite, 0, 0),
    ];

    /// <summary>In ticks: how much longer than in its clip the head's sweep from the ground is drawn back, as a warning.</summary>
    const int LowWarning = 15;

    /// <summary>How far through its clip an attack is after <paramref name="t"/> ticks.</summary>
    static float Along(int attack, float t)
    {
        var a = Attacks[attack];
        if (attack == GroundSweep) t = t < a.Blow ? t * (a.Blow - LowWarning) / a.Blow : t - LowWarning;
        return Math.Clamp(t / (attack == GroundSweep ? a.Ticks - LowWarning : a.Ticks), 0, 1);
    }

    /// <summary>When a bite into the air turns back: the head comes up again the way it went down, and it is open meanwhile.</summary>
    const int MissBack = 56;

    /// <summary>How long the attack under way takes, and how far through its clip it is.</summary>
    static int Lasts(Body body) => body.Missed && Grabs(body.What) ? 2 * MissBack : Attacks[body.What].Ticks;
    static float Along(Body body, long t) => Along(body.What, body.Missed && Grabs(body.What) && t > MissBack ? 2 * MissBack - t : t);

    /// <summary>In ticks: from when to when in the jump it is off the ground, and how much longer it recovers with two broken legs or more.</summary>
    const int LeavesGround = 96, OnGround = 140, HeavyLanding = 45;

    /// <summary>
    /// The rampage's hits, by the tick: where the foot, the head or the front of the body comes down, in the model's units, and how far round it hits, in world
    /// units. The same whichever legs are broken. After the last it stands exhausted until the clip ends.
    /// </summary>
    static readonly (int Tick, float X, float Z, float Area)[] s_rampage =
    [
        (92, 49, -30.5f, RampageArea), (115, -45.5f, 119, RampageArea), (139, 41.5f, 62, RampageArea), (164, -51, -30, RampageArea), (187, 45.5f, 119, RampageArea), (211, -42.5f, 60.5f, RampageArea), (242, 0, 54, 135),
    ];
    const float RampageArea = 55;

    /// <summary>In world units: how much higher or lower than its feet somebody may stand whom the landing still hits, and how uneven the ground under it may be.</summary>
    const float SameGround = 40;

    /// <summary>In ticks: the rest between two attacks, the least of it before a turning step, the time between two slams.</summary>
    public const int Rest = Balance.Rest;
    const int TurnRest = 30, SlamEvery = Balance.SlamEvery;

    /// <summary>In ticks: the rest in the second stage, after two broken legs, and the one between its attacks from the ground; when the thrash slams a second time, half as hard.</summary>
    const int AngryRest = Balance.AngryRest, GroundRest = Balance.GroundRest, ThrashAgain = 84;

    /// <summary>In ticks: whoever it has not attacked for so long comes first.</summary>
    const int Due = 480;

    /// <summary>How far round the foot a stomp hits and round each foot the slam, in world units.</summary>
    public const float StompArea = 45, SlamArea = 80;

    /// <summary>
    /// The sweep: how far off its middle the head passes low enough to touch somebody, where it is at its first tick (to the left) and how far it goes to the right
    /// in each, and how far beside its middle it still hits; as measured on the drawn body.
    /// </summary>
    const float SweepFrom = 205, SweepTo = 298, SweepStart = 18.6f * Degree, SweepStep = 4.35f * Degree, SweepWide = 4.5f * Degree;

    /// <summary>
    /// The sweep when no attack reaches anybody whichever way it turns, so that nobody can stand safe: from close in, and all it passes over.
    /// </summary>
    const float SweepNear = 55, SweepNearAngle = 40 * Degree;

    static float SweepAt(int t) => SweepStart - SweepStep * (t - Attacks[Sweep].Blow);

    /// <summary>Where each attack's foot comes down, in the model's units; the slam has two.</summary>
    static readonly (int Attack, float X, float Z, float Area)[] s_feet =
        [(0, 38, 65, StompArea), (1, -40, 64, StompArea), (2, 46.5f, -14, StompArea), (3, -48.5f, -14, StompArea), (Slam, 35, 59, SlamArea), (Slam, -37, 58, SlamArea),
         (Thrash, 7, 112, 60), (Thrash, 3, 72, 60), (Thrash, 48, 58, 60), (Thrash, -51, 52, 60)];

    /// <summary>The head's sweep from the ground: only as far as the head reaches, and not the chest behind it.</summary>
    const float GroundFrom = 130, GroundTo = 310, GroundAngle = 42 * Degree;

    /// <summary>Whether <paramref name="attack"/> reaches a point <paramref name="local"/> (x to its left, z ahead, world units) of a body of <paramref name="size"/>.</summary>
    public static bool Reaches(int attack, Vector2 local, float size, bool near = false)
    {
        if (attack == Sweep)
        {
            float d = local.Length(), angle = MathF.Atan2(local.X, local.Y);
            if (near) return d > SweepNear && d < SweepTo && MathF.Abs(angle) < SweepNearAngle;
            return d > SweepFrom && d < SweepTo && angle < SweepAt(Attacks[Sweep].Blow) + SweepWide && angle > SweepAt(Attacks[Sweep].BlowEnd) - SweepWide;
        }
        if (attack == Jump) return local.Length() < Balance.JumpTo;
        if (attack == Rampage)
        {
            foreach (var (_, x, z, area) in s_rampage)
                if (Vector2.DistanceSquared(local, new Vector2(x, z) * size) < area * area) return true;
            return false;
        }
        if (Broad(attack) || Grabs(attack)) return false;
        if (Pulls(attack))
        {
            // Everywhere its front comes by, from where it lies now.
            for (int n = 0; n <= 8; n++)
            {
                float t = Attacks[attack].Ticks * n / 8f;
                if (Before(attack, Off(local - Path(attack, t, size), Turned(attack, t)), size)) return true;
            }
            return false;
        }
        if (attack == GroundSweep) return local.Length() is var r && r > GroundFrom && r < GroundTo && MathF.Abs(MathF.Atan2(local.X, local.Y)) < GroundAngle;
        foreach (var (a, x, z, area) in s_feet)
            if (a == attack && Vector2.DistanceSquared(local, new Vector2(x, z) * size) < area * area) return true;
        return false;
    }

    #region Pulls

    /// <summary>How far a turning pull turns it, evenly over the clip; and a wide turn, softly at its start and end.</summary>
    const float PullTurn = 25 * Degree, WideTurn = 60 * Degree;

    /// <summary>With somebody farther to the side than this a wide turn comes before every other way to him.</summary>
    const float WideFrom = 40 * Degree;

    /// <summary>
    /// In world units: and only for somebody at least so far off. From those close beside it, it pulls itself away as ever: turning on the spot it would stay among them.
    /// </summary>
    const float WideLeast = 400;

    /// <summary>
    /// In the model's units: half the width before which it runs people over, in a crawl only the head's and in a lunge the shoulders' too, and from where on
    /// ahead of its middle.
    /// </summary>
    const float CrawlLane = 22, CrawlFrom = 88, LungeFrom = 50;

    /// <summary>In world units: how far before its snout somebody must be for a lunge; no farther than the lunge goes.</summary>
    const float LungeLeast = 60;

    static bool Before(int attack, Vector2 local, float size) => attack == Lunge
        ? MathF.Abs(local.X) < Lane * size && local.Y > LungeFrom * size && local.Y < Front * size + 6 : MathF.Abs(local.X) < CrawlLane * size && local.Y > CrawlFrom * size && local.Y < Front * size + 6;

    static float PullWay(int attack, float t, float size) => Titans.Way(attack == Lunge ? Titans.LungeWay : Broad(attack) ? Titans.TurnWay : Titans.CrawlWay, Math.Clamp(t, 0, Attacks[attack].Ticks), size);

    /// <summary>How far it has turned to the left after <paramref name="t"/> ticks of a pull.</summary>
    static float Turned(int attack, float t) => Broad(attack) ? WideTurn * Smooth(Math.Clamp(t / Attacks[attack].Ticks, 0, 1)) * (attack == WideLeft ? 1 : -1) : attack is CrawlLeft or CrawlRight ? PullTurn * Math.Clamp(t / Attacks[attack].Ticks, 0, 1) * (attack == CrawlLeft ? 1 : -1) : 0;

    static float Smooth(float u) => u * u * (3 - 2 * u);

    /// <summary>Where a pull has brought it after <paramref name="t"/> ticks, x to the left and z ahead of how it lay as it began: always along its own heading.</summary>
    static Vector2 Path(int attack, float t, float size)
    {
        float way = PullWay(attack, t, size), half = Turned(attack, t) / 2;
        if (Broad(attack)) way *= MathF.Abs(half) < 1e-3f ? 1 : MathF.Sin(half) / half;   // the chord of its bow
        return new Vector2(MathF.Sin(half), MathF.Cos(half)) * way;
    }

    /// <summary>A place seen from a body turned <paramref name="by"/> to the left.</summary>
    static Vector2 Off(Vector2 local, float by)
    {
        var (sin, cos) = MathF.SinCos(by);
        return new(local.X * cos - local.Y * sin, local.X * sin + local.Y * cos);
    }

    #endregion

    /// <summary>Whether a point (x to its left, z ahead) is where that leg's foot comes down in a stomp, or so near it.</summary>
    public static bool UnderFoot(int leg, Vector2 local, float size, float near)
    {
        foreach (var (a, x, z, area) in s_feet)
            if (a == leg && Vector2.Distance(local, new Vector2(x, z) * size) < area + near) return true;
        return false;
    }

    #endregion

    const float Degree = MathF.PI / 180;

    /// <summary>The turning steps: the first clip, whole angle and length in ticks. It takes the big one while more than this is left.</summary>
    static readonly (int Clip, float Angle, int Ticks) s_big = (6, 28 * Degree, 24), s_small = (8, 14 * Degree, 17);
    const float BigFrom = 21 * Degree, TurnFrom = 10 * Degree, WalkFrom = 21 * Degree;

    /// <summary>The fastest turn of the game's own walk, degrees a second.</summary>
    public const float Limit = 40;

    /// <summary>How near others count as close, and how far it goes after those who fight it.</summary>
    const float Close = 330, Far = 1500;

    const string Cap = "TitansOfKenshiMeitou body";

    /// <summary>In world units: the most the game pushes it in a tick (a crowd against it pushes ten and more); farther, somebody put it elsewhere.</summary>
    const float Pushed = 40;

    static readonly ConditionalWeakTable<World, BodySystem> s_worlds = new();
    static volatile Dictionary<CharacterCold, (Vector2 Velocity, Vector2 Face)> s_moves = [];

    public enum Doing : byte { Standing, Attacking, Turning, Walking, Pathing, Charging }

    internal sealed class Body
    {
        public CharacterId Id;
        public Doing Doing;
        /// <summary>The attack, or the clip of the turning step, under way.</summary>
        public int What;
        public float Yaw, From, Angle;
        /// <summary>The turning step: whether it goes on from the one before, and the next one from it; when the last ended; how far it wanted to turn, and until when it goes on.</summary>
        public bool CameOn, GoesOn;
        public long Halted;
        public float Wanted, Until;
        public long Start, Ready, TurnReady, Slammed = -SlamEvery, Acted, Ordered, PathUntil, Fought = -600;
        public int Last = -1, Before = -1;
        /// <summary>Where it stood at the end of the last tick.</summary>
        public Vector3 Stood;
        /// <summary>Whether the sweep under way comes from close in.</summary>
        public bool Near;
        /// <summary>When the last jump and the last slam ended, and the last rampage began; since when it is in its second stage and up (-1: not yet); whether it has attacked since it got up.</summary>
        public long Jumped = -100000, SlamEnded = -100000, Raged = -100000, Angry = FallSystem.Titan.Never;
        public bool Warm;
        /// <summary>What share of its damage the blow being struck does.</summary>
        public float Share = 1;
        /// <summary>When each it fights was last in the area of an attack as it began.</summary>
        public readonly SortedDictionary<int, long> Faced = [];
        public readonly HashSet<int> Struck = [];
        public bool Held;
        /// <summary>Since when the fight goes on; the end of the last charge, and when it looks for the next; whether that one may come at once.</summary>
        public long Began, Charged = -100000, Look;
        /// <summary>When somebody last struck it by hand.</summary>
        public long Melee = -100000;
        public bool Again, Repeats;
        /// <summary>The grab: when the last began, when it last turned for one, whom it held last, the place it bites at, and whether nobody was there.</summary>
        public long Grabbed = -100000, Aimed = -100000;
        public LastingId Prey;
        public Vector2 Place;
        public bool Missed, Twice;
        /// <summary>The last tick in which it could not fight.</summary>
        public long Up;
        /// <summary>The way it will charge along and since when it knows it; null: none is clear.</summary>
        public (float Yaw, int Run)? Ahead;
        public long Looked = -1000;
        /// <summary>When the last lunge began; whether something keeps the pull under way back.</summary>
        public long Lunged = -100000;
        public bool Blocked;
        /// <summary>The pull about to begin only turns it: nothing around it is free.</summary>
        public bool Stuck;
        /// <summary>The charge under way: its number, where it began and how far along it is.</summary>
        public int Run;
        public Vector3 Origin;
        public float Way;
        /// <summary>When each last shot at it, and how many shots each had made then.</summary>
        public readonly SortedDictionary<int, long> Shot = [];
        public readonly SortedDictionary<int, int> Shots = [];
        /// <summary>Since when it stands in the fight's own clip; <see cref="FallSystem.Titan.Never"/>: it does not.</summary>
        public long Calm = FallSystem.Titan.Never;
        // Counts for the tests.
        public int Hits, Turns, LongestIdle, Restarts, Charges, Cut;
        public readonly int[] Count = new int[Attacks.Length];

        /// <summary>As it comes into the world: whatever it was doing is over, and it rests for three seconds.</summary>
        public void Rest(long tick, float yaw)
        {
            (Doing, Yaw, Start, Acted, Ready, TurnReady, Look) = (Doing.Standing, yaw, tick, tick, tick + 90, tick + 90, tick + 90);
            (Near, Held, Blocked, Stuck, Share, Ahead, PathUntil, Ordered) = (false, false, false, false, 1, null, 0, 0);
            Faced.Clear();
            Struck.Clear();
            Shot.Clear();
            Shots.Clear();
        }

        /// <summary>As if it had never fought.</summary>
        public void Clear(long tick, float yaw)
        {
            Rest(tick, yaw);
            (Last, Before, Warm, Again, Repeats, Began, Fought) = (-1, -1, false, false, false, 0, tick - 100000);
            Slammed = Jumped = SlamEnded = Raged = Charged = Lunged = Grabbed = Aimed = Melee = tick - 100000;
            Prey = default;
            Angry = FallSystem.Titan.Never;
        }

        /// <summary>Whether all who fight it only shoot: nobody has struck it by hand for a while.</summary>
        public bool OnlyShot(long tick) => tick - Math.Max(Melee, Began) >= Balance.BowsAfter;

        /// <summary>What it remembers of the fight; the attack under way is not among it.</summary>
        public void Write(BinaryWriter writer, long now)
        {
            foreach (long at in (ReadOnlySpan<long>)[Slammed, SlamEnded, Jumped, Raged, Charged, Lunged, Began, Fought]) writer.Write(now - at);
            writer.Write(Angry == FallSystem.Titan.Never ? -1 : now - Angry);
            writer.Write((sbyte)Last);
            writer.Write((sbyte)Before);
            writer.Write(Warm);
            writer.Write(Again);
            writer.Write(Repeats);
            writer.Write(Charges);
            writer.Write(now - Grabbed);
            writer.Write(Prey.Value);
        }

        public static Body Read(BinaryReader reader, long now)
        {
            var b = new Body
            {
                Slammed = now - reader.ReadInt64(), SlamEnded = now - reader.ReadInt64(), Jumped = now - reader.ReadInt64(), Raged = now - reader.ReadInt64(),
                Charged = now - reader.ReadInt64(), Lunged = now - reader.ReadInt64(), Began = now - reader.ReadInt64(), Fought = now - reader.ReadInt64(),
                Angry = reader.ReadInt64() is var angry && angry < 0 ? FallSystem.Titan.Never : now - angry, Last = reader.ReadSByte(), Before = reader.ReadSByte(), Warm = reader.ReadBoolean(),
                Again = reader.ReadBoolean(), Repeats = reader.ReadBoolean(), Charges = reader.ReadInt32(), Grabbed = now - reader.ReadInt64(), Prey = new(reader.ReadUInt64()), Up = now - 100000,
            };
            return b;
        }
    }

    readonly SortedDictionary<int, Body> _bodies = [];
    /// <summary>The player's setting, taken over at the start of a tick.</summary>
    float _damage = 1;

    /// <summary>Somebody it fights: the slot, the place from its middle (x to its left, z ahead), and whether he lies there from its last hit.</summary>
    readonly record struct Foe(int Slot, Vector2 Local, float Distance, bool Shoots, bool Lies);

    /// <summary>The leviathans with an attack under way that has still to land, and who fights each: written by one step of the tick, read by many threads.</summary>
    volatile Dictionary<CharacterId, HashSet<CharacterId>> _striking = [];

    /// <summary>
    /// Whoever stepped out of an attack does not run back into it on his own (the game sends idle people to help the others): he waits until it has landed. The
    /// player's own order still counts at once, and those who fight go on.
    /// </summary>
    public bool Allows(World world, in EngageAsk ask) => ask.Picked || !_striking.TryGetValue(ask.Target, out var fighting) || fighting.Contains(ask.Attacker);

    public void Ready(World world, bool fromSave)
    {
        s_worlds.AddOrUpdate(world, this);
        _fitted = Fit();
    }

    /// <summary>How much damage suits the game's other mods, asked as a world is ready: by then every mod has made its changes.</summary>
    public static Func<float> Fit = () => 1;
    float _fitted = 1;

    /// <summary>Its own walk, for the one patch on the game's steering (<see cref="StandSystem.Steer"/>).</summary>
    public static bool Moves(CharacterCold cold, out (Vector2 Velocity, Vector2 Face) move) => s_moves.TryGetValue(cold, out move);

    #region For other mods

    static Body? Find(World world, CharacterId id) => s_worlds.TryGetValue(world, out var s) && s._bodies.TryGetValue(id.Slot, out var b) && b.Id == id ? b : null;

    public static string Of(World world, CharacterId id) => Find(world, id) is { } b
        ? $"{b.Doing} {(b.Doing == Doing.Attacking ? Attacks[b.What].Name : "")} attacks {string.Join('/', b.Count)} hits {b.Hits} turns {b.Turns} longest idle {b.LongestIdle / 30f:0.0} s restarts {b.Restarts} charges {b.Charges} cut short {b.Cut}" : "none";

    /// <summary>What it remembers of its last attacks, in ticks ago.</summary>
    public static string Remembers(World world, CharacterId id) => Find(world, id) is { } b
        ? $"angry {(b.Angry == FallSystem.Titan.Never ? -1 : world.Tick - b.Angry)} slam {world.Tick - b.Slammed} jump {world.Tick - b.Jumped} rampage {world.Tick - b.Raged} charge {world.Tick - b.Charged} lunge {world.Tick - b.Lunged} began {world.Tick - b.Began} last {b.Last}/{b.Before} doing {b.Doing} held {b.Held}" : "none";

    /// <summary>The charge under way: where from, which way, how far it goes and since when.</summary>
    public static (Vector3 Origin, float Yaw, float Far, long Start)? ChargeOf(World world, CharacterId id) =>
        Find(world, id) is { Doing: Doing.Charging } b && world.Characters.Cold(id.Slot) is { } cold ? (b.Origin, b.From + b.Angle, Titans.Way(b.Run, ChargeTicks[b.Run], Shape.Size(cold)), b.Start) : null;

    /// <summary>For other mods: the attack it makes next, whoever stands where; -1: its own choice; 99: a grab to either side.</summary>
    public static int Force = -1;

    /// <summary>For other mods: whether this mod moves and holds it.</summary>
    public static bool Holds(World world, CharacterId id) => Find(world, id) is { Held: true };
    public static bool MovesItself(World world, CharacterId id) => Find(world, id) is { } b && (b.Doing is Doing.Walking or Doing.Pathing or Doing.Charging || b.Doing == Doing.Attacking && (Pulls(b.What) || b.What == Jump));

    /// <summary>Whether it is off the ground in a jump: whatever breaks meanwhile, it lands first.</summary>
    public static bool InTheAir(World world, CharacterId id) => Find(world, id) is { Doing: Doing.Attacking, What: Jump } b && world.Tick - b.Start is >= LeavesGround and <= OnGround;

    /// <summary>The attack under way and the tick it started; -1: none.</summary>
    public static (int Attack, long Start) AttackOf(World world, CharacterId id) => Find(world, id) is { Doing: Doing.Attacking } b ? (b.What, b.Start) : (-1, -1);

    #endregion

    /// <summary>Whether somebody fought it in the last 20 seconds.</summary>
    public static bool Fights(World world, CharacterId id) => Find(world, id) is { } b && world.Tick - b.Fought < 600;

    public void Inputs(World world, IReadOnlyList<SimCommand> commands)
    {
        _damage = TitansMod.Options.Player.FitDamage ? _fitted : TitansMod.Options.Player.Damage;
        if (Alone.On) _damage *= Balance.Alone.Harm;
        grabs.Harm = Balance.Harm * _damage;

        var table = world.Characters;
        foreach (var life in lives.Here) _bodies[life.Id.Slot] = life.Body;

        var moves = new Dictionary<CharacterCold, (Vector2, Vector2)>(ReferenceEqualityComparer.Instance);
        foreach (var (slot, body) in _bodies.ToArray())
        {
            if (!table.TryResolveNext(body.Id, out int s) || s != slot || table.Cold(s) is not { } cold)
            {
                _bodies.Remove(slot);
                continue;
            }
            Step(world, s, cold, body, moves);
            Calm(world, s, cold, body);
        }
        s_moves = moves;

        var striking = new Dictionary<CharacterId, HashSet<CharacterId>>();
        foreach (var b in _bodies.Values)
        {
            if (b.Doing != Doing.Attacking || FromGround(b.What) || world.Tick - b.Start > Attacks[b.What].BlowEnd) continue;
            var fighting = striking[b.Id] = [];
            for (int s = 0; s < table.HighWater; s++)
                if (table.Next[s].Alive && combat.StateOf(table.IdOf(s)).TargetSlot == b.Id.Slot) fighting.Add(table.IdOf(s));
        }
        _striking = striking;
    }

    /// <summary>
    /// Whether it only stands there in a fight. Then it stands in a clip of this mod's: the game's own standing has a bone at the root of the skeleton elsewhere,
    /// with a part of the shell on it, which would jump at the start and the end of every attack.
    /// </summary>
    void Calm(World world, int s, CharacterCold cold, Body body)
    {
        ref var hot = ref world.Characters.Next[s];
        bool calm = body.Doing == Doing.Standing && world.Tick - body.Fought < 600 && cold.Medical is { Incapacitated: false, Dead: false }
            && (body.Held || (hot.Flags & (ushort)MoveFlags.AnyPath) == 0 && hot.Velocity.LengthSquared() < 1);
        if (!calm) body.Calm = FallSystem.Titan.Never;
        else if (body.Calm == FallSystem.Titan.Never) body.Calm = world.Tick;
    }

    void Step(World world, int s, CharacterCold cold, Body body, Dictionary<CharacterCold, (Vector2, Vector2)> moves)
    {
        ref var hot = ref world.Characters.Next[s];
        long tick = world.Tick;
        long ground = FallSystem.Grounded(world, body.Id);
        if (ground != FallSystem.Titan.Never)
        {
            Lie(world, s, cold, body, ground);
            return;
        }
        bool able = cold.Medical is { Incapacitated: false, Dead: false } && !FallSystem.Busy(world, body.Id)
            && combat.ModMoveBlockOf(world, body.Id) is not (ModMoveBlock.GettingUp or ModMoveBlock.Down or ModMoveBlock.Carried);
        var foes = able ? Foes(world, s, cold, hot) : [];
        if (foes.Count > 0 && tick - body.Fought > 600) body.Began = tick;
        if (foes.Count > 0 || FallSystem.Falling(world, body.Id)) body.Fought = tick;
        if (!able) (body.Warm, body.Up) = (false, tick);
        if (foes.Count == 0 && !(able && (body.Doing == Doing.Charging || body.Doing == Doing.Attacking && (body.What is Jump or Rampage || Grabs(body.What)))))
        {
            if (body.Doing != Doing.Standing || !able) (body.Ready, body.TurnReady) = (tick + 30, tick + 30);
            body.Doing = Doing.Standing;
            body.Acted = tick;
            Release(cold, body);
            return;
        }

        cold.Orders |= CharacterOrders.Block;   // under this order the game starts no attack for it: it makes its own
        foreach (var f in foes) body.Faced.TryAdd(f.Slot, tick);
        foreach (int gone in body.Faced.Keys.Where(k => !foes.Exists(f => f.Slot == k)).ToArray()) body.Faced.Remove(gone);
        var state = combat.StateOf(body.Id);
        bool fights = state.TargetSlot >= 0 && hot.Task == (byte)CharacterTask.Attack;
        float size = Shape.Size(cold);
        int stage = FallSystem.Broken(world, body.Id);
        if (stage >= 2 && body.Angry == FallSystem.Titan.Never) body.Angry = tick;
        foreach (var f in foes)
        {
            if (!f.Shoots) continue;
            int shots = combat.StateOf(world.Characters.IdOf(f.Slot)).Shots;
            if (body.Shots.TryGetValue(f.Slot, out int before) && shots != before) body.Shot[f.Slot] = tick;
            body.Shots[f.Slot] = shots;
        }

        if (body.Doing == Doing.Charging) Run(world, s, cold, body, foes, tick, size, stage);
        if (body.Doing == Doing.Attacking)
        {
            var attack = Attacks[body.What];
            long t = tick - body.Start;
            if (Grabs(body.What))
            {
                if (t == attack.Blow)
                {
                    var held = grabs.Close(world, body.Id, body.What == GrabLeft, body.Start, body.Place, Alone.On ? default : body.Prey);
                    (body.Missed, body.Prey) = (held is null, held ?? body.Prey);
                    if (held is not null) body.Hits++;
                }
            }
            else if (body.What == Rampage) Rage(world, s, cold, body, (int)t, size);
            else if (t >= attack.Blow && t <= attack.BlowEnd) Hit(world, s, cold, body, attack, (int)t, size);
            if (t >= Lasts(body))
            {
                (body.Doing, body.Ready, body.TurnReady, body.Acted) = (Doing.Standing, tick + (stage >= 2 ? AngryRest : Rest), tick + TurnRest, tick);
                if (body.What == Slam) body.SlamEnded = tick;
                if (body.What == Jump) (body.Jumped, body.Ready) = (tick, body.Ready + (stage >= 2 ? HeavyLanding : 0));
            }
        }
        if (body.Doing == Doing.Turning)
        {
            int left = StepTicks(body) - (int)(tick - body.Start);
            if (left == Soft) body.GoesOn = GoesOn(body, foes, size, body.From + body.Angle - hot.Yaw);
            body.Yaw = body.From + body.Angle * Stepped(body, tick);
            if (left <= 0)
            {
                (body.Doing, body.Halted) = (Doing.Standing, tick);
                hot.Yaw = body.Yaw;
                foes = Foes(world, s, cold, hot);
            }
        }

        var velocity = Vector2.Zero;
        if (body.Doing is not (Doing.Attacking or Doing.Turning or Doing.Charging) && !(Force < 0 && Grab(world, s, body, foes, tick, size, stage)) && !Big(world, s, cold, body, foes, tick, size, stage, out bool hold) && (hold || !Charge(world, s, cold, body, foes, tick, size, stage)) && foes.Count > 0)
        {
            var nearest = foes.MinBy(f => f.Distance + (f.Lies ? Far : 0));   // it goes for nobody who lies there
            var (next, near) = Choose(body, foes, size, tick, hold);
            if (next >= 0)
            {
                if (body.Doing != Doing.Standing) body.Doing = Doing.Standing;
                body.LongestIdle = Math.Max(body.LongestIdle, (int)(tick - body.Acted));
                if (tick >= body.Ready && combat.ModMoveBlockOf(world, body.Id) == ModMoveBlock.None) Begin(world, body, next, foes, near, size, tick);
                else if (tick - body.Acted > 300)
                {
                    Patches.Detail($"leviathan {body.Id.Slot} stood {tick - body.Acted} ticks with somebody in reach of its {Attacks[next].Name} ({combat.ModMoveBlockOf(world, body.Id)}, ready {body.Ready - tick}); it starts over at {tick}");
                    (body.Ready, body.Acted) = (tick, tick);
                    body.Restarts++;
                }
                else if (ToFoot(foes, size) is { } off)
                {
                    // Only its sweep reaches them, and nobody fights at its legs: it uses the rest to get them under a foot.
                    float top = 20 * Degree / 30;
                    if (!fights) Fight(world, body, nearest, tick);
                    else if (combat.SteersAt(world, s, nearest.Slot))
                    {
                        body.Doing = Doing.Walking;
                        body.Yaw += Math.Clamp(off, -top, top);
                        velocity = Shape.Forward(body.Yaw) * hot.MaxSpeed;
                    }
                }
            }
            else
            {
                var turn = Turn(foes, size);
                if (turn is not null || nearest.Distance > SweepTo) body.Acted = tick;
                if (turn is { } angle && MathF.Abs(angle) >= TurnFrom) Face(body, angle, tick);
                else if (tick - body.Acted > 240)
                {
                    Patches.Detail($"leviathan {body.Id.Slot} stood {tick - body.Acted} ticks with somebody {nearest.Distance:0} away whom no turn brings into reach; it sweeps at {tick}");
                    body.Restarts++;
                    Begin(world, body, Sweep, foes, true, size, tick);   // the last resort
                }
                else velocity = Approach(world, s, cold, hot, body, nearest, fights, state, tick);
            }
        }

        if (body.Doing == Doing.Pathing)
        {
            Release(cold, body);
            return;
        }
        body.Held = true;
        if (body.Doing != Doing.Walking) cold.SpeedCaps.Set(Cap, 0);
        else cold.SpeedCaps.Remove(Cap);
        cold.PursuitPaused = true;
        cold.CombatRunning = false;
        int target = fights ? state.TargetSlot : -1;
        var steer = cold.Steer ??= new SteerState();
        if (steer.Margin <= 0) steer.Margin = CombatSteering.FirstMargin * (cold.Race?.PathfindFootprintRadius ?? 4);
        (steer.Active, steer.Target, steer.Face, steer.ChaseTarget) = (fights, target, target, -1);
        moves[cold] = (velocity, Shape.Forward(body.Yaw));
        if ((hot.Flags & (ushort)MoveFlags.AnyPath) != 0)
        {
            hot.Flags = (ushort)(hot.Flags & ~(ushort)MoveFlags.AnyPath);
            hot.PathCursor = 0;
            cold.PathRequest = 0;
        }
    }

    #region Choosing

    /// <summary>
    /// The attack to make now: the one that reaches most, those it has not attacked for a while counting for more, so that every side gets its share; and never the
    /// same three times running when another fits; one of its last two counts half. -1: none reaches anybody.
    /// </summary>
    /// <param name="hold">A jump or a rampage only waits for the time after the last big attack: no slam before it.</param>
    static (int Attack, bool Near) Choose(Body body, List<Foe> foes, float size, long tick, bool hold)
    {
        int honest = Choose(body, foes, size, tick, hold, false);
        return honest >= 0 || Turn(foes, size, false) is not null ? (honest, false) : (Choose(body, foes, size, tick, hold, true), true);
    }

    static int Choose(Body body, List<Foe> foes, float size, long tick, bool hold, bool near)
    {
        int best = -1, spare = -1;
        float most = 0;
        for (int a = 0; a < Standing; a++)
        {
            int n = 0;
            float worth = a == Slam ? 1 : 0;
            bool due = false;
            foreach (var f in foes)
            {
                if (!Reaches(a, f.Local, size, near)) continue;
                long since = tick - body.Faced.GetValueOrDefault(f.Slot, tick);
                (n, worth, due) = (n + 1, worth + 1 + since / 300f, due || since > Due);
            }
            if (a == body.Last || a == body.Before) worth /= 2;
            if (due) worth += 100;
            if (n == 0 || a == Slam && (hold || n < (Alone.On ? 1 : 4) || tick - body.Slammed < SlamEvery)) continue;
            if (a == body.Last && a == body.Before || a == Sweep && n < 2 && !Alone.On)
            {
                if (spare < 0 || a != Sweep) spare = a;
                continue;
            }
            if (worth > most) (best, most) = (a, worth);
        }
        return best >= 0 ? best : spare;
    }

    /// <summary>The smallest turn that brings somebody into an attack; null: no turn does.</summary>
    static float? Turn(List<Foe> foes, float size) => Turn(foes, size, false) ?? Turn(foes, size, true);

    static float? Turn(List<Foe> foes, float size, bool near)
    {
        const float fine = 14 * Degree;
        for (int n = 1; n <= 13; n++)
            foreach (int way in (ReadOnlySpan<int>)[1, -1])
            {
                float angle = MathF.Min(n * fine, MathF.PI) * way;
                // Turned left by the angle, what was ahead lies to the right by it.
                var (sin, cos) = MathF.SinCos(angle);
                foreach (var f in foes)
                {
                    var local = new Vector2(f.Local.X * cos - f.Local.Y * sin, f.Local.X * sin + f.Local.Y * cos);
                    for (int a = 0; a < Slam; a++)
                        if (Reaches(a, local, size, near)) return angle;
                }
            }
        return null;
    }

    /// <summary>
    /// With shooters only about, and none of them where a foot comes down: how far it must turn on its way so that the nearest comes under a front foot.
    /// </summary>
    static float? ToFoot(List<Foe> foes, float size)
    {
        foreach (var f in foes)
        {
            if (!f.Shoots && f.Distance < Close) return null;
            for (int a = 0; a < Sweep; a++)
                if (Reaches(a, f.Local, size)) return null;
        }
        var near = foes.MinBy(f => f.Distance);
        float side = 39 * size;
        if (near.Local.Y < 65 * size) return null;
        bool left = near.Local.X >= 0;
        return MathF.Atan2(near.Local.X, near.Local.Y) - MathF.Asin(MathF.Min(1, side / near.Distance)) * (left ? 1 : -1);
    }

    void Begin(World world, Body body, int attack, List<Foe> foes, bool near, float size, long tick)
    {
        var at = world.Characters.Next[body.Id.Slot].Position;
        foreach (var f in foes)
            if (Reaches(attack, f.Local, size, near)) body.Faced[f.Slot] = tick;
        (body.Doing, body.What, body.Start) = (Doing.Attacking, attack, tick);
        (body.Before, body.Last) = (body.Last, attack);
        body.Acted = tick;
        (body.Near, body.Warm) = (near, true);
        if (attack == Slam) body.Slammed = tick;
        if (attack == Rampage) body.Raged = tick;
        if (attack == Lunge) body.Lunged = tick;
        if (Pulls(attack)) (body.Origin, body.From, body.Blocked, body.Stuck) = (at, body.Yaw, body.Stuck, false);
        body.Missed = false;
        body.Struck.Clear();
        body.Count[attack]++;
    }

    /// <summary>
    /// How far a turning step is, turn and clip alike: even, but it starts and ends softly over <see cref="Soft"/> ticks where no other step comes before or after
    /// it. So a long turn is one movement, and takes as long as its steps. The clip's planted feet go back by just as much as the body turns, so as long as both
    /// follow this they stand still.
    /// </summary>
    static float Stepped(Body body, long tick)
    {
        float ticks = StepTicks(body), t = Math.Clamp(tick - body.Start, 0, ticks), left = ticks - t;
        if (!body.GoesOn && left < Soft) t = ticks - Soft * (1 - Halting(1 - left / Soft));
        else if (!body.CameOn && t < Soft) t = Soft * (1 - Halting(1 - t / Soft));
        return t / ticks;
    }

    /// <summary>From the even speed to a halt, in the time and over the way the even speed takes for it.</summary>
    static float Halting(float u) => u + u * u - u * u * u;

    const int Soft = 6;

    /// <summary>
    /// Whether another step the same way follows the one that ends in <see cref="Soft"/> ticks, as <see cref="Choose"/>, <see cref="Turn(List{Foe}, float)"/> and the
    /// others will find then if everybody stays where he is. If not, it only ends more suddenly or begins anew: what it does is not decided here.
    /// </summary>
    /// <param name="rest">How far the step still turns from where <paramref name="foes"/> are seen from.</param>
    static bool GoesOn(Body body, List<Foe> foes, float size, float rest)
    {
        bool Same(float angle, float least) => MathF.Abs(angle) >= least && angle > 0 == body.Angle > 0;
        if (body.Until > 0) return Same(body.Wanted - body.Angle, body.Until);
        var (sin, cos) = MathF.SinCos(rest);
        List<Foe> then = [.. foes.Select(f => f with { Local = new(f.Local.X * cos - f.Local.Y * sin, f.Local.X * sin + f.Local.Y * cos) })];
        if (then.Count == 0) return false;
        for (int a = 0; a < Slam; a++)
            if (then.Any(f => Reaches(a, f.Local, size))) return false;
        if (Turn(then, size) is { } turn) return Same(turn, TurnFrom);
        var nearest = then.MinBy(f => f.Distance + (f.Lies ? Far : 0));
        return nearest.Distance > SweepTo && Same(MathF.Atan2(nearest.Local.X, nearest.Local.Y), WalkFrom);
    }

    static int StepTicks(Body body) => body.What >= s_small.Clip ? s_small.Ticks : s_big.Ticks;

    /// <param name="until">For a turn towards one heading: from how far off another step follows; 0: whom it reaches says so.</param>
    void Face(Body body, float angle, long tick, float until = 0)
    {
        body.Doing = Doing.Standing;
        if (tick < body.TurnReady) return;
        var step = MathF.Abs(angle) > BigFrom ? s_big : s_small;
        (body.Doing, body.Start, body.From) = (Doing.Turning, tick, body.Yaw);
        bool on = body.GoesOn && body.Halted == tick && angle > 0 == body.Angle > 0;
        (body.What, body.Angle) = angle > 0 ? (step.Clip, step.Angle) : (step.Clip + 1, -step.Angle);
        (body.CameOn, body.GoesOn, body.Wanted, body.Until) = (on, false, angle, until);
        body.Turns++;
    }

    static void Fight(World world, Body body, Foe foe, long tick)
    {
        if (tick - body.Ordered < 90) return;
        body.Ordered = tick;
        world.Defer(new AttackOrder([body.Id], world.Characters.IdOf(foe.Slot)) { Tick = tick + 1, Defensive = true });
    }

    /// <summary>Nobody is in reach whichever way it turns: it faces the nearest and walks up, straight when the way is clear, else by the game's own path.</summary>
    Vector2 Approach(World world, int s, CharacterCold cold, in CharacterHot hot, Body body, Foe nearest, bool fights, in CombatSlot state, long tick)
    {
        // The game's own chase, and any walk, need the game's own fight: with the nearest.
        if ((!fights || state.TargetSlot != nearest.Slot) && nearest.Distance > SweepTo) Fight(world, body, nearest, tick);
        if (nearest.Distance <= SweepTo || !fights)
        {
            body.Doing = Doing.Standing;
            return Vector2.Zero;
        }
        if (tick < body.PathUntil || !combat.SteersAt(world, s, nearest.Slot))
        {
            if (tick >= body.PathUntil) body.PathUntil = tick + 60;
            body.Doing = Doing.Pathing;
            return Vector2.Zero;
        }
        float off = MathF.Atan2(nearest.Local.X, nearest.Local.Y);
        if (MathF.Abs(off) > WalkFrom)
        {
            Face(body, off, tick);
            return Vector2.Zero;
        }
        body.Doing = Doing.Walking;
        float top = 20 * Degree / 30;
        body.Yaw += Math.Clamp(off, -top, top);
        return Shape.Forward(body.Yaw) * MathF.Min(hot.MaxSpeed, (nearest.Distance - SweepTo) * 2 + 10);
    }

    /// <summary>
    /// Whom it fights: whoever attacks it, near or far, and in a fight any of the player's people close by. Those knocked out are left alone, but not those who only
    /// lie there for a moment after a hit.
    /// </summary>
    List<Foe> Foes(World world, int titan, CharacterCold cold, CharacterHot hot)
    {
        var table = world.Characters;
        var foes = new List<Foe>();
        var f = Shape.Forward(hot.Yaw);
        bool attacked = false;
        // Whom it fights itself counts too, whoever that one is busy with: without any foe the game's own footwork would move it, on legs that stand still.
        var own = combat.StateOf(table.IdOf(titan));
        for (int s = 0; s < table.HighWater; s++)
        {
            if (s == titan || !table.Next[s].Alive || table.Cold(s) is not { Medical: { Dead: false } state, IsImprisoned: false, ModHold: null } other || !other.CarriedBy.IsNone) continue;
            var lies = state.Incapacitated ? knocks.Lying(table.IdOf(s), table.IdOf(titan)) : null;
            if (state.Incapacitated && lies is null) continue;
            bool mine = own.TargetSlot == s && own.TargetGeneration == table.IdOf(s).Generation;
            if (other.Faction == cold.Faction && !mine) continue;
            bool at = mine || lies is { Fights: true } || combat.StateOf(table.IdOf(s)).TargetSlot == titan || other.Gunning is not null && StandSystem.Aims(other);
            if (!at && !other.IsPlayer) continue;
            var to = new Vector2(table.Next[s].Position.X - hot.Position.X, table.Next[s].Position.Z - hot.Position.Z);
            float d = to.Length();
            if (d > (at ? Far : Close) || MathF.Abs(table.Next[s].Position.Y - hot.Position.Y) > 60 + d * 0.5f) continue;
            attacked |= at;
            foes.Add(new Foe(s, new Vector2(to.X * f.Y - to.Y * f.X, Vector2.Dot(to, f)), d, lies?.Shoots ?? (other.Gunning is not null || combat.StateOf(table.IdOf(s)).Ranged), lies is not null));
        }
        // An attack under way lands on whoever is there, also when all have just turned to go.
        return attacked || combat.StateOf(table.IdOf(titan)).TargetSlot >= 0 || _bodies.TryGetValue(titan, out var b) && (b.Doing is Doing.Attacking or Doing.Charging) ? foes : [];
    }

    #endregion

    #region The jump and the rampage

    /// <summary>
    /// Whether it begins its rampage or a jump now; those go before everything else. <paramref name="hold"/>: one is due but for the time it keeps from its last
    /// big attack, so it makes no other one until then.
    /// </summary>
    bool Big(World world, int s, CharacterCold cold, Body body, List<Foe> foes, long tick, float size, int stage, out bool hold)
    {
        hold = false;
        if (foes.Count == 0) return false;
        if (Force >= 0)
        {
            int next = Force;
            if (Grabs(next) || next == 99)
            {
                if (tick >= body.Ready && Grab(world, s, body, foes, tick, size, 2, next) && Grabs(body.What) && body.Doing == Doing.Attacking) Force = -1;
                return true;
            }
            if (Start(next) && body.Doing == Doing.Attacking) Force = -1;
            return true;
        }
        // Up again on two or three legs, it looks for somebody to grab first.
        if (stage is 2 or 3 && Risen(body, tick))
        {
            hold = true;
            return false;
        }
        long big = Math.Max(body.Charged, body.SlamEnded);
        bool grabbed = tick - body.Grabbed < Attacks[GrabLeft].Ticks + Balance.GrabApart;
        if (stage is 2 or 3 && tick - body.Angry >= Balance.FirstRampage && tick - body.Raged >= Balance.RampageEvery && foes.Count(f => f.Distance < Balance.RampageNear) >= (Alone.On ? 1 : Balance.RampageCrowd))
        {
            hold = true;
            // The slam is none of those it keeps from.
            if (tick - Math.Max(body.Charged, body.Jumped) >= Balance.Apart && !grabbed) return Start(Rampage);
        }
        if (stage < Shape.Legs && body.Warm && tick - body.Began >= Balance.FirstJump && tick - body.Jumped >= (stage >= 2 ? Balance.AngryJumpEvery : Balance.JumpEvery) - Attacks[Jump].Ticks && Crowd() && Level())
        {
            if (!hold && tick - big >= Balance.Apart && !grabbed) return Start(Jump);
            hold = true;
        }
        return false;

        bool Start(int attack)
        {
            if (tick < body.Ready || combat.ModMoveBlockOf(world, body.Id) != ModMoveBlock.None) return false;
            if (body.Doing == Doing.Walking)
            {
                (body.Doing, body.Ready) = (Doing.Standing, tick + 3);   // it comes to a halt first
                return true;
            }
            Begin(world, body, attack, foes, false, size, tick);
            return true;
        }

        // Enough people round it, and not all on one side.
        bool Crowd()
        {
            int n = 0, sides = 0;
            foreach (var f in foes)
                if (f.Distance < Balance.JumpTo) (n, sides) = (n + 1, sides | 1 << (MathF.Abs(f.Local.X) > MathF.Abs(f.Local.Y) ? f.Local.X > 0 ? 0 : 1 : f.Local.Y > 0 ? 2 : 3));
            return Alone.On ? n > 0 : n >= Balance.JumpCrowd && (sides & sides - 1) != 0;
        }

        // The ground under its feet is about level, and not deep under water.
        bool Level()
        {
            var hot = world.Characters.Next[s];
            float low = hot.Position.Y, high = low;
            for (int leg = 0; leg < Shape.Legs; leg++)
            {
                var foot = Shape.Part(hot.Position, body.Yaw, cold, leg);
                float y = world.Walkability.GroundHeight(foot.X, foot.Y, hot.Position.Y);
                (low, high) = (MathF.Min(low, y), MathF.Max(high, y));
            }
            return high - low <= SameGround && low > Meitou.Data.World.WorldWater.Height - 10;
        }
    }

    /// <summary>Whether it has just got up and has grabbed nobody since.</summary>
    static bool Risen(Body body, long tick) => tick - body.Up < Balance.GrabFirst && body.Grabbed < body.Up && tick - body.Grabbed >= Balance.GrabEvery;

    /// <summary>
    /// Whether it grabs somebody now, or turns or waits for that: a fighter before its head whom it has not held last, with a free way to throw him. It makes no
    /// more than two turning steps for it.
    /// </summary>
    bool Grab(World world, int s, Body body, List<Foe> foes, long tick, float size, int stage, int forced = -1)
    {
        if (forced < 0 && (stage is not (2 or 3) || tick - body.Angry < Balance.GrabApart && !Risen(body, tick) || tick - body.Grabbed < Balance.GrabEvery
            || tick - Math.Max(Math.Max(body.Charged, body.Jumped), body.Raged + Attacks[Rampage].Ticks) < Balance.GrabApart)) return false;
        // Later the rampage goes before it: no grab while one is due, or would be before the grab is over.
        if (forced < 0 && !Risen(body, tick) && tick + Attacks[GrabLeft].Ticks + Balance.GrabApart - Math.Max(body.Raged + Balance.RampageEvery, body.Angry + Balance.FirstRampage) >= 0
            && foes.Count(f => f.Distance < Balance.RampageNear) >= (Alone.On ? 1 : Balance.RampageCrowd)) return false;
        var hot = world.Characters.Next[s];
        Foe? prey = null, aside = null;
        if (!grabs.Runs(world)) return false;
        foreach (var f in foes)
        {
            if (f.Shoots || !GrabSystem.Takes(world, f.Slot) || MathF.Abs(world.Characters.Next[f.Slot].Position.Y - hot.Position.Y) > SameGround / 2
                || world.Characters.Cold(f.Slot) is { LastingId: { IsNone: false } key } && key == body.Prey && !Alone.On) continue;
            if (MathF.Abs(f.Local.X) < GrabSystem.Beside && f.Local.Y is > GrabSystem.From and < GrabSystem.To)
            {
                if (prey is not { } best || MathF.Abs(f.Local.X) < MathF.Abs(best.Local.X)) prey = f;
            }
            else if (f.Local.Y > 0 && f.Distance is > GrabSystem.From and < GrabSystem.To - 8 && MathF.Atan2(f.Local.X, f.Local.Y) is var off && MathF.Abs(off) < 62 * Degree && (aside is not { } other || MathF.Abs(off) < MathF.Abs(MathF.Atan2(other.Local.X, other.Local.Y)))) aside = f;
        }
        if (prey is { } it)
        {
            if (tick < body.Ready || combat.ModMoveBlockOf(world, body.Id) != ModMoveBlock.None) return body.Ready - tick < 45;
            if (GrabSystem.Plan(world, hot.Position, body.Yaw, size, foes.Select(f => world.Characters.Next[f.Slot].Position), forced is GrabLeft or GrabRight ? forced == GrabLeft : null) is not { } plan) return false;
            body.Doing = Doing.Standing;
            Begin(world, body, plan.Left ? GrabLeft : GrabRight, foes, false, size, tick);
            (body.Grabbed, body.Faced[it.Slot]) = (tick, tick);
            var at = world.Characters.Next[it.Slot].Position;
            body.Place = new(at.X, at.Z);
            return true;
        }
        // Two steps for it at the most, then for four seconds none.
        if (aside is not { } to || tick < body.TurnReady || body.Ready - tick > 45 || tick - body.Aimed < 120 && !(tick - body.Aimed < 45 && !body.Twice)) return false;
        body.Twice = tick - body.Aimed < 45;
        body.Aimed = tick;
        Face(body, MathF.Atan2(to.Local.X, to.Local.Y), tick, body.Twice ? MathF.Tau : TurnFrom);
        return body.Doing == Doing.Turning;
    }

    /// <summary>For other mods: the place the grab under way bites at.</summary>
    public static Vector2? PlaceOf(World world, CharacterId id) => Find(world, id) is { Doing: Doing.Attacking } b && Grabs(b.What) ? b.Place : null;

    /// <summary>A tick of the rampage: each of its hits strikes whoever is where the foot, the head or the body comes down, once.</summary>
    void Rage(World world, int s, CharacterCold cold, Body body, int t, float size)
    {
        foreach (var (at, x, z, area) in s_rampage)
        {
            if (t != at) continue;
            foreach (var foe in Foes(world, s, cold, world.Characters.Next[s]))
            {
                if (Vector2.DistanceSquared(foe.Local, new Vector2(x, z) * size) >= area * area) continue;
                body.Hits++;
                Blow(world, s, foe, Away(world, s, foe, new Vector2(x, z) * size), at == s_rampage[^1].Tick ? 5.5f : 4.5f);
            }
        }
    }

    /// <summary>The landing of a jump hits everyone round it on the same ground with no wall between, less the farther off, and throws them outward.</summary>
    bool Lands(World world, int s, Body body, Foe foe, out float speed)
    {
        var (here, there) = (world.Characters.Next[s].Position, world.Characters.Next[foe.Slot].Position);
        float far = Math.Clamp((foe.Distance - Balance.JumpFull) / (Balance.JumpTo - Balance.JumpFull), 0, 1);
        body.Share = 1 - far * (1 - Balance.JumpEdge);
        speed = 4.2f * body.Share;
        return MathF.Abs(there.Y - here.Y) <= SameGround && world.Sight.PlaceOf(foe.Slot) == world.Sight.PlaceOf(s) && world.Walkability.LineOfSight(here, there, 0);
    }

    #endregion

    #region The charge

    /// <summary>In ticks: the length of each charge.</summary>
    static readonly int[] ChargeTicks = [189, 216, 243, 270];

    /// <summary>
    /// In ticks: when in a fight the first may come, the time between two, in the first stage and the second; how long after a shot its shooter still draws one;
    /// the rest after one.
    /// </summary>
    const int FirstCharge = Balance.FirstCharge, ChargeEvery = Balance.ChargeEvery, AngryEvery = Balance.AngryChargeEvery, ShotLasts = 300, ChargeRest = Balance.ChargeRest;

    /// <summary>In world units: how far off a shooter is out of its other attacks' reach, and what the leviathan keeps from a wall or an edge.</summary>
    const float ChargeFrom = 200, Keep = 20;

    /// <summary>
    /// In the model's units: half the width in which it runs people over (its front feet are 32 to each side), half the width it needs of the ground, and how far
    /// its head and its front feet are before its middle.
    /// </summary>
    public const float Lane = 31, Wide = 47, Front = 112, Toes = 65;

    /// <summary>How far the leviathan may be off the lane as it winds up, and the ticks of the first stride, in which the rest of the turn is made.</summary>
    const float ChargeAim = 7 * Degree;
    const int StrideFrom = 63, StrideTo = 84;

    /// <summary>
    /// Whether it charges now, or turns towards those it will charge at: the way along which most of the people stand who shot at it in the last while from out of
    /// reach, where the ground is clear.
    /// </summary>
    bool Charge(World world, int s, CharacterCold cold, Body body, List<Foe> foes, long tick, float size, int stage)
    {
        bool bows = body.OnlyShot(tick);
        if (tick - body.Began < (bows ? Balance.BowsFirstCharge : FirstCharge) || tick - body.Grabbed < Attacks[GrabLeft].Ticks + Balance.GrabApart || tick < body.Look) return false;
        if (!body.Again && tick - body.Charged < (bows ? Balance.BowsChargeEvery : stage >= 2 ? AngryEvery : ChargeEvery)) return false;
        var hot = world.Characters.Next[s];
        var far = foes.Where(f => f.Distance > ChargeFrom && body.Shot.TryGetValue(f.Slot, out long shot) && tick - shot <= ShotLasts).ToArray();
        if (far.Length == 0) return false;

        // While it still rests it looks at the ground only now and then.
        var best = tick < body.Ready && tick - body.Looked < 10 ? body.Ahead : null;
        if (best is null) body.Looked = tick;
        string why = "";
        foreach (var aim in best is null ? far.OrderByDescending(f => In(f).Count()).ThenBy(f => f.Distance).ThenBy(f => f.Slot).Take(4).ToArray() : [])
        {
            float yaw = Way(aim), goal = In(aim).Max(f => f.Distance), head = Front * size + Keep;
            int run = Array.FindIndex(ChargeTicks, t => Titans.Way(Array.IndexOf(ChargeTicks, t), t, size) >= goal);
            if (run < 0) run = ChargeTicks.Length - 1;
            {
                // Before a drop its feet must stop, before a wall or a rise its head.
                var (free, drop) = Free(world, hot.Position, yaw, Long(run) + head, size);
                why += $"{aim.Distance:0} off the way is free for {free:0} of {Long(run) + head:0}{(drop ? ", then falls" : "")}; ";
                while (run >= 0 && Long(run) + (drop ? Toes * size + Keep : head) > free) run--;
            }
            if (run < 0 || Long(run) + Front * size < aim.Distance) continue;
            best = (yaw, run);
            break;
        }
        body.Ahead = best;
        if (best is null) Patches.Detail($"leviathan {body.Id.Slot} does not charge: {why}");
        if (best is not { } lane)
        {
            body.Look = tick + (bows ? Balance.BowsLookAgain : Balance.LookAgain);
            return false;
        }

        float off = MathF.IEEERemainder(lane.Yaw - body.Yaw, MathF.Tau);
        if (MathF.Abs(off) > ChargeAim) Face(body, off, tick, ChargeAim);
        else
        {
            body.Doing = Doing.Standing;
            if (tick < body.Ready || combat.ModMoveBlockOf(world, body.Id) != ModMoveBlock.None) return true;
            (body.Doing, body.Start, body.Run, body.From, body.Angle, body.Origin, body.Way) = (Doing.Charging, tick, lane.Run, body.Yaw, off, hot.Position, 0);
            body.Repeats = body.Again;
            body.Again = false;
            body.Acted = tick;
            body.Struck.Clear();
            body.Charges++;
        }
        return true;

        float Long(int run) => Titans.Way(run, ChargeTicks[run], size);
        float Way(Foe f) => body.Yaw + MathF.Atan2(f.Local.X, f.Local.Y);
        IEnumerable<Foe> In(Foe aim)
        {
            var way = Vector2.Normalize(aim.Local);
            return far.Where(f => Vector2.Dot(f.Local, way) > 0 && MathF.Abs(f.Local.X * way.Y - f.Local.Y * way.X) < Lane * size - 10);
        }
    }

    /// <summary>How far a lane is free, and whether what ends it falls away: along its middle, its feet and both edges no wall, no edge, no water it would have to swim in and nothing too steep.</summary>
    public static (float Far, bool Drop) Free(World world, Vector3 from, float yaw, float far, float size)
    {
        const float step = 20;
        var walk = world.Walkability;
        float free = far;
        bool drop = false;
        foreach (float side in (ReadOnlySpan<float>)[0, 0.25f * Wide * size, -0.25f * Wide * size, 0.6f * Wide * size, -0.6f * Wide * size, Wide * size, -Wide * size])
        {
            // Beside its middle it steps over a rock or a bush, but nothing longer.
            float over = side == 0 ? 0 : Over;
            var good = At(0, from.Y);
            float at = 0;
            var before = (Y: good.Y, D: 0f);
            for (float d = step; d <= free; d += step)
            {
                var next = At(d, good.Y);
                bool steep = MathF.Abs(next.Y - before.Y) > Steep * (d - before.D) + 3;
                if (walk.IsWalkable(next.X, next.Z, next.Y) && next.Y > Meitou.Data.World.WorldWater.Height - 10 && !steep && (over > 0 || walk.LineOfSight(good, next)))
                {
                    before = (good.Y, at);
                    (good, at) = (next, d);
                }
                else if (d - at > over)
                {
                    (free, drop) = (at, next.Y < good.Y - 4);
                    break;
                }
            }

            Vector3 At(float d, float near)
            {
                var p = Shape.Local(from, yaw, side, d);
                return new Vector3(p.X, walk.GroundHeight(p.X, p.Y, near), p.Y);
            }
        }
        // And its body gets through: a small rock can lie between those lines.
        var body = from;
        for (float d = Stride; d <= free; d += Stride)
        {
            var to = Shape.Local(from, yaw, 0, d);
            if (!Goes(world, ref body, to - new Vector2(body.X, body.Z), out _)) return (d - step, false);
        }
        return (free, drop);
    }

    /// <summary>How much the ground may rise or fall, over its length, and how long a rock beside its middle it steps over.</summary>
    const float Steep = 0.27f, Over = 40;

    /// <summary>In world units: how far a charge goes in a tick at the most, and how much room its middle needs.</summary>
    const float Stride = 7.5f, Middle = 27;

    /// <summary>Moves a body one step over the ground; false, and unmoved, when something keeps it back.</summary>
    static bool Goes(World world, ref Vector3 at, Vector2 step, out float missing)
    {
        var moved = world.Walkability.Slide(at, step, Middle);
        missing = (moved - step).Length();
        float x = at.X + moved.X, z = at.Z + moved.Y;
        if (missing > 3 || !world.Walkability.IsWalkable(x, z, at.Y)) return false;
        at = new Vector3(x, world.Walkability.GroundHeight(x, z, at.Y), z);
        return true;
    }

    /// <summary>A tick of the charge: whoever its front reaches in the lane is struck once and thrown aside. The body itself is moved at the end of the tick.</summary>
    void Run(World world, int s, CharacterCold cold, Body body, List<Foe> foes, long tick, float size, int stage)
    {
        int t = (int)(tick - body.Start);
        float yaw = body.From + body.Angle * Math.Clamp((t - StrideFrom) / (float)(StrideTo - StrideFrom), 0, 1);
        body.Yaw = yaw;
        bool over = t >= ChargeTicks[body.Run];
        if (over || combat.ModMoveBlockOf(world, body.Id) != ModMoveBlock.None)
        {
            End(body, tick, !over, stage);
            return;
        }
        if (Titans.Way(body.Run, t, size) - Titans.Way(body.Run, t - 1, size) < 1) return;
        var hot = world.Characters.Next[s];
        var lane = Shape.Forward(body.From + body.Angle);
        foreach (var foe in Foes(world, s, cold, hot))
        {
            // By the lane it was set on, not by where it looks in its first stride.
            var at = world.Characters.Next[foe.Slot].Position;
            var d = new Vector2(at.X - body.Origin.X, at.Z - body.Origin.Z);
            float side = d.X * lane.Y - d.Y * lane.X, ahead = Vector2.Dot(d, lane) - body.Way;
            if (body.Struck.Contains(foe.Slot) || MathF.Abs(side) > Lane * size || ahead > Front * size || ahead < -70) continue;
            body.Struck.Add(foe.Slot);
            body.Hits++;
            Blow(world, s, foe, Vector2.Normalize(Shape.Turned(body.From + body.Angle, side >= 0 ? 1 : -1, 0.6f)), 9);
        }
    }

    /// <summary>Moves a charging leviathan along its lane; false when something keeps it back.</summary>
    bool Along(World world, Body body, ref CharacterHot hot, float size)
    {
        float yaw = body.From + body.Angle, way = Titans.Way(body.Run, world.Tick - body.Start, size);
        var to = Shape.Local(body.Origin, yaw, 0, way);
        body.Way = way;
        var step = to - new Vector2(hot.Position.X, hot.Position.Z);
        if (step.LengthSquared() < 1e-4f) return true;
        if (!Goes(world, ref hot.Position, step, out float missing))
        {
            Patches.Detail($"leviathan {body.Id.Slot} stops its charge {way:0} along at {hot.Position}: something is in its way ({missing:0.0} of {step.Length():0.0})");
            return false;
        }
        return true;
    }

    void End(Body body, long tick, bool early, int stage)
    {
        (body.Doing, body.Charged, body.Acted) = (Doing.Standing, tick, tick);
        body.Ready = body.TurnReady = tick + ChargeRest;
        if (early) body.Cut++;
        // In the second stage every other charge is followed by one more, unless they come often anyway.
        body.Again = stage >= 2 && !body.OnlyShot(tick) && !body.Repeats && (body.Charges & 1) == 0;
    }

    #endregion

    #region From the ground

    /// <summary>
    /// Down for good but awake: it strikes whoever is before it, one kind after the other, and between two strikes, or when nobody is, pulls itself towards the
    /// nearest who shoots, or else the nearest at all.
    /// </summary>
    void Lie(World world, int s, CharacterCold cold, Body body, long since)
    {
        long tick = world.Tick;
        ref var hot = ref world.Characters.Next[s];
        float size = Shape.Size(cold);
        if (body.Doing == Doing.Attacking && !FromGround(body.What) || body.Doing is not (Doing.Attacking or Doing.Standing))
            (body.Doing, body.Ready) = (Doing.Standing, tick + 30);
        if (body.Start < since) (body.Start, body.Ready, body.TurnReady) = (since, Math.Max(body.Ready, since + 30), Math.Max(body.TurnReady, since + 30));
        cold.PursuitPaused = body.Held = true;
        if (body.Doing == Doing.Attacking)
        {
            int t = (int)(tick - body.Start);
            var attack = Attacks[body.What];
            if (Pulls(body.What)) body.Yaw = body.From + Turned(body.What, t);
            if (body.What == Thrash && t == ThrashAgain) body.Struck.Clear();
            if (!Broad(body.What) && t >= attack.Blow && t <= attack.BlowEnd || body.What == Thrash && t == ThrashAgain) Hit(world, s, cold, body, attack, t, size);
            if (t < attack.Ticks) return;
            (body.Doing, body.Acted) = (Doing.Standing, tick);
            if (Pulls(body.What)) body.TurnReady = tick + Balance.CrawlRest;
            else (body.Ready, body.TurnReady) = (tick + GroundRest, tick + Balance.CrawlAfter);
            return;
        }
        if (tick < body.Ready && tick < body.TurnReady) return;
        var foes = Foes(world, s, cold, hot);
        if (foes.Count == 0) return;
        body.Fought = tick;
        if (Force >= 0)
        {
            if (!FromGround(Force)) return;
            Begin(world, body, Force, foes, false, size, tick);
            Force = -1;
            return;
        }
        int best = -1, most = 0;
        for (int a = GroundSweep; a <= Thrash; a++)
        {
            int n = foes.Count(f => Reaches(a, f.Local, size));
            if (n > 0 && a != body.Last) n += 100;
            if (n > most) (best, most) = (a, n);
        }
        if (best >= 0 && tick >= body.Ready)
        {
            Begin(world, body, best, foes, false, size, tick);
            return;
        }
        if (tick < body.TurnReady || tick < body.Look) return;
        var shooters = foes.Where(f => f.Shoots).ToArray();
        if (best >= 0 && (shooters.Length == 0 || shooters.Any(f => Reaches(GroundSweep, f.Local, size) || Reaches(Thrash, f.Local, size)))) return;
        // The nearest it can come before in a few pulls: whoever stands close beside it is inside its turn.
        var near = (shooters.Length > 0 ? shooters : [.. foes]).OrderBy(f => f.Distance).ThenBy(f => f.Slot).Take(6).ToArray();
        var goal = near[Math.Max(0, Array.FindIndex(near, f => Way(f.Local, 4, size) >= 0))];
        int pull = Pull(world, body, hot, goal, tick, size);
        if (pull < 0) body.Look = tick + 90;
        else Begin(world, body, pull, foes, false, size, tick);
    }

    /// <summary>The lunge or the pull that brings it nearest to the way to <paramref name="goal"/>, over free ground as for a charge; -1: none is free.</summary>
    int Pull(World world, Body body, in CharacterHot hot, Foe goal, long tick, float size)
    {
        float ahead = goal.Local.Y - Front * size, off = MathF.Atan2(goal.Local.X, goal.Local.Y);
        var from = hot.Position;
        if (tick - body.Lunged >= (body.OnlyShot(tick) ? Balance.BowsLungeEvery : Balance.LungeEvery) && ahead > LungeLeast && ahead < PullWay(Lunge, Attacks[Lunge].Ticks, size) && MathF.Abs(goal.Local.X) < Lane * size && Clear(Lunge)) return Lunge;
        // Far off to its side or behind it: nearly on the spot it turns twice as far as in any pull.
        if (MathF.Abs(off) > WideFrom && goal.Distance > WideLeast && (off > 0 ? WideLeft : WideRight) is var wide && Clear(wide)) return wide;
        // The first step of the shortest way that brings its head to them; from somebody close beside it it must get away first, or it would go round him for ever;
        // but no farther than two pulls, for whoever keeps at its side.
        int first = Way(goal.Local, 4, size);
        if (first < 0 && goal.Distance < 330 && MathF.Abs(off) > GroundAngle && (body.Last, body.Before) != (Crawl, Crawl)) first = Crawl;
        var order = new[] { Crawl, CrawlLeft, CrawlRight }.OrderBy(a => a == first ? -1 : MathF.Abs(MathF.IEEERemainder(off - Turned(a, Attacks[a].Ticks), MathF.Tau))).ToArray();
        foreach (int pull in order)
        {
            if (Clear(pull)) return pull;
            // Rather a turn on the spot than a way that leads away from him, if its head has room there.
            if (pull != order[0] || pull == Crawl || MathF.Abs(off) < 60 * Degree || Free(world, from, body.Yaw + Turned(pull, Attacks[pull].Ticks), Front * size, size).Far < Front * size - 20) continue;
            Patches.Detail($"leviathan {body.Id.Slot} turns to the {(pull == CrawlLeft ? "left" : "right")} on the spot");
            body.Stuck = true;
            return pull;
        }
        // Shut in: it turns on the spot, to the side where the way is free soonest.
        float need = PullWay(Crawl, Attacks[Crawl].Ticks, size) + Front * size + Keep;
        for (int n = 1; n * PullTurn < MathF.PI; n++)
            foreach (int side in (ReadOnlySpan<int>)[off > 0 ? CrawlLeft : CrawlRight, off > 0 ? CrawlRight : CrawlLeft])
                if (Free(world, from, body.Yaw + n * Turned(side, Attacks[side].Ticks), need, size).Far >= need - 20)
                {
                    Patches.Detail($"leviathan {body.Id.Slot} is shut in and turns to the {(side == CrawlLeft ? "left" : "right")} on the spot: free after {n} pulls");
                    body.Stuck = true;
                    return side;
                }
        return -1;

        // Before a drop its feet must stop, before a wall or a rise its head.
        bool Clear(int pull)
        {
            float way = PullWay(pull, Attacks[pull].Ticks, size), head = way + Front * size + Keep;
            var (free, drop) = Free(world, from, body.Yaw + 0.7f * Turned(pull, Attacks[pull].Ticks), head, size);
            if (free >= head - 20 || drop && free >= way + Toes * size + Keep)
            {
                // And where it ends there must be room for its head too: a turn swings it to the side.
                if (pull is Crawl or Lunge) return true;
                var step = Path(pull, Attacks[pull].Ticks, size);
                var to = Shape.Turned(body.Yaw, step.X, step.Y);
                var end = new Vector3(from.X + to.X, 0, from.Z + to.Y);
                end.Y = world.Walkability.GroundHeight(end.X, end.Z, from.Y);
                (free, drop) = Free(world, end, body.Yaw + Turned(pull, Attacks[pull].Ticks), head = Front * size, size);
                if (free >= head - 20 || drop && free >= Toes * size) return true;
            }
            Patches.Detail($"leviathan {body.Id.Slot} has no room for a {Attacks[pull].Name}: free for {free:0} of {head:0}{(drop ? ", then falls" : "")}");
            return false;
        }
    }

    /// <summary>The first of the fewest pulls (no more than <paramref name="most"/>) after which its sweep reaches a place; -1: more are needed.</summary>
    static int Way(Vector2 goal, int most, float size)
    {
        for (int n = 1; n <= most; n++)
            foreach (int first in (ReadOnlySpan<int>)[Crawl, goal.X > 0 ? CrawlLeft : CrawlRight, goal.X > 0 ? CrawlRight : CrawlLeft])
                if (Gets(After(goal, first), n - 1)) return first;
        return -1;

        Vector2 After(Vector2 at, int pull) => Off(at - Path(pull, Attacks[pull].Ticks, size), Turned(pull, Attacks[pull].Ticks));

        bool Gets(Vector2 at, int left)
        {
            if (left == 0) return Reaches(GroundSweep, at, size);
            for (int pull = Crawl; pull <= CrawlRight; pull++)
                if (Gets(After(at, pull), left - 1)) return true;
            return false;
        }
    }

    /// <summary>Where the pull under way will leave it and how it lies then; null: none is.</summary>
    public static (Vector3 At, float Yaw)? PullOf(World world, CharacterId id)
    {
        if (Find(world, id) is not { Doing: Doing.Attacking } b || !Pulls(b.What)) return null;
        var cold = world.Characters.Cold(id.Slot)!;
        int ticks = Attacks[b.What].Ticks;
        float yaw = b.From + Turned(b.What, ticks);
        if (b.Blocked) return (world.Characters.Next[id.Slot].Position, yaw);
        var way = Path(b.What, ticks, Shape.Size(cold));
        var to = Shape.Turned(b.From, way.X, way.Y);
        return (b.Origin + new Vector3(to.X, 0, to.Y), yaw);
    }

    /// <summary>Moves it along in a pull. What keeps it back ends the way, not the clip: it goes on pulling on the spot.</summary>
    void Drag(World world, Body body, ref CharacterHot hot, float size)
    {
        float t = world.Tick - body.Start;
        if (body.Blocked || t <= 0 || t > Attacks[body.What].Ticks) return;
        float way = PullWay(body.What, t, size) - PullWay(body.What, t - 1, size);
        if (MathF.Abs(way) < 1e-3f) return;
        if (Goes(world, ref hot.Position, Shape.Forward(body.From + Turned(body.What, t - 0.5f)) * way, out _)) return;
        body.Blocked = true;
        body.Cut++;
        Patches.Detail($"leviathan {body.Id.Slot} stops its {Attacks[body.What].Name} {PullWay(body.What, t, size):0} along at {hot.Position}: something is in its way");
    }

    /// <summary>The clip of an attack from the ground; null: none is under way.</summary>
    public static CombatMove? Ground(World world, CharacterId id, long tick) => Find(world, id) is { Doing: Doing.Attacking } b && FromGround(b.What)
        ? CombatMove.Clip(Titans.Clip(Attacks[b.What].Clip), Along(b.What, tick - b.Start)) : null;

    #endregion

    #region Hits

    void Hit(World world, int s, CharacterCold cold, Body body, Attack attack, int t, float size)
    {
        var hot = world.Characters.Next[s];
        foreach (var foe in Foes(world, s, cold, hot))
        {
            if (body.Struck.Contains(foe.Slot) || !Pulls(body.What) && !Reaches(body.What, foe.Local, size, body.Near)) continue;
            if (Pulls(body.What) && (PullWay(body.What, t, size) - PullWay(body.What, t - 1, size) < 0.4f || !Before(body.What, foe.Local, size))) continue;
            // The head comes past from the left to the right.
            if (body.What == GroundSweep && MathF.Atan2(foe.Local.X, foe.Local.Y) > GroundAngle * (2 * (t - attack.Blow + 1f) / (attack.BlowEnd - attack.Blow + 1) - 1)) continue;
            if (body.What == Sweep && (body.Near ? MathF.Atan2(foe.Local.X, foe.Local.Y) < SweepNearAngle * (1 - 2 * (t - attack.Blow + 1f) / (attack.BlowEnd - attack.Blow + 1))
                : MathF.Abs(MathF.Atan2(foe.Local.X, foe.Local.Y) - SweepAt(t)) > SweepWide)) continue;
            float speed = 5;
            if (body.What == Jump && !Lands(world, s, body, foe, out speed)) continue;
            body.Struck.Add(foe.Slot);
            body.Hits++;
            // Out of its way, to the side he stands on.
            if (Pulls(body.What)) Blow(world, s, foe, Vector2.Normalize(Shape.Turned(hot.Yaw, foe.Local.X >= 0 ? 1 : -1, 0.5f)), 7);
            else Blow(world, s, foe, body.What == Jump ? Shape.Turned(hot.Yaw, foe.Local.X, foe.Local.Y) / MathF.Max(1, foe.Distance) : body.What is Sweep or GroundSweep
                ? Vector2.Normalize(Shape.Turned(hot.Yaw, foe.Local.X, foe.Local.Y) / MathF.Max(1, foe.Distance) + Shape.Turned(hot.Yaw, body.What == Sweep ? -0.8f : 0.8f, 0)) : Away(world, s, foe, Center(body.What) * size), speed);
            body.Share = 1;
        }
    }

    /// <summary>The middle of where an attack's feet or head come down.</summary>
    static Vector2 Center(int attack)
    {
        var (sum, n) = (Vector2.Zero, 0);
        foreach (var (a, x, z, _) in s_feet)
            if (a == attack) (sum, n) = (sum + new Vector2(x, z), n + 1);
        return n > 0 ? sum / n : Vector2.Zero;
    }

    /// <summary>The way from a place under it to where somebody stands, in the world.</summary>
    static Vector2 Away(World world, int s, Foe foe, Vector2 from)
    {
        var to = foe.Local - from;
        return Shape.Turned(world.Characters.Next[s].Yaw, to.X, to.Y) is var way && way.LengthSquared() > 1 ? Vector2.Normalize(way) : Shape.Forward(world.Characters.Next[s].Yaw);
    }

    /// <summary>One blow, which knocks whom it hits off his feet, <paramref name="way"/> along the ground.</summary>
    void Blow(World world, int s, Foe foe, Vector2 way, float speed)
    {
        var (titan, who) = (world.Characters.IdOf(s), world.Characters.IdOf(foe.Slot));
        knocks.Before(world, titan, who);
        rules.Striking(world.Characters.IdOf(s));
        combat.Execute(world, s, foe.Slot, (int)(world.Tick & 0xFFFF));
        rules.Landing(world, world.Characters.IdOf(s));
        knocks.After(world, who, way, speed);
    }

    /// <summary>What its own blows do; the game would take it from its bite.</summary>
    public void HitLanding(World world, ref PendingHit hit)
    {
        if (_bodies.TryGetValue(hit.Victim.Slot, out var struck) && struck.Id == hit.Victim)
            if (hit.Source == CombatHitSource.Projectile) struck.Shot[hit.Attacker.Slot] = world.Tick;
            else struck.Melee = world.Tick;
        if (hit.Source != CombatHitSource.Execution || !_bodies.TryGetValue(hit.Attacker.Slot, out var body) || body.Id != hit.Attacker) return;
        var (blunt, cut) = body.Doing == Doing.Charging ? Balance.Charge : body.Doing == Doing.Attacking ? (Attacks[body.What].Blunt, Attacks[body.What].Cut) : (0, 0);
        if (body.What == Thrash && world.Tick - body.Start >= ThrashAgain) (blunt, cut) = (blunt / 2, cut / 2);
        float by = body.Share * Balance.Harm * _damage;
        if (blunt > 0) hit.Packet = new DamagePacket(cut * by, blunt * by, 0, 0, 1, 0.2f);
    }

    /// <summary>Hits do not stagger it while it fights its own way.</summary>
    public BlowReactionKind Reaction(World world, in BlowReactionAsk ask) =>
        _bodies.TryGetValue(ask.Victim.Slot, out var b) && b.Id == ask.Victim ? BlowReactionKind.None : ask.Kind;

    #endregion

    static void Release(CharacterCold cold, Body body)
    {
        if (!body.Held) return;
        body.Held = false;
        cold.SpeedCaps.Remove(Cap);
        cold.PursuitPaused = false;
        cold.Orders &= ~CharacterOrders.Block;
        if (cold.Steer is { } steer) steer.Active = false;
    }

    /// <summary>The end of the tick: its heading is what this system made it, and the game's own walk turns it no faster than it may.</summary>
    public void SlowWorld(World world)
    {
        var table = world.Characters;
        foreach (var body in _bodies.Values)
        {
            if (!table.TryResolveNext(body.Id, out int s)) continue;
            ref var hot = ref table.Next[s];
            // The game pushes bodies that stand close apart; one of its weight that neither walks nor pulls itself along stays where it is.
            bool still = body.Held ? body.Doing is Doing.Standing or Doing.Turning || body.Doing == Doing.Attacking && !Pulls(body.What) : hot.Task == (byte)CharacterTask.Idle && (hot.Flags & (ushort)MoveFlags.AnyPath) == 0;
            if (still && Vector2.Distance(new(hot.Position.X, hot.Position.Z), new(body.Stood.X, body.Stood.Z)) < Pushed) hot.Position = body.Stood;
            if (body.Doing == Doing.Charging && table.Cold(s) is { } running && !Along(world, body, ref hot, Shape.Size(running))) End(body, world.Tick, true, FallSystem.Broken(world, body.Id));
            if (body.Doing == Doing.Attacking && Pulls(body.What) && table.Cold(s) is { Medical.Dead: false } crawling) Drag(world, body, ref hot, Shape.Size(crawling));
            if (body.Held || FallSystem.Busy(world, body.Id)) hot.Yaw = body.Yaw;
            else
            {
                float top = Limit * Degree / 30, off = MathF.IEEERemainder(hot.Yaw - body.Yaw, MathF.Tau);
                hot.Yaw = body.Yaw += Math.Clamp(off, -top, top);
            }
            body.Stood = hot.Position;
            // The drawing takes its facing inside the tick, before this.
            if (table.Cold(s)?.Animation is { HasDrawYaw: true } drawn) drawn.DrawYaw = body.Yaw;
        }
    }

    /// <summary>In ticks: how long the clip is in which it stands in a fight. It goes on where it began.</summary>
    const int Stand = 240;

    /// <summary>The clip of an attack, of a turning step or of standing in a fight; asked on any thread, from state the last tick left.</summary>
    public static CombatMove? Clip(World world, CharacterId id, long tick)
    {
        if (!s_worlds.TryGetValue(world, out var system)) return null;
        if (!system._bodies.TryGetValue(id.Slot, out var body) || body.Id != id) return null;
        return body.Doing switch
        {
            Doing.Attacking when !FromGround(body.What) => CombatMove.Clip(Titans.Clip(Attacks[body.What].Clip), Along(body, tick - body.Start)),
            Doing.Charging => CombatMove.Clip(Titans.Clip(Titans.Charge + body.Run), Math.Clamp((tick - body.Start) / (float)ChargeTicks[body.Run], 0, 1)),
            Doing.Turning => CombatMove.Clip(Titans.Clip(body.What), Stepped(body, tick)),
            Doing.Standing when body.Calm != FallSystem.Titan.Never => CombatMove.Clip(Titans.Clip(Titans.Stand), Math.Max(0, tick - body.Calm) % Stand / (float)Stand),
            _ => null,
        };
    }

    public void Hash(ref StateHasher hasher)
    {
        hasher.Add(_damage);
        foreach (var b in _bodies.Values)
        {
            hasher.Add(b.Id);
            hasher.Add((int)b.Doing);
            hasher.Add(b.What);
            hasher.Add(b.Yaw);
            hasher.Add(b.From);
            hasher.Add(b.Start);
            hasher.Add(b.CameOn);
            hasher.Add(b.GoesOn);
            hasher.Add(b.Ready);
            hasher.Add(b.Last);
            hasher.Add(b.Run);
            hasher.Add(b.Way);
            hasher.Add(b.Charged);
            hasher.Add(b.Melee);
            hasher.Add(b.Jumped);
            hasher.Add(b.Raged);
            hasher.Add(b.Angry);
            hasher.Add(b.Lunged);
            hasher.Add(b.Grabbed);
            hasher.Add(b.Missed);
            hasher.Add(b.Blocked);
            hasher.Add(b.Stuck);
        }
    }
}
