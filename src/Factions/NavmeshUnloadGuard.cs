using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using Factions.Core;
using HarmonyLib;
using NLog;
using Sandbox.Game.AI.Pathfinding.RecastDetour;
using VRageMath;

namespace Factions
{
    /// <summary>
    /// Holds a planet navmesh manager whose heartbeat has expired while its tile is still building,
    /// so SE's unload does not block the game thread on that build (FAC-711, rule in
    /// <see cref="NavmeshUnloadRule"/>).
    ///
    /// <para>The prefix sits on the public <c>MyNavmeshManager.Update</c>, not on the private
    /// <c>CheckManagerHeartbeat</c> where the unload is decided. The JIT may inline a method that
    /// small into <c>Update</c>, and a patch on an inlined method never runs. <see cref="Unloads"/>
    /// counts the routine expiries the prefix sees, which shows it runs at all.</para>
    ///
    /// <para>Not covered: the other three <c>UnloadData</c> callers (session unload, a removed navigation
    /// area, a stale grid manager in <c>CreateManager</c>). None has been seen to freeze.</para>
    ///
    /// <para>Applied by hand, never by attribute: a method this SE build renamed must not take
    /// plugin init down.</para>
    /// </summary>
    internal static class NavmeshUnloadGuard
    {
        private static readonly Logger Log = LogManager.GetCurrentClassLogger();

        internal static bool Bound { get; private set; }
        internal static string InactiveReason { get; private set; }

        /// <summary>Heartbeat expiries seen with the tile already done; vanilla unloaded those.</summary>
        internal static long Unloads;
        /// <summary>Expiries held because a tile was still building.</summary>
        internal static long Holds;
        internal static long LongestHoldMs;

        /// <summary>Managers held now, with the Stopwatch timestamp the hold began. Game thread only.</summary>
        private static readonly Dictionary<MyNavmeshManager, long> Held = new Dictionary<MyNavmeshManager, long>();
        private static bool _faulted;

        internal static void TryPatch(Harmony harmony)
        {
            Bound = false;
            InactiveReason = null;
            try
            {
                if (harmony == null) { InactiveReason = "no Harmony instance"; return; }
                MethodInfo target = AccessTools.Method(typeof(MyNavmeshManager), "Update", Type.EmptyTypes);
                if (target == null || target.ReturnType != typeof(bool)) { InactiveReason = "MyNavmeshManager.Update() -> bool not found"; return; }
                foreach (string field in new[] { "m_isManagerAlive", "m_ticksAfterLastPathRequest", "m_currentGenerationTask" })
                    if (AccessTools.Field(typeof(MyNavmeshManager), field) == null) { InactiveReason = "MyNavmeshManager." + field + " not found"; return; }
                harmony.Patch(target, prefix: new HarmonyMethod(typeof(NavmeshUnloadGuard)
                    .GetMethod("Before", BindingFlags.NonPublic | BindingFlags.Static)));
                Bound = true;
            }
            catch (Exception ex)
            {
                InactiveReason = ex.GetType().Name + ": " + ex.Message;
            }
        }

        private static bool Before(MyNavmeshManager __instance, ref bool __result,
                                   bool ___m_isManagerAlive, int ___m_ticksAfterLastPathRequest,
                                   ParallelTasks.Task ___m_currentGenerationTask)
        {
            try
            {
                NavmeshUnloadRule.Verdict verdict = NavmeshUnloadRule.Decide(
                    ___m_isManagerAlive, ___m_ticksAfterLastPathRequest, ___m_currentGenerationTask.IsComplete);
                switch (verdict)
                {
                    case NavmeshUnloadRule.Verdict.Hold:
                        if (!Held.ContainsKey(__instance))
                        {
                            Held[__instance] = Stopwatch.GetTimestamp();
                            Holds++;
                            Log.Warn("NAVMESH_UNLOAD_HELD center=" + Where(__instance)
                                     + " idleTicks=" + ___m_ticksAfterLastPathRequest + " held=" + Held.Count);
                        }
                        __result = true;
                        return false;
                    case NavmeshUnloadRule.Verdict.Unload:
                        Unloads++;
                        EndHold(__instance, "tile-done");
                        return true;
                    default:
                        if (Held.Count > 0) EndHold(__instance, ___m_isManagerAlive ? "path-request" : "unloaded");
                        return true;
                }
            }
            catch (Exception ex)
            {
                // A fault here must not stop navmeshes updating: fall back to vanilla, and say so once.
                if (!_faulted) { _faulted = true; Log.Warn("Navmesh unload guard: " + ex.GetType().Name + ": " + ex.Message); }
                return true;
            }
        }

        private static void EndHold(MyNavmeshManager manager, string reason)
        {
            long since;
            if (!Held.TryGetValue(manager, out since)) return;
            Held.Remove(manager);
            long ms = (Stopwatch.GetTimestamp() - since) * 1000 / Stopwatch.Frequency;
            if (ms > LongestHoldMs) LongestHoldMs = ms;
            Log.Info("NAVMESH_UNLOAD_RELEASED center=" + Where(manager) + " reason=" + reason
                     + " heldMs=" + ms.ToString(CultureInfo.InvariantCulture) + " held=" + Held.Count);
        }

        private static string Where(MyNavmeshManager manager)
        {
            try
            {
                Vector3D c = manager.Center;
                return "(" + c.X.ToString("F0", CultureInfo.InvariantCulture) + "," + c.Y.ToString("F0", CultureInfo.InvariantCulture)
                       + "," + c.Z.ToString("F0", CultureInfo.InvariantCulture) + ")";
            }
            catch { return "?"; }
        }

        /// <summary>One line for <c>factions serverperf</c>.</summary>
        internal static string Describe()
        {
            if (!Bound) return "Navmesh unload guard: NOT bound (" + InactiveReason + ").";
            return "Navmesh unload guard: unloads=" + Unloads + " holds=" + Holds + " heldNow=" + Held.Count
                   + " longestHoldMs=" + LongestHoldMs + ".";
        }

        internal static void Reset()
        {
            Held.Clear();
        }
    }
}
