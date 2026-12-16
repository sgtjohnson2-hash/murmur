using System.Collections.Generic;

namespace Murmur
{
    /// <summary>
    /// Server config, written to ModConfig/murmur.json on first start. Every number that decides
    /// how dangerous the Murmur is lives here. Defaults aim for "a real threat you can beat with fire",
    /// never "the world is lost".
    /// </summary>
    public class MurmurConfig
    {
        /// <summary>Bumped when defaults change; older files get the new defaults for the changed numbers once.</summary>
        public int ConfigVersion = 0;

        public void Migrate()
        {
            if (ConfigVersion < 2)
            {
                // v0.2 "landscape" defaults
                SpreadIntervalSeconds = 10f; SpreadAttemptsPerRound = 6; BaseRadius = 10; MaxRadius = 48;
                BiomassPerRadius = 40; GrowthChance = 0.5f; MaxHearts = 8;
            }
            if (ConfigVersion < 3)
            {
                // 0.2.1: clouds and pods no longer need a player nearby (the Order fights it with nobody online)
                CloudOnlyWithPlayerWithin = 0; SpawnOnlyWithPlayerWithin = 0;
            }
            if (ConfigVersion < 4)
            {
                // 0.2.2: clouds go with the wind only (Bill)
                CloudSeekRange = 0f;
            }
            if (ConfigVersion < 5)
            {
                // 0.2.3: live test showed it far too fast for a server and rot contact saturating whole villages
                SpreadAttemptsPerRound = 3; InfectionPerSecondOnRot = 0.002f; BlockOpsPerSecond = 20;
                BiomassPerTower = 300; TowerGrowSeconds = 45f; CloudLifetimeSeconds = 120f; CloudRainWashout = 0.5f;
                CarrierThreshold = 0.5f; CarrierShedChance = 0.01f;
            }
            // v6 (0.3.1) only adds new fields; their defaults come from the field initialisers
            if (ConfigVersion < 8)
            {
                // 0.5.0: Bill: all animals can be infected
                InfectionImmune.RemoveAll(c => c == "game:fish-*" || c == "game:butterfly-*");
            }
            if (ConfigVersion < 9)
            {
                // 0.5.1: full server mod set. The blight takes living flesh only: undead, spirits, insects-as-lights, machines
                // and vehicles from the other server mods can't carry it (testkit on all 30 mods).
                foreach (var c in ModdedImmune) if (!InfectionImmune.Contains(c)) InfectionImmune.Add(c);
            }
            ConfigVersion = 9;
        }

        // ---------- Master switches ----------
        /// <summary>Turns all spreading off (hearts sit still). Burning and fighting still work.</summary>
        public bool SpreadEnabled = true;
        /// <summary>New hearts may appear on their own near players every few in-game days.</summary>
        public bool NaturalOutbreaks = true;
        /// <summary>Crawlers may root and become new hearts far from existing ones.</summary>
        public bool CrawlersSeedHearts = true;

        // ---------- Spread ----------
        /// <summary>Seconds (real time) between spread rounds for every loaded heart.</summary>
        public float SpreadIntervalSeconds = 10f;
        /// <summary>Blocks each heart tries to infect per round. Multiply everything with SpreadMultiplier.</summary>
        public int SpreadAttemptsPerRound = 3;
        /// <summary>Global speed knob: 0.5 = half as fast, 2 = twice as fast.</summary>
        public float SpreadMultiplier = 1f;
        /// <summary>Radius of a newborn heart's territory.</summary>
        public int BaseRadius = 10;
        /// <summary>Hard cap on a heart's territory radius. Nothing spreads past this from a heart.</summary>
        public int MaxRadius = 48;
        /// <summary>Infected blocks needed to grow the radius by one block.</summary>
        public int BiomassPerRadius = 40;
        /// <summary>Chance a newly infected surface block also sprouts tendrils on top.</summary>
        public float GrowthChance = 0.5f;
        /// <summary>If false (default), the Murmur never spreads into land claims.</summary>
        public bool SpreadIntoClaims = false;
        /// <summary>Block codes the Murmur can rot. Wildcards allowed. Anything else is left alone,
        /// so player builds (planks, stone, bricks, farmland) are never eaten.</summary>
        public List<string> InfectableBlocks = new() { "game:soil-*", "game:forestfloor-*" };

