using System.Collections.Concurrent;
using System.Numerics;
using System.Reflection;
using HarmonyLib;
using Meitou.Data.Characters;
using Meitou.Game.Ui;
using Meitou.Modding;
using Meitou.Simulation;

namespace TitansOfKenshiMeitou;

/// <summary>
/// Pointing at a part: with fighters selected, the part of a test leviathan under the mouse glows, and a plain right click orders them to attack it.
/// What the mouse meets is the surface as it is drawn (<see cref="Skin"/>), so every spot of him is a part in every pose; a body that cannot be read has rods
/// round its bones instead. Drawing and interface only.
/// </summary>
public sealed class PointSystem : IPoseModifier
{
    /// <summary>By <see cref="Titans.Parts"/>: chains of bones and how thick the part is round them, in the model's units.</summary>
    static readonly (string[] Bones, float Radius)[][] s_shapes =
    [
        [(["Bip01 L UpperArm", "Bip01 L Forearm", "Bip01 L Hand", "Bip01 L Finger0"], 15)], [(["Bip01 R UpperArm", "Bip01 R Forearm", "Bip01 R Hand", "Bip01 R Finger0"], 15)],
        [(["Bip01 L Thigh", "Bip01 L Calf", "Bip01 L Foot", "Bip01 L Toe0"], 19)], [(["Bip01 R Thigh", "Bip01 R Calf", "Bip01 R Foot", "Bip01 R Toe0"], 19)],
        [(["Bip01 Neck", "Bip01 Head", "Bip01 mandible1_left"], 24)],
        [(["Bip01 Spine1", "Bip01 Spine2", "Bip01 Neck"], 26)], [(["Bip01 Spine1", "Bip01 Pelvis"], 34), (["Bip01 Pelvis", "Bip01 Tail"], 42)],
    ];

    sealed record Drawn(long Key, (Vector3 From, Vector3 To, float Radius, int Part)[] Shapes)
    {
        /// <summary>The surface in this pose; null: the hill, or a body that cannot be read.</summary>
        public Skin.Posed? Skin { get; init; }

        /// <summary>How far along a ray it is met first, and the part there.</summary>
        public (float T, int Part)? Meets(Vector3 origin, Vector3 ray)
        {
            if (_asked is { } last && last.Origin == origin && last.Ray == ray) return last.Met;
            var met = Seek(origin, ray);
            _asked = new(origin, ray, met);
            return met;
        }

        /// <summary>Where it stood when it was drawn. Off the screen nothing is drawn, and after loading another save the last picture is of another place.</summary>
        public Vector3 At { get; init; }
        public bool Near(Vector3 now) => new Vector2(now.X - At.X, now.Z - At.Z).LengthSquared() < 200 * 200;

        /// <summary>The last ray and what it met: the game asks for the same one several times a frame.</summary>
        sealed record Asked(Vector3 Origin, Vector3 Ray, (float T, int Part)? Met);
        volatile Asked? _asked;

        (float T, int Part)? Seek(Vector3 origin, Vector3 ray)
        {
            if (Skin is { } skin) return skin.Meets(origin, ray);
            (float T, int Part)? best = null;
            foreach (var (from, to, radius, part) in Shapes)
                if (Shape.Enter(origin, ray, from, to, radius) is { } t && !(t >= best?.T)) best = (t, part);
            return best;
        }
    }

    static readonly ConcurrentDictionary<CharacterId, Drawn> s_drawn = new();
    static volatile HashSet<CharacterId> s_titans = [];

    /// <summary>What the last pick met, and where the mouse was; the glow follows it.</summary>
    static (CharacterId Titan, int Part, Vector2 Pixel)? s_picked;

    /// <summary>The leviathan's draw key and the part number that glow now (0: none); read by the drawing threads.</summary>
    static volatile Tuple<long, int> s_glow = new(0, 0);

    /// <summary>The part under the mouse, for other mods.</summary>
    public static (CharacterId Titan, int Part)? Glows { get; private set; }

    #region The drawn parts

    public bool NeedsRepose(long characterKey, CharacterId? character) => character is { } id && s_titans.Contains(id);

