using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.API.Util;
using Vintagestory.GameContent;

namespace Murmur
{
    /// <summary>One colony. Saved with the world.</summary>
    public class HeartData
    {
        public int X, Y, Z;
        public float Hp;
        public int Biomass;
        public List<int[]> Pods = new();
        public List<TowerData> Towers = new();
        /// <summary>The mind's seat. Burrows underground and is the last to be risked.</summary>
        public bool Prime;
        /// <summary>Blocks the heart has sunk below where it was born. The surface sits at Y + Depth.</summary>
        public int Depth;
        [JsonIgnore] public long NextBurrowMs;
        [JsonIgnore] public long BurningUntilMs;
        [JsonIgnore] public long NextCloudMs;
        [JsonIgnore] public float SpreadCarry;
        [JsonIgnore] public string LastBurner;
        [JsonIgnore] public double BiasX, BiasZ;
        [JsonIgnore] public List<BlockPos> Frontier = new();
        [JsonIgnore] public long NextSpawnMs;
        [JsonIgnore] public BlockPos Pos => new BlockPos(X, Y, Z);
        /// <summary>Where the heart was born (on top of the ground). Same as Pos unless it burrowed.</summary>
        [JsonIgnore] public BlockPos SurfacePos => new BlockPos(X, Y + Depth, Z);
        [JsonIgnore] public string Key => X + "," + Y + "," + Z;
    }

    /// <summary>A spore tower. X,Y,Z is the lowest layer's centre (one above the rot).</summary>
    public class TowerData
    {
        public int X, Y, Z;
        public int Height;
        public int Target;
        [JsonIgnore] public long NextGrowMs;
        [JsonIgnore] public long NextCloudMs;
        [JsonIgnore] public bool Complete => Height >= Target;
        [JsonIgnore] public BlockPos Top => new BlockPos(X, Y + Target - 1, Z);
    }

    class SaveState
    {
        public List<HeartData> Hearts = new();
        public double NextOutbreakDays = -1;
        public MindState Mind = new MindState();
    }

    /// <summary>
    /// The Murmur. Server side: hearts, spread, infection, burning, spawning, outbreaks.
    /// Other mods (the Holy Order) can use the public "threat API" section at the bottom.
    /// </summary>
    public partial class MurmurSystem : ModSystem
    {
        public static MurmurSystem Instance { get; private set; }
        public const string Domain = "murmur";
        public const string InfectionAttr = "murmur:infection";

        public MurmurConfig Config { get; private set; } = new MurmurConfig();

        ICoreServerAPI sapi;
        readonly Dictionary<string, HeartData> hearts = new();
        double nextOutbreakDays = -1;
        readonly Random rand = new Random();

        // block id maps, built after assets load
        readonly Dictionary<int, int> infectToRot = new();   // vanilla block -> rot block
        readonly Dictionary<int, int> rotToRestore = new();  // rot block -> scorched vanilla block
        readonly HashSet<int> murmurBlockIds = new();
        readonly Dictionary<int, bool> ignitionCache = new();
        readonly Dictionary<int, int> witherTo = new();      // any murmur block -> what it withers into (default air)
        int tendrilsId, podId, heartId, fireId, spireId, capId, rotLeavesId;
        int opsLeft; // block-change budget, refilled every second

        // burning
        readonly PriorityQueue<(BlockPos pos, int wave), long> burnQueue = new();
        readonly HashSet<BlockPos> burnQueued = new();
        readonly Dictionary<int, int> waveBudget = new();
        readonly Dictionary<int, string> waveStarter = new();
        int nextWave = 1;

        // infection
        readonly HashSet<long> infected = new();
        long lastNearHeartInfectMs;

        static readonly BlockFacing[] Horizontals = BlockFacing.HORIZONTALS;

        public override bool ShouldLoad(EnumAppSide forSide) => true;

        public override void Start(ICoreAPI api)
        {
            api.RegisterBlockClass("Murmur.BlockRot", typeof(BlockRot));
            api.RegisterBlockClass("Murmur.BlockRotHeart", typeof(BlockRotHeart));
            api.RegisterEntity("Murmur.EntityMurmur", typeof(EntityMurmur));
            api.RegisterEntity("Murmur.EntitySporeCloud", typeof(EntitySporeCloud));
            api.RegisterEntity("Murmur.EntitySporePlasma", typeof(EntitySporePlasma));
            AiTaskRegistry.Register<AiTaskMurmurMarch>("murmurmarch");
            AiTaskRegistry.Register<AiTaskMurmurHunt>("murmurhunt");
        }

        // =====================================================================
        //  Startup
        // =====================================================================
        public override void StartServerSide(ICoreServerAPI api)
        {
            sapi = api;
            Instance = this;
            try
            {
                Config = api.LoadModConfig<MurmurConfig>("murmur.json") ?? new MurmurConfig();
            }
            catch (Exception e)
            {
                api.Logger.Error("[murmur] murmur.json is broken, using defaults: " + e.Message);
                Config = new MurmurConfig();
            }
            Config.Migrate();
            api.StoreModConfig(Config, "murmur.json");

            api.Event.SaveGameLoaded += OnLoad;
            api.Event.GameWorldSave += OnSave;
            api.Event.OnEntityDeath += OnEntityDeath;
            api.Event.PlayerRespawn += p => p.Entity?.WatchedAttributes.RemoveAttribute(InfectionAttr);

            api.Event.RegisterGameTickListener(SpreadTick, 1000);
            api.Event.RegisterGameTickListener(HeartTick, 1000);
            api.Event.RegisterGameTickListener(InfectionTick, 2000);
            api.Event.RegisterGameTickListener(BurnTick, 200);
            api.Event.RegisterGameTickListener(OutbreakTick, 60000);
            api.Event.RegisterGameTickListener(MindTick, 1000);
            StartVoice(api);
            StartDragons();

            Commands.Register(api, this);
        }

        public override void StartClientSide(Vintagestory.API.Client.ICoreClientAPI api)
        {
            ClientFx.Start(api);
            Growths.Start(api);
        }

