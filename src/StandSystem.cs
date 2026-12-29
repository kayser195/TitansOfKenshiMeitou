using System.Numerics;
using HarmonyLib;
using Meitou.Data.Gameplay.Combat;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Movement;

namespace TitansOfKenshiMeitou;

/// <summary>
/// Fighters at the part they are ordered to attack. The game fights a creature at its middle; for these fighters the leg is the opponent: each gets a
/// place of its own round it, walks there and keeps to it as the leviathan moves, faces the leg, and swings and hits by the distance to the leg.
/// Shots aim at the part. Every tick starts with one serial step that writes the places; the fight's own steps, on many threads, only read them.
/// </summary>
public sealed class StandSystem(CombatSystem combat, AimSystem aims) : ITickSystem, IStateHashed
{
    /// <summary>A fighter's place at a leg.</summary>
    public sealed record Place(CharacterId Titan, int Part, Vector2 At, Vector2 Leg, float Radius, Vector2 Middle, float Room, float Gap, bool May)
    {
        /// <summary>Whether it is this fighter's turn to be one of the few the game lets close in on one opponent.</summary>
        public bool Turn { get; init; }
        /// <summary>Whether the leviathan is down.</summary>
        public bool Low { get; init; }
    }

    /// <summary>A shooter's part.</summary>
    sealed record Shot(CharacterId Titan, Vector3 Mark);

    /// <summary>A shooter this tick: where the game has the end of the crossbow, or the gunner of a turret stands, and what the shot goes at; null: not at a part.</summary>
    readonly record struct Shooter(Vector3 At, bool Turret, Shot? Shot);

    static volatile Shooter[] s_shooters = [];

    static volatile Dictionary<CharacterCold, Place> s_places = [];
    static volatile Dictionary<CharacterCold, Shot> s_shots = [];

    /// <summary>How near the leviathan the walk to the place starts (farther off the game's own chase runs), and the room between two places.</summary>
    const float Near = 330, Spacing = 13;

    /// <summary>The leg each fighter was given, so that it does not change its mind while the leg can still be hit.</summary>
    readonly SortedDictionary<int, (CharacterId Who, CharacterId Titan, int Spot, int Order, Posture Lies)> _legs = [];
    readonly HashSet<CharacterCold> _held = [];
    /// <summary>When each fighter last swung at a leg, so that those at a standing leg take turns.</summary>
    readonly SortedDictionary<int, long> _swung = [];
    /// <summary>When each fighter last had its turn, and since when it has the present one (-1: it waits).</summary>
    readonly SortedDictionary<int, (long Had, long Since)> _turns = [];
    /// <summary>When each last broke off a swing to go to a part that came into reach.</summary>
    readonly SortedDictionary<int, long> _brokeOff = [];

    /// <summary>The leviathans as they are drawn this tick, for the bolts.</summary>
    static volatile Shape.Figure[] s_figures = [];

    /// <summary>How many may swing at one standing leg at a time; the others wait this much farther off.</summary>
    public const int Swingers = 3;
    const float StepBack = 12, Clear = 85;

    /// <summary>
    /// Whether the mod itself says who may strike at a leviathan: three at each leg, everybody who has room while it is down. The game lets only five fighters
    /// close in on one opponent; in a version this does not fit they take turns, five at a time.
    /// </summary>
    public static bool OwnTurns { get; private set; } = Patches.Fits(typeof(CombatSystem), "HasSlot", "MayJoin");

    /// <summary>Whether a gunner's or shooter's shots go at a leviathan's part.</summary>
    public static bool Aims(CharacterCold who) => s_shots.ContainsKey(who);

    /// <summary>The leg <paramref name="who"/> stands at; null: none.</summary>
    public static int? PartOf(CharacterCold? who) => who is not null && s_places.TryGetValue(who, out var place) ? place.Part : null;

    public static Place? PlaceOf(CharacterCold who) => s_places.GetValueOrDefault(who);

    #region Places

    public void Inputs(World world, IReadOnlyList<SimCommand> commands)
    {
        var places = new Dictionary<CharacterCold, Place>(ReferenceEqualityComparer.Instance);
        var shots = new Dictionary<CharacterCold, Shot>(ReferenceEqualityComparer.Instance);
        var figures = new Dictionary<int, Shape.Figure>();
        for (int t = 0; t < world.Characters.HighWater; t++)
            if (world.Characters.Next[t].Alive && world.Characters.Cold(t) is { Medical: not null } titan && Titans.Is(titan.RecordId))
                figures[t] = Shape.FigureOf(world, t, titan, world.Characters.Next[t]);
        Arrange(world, figures, places, shots);

        // Whoever lost its place goes back to the game's own chase.
        foreach (var cold in _held.Where(c => !places.ContainsKey(c)).ToArray())
        {
            cold.PursuitPaused = false;
            _held.Remove(cold);
            _slotOf.Remove(cold);
        }
        (s_places, s_shots, s_figures, s_shooters) = (places, shots, [.. figures.Values], figures.Count > 0 ? Shooters(world, shots) : []);
    }

