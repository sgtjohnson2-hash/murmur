using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.API.Util;
using Vintagestory.GameContent;

namespace Murmur
{
    /// <summary>
    /// 0.4.0, blighted dragons (Bill: "Dragons also don't like blight and will burn it out from around them,
    /// but can also be infected by the blight and turned into a spore plasma blowing monster").
    /// Dragons are other mods' creatures (Fantasy Creatures, Wyrmbond adds their minds). Soft dependency:
    /// nothing here needs those mods. A dragon is matched by DragonCodes. It resists infection, and when fully
    /// taken it is NOT replaced: the same body stays, keeps its own model and flight, and gets the
    /// "murmur:blighted" mark. Murmur then drives its breath: globs of spore plasma that burst, hurt, infect
    /// and rot the ground. Burning dragons is Wyrmbond's side, through the "murmur.*" ObjectCache hooks below.
    /// </summary>
    public partial class MurmurSystem
    {
        public const string BlightedAttr = "murmur:blighted";
        /// <summary>Set by another mod's turn handler: the body is the hive's, but that mod drives it.</summary>
        public const string TurnedAttr = "murmur:turned";
        readonly List<System.Func<Entity, bool>> turnHandlers = new();
        readonly HashSet<long> blighted = new();
        readonly Dictionary<long, long> nextBreathMs = new();
        readonly HashSet<long> blightHooked = new();
        AssetLocation[] dragonGlobs;

        /// <summary>Taken by the hive but kept in its own body (Murmur-driven or another mod's).</summary>
        public static bool IsBlighted(Entity e) => e != null && (e.WatchedAttributes.GetBool(BlightedAttr) || e.WatchedAttributes.GetBool(TurnedAttr));
        /// <summary>Murmur itself drives this one's spore plasma.</summary>
        static bool MurmurDriven(Entity e) => e != null && e.WatchedAttributes.GetBool(BlightedAttr) && !e.WatchedAttributes.GetBool(TurnedAttr);

        public bool IsDragon(Entity e)
        {
            if (e?.Code == null || !Config.DragonsEnabled) return false;
            dragonGlobs ??= Config.DragonCodes.Select(s => new AssetLocation(s)).ToArray();
            foreach (var g in dragonGlobs) if (WildcardUtil.Match(g, e.Code)) return true;
            return false;
        }

        void StartDragons()
        {
            sapi.Event.OnEntityLoaded += TrackBlighted;
            sapi.Event.OnEntitySpawn += TrackBlighted;
            sapi.Event.RegisterGameTickListener(DragonTick, 500);
            sapi.Event.RegisterGameTickListener(InfestedTick, 2000);

            // hooks for other mods (Wyrmbond dragons burning the blight), no reference to this assembly needed
            sapi.ObjectCache["murmur.isRot"] = (System.Func<BlockPos, bool>)(p => p != null && Loaded(p) && IsMurmurBlock(p));
            sapi.ObjectCache["murmur.findRot"] = (System.Func<Vec3d, int, BlockPos>)FindRotNear;
            sapi.ObjectCache["murmur.ignite"] = (Action<BlockPos, string>)((p, by) => { if (p != null && Loaded(p)) Ignite(p, by); });
            // Living Wild: infect bodies it spawns or simulates, and read colony territories for off-screen herds
            sapi.ObjectCache["murmur.addInfection"] = (Action<Entity, float>)((e, v) => { if (e != null && v > 0) AddInfection(e, v); });
            sapi.ObjectCache["murmur.territories"] = (System.Func<List<double[]>>)(() =>
                hearts.Values.Select(h => new[] { h.X + 0.5, (double)h.Y + h.Depth, h.Z + 0.5, Radius(h), h.Pos.dimension }).ToList());
            sapi.ObjectCache["murmur.isBlighted"] = (System.Func<Entity, bool>)IsBlighted;
            // another mod may take over turning (Wyrmbond keeps a dragon's body and drives it): return true to claim it
            sapi.ObjectCache["murmur.turnHandlers"] = turnHandlers;
            // the spore effect on its own: particles, infection within radius, a little rot (budgeted)
            sapi.ObjectCache["murmur.sporeBurst"] = (Action<Vec3d, float, float, long>)((at, radius, inf, src) => { if (at != null) SporeBurst(at, radius, inf, 0, src); });
            // a visible glob of spore plasma from shooter at target (it bursts like Murmur's own dragons')
            sapi.ObjectCache["murmur.spitPlasma"] = (Action<Entity, Entity>)((from, to) => { if (from != null && to != null && from.Alive && to.Alive) Breathe(from, to); });
        }

