using System.Numerics;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Meitou.Data.Gameplay.Ai;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Ai;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Locks;
using Meitou.Simulation.Movement;
using Meitou.Simulation.Player;
using Meitou.Simulation.Production;

namespace TitansOfKenshiMeitou;

/// <summary>
/// Whoever the leviathan hits is knocked off his feet: he flies a little, lies for a moment, gets up as the game has people get up, and goes on with what he was
/// told. The game does all of it, by its own knockout, only much shorter; what it forgets on the way, the orders, is kept here. Somebody knocked out by his
/// wounds is not this system's.
/// </summary>
public sealed class KnockSystem(CombatSystem combat, AimSystem aims, Action<string> log) : ITickSystem, IWorldReady, IModSaveData, IStateHashed
{
    /// <summary>In ticks: how long he lies.</summary>
    public const int Lies = 45;

    /// <summary>In seconds: the knockout the game is given. It ends sooner, by <see cref="Lies"/>; were the mod gone, by itself.</summary>
    internal const float Out = 4;

    /// <summary>How much faster than elsewhere he gets up: after a knockout the game's people take eight seconds, too long to lie there at every hit.</summary>
    const float Quick = 2;

    /// <summary>In ticks: how long a gunner may take back to his turret before his target is forgotten.</summary>
    const int Mans = 900;

    static readonly ConditionalWeakTable<World, KnockSystem> s_worlds = new();

    sealed class Fall
    {
        public CharacterId Who = CharacterId.None, Titan = CharacterId.None;
        public required LastingId Key;
        /// <summary>When he was hit last, and when he woke (-1: he still lies).</summary>
        public long Start, Woke = -1;
        /// <summary>Whether he was after the leviathan, and shoots; how often he was hit since he last stood.</summary>
        public bool Fights, Shoots;
        public int Hits;
        /// <summary>What he does as soon as he is up, each naming only him; and the turret he worked, with the tick he was sent back to it.</summary>
        public readonly List<SimCommand> Next = [];
        public string? Site;
        public long Sent = -1;
        /// <summary>From a save: the same, and the leviathan, by their lasting ids, until all of them are there.</summary>
        public List<(byte Kind, LastingId Id, int Part, Vector3 At)>? Saved;
        public LastingId By;
        /// <summary>When he would stand, by the game (0: not yet shortened), and how far the movement was a tick ago.</summary>
        public long Stands;
        public float Moved;
    }

    readonly SortedDictionary<int, Fall> _falls = [];
    World? _world;

    /// <summary>For other mods: how many were knocked down.</summary>
    public static int Knocks;

    /// <summary>In the one-on-one fight: since when somebody stands again after a knockdown, for as long as no hit knocks him down.</summary>
    readonly SortedDictionary<int, (CharacterId Who, long Tick)> _stood = [];

    Fall? Of(CharacterId who) => _falls.TryGetValue(who.Slot, out var f) && f.Who == who ? f : null;

    /// <summary>Whether <paramref name="who"/> lies or gets up after a hit; and how often he was hit since he last stood.</summary>
    public static bool Falls(World world, CharacterId who) => Hits(world, who) > 0;
    public static int Hits(World world, CharacterId who) => s_worlds.TryGetValue(world, out var s) && s.Of(who) is { } f ? f.Hits : 0;

    /// <summary>He is on his feet again: in a one-on-one nothing knocks him down for a moment.</summary>
    internal static void Stood(World world, CharacterId who)
    {
        if (Alone.On && s_worlds.TryGetValue(world, out var s)) s._stood[who.Slot] = (who, world.Tick);
    }

    /// <summary>Somebody who lies for a moment only still counts for the leviathan as one who fights: whether he was after it, and shoots; null: he is up, or out for good.</summary>
    internal (bool Fights, bool Shoots)? Lying(CharacterId who, CharacterId titan) => Of(who) is { Woke: < 0 } f ? (f.Fights && f.Titan == titan, f.Shoots) : null;

    #region The hit

