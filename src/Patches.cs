using System.Collections.Concurrent;
using System.Reflection;
using HarmonyLib;

namespace TitansOfKenshiMeitou;

/// <summary>
/// The changes in the game's own code, each by itself: one that no longer fits a newer game stays out with a line in the log and a word to the player, and the
/// rest of the mod works on.
/// </summary>
public static class Patches
{
    static readonly ConcurrentQueue<(string Text, bool Error)> s_notices = new();

    /// <summary>For other mods: how many are in.</summary>
    public static int In { get; private set; }

    /// <summary>What it does from moment to moment: too much for a player's log, so nobody hears it unless another mod listens.</summary>
    public static Action<string>? Listener;
    public static void Detail(string text) => Listener?.Invoke(text);

    /// <summary>Whether the game still has these methods, for what must be known before the patches go in.</summary>
    public static bool Fits(Type type, params string[] methods) => methods.All(m => AccessTools.Method(type, m) is not null);

    /// <summary>Puts one in; <paramref name="lost"/>: what does not work without it, for the player.</summary>
    public static bool Put(Action<string> log, string name, string lost, Action put)
    {
        try
        {
            put();
            In++;
            return true;
        }
        catch (Exception e)
        {
            log($"the change \"{name}\" does not fit this version of the game and stays out ({e.GetBaseException().Message}): {lost}");
            Tell($"Titans of Kenshi Meitou: {lost}. This version of the game is too different for that part of the mod.");
            return false;
        }
    }

    /// <summary>A line on the game's own notice line, as soon as there is one.</summary>
    public static void Tell(string text, bool error = true) => s_notices.Enqueue((text, error));

    public static (string Text, bool Error)? Next() => s_notices.TryDequeue(out var notice) ? notice : null;

    public static MethodInfo Method(Type type, string name) => AccessTools.Method(type, name) ?? throw new MissingMethodException(type.Name, name);

    public static Type Type(string name) => AccessTools.TypeByName(name) ?? throw new TypeLoadException(name);
}
