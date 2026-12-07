using System;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace Murmur
{
    /// <summary>
    /// Shared base for every Murmur block (rot, tendrils, pods). Fire next to it, or a torch or
    /// firestarter used on it, lights a burn wave that runs through the connected rot.
    /// </summary>
    public class BlockRot : Block, IIgnitable
    {
        public override void OnNeighbourBlockChange(IWorldAccessor world, BlockPos pos, BlockPos neibpos)
        {
            base.OnNeighbourBlockChange(world, pos, neibpos);
            if (world.Side != EnumAppSide.Server) return;
            var sys = api.ModLoader.GetModSystem<MurmurSystem>();
            if (sys != null && sys.IsIgnitionSource(neibpos)) sys.Ignite(pos, null);
        }

        // ---- random block ticks: orphaned rot withers back to bare earth ----
        public override bool ShouldReceiveServerGameTicks(IWorldAccessor world, BlockPos pos, Random offThreadRandom, out object extra)
        {
            extra = null;
            var sys = MurmurSystem.Instance;
            if (sys == null) return false;
            return offThreadRandom.NextDouble() < sys.Config.OrphanWitherChance;
        }

        public override void OnServerGameTick(IWorldAccessor world, BlockPos pos, object extra = null)
        {
            var sys = MurmurSystem.Instance;
            if (sys == null) return;
            if (sys.IsOrphaned(pos)) sys.Wither(pos);
        }

        // ---- IIgnitable: torches (CanIgnite behaviour) and firestarters ----
        public EnumIgniteState OnTryIgniteBlock(EntityAgent byEntity, BlockPos pos, float secondsIgniting)
        {
            return secondsIgniting > 0.75f ? EnumIgniteState.IgniteNow : EnumIgniteState.Ignitable;
        }

        public void OnTryIgniteBlockOver(EntityAgent byEntity, BlockPos pos, float secondsIgniting, ref EnumHandling handling)
        {
            handling = EnumHandling.PreventDefault;
            if (api.Side != EnumAppSide.Server) return;
            string uid = (byEntity as EntityPlayer)?.PlayerUID;
            api.ModLoader.GetModSystem<MurmurSystem>()?.Ignite(pos, uid);
        }

        public EnumIgniteState OnTryIgniteStack(EntityAgent byEntity, BlockPos pos, ItemSlot slot, float secondsIgniting)
        {
            return EnumIgniteState.NotIgnitable;
        }
    }

    /// <summary>The heart of a colony. Cannot be mined by default; fire is the only cure.</summary>
    public class BlockRotHeart : BlockRot
    {
        public override void OnNeighbourBlockChange(IWorldAccessor world, BlockPos pos, BlockPos neibpos)
        {
            if (world.Side != EnumAppSide.Server) return;
            var sys = api.ModLoader.GetModSystem<MurmurSystem>();
            if (sys != null && sys.IsIgnitionSource(neibpos)) sys.Ignite(pos, null);
        }

        public override bool ShouldReceiveServerGameTicks(IWorldAccessor world, BlockPos pos, Random offThreadRandom, out object extra)
        {
            extra = null;
            return false;
        }

        public override void OnBlockPlaced(IWorldAccessor world, BlockPos blockPos, ItemStack byItemStack = null)
        {
            base.OnBlockPlaced(world, blockPos, byItemStack);
            if (world.Side == EnumAppSide.Server) MurmurSystem.Instance?.RegisterHeart(blockPos);
        }

        public override void OnBlockRemoved(IWorldAccessor world, BlockPos pos)
        {
            base.OnBlockRemoved(world, pos);
            if (world.Side == EnumAppSide.Server) MurmurSystem.Instance?.OnHeartBlockRemoved(pos);
        }
    }
}
