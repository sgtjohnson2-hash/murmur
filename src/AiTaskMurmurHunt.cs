using System;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace Murmur
{
    /// <summary>
    /// Generic hunt for infested creatures from any mod: walk to the nearest living thing that can still be
    /// taken (people first), bite it and push spores into it. Damage scales with the body's size, not a buff:
    /// a rabbit nips, a bear mauls. Added at runtime by MurmurSystem.AddHiveAi.
    /// </summary>
    public class AiTaskMurmurHunt : AiTaskBase
    {
        Entity target;
        long nextSearchMs, nextBiteMs, nextPathMs;
        Vec3d lastPathTo;
        bool stuck;

        public AiTaskMurmurHunt(EntityAgent entity, JsonObject taskConfig, JsonObject aiConfig) : base(entity, taskConfig, aiConfig) { }

        float Range => MurmurSystem.Instance?.Config.InfestedHuntRange ?? 16f;

        public override bool ShouldExecute()
        {
            var sys = MurmurSystem.Instance;
            if (sys == null || !MurmurSystem.IsBlighted(entity)) return false;
            long now = world.ElapsedMilliseconds;
            if (now < nextSearchMs) return false;
            nextSearchMs = now + 1500 + world.Rand.Next(500);
            target = sys.PickPrey(entity, Range);
            return target != null;
        }

        public override void StartExecute()
        {
            base.StartExecute();
            stuck = false;
            lastPathTo = null;
            nextPathMs = 0;
        }

        float Speed => Math.Clamp(entity.Properties.Attributes?["moveSpeed"].AsFloat(0.03f) ?? 0.03f, 0.015f, 0.05f);

        public override bool ContinueExecute(float dt)
        {
            if (target == null || !target.Alive || stuck) return false;
            if (MurmurSystem.IsBlighted(target) || target is EntityMurmur) return false;
            double d = entity.ServerPos.DistanceTo(target.ServerPos.XYZ);
            if (d > Range * 1.6) return false;
            long now = world.ElapsedMilliseconds;
            double reach = entity.SelectionBox.XSize / 2 + target.SelectionBox.XSize / 2 + 0.9;
            if (d > reach)
            {
                if (now >= nextPathMs && (lastPathTo == null || lastPathTo.DistanceTo(target.ServerPos.XYZ) > 1.5))
                {
                    nextPathMs = now + 1000;
                    lastPathTo = target.ServerPos.XYZ;
                    pathTraverser.WalkTowards(lastPathTo.Clone(), Speed, (float)reach * 0.8f, () => { }, () => stuck = true);
                }
                return true;
            }
            pathTraverser.Stop();
            entity.ServerPos.Yaw = (float)Math.Atan2(target.ServerPos.X - entity.ServerPos.X, target.ServerPos.Z - entity.ServerPos.Z);
            if (now >= nextBiteMs)
            {
                nextBiteMs = now + 1500;
                if (entity.Properties.Client?.AnimationsByMetaCode?.ContainsKey("attack") == true) entity.AnimManager.StartAnimation("attack");
                MurmurSystem.Instance?.InfestedBite(entity, target);
            }
            return true;
        }

        public override void FinishExecute(bool cancelled)
        {
            base.FinishExecute(cancelled);
            pathTraverser.Stop();
            target = null;
        }
    }
}
