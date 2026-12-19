using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using HarmonyLib;
using NLog;
using Sandbox.Game.World;
using VRage.Game;

namespace Factions
{
    /// <summary>
    /// Makes <c>MyFaction.IsEveryoneNpc()</c> answer as <see cref="FactionsPlugin.IsEffectivelyNpc"/> does:
    /// true when no member is a human player. SE's own test reads false for any faction with station crew,
    /// because crew bots join the faction and are never registered as NPC identities (FAC-678).
    ///
    /// <para>A postfix that only lifts false to true, never the reverse, so a faction SE already reads as
    /// NPC is untouched and a faction with a human member stays false. Callers on our worlds, read
    /// 2026-12-16: SE's join-accept promotion and pirate-station update trigger (<c>MyFactionCollection</c>,
    /// <c>MyUpdateTriggerComponent</c>), one achievement, NE Shields' NPC-shield eligibility
    /// (<c>NpcShieldManager.IsNpcGrid</c>, which also drops a shield when this reads false on its 5 s
    /// recheck), and an animation-script helper in mod 2880317963. Mod 2118214855 defines helpers on it
    /// that nothing calls.</para>
    /// </summary>
    internal static class EveryoneNpcPatch
    {
        private static readonly Logger Log = LogManager.GetCurrentClassLogger();
        private static bool _failed;
        private static readonly HashSet<long> Announced = new HashSet<long>();

        /// <summary>The DecisionLog writer, set by the plugin once its log is open.</summary>
        internal static Action<string> Sink;

        internal static bool Bound { get; private set; }

        internal static void TryPatch(Harmony harmony)
        {
            if (harmony == null) return;
            try
            {
                MethodInfo target = AccessTools.Method(typeof(MyFaction), "IsEveryoneNpc", Type.EmptyTypes);
                if (target == null)
                {
                    Log.Error("IsEveryoneNpc patch: MyFaction.IsEveryoneNpc() did not resolve; factions with station crew read as player factions to mods.");
                    return;
                }
                harmony.Patch(target, postfix: new HarmonyMethod(typeof(EveryoneNpcPatch)
                    .GetMethod("Postfix", BindingFlags.NonPublic | BindingFlags.Static)));
                Bound = true;
                Log.Info("IsEveryoneNpc patch: bound.");
            }
            catch (Exception ex)
            {
                Log.Error("IsEveryoneNpc patch: could not patch MyFaction.IsEveryoneNpc(): " + ex.Message);
            }
        }

        private static void Postfix(MyFaction __instance, ref bool __result)
        {
            if (__result || __instance == null || _failed) return;
            try
            {
                __result = FactionsPlugin.IsEffectivelyNpc(__instance);
                if (__result) AnnounceLift(__instance);
            }
            catch (Exception ex)
            {
                _failed = true;
                Log.Error("IsEveryoneNpc patch: disabled after an exception, SE's answer stands from now on: " + ex);
            }
        }

        /// <summary>One DecisionLog line per faction per session the first time the patch lifts it, so a
        /// production log shows the patch acting while crew stands without a bridge readout (FAC-678: checks
        /// that need a player are read on production).</summary>
        private static void AnnounceLift(MyFaction f)
        {
            Action<string> sink = Sink;
            if (sink == null) return;
            lock (Announced)
            {
                if (!Announced.Add(f.FactionId)) return;
            }
            int registered = 0;
            foreach (KeyValuePair<long, MyFactionMember> m in f.Members)
                if (MySession.Static.Players.IdentityIsNpc(m.Key)) registered++;
            sink("NPC_BY_MEMBERS " + f.Tag + " members=" + f.Members.Count
                 + " unregistered=" + (f.Members.Count - registered) + " humans=0");
        }

        /// <summary>SE's unpatched test: every member a registered NPC identity.</summary>
        private static bool AllRegisteredNpc(MyFaction f)
        {
            foreach (KeyValuePair<long, MyFactionMember> m in f.Members)
                if (!MySession.Static.Players.IdentityIsNpc(m.Key)) return false;
            return true;
        }

        /// <summary>Bridge readout: each faction with a member SE does not register as NPC, with what
        /// SE's test, <c>IsEveryoneNpc()</c> as patched, and the human count read.</summary>
        internal static string Describe()
        {
            if (MySession.Static == null || MySession.Static.Factions == null) return "everyonenpc: no session.";
            var sb = new StringBuilder();
            int total = 0, lifted = 0, listed = 0;
            foreach (KeyValuePair<long, MyFaction> kv in MySession.Static.Factions)
            {
                MyFaction f = kv.Value;
                if (f == null) continue;
                total++;
                bool raw = AllRegisteredNpc(f);
                if (raw) continue;
                int humans = 0, unregistered = 0;
                foreach (KeyValuePair<long, MyFactionMember> m in f.Members)
                {
                    if (MySession.Static.Players.IdentityIsNpc(m.Key)) continue;
                    unregistered++;
                    if (FactionsPlugin.IsHumanIdentity(m.Key)) humans++;
                }
                bool patched = f.IsEveryoneNpc();
                if (patched) lifted++;
                listed++;
                sb.Append("\n  ").Append(f.Tag).Append(" members=").Append(f.Members.Count)
                  .Append(" unregistered=").Append(unregistered).Append(" humans=").Append(humans)
                  .Append(" se=false patched=").Append(patched ? "true" : "false");
            }
            return "everyonenpc: bound=" + (Bound ? "yes" : "no") + (_failed ? " disabled" : "")
                   + " factions=" + total + " notAllRegistered=" + listed + " lifted=" + lifted + sb;
        }
    }
}