    /// <summary>
    /// Everybody who shoots, with the point the game shoots from: a crossbow's as the game itself reckons it from the place and heading of the last tick, a
    /// turret's by its gunner. The game's aim (<see cref="AimShot"/>) tells only that point, and by it the shooter is known.
    /// </summary>
    Shooter[] Shooters(World world, Dictionary<CharacterCold, Shot> shots)
    {
        var table = world.Characters;
        var all = new List<Shooter>();
        for (int s = 0; s < table.HighWater; s++)
        {
            if (!table.Previous[s].Alive || table.Cold(s) is not { } cold) continue;
            bool gunner = cold.Gunning is not null;
            if (!gunner && !combat.StateOf(table.IdOf(s)).Ranged) continue;
            var me = table.Previous[s];
            all.Add(new Shooter(gunner ? me.Position : me.Position + new Vector3(MathF.Sin(me.Yaw) * RangedTuning.BarrelForward, RangedTuning.BarrelHeight, MathF.Cos(me.Yaw) * RangedTuning.BarrelForward),
                gunner, shots.GetValueOrDefault(cold)));
        }
        return [.. all];
    }

    void Arrange(World world, Dictionary<int, Shape.Figure> figures, Dictionary<CharacterCold, Place> places, Dictionary<CharacterCold, Shot> shots)
    {
        var table = world.Characters;
        var fighters = new List<(int Slot, CharacterId Titan, int Spot, Posture Lies)>();
        var seen = new HashSet<int>();
        foreach (var (who, target, order) in aims.Orders)
        {
            if (!table.TryResolveNext(who, out int s) || table.Cold(s) is not { Medical.Incapacitated: false } cold) continue;
            if (!table.TryResolveNext(target, out int t) || table.Cold(t) is not { Medical: { Dead: false } body } titan) continue;
            var hot = table.Next[t];
            var state = combat.StateOf(who);
            if ((cold.Gunning is not null || state.Ranged && !Blocked(world, who, state.Shots)) && order >= 0 && AimSystem.CanBeHit(body, Parts.Index(body, order)))
                shots[cold] = new Shot(target, figures[t].Mark(order));
            else if ((cold.Gunning is not null || state.Ranged) && order < 0 && figures[t].Balls is not null) shots[cold] = new Shot(target, figures[t].Middle);
            if (state.Ranged || cold.Gunning is not null || cold.Bashing is not null) continue;
            if (state.TargetSlot != t || state.TargetGeneration != target.Generation || table.Next[s].Task != (byte)CharacterTask.Attack) continue;
            // Close up it goes round whatever stands between (Past); the game would send it to the body's middle and leave it standing at a tree.
            if (Vector3.Distance(table.Next[s].Position, hot.Position) > Near) continue;

            var low = FallSystem.PostureOf(world, target);
            seen.Add(who.Slot);
            if (!_legs.TryGetValue(who.Slot, out var kept) || kept.Who != who || kept.Titan != target || kept.Order != order || kept.Lies != low
                || kept.Spot >= 0 && !AimSystem.CanBeHit(body, Parts.Index(body, Shape.Spots(low)[kept.Spot].Part)))
            {
                int before = kept.Who == who && kept.Titan == target ? kept.Spot : -1;
                var stood = kept.Lies;
                int spot = SpotFor(table.Next[s].Position, hot, titan, body, order, low);
                if (low != Posture.Standing && spot >= 0 && (order >= Shape.Legs || low == Posture.Hill)) spot = WithRoom(who, target, spot, table.Next[s].Position, hot, titan, body, low);
                kept = _legs[who.Slot] = (who, target, spot, order, low);
                // It falls, and the ordered part comes into reach: nobody ends a long swing at a leg first.
                if (order >= Shape.Legs && low != Posture.Standing && kept.Spot >= 0 && Shape.Spots(low)[kept.Spot].Part == order && before >= 0 && Shape.Spots(stood)[before].Part != order
                    && state.AttackTech >= 0 && state.AttackStart + state.AttackTicks - world.Tick > 30 && world.Tick - _brokeOff.GetValueOrDefault(who.Slot, -1000) > 150)
                {
                    _brokeOff[who.Slot] = world.Tick;
                    world.Defer(new StopCommand([who]) { Tick = world.Tick + 1 });
                    world.Defer(new TitanCommand(TitanDo.Attack, [who], target, order) { Tick = world.Tick + 2 });
                }
            }
            if (kept.Spot >= 0) fighters.Add((s, target, kept.Spot, low));
        }
        foreach (int gone in _legs.Keys.Where(k => !seen.Contains(k)).ToArray()) _legs.Remove(gone);

        foreach (int gone in _swung.Keys.Where(k => !seen.Contains(k)).ToArray()) _swung.Remove(gone);

        foreach (var group in fighters.GroupBy(f => (f.Titan, f.Spot, f.Lies)))
        {
            int t = group.Key.Titan.Slot;
            Spread(world, table.Cold(t)!, table.Next[t], group.Key.Titan, Shape.Spots(group.Key.Lies)[group.Key.Spot], group.Key.Lies, [.. group.Select(f => f.Slot)], places);
        }
        foreach (int gone in _turns.Keys.Where(k => !seen.Contains(k)).ToArray()) _turns.Remove(gone);
        foreach (var group in fighters.GroupBy(f => f.Titan)) TakeTurns(world, [.. group.Select(f => f.Slot)], places);
    }

