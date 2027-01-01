using Meitou.Data.Gameplay.Combat;
using Meitou.Game.Ui;
using Meitou.Modding;
using Meitou.Simulation;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Population;

namespace TitansOfKenshiMeitou;

/// <summary>Titans of Kenshi Meitou: Old Marrow the leviathan, the part orders, the falls, its attacks, and the hill it starts as.</summary>
public sealed class TitansMod : IMod, IModDataPhase
{
    public void EditData(ModDataContext context) { }

    public void EditLateData(ModDataContext context) 
    {
        Titans.Add(context);
        OldMan.Add(context);
    }

    public void Initialize(ModContext context)
    {
        Patches.Put(context.Log, "part", "a hit lands on any part, not on the ordered one, and the leviathan's head, chest and stomach are not protected", () => AimSystem.Patch(context.Harmony));
        Patches.Put(context.Log, "awake", "the leviathan may be knocked out for a moment", () => Guard.Patch(context.Harmony));
        Patches.Put(context.Log, "shell", "the leviathan has no shell", () => Titans.Dress(context.Harmony));
        Patches.Put(context.Log, "orders", "an order given to somebody who is just getting up is lost", () => KnockSystem.Patch(context.Harmony));
        Patches.Put(context.Log, "aiming", "crossbowmen stand up at once after a hit and wait", () => KnockSystem.PatchPose(context.Harmony));
        Patches.Put(context.Log, "rising", "in solo mode one of ten knockdowns lasts ten seconds longer", () => KnockSystem.PatchRise(context.Harmony));
        Loot.Prepare(context.Data, context.KenshiDataDir, context.Log);
        _ = Task.Run(Warm);
        _ = Task.Run(() => Skin.Load(context.Data, context.KenshiDataDir, context.Folder, context.Log));
        Patches.Put(context.Log, "pointing", "a click on somebody who stands before the leviathan can go to the leviathan", () => PointSystem.PatchBody(context.Harmony));
        context.AddSettings(Options.Player);
        BodySystem.Fit = () => Balance.Fitted(CombatConstants.FromDatabase(context.Data), context.Log);
        context.RegisterCommand("titan", new TitanCommandCodec(), static (_, command) => command.Seat == 0);
        StandSystem.Patch(context.Harmony, context.Log);
        AimSystem? aims = null;   // a world makes its systems in this order
        LifeSystem? lives = null;
        context.AddSystem("lives", _ => lives = new LifeSystem(context.Log), SystemAnchor.End);
        context.AddSystem("aim", build => aims = new AimSystem(build.Find<CombatSystem>()!, context.Log), SystemAnchor.End);
        context.AddSystem("fall", build => new FallSystem(build.Find<CombatSystem>() ?? throw new InvalidOperationException("no combat system"), lives!, context.Log), SystemAnchor.End);
        context.AddSystem("end", _ => new FallSystem.EndSystem(), SystemAnchor.Before(StandardParts.Animation));
        context.AddSystem("stand", build => new StandSystem(build.Find<CombatSystem>()!, aims!), SystemAnchor.End);
        RulesSystem? rules = null;
        GrabSystem? grabs = null;
        KnockSystem? knocks = null;
        context.AddSystem("grab-early", _ => new GrabSystem.EarlySystem(), SystemAnchor.Before(StandardParts.Animation));
        context.AddSystem("body", build => new BodySystem(build.Find<CombatSystem>()!, lives!, rules = new RulesSystem(context.Log),
            grabs = new GrabSystem(aims!, build.Data.Bodies.Constants, build.Data.Bodies.Options, CombatConstants.FromDatabase(context.Data), context.Log),
            knocks = new KnockSystem(build.Find<CombatSystem>()!, aims!, context.Log)), SystemAnchor.End);
        context.AddSystem("grab", _ => grabs!, SystemAnchor.End);
        context.AddSystem("knock", _ => knocks!, SystemAnchor.End);
        context.AddSystem("room", _ => new RoomSystem(lives!), SystemAnchor.End);
        context.AddSystem("finish", build => new FinishSystem(build.Find<CombatSystem>()!, aims!), SystemAnchor.End);
        context.AddSystem("rules", _ => rules!, SystemAnchor.End);   // last: the last answer about a defence counts
        context.AddSystem("home", build => new HomeSystem(build.Find<PopulationSystem>() ?? throw new InvalidOperationException("no population system"), build.Data, lives!, context.Log), SystemAnchor.End);
        context.AddSystem("oldman", build => new OldMan(build.Find<PopulationSystem>()!, build.Data, lives!, context.Log), SystemAnchor.End);
        context.AddSystem("music", _ => new Music(context.Log), SystemAnchor.End);
        OldMan.Register(context);
        context.AddPlacementRule(new PlacementRule { Refuse = HomeSystem.Refuse });
        context.AddCombatMove(FallSystem.Move);
        context.AddCombatMove(BodySystem.Clip);
        context.AddCombatMove(FinishSystem.Move);
        context.AddUi(new Rows(context));
        context.AddPoseModifier(new Remains());   // before the parts are measured on the drawn pose
        context.AddPoseModifier(new PointSystem());
        context.AddWorldObjects(PointSystem.Pick);
        context.AddWorldObjects(pick => HomeSystem.Pick(pick, context.Interface));
        context.AddFrame(Remains.Frame);
        context.AddFrame(PointSystem.Frame);
        Presence.Use(context);
        Music.Use(context);
        if (Patches.Put(context.Log, "music", "the fight has no music of its own", () => Music.Patch(context.Harmony))) context.AddFrame(Music.Frame);
        context.AddFrame(Presence.Frame);
        context.AddCameraModifier(new Presence());
        Patches.Put(context.Log, "voice", "the game's own leviathan sounds are heard along with Old Marrow's", () => Presence.Patch(context.Harmony));
        context.AddFrame(frame => HomeSystem.Frame(frame, context.Meshes));
        if (context.CharacterSurface is { } surface)
        {
            Patches.Put(context.Log, "glow", "the part under the mouse does not light up", () => PointSystem.Patch(context.Harmony));
            surface.Mark(ask => ask.Look.Race.StringId == Titans.RaceC);
        }
    }

