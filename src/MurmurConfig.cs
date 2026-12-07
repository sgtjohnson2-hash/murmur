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
        // ---------- Master switches ----------
        /// <summary>Turns all spreading off (hearts sit still). Burning and fighting still work.</summary>
        public bool SpreadEnabled = true;
        /// <summary>New hearts may appear on their own near players every few in-game days.</summary>
        public bool NaturalOutbreaks = true;
        /// <summary>Crawlers may root and become new hearts far from existing ones.</summary>
        public bool CrawlersSeedHearts = true;

        // ---------- Spread ----------
        /// <summary>Seconds (real time) between spread rounds for every loaded heart.</summary>
        public float SpreadIntervalSeconds = 20f;
        /// <summary>Blocks each heart tries to infect per round. Multiply everything with SpreadMultiplier.</summary>
        public int SpreadAttemptsPerRound = 3;
        /// <summary>Global speed knob: 0.5 = half as fast, 2 = twice as fast.</summary>
        public float SpreadMultiplier = 1f;
        /// <summary>Radius of a newborn heart's territory.</summary>
        public int BaseRadius = 8;
        /// <summary>Hard cap on a heart's territory radius. Nothing spreads past this from a heart.</summary>
        public int MaxRadius = 32;
        /// <summary>Infected blocks needed to grow the radius by one block.</summary>
        public int BiomassPerRadius = 60;
        /// <summary>Chance a newly infected surface block also sprouts tendrils on top.</summary>
        public float GrowthChance = 0.35f;
        /// <summary>If false (default), the Murmur never spreads into land claims.</summary>
        public bool SpreadIntoClaims = false;
        /// <summary>Block codes the Murmur can rot. Wildcards allowed. Anything else is left alone,
        /// so player builds (planks, stone, bricks, farmland) are never eaten.</summary>
        public List<string> InfectableBlocks = new() { "game:soil-*", "game:forestfloor-*" };

        // ---------- Hearts ----------
        /// <summary>Hard cap on living hearts in the world. Natural outbreaks and seeding stop at this number.</summary>
        public int MaxHearts = 5;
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
        /// <summary>Pods only birth crawlers when a player is within this many blocks (saves CPU, keeps it fair).</summary>
        public int SpawnOnlyWithPlayerWithin = 128;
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
        public float InfectionPerSecondOnRot = 0.02f;
        /// <summary>Infection added by one hit from a Murmur creature.</summary>
        public float InfectionPerHit = 0.12f;
        /// <summary>Infection lost per second while off the rot.</summary>
        public float InfectionDecayPerSecond = 0.004f;
        /// <summary>Animals and NPCs at full infection turn into Murmur creatures.</summary>
        public bool CreaturesTurn = true;
        /// <summary>Entity codes that never get infected (wildcards). Players are handled separately.</summary>
        public List<string> InfectionImmune = new() { "murmur:*", "game:drifter-*", "game:shiver-*", "game:bowtorn-*", "game:bell*", "game:locust-*", "game:eidolon*", "game:erel*", "game:mechhelper*", "game:boat*", "game:mannequin*", "game:strawdummy*", "game:butterfly-*", "game:fish-*" };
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
    }
}
