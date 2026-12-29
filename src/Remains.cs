using System.Collections.Concurrent;
using System.Numerics;
using Meitou.Data.Characters;
using Meitou.Modding;
using Meitou.Simulation;

namespace TitansOfKenshiMeitou;

/// <summary>
/// The dead leviathan as it is drawn: from the pose it died in it sinks into its own lying one and stays in it. The game's limp body folds up a thing of this
/// size and lifts it again. Drawing only; where it lies is kept by <see cref="LifeSystem"/>.
/// </summary>
public sealed class Remains : IPoseModifier
{
    /// <summary>In seconds: from the pose it died in to the last one.</summary>
    const double Sinks = 1.8;

    /// <summary>How much of the pose is the one it lies in the ground with: it goes slack a little. With more the head sinks into the ground.</summary>
    const float Sag = 0.12f;

    /// <summary>One leviathan: the last pose of its life, when it was first drawn dead, and the poses it is drawn in since.</summary>
    sealed class Body
    {
        public Vector3[] Position = [], LastPosition = [];
        public Quaternion[] Rotation = [], LastRotation = [];
        public bool Lived;
        public double Died = double.NaN;
        public BonePose? Pose;
    }

    static readonly ConcurrentDictionary<CharacterId, Body> s_bodies = new();
    static volatile HashSet<CharacterId> s_all = [], s_dead = [];

    public static void Frame(ModFrame frame)
    {
        var all = frame.Snapshot.Characters.Where(c => Titans.Is(c.RecordId)).ToArray();
        s_dead = [.. all.Where(c => c.Body is { Dead: true }).Select(c => c.Id)];
        s_all = [.. all.Select(c => c.Id)];
        foreach (var gone in s_bodies.Keys.Where(id => !s_all.Contains(id)).ToArray()) s_bodies.TryRemove(gone, out _);
    }

    public BonePose? ResolveBonePose(in PoseModifierContext context, BonePose? current)
    {
        if (context.IsPortrait || context.Character is not { } id || !s_dead.Contains(id)) return current;
        var body = s_bodies.GetOrAdd(id, _ => new Body());
        if (double.IsNaN(body.Died))
        {
            if (!Lie(context.Rig, body)) return current;
            body.Died = body.Lived ? context.MotionSeconds : double.NegativeInfinity;
        }
        float share = (float)Math.Clamp((context.MotionSeconds - body.Died) / Sinks, 0, 1);
        share = share * share * (3 - 2 * share);
        var pose = body.Pose!;
        for (int h = 0; h < pose.Set.Length; h++)
        {
            pose.Set[h] = true;
            pose.Rotation[h] = body.Lived ? Quaternion.Slerp(body.LastRotation[h], body.Rotation[h], share) : body.Rotation[h];
            pose.Position[h] = body.Lived ? Vector3.Lerp(body.LastPosition[h], body.Position[h], share) : body.Position[h];
        }
        return pose;
    }

    public void AdjustPose(in PoseModifierContext context, PosedSkeleton pose)
    {
        if (context.IsPortrait || context.Character is not { } id || !s_all.Contains(id)) return;
        if (s_dead.Contains(id))
        {
            // The game takes the place of the root bone only, and the clip moves others too.
            if (s_bodies.TryGetValue(id, out var dead) && dead.Pose is { } lies && lies.Set.Length == pose.Rig.BoneCount)
                foreach (int h in pose.Rig.Order)
                    if (lies.Position[h] - pose.Position(h) is var off && off.LengthSquared() > 1e-4f) pose.Move(h, off);
            return;
        }
        var body = s_bodies.GetOrAdd(id, _ => new Body());
        int count = pose.Rig.BoneCount;
        if (body.LastRotation.Length != count) (body.LastPosition, body.LastRotation) = (new Vector3[count], new Quaternion[count]);
        foreach (int h in pose.Rig.Order) (body.LastPosition[h], body.LastRotation[h]) = (pose.Position(h), pose.Rotation(h));
        (body.Lived, body.Died) = (true, double.NaN);
    }

    /// <summary>Takes the lying pose out of the mod's own clip; false: this skeleton has none.</summary>
    static bool Lie(SkeletonRig rig, Body body)
    {
        if (rig.Layer(null, "tok_down_idle", true) is not { } clip || rig.Layer(null, "tok_hill", true) is not { } hill) return false;
        var scratch = rig.Rent();
        try
        {
            scratch.PoseDerived(null, [new ActiveLayer(clip, 0, 1 - Sag), new ActiveLayer(hill, 0, Sag)], null, default, false);
            (body.Position, body.Rotation) = ([.. scratch.DerivedPosition], [.. scratch.DerivedRotation]);
        }
        finally
        {
            rig.Return(scratch);
        }
        body.Lived &= body.LastRotation.Length == body.Rotation.Length;
        body.Pose = new BonePose(rig.BoneCount);
        return true;
    }
}
