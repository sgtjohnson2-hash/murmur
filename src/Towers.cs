using System;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;

namespace Murmur
{
    /// <summary>
    /// Spore towers: a 3x3 fleshy trunk that narrows to a single column, topped by a glowing cap.
    /// A finished tower widens its heart's territory and releases spore clouds. Fire climbs it like
    /// any other rot (the burn wave spreads in all 26 directions).
    /// </summary>
    public partial class MurmurSystem
    {
        void TryStartTower(HeartData h)
        {
            if (spireId == 0 || capId == 0) return;
            if (Lurking) return; // towers can be seen for miles; none while it hides
            if (h.Towers.Count >= Config.MaxTowersPerHeart) return;
            if (h.Biomass < (h.Towers.Count + 1) * Config.BiomassPerTower) return;
            for (int attempt = 0; attempt < 4; attempt++)
            {
                var ground = Walk(h, true);
                if (ground == null) return;
                double d = Math.Sqrt((ground.X - h.X) * (ground.X - h.X) + (ground.Z - h.Z) * (ground.Z - h.Z));
                if (d < 5) continue;
                if (h.Towers.Any(t => Math.Abs(t.X - ground.X) < 8 && Math.Abs(t.Z - ground.Z) < 8)) continue;
                // need a 3x3 footprint of rot (or soil we can rot) with room above
                bool ok = true;
                for (int dx = -1; dx <= 1 && ok; dx++)
                    for (int dz = -1; dz <= 1 && ok; dz++)
                    {
                        var g = new BlockPos(ground.X + dx, ground.Y, ground.Z + dz, ground.dimension);
                        int id = BA.GetBlock(g).Id;
                        if (!IsRotGround(id) && !infectToRot.ContainsKey(id)) ok = false;
                        else if (!CanGrowInto(g.UpCopy())) ok = false;
                    }
                if (!ok) continue;
                int target = Config.TowerMinHeight + rand.Next(Math.Max(1, Config.TowerMaxHeight - Config.TowerMinHeight + 1));
                h.Towers.Add(new TowerData { X = ground.X, Y = ground.Y + 1, Z = ground.Z, Height = 0, Target = target });
                return;
            }
        }

        bool CanGrowInto(BlockPos pos)
        {
            var b = BA.GetBlock(pos);
            if (b.Id == 0 || b.Id == tendrilsId || b.Id == spireId || b.Id == capId) return true;
            if (b.IsLiquid()) return false;
            if (treeToRot.ContainsKey(b.Id) && !grownLogIds.Contains(b.Id)) return true; // leaves
            if (b.Id == rotLeavesId) return true;
            return b.Replaceable >= 5000 && b.BlockMaterial == EnumBlockMaterial.Plant;
        }

        void GrowTowers()
        {
            long now = Now;
            foreach (var h in hearts.Values)
            {
                if (!Loaded(h.Pos) || now < h.BurningUntilMs) continue;
                for (int i = h.Towers.Count - 1; i >= 0; i--)
                {
                    var t = h.Towers[i];
                    var basePos = new BlockPos(t.X, t.Y, t.Z);
                    if (!Loaded(basePos)) continue;
                    // a tower whose cap or trunk base burnt is dead; its remains wither with no heart nearby
                    if (t.Complete)
                    {
                        if (BA.GetBlock(t.Top).Id != capId) h.Towers.RemoveAt(i);
                        continue;
                    }
                    if (t.Height > 0 && BA.GetBlock(basePos).Id != spireId) { h.Towers.RemoveAt(i); continue; }
                    if (now < t.NextGrowMs) continue;
                    if (opsLeft < 9) return;
                    t.NextGrowMs = now + (long)(Config.TowerGrowSeconds * 1000);
                    if (!GrowLayer(t)) FinishEarly(t); // blocked: cap it where it is
                }
            }
        }

        void FinishEarly(TowerData t)
        {
            t.Target = t.Height;
            if (t.Height > 0) BA.SetBlock(capId, t.Top); // a stunted tower still gets a cap
        }