        public override void AssetsFinalize(ICoreAPI api)
        {
            if (api.Side != EnumAppSide.Server) return;
            var world = api.World;
            tendrilsId = world.GetBlock(new AssetLocation(Domain, "rottendrils"))?.Id ?? 0;
            podId = world.GetBlock(new AssetLocation(Domain, "rotpod"))?.Id ?? 0;
            heartId = world.GetBlock(new AssetLocation(Domain, "rotheart"))?.Id ?? 0;
            fireId = world.GetBlock(new AssetLocation("game", "fire"))?.Id ?? 0;
            spireId = world.GetBlock(new AssetLocation(Domain, "rotspire"))?.Id ?? 0;
            capId = world.GetBlock(new AssetLocation(Domain, "rotspirecap"))?.Id ?? 0;
            rotLeavesId = world.GetBlock(new AssetLocation(Domain, "rotleaves"))?.Id ?? 0;
            MapTrees(world);

            var patterns = Config.InfectableBlocks.Select(s => new AssetLocation(s)).ToArray();
            foreach (var block in world.Blocks)
            {
                if (block?.Code == null) continue;
                if (block.Code.Domain == Domain) { murmurBlockIds.Add(block.Id); continue; }
                if (!patterns.Any(p => WildcardUtil.Match(p, block.Code))) continue;
                string fert = block.Variant?["fertility"];
                string rotCode = fert != null ? "rot-" + fert : (block.Code.Path.StartsWith("forestfloor") ? "rot-forest" : "rot-low");
                var rot = world.GetBlock(new AssetLocation(Domain, rotCode)) ?? world.GetBlock(new AssetLocation(Domain, "rot-low"));
                if (rot != null) infectToRot[block.Id] = rot.Id;
            }
            foreach (string fert in new[] { "verylow", "low", "medium", "compost", "high", "forest" })
            {
                var rot = world.GetBlock(new AssetLocation(Domain, "rot-" + fert));
                var back = world.GetBlock(new AssetLocation("game", "soil-" + (fert == "forest" ? "low" : fert) + "-none"));
                if (rot != null && back != null) { rotToRestore[rot.Id] = back.Id; witherTo[rot.Id] = back.Id; }
            }
            if (Config.HeartBreakableByTools && heartId != 0)
            {
                var hb = world.GetBlock(heartId);
                hb.RequiredMiningTier = 2;
                hb.Resistance = 12;
            }
            api.Logger.Notification($"[murmur] {infectToRot.Count} infectable block types, {murmurBlockIds.Count} Murmur blocks.");
        }

        void OnLoad()
        {
            try
            {
                byte[] data = sapi.WorldManager.SaveGame.GetData("murmur:state");
                if (data != null)
                {
                    var st = JsonConvert.DeserializeObject<SaveState>(Encoding.UTF8.GetString(data));
                    hearts.Clear();
                    foreach (var h in st.Hearts) hearts[h.Key] = h;
                    nextOutbreakDays = st.NextOutbreakDays;
                    mind = st.Mind ?? new MindState();
                }
            }
            catch (Exception e) { sapi.Logger.Error("[murmur] could not load state: " + e.Message); }
            if (nextOutbreakDays < 0) nextOutbreakDays = sapi.World.Calendar.TotalDays + Config.OutbreakIntervalDays;
        }

        void OnSave()
        {
            var st = new SaveState { Hearts = hearts.Values.ToList(), NextOutbreakDays = nextOutbreakDays, Mind = mind };
            sapi.WorldManager.SaveGame.StoreData("murmur:state", Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(st)));
        }

        // =====================================================================
        //  Block helpers
        // =====================================================================
        IBlockAccessor BA => sapi.World.BlockAccessor;
        long Now => sapi.World.ElapsedMilliseconds;

        bool Loaded(BlockPos pos) => BA.GetChunkAtBlockPos(pos) != null;

        public bool IsMurmurBlockId(int id) => murmurBlockIds.Contains(id);
        bool IsRotGround(int id) => rotToRestore.ContainsKey(id);

        bool IsOpenAbove(BlockPos pos)
        {
            var above = BA.GetBlock(pos.UpCopy());
            if (above.Id == 0) return true;
            if (above.Id == tendrilsId || above.Id == podId || above.Id == heartId) return true;
            if (above.IsLiquid()) return false;
            return above.Replaceable >= 5000 && above.BlockMaterial == EnumBlockMaterial.Plant;
        }

        bool ClaimBlocked(BlockPos pos)
        {
            if (Config.SpreadIntoClaims) return false;
            var claims = sapi.World.Claims.Get(pos);
            return claims != null && claims.Length > 0;
        }

        int Radius(HeartData h)
        {
            int r = Math.Min(Config.MaxRadius, Config.BaseRadius + h.Biomass / Math.Max(1, Config.BiomassPerRadius));
            int live = 0;
            foreach (var t in h.Towers) if (t.Complete) live++;
            return Math.Min(Math.Max(Config.MaxRadius, Config.MaxTerritoryRadius), r + live * Config.TowerRadiusBonus);
        }

        bool TryUseOp()
        {
            if (opsLeft <= 0) return false;
            opsLeft--;
            return true;
        }

        /// <summary>The heart whose territory covers pos, or null.</summary>
        public HeartData TerritoryOwner(BlockPos pos)
        {
            foreach (var h in hearts.Values)
            {
                int r = Radius(h);
                long dx = pos.X - h.X, dz = pos.Z - h.Z;
                if (dx * dx + dz * dz <= (long)r * r && Math.Abs(pos.Y - h.Y) <= 48) return h;
            }
            return null;
        }