    /// <summary>
    /// Has the mod's code compiled while the game loads: else each piece is when it first runs, and the first steps of a fight take 10 to 25 ms.
    /// </summary>
    static void Warm()
    {
        const System.Reflection.BindingFlags all = System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance
            | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.DeclaredOnly;
        foreach (var type in typeof(TitansMod).Assembly.GetTypes().Where(t => !t.ContainsGenericParameters))
            foreach (var method in type.GetMethods(all).Where(m => !m.IsAbstract && !m.ContainsGenericParameters))
                try { System.Runtime.CompilerServices.RuntimeHelpers.PrepareMethod(method.MethodHandle); }
                catch (Exception) { }   // then it is compiled when it runs
    }

    /// <summary>What the player may set, on the mod's page of the settings.</summary>
    public sealed class Options
    {
        public static readonly Options Player = new();

        [Setting("Fit the damage to my game", Hint = "On: its attacks are as hard as your other mods need them, so that the fight stays about the same. Off: you choose the number below.", Server = true)]
        public bool FitDamage { get; set; } = true;

        [Setting("Leviathan damage", Hint = "How hard all of its attacks hit while the switch above is off. 1 is the normal fight.", Min = 0.8, Max = 1.5, Step = 0.05, Server = true)]
        public float Damage { get; set; } = 1;

        [Setting("Solo mode", Hint = "On: Old Marrow is made for one strong fighter. Your hits on him count far more, and he uses all of his attacks against one person. Off: the normal fight, for about 30 people. You can change it at any time, also in a fight.", Server = true)]
        public bool OneOnOne { get; set; }

        [Setting("Shake the camera", Hint = "On: the ground shakes a little under Old Marrow's heavy blows, less the farther away you are. Off: the camera stays still.")]
        public bool Shake { get; set; } = true;

        [Setting("Battle music", Hint = "On: the fights with titans have music, if you also play with Vanilla Style Music Expanded and its Meitou port. Off: the game's music goes on as ever.")]
        public bool Music { get; set; } = true;
    }

    /// <summary>The right-click rows: attack a chosen part of the leviathan. A gunner on a turret gets the turret's own order.</summary>
    sealed class Rows(ModContext context) : IUiExtension
    {
        public string Id => "TitansOfKenshiMeitou";

        public void Register(UiRegistration registration)
        {
            registration.AddMenuVerbs(PointSystem.Rows);
            registration.AddMenuVerbs(menu => HomeSystem.Rows(menu, context.Interface));
            registration.AddCharacterMenuVerbs(Verbs);
        }

        static IReadOnlyList<UiMenuVerb> Verbs(UiMenuContext menu)
        {
            if (!Titans.Is(menu.Target.RecordId) || menu.Selected.Count == 0) return [];
            if (LifeSystem.Hills.Contains(menu.Target.Id)) return [new UiMenuVerb("Attack the strange hill", () => Order(menu, -1))];
            var rows = new List<UiMenuVerb>();
            for (int i = 0; i < Titans.Parts.Length; i++)
            {
                int part = i;
                if (FallSystem.Label(menu.Target.Id, part) is { } name) rows.Add(new UiMenuVerb("Attack the " + name, () => Order(menu, part)));
            }
            rows.Add(new UiMenuVerb("Attack any part", () => Order(menu, -1)));
            return rows;
        }

        static void Order(UiMenuContext menu, int part) =>
            menu.Enqueue(new TitanCommand(TitanDo.Attack, menu.Selected, menu.Target.Id, part) { Tick = menu.Tick });
    }
}
