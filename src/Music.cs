using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using HarmonyLib;
using Meitou.Data.Audio;
using Meitou.Modding;
using Meitou.Simulation;

namespace TitansOfKenshiMeitou;

/// <summary>
/// What the music of a titan's fight is to be: none; the first songs; silence, for a moment before the second stage; the heavier songs. A titan without a second
/// stage only ever says <see cref="First"/>.
/// </summary>
public enum Mood : byte { None, First, Hush, Second }

/// <summary>
/// The music of every titan's fight, for players who have both Vanilla Style Music Expanded and its port to Meitou: songs of theirs are asked for by the names the port
/// gives them, nothing of them is in this mod. While a song of the fight plays, the game's music timer waits. Whatever is missing or has changed: no music of
/// the fight, and everything else as ever. A new titan needs one line in <see cref="Fights"/> and nothing else: the songs, the choice among them, their loudness,
/// and the end at a win, a loss, leaving or a load are the same for all. Another source of songs would be another <see cref="Song"/> list in <see cref="s_songs"/>.
/// </summary>
public sealed class Music(Action<string> log) : ITickSystem, IWorldReady
{
    #region What the world says

    /// <summary>
    /// Who is asked six times a second which titans there are and what the music of each one's fight is to be: one line for each kind of titan. What makes a stage is
    /// the titan's own matter; whoever is not named, or says <see cref="Mood.None"/>, has no fight now. It is asked anew each time, so nothing has to be saved.
    /// </summary>
    public static readonly List<Func<World, IReadOnlyList<(CharacterId Titan, Mood Mood)>>> Fights = [LeviathanMusic.Of];

    /// <summary>The fights that go on, as the world last said.</summary>
    sealed record Wish(World World, (CharacterId Titan, Mood Mood)[] Fights);

    static volatile Wish? s_wish;

    /// <summary>In world units: how far off his own people must be for the fight to be lost or left.</summary>
    const float Near = 1500;

    public void Ready(World world, bool fromSave) => (s_wish, LeviathanMusic.Bloody) = (null, []);
    public void Inputs(World world, IReadOnlyList<SimCommand> commands) { }

    public void SlowWorld(World world)
    {
        if (world.Tick % 5 != 0) return;
        var fights = Fights.SelectMany(of => of(world)).Where(f => f.Mood != Mood.None).ToArray();
        if (s_wish is not { } was || !was.Fights.SequenceEqual(fights)) log($"music of the fight: {(fights.Length == 0 ? "None" : string.Join(", ", fights.Select(f => f.Mood)))}, tick {world.Tick}");
        s_wish = new(world, fights);
    }

    /// <summary>Whether any of the player's people still stands near a titan: else his fight is lost or left.</summary>
    public static bool SomebodyStands(World world, System.Numerics.Vector3 at)
    {
        for (int s = 0; s < world.Characters.HighWater; s++)
            if (world.Characters.Next[s].Alive && world.Characters.Cold(s) is { IsPlayer: true, Medical: { Incapacitated: false, Dead: false } }
                && System.Numerics.Vector3.Distance(world.Characters.Next[s].Position, at) < Near) return true;
        return false;
    }

    #endregion

    #region The songs

    /// <summary>A song of the port's: the number of its sound in the bank, its seconds, and how loud it is (LUFS), by which all are made equally loud.</summary>
    readonly record struct Song(uint Sound, double Seconds, float Loud)
    {
        public string Event => $"VSME_Track_{Sound:X8}";
    }

