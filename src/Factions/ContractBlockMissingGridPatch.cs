using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Blocks;

namespace Factions
{
    /// <summary>
    /// Keeps a contract block's two owned-grid queries from throwing on a grid the asker's block limits
    /// name but this shard has not loaded.
    ///
    /// <para><c>MyContractBlock.GetAllOwnedContractBlocks(long)</c> and <c>GetAllOwnedGrids(long)</c> are
    /// client-to-server events. Both walk <c>identity.BlockLimits.BlocksBuiltByGrid</c> and look each key
    /// up with <c>MyEntities.TryGetEntityById&lt;MyCubeGrid&gt;</c>, and both dereference the grid when the
    /// lookup failed:</para>
    /// <code>
    /// if (TryGetEntityById(key, out grid) &amp;&amp; !grid.BigOwners.Contains(id)) continue;  grid.GetBlocks() ...
    /// if (!TryGetEntityById(key, out grid) || grid.BigOwners.Contains(id)) list.Add(grid.DisplayName ...)
    /// </code>
    /// <para>The <c>NullReferenceException</c> escapes the event handler and the server drops the sender
    /// without telling the client, which then sits on "Game paused" until a relog (FAC-633).</para>
    ///
    /// <para>The fix redirects two calls in each method. The lookup always answers true, with a null
    /// grid when nothing is loaded, and the owner read answers an empty list for a null grid. A missing
    /// grid then reads as found and owned by nobody, which takes the skip branch of both conditions.
    /// A loaded grid behaves exactly as before. <c>BlocksBuiltByGrid</c> itself is not touched: it is
    /// PCU accounting.</para>
    /// </summary>
    internal static class ContractBlockMissingGrid
    {
        private static readonly NLog.Logger Log = NLog.LogManager.GetCurrentClassLogger();

        private const int MaxReported = 1024;
        private static readonly HashSet<KeyValuePair<long, long>> Reported = new HashSet<KeyValuePair<long, long>>();
        private static readonly List<long> NoOwners = new List<long>();

        /// <summary>Rewrites the lookup and the owner read of one target method. A miss logs and
        /// returns the original instructions. It must never throw: a throw fails the patch group.</summary>
        internal static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> instructions, string method,
            out bool active)
        {
            active = false;
            var original = new List<CodeInstruction>(instructions);

            MethodInfo bigOwners = AccessTools.PropertyGetter(typeof(MyCubeGrid), nameof(MyCubeGrid.BigOwners));
            MethodInfo ourLookup = AccessTools.Method(typeof(ContractBlockMissingGrid), nameof(LookupGrid));
            MethodInfo ourOwners = AccessTools.Method(typeof(ContractBlockMissingGrid), nameof(OwnersOf));
            if (bigOwners == null || ourLookup == null || ourOwners == null)
            {
                Log.Error("Contract block " + method + ": MyCubeGrid.BigOwners did not resolve. A player whose "
                        + "block limits name an unloaded grid is still disconnected by this request.");
                return original;
            }

            var patched = new List<CodeInstruction>(original.Count);
            int lookups = 0, owners = 0;
            foreach (CodeInstruction ins in original)
            {
                var called = ins.operand as MethodInfo;
                bool isCall = ins.opcode == OpCodes.Call || ins.opcode == OpCodes.Callvirt;
                if (isCall && IsGridLookup(called))
                {
                    patched.Add(new CodeInstruction(OpCodes.Call, ourLookup) { labels = ins.labels, blocks = ins.blocks });
                    lookups++;
                    continue;
                }
                if (isCall && bigOwners.Equals(called))
                {
                    // The grid is already on the stack, so a static taking it consumes an identical stack.
                    patched.Add(new CodeInstruction(OpCodes.Call, ourOwners) { labels = ins.labels, blocks = ins.blocks });
                    owners++;
                    continue;
                }
                patched.Add(ins);
            }

            if (lookups != 1 || owners != 1)
            {
                Log.Error("Contract block " + method + ": expected one grid lookup and one BigOwners read, found "
                        + lookups + " and " + owners + ". A player whose block limits name an unloaded grid is "
                        + "still disconnected by this request.");
                return original;
            }

            active = true;
            Log.Info("Contract block " + method + ": a grid the player's block limits name but this shard has "
                   + "not loaded is skipped.");
            return patched;
        }