    /// <summary>
    /// Where there is still room of the exposed parts of a leviathan that is down: at the wanted place, at the same part's other side, or else at the nearest.
    /// </summary>
    int WithRoom(CharacterId who, CharacterId target, int wanted, Vector3 from, in CharacterHot hot, CharacterCold titan, MedicalState body, Posture low)
    {
        var spots = Shape.Spots(low);
        float size = Shape.Size(titan);
        if (Room(wanted)) return wanted;
        int best = -1;
        float least = float.MaxValue;
        for (int n = 0; n < spots.Length; n++)
        {
            if (spots[n].Part < Shape.Legs || !AimSystem.CanBeHit(body, Parts.Index(body, spots[n].Part)) || !Room(n)) continue;
            float d = Vector2.Distance(new(from.X, from.Z), Shape.Local(hot.Position, hot.Yaw, spots[n].X * size, spots[n].Z * size)) + (low == Posture.Hill || spots[n].Part == spots[wanted].Part ? 0 : 1000);
            if (d < least) (best, least) = (n, d);
        }
        return best >= 0 ? best : wanted;

        bool Room(int n) => _legs.Values.Count(l => l.Who != who && l.Titan == target && l.Lies == low && l.Spot == n) < (int)(2 * spots[n].Free * (spots[n].Radius * size + 12) / Spacing) + 1;
    }

    /// <summary>
    /// The game lets five fighters close in on one opponent, and those who got there first stay there; a sixth would stand at the part for the whole fight and
    /// never strike. So the five who may are always those who waited longest: whoever has struck, or has had a turn for a while without striking, is out until
    /// the others had theirs.
    /// </summary>
    void TakeTurns(World world, int[] slots, Dictionary<CharacterCold, Place> places)
    {
        var table = world.Characters;
        long tick = world.Tick;
        var ready = new List<(int Slot, bool Busy, long Had)>();
        foreach (int s in slots)
        {
            var state = combat.StateOf(table.IdOf(s));
            var turn = _turns.GetValueOrDefault(s, (0, -1));
            bool swings = state.AttackTech >= 0;
            if (swings) turn = (tick, -1);
            else if (turn.Item2 >= 0 && tick - turn.Item2 > TurnLasts) turn = (tick, -1);
            _turns[s] = turn;
            var place = places[table.Cold(s)!];
            // Whoever still runs up keeps nobody waiting who is there.
            bool there = Vector2.Distance(new(table.Next[s].Position.X, table.Next[s].Position.Z), place.Leg) < place.Radius + Arrives;
            if (swings || place.May && there && !state.Down && tick >= state.StunUntil && tick >= state.PauseUntil) ready.Add((s, swings || state.Approaching, turn.Item1));
        }
        var now = ready.OrderByDescending(r => r.Busy).ThenBy(r => r.Had).ThenBy(r => r.Slot).Take(OwnTurns ? int.MaxValue : CombatSystem.MaxEngaged).Select(r => r.Slot).ToHashSet();
        foreach (int s in slots)
        {
            var cold = table.Cold(s)!;
            var (had, since) = _turns[s];
            _turns[s] = (had, !now.Contains(s) ? -1 : since < 0 ? tick : since);
            places[cold] = places[cold] with { Turn = now.Contains(s) };
            // Who waits has, to the game, no clear way: it takes it off the list, and does not keep a place on it free for it.
            if (!now.Contains(s) && cold.Steer is { } steer)
                (steer.LineTarget, steer.LineGeneration, steer.LineTick, steer.LineClear) = (places[cold].Titan.Slot, places[cold].Titan.Generation, tick + 2, false);
        }
    }

    /// <summary>How near its part a fighter must be to have a turn.</summary>
    const float Arrives = 60;

    /// <summary>In ticks: how long a turn lasts without a swing.</summary>
    const int TurnLasts = 150;

    /// <summary>
    /// Whether a crossbow fighter that has not shot for <see cref="Patience"/> ticks, as when a friend stands in its line to the part, aims at the
    /// body's middle as the game does, for a while; its hits still count for the part.
    /// </summary>
    bool Blocked(World world, CharacterId who, int shots)
    {
        if (!_shooters.TryGetValue(who.Slot, out var s) || s.Who != who) s = (who, shots, world.Tick, 0);
        if (s.Shots != shots) (s.Shots, s.Tick) = (shots, world.Tick);
        else if (world.Tick - s.Tick > Patience && world.Tick >= s.Until) s.Until = world.Tick + 30 * 60;
        _shooters[who.Slot] = s;
        return world.Tick < s.Until;
    }

    const int Patience = 270;
    readonly SortedDictionary<int, (CharacterId Who, int Shots, long Tick, long Until)> _shooters = [];

    /// <summary>
    /// Where to stand (one of <see cref="Shape.Spots"/>): at the ordered part while it can be hit and reached, at the nearer side when it has two; for a
    /// leg that is finished the other of its pair, then the other pair; for a part out of reach, or no order, the nearest leg that stands, else the
    /// nearest that can be hit.
    /// </summary>
    static int SpotFor(Vector3 from, in CharacterHot titan, CharacterCold cold, MedicalState body, int order, Posture low)
    {
        var spots = Shape.Spots(low);
        var hot = titan;
        if (low == Posture.Hill) return Nearest(-1);
        if (order >= 0 && Nearest(order) is >= 0 and var ordered) return ordered;
        if (order is >= 0 and < Shape.Legs)
            foreach (int leg in (ReadOnlySpan<int>)[order ^ 1, (order + 2) % 4, (order + 2) % 4 ^ 1])
                if (Nearest(leg) is >= 0 and var other) return other;
        return Nearest(-1);

        int Nearest(int wanted)
        {
            int best = -1;
            float nearest = float.MaxValue;
            for (int n = 0; n < spots.Length; n++)
            {
                if (wanted >= 0 ? spots[n].Part != wanted : spots[n].Part >= Shape.Legs && low != Posture.Hill) continue;
                int part = Parts.Index(body, spots[n].Part);
                if (!AimSystem.CanBeHit(body, part)) continue;
                float size = Shape.Size(cold);
                float d = Vector2.Distance(new(from.X, from.Z), Shape.Local(hot.Position, hot.Yaw, spots[n].X * size, spots[n].Z * size)) + (wanted < 0 && body.Parts[part].IsDown ? 1e6f : 0);
                if (d < nearest) (best, nearest) = (n, d);
            }
            return best;
        }
    }

