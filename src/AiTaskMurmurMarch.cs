using System;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.GameContent;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;

namespace Murmur
{
    /// <summary>
    /// The hive mind moves its bodies. When the mind writes a goal ("murmur:goal" tree x/y/z) on a creature,
    /// this task walks it there in hops of up to 24 blocks. It sits under attack and seek in priority, so a
    /// marching thrall still fights whatever it meets on the way. The mind clears or replaces goals.
    /// </summary>
    public class AiTaskMurmurMarch : AiTaskBase
    {
        public const string GoalAttr = "murmur:goal";
        float moveSpeed = 0.02f;
        bool hopDone;
        int fails;
        Vec3d hop;

        public AiTaskMurmurMarch(EntityAgent entity, JsonObject taskConfig, JsonObject aiConfig) : base(entity, taskConfig, aiConfig)
        {
            moveSpeed = taskConfig["movespeed"].AsFloat(0.02f);
        }

        public static void SetGoal(Entity e, Vec3d goal, string purpose)
        {
            var t = new TreeAttribute();
            t.SetDouble("x", goal.X); t.SetDouble("y", goal.Y); t.SetDouble("z", goal.Z);
            t.SetString("why", purpose ?? "");
            e.WatchedAttributes.SetAttribute(GoalAttr, t);
        }

        public static Vec3d GetGoal(Entity e, out string purpose)
        {
            purpose = null;
            if (!(e.WatchedAttributes.GetTreeAttribute(GoalAttr) is ITreeAttribute t)) return null;
            purpose = t.GetString("why");
            return new Vec3d(t.GetDouble("x"), t.GetDouble("y"), t.GetDouble("z"));
        }

        public static void ClearGoal(Entity e) => e.WatchedAttributes.RemoveAttribute(GoalAttr);

        public override bool ShouldExecute()
        {
            var goal = GetGoal(entity, out _);
            if (goal == null) return false;
            var pos = entity.ServerPos.XYZ;
            double dx = goal.X - pos.X, dz = goal.Z - pos.Z;
            double dist = Math.Sqrt(dx * dx + dz * dz);
            if (dist < 3)
            {
                MurmurSystem.Instance?.OnBodyArrived(entity);
                return false;
            }
            double step = Math.Min(24, dist);
            int x = (int)(pos.X + dx / dist * step), z = (int)(pos.Z + dz / dist * step);
            if (fails > 0) { x += world.Rand.Next(-6, 7); z += world.Rand.Next(-6, 7); }
            var bp = new BlockPos(x, 0, z, entity.ServerPos.Dimension);
            if (world.BlockAccessor.GetChunkAtBlockPos(new BlockPos(x, (int)pos.Y, z, bp.dimension)) == null) return false;
            int y = world.BlockAccessor.GetTerrainMapheightAt(bp) + 1;
            hop = new Vec3d(x + 0.5, y, z + 0.5);
            return true;
        }

        public override void StartExecute()
        {
            base.StartExecute();
            hopDone = false;
            pathTraverser.NavigateTo_Async(hop, moveSpeed, 1.5f, OnReached, OnStuck, OnNoPath, 2000, 1);
        }

        void OnReached() { hopDone = true; fails = 0; }
        void OnStuck() { hopDone = true; Fail(); }
        void OnNoPath() { hopDone = true; Fail(); }

        void Fail()
        {
            if (++fails > 6) { ClearGoal(entity); fails = 0; }
        }

        public override bool ContinueExecute(float dt)
        {
            if (!base.ContinueExecute(dt)) return false;
            if (hopDone) return false;
            if (GetGoal(entity, out _) == null) return false;
            return true;
        }

        public override void FinishExecute(bool cancelled)
        {
            base.FinishExecute(cancelled);
            pathTraverser.Stop();
        }
    }
}