    public void AdjustPose(in PoseModifierContext context, PosedSkeleton pose)
    {
        if (context.IsPortrait || context.Character is not { } id || !s_titans.Contains(id)) return;
        var shapes = new List<(Vector3, Vector3, float, int)>();
        if (LifeSystem.Hills.Contains(id)) foreach (var (at, radius) in Shape.Hill) shapes.Add((Vector3.Transform(at, context.World), Vector3.Transform(at, context.World), radius * context.Scale, Parts.Stomach));
        else for (int part = 0; part < s_shapes.Length; part++)
            foreach (var (bones, radius) in s_shapes[part])
                for (int k = 0; k + 1 < bones.Length; k++)
                    if (pose.Bone(bones[k]) is { } a && pose.Bone(bones[k + 1]) is { } b)
                        shapes.Add((Vector3.Transform(pose.Position(a), context.World), Vector3.Transform(pose.Position(b), context.World), radius * context.Scale, part));
        s_drawn[id] = new Drawn(context.CharacterKey, [.. shapes]) { At = context.World.Translation };
    }

    /// <summary>The last word on the pose, after the feet were put on the ground: the surface follows it.</summary>
    public void ModifyPalette(in PoseModifierContext context, Span<Matrix4x4> palette)
    {
        if (context.IsPortrait || !Skin.Ready || context.Character is not { } id || LifeSystem.Hills.Contains(id) || !s_drawn.TryGetValue(id, out var drawn)) return;
        var bones = new Matrix4x4[Math.Min(context.Rig.BoneCount, palette.Length)];
        for (int h = 0; h < bones.Length; h++) bones[h] = palette[h] * context.World;
        s_drawn[id] = new Drawn(drawn.Key, drawn.Shapes) { At = drawn.At, Skin = new Skin.Posed(bones) };
    }

    #endregion

    #region Pick and order

    /// <summary>The part of a leviathan the ray meets first.</summary>
    static (CharacterSnapshot Titan, int Part, float T)? Meet(UiPickContext context)
    {
        (CharacterSnapshot Titan, int Part, float T)? best = null;
        foreach (var c in context.Snapshot.Characters)
            if (Titans.Is(c.RecordId) && c.Body is not { Dead: true } && s_drawn.TryGetValue(c.Id, out var drawn) && drawn.Near(c.Position) && drawn.Meets(context.Origin, context.Direction) is { } hit && !(hit.T >= best?.T))
                best = (c, Has(c.Id, hit.Part), hit.T);
        return best is not { } met || context.Obscured(met.T) ? null : met;
    }

    /// <summary>The part, or where another mod took that one away, the next one that is there: the other half of the body, or the whole thing.</summary>
    static int Has(CharacterId id, int part)
    {
        foreach (int other in (ReadOnlySpan<int>)[part, part == Parts.Chest ? Parts.Stomach : Parts.Chest, Parts.Stomach])
            if (FallSystem.Label(id, other) is not null) return other;
        return -1;
    }

    /// <summary>Whether somebody a click would do something with stands before it: he keeps the click (the game takes what is nearest), and the part does not glow.</summary>
    static bool Covered(UiPickContext context, float t)
    {
        foreach (var c in context.Snapshot.Characters)
            if (!Titans.Is(c.RecordId) && (c.Down || c.Body is { Dead: true } or { NeedsAid: true }) && Vector3.DistanceSquared(c.Position, context.Origin) < t * t
                && Shape.Enter(context.Origin, context.Direction, c.Position + new Vector3(0, 1, 0), c.Position + new Vector3(0, c.Down ? 2 : 15, 0), 2) is { } at && at < t) return true;
        return false;
    }

    /// <summary>Where the ray meets the drawn body of <paramref name="id"/>.</summary>
    internal static float? MeetBody(UiPickContext context, CharacterId id) => s_drawn.TryGetValue(id, out var drawn) ? drawn.Meets(context.Origin, context.Direction)?.T : null;

    /// <summary>Whether the game meets him where he is drawn, as the mod does (<see cref="PatchBody"/>); else its boxes round his bones reach far out before him.</summary>
    internal static bool Exact { get; private set; }

    /// <summary>
    /// For the mouse the game puts a box round all the skin of each bone, which for a body of this size covers the people before him and the sand beside him.
    /// With this it meets him where he is drawn.
    /// </summary>
    public static void PatchBody(Harmony harmony)
    {
        var type = AccessTools.TypeByName("Meitou.Game.Rendering.Characters.CharacterRenderer") ?? throw new TypeLoadException("CharacterRenderer");
        var hit = AccessTools.Method(type, "RayHit", [typeof(long), typeof(Vector3), typeof(Vector3)]);
        if (hit?.ReturnType != typeof(float?)) throw new MissingMethodException("CharacterRenderer.RayHit");
        harmony.Patch(hit, prefix: new HarmonyMethod(typeof(PointSystem), nameof(RayHit)));
        Exact = true;
    }

