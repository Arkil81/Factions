using System;
using System.Collections.Generic;
using System.Linq;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>A deposit's owner taking a slot from a foreign Mine trip (MinePreemption), and a
    /// roster trip carrying wanted ore only up to its gap (MineTargeting.ComposeWithinBudget).</summary>
    public partial class OperationsManagerTests
    {
        /// <summary>F's foreign trip is half way through its dwell at OWN's one-slot deposit, and OWN
        /// has a standing Mine order whose catchment holds that deposit and a drill parked on it.</summary>
        private static List<FactionState> PreemptionWorld(out WorldModel world, out FactionState miner,
            out FactionState owner, out PendingFleetAction dwelling)
        {
            List<FactionState> roster = ForeignDepositWorld(out world, out miner, out owner);
            world.Tuning.MineMaxMinersPerDeposit = 1;
            AddNodeAt(world, "OwnHub", new Vec3(5, 0, 0), tag: "OWN");
            var log = new List<string>();
            MineDispatchOutcome outcome;
            Assert.Equal(PlayerMineResult.Ok, TriggerForeign(world, miner, roster, log, out outcome));
            Assert.Equal(MineDispatchOutcome.Dispatched, outcome);

            for (int i = 0; i < 4; i++)
            {
                PendingFleetAction f = miner.PendingFleets.Single(x => x.Kind == ActionKind.Mine);
                if (f.CurrentStopKind == FleetStopKind.Mine) break;
                world.UtcNow = f.EstimatedArrivalUtc.AddSeconds(1);
                PendingFleetResolver.ResolveArrivals(roster, world, world.Tuning, new SeededRandom(1), log,
                    prices: new FlatOrePrices(10), itemVolumes: MineTestVolumes);
            }
            dwelling = miner.PendingFleets.Single(x => x.Kind == ActionKind.Mine);
            Assert.Equal(FleetStopKind.Mine, dwelling.CurrentStopKind);
            world.UtcNow = dwelling.DepartedUtc.AddTicks((dwelling.EstimatedArrivalUtc - dwelling.DepartedUtc).Ticks / 2);

            StandingOrderFixtures.AddMineOrder(owner, "OwnHub", 60, world.UtcNow);
            return roster;
        }

        [Fact]
        public void TheOwner_TakesItsFullDepositFromAForeignTrip_WhenItHasAHullToSend()
        {
            WorldModel world; FactionState miner, owner; PendingFleetAction dwelling;
            List<FactionState> roster = PreemptionWorld(out world, out miner, out owner, out dwelling);
            var log = new List<string>();

            new OperationsManager(itemVolumes: MineTestVolumes).Tick(roster, world, world.Tuning, log);

            Assert.Single(owner.PendingFleets, f => f.Kind == ActionKind.Mine);
            Assert.Contains(log, l => l.Contains("OWN MINE_AUTO_SCAN") && l.Contains("Deposit:preempting"));
            KeyValuePair<string, string> request = Assert.Single(world.PendingMinePreemptions);
            Assert.Equal("Deposit", request.Key);
            Assert.Equal("OWN", request.Value);
        }

        [Fact]
        public void WithTheSwitchOff_TheOwnerFindsItsDepositFull_AndAsksForNothing()
        {
            WorldModel world; FactionState miner, owner; PendingFleetAction dwelling;
            List<FactionState> roster = PreemptionWorld(out world, out miner, out owner, out dwelling);
            world.MinePreemptionOn = false;
            var log = new List<string>();

            new OperationsManager(itemVolumes: MineTestVolumes).Tick(roster, world, world.Tuning, log);

            Assert.DoesNotContain(owner.PendingFleets, f => f.Kind == ActionKind.Mine);
            Assert.Contains(log, l => l.Contains("OWN MINE_AUTO_SCAN") && l.Contains("Deposit:full"));
            Assert.Empty(world.PendingMinePreemptions);
        }

        [Fact]
        public void AnOwnerWithNoHull_EvictsNobody()
        {
            WorldModel world; FactionState miner, owner; PendingFleetAction dwelling;
            List<FactionState> roster = PreemptionWorld(out world, out miner, out owner, out dwelling);
            world.Graph.Nodes["Deposit"].ShipStock.Clear();
            var log = new List<string>();

            new OperationsManager(itemVolumes: MineTestVolumes).Tick(roster, world, world.Tuning, log);

            Assert.DoesNotContain(owner.PendingFleets, f => f.Kind == ActionKind.Mine);
            Assert.Empty(world.PendingMinePreemptions);
        }

        /// <summary>The cut, end to end: the foreign trip half way through its dwell leaves in the
        /// same arrivals pass with half its target, pays the owner's fee on that, and both factions
        /// get the event.</summary>
        [Fact]
        public void ACutForeignTrip_LeavesWithWhatItHadLoaded_AndPaysOnThat()
        {
            WorldModel world; FactionState miner, owner; PendingFleetAction dwelling;
            List<FactionState> roster = PreemptionWorld(out world, out miner, out owner, out dwelling);
            new OperationsManager(itemVolumes: MineTestVolumes).Tick(roster, world, world.Tuning, new List<string>());
            Assert.Single(world.PendingMinePreemptions);
            world.ClearPendingEvents();
            var log = new List<string>();

            PendingFleetResolver.ResolveArrivals(roster, world, world.Tuning, new SeededRandom(1), log,
                prices: new FlatOrePrices(10), itemVolumes: MineTestVolumes);

            Assert.Empty(world.PendingMinePreemptions);
            Assert.Contains(log, l => l.StartsWith("MINE_PREEMPTED ") && l.Contains(" F @ Deposit owner=OWN ratio=0.50"));
            Assert.Contains(log, l => l.Contains("MINE_EXTRACTED") && l.Contains(" F @ Deposit"));
            Assert.Contains(log, l => l.Contains("MINE_FEE") && l.Contains("owner=OWN"));

            PendingFleetAction cut = miner.PendingFleets.Single(f => f.Kind == ActionKind.Mine);
            Assert.NotEqual(FleetStopKind.Mine, cut.CurrentStopKind);
            long loaded = cut.Cargo.Values.Sum();
            long fullLoad = (long)(dwelling.MineTargetLiters / 0.37);   // MineTestVolumes: 0.37 L a unit of ore
            Assert.True(loaded > 0 && loaded <= fullLoad / 2 + 1, "loaded " + loaded + " of a full " + fullLoad);
            FactionEvent e = Assert.Single(world.PendingEvents, x => x.Kind == FactionEventKind.MinePreempted);
            Assert.Equal("F", e.ActorTag);
            Assert.Equal("OWN", e.OtherTag);
            Assert.Equal("Deposit", e.NodeId);
        }

        [Fact]
        public void TheCut_TakesTheForeignTripFurthestThroughItsDwell_AndNeverTheOwnersOwn()
        {
            WorldModel world = MakeWorld();
            DateTime t0 = world.UtcNow;
            var a = MakeState("A");
            var b = MakeState("B");
            var own = MakeState("OWN");
            Func<string, double, PendingFleetAction> dwell = (tag, done) => new PendingFleetAction
            {
                Kind = ActionKind.Mine, ActorTag = tag, FleetId = tag + done, TargetNodeId = "Deposit",
                CurrentStopKind = FleetStopKind.Mine, MineTargetLiters = 1000,
                MineWeights = new Dictionary<string, double> { { "Ore:Iron", 1.0 } },
                DepartedUtc = t0.AddSeconds(-100 * done), EstimatedArrivalUtc = t0.AddSeconds(100 * (1 - done)),
            };
            a.PendingFleets.Add(dwell("A", 0.25));
            b.PendingFleets.Add(dwell("B", 0.75));
            own.PendingFleets.Add(dwell("OWN", 0.9));
            MinePreemption.Request(world, "Deposit", "OWN");
            var log = new List<string>();

            Assert.Equal(1, MinePreemption.Apply(new List<FactionState> { a, b, own }, world, log));

            Assert.Equal(1000, a.PendingFleets[0].MineTargetLiters, 6);
            Assert.Equal(750, b.PendingFleets[0].MineTargetLiters, 6);
            Assert.Equal(t0, b.PendingFleets[0].EstimatedArrivalUtc);
            Assert.Equal(1000, own.PendingFleets[0].MineTargetLiters, 6);
            Assert.Empty(world.PendingMinePreemptions);
        }

        [Fact]
        public void WithTheSwitchOff_QueuedCutsAreDropped()
        {
            WorldModel world = MakeWorld();
            world.MinePreemptionOn = false;
            var a = MakeState("A");
            a.PendingFleets.Add(new PendingFleetAction
            {
                Kind = ActionKind.Mine, ActorTag = "A", TargetNodeId = "Deposit", CurrentStopKind = FleetStopKind.Mine,
                MineTargetLiters = 1000, DepartedUtc = world.UtcNow.AddSeconds(-50),
                EstimatedArrivalUtc = world.UtcNow.AddSeconds(50),
            });
            MinePreemption.Request(world, "Deposit", "OWN");

            Assert.Equal(0, MinePreemption.Apply(new List<FactionState> { a }, world, new List<string>()));
            Assert.Equal(1000, a.PendingFleets[0].MineTargetLiters, 6);
            Assert.Empty(world.PendingMinePreemptions);
        }

        // ---- the gap budget ---------------------------------------------------------------------

        private static SpatialNode IronNickelDeposit(WorldModel world)
        {
            SpatialNode d = AddOreFieldNode(world, "D", new Vec3(0, 0, 0));
            d.Deposit = new NodeDeposit();
            d.Deposit.Entries.Add(new DepositEntry("Iron", 1.0, 100.0));
            d.Deposit.Entries.Add(new DepositEntry("Nickel", 1.0, 100.0));
            return d;
        }

        [Fact]
        public void ComposeWithinBudget_LeavesTheWantedMix_WhenTheGapCoversTheLoad()
        {
            WorldModel world = MakeWorld();
            SpatialNode d = IronNickelDeposit(world);
            var wanted = new Dictionary<string, double> { { "Ore:Nickel", 1.0 } };
            var budget = new Dictionary<string, double> { { "Ore:Nickel", 5000 } };

            Dictionary<string, double> w = MineTargeting.ComposeWithinBudget(d, world.Tuning, wanted, budget, 1000, k => 1.0);

            Assert.Same(wanted, w);
        }

        [Fact]
        public void ComposeWithinBudget_FillsWhatTheGapDoesNotCover_WithTheNaturalMix()
        {
            WorldModel world = MakeWorld();
            SpatialNode d = IronNickelDeposit(world);
            Dictionary<string, double> natural = MineTargeting.ComputeTargetWeights(d, world.Tuning, null);
            var wanted = new Dictionary<string, double> { { "Ore:Nickel", 1.0 } };
            var budget = new Dictionary<string, double> { { "Ore:Nickel", 100 } };

            // 2 L a unit: 100 units of gap are 200 L of a 1,000 L load.
            Dictionary<string, double> w = MineTargeting.ComposeWithinBudget(d, world.Tuning, wanted, budget, 1000, k => 2.0);

            Assert.Equal(0.2 + natural["Ore:Nickel"] * 0.8, w["Ore:Nickel"], 6);
            Assert.Equal(natural["Ore:Iron"] * 0.8, w["Ore:Iron"], 6);
            Assert.Equal(1.0, w.Values.Sum(), 6);
        }

        [Fact]
        public void ComposeWithinBudget_IsTheNaturalMix_OnceTheGapIsSpent()
        {
            WorldModel world = MakeWorld();
            SpatialNode d = IronNickelDeposit(world);
            Dictionary<string, double> natural = MineTargeting.ComputeTargetWeights(d, world.Tuning, null);
            var wanted = new Dictionary<string, double> { { "Ore:Nickel", 1.0 } };
            var budget = new Dictionary<string, double> { { "Ore:Nickel", -50 } };

            Dictionary<string, double> w = MineTargeting.ComposeWithinBudget(d, world.Tuning, wanted, budget, 1000, k => 1.0);

            foreach (KeyValuePair<string, double> kv in natural) Assert.Equal(kv.Value, w[kv.Key], 6);
        }
    }
}
