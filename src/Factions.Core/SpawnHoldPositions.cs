using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// Where a fleet that was held when its spawn was ordered stands until that spawn resolves.
    ///
    /// <para>The holds that stop an abstract fleet (a station queue, the chase brake, a fight's
    /// combat hold) run only while it has no grid, so its leg schedule runs on at cruise while its
    /// grid loads. A pending spawn is placed, and withdrawn when no player is near, at this
    /// position instead: where the hold left it. Measured on the schedule, a fleet held near the
    /// edge of a player's view leaves it within a second, is withdrawn, and the next hold freezes
    /// it back into view to be ordered again.</para>
    ///
    /// <para>The schedule itself is not frozen: a pending spawn is keyed on its departure time,
    /// and the hulls it lands are marked with that key.</para>
    /// </summary>
    public sealed class SpawnHoldPositions
    {
        private readonly Dictionary<string, Vec3> _at = new Dictionary<string, Vec3>(StringComparer.Ordinal);

        public int Count { get { return _at.Count; } }

        /// <summary>Holds the spawn under <paramref name="spawnKey"/> at <paramref name="posKm"/>.</summary>
        public void Hold(string spawnKey, Vec3 posKm)
        {
            if (string.IsNullOrEmpty(spawnKey)) return;
            _at[spawnKey] = posKm;
        }

        public bool TryGet(string spawnKey, out Vec3 posKm)
        {
            if (spawnKey != null && _at.TryGetValue(spawnKey, out posKm)) return true;
            posKm = default(Vec3);
            return false;
        }

        /// <summary>Where the fleet's pending spawn stands: its held position, or its schedule's.</summary>
        public Vec3 PositionKm(string spawnKey, PendingFleetAction fleet, DateTime now, FactionTuning tuning)
        {
            Vec3 held;
            return TryGet(spawnKey, out held) ? held : fleet.CurrentPosKm(now, tuning);
        }

        public void Release(string spawnKey)
        {
            if (spawnKey != null) _at.Remove(spawnKey);
        }

        /// <summary>Drops every hold whose spawn is no longer pending, for a fleet that left the
        /// roster mid-spawn without passing a release.</summary>
        public void Retain(Func<string, bool> pending)
        {
            if (_at.Count == 0 || pending == null) return;
            List<string> gone = null;
            foreach (string key in _at.Keys)
                if (!pending(key)) (gone ?? (gone = new List<string>())).Add(key);
            if (gone != null) foreach (string key in gone) _at.Remove(key);
        }
    }
}
