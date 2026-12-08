using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Vintagestory.API.Common;
using Vintagestory.API.Common.Entities;
using Vintagestory.API.Config;
using Vintagestory.API.Datastructures;
using Vintagestory.API.MathTools;
using Vintagestory.API.Server;
using Vintagestory.API.Util;

namespace Murmur
{
    /// <summary>
    /// The Murmur speaks through its spores. Only to those who carry them (infected), stand in a cloud, or stand
    /// near a heart; only to that one listener; never more often than every 45-240 s each. Some lines are
    /// questions: the listener answers "yes" or "no" in normal chat within 90 s, and the answer is kept private.
    /// NPCs can hear it too: other mods subscribe through sapi.ObjectCache (see README) and may answer for them.
    /// </summary>
    public partial class MurmurSystem
    {
        Dictionary<string, string[]> lines = new();
        readonly Dictionary<string, long> nextLineMs = new();          // listener key -> ms
        readonly Dictionary<string, (string kind, long expires, string place)> pending = new();
        readonly Dictionary<long, long> npcNextMs = new();
        static readonly HashSet<string> Yes = new() { "yes", "y", "aye", "yeah", "yea", "i will", "yes.", "yes!" };
        static readonly HashSet<string> No = new() { "no", "n", "nay", "never", "no.", "no!", "never!" };

        public const string ListenersKey = "murmur.voice.listeners";   // List<Action<long entityId, string kind, string text>>
        public const string AnswerKey = "murmur.answer";               // Action<long entityId, string kind, bool yes>

        void StartVoice(ICoreServerAPI api)
        {
            api.Event.PlayerChat += OnPlayerChat;
            api.Event.PlayerNowPlaying += p => { if (p.Entity != null && IsWilling(p.Entity)) HookWillingDamage(p.Entity); };
            api.ObjectCache[ListenersKey] = new List<Action<long, string, string>>();
            api.ObjectCache[AnswerKey] = (Action<long, string, bool>)NpcAnswer;
            api.Event.RegisterGameTickListener(VoiceTick, 3000);
        }

        bool linesLoaded;

        void LoadLines()
        {
            linesLoaded = true;
            try
            {
                var asset = sapi.Assets.TryGet(new AssetLocation(Domain, "config/voice.json"));
                if (asset != null) lines = asset.ToObject<Dictionary<string, string[]>>();
                else sapi.Logger.Warning("[murmur] voice.json missing; the Murmur stays silent");
            }
            catch (Exception e) { sapi.Logger.Error("[murmur] voice.json: " + e.Message); }
        }

        string Line(string kind, IDictionary<string, string> vars)
        {
            if (!linesLoaded) LoadLines();
            if (!lines.TryGetValue(kind, out var arr) || arr.Length == 0) return null;
            string s = arr[rand.Next(arr.Length)];
            if (vars != null) foreach (var kv in vars) s = s.Replace("{" + kv.Key + "}", kv.Value ?? "");
            return s;
        }

        void Say(IServerPlayer p, string text)
        {
            if (text == null) return;
            p.SendMessage(GlobalConstants.GeneralChatGroup, $"<font color=\"{Config.VoiceColor}\"><i>{text}</i></font>", EnumChatType.Notification);
        }

        bool InCloud(Entity e)
        {
            float r = Config.CloudRadius + 1;
            return sapi.World.GetEntitiesAround(e.ServerPos.XYZ, r, r + 2, x => x is EntitySporeCloud && x.Alive).Length > 0;
        }

        bool Hears(Entity e, out bool cloud)
        {
            cloud = false;
            if (InfectionOf(e) >= Config.VoiceMinInfection) return true;
            if (InCloud(e)) { cloud = true; return true; }
            if (Lurking) return false; // while it hides, standing near a heart tells you nothing
            var h = NearestHeart(e.ServerPos.XYZ, out double d);
            return h != null && d <= Config.VoiceHeartRange;
        }

