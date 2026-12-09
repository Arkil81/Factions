using System;
using System.Collections.Generic;
using System.Linq;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>World shocks, slice 6: the economic set. The <see cref="ShockChannel.DemandFactor"/> seam
    /// at the reference stock behind the scarcity multiplier, the <see cref="ShockChannel.BankReserve"/>
    /// seam at the central bank's target, the commodity boom and glut, the credit crunch and easy money:
    /// identity when dry or idle, movement when armed, preconditions, projections, the bank end condition
    /// and dry purity (docs/world-shocks.md, Economic).</summary>
    public class ShockEconomicTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        private static readonly TimeSpan Tick = TimeSpan.FromMinutes(5);
        private static readonly string[] Tags = { "ALFA", "BRAV", "CHAR", "DELT" };
        private const string Nickel = "Ore:Nickel";
        private const string Iron = "Ore:Iron";

        // ---- the commodity world ----

        /// <summary>
        /// ALFA is dominant (8 nodes, most of the money); BRAV, CHAR and DELT hold 4 each. Nickel is
        /// consumed at N-ALFA-0, N-CHAR-0 and N-DELT-0 and held mostly by DELT (1000 of 1100 units). Iron
        /// is consumed at N-BRAV-0 and N-DELT-1 and held mostly by ALFA (5000 of 5500).
        /// </summary>
        private static WorldModel CommodityWorld(out List<FactionState> states, FactionTuning t)
        {
            WorldModel world = TestSupport.World(5);
            world.Tuning = t;
            world.UtcNow = T0;
            states = new List<FactionState>();
            int[] counts = { 8, 4, 4, 4 };
            long[] money = { 900000, 20000, 30000, 50000 };
            for (int f = 0; f < Tags.Length; f++)
            {
                for (int i = 0; i < counts[f]; i++)
                {
                    SpatialNode n = world.Graph.Add(new Vec3(f * 1000.0 + i * 10.0, 0, 0), 0.5, "N-" + Tags[f] + "-" + i);
                    n.OwnerFactionTag = Tags[f];
                    n.HoldStrength = 0.8;
                }
                world.SetTreasury(Tags[f], money[f]);
                var st = new FactionState { Tag = Tags[f], PersonalityId = f == 0 ? "mercantile" : "settler", RngSeed = 3 + f };
                foreach (string o in Tags) if (o != Tags[f]) st.Relations[o] = 0.1;
                states.Add(st);
            }
            Node(world, "N-ALFA-0").DemandHistory[Nickel] = 400;
            Node(world, "N-CHAR-0").DemandHistory[Nickel] = 400;
            Node(world, "N-DELT-0").DemandHistory[Nickel] = 400;
            Node(world, "N-DELT-0").Inventory[Nickel] = 1000;
            Node(world, "N-BRAV-1").Inventory[Nickel] = 100;

            Node(world, "N-BRAV-0").DemandHistory[Iron] = 400;
            Node(world, "N-DELT-1").DemandHistory[Iron] = 400;
            Node(world, "N-ALFA-1").Inventory[Iron] = 5000;
            Node(world, "N-CHAR-1").Inventory[Iron] = 500;
            return world;
        }

        private static SpatialNode Node(WorldModel world, string id) { return world.Graph.Nodes[id]; }

        private static FactionTuning Tuning()
        {
            FactionTuning t = TestSupport.Tuning();
            t.ShockWarmupDays = 0;
            return t;
        }

        // ---- the bank world ----

        /// <summary>One faction on one territory node worth 1000 at a reserve ratio of 1.0: the target
        /// is 1000, and the bank holds between 1000 and 1050. Income, upkeep, grants and loans are off,
        /// so only the bank moves money.</summary>
        private static WorldModel BankWorld(out List<FactionState> states)
        {
            WorldModel world = TestSupport.World();
            world.UtcNow = T0;
            world.HoldingCostOn = false;
            FactionTuning t = world.Tuning;
            t.ShockWarmupDays = 0;
            t.UpkeepPerSource = 0; t.DebtInterestRate = 0; t.LoanAmount = 0;
            t.BaseYield = 0; t.OreYield = 0; t.ProcessedGoodYield = 0; t.UpkeepOre = 0; t.UpkeepProcessedGood = 0;
            t.CentralBankGrantAmount = 0; t.CentralBankSupportLoanAmount = 0;
            t.CentralBankGrantTreasuryBuffer = 0; t.CentralBankGrantRunwayTicks = 0; t.CentralBankGrantCollateralFraction = 0;
            t.CentralBankSupportTreasuryBuffer = 0; t.CentralBankSupportRunwayTicks = 0;
            t.CentralBankReserveRatio = 1.0; t.CentralBankMaxAdjustmentFractionPerTick = 0.1;
            t.CentralBankTerritoryNodeValue = 1000; t.CentralBankFoundedNodeValue = 0; t.CentralBankCapabilityLevelValue = 0;
            t.CentralBankShipValue = 1000; t.CentralBankContractionBand = 0.05;
            SpatialNode n = world.Graph.Add(new Vec3(0, 0, 0), 0.5, "A1");
            n.OwnerFactionTag = "A";
            n.HoldStrength = 0.8;
            states = new List<FactionState> { new FactionState { Tag = "A", PersonalityId = "default" } };
            world.SetTreasury("A", 1040);
            return world;
        }

        // ---- engines ----

        private static ShockEngine Dry(FactionTuning t)
        {
            var e = new ShockEngine();
            e.Load(null, t, 4242);
            return e;
        }

        private static ShockEngine Armed(FactionTuning t)
        {
            var e = new ShockEngine();
            e.Load(new ShocksDoc { Mode = ShockMode.Armed }, t, 4242);
            return e;
        }

        /// <summary>Steps every five minutes for <paramref name="hours"/>, running <paramref name="before"/>
        /// ahead of each step, and returns every line.</summary>
        private static List<string> Drive(ShockEngine e, WorldModel world, List<FactionState> states, FactionTuning t,
                                          double hours, Action before = null)
        {
            var lines = new List<string>();
            var inputs = new ShockInputs();
            int ticks = (int)Math.Round(hours * 12);
            for (int i = 0; i < ticks; i++)
            {
                world.UtcNow = world.UtcNow + Tick;
                if (before != null) before();
                foreach (FactionState st in states) inputs.OnDecision(st.Tag, ActionKind.Idle);
                e.Step(states, world, t, inputs);
                lines.AddRange(e.LastLines);
            }
            return lines;
        }

        private static ShockActiveDoc Force(ShockEngine e, ShockKind kind, List<FactionState> states, WorldModel world, FactionTuning t,
                                            double magnitude = 1.0, double? hours = null)
        {
            ShockActiveDoc a;
            string refusal = e.Force(kind, null, magnitude, hours, states, world, t, out a);
            Assert.True(refusal == null, refusal);
            return a;
        }

        private static ShockKindEvaluation Eval(ShockEngine e, ShockKind kind, List<FactionState> states, WorldModel world, FactionTuning t)
        {
            return e.Evaluate(states, world, t).Kinds.Single(k => k.Definition.Kind == kind);
        }

        // ---- the demand seam ----

        [Fact]
        public void DemandSeam_IsIdentityDryAndIdle_AndScalesTheReferenceWhenArmed()
        {
            FactionTuning t = Tuning();
            List<FactionState> states;
            WorldModel world = CommodityWorld(out states, t);
            IPriceOracle oracle = world.PriceOracle;
            long r0, iron0;
            Assert.True(oracle.TryGetReferenceStock("N-DELT-0", Nickel, out r0));
            Assert.True(oracle.TryGetReferenceStock("N-DELT-1", Iron, out iron0));
            double s0 = oracle.ScarcityMultiplier("N-DELT-0", Nickel);
            Assert.True(s0 < t.ScarcityMax, "a node at its ceiling cannot show the boom");

            // Dry: a boom running at its plateau changes nothing.
            ShockEngine dry = Dry(t);
            dry.Attach(world);
            ShockActiveDoc a = Force(dry, ShockKind.CommodityBoom, states, world, t);
            Assert.True(a.Dry);
            Assert.Equal("item:" + Nickel, a.Scope.ToScope().ToString());
            Drive(dry, world, states, t, 8);
            Assert.Equal(ShockPhase.Plateau, ShockEngine.PhaseAt(dry.Active[0], world.UtcNow));
            long r;
            Assert.True(oracle.TryGetReferenceStock("N-DELT-0", Nickel, out r));
            Assert.Equal(r0, r);
            Assert.Equal(s0, oracle.ScarcityMultiplier("N-DELT-0", Nickel));
            Assert.True(world.Modifiers.IsIdentity);

            // Armed and idle: identity.
            ShockEngine armed = Armed(t);
            armed.Attach(world);
            Drive(armed, world, states, t, 1);
            Assert.True(oracle.TryGetReferenceStock("N-DELT-0", Nickel, out r));
            Assert.Equal(r0, r);
            Assert.Equal(s0, oracle.ScarcityMultiplier("N-DELT-0", Nickel));

            // Armed with a boom on its plateau: the reference is scaled by the peak, scarcity rises inside
            // the clamp, and another key is untouched.
            a = Force(armed, ShockKind.CommodityBoom, states, world, t);
            Assert.False(a.Dry);
            Drive(armed, world, states, t, 8);
            double peak = a.Projection.Modifiers.Single().Peak;
            Assert.Equal(2.5, peak, 9);
            Assert.Equal(peak, world.Modifiers.Factor(ShockChannel.DemandFactor, ShockScope.Item(Nickel)), 9);
            Assert.True(oracle.TryGetReferenceStock("N-DELT-0", Nickel, out r));
            Assert.Equal((long)Math.Round(r0 * peak), r);
            double s1 = oracle.ScarcityMultiplier("N-DELT-0", Nickel);
            Assert.True(s1 > s0 && s1 <= t.ScarcityMax, "s0=" + s0 + " s1=" + s1);
            long iron;
            Assert.True(oracle.TryGetReferenceStock("N-DELT-1", Iron, out iron));
            Assert.Equal(iron0, iron);
            Assert.Equal(peak, ((PriceOracle)oracle).ExplainTarget("N-DELT-0", Nickel).DemandFactor, 9);
        }

        [Fact]
        public void DemandSeam_AGlutLowersTheReferenceAndTheMultiplier()
        {
            FactionTuning t = Tuning();
            List<FactionState> states;
            WorldModel world = CommodityWorld(out states, t);
            IPriceOracle oracle = world.PriceOracle;
            long r0;
            Assert.True(oracle.TryGetReferenceStock("N-DELT-1", Iron, out r0));
            Node(world, "N-DELT-1").Inventory[Iron] = r0;   // at target: 1.0
            Assert.Equal(1.0, oracle.ScarcityMultiplier("N-DELT-1", Iron), 9);

            ShockEngine armed = Armed(t);
            armed.Attach(world);
            ShockActiveDoc a = Force(armed, ShockKind.CommodityGlut, states, world, t);
            Assert.Equal("item:" + Iron, a.Scope.ToScope().ToString());
            Drive(armed, world, states, t, 8);
            long r;
            Assert.True(oracle.TryGetReferenceStock("N-DELT-1", Iron, out r));
            Assert.Equal((long)Math.Round(r0 * 0.4), r);
            double s = oracle.ScarcityMultiplier("N-DELT-1", Iron);
            Assert.True(s < 1.0 && s >= t.ScarcityMin, "s=" + s);
        }

        // ---- the bank seam ----

        [Fact]
        public void BankSeam_IsIdentityDryAndIdle_AndMovesTheTargetWhenArmed()
        {
            List<FactionState> states;
            WorldModel world = BankWorld(out states);
            FactionTuning t = world.Tuning;
            Assert.Equal(1000, world.GetTargetMoneySupply(states));

            ShockEngine dry = Dry(t);
            dry.Attach(world);
            Force(dry, ShockKind.CreditCrunch, states, world, t);
            Drive(dry, world, states, t, 8);
            Assert.Equal(1.0, world.EffectiveReserveRatio);
            Assert.Equal(1000, world.GetTargetMoneySupply(states));
            CentralBankSnapshot snap = world.SnapshotCentralBank(states);
            Assert.Equal(1000, snap.TargetMoneySupply);
            Assert.Equal(1.0, snap.ReserveRatio);

            ShockEngine armed = Armed(t);
            armed.Attach(world);
            Drive(armed, world, states, t, 1);
            Assert.Equal(1.0, world.EffectiveReserveRatio);
            Assert.Equal(1000, world.GetTargetMoneySupply(states));

            ShockActiveDoc a = Force(armed, ShockKind.CreditCrunch, states, world, t);
            Assert.Null(a.Subjects);
            Assert.Equal("world", a.Scope.ToScope().ToString());
            Drive(armed, world, states, t, 8);
            Assert.Equal(0.85, world.EffectiveReserveRatio, 9);
            Assert.Equal(850, world.GetTargetMoneySupply(states));
            snap = world.SnapshotCentralBank(states);
            Assert.Equal(850, snap.TargetMoneySupply);
            Assert.Equal(0.85, snap.ReserveRatio, 9);
            Assert.Equal(1.0, t.CentralBankReserveRatio);   // tuning is not touched
        }

        [Fact]
        public void BankSeam_EasyMoneyRaisesTheTargetAndTheBankBuys()
        {
            List<FactionState> states;
            WorldModel world = BankWorld(out states);
            FactionTuning t = world.Tuning;
            ShockEngine armed = Armed(t);
            armed.Attach(world);
            Drive(armed, world, states, t, 1, () => world.AccrueIncome(states));
            Assert.Equal("hold", world.LastPolicyMode);

            Force(armed, ShockKind.EasyMoney, states, world, t);
            Drive(armed, world, states, t, 8, () => world.AccrueIncome(states));
            Assert.Equal(1150, world.GetTargetMoneySupply(states));
            Assert.Equal("expand", world.LastPolicyMode);
        }

        // ---- preconditions ----

        [Fact]
        public void CommodityKinds_RefuseWithoutTheirPrecondition()
        {
            FactionTuning t = Tuning();
            List<FactionState> states;
            WorldModel world = CommodityWorld(out states, t);
            ShockEngine e = Dry(t);

            ShockKindEvaluation boom = Eval(e, ShockKind.CommodityBoom, states, world, t);
            Assert.Null(boom.Refusal);
            Assert.Null(boom.Best.Target);
            Assert.StartsWith("item=" + Nickel + ",holder=DELT,share=0.909,consumers=3", boom.Best.Cause);
            ShockKindEvaluation glut = Eval(e, ShockKind.CommodityGlut, states, world, t);
            Assert.Null(glut.Refusal);
            Assert.StartsWith("item=" + Iron + ",holder=ALFA,share=0.909,consumers=2", glut.Best.Cause);
            Assert.Contains("CommodityBoom [economic none world modifiers] eligible target=world",
                            ShockReport.Why(e, e.Evaluate(states, world, t), t));

            // No one faction holds most of the nickel: no boom.
            Node(world, "N-DELT-0").Inventory[Nickel] = 100;
            Node(world, "N-CHAR-2").Inventory[Nickel] = 100;
            boom = Eval(e, ShockKind.CommodityBoom, states, world, t);
            Assert.Equal("precondition", boom.Refusal);
            Assert.Contains("share=0.333", boom.RefusalDetail);
            Assert.Empty(boom.Candidates);

            // Only the dominant holds a consumed item: no boom at all.
            Node(world, "N-DELT-0").Inventory.Remove(Nickel);
            Node(world, "N-CHAR-2").Inventory.Remove(Nickel);
            Node(world, "N-BRAV-1").Inventory.Remove(Nickel);
            Node(world, "N-ALFA-2").Inventory[Nickel] = 500;
            boom = Eval(e, ShockKind.CommodityBoom, states, world, t);
            Assert.Equal("precondition", boom.Refusal);
            Assert.Equal("no_held_commodity", boom.RefusalDetail);

            // Consumed at one node only: not a commodity.
            Node(world, "N-DELT-1").DemandHistory.Remove(Iron);
            Node(world, "N-ALFA-2").Inventory.Remove(Nickel);
            Node(world, "N-ALFA-0").DemandHistory.Remove(Nickel);
            Node(world, "N-CHAR-0").DemandHistory.Remove(Nickel);
            glut = Eval(e, ShockKind.CommodityGlut, states, world, t);
            Assert.Equal("precondition", glut.Refusal);
            Assert.Equal("no_held_commodity", glut.RefusalDetail);
        }

        [Fact]
        public void CommodityGlut_NeverFallsOnAPlayerDominant()
        {
            FactionTuning t = Tuning();
            List<FactionState> states;
            WorldModel world = CommodityWorld(out states, t);
            states.First(s => s.Tag == "ALFA").IsPlayerFaction = true;
            ShockKindEvaluation glut = Eval(Dry(t), ShockKind.CommodityGlut, states, world, t);
            Assert.Equal("precondition", glut.Refusal);
        }

        [Fact]
        public void CreditCrunch_RefusesUnlessSupplyIsAboveTarget()
        {
            List<FactionState> states;
            WorldModel world = BankWorld(out states);
            FactionTuning t = world.Tuning;
            ShockEngine e = Dry(t);
            ShockKindEvaluation crunch = Eval(e, ShockKind.CreditCrunch, states, world, t);
            Assert.Null(crunch.Refusal);
            Assert.Equal("supply=1040,target=1000", crunch.Best.Cause);

            world.SetTreasury("A", 1000);
            crunch = Eval(e, ShockKind.CreditCrunch, states, world, t);
            Assert.Equal("precondition", crunch.Refusal);
            Assert.Equal("supply=1000,target=1000", crunch.RefusalDetail);
        }

        [Fact]
        public void EasyMoney_RefusesUntilTheBankHasHeldForADay()
        {
            List<FactionState> states;
            WorldModel world = BankWorld(out states);
            FactionTuning t = world.Tuning;
            ShockEngine e = Dry(t);

            ShockKindEvaluation easy = Eval(e, ShockKind.EasyMoney, states, world, t);
            Assert.Equal("precondition", easy.Refusal);
            Assert.Equal("bank=unread", easy.RefusalDetail);

            // Expanding: refused.
            world.SetTreasury("A", 500);
            Drive(e, world, states, t, 2, () => { world.SetTreasury("A", 500); world.AccrueIncome(states); });
            Assert.Equal("expand", world.LastPolicyMode);
            easy = Eval(e, ShockKind.EasyMoney, states, world, t);
            Assert.Equal("precondition", easy.Refusal);
            Assert.StartsWith("bank=expand,", easy.RefusalDetail);

            // Holding, but not for a day yet: refused. A day: eligible.
            Drive(e, world, states, t, 12, () => { world.SetTreasury("A", 1040); world.AccrueIncome(states); });
            Assert.Equal("hold", world.LastPolicyMode);
            Assert.Equal("precondition", Eval(e, ShockKind.EasyMoney, states, world, t).Refusal);
            Drive(e, world, states, t, 13, () => { world.SetTreasury("A", 1040); world.AccrueIncome(states); });
            easy = Eval(e, ShockKind.EasyMoney, states, world, t);
            Assert.Null(easy.Refusal);
            Assert.StartsWith("bank=hold,hold_h=", easy.Best.Cause);
            Assert.Null(easy.Best.Target);
        }

        // ---- projections ----

        [Fact]
        public void Projection_ACommodityShockNamesTheItemAndTheNodesThatWantIt()
        {
            FactionTuning t = Tuning();
            List<FactionState> states;
            WorldModel world = CommodityWorld(out states, t);
            IPriceOracle oracle = world.PriceOracle;
            int wanting = 0;
            double shift = 0;
            foreach (string id in world.Graph.Nodes.Keys)
            {
                long r;
                if (oracle.TryGetReferenceStock(id, Nickel, out r) && r > 0) { wanting++; shift += r * 1.5; }
            }
            Assert.True(wanting >= 3, "wanting=" + wanting);

            ShockEngine e = Dry(t);
            ShockActiveDoc a = Force(e, ShockKind.CommodityBoom, states, world, t);
            Assert.Null(a.Subjects);
            Assert.Equal(wanting, a.Projection.Nodes);
            Assert.Equal((long)Math.Round(shift), a.Projection.ReferenceShift);
            Assert.Equal(0, a.Projection.TargetShift);
            Assert.Contains(e.LastLines, l => l.StartsWith("SHOCK_WOULD_FIRE id=" + a.Id + " kind=CommodityBoom subjects=- scope=item:" + Nickel, StringComparison.Ordinal));
            Assert.Contains(e.LastLines, l => l.StartsWith("SHOCK_PROJECTED id=" + a.Id + " kind=CommodityBoom modifiers=DemandFactor:item:" + Nickel + "@2.500 nodes=" + wanting, StringComparison.Ordinal)
                                              && l.EndsWith(" ref_units=" + a.Projection.ReferenceShift + " target_shift=0", StringComparison.Ordinal));
        }

        [Fact]
        public void Projection_ABankShockNamesTheTargetShift()
        {
            List<FactionState> states;
            WorldModel world = BankWorld(out states);
            FactionTuning t = world.Tuning;

            ShockEngine e = Dry(t);
            ShockActiveDoc crunch = Force(e, ShockKind.CreditCrunch, states, world, t);
            Assert.Equal(-150, crunch.Projection.TargetShift);
            Assert.Equal(0, crunch.Projection.Nodes);
            Assert.Contains(e.LastLines, l => l.StartsWith("SHOCK_PROJECTED id=" + crunch.Id + " kind=CreditCrunch modifiers=BankReserve:world@0.850", StringComparison.Ordinal)
                                              && l.EndsWith(" target_shift=-150", StringComparison.Ordinal));

            ShockEngine e2 = Dry(t);
            ShockActiveDoc easy = Force(e2, ShockKind.EasyMoney, states, world, t, 0.0);
            Assert.Equal(50, easy.Projection.TargetShift);
            Assert.Equal(1.05, easy.Projection.Modifiers.Single().Peak, 9);
        }

        // ---- the end condition ----

        [Fact]
        public void CreditCrunch_EndsWhenTheBankLeavesContract()
        {
            List<FactionState> states;
            WorldModel world = BankWorld(out states);
            FactionTuning t = world.Tuning;
            ShockEngine armed = Armed(t);
            armed.Attach(world);
            Drive(armed, world, states, t, 1, () => world.AccrueIncome(states));
            Assert.Equal("hold", world.LastPolicyMode);

            ShockActiveDoc a = Force(armed, ShockKind.CreditCrunch, states, world, t);
            var lines = Drive(armed, world, states, t, 72, () => world.AccrueIncome(states));
            ShockHistoryDoc h = armed.History.Single(x => x.Id == a.Id);
            Assert.Equal("resolved", h.Reason);
            Assert.Equal("bank_left_contract", h.Projection.Resolved);
            Assert.True((h.EndUtc - h.StartUtc).TotalHours < 70, "lasted " + (h.EndUtc - h.StartUtc).TotalHours);
            Assert.True(world.GetCurrentMoneySupply() < 1040, "the bank levied");
            Assert.Contains(lines, l => l == "SHOCK_ENDED id=" + a.Id + " kind=CreditCrunch reason=resolved");
        }

        [Fact]
        public void CreditCrunch_RunsAtMostThreeDaysWhenTheBankNeverLeavesContract()
        {
            List<FactionState> states;
            WorldModel world = BankWorld(out states);
            FactionTuning t = world.Tuning;
            ShockEngine armed = Armed(t);
            armed.Attach(world);
            ShockActiveDoc a = Force(armed, ShockKind.CreditCrunch, states, world, t);
            // Money is put back every pass, so the bank contracts for the whole shock.
            Drive(armed, world, states, t, 80, () => { world.SetTreasury("A", 1040); world.AccrueIncome(states); });
            ShockHistoryDoc h = armed.History.Single(x => x.Id == a.Id);
            Assert.Equal("expired", h.Reason);
            Assert.Null(h.Projection.Resolved);
            Assert.Equal(72.0, (h.EndUtc - h.StartUtc).TotalHours, 6);
        }

        [Fact]
        public void EndCondition_NeedsTheBankToHaveBeenInTheMode()
        {
            // Easy money in a dry engine: the bank never feels it, keeps holding, and never expanded, so
            // the shock runs its envelope.
            List<FactionState> states;
            WorldModel world = BankWorld(out states);
            FactionTuning t = world.Tuning;
            ShockEngine e = Dry(t);
            e.Attach(world);
            ShockActiveDoc a = Force(e, ShockKind.EasyMoney, states, world, t);
            Drive(e, world, states, t, 74, () => { world.SetTreasury("A", 1040); world.AccrueIncome(states); });
            ShockHistoryDoc h = e.History.Single(x => x.Id == a.Id);
            Assert.Equal("expired", h.Reason);
            Assert.False(a.Engaged);
        }

        // ---- dry purity ----

        [Fact]
        public void DryPurity_EconomicShocksFiringLeaveTheScenarioUnchanged()
        {
            var lines = new List<string>();
            Action<int, ShockEngine, WorldModel, List<FactionState>> onTick = (tick, engine, world, states) =>
            {
                if (tick == 1)
                {
                    world.Tuning.ShockWarmupDays = 0;
                    world.Tuning.ShockMinGapHours = 1;
                    world.Tuning.ShockMinNodes = 0;
                }
                if (tick == 6 || tick == 20)
                {
                    // Commodities both runs carry, laid just before each forced commodity shock: nickel
                    // consumed at three nodes and held mostly by a faction other than the dominant one,
                    // iron held mostly by the dominant one.
                    string dominant = ShockFacts.Build(states, world, world.Tuning, null).Dominant;
                    var nodes = world.Graph.Nodes.Values.OrderBy(n => n.Id, StringComparer.Ordinal).ToList();
                    string other = nodes.Select(n => n.OwnerFactionTag).First(tag => tag != null && tag != dominant);
                    foreach (SpatialNode n in nodes.Take(3)) { n.DemandHistory[Nickel] = 400; n.DemandHistory[Iron] = 400; }
                    nodes.First(n => n.OwnerFactionTag == other).Inventory[Nickel] = 900;
                    nodes.First(n => n.OwnerFactionTag == dominant).Inventory[Iron] = 900;
                }
                if (engine == null) return;
                ShockActiveDoc a;
                if (tick == 6) Assert.Null(engine.Force(ShockKind.CommodityBoom, null, 1.0, 6, states, world, world.Tuning, out a));
                if (tick == 90) Assert.Null(engine.Force(ShockKind.CreditCrunch, null, 1.0, 6, states, world, world.Tuning, out a));
                if (tick == 180) Assert.Null(engine.Force(ShockKind.EasyMoney, null, 1.0, 6, states, world, world.Tuning, out a));
                if (tick == 20) Assert.Null(engine.Force(ShockKind.CommodityGlut, null, 1.0, 6, states, world, world.Tuning, out a));
                if (tick == 6 || tick == 20 || tick == 90 || tick == 180)
                {
                    lines.AddRange(engine.LastLines);
                    Assert.Empty(engine.LastNotices);
                }
                Assert.True(world.Modifiers.IsIdentity);
                Assert.Equal(world.Tuning.CentralBankReserveRatio, world.EffectiveReserveRatio);
            };
            string without = ShockPurityHarness.Run(null, 288, 7, onTick);
            ShockEngine e = Dry(TestSupport.Tuning());
            string with = ShockPurityHarness.Run(e, 288, 7, (tick, engine, world, states) =>
            {
                onTick(tick, engine, world, states);
                if (tick != 6 && tick != 20 && tick != 90 && tick != 180) lines.AddRange(engine.LastLines);
            });
            foreach (string kind in new[] { "CommodityBoom", "CreditCrunch", "EasyMoney", "CommodityGlut" })
                Assert.Contains(lines, l => l.StartsWith("SHOCK_WOULD_FIRE", StringComparison.Ordinal) && l.Contains(" kind=" + kind + " "));
            Assert.Contains(lines, l => l.StartsWith("SHOCK_PROJECTED", StringComparison.Ordinal) && l.Contains("DemandFactor:item:" + Nickel));
            Assert.True(e.History.Count >= 4, "history=" + e.History.Count);
            Assert.All(e.History, h => Assert.True(h.Dry));
            Assert.Equal(without, with);
        }

        // ---- the rows ----

        [Fact]
        public void Definitions_TheEconomicRowsAreWorldWideAndInsideTheirBands()
        {
            var kinds = new[] { ShockKind.CommodityBoom, ShockKind.CommodityGlut, ShockKind.CreditCrunch, ShockKind.EasyMoney };
            foreach (ShockKind k in kinds)
            {
                ShockDefinition d = ShockDefinitions.Get(k);
                Assert.NotNull(d);
                Assert.Equal(ShockDomain.Economic, d.Domain);
                Assert.Equal(ShockRole.World, d.Role);
                Assert.Equal(ShockAxis.None, d.Axis);
                Assert.Equal(ShockEffectClass.Modifiers, d.EffectClass);
                ShockModifierSpec m = d.Modifiers.Single();
                Assert.Equal(k == ShockKind.CommodityBoom || k == ShockKind.CommodityGlut ? ShockChannel.DemandFactor : ShockChannel.BankReserve, m.Channel);
                Assert.Equal(ShockChannels.Clamp(m.Channel, m.PeakMin), m.PeakMin);
                Assert.Equal(ShockChannels.Clamp(m.Channel, m.PeakMax), m.PeakMax);
            }
            Assert.Equal("contract", ShockDefinitions.Get(ShockKind.CreditCrunch).EndsWhenBankLeaves);
            Assert.Equal("expand", ShockDefinitions.Get(ShockKind.EasyMoney).EndsWhenBankLeaves);
            Assert.Equal(72.0, ShockDefinitions.Get(ShockKind.CreditCrunch).Envelope.MaxHours);
            Assert.Null(ShockDefinitions.Get(ShockKind.CommodityBoom).EndsWhenBankLeaves);
        }

        [Fact]
        public void Force_AWorldWideKindTakesNoTarget()
        {
            List<FactionState> states;
            WorldModel world = BankWorld(out states);
            ShockActiveDoc a;
            Assert.Equal("kind CreditCrunch is world-wide and takes no target",
                         Dry(world.Tuning).Force(ShockKind.CreditCrunch, "A", null, null, states, world, world.Tuning, out a));
            Assert.Null(a);
        }

        // ---- persistence ----

        [Fact]
        public void LeanJson_AWorldShockHasNoSubjectsAndNoEngagedFlagUntilEngaged()
        {
            FactionTuning t = Tuning();
            List<FactionState> states;
            WorldModel world = CommodityWorld(out states, t);
            ShockEngine e = Dry(t);
            Force(e, ShockKind.CommodityBoom, states, world, t);
            string json = Newtonsoft.Json.JsonConvert.SerializeObject(e.ToDoc());
            Assert.DoesNotContain("\"Subjects\"", json);
            Assert.DoesNotContain("\"Engaged\"", json);
            Assert.DoesNotContain("\"TargetShift\"", json);
            Assert.Contains("\"ReferenceShift\"", json);
        }
    }
}
