using System.Numerics;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;

namespace TitansOfKenshiMeitou;

/// <summary>
/// Where a leviathan's parts are, for the fight: the simulation knows only its middle and its heading. In the model's own units (x to its left, z ahead
/// of it, y up); a body is drawn at its size times these. <c>poses.txt</c> holds the parts' middle lines, measured as they are drawn, through the lying
/// down and through each attack; a clip not in it counts as standing.
/// </summary>
public static class Shape
{
    /// <summary>The legs come first in <see cref="Titans.Parts"/>.</summary>
    public const int Legs = 4;

    #region Where fighters stand

    /// <summary>A place fighters gather at: its part, where it is, how thick the part is there, the way to its free side and how far round it is free.</summary>
    public readonly record struct Spot(int Part, float X, float Z, float Radius, float OutX, float OutZ, float Free);

    /// <summary>Standing: one at each leg. The other parts are out of reach.</summary>
    static readonly Spot[] s_standing = [new(0, 31, 45, 9, 31, 45, 2.1f), new(1, -33, 44, 9, -33, 44, 2.1f), new(2, 38.5f, -12, 8, 38.5f, -12, 2.1f), new(3, -40.5f, -12, 8, -40.5f, -12, 2.1f)];

    /// <summary>Lying: the legs where they come to rest, round the snout, and at both sides of the chest and the belly.</summary>
    static readonly Spot[] s_lying =
    [
        new(0, 33, 76, 10, 1, 0.4f, 1.3f), new(1, -34, 75, 10, -1, 0.4f, 1.3f), new(2, 41, -38, 13, 1, -0.2f, 1.6f), new(3, -42, -44, 13, -1, -0.2f, 1.6f),
        new(4, 0, 114, 15, 0, 1, 1.5f), new(5, 8, 36, 12, 1, 0, 0.8f), new(5, -8, 36, 12, -1, 0, 0.8f), new(6, 10, 6, 13, 1, 0, 0.8f), new(6, -10, 6, 13, -1, 0, 0.8f),
    ];

    /// <summary>Collapsed: its legs splayed out to the sides, the head flat before it.</summary>
    static readonly Spot[] s_collapsed =
    [
        new(0, 46, 57, 12, 1, 0.3f, 1.3f), new(1, -49, 51, 12, -1, 0.3f, 1.3f), new(2, 57, -4, 13, 1, -0.2f, 1.4f), new(3, -59, -7, 13, -1, -0.2f, 1.4f),
        new(4, 5, 112, 15, 0, 1, 1.5f), new(5, 14, 40, 14, 1, 0.2f, 0.5f), new(5, -14, 40, 14, -1, 0.2f, 0.5f), new(6, 20, 14, 16, 1, 0, 0.5f), new(6, -20, 14, 16, -1, 0, 0.5f),
    ];

    /// <summary>The hill: all round the shell where it comes out of the ground.</summary>
    static readonly Spot[] s_hill =
    [
        new(5, 0, 28, 20, 0, 1, 0.7f), new(5, 22, 12, 25, 1, 0.8f, 0.6f), new(5, -22, 12, 25, -1, 0.8f, 0.6f), new(6, 28, -12, 30, 1, 0, 0.6f), new(6, -28, -12, 30, -1, 0, 0.6f),
        new(6, 22, -25, 24, 1, -0.8f, 0.6f), new(6, -22, -25, 24, -1, -0.8f, 0.6f), new(6, 0, -25, 18, 0, -1, 0.7f),
    ];

    public static Spot[] Spots(Posture lies) => lies switch { Posture.Standing => s_standing, Posture.Lying => s_lying, Posture.Hill => s_hill, _ => s_collapsed };

    #endregion

    #region Poses

    /// <summary>The points of a pose by part: chains of points and how thick the part is round them, for bolts.</summary>
    static readonly (int Part, int From, int To, float Radius)[] s_lines =
    [
        (0, 0, 1, 14), (0, 1, 2, 13), (0, 2, 3, 13), (1, 4, 5, 14), (1, 5, 6, 13), (1, 6, 7, 13), (2, 8, 9, 17), (2, 9, 10, 17), (2, 10, 11, 14),
        (3, 12, 13, 17), (3, 13, 14, 17), (3, 14, 15, 14), (4, 16, 17, 22), (4, 17, 18, 17), (5, 19, 16, 24), (5, 20, 19, 26), (6, 21, 20, 34), (6, 21, 22, 40),
    ];

