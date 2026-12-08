using System;
using System.Collections.Generic;
using System.Linq;
using Vintagestory.API.Client;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;

namespace Murmur
{
    /// <summary>
    /// Client: blight grows on the creature's OWN model. Works for any entity shape (vanilla, other mods):
    /// at tesselation we clone the shape and hang extra cubes (pustules, spore sacs, tendrils) as children
    /// of its own elements, so they move with its animations. Placement is seeded by the entity id, so a
    /// body always looks the same. Heavily infected living bodies (players too) show the first few growths.
    /// </summary>
    public static class Growths
    {
        public const string TexCode = "murmurgrowth";
        const float PartialAt = 0.6f;
        static ICoreClientAPI capi;

        public static void Start(ICoreClientAPI api)
        {
            capi = api;
            api.Event.OnEntitySpawn += Watch;
            api.Event.OnEntityLoaded += Watch;
        }

        static void Watch(Entity e)
        {
            if (e == null || e.Code?.Domain == "murmur" && !(e is EntityMurmur)) return; // clouds, plasma
            e.WatchedAttributes.RegisterModifiedListener(MurmurSystem.BlightedAttr, () => Refresh(e));
            e.WatchedAttributes.RegisterModifiedListener(MurmurSystem.InfectionAttr, () => Refresh(e));
            Refresh(e);
        }

        public static int LevelOf(Entity e)
        {
            if (e.WatchedAttributes.GetBool(MurmurSystem.BlightedAttr) || e.WatchedAttributes.GetBool(MurmurSystem.TurnedAttr)) return 2;
            if (e is EntityMurmur) return 2;
            return e.WatchedAttributes.GetFloat(MurmurSystem.InfectionAttr) >= PartialAt ? 1 : 0;
        }

        static void Refresh(Entity e)
        {
            try
            {
                int level = LevelOf(e);
                var bh = e.GetBehavior<EntityBehaviorMurmurGrowths>();
                if (bh == null)
                {
                    if (level == 0) return;
                    bh = new EntityBehaviorMurmurGrowths(e);
                    e.AddBehavior(bh);
                }
                if (bh.Level == level) return;
                bh.Level = level;
                e.MarkShapeModified();
            }
            catch (Exception ex) { capi?.Logger.Warning("[murmur] growths for " + e.Code + ": " + ex.Message); }
        }

        /// <summary>Make sure the growth texture is in the entity atlas and known to this entity type.</summary>
        internal static void EnsureTexture(Entity e)
        {
            var textures = e.Properties.Client.Textures;
            if (textures == null || textures.ContainsKey(TexCode)) return;
            var ct = new CompositeTexture(new AssetLocation("murmur", "entity/growth"));
            ct.Bake(capi.Assets);
            capi.EntityTextureAtlas.GetOrInsertTexture(ct.Baked.TextureFilenames[0], out int subId, out _);
            ct.Baked.TextureSubId = subId;
            textures[TexCode] = ct;
        }
    }

    public class EntityBehaviorMurmurGrowths : EntityBehavior
    {
        public int Level;
        public EntityBehaviorMurmurGrowths(Entity entity) : base(entity) { }
        public override string PropertyName() => "murmurgrowths";

        public override void OnTesselation(ref Shape entityShape, string shapePathForLogging, ref bool shapeIsCloned, ref string[] willDeleteElements)
        {
            if (Level <= 0 || entityShape?.Elements == null) return;
            if (entity.World.Side != EnumAppSide.Client) return;
            Growths.EnsureTexture(entity);
            if (!shapeIsCloned) { entityShape = entityShape.Clone(); shapeIsCloned = true; }
            entityShape.TextureSizes[Growths.TexCode] = new[] { 16, 16 };

            // candidate host elements: anything with faces and some size
            var hosts = new List<ShapeElement>();
            foreach (var root in entityShape.Elements)
                root.WalkRecursive(el =>
                {
                    if (el.From == null || el.To == null || !el.HasFaces()) return;
                    if (el.Name != null && el.Name.StartsWith("murmurgrowth")) return;
                    double dx = el.To[0] - el.From[0], dy = el.To[1] - el.From[1], dz = el.To[2] - el.From[2];
                    if (Math.Max(dx, Math.Max(dy, dz)) < 1.5 || dx * dy * dz < 1) return;
                    hosts.Add(el);
                });
            if (hosts.Count == 0) return;

            var rnd = new Random((int)(entity.EntityId * 7919 % int.MaxValue));
            int count = Level >= 2 ? Math.Clamp(hosts.Count / 2 + 4, 6, 16) : Math.Clamp(hosts.Count / 6 + 1, 2, 4);
            // bigger elements are likelier hosts
            double[] w = hosts.Select(h => Math.Sqrt(Vol(h))).ToArray();
            double total = w.Sum();
            for (int i = 0; i < count; i++)
            {
                double pick = rnd.NextDouble() * total; int k = 0;
                while (k < hosts.Count - 1 && (pick -= w[k]) > 0) k++;
                AddGrowth(hosts[k], rnd, i);
            }
        }