    /// <summary>Before a hit: what he is doing. One who still lies or gets up from the last goes on with what he did before that.</summary>
    internal void Before(World world, CharacterId titan, CharacterId who)
    {
        var cold = world.Characters.Cold(who.Slot)!;
        if (Of(who) is { } known)
        {
            known.Titan = titan;
            return;
        }
        if (Alone.On && _stood.TryGetValue(who.Slot, out var up) && up.Who == who && world.Tick - up.Tick < Balance.Alone.Stands) return;
        if (Alone.On && GrabSystem.Lies(world, who)) return;
        if (cold.Medical is not { Incapacitated: false } || cold.InSomething != HeldState.None || !cold.CarriedBy.IsNone || cold.ModHold is not null || cold.Aboard is not null || cold.IsImprisoned || Titans.Is(cold.RecordId)) return;
        var state = combat.StateOf(who);
        var fall = new Fall { Who = who, Titan = titan, Key = world.LastingIds.GetOrGive(who), Fights = state.TargetSlot == titan.Slot || cold.Gunning is not null && StandSystem.Aims(cold), Shoots = state.Ranged || cold.Gunning is not null, Site = cold.Gunning };
        if (cold.IsPlayer) Doing(world, fall, cold, state);
        // A save knows them by their lasting ids.
        world.LastingIds.GetOrGive(titan);
        foreach (var command in fall.Next)
            if (command is TitanCommand { Target: var a }) world.LastingIds.GetOrGive(a);
            else if (command is AttackOrder { Target: var b }) world.LastingIds.GetOrGive(b);
            else if (command is FollowOrder { Target: var c }) world.LastingIds.GetOrGive(c);
            else if (command is ShootAtOrder { Target: var d }) world.LastingIds.GetOrGive(d);
        _falls[who.Slot] = fall;
    }

    /// <summary>His orders, as he would be given them again: the fights, walks and people to follow. Those who mind themselves choose anew.</summary>
    void Doing(World world, Fall fall, CharacterCold cold, in CombatSlot state)
    {
        CharacterId[] me = [fall.Who];
        (CharacterId Target, int Part)? order = null;
        foreach (var (by, target, part) in aims.Orders)
            if (by == fall.Who) order = (target, part);
        foreach (var e in cold.OrderQueue)
        {
            bool more = fall.Next.Count > 0;
            if (e.IsMove) fall.Next.Add(new MoveOrder(me, e.Point) { Tick = 0, Queued = more, Facings = e.Facing is { } face ? new Dictionary<CharacterId, float> { [fall.Who] = face } : null });
            else if (e.Row is TaskType.FocusedMeleeAttack or TaskType.UnprovokedFocusedMeleeAttack or TaskType.ShootAtTarget && !e.Target.IsNone) Fight(e.Target, more, e.Row);
            else if (e.Row is TaskType.StayCloseToTarget or TaskType.Bodyguard && !e.Target.IsNone) fall.Next.Add(new FollowOrder(me, e.Target) { Tick = 0, Queued = more, Guard = e.Row == TaskType.Bodyguard });
            else if (e.Row is not (TaskType.StumbleTaskForced or TaskType.GetUp or TaskType.Aoeu or TaskType.GetOutOfBed)) break;
        }
        if (fall.Next.Count == 0 && order is { } on && (state.TargetSlot == on.Target.Slot || StandSystem.Aims(cold))) Fight(on.Target, false, TaskType.UnprovokedFocusedMeleeAttack);

        void Fight(CharacterId target, bool more, TaskType row)
        {
            if (!more && order is { } part && part.Target == target) fall.Next.Add(new TitanCommand(TitanDo.Attack, me, target, part.Part) { Tick = 0 });
            else if (row == TaskType.ShootAtTarget) fall.Next.Add(new ShootAtOrder(me, target) { Tick = 0, Queued = more });
            else fall.Next.Add(new AttackOrder(me, target) { Tick = 0, Queued = more, Picked = true, Unprovoked = row == TaskType.UnprovokedFocusedMeleeAttack });
        }
    }

    /// <summary>After it: down he goes, <paramref name="way"/> along the ground. One whom the hit itself put out flies as well and stays down.</summary>
    internal void After(World world, CharacterId who, Vector2 way, float speed)
    {
        var cold = world.Characters.Cold(who.Slot)!;
        if (cold.Medical is not { } body) return;
        var fall = Of(who);
        // The game has a tenth of those hit as they get up lie ten seconds more. Here they lie as long as anybody.
        bool rolled = fall is { Woke: >= 0 } && body.Unconscious && body.WakesWithin(CombatSystem.KnockDownSeconds);
        if (body.Dead || body.Incapacitated && !rolled && fall is not { Woke: < 0 } || fall is null)
        {
            _falls.Remove(who.Slot);
            if (body.Incapacitated) cold.Launch = new Vector3(way.X, 0.35f, way.Y) * (14 * speed);
            return;
        }
        if (Alone.On && fall.Hits > 0)
        {
            // One on one he goes on striking at somebody who is down: that hurts, but the fall neither begins again nor lasts longer.
            fall.Hits++;
            if (fall.Woke >= 0) body.WakeUp();
            return;
        }
        if (rolled) body.KoTimer = Out;
        if (!body.Incapacitated)
        {
            TaskStart.Stand(world.Characters, who.Slot);
            Knocks++;
        }
        body.KnockOut(Out);
        (fall.Start, fall.Woke, fall.Sent, fall.Stands) = (world.Tick, -1, -1, 0);
        fall.Hits++;
        float fast = Math.Clamp(10 * speed, 35, 60);
        cold.Launch = new Vector3(way.X * fast, Lift, way.Y * fast);
    }

