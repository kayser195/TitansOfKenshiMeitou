using System.Numerics;
using System.Runtime.CompilerServices;
using Meitou.Data.Gameplay;
using Meitou.Data.Gameplay.Combat;
using Meitou.Simulation;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;

namespace TitansOfKenshiMeitou;

/// <summary>
/// The end of the fight. The game lets nobody strike somebody who is knocked out, so a leviathan would lie there untouched until it wakes and the fight begins
/// again. Fighters who have an order on it keep to it: they walk to the head, or to the ordered part where that can kill it, and strike on, each with the last
/// attack made in the fight, until it is dead. Any other order from the player takes them off it. Should it wake first, they fight it as before.
/// </summary>
public sealed class FinishSystem(CombatSystem combat, AimSystem aims) : ITickSystem, IWorldReady, IStateHashed
{
    /// <summary>In ticks: the rest between two strikes, and how lately somebody must have fought it to go on.</summary>
    const int Rest = 40, Lately = 150;

    static readonly ConditionalWeakTable<World, FinishSystem> s_worlds = new();

    sealed class Hand
    {
        public CharacterId Who, Titan;
        /// <summary>The attack (its number in the game's list, -1: none seen yet), how long it takes, and the weapon as it was held.</summary>
        public int Tech = -1, Ticks = 30;
        public WeaponKinds Weapon;
        /// <summary>When it last fought the leviathan, and whether it is at it now that it is knocked out.</summary>
        public long Fought = -10000;
        public bool On, Strikes;
        public long Start = -10000, Walked = -10000;
        public int Blows;
    }

    readonly SortedDictionary<int, Hand> _hands = [];
    readonly HashSet<SimCommand> _own = new(ReferenceEqualityComparer.Instance);

    public void Ready(World world, bool fromSave) => s_worlds.AddOrUpdate(world, this);

    /// <summary>The part somebody strikes at who is finishing a leviathan off: the ordered one if it is one of those that kill, else the head; -1: not finishing.</summary>
    public static int PartOf(World world, CharacterId who, int order) =>
        s_worlds.TryGetValue(world, out var s) && s._hands.TryGetValue(who.Slot, out var h) && h.On && h.Who == who ? Parts.Vital(order) ? order : Parts.Head : -1;

    public void Inputs(World world, IReadOnlyList<SimCommand> commands)
    {
        foreach (var command in commands)
        {
            if (_own.Remove(command)) continue;
            if (command is TitanCommand { Do: TitanDo.Attack } attack)
            {
                // Told to attack one that lies there already.
                foreach (var who in attack.Who) Of(who).Fought = Of(who).Titan == attack.Target || Set(who, attack.Target) ? world.Tick : -10000;
                continue;
            }
            if (OrderGiver.Ordered(command) is { } ordered)
                foreach (var who in ordered)
                    if (_hands.TryGetValue(who.Slot, out var h) && h.Who == who && !(command is AttackOrder or ShootAtOrder)) (h.On, h.Strikes, h.Fought) = (false, false, -10000);
        }

        bool Set(CharacterId who, CharacterId titan)
        {
            Of(who).Titan = titan;
            return true;
        }
    }

    Hand Of(CharacterId who)
    {
        if (!_hands.TryGetValue(who.Slot, out var h) || h.Who != who) _hands[who.Slot] = h = new Hand { Who = who };
        return h;
    }