    /// <summary>
    /// Spreads the fighters over the free side of the part in the order they stand round it, so that no two paths cross. At a standing leg three swing at
    /// a time, in turns; at a leviathan that is down everybody does.
    /// </summary>
    void Spread(World world, CharacterCold titan, in CharacterHot hot, CharacterId id, in Shape.Spot spot, Posture lies, int[] slots, Dictionary<CharacterCold, Place> places)
    {
        var table = world.Characters;
        bool low = lies != Posture.Standing;
        float size = Shape.Size(titan);
        var middle = new Vector2(hot.Position.X, hot.Position.Z);
        // While it pulls itself along everybody goes to his place where it will lie after the pull; the part itself is where it is.
        var (from, yaw) = BodySystem.PullOf(world, id) ?? (hot.Position, hot.Yaw);
        var leg = Shape.Local(from, yaw, spot.X * size, spot.Z * size);
        var now = Shape.Local(hot.Position, hot.Yaw, spot.X * size, spot.Z * size);
        float thick = spot.Radius * size, room = lies == Posture.Hill ? 100 : CombatSteering.Radius(titan);
        var outward = Shape.Turned(yaw, spot.OutX, spot.OutZ);
        float outer = MathF.Atan2(outward.X, outward.Y);
        var round = slots.Select(s =>
        {
            var to = new Vector2(table.Next[s].Position.X, table.Next[s].Position.Z) - leg;
            return (Slot: s, Angle: MathF.IEEERemainder(MathF.Atan2(to.X, to.Y) - outer, MathF.Tau));
        }).OrderBy(x => x.Angle).ThenBy(x => x.Slot).ToArray();

        foreach (int s in slots)
            if (combat.StateOf(table.IdOf(s)).AttackTech >= 0) _swung[s] = world.Tick;
        var may = low ? [.. slots] : OwnTurns ? Hold(world, id, spot.Part, [.. slots.Where(Can)], [.. slots.Where(Near)])
            : new HashSet<int>(slots.Where(Can).OrderByDescending(s => combat.StateOf(table.IdOf(s)).AttackTech >= 0).ThenBy(s => _swung.GetValueOrDefault(s)).ThenBy(s => s).Take(Swingers));

        float step = MathF.Min(Spacing / (thick + 12), 2 * spot.Free / round.Length);
        for (int n = 0; n < round.Length; n++)
        {
            int s = round[n].Slot;
            var cold = table.Cold(s)!;
            var state = combat.StateOf(table.IdOf(s));
            float gap = 0.5f * CombatTuning.StandGap(state.Reach, cold.Fighter?.WeaponLength ?? 0, false);
            float angle = outer + (n - (round.Length - 1) / 2f) * step;
            float off = thick + 6 + gap;
            if (!may.Contains(s))
            {
                // Who waits stands clear of the foot, also of where it comes down in a stomp.
                off += StepBack;
                if (!low && OwnTurns)
                    while (off < thick + Clear && BodySystem.UnderFoot(spot.Part, Shape.Off(leg + new Vector2(MathF.Sin(angle), MathF.Cos(angle)) * off - middle, hot.Yaw), size, 10)) off += 5;
            }
            var at = Standable(world, leg, angle, off, table.Next[s].Position.Y);
            bool busy = state.AttackTech >= 0 || state.ReactTech >= 0 || state.Down || world.Tick < state.StunUntil;
            float away = Vector2.Distance(at, new(table.Next[s].Position.X, table.Next[s].Position.Z));
            places[cold] = new Place(id, spot.Part, at, now, thick, middle, room, gap, may.Contains(s) && (spot.Part < Shape.Legs || FallSystem.Struck(world, id))) { Low = low };

            cold.PursuitPaused = true;
            cold.CombatRunning = away > (cold.CombatRunning ? 10 : 25);
            _held.Add(cold);
            _slotOf[cold] = s;
            var steer = cold.Steer ??= new SteerState();
            if (steer.Margin <= 0) steer.Margin = CombatSteering.FirstMargin * 4;
            steer.LineTick = 0;   // what it knew of the way to the body's middle does not count for the part
            (steer.Active, steer.Target, steer.Face, steer.ChaseTarget) = (!busy, id.Slot, id.Slot, -1);
            ref var next = ref table.Next[s];
            if (!busy && (next.Flags & (ushort)MoveFlags.AnyPath) != 0)
            {
                next.Flags = (ushort)(next.Flags & ~(ushort)MoveFlags.AnyPath);
                next.PathCursor = 0;
                cold.PathRequest = 0;
            }
        }

        // The place wanted, or the nearest one round the part that can be stood on.
        static Vector2 Standable(World world, Vector2 leg, float angle, float far, float y)
        {
            var wanted = At(angle);
            for (int n = 0; n <= 10; n++)
            {
                var at = n == 0 ? wanted : At(angle + (n + 1) / 2 * 0.2f * (n % 2 == 1 ? 1 : -1));
                if (world.Walkability.IsWalkable(at.X, at.Y, world.Walkability.GroundHeight(at.X, at.Y, y))) return at;
            }
            return wanted;

            Vector2 At(float a) => leg + new Vector2(MathF.Sin(a), MathF.Cos(a)) * far;
        }

        bool Near(int s) => !combat.StateOf(table.IdOf(s)).Down && Vector2.Distance(leg, new(table.Next[s].Position.X, table.Next[s].Position.Z)) < thick + 150;

        // Only those already at the leg and on their feet get a turn.
        bool Can(int s)
        {
            var state = combat.StateOf(table.IdOf(s));
            return !state.Down && world.Tick >= state.StunUntil && Vector2.Distance(leg, new(table.Next[s].Position.X, table.Next[s].Position.Z)) < thick + Clear + 15;
        }
    }

