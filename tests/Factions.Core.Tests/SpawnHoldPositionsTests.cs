using System;
using System.Collections.Generic;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    public class SpawnHoldPositionsTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 11, 29, 9, 52, 15, DateTimeKind.Utc);
        private const double ObservationKm = 15.0;
        private const double KeepKm = 16.0;

        /// <summary>600 km in a minute: well past the keep radius within the two seconds a spawn
        /// takes to load, which is the case that churned.</summary>
        private static PendingFleetAction FastLeg()
        {
            return new PendingFleetAction
            {
                OriginPosKm = new Vec3(0, 0, 0),
                TargetPosKm = new Vec3(600, 0, 0),
                DepartedUtc = T0,
                EstimatedArrivalUtc = T0.AddMinutes(1),
            };
        }

        [Fact]
        public void AHeldSpawnStaysWhereItWasOrderedWhileItsScheduleRunsOn()
        {
            var player = new Vec3(0, 0, 0);
            PendingFleetAction fleet = FastLeg();
            DateTime ordered = T0.AddSeconds(1.2);
            Vec3 atOrder = fleet.CurrentPosKm(ordered);
            Assert.True(atOrder.DistanceTo(player) <= ObservationKm);

            var holds = new SpawnHoldPositions();
            holds.Hold("K", atOrder);

            DateTime loading = ordered.AddSeconds(2);
            Assert.True(fleet.CurrentPosKm(loading).DistanceTo(player) > KeepKm);
            Vec3 measured = holds.PositionKm("K", fleet, loading, null);
            Assert.Equal(atOrder.X, measured.X, 9);
            Assert.True(measured.DistanceTo(player) <= KeepKm);
        }

        [Fact]
        public void AnUnheldOrReleasedSpawnIsMeasuredOnItsSchedule()
        {
            PendingFleetAction fleet = FastLeg();
            DateTime now = T0.AddSeconds(3);
            var holds = new SpawnHoldPositions();
            Assert.Equal(fleet.CurrentPosKm(now).X, holds.PositionKm("K", fleet, now, null).X, 9);

            holds.Hold("K", new Vec3(1, 0, 0));
            holds.Release("K");
            Assert.Equal(fleet.CurrentPosKm(now).X, holds.PositionKm("K", fleet, now, null).X, 9);
            Assert.Equal(0, holds.Count);
        }

        [Fact]
        public void HoldsAreKeyedPerSpawn()
        {
            var holds = new SpawnHoldPositions();
            holds.Hold("A", new Vec3(1, 0, 0));
            holds.Hold("B", new Vec3(2, 0, 0));
            Vec3 a, b;
            Assert.True(holds.TryGet("A", out a));
            Assert.True(holds.TryGet("B", out b));
            Assert.Equal(1, a.X);
            Assert.Equal(2, b.X);
            holds.Hold(null, new Vec3(3, 0, 0));
            holds.Hold("", new Vec3(3, 0, 0));
            Assert.Equal(2, holds.Count);
        }

        [Fact]
        public void RetainDropsHoldsWhoseSpawnIsNoLongerPending()
        {
            var holds = new SpawnHoldPositions();
            holds.Hold("live", new Vec3(1, 0, 0));
            holds.Hold("gone", new Vec3(2, 0, 0));
            var pending = new HashSet<string> { "live" };
            holds.Retain(pending.Contains);
            Vec3 p;
            Assert.True(holds.TryGet("live", out p));
            Assert.False(holds.TryGet("gone", out p));
        }
    }
}
