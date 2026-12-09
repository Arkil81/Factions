using System;
using System.Collections.Generic;
using System.Linq;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>The holding cost and the hoard strain (docs/economy-territory.md, Hoarding).</summary>
    public class HoardingTests
    {
        private static readonly TimeSpan Pass = TimeSpan.FromMinutes(10);

        /// <summary>A world where only the reserve, the holding cost and the bank's surplus purchase
        /// move money: no upkeep, no yield, no grants or loans, no levy (the band is out of reach).
        /// Every founded node is 1,000,000 of collateral and the reserve ratio is 1.0, so a faction's
        /// reserve is exactly its node count in millions.</summary>
        private static WorldModel BankWorld()
        {
            var world = TestSupport.World();
            FactionTuning t = world.Tuning;
            t.UpkeepPerSource = 0;
            t.DebtInterestRate = 0;
            t.LoanAmount = 0;
            t.CentralBankGrantAmount = 0;
            t.CentralBankSupportLoanAmount = 0;
            t.CentralBankGrantTreasuryBuffer = 0;
            t.CentralBankGrantRunwayTicks = 0;
            t.CentralBankGrantCollateralFraction = 0;
            t.CentralBankSupportTreasuryBuffer = 0;
            t.CentralBankSupportRunwayTicks = 0;
            t.CentralBankReserveRatio = 1.0;
            t.CentralBankContractionBand = 10.0;
            t.CentralBankMaxAdjustmentFractionPerTick = 1.0;
            t.CentralBankTerritoryNodeValue = 0;
            t.CentralBankFoundedNodeValue = 1000000;
            t.CentralBankCapabilityLevelValue = 0;
            t.CentralBankShipValue = 0;
            t.CentralBankAssetPurchasePriceMultiplier = 1.0;
            t.CentralBankBuyScarcityFloor = 0.5;
            t.CentralBankBuyMinLot = 1;
            t.OreYield = 0;
            t.ProcessedGoodYield = 0;
            t.UpkeepOre = 0;
            t.UpkeepProcessedGood = 0;
            return world;
        }

        private static SpatialNode Founded(WorldModel world, string id, string owner, double x)
        {
            var node = world.Graph.Add(new Vec3(x, 0, 0), 0.5, id);
            node.OwnerFactionTag = owner;
            node.HoldStrength = 0.8;
            node.StableStationId = 1;
            return node;
        }

        private static void RunPasses(WorldModel world, IList<FactionState> roster, int passes)
        {
            for (int i = 0; i < passes; i++)
            {
                world.AccrueIncome(roster);
                world.UtcNow += Pass;
            }
        }

        // ---- holding cost ------------------------------------------------------------------------

        [Fact]
        public void ChargeFor_IsTheHalfLifeFraction_CappedAtTheMaxStep()
        {
            var t = TestSupport.Tuning();
            t.HoldingCostHalfLifeHours = 168.0;
            t.HoldingCostMaxStepHours = 1.0;

            Assert.Equal(0, HoldingCost.ChargeFor(1000, 2000, 1.0, t));                  // below reserve
            Assert.Equal(0, HoldingCost.ChargeFor(1000000000, 0, 0.0, t));               // no time
            long oneHour = HoldingCost.ChargeFor(1000000000, 0, 1.0, t);
            Assert.Equal((long)(1e9 * (1 - Math.Pow(0.5, 1.0 / 168.0))), oneHour);
            Assert.Equal(oneHour, HoldingCost.ChargeFor(1000000000, 0, 30.0, t));        // a restart's gap is capped
            t.HoldingCostHalfLifeHours = 0;
            Assert.Equal(0, HoldingCost.ChargeFor(1000000000, 0, 1.0, t));               // 0 turns it off
        }

        /// <summary>Acceptance 1. One NPC holds 90% of the money; the world's money sits above target
        /// and the bank holds. A week of holding cost halves the hoarder's excess, the supply crosses
        /// below target, and the bank buys the other faction's surplus again.</summary>
        [Fact]
        public void AWeekOfHoldingCost_HalvesTheExcess_AndReopensBankPurchases()
        {
            WorldModel world = BankWorld();
            Founded(world, "A1", "A", 0);                                   // A's reserve: 1,000,000
            SpatialNode glut = Founded(world, "B1", "B", 100);              // B's reserve: 7,000,000
            glut.Capabilities[NodeCapabilityKind.Refinery] = 1;
            glut.Inventory["Comp:SteelPlate"] = 100000;
            for (int i = 2; i <= 7; i++) Founded(world, "B" + i, "B", 100 + i * 20);
            world.SetTreasury("A", 9000000);                                // 90% of the money
            world.SetTreasury("B", 1000000);
            var roster = new List<FactionState> { new FactionState { Tag = "A" }, new FactionState { Tag = "B" } };

            // Target 8,000,000 against a supply of 10,000,000: no expansion, so no purchase.
            RunPasses(world, roster, 1);
            Assert.NotEqual("expand", world.SnapshotCentralBank(roster).LastPolicyMode);
            Assert.DoesNotContain(world.SnapshotCentralBankEvents(), e => e.Type == "asset-purchase");

            RunPasses(world, roster, 7 * 24 * 6);

            long excess = world.GetTreasury("A") - 1000000;
            Assert.InRange(excess, 3600000, 4400000);                       // 8,000,000 halved, ±10%
            CentralBankSnapshot snap = world.SnapshotCentralBank(roster);
            Assert.True(snap.CurrentMoneySupply < snap.TargetMoneySupply,
                "supply " + snap.CurrentMoneySupply + " should be below target " + snap.TargetMoneySupply);
            Assert.Contains(world.SnapshotCentralBankEvents(), e => e.Type == "asset-purchase" && e.FactionTag == "B");
            Assert.Contains(world.HoldingCostCharges, c => c.Tag == "A" && c.Charged > 0);
            Assert.DoesNotContain(world.HoldingCostCharges, c => c.Tag == "B");   // under its reserve
        }

        [Fact]
        public void HoldingCost_IsOffWhileTheWorldFlagIsOff()
        {
            WorldModel world = BankWorld();
            world.HoldingCostOn = false;
            Founded(world, "A1", "A", 0);
            world.SetTreasury("A", 9000000);
            var roster = new List<FactionState> { new FactionState { Tag = "A" } };

            RunPasses(world, roster, 12);

            Assert.Equal(9000000, world.GetTreasury("A"));
            Assert.Empty(world.HoldingCostCharges);
        }

        /// <summary>The first pass only starts the clock, so a restart never charges for the time the
        /// server was down.</summary>
        [Fact]
        public void HoldingCost_FirstPassChargesNothing()
        {
            WorldModel world = BankWorld();
            Founded(world, "A1", "A", 0);
            world.SetTreasury("A", 9000000);
            var roster = new List<FactionState> { new FactionState { Tag = "A" } };

            world.AccrueIncome(roster);

            Assert.Equal(9000000, world.GetTreasury("A"));
        }

        /// <summary>Acceptance 2. With the exemption on, a player faction pays nothing; with it off, it
        /// pays exactly what an NPC with the same excess pays.</summary>
        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void PlayerExemption_IsTheTuningFlag(bool exempt)
        {
            WorldModel world = BankWorld();
            world.Tuning.HoldingCostExemptsPlayers = exempt;
            Founded(world, "N1", "NPC", 0);
            Founded(world, "P1", "PLR", 100);
            world.SetTreasury("NPC", 9000000);
            world.SetTreasury("PLR", 9000000);
            var roster = new List<FactionState>
            {
                new FactionState { Tag = "NPC" },
                new FactionState { Tag = "PLR", IsPlayerFaction = true },
            };

            RunPasses(world, roster, 6);

            long npcPaid = 9000000 - world.GetTreasury("NPC");
            long playerPaid = 9000000 - world.GetTreasury("PLR");
            Assert.True(npcPaid > 0);
            if (exempt) Assert.Equal(0, playerPaid);
            else Assert.Equal(npcPaid, playerPaid);
        }

        /// <summary>The levy and the holding cost read one reserve: a faction holding exactly its
        /// reserve pays neither.</summary>
        [Fact]
        public void HoldingCost_NeverTakesAFactionBelowItsReserve()
        {
            WorldModel world = BankWorld();
            world.Tuning.HoldingCostHalfLifeHours = 0.01;                   // drain almost at once
            Founded(world, "A1", "A", 0);
            Founded(world, "A2", "A", 20);                                  // reserve 2,000,000
            world.SetTreasury("A", 5000000);
            var roster = new List<FactionState> { new FactionState { Tag = "A" } };

            RunPasses(world, roster, 50);

            Assert.InRange(world.GetTreasury("A"), 2000000, 2000010);
        }

        // ---- hoard strain ------------------------------------------------------------------------

        [Fact]
        public void StrainFor_IsZeroToTheFloor_LinearToTheFull_ThenFlat()
        {
            var t = TestSupport.Tuning();
            t.HoardStrainShareFloor = 0.15;
            t.HoardStrainShareFull = 0.50;
            t.HoardStrainMax = 0.30;

            Assert.Equal(0.0, HoardStrain.StrainFor(0.10, t), 9);
            Assert.Equal(0.0, HoardStrain.StrainFor(0.15, t), 9);
            Assert.Equal(0.15, HoardStrain.StrainFor(0.325, t), 9);
            Assert.Equal(0.30, HoardStrain.StrainFor(0.50, t), 9);
            Assert.Equal(0.30, HoardStrain.StrainFor(0.90, t), 9);
        }

        [Fact]
        public void Evaluate_SharesCountPositiveTreasuriesOnly_AndLogOnChange()
        {
            var world = TestSupport.World();
            world.SetTreasury("RICH", 900);
            world.SetTreasury("POOR", 100);
            world.SetTreasury("DEBT", -5000);
            var roster = new List<FactionState>
            {
                new FactionState { Tag = "RICH" }, new FactionState { Tag = "POOR" }, new FactionState { Tag = "DEBT" },
            };
            var log = new List<string>();

            Dictionary<string, double> strain = HoardStrain.Evaluate(roster, world, world.Tuning, log);

            Assert.Equal(world.Tuning.HoardStrainMax, strain["RICH"], 9);   // 0.9 of the money
            Assert.False(strain.ContainsKey("POOR"));
            Assert.False(strain.ContainsKey("DEBT"));
            Assert.Single(log);
            Assert.StartsWith("HOARD_STRAIN RICH share=0.900 strain=0.300", log[0]);

            HoardStrain.Evaluate(roster, world, world.Tuning, log);
            Assert.Single(log);                                             // unchanged: silent

            world.SetTreasury("RICH", 50);                                  // a third of the money
            HoardStrain.Evaluate(roster, world, world.Tuning, log);
            Assert.Equal(3, log.Count);                                     // RICH falls, POOR becomes the hoarder
            Assert.Contains(log, l => l.StartsWith("HOARD_STRAIN RICH share=0.333 strain=0.157"));
            Assert.Contains(log, l => l.StartsWith("HOARD_STRAIN POOR share=0.667 strain=0.300"));
            world.SetTreasury("POOR", 900);
            HoardStrain.Evaluate(roster, world, world.Tuning, log);
            Assert.Contains(log, l => l.StartsWith("HOARD_STRAIN RICH share=0.053 strain=0.000"));
        }

        private static Personality Plain()
        {
            var p = new Personality { Temperature = 0.5, Traits = new Traits() };
            p.Weights[Drive.Security] = 1; p.Weights[Drive.Growth] = 1; p.Weights[Drive.Wealth] = 1;
            p.Weights[Drive.Rivalry] = 1; p.Weights[Drive.Caution] = 1;
            return p;
        }

        /// <summary>Two factions far apart: no border pressure, no trait warmth, so the drift target is
        /// the conduct ledger alone.</summary>
        private static WorldModel FarApart()
        {
            var w = TestSupport.World();
            var a = w.Graph.Add(new Vec3(0, 0, 0), 0.5, "A1"); a.OwnerFactionTag = "A"; a.HoldStrength = 0.8;
            var h = w.Graph.Add(new Vec3(100000, 0, 0), 0.5, "H1"); h.OwnerFactionTag = "H"; h.HoldStrength = 0.8;
            return w;
        }

        /// <summary>Acceptance 3. A devoted friend of a full-strain hoarder settles at +0.70, and climbs
        /// back to +1.0 by the ordinary drift once the strain is gone. A ratchet would leave it low.</summary>
        [Fact]
        public void Drift_FullStrain_SettlesFriendAtSeventy_AndRecovers()
        {
            WorldModel w = FarApart();
            FactionTuning t = w.Tuning;
            var a = new FactionState { Tag = "A" };
            a.EarnedRelations["H"] = 1.0;
            a.Relations["H"] = 1.0;
            var strain = new Dictionary<string, double> { { "H", t.HoardStrainMax } };

            for (int i = 0; i < 300; i++) Diplomacy.Drift(a, Plain(), w, t, strain);
            Assert.Equal(1.0 - t.HoardStrainMax, a.RelationTo("H"), 3);
            Assert.Equal(1.0, a.EarnedLedgerTo("H"), 9);                    // the ledger is untouched

            for (int i = 0; i < 300; i++) Diplomacy.Drift(a, Plain(), w, t, null);
            Assert.Equal(1.0, a.RelationTo("H"), 3);
        }

        private sealed class FixedStanding : IMemberStandingSource
        {
            public double Value;
            public string Player;
            public bool TryGetAggregate(string npcFactionTag, string playerFactionTag, out double aggregate)
            {
                aggregate = Value;
                return playerFactionTag == Player;
            }
        }

        /// <summary>Acceptance 4. A player faction over the floor is strained in an NPC's standing,
        /// through the member-standing path, with the holding-cost exemption on: the exemption does not
        /// reach the strain.</summary>
        [Fact]
        public void PlayerHoarder_IsStrained_WithTheHoldingExemptionOn()
        {
            WorldModel w = FarApart();
            w.Graph.Nodes["H1"].OwnerFactionTag = "PLR";
            w.MemberStanding = new FixedStanding { Player = "PLR", Value = 0.0 };
            FactionTuning t = w.Tuning;
            t.HoldingCostExemptsPlayers = true;
            w.SetTreasury("A", 100);
            w.SetTreasury("PLR", 900);
            var npc = new FactionState { Tag = "A" };
            npc.EarnedRelations["PLR"] = 0.6;
            var player = new FactionState { Tag = "PLR", IsPlayerFaction = true };

            Dictionary<string, double> strain = HoardStrain.Evaluate(new List<FactionState> { npc, player }, w, t, null);
            Assert.Equal(t.HoardStrainMax, strain["PLR"], 9);

            Diplomacy.Drift(npc, Plain(), w, t, null);
            double unstrained = npc.RelationTo("PLR");
            Diplomacy.Drift(npc, Plain(), w, t, strain);
            double strained = npc.RelationTo("PLR");

            Assert.Equal(t.HoardStrainMax, unstrained - strained, 9);
        }
    }
}
