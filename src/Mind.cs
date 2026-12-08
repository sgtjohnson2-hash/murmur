using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.GameContent;

namespace Murmur
{
    public class Grudge
    {
        public string Name;
        public float Score;
        public int Burned;
        public double LastX, LastZ;
    }

    /// <summary>What the one mind remembers between restarts.</summary>
    public class MindState
    {
        public float Hunger = 0.5f, Fear, Wrath;
        public Dictionary<string, Grudge> Grudges = new();
        public HashSet<string> Heard = new();
        public Dictionary<string, long> TruceUntil = new();   // player uid -> unix seconds
        public string Goal = "grow";
        /// <summary>"lurk": hide, spread quietly, plant hearts in empty land. "rise": raid and build towers.</summary>
        public string Phase = "lurk";
        public string PhaseWhy;
        public long PhaseSinceUnix;
        public string GoalPlace;
        public double GoalX, GoalZ;
    }

    /// <summary>A cluster of people the mind can see (within reach of its colonies).</summary>
    public class Settlement
    {
        public double X, Y, Z;
        public int Souls, Infected;
        public string Name;
        public string GrudgeKey;
        public List<IServerPlayer> Players = new();
        [JsonIgnore] public Vec3d Center => new Vec3d(X, Y, Z);
    }

    /// <summary>
    /// The Murmur's single mind. Every heart, thrall, crawler, tower and cloud is one body of it.
    /// It has three drives: Hunger (grow, take), Fear (it has lost hearts to fire) and Wrath (it remembers
    /// who burned it). Every few seconds it looks at the people near its colonies and picks one goal:
    /// defend a burning heart, raid a settlement, plant a heart toward one, hide, or simply grow toward food.
    /// It times spore clouds for when the wind blows at people and speaks to whoever has its spores in them.
    /// All of it scales with the shared load governor.
    /// </summary>
    public partial class MurmurSystem
    {
        MindState mind = new MindState();
        public MindState Mind => mind;
        List<Settlement> settlements = new();
        public IReadOnlyList<Settlement> Settlements => settlements;
        long nextThinkMs, lastBirthMs = -999999999;
        readonly Stopwatch watch = new Stopwatch();
        double spentMs;
        long lastReportMs;
        readonly List<(string name, Vec3d pos, long ms)> recentTurned = new();
        Regex[] peopleGlobs;

        // ---------------- load governor (shared with the Holy Order and other faction mods) ----------------
        /// <summary>0..1 headroom from the shared governor; 1 if no governor is installed.</summary>
        public double LoadFactor
        {
            get
            {
                try
                {
                    if (sapi.ObjectCache.TryGetValue("holyorder.governor.factor", out object o) && o is Func<double> f)
                        return Math.Clamp(f(), 0, 1);
                }
                catch { }
                return 1;
            }
        }

        void BeginWork() => watch.Restart();
        void EndWork() { watch.Stop(); spentMs += watch.Elapsed.TotalMilliseconds; }

        void ReportLoad()
        {
            long now = Now;
            if (now - lastReportMs < 1000) return;
            lastReportMs = now;
            try
            {
                if (sapi.ObjectCache.TryGetValue("holyorder.governor.report", out object o) && o is Action<string, double> report)
                    report("murmur", spentMs);
            }
            catch { }
            spentMs = 0;
        }

        // ---------------- people ----------------
        bool IsPerson(Entity e)
        {
            if (e is EntityPlayer) return true;
            if (!(e is EntityAgent) || e.Code == null || e.Code.Domain == Domain) return false;
            peopleGlobs ??= Config.PeopleCodes.Select(g => new Regex("^" + Regex.Escape(g.Contains(':') ? g : "*:" + g).Replace("\\*", ".*") + "$", RegexOptions.IgnoreCase)).ToArray();
            string code = e.Code.ToString();
            foreach (var r in peopleGlobs) if (r.IsMatch(code)) return true;
            return false;
        }

        static string GrudgeKeyOf(Entity e)
        {
            if (e is EntityPlayer ep) return "player:" + ep.PlayerUID;
            return "faction:" + e.Code?.Domain;
        }

        static string NameOf(Entity e)
        {
            if (e is EntityPlayer ep) return ep.Player?.PlayerName ?? "someone";
            string n = e.WatchedAttributes.GetString("wyrmbondName") ?? e.GetBehavior<EntityBehaviorNameTag>()?.DisplayName;
            if (!string.IsNullOrEmpty(n)) return n;
            return e.Code?.Domain == "holyorder" ? "a knight of the Order" : Vintagestory.API.Config.Lang.Get("item-creature-" + e.Code?.Path);
        }

