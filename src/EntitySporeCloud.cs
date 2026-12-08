using System;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace Murmur
{
    /// <summary>
    /// A drifting cloud of Murmur spores, released by spore towers. Invisible entity; the client draws it as
    /// particles. It floats a few blocks over the ground, goes where the wind goes, infects whatever it
    /// passes over, and rots the ground below while inside a colony's territory. Outside every territory it
    /// can rarely plant a new heart. Fire under it or heavy rain kills it.
    /// </summary>
    public class EntitySporeCloud : Entity
    {
        const string AgeAttr = "murmur:age";
        float secTimer, groundTimer, fireTimer;
        Entity prey;
        float preyTimer = 99;
        long infectedCount;
        WeatherSystemBase weather;

        public override bool IsInteractable => false;
        public override bool ApplyGravity => false;

        public override void Initialize(EntityProperties properties, ICoreAPI api, long InChunkIndex3d)
        {
            base.Initialize(properties, api, InChunkIndex3d);
            weather = api.ModLoader.GetModSystem<WeatherSystemBase>();
        }

        public override void OnGameTick(float dt)
        {
            base.OnGameTick(dt);
            if (World.Side == EnumAppSide.Client) { ClientFx.CloudParticles(this, dt); return; }
            if (!Alive) return;
            var sys = MurmurSystem.Instance;
            if (sys == null) return;
            var cfg = sys.Config;

            float age = WatchedAttributes.GetFloat(AgeAttr) + dt;
            WatchedAttributes.SetFloat(AgeAttr, age);
            if (age > cfg.CloudLifetimeSeconds) { Dissolve("lifetime"); return; }

            // ---- drift with the wind, hover 3-5 blocks over the terrain ----
            var ba = World.BlockAccessor;
            var wind = ba.GetWindSpeedAt(ServerPos.XYZ) ?? new Vec3d();
            // drift toward the nearest living thing it can take
            preyTimer += dt;
            if (preyTimer >= 2f && cfg.CloudSeekRange > 0)
            {
                preyTimer = 0;
                prey = World.GetNearestEntity(ServerPos.XYZ, cfg.CloudSeekRange, cfg.CloudSeekRange,
                    x => x.Alive && x is EntityAgent && !(x is EntityMurmur) && sys.CanBeInfected(x));
            }
            double sx = 0, sz = 0;
            if (prey != null && prey.Alive)
            {
                double dx = prey.ServerPos.X - ServerPos.X, dz = prey.ServerPos.Z - ServerPos.Z;
                double d = Math.Sqrt(dx * dx + dz * dz);
                if (d > 0.5) { sx = dx / d * cfg.CloudSeekSpeed; sz = dz / d * cfg.CloudSeekSpeed; }
            }
            double vx = (wind.X * cfg.CloudWindSpeed + sx) * dt;
            double vz = (wind.Z * cfg.CloudWindSpeed + sz) * dt;
            var probe = new BlockPos((int)ServerPos.X, 0, (int)ServerPos.Z, ServerPos.Dimension);
            if (ba.GetChunkAtBlockPos(new BlockPos(probe.X, (int)ServerPos.Y, probe.Z, probe.dimension)) == null) { Dissolve("left loaded chunks"); return; }
            int ground = ba.GetTerrainMapheightAt(probe);
            double wantY = ground + 4;
            double vy = Math.Clamp(wantY - ServerPos.Y, -2, 2) * 0.5 * dt;
            ServerPos.X += vx; ServerPos.Y += vy; ServerPos.Z += vz;
            Pos.SetFrom(ServerPos);

            secTimer += dt; groundTimer += dt; fireTimer += dt;

            // ---- infect everything inside ----
            if (secTimer >= 1f)
            {
                float r = cfg.CloudRadius;
                foreach (var e in World.GetEntitiesAround(ServerPos.XYZ, r, r + 2, x => x.Alive && !(x is EntitySporeCloud)))
                {
                    if (!sys.CanBeInfected(e)) continue;
                    sys.AddInfection(e, cfg.InfectionPerSecondInCloud * secTimer);
                    infectedCount++;
                }
                secTimer = 0;
            }

            // ---- spores settle ----
            if (groundTimer >= 5f)
            {
                groundTimer = 0;
                if (World.Rand.NextDouble() < cfg.CloudGroundSeedChance)
                {
                    int x = (int)(ServerPos.X + (World.Rand.NextDouble() * 2 - 1) * cfg.CloudRadius);
                    int z = (int)(ServerPos.Z + (World.Rand.NextDouble() * 2 - 1) * cfg.CloudRadius);
                    var gp = new BlockPos(x, 0, z, probe.dimension);
                    gp.Y = ba.GetTerrainMapheightAt(gp);
                    sys.SporesLand(gp, cfg.CloudHeartSeedChance);
                }
            }

            // ---- fire below or rain kills it ----
            if (fireTimer >= 2f && age > 10f) // grace so a cloud can clear its own tower first
            {
                fireTimer = 0;
                if (cfg.CloudRainWashout > 0 && weather != null && ground <= ServerPos.Y &&
                    ba.GetRainMapHeightAt(probe.X, probe.Z) <= ServerPos.Y &&
                    weather.GetPrecipitation(ServerPos.XYZ) > cfg.CloudRainWashout) { Dissolve("rain"); return; }
                for (int i = 0; i < 6; i++)
                {
                    int x = (int)(ServerPos.X + (World.Rand.NextDouble() * 2 - 1) * cfg.CloudRadius);
                    int z = (int)(ServerPos.Z + (World.Rand.NextDouble() * 2 - 1) * cfg.CloudRadius);
                    var gp = new BlockPos(x, 0, z, probe.dimension);
                    gp.Y = ba.GetTerrainMapheightAt(gp) + 1;
                    if (sys.IsIgnitionSource(gp) || sys.IsIgnitionSource(gp.UpCopy())) { Dissolve("fire at " + gp); return; }
                }
            }
        }

        void Dissolve(string why)
        {
            World.Logger.Notification($"[murmur] spore cloud dissolved ({why}) at {ServerPos.XYZ.AsBlockPos} after {WatchedAttributes.GetFloat(AgeAttr):0}s, {infectedCount} infection hits");
            Die(EnumDespawnReason.Expire);
        }
    }

    /// <summary>Client-only particle effects: spore clouds and carriers shedding spores.</summary>
    static class ClientFx
    {
        static ICoreClientAPI capi;
        static SimpleParticleProperties cloud, shed, plasma;

        public static void Start(ICoreClientAPI api)
        {
            capi = api;
            cloud = new SimpleParticleProperties(4, 8, ColorUtil.ToRgba(110, 200, 170, 120), new Vec3d(), new Vec3d(),
                new Vec3f(-0.15f, -0.05f, -0.15f), new Vec3f(0.15f, 0.1f, 0.15f), 3.5f, 0f, 0.6f, 1.4f, EnumParticleModel.Quad);
            cloud.SizeEvolve = EvolvingNatFloat.create(EnumTransformFunction.LINEAR, 1.5f);
            cloud.OpacityEvolve = EvolvingNatFloat.create(EnumTransformFunction.LINEAR, -80f);
            cloud.WindAffected = true;
            shed = new SimpleParticleProperties(1, 2, ColorUtil.ToRgba(160, 230, 170, 70), new Vec3d(), new Vec3d(),
                new Vec3f(-0.05f, 0.02f, -0.05f), new Vec3f(0.05f, 0.12f, 0.05f), 1.6f, -0.01f, 0.15f, 0.35f, EnumParticleModel.Quad);
            shed.VertexFlags = 64; // faint glow
            plasma = new SimpleParticleProperties(3, 5, ColorUtil.ToRgba(220, 190, 120, 230), new Vec3d(), new Vec3d(),
                new Vec3f(-0.3f, -0.3f, -0.3f), new Vec3f(0.3f, 0.3f, 0.3f), 0.7f, 0.2f, 0.5f, 1.1f, EnumParticleModel.Quad);
            plasma.VertexFlags = 200; // bright glow
            plasma.SizeEvolve = EvolvingNatFloat.create(EnumTransformFunction.LINEAR, -0.6f);
            api.Event.RegisterGameTickListener(CarrierParticles, 300);
        }

        public static void CloudParticles(Entity cloudEnt, float dt)
        {
            if (capi == null || cloud == null) return;
            float r = 4f;
            var p = cloudEnt.ServerPos;
            cloud.MinPos.Set(p.X - r, p.Y - 1, p.Z - r);
            cloud.AddPos.Set(r * 2, 2.5, r * 2);
            capi.World.SpawnParticles(cloud);
        }

        public static void PlasmaParticles(Entity glob)
        {
            if (capi == null || plasma == null) return;
            var p = glob.Pos;
            plasma.MinPos.Set(p.X - 0.25, p.Y - 0.25, p.Z - 0.25);
            plasma.AddPos.Set(0.5, 0.5, 0.5);
            capi.World.SpawnParticles(plasma);
        }

        static void CarrierParticles(float dt)
        {
            var me = capi?.World?.Player?.Entity;
            if (me == null) return;
            foreach (var e in capi.World.GetEntitiesAround(me.Pos.XYZ, 40, 20, x => x.Alive))
            {
                if (e.WatchedAttributes.GetFloat(MurmurSystem.InfectionAttr) < 0.3f) continue;
                if (e.WatchedAttributes.GetBool(MurmurSystem.BlightedAttr)) { shed.MinQuantity = 6; shed.AddQuantity = 6; }
                else { shed.MinQuantity = 1; shed.AddQuantity = 2; }
                shed.MinPos.Set(e.Pos.X - e.SelectionBox.XSize / 2, e.Pos.Y + 0.2, e.Pos.Z - e.SelectionBox.ZSize / 2);
                shed.AddPos.Set(e.SelectionBox.XSize, e.SelectionBox.YSize * 0.8, e.SelectionBox.ZSize);
                capi.World.SpawnParticles(shed);
            }
        }
    }
}
