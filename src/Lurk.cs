using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace Murmur
{
    /// <summary>
    /// 0.3.1, the hidden heart. The oldest/biggest heart is the prime: the mind's seat. It sinks
    /// underground under plain soil, out of reach of surface fire. While the mind lurks it raids
    /// nobody, builds no towers, grows away from people and sends crawlers to plant hearts in empty
    /// land. It rises when its spread is large, or when it is threatened.
    /// </summary>
    public partial class MurmurSystem
    {
        /// <summary>True while the mind is hiding and spreading before it attacks.</summary>
        public bool Lurking => Config.MindEnabled && Config.HiddenHeartEnabled && mind.Phase != "rise";

        HeartData PrimeHeart => hearts.Values.FirstOrDefault(h => h.Prime);

        /// <summary>For other mods: a buried heart cannot be seen from the surface; it must be dug out.</summary>
        public static bool IsHeartHidden(HeartData h) => h != null && h.Depth >= 2;

        void EnsurePrime()
        {
            if (!Config.HiddenHeartEnabled || hearts.Count == 0) return;
            if (hearts.Values.Any(h => h.Prime)) return;
            // the deepest and biggest heart becomes the seat
            var p = hearts.Values.OrderByDescending(h => h.Depth).ThenByDescending(h => h.Biomass).First();
            p.Prime = true;
            p.NextBurrowMs = Now + (long)(Config.BurrowMinutes * 60000);
            sapi.Logger.Notification($"[murmur] mind: prime heart is now at {p.Pos}");
        }

        /// <summary>The first rot block to start a walk from when the heart is buried.</summary>
        BlockPos WalkStart(HeartData h)
        {
            int y = h.Y + h.Depth - 1; // the old surface layer
            if (h.Depth >= 2) return new BlockPos(h.X, y, h.Z, h.Pos.dimension);
            foreach (var f in Horizontals)
            {
                var p = new BlockPos(h.X + f.Normali.X, y, h.Z + f.Normali.Z, h.Pos.dimension);
                if (IsRotGround(BA.GetBlock(p).Id)) return p;
            }
            return null;
        }

        bool CanBurrowInto(Block b)
        {
            if (b == null || b.Id == 0 || b.IsLiquid()) return false;
            if (IsRotGround(b.Id)) return true;
            if (b.EntityClass != null) return false;
            return b.BlockMaterial == EnumBlockMaterial.Soil || b.BlockMaterial == EnumBlockMaterial.Stone
                || b.BlockMaterial == EnumBlockMaterial.Gravel || b.BlockMaterial == EnumBlockMaterial.Sand;
        }

        /// <summary>One step down. The earth closes over it: air, then rot at the old surface, then plain soil.</summary>
        void TryBurrow(HeartData h)
        {
            if (!Config.HiddenHeartEnabled || h.Depth >= Config.PrimeBurrowDepth) return;
            long now = Now;
            if (h.NextBurrowMs == 0) h.NextBurrowMs = now + (long)(Config.BurrowMinutes * 60000);
            if (now < h.NextBurrowMs) return;
            h.NextBurrowMs = now + (long)(Config.BurrowMinutes * 60000);
            var old = h.Pos;
            var below = old.DownCopy();
            if (!Loaded(old) || now < h.BurningUntilMs || BA.GetBlock(old).Id != heartId) return;
            var target = BA.GetBlock(below);
            if (!CanBurrowInto(target)) return;
            // never break into a cave: the heart needs earth under it
            var under = BA.GetBlock(below.DownCopy());
            if (under.Id == 0 || under.IsLiquid()) return;

            int newDepth = h.Depth + 1;
            int fill;
            if (newDepth == 1) fill = 0;                                                    // the heart's old spot above ground
            else if (newDepth == 2) fill = IsRotGround(target.Id) ? target.Id                 // the old surface: rot again
                                          : infectToRot.TryGetValue(target.Id, out int r) ? r : target.Id;
            else fill = rotToRestore.TryGetValue(target.Id, out int back) ? back : target.Id; // plain earth over it

            // re-key first, so the block callbacks neither drop nor duplicate the heart
            hearts.Remove(h.Key);
            h.Y--; h.Depth = newDepth;
            hearts[h.Key] = h;
            BA.SetBlock(heartId, below);
            BA.SetBlock(fill, old);
            BA.MarkBlockDirty(old);
            sapi.Logger.Notification($"[murmur] mind: prime heart burrowed to depth {h.Depth} at {h.Pos}");
        }

        void Rise(string why)
        {
            if (mind.Phase == "rise") return;
            mind.Phase = "rise";
            mind.PhaseWhy = why;
            mind.PhaseSinceUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            mind.Hunger = Math.Max(mind.Hunger, 0.7f);
            sapi.Logger.Notification($"[murmur] mind: it RISES ({why})");
            foreach (var h in hearts.Values) VoiceToNearby(h.SurfacePos.ToVec3d(), 96, "rise", null);
        }

        void Lurk(string why)
        {
            mind.Phase = "lurk";
            mind.PhaseWhy = why;
            mind.PhaseSinceUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            sapi.Logger.Notification($"[murmur] mind: it goes back into hiding ({why})");
        }

        void UpdatePhase(HeartData prime)
        {
            if (!Config.HiddenHeartEnabled) return;
            int biomass = hearts.Values.Sum(h => h.Biomass);
            if (Lurking)
            {
                if (biomass >= Config.RiseBiomass) { Rise($"its spread is large: {biomass} biomass"); return; }
                if (hearts.Count >= Config.RiseHearts) { Rise($"it has {hearts.Count} hearts"); return; }
                if (prime == null) return;
                if (Now < prime.BurningUntilMs) { Rise("its prime heart is burning"); return; }
                var at = prime.SurfacePos.ToVec3d().Add(0.5, 0, 0.5);
                int r = Config.PrimeThreatRange;
                var digger = sapi.World.GetEntitiesAround(at, r, 10, e => e.Alive && IsPerson(e)
                    && !(e is EntityPlayer ep && ep.Player?.WorldData?.CurrentGameMode != EnumGameMode.Survival)).FirstOrDefault();
                if (digger != null) Rise($"{NameOf(digger)} stands over its prime heart");
                return;
            }
            // risen: it may go back into hiding when it has been broken down to one heart and is afraid
            long since = DateTimeOffset.UtcNow.ToUnixTimeSeconds() - mind.PhaseSinceUnix;
            if (since >= Config.MinRiseMinutes * 60 && hearts.Count <= 1 && mind.Fear > 0.6f && biomass < Config.RiseBiomass / 3)
                Lurk("beaten back to one heart");
        }

        public string ForcePhase(string phase)
        {
            if (phase == "rise") Rise("forced by an admin");
            else Lurk("forced by an admin");
            return "The mind now: " + mind.Phase;
        }

        void LurkThink(List<EntityAgent> bodies)
        {
            SetGoal("lurk", null, null);
            if (hearts.Count == 0) return; // nothing alive to plan from (0.3.2 fix: indexed an empty list every think)

            // grow away from the nearest people
            foreach (var h in hearts.Values)
            {
                h.BiasX = h.BiasZ = 0;
                Settlement near = null; double best = double.MaxValue;
                foreach (var s in settlements)
                {
                    double dx = s.X - h.X, dz = s.Z - h.Z, d = Math.Sqrt(dx * dx + dz * dz);
                    if (d < best) { best = d; near = s; }
                }
                if (near == null || best > Radius(h) + Config.LurkSettlementDistance || best < 1) continue;
                h.BiasX = (h.X - near.X) / best; h.BiasZ = (h.Z - near.Z) / best;
            }

            // call wandering bodies home so they do not give it away
            int recalled = 0;
            foreach (var b in bodies)
            {
                if (recalled >= 4) break;
                if (AiTaskMurmurMarch.GetGoal(b, out _) != null) continue;
                var h = NearestHeart(b.ServerPos.XYZ, out double d);
                if (h == null || d <= Radius(h) + 16) continue;
                AiTaskMurmurMarch.SetGoal(b, h.SurfacePos.ToVec3d().Add(0.5, 0, 0.5), "return");
                recalled++;
            }

            // plant new hearts where nobody lives
            if (hearts.Count >= Config.MaxHearts || !BirthAllowed() || mind.Hunger < 0.4f) return;
            foreach (var b in bodies) if (AiTaskMurmurMarch.GetGoal(b, out string w) != null && w == "seed") return;
            var list = hearts.Values.ToList();
            var from = list[rand.Next(list.Count)];
            for (int i = 0; i < 8; i++)
            {
                double ang = rand.NextDouble() * Math.PI * 2;
                double dist = Config.MinHeartSpacing + rand.NextDouble() * 48;
                var site = new Vec3d(from.X + 0.5 + Math.Cos(ang) * dist, from.Y + from.Depth, from.Z + 0.5 + Math.Sin(ang) * dist);
                if (!EmptyLand(site)) continue;
                if (NearestHeart(site, out double hd) != null && hd < Config.MinHeartSpacing) continue;
                var crawler = bodies.Where(b => IsCrawlerBody(b) && AiTaskMurmurMarch.GetGoal(b, out _) == null)
                                    .OrderBy(b => b.ServerPos.DistanceTo(site)).FirstOrDefault();
                if (crawler == null) return;
                AiTaskMurmurMarch.SetGoal(crawler, site, "seed");
                sapi.Logger.Notification($"[murmur] mind: crawler {crawler.EntityId} sent to plant a hidden heart at {site.X:0},{site.Z:0}");
                return;
            }
        }

        /// <summary>No people (settlements it sees, or any player) within LurkSettlementDistance.</summary>
        bool EmptyLand(Vec3d at)
        {
            double r = Config.LurkSettlementDistance;
            foreach (var s in settlements)
                if (Math.Abs(s.X - at.X) < r && Math.Abs(s.Z - at.Z) < r && Math.Sqrt((s.X - at.X) * (s.X - at.X) + (s.Z - at.Z) * (s.Z - at.Z)) < r) return false;
            foreach (var p in sapi.World.AllOnlinePlayers)
            {
                var e = p.Entity;
                if (e == null) continue;
                double dx = e.ServerPos.X - at.X, dz = e.ServerPos.Z - at.Z;
                if (dx * dx + dz * dz < r * r) return false;
            }
            return true;
        }

        /// <summary>Something (a canopy, an overhang) above the ground: a hidden spot.</summary>
        bool IsCovered(BlockPos ground)
        {
            int rain = BA.GetRainMapHeightAt(ground.X, ground.Z);
            return rain > ground.Y + 2;
        }
    }
}