    public void SlowWorld(World world)
    {
        var table = world.Characters;
        long tick = world.Tick;
        var at = new List<(int Slot, Hand Hand, int Part, int Titan)>();
        foreach (var (who, target, order) in aims.Orders)
        {
            if (!table.TryResolveNext(who, out int s) || table.Cold(s) is not { Medical: { } own } cold || !table.TryResolveNext(target, out int t) || table.Cold(t)?.Medical is not { } body) continue;
            var h = Of(who);
            var state = combat.StateOf(who);
            if (state.TargetSlot == t && state.TargetGeneration == target.Generation)
            {
                (h.Titan, h.Fought) = (target, tick);
                if (state.AttackTech >= 0 && !state.Ranged) (h.Tech, h.Ticks, h.Weapon) = (state.AttackTech, Math.Max(15, state.AttackTicks), cold.DrawnWeapon);
            }
            if (h.Titan != target) continue;
            if (body.Dead || own.Incapacitated)
            {
                (h.On, h.Strikes) = (false, false);
                continue;
            }
            if (!body.Incapacitated)
            {
                if (!h.On) continue;
                (h.On, h.Strikes) = (false, false);
                var again = new TitanCommand(TitanDo.Attack, [who], target, order) { Tick = tick + 1 };
                _own.Add(again);
                world.Defer(again);
                continue;
            }
            if (!h.On && tick - h.Fought <= Lately) (h.On, h.Start) = (true, tick);
            if (!h.On || state.TargetSlot >= 0 || state.Ranged || h.Tech < 0 || cold.Gunning is not null || !cold.CarriedBy.IsNone || cold.InSomething != Meitou.Simulation.Locks.HeldState.None) continue;
            // Something of its own to do, as first aid, comes first.
            if (table.Next[s].Task is not ((byte)CharacterTask.Idle or (byte)CharacterTask.GoTo or (byte)CharacterTask.Attack or (byte)CharacterTask.Wander)) continue;
            at.Add((s, h, Parts.Vital(order) ? order : Parts.Head, t));
        }

        foreach (var group in at.GroupBy(x => (x.Titan, x.Part)))
        {
            var (t, part) = group.Key;
            var titan = table.Cold(t)!;
            var hot = table.Next[t];
            float size = Shape.Size(titan);
            // At a part with two sides each goes to the nearer.
            foreach (var side in group.GroupBy(x => Nearest(table.Next[x.Slot].Position, hot, size, part)))
            {
                var spot = Shape.Spots(Posture.Lying)[side.Key];
                var middle = Shape.Local(hot.Position, hot.Yaw, spot.X * size, spot.Z * size);
                var outward = Shape.Turned(hot.Yaw, spot.OutX, spot.OutZ);
                float outer = MathF.Atan2(outward.X, outward.Y), far = spot.Radius * size + 12;
                var all = side.OrderBy(x => x.Slot).ToArray();
                float step = MathF.Min(13 / far, 2 * spot.Free / all.Length);
                for (int n = 0; n < all.Length; n++)
                {
                    float angle = outer + (n - (all.Length - 1) / 2f) * step;
                    Go(world, all[n].Slot, all[n].Hand, t, middle, middle + new Vector2(MathF.Sin(angle), MathF.Cos(angle)) * far, far);
                }
            }
        }
        if (_own.Count > 64) _own.Clear();
    }

    static int Nearest(Vector3 from, in CharacterHot titan, float size, int part)
    {
        var spots = Shape.Spots(Posture.Lying);
        int best = 0;
        float least = float.MaxValue;
        for (int n = 0; n < spots.Length; n++)
            if (spots[n].Part == part && Vector2.Distance(new(from.X, from.Z), Shape.Local(titan.Position, titan.Yaw, spots[n].X * size, spots[n].Z * size)) is var d && d < least) (best, least) = (n, d);
        return best;
    }

    /// <summary>Walks one to its place, and there turns it to the part and has it strike.</summary>
    void Go(World world, int s, Hand h, int titan, Vector2 part, Vector2 place, float far)
    {
        ref var hot = ref world.Characters.Next[s];
        var cold = world.Characters.Cold(s)!;
        long tick = world.Tick;
        cold.DrawnWeapon = h.Weapon;   // out of a fight the game puts it away
        var here = new Vector2(hot.Position.X, hot.Position.Z);
        bool near = Vector2.Distance(here, place) < 6 || Vector2.Distance(here, part) < far + 8;
        if (!near)
        {
            h.Strikes = false;
            if (tick - h.Walked < 60) return;
            h.Walked = tick;
            var order = new MoveOrder([h.Who], new Vector3(place.X, world.Walkability.GroundHeight(place.X, place.Y, hot.Position.Y), place.Y)) { Tick = tick + 1 };
            _own.Add(order);
            world.Defer(order);
            return;
        }

        var to = part - here;
        hot.Yaw = MathF.Atan2(to.X, to.Y);
        if (cold.Animation is { HasDrawYaw: true } drawn) drawn.DrawYaw = hot.Yaw;
        if (!h.Strikes)
        {
            if (tick - h.Start < Rest) return;
            (h.Strikes, h.Start) = (true, tick);
        }
        long t = tick - h.Start;
        if (t == Math.Clamp((int)(combat.Techniques[h.Tech].StrikeProgress(0) * h.Ticks), 1, h.Ticks - 1)) combat.Execute(world, s, titan, ++h.Blows & 0xFFFF);
        if (t >= h.Ticks) (h.Strikes, h.Start) = (false, tick);
    }

    /// <summary>The swing; asked on any thread, from state the last tick left.</summary>
    public static CombatMove? Move(World world, CharacterId id, long tick) =>
        s_worlds.TryGetValue(world, out var s) && s._hands.TryGetValue(id.Slot, out var h) && h.Who == id && h is { On: true, Strikes: true }
            ? new CombatMove(s.Technique(h.Tech), Math.Clamp((tick - h.Start) / (float)h.Ticks, 0, 1)) : null;

    CombatTechnique Technique(int n) => combat.Techniques[n];

    public void Hash(ref StateHasher hasher)
    {
        foreach (var h in _hands.Values)
        {
            hasher.Add(h.Who);
            hasher.Add(h.On);
            hasher.Add(h.Start);
            hasher.Add(h.Blows);
        }
    }
}
