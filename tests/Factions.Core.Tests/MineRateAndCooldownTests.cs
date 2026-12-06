using System;
using System.Collections.Generic;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>The Mine rate, and what a resolved dwell leaves on its deposit.
    ///
    /// <para><see cref="FactionTuning.MineDutyCycle"/> is a new key no build has ever persisted,
    /// so its shipped value reaches a live tuning.json unaided. A resolved dwell leaves the deposit
    /// free: concurrency is bounded by <see cref="FactionTuning.MineMaxMinersPerDeposit"/>, not by a
    /// rest.</para></summary>
    public class MineRateAndCooldownTests
    {
        private sealed class Catalogue : IPrefabCatalogue
        {
            public bool HasPrefab(string prefabId) => true;
            public long CargoLiters(string prefabId) => 500_000;
            public IReadOnlyDictionary<string, long> GasTankLiters(string prefabId) { return new Dictionary<string, long>(); }
            public double Dps(string prefabId) => 0;
            public double DryMassKg(string prefabId) => 0;
            public IReadOnlyDictionary<ThrustDirection, IReadOnlyList<ThrustBand>> ThrustBands(string prefabId) => null;
            public string GridSize(string prefabId) => "Small";
            public long Cost(string prefabId) => 0;
            public string FactionHint(string prefabId) => "All";
            public IReadOnlyList<WeaponBand> WeaponBands(string prefabId) => new WeaponBand[0];
            public IReadOnlyList<string> GetNamesForRole(string role, string factionHint) => new string[0];
            public IEnumerable<string> AllPrefabIds => new[] { "Drill" };
            public double DrillYieldScore(string prefabId) => 1000;
            public IReadOnlyList<string> RolesFor(string prefabId) => new[] { "Mine", "Haul" };
        }

        private sealed class Volumes : IItemVolumeCatalogue
        {
            public double VolumeLitersPerUnit(string subTypeId) => 1.0;
        }

        // ---- shipped defaults --------------------------------------------------------------------


        [Fact]
        public void ShippedDefaults_CarryTheHalfDutyCycle()
        {
            Assert.Equal(0.5, TestSupport.Tuning().MineDutyCycle, 6);
        }

        // ---- how each reaches an existing server -------------------------------------------------

        /// <summary>The duty cycle needs no gate, and this is the case that proves it: a tuning.json
        /// already AT the current version, so the gate does not fire at all, and no MineDutyCycle key
        /// in it — exactly the shape of a host that boots this build a second time. It still reads
        /// 0.5, from the shipped defaults file.</summary>
        [Fact]
        public void DutyCycle_ReachesAHostAlreadyPastTheBump_WithoutTheGate()
        {
            FactionTuning t = TestSupport.TuningWithOverride(@"{
                ""TuneVersion"": " + TestSupport.Tuning().TuneVersion + @",
                ""CentralBankGrantAmount"": 250000
            }");

            Assert.Equal(0.5, t.MineDutyCycle, 6);
        }

        [Fact]
        public void DutyCycle_IsAnOperatorOverrideLikeAnyOther()
        {
            FactionTuning t = TestSupport.TuningWithOverride(@"{
                ""TuneVersion"": " + TestSupport.Tuning().TuneVersion + @",
                ""MineDutyCycle"": 0.25
            }");

            Assert.Equal(0.25, t.MineDutyCycle, 6);
        }

        // ---- what the rate multiplier actually does ----------------------------------------------

        /// <summary>The behavioural claim the whole change rests on: the multiplier reaches the rate a
        /// real dispatch is priced at, so the same hold arrives in a quarter of the dwell. Asserted as
        /// a ratio between two dispatches differing ONLY in the multiplier — a mirror of the formula
        /// would pass whether or not <c>ResolveDrillRate</c> reads the field.
        ///
        /// <para>Trip size is deliberately not asserted to change: it is a hold
        /// (<c>ClampTargetLiters</c>), not a formula, and the cargo capacity is the same on both
        /// runs.</para></summary>
        [Fact]
        public void FourfoldDutyCycle_QuartersTheDwellForTheSameHold()
        {
            double dwellAtLow = DispatchedMineDwellSeconds(0.125, out double targetAtLow);
            double dwellAtHigh = DispatchedMineDwellSeconds(0.5, out double targetAtHigh);

            Assert.True(dwellAtLow > 0, "the low-duty fixture must actually dispatch a Mine");
            Assert.Equal(targetAtLow, targetAtHigh, 6);          // same hold, not a bigger trip
            Assert.Equal(4.0, dwellAtLow / dwellAtHigh, 6);
        }

        /// <summary>A resolved dwell leaves no lockout on its deposit, even under a tuning.json that
        /// still carries the old multiplier. The fixture's dwell really resolved, which
        /// <see cref="SpatialNode.LastMinedUtc"/> shows; without that the zero would be vacuous.</summary>
        [Fact]
        public void AResolvedDwell_LeavesTheDepositFree()
        {
            DateTime resolvedAt = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
            DateTime lastMined;
            double lockout = ResolvedCooldownSeconds(0.5, resolvedAt, out lastMined);
            Assert.True(lastMined > resolvedAt, "the fixture's dwell must actually resolve");
            Assert.True(lockout <= 0);
        }

        // ---- fixture -----------------------------------------------------------------------------

        /// <summary>Dispatches one Mine at <paramref name="dutyCycle"/> and returns the dwell the
        /// dispatcher priced it at (the Mine leg's own duration — the ship is already parked at the
        /// deposit, so no travel is folded in).</summary>
        private static double DispatchedMineDwellSeconds(double dutyCycle, out double targetLiters)
        {
            var world = TestSupport.World();
            world.UtcNow = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
            world.PrefabCatalogue = new Catalogue();

            var st = new FactionState { Tag = "F" };

            SpatialNode ore = world.Graph.Add(new Vec3(0, 0, 0), 1.0, "Ore");
            ore.OwnerFactionTag = "F";
            ore.HoldStrength = 1.0;
            ore.Deposit = new NodeDeposit();
            ore.Deposit.Entries.Add(new DepositEntry("Iron", 1.0, 100.0));
            ore.Richness = 1.0;
            ore.ShipStock["Drill"] = 1;

            SpatialNode smelter = world.Graph.Add(new Vec3(1, 0, 0), 1.0, "Smelter");
            smelter.OwnerFactionTag = "F";
            smelter.HoldStrength = 1.0;
            // A measured draw far beyond the deposit's passive mint: the extraction planner opens an
            // order at the smelter, the only automatic Mine trigger since FAC-395 slice 2b.
            smelter.DemandHistory["Ore:Iron"] = 1e9;

            FactionTuning tuning = TestSupport.Tuning();
            tuning.MineDutyCycle = dutyCycle;

            new OperationsManager(itemVolumes: new Volumes())
                .Tick(new List<FactionState> { st }, world, tuning, new List<string>());

            // PendingFleetAction is a struct, so FirstOrDefault would hand back a zeroed one that
            // reads as a legitimate 0-second dwell -- index it instead.
            targetLiters = 0;
            for (int i = 0; i < st.PendingFleets.Count; i++)
            {
                PendingFleetAction f = st.PendingFleets[i];
                if (f.Kind != ActionKind.Mine) continue;
                targetLiters = f.MineTargetLiters;
                return (f.EstimatedArrivalUtc - f.DepartedUtc).TotalSeconds;
            }
            return 0;
        }

        /// <summary>Runs that same dispatch through <see cref="PendingFleetResolver"/> so the node's
        /// real <see cref="SpatialNode.MineCooldownUntilUtc"/> is what gets measured.</summary>
        private static double ResolvedCooldownSeconds(double dutyCycle, DateTime resolvedAt, out DateTime lastMined)
        {
            var world = TestSupport.World();
            world.UtcNow = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc);
            world.PrefabCatalogue = new Catalogue();

            var st = new FactionState { Tag = "F" };

            SpatialNode ore = world.Graph.Add(new Vec3(0, 0, 0), 1.0, "Ore");
            ore.OwnerFactionTag = "F";
            ore.HoldStrength = 1.0;
            ore.Deposit = new NodeDeposit();
            ore.Deposit.Entries.Add(new DepositEntry("Iron", 1.0, 100.0));
            ore.Richness = 1.0;
            ore.ShipStock["Drill"] = 1;

            SpatialNode smelter = world.Graph.Add(new Vec3(1, 0, 0), 1.0, "Smelter");
            smelter.OwnerFactionTag = "F";
            smelter.HoldStrength = 1.0;
            // A measured draw far beyond the deposit's passive mint: the extraction planner opens an
            // order at the smelter, the only automatic Mine trigger since FAC-395 slice 2b.
            smelter.DemandHistory["Ore:Iron"] = 1e9;

            FactionTuning tuning = TestSupport.Tuning();
            tuning.MineDutyCycle = dutyCycle;
            tuning.MineCooldownMultiplier = 10.0;

            var volumes = new Volumes();
            new OperationsManager(itemVolumes: volumes)
                .Tick(new List<FactionState> { st }, world, tuning, new List<string>());

            // Jump the clock past the dwell so the Mine stop resolves on this pass.
            world.UtcNow = resolvedAt.AddYears(1);
            PendingFleetResolver.ResolveArrivals(new List<FactionState> { st }, world, tuning,
                new SeededRandom(1), new List<string>(), null, null, null, volumes);

            lastMined = ore.LastMinedUtc;
            return (ore.MineCooldownUntilUtc - world.UtcNow).TotalSeconds;
        }
    }
}