    static bool RayHit(long key, Vector3 origin, Vector3 direction, ref float? __result)
    {
        foreach (var drawn in s_drawn.Values)
            if (drawn.Key == key)
            {
                __result = drawn.Meets(origin, direction)?.T ?? float.PositiveInfinity;
                return false;
            }
        return true;
    }

    /// <summary>In world units: how much nearer than the game's own body a part counts.</summary>
    const float Before = 3;

    public static UiWorldObject? Pick(UiPickContext context)
    {
        if (context.Purpose != UiPickPurpose.Target || context.Selected.Count == 0) return null;
        if (Meet(context) is not { } met)
        {
            s_picked = null;
            return null;
        }
        if (LifeSystem.Hills.Contains(met.Titan.Id)) met.Part = -1;   // the hill is one thing
        s_picked = Covered(context, met.T) ? null : (met.Titan.Id, met.Part, context.Pixel);
        // The name is the menu's title, which has room for about 30 letters; the menu's first row names the part.
        // Nearer than it is by a little, so that it goes before the game's own pick of the same body, but not before somebody or something that lies in front of it.
        return new UiWorldObject($"{met.Titan.Id.Slot}:{met.Titan.Id.Generation}:{met.Part}", met.Part < 0 ? LifeSystem.HillName : RulesSystem.Shown.Contains(met.Titan.Id) ? $"{Titans.Name}, too heavy to block" : $"{met.Titan.Name}: {FallSystem.Label(met.Titan.Id, met.Part)}", met.Titan.Position, Exact ? MathF.Max(0.01f, met.T - Before) : -1)
        {
            Quick = () => context.Enqueue(new TitanCommand(TitanDo.Attack, context.Selected, met.Titan.Id, met.Part) { Tick = context.Tick }),
        };
    }

    /// <summary>The rows of a held click on a part: the pointed part first, then the others.</summary>
    public static IReadOnlyList<UiMenuVerb> Rows(UiMenuTargetContext menu)
    {
        if (menu.Target.Kind != UiMenuTargetKind.ModObject || menu.Target.Record != "TitansOfKenshiMeitou") return [];
        var at = menu.Target.Id?.Split(':');
        if (at is not { Length: 3 } || !int.TryParse(at[0], out int slot) || !int.TryParse(at[1], out int generation) || !int.TryParse(at[2], out int first)) return [];
        var titan = new CharacterId(slot, generation);
        if (LifeSystem.Hills.Contains(titan)) return [new UiMenuVerb("Attack the strange hill", () => Order(-1))];
        return [.. Enumerable.Range(0, Titans.Parts.Length).OrderBy(i => i == first ? -1 : i).Where(i => FallSystem.Label(titan, i) is not null)
                .Select(i => new UiMenuVerb("Attack the " + FallSystem.Label(titan, i), () => Order(i))),
            new UiMenuVerb("Attack any part", () => Order(-1))];

        void Order(int part) => menu.Enqueue(new TitanCommand(TitanDo.Attack, menu.Selected, titan, part) { Tick = menu.Tick });
    }

    #endregion

    #region Glow

    public static void Frame(ModFrame frame)
    {
        if (frame.UiVisible && Patches.Next() is { } notice) frame.Notify(notice.Text, notice.Error);
        s_titans = [.. frame.Snapshot.Characters.Where(c => Titans.Is(c.RecordId)).Select(c => c.Id)];
        foreach (var gone in s_drawn.Keys.Where(id => !s_titans.Contains(id)).ToArray()) s_drawn.TryRemove(gone, out _);
        bool shows = s_picked is { } p && p.Pixel == frame.Pointer && frame.Selected.Count > 0 && frame.UiVisible && !frame.ModalOpen && !frame.ContextMenuOpen;
        Glows = shows && s_drawn.ContainsKey(s_picked!.Value.Titan) ? (s_picked.Value.Titan, s_picked.Value.Part) : null;
        s_glow = Glows is { } g ? new(s_drawn[g.Titan].Key, g.Part < 0 ? 8 : g.Part + 1) : new(0, 0);
        var bloody = LeviathanMusic.Bloody;
        foreach (var id in s_bleeding.Keys.Where(id => !bloody.Contains(id)).ToArray()) s_bleeding.Remove(id);
        if (frame.WorldNumber != s_bled)   // a loaded game: it has bled for long
        {
            if (frame.Snapshot.Tick >= 15) s_bled = frame.WorldNumber;
            foreach (var id in bloody) s_bleeding[id] = 1;
        }
        foreach (var id in bloody) s_bleeding[id] = (float)Math.Min(1, s_bleeding.GetValueOrDefault(id) + (frame.Paused ? 0 : frame.Seconds * Math.Max(frame.Speed, 0) / Bleeds));
        s_blood = [.. s_drawn.Where(d => bloody.Contains(d.Key)).Select(d => (d.Value.Key, s_bleeding[d.Key]))];
        var waiting = LifeSystem.Waiting;
        LifeSystem.InSight = waiting.Count == 0 ? [] : [.. frame.Snapshot.Characters.Where(c => waiting.Contains(c.Id) && InSight(frame, c.Position)).Select(c => c.Id)];
    }