    /// <summary>The speed upward, in world units a second.</summary>
    const float Lift = 15;

    #endregion

    #region Up again

    public void Inputs(World world, IReadOnlyList<SimCommand> commands)
    {
        foreach (var (slot, up) in _stood.ToArray())
            if (world.Tick - up.Tick >= Balance.Alone.Stands) _stood.Remove(slot);
        if (_falls.Count > 0)
            foreach (var command in commands) Told(command, false);
        foreach (var fall in _falls.Values.ToArray())
            if (!Goes(world, fall)) _falls.Remove(fall.Who.Slot);
        s_rising = [.. _falls.Values.Where(f => f.Woke >= 0).Select(f => f.Who)];
    }

    /// <summary>What the player tells somebody who lies or gets up takes the place of what he did before.</summary>
    void Told(SimCommand command, bool dropped)
    {
        if (command is StopCommand stop)
        {
            foreach (var who in stop.Characters)
                if (Of(who) is { } f) (f.Site, f.Sent) = (null, Clear(f));
            return;
        }
        if (command is AttackOrder { Picked: false } || (command is TitanCommand { Do: TitanDo.Attack } t ? t.Who : OrderGiver.Ordered(command)) is not { } all) return;
        foreach (var who in all)
        {
            if (Of(who) is not { } f || dropped && !Rises(who)) continue;
            var own = command is TitanCommand a ? a with { Who = [who] } : OrderGiver.With(command, [who]) ?? command;
            if (_world is { } world) Again(world, f, true);
            if (command is not OrderCommand { Queued: true }) (f.Site, f.Sent) = (null, Clear(f));
            f.Next.Add(own);
        }

        static long Clear(Fall f)
        {
            f.Next.Clear();
            f.Saved = null;
            return -1;
        }
    }

    bool Rises(CharacterId who) => _world is { } world && world.Characters.TryResolveNext(who, out int s) && world.Characters.Cold(s) is { } cold && CharacterFacts.GettingUp(cold, world.Tick);

    /// <summary>The game passes over whoever is getting up when an order is given, and nobody hears of it: this does.</summary>
    public static void Patch(Harmony harmony) => harmony.Patch(Patches.Method(typeof(OrderGiver), nameof(OrderGiver.SkipGettingUp)), prefix: new HarmonyMethod(typeof(KnockSystem), nameof(Hear)));

    /// <summary>
    /// A crossbowman's game keeps him aiming while he gets up: he would spring to his feet and stand there stiffly until the time is over. Whoever gets up here
    /// has nothing at the shoulder.
    /// </summary>
    public static void PatchPose(Harmony harmony) => harmony.Patch(Patches.Method(typeof(CombatSystem), nameof(CombatSystem.RangedPoseOf)), prefix: new HarmonyMethod(typeof(KnockSystem), nameof(NoAim)));

    /// <summary>
    /// The game puts a tenth of those down for ten seconds more whom somebody goes for while they get up, hit or not. One on one that would be every tenth
    /// knockdown: there nobody lies longer than from the first hit.
    /// </summary>
    public static void PatchRise(Harmony harmony) => harmony.Patch(Patches.Method(typeof(CombatSystem), "UnderAttackGettingUp"), prefix: new HarmonyMethod(typeof(KnockSystem), nameof(Rising)));

    static bool Rising(World world, int t) => !Alone.On || world.Characters.IdOf(t) is var who && !Falls(world, who) && !GrabSystem.Lies(world, who);

    static volatile HashSet<CharacterId> s_rising = [];

    static bool NoAim(CharacterId id) => !s_rising.Contains(id);

    static void Hear(World world, IReadOnlyList<SimCommand> commands)
    {
        if (!s_worlds.TryGetValue(world, out var s) || s._falls.Count == 0) return;
        foreach (var command in commands)
            if (command is not (TitanCommand or StopCommand)) s.Told(command, true);
    }