    /// <summary>Who has the three places at each leg.</summary>
    readonly SortedDictionary<(int Titan, int Leg), List<CharacterId>> _holders = [];

    /// <summary>
    /// The three who strike at a leg: whoever has a place keeps it until he is badly hurt or gone; then the freshest of those who wait takes it. One who is badly
    /// hurt keeps it only as long as nobody fresher waits.
    /// </summary>
    HashSet<int> Hold(World world, CharacterId titan, int leg, List<int> ready, HashSet<int> there)
    {
        var table = world.Characters;
        if (!_holders.TryGetValue((titan.Slot, leg), out var held)) _holders[(titan.Slot, leg)] = held = [];
        held.RemoveAll(id => !there.Contains(id.Slot) || table.IdOf(id.Slot) != id);
        var waiting = ready.Where(s => !held.Contains(table.IdOf(s))).OrderByDescending(s => MathF.Round(Fresh(table.Cold(s)!), 2)).ThenBy(s => s).ToList();
        foreach (int s in waiting)
        {
            if (held.Count >= Swingers)
            {
                var worst = held.MinBy(id => Fresh(table.Cold(id.Slot)!));
                if (Fresh(table.Cold(worst.Slot)!) is var hurt && (hurt >= BadlyHurt || Fresh(table.Cold(s)!) < hurt + Fresher) || combat.StateOf(worst).AttackTech >= 0) break;
                held.Remove(worst);
            }
            held.Add(table.IdOf(s));
        }
        return [.. held.Select(id => id.Slot)];
    }

    /// <summary>How little of a fighter's health is badly hurt, and how much more another must have to take the place.</summary>
    const float BadlyHurt = 0.3f, Fresher = 0.2f;

    /// <summary>How well somebody is: the share left of what would put him out first, a part of his body or his blood.</summary>
    static float Fresh(CharacterCold who)
    {
        if (who.Medical is not { } body) return 0;
        float least = 1;
        foreach (var part in body.Parts)
            if (part.Template.Type is Meitou.Data.Gameplay.Bodies.BodyPartType.Head or Meitou.Data.Gameplay.Bodies.BodyPartType.Torso) least = MathF.Min(least, part.Fraction);
        return least;
    }

    #endregion

    #region Patches

    /// <summary>Puts the patches in. Each leaves everyone without a place, or a shooter without a part, to the game's own code.</summary>
    public static void Patch(Harmony harmony, Action<string> log)
    {
        Prefix("steer", "fighters do not walk round to the part they are ordered to, and the leviathan turns as the game turns it", typeof(CombatSteering), nameof(CombatSteering.Velocity), nameof(Steer));
        Prefix("gap", "fighters pick their blows by the distance to the leviathan's middle", typeof(CombatTuning), "Gap", nameof(LegGap));
        Prefix("range", "fighters may not strike at the part they stand at", typeof(CombatTuning), "InAskRange", nameof(LegRange));
        Prefix("strike", "blows at a part may miss", typeof(CombatSystem), "Strike", nameof(StrikeLeg));
        Prefix("way", "fighters may stand at the head without striking where a rock is behind it", typeof(CombatSystem), nameof(CombatSystem.SteersAt), nameof(SteersAtPart));
        OwnTurns = Patches.Put(log, "turns", "only five fighters at a time strike at the leviathan", () =>
        {
            harmony.Patch(Patches.Method(typeof(CombatSystem), "HasSlot"), prefix: new HarmonyMethod(typeof(StandSystem), nameof(MayStrike)));
            harmony.Patch(Patches.Method(typeof(CombatSystem), "MayJoin"), prefix: new HarmonyMethod(typeof(StandSystem), nameof(MayStrike)));
        });
        if (!OwnTurns) log("fighters take turns at the leviathan, five at a time");
        Patches.Put(log, "aim", "crossbows and turrets aim at the leviathan's middle, not at the ordered part",
            () => harmony.Patch(Patches.Method(typeof(CombatSystem), "AimPoint"), postfix: new HarmonyMethod(typeof(StandSystem), nameof(AimShot))));
        Patches.Put(log, "bolts", "bolts may fly through the leviathan's head and feet", () => Bolts.Patch(harmony));

        void Prefix(string name, string lost, Type type, string method, string patch) =>
            Patches.Put(log, name, lost, () => harmony.Patch(Patches.Method(type, method), prefix: new HarmonyMethod(typeof(StandSystem), patch)));
    }

    /// <summary>The one patch on the game's steering in a fight: the leviathan's own walk, and that of the fighters at its parts.</summary>
    static bool Steer(World world, int i, CharacterCold cold, float maxSpeed, bool moving, ref Vector2 face, ref Vector2 __result)
    {
        if (!BodySystem.Moves(cold, out var move)) return Walk(world, i, cold, maxSpeed, moving, ref face, ref __result);
        (__result, face) = move;
        return false;
    }

