using System.Linq;
using System.Text;
using Vintagestory.API.Common;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;

namespace Murmur
{
    /// <summary>/murmur admin commands (needs controlserver).</summary>
    static class Commands
    {
        public static void Register(ICoreServerAPI api, MurmurSystem sys)
        {
            api.ChatCommands.Create("murmur")
                .WithDescription("The Murmur blight: list, seed, burn, purge, stats")
                .RequiresPrivilege(Privilege.controlserver)
                .BeginSubCommand("list")
                    .WithDescription("List living hearts")
                    .HandleWith(args =>
                    {
                        if (sys.Hearts.Count == 0) return TextCommandResult.Success("No living hearts.");
                        var sb = new StringBuilder();
                        var spawn = api.World.DefaultSpawnPosition.AsBlockPos;
                        foreach (var h in sys.Hearts)
                            sb.AppendLine($"Heart at {h.X - spawn.X}, {h.Y}, {h.Z - spawn.Z} (relative to spawn) hp {h.Hp:0}/{sys.Config.HeartMaxHealth:0}, biomass {h.Biomass}, radius {sys.CurrentRadius(h)}, pods {h.Pods.Count}, towers {h.Towers.Count(t => t.Complete)}/{h.Towers.Count}{(h.Prime ? $", PRIME, buried {h.Depth} deep" : "")}");
                        return TextCommandResult.Success(sb.ToString());
                    })
                .EndSubCommand()
                .BeginSubCommand("seed")
                    .RequiresPlayer()
                    .WithDescription("Plant a heart on the block you are standing on (ignores caps)")
                    .HandleWith(args =>
                    {
                        var p = args.Caller.Entity.ServerPos;
                        var ground = new BlockPos((int)System.Math.Floor(p.X), (int)System.Math.Floor(p.Y - 0.1), (int)System.Math.Floor(p.Z), p.Dimension);
                        // put it two blocks in front so you are not standing in it
                        var look = p.GetViewVector();
                        ground.X += (int)System.Math.Round(look.X * 3);
                        ground.Z += (int)System.Math.Round(look.Z * 3);
                        ground.Y = api.World.BlockAccessor.GetTerrainMapheightAt(ground);
                        return sys.TryCreateHeart(ground, true, out string why)
                            ? TextCommandResult.Success("A heart takes root in front of you.")
                            : TextCommandResult.Error("Could not plant: " + why);
                    })
                .EndSubCommand()
                .BeginSubCommand("burn")
                    .RequiresPlayer()
                    .WithDescription("Kill the nearest heart as if burnt")
                    .HandleWith(args =>
                    {
                        var h = sys.NearestHeart(args.Caller.Entity.ServerPos.XYZ, out double d);
                        if (h == null) return TextCommandResult.Error("No hearts.");
                        sys.Ignite(h.Pos, args.Caller.Player?.PlayerUID);
                        sys.KillHeart(h, "admin burn");
                        return TextCommandResult.Success($"Burnt the heart {d:0} blocks away.");
                    })
                .EndSubCommand()
                .BeginSubCommand("tower")
                    .RequiresPlayer()
                    .WithDescription("Finish a spore tower at the nearest heart right now (testing)")
                    .HandleWith(args =>
                    {
                        var h = sys.NearestHeart(args.Caller.Entity.ServerPos.XYZ, out _);
                        if (h == null) return TextCommandResult.Error("No hearts.");
                        return TextCommandResult.Success(sys.DebugForceTower(h));
                    })
                .EndSubCommand()
                .BeginSubCommand("cloud")
                    .RequiresPlayer()
                    .WithDescription("Release a spore cloud above you (testing)")
                    .HandleWith(args =>
                    {
                        var at = args.Caller.Entity.ServerPos.XYZ.Add(0, 3, 0);
                        return sys.SpawnCreature("sporecloud", at, null, ignoreCreatureCap: true) != null
                            ? TextCommandResult.Success("A cloud of spores drifts loose.")
                            : TextCommandResult.Error("Could not spawn the cloud.");
                    })
                .EndSubCommand()
                .BeginSubCommand("mind")
                    .WithDescription("What the hive mind wants, fears and hates right now (works from the console)")
                    .HandleWith(args =>
                    {
                        var m = sys.Mind;
                        var sb = new StringBuilder();
                        sb.AppendLine($"Goal: {m.Goal}{(m.GoalPlace != null ? " -> " + m.GoalPlace : "")}  hunger {m.Hunger:0.00}  fear {m.Fear:0.00}  wrath {m.Wrath:0.00}  load factor {sys.LoadFactor:0.00}");
                        var prime = sys.Hearts.FirstOrDefault(h => h.Prime);
                        sb.AppendLine($"Phase: {m.Phase}{(m.PhaseWhy != null ? " (" + m.PhaseWhy + ")" : "")}" + (prime != null ? $"  prime heart at {prime.X},{prime.Y},{prime.Z} depth {prime.Depth}/{sys.Config.PrimeBurrowDepth}" : ""));
                        foreach (var g in m.Grudges.OrderByDescending(x => x.Value.Score).Take(5))
                            sb.AppendLine($"  grudge: {g.Value.Name} {g.Value.Score:0.0} (hearts burned {g.Value.Burned})");
                        foreach (var s in sys.Settlements.Take(6))
                            sb.AppendLine($"  sees: {s.Name}, {s.Souls} souls ({s.Infected} carriers) at {s.X:0},{s.Z:0}");
                        sb.AppendLine($"  heard by {m.Heard.Count} players, {m.TruceUntil.Count} truces");
                        return TextCommandResult.Success(sb.ToString());
                    })
                .EndSubCommand()
                .BeginSubCommand("phase")
                    .WithDescription("Force the mind to lurk (hide) or rise (attack), for testing")
                    .WithArgs(api.ChatCommands.Parsers.WordRange("phase", "lurk", "rise"))
                    .HandleWith(args => TextCommandResult.Success(sys.ForcePhase((string)args[0])))
                .EndSubCommand()
                .BeginSubCommand("purge")
                    .WithDescription("Kill every heart (rot left behind withers over time)")
                    .HandleWith(args => TextCommandResult.Success($"Killed {sys.PurgeAll()} hearts."))
                .EndSubCommand()
                .BeginSubCommand("stats")
                    .RequiresPlayer()
                    .WithDescription("Counts")
                    .HandleWith(args =>
                    {
                        int creatures = api.World.LoadedEntities.Values.Count(e => e.Alive && MurmurSystem.IsMurmurEntity(e));
                        float mine = MurmurSystem.InfectionOf(args.Caller.Entity);
                        return TextCommandResult.Success($"Hearts {sys.Hearts.Count}/{sys.Config.MaxHearts}, towers {sys.TowerCount}, spore clouds {sys.CloudCount}/{sys.Config.MaxClouds}, creatures loaded {creatures}/{sys.Config.MaxCreaturesTotal}, infected tracked {sys.InfectedCount}, tree queue {sys.TreeQueueSize}, burn queue {sys.BurnQueueSize}, your infection {mine:P0}");
                    })
                .EndSubCommand();
        }
    }
}