        /// <summary>Who lit the fire at pos: a player by uid, else the nearest person within 10 blocks.</summary>
        void RecordBurner(BlockPos pos, string byPlayerUid, HeartData h)
        {
            Entity who = null;
            if (byPlayerUid != null) who = sapi.World.PlayerByUid(byPlayerUid)?.Entity;
            who ??= sapi.World.GetNearestEntity(pos.ToVec3d().Add(0.5, 0.5, 0.5), 10, 6, e => e.Alive && IsPerson(e));
            if (who == null) return;
            string key = GrudgeKeyOf(who);
            if (!mind.Grudges.TryGetValue(key, out var g)) mind.Grudges[key] = g = new Grudge { Name = who is EntityPlayer ? NameOf(who) : (who.Code.Domain == "holyorder" ? "the Order" : NameOf(who)) };
            g.Score = Math.Min(10, g.Score + 0.05f);
            g.LastX = who.ServerPos.X; g.LastZ = who.ServerPos.Z;
            if (h != null) h.LastBurner = key;
            // a willing carrier or a truce-holder who burns us has lied
            if (who is EntityPlayer ep && ep.Player is IServerPlayer sp) OnPlayerBurned(sp);
        }

        void OnHeartLost(HeartData h)
        {
            mind.Fear = Math.Min(1, mind.Fear + 0.35f);
            if (h.Prime) h.Prime = false; // a new seat is chosen at the next thought
            if (Lurking) Rise("a heart was burned out");
            if (h.LastBurner != null && mind.Grudges.TryGetValue(h.LastBurner, out var g)) { g.Score = Math.Min(10, g.Score + 1); g.Burned++; }
            VoiceToNearby(h.Pos.ToVec3d(), 80, "grief", null);
        }

        void OnCreatureTurned(Entity victim)
        {
            recentTurned.Add((NameOf(victim), victim.ServerPos.XYZ, Now));
            if (recentTurned.Count > 16) recentTurned.RemoveAt(0);
            mind.Hunger = Math.Max(0, mind.Hunger - 0.05f);
        }

        // ---------------- thinking ----------------
        void MindTick(float dt)
        {
            if (!Config.MindEnabled || sapi == null) return;
            long now = Now;
            if (now < nextThinkMs) return;
            double factor = LoadFactor;
            nextThinkMs = now + (long)(Config.MindThinkSeconds * 1000 / Math.Max(0.25, factor));
            BeginWork();
            try { Think(factor); }
            catch (Exception e) { sapi.Logger.Error("[murmur] mind: " + e); }
            finally { EndWork(); }
        }

        void Perceive()
        {
            settlements.Clear();
            if (hearts.Count == 0) return;
            var cells = new Dictionary<long, Settlement>();
            int reach = Config.RaidRange + Config.MaxTerritoryRadius;
            foreach (var e in sapi.World.LoadedEntities.Values)
            {
                if (!e.Alive || !IsPerson(e)) continue;
                if (e is EntityPlayer ep && ep.Player?.WorldData?.CurrentGameMode != EnumGameMode.Survival) continue;
                var p = e.ServerPos;
                bool near = false;
                foreach (var h in hearts.Values) { if (Math.Abs(p.X - h.X) < reach && Math.Abs(p.Z - h.Z) < reach) { near = true; break; } }
                if (!near) continue;
                long key = ((long)Math.Floor(p.X / 48) << 32) ^ (long)(uint)(int)Math.Floor(p.Z / 48);
                if (!cells.TryGetValue(key, out var s)) cells[key] = s = new Settlement();
                s.X += p.X; s.Y += p.Y; s.Z += p.Z; s.Souls++;
                if (InfectionOf(e) >= Config.CarrierThreshold) s.Infected++;
                if (e is EntityPlayer pl && pl.Player is IServerPlayer sp) s.Players.Add(sp);
                if (s.Name == null || e is EntityPlayer) { s.Name = e is EntityPlayer ? NameOf(e) + "'s camp" : (e.Code.Domain == "holyorder" ? "the Order's hall" : "the camp of " + NameOf(e)); s.GrudgeKey = GrudgeKeyOf(e); }
            }
            foreach (var s in cells.Values)
            {
                s.X /= s.Souls; s.Y /= s.Souls; s.Z /= s.Souls;
                if (s.Souls >= Config.MinSettlementSouls || s.Players.Count > 0) settlements.Add(s);
            }
        }

