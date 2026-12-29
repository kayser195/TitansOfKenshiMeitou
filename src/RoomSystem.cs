using System.Numerics;
using Meitou.Simulation;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Movement;

namespace TitansOfKenshiMeitou;

/// <summary>
/// The room under the leviathan. The game keeps people out of a circle round its middle, which fills the whole gap between its legs; here that circle is taken
/// away, and what is solid is the body as it is drawn: its feet while it stands, all of it while it lies or crawls. Whoever walks against it goes along it, and
/// whoever is inside it, because it has come down on him, is moved out the nearest way.
/// </summary>
public sealed class RoomSystem(LifeSystem lives) : ITickSystem, IStateHashed
{
    /// <summary>A round piece of the body on the ground.</summary>
    public readonly record struct Disc(Vector2 At, float Radius);

    /// <summary>In world units: the room a person takes; the farthest anybody is moved in a tick; how deep somebody who walks still goes along the edge.</summary>
    const float Person = 3, Most = 4, Shallow = 9;

    /// <summary>In world units: what hangs higher than this over the ground is over people's heads.</summary>
    const float Head = 20;

    /// <summary>In world units: how near his place at a part a fighter is let be.</summary>
    const float AtPlace = 9;

    /// <summary>A footprint of none: 0 would count as 4.</summary>
    const float None = 0.01f;

    static volatile Dictionary<CharacterId, Disc[]> s_discs = [];

    /// <summary>What was solid of a leviathan at the end of the last tick.</summary>
    public static Disc[] Of(CharacterId titan) => s_discs.GetValueOrDefault(titan) ?? [];

    /// <summary>Somebody against a body or in it: on which side he goes round it (1: left), the way out, since when, and when last.</summary>
    sealed class Way
    {
        public CharacterId Who;
        public int Side;
        public Vector2? Out;
        public long Since, Last;
        public float Fast;
    }

    readonly SortedDictionary<int, Way> _ways = [];

    public void Inputs(World world, IReadOnlyList<SimCommand> commands)
    {
        foreach (var life in lives.Here)
            if (world.Characters.TryResolveNext(life.Id, out int t) && world.Characters.Cold(t) is { Race: { } race } cold && cold.RecordId == Titans.C)
                cold.FootprintRadius = !life.Buried(world.Tick) && cold.Medical is { Dead: false } ? None : race.PathfindFootprintRadius;
    }

    public void SlowWorld(World world)
    {
        var table = world.Characters;
        var all = new Dictionary<CharacterId, Disc[]>();
        foreach (var life in lives.Here)
            {
                if (life.Buried(world.Tick) || !table.TryResolveNext(life.Id, out int t) || table.Cold(t) is not { Medical: { Dead: false } } cold || cold.RecordId != Titans.C) continue;
                var discs = all[life.Id] = Solid(world, t, cold);
                float size = Shape.Size(cold), far = 170 * size;
                var at = table.Next[t].Position;
                for (int s = 0; s < table.HighWater; s++)
                    if (s != t && table.Next[s].Alive && Vector3.DistanceSquared(table.Next[s].Position, at) < far * far) Keep(world, s, new(at.X, at.Z), discs);
            }
        s_discs = all;
        foreach (int gone in _ways.Where(w => world.Tick - w.Value.Last > 15).Select(w => w.Key).ToArray()) _ways.Remove(gone);
    }

    #region What is solid

    /// <summary>
    /// The chains of <see cref="Shape"/>'s points, how thick the body is there near the ground (for the chest and belly: lying and collapsed), and whether it is a
    /// part that is over people's heads as long as it stands. As where the fighters stand round it was measured on the drawn body.
    /// </summary>
    static readonly (int From, int To, float Radius, float Flat, bool Trunk)[] s_solid =
    [
        (1, 2, 9, 9, false), (2, 3, 9, 9, false), (5, 6, 9, 9, false), (6, 7, 9, 9, false), (9, 10, 10, 10, false), (10, 11, 8, 10, false), (13, 14, 10, 10, false), (14, 15, 8, 10, false),
        (16, 17, 14, 14, false), (17, 18, 14, 14, false), (19, 16, 18, 22, true), (20, 19, 20, 27, true), (21, 20, 22, 32, true), (21, 22, 22, 32, true),
    ];

    /// <summary>In the model's units: with its back lower than this its chest and belly are on the ground, or so low that nobody fits under them.</summary>
    const float Sunk = 64;

    static Disc[] Solid(World world, int t, CharacterCold cold)
    {
        var id = world.Characters.IdOf(t);
        var figure = Shape.FigureOf(world, t, cold, world.Characters.Next[t]);
        float size = figure.Size, ground = figure.At.Y;
        bool down = FallSystem.Falling(world, id) || cold.Medical!.Incapacitated, flat = FallSystem.PostureOf(world, id) == Posture.Collapsed;
        var discs = new List<Disc>();
        foreach (var (from, to, radius, wide, trunk) in s_solid)
        {
            if (!down && from is not (2 or 6 or 10 or 14)) continue;   // standing: its feet
            var (a, b) = (figure.World[from], figure.World[to]);
            float thick = (flat ? wide : radius) * size;
            int steps = Math.Clamp((int)MathF.Ceiling(Vector2.Distance(new(a.X, a.Z), new(b.X, b.Z)) / thick), 1, 6);
            for (int n = 0; n <= steps; n++)
            {
                var p = Vector3.Lerp(a, b, n / (float)steps);
                if (trunk ? p.Y - ground < Sunk * size : p.Y - ground - radius * size < Head) discs.Add(new(new(p.X, p.Z), thick + Person));
            }
        }
        return [.. discs];
    }

    #endregion

    #region People at it

