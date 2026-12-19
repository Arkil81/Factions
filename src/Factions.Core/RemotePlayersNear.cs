using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// Which players on the cluster's other members stand near a point, by their last report.
    /// The authority's player-near checks read its own players and these alike, so a feature that
    /// asks "is anyone here" or "who is here" answers for a player on an agent as for one connected
    /// to the authority (FAC-691).
    /// </summary>
    public static class RemotePlayersNear
    {
        private static readonly ulong[] None = new ulong[0];

        /// <summary>Whether any of <paramref name="remote"/> stands within <paramref name="radiusKm"/>
        /// of <paramref name="posKm"/>. Reported positions are in metres.</summary>
        public static bool Any(IList<RemotePlayer> remote, Vec3 posKm, double radiusKm)
        {
            if (remote == null || remote.Count == 0 || radiusKm <= 0) return false;
            double r2 = radiusKm * radiusKm;
            for (int i = 0; i < remote.Count; i++)
                if (DistanceSqKm(remote[i], posKm) < r2) return true;
            return false;
        }

        /// <summary>The Steam ids of the players of <paramref name="remote"/> within
        /// <paramref name="radiusKm"/> of <paramref name="posKm"/> who can be addressed: a Steam id,
        /// and the identity their own server reported, which is what a notice to them names. A shared
        /// empty list when there are none.</summary>
        public static IList<ulong> SteamIds(IList<RemotePlayer> remote, Vec3 posKm, double radiusKm)
        {
            if (remote == null || remote.Count == 0 || radiusKm <= 0) return None;
            double r2 = radiusKm * radiusKm;
            List<ulong> found = null;
            for (int i = 0; i < remote.Count; i++)
            {
                RemotePlayer p = remote[i];
                if (p.SteamId == 0UL || p.IdentityId == 0) continue;
                if (DistanceSqKm(p, posKm) >= r2) continue;
                if (found == null) found = new List<ulong>();
                if (!found.Contains(p.SteamId)) found.Add(p.SteamId);
            }
            return found != null ? (IList<ulong>)found : None;
        }

        private static double DistanceSqKm(RemotePlayer p, Vec3 posKm)
        {
            double dx = p.PositionM.X / 1000.0 - posKm.X;
            double dy = p.PositionM.Y / 1000.0 - posKm.Y;
            double dz = p.PositionM.Z / 1000.0 - posKm.Z;
            return dx * dx + dy * dy + dz * dz;
        }
    }
}