        long Cooldown(Entity e)
        {
            float t = Math.Clamp(InfectionOf(e), 0, 1);
            return (long)(1000 * (Config.VoiceMaxSeconds + (Config.VoiceMinSeconds - Config.VoiceMaxSeconds) * t) * (0.8 + rand.NextDouble() * 0.4) * (Lurking ? 2 : 1));
        }

        void VoiceTick(float dt)
        {
            if (!Config.VoiceEnabled || sapi == null) return;
            BeginWork();
            try
            {
                long now = Now;
                foreach (var p in sapi.World.AllOnlinePlayers.OfType<IServerPlayer>())
                {
                    var e = p.Entity;
                    if (e == null || !e.Alive || p.WorldData.CurrentGameMode != EnumGameMode.Survival) continue;
                    if (pending.TryGetValue(p.PlayerUID, out var q) && now < q.expires) continue;
                    if (!Hears(e, out bool cloud)) continue;
                    if (nextLineMs.TryGetValue(p.PlayerUID, out long next) && now < next) continue;
                    nextLineMs[p.PlayerUID] = now + Cooldown(e);
                    SpeakTo(p, cloud);
                }
                VoiceToNpcs(now);
            }
            finally { EndWork(); }
        }

        void SpeakTo(IServerPlayer p, bool inCloud)
        {
            var e = p.Entity;
            var vars = new Dictionary<string, string> { ["name"] = p.PlayerName };
            string uid = p.PlayerUID;

            if (!mind.Heard.Contains(uid))
            {
                mind.Heard.Add(uid);
                Ask(p, "first", "hear", null, vars);
                return;
            }
            if (inCloud && rand.NextDouble() < 0.5) { Say(p, Line("cloud", vars)); return; }

            // while it lurks it is patient: no threats, no boasts, nothing that points at it
            if (Lurking)
            {
                if (InfectionOf(e) >= 0.4f && !IsWilling(e) && rand.NextDouble() < 0.5) { Ask(p, "tempt", "join", null, vars); return; }
                Say(p, Line(rand.NextDouble() < 0.5 ? "lurk" : "whisper", vars));
                return;
            }

            // a burner: threats, and maybe a bargain for their settlement
            if (mind.Grudges.TryGetValue("player:" + uid, out var g) && g.Score >= 1)
            {
                vars["count"] = Math.Max(1, g.Burned).ToString();
                var home = settlements.FirstOrDefault(s => s.Players.Contains(p));
                if (home != null && mind.Goal == "raid" && mind.GoalPlace == home.Name && !mind.TruceUntil.ContainsKey(uid))
                {
                    vars["place"] = home.Name; vars["souls"] = home.Souls.ToString();
                    Ask(p, "spare", "spare", home.Name, vars);
                    return;
                }
                Say(p, Line("threat", vars));
                return;
            }

            // a nearby heart is burning
            var hb = hearts.Values.FirstOrDefault(h => Now < h.BurningUntilMs && h.Pos.ToVec3d().DistanceTo(e.ServerPos.XYZ) < 60);
            if (hb != null) { Say(p, Line("grief", vars)); return; }

            // someone near them was just taken
            var turned = recentTurned.LastOrDefault(t => Now - t.ms < 120000 && t.pos.DistanceTo(e.ServerPos.XYZ) < 64);
            if (turned.name != null && rand.NextDouble() < 0.7) { vars["victim"] = turned.name; Say(p, Line("gloat", vars)); return; }

            // half taken and not yet asked: the offer
            if (InfectionOf(e) >= 0.4f && !IsWilling(e) && rand.NextDouble() < 0.5) { Ask(p, "tempt", "join", null, vars); return; }

            // the raid is heading their way
            if (mind.Goal == "raid" && mind.GoalPlace != null && Math.Abs(mind.GoalX - e.ServerPos.X) < 96 && Math.Abs(mind.GoalZ - e.ServerPos.Z) < 96)
            {
                vars["place"] = mind.GoalPlace; Say(p, Line("raid", vars)); return;
            }

            // it lets slip what it knows
            var other = settlements.Where(s => !s.Players.Contains(p)).OrderBy(s => s.Center.DistanceTo(e.ServerPos.XYZ)).FirstOrDefault();
            if (other != null && rand.NextDouble() < 0.4)
            {
                vars["souls"] = other.Souls.ToString();
                vars["dir"] = Compass(other.X - e.ServerPos.X, other.Z - e.ServerPos.Z);
                Say(p, Line("knowing", vars));
                return;
            }
            Say(p, Line("whisper", vars));
        }

