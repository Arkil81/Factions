using System;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>FAC-700: which squadrons answer fire outside a hold fight, and whose lead turns.</summary>
    public class SelfDefenceTests
    {
        private static readonly DateTime Now = new DateTime(2026, 12, 19, 12, 0, 0, DateTimeKind.Utc);

        private static PendingFleetAction Fleet(ActionKind kind, FleetStopKind stop)
        {
            return new PendingFleetAction
            {
                Kind = kind, CurrentStopKind = stop, DepartedUtc = Now.AddSeconds(-60), EstimatedArrivalUtc = Now.AddSeconds(120),
            };
        }

        [Theory]
        [InlineData(ActionKind.Haul)]
        [InlineData(ActionKind.Mine)]
        [InlineData(ActionKind.Trade)]
        [InlineData(ActionKind.Ferry)]
        [InlineData(ActionKind.Gift)]
        [InlineData(ActionKind.Expand)]
        [InlineData(ActionKind.Found)]
        public void A_carrier_does_not_turn(ActionKind kind)
        {
            Assert.False(SelfDefence.IsFightingKind(kind));
        }

        [Fact]
        public void The_fighting_kinds_are_exactly_these()
        {
            var fighting = new System.Collections.Generic.List<ActionKind>();
            foreach (ActionKind kind in Enum.GetValues(typeof(ActionKind)))
                if (SelfDefence.IsFightingKind(kind)) fighting.Add(kind);
            var expected = new[] { ActionKind.Raid, ActionKind.Retaliate, ActionKind.Conquer, ActionKind.Guard,
                                   ActionKind.Patrol, ActionKind.Reinforce, ActionKind.Campaign, ActionKind.Muster };
            Assert.Equal(expected.Length, fighting.Count);
            foreach (ActionKind kind in expected) Assert.Contains(kind, fighting);
        }

        [Theory]
        [InlineData(ActionKind.Haul, FleetStopKind.Service, true)]
        [InlineData(ActionKind.Trade, FleetStopKind.Intercept, true)]
        [InlineData(ActionKind.Raid, FleetStopKind.Service, true)]
        [InlineData(ActionKind.Raid, FleetStopKind.Engage, false)]
        [InlineData(ActionKind.Reinforce, FleetStopKind.Service, true)]
        [InlineData(ActionKind.Reinforce, FleetStopKind.Engage, false)]
        public void It_covers_every_squadron_its_hold_fight_does_not(ActionKind kind, FleetStopKind stop, bool applies)
        {
            Assert.Equal(applies, SelfDefence.Applies(Fleet(kind, stop), Now, new FactionTuning()));
        }

        [Fact]
        public void A_fleet_that_broke_off_only_gets_away()
        {
            PendingFleetAction raid = Fleet(ActionKind.Raid, FleetStopKind.Return);
            Assert.True(SelfDefence.Applies(raid, Now, new FactionTuning()));
            raid.RetreatReason = "repelled";
            Assert.False(SelfDefence.Applies(raid, Now, new FactionTuning()));
        }

        [Fact]
        public void A_bench_target_is_under_way_or_held()
        {
            PendingFleetAction patrol = BenchScenario.Target("t", "def", ActionKind.Patrol, "AAA", "bench:t", new Vec3(1, 2, 3),
                new Vec3(1, 0, 0), new[] { "hull" }, null, Now, 300, BenchFlags.HostileAny);
            Assert.False(patrol.HoldsStation(Now, new FactionTuning()));
            Assert.Equal(1 + BenchScenario.UnderWayKm, patrol.TargetPosKm.X, 6);
            PendingFleetAction haul = BenchScenario.Target("t", "def", ActionKind.Haul, "AAA", "bench:t", new Vec3(1, 2, 3),
                new Vec3(1, 0, 0), new[] { "hull" }, null, Now, 300, BenchFlags.HostileAny);
            Assert.True(haul.HoldsStation(Now, new FactionTuning()));
        }
    }
}