        /// <summary>Turn a vanilla surface block into rot. Returns false if it could not.</summary>
        bool Infect(BlockPos pos)
        {
            int id = BA.GetBlock(pos).Id;
            if (!infectToRot.TryGetValue(id, out int rotId)) return false;
            if (!IsOpenAbove(pos) || ClaimBlocked(pos)) return false;
            BA.SetBlock(rotId, pos);
            var up = pos.UpCopy();
            var above = BA.GetBlock(up);
            if (above.Id != 0 && above.Id != tendrilsId && above.Id != podId && above.Id != heartId)
            {
                BA.SetBlock(rand.NextDouble() < Config.GrowthChance * 2 ? tendrilsId : 0, up);
            }
            else if (above.Id == 0 && rand.NextDouble() < Config.GrowthChance)
            {
                BA.SetBlock(tendrilsId, up);
            }
            BA.MarkBlockDirty(pos);
            if (Config.TreesTurn) CheckTreesNear(pos);
            return true;
        }

        /// <summary>Find the surface step from pos one block sideways (same level, one up, one down).</summary>
        BlockPos Step(BlockPos from, BlockFacing face, out bool isRot)
        {
            isRot = false;
            foreach (int dy in new[] { 0, 1, -1 })
            {
                var p = new BlockPos(from.X + face.Normali.X, from.Y + dy, from.Z + face.Normali.Z, from.dimension);
                int id = BA.GetBlock(p).Id;
                if (IsRotGround(id)) { isRot = true; return p; }
                if (infectToRot.ContainsKey(id) && IsOpenAbove(p)) return p;
            }
            return null;
        }

        /// <summary>Random walk over connected rot from the heart; returns a frontier block next to the rot, or a rot block if wantRot.</summary>
        BlockPos Walk(HeartData h, bool wantRot)
        {
            var pos = h.Depth > 0 ? WalkStart(h) : h.Pos.DownCopy();
            if (pos == null) return null;
            if (!IsRotGround(BA.GetBlock(pos).Id)) return wantRot ? null : pos;
            int r = Radius(h);
            int steps = 8 + rand.Next(r * 3 + 1);
            BlockPos lastRot = pos;
            for (int i = 0; i < steps; i++)
            {
                var face = Horizontals[rand.Next(4)];
                var next = Step(pos, face, out bool isRot);
                if (next == null) continue;
                if (Math.Abs(next.X - h.X) > r || Math.Abs(next.Z - h.Z) > r) continue;
                if ((next.X - h.X) * (next.X - h.X) + (next.Z - h.Z) * (next.Z - h.Z) > r * r) continue;
                if (isRot) { pos = next; lastRot = next; continue; }
                if (!wantRot) return next;
            }
            return wantRot ? lastRot : null;
        }

        // =====================================================================
        //  Heart lifecycle
        // =====================================================================
        public IReadOnlyCollection<HeartData> Hearts => hearts.Values;

        public void RegisterHeart(BlockPos pos)
        {
            string key = pos.X + "," + pos.Y + "," + pos.Z;
            if (hearts.ContainsKey(key)) return;
            hearts[key] = new HeartData { X = pos.X, Y = pos.Y, Z = pos.Z, Hp = Config.HeartMaxHealth, NextSpawnMs = Now + 60000 };
        }

        public void OnHeartBlockRemoved(BlockPos pos)
        {
            string key = pos.X + "," + pos.Y + "," + pos.Z;
            if (hearts.ContainsKey(key) && BA.GetBlock(pos).Id != heartId) hearts.Remove(key);
        }

        /// <summary>Make a new colony with its heart on top of ground. Checks all caps.</summary>
        public bool TryCreateHeart(BlockPos ground, bool ignoreCaps, out string why, string cause = "spores")
        {
            why = null;
            if (!ignoreCaps)
            {
                if (!BirthAllowed()) { why = "a heart was born too recently"; return false; }
                if (hearts.Count >= Config.MaxHearts) { why = "heart cap reached"; return false; }
                if (NearestHeart(ground.ToVec3d(), out double d) != null && d < Config.MinHeartSpacing) { why = "too close to another heart"; return false; }
            }
            if (!Loaded(ground)) { why = "chunk not loaded"; return false; }
            if (!infectToRot.ContainsKey(BA.GetBlock(ground).Id) && !IsRotGround(BA.GetBlock(ground).Id)) { why = "ground is not soil"; return false; }
            if (!IsOpenAbove(ground)) { why = "no room above"; return false; }
            if (!ignoreCaps && ClaimBlocked(ground)) { why = "land claim"; return false; }
            if (!IsRotGround(BA.GetBlock(ground).Id)) Infect(ground);
            var hp = ground.UpCopy();
            BA.SetBlock(heartId, hp);
            RegisterHeart(hp);
            // a small starting patch
            for (int i = 0; i < 6; i++) { var f = Walk(hearts[hp.X + "," + hp.Y + "," + hp.Z], false); if (f != null) Infect(f); }
            if (!ignoreCaps) lastBirthMs = Now;
            sapi.Logger.Notification($"[murmur] new heart at {hp} ({(ignoreCaps ? "admin" : cause)})");
            return true;
        }

        public void KillHeart(HeartData h, string cause)
        {
            if (hearts.ContainsKey(h.Key)) OnHeartLost(h);
            hearts.Remove(h.Key);
            var pos = h.Pos;
            if (Loaded(pos))
            {
                if (BA.GetBlock(pos).Id == heartId) BA.SetBlock(0, pos);
                PlaceFlame(pos, null);
                sapi.World.PlaySoundAt(new AssetLocation("game", "sounds/effect/extinguish"), pos.X + 0.5, pos.Y + 0.5, pos.Z + 0.5, null, false, 32, 1f);
            }
            foreach (var p in sapi.World.AllOnlinePlayers.OfType<IServerPlayer>())
            {
                if (p.Entity != null && p.Entity.ServerPos.DistanceTo(pos.ToVec3d()) < 80)
                    p.SendMessage(GlobalConstants.GeneralChatGroup, Lang.Get("murmur:heart-died"), EnumChatType.Notification);
            }
            sapi.Logger.Notification($"[murmur] heart at {pos} died ({cause})");
        }

