using System.Collections.Generic;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;

namespace Factions
{
    /// <summary>Whether a player may have a Services Terminal service done to a ship: refuel, rearm
    /// and Restore.
    ///
    /// <para>The rule is SE's own block access, not grid ownership. A player the owner shares blocks
    /// with — through the faction, or with everyone — is served; each service then works only on the
    /// blocks the player may use (<c>HasPlayerAccess</c>), so sharing one seat buys no fuel for an
    /// unshared tank.</para>
    ///
    /// <para>Only owned blocks count. An unowned block is open to everyone in vanilla, so counting
    /// it would serve anyone at a ship nobody owns.</para></summary>
    internal static class ShipAccess
    {
        /// <summary>True when <paramref name="identityId"/> may use at least one owned terminal block
        /// of <paramref name="ship"/>, a mechanical group.</summary>
        internal static bool Has(IEnumerable<MyCubeGrid> ship, long identityId)
        {
            if (ship == null || identityId == 0) return false;
            foreach (MyCubeGrid grid in ship)
            {
                if (grid == null || grid.Closed || grid.MarkedForClose) continue;
                foreach (MyTerminalBlock block in grid.GetFatBlocks<MyTerminalBlock>())
                {
                    if (block == null || block.Closed || block.MarkedForClose || block.OwnerId == 0) continue;
                    if (block.HasPlayerAccess(identityId)) return true;
                }
            }
            return false;
        }

        /// <summary>As above, for the mechanical group of <paramref name="grid"/>.</summary>
        internal static bool Has(MyCubeGrid grid, long identityId)
        {
            return grid != null && Has(MyCubeGridGroups.Static.Mechanical.GetGroupNodes(grid), identityId);
        }

        internal static string Refusal(string shipName)
        {
            return "You have no access to " + shipName + ". Its owner must share a block of it with you.";
        }
    }
}
