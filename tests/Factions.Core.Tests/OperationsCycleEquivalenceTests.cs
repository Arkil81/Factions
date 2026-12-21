using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>
    /// Broader Slice 3 coverage beyond OperationsCycleTests.cs's committed RED contract: a real
    /// (non-bootstrap) Haul dispatch equivalence, and guard invalidation on ship stock — the
    /// mutable surface the RED contract's own scenario (zero ships in the network) never exercises.
    /// </summary>
    public sealed class OperationsCycleEquivalenceTests
    {
        private sealed class FakeHaulCatalogue : IPrefabCatalogue
        {
            public long CargoLiters(string prefabId) { return 1_000_000; }
            public IReadOnlyDictionary<string, long> GasTankLiters(string prefabId) { return new Dictionary<string, long>(); }
            public long Cost(string prefabId) { return 0; }
            public string FactionHint(string prefabId) { return "All"; }
            public IReadOnlyList<WeaponBand> WeaponBands(string prefabId) { return new WeaponBand[0]; }
            public string GridSize(string prefabId) { return "Small"; }
            public IReadOnlyList<string> GetNamesForRole(string role, string factionHint) { return new string[0]; }
            public IReadOnlyDictionary<ThrustDirection, IReadOnlyList<ThrustBand>> ThrustBands(string prefabId)
                => new Dictionary<ThrustDirection, IReadOnlyList<ThrustBand>>();
            // 0 = unscanned = "unknown, don't gate" (see IPrefabCatalogue.DryMassKg's own doc comment) —
            // keeps every dry-TWR/mass-trim gate a no-op so the test isolates dispatch/staging behavior.
            public double DryMassKg(string prefabId) { return 0; }

            /// <summary>Only "Miner"-prefixed prefab ids are drill-equipped -- mirrors
            /// OperationsManagerTests.FakePrefabCatalogue so the Mine equivalence scenario gets a
            /// real drill-suitable ship without making the unrelated Haul equivalence tests' "Hauler"
            /// prefab wrongly Mine-suitable too.</summary>
            public double DrillYieldScore(string prefabId)
            {
                return !string.IsNullOrEmpty(prefabId) && prefabId.StartsWith("Miner", StringComparison.Ordinal) ? 1000 : 0;
            }
        }

        /// <summary>Mine's automatic dispatch path converts a shortfall's unit quantity to a target
        /// liter volume via this catalogue -- without one, the conversion yields nothing and Mine
        /// never dispatches at all, regardless of ship/source/demand.</summary>
        private sealed class FakeOreVolumeCatalogue : IItemVolumeCatalogue
        {
            public double VolumeLitersPerUnit(string invKey)
                => invKey == "Ore:Iron" ? 1.0 : 0;
        }

        [Fact]
        public void ResumedSweep_RealHaulDispatch_MatchesSynchronousTick()
        {
            var catalogue = new FakeHaulCatalogue();

            WorldModel expectedWorld = BuildWorldWithShip();
            expectedWorld.PrefabCatalogue = catalogue;
            var expectedState = new FactionState { Tag = "F" };
            var expectedLog = new List<string>();
            new OperationsManager(itemVolumes: null, itemMasses: null)
                .Tick(new List<FactionState> { expectedState }, expectedWorld, expectedWorld.Tuning, expectedLog);

            WorldModel actualWorld = BuildWorldWithShip();
            actualWorld.PrefabCatalogue = catalogue;
            var actualState = new FactionState { Tag = "F" };
            var states = new List<FactionState> { actualState };
            var actualLog = new List<string>();
            var manager = new OperationsManager(itemVolumes: null, itemMasses: null);
            BeginSweep(manager, states);

            int steps = 0;
            bool complete = false;
            while (!complete)
            {
                complete = Step(manager, states, actualWorld, actualLog);
                steps++;
                Assert.True(steps < 1000, "Operations sweep did not complete");
            }

            // A real Haul convoy dispatched, not the bootstrap instant-transfer fallback.
            Assert.Single(expectedState.PendingFleets);
            Assert.Equal(ActionKind.Haul, expectedState.PendingFleets[0].Kind);
            Assert.Equal(expectedState.PendingFleets.Count, actualState.PendingFleets.Count);
            Assert.Equal(expectedState.PendingFleets[0].Kind, actualState.PendingFleets[0].Kind);
            Assert.Equal(expectedState.PendingFleets[0].OriginNodeId, actualState.PendingFleets[0].OriginNodeId);
            Assert.Equal(expectedState.PendingFleets[0].TargetNodeId, actualState.PendingFleets[0].TargetNodeId);
            Assert.Equal(expectedState.PendingFleets[0].Cargo["Ore"], actualState.PendingFleets[0].Cargo["Ore"]);

            Assert.Equal(expectedWorld.GetNodeInventory("Source", "Ore"), actualWorld.GetNodeInventory("Source", "Ore"));
            Assert.Equal(expectedWorld.GetNodeInventory("Dest", "Ore"), actualWorld.GetNodeInventory("Dest", "Ore"));
            // The one ship at Source was consumed by the dispatch in both paths.
            Assert.Equal(0, actualWorld.Graph.Nodes["Source"].ShipStock["Hauler"]);
        }

        [Fact]
        public void ResumedSweep_MineDispatch_MatchesSynchronousTick()
        {
            var catalogue = new FakeHaulCatalogue();

            WorldModel expectedWorld = BuildWorldWithOreFieldDemand();
            expectedWorld.PrefabCatalogue = catalogue;
            var expectedState = new FactionState { Tag = "F" };
            var expectedLog = new List<string>();
            var volumes = new FakeOreVolumeCatalogue();
            new OperationsManager(itemVolumes: volumes, itemMasses: null)
                .Tick(new List<FactionState> { expectedState }, expectedWorld, expectedWorld.Tuning, expectedLog);

            WorldModel actualWorld = BuildWorldWithOreFieldDemand();
            actualWorld.PrefabCatalogue = catalogue;
            var actualState = new FactionState { Tag = "F" };
            var states = new List<FactionState> { actualState };
            var actualLog = new List<string>();
            var manager = new OperationsManager(itemVolumes: volumes, itemMasses: null);
            BeginSweep(manager, states);

            int steps = 0;
            bool complete = false;
            while (!complete)
            {
                complete = Step(manager, states, actualWorld, actualLog);
                steps++;
                Assert.True(steps < 1000, "Operations sweep did not complete");
            }

            Assert.Single(expectedState.PendingFleets);
            Assert.Equal(ActionKind.Mine, expectedState.PendingFleets[0].Kind);
            Assert.Equal(expectedState.PendingFleets.Count, actualState.PendingFleets.Count);
            Assert.Equal(expectedState.PendingFleets[0].Kind, actualState.PendingFleets[0].Kind);
            Assert.Equal(expectedState.PendingFleets[0].OriginNodeId, actualState.PendingFleets[0].OriginNodeId);
            Assert.Equal(expectedState.PendingFleets[0].TargetNodeId, actualState.PendingFleets[0].TargetNodeId);
            // Dwell mint/load happens at resolution, not dispatch -- compare the dwell shape itself
            // instead of Cargo (not yet populated at this point in either path).
            Assert.Equal(expectedState.PendingFleets[0].CurrentStopKind, actualState.PendingFleets[0].CurrentStopKind);
            Assert.Equal(expectedState.PendingFleets[0].MineTargetLiters, actualState.PendingFleets[0].MineTargetLiters);
            Assert.Equal(expectedState.PendingFleets[0].EstimatedArrivalUtc, actualState.PendingFleets[0].EstimatedArrivalUtc);
            Assert.Equal(expectedState.PendingFleets[0].MineWeights["Ore:Iron"], actualState.PendingFleets[0].MineWeights["Ore:Iron"]);

            Assert.Equal(expectedWorld.GetNodeInventory("OreField1", "Ore:Iron"), actualWorld.GetNodeInventory("OreField1", "Ore:Iron"));
            Assert.Equal(expectedWorld.Graph.Nodes["OreField1"].LastMinedUtc, actualWorld.Graph.Nodes["OreField1"].LastMinedUtc);
            Assert.Equal(0, actualWorld.Graph.Nodes["OreField1"].ShipStock["Miner"]);
            // Both paths flew it for the same extraction order.
            Assert.Contains(expectedLog, l => l.Contains("MINE_DISPATCHED") && l.EndsWith(" order=Dest:Ore:Iron"));
            Assert.Contains(actualLog, l => l.Contains("MINE_DISPATCHED") && l.EndsWith(" order=Dest:Ore:Iron"));
        }

        /// <summary>The bootstrap Mine mint (FAC-204) is the one Operations effect that writes a
        /// node's MineCooldownUntilUtc, a field the staged cycle previously only ever read. This is
        /// what proves the staged overlay carries the write and the commit publishes it -- inventory
        /// AND cooldown AND log, identical on both paths.</summary>
        [Fact]
        public void ResumedSweep_MineBootstrapMint_MatchesSynchronousTick()
        {
            var catalogue = new FakeHaulCatalogue();
            var volumes = new FakeOreVolumeCatalogue();

            WorldModel expectedWorld = BuildWorldWithOreFieldDemandAndNoDrill();
            expectedWorld.PrefabCatalogue = catalogue;
            var expectedState = new FactionState { Tag = "F" };
            var expectedLog = new List<string>();
            new OperationsManager(itemVolumes: volumes, itemMasses: null)
                .Tick(new List<FactionState> { expectedState }, expectedWorld, expectedWorld.Tuning, expectedLog);

            WorldModel actualWorld = BuildWorldWithOreFieldDemandAndNoDrill();
            actualWorld.PrefabCatalogue = catalogue;
            var actualState = new FactionState { Tag = "F" };
            var actualLog = new List<string>();
            RunSweepToCompletion(new OperationsManager(itemVolumes: volumes, itemMasses: null),
                new List<FactionState> { actualState }, actualWorld, actualLog);

            // The synchronous path really did bootstrap -- otherwise every equality below would be
            // an agreement that nothing happened.
            Assert.Contains(expectedLog, l => l.Contains("MINE_BOOTSTRAP"));
            Assert.True(expectedWorld.GetNodeInventory("Dest", "Ore:Iron") > 0);
            Assert.Empty(expectedState.PendingFleets);

            Assert.Contains(actualLog, l => l.Contains("MINE_BOOTSTRAP"));
            Assert.Equal(expectedWorld.GetNodeInventory("Dest", "Ore:Iron"),
                         actualWorld.GetNodeInventory("Dest", "Ore:Iron"));
            Assert.Equal(expectedWorld.GetNodeInventory("OreField1", "Ore:Iron"),
                         actualWorld.GetNodeInventory("OreField1", "Ore:Iron"));
            Assert.Equal(expectedWorld.Graph.Nodes["OreField1"].MineCooldownUntilUtc,
                         actualWorld.Graph.Nodes["OreField1"].MineCooldownUntilUtc);
            Assert.Equal(expectedWorld.Graph.Nodes["OreField1"].LastMinedUtc,
                         actualWorld.Graph.Nodes["OreField1"].LastMinedUtc);
            Assert.Equal(expectedState.PendingFleets.Count, actualState.PendingFleets.Count);
            // A cooldown that stayed at its default on both paths would satisfy the equality above
            // while proving the staged write never landed.
            Assert.True(actualWorld.Graph.Nodes["OreField1"].MineCooldownUntilUtc > actualWorld.UtcNow);
        }

        [Fact]
        public void AHullAddedMidCycle_IsKept_AndTheCycleCommitsWithoutRestarting()
        {
            var catalogue = new FakeHaulCatalogue();

            WorldModel actualWorld = BuildWorldWithShip();
            actualWorld.PrefabCatalogue = catalogue;
            var actualState = new FactionState { Tag = "F" };
            var states = new List<FactionState> { actualState };
            var actualLog = new List<string>();
            var manager = new OperationsManager(itemVolumes: null, itemMasses: null);
            BeginSweep(manager, states);

            Assert.False(Step(manager, states, actualWorld, actualLog)); // select/capture faction
            Assert.True(IsFactionCycleInProgress(manager));
            Assert.False(Step(manager, states, actualWorld, actualLog)); // advance staged work

            // A second Hauler appears at Source between frames (the shipyard finished a build).
            actualWorld.Graph.Nodes["Source"].ShipStock["Hauler"] = 2;

            RunToCompletion(manager, states, actualWorld, actualLog, 2000);

            Assert.Equal(0, manager.LastTelemetry.Restarts);
            // The cycle took the one hull it planned with; the hull the shipyard added is still there.
            Assert.Equal(1, actualWorld.Graph.Nodes["Source"].ShipStock["Hauler"]);
            Assert.Single(actualState.PendingFleets);
        }

        /// <summary>The production stall: a faction's cycle spans many frames, and between them other
        /// actors keep writing what the old guard held exactly -- an arrival advancing one of the
        /// faction's convoys, stock landing at a node, a producer re-posting a demand row with a fresh
        /// expiry, a delivery crediting demand history. With a change between every step the old guard
        /// refused every commit and the cycle restarted forever. The cycle must commit on its first
        /// attempt in about the steps an undisturbed run takes, and every one of those writes must
        /// survive it.</summary>
        [Fact]
        public void ACycleCommits_WhileOtherActorsWriteTheFactionBetweenEveryStep()
        {
            var catalogue = new FakeHaulCatalogue();

            WorldModel quietWorld = BuildWorldWithShip();
            quietWorld.PrefabCatalogue = catalogue;
            var quietState = new FactionState { Tag = "F" };
            AddUnrelatedConvoy(quietState);
            var quietStates = new List<FactionState> { quietState };
            var quietManager = new OperationsManager(itemVolumes: null, itemMasses: null);
            BeginSweep(quietManager, quietStates);
            int quietSteps = RunToCompletion(quietManager, quietStates, quietWorld, new List<string>(), 1000);

            WorldModel world = BuildWorldWithShip();
            world.PrefabCatalogue = catalogue;
            var state = new FactionState { Tag = "F" };
            AddUnrelatedConvoy(state);
            var states = new List<FactionState> { state };
            var manager = new OperationsManager(itemVolumes: null, itemMasses: null);
            BeginSweep(manager, states);

            int writes = 0;
            bool complete = false;
            int steps = 0;
            while (!complete)
            {
                complete = Step(manager, states, world, new List<string>());
                steps++;
                Assert.True(steps < 3 * quietSteps + 10,
                    "the cycle did not commit while other actors wrote between its steps (" + steps + " steps, "
                    + manager.LastTelemetry.Restarts + " restarts)");
                if (complete) break;

                writes++;
                world.AddNodeInventory("Dest", "Ice", 1);                     // stock lands at a node
                int i = state.PendingFleets.FindIndex(f => f.FleetId == "OTHER");
                PendingFleetAction convoy = state.PendingFleets[i];             // an arrival advances a convoy
                convoy.PickupQuantity = convoy.PickupQuantity + 1;
                state.PendingFleets[i] = convoy;
                world.Demand.Post(new DemandEntry                               // a producer re-posts its row
                {
                    FactionTag = "F", Kind = "Item:Ore", NodeId = "Dest", Quantity = 40,
                    ExpiresUtc = world.UtcNow.AddMinutes(5).AddSeconds(writes),
                });
                world.AddPendingDemandHistoryCredit("Dest", "Ore", 1.0);       // a delivery credits history
            }

            Assert.True(writes > 0);
            Assert.Equal(0, manager.LastTelemetry.Restarts);
            Assert.Equal(writes, world.GetNodeInventory("Dest", "Ice"));
            Assert.Equal(quietWorld.GetNodeInventory("Source", "Ore"), world.GetNodeInventory("Source", "Ore"));
            Assert.Equal(quietState.PendingFleets.Count, state.PendingFleets.Count);
            Assert.Equal(2, state.PendingFleets.Count);
            Assert.Equal(writes, state.PendingFleets.Find(f => f.FleetId == "OTHER").PickupQuantity - 5);
        }

        /// <summary>Delta publication must not let two drawers take the same stock: when another actor
        /// empties the source between capture and commit, the haul's step no longer fits and is
        /// dropped whole -- its hull with its load -- while the cycle still commits.</summary>
        [Fact]
        public void ADrawTheLiveStockNoLongerCovers_IsDropped_AndTheCycleStillCommits()
        {
            var catalogue = new FakeHaulCatalogue();
            WorldModel world = BuildWorldWithShip();
            world.PrefabCatalogue = catalogue;
            var state = new FactionState { Tag = "F" };
            var states = new List<FactionState> { state };
            var manager = new OperationsManager(itemVolumes: null, itemMasses: null);
            BeginSweep(manager, states);

            Assert.False(Step(manager, states, world, new List<string>())); // select/capture faction
            world.Graph.Nodes["Source"].Inventory["Ore"] = 0;                // another actor takes it all

            RunToCompletion(manager, states, world, new List<string>(), 2000);

            Assert.Empty(state.PendingFleets);
            Assert.Equal(1, world.Graph.Nodes["Source"].ShipStock["Hauler"]);
            Assert.Equal(0, world.GetNodeInventory("Source", "Ore"));
            Assert.Equal(0, manager.LastTelemetry.Restarts);
            Assert.Equal(1, manager.LastTelemetry.DroppedEffectGroups);
        }

        /// <summary>A hull the haul's step took must still be drawable at commit. Taken by another
        /// actor, put on the shelf, or held for a roster since capture, it is not, and the step is
        /// dropped with everything it did: no fleet, no load off the source.</summary>
        [Theory]
        [InlineData("taken")]
        [InlineData("listed")]
        [InlineData("held")]
        public void AHullNoLongerDrawableAtCommit_DropsItsHaul(string how)
        {
            WorldModel world = BuildWorldWithShip();
            world.PrefabCatalogue = new FakeHaulCatalogue();
            var state = new FactionState { Tag = "F" };
            var states = new List<FactionState> { state };
            var manager = new OperationsManager(itemVolumes: null, itemMasses: null);
            BeginSweep(manager, states);

            Assert.False(Step(manager, states, world, new List<string>())); // select/capture faction
            SpatialNode source = world.Graph.Nodes["Source"];
            if (how == "taken") source.ShipStock["Hauler"] = 0;
            else if (how == "listed") source.ListedForSale["Hauler"] = 1;
            else source.RosterHeld["Hauler"] = 1;

            RunToCompletion(manager, states, world, new List<string>(), 2000);

            Assert.Equal(0, manager.LastTelemetry.Restarts);
            Assert.Empty(state.PendingFleets);
            Assert.Equal(100, world.GetNodeInventory("Source", "Ore"));
            Assert.Equal(how == "taken" ? 0 : 1, source.ShipStock["Hauler"]);
        }

        /// <summary>The cycle mints fleet ids against the roster it captured. A fleet another actor
        /// adds under the same id while it runs must not be joined by a second one.</summary>
        [Fact]
        public void AFleetIdTakenSinceCapture_DropsTheStepThatMintedIt()
        {
            WorldModel quiet = BuildWorldWithShip();
            quiet.PrefabCatalogue = new FakeHaulCatalogue();
            var quietState = new FactionState { Tag = "F" };
            var quietStates = new List<FactionState> { quietState };
            var quietManager = new OperationsManager(itemVolumes: null, itemMasses: null);
            BeginSweep(quietManager, quietStates);
            RunToCompletion(quietManager, quietStates, quiet, new List<string>(), 2000);
            string minted = Assert.Single(quietState.PendingFleets).FleetId;
            Assert.NotNull(minted);

            WorldModel world = BuildWorldWithShip();
            world.PrefabCatalogue = new FakeHaulCatalogue();
            var state = new FactionState { Tag = "F" };
            var states = new List<FactionState> { state };
            var manager = new OperationsManager(itemVolumes: null, itemMasses: null);
            BeginSweep(manager, states);
            Assert.False(Step(manager, states, world, new List<string>())); // select/capture faction
            state.PendingFleets.Add(new PendingFleetAction
            {
                FleetId = minted, Kind = ActionKind.Patrol, ActorTag = "F",
                OriginNodeId = "Dest", TargetNodeId = "Dest", DepartedUtc = world.UtcNow,
            });

            RunToCompletion(manager, states, world, new List<string>(), 2000);

            PendingFleetAction only = Assert.Single(state.PendingFleets, f => f.FleetId == minted);
            Assert.Equal(ActionKind.Patrol, only.Kind);
            Assert.Equal(100, world.GetNodeInventory("Source", "Ore"));
        }

        /// <summary>A fleet without an id is compared by the pairs it claims, like any other: one
        /// resolving while another is added keeps the id-less count level, and the added one's claim
        /// must still drop the haul that would double it.</summary>
        [Fact]
        public void AnIdlessHaulAddedWhileAnotherResolves_StillDropsTheHaulOnItsPair()
        {
            WorldModel world = BuildWorldWithShip();
            world.PrefabCatalogue = new FakeHaulCatalogue();
            var state = new FactionState { Tag = "F" };
            state.PendingFleets.Add(new PendingFleetAction
            {
                Kind = ActionKind.Haul, ActorTag = "F", OriginNodeId = "Dest", TargetNodeId = "Source",
                DepartedUtc = world.UtcNow, EstimatedArrivalUtc = world.UtcNow.AddMinutes(10),
                Cargo = new Dictionary<string, long> { { "Ice", 5 } },
            });
            var states = new List<FactionState> { state };
            var manager = new OperationsManager(itemVolumes: null, itemMasses: null);
            BeginSweep(manager, states);

            Assert.False(Step(manager, states, world, new List<string>())); // select/capture faction
            Assert.False(Step(manager, states, world, new List<string>())); // prepare: in-flight index frozen
            state.PendingFleets.Clear();                                     // the id-less Ice haul lands
            state.PendingFleets.Add(new PendingFleetAction                   // and another is added
            {
                Kind = ActionKind.Haul, ActorTag = "F", OriginNodeId = "Elsewhere", TargetNodeId = "Dest",
                DepartedUtc = world.UtcNow, EstimatedArrivalUtc = world.UtcNow.AddMinutes(10),
                Cargo = new Dictionary<string, long> { { "Ore", 40 } },
            });

            RunToCompletion(manager, states, world, new List<string>(), 2000);

            PendingFleetAction only = Assert.Single(state.PendingFleets);
            Assert.Null(only.FleetId);
            Assert.Equal(100, world.GetNodeInventory("Source", "Ore"));
        }

        /// <summary>A player contract accepted while the cycle runs claims the pair the cycle's haul
        /// delivers to; the haul is dropped rather than race the player.</summary>
        [Fact]
        public void AnExternalClaimAddedMidCycle_DropsTheHaulOnItsPair()
        {
            WorldModel world = BuildWorldWithShip();
            world.PrefabCatalogue = new FakeHaulCatalogue();
            var state = new FactionState { Tag = "F" };
            var states = new List<FactionState> { state };
            var manager = new OperationsManager(itemVolumes: null, itemMasses: null);
            BeginSweep(manager, states);

            Assert.False(Step(manager, states, world, new List<string>())); // select/capture faction
            Assert.False(Step(manager, states, world, new List<string>())); // prepare: in-flight index frozen
            state.ExternalHaulClaims.Add(("Dest", "Ore"));

            RunToCompletion(manager, states, world, new List<string>(), 2000);

            Assert.Equal(0, manager.LastTelemetry.Restarts);
            Assert.Empty(state.PendingFleets);
            Assert.Equal(100, world.GetNodeInventory("Source", "Ore"));
        }

        /// <summary>Each step is checked against the live world with the steps before it already
        /// applied. Two hauls off one source, each fitting what is left after another actor's draw on
        /// its own but not both together: the first commits and the second is dropped.</summary>
        [Fact]
        public void TwoDrawsThatFitAloneButNotTogether_CommitTheFirstAndDropTheSecond()
        {
            WorldModel quiet = BuildWorldWithTwoDestinations();
            quiet.PrefabCatalogue = new FakeHaulCatalogue();
            var quietState = new FactionState { Tag = "F" };
            var quietStates = new List<FactionState> { quietState };
            var quietManager = new OperationsManager(itemVolumes: null, itemMasses: null);
            BeginSweep(quietManager, quietStates);
            RunToCompletion(quietManager, quietStates, quiet, new List<string>(), 2000);
            Assert.Equal(2, quietState.PendingFleets.Count);
            Assert.Equal(20, quiet.GetNodeInventory("Source", "Ore"));

            WorldModel world = BuildWorldWithTwoDestinations();
            world.PrefabCatalogue = new FakeHaulCatalogue();
            var state = new FactionState { Tag = "F" };
            var states = new List<FactionState> { state };
            var manager = new OperationsManager(itemVolumes: null, itemMasses: null);
            BeginSweep(manager, states);
            Assert.False(Step(manager, states, world, new List<string>())); // select/capture faction
            world.AddNodeInventory("Source", "Ore", -50);                    // another actor takes 50 of 100

            RunToCompletion(manager, states, world, new List<string>(), 2000);

            Assert.Single(state.PendingFleets);
            Assert.Equal(10, world.GetNodeInventory("Source", "Ore"));
            Assert.Equal(1, world.Graph.Nodes["Source"].ShipStock["Hauler"]);
            Assert.Equal(0, manager.LastTelemetry.Restarts);
            Assert.Equal(1, manager.LastTelemetry.DroppedEffectGroups);
        }

        /// <summary>A standing Mine order's scan time and log signature belong to the step that
        /// scanned it. When the commit drops that step (its drill was taken meanwhile), both stay as
        /// they were, so the order scans again on the next pass instead of a period later.</summary>
        [Fact]
        public void ADroppedMineScan_LeavesTheOrdersScanTimeAndSignatureUnchanged()
        {
            WorldModel quiet = BuildWorldWithAutoMineOrder();
            quiet.PrefabCatalogue = new FakeHaulCatalogue();
            var quietState = new FactionState { Tag = "F" };
            StandingOrderFixtures.AddMineOrder(quietState, "Hub", 60, quiet.UtcNow);
            var quietStates = new List<FactionState> { quietState };
            var quietManager = new OperationsManager(itemVolumes: null, itemMasses: null);
            BeginSweep(quietManager, quietStates);
            RunToCompletion(quietManager, quietStates, quiet, new List<string>(), 2000);
            Assert.Contains(quietState.PendingFleets, f => f.Kind == ActionKind.Mine);
            Assert.True(quietState.StandingOrders[0].NextScanUtc > quiet.UtcNow);
            Assert.NotNull(quietState.StandingOrders[0].LastScanLogSignature);

            WorldModel world = BuildWorldWithAutoMineOrder();
            world.PrefabCatalogue = new FakeHaulCatalogue();
            var state = new FactionState { Tag = "F" };
            StandingOrderFixtures.AddMineOrder(state, "Hub", 60, world.UtcNow);
            StandingOrder order = state.StandingOrders[0];
            DateTime scanBefore = order.NextScanUtc;
            var states = new List<FactionState> { state };
            var manager = new OperationsManager(itemVolumes: null, itemMasses: null);
            var log = new List<string>();
            BeginSweep(manager, states);
            Assert.False(Step(manager, states, world, log));               // select/capture faction
            world.Graph.Nodes["OreField1"].ShipStock["Miner"] = 0;         // the drill is taken meanwhile

            RunToCompletion(manager, states, world, log, 2000);

            Assert.DoesNotContain(state.PendingFleets, f => f.Kind == ActionKind.Mine);
            Assert.Equal(scanBefore, order.NextScanUtc);
            Assert.Null(order.LastScanLogSignature);
            Assert.DoesNotContain(log, l => l.Contains("MINE_AUTO_SCAN"));
        }

        /// <summary>The published counts are what the commit published: a haul whose step was dropped
        /// is not a dispatch in the telemetry or on the OPS_TICK_PERF line, which names the drop.</summary>
        [Fact]
        public void ADroppedHaul_IsNotCountedAsDispatched()
        {
            WorldModel world = BuildWorldWithShip();
            world.PrefabCatalogue = new FakeHaulCatalogue();
            var state = new FactionState { Tag = "F" };
            var states = new List<FactionState> { state };
            var manager = new OperationsManager(itemVolumes: null, itemMasses: null) { PerfLogThresholdMs = -1 };
            var log = new List<string>();
            BeginSweep(manager, states);
            Assert.False(Step(manager, states, world, log));                 // select/capture faction
            world.Graph.Nodes["Source"].Inventory["Ore"] = 0;                // the haul's step will not fit

            RunToCompletion(manager, states, world, log, 2000);

            Assert.Empty(state.PendingFleets);
            string perf = Assert.Single(log, l => l.StartsWith("OPS_TICK_PERF", StringComparison.Ordinal));
            Assert.Contains(" dispatched=0 ", perf);
            Assert.Contains(" dropped=1 ", perf);
            Assert.Equal(0, manager.LastTelemetry.DirectDispatches);
        }

        /// <summary>Matching skips a metal order's row while another member of that order at the node
        /// is claimed. A sibling claimed since capture therefore drops the haul exactly as a claim on
        /// its own pair does.</summary>
        [Fact]
        public void AMetalSiblingClaimedMidCycle_DropsTheHaul()
        {
            WorldModel quiet = BuildWorldWithShipAndAMetalOrder();
            quiet.PrefabCatalogue = new FakeHaulCatalogue();
            var quietState = new FactionState { Tag = "F" };
            var quietStates = new List<FactionState> { quietState };
            var quietManager = new OperationsManager(itemVolumes: null, itemMasses: null);
            BeginSweep(quietManager, quietStates);
            RunToCompletion(quietManager, quietStates, quiet, new List<string>(), 2000);
            Assert.Single(quietState.PendingFleets);

            WorldModel world = BuildWorldWithShipAndAMetalOrder();
            world.PrefabCatalogue = new FakeHaulCatalogue();
            var state = new FactionState { Tag = "F" };
            var states = new List<FactionState> { state };
            var manager = new OperationsManager(itemVolumes: null, itemMasses: null);
            BeginSweep(manager, states);
            Assert.False(Step(manager, states, world, new List<string>())); // select/capture faction
            Assert.False(Step(manager, states, world, new List<string>())); // prepare: in-flight index frozen
            state.ExternalHaulClaims.Add(("Dest", "Scrap"));                 // the order's other member

            RunToCompletion(manager, states, world, new List<string>(), 2000);

            Assert.Empty(state.PendingFleets);
            Assert.Equal(100, world.GetNodeInventory("Source", "Ore"));
        }

        private static WorldModel BuildWorldWithShipAndAMetalOrder()
        {
            WorldModel world = BuildWorldWithShip();
            var group = new MetalGroup { NodeId = "Dest", IngotKey = "Ingot:Iron" };
            group.Yields["Ore"] = 1.0;
            group.Yields["Scrap"] = 1.0;
            world.SetMetalGroups("F", new Dictionary<string, List<MetalGroup>> { { "Dest", new List<MetalGroup> { group } } });
            return world;
        }

        /// <summary>The added-claims baseline is the in-flight index the cycle matched on, not a
        /// snapshot one step older: a haul that lands between capture and that index frees its pair,
        /// the cycle dispatches to it, and a haul added on that pair afterwards must still drop it.</summary>
        [Fact]
        public void AClaimFreedBeforeTheIndexAndRetakenAfter_StillDropsTheHaul()
        {
            WorldModel world = BuildWorldWithShip();
            world.PrefabCatalogue = new FakeHaulCatalogue();
            var state = new FactionState { Tag = "F" };
            state.PendingFleets.Add(OreHaulToDest("LANDING", world.UtcNow));
            var states = new List<FactionState> { state };
            var manager = new OperationsManager(itemVolumes: null, itemMasses: null);
            BeginSweep(manager, states);

            Assert.False(Step(manager, states, world, new List<string>())); // select/capture faction
            state.PendingFleets.Clear();                                     // it lands before the index
            Assert.False(Step(manager, states, world, new List<string>())); // prepare: index without the pair
            state.PendingFleets.Add(OreHaulToDest("RETAKEN", world.UtcNow)); // another takes the pair

            RunToCompletion(manager, states, world, new List<string>(), 2000);

            PendingFleetAction only = Assert.Single(state.PendingFleets);
            Assert.Equal("RETAKEN", only.FleetId);
            Assert.Equal(100, world.GetNodeInventory("Source", "Ore"));
        }

        private static PendingFleetAction OreHaulToDest(string id, DateTime now)
        {
            return new PendingFleetAction
            {
                FleetId = id, Kind = ActionKind.Haul, ActorTag = "F",
                OriginNodeId = "Elsewhere", TargetNodeId = "Dest", DepartedUtc = now,
                EstimatedArrivalUtc = now.AddMinutes(10),
                Cargo = new Dictionary<string, long> { { "Ore", 40 } },
            };
        }

        /// <summary>Two delivery nodes wanting 40 Ore each off one source of 100, two hulls.</summary>
        private static WorldModel BuildWorldWithTwoDestinations()
        {
            WorldModel world = BuildWorldWithShip();
            world.Graph.Nodes["Source"].ShipStock["Hauler"] = 2;
            SpatialNode dest2 = world.Graph.Add(new Vec3(-10, 0, 0), 1.0, "Dest2");
            dest2.OwnerFactionTag = "F";
            world.Demand.Post(new DemandEntry
            {
                FactionTag = "F", Kind = "Item:Ore", NodeId = "Dest2", Quantity = 40,
                ExpiresUtc = world.UtcNow.AddMinutes(5),
            });
            return world;
        }

        /// <summary>A ship demand the cycle refreshed, consumed by the yard while the cycle ran because
        /// a build met it, must stay retired: re-posting it would let the yard open one more build or
        /// relocation for a need that no longer exists. Same for a row the cycle posted fresh, once a
        /// consumption of its (faction, kind, node) has said the need was met.</summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void AShipDemandConsumedMidCycle_IsNotRevivedByTheCommit(bool postedBefore)
        {
            WorldModel world = BuildWorldWithShip();
            var state = new FactionState { Tag = "F" };
            DateTime first = world.UtcNow.AddMinutes(-30);
            if (postedBefore)
                world.Demand.Post(DemandEntry.ForShip("F", "Hauler", "Source", world.UtcNow.AddMinutes(5), postedUtc: first));

            OperationsCycleCommitGuard guard = OperationsCycleCommitGuard.Capture(state, world);
            OperationsStagedWorldEffects effects = OperationsStagedWorldEffects.Capture(state, world);
            effects.BeginGroup();
            effects.PostDemand(DemandEntry.ForShip("F", "Hauler", "Source", world.UtcNow.AddMinutes(10), postedUtc: world.UtcNow));
            effects.AddDemandPostLog("F SHIP_DEMAND role=Hauler node=Source");

            world.Demand.ConsumeAll("F", "Ship:Hauler", "Source");           // the yard: a build met it

            var log = new List<string>();
            Assert.True(effects.TryCommit(guard, state, world, log));
            DemandEntry revived;
            Assert.False(world.Demand.TryGet("F", "Ship:Hauler", "Source", null, out revived));
            Assert.DoesNotContain(log, l => l.Contains("SHIP_DEMAND"));
            Assert.Equal(1, effects.UnpublishedNewDemands + effects.UnpublishedDemandRefreshes);
        }

        /// <summary>The discriminator for the test above: a row that merely expired while the cycle
        /// ran was not met, so the cycle's refresh still publishes it.</summary>
        [Fact]
        public void AShipDemandThatExpiredMidCycle_IsStillPublished()
        {
            WorldModel world = BuildWorldWithShip();
            var state = new FactionState { Tag = "F" };
            world.Demand.Post(DemandEntry.ForShip("F", "Hauler", "Source", world.UtcNow.AddSeconds(1)));

            OperationsCycleCommitGuard guard = OperationsCycleCommitGuard.Capture(state, world);
            OperationsStagedWorldEffects effects = OperationsStagedWorldEffects.Capture(state, world);
            effects.BeginGroup();
            effects.PostDemand(DemandEntry.ForShip("F", "Hauler", "Source", world.UtcNow.AddMinutes(10)));

            world.Demand.Prune(world.UtcNow.AddSeconds(2));

            Assert.True(effects.TryCommit(guard, state, world, new List<string>()));
            DemandEntry row;
            Assert.True(world.Demand.TryGet("F", "Ship:Hauler", "Source", null, out row));
        }

        /// <summary>The in-flight index the cycle matched against is frozen at its start. A haul added
        /// by someone else on the pair this cycle dispatched to would make the two a double delivery,
        /// so the cycle's haul is dropped and the cycle commits without it.</summary>
        [Fact]
        public void AHaulAddedMidCycleOnTheSamePair_IsDropped_AndNotDoubled()
        {
            var catalogue = new FakeHaulCatalogue();
            WorldModel world = BuildWorldWithShip();
            world.PrefabCatalogue = catalogue;
            var state = new FactionState { Tag = "F" };
            var states = new List<FactionState> { state };
            var manager = new OperationsManager(itemVolumes: null, itemMasses: null);
            BeginSweep(manager, states);

            Assert.False(Step(manager, states, world, new List<string>())); // select/capture faction
            Assert.False(Step(manager, states, world, new List<string>())); // prepare: in-flight index frozen
            state.PendingFleets.Add(new PendingFleetAction
            {
                FleetId = "ADDED", Kind = ActionKind.Haul, ActorTag = "F",
                OriginNodeId = "Elsewhere", TargetNodeId = "Dest", DepartedUtc = world.UtcNow,
                EstimatedArrivalUtc = world.UtcNow.AddMinutes(10),
                Cargo = new Dictionary<string, long> { { "Ore", 40 } },
            });

            RunToCompletion(manager, states, world, new List<string>(), 2000);

            Assert.Equal(0, manager.LastTelemetry.Restarts);
            PendingFleetAction only = Assert.Single(state.PendingFleets);
            Assert.Equal("ADDED", only.FleetId);
            Assert.Equal(100, world.GetNodeInventory("Source", "Ore"));
        }

        /// <summary>The cycle folds the demand-history credits pending when it starts; a credit that
        /// lands while it runs belongs to the next fold, so it stays pending through the commit rather
        /// than refusing it.</summary>
        [Fact]
        public void ACreditArrivingMidCycle_StaysPending_AndTheCycleCommits()
        {
            var catalogue = new FakeHaulCatalogue();
            WorldModel world = BuildWorldWithShip();
            world.PrefabCatalogue = catalogue;
            world.AddPendingDemandHistoryCredit("Dest", "Ore", 5.0);
            var state = new FactionState { Tag = "F" };
            var states = new List<FactionState> { state };
            var manager = new OperationsManager(itemVolumes: null, itemMasses: null);
            BeginSweep(manager, states);

            Assert.False(Step(manager, states, world, new List<string>())); // select/capture faction
            Assert.False(Step(manager, states, world, new List<string>())); // prepare: folds the 5
            world.AddPendingDemandHistoryCredit("Dest", "Ore", 3.0);

            RunToCompletion(manager, states, world, new List<string>(), 2000);

            Assert.Equal(0, manager.LastTelemetry.Restarts);
            Dictionary<string, double> pending = world.SnapshotPendingDemandHistory("Dest");
            Assert.NotNull(pending);
            Assert.Equal(3.0, pending["Ore"], 9);
        }

        private static void AddUnrelatedConvoy(FactionState state)
        {
            state.PendingFleets.Add(new PendingFleetAction
            {
                FleetId = "OTHER", Kind = ActionKind.Haul, ActorTag = "F",
                OriginNodeId = "Dest", TargetNodeId = "Source",
                DepartedUtc = new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc),
                EstimatedArrivalUtc = new DateTime(2030, 1, 1, 1, 0, 0, DateTimeKind.Utc),
                Cargo = new Dictionary<string, long> { { "Ice", 5 } },
                PickupQuantity = 5,
            });
        }

        private static int RunToCompletion(OperationsManager manager, IList<FactionState> states,
            WorldModel world, List<string> log, int limit)
        {
            int steps = 0;
            while (!Step(manager, states, world, log))
            {
                steps++;
                Assert.True(steps < limit, "Operations sweep did not complete");
            }
            return steps + 1;
        }

        [Fact]
        public void ResumedSweep_AutoMineOrder_MatchesSynchronousTick()
        {
            // Deliberately no demand posted anywhere in BuildWorldWithAutoMineOrder -- the standing
            // order must fire independent of the reactive demand-driven path, and this proves the
            // DispatchingAutoMine phase is actually wired into the staged TryAdvance path the live
            // host calls, not just the synchronous Tick() the rest of this file already covers.
            var catalogue = new FakeHaulCatalogue();

            WorldModel expectedWorld = BuildWorldWithAutoMineOrder();
            expectedWorld.PrefabCatalogue = catalogue;
            var expectedState = new FactionState { Tag = "F" };
            StandingOrderFixtures.AddMineOrder(expectedState, "Hub", 60, expectedWorld.UtcNow);
            var expectedLog = new List<string>();
            new OperationsManager(itemVolumes: null, itemMasses: null)
                .Tick(new List<FactionState> { expectedState }, expectedWorld, expectedWorld.Tuning, expectedLog);

            WorldModel actualWorld = BuildWorldWithAutoMineOrder();
            actualWorld.PrefabCatalogue = catalogue;
            var actualState = new FactionState { Tag = "F" };
            StandingOrderFixtures.AddMineOrder(actualState, "Hub", 60, actualWorld.UtcNow);
            var states = new List<FactionState> { actualState };
            var actualLog = new List<string>();
            var manager = new OperationsManager(itemVolumes: null, itemMasses: null);
            BeginSweep(manager, states);

            int steps = 0;
            bool complete = false;
            while (!complete)
            {
                complete = Step(manager, states, actualWorld, actualLog);
                steps++;
                Assert.True(steps < 1000, "Operations sweep did not complete");
            }

            var expectedMines = expectedState.PendingFleets.Where(f => f.Kind == ActionKind.Mine).ToList();
            var actualMines = actualState.PendingFleets.Where(f => f.Kind == ActionKind.Mine).ToList();
            Assert.NotEmpty(expectedMines); // sanity: the scenario actually produces a dispatch to compare
            Assert.Equal(expectedMines.Count, actualMines.Count);
            Assert.Equal(expectedMines.Select(f => f.OriginNodeId).OrderBy(x => x),
                         actualMines.Select(f => f.OriginNodeId).OrderBy(x => x));
        }

        [Fact]
        public void GuardInvalidation_OnMineAutoOrderRemoved_DiscardsAndRestarts()
        {
            var catalogue = new FakeHaulCatalogue();

            WorldModel actualWorld = BuildWorldWithAutoMineOrder();
            actualWorld.PrefabCatalogue = catalogue;
            var actualState = new FactionState { Tag = "F" };
            StandingOrderFixtures.AddMineOrder(actualState, "Hub", 60, actualWorld.UtcNow);
            var states = new List<FactionState> { actualState };
            var actualLog = new List<string>();
            var manager = new OperationsManager(itemVolumes: null, itemMasses: null);
            BeginSweep(manager, states);

            Assert.False(Step(manager, states, actualWorld, actualLog)); // select/capture faction
            Assert.True(IsFactionCycleInProgress(manager));

            // Player cancels the standing order mid-cycle -- the guard must notice and discard the
            // stale in-flight cycle rather than committing a dispatch against an order the player
            // just disabled.
            actualState.StandingOrders.Clear();

            int steps = 0;
            bool complete = false;
            while (!complete)
            {
                complete = Step(manager, states, actualWorld, actualLog);
                steps++;
                Assert.True(steps < 2000, "invalidated Operations cycle did not restart and complete");
            }

            Assert.True(manager.LastTelemetry.Restarts >= 1);
            Assert.Empty(actualState.PendingFleets.Where(f => f.Kind == ActionKind.Mine));
        }

        /// <summary>Multi-stop consolidation is decided from the WHOLE pass's matched vectors, and
        /// the two paths reach that pool differently: the synchronous tick matches every item then
        /// dispatches, while the staged cycle spreads the same two phases over many resumable
        /// TryAdvance calls with the pool and its consumed flags living on the cycle across them.
        /// A vector folded on one path and dispatched separately on the other would be a silent
        /// divergence in convoy count, so this compares the whole itinerary, not just the count.</summary>
        [Fact]
        public void ResumedSweep_ConsolidatedHaul_MatchesSynchronousTick()
        {
            var catalogue = new FakeHaulCatalogue();
            var volumes = new FakeConsolidationVolumeCatalogue();

            WorldModel expectedWorld = BuildWorldWithTwoNearbySources();
            expectedWorld.PrefabCatalogue = catalogue;
            var expectedState = new FactionState { Tag = "F" };
            new OperationsManager(itemVolumes: volumes, itemMasses: null)
                .Tick(new List<FactionState> { expectedState }, expectedWorld, expectedWorld.Tuning, new List<string>());

            WorldModel actualWorld = BuildWorldWithTwoNearbySources();
            actualWorld.PrefabCatalogue = catalogue;
            var actualState = new FactionState { Tag = "F" };
            var states = new List<FactionState> { actualState };
            var actualLog = new List<string>();
            var manager = new OperationsManager(itemVolumes: volumes, itemMasses: null);
            BeginSweep(manager, states);

            int steps = 0;
            bool complete = false;
            while (!complete)
            {
                complete = Step(manager, states, actualWorld, actualLog);
                steps++;
                Assert.True(steps < 1000, "Operations sweep did not complete");
            }

            // One convoy, not two: SourceB's vector rode SourceA's hull as a Pickup stop.
            PendingFleetAction expected = Assert.Single(expectedState.PendingFleets);
            PendingFleetAction actual = Assert.Single(actualState.PendingFleets);
            Assert.Equal("SourceB", expected.TargetNodeId);
            Assert.Equal(FleetStopKind.Pickup, expected.CurrentStopKind);

            Assert.Equal(expected.OriginNodeId, actual.OriginNodeId);
            Assert.Equal(expected.TargetNodeId, actual.TargetNodeId);
            Assert.Equal(expected.CurrentStopKind, actual.CurrentStopKind);
            Assert.Equal(expected.PickupItemKey, actual.PickupItemKey);
            Assert.Equal(expected.PickupQuantity, actual.PickupQuantity);
            Assert.Equal(expected.Cargo["Ore"], actual.Cargo["Ore"]);
            Assert.Equal(expected.RemainingStops.Select(stop => stop.NodeId + ":" + stop.Kind).ToArray(),
                         actual.RemainingStops.Select(stop => stop.NodeId + ":" + stop.Kind).ToArray());
            Assert.Equal(expectedWorld.GetNodeInventory("SourceA", "Ore"), actualWorld.GetNodeInventory("SourceA", "Ore"));
            Assert.Equal(expectedWorld.GetNodeInventory("SourceB", "Ore"), actualWorld.GetNodeInventory("SourceB", "Ore"));
        }

        /// <summary>Per-prefab holds, for the release scenario: a hull too big for one job beside one
        /// the other job fills.</summary>
        private sealed class SizedHaulCatalogue : IPrefabCatalogue
        {
            public long CargoLiters(string prefabId) { return prefabId == "Big" ? 900_000 : 5_000; }
            public IReadOnlyDictionary<string, long> GasTankLiters(string prefabId) { return new Dictionary<string, long>(); }
            public long Cost(string prefabId) { return 0; }
            public string FactionHint(string prefabId) { return "All"; }
            public IReadOnlyList<WeaponBand> WeaponBands(string prefabId) { return new WeaponBand[0]; }
            public string GridSize(string prefabId) { return "Small"; }
            public IReadOnlyList<string> GetNamesForRole(string role, string factionHint) { return new string[0]; }
            public IReadOnlyDictionary<ThrustDirection, IReadOnlyList<ThrustBand>> ThrustBands(string prefabId)
                => new Dictionary<ThrustDirection, IReadOnlyList<ThrustBand>>();
            public double DryMassKg(string prefabId) { return 0; }
            public double DrillYieldScore(string prefabId) { return 0; }
        }

        private sealed class OreAndIngotVolumes : IItemVolumeCatalogue
        {
            public double VolumeLitersPerUnit(string invKey) => invKey == "Ore" || invKey == "Ingot" ? 1.0 : 0;
        }

        /// <summary>A light store top-up (Ingot, urgency 1.5) is tried first and refused on S1's big
        /// hull; a catalogue want (Ore, urgency 1.0) for the same destination follows on S2's hull.</summary>
        private static WorldModel BuildWorldWithARefusedThenAFoldingVector()
        {
            WorldModel world = TestSupport.World();
            world.UtcNow = new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            world.Tuning = TestSupport.Tuning();
            world.Tuning.HaulMinLoadFraction = 0.10;
            world.Tuning.HaulSmallHullSearchNodes = 0;   // no right-sized fetch: the release is the only way to fold
            SpatialNode dest = world.Graph.Add(new Vec3(0, 0, 0), 1.0, "Dest");
            dest.OwnerFactionTag = "F";
            SpatialNode s1 = world.Graph.Add(new Vec3(10, 0, 0), 1.0, "S1");
            s1.OwnerFactionTag = "F";
            s1.Inventory["Ingot"] = 10;
            s1.ShipStock["Big"] = 1;
            SpatialNode s2 = world.Graph.Add(new Vec3(20, 0, 0), 1.0, "S2");
            s2.OwnerFactionTag = "F";
            s2.Inventory["Ore"] = 1000;
            s2.ShipStock["Mid"] = 1;
            world.Demand.Post(new DemandEntry
            {
                FactionTag = "F", Kind = "Item:Ingot", NodeId = "Dest", Quantity = 10,
                ExpiresUtc = world.UtcNow.AddMinutes(5), Class = DemandClass.StoreStock,
            });
            world.Demand.Post(new DemandEntry
            {
                FactionTag = "F", Kind = "Item:Ore", NodeId = "Dest", Quantity = 1000,
                ExpiresUtc = world.UtcNow.AddMinutes(5), Class = DemandClass.Catalog,
            });
            return world;
        }

        /// <summary>The staged cycle is the path the live host runs, and it carries its own copy of the
        /// dispatch loop: a refused vector must be released there too, and fold into the later convoy
        /// exactly as the synchronous tick folds it.</summary>
        [Fact]
        public void ResumedSweep_ARefusedVectorFoldsIntoALaterConvoy_AsTheSynchronousTickDoes()
        {
            var catalogue = new SizedHaulCatalogue();
            var volumes = new OreAndIngotVolumes();

            WorldModel expectedWorld = BuildWorldWithARefusedThenAFoldingVector();
            expectedWorld.PrefabCatalogue = catalogue;
            var expectedState = new FactionState { Tag = "F" };
            new OperationsManager(itemVolumes: volumes, itemMasses: null)
                .Tick(new List<FactionState> { expectedState }, expectedWorld, expectedWorld.Tuning, new List<string>());

            WorldModel actualWorld = BuildWorldWithARefusedThenAFoldingVector();
            actualWorld.PrefabCatalogue = catalogue;
            var actualState = new FactionState { Tag = "F" };
            var states = new List<FactionState> { actualState };
            var manager = new OperationsManager(itemVolumes: volumes, itemMasses: null);
            BeginSweep(manager, states);
            int steps = 0;
            bool complete = false;
            while (!complete)
            {
                complete = Step(manager, states, actualWorld, new List<string>());
                Assert.True(++steps < 1000, "Operations sweep did not complete");
            }

            PendingFleetAction expected = Assert.Single(expectedState.PendingFleets);
            PendingFleetAction actual = Assert.Single(actualState.PendingFleets);
            Assert.Equal("S2", actual.OriginNodeId);
            Assert.Equal("Mid", actual.ShipPrefabId);
            Assert.Equal(FleetStopKind.Pickup, actual.CurrentStopKind);
            Assert.Equal("Ingot", actual.PickupItemKey);
            Assert.Equal(expected.OriginNodeId, actual.OriginNodeId);
            Assert.Equal(expected.PickupItemKey, actual.PickupItemKey);
            Assert.Equal(expected.PickupQuantity, actual.PickupQuantity);
            Assert.Equal(1, actualWorld.Graph.Nodes["S1"].ShipStock["Big"]);
        }

        /// <summary>Consolidation budgets the hold in litres, so it is inert without volume data —
        /// FakeOreVolumeCatalogue only knows "Ore:Iron" and would silently switch the feature off.</summary>
        private sealed class FakeConsolidationVolumeCatalogue : IItemVolumeCatalogue
        {
            public double VolumeLitersPerUnit(string invKey) => invKey == "Ore" ? 1.0 : 0;
        }

        private static WorldModel BuildWorldWithTwoNearbySources()
        {
            WorldModel world = TestSupport.World();
            world.UtcNow = new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            world.Tuning = TestSupport.Tuning();
            world.Tuning.HaulMinLoadFraction = 0;   // the subject is staged-vs-synchronous, not the load gate
            SpatialNode dest = world.Graph.Add(new Vec3(0, 0, 0), 1.0, "Dest");
            dest.OwnerFactionTag = "F";
            // Only SourceA holds a hull; SourceB is well inside HaulConsolidationRadiusKm of it.
            SpatialNode sourceA = world.Graph.Add(new Vec3(10, 0, 0), 1.0, "SourceA");
            sourceA.OwnerFactionTag = "F";
            sourceA.Inventory["Ore"] = 60;
            sourceA.ShipStock["Hauler"] = 1;
            SpatialNode sourceB = world.Graph.Add(new Vec3(120, 0, 0), 1.0, "SourceB");
            sourceB.OwnerFactionTag = "F";
            sourceB.Inventory["Ore"] = 40;
            world.Demand.Post(new DemandEntry
            {
                FactionTag = "F", Kind = "Item:Ore", NodeId = "Dest", Quantity = 100,
                ExpiresUtc = world.UtcNow.AddMinutes(5),
            });
            return world;
        }

        [Fact]
        public void ResumedSweep_DoesNotTeleport_WhenTheOnlyHullIsAwayOnAnErrand()
        {
            // FAC-199 on the path the live host actually runs. OperationsManagerTests covers the
            // synchronous Tick(); the staged cycle carries its own copy of the gate
            // (OperationsManager.Cycle.cs's PreparingFaction phase), so a fix applied to only one of
            // the two would leave the live server teleporting while the suite went green.
            var catalogue = new FakeHaulCatalogue();
            WorldModel world = BuildWorldWithNoParkedHull();
            world.PrefabCatalogue = catalogue;

            var state = new FactionState { Tag = "F" };
            state.PendingFleets.Add(new PendingFleetAction
            {
                Kind         = ActionKind.Haul,
                ActorTag     = "F",
                ShipPrefabId = "Hauler",
                ConvoySize   = 1,
                OriginNodeId = "Source",
                TargetNodeId = "Elsewhere", // unrelated leg; Cargo left null so it claims no (node, item) pair
            });

            var log = new List<string>();
            RunSweepToCompletion(new OperationsManager(itemVolumes: null, itemMasses: null),
                new List<FactionState> { state }, world, log);

            Assert.DoesNotContain(log, l => l.Contains("ITEM_XFER_BOOTSTRAP"));
            Assert.Equal(100, world.GetNodeInventory("Source", "Ore"));
            Assert.Equal(0, world.GetNodeInventory("Dest", "Ore"));
        }

        [Fact]
        public void ResumedSweep_StillTeleports_ForAFactionThatOwnsNoHullAtAll()
        {
            // The discriminator for the test above: the same fixture minus the in-flight hull must
            // reach the bootstrap on this same staged path. Without this, "no ITEM_XFER_BOOTSTRAP"
            // above would be equally consistent with the staged cycle never getting there.
            var catalogue = new FakeHaulCatalogue();
            WorldModel world = BuildWorldWithNoParkedHull();
            world.PrefabCatalogue = catalogue;

            var state = new FactionState { Tag = "F" };
            var log = new List<string>();
            RunSweepToCompletion(new OperationsManager(itemVolumes: null, itemMasses: null),
                new List<FactionState> { state }, world, log);

            Assert.Contains(log, l => l.Contains("ITEM_XFER_BOOTSTRAP"));
            Assert.Equal(40, world.GetNodeInventory("Dest", "Ore"));
        }

        /// <summary>Same shape as <see cref="BuildWorldWithShip"/> with the parked hull removed —
        /// which is exactly the world <see cref="ShipPool.Consume"/> leaves behind between a
        /// dispatch and its return.</summary>
        private static WorldModel BuildWorldWithNoParkedHull()
        {
            WorldModel world = BuildWorldWithShip();
            world.Graph.Nodes["Source"].ShipStock.Remove("Hauler");
            return world;
        }

        private static void RunSweepToCompletion(OperationsManager manager, IList<FactionState> states,
            WorldModel world, List<string> log)
        {
            BeginSweep(manager, states);
            int steps = 0;
            while (!Step(manager, states, world, log))
            {
                steps++;
                Assert.True(steps < 1000, "Operations sweep did not complete");
            }
        }

        private static WorldModel BuildWorldWithAutoMineOrder()
        {
            WorldModel world = TestSupport.World();
            world.UtcNow = new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            world.Tuning = TestSupport.Tuning();
            SpatialNode hub = world.Graph.Add(new Vec3(0, 0, 0), 1.0, "Hub");
            hub.OwnerFactionTag = "F";
            SpatialNode oreField = world.Graph.Add(new Vec3(0, 0, 0), 1.0, "OreField1");
            oreField.OwnerFactionTag = "F";
            oreField.HoldStrength = 1.0;
            oreField.Richness = 1.0;   // ore under it AND measured: the mint and the drill read this
            oreField.Deposit = new NodeDeposit();
            oreField.Deposit.Entries.Add(new DepositEntry("Iron", 1.0, 100.0));
            oreField.ShipStock["Miner"] = 1;
            return world;
        }

        private static WorldModel BuildWorldWithShip()
        {
            WorldModel world = TestSupport.World();
            world.UtcNow = new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            world.Tuning = TestSupport.Tuning();
            SpatialNode source = world.Graph.Add(new Vec3(0, 0, 0), 1.0, "Source");
            source.OwnerFactionTag = "F";
            source.Inventory["Ore"] = 100;
            source.ShipStock["Hauler"] = 1;
            SpatialNode dest = world.Graph.Add(new Vec3(10, 0, 0), 1.0, "Dest");
            dest.OwnerFactionTag = "F";
            world.Demand.Post(new DemandEntry
            {
                FactionTag = "F", Kind = "Item:Ore", NodeId = "Dest", Quantity = 40,
                ExpiresUtc = world.UtcNow.AddMinutes(5),
            });
            return world;
        }

        private static WorldModel BuildWorldWithOreFieldDemand()
        {
            WorldModel world = TestSupport.World();
            world.UtcNow = new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            world.Tuning = TestSupport.Tuning();
            SpatialNode oreField = world.Graph.Add(new Vec3(0, 0, 0), 1.0, "OreField1");
            oreField.OwnerFactionTag = "F";
            oreField.HoldStrength = 1.0;
            oreField.Richness = 1.0;   // ore under it AND measured: the mint and the drill read this
            oreField.Deposit = new NodeDeposit();
            oreField.Deposit.Entries.Add(new DepositEntry("Iron", 1.0, 100.0));
            oreField.ShipStock["Miner"] = 1;
            SpatialNode dest = world.Graph.Add(new Vec3(10, 0, 0), 1.0, "Dest");
            dest.OwnerFactionTag = "F";
            dest.HoldStrength = 1.0;
            // Dest draws iron far faster than the deposit's passive mint, so the extraction planner
            // opens an order there -- the only automatic Mine trigger since FAC-395 slice 2b.
            dest.DemandHistory["Ore:Iron"] = 1e9;
            return world;
        }

        /// <summary>Same shape as <see cref="BuildWorldWithOreFieldDemand"/> with the parked drill
        /// removed, so the faction owns no Mine-suitable hull anywhere -- the FAC-204 bootstrap
        /// case.</summary>
        private static WorldModel BuildWorldWithOreFieldDemandAndNoDrill()
        {
            WorldModel world = BuildWorldWithOreFieldDemand();
            world.Graph.Nodes["OreField1"].ShipStock.Remove("Miner");
            return world;
        }

        private static void BeginSweep(OperationsManager manager, IList<FactionState> states)
        {
            Invoke(manager, "BeginSweepForTesting", states);
        }

        private static bool Step(OperationsManager manager, IList<FactionState> states,
            WorldModel world, List<string> log)
        {
            return (bool)Invoke(manager, "StepSweepOnceForTesting", states, world, world.Tuning, log);
        }

        private static bool IsFactionCycleInProgress(OperationsManager manager)
        {
            return (bool)Invoke(manager, "IsFactionCycleInProgressForTesting");
        }

        private static object Invoke(object target, string methodName, params object[] arguments)
        {
            MethodInfo method = target.GetType().GetMethod(methodName,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            Assert.NotNull(method);
            return method.Invoke(target, arguments);
        }
    }
}
