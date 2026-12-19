using System;
using System.Globalization;
using Factions.Core;

namespace Factions
{
    /// <summary>
    /// A fleet whose hull cannot hold itself up where its grid would appear stays simulated. The
    /// spawner lifts a grid to <see cref="VanillaFleetSpawner.SpawnGroundClearanceKm"/> over the
    /// ground under it; the heaviest hull, with its share of the hold, is weighed there
    /// (<see cref="PendingFleetResolver.LiftTwrAt"/>) against the figure the flight controller hands a
    /// launch back at (<see cref="FactionTuning.LaunchAbortLiftTwr"/>). Below it the grid would only
    /// fall, so it is not spawned and the leg goes on in the sim. See docs/fleet-events.md,
    /// "Current materialization behaviour".
    /// </summary>
    public sealed partial class FactionRuntime
    {
        /// <summary>How long a refused fleet waits before it is weighed again, at the point it has
        /// moved on to.</summary>
        private static readonly TimeSpan LiftRefusedBackoff = TimeSpan.FromSeconds(10);

        /// <summary>One <c>SPAWN_REFUSED</c> line per fleet per this long, however often it is weighed.</summary>
        private static readonly TimeSpan LiftRefusedLogEvery = TimeSpan.FromMinutes(5);

        private readonly TimedHold<string> _liftRefusedLogged = new TimedHold<string>(StringComparer.Ordinal);

        /// <summary>True when <paramref name="fleet"/>'s grid, materialised at <paramref name="posKm"/>
        /// lifted clear of the ground, could not hold itself up. Arms the rematerialise hold for
        /// <see cref="LiftRefusedBackoff"/> when it refuses.</summary>
        private bool LiftRefuses(PendingFleetAction fleet, Vec3 posKm, DateTime now)
        {
            if (fleet.IsBench || _tuning == null || _world == null || _tuning.LaunchAbortLiftTwr <= 0) return false;

            double raisedKm;
            Vec3 at = PlanetGeometry.AboveGround(_world.Planets, posKm, VanillaFleetSpawner.SpawnGroundClearanceKm,
                                                 out raisedKm);
            double twr = PendingFleetResolver.LiftTwrAt(fleet, _world, _tuning, at);
            if (twr >= _tuning.LaunchAbortLiftTwr) return false;

            string id = fleet.FleetId ?? "";
            if (id.Length > 0) _rematerialiseAfter.Arm(id, now, LiftRefusedBackoff);
            if (id.Length == 0 || !_liftRefusedLogged.IsHeld(id, now))
            {
                if (id.Length > 0) _liftRefusedLogged.Arm(id, now, LiftRefusedLogEvery);
                PlanetRecord body = PlanetGeometry.GroundBody(_world.Planets, at);
                _log.Write("SPAWN_REFUSED " + fleet.LogId + " " + fleet.ActorTag + " kind=" + fleet.Kind
                           + " reason=cannot_hold_altitude"
                           + " twr=" + twr.ToString("F2", CultureInfo.InvariantCulture)
                           + " g=" + _world.Planets.GravityAt(at).ToString("F2", CultureInfo.InvariantCulture)
                           + " air=" + ThrustPhysics.AirDensity(_world.Planets, at).ToString("F2", CultureInfo.InvariantCulture)
                           + " altKm=" + (body == null ? "n/a"
                                 : (at.DistanceTo(body.Center) - body.SurfaceRadius).ToString("F2", CultureInfo.InvariantCulture))
                           + " raisedM=" + (raisedKm * 1000.0).ToString("F0", CultureInfo.InvariantCulture)
                           + " prefab=" + (fleet.ShipPrefabId ?? ""));
            }
            return true;
        }
    }
}