        void Ask(IServerPlayer p, string lineKind, string questionKind, string place, Dictionary<string, string> vars)
        {
            string text = Line(lineKind, vars);
            if (text == null) return;
            Say(p, text + "  <font color=\"#888888\">(answer yes or no)</font>");
            pending[p.PlayerUID] = (questionKind, Now + 90000, place);
        }

        void VoiceToNearby(Vec3d at, double range, string kind, Dictionary<string, string> vars)
        {
            if (!Config.VoiceEnabled) return;
            foreach (var p in sapi.World.AllOnlinePlayers.OfType<IServerPlayer>())
            {
                if (p.Entity == null || p.Entity.ServerPos.DistanceTo(at) > range) continue;
                Say(p, Line(kind, vars ?? new Dictionary<string, string> { ["name"] = p.PlayerName }));
            }
        }

        // ---------------- answers ----------------
        static readonly Regex Tags = new Regex("<[^>]+>");

        void OnPlayerChat(IServerPlayer byPlayer, int channelId, ref string message, ref string data, BoolRef consumed)
        {
            if (byPlayer == null || !pending.TryGetValue(byPlayer.PlayerUID, out var q)) return;
            if (Now > q.expires) { pending.Remove(byPlayer.PlayerUID); return; }
            string plain = Tags.Replace(message ?? "", "").Trim();
            int colon = plain.LastIndexOf(':');            // the server may prefix "Name: "
            if (colon >= 0) plain = plain.Substring(colon + 1).Trim();
            plain = plain.ToLowerInvariant();
            bool yes = Yes.Contains(plain), no = No.Contains(plain);
            if (!yes && !no) return;

            consumed.value = true; // the answer stays between them
            pending.Remove(byPlayer.PlayerUID);
            byPlayer.SendMessage(GlobalConstants.GeneralChatGroup, $"<font color=\"#888888\"><i>{Line("answer-heard", new Dictionary<string, string> { ["answer"] = yes ? "yes" : "no" })}</i></font>", EnumChatType.Notification);
            Answer(byPlayer, q.kind, yes, q.place);
        }

        void Answer(IServerPlayer p, string kind, bool yes, string place)
        {
            var vars = new Dictionary<string, string> { ["name"] = p.PlayerName, ["place"] = place ?? "" };
            var e = p.Entity;
            sapi.Logger.Notification($"[murmur] voice: {p.PlayerName} answered {(yes ? "yes" : "no")} to '{kind}'");
            switch (kind)
            {
                case "hear":
                    Say(p, Line(yes ? "first-yes" : "first-no", vars));
                    if (yes) nextLineMs[p.PlayerUID] = Now + 30000;
                    break;
                case "join":
                    if (yes) { MakeWilling(e); Say(p, Line("join-yes", vars)); }
                    else
                    {
                        Say(p, Line("join-no", vars));
                        AddGrudge("player:" + p.PlayerUID, p.PlayerName, 0.5f, e);
                        SendHunters(e, 3);
                    }
                    break;
                case "spare":
                    if (yes)
                    {
                        mind.TruceUntil[p.PlayerUID] = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + (long)(Config.TruceMinutes * 60);
                        CallOffRaid(place);
                        Say(p, Line("spare-yes", vars));
                    }
                    else { Say(p, Line("spare-no", vars)); mind.Wrath = Math.Min(1, mind.Wrath + 0.2f); }
                    break;
            }
        }

        void AddGrudge(string key, string name, float amount, Entity at)
        {
            if (!mind.Grudges.TryGetValue(key, out var g)) mind.Grudges[key] = g = new Grudge { Name = name };
            g.Score = Math.Min(10, g.Score + amount);
            if (at != null) { g.LastX = at.ServerPos.X; g.LastZ = at.ServerPos.Z; }
        }

