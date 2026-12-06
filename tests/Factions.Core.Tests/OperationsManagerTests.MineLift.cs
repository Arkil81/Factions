using System;
using System.Collections.Generic;
using System.Linq;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>A Mine trip is sized for what the hull can lift home, not for its whole hold.</summary>
    public partial class OperationsManagerTests
    {
        private static readonly IItemMassCatalogue MineTestMasses =
            new FakeMassCatalogue().Set("Ore:Iron", 1.0).Set("Ore:Stone", 1.0).Set("Ore:Gold", 1.0);

        /// <summary>F's own deposit with a 10,000 L "Miner" parked on it, in 1 g, whose thrust lifts
        /// a few hundred kilograms of cargo; the hub "Base" 20 km away.</summary>
        private static FactionState LiftBoundMineWorld(out WorldModel world, out double liftKg)
        {
            world = MakeWorld();
            world.Tuning = TestSupport.Tuning();
            var cat = new FakePrefabCatalogue();
            cat.SetHydrogenDown("Miner", dryMassKg: 1000, forceN: 15000);
            cat.CargoLitersByPrefab["Miner"] = 10000;
            world.PrefabCatalogue = cat;
            world.Planets = new ConstantGravityCatalogue(1.0);
            SpatialNode deposit = AddOreFieldNode(world, "Deposit", new Vec3(0, 0, 0));
            StockMineShip(deposit);
            SpatialNode hub = AddNodeAt(world, "Base", new Vec3(20, 0, 0));
            liftKg = PendingFleetResolver.LoadedLiftKg(world, world.Tuning, "Miner", deposit.Position, hub.Position);
            return MakeState("F");
        }

        private static PendingFleetAction FireLiftBoundMine(WorldModel world, FactionState st, List<string> log,
            IItemMassCatalogue masses)
        {
            MineDispatchOutcome outcome;
            PlayerMineResult result = new OperationsManager(itemVolumes: MineTestVolumes, itemMasses: masses)
                .FireMineTrip(world, world.Tuning, st, "Deposit", "Base", null, log, out outcome,
                    new List<FactionState> { st });
            Assert.Equal(PlayerMineResult.Ok, result);
            Assert.Equal(MineDispatchOutcome.Dispatched, outcome);
            return st.PendingFleets.Single(f => f.Kind == ActionKind.Mine);
        }

        [Fact]
        public void MineDispatch_TargetsWhatTheHullCanLift_NotItsWholeHold()
        {
            WorldModel world; double liftKg;
            FactionState st = LiftBoundMineWorld(out world, out liftKg);
            Assert.True(liftKg > 0 && liftKg < 10000);
            var log = new List<string>();

            PendingFleetAction mine = FireLiftBoundMine(world, st, log, MineTestMasses);

            // 1 kg per litre for every ore in the mix: the lift in kilograms is the target in litres.
            Assert.Equal(Math.Floor(liftKg), mine.MineTargetLiters);
            Assert.Equal(10000, mine.CargoCapacityLiters);
            Assert.Contains(log, l => l.Contains("MINE_DISPATCHED")
                && l.Contains(" target=" + Math.Floor(liftKg).ToString("0") + "L hold=10000L"));
        }

        [Fact]
        public void MineDispatch_LiftBound_DwellsOnlyForWhatGoesAboard_AndLeavesNothingAtTheDeposit()
        {
            WorldModel world; double liftKg;
            FactionState st = LiftBoundMineWorld(out world, out liftKg);
            var log = new List<string>();
            PendingFleetAction capped = FireLiftBoundMine(world, st, log, MineTestMasses);
            double cappedDwell = (capped.EstimatedArrivalUtc - capped.DepartedUtc).TotalSeconds;

            WorldModel world2; double unused;
            FactionState st2 = LiftBoundMineWorld(out world2, out unused);
            PendingFleetAction holdSized = FireLiftBoundMine(world2, st2, new List<string>(), null);
            double holdDwell = (holdSized.EstimatedArrivalUtc - holdSized.DepartedUtc).TotalSeconds;
            Assert.Equal(10000, holdSized.MineTargetLiters);
            Assert.Equal(capped.MineTargetLiters / 10000.0, cappedDwell / holdDwell, 3);

            var roster = new List<FactionState> { st };
            for (int i = 0; i < 4 && !log.Any(l => l.Contains("MINE_EXTRACTED")); i++)
            {
                PendingFleetAction f = st.PendingFleets.Single(x => x.Kind == ActionKind.Mine);
                world.UtcNow = f.EstimatedArrivalUtc.AddSeconds(1);
                PendingFleetResolver.ResolveArrivals(roster, world, world.Tuning, new SeededRandom(1), log,
                    itemVolumes: MineTestVolumes, itemMasses: MineTestMasses);
            }

            PendingFleetAction mine = st.PendingFleets.Single(f => f.Kind == ActionKind.Mine);
            long aboard = mine.Cargo.Values.Sum();
            Assert.True(aboard > 0);
            Assert.True(aboard <= liftKg);
            Assert.True(aboard >= capped.MineTargetLiters - mine.Cargo.Count);
            Assert.Equal(0, world.GetNodeInventory("Deposit", "Ore:Iron"));
            Assert.Equal(0, world.GetNodeInventory("Deposit", "Ore:Stone"));
        }
    }
}