    void Keep(World world, int s, Vector2 middle, Disc[] discs)
    {
        var table = world.Characters;
        ref var hot = ref table.Next[s];
        var me = new Vector2(hot.Position.X, hot.Position.Z);
        var (disc, deep) = Deepest(discs, me);
        if (deep <= 0) return;
        if (table.Cold(s) is not { Medical: { Incapacitated: false }, ModHold: null, InSomething: HeldState.None, Aboard: null, Gunning: null, IsImprisoned: false } cold || !cold.CarriedBy.IsNone || Titans.Is(cold.RecordId)) return;
        // A fighter at his place strikes from there, however the part moves under his blade.
        if (StandSystem.PlaceOf(cold) is { } place && Vector2.Distance(place.At, me) < AtPlace) return;

        var who = table.IdOf(s);
        if (!_ways.TryGetValue(s, out var way) || way.Who != who) _ways[s] = way = new Way { Who = who, Since = world.Tick };
        way.Last = world.Tick;
        var before = table.Previous[s].Position;
        var step = me - new Vector2(before.X, before.Z);
        bool walks = step.LengthSquared() > 0.04f && new Vector2(hot.Velocity.X, hot.Velocity.Z).LengthSquared() > 1;
        // On his own way out he is left alone.
        if (walks && step.LengthSquared() > 0.5f && Deepest(discs, me - step).Deep > deep + 0.3f) return;
        if (walks && deep < Shallow && Along(world, ref hot, before, step, disc, discs, middle, way)) return;

        if (way.Out is not { } goal || Deepest(discs, goal).Deep > 0) way.Out = goal = Free(world, hot.Position, discs) ?? me + Unit(me - disc.At) * (deep + 1);
        way.Fast = MathF.Min(Most, way.Fast + 0.5f);
        var to = goal - me;
        float left = to.Length();
        if (left > 1e-3f) Put(world, ref hot, me + to / left * MathF.Min(left, way.Fast), true);
        // Where he was told to go lies under it: he stays at its edge.
        if (walks && world.Tick - way.Since > 45 && cold.IsPlayer && hot.Task == (byte)CharacterTask.GoTo && Deepest(discs, hot.Goal).Deep > 0 && deep < Shallow)
        {
            world.Defer(new StopCommand([who]) { Tick = world.Tick + 1 });
            _ways.Remove(s);
        }
    }

    /// <summary>One who walks against it goes along its edge as fast as he walks, always round the same side, so that he comes past.</summary>
    static bool Along(World world, ref CharacterHot hot, Vector3 before, Vector2 step, Disc disc, Disc[] discs, Vector2 middle, Way way)
    {
        var from = new Vector2(before.X, before.Z);
        var ahead = Unit(step);
        if (way.Side == 0)
        {
            // Round a foot the shorter way; round a body that lies there away from its middle.
            var past = (discs.Length > 8 ? middle : disc.At) - from;
            way.Side = past.X * ahead.Y - past.Y * ahead.X > 0 ? 1 : -1;
        }
        way.Out = null;
        way.Fast = 0;
        var outward = Unit(from - disc.At);
        // Turned a quarter to the left, or to the right.
        var along = new Vector2(outward.Y, -outward.X) * way.Side;
        if (Vector2.Dot(along, ahead) < -0.7f) along = -along;
        foreach (float lift in (ReadOnlySpan<float>)[0, 0.35f, 0.8f])
        {
            var to = from + Unit(along + outward * lift) * MathF.Min(step.Length(), Most);
            var (d, deep) = Deepest(discs, to);
            if (deep > 0) to = d.At + Unit(to - d.At) * (d.Radius + 0.05f);
            if (Vector2.Distance(to, from) <= Most + 1 && Deepest(discs, to).Deep <= 0.1f && Put(world, ref hot, to, false)) return true;
        }
        return false;
    }

    /// <summary>The nearest place outside of it where one can stand.</summary>
    static Vector2? Free(World world, Vector3 at, Disc[] discs)
    {
        var me = new Vector2(at.X, at.Z);
        Vector2? spare = null;
        for (float far = 4; far < 260; far += 6)
            for (int n = 0; n < 24; n++)
            {
                var (sin, cos) = MathF.SinCos(n * MathF.Tau / 24);
                var to = me + new Vector2(sin, cos) * far;
                if (Deepest(discs, to).Deep > -1) continue;
                float y = world.Walkability.GroundHeight(to.X, to.Y, at.Y);
                if (!world.Walkability.IsWalkable(to.X, to.Y, y)) continue;
                if (world.Walkability.LineOfSight(at, new Vector3(to.X, y, to.Y), 0)) return to;
                spare ??= to;
            }
        return spare;
    }

    static bool Put(World world, ref CharacterHot hot, Vector2 to, bool anyway)
    {
        float y = world.Walkability.GroundHeight(to.X, to.Y, hot.Position.Y);
        if (!anyway && !world.Walkability.IsWalkable(to.X, to.Y, y)) return false;
        hot.Position = new Vector3(to.X, y, to.Y);
        return true;
    }

    static (Disc Disc, float Deep) Deepest(Disc[] discs, Vector2 at)
    {
        (Disc, float) most = (default, float.MinValue);
        foreach (var d in discs)
            if (d.Radius - Vector2.Distance(d.At, at) is var deep && deep > most.Item2) most = (d, deep);
        return most;
    }

    static Vector2 Unit(Vector2 v) => v.LengthSquared() > 1e-6f ? Vector2.Normalize(v) : Vector2.UnitY;

    #endregion

    public void Hash(ref StateHasher hasher)
    {
        foreach (var w in _ways.Values)
        {
            hasher.Add(w.Who);
            hasher.Add(w.Side);
            hasher.Add(w.Since);
        }
    }
}
