using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Util;

namespace Murmur
{
    /// <summary>
    /// Blighted trees. When rot reaches the foot of a grown tree, the trunk and canopy turn, one block at a
    /// time from the per-second budget. Canopies that touch carry it into the next tree.
    /// Burnt rotten trees are gone; trees whose heart died wither into dead (aged) wood.
    /// </summary>
    public partial class MurmurSystem
    {
        readonly Dictionary<int, int> treeToRot = new();
        readonly HashSet<int> grownLogIds = new();
        readonly Queue<(BlockPos pos, int tree)> treeQueue = new();
        readonly HashSet<BlockPos> treeQueued = new();
        readonly Dictionary<int, int> treeBudget = new();
        int nextTree = 1;

        void MapTrees(IWorldAccessor world)
        {
            var logPats = Config.TreeLogBlocks.Select(s => new AssetLocation(s)).ToArray();
            var leafPats = Config.TreeLeafBlocks.Select(s => new AssetLocation(s)).ToArray();
            var rotLog = new Dictionary<string, Block>();
            foreach (var rot in new[] { "ud", "ns", "we" })
            {
                var b = world.GetBlock(new AssetLocation(Domain, "rotlog-" + rot));
                if (b == null) continue;
                rotLog[rot] = b;
                var dead = world.GetBlock(new AssetLocation("game", "log-grown-aged-" + rot));
                if (dead != null) witherTo[b.Id] = dead.Id;
            }
            foreach (var block in world.Blocks)
            {
                if (block?.Code == null || block.Code.Domain == Domain) continue;
                if (logPats.Any(p => WildcardUtil.Match(p, block.Code)))
                {
                    string rot = block.Variant?["rotation"] ?? "ud";
                    if (rotLog.TryGetValue(rot, out var rb)) { treeToRot[block.Id] = rb.Id; grownLogIds.Add(block.Id); }
                }
                else if (rotLeavesId != 0 && leafPats.Any(p => WildcardUtil.Match(p, block.Code)))
                {
                    treeToRot[block.Id] = rotLeavesId;
                }
            }
            api_Logger_Tree(world, treeToRot.Count);
        }

        void api_Logger_Tree(IWorldAccessor world, int n) => world.Logger.Notification($"[murmur] {n} tree block types can turn.");

        /// <summary>After ground at pos rots: if a grown trunk stands next to it, start that tree.</summary>
        void CheckTreesNear(BlockPos pos)
        {
            if (treeToRot.Count == 0) return;
            var up = pos.UpCopy();
            foreach (var f in BlockFacing.HORIZONTALS)
            {
                var q = up.AddCopy(f);
                if (grownLogIds.Contains(BA.GetBlock(q).Id)) StartTree(q);
            }
        }

        void StartTree(BlockPos pos)
        {
            if (treeQueued.Contains(pos)) return;
            int id = nextTree++;
            treeBudget[id] = Config.MaxBlocksPerTree;
            treeQueued.Add(pos);
            treeQueue.Enqueue((pos, id));
        }

        void ProcessTrees()
        {
            while (treeQueue.Count > 0 && opsLeft > 0)
            {
                var (pos, tree) = treeQueue.Dequeue();
                treeQueued.Remove(pos);
                if (!Loaded(pos)) continue;
                if (!treeToRot.TryGetValue(BA.GetBlock(pos).Id, out int rotId)) continue;
                if (ClaimBlocked(pos) || TerritoryOwner(pos) == null) continue;
                if (!TryUseOp()) break;
                BA.SetBlock(rotId, pos);
                treeBudget.TryGetValue(tree, out int budget);
                foreach (var f in BlockFacing.ALLFACES)
                {
                    if (budget <= 0) break;
                    var n = pos.AddCopy(f);
                    if (treeQueued.Contains(n) || !treeToRot.ContainsKey(BA.GetBlock(n).Id)) continue;
                    budget--;
                    treeQueued.Add(n);
                    treeQueue.Enqueue((n, tree));
                }
                treeBudget[tree] = budget;
            }
            if (treeQueue.Count == 0) treeBudget.Clear();
        }

        public int TreeQueueSize => treeQueue.Count;
    }
}