        void DamageHeart(HeartData h, float dmg, string cause)
        {
            h.Hp -= dmg;
            h.BurningUntilMs = Math.Max(h.BurningUntilMs, Now + 3000);
            if (h.Hp <= 0) KillHeart(h, cause);
        }

        // =====================================================================
        //  Ticks
        // =====================================================================
        void SpreadTick(float dt)
        {
            BeginWork();
            try { SpreadTickInner(); }
            finally { EndWork(); ReportLoad(); }
        }

        void SpreadTickInner()
        {
            opsLeft = (int)Math.Max(1, Config.BlockOpsPerSecond * Math.Max(0.2, LoadFactor));
            ProcessTrees();      // trees already started finish first
            if (Config.TowersEnabled) GrowTowers();
            if (!Config.SpreadEnabled) return;
            var list = hearts.Values.ToList();
            // rotate the start so a low budget is shared fairly between hearts
            int start = list.Count == 0 ? 0 : rand.Next(list.Count);
            float perSecond = Config.SpreadAttemptsPerRound * Config.SpreadMultiplier / Math.Max(1f, Config.SpreadIntervalSeconds);
            for (int k = 0; k < list.Count; k++)
            {
                var h = list[(start + k) % list.Count];
                if (!Loaded(h.Pos)) continue;
                if (BA.GetBlock(h.Pos).Id != heartId) { hearts.Remove(h.Key); continue; }
                if (Now < h.BurningUntilMs) continue; // a burning heart does not grow
                if (Config.SimulateOnlyWithPlayerWithin > 0 && !PlayerWithin(h.Pos.ToVec3d(), Config.SimulateOnlyWithPlayerWithin)) continue;
                h.SpreadCarry += perSecond;
                int n = (int)h.SpreadCarry;
                h.SpreadCarry -= n;
                for (int i = 0; i < n && opsLeft > 0; i++)
                {
                    var f = PickSpreadTarget(h);
                    if (f != null && TryUseOp() && Infect(f))
                    {
                        h.Biomass++;
                        if (h.Frontier.Count < 64) h.Frontier.Add(f); else h.Frontier[rand.Next(64)] = f;
                    }
                }
                TryGrowPod(h);
                if (Config.TowersEnabled) TryStartTower(h);
            }
        }

        /// <summary>Cheap spread: try the neighbours of a recently infected block before doing a long walk.</summary>
        BlockPos FrontierStep(HeartData h)
        {
            int r = Radius(h);
            for (int tries = 0; tries < 3 && h.Frontier.Count > 0; tries++)
            {
                int idx = rand.Next(h.Frontier.Count);
                var f = h.Frontier[idx];
                if (!IsRotGround(BA.GetBlock(f).Id)) { h.Frontier.RemoveAt(idx); continue; }
                int o = rand.Next(4);
                for (int d = 0; d < 4; d++)
                {
                    var next = Step(f, Horizontals[(o + d) % 4], out bool isRot);
                    if (next == null || isRot) continue;
                    long dx = next.X - h.X, dz = next.Z - h.Z;
                    if (dx * dx + dz * dz > (long)r * r) continue;
                    return next;
                }
                h.Frontier.RemoveAt(idx); // no open edge here any more
            }
            return null;
        }

        bool PlayerWithin(Vec3d pos, double range)
        {
            foreach (var p in sapi.World.AllOnlinePlayers)
                if (p.Entity != null && p.Entity.ServerPos.Dimension == 0 && p.Entity.ServerPos.DistanceTo(pos) < range) return true;
            return false;
        }

        void TryGrowPod(HeartData h)
        {
            h.Pods.RemoveAll(p => { var bp = new BlockPos(p[0], p[1], p[2]); return Loaded(bp) && BA.GetBlock(bp).Id != podId; });
            if (h.Pods.Count >= Config.MaxPodsPerHeart) return;
            if (h.Biomass < (h.Pods.Count + 1) * Config.BiomassPerPod) return;
            var rot = Walk(h, true);
            if (rot == null) return;
            var up = rot.UpCopy();
            int aboveId = BA.GetBlock(up).Id;
            if (aboveId != 0 && aboveId != tendrilsId) return;
            if (up.X == h.X && up.Z == h.Z) return;
            BA.SetBlock(podId, up);
            h.Pods.Add(new[] { up.X, up.Y, up.Z });
        }

        void HeartTick(float dt)
        {
            BeginWork();
            try { HeartTickInner(dt); }
            finally { EndWork(); }
        }

        void HeartTickInner(float dt)
        {
            long now = Now;
            foreach (var h in hearts.Values.ToList())
            {
                var pos = h.Pos;
                if (!Loaded(pos)) continue;
                // fire touching the heart
                bool fire = now < h.BurningUntilMs;
                for (int dx = -1; dx <= 1 && !fire; dx++)
                    for (int dy = -1; dy <= 2 && !fire; dy++)
                        for (int dz = -1; dz <= 1 && !fire; dz++)
                        {
                            if (dx == 0 && dy == 0 && dz == 0) continue;
                            if (IsIgnitionSource(new BlockPos(pos.X + dx, pos.Y + dy, pos.Z + dz, pos.dimension))) fire = true;
                        }
                if (fire)
                {
                    DamageHeart(h, Config.HeartFireDamagePerSecond * dt, "fire");
                    if (!hearts.ContainsKey(h.Key)) continue;
                    if (rand.NextDouble() < 0.3) sapi.World.PlaySoundAt(new AssetLocation("game", "sounds/effect/extinguish"), pos.X + 0.5, pos.Y + 0.5, pos.Z + 0.5, null, true, 24, 0.6f);
                }
                else
                {
                    h.Hp = Math.Min(Config.HeartMaxHealth, h.Hp + Config.HeartRegenPerMinute * dt / 60f);
                }

                if (Config.SporeCloudsEnabled) TryReleaseClouds(h, now);

                if (now >= h.NextSpawnMs)
                {
                    h.NextSpawnMs = now + (long)(Config.PodSpawnIntervalSeconds * 1000);
                    SpawnFromPods(h);
                }
            }

            if (now - lastNearHeartInfectMs >= 2000)
            {
                lastNearHeartInfectMs = now;
                InfectNearHearts(2f);
                ScanForFireNearRot();
            }
        }