        /// <summary><c>MyEntities.TryGetEntityById&lt;MyCubeGrid&gt;(long, out MyCubeGrid, bool)</c>.</summary>
        private static bool IsGridLookup(MethodInfo called)
        {
            return called != null
                && called.Name == "TryGetEntityById"
                && called.DeclaringType == typeof(MyEntities)
                && called.IsGenericMethod
                && called.GetGenericArguments()[0] == typeof(MyCubeGrid)
                && called.GetParameters().Length == 3;
        }

        /// <summary>Always true; <paramref name="grid"/> is null when the id names no loaded grid.</summary>
        public static bool LookupGrid(long entityId, out MyCubeGrid grid, bool allowClosed)
        {
            if (!MyEntities.TryGetEntityById(entityId, out grid, allowClosed)) grid = null;
            return true;
        }

        /// <summary>The grid's big owners, or none for a grid that is not loaded.</summary>
        public static List<long> OwnersOf(MyCubeGrid grid)
        {
            return grid != null ? grid.BigOwners : NoOwners;
        }

        /// <summary>Records an unloaded grid under the identity once per session. The caller
        /// is about to skip it.</summary>
        internal static void ReportMissing(long identityId, long gridId)
        {
            if (Reported.Count >= MaxReported) return;
            if (!Reported.Add(new KeyValuePair<long, long>(identityId, gridId))) return;
            Log.Warn("CONTRACT_BLOCK_MISSING_GRID identity=" + identityId + " grid=" + gridId
                   + ": the identity's block limits name a grid this shard has not loaded; skipped.");
        }
    }

    /// <summary>The Administration tab's list of the player's own contract blocks.</summary>
    [HarmonyPatch(typeof(MyContractBlock), "GetAllOwnedContractBlocks", new[] { typeof(long) })]
    internal static class ContractBlockOwnedBlocksPatch
    {
        [HarmonyTranspiler]
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            return ContractBlockMissingGrid.Rewrite(instructions, "GetAllOwnedContractBlocks", out _active);
        }

        private static bool _active;

        [HarmonyPrefix]
        private static void Prefix(long identityId)
        {
            if (_active) ContractBlockMissingGridScan.Run(identityId);
        }
    }

    /// <summary>The Administration tab's list of the player's own grids.</summary>
    [HarmonyPatch(typeof(MyContractBlock), "GetAllOwnedGrids", new[] { typeof(long) })]
    internal static class ContractBlockOwnedGridsPatch
    {
        [HarmonyTranspiler]
        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            return ContractBlockMissingGrid.Rewrite(instructions, "GetAllOwnedGrids", out _active);
        }

        private static bool _active;

        [HarmonyPrefix]
        private static void Prefix(long identityId)
        {
            if (_active) ContractBlockMissingGridScan.Run(identityId);
        }
    }

    /// <summary>Names each unloaded grid in the asker's block limits before the method skips it.</summary>
    internal static class ContractBlockMissingGridScan
    {
        internal static void Run(long identityId)
        {
            var identity = Sandbox.Game.World.MySession.Static?.Players?.TryGetIdentity(identityId);
            var limits = identity?.BlockLimits;
            if (limits == null) return;
            foreach (KeyValuePair<long, Sandbox.Game.World.MyBlockLimits.MyGridLimitData> item in limits.BlocksBuiltByGrid)
            {
                MyCubeGrid grid;
                if (!MyEntities.TryGetEntityById(item.Key, out grid, false))
                    ContractBlockMissingGrid.ReportMissing(identityId, item.Key);
            }
        }
    }
}