    /// <summary>Whether any of a leviathan (or of the hill it will be) at <paramref name="at"/> is on the screen, whatever may stand before it.</summary>
    internal static bool InSight(ModFrame frame, Vector3 at)
    {
        for (int n = 0; n < 27; n++)
            if (frame.Project(at + new Vector3(n % 3 - 1, n / 3 % 3, n / 9 - 1) * 200) is { } p && p.X > -100 && p.Y > -100 && p.X < frame.ScreenSize.X + 100 && p.Y < frame.ScreenSize.Y + 100) return true;
        return false;
    }

    /// <summary>For other mods: the screen place of the middle of each part's thinnest stretch, the calf or forearm, the head, the back.</summary>
    public static string Pixels(ModFrame frame) => string.Join(' ', s_drawn.Values.Take(1).SelectMany(d => d.Shapes.GroupBy(x => x.Part).Select(g => g.ElementAt(g.Count() / 2)))
            .Select(x => frame.Project((x.From + x.To) / 2) is { } at ? $"{x.Part}={at.X:0},{at.Y:0}" : $"{x.Part}=-"));

    static FieldInfo? s_key;
    /// <summary>The draw keys of the leviathans with blood on their plates.</summary>
    static volatile (long Key, float Much)[] s_blood = [];
    /// <summary>How much blood each has on it, and in how many seconds it comes.</summary>
    static readonly Dictionary<CharacterId, float> s_bleeding = [];
    const float Bleeds = 4;
    static int s_bled = -1;

    /// <summary>
    /// The game runs surface hooks on worn things only, never on a body itself: the leviathan's body material gets the hook's number here, and its draw row the
    /// part that glows. The game calls the second only for parts a hook runs on.
    /// </summary>
    public static void Patch(Harmony harmony)
    {
        var type = AccessTools.TypeByName("Meitou.Game.Rendering.Characters.CharacterRenderer") ?? throw new TypeLoadException("CharacterRenderer");
        var put = AccessTools.Method(type, "PutSurfaceValue") ?? throw new MissingMethodException("CharacterRenderer.PutSurfaceValue");
        s_key = AccessTools.Field(put.GetParameters()[1].ParameterType.GetElementType()!, "Key") ?? throw new MissingFieldException("CharacterRenderer.Live.Key");
        harmony.Patch(put, postfix: new HarmonyMethod(typeof(PointSystem), nameof(Put)));
        var content = AccessTools.TypeByName("Meitou.Game.Rendering.Characters.CharacterContent") ?? throw new TypeLoadException("CharacterContent");
        var body = AccessTools.Method(content, "BodyMaterial") ?? throw new MissingMethodException("CharacterContent.BodyMaterial");
        s_hook = AccessTools.Field(body.ReturnType, "SurfaceHook") ?? throw new MissingFieldException("PartMaterial.SurfaceHook");
        s_of = AccessTools.Method(AccessTools.TypeByName("Meitou.Game.Rendering.Characters.CharacterSurfaceHooks"), "Of") ?? throw new MissingMethodException("CharacterSurfaceHooks.Of");
        harmony.Patch(body, postfix: new HarmonyMethod(typeof(PointSystem), nameof(Body)));
    }

    static FieldInfo? s_hook;
    static MethodInfo? s_of;

    static void Body(CharacterAppearance c, object __result)
    {
        if (c.Race.StringId != Titans.RaceC || s_of!.Invoke(null, ["TitansOfKenshiMeitou"]) is not { } hook) return;
        s_hook!.SetValue(__result, (int)AccessTools.Property(hook.GetType(), "Index").GetValue(hook)! + 1);
    }

    static void Put(object l, ref Matrix4x4 previous)
    {
        var glow = s_glow;
        var blood = s_blood;
        if (glow.Item2 <= 0 && blood.Length == 0 || s_key!.GetValue(l) is not long key) return;
        if (glow.Item2 > 0 && key == glow.Item1) previous.M14 = glow.Item2;
        foreach (var (his, much) in blood)
            if (his == key) previous.M24 = MathF.Max(much, 0.01f);
    }

    #endregion
}
