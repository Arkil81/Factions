using System;
using System.Collections.Generic;
using System.Linq;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>A Mine roster's designs checked against its catchment (RosterMineFit).</summary>
    public partial class OperationsManagerTests
    {
        /// <summary>Player faction F with hub "Hub" and two of its own iron deposits in 1 g, and four
        /// designs: "Lifter" lifts any hold, "Weak" a few hundred kilograms of a 10,000 L hold,
        /// "Brick" cannot take off, "Unscanned" has no thrust data.</summary>
        private static FactionState FitWorld(out WorldModel world, IPlanetCatalogue planets = null)
        {
            world = MakeWorld();
            world.Tuning = TestSupport.Tuning();
            var cat = new FakePrefabCatalogue();
            cat.SetHydrogenDown("Lifter", dryMassKg: 1000, forceN: 1e9f);
            cat.CargoLitersByPrefab["Lifter"] = 1000;
            cat.SetHydrogenDown("Weak", dryMassKg: 1000, forceN: 15000);
            cat.CargoLitersByPrefab["Weak"] = 10000;
            cat.SetHydrogenDown("Brick", dryMassKg: 1e7, forceN: 15000);
            cat.CargoLitersByPrefab["Brick"] = 1000;
            cat.CargoLitersByPrefab["Unscanned"] = 1000;
            world.PrefabCatalogue = cat;
            world.Planets = planets ?? new ConstantGravityCatalogue(1.0);
            world.ItemMasses = MineTestMasses;
            world.ItemVolumes = MineTestVolumes;
            AddNodeAt(world, "Hub", new Vec3(0, 0, 0));
            AddOreFieldNode(world, "Ore1", new Vec3(10, 0, 0));
            AddOreFieldNode(world, "Ore2", new Vec3(20, 0, 0));
            var st = MakeState("F");
            st.IsPlayerFaction = true;
            return st;
        }

        private static FleetRoster MineRoster(params string[] designs)
        {
            return new FleetRoster
            {
                Id = "R-001", Duty = RosterDuty.Mine, Squadrons = 1, HomeNodeId = "Hub",
                Slots = designs.Select(d => new FleetRosterSlot { PrefabId = d, Count = 1 }).ToList(),
            };
        }

        private static RosterSlotFit FitOf(List<RosterSlotFit> fits, string design)
        {
            return Assert.Single(fits, f => f.PrefabId == design);
        }

        [Fact]
        public void RosterFit_ADesignThatLiftsItsHoldEverywhere_Fits_AndOneThatCannotFly_CannotReach()
        {
            WorldModel world;
            FactionState st = FitWorld(out world);

            List<RosterSlotFit> fits = RosterMineFit.Evaluate(st, MineRoster("Lifter", "Brick", "Unscanned"),
                new List<FactionState> { st }, world, world.Tuning);

            Assert.Equal(3, fits.Count);
            RosterSlotFit lifter = FitOf(fits, "Lifter");
            Assert.True(lifter.Fits);
            Assert.Equal(2, lifter.Reachable);
            Assert.Equal("cannot_reach", FitOf(fits, "Brick").Codes);
            Assert.Equal("cannot fly to any of its 2 deposits", FitOf(fits, "Brick").Text);
            // As at dispatch: a design with no scan data is not refused on a guess.
            Assert.True(FitOf(fits, "Unscanned").Fits);
        }

        [Fact]
        public void RosterFit_ADesignBeingReplaced_IsJudgedWithItsReplacement()
        {
            WorldModel world;
            FactionState st = FitWorld(out world);
            FleetRoster r = MineRoster("Lifter");
            r.Slots[0].SwapTo = "Brick";
            r.Slots[0].SwapCap = 1;

            List<RosterSlotFit> fits = RosterMineFit.Evaluate(st, r, new List<FactionState> { st }, world, world.Tuning);

            Assert.True(FitOf(fits, "Lifter").Fits);
            Assert.Equal("cannot_reach", FitOf(fits, "Brick").Codes);
        }

        [Fact]
        public void RosterFit_ADesignThatLiftsPartOfItsHold_IsPartialLoad_AtTheDispatchCut()
        {
            WorldModel world;
            FactionState st = FitWorld(out world);
            double liftKg = PendingFleetResolver.LoadedLiftKg(world, world.Tuning, "Weak",
                world.Graph.Nodes["Ore1"].Position, world.Graph.Nodes["Hub"].Position);
            Assert.True(liftKg > 0 && liftKg < 8000, "lift " + liftKg);

            RosterSlotFit weak = FitOf(RosterMineFit.Evaluate(st, MineRoster("Weak"), new List<FactionState> { st },
                world, world.Tuning), "Weak");

            Assert.Equal("partial_load", weak.Codes);
            // 1 kg and 1 L a unit of every ore in the mix: the lift in kilograms is the load in litres.
            Assert.Equal(liftKg / 10000.0, weak.MedianLoad, 3);
            Assert.StartsWith("lifts home about ", weak.Text);
        }

        [Fact]
        public void RosterFit_ADesignThatReachesSomeDeposits_IsPartialReach()
        {
            var planets = new PerNodeGravityCatalogue();
            WorldModel world;
            FactionState st = FitWorld(out world, planets);
            planets.Set(world.Graph.Nodes["Hub"], 0).Set(world.Graph.Nodes["Ore1"], 0).Set(world.Graph.Nodes["Ore2"], 1.0);
            ((FakePrefabCatalogue)world.PrefabCatalogue).SetHydrogenDown("Spacer", dryMassKg: 1000, forceN: 5000);
            ((FakePrefabCatalogue)world.PrefabCatalogue).CargoLitersByPrefab["Spacer"] = 1000;

            RosterSlotFit spacer = FitOf(RosterMineFit.Evaluate(st, MineRoster("Spacer"), new List<FactionState> { st },
                world, world.Tuning), "Spacer");

            Assert.Equal("partial_reach", spacer.Codes);
            Assert.Equal(1, spacer.Reachable);
            Assert.Equal("reaches 1 of 2 deposits", spacer.Text);
        }

        [Fact]
        public void RosterFit_IsSilentForAnythingButAMineRosterWithACatchment()
        {
            WorldModel world;
            FactionState st = FitWorld(out world);
            FleetRoster guard = MineRoster("Brick");
            guard.Duty = RosterDuty.Guard;
            FleetRoster homeless = MineRoster("Brick");
            homeless.HomeNodeId = null;
            world.Tuning.MineSearchRadiusKm = 1;

            Assert.Empty(RosterMineFit.Evaluate(st, guard, null, world, world.Tuning));
            Assert.Empty(RosterMineFit.Evaluate(st, homeless, null, world, world.Tuning));
            Assert.Empty(RosterMineFit.Evaluate(st, MineRoster("Brick"), null, world, world.Tuning));
        }

        [Fact]
        public void ARosterEdit_WarnsInItsReply_WhenADesignDoesNotFit()
        {
            WorldModel world;
            FactionState st = FitWorld(out world);
            st.Rosters.Add(MineRoster("Brick"));
            FleetRoster lifter = MineRoster("Lifter");
            lifter.Id = "R-002";
            st.Rosters.Add(lifter);
            var roster = new List<FactionState> { st };

            RosterCommands.Result brick = RosterCommands.Run(st, world, world.Tuning,
                new[] { "set", "R-001", "priority=1" }, 0, roster);
            RosterCommands.Result fine = RosterCommands.Run(st, world, world.Tuning,
                new[] { "set", "R-002", "priority=1" }, 0, roster);

            Assert.True(brick.Ok, brick.Text);
            Assert.EndsWith("\nWarning: Brick cannot fly to any of its 2 deposits.", brick.Text);
            Assert.True(fine.Ok, fine.Text);
            Assert.DoesNotContain("Warning", fine.Text);
        }

        [Fact]
        public void TheEditorsQuestion_AnswersForADesignBeforeAnyRosterHoldsIt()
        {
            WorldModel world;
            FactionState st = FitWorld(out world);
            AddNodeAt(world, "Theirs", new Vec3(5, 0, 0), tag: "G");
            var roster = new List<FactionState> { st };

            List<RosterSlotFit> fits = RosterMineFit.EvaluateDesigns(st, "Hub", new[] { "Brick", "Lifter", "Brick" },
                roster, world, world.Tuning);

            Assert.Empty(st.Rosters);
            Assert.Equal(new[] { "Brick", "Lifter" }, fits.Select(f => f.PrefabId).ToArray());
            Assert.Equal("cannot_reach", fits[0].Codes);
            Assert.True(fits[1].Fits);
            // A station the faction does not hold, or one that does not exist, gets no verdict.
            Assert.Empty(RosterMineFit.EvaluateDesigns(st, "Theirs", new[] { "Brick" }, roster, world, world.Tuning));
            Assert.Empty(RosterMineFit.EvaluateDesigns(st, "Nowhere", new[] { "Brick" }, roster, world, world.Tuning));
        }
    }
}
