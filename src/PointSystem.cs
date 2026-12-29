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
/// The parts are capsules round the bones as they are drawn, so they follow every pose. Drawing and interface only.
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

    sealed record Drawn(long Key, (Vector3 From, Vector3 To, float Radius, int Part)[] Shapes);

    static readonly ConcurrentDictionary<CharacterId, Drawn> s_drawn = new();
    static HashSet<CharacterId> s_titans = [];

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
        s_drawn[id] = new Drawn(context.CharacterKey, [.. shapes]);
    }

    #endregion

    #region Pick and order

    /// <summary>The part of a leviathan the ray meets first, with nobody of the player's in front of it.</summary>
    static (CharacterSnapshot Titan, int Part, float T)? Meet(UiPickContext context)
    {
        (CharacterSnapshot Titan, int Part, float T)? best = null;
        foreach (var c in context.Snapshot.Characters)
        {
            if (!Titans.Is(c.RecordId) || c.Body is { Dead: true } || !s_drawn.TryGetValue(c.Id, out var drawn)) continue;
            foreach (var (from, to, radius, part) in drawn.Shapes)
                if (FallSystem.Label(c.Id, part) is not null && Shape.Enter(context.Origin, context.Direction, from, to, radius) is { } t && (best is null || t < best.Value.T)) best = (c, part, t);
        }
        if (best is not { } met || context.Obscured(met.T)) return null;
        foreach (var c in context.Snapshot.Characters)
        {
            if (Titans.Is(c.RecordId)) continue;
            var middle = c.Position + new Vector3(0, 9, 0);
            float along = Vector3.Dot(middle - context.Origin, context.Direction);
            if (along <= 0 || along > met.T) continue;
            var off = context.Origin + context.Direction * along - middle;
            if (new Vector2(off.X, off.Z).Length() < 4 && MathF.Abs(off.Y) < 10) return null;
        }
        // Something to take or open that lies in front of it, or right at its foot, keeps the click.
        foreach (var item in context.Snapshot.GroundItems) if (Before(item.Position + new Vector3(0, 1, 0), 5)) return null;
        foreach (var box in context.Snapshot.Containers) if (Before(box.Position + new Vector3(0, 5, 0), 8)) return null;
        return met;

        bool Before(Vector3 at, float room)
        {
            float along = Vector3.Dot(at - context.Origin, context.Direction);
            return along > 0 && along < met.T + 15 && Vector3.DistanceSquared(context.Origin + context.Direction * along, at) < room * room;
        }
    }

    /// <summary>Where the ray meets the drawn body of <paramref name="id"/>.</summary>
    internal static float? MeetBody(UiPickContext context, CharacterId id)
    {
        float? best = null;
        if (s_drawn.TryGetValue(id, out var drawn))
            foreach (var (from, to, radius, _) in drawn.Shapes)
                if (Shape.Enter(context.Origin, context.Direction, from, to, radius) is { } t && !(t >= best)) best = t;
        return best;
    }

    public static UiWorldObject? Pick(UiPickContext context)
    {
        if (context.Purpose != UiPickPurpose.Target || context.Selected.Count == 0) return null;
        if (Meet(context) is not { } met)
        {
            s_picked = null;
            return null;
        }
        if (LifeSystem.Hills.Contains(met.Titan.Id)) met.Part = -1;   // the hill is one thing
        s_picked = (met.Titan.Id, met.Part, context.Pixel);
        // The name is the menu's title, which has room for about 30 letters; the menu's first row names the part.
        // Met first already (Meet), so it goes before the game's own pick of the body, which can count as 0 away.
        return new UiWorldObject($"{met.Titan.Id.Slot}:{met.Titan.Id.Generation}:{met.Part}", met.Part < 0 ? LifeSystem.HillName : RulesSystem.Shown.Contains(met.Titan.Id) ? $"{Titans.Name}, too heavy to block" : $"{met.Titan.Name}: {FallSystem.Label(met.Titan.Id, met.Part)}", met.Titan.Position, -1)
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
        if (glow.Item2 > 0 && s_key!.GetValue(l) is long key && key == glow.Item1) previous.M14 = glow.Item2;
    }

    #endregion
}