        void SendHunters(Entity target, int count)
        {
            if (target == null) return;
            foreach (var b in sapi.World.LoadedEntities.Values.OfType<EntityMurmur>()
                         .Where(b => b.Alive && !b.IsCrawler && b.ServerPos.DistanceTo(target.ServerPos.XYZ) < Config.RaidRange)
                         .OrderBy(b => b.ServerPos.DistanceTo(target.ServerPos.XYZ)).Take(count))
                AiTaskMurmurMarch.SetGoal(b, target.ServerPos.XYZ, "hunt");
        }

        void CallOffRaid(string place)
        {
            if (mind.Goal != "raid" || place == null || mind.GoalPlace != place) return;
            var at = new Vec3d(mind.GoalX, 0, mind.GoalZ);
            foreach (var b in sapi.World.LoadedEntities.Values.OfType<EntityMurmur>())
            {
                var g = AiTaskMurmurMarch.GetGoal(b, out string why);
                if (g != null && why == "raid" && Math.Abs(g.X - at.X) < 2 && Math.Abs(g.Z - at.Z) < 2) AiTaskMurmurMarch.ClearGoal(b);
            }
            SetGoal("grow", null, null);
        }

        /// <summary>Called when a player lights Murmur fire. A willing carrier or a truce-holder has lied.</summary>
        void OnPlayerBurned(IServerPlayer p)
        {
            bool lied = false;
            if (mind.TruceUntil.Remove(p.PlayerUID)) lied = true;
            if (p.Entity != null && IsWilling(p.Entity)) { p.Entity.WatchedAttributes.RemoveAttribute(WillingAttr); lied = true; }
            if (!lied) return;
            AddGrudge("player:" + p.PlayerUID, p.PlayerName, 2f, p.Entity);
            Say(p, Line("truce-broken", new Dictionary<string, string> { ["name"] = p.PlayerName }));
            SendHunters(p.Entity, 4);
        }

        // ---------------- NPC listeners (other mods) ----------------
        void VoiceToNpcs(long now)
        {
            if (!(sapi.ObjectCache.TryGetValue(ListenersKey, out object o) && o is List<Action<long, string, string>> listeners)) return;
            int spoken = 0;
            foreach (long id in infected.ToList())
            {
                if (spoken >= 5) break;
                var e = sapi.World.GetEntityById(id);
                if (e == null || e is EntityPlayer || !e.Alive || !IsPerson(e) || InfectionOf(e) < Config.VoiceMinInfection) continue;
                if (npcNextMs.TryGetValue(id, out long next) && now < next) continue;
                npcNextMs[id] = now + Cooldown(e);
                string kind = InfectionOf(e) >= 0.4f && !IsWilling(e) ? "tempt" : "whisper";
                string text = Line(kind, new Dictionary<string, string> { ["name"] = NameOf(e) });
                e.WatchedAttributes.SetString("murmur:voice", text);
                e.WatchedAttributes.SetString("murmur:voiceKind", kind == "tempt" ? "join" : "whisper");
                e.WatchedAttributes.SetLong("murmur:voiceAt", DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                foreach (var l in listeners.ToList()) { try { l(id, kind == "tempt" ? "join" : "whisper", text); } catch (Exception ex) { sapi.Logger.Warning("[murmur] voice listener: " + ex.Message); } }
                spoken++;
            }
        }

        /// <summary>Another mod answers for its NPC. "join" + yes: the NPC carries the Murmur and its creatures spare it.</summary>
        void NpcAnswer(long entityId, string kind, bool yes)
        {
            var e = sapi.World.GetEntityById(entityId);
            if (e == null || !e.Alive) return;
            sapi.Logger.Notification($"[murmur] voice: {e.Code} ({entityId}) answered {(yes ? "yes" : "no")} to '{kind}'");
            if (kind == "join" && yes) MakeWilling(e);
            else if (kind == "join") AddGrudge(GrudgeKeyOf(e), NameOf(e), 0.2f, e);
        }
    }
}
