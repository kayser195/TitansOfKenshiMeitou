using System.Collections.Concurrent;
using System.Numerics;
using Meitou.Data;
using Meitou.Data.Characters;
using Meitou.Data.Ogre;

namespace TitansOfKenshiMeitou;

/// <summary>
/// The leviathan's drawn surface, its body and its shell, for the mouse: where a ray meets it in the pose it is drawn in, and which part that spot belongs to.
/// The parts are told from the place on the model as it was made, by the same borders the glow has (<c>region</c> in <c>ancient.glsl</c>), so what glows is
/// what was met. The body is read from the player's own Kenshi as the game loads; nothing of it is in this mod.
/// </summary>
public static class Skin
{
    /// <summary>A surface: its points as they were made, up to four bones each with their weights, and its triangles.</summary>
    sealed record Surface(Vector3[] Points, (int A, int B, int C, int D)[] Bones, Vector4[] Weights, int[] Corners);

    static volatile Surface[] s_surfaces = [];

    /// <summary>Whether the body could be read; without it the parts are rods round the bones (<see cref="PointSystem"/>).</summary>
    public static bool Ready => s_surfaces.Length > 0;

    /// <summary>Reads the two surfaces, away from the game's own loading.</summary>
    public static void Load(GameDatabase data, string? dataDirectory, string folder, Action<string> log)
    {
        try
        {
            string path = data.Find(Titans.RaceC)?.GetPath("male mesh") ?? "";
            if (Body(path, dataDirectory) is not { } body)
            {
                log($"the leviathan's body ({path}) is not found: its parts are pointed at by their bones");
                return;
            }
            var made = new List<Surface> { Read(body) };
            string shell = Path.Combine(folder, "tok_ancient_shell.mesh");
            if (File.Exists(shell)) made.Add(Read(shell));
            s_surfaces = [.. made];
        }
        catch (Exception e)
        {
            log($"the leviathan's body cannot be read ({e.Message}): its parts are pointed at by their bones");
        }
    }

