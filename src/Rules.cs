using System.Collections.Frozen;
using Meitou.Simulation;
using Meitou.Simulation.Combat;

namespace TitansOfKenshiMeitou;

/// <summary>
/// What holds for one boss, whatever the game does by itself. <see cref="Unblockable"/>: its attacks can be neither blocked nor dodged, only stepped away from.
/// <see cref="Alone"/>: his numbers for the player's "Solo mode"; null: he has no such fight.
/// </summary>
public sealed record BossRules(bool Unblockable, Alone? Alone = null)
{
    static readonly FrozenDictionary<string, BossRules> s_all = new Dictionary<string, BossRules>
    {
        [Titans.C] = new(Unblockable: true, Balance.Alone),
    }.ToFrozenDictionary();

    /// <summary>The rules of the creature made from <paramref name="record"/>; null: it is no boss.</summary>
    public static BossRules? Of(string record) => s_all.GetValueOrDefault(record);
}

/// <summary>
/// The fight against one strong fighter. The boss keeps his health, so that a save and the setting are safe at any moment: the hits on him count more instead.
/// </summary>
/// <param name="Leg">What a hit on a leg is multiplied by, and <paramref name="Head"/> and <paramref name="Body"/> (chest and stomach) likewise, after everything else.</param>
/// <param name="Harm">What the damage of his attacks is multiplied by.</param>
/// <param name="Stands">In ticks, from standing up after a knockdown: for how long a hit hurts but knocks nobody down again.</param>
public sealed record Alone(float Leg, float Head, float Body, float Harm, int Stands)
{
    /// <summary>Whether the player has chosen that fight.</summary>
    public static bool On => TitansMod.Options.Player.OneOnOne;
}

/// <summary>
/// Keeps the bosses' rules, through the game's own hook for a defender's choice of defence: against a boss whose attacks cannot be blocked there is no block
/// and no dodge. The game does not ask that for the area attacks today; should it ever, the answer is there already. The same system counts, so that a game
/// that decides blocks somewhere else is noticed: one line in the log for a block, or for a hit of an area attack that did not land.
/// </summary>
public sealed class RulesSystem(Action<string> log) : ITickSystem, ICombatDefenceFilter, ICombatDefenceObserver, ICombatHitObserver, IStateHashed
{
    /// <summary>The bosses whose attacks cannot be blocked: written by one step of the tick, read by many threads after it.</summary>
    volatile FrozenSet<CharacterId> _unblockable = [];

    static bool s_saidBlock, s_saidLost;
    /// <summary>The bosses the player was told of in this fight.</summary>
    readonly HashSet<CharacterId> _told = [];
    int _struck, _landed;

    /// <summary>For other mods: blows of bosses asked about, blocked or dodged, struck by an area attack and landed.</summary>
    public static int Asked, Stopped, Struck, Landed;

    /// <summary>For the label: the bosses that cannot be blocked.</summary>
    public static volatile FrozenSet<CharacterId> Shown = [];

    public void Inputs(World world, IReadOnlyList<SimCommand> commands)
    {
        if (world.Tick % 15 != 0) return;
        var table = world.Characters;
        var now = new List<CharacterId>();
        for (int s = 0; s < table.HighWater; s++)
            if (table.Next[s].Alive && table.Cold(s) is { } cold && BossRules.Of(cold.RecordId) is { Unblockable: true }) now.Add(table.IdOf(s));
        if (!_unblockable.SetEquals(now)) Shown = _unblockable = now.ToFrozenSet();
        _told.RemoveWhere(id => !BodySystem.Fights(world, id));
    }

    public int Defence(World world, in DefenceChoiceAsk ask)
    {
        if (!_unblockable.Contains(ask.Attacker)) return ask.Technique;
        Interlocked.Increment(ref Asked);
        return -1;
    }

    /// <summary>An area attack of <paramref name="boss"/> strikes somebody (<see cref="Landing"/> tells whether it landed).</summary>
    public void Striking(CharacterId boss) => (_struck, Struck) = (_struck + 1, Struck + 1);

    public void Landing(World world, CharacterId boss)
    {
        if (_struck == _landed || s_saidLost) return;
        s_saidLost = true;
        log($"{_struck - _landed} of {_struck} hits of an area attack did not land at tick {world.Tick}: another mod, or this version of the game, stopped them");
    }

    public void HitResolved(World world, in CombatHit hit)
    {
        if (hit.Source != CombatHitSource.Execution || BossRules.Of(world.Characters.Cold(hit.Attacker.Slot)?.RecordId ?? "") is not { } rules) return;
        (_landed, Landed) = (_landed + 1, Landed + 1);
        if (!rules.Unblockable || _told.Contains(hit.Attacker) || world.Characters.Cold(hit.Victim.Slot) is not { IsPlayer: true } who || (who.Orders & Meitou.Simulation.Player.CharacterOrders.Block) == 0) return;
        _told.Add(hit.Attacker);
        Patches.Tell($"{Titans.Name} is too heavy to block. Step out of the way of his attacks.", false);
    }

    public void Defended(World world, in CombatDefence defence)
    {
        if (BossRules.Of(world.Characters.Cold(defence.Attacker.Slot)?.RecordId ?? "") is not { Unblockable: true }) return;
        Stopped++;
        if (s_saidBlock) return;
        s_saidBlock = true;
        log($"a blow of {defence.Attacker} was {(defence.Kind == CombatDefenceKind.Blocked ? "blocked" : "dodged")} at tick {defence.Tick} though its attacks cannot be: another mod, or this version of the game, decides that elsewhere");
    }

    public void SlowWorld(World world) => (_struck, _landed) = (0, 0);

    public void Hash(ref StateHasher hasher)
    {
        hasher.Add(_told.Count);
    }
}
