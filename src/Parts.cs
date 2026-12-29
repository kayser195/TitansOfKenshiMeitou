using System.Runtime.CompilerServices;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Simulation.Bodies;

namespace TitansOfKenshiMeitou;

/// <summary>
/// Which of a body's parts is which leg, the head, the chest and the stomach: by what the part is and its side, never by a fixed name alone, as other mods
/// give the leviathan parts of their own. The one place that is asked, by orders, clicks, falls, attacks, protection and labels. A part that is not found stays
/// not found: nothing else is ever taken for it.
/// </summary>
public static class Parts
{
    public const int Count = 7, Head = 4, Chest = 5, Stomach = 6;

    sealed class Found
    {
        public BodyPartTemplate[] Of = [];
        public int[] At = [];
    }

    static readonly ConditionalWeakTable<MedicalState, Found> s_found = new();

    /// <summary>The parts whose loss puts the leviathan out: protected while it stands.</summary>
    public static bool Vital(int part) => part is Head or Chest or Stomach;

    /// <summary>Where the part <see cref="Titans.Parts"/>[<paramref name="part"/>] is in <paramref name="body"/>; -1: it has none.</summary>
    public static int Index(MedicalState body, int part) => (uint)part < Count ? All(body)[part] : -1;

    /// <summary>The part of <see cref="Titans.Parts"/> that is number <paramref name="index"/> of <paramref name="body"/>; -1: none of them.</summary>
    public static int Role(MedicalState body, int index) => index < 0 ? -1 : Array.IndexOf(All(body), index);

    static int[] All(MedicalState body)
    {
        var found = s_found.GetOrCreateValue(body);
        lock (found)
        {
            bool same = found.Of.Length == body.Parts.Count;
            for (int i = 0; same && i < found.Of.Length; i++) same = ReferenceEquals(found.Of[i], body.Parts[i].Template);
            if (!same)
            {
                found.Of = [.. body.Parts.Select(p => p.Template)];
                found.At = Find(found.Of);
            }
            return found.At;
        }
    }

    /// <summary>The index of each of the seven parts among <paramref name="parts"/>, -1 for one that is not there.</summary>
    public static int[] Find(IReadOnlyList<BodyPartTemplate> parts)
    {
        var at = new int[Count];
        for (int part = 0; part < Count; part++)
        {
            (int Index, int Score) best = (-1, -1);
            for (int i = 0; i < parts.Count; i++)
                if (Fits(parts[i], part) && Score(parts[i], part) is var score && score > best.Score) best = (i, score);
            at[part] = best.Index;
        }
        return at;
    }

    static bool Fits(BodyPartTemplate p, int part)
    {
        if (part == Head) return p.Type == BodyPartType.Head;
        if (part is Chest or Stomach) return p.Type == BodyPartType.Torso && (Middle(p) is { } chest ? chest : p.AffectsMoveSpeed == 0) == (part == Chest);
        if (p.Type is not (BodyPartType.Arm or BodyPartType.Leg)) return false;
        var side = p.Side != BodySide.None ? p.Side : BoneSide(p);
        if (side != (part % 2 == 0 ? BodySide.Left : BodySide.Right)) return false;
        // The game's leviathan has arms for front legs; a mod may have made legs of them, and then only the bone tells front from hind.
        bool front = p.Type == BodyPartType.Arm || Fore(p) == true;
        return front == part < 2;
    }

    /// <summary>Between two parts that fit: the one whose bone lies there too, then one of the game's own, then the first the race lists.</summary>
    static int Score(BodyPartTemplate p, int part)
    {
        int score = p.StringId == Titans.Parts[part].Id ? 1 : 0;
        if (part < Shape.Legs && Fore(p) == part < 2) score += 2;
        if (part < Shape.Legs && BoneSide(p) == (part % 2 == 0 ? BodySide.Left : BodySide.Right)) score += 2;
        return score;
    }

    static bool? Fore(BodyPartTemplate p) => Has(p, "UpperArm", "Forearm", "Clavicle", "Hand", "Finger") ? true : Has(p, "Thigh", "Calf", "Foot", "Toe") ? false : null;

    /// <summary>Whether a part of the body is the chest by its bone, but only where the game's own rule, the walking speed it affects, does not tell.</summary>
    static bool? Middle(BodyPartTemplate p) => p.StringId == Titans.Parts[Chest].Id ? true : p.StringId == Titans.Parts[Stomach].Id ? false : null;

    static BodySide BoneSide(BodyPartTemplate p) => Has(p, " L ") ? BodySide.Left : Has(p, " R ") ? BodySide.Right : BodySide.None;

    static bool Has(BodyPartTemplate p, params ReadOnlySpan<string> names)
    {
        foreach (string name in names)
            if (p.BoneName.Contains(name, StringComparison.OrdinalIgnoreCase) || p.BoneName2.Contains(name, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    /// <summary>Every part with what the search goes by, for the log.</summary>
    public static string Describe(MedicalState body) => string.Join("; ", body.Parts.Select((p, i) => $"{i} {p.Template.StringId} \"{p.Template.Name}\" {p.Template.Type} "
        + $"{p.Template.Side} bone \"{p.Template.BoneName}\" collapses {p.Template.Collapses} severance {p.Template.Severance} speed {p.Template.AffectsMoveSpeed} = {(Role(body, i) is >= 0 and var r ? Titans.Parts[r].Name : "-")}"));
}
