using System;
using System.Collections.Generic;
using Factions.Core;

namespace Factions
{
    /// <summary>
    /// A player can chase a fleet and make it spawn (FAC-539).
    ///
    /// <para><b>The brake.</b> An abstract fleet near a player slows along <see cref="ChaseBrake"/>'s
    /// curve, so one cruising at deep-space speed stays inside the observation radius long enough to
    /// spawn instead of crossing it in three seconds.</para>
    ///
    /// <para><b>The force radius.</b> Inside <see cref="FactionTuning.ForceSpawnRadiusKm"/> the holds
    /// that keep a fleet abstract near a player (the station queue, the traffic presence budget, the
    /// load governor) no longer apply, and the spawn goes to the head of the spawn queue. A held fleet
    /// is therefore not refused for good: the player has to come closer.</para>
    ///
    /// <para><b>Only for a chase (FAC-544).</b> Both act only on a fleet a player is going after
    /// (<see cref="ChaseIntent"/>). A player who is parked, or crossing a lane, does not draw the
    /// lane's traffic in, and does not spawn it past the budget.</para>
    /// </summary>
    public sealed partial class FactionRuntime
    {
        /// <summary>Set by the host: fills the list with every player whose presence can spawn a fleet
        /// (the same set <c>isPlayerWithin</c> counts), with their motion. Null leaves the brake and the
        /// force radius off.</summary>
        public Action<List<PlayerMotion>> FillPlayerMotions { get; set; }

        private readonly Dictionary<string, DateTime> _chaseBrakedAt = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        private DateTime _chaseBrakePruneUtc;
        private readonly ChaseIntent _chaseIntent = new ChaseIntent();
        private readonly List<PlayerMotion> _playerMotions = new List<PlayerMotion>();

        /// <summary>Fleets a player was seen going after within the grace.</summary>
        public int ChasedFleetCount { get { return _chaseIntent.Count; } }

        /// <summary>Reads the players' motion once per observation pass.</summary>
        private void RefreshPlayerMotions(DateTime now)
        {
            _playerMotions.Clear();
            Action<List<PlayerMotion>> fill = FillPlayerMotions;
            if (fill != null) fill(_playerMotions);
            _chaseIntent.Prune(now, _tuning);
        }

        /// <summary>Whether a player is going after this fleet, marking it chased if one is now.</summary>
        private bool IsChased(PendingFleetAction fleet, Vec3 posKm, DateTime now)
        {
            string id = fleet.FleetId ?? fleet.LogId;
            if (id == null) return false;
            _chaseIntent.BrakeDistanceKm(id, posKm, _playerMotions, now, _tuning);
            return _chaseIntent.IsChased(id, now, _tuning);
        }

        /// <summary>Whether a player going after the fleet at <paramref name="posKm"/> is within the
        /// force radius of it.</summary>
        private bool ForcesSpawn(PendingFleetAction fleet, Vec3 posKm, Func<Vec3, double, bool> isPlayerWithin, DateTime now)
        {
            return _tuning.ForceSpawnRadiusKm > 0 && isPlayerWithin(posKm, _tuning.ForceSpawnRadiusKm)
                && IsChased(fleet, posKm, now);
        }

        /// <summary>Slows the abstract fleet at <paramref name="fi"/> for the time since it was last
        /// braked, if it is moving faster than the cap at its distance from the player going after it. True
        /// when its schedule was pushed back, and the caller rereads it.</summary>
        private bool ApplyChaseBrake(FactionState st, int fi, PendingFleetAction fleet, Vec3 posKm, DateTime now)
        {
            if (FillPlayerMotions == null || fleet.FleetId == null || fleet.IsBench || _tuning.ChaseBrakeStartKm <= 0) return false;

            double cap = ChaseBrake.SpeedCapKmPerMin(
                _chaseIntent.BrakeDistanceKm(fleet.FleetId, posKm, _playerMotions, now, _tuning), _tuning);
            if (double.IsInfinity(cap)) { _chaseBrakedAt.Remove(fleet.FleetId); return false; }

            DateTime last;
            bool had = _chaseBrakedAt.TryGetValue(fleet.FleetId, out last);
            _chaseBrakedAt[fleet.FleetId] = now;
            if (!had || HeldElsewhere(fleet.FleetId, now)) return false;

            TimeSpan gap = now - last;
            if (gap <= TimeSpan.Zero || gap.TotalSeconds > CombatHoldTracker.GapSeconds) return false;
            TimeSpan freeze = ChaseBrake.FreezeFor(ChaseBrake.NominalSpeedKmPerMin(fleet, now, _tuning), cap, gap);
            if (freeze <= TimeSpan.Zero) return false;
            st.PendingFleets[fi] = FactionsLoadActuator.Freeze(fleet, freeze);
            return true;
        }

        /// <summary>Whether another hold already froze this fleet's schedule in the last few seconds.
        /// Each of them stops it outright, so a brake on top would move it backwards.</summary>
        private bool HeldElsewhere(string fleetId, DateTime now)
        {
            if (_combatHolds.IsHolding(fleetId, now) || _waveSiteOfFleet.ContainsKey(fleetId)) return true;
            DateTime at;
            if (_queueHeldAt.TryGetValue(fleetId, out at) && Recent(at, now)) return true;
            return _combatHeldAt.TryGetValue(fleetId, out at) && Recent(at, now);
        }

        /// <summary>Whether a hold stopped or slowed this fleet in the last few seconds: the chase brake,
        /// or any hold <see cref="HeldElsewhere"/> names.</summary>
        private bool HeldWhenOrdered(string fleetId, DateTime now)
        {
            if (string.IsNullOrEmpty(fleetId)) return false;
            DateTime at;
            return HeldElsewhere(fleetId, now) || (_chaseBrakedAt.TryGetValue(fleetId, out at) && Recent(at, now));
        }

        private static bool Recent(DateTime at, DateTime now)
        {
            TimeSpan since = now - at;
            return since >= TimeSpan.Zero && since.TotalSeconds <= CombatHoldTracker.GapSeconds;
        }

        /// <summary>Drops brake stamps for fleets that resolved or materialised while braked.</summary>
        private void PruneChaseBrake(DateTime now)
        {
            if (_chaseBrakedAt.Count == 0 || now < _chaseBrakePruneUtc) return;
            _chaseBrakePruneUtc = now.AddMinutes(1);
            List<string> stale = null;
            foreach (KeyValuePair<string, DateTime> e in _chaseBrakedAt)
                if (!Recent(e.Value, now)) (stale ?? (stale = new List<string>())).Add(e.Key);
            if (stale != null) foreach (string id in stale) _chaseBrakedAt.Remove(id);
        }
    }
}