        static double Vol(ShapeElement el) => (el.To[0] - el.From[0]) * (el.To[1] - el.From[1]) * (el.To[2] - el.From[2]);

        static void AddGrowth(ShapeElement host, Random rnd, int n)
        {
            double sx = host.To[0] - host.From[0], sy = host.To[1] - host.From[1], sz = host.To[2] - host.From[2];
            double size = Math.Clamp(Math.Min(sx, Math.Min(sy, sz)) * (0.35 + rnd.NextDouble() * 0.3), 0.6, 4);
            // a face of the host (child coordinates are relative to the host's From); mostly top and sides
            int face = rnd.Next(10) switch { 0 or 1 or 2 => 1, 3 or 4 => 0, 5 or 6 => 2, 7 => 3, 8 => 4, _ => 5 };
            double cx = rnd.NextDouble() * sx, cy = rnd.NextDouble() * sy, cz = rnd.NextDouble() * sz;
            double out1 = size * 0.55;
            switch (face)
            {
                case 0: cx = sx + out1 - size / 2; break;   // +X
                case 1: cy = sy + out1 - size / 2; break;   // +Y
                case 2: cz = sz + out1 - size / 2; break;   // +Z
                case 3: cx = -out1 + size / 2; break;       // -X
                case 4: cz = -out1 + size / 2; break;       // -Z
                default: cy = -out1 + size / 2; break;      // -Y
            }
            int kind = rnd.Next(3);
            ShapeElement g;
            if (kind == 2)
            {
                // tendril: thin and long, leaning out from its root
                double len = size * (2 + rnd.NextDouble() * 1.5), t = Math.Max(0.4, size * 0.3);
                g = Cube($"murmurgrowth{n}", cx - t / 2, cy, cz - t / 2, t, len, t, rnd, 0.0);
                g.RotationOrigin = new[] { cx, cy, cz };
                g.RotationX = rnd.Next(-55, 56); g.RotationZ = rnd.Next(-55, 56);
                if (face == 4 || face == 5) g.RotationX += 180;
            }
            else
            {
                g = Cube($"murmurgrowth{n}", cx - size / 2, cy - size / 2, cz - size / 2, size, size, size, rnd, kind == 0 ? 0.2 : 0.5);
                g.RotationOrigin = new[] { cx, cy, cz };
                g.RotationY = rnd.Next(0, 90);
                if (kind == 1)
                {
                    // spore sac: a glowing bulb on a stalk
                    double s2 = size * 0.6;
                    var bulb = Cube($"murmurgrowth{n}b", size / 2 - s2 / 2, size * 0.8, size / 2 - s2 / 2, s2, s2, s2, rnd, 0.75);
                    foreach (var f in bulb.Faces.Values) f.Glow = 60;
                    g.Children = new[] { bulb };
                    bulb.ParentElement = g;
                }
            }
            g.ParentElement = host;
            host.Children = host.Children == null ? new[] { g } : host.Children.Append(g).ToArray();
            g.SetJointIdRecursive(host.JointId);
            g.TrimTextureNamesAndResolveFaces();
        }

        /// <summary>vOff picks a band of the 16x16 growth texture: 0 flesh, 0.5 pustule, 0.75 glow.</summary>
        static ShapeElement Cube(string name, double x, double y, double z, double w, double h, double d, Random rnd, double vOff)
        {
            var el = new ShapeElement
            {
                Name = name,
                From = new[] { x, y, z },
                To = new[] { x + w, y + h, z + d },
                Faces = new Dictionary<string, ShapeElementFace>()
            };
            float v0 = (float)(vOff * 16);
            foreach (var f in new[] { "north", "east", "south", "west", "up", "down" })
            {
                float u0 = rnd.Next(0, 8);
                el.Faces[f] = new ShapeElementFace { Texture = "#" + Growths.TexCode, Uv = new[] { u0, v0, u0 + 4f + (float)rnd.NextDouble() * 4f, Math.Min(16f, v0 + 4f) } };
            }
            return el;
        }
    }
}