        // ---------- Hearts ----------
        /// <summary>Hard cap on living hearts in the world. Natural outbreaks and seeding stop at this number.</summary>
        public int MaxHearts = 8;
        /// <summary>No new heart closer than this to an existing one.</summary>
        public int MinHeartSpacing = 96;
        public float HeartMaxHealth = 60f;
        /// <summary>Health a heart regains per real minute while not burning.</summary>
        public float HeartRegenPerMinute = 3f;
        /// <summary>Damage a heart takes per second while fire touches it.</summary>
        public float HeartFireDamagePerSecond = 4f;
        /// <summary>Damage a heart takes when a wave of burning rot reaches it.</summary>
        public float HeartBurnWaveDamage = 15f;
        /// <summary>If false (default), hearts cannot be mined at all. Only fire kills them.</summary>
        public bool HeartBreakableByTools = false;

        // ---------- Orphaned rot ----------
        /// <summary>Chance per random block tick that rot with no living heart in range withers back to bare soil.</summary>
        public float OrphanWitherChance = 0.25f;

        // ---------- Pods and spawning ----------
        /// <summary>Biomass needed per pod. Pods birth crawlers.</summary>
        public int BiomassPerPod = 50;
        public int MaxPodsPerHeart = 3;
        public float PodSpawnIntervalSeconds = 240f;
        public int MaxCrawlersPerHeart = 3;
        /// <summary>Pods only birth crawlers when a player is within this many blocks (0 = always, still capped by MaxCrawlersPerHeart/MaxCreaturesTotal).</summary>
        public int SpawnOnlyWithPlayerWithin = 0;
        /// <summary>Hard cap on Murmur creatures loaded in the world at once.</summary>
        public int MaxCreaturesTotal = 60;

        // ---------- Seeding and outbreaks ----------
        /// <summary>Chance per crawler check (every 30 s) to root into a new heart, when far enough from others.</summary>
        public float CrawlerSeedChance = 0.05f;
        /// <summary>In-game days between natural outbreak rolls.</summary>
        public float OutbreakIntervalDays = 7f;
        public float OutbreakChance = 0.5f;
        public int OutbreakMinDistance = 120;
        public int OutbreakMaxDistance = 260;
        /// <summary>Tell nearby players a direction when an outbreak starts ("a low hum from the north").</summary>
        public bool OutbreakRumor = true;

        // ---------- Infection ----------
        /// <summary>Infection gained per second while standing on rot. 1.0 = fully taken.</summary>
        public float InfectionPerSecondOnRot = 0.002f;
        /// <summary>Infection added by one hit from a Murmur creature.</summary>
        public float InfectionPerHit = 0.12f;
        /// <summary>Infection lost per second while off the rot.</summary>
        public float InfectionDecayPerSecond = 0.004f;
        /// <summary>Animals and NPCs at full infection turn into Murmur creatures.</summary>
        public bool CreaturesTurn = true;
        /// <summary>Entity codes that never get infected (wildcards). Players are handled separately.</summary>
        /// <summary>Non-living or non-flesh entities of the other server mods (added to InfectionImmune; a missing mod's codes just never match).</summary>
        public static readonly string[] ModdedImmune = {
            "fantasycreatures:skeleton*", "fantasycreatures:surface_skeleton*", "fantasycreatures:slime*",
            "primitivesurvival:livingdead*", "primitivesurvival:skullofthedead*", "primitivesurvival:willowisp*",
            "primitivesurvival:fireflies*", "primitivesurvival:bioluminescent*",
            "runelore:risen*", "runelore:*spell*", "runelore:*bolt*", "runelore:*explosion*",
            "orderairships:*", "rustyshell122:*", "riflemod122:*", "forgottenfirearms:*", "carryon:*",
        };
        public List<string> InfectionImmune = new() { "murmur:*", "game:drifter-*", "game:shiver-*", "game:bowtorn-*", "game:bell*", "game:locust-*", "game:eidolon*", "game:erel*", "game:mechhelper*", "game:boat*", "game:mannequin*", "game:strawdummy*" };
        /// <summary>Creatures lighter than this become crawlers when they turn, heavier ones become thralls.</summary>
        public float ThrallMinWeight = 30f;
        /// <summary>Players: above this infection they take slow damage.</summary>
        public float PlayerSicknessThreshold = 0.6f;
        public float PlayerSicknessDamage = 0.5f;
        /// <summary>A player who dies with infection above this rises as a thrall (no items taken, just a husk).</summary>
        public float PlayerRiseThreshold = 0.5f;
        public bool PlayersRiseAsThralls = true;

