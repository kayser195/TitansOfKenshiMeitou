using Meitou.Simulation;

namespace TitansOfKenshiMeitou;

/// <summary>What the leviathan tells the music of the fight (<see cref="Music.Fights"/>): his second stage begins with the roar after the second broken leg.</summary>
public static class LeviathanMusic
{
    /// <summary>The leviathans that bleed: two or more legs broken.</summary>
    internal static volatile HashSet<CharacterId> Bloody = [];

    public static IReadOnlyList<(CharacterId Titan, Mood Mood)> Of(World world)
    {
        var (bloody, all) = (new HashSet<CharacterId>(), new List<(CharacterId, Mood)>());
        foreach (var (id, life) in LifeSystem.Of(world))
        {
            if (!world.Characters.TryResolveNext(id, out int slot) || world.Characters.Cold(slot)?.Medical is not { } body) continue;
            if (FallSystem.Broken(world, id) >= 2) bloody.Add(id);
            if (body.Dead || life.Falls.Dying != FallSystem.Titan.Never || life.State == Phase.Hill) continue;
            all.Add((id, life.State != Phase.Awake ? Mood.First
                : !BodySystem.Fights(world, id) || !Music.SomebodyStands(world, world.Characters.Next[slot].Position) ? Mood.None
                : FallSystem.Broken(world, id) < 2 ? Mood.First
                : FallSystem.BeforeRoar(world, id) ? Mood.Hush : Mood.Second));
        }
        Bloody = bloody;
        return all;
    }
}
