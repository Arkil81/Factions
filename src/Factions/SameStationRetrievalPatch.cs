using System;
using System.Collections.Generic;
using Factions.Core;
using HarmonyLib;
using Sandbox.Common.ObjectBuilders;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.World;
using SpaceEngineers.Game.EntityComponents.Blocks;
using SpaceEngineers.Game.SessionComponents;
using VRageMath;

namespace Factions
{
    /// <summary>Where a stored grid sits relative to the station a Services Terminal stands on.</summary>
    internal static class SameStationRetrieval
    {
        /// <summary>Metres from <paramref name="point"/> to the nearest of the station's grids (the
        /// terminal's grid and everything physically attached to it); 0 inside one of them, -1 when
        /// there is no grid to measure against.</summary>
        internal static double DistanceToStationM(MyCubeGrid stationGrid, Vector3D point)
        {
            if (stationGrid == null || stationGrid.PositionComp == null) return -1.0;
            double best = stationGrid.PositionComp.WorldAABB.Distance(point);
            List<MyCubeGrid> group = MyCubeGridGroups.Static != null
                ? MyCubeGridGroups.Static.Physical.GetGroupNodes(stationGrid) : null;
            if (group == null) return best;
            foreach (MyCubeGrid grid in group)
            {
                if (grid == null || grid.PositionComp == null) continue;
                double d = grid.PositionComp.WorldAABB.Distance(point);
                if (d < best) best = d;
            }
            return best;
        }

        /// <summary>Whether a terminal on a Factions station is pulling a grid that was stored at that
        /// same station.</summary>
        internal static bool IsStoredHere(MyGridsStorageEntityComponent terminal, Guid id)
        {
            FactionsPlugin plugin = FactionsPlugin.Instance;
            if (plugin == null || MySession.Static == null) return false;
            var block = terminal != null ? terminal.Entity as MyCubeBlock : null;
            if (block == null || block.CubeGrid == null) return false;

            long stationId = ServicesTerminalHelpers.StationIdOf(terminal);
            if (stationId == 0 || !plugin.IsFactionsStation(stationId)) return false;

            var session = MySession.Static.GetComponent<MyGridsStorageSessionComponent>();
            MyStoredGridData data;
            if (session == null || !session.GetStoredGridsData().TryGetValue(id, out data) || data == null) return false;

            return ShipAssetRules.IsStoredAtStation(DistanceToStationM(block.CubeGrid, data.StorageEntityPosition));
        }
    }

    /// <summary>
    /// Pull at a Factions station's Services Terminal, of a grid stored at that same station: the
    /// grid is retrieved at once instead of through vanilla's countdown. Vanilla's countdown has a
    /// minimum and a per-PCU term that apply even at distance zero, so without this a ship parked in
    /// storage here, or a hull withdrawn from this node, waits minutes to come back out of the
    /// building it is in.
    ///
    /// <para>Clearing <c>delayed</c> sends the request down vanilla's own instant branch — the one a
    /// world with <c>GridStorageRetrievalTimeMultiplier</c> 0 takes — so placement, limits and the
    /// client's result handling are vanilla's. Pulls of grids stored elsewhere, and pulls at any
    /// station Factions does not run, are untouched.</para>
    /// </summary>
    [HarmonyPatch(typeof(MyGridsStorageEntityComponent), "RetrieveGridTrusted")]
    static class SameStationRetrievalPatch
    {
        [HarmonyPrefix]
        static void Prefix(MyGridsStorageEntityComponent __instance, Guid id, ref bool delayed)
        {
            if (!delayed) return;
            try
            {
                if (SameStationRetrieval.IsStoredHere(__instance, id)) delayed = false;
            }
            catch (Exception ex)
            {
                FactionsPlugin.Log.Warn(ex, "Same-station retrieval check failed; this pull runs vanilla's countdown.");
            }
        }
    }
}