    /// <summary>A tick of somebody down or getting up; false: he is up and has his orders, or is nobody's of this system any more.</summary>
    bool Goes(World world, Fall fall)
    {
        var table = world.Characters;
        if (!table.TryResolveNext(fall.Who, out int s) || table.Cold(s) is not { Medical: { Dead: false } body } cold || !cold.CarriedBy.IsNone || cold.InSomething != HeldState.None) return false;
        Again(world, fall, false);
        long t = world.Tick - fall.Start;
        if (fall.Woke < 0)
        {
            if (t < Lies) return true;
            if (body.Unconscious)
            {
                if (!body.WakesWithin(Out - t / 30f + 0.3f)) return false;   // his wounds keep him down
                Ground(world, s, cold);
                body.WakeUp();
            }
            fall.Woke = world.Tick;
            return true;
        }
        if (body.Incapacitated) return false;
        // The game notices in its own step that he woke, and holds him then until he stands.
        if (CharacterFacts.GettingUp(cold, world.Tick))
        {
            Hurry(world, ref fall.Stands, ref fall.Moved, cold);
            return true;
        }
        if (world.Tick - fall.Woke < 3) return true;
        Again(world, fall, true);
        Ground(world, s, cold);
        fall.Hits = 0;
        Stood(world, fall.Who);
        if (fall.Site is { } site && cold.Gunning is null)
        {
            if (fall.Sent < 0)
            {
                world.Defer(new UseTurretOrder([fall.Who], site) { Tick = world.Tick + 1 });
                fall.Sent = world.Tick;
            }
            if (world.Tick - fall.Sent < Mans) return true;
        }
        else foreach (var command in fall.Next) world.Defer(command with { Tick = world.Tick + 1 });
        return false;
    }

    /// <summary>Somebody who came to lie on a rock or in a wall gets up at the nearest place where one can stand.</summary>
    void Ground(World world, int s, CharacterCold cold)
    {
        var table = world.Characters;
        var at = table.Next[s].Position;
        if (world.Walkability.IsWalkable(at.X, at.Z, at.Y)) return;
        for (float far = 0; far < 150; far += 4)
            for (int n = 0; n < (far == 0 ? 1 : 16); n++)
            {
                var (sin, cos) = MathF.SinCos(n * MathF.Tau / 16);
                float x = at.X + sin * far, z = at.Z + cos * far, y = world.Walkability.GroundHeight(x, z, at.Y);
                if (!world.Walkability.IsWalkable(x, z, y)) continue;
                table.Place(s, new Vector3(x, y, z), table.Next[s].Yaw);
                if (far > 0) log($"{cold.Name} lay where nobody can walk, at {at:0}: moved {far:0}");
                return;
            }
    }

    /// <summary>Plays the game's getting up faster, and lets him go as much sooner.</summary>
    internal static void Hurry(World world, ref long stands, ref float last, CharacterCold cold)
    {
        if (cold.Animation is not { } drawn) return;
        float moved = drawn.ActionTime;
        if (stands == 0) stands = cold.GettingUpUntil;
        else if (moved > 0 && last >= 0 && moved > last)
        {
            if (cold.GettingUpUntil == stands)   // the movement has begun: from here
            {
                long until = world.Tick + (long)MathF.Ceiling((stands - world.Tick) / Quick);
                if (cold.StaggeredUntil == stands) cold.StaggeredUntil = until;
                cold.GettingUpUntil = until;
            }
            drawn.ActionTime = moved += (moved - last) * (Quick - 1);
        }
        last = moved;
    }

    #endregion

    #region The save

    byte[]? _saved;

    public void Ready(World world, bool fromSave)
    {
        s_worlds.AddOrUpdate(world, this);
        _world = world;
        _stood.Clear();
        if (_saved is not { } data) return;
        _saved = null;
        try
        {
            using var reader = new BinaryReader(new MemoryStream(data));
            if (reader.ReadInt32() != 1) return;
            for (int n = reader.ReadInt32(); n > 0; n--)
            {
                var fall = new Fall { Key = new(reader.ReadUInt64()), Start = world.Tick - reader.ReadInt64(), Woke = reader.ReadInt64() is >= 0 and var woke ? world.Tick - woke : -1, Fights = reader.ReadBoolean(), Shoots = reader.ReadBoolean(), Hits = 1 };
                var titan = new LastingId(reader.ReadUInt64());
                if (reader.ReadString() is { Length: > 0 } site) fall.Site = site;
                var next = new List<(byte, LastingId, int, Vector3)>();
                for (int k = reader.ReadInt32(); k > 0; k--) next.Add((reader.ReadByte(), new(reader.ReadUInt64()), reader.ReadSByte(), new(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle())));
                fall.Who = world.LastingIds.Find(fall.Key);
                if (fall.Who.IsNone) continue;
                (fall.By, fall.Saved) = (titan, next);
                _falls[fall.Who.Slot] = fall;
            }
        }
        catch (Exception e) when (e is IOException)
        {
            log($"the save's fallen people cannot be read: {e.Message}");
        }
    }

