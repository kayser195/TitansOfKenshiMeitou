using System.Numerics;
using System.Runtime.CompilerServices;
using Meitou.Data.Fcs;
using Meitou.Data.Gameplay.Bodies;
using Meitou.Data.Gameplay.Dialogue;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Dialogue;
using Meitou.Simulation.Factions;
using Meitou.Simulation.Population;

namespace TitansOfKenshiMeitou;

/// <summary>
/// The Old Man in the bar of World's End. He is an old man with one arm who tells what happened to thirty hunters, and no more: no quest, no reward, and nobody
/// can hire him. This holds his records, what he remembers of the player, and puts him into a running game as well. If he dies he is gone.
/// </summary>
public sealed class OldMan : IWorldReady, IModSaveData, IStateHashed, IRemovalVeto
{
    #region His records

    public const string Person = "200-TitansOfKenshiMeitou.mod", Party = "201-TitansOfKenshiMeitou.mod";
    const string Package = "202-TitansOfKenshiMeitou.mod", Words = "203-TitansOfKenshiMeitou.mod", Talk = "204-TitansOfKenshiMeitou.mod";
    const string TownId = "49386-rebirth.mod", Drifters = "51707-rebirth.mod", BarLife = "14499-gamedata.base";

    /// <summary>The codes of his conditions and effects in the dialogue records.</summary>
    public const int Opening = 81201, Part = 81202, Told = 81203, Barman = 81204, Said = 81211, Greeted = 81212, Heard = 81213;

    /// <summary>With what he begins a talk.</summary>
    public enum Start { First, Half, Alive, Escaped, Killed, Quiet, Back }

    /// <summary>The story: he goes on after the fourth line only when asked, and is at its end with the last.</summary>
    public static readonly string[] Story =
    [
        "There were thirty of us. The best hunters on the coast.",
        "We wanted pearls. We'd killed leviathans before. We knew how they died.",
        "One night we made camp under a hill. Old harpoons stood in it. Rusted swords.",
        "We thought it was a grave.",
        "I had the last watch. The wind stopped. Everything went quiet.",
        "But the hill was still breathing.",
        "I shouted. I told them to run.",
        "And then the hill stood up.",
    ];

    /// <summary>The characters that run a bar, as the player's game has them.</summary>
    static readonly HashSet<string> s_barmen = [];