    /// <summary>
    /// The songs of the two stages, each by chance, as chosen by ear: the heavier ones in the second. Left out of both are
    /// 1897AA92, 385E56A6, 2346F39A, 2CCBAAF9, 028F851E, 2C2263D3, 1AEEADE3, 05B4C0BD, 2C251A04, 2FDEB8CF, 0CC49EEA, 1C0D4CD5, 3FBC7135.
    /// To move a song, move its line.
    /// </summary>
    static readonly Dictionary<Mood, Song[]> s_songs = new()
    {
        [Mood.First] =
        [
            new(0x17855B0F, 246, -24.3f),   // Dunes
            new(0x1CED0376, 268, -24.0f),   // Dunes
            new(0x3DAF009B, 150, -22.4f),   // Savannah
            new(0x182C767D, 145, -21.9f),   // Savannah
            new(0x263B52F7, 94, -25.2f),   // Dunes
            new(0x0D2F4546, 107, -25.1f),   // Savannah
            new(0x2A5451A9, 281, -26.3f),   // Savannah
            new(0x39EC220A, 288, -24.9f),   // Savannah
            new(0x21DDA7FD, 285, -21.9f),   // Dunes
            new(0x043AF9C6, 123, -23.7f),   // Savannah
            new(0x28EDDA37, 297, -23.0f),   // Swamplands
            new(0x2862E820, 389, -27.7f),   // Savannah
            new(0x11A1328A, 360, -24.2f),   // Tarsands
        ],
        [Mood.Second] =
        [
            new(0x169C2B10, 274, -27.0f),   // Savannah
            new(0x2633A522, 245, -23.9f),   // Savannah
            new(0x3938E947, 136, -23.4f),   // Dunes
            new(0x2FE982DC, 152, -23.8f),   // Dunes
            new(0x28482109, 99, -23.4f),   // Dunes
            new(0x2B89DE6C, 127, -23.9f),   // Dunes
            new(0x33B2B84C, 192, -22.5f),   // Dunes
            new(0x120E6747, 242, -22.5f),   // Savannah
            new(0x02FD8E73, 53, -24.6f),   // Dunes
            new(0x16810836, 74, -23.3f),   // Dunes
        ],
    };

    /// <summary>How loud the songs of a stage are made (LUFS). The port sets them as quiet as the game's music between fights, where his voice would drown them.</summary>
    static float Loudness(Mood mood) => mood == Mood.Second ? -12.5f : -16;

    /// <summary>In seconds: how long a song fades before the heavier ones, at the end of a fight, and when another game is loaded; how long the game's music waits after a fight.</summary>
    const float Fade = 3, EndFade = 5, LoadFade = 1.5f, After = 60;

    /// <summary>In world units: from how far off the camera hears no music of a fight.</summary>
    const float Heard = 2500;

    #endregion

    #region The playing

    static ModContext? s_context;
    static Mood s_mood;
    static CharacterId s_titan;
    static World? s_world;
    static uint s_last;
    static Song? s_song;
    static long s_began, s_swept;
    static SoundHandle s_handle = SoundHandle.None;

    public static void Use(ModContext context) => s_context = context;

    public static void Frame(ModFrame frame)
    {
        if (s_context is not { } context || s_director is null || s_broken) return;
        var wish = s_wish;
        var (titan, mood) = TitansMod.Options.Player.Music ? Heeds(wish, frame) : default;
        if (s_world is not null && !ReferenceEquals(wish?.World, s_world))
        {
            End(LoadFade);
            (s_world, s_mood) = (null, Mood.None);
            return;
        }
        if (mood != Mood.None && !s_has) { Look(); return; }
        if (mood != s_mood)
        {
            Patches.Detail($"MUSIC {s_mood} to {mood}, tick {frame.Snapshot.Tick}");
            End(mood == Mood.None ? EndFade : Fade);
            s_mood = mood;
            s_world = mood == Mood.None ? null : wish!.World;
            if (mood == Mood.None) s_rest = true;
        }
        s_titan = titan;
        s_hold = mood != Mood.None;
        if (!s_hold) return;
        // Whatever else plays, or was still being loaded when the fight began, fades; the slider at nothing posts nothing.
        if (Stopwatch.GetElapsedTime(s_swept).TotalSeconds > 1) { s_swept = Stopwatch.GetTimestamp(); Sweep(); }
        if (s_louder && s_song is { } quiet) Louder(quiet.Sound, MathF.Pow(10, (Loudness(mood) - quiet.Loud) / 20));
        if (mood == Mood.Hush || s_song is { } song && Stopwatch.GetElapsedTime(s_began).TotalSeconds < song.Seconds + 1) return;
        // Never the one that played last, also not in the next stage or fight.
        var songs = s_songs[mood].Where(song => s_there.Contains(song.Sound) && song.Sound != s_last).ToArray();
        if (songs.Length == 0) return;
        var next = songs[Random.Shared.Next(songs.Length)];
        s_last = next.Sound;
        context.PostInterfaceSound(next.Event, out s_handle);
        (s_song, s_began) = (next, Stopwatch.GetTimestamp());
        s_louder = true;
        Patches.Detail($"MUSIC plays {next.Event}, tick {frame.Snapshot.Tick}");
    }