        // ---------- Fire ----------
        /// <summary>Damage multiplier Murmur creatures take from fire.</summary>
        public float FireDamageMultiplier = 3f;
        /// <summary>Damage multiplier Murmur creatures take from everything else.</summary>
        public float NonFireDamageMultiplier = 0.8f;
        /// <summary>Hitting a Murmur creature with one of these held items sets it alight.</summary>
        public List<string> IgnitingHeldItems = new() { "game:torch-*-lit-*" };
        /// <summary>Neighbouring blocks that set rot alight. Burning block entities always count.</summary>
        public List<string> IgnitionBlocks = new() { "game:fire", "game:torch-*-lit-*", "game:lava-*", "game:torchholder-*-filled-*" };
        /// <summary>Chance burning rot lights each touching rot block. High = it goes up like dry straw.</summary>
        public float BurnSpreadChance = 0.85f;
        public int BurnSpreadDelayMs = 700;
        /// <summary>Most rot blocks a single ignition can burn. Big colonies need more than one torch.</summary>
        public int MaxBurnPerIgnition = 3000;
        /// <summary>Chance a burnt rot block shows a short real flame above it.</summary>
        public float FlameVisualChance = 0.4f;
        /// <summary>Burn rot even if the world has fire spread turned off. The burn only travels through rot.</summary>
        public bool BurnIgnoresFireSpreadSetting = true;
        /// <summary>A creature killed by something other than fire may burst into a crawler.</summary>
        public float NonFireDeathCrawlerChance = 0.35f;

        // ---------- Server cost (v0.2) ----------
        /// <summary>Hard cap on Murmur block changes per second across the whole world (spread, trees, towers,
        /// spores). The burn wave from fire is separate. Lower this on a weak CPU.</summary>
        public int BlockOpsPerSecond = 20;
        /// <summary>Only hearts in loaded chunks do anything. Additionally, skip hearts with no player within this
        /// many blocks (0 = simulate every loaded heart).</summary>
        public int SimulateOnlyWithPlayerWithin = 0;

        // ---------- Trees (v0.2) ----------
        public bool TreesTurn = true;
        /// <summary>Grown (not player-placed) logs and leaves the rot can take.</summary>
        public List<string> TreeLogBlocks = new() { "game:log-grown-*", "game:log-resin-*", "game:log-resinharvested-*", "game:logsection-grown-*" };
        public List<string> TreeLeafBlocks = new() { "game:leaves-grown*", "game:leavesbranchy-grown*", "game:leavesnarrow-grown*" };
        /// <summary>Most blocks one infected tree spreads through (canopies touching other trees carry it on).</summary>
        public int MaxBlocksPerTree = 400;