        void TrackBlighted(Entity e)
        {
            if (!IsBlighted(e))
            {
                // a body that loads (or another mod spawns) part-infected keeps ticking toward turning
                if (e.WatchedAttributes.GetFloat(InfectionAttr) > 0 && !IsImmune(e)) infected.Add(e.EntityId);
                return;
            }
            HookBlightedDamage(e);
            if (!MurmurDriven(e)) return;
            if (IsDragon(e)) blighted.Add(e.EntityId);
            if (!(e is EntityPlayer) && !(e is EntityMurmur)) { infested.Add(e.EntityId); AddHiveAi(e); }
        }

        /// <summary>Lets another mod claim a turning body. True = claimed: alive, marked murmur:turned, not ours to drive.</summary>
        bool OfferTurn(Entity e)
        {
            foreach (var h in turnHandlers.ToList())
            {
                bool taken;
                try { taken = h(e); } catch (Exception ex) { sapi.Logger.Error("[murmur] turn handler: " + ex); continue; }
                if (!taken) continue;
                e.WatchedAttributes.SetBool(TurnedAttr, true);
                e.WatchedAttributes.SetFloat(InfectionAttr, 1f);
                infected.Remove(e.EntityId);
                HookBlightedDamage(e);
                sapi.Logger.Notification($"[murmur] {e.Code} ({e.EntityId}) taken, body kept by another mod");
                return true;
            }
            return false;
        }

        /// <summary>The dragon is taken: same body, new master.</summary>
        void BlightDragon(Entity e)
        {
            Infest(e);
            blighted.Add(e.EntityId);
            foreach (var p in sapi.World.AllOnlinePlayers.OfType<IServerPlayer>())
                if (p.Entity != null && p.Entity.ServerPos.DistanceTo(e.ServerPos.XYZ) < 160)
                    p.SendMessage(GlobalConstants.GeneralChatGroup, Lang.Get("murmur:dragon-blighted"), EnumChatType.Notification);
        }

        void HookBlightedDamage(Entity e)
        {
            var hb = e.GetBehavior<EntityBehaviorHealth>();
            if (hb == null || !blightHooked.Add(e.EntityId)) return;
            hb.onDamaged += (dmg, src) =>
            {
                if (!IsBlighted(e)) return dmg;
                if (src?.Type == EnumDamageType.Fire) return dmg * Config.BlightedFireDamageMultiplier;
                var from = src?.CauseEntity ?? src?.SourceEntity;
                if (from is EntityMurmur || from is EntitySporePlasma) return 0; // the blight does not hurt its own
                return dmg;
            };
        }

        void OnBlightedDeath(Entity e, DamageSource src)
        {
            infested.Remove(e.EntityId); hiveAiDone.Remove(e.EntityId); blightHooked.Remove(e.EntityId);
            if (!IsDragon(e)) return; // small bodies just die; dragons burst
            blighted.Remove(e.EntityId);
            nextBreathMs.Remove(e.EntityId);
            bool fire = src?.Type == EnumDamageType.Fire;
            sapi.Logger.Notification($"[murmur] blighted dragon {e.EntityId} died ({src?.Type}){(fire ? ", burnt clean" : ", bursts")}");
            if (fire) return;
            // a body this size does not die quietly: it bursts into clouds and maybe a new heart
            for (int i = 0; i < Config.BlightedDeathClouds; i++)
                SpawnCreature("sporecloud", e.ServerPos.XYZ.AddCopy(rand.NextDouble() * 4 - 2, 3, rand.NextDouble() * 4 - 2), null, ignoreCreatureCap: true);
            var ground = e.ServerPos.XYZ.AsBlockPos;
            ground.Y = BA.GetTerrainMapheightAt(ground);
            if (rand.NextDouble() < Config.BlightedDeathHeartChance) TryCreateHeart(ground, false, out _, "a blighted dragon burst");
        }