        /// <summary>
        /// Fire placed with SetBlock (firestarter on a nearby block, vanilla fire spreading) does not always
        /// notify the rot next to it. So every 2 s look at the burning block entities inside each colony
        /// and light any rot touching them. Cheap: only block entities are scanned, not blocks.
        /// </summary>
        void ScanForFireNearRot()
        {
            const int cs = GlobalConstants.ChunkSize;
            var seen = new HashSet<long>();
            foreach (var h in hearts.Values.ToList())
            {
                if (!Loaded(h.Pos)) continue;
                int r = Radius(h) + 2;
                for (int cx = (h.X - r) / cs; cx <= (h.X + r) / cs; cx++)
                    for (int cz = (h.Z - r) / cs; cz <= (h.Z + r) / cs; cz++)
                        for (int cy = Math.Max(0, (h.Y - 16) / cs); cy <= (h.Y + 32) / cs; cy++)
                        {
                            long key = ((long)cx << 40) ^ ((long)cy << 20) ^ cz;
                            if (!seen.Add(key)) continue;
                            var chunk = BA.GetChunk(cx, cy, cz);
                            if (chunk?.BlockEntities == null || chunk.BlockEntities.Count == 0) continue;
                            foreach (var be in chunk.BlockEntities.Values.ToList())
                            {
                                var burning = be?.GetBehavior<BEBehaviorBurning>();
                                if (burning == null || !burning.IsBurning) continue;
                                foreach (var face in BlockFacing.ALLFACES)
                                {
                                    var n = be.Pos.AddCopy(face);
                                    int id = BA.GetBlock(n).Id;
                                    if (murmurBlockIds.Contains(id)) Ignite(n, null);
                                }
                            }
                        }
            }
        }

        void SpawnFromPods(HeartData h)
        {
            if (h.Pods.Count == 0) return;
            var center = h.Pos.ToVec3d();
            if (Config.SpawnOnlyWithPlayerWithin > 0 && !PlayerWithin(center, Config.SpawnOnlyWithPlayerWithin)) return;
            int total = 0, mine = 0;
            foreach (var e in sapi.World.LoadedEntities.Values)
            {
                if (!(e is EntityMurmur) || !e.Alive) continue;
                total++;
                if (e.WatchedAttributes.GetString(EntityMurmur.HeartKeyAttr) == h.Key) mine++;
            }
            foreach (var p in h.Pods)
            {
                if (mine >= Config.MaxCrawlersPerHeart || total >= Config.MaxCreaturesTotal) return;
                var bp = new BlockPos(p[0], p[1], p[2]);
                if (!Loaded(bp) || BA.GetBlock(bp).Id != podId) continue;
                if (SpawnCreature("crawler", new Vec3d(bp.X + 0.5, bp.Y, bp.Z + 0.5), h.Key) != null) { mine++; total++; }
            }
        }

        void OutbreakTick(float dt)
        {
            if (!Config.NaturalOutbreaks) return;
            double days = sapi.World.Calendar.TotalDays;
            if (nextOutbreakDays < 0) nextOutbreakDays = days + Config.OutbreakIntervalDays;
            if (days < nextOutbreakDays) return;
            nextOutbreakDays = days + Config.OutbreakIntervalDays;
            if (hearts.Count >= Config.MaxHearts || rand.NextDouble() > Config.OutbreakChance) return;
            var players = sapi.World.AllOnlinePlayers.OfType<IServerPlayer>().Where(p => p.Entity != null && p.WorldData.CurrentGameMode == EnumGameMode.Survival).ToList();
            if (players.Count == 0) return;
            var pl = players[rand.Next(players.Count)];
            // it starts where nobody looks: under trees or overhangs, away from people while it lurks
            double minD = Lurking ? Math.Max(Config.OutbreakMinDistance, Config.LurkSettlementDistance) : Config.OutbreakMinDistance;
            double maxD = Math.Max(minD + 20, Config.OutbreakMaxDistance);
            for (int i = 0; i < 16; i++)
            {
                double ang = rand.NextDouble() * Math.PI * 2;
                double dist = minD + rand.NextDouble() * (maxD - minD);
                int x = (int)(pl.Entity.ServerPos.X + Math.Cos(ang) * dist);
                int z = (int)(pl.Entity.ServerPos.Z + Math.Sin(ang) * dist);
                var probe = new BlockPos(x, 0, z, pl.Entity.ServerPos.Dimension);
                if (!Loaded(new BlockPos(x, (int)pl.Entity.ServerPos.Y, z, probe.dimension))) continue;
                int y = BA.GetTerrainMapheightAt(probe);
                var ground = new BlockPos(x, y, z, probe.dimension);
                if (i < 12 && !IsCovered(ground)) continue;               // prefer hidden spots, settle for open ones late
                if (Lurking && !EmptyLand(ground.ToVec3d())) continue;
                if (TryCreateHeart(ground, false, out _, "outbreak"))
                {
                    if (Config.OutbreakRumor && !Lurking)
                    {
                        string dir = Compass(x - pl.Entity.ServerPos.X, z - pl.Entity.ServerPos.Z);
                        foreach (var p in players)
                            if (p.Entity.ServerPos.DistanceTo(ground.ToVec3d()) < Config.OutbreakMaxDistance + 80)
                                p.SendMessage(GlobalConstants.GeneralChatGroup, Lang.Get("murmur:outbreak-rumor", dir), EnumChatType.Notification);
                    }
                    return;
                }
            }
        }

        static string Compass(double dx, double dz)
        {
            // VS: -Z is north, +X is east
            double ang = Math.Atan2(dx, -dz) * 180 / Math.PI;
            if (ang < 0) ang += 360;
            string[] names = { "north", "northeast", "east", "southeast", "south", "southwest", "west", "northwest" };
            return Lang.Get("murmur:dir-" + names[(int)Math.Round(ang / 45) % 8]);
        }