    /// <summary>
    /// Whose fight has the music: the same titan's for as long as it goes on and the camera is near, else the nearest one's. So a second fight close by changes nothing,
    /// and where one ends the other one's music follows.
    /// </summary>
    static (CharacterId Titan, Mood Mood) Heeds(Wish? wish, ModFrame frame)
    {
        if (wish is null || wish.Fights.Length == 0) return default;
        (CharacterId, Mood) nearest = default;
        float least = Heard;
        foreach (var fight in wish.Fights)
        {
            if (frame.Snapshot.Characters.FirstOrDefault(c => c.Id == fight.Titan) is not { } him) continue;
            float far = System.Numerics.Vector3.Distance(him.Position, frame.CameraEye);
            if (far >= Heard) continue;
            if (fight.Titan == s_titan) return fight;
            if (far < least) (least, nearest) = (far, fight);
        }
        return nearest;
    }

    static void End(float fade)
    {
        if (s_song is not { } song) return;
        s_song = null;
        s_handle.Stop(fade);
        // With the instant replay on, a handle from before a load stops nothing any more.
        InPlayer(player => Each(player, (node, on) => on != GameMusic && node == song.Sound, fade));
    }

    #endregion

    #region The game's player

    /// <summary>The sound object the game's own music, and the port's, plays on.</summary>
    const ulong GameMusic = 100;

    static volatile object? s_director;
    static volatile bool s_hold, s_rest, s_has, s_broken;
    static long s_looked;
    /// <summary>The songs the player knows.</summary>
    static volatile HashSet<uint> s_there = [];

    static FieldInfo? s_delayed, s_gain, s_player, s_deadline, s_clock, s_commands, s_roots, s_objects, s_node, s_object;
    static MethodInfo? s_stop;

    public static void Patch(Harmony harmony)
    {
        var director = Patches.Type("Meitou.Game.Audio.MusicDirector");
        var player = Patches.Type("Meitou.Game.Audio.WwisePlayer");
        var instance = Patches.Type("Meitou.Game.Audio.WwisePlayer+Instance");
        static FieldInfo Field(Type type, string name) => AccessTools.Field(type, name) ?? throw new MissingFieldException(type.Name, name);
        (s_player, s_deadline, s_clock) = (Field(director, "_player"), Field(director, "_deadline"), Field(director, "_clock"));
        (s_commands, s_roots, s_objects) = (Field(player, "_commands"), Field(player, "_roots"), Field(player, "_objects"));
        (s_node, s_object, s_gain) = (Field(instance, "Node"), Field(instance, "GameObject"), Field(instance, "PostGain"));
        s_delayed = AccessTools.Field(player, "_delayed");   // without it they only begin later
        s_stop = AccessTools.Method(instance, "Stop", [typeof(float)]) ?? throw new MissingMethodException("WwisePlayer.Instance.Stop");
        harmony.Patch(Patches.Method(director, "Update"), prefix: new HarmonyMethod(typeof(Music), nameof(Wait)) { priority = Priority.First });
        harmony.Patch(Patches.Method(director, "StartMainTheme"), prefix: new HarmonyMethod(typeof(Music), nameof(Left)));
    }

    /// <summary>The main menu, whose own music begins: no frames of the world come any more, so the song of a fight that was left ends here.</summary>
    static void Left()
    {
        End(LoadFade);
        (s_world, s_mood, s_titan, s_hold) = (null, Mood.None, default, false);
    }