        void DragonTick(float dt)
        {
            if (blighted.Count == 0 || !Config.DragonsEnabled) return;
            BeginWork();
            try
            {
                long now = Now;
                foreach (long id in blighted.ToList())
                {
                    var e = sapi.World.GetEntityById(id);
                    if (e == null) continue;                       // unloaded; tracked again when it loads
                    if (!e.Alive) { blighted.Remove(id); continue; }
                    if (nextBreathMs.TryGetValue(id, out long next) && now < next) continue;
                    var target = PickBreathTarget(e);
                    if (target == null) { nextBreathMs[id] = now + 1500; continue; }
                    nextBreathMs[id] = now + (long)(Config.PlasmaCooldownSeconds * 1000 * (0.8 + rand.NextDouble() * 0.4) / Math.Max(0.3, LoadFactor));
                    Breathe(e, target);
                }
            }
            finally { EndWork(); }
        }

        Vec3d Mouth(Entity e)
        {
            double yaw = e.ServerPos.Yaw;
            double reach = Math.Max(1, e.SelectionBox.XSize * 0.6);
            return e.ServerPos.XYZ.Add(Math.Sin(yaw) * reach, e.SelectionBox.YSize * 0.75, Math.Cos(yaw) * reach);
        }

        Entity PickBreathTarget(Entity dragon)
        {
            float r = Config.PlasmaRange;
            var from = Mouth(dragon);
            Entity best = null; double bestScore = double.MaxValue;
            foreach (var e in sapi.World.GetEntitiesAround(dragon.ServerPos.XYZ, r, r, x => x.Alive && x != dragon && x is EntityAgent))
            {
                if (e is EntityMurmur || IsBlighted(e) || !CanBeInfected(e)) continue;
                double d = e.ServerPos.DistanceTo(dragon.ServerPos.XYZ);
                if (d < 3) continue; // in its jaws; its own melee handles that
                double score = d - (IsPerson(e) ? 20 : 0);
                if (score >= bestScore) continue;
                if (!ClearShot(from, e.ServerPos.XYZ.Add(0, e.SelectionBox.YSize / 2, 0))) continue;
                best = e; bestScore = score;
            }
            return best;
        }

        bool ClearShot(Vec3d a, Vec3d b)
        {
            var d = b.SubCopy(a);
            double len = d.Length();
            int steps = (int)(len * 2);
            var bp = new BlockPos(0);
            for (int i = 1; i < steps; i++)
            {
                double t = (double)i / steps;
                bp.Set((int)Math.Floor(a.X + d.X * t), (int)Math.Floor(a.Y + d.Y * t), (int)Math.Floor(a.Z + d.Z * t));
                var block = BA.GetBlock(bp);
                if (block.Id != 0 && block.CollisionBoxes != null && block.CollisionBoxes.Length > 0 && block.BlockMaterial != EnumBlockMaterial.Leaves) return false;
            }
            return true;
        }

        void Breathe(Entity dragon, Entity target)
        {
            var type = sapi.World.GetEntityType(new AssetLocation(Domain, "sporeplasma"));
            if (type == null) return;
            var from = Mouth(dragon);
            var to = target.ServerPos.XYZ.Add(0, target.SelectionBox.YSize / 2, 0);
            double flight = from.DistanceTo(to) / Config.PlasmaSpeed;
            // lead the target a little, and aim up against the fall
            to.Add(target.ServerPos.Motion.X * 60 * flight * 0.5, 0.5 * EntitySporePlasma.Gravity * flight * flight, target.ServerPos.Motion.Z * 60 * flight * 0.5);
            var dir = to.SubCopy(from).Normalize();
            var glob = sapi.World.ClassRegistry.CreateEntity(type) as EntitySporePlasma;
            if (glob == null) return;
            glob.ServerPos.SetPos(from);
            glob.Pos.SetFrom(glob.ServerPos);
            glob.Velocity = dir.Mul(Config.PlasmaSpeed);
            glob.ShooterId = dragon.EntityId;
            sapi.World.SpawnEntity(glob);
            sapi.World.PlaySoundAt(new AssetLocation("game", "sounds/effect/squish1"), dragon, null, true, 32, 1f);
        }