        // =====================================================================
        //  Orphans
        // =====================================================================
        public bool IsOrphaned(BlockPos pos)
        {
            foreach (var h in hearts.Values)
            {
                int r = Radius(h) + 3;
                if (Math.Abs(pos.X - h.X) <= r && Math.Abs(pos.Z - h.Z) <= r && Math.Abs(pos.Y - h.Y) <= 48) return false;
            }
            return true;
        }

        public void Wither(BlockPos pos)
        {
            int id = BA.GetBlock(pos).Id;
            if (id == heartId || !murmurBlockIds.Contains(id)) return;
            BA.SetBlock(witherTo.TryGetValue(id, out int back) ? back : 0, pos);
        }

        // =====================================================================
        //  Fire
        // =====================================================================
        public bool IsIgnitionSource(BlockPos pos)
        {
            var block = BA.GetBlock(pos);
            if (block.Id == 0) return false;
            if (!ignitionCache.TryGetValue(block.Id, out bool isSrc))
            {
                isSrc = block.Code != null && Config.IgnitionBlocks.Any(s => WildcardUtil.Match(new AssetLocation(s), block.Code));
                ignitionCache[block.Id] = isSrc;
            }
            if (isSrc) return true;
            var be = BA.GetBlockEntity(pos);
            var burning = be?.GetBehavior<BEBehaviorBurning>();
            return burning != null && burning.IsBurning;
        }

        public bool HoldsIgnitingItem(EntityAgent agent)
        {
            var code = agent?.RightHandItemSlot?.Itemstack?.Collectible?.Code;
            if (code == null) return false;
            return Config.IgnitingHeldItems.Any(s => WildcardUtil.Match(new AssetLocation(s), code));
        }

        /// <summary>
        /// Set the Murmur alight at pos (a rot block or a heart). The fire then runs through connected rot.
        /// Safe to call from other mods. byPlayerUid may be null (e.g. an NPC knight).
        /// </summary>
        public void Ignite(BlockPos pos, string byPlayerUid)
        {
            if (sapi == null) return;
            int id = BA.GetBlock(pos).Id;
            RecordBurner(pos, byPlayerUid, id == heartId ? HeartAt(pos) : TerritoryOwner(pos));
            if (id == heartId)
            {
                var h = HeartAt(pos);
                if (h != null)
                {
                    DamageHeart(h, Config.HeartBurnWaveDamage, "set alight");
                    h.BurningUntilMs = Now + 12000;
                }
                pos = pos.DownCopy(); // light the rot under it too
                id = BA.GetBlock(pos).Id;
            }
            if (!murmurBlockIds.Contains(id) || burnQueued.Contains(pos)) return;
            int wave = nextWave++;
            bool fireSpreadOn = sapi.World.Config.GetBool("allowFireSpread", false);
            waveBudget[wave] = (Config.BurnIgnoresFireSpreadSetting || fireSpreadOn) ? Config.MaxBurnPerIgnition : 1;
            if (byPlayerUid != null) waveStarter[wave] = byPlayerUid;
            Enqueue(pos.Copy(), wave, Now);
        }

        void Enqueue(BlockPos pos, int wave, long due)
        {
            if (!burnQueued.Add(pos)) return;
            burnQueue.Enqueue((pos, wave), due);
        }

        void BurnTick(float dt)
        {
            long now = Now;
            int processed = 0;
            while (processed < 96 && burnQueue.TryPeek(out var item, out long due) && due <= now)
            {
                burnQueue.Dequeue();
                burnQueued.Remove(item.pos);
                processed++;
                if (!Loaded(item.pos)) continue;
                BurnOne(item.pos, item.wave);
            }
            if (burnQueue.Count == 0) { waveBudget.Clear(); waveStarter.Clear(); }
        }

        void BurnOne(BlockPos pos, int wave)
        {
            int id = BA.GetBlock(pos).Id;
            if (!murmurBlockIds.Contains(id)) return;
            waveStarter.TryGetValue(wave, out string uid);

            if (id == heartId)
            {
                var h = HeartAt(pos);
                if (h != null) DamageHeart(h, Config.HeartBurnWaveDamage, "burn wave");
                if (h != null && hearts.ContainsKey(h.Key)) h.BurningUntilMs = Now + 12000;
            }
            else
            {
                if (rotToRestore.TryGetValue(id, out int back)) BA.SetBlock(back, pos);
                else BA.SetBlock(0, pos);
                var near = NearestHeart(pos.ToVec3d(), out double d);
                if (near != null && d <= Radius(near) + 2) near.Biomass = Math.Max(0, near.Biomass - 1);
                if (rand.NextDouble() < Config.FlameVisualChance) PlaceFlame(BA.GetBlock(pos).Id == 0 ? pos : pos.UpCopy(), uid);
                // creatures standing in it catch
                foreach (var e in sapi.World.GetEntitiesAround(pos.ToVec3d().Add(0.5, 1, 0.5), 1.5f, 2f, e => e.Alive && e.Code?.Domain == Domain))
                    e.Ignite();
            }

            waveBudget.TryGetValue(wave, out int budget);
            for (int dx = -1; dx <= 1; dx++)
                for (int dy = -1; dy <= 1; dy++)
                    for (int dz = -1; dz <= 1; dz++)
                    {
                        if (budget <= 0) break;
                        if (dx == 0 && dy == 0 && dz == 0) continue;
                        var n = new BlockPos(pos.X + dx, pos.Y + dy, pos.Z + dz, pos.dimension);
                        if (burnQueued.Contains(n) || !murmurBlockIds.Contains(BA.GetBlock(n).Id)) continue;
                        if (rand.NextDouble() > Config.BurnSpreadChance) continue;
                        if (uid != null)
                        {
                            var pl = sapi.World.PlayerByUid(uid);
                            if (pl != null && sapi.World.Claims.TestAccess(pl, n, EnumBlockAccessFlags.Use) != EnumWorldAccessResponse.Granted) continue;
                        }
                        budget--;
                        Enqueue(n, wave, Now + (long)(Config.BurnSpreadDelayMs * (0.5 + rand.NextDouble())));
                    }
            waveBudget[wave] = budget;
        }

