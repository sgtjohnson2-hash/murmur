using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace Murmur
{
    /// <summary>
    /// 0.5.0 (Bill: "Creatures should rise as an infested version of whatever they were, it shouldn't be a new
    /// model but an addition to their model"). Any creature that is fully taken keeps its own body, marked
    /// "murmur:blighted". The client grows blight on its own model (Growths.cs). On the server it gets two
    /// generic AI tasks, so it works for creatures from any mod: hunt (bite the nearest living thing and
    /// infect it, people first; flee tasks are blocked) and march (the mind's orders). It sheds spores like a
    /// carrier. Dragons additionally spit plasma (Dragons.cs).
    /// </summary>
    public partial class MurmurSystem
    {
        readonly HashSet<long> infested = new();
        readonly HashSet<long> hiveAiDone = new();
        int infestCursor;

        static bool IsCrawlerBody(Entity b) => b is EntityMurmur m && m.IsCrawler;

        /// <summary>Every body the mind can order: Murmur creatures and infested creatures with an AI.</summary>
        List<EntityAgent> HiveBodies()
        {
            var list = new List<EntityAgent>();
            foreach (var e in sapi.World.LoadedEntities.Values)
            {
                if (!e.Alive || !(e is EntityAgent a)) continue;
                if (e is EntityMurmur || (IsBlighted(e) && e.GetBehavior<EntityBehaviorTaskAI>() != null && !e.WatchedAttributes.GetBool(TurnedAttr))) list.Add(a);
            }
            return list;
        }

        /// <summary>The creature is taken: same body, new master.</summary>
        void Infest(Entity e)
        {
            e.WatchedAttributes.SetBool(BlightedAttr, true);
            e.WatchedAttributes.SetFloat(InfectionAttr, 1f);
            infected.Remove(e.EntityId);
            HookBlightedDamage(e);
            AddHiveAi(e);
            if (!(e is EntityPlayer)) infested.Add(e.EntityId);
            // a tamed animal or dragon answers to nobody now (Wyrmbond and vanilla ownership attrs)
            e.WatchedAttributes.RemoveAttribute("wyrmbondTamed");
            e.WatchedAttributes.RemoveAttribute("wyrmbondOwnerUid");
            sapi.Logger.Notification($"[murmur] {e.Code} ({e.EntityId}) fully taken at {e.ServerPos.XYZ.AsBlockPos}, rises infested in its own body");
        }

        /// <summary>Adds the hunt and march tasks to a creature's own AI (not saved; added again on load).</summary>
        void AddHiveAi(Entity e)
        {
            if (!(e is EntityAgent agent) || e is EntityMurmur || e is EntityPlayer) return;
            var bh = e.GetBehavior<EntityBehaviorTaskAI>();
            if (bh?.PathTraverser == null || !hiveAiDone.Add(e.EntityId)) return;
            try
            {
                var empty = new JsonObject(new JObject());
                var hunt = new AiTaskMurmurHunt(agent, new JsonObject(JObject.Parse("{ priority: 3.5, slot: 0, mincooldown: 0, maxcooldown: 200 }")), empty);
                var march = new AiTaskMurmurMarch(agent, new JsonObject(JObject.Parse("{ priority: 1.3, slot: 0, movespeed: 0.03 }")), empty);
                bh.TaskManager.AddTask(hunt);
                bh.TaskManager.AddTask(march);
                hunt.AfterInitialize(); march.AfterInitialize();
                // an infested animal does not run away any more
                bh.TaskManager.OnShouldExecuteTask += task =>
                {
                    if (!IsBlighted(e)) return true;
                    AiTaskRegistry.TaskCodes.TryGetValue(task.GetType(), out string code);
                    return code == null || !(code.Contains("flee") || code.Contains("panic") || code.Contains("lookaround"));
                };
                bh.TaskManager.StopTasks();
            }
            catch (Exception ex)
            {
                sapi.Logger.Warning($"[murmur] could not give {e.Code} the hive's AI (it stays infested and sheds spores): {ex.Message}");
            }
        }

        /// <summary>Infested creatures shed spores like carriers. A share of them each tick, to stay cheap.</summary>
        void InfestedTick(float dt)
        {
            if (infested.Count == 0) return;
            BeginWork();
            try
            {
                var ids = infested.ToList();
                int n = Math.Min(ids.Count, (int)Math.Max(8, 48 * LoadFactor));
                for (int i = 0; i < n; i++)
                {
                    long id = ids[(infestCursor + i) % ids.Count];
                    var e = sapi.World.GetEntityById(id);
                    if (e == null) { infested.Remove(id); hiveAiDone.Remove(id); continue; } // unloaded; tracked again on load
                    if (!e.Alive) { infested.Remove(id); hiveAiDone.Remove(id); continue; }
                    CarrierTick(e, dt * ids.Count / n);
                }
                infestCursor = (infestCursor + n) % Math.Max(1, ids.Count);
            }
            finally { EndWork(); }
        }
    
        /// <summary>The nearest living thing an infested body wants: people first, then anything takeable.</summary>
        public Entity PickPrey(Entity hunter, float range)
        {
            Entity best = null; double bestScore = double.MaxValue;
            foreach (var e in sapi.World.GetEntitiesAround(hunter.ServerPos.XYZ, range, range / 2, x => x.Alive && x != hunter && x is EntityAgent))
            {
                if (e is EntityMurmur || IsBlighted(e) || !CanBeInfected(e)) continue;
                if (e is EntityPlayer && IsWilling(e)) continue;
                double score = e.ServerPos.SquareDistanceTo(hunter.ServerPos.XYZ) - (IsPerson(e) ? range * range * 0.5 : 0);
                if (score < bestScore) { bestScore = score; best = e; }
            }
            return best;
        }

        public void InfestedBite(Entity hunter, Entity prey)
        {
            var box = hunter.SelectionBox;
            float dmg = Math.Clamp(1f + box.XSize * box.YSize * 2.5f, 1f, 7f) * Config.InfestedDamageScale;
            prey.ReceiveDamage(new DamageSource { Source = EnumDamageSource.Entity, SourceEntity = hunter, CauseEntity = hunter, Type = EnumDamageType.PiercingAttack }, dmg);
            if (CanBeInfected(prey)) AddInfection(prey, Config.InfestedBiteInfection);
        }
    }
}
