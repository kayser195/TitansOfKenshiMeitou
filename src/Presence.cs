using System.Globalization;
using System.Numerics;
using HarmonyLib;
using Meitou.Data.Characters;
using Meitou.Modding;
using Meitou.Simulation;

namespace TitansOfKenshiMeitou;

/// <summary>
/// What one hears and sees of Old Marrow besides his body: his voice, his steps, the dust under them and the shaking ground. All of it follows the clips he is
/// drawn in, so it fits every movement at any speed. Drawing only: the simulation knows nothing of it, and nothing of it is saved.
/// </summary>
public sealed class Presence : ICameraModifier
{
    #region Tables

    /// <summary>A landing: the tick of its clip, the foot (4: the head or the body), the place in the model's units, and how hard (1 light, 2 a step, 3 a blow).</summary>
    readonly record struct Landing(int Tick, int Foot, float X, float Z, int Force);

    /// <summary>By clip; <c>steps.txt</c>, measured in the clips.</summary>
    static readonly Dictionary<string, Landing[]> s_landings = Read();

    static Dictionary<string, Landing[]> Read()
    {
        using var file = new StreamReader(typeof(Presence).Assembly.GetManifestResourceStream("steps.txt") ?? throw new InvalidOperationException("steps.txt is missing"));
        return file.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split(' ')).ToDictionary(l => l[0], l => l[1..].Select(e =>
        {
            var v = e.Split(',').Select(n => int.Parse(n, CultureInfo.InvariantCulture)).ToArray();
            return new Landing(v[0], v[1], v[2], v[3], v[4]);
        }).ToArray());
    }

    static readonly string[] s_feet = ["Bip01 L Finger0", "Bip01 R Finger0", "Bip01 L Toe0", "Bip01 R Toe0"];

    static readonly string[] s_charges = ["tok_charge_1", "tok_charge_2", "tok_charge_3", "tok_charge_4"];

    /// <summary>The attacks a growl warns of: all that can be avoided but the rampage, which has the roar.</summary>
    static readonly HashSet<string> s_warned = ["tok_stomp_l", "tok_stomp_r", "tok_hind_l", "tok_hind_r", "tok_sweep", "tok_slam", "tok_down_sweep", "tok_down_thrash", "tok_lunge", "tok_grab_l", "tok_grab_r", "tok_jump", .. s_charges];

    /// <summary>When he roars in a clip, in ticks.</summary>
    static readonly Dictionary<string, int> s_roars = new() { ["tok_wake"] = 60, ["tok_rage"] = 0, ["tok_rampage"] = 0 };

    /// <summary>The falls: the tick of the clip in which the middle of his body comes to the ground.</summary>
    static readonly Dictionary<string, int> s_falls = new() { ["gotosleep"] = 58, ["tok_down_fall"] = 36 };

    const string Hill = "tok_hill", Wake = "tok_wake";

    #endregion

    #region Loudness and size

    const float DeepRoar = 1.6f, Roar = 1.1f, Growl = 0.6f, Groan = 0.6f, Crash = 0.6f, Breath = 0.6f;
    static float Step(int force) => force switch { 3 => 0.8f, 2 => 0.6f, _ => 0.3f };

    #endregion

    sealed class Beast
    {
        /// <summary>In real milliseconds: until when his roar is not to be cut short by a growl.</summary>
        public long Roars;

        /// <summary>Each clip he is in and how far, in ticks, and whether it was begun before he was seen.</summary>
        public readonly Dictionary<string, float> Clips = [];
        public SoundHandle Voice = SoundHandle.None, Breath = SoundHandle.None;
        /// <summary>The attack the running growl warns of; null: the voice is no growl.</summary>
        public string? Growls;
        public int LastGrowl = -1, LastStep = -1;
        public double Stepped = -10;
        public bool Falling;
        public long Seen;
    }

    static readonly Dictionary<CharacterId, Beast> s_beasts = [];
    static readonly Random s_random = new();
    static ModContext? s_context;
    static int s_world = -1;
    static long s_frame;
    /// <summary>Seconds of the world, which stand still while it is paused.</summary>
    static double s_time;

    /// <summary>For other mods: told of every sound, dust and shake.</summary>
    public static Action<string>? Told;

    public static void Use(ModContext context) => s_context = context;

    public static void Frame(ModFrame frame)
    {
        if (s_context is not { } context) return;
        if (frame.WorldNumber != s_world)
        {
            foreach (var b in s_beasts.Values) Hush(b, 0);
            s_beasts.Clear();
            (s_world, s_shake) = (frame.WorldNumber, 0);
        }
        s_frame++;
        s_paused = frame.Paused;
        if (!frame.Paused) s_time += frame.Seconds * Math.Max(frame.Speed, 0);
        foreach (var c in frame.Snapshot.Characters)
        {
            if (!Titans.Is(c.RecordId) || c.Appearance?.Race.StringId != Titans.RaceC) continue;
            bool first = !s_beasts.TryGetValue(c.Id, out var beast);
            if (first) s_beasts[c.Id] = beast = new Beast();
            beast!.Seen = s_frame;
            Follow(context, frame, c, beast, first);
        }
        foreach (var gone in s_beasts.Where(b => b.Value.Seen != s_frame).Select(b => b.Key).ToArray())
        {
            Hush(s_beasts[gone], 0.5f);
            s_beasts.Remove(gone);
        }
    }

    static void Hush(Beast beast, float fade)
    {
        beast.Voice.Stop(fade);
        beast.Breath.Stop(fade);
    }

    /// <summary>In ticks: a clip met later than this in it was begun before (a loaded game), and what is due longer ago than <see cref="Late"/> is not made up for.</summary>
    const float Begun = 12, Late = 15;

    static void Follow(ModContext context, ModFrame frame, CharacterSnapshot c, Beast beast, bool first)
    {
        var at = new Dictionary<string, float>();
        foreach (var layer in c.Animations)
            if (layer.Weight >= 0.05f && !(at.TryGetValue(layer.Name, out float other) && other >= layer.Time * 30) && (layer.Name.StartsWith("tok_", StringComparison.Ordinal) || layer.Weight >= 0.5f)) at[layer.Name] = layer.Time * 30;

        if (first) Told?.Invoke($"MET tick {frame.Snapshot.Tick} in {string.Join('+', at.Select(a => $"{a.Key}:{a.Value:0.0}"))}");
        foreach (var (clip, now) in at)
        {
            bool known = beast.Clips.TryGetValue(clip, out float before);
            bool again = known && now < before - 3, began = (!known || again) && now < Begun && !first;
            // Backwards he gets up.
            if (clip == "gotosleep" && known && now < before) began = again = false;
            if (!known || again) before = began ? -1 : now;

            if (clip == Hill)
            {
                if (again || began)
                {
                    beast.Breath.Stop(0.4f);
                    Play(context, frame, c, "breathing.wav", Head(context, c), Breath, out beast.Breath);
                }
                continue;
            }
            if (began && s_warned.Contains(clip))
            {
                // His roar goes on over an attack that begins under it, but for a charge: that is always announced.
                bool roars = Environment.TickCount64 < beast.Roars, charge = s_charges.Contains(clip);
                if (!roars || charge)
                {
                    int n = Other(3, beast.LastGrowl);
                    Voice($"growl-{n + 1}.wav", Growl, roars ? 0.4f : 0.1f);
                    beast.Roars = 0;
                    (beast.LastGrowl, beast.Growls) = (n, clip);
                }
            }
            if (s_roars.TryGetValue(clip, out int roar) && Due(roar))
            {
                bool fury = clip == "tok_rage" && LeviathanMusic.Bloody.Contains(c.Id);
                Voice(fury ? "roar-deep.wav" : "roar.wav", fury ? DeepRoar : Roar, 0.4f);
                beast.Roars = Environment.TickCount64 + (fury ? 6500 : 4500);
                if (fury) Shake(frame, c.Position, 1.6f);
                beast.Growls = null;
            }
            if (clip == "tok_rage" && LeviathanMusic.Bloody.Contains(c.Id)) Ring(context, c, before, now);
            if (s_falls.TryGetValue(clip, out int ground))
            {
                if (began)
                {
                    Voice("groan.wav", Groan, 0.1f);
                    beast.Roars = 0;
                    (beast.Growls, beast.Falling) = (null, true);
                }
                // Met in its middle (a loaded game): the groan is over, the crash still comes.
                else if (!known && now < ground) beast.Falling = true;
                if (now >= ground && before < ground && now > before && (beast.Falling || !known || first))
                {
                    beast.Falling = false;
                    var middle = Middle(context, c);
                    Play(context, frame, c, "crash.wav", middle, Crash, out _);
                    Lands(context, frame, c, middle, 4);
                }
            }
            if (s_landings.TryGetValue(clip, out var landings))
                foreach (var l in landings)
                    if (Due(l.Tick)) Foot(context, frame, c, beast, l);
            if (clip == Wake && now > before) Sand(context, frame, c, before, now);

            bool Due(int tick) => before < tick && now >= tick && now - tick <= Late;
        }

        // An attack that was broken off: its warning ends with it.
        if (beast.Growls is { } warns && !at.ContainsKey(warns))
        {
            if (beast.Clips.TryGetValue(warns, out float reached) && s_landings.GetValueOrDefault(warns) is var hits && reached < (hits is { Length: > 0 } ? hits.Max(h => h.Tick) : 60)) beast.Voice.Stop(0.1f);
            beast.Growls = null;
        }
        if (!at.ContainsKey(Hill) && beast.Clips.ContainsKey(Hill))
        {
            beast.Breath.Stop(1);
            Told?.Invoke($"SOUND tick {frame.Snapshot.Tick} breathing stops");
        }
        beast.Clips.Clear();
        foreach (var (clip, now) in at) beast.Clips[clip] = now;

        void Voice(string file, float volume, float fade)
        {
            beast.Voice.Stop(fade);
            Play(context, frame, c, file, Head(context, c), volume, out beast.Voice);
        }
    }

    static int Other(int count, int last)
    {
        int n = s_random.Next(last < 0 ? count : count - 1);
        return last >= 0 && n >= last ? n + 1 : n;
    }

    static void Play(ModContext context, ModFrame frame, CharacterSnapshot c, string file, Vector3 at, float volume, out SoundHandle handle)
    {
        context.PostSound("sounds/" + file, EffectAnchor.At(at), out handle, volume);
        Told?.Invoke($"SOUND tick {frame.Snapshot.Tick} {file} volume {volume:0.##} at {at.X:0} {at.Y:0} {at.Z:0}, {Vector3.Distance(at, frame.CameraEye):0} off, in {string.Join('+', c.Animations.Select(a => $"{a.Name}:{a.Time * 30:0.0}"))} speed {frame.Speed} real {Environment.TickCount64}");
    }

    #region Where

    static Vector3 Head(ModContext context, CharacterSnapshot c) => context.DrawnAt(EffectAnchor.Bone(c.Id, "Bip01 Head")) ?? Place(c, 0, 100) + new Vector3(0, 55 * c.Scale, 0);

    static Vector3 Middle(ModContext context, CharacterSnapshot c) => context.DrawnAt(EffectAnchor.Bone(c.Id, "Bip01 Spine1")) is { } p ? new Vector3(p.X, c.Position.Y, p.Z) : Place(c, 0, 20);

    static Vector3 Place(CharacterSnapshot c, float x, float z)
    {
        var p = Shape.Local(c.Position, float.IsNaN(c.DrawYaw) ? c.Yaw : c.DrawYaw, x * c.Scale, z * c.Scale);
        return new Vector3(p.X, c.Position.Y, p.Y);
    }

    #endregion

    #region Steps and dust

    /// <summary>In seconds: feet that land within this together make one sound.</summary>
    const double Together = 0.2;

    static void Foot(ModContext context, ModFrame frame, CharacterSnapshot c, Beast beast, Landing l)
    {
        var at = l.Foot < 4 && context.DrawnAt(EffectAnchor.Bone(c.Id, s_feet[l.Foot])) is { } foot ? new Vector3(foot.X, c.Position.Y, foot.Z) : Place(c, l.X, l.Z);
        if (s_time - beast.Stepped > Together)
        {
            beast.Stepped = s_time;
            beast.LastStep = Other(4, beast.LastStep);
            Play(context, frame, c, $"step-{beast.LastStep + 1}.wav", at, Step(l.Force), out _);
        }
        Lands(context, frame, c, at, l.Force);
    }

    /// <summary>Dust flies up and, after a blow, the ground shakes; 4: his whole body.</summary>
    static void Lands(ModContext context, ModFrame frame, CharacterSnapshot c, Vector3 at, int force)
    {
        Shake(frame, at, force switch { 4 => 1.2f, 3 => 0.8f, 2 => 0.12f, _ => 0 });
        if (at.Y < Meitou.Data.World.WorldWater.Height || !context.HasEffect(Dust)) return;
        float size = force switch { 4 => 2.2f, 3 => 1.6f, 2 => 0.9f, _ => 0.5f };
        context.PlayEffect(Dust, EffectAnchor.At(at).Sized(size).LitTranslucent(), 0.3f);
        if (force == 4)
            for (int k = 0; k < 4; k++) context.PlayEffect(Dust, EffectAnchor.At(Place(c, k % 2 == 0 ? 62 : -62, k < 2 ? 60 : -30)).Sized(2.6f).LitTranslucent(), 0.3f);
        Told?.Invoke($"DUST tick {frame.Snapshot.Tick} size {size} at {at.X:0} {at.Y:0} {at.Z:0}, foot {c.Position.Y:0}");
    }

    /// <summary>The roar of the second stage: two rings of dust round him, the second farther out.</summary>
    static void Ring(ModContext context, CharacterSnapshot c, float before, float now)
    {
        if (!context.HasEffect(Dust) || c.Position.Y < Meitou.Data.World.WorldWater.Height) return;
        for (int ring = 0; ring < 2; ring++)
        {
            float due = ring * 7;
            if (!(before < due && now >= due)) continue;
            int n = 8 + ring * 4;
            for (int k = 0; k < n; k++)
            {
                float a = MathF.Tau * (k + ring * 0.5f) / n, far = 110 + ring * 60;
                context.PlayEffect(Dust, EffectAnchor.At(Place(c, far * MathF.Sin(a), far * 1.15f * MathF.Cos(a))).Sized(0.9f + ring * 0.2f).LitTranslucent(), 0.3f);
            }
            Told?.Invoke($"RING {ring}");
        }
    }

    /// <summary>The clouds of <c>tok_dust.pu</c>: made of the game's own smoke and stones, because its foot dust hardly shows under feet of this size.</summary>
    const string Dust = "tok_dust", Falling = "tok_sand";

    /// <summary>Where sand runs off him: beside these bones, so far out to either side (the model's units), where his shell ends.</summary>
    static readonly (string Bone, float Out)[] s_runs = [("Bip01 Spine1", 60), ("Bip01 Pelvis", 68), ("Bip01 Spine2", 42), ("Bip01 Tail", 60), ("Bip01 Pelvis", 58), ("Bip01 Spine1", 68)];

    /// <summary>In ticks of the wake: from when to when sand runs off him.</summary>
    const int SandFrom = 28, SandTo = 150;

    static void Sand(ModContext context, ModFrame frame, CharacterSnapshot c, float before, float now)
    {
        if ((int)(before / 4) == (int)(now / 4) || now is < SandFrom or > SandTo) return;
        if (!context.HasEffect(Falling)) return;
        int n = (int)(now / 4);
        var (bone, wide) = s_runs[n % s_runs.Length];
        if (context.DrawnAt(EffectAnchor.Bone(c.Id, bone)) is { } at)
            foreach (int side in (ReadOnlySpan<int>)[1, -1])
            {
                var edge = at + (Place(c, side * wide, 0) - Place(c, 0, 0)) + new Vector3(0, 12 * c.Scale, 0);
                if (edge.Y > c.Position.Y + 10) context.PlayEffect(Falling, EffectAnchor.At(edge).Sized(now < 105 ? 1.1f : 0.7f).LitTranslucent(), 0.6f);
            }
        // The ground breaks open round him while he still rises.
        if (now < 90 && n % 2 == 0) context.PlayEffect(Dust, EffectAnchor.At(Place(c, 45 * MathF.Sin(n * 2.4f), 60 * MathF.Cos(n * 2.4f))).Sized(1.3f).LitTranslucent(), 0.3f);
        Shake(frame, c.Position, 0.18f);
    }

    #endregion

    #region The shaking

    static float s_shake;
    static bool s_paused;
    double _time;
    (Vector3 Set, Vector3 Off)? _moved;

    /// <summary>In world units: from how far off one feels nothing of a blow.</summary>
    const float Felt = 1200;

    static void Shake(ModFrame frame, Vector3 at, float force)
    {
        if (!TitansMod.Options.Player.Shake) return;
        float near = Math.Clamp(1 - Vector3.Distance(frame.CameraEye, at) / Felt, 0, 1);
        s_shake = MathF.Max(s_shake, force * near);
        if (force * near > 0.2f) Told?.Invoke($"SHAKE tick {frame.Snapshot.Tick} {force * near:0.00}");
    }

    /// <summary>After the others, so that it shakes whatever they made of the camera.</summary>
    public int Priority => 100;

    public void ModifyCamera(ref CameraModifierContext context)
    {
        var camera = context.Camera;
        // A camera nobody placed anew since the last frame still stands where the shake left it.
        if (_moved is { } m && camera.Target == m.Set) camera.Target -= m.Off;
        bool still = _moved is { } was && camera.Target == was.Set - was.Off;
        _moved = null;
        if (s_shake < 0.01f)
        {
            if (s_shake > 0) Told?.Invoke($"RESTS, back in place {still}");
            s_shake = 0;
            return;
        }
        if (!TitansMod.Options.Player.Shake || context.IsCinemaActive)
        {
            s_shake = 0;
            return;
        }
        if (s_paused) return;
        float dt = (float)Math.Min(context.DeltaTime, 0.1);
        _time += dt;
        float far = Math.Clamp(camera.Distance, 20, 600) * 0.012f * s_shake;
        var off = camera.Up * (far * MathF.Sin((float)(_time * 61))) + Vector3.Normalize(Vector3.Cross(camera.Forward, camera.Up)) * (far * 0.6f * MathF.Sin((float)(_time * 47 + 1)));
        s_shake *= MathF.Exp(-dt * 5);
        camera.Target += off;
        Told?.Invoke($"MOVED {off.Length():0.00} shake {s_shake:0.000}");
        _moved = (camera.Target, off);
    }

    #endregion

    #region The game's own voice

    /// <summary>He has a voice of his own, so the game's leviathan sounds, voice and steps, are none for him. Blows and bolts on him sound as ever.</summary>
    public static void Patch(Harmony harmony)
    {
        var from = AccessTools.Method(AccessTools.TypeByName("Meitou.Game.Audio.CharacterSoundProfile") ?? throw new TypeLoadException("CharacterSoundProfile"), "From") ?? throw new MissingMethodException("CharacterSoundProfile.From");
        harmony.Patch(from, postfix: new HarmonyMethod(typeof(Presence), nameof(Quiet)));
    }

    static void Quiet(CharacterAppearance look, object __result)
    {
        if (look.Race.StringId != Titans.RaceC) return;
        foreach (string name in (ReadOnlySpan<string>)["Voice", "Weapons"]) AccessTools.Property(__result.GetType(), name)?.SetValue(__result, "TitansOfKenshiMeitou");
    }

    #endregion
}
