using HarmonyLib;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Combat;
using Meitou.Modding;

namespace TitansOfKenshiMeitou;

/// <summary>
/// Which part of a leviathan a hit lands on. The filter runs just before the game picks the part, for blows, bolts, harpoons and executions alike: it takes the
/// attacker's ordered part, or picks one as the game does, softens the hit when that part is protected, and notes it; the patch on the game's pick answers that
/// same part for that body, once.
/// </summary>
public sealed class AimSystem(CombatSystem combat, Action<string> log) : ICombatHitFilter, IWorldReady, IModSaveData, IStateHashed
{
    /// <summary>The hit about to land: written by every hit, taken by the next pick, cleared at the end of the tick. A world's hits land on one thread.</summary>
    [ThreadStatic] static MedicalState? s_body;
    [ThreadStatic] static int s_part;

    readonly SortedDictionary<int, (CharacterId Who, CharacterId Target, int Part)> _orders = [];
    int _picks;

    /// <summary>Whether the game asks this for the part; without that a hit's part is not known beforehand, and nothing is softened by it.</summary>
    static bool s_patched;

    /// <summary>Puts the one patch in.</summary>
    public static void Patch(Harmony harmony)
    {
        harmony.Patch(Patches.Method(typeof(MedicalState), nameof(MedicalState.ChoosePart)), prefix: new HarmonyMethod(typeof(AimSystem), nameof(Pick)));
        s_patched = true;
    }

    /// <summary>The fighters under a part order (on one of <see cref="Titans.Parts"/>, or -1: any).</summary>
    public IEnumerable<(CharacterId Who, CharacterId Target, int Part)> Orders => _orders.Values;

    static bool Pick(MedicalState __instance, ref int __result)
    {
        var body = s_body;
        s_body = null;
        if (body is null || !ReferenceEquals(body, __instance)) return true;
        __result = s_part;
        return false;
    }

    /// <summary>The game's own test of a part a hit can still pick.</summary>
    public static bool CanBeHit(MedicalState body, int part) =>
        (uint)part < (uint)body.Parts.Count && body.Parts[part] is var p && p.Flesh > -p.MaxHp && p.Limb != LimbState.Stump;

    public void Inputs(World world, IReadOnlyList<SimCommand> commands)
    {
        if (_loaded.Count > 0) Again(world);
        foreach (var command in commands.OfType<TitanCommand>())
        {
            if (command.Do is not (TitanDo.Aim or TitanDo.Attack)) continue;
            // An order on a part this leviathan has not is no order: never another part instead.
            if (command.Value >= 0 && world.Characters.TryResolveNext(command.Target, out int t) && world.Characters.Cold(t)?.Medical is { } its && Parts.Index(its, command.Value) < 0) continue;
            foreach (var who in command.Who)
            {
                if (command.Value < -1) _orders.Remove(who.Slot);
                else
                {
                    _orders[who.Slot] = (who, command.Target, command.Value);
                    world.LastingIds.GetOrGive(who);
                }
            }
            if (command.Do != TitanDo.Attack) continue;
            var gunners = command.Who.Where(id => world.Characters.TryResolveNext(id, out int s) && world.Characters.Cold(s)?.Gunning is not null).ToArray();
            var others = command.Who.Except(gunners).ToArray();
            long tick = world.Tick + 1;
            if (gunners.Length > 0) world.Defer(new ShootAtOrder(gunners, command.Target) { Tick = tick });
            if (others.Length > 0) world.Defer(new AttackOrder(others, command.Target) { Tick = tick, Picked = true, Unprovoked = true });
        }
    }

    public void HitLanding(World world, ref PendingHit hit)
    {
        s_body = null;
        if (!world.Characters.TryResolveNext(hit.Victim, out int slot) || world.Characters.Cold(slot) is not { Medical: { } body } titan || !Titans.Is(titan.RecordId)) return;
        bool covered = FallSystem.Covered(world, hit.Victim);
        if (covered && !hit.Cancelled && world.Characters.TryResolveNext(hit.Attacker, out int by) && world.Characters.Cold(by) is { IsPlayer: true }) FallSystem.Rouse(world, hit.Victim);
        int part = -1;
        if (_orders.TryGetValue(hit.Attacker.Slot, out var order) && order.Who == hit.Attacker && order.Target == hit.Victim)
            part = Parts.Index(body, FinishSystem.PartOf(world, hit.Attacker, order.Part) is >= 0 and var last ? last : StandSystem.PartOf(world.Characters.Cold(hit.Attacker.Slot)) ?? order.Part);
        if (!CanBeHit(body, part)) part = Any(world, body);
        if (part < 0 || !s_patched) return;
        (s_body, s_part) = (body, part);
        hit.Packet = Guard.Softened(hit.Packet, body.Parts[part], covered || Parts.Vital(Parts.Role(body, part)), FallSystem.Exposed(world, hit.Victim), hit.Source == CombatHitSource.Projectile, More(titan.RecordId, Parts.Role(body, part)),
            FallSystem.Held(world, hit.Victim, Parts.Role(body, part)));
    }