        // ---------- Spore towers (v0.2) ----------
        public bool TowersEnabled = true;
        /// <summary>Biomass needed per tower.</summary>
        public int BiomassPerTower = 300;
        public int MaxTowersPerHeart = 2;
        public int TowerMinHeight = 14;
        public int TowerMaxHeight = 26;
        /// <summary>Seconds between new layers of a growing tower.</summary>
        public float TowerGrowSeconds = 45f;
        /// <summary>Each finished, living tower widens its heart's territory by this much.</summary>
        public int TowerRadiusBonus = 16;
        /// <summary>Hard cap on territory radius including tower bonus.</summary>
        public int MaxTerritoryRadius = 96;

        // ---------- Spore clouds (v0.2) ----------
        public bool SporeCloudsEnabled = true;
        public float CloudIntervalSeconds = 90f;
        /// <summary>Clouds are only released when a player is within this many blocks of the tower.</summary>
        public int CloudOnlyWithPlayerWithin = 0;
        /// <summary>Clouds drift toward living creatures within this range. 0 (default) = clouds go with the wind only.</summary>
        public float CloudSeekRange = 0f;
        /// <summary>Blocks per second a cloud moves toward its prey, on top of the wind.</summary>
        public float CloudSeekSpeed = 1.2f;
        public int MaxClouds = 12;
        public float CloudLifetimeSeconds = 120f;
        public float CloudRadius = 4f;
        /// <summary>Drift speed in blocks per second per unit of wind.</summary>
        public float CloudWindSpeed = 2.5f;
        public float InfectionPerSecondInCloud = 0.03f;
        /// <summary>Chance per 5 s that a cloud inside a colony's territory rots the ground under it.</summary>
        public float CloudGroundSeedChance = 0.5f;
        /// <summary>Chance per 5 s that a cloud outside every territory plants a new heart (caps and spacing apply).</summary>
        public float CloudHeartSeedChance = 0.005f;
        /// <summary>Rain above this precipitation washes clouds out. 0 disables.</summary>
        public float CloudRainWashout = 0.5f;

        // ---------- Carriers (v0.2) ----------
        /// <summary>Entities at or above this infection carry spores.</summary>
        public float CarrierThreshold = 0.5f;
        /// <summary>Infection per second given to others within 2.5 blocks of a carrier.</summary>
        public float CarrierContagionPerSecond = 0.004f;
        /// <summary>Chance per 2 s a carrier rots the ground under it (only inside a colony's territory).</summary>
        public float CarrierShedChance = 0.01f;
        /// <summary>Chance per 2 s a carrier outside every territory plants a new heart (caps and spacing apply).</summary>
        public float CarrierHeartSeedChance = 0.002f;

        // ---------- Heart births (0.3) ----------
        /// <summary>Real minutes between any two hearts born on their own (spores, crawlers, outbreaks, the mind). Admin seeding ignores it.</summary>
        public float MinMinutesBetweenHeartBirths = 20f;

