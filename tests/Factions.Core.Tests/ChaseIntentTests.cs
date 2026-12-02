using System;
using System.Collections.Generic;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>FAC-544: a fleet brakes, and is force-spawned, only for a player going after it. A parked
    /// player or one crossing a lane draws no traffic in.</summary>
    public class ChaseIntentTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);

        private static FactionTuning Tuning()
        {
            return new FactionTuning
            {
                FleetSpeedKmPerMin = 500, FleetSpeedMinKmPerMin = 30, FleetAccelKmPerMin2 = 4608,
                ObservationRadiusKm = 15, ChaseBrakeStartKm = 100, ChaseBrakeFloorKmPerMin = 25, ForceSpawnRadiusKm = 3,
                ChaseIntentMinMps = 20, ChaseIntentConeDeg = 45, ChaseIntentGraceSeconds = 20,
            };
        }

        private static PlayerMotion At(double x, double y, double z, double vx, double vy, double vz)
        {
            return new PlayerMotion { PosKm = new Vec3(x, y, z), VelMps = new Vec3(vx, vy, vz) };
        }

        [Fact]
        public void OnlyAPlayerMovingTowardsTheFleetInsideTheConeIsClosingOnIt()
        {
            FactionTuning t = Tuning();
            var fleet = new Vec3(10, 0, 0);
            Assert.True(ChaseIntent.IsClosing(At(0, 0, 0, 100, 0, 0), fleet, t));
            // 40 degrees off the bearing: a pilot leading the target.
            Assert.True(ChaseIntent.IsClosing(At(0, 0, 0, 100 * Math.Cos(0.698), 100 * Math.Sin(0.698), 0), fleet, t));
            // 60 degrees off: crossing in front of it.
            Assert.False(ChaseIntent.IsClosing(At(0, 0, 0, 50, 86.6, 0), fleet, t));
            // Square across the lane, away from it, parked, and drifting under the minimum.
            Assert.False(ChaseIntent.IsClosing(At(0, 0, 0, 0, 100, 0), fleet, t));
            Assert.False(ChaseIntent.IsClosing(At(0, 0, 0, -100, 0, 0), fleet, t));
            Assert.False(ChaseIntent.IsClosing(At(0, 0, 0, 0, 0, 0), fleet, t));
            Assert.False(ChaseIntent.IsClosing(At(0, 0, 0, 10, 0, 0), fleet, t));
        }

        /// <summary>The production case: a player flying through a hub with traffic all round them.
        /// Under the v0.635 brake all six fleets braked; now only the one ahead of them does.</summary>
        [Fact]
        public void APlayerFlyingThroughAHubBrakesOnlyTheFleetAhead()
        {
            FactionTuning t = Tuning();
            var intent = new ChaseIntent();
            var players = new List<PlayerMotion> { At(0, 0, 0, 300, 0, 0) };
            int braked = 0;
            for (int k = 0; k < 6; k++)
            {
                double a = k * Math.PI / 3;
                var pos = new Vec3(40 * Math.Cos(a), 40 * Math.Sin(a), 0);
                double d = intent.BrakeDistanceKm("f" + k, pos, players, T0, t);
                if (!double.IsPositiveInfinity(ChaseBrake.SpeedCapKmPerMin(d, t))) braked++;
            }
            Assert.Equal(1, braked);
            Assert.True(intent.IsChased("f0", T0, t));
            Assert.False(intent.IsChased("f1", T0, t));

            // The same hub with the player parked: nothing brakes, nothing is chased.
            var parked = new ChaseIntent();
            var still = new List<PlayerMotion> { At(0, 0, 0, 0, 0, 0) };
            for (int k = 0; k < 6; k++)
            {
                double a = k * Math.PI / 3;
                Assert.True(double.IsPositiveInfinity(
                    parked.BrakeDistanceKm("f" + k, new Vec3(40 * Math.Cos(a), 40 * Math.Sin(a), 0), still, T0, t)));
            }
            Assert.Equal(0, parked.Count);
        }

        /// <summary>A wobble in the chase keeps the brake on for the grace, against the nearest player,
        /// and releases it after.</summary>
        [Fact]
        public void AChasedFleetStaysChasedThroughTheGrace_ThenIsReleased()
        {
            FactionTuning t = Tuning();
            var intent = new ChaseIntent();
            var fleet = new Vec3(10, 0, 0);
            Assert.Equal(10, intent.BrakeDistanceKm("f", fleet, new List<PlayerMotion> { At(0, 0, 0, 200, 0, 0) }, T0, t), 6);

            var rolled = new List<PlayerMotion> { At(1, 0, 0, 0, 200, 0) };
            Assert.Equal(9, intent.BrakeDistanceKm("f", fleet, rolled, T0.AddSeconds(15), t), 6);
            Assert.True(intent.IsChased("f", T0.AddSeconds(15), t));

            Assert.True(double.IsPositiveInfinity(intent.BrakeDistanceKm("f", fleet, rolled, T0.AddSeconds(21), t)));
            Assert.False(intent.IsChased("f", T0.AddSeconds(21), t));
            intent.Prune(T0.AddSeconds(21), t);
            Assert.Equal(0, intent.Count);
        }

        /// <summary>A player past the brake start is closing on nothing, and a second player closing on
        /// the fleet is the one it brakes against, not a nearer one who is not.</summary>
        [Fact]
        public void TheBrakeIsAgainstTheClosingPlayer_WithinTheBrakeStart()
        {
            FactionTuning t = Tuning();
            var intent = new ChaseIntent();
            var fleet = new Vec3(0, 0, 0);
            Assert.True(double.IsPositiveInfinity(
                intent.BrakeDistanceKm("far", fleet, new List<PlayerMotion> { At(-150, 0, 0, 300, 0, 0) }, T0, t)));

            var two = new List<PlayerMotion> { At(5, 0, 0, 0, 0, 0), At(-30, 0, 0, 300, 0, 0) };
            Assert.Equal(30, intent.BrakeDistanceKm("f", fleet, two, T0, t), 6);
        }

        /// <summary>The chase FAC-539 was built for still works: a fleet cruising past a player who turns
        /// towards it brakes and stays in range long enough to spawn. A parked player at the same spot
        /// watches it cross in seconds.</summary>
        [Fact]
        public void AChasedFleetStaysInRange_AnUnchasedOneCrossesInSeconds()
        {
            Assert.InRange(SecondsInRange(chasing: true), 40, 120);
            Assert.InRange(SecondsInRange(chasing: false), 0, 5);
        }

        private static double SecondsInRange(bool chasing)
        {
            FactionTuning t = Tuning();
            var intent = new ChaseIntent();
            var fleet = new PendingFleetAction
            {
                FleetId = "f1", OriginPosKm = new Vec3(0, 0, 0), TargetPosKm = new Vec3(2000, 0, 0),
                DepartedUtc = T0, EstimatedArrivalUtc = T0.AddMinutes(4.1),
            };
            var player = new Vec3(1000, 5, 0);
            TimeSpan dt = TimeSpan.FromMilliseconds(100);
            double inRange = 0;
            for (DateTime now = T0 + dt; now < T0.AddMinutes(10); now += dt)
            {
                Vec3 pos = fleet.CurrentPosKm(now, t);
                // The chaser points at the fleet at 400 m/s and, being slower than it, holds station.
                Vec3 vel = new Vec3(0, 0, 0);
                if (chasing)
                {
                    double dx = pos.X - player.X, dy = pos.Y - player.Y, dz = pos.Z - player.Z;
                    double n = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                    if (n > 0) vel = new Vec3(400 * dx / n, 400 * dy / n, 400 * dz / n);
                }
                var players = new List<PlayerMotion> { new PlayerMotion { PosKm = player, VelMps = vel } };
                double cap = ChaseBrake.SpeedCapKmPerMin(intent.BrakeDistanceKm("f1", pos, players, now, t), t);
                TimeSpan freeze = ChaseBrake.FreezeFor(ChaseBrake.NominalSpeedKmPerMin(fleet, now, t), cap, dt);
                if (freeze > TimeSpan.Zero) { fleet = FactionsLoadActuator.Freeze(fleet, freeze); pos = fleet.CurrentPosKm(now, t); }
                if (pos.DistanceTo(player) <= 15) inRange += dt.TotalSeconds;
                if (pos.X > 1300) break;
            }
            return inRange;
        }
    }
}