    /// <summary>Before the port's own: while the fight has its music, the game's timer is never due; after it, not for a minute.</summary>
    static void Wait(object __instance)
    {
        s_director = __instance;
        if (s_broken || !s_hold && !s_rest) return;
        try
        {
            double least = ((Func<double>)s_clock!.GetValue(__instance)!)() + (s_rest && !s_hold ? After : 5);
            s_rest = false;
            if ((double)s_deadline!.GetValue(__instance)! < least) s_deadline.SetValue(__instance, least);
        }
        catch (Exception e) { Break(e); }
    }

    /// <summary>Asks the player once a second which of the songs it knows: only with some for both stages is there any music of the fight, and only then does the game's wait.</summary>
    static void Look()
    {
        if (Stopwatch.GetElapsedTime(s_looked).TotalSeconds < 1) return;
        s_looked = Stopwatch.GetTimestamp();
        InPlayer(player =>
        {
            var objects = (IDictionary)s_objects!.GetValue(player)!;
            s_there = [.. s_songs.Values.SelectMany(l => l).Where(song => objects.Contains(WwiseHash.Id(song.Event))).Select(song => song.Sound)];
            s_has = s_songs.Values.All(l => l.Count(song => s_there.Contains(song.Sound)) > 1);
        });
    }

    /// <summary>Ends the game's music and the port's songs, not the ambience, which plays on the same object.</summary>
    static void Sweep() => InPlayer(player =>
    {
        var objects = (IDictionary)s_objects!.GetValue(player)!;
        Each(player, (node, on) => on == GameMusic && objects[node] is { } o && (o.GetType().Name.StartsWith("WwiseMusic", StringComparison.Ordinal) || objects.Contains(WwiseHash.Id($"VSME_Track_{node:X8}"))), Fade);
    });

    static volatile bool s_louder;

    /// <summary>The port's songs begin five seconds after they are asked for, as the bank has it for the ambience; in a fight they begin at once.</summary>
    static void Louder(uint sound, float gain) => InPlayer(player =>
    {
        if (s_delayed?.GetValue(player) is IList waiting)
            for (int i = 0; i < waiting.Count; i++)
            {
                object one = waiting[i]!;
                if (one.GetType().GetField("Item2")?.GetValue(one) is not WwiseAction action || action.Target != sound || one.GetType().GetField("Item1") is not { } at || at.FieldType != typeof(double)) continue;
                at.SetValue(one, 0.0);
                waiting[i] = one;
            }
        foreach (object root in (IList)s_roots!.GetValue(player)!)
            if ((ulong)s_object!.GetValue(root)! != GameMusic && ((WwiseObject)s_node!.GetValue(root)!).Id == sound)
            {
                s_gain!.SetValue(root, gain);
                s_louder = false;
            }
    });

    static readonly HashSet<object> s_ending = new(ReferenceEqualityComparer.Instance);

    /// <summary>On the sound thread: stops what plays and fits, each once.</summary>
    static void Each(object player, Func<uint, ulong, bool> fits, float fade)
    {
        var roots = ((IList)s_roots!.GetValue(player)!).Cast<object>().ToArray();
        s_ending.IntersectWith(roots);
        foreach (object root in roots)
            if (fits(((WwiseObject)s_node!.GetValue(root)!).Id, (ulong)s_object!.GetValue(root)!) && s_ending.Add(root)) s_stop!.Invoke(root, [fade]);
    }

    /// <summary>Has something done by the game's sound player in its own time.</summary>
    static void InPlayer(Action<object> what)
    {
        if (s_director is not { } director || s_broken) return;
        try
        {
            object player = s_player!.GetValue(director)!;
            ((ConcurrentQueue<Action>)s_commands!.GetValue(player)!).Enqueue(() =>
            {
                try { what(player); }
                catch (Exception e) { Break(e); }
            });
        }
        catch (Exception e) { Break(e); }
    }

    /// <summary>The game's sound is not what this was made for: no more music of the fight, and the game's goes on.</summary>
    static void Break(Exception e)
    {
        if (s_broken) return;
        (s_broken, s_hold) = (true, false);
        s_handle.Stop(EndFade);
        s_context?.Log($"no music of the fight in this version of the game: {e.GetBaseException().Message}");
    }

    #endregion
}