    /// <summary>The two points a shot at the part aims between.</summary>
    static readonly (int A, int B)[] s_marks = [(1, 2), (5, 6), (9, 10), (13, 14), (17, 18), (19, 20), (20, 21)];

    const int Points = 23;
    static readonly Dictionary<string, Vector3[][]> s_poses = Read();

    static Dictionary<string, Vector3[][]> Read()
    {
        using var file = new StreamReader(typeof(Shape).Assembly.GetManifestResourceStream("poses.txt") ?? throw new InvalidOperationException("poses.txt is missing"));
        var poses = new Dictionary<string, Vector3[][]>();
        while (file.ReadLine() is { Length: > 0 } head)
        {
            var name = head.Split(' ');
            var frames = new Vector3[int.Parse(name[1])][];
            for (int f = 0; f < frames.Length; f++)
            {
                var v = file.ReadLine()!.Split(' ').Select(short.Parse).ToArray();
                frames[f] = [.. Enumerable.Range(0, Points).Select(i => new Vector3(v[3 * i], v[3 * i + 1], v[3 * i + 2]))];
            }
            poses[name[0]] = frames;
        }
        return poses;
    }

    /// <summary>What shows of the hill, as balls (the model's units): the shell stands far out over the body in it.</summary>
    public static readonly (Vector3 At, float Radius)[] Hill = ReadHill();