    /// <summary>Makes the orders of a save again as soon as those they are about are in the world; <paramref name="now"/>: or without them.</summary>
    static void Again(World world, Fall fall, bool now)
    {
        if (fall.Saved is not { } saved) return;
        var titan = world.LastingIds.Find(fall.By);
        if (!now && (titan.IsNone || saved.Any(x => x.Kind != 3 && world.LastingIds.Find(x.Id).IsNone))) return;
        (fall.Titan, fall.Saved) = (titan, null);
        CharacterId[] me = [fall.Who];
        foreach (var (kind, id, part, at) in saved)
        {
            var target = world.LastingIds.Find(id);
            bool more = fall.Next.Count > 0;
            SimCommand? command = kind == 3 ? new MoveOrder(me, at) { Tick = 0, Queued = more } : target.IsNone ? null : kind switch
            {
                1 => new TitanCommand(TitanDo.Attack, me, target, part) { Tick = 0 },
                2 => new AttackOrder(me, target) { Tick = 0, Queued = more, Picked = true, Unprovoked = part != 0 },
                4 => new FollowOrder(me, target) { Tick = 0, Queued = more, Guard = part != 0 },
                5 => new ShootAtOrder(me, target) { Tick = 0, Queued = more },
                _ => null,
            };
            if (command is not null) fall.Next.Add(command);
        }
    }

    public void Write(Stream stream)
    {
        using var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, true);
        long now = _world?.Tick ?? 0;
        writer.Write(1);
        writer.Write(_falls.Count);
        foreach (var f in _falls.Values)
        {
            writer.Write(f.Key.Value);
            writer.Write(now - f.Start);
            writer.Write(f.Woke < 0 ? -1 : now - f.Woke);
            writer.Write(f.Fights);
            writer.Write(f.Shoots);
            writer.Write((f.Saved is null ? Lasting(f.Titan) : f.By).Value);
            writer.Write(f.Site ?? "");
            var next = f.Saved?.ToArray() ?? f.Next.Select(c => c switch
            {
                TitanCommand a => ((byte)1, a.Target, a.Value, default(Vector3)), AttackOrder a => ((byte)2, a.Target, a.Unprovoked ? 1 : 0, default), MoveOrder m => ((byte)3, CharacterId.None, 0, m.Points is { } p && p.TryGetValue(f.Who, out var own) ? own : m.Target),
                FollowOrder o => ((byte)4, o.Target, o.Guard ? 1 : 0, default), ShootAtOrder o => ((byte)5, o.Target, 0, default), _ => ((byte)0, CharacterId.None, 0, default),
            }).TakeWhile(x => x.Item1 > 0).Select(x => (Kind: x.Item1, Id: Lasting(x.Item2), Part: x.Item3, At: x.Item4)).ToArray();
            writer.Write(next.Length);
            foreach (var (kind, id, part, at) in next)
            {
                writer.Write(kind);
                writer.Write(id.Value);
                writer.Write((sbyte)part);
                writer.Write(at.X);
                writer.Write(at.Y);
                writer.Write(at.Z);
            }
        }

        LastingId Lasting(CharacterId id) => !id.IsNone && _world!.Characters.TryResolveNext(id, out int s) ? _world.Characters.Cold(s)?.LastingId ?? default : default;
    }

    public void Read(Stream stream)
    {
        using var all = new MemoryStream();
        stream.CopyTo(all);
        _saved = all.ToArray();
    }

    #endregion

    public void Hash(ref StateHasher hasher)
    {
        foreach (var f in _falls.Values)
        {
            hasher.Add(f.Who);
            hasher.Add(f.Start);
            hasher.Add(f.Woke);
            hasher.Add(f.Next.Count);
        }
        foreach (var (who, tick) in _stood.Values)
        {
            hasher.Add(who);
            hasher.Add(tick);
        }
    }
}