    /// <summary>The walk to the place: between its feet or round its body rather than through it, running while far, facing the leg once near.</summary>
    static bool Walk(World world, int i, CharacterCold cold, float maxSpeed, bool moving, ref Vector2 face, ref Vector2 __result)
    {
        if (!s_places.TryGetValue(cold, out var place)) return true;
        var p = world.Characters.Previous[i].Position;
        var me = new Vector2(p.X, p.Z);
        var to = place.At - me;
        float left = to.Length();
        face = Unit(place.Leg - me);
        __result = Vector2.Zero;
        if (left < (moving ? 1 : 3)) return false;
        var way = Past(world, p, place.Low ? Out(world, place, me) : Between(me, place.At, RoomSystem.Of(place.Titan)), left);
        float speed = MathF.Min(cold.CombatRunning ? maxSpeed : MathF.Min(maxSpeed, CombatSteering.FootworkCap), left * 4);
        if (cold.CombatRunning) face = way;
        __result = way * speed;
        return false;
    }

    /// <summary>The direction, bent as little as it takes to pass a tree or a rock in the way; the straight walk of a fight would stop at it.</summary>
    static Vector2 Past(World world, Vector3 at, Vector2 way, float left)
    {
        if (Free(way)) return way;
        for (int n = 1; n <= 8; n++)
        {
            var (sin, cos) = MathF.SinCos((n + 1) / 2 * 30 * MathF.PI / 180 * (n % 2 == 1 ? 1 : -1));
            var bent = new Vector2(way.X * cos + way.Y * sin, way.Y * cos - way.X * sin);
            if (Free(bent)) return bent;
        }
        return way;

        bool Free(Vector2 w)
        {
            float d = MathF.Min(left, 18), x = at.X + w.X * d, z = at.Z + w.Y * d;
            return world.Walkability.LineOfSight(at, new Vector3(x, world.Walkability.GroundHeight(x, z, at.Y), z), 0);
        }
    }

    static Vector2 Unit(Vector2 v) => v.LengthSquared() > 1e-6f ? Vector2.Normalize(v) : Vector2.UnitY;

    /// <summary>
    /// The way of somebody close to a body that lies there: straight to his place if nothing of it is between, or else first out from between its limbs, where the
    /// way round it is shortest, then round it, and in where the way to his place is open.
    /// </summary>
    static Vector2 Out(World world, Place place, Vector2 me)
    {
        var (goal, body) = (place.At, RoomSystem.Of(place.Titan));
        var (middle, room) = (place.Middle, place.Room + 6);
        if (world.Characters.TryResolveNext(place.Titan, out int t) && world.Characters.Cold(t) is { } titan && world.Characters.Previous[t].Position is var at)
            (middle, room) = (new(at.X, at.Z), Limbs * Shape.Size(titan));
        if (Open(me, goal, body)) return Unit(goal - me);
        // Where a limb lies between his place and the outside next to it, he goes in at the nearest point round the body from which the way to it is open.
        var gate = goal;
        var (least, mine) = (float.MaxValue, Unit(me - middle));
        for (int n = 0; n < 24; n++)
        {
            var (sin, cos) = MathF.SinCos(n * MathF.Tau / 24);
            var from = middle + new Vector2(sin, cos) * (room + 4);
            float cost = room * MathF.Acos(Math.Clamp(sin * mine.X + cos * mine.Y, -1, 1)) + Vector2.Distance(from, goal);
            if (cost < least && Open(from, goal, body)) (least, gate) = (cost, from);
        }
        if (Vector2.Distance(me, middle) >= room) return Round(me, gate, middle, room);
        var (best, way) = (float.MaxValue, Vector2.Zero);
        var aim = Unit(gate - middle);
        for (int n = 0; n < 24; n++)
        {
            var (sin, cos) = MathF.SinCos(n * MathF.Tau / 24);
            var end = middle + new Vector2(sin, cos) * (room + 4);
            float cost = Vector2.Distance(me, end) + room * MathF.Acos(Math.Clamp(sin * aim.X + cos * aim.Y, -1, 1));
            if (cost < best && Open(me, end, body)) (best, way) = (cost, Unit(end - me));
        }
        return best < float.MaxValue ? way : Round(me, gate, middle, room);
    }

    /// <summary>In the model's units: how far from its middle its feet and the edges of its shell are, at the most, as it lies there.</summary>
    const float Limbs = 88;

    /// <summary>Whether a straight walk does not lead into any of it; out of what he is in already he may go.</summary>
    static bool Open(Vector2 from, Vector2 to, RoomSystem.Disc[] body)
    {
        var line = to - from;
        float length = MathF.Max(line.Length(), 1e-3f);
        line /= length;
        foreach (var disc in body)
        {
            var d = disc.At - from;
            float along = Vector2.Dot(d, line);
            if (along > 0 && Vector2.DistanceSquared(disc.At, from + line * MathF.Min(along, length)) < disc.Radius * disc.Radius) return false;
        }
        return true;
    }

    /// <summary>The direction from <paramref name="me"/> to <paramref name="goal"/> past the first of its feet in the way.</summary>
    static Vector2 Between(Vector2 me, Vector2 goal, RoomSystem.Disc[] feet)
    {
        var straight = Unit(goal - me);
        float length = Vector2.Distance(me, goal), first = float.MaxValue;
        var way = straight;
        foreach (var foot in feet)
        {
            var to = foot.At - me;
            float along = Vector2.Dot(to, straight), room = foot.Radius + 1;
            if (along <= 0 || along >= length || along >= first || MathF.Abs(to.X * straight.Y - to.Y * straight.X) >= room) continue;
            (first, way) = (along, Round(me, goal, foot.At, room));
        }
        return way;
    }