    /// <summary>Everything he says, and the reply the barmen elsewhere get.</summary>
    public static void Add(ModDataContext context)
    {
        int next = 220;
        var records = new Dictionary<string, FcsRecord>();
        var acts = new Dictionary<(int, bool), string>();

        var man = context.Add(Person, FcsRecordType.Character, "Old Man");
        man.Filenames["body"] = @".\data\character\bodies\oldman.bod2";
        foreach (var (key, value) in new[] { ("combat stats", 5), ("female chance", 0), ("strength", 10), ("NPC class", 0), ("stats randomise", 0), ("armour grade", 0), ("wages", 0), ("money min", 0), ("money max", 0), ("bounty chance", 0) }) man.Ints[key] = value;
        man.References["race"] = [new FcsReference("17-gamedata.quack", 100, 0, 0)];
        man.References["clothing"] = [.. new[] { "575-gamedata.base", "2309-clothes_v1.mod", "2193-gamedata.base", "557-gamedata.base" }.Select(c => new FcsReference(c, 1, 100, 0))];
        man.References["dialogue package"] = [new FcsReference(Words, 0, 0, 0)];

        // He stays in the bar: the game's own package for its guests, without their shopping and their walks.
        var life = context.Add(Package, FcsRecordType.AiPackage, "Old man in a bar");
        if (context.Data.Find(BarLife) is { } guests)
            foreach (var key in new[] { "signal func", "unloaded func" }) life.Ints[key] = guests.GetInt(key);
        life.References["Leader AI Goals"] = [new FcsReference("14543-gamedata.base", 0, 24, 0)];
        var party = context.Add(Party, FcsRecordType.SquadTemplate, "Old Man");
        party.Bools["dont multiply"] = true;
        party.Bools["public day"] = true;
        party.Ints["building designation"] = 3;
        party.Ints["force speed"] = 0;
        party.References["leader"] = [new FcsReference(Person, 1, 0, 0)];
        party.References["AI packages"] = [new FcsReference(Package, 0, 0, 0)];
        party.References["faction"] = [new FcsReference(Drifters, 0, 0, 0)];

        var words = context.Add(Words, FcsRecordType.DialoguePackage, "Old Man");
        words.References["dialogs"] = [new FcsReference(Talk, 1, 0, 0)];

        // What one can ask once the story is told. Every answer leads back to it.
        var menu = new List<string>();
        string[] Asked() => [.. menu];
        var questions = new List<FcsRecord>();
        Ask("How do I kill it?", "Not while it's standing. We cut at its belly until our swords went blunt. Go for the legs. Something that big has to fall.");
        Ask("Can we shoot it?", "Bolts? It wears them like hair. Bring a few crossbows. Bring a lot more swords.");
        Ask("Can we hold it off?", "Would you block a landslide? When it lifts a foot, you move. The ones who stood their ground are still standing in it.");
        Ask("Where is it?", "Past the Cannibal Plains, where the land ends. Look for a hill with swords in it. Then turn around.");
        Ask("Does it have a name?", "Old Marrow. I named it. There was nobody left to argue.");

        // The story.
        var story = Story.Select((text, i) => Record(text, 0, i == 0 ? [] : [(Part, i)])).ToArray();
        for (int i = 0; i < story.Length; i++) Does(story[i], Said, i + 1);
        for (int i = 0; i < story.Length - 1; i++)
            if (i != 3) Then(story[i], story[i + 1].StringId);
        var leave = Reply("I have to go.", 1, Line("Everybody has somewhere to be. So did we.", []));
        Then(story[3], Reply("Go on.", 3, story[4].StringId), Reply("[Say nothing]", 2, story[4].StringId), leave);
        menu.Add(Reply("Tell me the story again.", 3, story[0].StringId, (Told, 1)));
        menu.Add(Reply("That's all.", 2, Line("Mind the hills.", []), (Told, 1)));
        foreach (var question in questions) Then(question, Asked());
        Then(story[7], Reply("How many got away?", 2, Line("You're looking at them.", Asked())), Reply("[Say nothing]", 1, Line("Aye. That's about what there is to say.", Asked())));

        // Before the story.
        string coast = Reply("Tell me about the coast.", 8, story[0].StringId, (Told, 0)), later = Reply("Not now, old man.", 7, Line("It'll keep. It always has.", []), (Told, 0));
        string arm = Reply("What happened to your arm?", 9, Line("I left it on the coast. It wasn't the worst thing I left there.", [coast, later]), (Told, 0));
        string[] any = [arm, coast, later, .. menu];

        string watch = Line("I had the last watch, you know. I think I can stop now.", []);
        var fell = Record("They're saying the coast is quiet. Thirty of us... Tell me how it fell.", 0, []);
        Does(fell, Heard, 1);
        Then(fell, Reply("The legs, like you said.", 2, Line("Aye. It had to be the legs.", [watch])), Reply("We lost people.", 1, Line("Then you know how my story goes.", [watch])));

        var talk = context.Add(Talk, FcsRecordType.Dialogue, "Old Man");
        Sure(talk);
        talk.References["lines"] =
        [
            Open(Start.First, Line("Pearls, is it? It's always pearls.", any)),
            Open(Start.Half, Line("Where was I?", [.. story.Skip(1).Select(s => s.StringId)])),
            Open(Start.Alive, Line("Still alive. Good. Stay that way.", any)),
            Open(Start.Escaped, Line("You've seen it. No, don't tell me. It's in how you sit.", any)),
            Open(Start.Killed, fell.StringId),
            Open(Start.Quiet, Line("Sit. No story today.", [])),
            Open(Start.Back, Line("You killed it. I believed you. So why are the hunters talking about a hill on the beach again?", any)),
        ];

        Barmen();

        void Barmen()
        {
            string reply = Reply("Heard any stories lately?", -20, Line("There's an old man in the bar in World's End. They say he knows something about the leviathans.", []), (Barman, 1));
            var data = new DialogueDatabase(context.Data);
            var lines = new HashSet<string>();
            s_barmen.Clear();
            foreach (var bar in context.Data.OfType(FcsRecordType.SquadTemplate).Where(t => t.GetInt("building designation") == 3))
                foreach (var keeper in bar.GetReferences("leader"))
                {
                    s_barmen.Add(keeper.TargetStringId);
                    foreach (var root in data.SetFor(keeper.TargetStringId, bar.StringId, true, false, false).For(1))
                        foreach (var line in root.Children)
                            if (line is { Speaker: Talker.Me, Interjection: false, Children.Count: > 0, Texts.Count: > 0 } && lines.Add(line.StringId))
                                context.Edit(line.StringId).References["lines"] = [new FcsReference(reply, 0, 0, 0)];
                }
            context.Log($"old man: {s_barmen.Count} kinds of barmen know of him, in {lines.Count} of their lines");
        }

        void Ask(string question, string answer)
        {
            var said = Record(answer, 0, []);
            questions.Add(said);
            menu.Add(Reply(question, 20 - menu.Count, said.StringId, (Told, 1)));
        }

        FcsReference Open(Start start, string line)
        {
            var record = records[line];
            Needs(record, Opening, (int)start);
            Does(record, Greeted, 1);
            return To(line);
        }

        string Reply(string text, int place, string answer, params (int Code, int Value)[] needs)
        {
            var record = Record(text, 1, needs);
            record.Ints["score bonus"] = place * 10;   // the game sorts the replies by this
            Then(record, answer);
            return record.StringId;
        }

        string Line(string text, string[] then, params (int Code, int Value)[] needs)
        {
            var record = Record(text, 0, needs);
            if (then.Length > 0) Then(record, then);
            return record.StringId;
        }

        FcsRecord Record(string text, int speaker, (int Code, int Value)[] needs)
        {
            var record = context.Add(next++ + "-TitansOfKenshiMeitou.mod", FcsRecordType.DialogueLine, "Old Man line");
            record.Strings["text0"] = text;
            record.Ints["speaker"] = speaker;
            Sure(record);
            foreach (var (code, value) in needs) Needs(record, code, value);
            records[record.StringId] = record;
            return record;
        }

        static FcsReference To(string id) => new(id, 0, 0, 0);

        static void Then(FcsRecord record, params string[] lines) => record.References["lines"] = [.. lines.Select(To)];

        static void Sure(FcsRecord record) => (record.Floats["chance permanent"], record.Floats["chance temporary"]) = (100, 100);

        void Needs(FcsRecord record, int code, int value) => Refer(record, "conditions", code, value, true);

        void Does(FcsRecord record, int code, int value) => Refer(record, "effects", code, value, false);

        void Refer(FcsRecord record, string list, int code, int value, bool condition)
        {
            if (!acts.TryGetValue((code, condition), out var id))
            {
                acts[(code, condition)] = id = next++ + "-TitansOfKenshiMeitou.mod";
                context.Add(id, FcsRecordType.DialogAction, "Old Man act").Ints[condition ? "condition name" : "action name"] = code;
            }
            record.References[list] = [.. record.References.GetValueOrDefault(list) ?? [], new FcsReference(id, value, 0, 0)];
        }
    }

