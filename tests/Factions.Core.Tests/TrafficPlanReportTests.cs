using System;
using System.Collections.Generic;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>The <c>factions nexus</c> traffic-plan line: whether each shard is planned against its
    /// reported budget or as unlimited, and what each neighbourhood uses of its share.</summary>
    public class TrafficPlanReportTests
    {
        private static readonly TrafficPresence.Settings S = new TrafficPresence.Settings
        {
            CeilingRadiusKm = 15, OverShareWeight = 0.5, ShedHysteresis = 0.10, ShedMinDistanceKm = 5, MaxShedPerPlan = 1,
        };

        private static TrafficPresence.Plan PlanFor(byte server, double agentBudget, bool reported)
        {
            var players = new[] { new TrafficPresence.Player { Party = "p", PosKm = new Vec3(1000, 0, 0), Server = server } };
            var fleets = new[]
            {
                new TrafficPresence.Fleet { Key = "a", PosKm = new Vec3(1001, 0, 0), CostMs = 4, BaseMs = 4, Civilian = true },
                new TrafficPresence.Fleet { Key = "b", PosKm = new Vec3(1002, 0, 0), CostMs = 4, BaseMs = 4, Civilian = true },
                new TrafficPresence.Fleet { Key = "c", PosKm = new Vec3(1003, 0, 0), CostMs = 4, BaseMs = 4, Civilian = true },
            };
            var servers = new Dictionary<byte, TrafficPresence.ServerLoad>();
            if (reported) servers[server] = new TrafficPresence.ServerLoad { BudgetMs = agentBudget, KCivilian = 1, KCombat = 1 };
            return TrafficPresence.Compute(players, fleets, 100, S, null, null, DateTime.MinValue, servers);
        }

        [Fact]
        public void AFreshReportIsShownWithTheNeighbourhoodItLimits()
        {
            TrafficPresence.Plan plan = PlanFor(2, 10, true);
            var reports = new[] { new TrafficPlanReport.ServerReport { Server = 2, AgeSeconds = 1, BudgetMs = 10, KCivilian = 1.25, KCombat = 3 } };

            string line = TrafficPlanReport.Describe(reports, plan, 30);

            Assert.Contains("local budget=100.00ms", line);
            Assert.Contains("server2 report age=1s budget=10.00ms kCiv=1.25 kCombat=3.00", line);
            Assert.Contains("server2 1p share=10.00ms live=0.00ms demand=12.00ms admitted=2 refused=1", line);
            Assert.DoesNotContain("unlimited", line);
        }

        /// <summary>The case the line exists to expose: a shard with players and no fresh report is
        /// planned as unlimited.</summary>
        [Fact]
        public void AShardWithNeighbourhoodsAndNoReportIsNamedUnlimited()
        {
            TrafficPresence.Plan plan = PlanFor(2, 0, false);

            string line = TrafficPlanReport.Describe(new TrafficPlanReport.ServerReport[0], plan, 30);

            Assert.Contains("server2 NO REPORT (unlimited)", line);
            Assert.Contains("server2 1p share=12.00ms live=0.00ms demand=12.00ms admitted=3 refused=0", line);
        }

        /// <summary>What is already in the world is read against the share it should fit.</summary>
        [Fact]
        public void ALiveFleetOverTheShareShowsAsLive()
        {
            var players = new[] { new TrafficPresence.Player { Party = "p", PosKm = new Vec3(1000, 0, 0), Server = 2 } };
            var fleets = new[]
            {
                new TrafficPresence.Fleet { Key = "a", PosKm = new Vec3(1001, 0, 0), CostMs = 9, BaseMs = 9, Civilian = true, Materialised = true },
            };
            var servers = new Dictionary<byte, TrafficPresence.ServerLoad>
            {
                { 2, new TrafficPresence.ServerLoad { BudgetMs = 2, KCivilian = 1, KCombat = 1 } },
            };
            TrafficPresence.Plan plan = TrafficPresence.Compute(players, fleets, 100, S, null, null, DateTime.MinValue, servers);
            var reports = new[] { new TrafficPlanReport.ServerReport { Server = 2, AgeSeconds = 2, BudgetMs = 2, KCivilian = 1, KCombat = 1 } };

            string line = TrafficPlanReport.Describe(reports, plan, 30);

            Assert.Contains("server2 1p share=2.00ms live=9.00ms", line);
        }

        [Fact]
        public void AReportOlderThanTheMaxAgeIsMarkedStale()
        {
            var reports = new[] { new TrafficPlanReport.ServerReport { Server = 4, AgeSeconds = 45, BudgetMs = 2, KCivilian = 1, KCombat = 1 } };

            string line = TrafficPlanReport.Describe(reports, PlanFor(4, 0, false), 30);

            Assert.Contains("server4 report age=45s budget=2.00ms kCiv=1.00 kCombat=1.00 STALE (unlimited)", line);
            Assert.Contains("server4 NO REPORT (unlimited)", line);
        }

        [Fact]
        public void NoPlanYetStillListsTheReports()
        {
            var reports = new[] { new TrafficPlanReport.ServerReport { Server = 2, AgeSeconds = 0, BudgetMs = 5, KCivilian = 1, KCombat = 1 } };

            string line = TrafficPlanReport.Describe(reports, null, 30);

            Assert.StartsWith("traffic plan: none yet; server2 report age=0s budget=5.00ms", line);
            Assert.DoesNotContain("neighbourhoods", line);
        }
    }
}