        /// <summary>Place the next layer. Returns false when something solid is in the way.</summary>
        bool GrowLayer(TowerData t)
        {
            int y = t.Y + t.Height;
            int capStart = t.Target - 2;           // last two layers are the cap
            bool wide = t.Height < t.Target * 0.45 || t.Height == capStart;
            int block = t.Height >= capStart ? capId : spireId;
            if (t.Height == 0)
            {
                for (int dx = -1; dx <= 1; dx++)
                    for (int dz = -1; dz <= 1; dz++)
                    {
                        var g = new BlockPos(t.X + dx, t.Y - 1, t.Z + dz);
                        if (!IsRotGround(BA.GetBlock(g).Id) && infectToRot.TryGetValue(BA.GetBlock(g).Id, out int rotId)) BA.SetBlock(rotId, g);
                    }
            }
            int r = wide ? 1 : 0;
            // check first so a layer is all-or-nothing
            for (int dx = -r; dx <= r; dx++)
                for (int dz = -r; dz <= r; dz++)
                    if (!CanGrowInto(new BlockPos(t.X + dx, y, t.Z + dz))) return false;
            for (int dx = -r; dx <= r; dx++)
                for (int dz = -r; dz <= r; dz++)
                {
                    if (!TryUseOp()) return true;
                    BA.SetBlock(block, new BlockPos(t.X + dx, y, t.Z + dz));
                }
            t.Height++;
            return true;
        }

        /// <summary>Finished towers breathe out spore clouds while a player is close enough to meet them.</summary>
        void TryReleaseClouds(HeartData h, long now)
        {
            if (h.Towers.Count == 0 || now < h.NextCloudMs) return;
            h.NextCloudMs = now + 5000; // look again in 5 s; each tower keeps its own timer
            int clouds = -1;
            long interval = (long)(Config.CloudIntervalSeconds * 1000);
            foreach (var t in h.Towers)
            {
                if (!t.Complete) continue;
                if (t.NextCloudMs == 0) t.NextCloudMs = now + (long)(interval * rand.NextDouble());
                bool due = now >= t.NextCloudMs;
                bool aimed = false, anyone = false;
                if (Config.MindEnabled && Config.CloudsWaitForWind) aimed = WindAimsAtPeople(t, out anyone);
                // the mind times its breath: early when the wind points at people, held back when it does not
                bool release = !Config.MindEnabled || !Config.CloudsWaitForWind || !anyone
                    ? due
                    : (aimed && now >= t.NextCloudMs - interval / 2) || now >= t.NextCloudMs + interval;
                if (!release) continue;
                if (clouds < 0) clouds = sapi.World.LoadedEntities.Values.Count(e => e is EntitySporeCloud && e.Alive);
                if (clouds >= Config.MaxClouds) return;
                var top = t.Top;
                if (!Loaded(top) || BA.GetBlock(top).Id != capId) continue;
                if (Config.CloudOnlyWithPlayerWithin > 0 && !PlayerWithin(top.ToVec3d(), Config.CloudOnlyWithPlayerWithin)) continue;
                t.NextCloudMs = now + (long)(interval * (0.75 + rand.NextDouble() * 0.5));
                if (SpawnCreature("sporecloud", new Vec3d(top.X + 0.5, top.Y + 2, top.Z + 0.5), h.Key, ignoreCreatureCap: true) != null)
                {
                    clouds++;
                    sapi.Logger.Notification($"[murmur] spore cloud released at {top} ({clouds} in the air){(aimed ? ", wind toward people" : "")}");
                }
            }
        }

        /// <summary>Testing: start a tower if none, then grow every tower of this heart to full height now.</summary>
        public string DebugForceTower(HeartData h)
        {
            if (h.Towers.Count == 0)
            {
                int keep = h.Biomass;
                h.Biomass = Math.Max(h.Biomass, Config.BiomassPerTower);
                TryStartTower(h);
                h.Biomass = keep;
            }
            if (h.Towers.Count == 0) return "No room for a tower near this heart (needs 3x3 rot or soil with open air above, 5+ blocks from the heart). Let it spread first.";
            foreach (var t in h.Towers)
                while (!t.Complete)
                {
                    opsLeft = 9;
                    if (!GrowLayer(t)) { FinishEarly(t); break; }
                }
            var tt = h.Towers[0];
            return $"Tower at {tt.X}, {tt.Y}, {tt.Z}: {tt.Height}/{tt.Target} layers.";
        }

        public int CloudCount => sapi.World.LoadedEntities.Values.Count(e => e is EntitySporeCloud && e.Alive);
        public int TowerCount => hearts.Values.Sum(h => h.Towers.Count);
    }
}
