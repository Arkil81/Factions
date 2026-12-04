using System;
using VRage.Game;

namespace Factions
{
    /// <summary>Counts the three trading-post blocks (<see cref="Factions.Core.TradingPostBlocks"/>)
    /// in a design's object builders. One count for both a player's station scan and the boot scan
    /// of vanilla station prefabs, so the two cannot disagree about what a trading post is.</summary>
    internal static class TradingPostCensus
    {
        /// <summary>The block a player reaches node inventory and ship assets through. Matched on the
        /// definition subtype, the same test <c>PlayerShipAssetsManager</c> applies to a live block —
        /// here against an object builder, which is all a scan has.</summary>
        internal const string ServicesTerminalSubtype = "ServicesTerminal";

        /// <summary>The store and contract board are matched on object-builder type; the Services
        /// Terminal has no type of its own and is matched on subtype.</summary>
        internal static void Count(MyObjectBuilder_CubeGrid[] grids,
            out int stores, out int contracts, out int services)
        {
            stores = 0;
            contracts = 0;
            services = 0;
            if (grids == null) return;
            foreach (MyObjectBuilder_CubeGrid grid in grids)
            {
                if (grid == null || grid.CubeBlocks == null) continue;
                foreach (MyObjectBuilder_CubeBlock block in grid.CubeBlocks)
                {
                    if (block == null) continue;
                    if (block is Sandbox.Common.ObjectBuilders.MyObjectBuilder_StoreBlock) stores++;
                    else if (block is Sandbox.Common.ObjectBuilders.MyObjectBuilder_ContractBlock) contracts++;
                    else if (string.Equals(block.SubtypeName, ServicesTerminalSubtype, StringComparison.OrdinalIgnoreCase))
                        services++;
                }
            }
        }
    }
}