    /// <summary>The direction from <paramref name="me"/> to <paramref name="goal"/> past a circle of <paramref name="room"/> round <paramref name="middle"/>.</summary>
    static Vector2 Round(Vector2 me, Vector2 goal, Vector2 middle, float room)
    {
        var straight = Unit(goal - me);
        var centre = middle - me;
        float along = Vector2.Dot(centre, straight), length = Vector2.Distance(me, goal);
        float across = centre.X * straight.Y - centre.Y * straight.X;
        if (along <= 0 || along >= length || MathF.Abs(across) >= room) return straight;
        float d = centre.Length();
        var side = Unit(centre);
        var tangent = across > 0 ? new Vector2(-side.Y, side.X) : new Vector2(side.Y, -side.X);
        if (d <= room) return Unit(tangent - side * 0.3f);
        float sin = room / d, cos = MathF.Sqrt(1 - sin * sin);
        return side * cos + tangent * sin;
    }

    /// <summary>
    /// The game asks whether a fighter may close in on its opponent, and whether it may have one of the few places to attack from. For one with a place at a
    /// leviathan's part the place itself is the answer; for everybody else, and at every other opponent, the game decides.
    /// </summary>
    static bool MayStrike(World world, int i, int t, ref bool __result)
    {
        if (world.Characters.Cold(i) is not { } cold || !s_places.TryGetValue(cold, out var place) || place.Titan.Slot != t) return true;
        __result = place is { May: true, Turn: true };
        return false;
    }

    static bool LegGap(Vector3 from, CharacterCold? me, CharacterCold? target, ref float __result)
    {
        if (me is null || !s_places.TryGetValue(me, out var place) || !Titans.Is(target?.RecordId ?? "")) return true;
        __result = MathF.Max(0, Vector2.Distance(new(from.X, from.Z), place.Leg) - Room(me) - place.Radius);
        return false;
    }

    /// <summary>The fighter's own body in a swing's distance, as the game counts it: 1.5 times its footprint.</summary>
    static float Room(CharacterCold me) => 1.5f * (me.Race?.PathfindFootprintRadius ?? 4) * (me.Medical?.ScaleK ?? 1);

    static bool LegRange(Vector3 from, float reach, CharacterCold me, CharacterCold target, ref bool __result)
    {
        if (!s_places.TryGetValue(me, out var place) || !Titans.Is(target.RecordId)) return true;
        if (!place.May)
        {
            __result = false;
            return false;
        }
        // The game asks from far out and walks in; here a fighter swings from its place, so that it does not cut at the air while the leg swings away.
        __result = Vector2.Distance(new(from.X, from.Z), place.Leg) - place.Radius - Room(me) <= MathF.Min(reach, place.Gap + 6);
        return false;
    }

    /// <summary>
    /// Before a swing the game wants a clear way from the fighter to its target's middle. A lying leviathan's head is so far from it that a rock or a slope
    /// between them, or under the body, held every swing back; at a part only the way to the part counts, and beside it nothing.
    /// </summary>
    static bool SteersAtPart(World world, int a, int t, ref bool __result)
    {
        if (world.Characters.Cold(a) is not { } cold || !s_places.TryGetValue(cold, out var place) || place.Titan.Slot != t) return true;
        if (world.Sight.PlaceOf(a) != world.Sight.PlaceOf(t)) return true;
        if (!place.Turn)
        {
            // With no clear way the game takes it off the list of those who close in.
            __result = false;
            return false;
        }
        var from = world.Characters.Previous[a].Position;
        if (Vector2.Distance(new(from.X, from.Z), place.Leg) < place.Radius + Room(cold) + place.Gap + 25) __result = true;
        else __result = world.Walkability.LineOfSight(from, new Vector3(place.Leg.X, world.Walkability.GroundHeight(place.Leg.X, place.Leg.Y, from.Y), place.Leg.Y), 0);
        return !__result;
    }

    /// <summary>
    /// A blow of a fighter at a part: it lands on the leviathan when the part is in the blow's own reach from where the swing began. The game turns everybody who
    /// swings to its target's middle, so whoever stands beside the head goes past it as it swings; neither that turn nor that way counts here.
    /// </summary>
    static bool StrikeLeg(World world, int i, in CombatSlot s, CharacterCold cold, CombatTechnique tech, int blow, EffectBuffer effects)
    {
        if (!s_places.TryGetValue(cold, out var place) || s.TargetSlot != place.Titan.Slot) return true;
        if (!Reaches(s.AttackFrom, cold, place, tech.AttackDistance)) return false;
        effects.Emit(i, s.TargetSlot, CombatSystem.BlowEffect, s.AttackSeq, new Vector3(s.AttackTech, 0, 0), blow);
        return false;
    }

    /// <summary>The far edge of the game's attack zone (<c>CombatSystem.ZoneOf</c>), against the leg's own thickness.</summary>
    static bool Reaches(Vector3 at, CharacterCold me, Place place, float lunge)
    {
        var to = place.Leg - new Vector2(at.X, at.Z);
        float far = (me.Race?.PathfindFootprintRadius ?? 4) + MathF.Max(-1, lunge) + 0.75f * (me.Fighter?.WeaponLength ?? 0);
        return to.Length() - place.Radius <= far;
    }

    #region Bolts

    /// <summary>For other mods: the leviathan in <paramref name="slot"/> as it is drawn.</summary>
    public static Shape.Figure? FigureAt(int slot) => Array.Find(s_figures, f => f.Slot == slot);

