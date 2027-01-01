using System.Runtime.CompilerServices;
using HarmonyLib;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Bodies;

namespace TitansOfKenshiMeitou;

/// <summary>
/// The protection of the head, chest and stomach. While the leviathan stands a hit on them does a tenth of its harm, and it is neither knocked out nor bleeds
/// out nor dies; once it is down they take all of it, and it dies awake as one of them has nothing left. The legs are never protected.
/// </summary>
public static class Guard
{
    /// <summary>What a protected part keeps at least, above the point at which a blow knocks out; and of the blood, in the game's units.</summary>
    const float Least = 2, LeastBlood = 40;

    /// <summary>What a hit on a part does: its share by <see cref="Balance"/>; and on a protected part less when it has little left.</summary>
    /// <param name="more">What the one-on-one fight multiplies it by, 1 in the other.</param>
    /// <param name="held">A leg that may not break now: it takes all of the hit but what would break it.</param>
    public static DamagePacket Softened(in DamagePacket packet, HealthPart part, bool vital, bool down, bool bolt, float more, bool held)
    {
        float through = (vital, down) switch
        {
            (true, false) => bolt ? Balance.BoltVitalUp : Balance.VitalUp,
            (true, true) => bolt ? Balance.BoltVitalDown : Balance.VitalDown,
            (false, false) => bolt ? Balance.BoltLegUp : Balance.LegUp,
            _ => bolt ? Balance.BoltLegDown : Balance.LegDown,
        };
        through *= more;
        if (!held && (!vital || down)) return through == 1 ? packet : Scaled(packet, through);
        float left = part.Flesh - part.Stun + part.Rig - Least, all = (packet.Cut + packet.Blunt + packet.Pierce + packet.Stun) * 2;   // twice: other mods and settings may raise it
        return Scaled(packet, all <= 0 ? through : Math.Clamp(left / all, 0, through));
    }

    static DamagePacket Scaled(in DamagePacket p, float by) => p with { Cut = p.Cut * by, Blunt = p.Blunt * by, Pierce = p.Pierce * by, Stun = p.Stun * by };

    /// <summary>A part that may not break now keeps a little, whatever its wounds do.</summary>
    public static void Hold(HealthPart p)
    {
        if (p.Flesh - p.Stun + p.Rig >= Least) return;
        p.Stun = MathF.Min(p.Stun, MathF.Max(0, p.Flesh + p.Rig - Least));
        p.Flesh = MathF.Max(p.Flesh, Least + p.Stun - p.Rig);
    }

    /// <summary>
    /// Every tick while it stands: old wounds go on hurting, but do not bring it down on its feet. One that wakes with a part still ruined has just enough of it
    /// to stand.
    /// </summary>
    public static void Keep(MedicalState body)
    {
        foreach (int part in (ReadOnlySpan<int>)[Parts.Head, Parts.Chest, Parts.Stomach])
            if (Parts.Index(body, part) is >= 0 and var i) Hold(body.Parts[i]);
    }

    /// <summary>Every tick, standing or down: a fight's many cuts drain its blood, and a long wait makes it hungry; it neither passes out nor dies of that.</summary>
    public static void Feed(MedicalState body)
    {
        if (body.Blood < LeastBlood) body.Blood = LeastBlood;
        if (body.Hunger < Full) body.Hunger = MedicalState.MaxHunger;
    }

    const float Full = 2.5f;

    /// <summary>Whether its head, chest or stomach has nothing left.</summary>
    public static bool Spent(MedicalState body)
    {
        foreach (int part in (ReadOnlySpan<int>)[Parts.Head, Parts.Chest, Parts.Stomach])
            if (Parts.Index(body, part) is >= 0 and var i && body.Parts[i] is var p && p.Flesh - p.Stun + p.Rig <= 0) return true;
        return false;
    }

    #region Never out

    /// <summary>The leviathans' bodies.</summary>
    static readonly ConditionalWeakTable<MedicalState, object> s_lives = [];

    /// <summary>
    /// The one door every knockout goes through, whatever its cause: shut for a leviathan. It fights on until its head, chest or stomach has nothing left, and
    /// then it sinks down and dies.
    /// </summary>
    public static void Patch(Harmony harmony) =>
        harmony.Patch(Patches.Method(typeof(MedicalState), "ApplyKo"), prefix: new HarmonyMethod(typeof(Guard), nameof(Awake)));

    static bool Awake(MedicalState __instance)
    {
        // How it dies: FallSystem.EndSystem.
        if (s_lives.TryGetValue(__instance, out _)) return false;
        // One just made or loaded, which no step of this mod has seen yet.
        foreach (var part in __instance.Parts)
            if (part.Template.StringId == Titans.LegPart(0) || part.Template.StringId == Titans.LegPart(1)) return false;
        return true;
    }

    /// <summary>
    /// Before and after a tick's hits, what the door missed: one that is out all the same (loaded so, or in a game the door does not fit) is woken in the same
    /// step, unless it is about to die.
    /// </summary>
    public static void Watch(MedicalState body, bool open)
    {
        s_lives.GetOrCreateValue(body);
        if (body.Dead || !body.Unconscious || open && Spent(body)) return;
        Feed(body);
        Keep(body);
        body.WakeUp();
    }

    #endregion
}