    /// <summary>The answers to the conditions in his records, and what his lines do.</summary>
    public static void Register(ModContext context)
    {
        context.AddDialogueCondition(Opening, check => check.Compare(Of(check.World) is { } m ? (int)m.Begin() : -1));
        context.AddDialogueCondition(Part, check => check.Compare(Of(check.World)?._part ?? 0));
        context.AddDialogueCondition(Told, check => check.Matches(Of(check.World)?._told == true));
        context.AddDialogueCondition(Barman, check => check.Matches(Of(check.World)?.Knows(check.World, check.Speaker) == true));
        context.AddDialogueEffect(Said, act => Of(act.World)?.Tell(act.Effect.Value));
        context.AddDialogueEffect(Greeted, act => { if (Of(act.World) is { } m) (m._met, m._spoke) = (true, act.World.GameHours); });
        context.AddDialogueEffect(Heard, act => { if (Of(act.World) is { } m) m._heard = true; });
    }

    #endregion

    /// <summary>What he says when somebody of the player's comes near, at most once in two days; the second not once Old Marrow has been killed.</summary>
    public static readonly string[] Greetings = ["You're blocking the lamp. Or sit down.", "You've got the look. Going up the coast, are you?"];
    const double Silence = 48;

    static readonly ConditionalWeakTable<World, OldMan> s_worlds = new();