    /// <summary>For other mods: the part each bolt met first on a leviathan.</summary>
    public static readonly int[] Met = new int[7];

    /// <summary>Apart, so that what it needs of the game is looked up only as its patch goes in.</summary>
    static class Bolts
    {
        public static void Patch(Harmony harmony) => harmony.Patch(Patches.Method(Patches.Type("Meitou.Simulation.Combat.ProjectileFlight"), "FirstBody"),
            prefix: new HarmonyMethod(typeof(Bolts), nameof(BoltMeets)));

        delegate bool Shootable(ReadOnlySpan<CharacterHot> state, CharacterTable table, int slot);
        delegate bool HitHull(Vector3 from, Vector3 seg, Vector3 feet, Vector3 half, out float t);

        static readonly Shootable s_shootable = AccessTools.MethodDelegate<Shootable>(AccessTools.Method(typeof(CombatSystem), "Shootable"));
        static readonly HitHull s_hitHull = AccessTools.MethodDelegate<HitHull>(AccessTools.Method(typeof(CombatSystem), "HitHull"));
        static readonly Func<CharacterCold, Vector3> s_hullHalf = AccessTools.MethodDelegate<Func<CharacterCold, Vector3>>(AccessTools.Method(typeof(CombatSystem), "HullHalf"));
        static readonly System.Reflection.FieldInfo[] s_bolt = [.. new[] { "Shooter", "Passed", "Position" }.Select(n =>
            AccessTools.Field(AccessTools.TypeByName("Meitou.Simulation.Combat.Projectile"), n) ?? throw new MissingFieldException("Projectile", n))];

        /// <summary>
        /// What a bolt meets on its way this tick. The game knows a leviathan only as a box round its middle, which its head and feet stick out of; near one,
        /// this does the game's own search with the leviathan's drawn parts in place of the box.
        /// </summary>
        static bool BoltMeets(World world, object p, Vector3 seg, float step, float after, float ground, ref float best, ref int __result)
        {
            var figures = s_figures;
            if (figures.Length == 0 || step < 1e-3f) return true;
            var from = (Vector3)s_bolt[2].GetValue(p)!;
            bool near = false;
            foreach (var figure in figures) near |= Vector3.Distance(from, figure.At) < 140 * figure.Size + step;
            if (!near) return true;

            var (shooter, passed) = ((int)s_bolt[0].GetValue(p)!, (int)s_bolt[1].GetValue(p)!);
            (best, __result) = (ground < 0 ? 1 : ground, -1);
            var table = world.Characters;
            var state = table.Previous;
            for (int other = 0; other < table.HighWater; other++)
            {
                if (other == shooter || other == passed || !s_shootable(state, table, other)) continue;
                float t;
                var figure = Array.Find(figures, f => f.Slot == other);
                if (figure is not null)
                {
                    if (figure.Meets(from, seg / step) is not { } met || met.T > step) continue;
                    t = met.T / step;
                    if (t > after && t < best) Met[met.Part]++;
                }
                else if (Vector3.DistanceSquared(from, state[other].Position) > 250 * 250 + step * step || !s_hitHull(from, seg, state[other].Position, s_hullHalf(table.Cold(other)!), out t)) continue;
                if (t > after && t < best) (best, __result) = (t, other);
            }
            return false;
        }
    }

    #endregion

    /// <summary>The game aims at a body's middle; an ordered shooter's shot aims at the part, led as the game leads it.</summary>
    static void AimShot(Vector3 barrel, in CharacterHot target, CharacterCold? cold, float shotSpeed, ref Vector3 __result)
    {
        if (cold is null || !Titans.Is(cold.RecordId)) return;
        Shooter? by = null;
        float nearest = 40 * 40;   // a turret's muzzle is not further from its gunner
        foreach (var shooter in s_shooters)
        {
            float d = Vector3.DistanceSquared(shooter.At, barrel);
            if (!shooter.Turret && d < 0.05f)
            {
                by = shooter;
                break;
            }
            if (shooter.Turret && d < nearest) (by, nearest) = (shooter, d);
        }
        if (by?.Shot is not { } shot) return;
        __result = shot.Mark + target.Velocity * (Vector3.Distance(barrel, shot.Mark) / MathF.Max(shotSpeed, 1));
    }

    #endregion

    /// <summary>The end of the tick: a fighter in a swing at a part faces the part; the game turned it to the leviathan's middle.</summary>
    public void SlowWorld(World world)
    {
        var table = world.Characters;
        foreach (var cold in _held)
        {
            if (!s_places.TryGetValue(cold, out var place) || !_slotOf.TryGetValue(cold, out int s) || !ReferenceEquals(table.Cold(s), cold)) continue;
            if (combat.StateOf(table.IdOf(s)) is not { AttackTech: >= 0, Ranged: false }) continue;
            ref var hot = ref table.Next[s];
            var to = place.Leg - new Vector2(hot.Position.X, hot.Position.Z);
            if (to.LengthSquared() < 1) continue;
            hot.Yaw = MathF.Atan2(to.X, to.Y);
            if (cold.Animation is { HasDrawYaw: true } drawn) drawn.DrawYaw = hot.Yaw;
        }
    }

    readonly Dictionary<CharacterCold, int> _slotOf = new(ReferenceEqualityComparer.Instance);

    public void Hash(ref StateHasher hasher)
    {
        foreach (var (who, titan, part, _, _) in _legs.Values)
        {
            hasher.Add(who);
            hasher.Add(titan);
            hasher.Add(part);
        }
    }
}