        // ---------- The hive mind (0.3) ----------
        public bool MindEnabled = true;
        /// <summary>Seconds between the mind's strategic thinks (stretched automatically when the server is loaded).</summary>
        public float MindThinkSeconds = 10f;
        /// <summary>How far from its nearest heart the mind will send a raid.</summary>
        public int RaidRange = 160;
        /// <summary>People within 48 blocks of each other count as one settlement when there are at least this many (players always count).</summary>
        public int MinSettlementSouls = 3;
        public int MaxRaidParty = 12;
        /// <summary>Hearts the mind plants on purpose stay at least this far from the settlement they are aimed at.</summary>
        public int SeedStandoff = 48;
        /// <summary>Towers hold their clouds until the wind blows toward a settlement (or they have waited two intervals).</summary>
        public bool CloudsWaitForWind = true;
        public float CloudWindAimDegrees = 35f;
        /// <summary>Entity codes the mind treats as people (settlements, raids, voice). Globs on the full code.</summary>
        // ---- 0.3.1: the hidden heart (Bill: "stay hidden, lay in waiting, spread as much as possible before it attacks") ----
        /// <summary>The prime heart (the mind's seat) burrows underground, and the mind lurks before it rises.</summary>
        public bool HiddenHeartEnabled = true;
        /// <summary>Minutes between each one-block step the prime heart sinks.</summary>
        public float BurrowMinutes = 3f;
        /// <summary>How deep (blocks below its starting spot) the prime heart sinks. Surface fire reaches 2 blocks.</summary>
        public int PrimeBurrowDepth = 4;
        /// <summary>Lurk ends (the mind rises and raids) once all hearts together hold this much biomass...</summary>
        public int RiseBiomass = 2000;
        /// <summary>...or once it has this many hearts...</summary>
        public int RiseHearts = 4;
        /// <summary>...or when someone stands this close (horizontally, blocks) over the buried prime heart.</summary>
        public int PrimeThreatRange = 6;
        /// <summary>While lurking, new hearts (crawler seeds and outbreaks) only take root this far from any people.</summary>
        public int LurkSettlementDistance = 150;
        /// <summary>Once risen, it stays risen at least this long before it may go back into hiding.</summary>
        public float MinRiseMinutes = 20f;

        // ---- 0.4.0: blighted dragons ----
        /// <summary>Dragons (other mods' creatures) can be infected and become blighted spore-plasma beasts.</summary>
        public bool DragonsEnabled = true;
        public List<string> DragonCodes = new() { "fantasycreatures:dragon*", "fantasycreatures:*dragon*", "fantasycreatures:wyvern*" };
        /// <summary>Dragons take infection this much slower than other creatures.</summary>
        public float DragonInfectionScale = 0.35f;
        public float PlasmaCooldownSeconds = 6f;
        public float PlasmaRange = 28f;
        /// <summary>Blocks per second.</summary>
        public float PlasmaSpeed = 16f;
        public float PlasmaDamage = 4f;
        public float PlasmaInfection = 0.2f;
        public float PlasmaBurstRadius = 3f;
        /// <summary>Ground blocks a burst tries to rot (outside colonies this rot withers again unless claimed).</summary>
        public int PlasmaRotBlocks = 4;
        public float PlasmaHeartSeedChance = 0.01f;
        public float BlightedFireDamageMultiplier = 2f;
        public int BlightedDeathClouds = 2;
        public float BlightedDeathHeartChance = 0.5f;

        // ---- 0.5.0: infested creatures keep their own bodies ----
        /// <summary>A fully taken creature stays in its own body with blight growing on it (false: old thrall/crawler swap).</summary>
        public bool InfestKeepsBody = true;
        public float InfestedHuntRange = 16f;
        /// <summary>Bite damage is 1 + hitbox width x height x 2.5 (1..7), times this.</summary>
        public float InfestedDamageScale = 1f;
        public float InfestedBiteInfection = 0.08f;

        public List<string> PeopleCodes = new() { "game:player", "holyorder:*", "game:trader-*", "game:villager-*", "*:ork-*", "*goblin*", "wyrmbond:*" };

        // ---------- The voice (0.3) ----------
        public bool VoiceEnabled = true;
        /// <summary>Players hear the Murmur at this infection or more, inside a spore cloud, or within VoiceHeartRange of a heart.</summary>
        public float VoiceMinInfection = 0.1f;
        public float VoiceHeartRange = 24f;
        /// <summary>Seconds between lines to one player: VoiceMaxSeconds when barely touched, VoiceMinSeconds when nearly taken.</summary>
        public float VoiceMinSeconds = 45f;
        public float VoiceMaxSeconds = 240f;
        /// <summary>How long a "yes" lasts: carry the Murmur and its creatures do you no harm.</summary>
        public float WillingMinutes = 20f;
        /// <summary>How long a "yes" to sparing a settlement lasts, unless you burn it again.</summary>
        public float TruceMinutes = 30f;
        public string VoiceColor = "#b48ad6";
    }
}