    static OldMan? Of(World world) => s_worlds.TryGetValue(world, out var m) ? m : null;

    const string Mod = "TitansOfKenshiMeitou", Mine = "oldman";

    readonly PopulationSystem _population;
    readonly PopulationData _data;
    readonly LifeSystem _lives;
    readonly Action<string> _log;
    byte[]? _saved;

    /// <summary>He was put into the world; he died.</summary>
    bool _placed, _gone;
    /// <summary>Somebody of the player's has talked to him; he has told all of the story once; the player told him of the kill.</summary>
    bool _met, _told, _heard;
    /// <summary>The last line he said of a story that is not at its end (0: none is).</summary>
    int _part;
    /// <summary>The player's people have fought Old Marrow; he is dead now.</summary>
    bool _fought, _killed;
    /// <summary>The bar he sits in.</summary>
    string _bar = "";
    /// <summary>When he last spoke to somebody who came near, in the game's hours.</summary>
    double _spoke = -1000;

    public OldMan(PopulationSystem population, PopulationData data, LifeSystem lives, Action<string> log) => (_population, _data, _lives, _log) = (population, data, lives, log);

    #region What he remembers

    Start Begin() => !_met ? Start.First
        : _killed ? _heard ? Start.Quiet : Start.Killed
        : _part > 0 ? Start.Half
        : _heard ? Start.Back
        : _fought ? Start.Escaped : Start.Alive;

    void Tell(int part)
    {
        _part = part < Story.Length ? part : 0;
        if (part == Story.Length) _told = true;
    }

    /// <summary>Whether a barman speaks of him: in every bar but his own, as long as he lives and the player has not found him.</summary>
    bool Knows(World world, CharacterId barman) => !_gone && !_met && world.Characters.TryResolveNext(barman, out int s) && world.Characters.Cold(s) is { } cold
        && s_barmen.Contains(cold.RecordId) && Town() is { } town && Vector3.Distance(world.Characters.Next[s].Position, town.Position) > 2000;

    #endregion

    #region The world

    TownSite? Town() => _data.Sites.FirstOrDefault(s => s.Record.Id == TownId);

    static Platoon? Squad(World world) => world.Platoons.FindByTag(Mod, Mine);

    public void Ready(World world, bool fromSave)
    {
        s_worlds.AddOrUpdate(world, this);
        if (_saved is { } data) Load(data);
        _saved = null;
        Step(world);
    }

    public void SlowWorld(World world)
    {
        SoundNames.Give(world, _log);
        if (world.Tick % 10 == 0) Step(world);
    }