        void PlaceFlame(BlockPos at, string uid)
        {
            if (fireId == 0 || BA.GetBlock(at).Id != 0) return;
            BA.SetBlock(fireId, at);
            BA.GetBlockEntity(at)?.GetBehavior<BEBehaviorBurning>()?.OnFirePlaced(at, at.DownCopy(), uid);
        }

        // =====================================================================
        //  Infection
        // =====================================================================
        public bool CanBeInfected(Entity e) => !IsImmune(e);

        bool IsImmune(Entity e)
        {
            if (e == null || !e.Alive || e.Code == null) return true;
            if (e.Code.Domain == Domain) return true;
            if (IsBlighted(e)) return true;
            if (e is EntityPlayer ep)
            {
                var mode = ep.Player?.WorldData?.CurrentGameMode;
                return mode == EnumGameMode.Creative || mode == EnumGameMode.Spectator;
            }
            if (!(e is EntityAgent)) return true;
            if (e.GetBehavior<EntityBehaviorHealth>() == null) return true;
            return Config.InfectionImmune.Any(s => WildcardUtil.Match(new AssetLocation(s), e.Code));
        }

        bool StandsOnRot(Entity e)
        {
            var p = e.ServerPos;
            var feet = new BlockPos((int)Math.Floor(p.X), (int)Math.Floor(p.Y), (int)Math.Floor(p.Z), p.Dimension);
            if (murmurBlockIds.Contains(BA.GetBlock(feet).Id)) return true;
            var below = new BlockPos(feet.X, (int)Math.Floor(p.Y - 0.1), feet.Z, p.Dimension);
            return murmurBlockIds.Contains(BA.GetBlock(below).Id);
        }

        public void AddInfection(Entity e, float amount)
        {
            if (IsImmune(e)) return;
            if (IsDragon(e)) amount *= Config.DragonInfectionScale; // big, hot-blooded: slow to take
            float before = e.WatchedAttributes.GetFloat(InfectionAttr);
            float after = Math.Min(1f, before + amount);
            e.WatchedAttributes.SetFloat(InfectionAttr, after);
            infected.Add(e.EntityId);
            // fully taken: turn right away (the 2 s tick can otherwise catch it a hair under 1.0 after decay, forever)
            if (after >= TurnThreshold && Config.CreaturesTurn && !(e is EntityPlayer) && e.Alive)
            {
                infected.Remove(e.EntityId);
                Turn(e);
                return;
            }
            if (e is EntityPlayer ep && ep.Player is IServerPlayer sp)
            {
                if (before < 0.25f && after >= 0.25f) sp.SendMessage(GlobalConstants.GeneralChatGroup, Lang.Get("murmur:infect-1"), EnumChatType.Notification);
                if (before < Config.PlayerSicknessThreshold && after >= Config.PlayerSicknessThreshold) sp.SendMessage(GlobalConstants.GeneralChatGroup, Lang.Get("murmur:infect-2"), EnumChatType.Notification);
            }
        }

        void InfectNearHearts(float seconds)
        {
            foreach (var h in hearts.Values)
            {
                if (!Loaded(h.Pos)) continue;
                float r = Radius(h) + 3;
                var ents = sapi.World.GetEntitiesAround(h.Pos.ToVec3d().Add(0.5, 0, 0.5), r, 12, e => e.Alive && e.Code?.Domain != Domain);
                foreach (var e in ents)
                    if (StandsOnRot(e)) AddInfection(e, Config.InfectionPerSecondOnRot * seconds);
            }
        }

        void InfectionTick(float dt)
        {
            BeginWork();
            try { InfectionTickInner(dt); }
            finally { EndWork(); }
        }

        void InfectionTickInner(float dt)
        {
            foreach (long id in infected.ToList())
            {
                var e = sapi.World.GetEntityById(id);
                if (e == null || !e.Alive) { infected.Remove(id); continue; }
                float v = e.WatchedAttributes.GetFloat(InfectionAttr);
                if (!StandsOnRot(e)) v -= Config.InfectionDecayPerSecond * dt;
                if (v <= 0) { e.WatchedAttributes.RemoveAttribute(InfectionAttr); infected.Remove(id); continue; }
                e.WatchedAttributes.SetFloat(InfectionAttr, v);
                if (v >= Config.CarrierThreshold) CarrierTick(e, dt);

                if (e is EntityPlayer)
                {
                    if (v >= Config.PlayerSicknessThreshold)
                        e.ReceiveDamage(new DamageSource { Source = EnumDamageSource.Internal, Type = EnumDamageType.Poison }, Config.PlayerSicknessDamage);
                }
                else if (v >= TurnThreshold && Config.CreaturesTurn)
                {
                    infected.Remove(id);
                    Turn(e);
                }
            }
        }

        /// <summary>A carrier passes spores on: to people next to it, and to the ground it walks on.</summary>
        void CarrierTick(Entity e, float dt)
        {
            if (Config.CarrierContagionPerSecond > 0)
            {
                foreach (var o in sapi.World.GetEntitiesAround(e.ServerPos.XYZ, 2.5f, 2f, x => x.Alive && x.EntityId != e.EntityId && x.Code?.Domain != Domain))
                    AddInfection(o, Config.CarrierContagionPerSecond * dt);
            }
            if (rand.NextDouble() < Config.CarrierShedChance)
            {
                var p = e.ServerPos;
                var ground = new BlockPos((int)Math.Floor(p.X), (int)Math.Floor(p.Y - 0.1), (int)Math.Floor(p.Z), p.Dimension);
                SporesLand(ground, Config.CarrierHeartSeedChance);
            }
        }

