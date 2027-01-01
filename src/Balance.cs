namespace TitansOfKenshiMeitou;

/// <summary>
/// Every number that makes the fight easier or harder, in one place. Times are in ticks, 30 a second; distances in world units. An attack's blunt damage wears
/// off by itself, its cuts stay.
/// </summary>
public static class Balance
{
    /// <summary>Health, as a share of what the game's data gives the leviathan (5625 for a leg or the head, 11250 for the chest or the stomach); chosen by
    /// whole fights of thirty people at skill 80 who step out of about half of its attacks.</summary>
    public const float LegHealth = 15000f / 5625, HeadHealth = 18000f / 5625, BodyHealth = 20000f / 11250;

    /// <summary>How much of a hit gets through: on the head, chest or stomach (and on a leg), while it stands and while it is down. A blow by hand, and a bolt.</summary>
    public const float VitalUp = 0.1f, VitalDown = 1.2f, LegUp = 1, LegDown = 1;
    public const float BoltVitalUp = 0.1f, BoltVitalDown = 0.5f, BoltLegUp = 0.5f, BoltLegDown = 0.8f;

    /// <summary>What each attack does; <see cref="Rampage"/>: each of its seven hits, three fifths of a stomp.</summary>
    public static readonly (float Blunt, float Cut) Stomp = (70, 7), Sweep = (60, 8), Slam = (110, 10), GroundSweep = (60, 8), Thrash = (70, 7), Charge = (130, 10), Jump = (90, 8), Rampage = (42, 4.2f), Crawl = (45, 4), Lunge = (110, 10);

    /// <summary>The grab: what each part of the body takes when somebody thrown lands, and when he only drops out of the mouth. None of it takes a limb.</summary>
    public static readonly (float Blunt, float Cut) Throw = (30, 2), Drop = (8, 0);

    /// <summary>The grab: the time between two, how long after a big attack, and after it is up with two broken legs, none comes.</summary>
    public const int GrabEvery = 1200, GrabApart = 300;

    /// <summary>
    /// For how long after it got up on two or three legs it looks for somebody to grab before anything else, while those who struck its head still stand there.
    /// Longer costs it its rampage's best moment.
    /// </summary>
    public const int GrabFirst = 150;

    /// <summary>What all its attacks' damage is multiplied by; the player's own setting comes on top.</summary>
    public const float Harm = 1.05f;

    /// <summary>
    /// What its damage is multiplied by with the player's "Fit the damage to my game": in a plain game its attacks would win nearly every fight at 1. The game lets
    /// people at skill 80 take 39 of 100 less from their toughness; the mod Forgiving Toughness, by itself or in another mod, about 46.
    /// </summary>
    public const float Plain = 0.90f, Forgiving = 1, ForgivingFrom = 0.43f;

    public static float Fitted(Meitou.Data.Gameplay.Combat.CombatConstants constants, Action<string> log)
    {
        float less = Meitou.Simulation.Combat.HitResolver.ToughnessResistance(80, constants), by = less >= ForgivingFrom ? Forgiving : Plain;
        log($"damage fitted to this game: {by:0.00}, as toughness 80 takes {less * 100:0} of 100 off a hit ({(by == Plain ? "as in the plain game" : "Forgiving Toughness or the like")})");
        return by;
    }

    /// <summary>The rest between two attacks: at first, after two broken legs, on the ground for good, and after a charge.</summary>
    public const int Rest = 90, AngryRest = 75, GroundRest = 90, ChargeRest = 90;

    /// <summary>On the ground for good: the pause after a pull before the next, and after an attack before a pull; and the time between two lunges.</summary>
    public const int CrawlRest = 60, CrawlAfter = 15, LungeEvery = 600;

    /// <summary>
    /// The one-on-one fight: a leg as if it had 900 health, the head 2600, the chest and the stomach 2900; his damage; and a second and a half after standing up.
    /// </summary>
    public static readonly Alone Alone = new(Leg: 15000 / 900f, Head: 18000 / 2600f, Body: 20000 / 2900f, Harm: 1.28f, Stands: 45);

    /// <summary>What its blood is multiplied by.</summary>
    public const float Blood = 2;

    /// <summary>How long it looks no further for a way to charge when none is free.</summary>
    public const int LookAgain = 300;

    /// <summary>The time between two slams; the first charge of a fight at the earliest, and between two charges, at first and after two broken legs.</summary>
    public const int SlamEvery = 1200, FirstCharge = 600, ChargeEvery = 1200, AngryChargeEvery = 600;

    /// <summary>
    /// Against people who only shoot, as long as nobody has struck it by hand for <see cref="BowsAfter"/>: the first charge at the earliest, the time from the
    /// end of one until it turns to the next (with the turn and the charge itself 12 to 15 seconds from start to start), how long it looks no further when the way is blocked, and the time
    /// between two lunges on the ground.
    /// </summary>
    public const int BowsAfter = 450, BowsFirstCharge = 450, BowsChargeEvery = 30, BowsLookAgain = 90, BowsLungeEvery = 360;

    /// <summary>The jump: how many people must be round it, when in a fight the first may come, and the time between two, at first and after two broken legs.</summary>
    public const int JumpCrowd = 8, FirstJump = 900, JumpEvery = 1800, AngryJumpEvery = 1200;

    /// <summary>The jump: how far from its middle it does all its damage, how far it reaches, and what share it still does there.</summary>
    public const float JumpFull = 150, JumpTo = 240, JumpEdge = 0.4f;

    /// <summary>The rampage: how many people must be within how far, how long after it is up again with two broken legs the first may come, and the time between two.</summary>
    public const int RampageCrowd = 3, FirstRampage = 450, RampageEvery = 2700;
    public const float RampageNear = 300;

    /// <summary>How long after one of its big attacks (slam, charge, jump) neither jump nor rampage comes.</summary>
    public const int Apart = 450;

    /// <summary>How long it stays down after a broken leg, and after the third; and how long after it got up no other leg can break.</summary>
    public const int Down = 450, LongDown = 840, LegsHold = 1800;
}
