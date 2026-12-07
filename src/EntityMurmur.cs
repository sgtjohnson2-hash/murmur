using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.MathTools;
using Vintagestory.GameContent;

namespace Murmur
{
    /// <summary>
    /// Entity class for every Murmur creature (thrall, crawler).
    /// - Takes extra damage from fire, less from everything else.
    /// - A hit with a lit torch sets it alight.
    /// - Its melee hits carry infection.
    /// - Killed by anything but fire, it may burst into a crawler.
    /// - Crawlers far from any heart may root and become a new heart.
    /// </summary>
    public class EntityMurmur : EntityAgent, IMeleeAttackListener
    {
        public const string HeartKeyAttr = "murmur:heart";
        long lastSeedCheckMs;

        public bool IsCrawler => Code?.Path?.StartsWith("crawler") == true;

        public override bool ReceiveDamage(DamageSource damageSource, float damage)
        {
            var sys = MurmurSystem.Instance;
            if (sys != null && World.Side == EnumAppSide.Server && damageSource != null)
            {
                if (damageSource.Type == EnumDamageType.Fire)
                {
                    damage *= sys.Config.FireDamageMultiplier;
                }
                else if (damageSource.Type != EnumDamageType.Heal)
                {
                    damage *= sys.Config.NonFireDamageMultiplier;
                    Entity attacker = damageSource.CauseEntity ?? damageSource.SourceEntity;
                    if (attacker is EntityAgent agent && sys.HoldsIgnitingItem(agent))
                    {
                        Ignite();
                        damage *= sys.Config.FireDamageMultiplier;
                    }
                }
            }
            return base.ReceiveDamage(damageSource, damage);
        }

        public void DidAttack(Entity targetEntity)
        {
            if (World.Side != EnumAppSide.Server) return;
            MurmurSystem.Instance?.AddInfection(targetEntity, MurmurSystem.Instance.Config.InfectionPerHit);
        }

        public override void Die(EnumDespawnReason reason = EnumDespawnReason.Death, DamageSource damageSourceForDeath = null)
        {
            bool wasAlive = Alive;
            base.Die(reason, damageSourceForDeath);
            if (!wasAlive || reason != EnumDespawnReason.Death || World.Side != EnumAppSide.Server) return;

            var sys = MurmurSystem.Instance;
            if (sys == null) return;
            bool byFire = IsOnFire || damageSourceForDeath?.Type == EnumDamageType.Fire;
            if (!byFire && !IsCrawler && World.Rand.NextDouble() < sys.Config.NonFireDeathCrawlerChance)
            {
                sys.SpawnCreature("crawler", ServerPos.XYZ, WatchedAttributes.GetString(HeartKeyAttr));
            }
        }

        public override void OnGameTick(float dt)
        {
            base.OnGameTick(dt);
            if (World.Side != EnumAppSide.Server || !Alive || !IsCrawler) return;
            long now = World.ElapsedMilliseconds;
            if (now - lastSeedCheckMs < 30000) return;
            lastSeedCheckMs = now;
            MurmurSystem.Instance?.TryCrawlerSeed(this);
        }
    }
}