        void Think(double factor)
        {
            Perceive();
            // drives
            mind.Hunger = Math.Min(1, mind.Hunger + 0.01f);
            mind.Fear *= 0.97f;
            foreach (var g in mind.Grudges.Values) g.Score *= 0.997f;
            mind.Wrath = mind.Grudges.Count == 0 ? 0 : mind.Grudges.Values.Max(g => g.Score) / 10f;
            long unix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            foreach (var k in mind.TruceUntil.Where(kv => kv.Value < unix).Select(kv => kv.Key).ToList()) mind.TruceUntil.Remove(k);

            var bodies = sapi.World.LoadedEntities.Values.OfType<EntityMurmur>().Where(e => e.Alive).ToList();

            // 0) the prime heart digs itself in; the mind decides whether it is still time to hide
            EnsurePrime();
            var prime = PrimeHeart;
            if (prime != null) TryBurrow(prime);
            UpdatePhase(prime);

            // 1) defend a burning heart
            var burning = hearts.Values.FirstOrDefault(h => Now < h.BurningUntilMs && Loaded(h.Pos));
            if (burning != null)
            {
                SetGoal("defend", burning.Pos.ToVec3d(), "its burning heart");
                foreach (var b in bodies)
                    if (b.ServerPos.DistanceTo(burning.Pos.ToVec3d()) < 64 && b.ServerPos.DistanceTo(burning.Pos.ToVec3d()) > 6)
                        AiTaskMurmurMarch.SetGoal(b, burning.Pos.ToVec3d().Add(0.5, 0, 0.5), "defend");
                BiasGrowth(null, false);
                return;
            }

            // 2) hide when it has been hurt badly
            if (mind.Fear > 0.6f)
            {
                SetGoal("hide", null, null);
                BiasGrowth(null, true);
                return;
            }

            // 2b) lurk: no raids, no towers, quiet growth away from people, new hearts in empty land
            if (Lurking)
            {
                LurkThink(bodies);
                return;
            }

            // 3) raid the most wanted settlement in reach
            Settlement best = null; double bestScore = 0; HeartData bestHeart = null; double bestDist = 0;
            foreach (var s in settlements)
            {
                if (s.Players.Any(p => mind.TruceUntil.ContainsKey(p.PlayerUID))) continue;
                var h = NearestHeart(s.Center, out double d);
                if (h == null || d > Config.RaidRange + Radius(h)) continue;
                float grudge = s.GrudgeKey != null && mind.Grudges.TryGetValue(s.GrudgeKey, out var g) ? g.Score : 0;
                double score = Math.Min(s.Souls, 20) * 0.15 + grudge * 0.8 + mind.Hunger * 1.5 + mind.Wrath * 2 - d / 80 - s.Infected * 0.1;
                if (score > bestScore) { bestScore = score; best = s; bestHeart = h; bestDist = d; }
            }
            BiasGrowth(best?.Center, false);

            if (best != null && bestScore > 1.2)
            {
                var idle = bodies.Where(b => AiTaskMurmurMarch.GetGoal(b, out _) == null && b.ServerPos.DistanceTo(best.Center) < Config.RaidRange + 32)
                                 .OrderBy(b => b.IsCrawler ? 1 : 0).ThenBy(b => b.ServerPos.DistanceTo(best.Center)).ToList();
                int party = (int)Math.Ceiling(Config.MaxRaidParty * Math.Max(0.25, factor));
                if (idle.Count >= 2)
                {
                    foreach (var b in idle.Take(party)) AiTaskMurmurMarch.SetGoal(b, best.Center, "raid");
                    SetGoal("raid", best.Center, best.Name);
                    sapi.Logger.Notification($"[murmur] mind: raid on {best.Name} ({best.Souls} souls) with {Math.Min(party, idle.Count)} bodies");
                }
                else SetGoal("grow", best.Center, best.Name);
            }
            else SetGoal("grow", best?.Center, best?.Name);

            // 4) plant a heart toward food
            if (best != null && mind.Hunger > 0.4f && hearts.Count < Config.MaxHearts && BirthAllowed())
            {
                double dist = bestDist - Config.SeedStandoff;
                if (dist >= Config.MinHeartSpacing)
                {
                    var from = bestHeart.Pos.ToVec3d();
                    var dir = best.Center.SubCopy(from); dir.Y = 0;
                    double len = Math.Max(1, Math.Sqrt(dir.X * dir.X + dir.Z * dir.Z));
                    var site = from.AddCopy(dir.X / len * dist, 0, dir.Z / len * dist);
                    var crawler = bodies.Where(b => b.IsCrawler && AiTaskMurmurMarch.GetGoal(b, out _) == null)
                                        .OrderBy(b => b.ServerPos.DistanceTo(site)).FirstOrDefault();
                    if (crawler != null)
                    {
                        AiTaskMurmurMarch.SetGoal(crawler, site, "seed");
                        sapi.Logger.Notification($"[murmur] mind: crawler {crawler.EntityId} sent to plant a heart toward {best.Name}");
                    }
                }
            }
        }

        void SetGoal(string kind, Vec3d at, string place)
        {
            mind.Goal = kind; mind.GoalPlace = place;
            mind.GoalX = at?.X ?? 0; mind.GoalZ = at?.Z ?? 0;
        }

