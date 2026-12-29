using System.Collections.Concurrent;
using Meitou.Simulation;
using Meitou.Simulation.Replication;

namespace TitansOfKenshiMeitou;

/// <summary>
/// While the game keeps its instant replay (a setting, on by default since 0.56), it drops every sound file of a mod that has no name for the recording, and in
/// a game for one nobody gives it the names: no mod's file is heard. This gives them, as the game's own server does (the mod's folder and the path in it), and
/// only where nobody else has.
/// </summary>
sealed class SoundNames : IModSoundAssets
{
    static readonly SoundNames s_names = new();
    static bool s_off;

    readonly ConcurrentDictionary<string, string> _paths = new();

    public static void Give(World world, Action<string> log)
    {
        if (s_off) return;
        try { Fill(world, log); }
        catch (Exception e)
        {
            s_off = true;
            log($"no names for sound files in this version of the game ({e.GetBaseException().Message}): with instant replay on, Old Marrow may be silent");
        }
    }

    // By itself, so that a game without these only fails here.
    static void Fill(World world, Action<string> log)
    {
        if (world.EventCollector is not { Assets: null } collector) return;
        collector.Assets = s_names;
        log("sound files of mods have names for the instant replay now, so they are heard with it on");
    }

    public string? IdOf(string path)
    {
        string full = Path.GetFullPath(path), marker = Path.DirectorySeparatorChar + "sounds" + Path.DirectorySeparatorChar;
        int cut = full.LastIndexOf(marker, StringComparison.OrdinalIgnoreCase);
        string id = cut > 0
            ? $"{Path.GetFileName(full[..cut])}/{full[(cut + 1)..].Replace(Path.DirectorySeparatorChar, '/')}"
            : $"{Path.GetFileName(Path.GetDirectoryName(full))}/{Path.GetFileName(full)}";
        _paths[id] = full;
        return id;
    }

    public string? PathOf(string id) => _paths.GetValueOrDefault(id);
}
