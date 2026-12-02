using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>A player's position and motion, as <see cref="ChaseIntent"/> reads them.</summary>
    public struct PlayerMotion
    {
        public Vec3 PosKm;
        /// <summary>Metres per second: the player's ship when seated, their suit otherwise.</summary>
        public Vec3 VelMps;
    }

    /// <summary>
    /// Which abstract fleets a player is going after (FAC-544).
    ///
    /// <para><b>Why.</b> <see cref="ChaseBrake"/> (FAC-539) slowed every fleet within
    /// <see cref="FactionTuning.ChaseBrakeStartKm"/> of any player, so a player passing a busy lane or
    /// hub drew all of its traffic into the observation radius. Inside
    /// <see cref="FactionTuning.ForceSpawnRadiusKm"/> those fleets also spawned past the traffic budget.
    /// On Main, on 2026-11-28 and 2026-11-29, one player crossing planetary lanes held 31 hulls and their
    /// turrets at 21.6 ms/frame. A fleet now brakes, and is force-spawned, only for a player who is
    /// <b>closing on it</b>: moving at least <see cref="FactionTuning.ChaseIntentMinMps"/> towards it,
    /// heading within <see cref="FactionTuning.ChaseIntentConeDeg"/> of it.</para>
    ///
    /// <para><b>A latch.</b> A chase wobbles: the pilot leads the target, rolls, or drops out of a burn.
    /// A fleet seen chased stays chased for <see cref="FactionTuning.ChaseIntentGraceSeconds"/> after
    /// the last time a player was seen closing on it, braking against the nearest player meanwhile.</para>
    ///
    /// <para>A parked player, or one whose ship reports no velocity (a warp drive moving the grid by
    /// position), is closing on nothing. Traffic near them passes at its own speed and spawns through
    /// the ordinary presence budget, as it did before the brake.</para>
    /// </summary>
    public sealed class ChaseIntent
    {
        private readonly Dictionary<string, DateTime> _closingSeen = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        private DateTime _pruneUtc;

        /// <summary>Fleets currently latched as chased.</summary>
        public int Count { get { return _closingSeen.Count; } }

        /// <summary>Whether <paramref name="player"/> is closing on a fleet at <paramref name="fleetPosKm"/>.</summary>
        public static bool IsClosing(PlayerMotion player, Vec3 fleetPosKm, FactionTuning tuning)
        {
            double minMps = tuning.ChaseIntentMinMps > 0 ? tuning.ChaseIntentMinMps : 0.0;
            double tx = fleetPosKm.X - player.PosKm.X, ty = fleetPosKm.Y - player.PosKm.Y, tz = fleetPosKm.Z - player.PosKm.Z;
            double dist = Math.Sqrt(tx * tx + ty * ty + tz * tz);
            Vec3 v = player.VelMps;
            double speed = Math.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z);
            if (!(speed > 0) || speed < minMps) return false;
            // On top of it: any motion counts, there is no bearing left to judge.
            if (dist < 1e-6) return true;
            double approach = (v.X * tx + v.Y * ty + v.Z * tz) / dist;
            if (approach < minMps || !(approach > 0)) return false;
            double cone = tuning.ChaseIntentConeDeg;
            if (!(cone > 0) || cone >= 180) return true;
            return approach >= speed * Math.Cos(cone * Math.PI / 180.0);
        }

        /// <summary>The distance, in km, that <see cref="ChaseBrake.SpeedCapKmPerMin"/> should brake the
        /// fleet against: the nearest player closing on it within the brake start, or, while it is still
        /// latched, the nearest player at all. Positive infinity when nobody is going after it. Marks it
        /// chased when a closing player is found.</summary>
        public double BrakeDistanceKm(string fleetId, Vec3 fleetPosKm, IList<PlayerMotion> players, DateTime nowUtc,
                                      FactionTuning tuning)
        {
            if (fleetId == null || players == null || players.Count == 0) return double.PositiveInfinity;
            // The brake's reach, and never less than the observation radius, so the force radius still
            // sees a chase with the brake turned off.
            double start = Math.Max(tuning.ChaseBrakeStartKm, tuning.ObservationRadiusKm);
            double nearest = double.PositiveInfinity, chaser = double.PositiveInfinity;
            for (int i = 0; i < players.Count; i++)
            {
                double d = players[i].PosKm.DistanceTo(fleetPosKm);
                if (d < nearest) nearest = d;
                if (d < chaser && d < start && IsClosing(players[i], fleetPosKm, tuning)) chaser = d;
            }
            if (!double.IsPositiveInfinity(chaser))
            {
                _closingSeen[fleetId] = nowUtc;
                return chaser;
            }
            return IsChased(fleetId, nowUtc, tuning) ? nearest : double.PositiveInfinity;
        }

        /// <summary>Whether a player was seen closing on <paramref name="fleetId"/> within the grace.</summary>
        public bool IsChased(string fleetId, DateTime nowUtc, FactionTuning tuning)
        {
            DateTime seen;
            if (fleetId == null || !_closingSeen.TryGetValue(fleetId, out seen)) return false;
            TimeSpan since = nowUtc - seen;
            return since >= TimeSpan.Zero && since.TotalSeconds <= Math.Max(0.0, tuning.ChaseIntentGraceSeconds);
        }

        /// <summary>Drops latches past their grace, at most once a minute.</summary>
        public void Prune(DateTime nowUtc, FactionTuning tuning)
        {
            if (_closingSeen.Count == 0 || nowUtc < _pruneUtc) return;
            _pruneUtc = nowUtc.AddMinutes(1);
            List<string> stale = null;
            foreach (KeyValuePair<string, DateTime> e in _closingSeen)
                if (!IsChased(e.Key, nowUtc, tuning)) (stale ?? (stale = new List<string>())).Add(e.Key);
            if (stale != null) foreach (string id in stale) _closingSeen.Remove(id);
        }
    }
}
