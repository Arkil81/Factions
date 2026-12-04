using System;
using System.Collections.Generic;
using System.Linq;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>Traffic control's spawn rate (<see cref="TrafficSpawnRate"/>): near one player a civilian
    /// ship is admitted from abstract once per interval, whatever room the share has.</summary>
    public class TrafficSpawnRateTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 12, 4, 20, 0, 0, DateTimeKind.Utc);
        private static readonly Dictionary<string, Vec3> Stations = new Dictionary<string, Vec3>
        {
            { "N570", new Vec3(0, 0, 0) },
        };
        private static readonly TrafficPresence.Player[] One = { new TrafficPresence.Player { Party = "A", PosKm = new Vec3(0, 0, 0) } };

        private static TrafficPresence.Settings Settings(TrafficSpawnRate rate)
        {
            return new TrafficPresence.Settings { CeilingRadiusKm = 15, SpawnRate = rate };
        }

        private static TrafficPresence.Fleet Passing(string key, double x)
        {
            return new TrafficPresence.Fleet { Key = key, PosKm = new Vec3(x, 0, 0), CostMs = 0.1, Civilian = true };
        }

        private static TrafficPresence.Fleet Departure(string key)
        {
            return new TrafficPresence.Fleet
            {
                Key = key, PosKm = new Vec3(0.1, 0, 0), CostMs = 0.1, Civilian = true,
                QueueStation = "N570", QueueDeparture = true,
            };
        }

        private static TrafficPresence.Fleet Arrival(string key, double x)
        {
            return new TrafficPresence.Fleet
            {
                Key = key, PosKm = new Vec3(x, 0, 0), CostMs = 0.1, Civilian = true,
                QueueStation = "N570", Inbound = true,
            };
        }

        [Fact]
        public void OnlyTheNearestOfSeveralThatFitIsAdmittedInOneInterval()
        {
            var rate = new TrafficSpawnRate(20);
            TrafficPresence.Plan p = TrafficPresence.Compute(One, new[] { Passing("far", 9), Passing("near", 2) }, 10,
                                                             Settings(rate), null, null, T0);
            Assert.Equal(new[] { "near" }, p.Admitted.ToArray());
            Assert.Contains("far", p.Refused);
            Assert.Equal(1, p.Neighbourhoods[0].RateCapped);
            // Refused for the rate, not for room: the visible radius is not drawn in.
            Assert.Equal(15, p.Neighbourhoods[0].EffectiveRadiusKm);
        }

        [Fact]
        public void TheNextIsAdmittedOnceTheIntervalHasPassed()
        {
            var rate = new TrafficSpawnRate(20);
            Compute(rate, T0, Passing("a", 2), Passing("b", 5));
            TrafficPresence.Plan early = Compute(rate, T0.AddSeconds(19), Passing("b", 5));
            Assert.DoesNotContain("b", early.Admitted);
            TrafficPresence.Plan late = Compute(rate, T0.AddSeconds(20), Passing("b", 5));
            Assert.Contains("b", late.Admitted);
        }

        /// <summary>A ship admitted but not yet spawning is asked again by the next plan; it must not
        /// be charged twice, or lose its spawn to a ship that came nearer meanwhile.</summary>
        [Fact]
        public void AGrantedShipStaysAdmittedOnTheFollowingPlans()
        {
            var rate = new TrafficSpawnRate(20);
            Compute(rate, T0, Passing("a", 5));
            TrafficPresence.Plan p = Compute(rate, T0.AddSeconds(1), Passing("a", 5), Passing("b", 1));
            Assert.Contains("a", p.Admitted);
            Assert.DoesNotContain("b", p.Admitted);
        }

        [Fact]
        public void ADepartureOverTheRateIsClearedButLeavesAbstract()
        {
            var rate = new TrafficSpawnRate(20);
            var q = new StationQueues();
            // Join the queue first, then clear both at once with room for both.
            TrafficPresence.Compute(One, new[] { Departure("d1"), Departure("d2") }, 0, Settings(rate), Stations, q, T0);
            TrafficPresence.Plan p = TrafficPresence.Compute(One, new[] { Departure("d1"), Departure("d2") }, 10,
                                                             Settings(rate), Stations, q, T0.AddSeconds(1));
            Assert.Equal(new[] { "d1", "d2" }, p.Cleared.Select(e => e.Key).ToArray());
            Assert.Contains("d1", p.Admitted);
            Assert.DoesNotContain("d2", p.Admitted);
            Assert.DoesNotContain("d2", p.Queued);
            Assert.Equal(1, p.Neighbourhoods[0].RateCapped);
        }

        [Fact]
        public void AnArrivalDockingAtTheStationIsNotLimited()
        {
            var rate = new TrafficSpawnRate(20);
            var q = new StationQueues();
            TrafficPresence.Compute(One, new[] { Arrival("a1", 14), Arrival("a2", 13) }, 0, Settings(rate), Stations, q, T0);
            TrafficPresence.Plan p = TrafficPresence.Compute(One, new[] { Arrival("a1", 14), Arrival("a2", 13) }, 10,
                                                             Settings(rate), Stations, q, T0.AddSeconds(1));
            Assert.Contains("a1", p.Admitted);
            Assert.Contains("a2", p.Admitted);
            Assert.Equal(0, p.Neighbourhoods[0].RateCapped);
        }

        [Fact]
        public void TwoPlayersTogetherShareOneInterval()
        {
            var rate = new TrafficSpawnRate(20);
            var two = new[]
            {
                new TrafficPresence.Player { Party = "A", PosKm = new Vec3(0, 0, 0) },
                new TrafficPresence.Player { Party = "B", PosKm = new Vec3(1, 0, 0) },
            };
            TrafficPresence.Plan p = TrafficPresence.Compute(two, new[] { Passing("x", 2), Passing("y", 3) }, 10,
                                                             Settings(rate), null, null, T0);
            Assert.Single(p.Admitted);
            // Player B alone, a few seconds later, was charged for x too.
            var b = new[] { two[1] };
            TrafficPresence.Plan later = TrafficPresence.Compute(b, new[] { Passing("y", 3) }, 10, Settings(rate), null, null, T0.AddSeconds(5));
            Assert.DoesNotContain("y", later.Admitted);
        }

        [Fact]
        public void PlayersApartEachHaveTheirOwnInterval()
        {
            var rate = new TrafficSpawnRate(20);
            var apart = new[]
            {
                new TrafficPresence.Player { Party = "A", PosKm = new Vec3(0, 0, 0) },
                new TrafficPresence.Player { Party = "B", PosKm = new Vec3(100, 0, 0) },
            };
            TrafficPresence.Plan p = TrafficPresence.Compute(apart, new[] { Passing("x", 2), Passing("y", 102) }, 10,
                                                             Settings(rate), null, null, T0);
            Assert.Contains("x", p.Admitted);
            Assert.Contains("y", p.Admitted);
        }

        [Fact]
        public void ZeroTurnsTheLimitOff()
        {
            TrafficPresence.Plan p = Compute(new TrafficSpawnRate(0), T0, Passing("a", 2), Passing("b", 5));
            Assert.Equal(2, p.Admitted.Count);
        }

        [Fact]
        public void NoRateIsNoLimit()
        {
            TrafficPresence.Plan p = TrafficPresence.Compute(One, new[] { Passing("a", 2), Passing("b", 5) }, 10,
                                                             new TrafficPresence.Settings { CeilingRadiusKm = 15 }, null, null, T0);
            Assert.Equal(2, p.Admitted.Count);
        }

        private static TrafficPresence.Plan Compute(TrafficSpawnRate rate, DateTime now, params TrafficPresence.Fleet[] fleets)
        {
            return TrafficPresence.Compute(One, fleets, 10, Settings(rate), null, null, now);
        }
    }
}