        /// <summary>
        /// Spores (from a cloud or a carrier) land on ground. Inside a colony's territory they rot it.
        /// Outside every territory they can, rarely, start a new heart (all caps and spacing still apply).
        /// </summary>
        public bool SporesLand(BlockPos ground, double heartSeedChance)
        {
            if (!Loaded(ground)) return false;
            var owner = TerritoryOwner(ground);
            if (owner != null)
            {
                if (!infectToRot.ContainsKey(BA.GetBlock(ground).Id)) return false;
                if (!TryUseOp() || !Infect(ground)) return false;
                owner.Biomass++;
                return true;
            }
            if (rand.NextDouble() < heartSeedChance && TryUseOp()) return TryCreateHeart(ground, false, out _);
            return false;
        }

        const float TurnThreshold = 0.99f;

        void Turn(Entity e)
        {
            if (!e.Alive) return;
            if (OfferTurn(e)) { OnCreatureTurned(e); return; }
            if (IsDragon(e)) { OnCreatureTurned(e); BlightDragon(e); return; }
            if (Config.InfestKeepsBody && e is EntityAgent && !(e is EntityPlayer)) { OnCreatureTurned(e); Infest(e); return; }
            sapi.Logger.Notification($"[murmur] {e.Code} ({e.EntityId}) fully taken at {e.ServerPos.XYZ.AsBlockPos}, rises as a Murmur creature");
            OnCreatureTurned(e);
            var at = e.ServerPos.XYZ;
            bool big = e.Properties.Weight >= Config.ThrallMinWeight || e.Properties.Weight <= 0;
            var near = NearestHeart(at, out _);
            e.Die(EnumDespawnReason.Death, new DamageSource { Source = EnumDamageSource.Internal, Type = EnumDamageType.Poison });
            SpawnCreature(big ? "thrall" : "crawler", at, near?.Key);
        }

        void OnEntityDeath(Entity e, DamageSource src)
        {
            if (IsBlighted(e)) { OnBlightedDeath(e, src); return; }
            if (!(e is EntityPlayer)) return;
            float v = e.WatchedAttributes.GetFloat(InfectionAttr);
            e.WatchedAttributes.RemoveAttribute(InfectionAttr);
            infected.Remove(e.EntityId);
            if (Config.PlayersRiseAsThralls && v >= Config.PlayerRiseThreshold)
            {
                SpawnCreature("thrall", e.ServerPos.XYZ, NearestHeart(e.ServerPos.XYZ, out _)?.Key);
            }
        }

        // =====================================================================
        //  Creatures
        // =====================================================================
        public Entity SpawnCreature(string code, Vec3d pos, string heartKey, bool ignoreCreatureCap = false)
        {
            if (!ignoreCreatureCap)
            {
                int total = sapi.World.LoadedEntities.Values.Count(x => x.Alive && x is EntityMurmur);
                if (total >= Config.MaxCreaturesTotal) return null;
            }
            var type = sapi.World.GetEntityType(new AssetLocation(Domain, code));
            if (type == null) { sapi.Logger.Warning("[murmur] missing entity type " + code); return null; }
            var ent = sapi.World.ClassRegistry.CreateEntity(type);
            ent.ServerPos.SetPos(pos);
            ent.ServerPos.Yaw = (float)(rand.NextDouble() * Math.PI * 2);
            ent.Pos.SetFrom(ent.ServerPos);
            if (heartKey != null) ent.WatchedAttributes.SetString(EntityMurmur.HeartKeyAttr, heartKey);
            sapi.World.SpawnEntity(ent);
            return ent;
        }

        public void TryCrawlerSeed(EntityMurmur crawler)
        {
            if (!Config.CrawlersSeedHearts || hearts.Count >= Config.MaxHearts) return;
            if (rand.NextDouble() > Config.CrawlerSeedChance) return;
            var p = crawler.ServerPos;
            var ground = new BlockPos((int)Math.Floor(p.X), (int)Math.Floor(p.Y - 0.1), (int)Math.Floor(p.Z), p.Dimension);
            if (TryCreateHeart(ground, false, out _, "crawler rooted"))
            {
                crawler.Die(EnumDespawnReason.Removed);
            }
        }

        // =====================================================================
        //  Threat API for other mods (Holy Order knights)
        // =====================================================================
        /// <summary>True for any Murmur block: rot ground, tendrils, pods, hearts.</summary>
        public bool IsMurmurBlock(BlockPos pos) => sapi != null && murmurBlockIds.Contains(BA.GetBlock(pos).Id);

        /// <summary>True for Murmur creatures (thralls, crawlers).</summary>
        /// <summary>Murmur creatures, including dragons the blight has taken.</summary>
        public static bool IsMurmurEntity(Entity e) => e is EntityMurmur || IsBlighted(e);

        /// <summary>Drifting spore cloud (not a creature; cannot be fought, only burnt or washed out by rain).</summary>
        public static bool IsSporeCloud(Entity e) => e is EntitySporeCloud;

        /// <summary>0..1 infection of any entity (players, animals, NPCs).</summary>
        public static float InfectionOf(Entity e) => e?.WatchedAttributes?.GetFloat(InfectionAttr) ?? 0f;

        public HeartData HeartAt(BlockPos pos)
        {
            hearts.TryGetValue(pos.X + "," + pos.Y + "," + pos.Z, out var h);
            return h;
        }

        public HeartData NearestHeart(Vec3d from, out double dist)
        {
            HeartData best = null; dist = double.MaxValue;
            foreach (var h in hearts.Values)
            {
                double dx = h.X + 0.5 - from.X, dz = h.Z + 0.5 - from.Z, dy = h.Y - from.Y;
                double d = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                if (d < dist) { dist = d; best = h; }
            }
            return best;
        }

        public int CurrentRadius(HeartData h) => Radius(h);
        public int BurnQueueSize => burnQueue.Count;
        public int InfectedCount => infected.Count;

        public int PurgeAll()
        {
            int n = hearts.Count;
            foreach (var h in hearts.Values.ToList()) KillHeart(h, "purged by admin");
            return n;
        }

        public override void Dispose()
        {
            if (Instance == this) Instance = null;
        }
    }
}