    /// <summary>The file of a mesh the data names from the game's folder (<c>.\data\...</c>, <c>.\mods\...</c>), whatever the case of its letters.</summary>
    static string? Body(string path, string? dataDirectory)
    {
        if (path.Length == 0 || dataDirectory is null || Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(dataDirectory)) is not { } at) return null;
        foreach (string name in path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (name == ".") continue;
            if (name == ".." || !Directory.Exists(at)) return null;
            string exact = Path.Combine(at, name);
            if (Path.Exists(exact)) at = exact;
            else if (Directory.EnumerateFileSystemEntries(at).FirstOrDefault(e => Path.GetFileName(e).Equals(name, StringComparison.OrdinalIgnoreCase)) is { } found) at = found;
            else return null;
        }
        return File.Exists(at) ? at : null;
    }

    static Surface Read(string file)
    {
        using var mesh = OgreMeshReader.ReadFile(file);
        var points = new List<Vector3>();
        var bones = new List<(int, int, int, int)>();
        var weights = new List<Vector4>();
        var corners = new List<int>();
        var known = new Dictionary<(Vector3, (int, int, int, int), Vector4), int>();   // the game's meshes have each corner of each triangle by itself
        foreach (var part in mesh.SubMeshes)
        {
            if (part.Operation != OgreOperationType.TriangleList || (part.UseSharedVertices ? mesh.SharedVertexData : part.VertexData)?.ReadPositions() is not { } at) continue;
            var on = new (int Bone, float Weight)[at.Length * 4];
            var count = new int[at.Length];
            foreach (var a in part.UseSharedVertices ? mesh.BoneAssignments : part.BoneAssignments)
                if (a.VertexIndex < at.Length && count[a.VertexIndex] < 4) on[a.VertexIndex * 4 + count[a.VertexIndex]++] = (a.BoneIndex, a.Weight);
            var to = new int[at.Length];
            for (int i = 0; i < at.Length; i++)
            {
                var (a, b, c, d) = (on[4 * i], on[4 * i + 1], on[4 * i + 2], on[4 * i + 3]);
                float all = a.Weight + b.Weight + c.Weight + d.Weight;
                var w = all > 0 ? new Vector4(a.Weight, b.Weight, c.Weight, d.Weight) / all : Vector4.UnitX;
                var key = (at[i], (a.Bone, b.Bone, c.Bone, d.Bone), w);
                if (!known.TryGetValue(key, out to[i]))
                {
                    known[key] = to[i] = points.Count;
                    points.Add(at[i]);
                    bones.Add(key.Item2);
                    weights.Add(w);
                }
            }
            foreach (uint i in part.Indices.Indices) corners.Add(to[i]);
        }
        return new([.. points], [.. bones], [.. weights], [.. corners]);
    }

    /// <summary>A leviathan as it is drawn: what each bone does to the model's points, on into the world. Its points are worked out when a ray first comes near.</summary>
    public sealed class Posed(Matrix4x4[] bones)
    {
        Vector3[][]? _points;
        Vector3 _least, _most;
        readonly Lock _lock = new();

        Vector3[][] Points(Surface[] surfaces)
        {
            lock (_lock)
            {
                if (_points is { } known) return known;
                var all = new Vector3[surfaces.Length][];
                (_least, _most) = (new(float.MaxValue), new(float.MinValue));
                for (int k = 0; k < all.Length; k++)
                {
                    var (made, on, weights) = (surfaces[k].Points, surfaces[k].Bones, surfaces[k].Weights);
                    var at = all[k] = new Vector3[made.Length];
                    for (int i = 0; i < at.Length; i++)
                    {
                        var (p, b, w) = (made[i], on[i], weights[i]);
                        var sum = Vector3.Transform(p, bones[b.A]) * w.X;
                        if (w.Y > 0) sum += Vector3.Transform(p, bones[b.B]) * w.Y;
                        if (w.Z > 0) sum += Vector3.Transform(p, bones[b.C]) * w.Z;
                        if (w.W > 0) sum += Vector3.Transform(p, bones[b.D]) * w.W;
                        at[i] = sum;
                        (_least, _most) = (Vector3.Min(_least, sum), Vector3.Max(_most, sum));
                    }
                }
                return _points = all;
            }
        }

        /// <summary>How far along the ray it first meets the surface, and the part there.</summary>
        public (float T, int Part)? Meets(Vector3 origin, Vector3 ray)
        {
            var surfaces = s_surfaces;
            foreach (var s in surfaces)
                foreach (var b in s.Bones)
                    if (Math.Max(Math.Max(b.A, b.B), Math.Max(b.C, b.D)) >= bones.Length) return null;
            var all = Points(surfaces);
            if (!Near(origin, ray)) return null;
            (float T, Vector3 Made)? first = null;
            for (int k = 0; k < all.Length; k++)
            {
                var (at, corners, made) = (all[k], surfaces[k].Corners, surfaces[k].Points);
                for (int i = 0; i + 2 < corners.Length; i += 3)
                {
                    var (a, b, c) = (corners[i], corners[i + 1], corners[i + 2]);
                    Vector3 from = at[a], e1 = at[b] - from, e2 = at[c] - from, p = Vector3.Cross(ray, e2);
                    float det = Vector3.Dot(e1, p);
                    if (MathF.Abs(det) < 1e-9f) continue;
                    var s = origin - from;
                    float u = Vector3.Dot(s, p) / det;
                    if (u < 0 || u > 1) continue;
                    var q = Vector3.Cross(s, e1);
                    float v = Vector3.Dot(ray, q) / det;
                    if (v < 0 || u + v > 1) continue;
                    float t = Vector3.Dot(e2, q) / det;
                    if (t > 0 && (first is not { } f || t < f.T)) first = (t, made[a] * (1 - u - v) + made[b] * u + made[c] * v);
                }
            }
            return first is { } met ? (met.T, Region(met.Made)) : null;
        }

        /// <summary>Whether the ray goes through the box round it all.</summary>
        bool Near(Vector3 origin, Vector3 ray)
        {
            Vector3 a = (_least - origin) / ray, b = (_most - origin) / ray, near = Vector3.Min(a, b), far = Vector3.Max(a, b);
            return MathF.Max(MathF.Max(near.X, near.Y), MathF.Max(near.Z, 0)) <= MathF.Min(far.X, MathF.Min(far.Y, far.Z)) || float.IsNaN(near.X + near.Y + near.Z + far.X + far.Y + far.Z);
        }
    }

    /// <summary>The part a place on the model as it was made belongs to: the one the shader lights most there.</summary>
    public static int Region(Vector3 b)
    {
        float head = Edge(b.Z, 47) * Edge(-b.Y, -103);
        float front = Edge(b.Z, -1) * (1 - head) * Edge(MathF.Abs(b.X), 13) * Edge(-b.Y, -66);
        float hind = Edge(-b.Z, 15) * Edge(MathF.Abs(b.X), 24) * Edge(-b.Y, -72);
        float body = (1 - head) * (1 - front) * (1 - hind), chest = Edge(b.Z, -10);
        int side = b.X >= 0 ? 0 : 1;
        var (part, most) = (Parts.Head, head);
        foreach (var (other, lit) in (ReadOnlySpan<(int, float)>)[(side, front), (2 + side, hind), (Parts.Chest, body * chest), (Parts.Stomach, body * (1 - chest))])
            if (lit > most) (part, most) = (other, lit);
        return part;
    }

    static float Edge(float at, float from)
    {
        float t = Math.Clamp((at - from + 2.5f) / 5, 0, 1);
        return t * t * (3 - 2 * t);
    }
}
