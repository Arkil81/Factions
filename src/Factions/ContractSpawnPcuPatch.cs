using System;
using System.Collections.Generic;
using System.Reflection;
using Factions.Core;
using HarmonyLib;
using NLog;
using Sandbox.Game.Contracts;
using Sandbox.Game.World;

namespace Factions
{
    /// <summary>
    /// A contract issued by a Factions faction spawns its grid without waiting on SE's NPC PCU pool.
    ///
    /// <para><c>MyContractWithSpawnableGrid.Update</c> (Salvage, GridHauling, PvEBounty) spawns the
    /// target only while <c>NPCBlockLimits.Pirate.PCU &gt;= GetSpawnPcuCost()</c>. Factions' own grids
    /// keep that pool overdrawn on a busy shard, so an accepted contract's wreck, cargo or target never
    /// appears. <c>GetSpawnPcuCost</c> is private and caches only a non-negative answer; it asks the
    /// virtual <c>CalculateSpawnPcuCost</c>, and answering <c>int.MinValue</c> there makes the check pass
    /// every time without being cached. The grid's real PCU is still charged to the pool when it spawns.</para>
    ///
    /// Provenance: FAC-550.
    /// </summary>
    [HarmonyPatch]
    internal static class ContractSpawnPcuPatch
    {
        private static readonly Logger Log = LogManager.GetLogger(FactionsPlugin.PluginName);

        private static IEnumerable<MethodBase> TargetMethods()
        {
            MethodInfo baseMethod = AccessTools.DeclaredMethod(typeof(MyContractWithSpawnableGrid), "CalculateSpawnPcuCost");
            if (baseMethod != null) yield return baseMethod;
            MethodInfo bounty = AccessTools.DeclaredMethod(typeof(MyContractPvEBounty), "CalculateSpawnPcuCost");
            if (bounty != null) yield return bounty;
        }

        [HarmonyPrefix]
        private static bool Prefix(MyContract __instance, ref int __result)
        {
            try
            {
                if (__instance == null || MySession.Static?.Factions == null) return true;
                var faction = MySession.Static.Factions.TryGetFactionById(__instance.StartFaction);
                if (faction == null || !FactionContractStrategy.IsRegistered(faction.Tag)) return true;
                if (DebugTraces.Contracts)
                    Log.Info("Contract spawn past the NPC PCU pool: contract=" + __instance.Id + " type=" + __instance.GetType().Name
                             + " faction=" + faction.Tag + " npcPcuRemaining=" + NpcPcuPool.RemainingNow());
                __result = int.MinValue;
                return false;
            }
            catch (Exception ex)
            {
                Log.Warn(ex, "Contract spawn PCU check failed; the contract waits on the NPC pool.");
                return true;
            }
        }
    }
}
