using System;
using System.Reflection;
using HarmonyLib;
using Sandbox.Game.Multiplayer;
using VRage.Game.ModAPI;

namespace Factions
{
    /// <summary>
    /// Drops the reputation SE charges a player for hitting an NPC faction's grid while the hit is inside
    /// its grace (<see cref="SelfDefenceWatch.Waives"/>). Covers weapons and explosions
    /// (<c>MyReputationDamageType.Damaging</c>); grinding and killing are charged as SE does.
    /// </summary>
    [HarmonyPatch]
    internal static class HitReputationPatch
    {
        private static readonly NLog.Logger Log = NLog.LogManager.GetCurrentClassLogger();

        /// <summary>A miss disables this class only: hits then cost reputation from the first one.</summary>
        [HarmonyPrepare]
        private static bool Prepare() { return Target() != null; }

        [HarmonyTargetMethod]
        private static MethodBase Target()
        {
            return AccessTools.Method(typeof(MyFactionCollection), "DamageFactionPlayerReputation");
        }

        [HarmonyPrefix]
        private static bool Prefix(long playerIdentityId, long attackedIdentityId, MyReputationDamageType repDamageType)
        {
            if (repDamageType != MyReputationDamageType.Damaging) return true;
            SelfDefenceWatch watch = SelfDefenceWatch.Current;
            if (watch == null) return true;
            try { return !watch.Waives(playerIdentityId, attackedIdentityId); }
            catch (Exception ex) { Log.Warn(ex, "Judging a hit before its reputation charge failed."); return true; }
        }
    }
}