        /// <summary>Called by a plasma glob where it bursts.</summary>
        public void PlasmaBurst(Vec3d at, long shooterId) => SporeBurst(at, Config.PlasmaBurstRadius, Config.PlasmaInfection, Config.PlasmaDamage, shooterId);

        public void SporeBurst(Vec3d at, float radius, float infection, float damage, long shooterId)
        {
            float r = Math.Clamp(radius, 0.5f, 8f);
            BurstFx(at, r);
            var src = new DamageSource { Source = EnumDamageSource.Entity, Type = EnumDamageType.PiercingAttack, SourceEntity = sapi.World.GetEntityById(shooterId) };
            src.CauseEntity = src.SourceEntity;
            foreach (var e in sapi.World.GetEntitiesAround(at, r, r, x => x.Alive && x is EntityAgent))
            {
                if (e is EntityMurmur || IsBlighted(e)) continue;
                double d = e.ServerPos.DistanceTo(at);
                float k = (float)Math.Clamp(1 - d / (r + 1), 0.2, 1);
                if (damage > 0) e.ReceiveDamage(src, damage * k);
                if (CanBeInfected(e)) AddInfection(e, infection * k);
            }
            // the ground it splashes rots (orphan rot withers again unless a heart claims it)
            var c = at.AsBlockPos;
            for (int i = 0; i < Config.PlasmaRotBlocks; i++)
            {
                var gp = new BlockPos(c.X + rand.Next(-(int)r, (int)r + 1), 0, c.Z + rand.Next(-(int)r, (int)r + 1), c.dimension);
                gp.Y = BA.GetTerrainMapheightAt(gp);
                if (Math.Abs(gp.Y - c.Y) > 4 || !Loaded(gp)) continue;
                if (TerritoryOwner(gp) != null) { SporesLand(gp, 0); continue; }
                if (infectToRot.ContainsKey(BA.GetBlock(gp).Id) && TryUseOp()) Infect(gp);
            }
            if (rand.NextDouble() < Config.PlasmaHeartSeedChance)
            {
                var g = c.Copy(); g.Y = BA.GetTerrainMapheightAt(g);
                TryCreateHeart(g, false, out _, "spore plasma");
            }
        }

        SimpleParticleProperties burstFx;
        void BurstFx(Vec3d at, float r)
        {
            burstFx ??= new SimpleParticleProperties(30, 20, ColorUtil.ToRgba(200, 190, 120, 230), new Vec3d(), new Vec3d(),
                new Vec3f(-1.2f, 0f, -1.2f), new Vec3f(1.2f, 1.2f, 1.2f), 1.6f, 0.05f, 0.5f, 1.4f, EnumParticleModel.Quad) { VertexFlags = 160 };
            burstFx.MinPos.Set(at.X - r / 2, at.Y, at.Z - r / 2);
            burstFx.AddPos.Set(r, 1, r);
            sapi.World.SpawnParticles(burstFx);
        }

        /// <summary>For Wyrmbond: the nearest rot block within range of a point, found cheaply via colony walks.</summary>
        BlockPos FindRotNear(Vec3d at, int range)
        {
            if (at == null) return null;
            BlockPos best = null; double bestD = range * range;
            foreach (var h in hearts.Values)
            {
                double dx = h.X - at.X, dz = h.Z - at.Z;
                double reach = range + Radius(h);
                if (dx * dx + dz * dz > reach * reach || !Loaded(h.Pos)) continue;
                for (int i = 0; i < 6; i++)
                {
                    var p = Walk(h, true);
                    if (p == null) break;
                    double d = p.DistanceSqTo(at.X, at.Y, at.Z);
                    if (d < bestD) { bestD = d; best = p; }
                }
            }
            if (best != null) return best;
            // orphan rot (plasma splashes, carriers): a sparse probe of the surface
            int r = Math.Min(range, 24);
            var bp = new BlockPos(0);
            for (int i = 0; i < 24; i++)
            {
                bp.Set((int)at.X + rand.Next(-r, r + 1), 0, (int)at.Z + rand.Next(-r, r + 1));
                if (!Loaded(bp)) continue;
                bp.Y = BA.GetTerrainMapheightAt(bp);
                if (IsMurmurBlock(bp)) return bp.Copy();
            }
            return null;
        }
    }
}