    void Step(World world)
    {
        if (_lives.Here.Any(l => l.Hit || l.State is Phase.Waking or Phase.Roaring || l.Awake && BodySystem.Fights(world, l.Id))) _fought = true;
        if (HomeSystem.Dead(world) is { } dead) _killed = dead;
        if (_gone) return;
        if (Squad(world) is not { } squad)
        {
            if (world.Tick % 300 == 0 || !_placed) Place(world);
            return;
        }
        if (squad.Dead) Gone(world);
        else if (squad.SquadId >= 0 && world.Squads.Find(squad.SquadId) is { } here)
        {
            Stay(world, here);
            foreach (var id in here.Members)
                if (world.Characters.TryResolveNext(id, out int s) && world.Characters.Cold(s) is { RecordId: Person, Medical: { } body })
                {
                    if (body.Dead) Gone(world);
                    else if (body.LimbPart(0) is { Limb: LimbState.Original }) LimbSurgery.Amputate(world, _data, id, 0, s_old);
                    if (!body.Dead)
                    {
                        Straighten(world.Characters.Cold(s)!);
                        Greet(world, id, s);
                    }
                    return;
                }
        }
    }

    /// <summary>How a body stands by nature: upright, with its neck and shoulders where most people have them.</summary>
    static readonly (string Name, float Value)[] s_upright = [("Posture", 20), ("Neck position", 52), ("Shoulder set", 45)];

    /// <summary>The game's body of an old man, whose face he has, is bent. He holds himself straight, also where a save knows him bent.</summary>
    void Straighten(CharacterCold cold)
    {
        if (_bent || (cold.Appearance?.Loadout?.Appearance ?? cold.Appearance?.Body)?.Record is not { } look) return;
        if (Array.TrueForAll(s_upright, u => look.Floats.TryGetValue(u.Name, out float v) && v == u.Value)) return;
        foreach (var (name, value) in s_upright) look.Floats[name] = value;
        _bent = !Patches.Put(_log, "back", "the Old Man's back is bent", () =>
        {
            if (Patches.Method(Patches.Type("Meitou.Simulation.Bodies.CharacterAssembly"), "ApplyLook").Invoke(null, [_data, cold, look, null]) is not true) throw new InvalidOperationException("his look cannot be made");
        });
    }

    /// <summary>His back cannot be changed in this version of the game.</summary>
    bool _bent;

    void Greet(World world, CharacterId me, int slot)
    {
        if (world.GameHours - _spoke < Silence || world.SystemOf<DialogueSystem>() is not { } talk || world.Characters.Cold(slot) is not { Medical.Unconscious: false }) return;
        var table = world.Characters;
        var at = table.Next[slot].Position;
        for (int s = 0; s < table.HighWater; s++)
            if (table.Next[s].Alive && table.Cold(s) is { IsPlayer: true, Medical: { Dead: false } } && Vector3.DistanceSquared(table.Next[s].Position, at) < 60 * 60)
            {
                // While he still says something the greeting waits; who talks to him needs none.
                if (talk.IsSpeaking(me) && !talk.IsInConversation(me)) return;
                _spoke = world.GameHours;
                if (talk.IsInConversation(me)) return;
                int which = _killed || _heard ? 0 : (int)(Rng.Mix(world.Seed ^ (ulong)world.Tick << 8) % (ulong)Greetings.Length);
                talk.Say(world, me, Greetings[which], new SpeechOptions { Seconds = 5, Logged = true });
                _log($"old man: greets with line {which}, tick {world.Tick}");
                return;
            }
    }