        /// <summary>Lean every heart's spread toward food, or away from those who burned it.</summary>
        void BiasGrowth(Vec3d toward, bool away)
        {
            foreach (var h in hearts.Values)
            {
                h.BiasX = h.BiasZ = 0;
                if (away)
                {
                    var g = mind.Grudges.Values.OrderByDescending(x => x.Score).FirstOrDefault();
                    if (g == null) continue;
                    double dx = h.X - g.LastX, dz = h.Z - g.LastZ, l = Math.Sqrt(dx * dx + dz * dz);
                    if (l > 1) { h.BiasX = dx / l; h.BiasZ = dz / l; }
                }
                else if (toward != null && mind.Hunger > 0.3f)
                {
                    double dx = toward.X - h.X, dz = toward.Z - h.Z, l = Math.Sqrt(dx * dx + dz * dz);
                    if (l > 1 && l < Radius(h) * 2 + 96) { h.BiasX = dx / l; h.BiasZ = dz / l; }
                }
            }
        }

        /// <summary>Spread with a lean: draw two candidates, keep the one that points along the heart's bias.</summary>
        BlockPos PickSpreadTarget(HeartData h)
        {
            var a = FrontierStep(h) ?? Walk(h, false);
            if (h.BiasX == 0 && h.BiasZ == 0) return a;
            var b = FrontierStep(h) ?? Walk(h, false);
            if (a == null) return b;
            if (b == null) return a;
            double sa = (a.X - h.X) * h.BiasX + (a.Z - h.Z) * h.BiasZ;
            double sb = (b.X - h.X) * h.BiasX + (b.Z - h.Z) * h.BiasZ;
            return sb > sa ? b : a;
        }

        bool BirthAllowed() => Now - lastBirthMs >= Config.MinMinutesBetweenHeartBirths * 60000;

        /// <summary>A marching body reached its goal.</summary>
        public void OnBodyArrived(Entity body)
        {
            var goal = AiTaskMurmurMarch.GetGoal(body, out string why);
            AiTaskMurmurMarch.ClearGoal(body);
            if (why == "seed" && body is EntityMurmur crawler && crawler.Alive && (!Lurking || EmptyLand(crawler.ServerPos.XYZ)))
            {
                var p = crawler.ServerPos;
                var ground = new BlockPos((int)Math.Floor(p.X), (int)Math.Floor(p.Y - 0.1), (int)Math.Floor(p.Z), p.Dimension);
                if (TryCreateHeart(ground, false, out string whyNot, "planted by the mind"))
                    crawler.Die(EnumDespawnReason.Removed);
                else sapi.Logger.Notification($"[murmur] mind: seeding failed ({whyNot})");
            }
        }

        /// <summary>Clouds wait for a wind that carries them at people.</summary>
        bool WindAimsAtPeople(TowerData t, out bool anyoneNear)
        {
            anyoneNear = false;
            var top = t.Top.ToVec3d();
            var wind = BA.GetWindSpeedAt(top);
            double wl = wind == null ? 0 : Math.Sqrt(wind.X * wind.X + wind.Z * wind.Z);
            foreach (var s in settlements)
            {
                double dx = s.X - top.X, dz = s.Z - top.Z, d = Math.Sqrt(dx * dx + dz * dz);
                if (d > 200 || d < 1) continue;
                anyoneNear = true;
                if (wl < 0.05) continue;
                double cos = (dx * wind.X + dz * wind.Z) / (d * wl);
                if (cos >= Math.Cos(Config.CloudWindAimDegrees * Math.PI / 180)) return true;
            }
            return false;
        }

        // ---------------- willing carriers ----------------
        public const string WillingAttr = "murmur:willingUntil";
        readonly HashSet<long> hookedIds = new();

        static bool IsWilling(Entity e) => e != null && e.WatchedAttributes.GetLong(WillingAttr) > DateTimeOffset.UtcNow.ToUnixTimeSeconds();

        /// <summary>Murmur creatures do no harm to those who said yes.</summary>
        void HookWillingDamage(Entity e)
        {
            var hb = e?.GetBehavior<EntityBehaviorHealth>();
            if (hb == null || !hookedIds.Add(e.EntityId)) return;
            hb.onDamaged += (dmg, src) =>
            {
                var from = src?.CauseEntity ?? src?.SourceEntity;
                return from is EntityMurmur && IsWilling(e) ? 0 : dmg;
            };
        }

        public void MakeWilling(Entity e)
        {
            e.WatchedAttributes.SetLong(WillingAttr, DateTimeOffset.UtcNow.ToUnixTimeSeconds() + (long)(Config.WillingMinutes * 60));
            HookWillingDamage(e);
            if (InfectionOf(e) < Config.CarrierThreshold + 0.05f) AddInfection(e, Config.CarrierThreshold + 0.05f - InfectionOf(e));
        }
    }
}