    static float More(string boss, int role) =>
        !Alone.On || BossRules.Of(boss)?.Alone is not { } alone ? 1 : role is >= 0 and < Shape.Legs ? alone.Leg : role == Parts.Head ? alone.Head : Parts.Vital(role) ? alone.Body : 1;

    /// <summary>A part for a hit without an order, by the game's own weights.</summary>
    int Any(World world, MedicalState body)
    {
        float all = 0;
        for (int i = 0; i < body.Parts.Count; i++) all += Weight(i);
        if (all <= 0) return -1;
        // Any even spread will do; the same on every machine.
        ulong x = (ulong)world.Tick * 0x9E3779B97F4A7C15 + (ulong)++_picks * 0xBF58476D1CE4E5B9;
        x = (x ^ x >> 30) * 0xBF58476D1CE4E5B9;
        x = (x ^ x >> 27) * 0x94D049BB133111EB;
        uint roll = (uint)((x ^ x >> 31) >> 32);
        float at = roll / (float)uint.MaxValue * all;
        int last = -1;
        for (int i = 0; i < body.Parts.Count; i++)
        {
            if (Weight(i) is not (> 0 and var w)) continue;
            last = i;
            if (at < w) break;
            at -= w;
        }
        return last;

        float Weight(int i) => CanBeHit(body, i) ? body.Parts[i].HitWeight : 0;
    }

    /// <summary>A hit a later filter cancelled leaves nothing for the next tick.</summary>
    public void SlowWorld(World world) => s_body = null;

    #region The save

    World? _world;
    byte[]? _saved;
    readonly List<(LastingId Who, LastingId Target, int Part, bool Fights)> _loaded = [];

    /// <summary>Until when the orders of the save wait for their leviathan to come into the world.</summary>
    long _until;

    public void Ready(World world, bool fromSave)
    {
        _world = world;
        _until = world.Tick + 900;
        if (_saved is not { } data) return;
        _saved = null;
        try
        {
            using var reader = new BinaryReader(new MemoryStream(data));
            if (reader.ReadInt32() != 1) return;
            for (int n = reader.ReadInt32(); n > 0; n--) _loaded.Add((new(reader.ReadUInt64()), new(reader.ReadUInt64()), reader.ReadSByte(), reader.ReadBoolean()));
        }
        catch (Exception e) when (e is IOException)
        {
            log($"the save's orders cannot be read: {e.Message}");
        }
        Again(world);
    }

    /// <summary>Gives those who had an order on a leviathan the same one again.</summary>
    void Again(World world)
    {
        for (int n = _loaded.Count - 1; n >= 0; n--)
        {
            var (by, at, part, fights) = _loaded[n];
            var (who, target) = (world.LastingIds.Find(by), world.LastingIds.Find(at));
            if (who.IsNone || target.IsNone)
            {
                if (world.Tick > _until) _loaded.RemoveAt(n);
                continue;
            }
            _loaded.RemoveAt(n);
            _orders[who.Slot] = (who, target, part);
            if (fights) world.Defer(new TitanCommand(TitanDo.Attack, [who], target, part) { Tick = world.Tick + 1 });
        }
    }

    public void Write(Stream stream)
    {
        using var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, true);
        var all = new List<(LastingId, LastingId, int, bool)>();
        if (_world is { } world)
            foreach (var (who, target, part) in _orders.Values)
            {
                if (!world.Characters.TryResolveNext(who, out int s) || world.Characters.Cold(s) is not { LastingId.IsNone: false, Medical.Dead: false } cold) continue;
                if (!world.Characters.TryResolveNext(target, out int t) || world.Characters.Cold(t) is not { LastingId.IsNone: false, Medical.Dead: false } titan) continue;
                all.Add((cold.LastingId, titan.LastingId, part, combat.StateOf(who).TargetSlot == t || StandSystem.Aims(cold)));
            }
        writer.Write(1);
        writer.Write(all.Count);
        foreach (var (who, target, part, fights) in all)
        {
            writer.Write(who.Value);
            writer.Write(target.Value);
            writer.Write((sbyte)part);
            writer.Write(fights);
        }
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
        hasher.Add(_picks);
        foreach (var (who, target, part) in _orders.Values)
        {
            hasher.Add(who);
            hasher.Add(target);
            hasher.Add(part);
        }
    }
}