    /// <summary>World's End has more than one bar, and the game has its guests take any table: he goes back to the bar he first sat in.</summary>
    void Stay(World world, Squad squad)
    {
        if (squad.Ai is not { BarTable: >= 0, Home: { } at } board) return;
        if (at.Key == _bar) return;
        if (_bar.Length > 0 && Town()?.Buildings?.FirstOrDefault(b => b.Key == _bar) is { } his)
        {
            // Guests of the same table are no harm if every one has some.
            int table = Enumerable.Range(0, Math.Max(his.Tables.Count, 1)).MinBy(t => world.Squads.All.Count(o => o != squad && o.Ai is { } guests && guests.Home == his && guests.BarTable == t));
            _log($"old man: from {at.Name} back to his bar, table {table} of {his.Tables.Count}, tick {world.Tick}");
            (board.Home, board.BarTable) = (his, table);
            board.Touch();
            return;
        }
        _bar = at.Key;
        _log($"old man: his bar is {at.Name} at {at.Position}");
    }

    static readonly LimbAmputation s_old = new() { BloodLoss = 0, Bleeding = 0, TreatedStump = true, DropLimb = false, Experience = false };

    void Gone(World world)
    {
        _gone = true;
        _log($"old man: he is dead, tick {world.Tick}");
    }

    /// <summary>In the middle of the town; from there he goes to a table in the bar, long before anybody can see him.</summary>
    void Place(World world)
    {
        if (Town() is not { } town || _data.FactionIndex(Drifters) is not (>= 0 and var faction)) return;
        int id = _population.SpawnPlatoon(world, faction, Party, town.Index, new Vector2(town.Position.X, town.Position.Z), 0, 300);
        if (id < 0)
        {
            if (world.Tick % 3000 == 0) _log($"old man: no room for him, tick {world.Tick}");
            return;
        }
        world.Platoons.Find(id)!.ModTags[Mod] = Mine;
        PopulationSystem.HoldPlatoon(world, id, Mod, true);
        _placed = true;
        _log($"old man: he is in World's End (squad {id}), tick {world.Tick}");
    }

    public bool Keep(World world, in RemovalAsk ask) => ask.Kind is RemovalKind.PlatoonDespawned or RemovalKind.PlatoonOrphaned && !_gone && Squad(world)?.Id == ask.Platoon;

    #endregion

    #region The save

    const int Version = 1;

    public void Write(Stream stream)
    {
        using var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, true);
        w.Write(Version);
        foreach (bool b in new[] { _placed, _gone, _met, _told, _heard, _fought, _killed }) w.Write(b);
        w.Write(_part);
        w.Write(_bar);
        w.Write(_spoke);
    }

    public void Read(Stream stream)
    {
        using var all = new MemoryStream();
        stream.CopyTo(all);
        _saved = all.ToArray();
    }

    void Load(byte[] data)
    {
        try
        {
            using var r = new BinaryReader(new MemoryStream(data));
            if (r.ReadInt32() != Version) return;
            (_placed, _gone, _met, _told, _heard, _fought, _killed) = (r.ReadBoolean(), r.ReadBoolean(), r.ReadBoolean(), r.ReadBoolean(), r.ReadBoolean(), r.ReadBoolean(), r.ReadBoolean());
            _part = r.ReadInt32();
            _bar = r.ReadString();
            _spoke = r.ReadDouble();
        }
        catch (IOException e) { _log($"old man: the save's data cannot be read ({e.Message})"); }
    }

    #endregion

    public static bool IsBarman(string record) => s_barmen.Contains(record);

    /// <summary>For other mods.</summary>
    public static string Say(World world) => Of(world) is { } m
        ? $"begins {m.Begin()}, part {m._part}, met {m._met}, told {m._told}, heard {m._heard}, fought {m._fought}, killed {m._killed}, gone {m._gone}, bar {m._bar}, squad {(Squad(world) is { } p ? $"{p.Id} {p.State} {p.Position.X:0},{p.Position.Y:0}" : "none")}" : "none";

    public void Hash(ref StateHasher hasher)
    {
        hasher.Add(_part);
        hasher.Add((_placed ? 1 : 0) | (_gone ? 2 : 0) | (_met ? 4 : 0) | (_told ? 8 : 0) | (_heard ? 16 : 0) | (_fought ? 32 : 0) | (_killed ? 64 : 0));
    }
}
