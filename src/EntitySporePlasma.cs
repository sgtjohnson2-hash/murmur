using System;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;

namespace Murmur
{
    /// <summary>
    /// A glob of spore plasma spat by a blighted dragon. Invisible entity moved by hand on the server
    /// (a plain arc under light gravity); the client draws a glowing trail. Bursts on the first solid block,
    /// living body, or after a few seconds.
    /// </summary>
    public class EntitySporePlasma : Entity
    {
        public const double Gravity = 6; // blocks/s^2
        public Vec3d Velocity = new Vec3d();
        public long ShooterId;
        float age;
        bool burst;

        public override bool IsInteractable => false;
        public override bool ApplyGravity => false;

        public override void OnGameTick(float dt)
        {
            base.OnGameTick(dt);
            if (World.Side == EnumAppSide.Client) { ClientFx.PlasmaParticles(this); return; }
            if (!Alive || burst) return;
            var sys = MurmurSystem.Instance;
            if (sys == null) { Die(EnumDespawnReason.Expire); return; }
            age += dt;
            if (age > 4f) { Burst(ServerPos.XYZ); return; }

            // move in small steps so a fast glob cannot pass through a wall
            int steps = Math.Max(1, (int)Math.Ceiling(Velocity.Length() * dt / 0.5));
            double sdt = dt / steps;
            var ba = World.BlockAccessor;
            var bp = new BlockPos(ServerPos.Dimension);
            for (int i = 0; i < steps; i++)
            {
                var prev = ServerPos.XYZ;
                Velocity.Y -= Gravity * sdt;
                ServerPos.X += Velocity.X * sdt; ServerPos.Y += Velocity.Y * sdt; ServerPos.Z += Velocity.Z * sdt;
                bp.Set((int)Math.Floor(ServerPos.X), (int)Math.Floor(ServerPos.Y), (int)Math.Floor(ServerPos.Z));
                if (ba.GetChunkAtBlockPos(bp) == null) { Die(EnumDespawnReason.Expire); return; }
                var block = ba.GetBlock(bp);
                if (block.IsLiquid()) { Burst(prev); return; }
                if (block.Id != 0 && block.CollisionBoxes != null && block.CollisionBoxes.Length > 0) { Burst(prev); return; }
                var hit = World.GetNearestEntity(ServerPos.XYZ, 1.2f, 1.6f, x => x.Alive && x.EntityId != ShooterId && x is EntityAgent
                    && !(x is EntityMurmur) && !MurmurSystem.IsBlighted(x));
                if (hit != null) { Burst(ServerPos.XYZ); return; }
            }
            Pos.SetFrom(ServerPos);
        }

        void Burst(Vec3d at)
        {
            burst = true;
            World.PlaySoundAt(new AssetLocation("game", "sounds/effect/squish2"), at.X, at.Y, at.Z, null, true, 24, 1f);
            try { MurmurSystem.Instance?.PlasmaBurst(at, ShooterId); }
            catch (Exception e) { World.Logger.Error("[murmur] plasma burst: " + e); }
            WatchedAttributes.SetBool("murmur:burst", true);
            Die(EnumDespawnReason.Expire);
        }
    }
}