    static (Vector3, float)[] ReadHill()
    {
        using var file = new StreamReader(typeof(Shape).Assembly.GetManifestResourceStream("hill.txt") ?? throw new InvalidOperationException("hill.txt is missing"));
        return [.. file.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split(' ').Select(short.Parse).ToArray()).Select(v => (new Vector3(v[0], v[1], v[2]), (float)v[3]))];
    }

    /// <summary>One leviathan as it is drawn this tick, in the world.</summary>
    public sealed class Figure
    {
        public required int Slot { get; init; }
        public required Vector3 At { get; init; }
        public required float Size { get; init; }
        public required Vector3[] World { get; init; }
        /// <summary>As a hill: the balls it shows, in the world; and where a shot at it aims.</summary>
        public (Vector3 At, float Radius)[]? Balls { get; init; }
        public Vector3 Middle { get; init; }

        /// <summary>The point a shot at <paramref name="part"/> aims at.</summary>
        public Vector3 Mark(int part) => Balls is not null ? Middle : (World[s_marks[part].A] + World[s_marks[part].B]) / 2;

        /// <summary>For other mods: how far <paramref name="from"/> stands from the part's drawn edge, seen from above, counting what is lower than 60 over the ground.</summary>
        public float Gap(int part, Vector2 from)
        {
            float least = float.MaxValue;
            foreach (var (p, a, b, radius) in s_lines)
                for (int n = 0; p == part && n <= 8; n++)
                {
                    var at = Vector3.Lerp(World[a], World[b], n / 8f);
                    float low = at.Y - At.Y, thick = radius * Size;
                    if (low - thick < 60) least = MathF.Min(least, Vector2.Distance(from, new(at.X, at.Z)) - MathF.Sqrt(MathF.Max(0, thick * thick - MathF.Max(0, low - 20) * MathF.Max(0, low - 20))));
                }
            return least;
        }

        /// <summary>How far along a flight from <paramref name="from"/> it first meets the body, and which part; null when it misses.</summary>
        public (float T, int Part)? Meets(Vector3 from, Vector3 direction)
        {
            (float, int)? first = null;
            if (Balls is { } balls)
            {
                foreach (var (at, radius) in balls)
                    if (Enter(from, direction, at, at, radius) is { } t && (first is not { } f || t < f.Item1)) first = (t, Parts.Stomach);
                return first;
            }
            foreach (var (part, a, b, radius) in s_lines)
                if (Enter(from, direction, World[a], World[b], radius * Size) is { } t && (first is not { } f || t < f.Item1)) first = (t, part);
            return first;
        }
    }

    public static Figure FigureOf(World world, int slot, CharacterCold cold, in CharacterHot hot)
    {
        var id = world.Characters.IdOf(slot);
        float k = Size(cold);
        var (clip, progress) = cold.Medical is { Incapacitated: true } ? ("lie", 1) : Pose(FallSystem.Move(world, id, world.Tick) ?? BodySystem.Clip(world, id, world.Tick));
        if (!s_poses.TryGetValue(clip, out var frames)) frames = s_poses["idle"];
        float at = progress * (frames.Length - 1);
        int n = Math.Clamp((int)at, 0, Math.Max(0, frames.Length - 2)), m = Math.Min(n + 1, frames.Length - 1);
        var (f, feet) = (Forward(hot.Yaw), hot.Position);
        var points = new Vector3[Points];
        for (int i = 0; i < Points; i++)
        {
            var p = Vector3.Lerp(frames[n][i], frames[m][i], Math.Clamp(at - n, 0, 1)) * k;
            points[i] = At(p);
        }
        bool hill = clip == "tok_hill";
        return new Figure { Slot = slot, At = feet, Size = k, World = points, Balls = hill ? [.. Hill.Select(b => (At(b.At * k), b.Radius * k))] : null, Middle = At(new Vector3(0, 32, -12) * k) };

        Vector3 At(Vector3 p) => feet + new Vector3(f.Y * p.X + f.X * p.Z, p.Y, -f.X * p.X + f.Y * p.Z);
    }

    static (string Clip, float Progress) Pose(CombatMove? move)
    {
        if (move is not { Animation: { } record } m) return ("idle", 0);
        if (record == FallSystem.LieDown) return ("lie", m.Progress);
        if (record == FallSystem.Asleep) return ("lie", 1);
        for (int i = 0; i < Titans.Clips.Length; i++)
            if (Titans.Clip(i) == record) return (Titans.Clips[i], m.Progress);
        return ("idle", 0);
    }

    /// <summary>How far along a ray (of length 1) it enters a rod with round ends; 0 from within; null when it misses.</summary>
    public static float? Enter(Vector3 origin, Vector3 ray, Vector3 a, Vector3 b, float radius)
    {
        Vector3 ba = b - a, oa = origin - a;
        float baba = MathF.Max(ba.LengthSquared(), 1e-6f), bard = Vector3.Dot(ba, ray), baoa = Vector3.Dot(ba, oa), rdoa = Vector3.Dot(ray, oa), oaoa = oa.LengthSquared();
        if ((oa - ba * Math.Clamp(baoa / baba, 0, 1)).LengthSquared() < radius * radius) return 0;
        float qa = baba - bard * bard, qb = baba * rdoa - baoa * bard, qc = baba * oaoa - baoa * baoa - radius * radius * baba, h = qb * qb - qa * qc;
        if (h < 0) return null;
        if (qa > 1e-4f)
        {
            float t = (-qb - MathF.Sqrt(h)) / qa, y = baoa + t * bard;
            if (y > 0 && y < baba) return t > 0 ? t : null;
            oa = y <= 0 ? oa : origin - b;
        }
        float sb = Vector3.Dot(ray, oa), sc = oa.LengthSquared() - radius * radius, sh = sb * sb - sc;
        return sh > 0 && -sb - MathF.Sqrt(sh) is > 0 and var s ? s : null;
    }

    #endregion

    public static float Size(CharacterCold titan) => titan.Medical?.ScaleK ?? 1;

    public static Vector2 Forward(float yaw) => new(MathF.Sin(yaw), MathF.Cos(yaw));

    /// <summary>The point <paramref name="x"/> to the left and <paramref name="z"/> ahead of a body at <paramref name="at"/>, in world units.</summary>
    public static Vector2 Local(Vector3 at, float yaw, float x, float z) => new Vector2(at.X, at.Z) + Turned(yaw, x, z);

    /// <summary>The same as a direction.</summary>
    public static Vector2 Turned(float yaw, float x, float z)
    {
        var f = Forward(yaw);
        return new Vector2(f.Y, -f.X) * x + f * z;
    }

    /// <summary>The other way: a way in the world as so much to the left and so much ahead of a body that looks along <paramref name="yaw"/>.</summary>
    public static Vector2 Off(Vector2 way, float yaw)
    {
        var f = Forward(yaw);
        return new(way.X * f.Y - way.Y * f.X, Vector2.Dot(way, f));
    }

    /// <summary>The leg's place on the ground, standing.</summary>
    public static Vector2 Part(Vector3 at, float yaw, CharacterCold titan, int part) => Local(at, yaw, s_standing[part].X * Size(titan), s_standing[part].Z * Size(titan));

    public static float Radius(CharacterCold titan, int part) => s_standing[part].Radius * Size(titan);
}
