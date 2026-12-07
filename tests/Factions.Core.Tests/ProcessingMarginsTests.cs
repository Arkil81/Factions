using System;
using System.Collections.Generic;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>FAC-620: processing margins, the NPC pricing policy, the cutthroat penalty and a
    /// miner's own rules for foreign deposits. Settlement through the resolver is pinned in
    /// <see cref="TradeSettlementTests"/>.</summary>
    public class ProcessingMarginsTests
    {
        private static FactionTuning T() { return TestSupport.Tuning(); }

        [Fact]
        public void IngotsPayForRefining_GoodsForAssembly_OreAndGasForNothing()
        {
            Assert.Equal(MarginStage.Refining, ProcessingMargins.StageOf(ItemKind.Ingot));
            Assert.Equal(MarginStage.Assembly, ProcessingMargins.StageOf(ItemKind.ProcessedGood));
            Assert.Equal(MarginStage.None, ProcessingMargins.StageOf(ItemKind.Ore));
            Assert.Equal(MarginStage.None, ProcessingMargins.StageOf(ItemKind.RareOre));
            Assert.Equal(MarginStage.None, ProcessingMargins.StageOf(ItemKind.Hydrogen));
            Assert.Equal(MarginStage.None, ProcessingMargins.StageOf(ItemKind.Oxygen));
        }

        [Fact]
        public void APlayerFaction_ChargesItsLeadersMargins_OrTheDefault()
        {
            FactionTuning t = T();
            var player = new FactionState { Tag = "P", IsPlayerFaction = true, RefiningMarginOverride = 0.6 };
            Assert.Equal(0.6, ProcessingMargins.MarginFor(player, MarginStage.Refining, t), 9);
            Assert.Equal(0.25, ProcessingMargins.MarginFor(player, MarginStage.Assembly, t), 9);
            Assert.Equal(0.0, ProcessingMargins.MarginFor(player, MarginStage.None, t), 9);
            // A policy margin on a player faction is never read.
            player.PolicyMargin = 0.9;
            Assert.Equal(0.25, ProcessingMargins.MarginFor(player, MarginStage.Assembly, t), 9);
        }

        [Fact]
        public void AnNpcFaction_ChargesItsPolicyMarginForBothStages_OrTheDefaultBeforeItsFirstReview()
        {
            FactionTuning t = T();
            var npc = new FactionState { Tag = "N" };
            Assert.Equal(0.25, ProcessingMargins.MarginFor(npc, MarginStage.Refining, t), 9);
            npc.PolicyMargin = 0.4;
            npc.RefiningMarginOverride = 0.9;   // a leader override is a player-faction setting
            Assert.Equal(0.4, ProcessingMargins.MarginFor(npc, MarginStage.Refining, t), 9);
            Assert.Equal(0.4, ProcessingMargins.MarginFor(npc, MarginStage.Assembly, t), 9);
        }

        [Fact]
        public void Apply_AddsTheMargin_AndNeverLowersAPrice()
        {
            Assert.Equal(125L, ProcessingMargins.Apply(100, 0.25));
            Assert.Equal(200L, ProcessingMargins.Apply(100, 1.0));
            Assert.Equal(100L, ProcessingMargins.Apply(100, 0));
            Assert.Equal(100L, ProcessingMargins.Apply(100, -0.5));
            Assert.Equal(0L, ProcessingMargins.Apply(0, 0.5));
        }

        [Theory]
        [InlineData(0.25, 0.0)]
        [InlineData(0.50, 0.0)]
        [InlineData(0.60, 0.0008)]
        [InlineData(0.75, 0.002)]
        [InlineData(1.00, 0.004)]
        public void TheCutthroatPenalty_StartsAtHalf_AndReaches0004AtFull(double margin, double expected)
        {
            Assert.Equal(expected, ProcessingMargins.CutthroatPenalty(margin, T()), 9);
        }

        [Fact]
        public void TheAnchor_IsTheDefault_MovedByAggressionAgainstMercantilism()
        {
            FactionTuning t = T();
            var merchant = new Personality { Traits = new Traits { Mercantilism = 1.0, Aggression = 0.0 } };
            var raider = new Personality { Traits = new Traits { Mercantilism = 0.0, Aggression = 1.0 } };
            Assert.Equal(0.10, ProcessingMargins.Anchor(merchant, t), 9);
            Assert.Equal(0.40, ProcessingMargins.Anchor(raider, t), 9);
        }

        private static WorldModel World()
        {
            WorldModel w = TestSupport.World();
            return w;
        }

        [Fact]
        public void TheFirstReview_SeedsThePolicyAtTheAnchor_AndSchedulesTheNextWithinTheJitter()
        {
            WorldModel w = World();
            FactionTuning t = w.Tuning;
            var st = new FactionState { Tag = "N" };
            var p = new Personality { Traits = new Traits { Mercantilism = 0.0, Aggression = 1.0 } };

            Assert.Null(ProcessingMargins.Review(st, p, w, t));
            Assert.Equal(0.40, st.PolicyMargin.Value, 9);
            double hours = (st.MarginReviewUtc - w.UtcNow).TotalHours;
            Assert.InRange(hours, 6.0, 10.0);
        }

        [Fact]
        public void AReview_RunsOnlyWhenDue_AndStaysInsideItsBounds()
        {
            WorldModel w = World();
            FactionTuning t = w.Tuning;
            var st = new FactionState { Tag = "N" };
            var p = new Personality { Traits = new Traits { Mercantilism = 0.5, Aggression = 0.5 } };
            ProcessingMargins.Review(st, p, w, t);
            w.SetTreasury("N", long.MaxValue / 4);
            st.ProcessedUnitsSoldSinceReview = 10;

            Assert.Null(ProcessingMargins.Review(st, p, w, t));   // not due yet

            w.UtcNow = st.MarginReviewUtc;
            string line = ProcessingMargins.Review(st, p, w, t);
            Assert.NotNull(line);
            Assert.StartsWith("MARGIN_POLICY N 25% -> ", line);
            // At the anchor, with money and sales: only the jitter moves it.
            Assert.InRange(st.PolicyMargin.Value, 0.25 - t.MarginPolicyStep - 1e-9, 0.25 + t.MarginPolicyStep + 1e-9);
            Assert.Equal(0, st.ProcessedUnitsSoldSinceReview);
            Assert.True(st.MarginReviewUtc > w.UtcNow);
        }

        [Fact]
        public void AReview_IsDeterministic_ForTheSameFactionAndTime()
        {
            double a = ReviewOnce("N", 1000, 5), b = ReviewOnce("N", 1000, 5);
            Assert.Equal(a, b, 12);
        }

        [Fact]
        public void BeingShortOfMoney_RaisesTheMargin_AndSellingNothing_LowersIt()
        {
            double withMoneyAndSales = ReviewOnce("N", long.MaxValue / 4, 5);
            double shortOfMoney = ReviewOnce("N", 0, 5);
            double unsold = ReviewOnce("N", long.MaxValue / 4, 0);
            FactionTuning t = T();
            Assert.Equal(withMoneyAndSales + t.MarginPolicyTrend, shortOfMoney, 9);
            Assert.Equal(withMoneyAndSales - t.MarginPolicyTrend, unsold, 9);
        }

        private static double ReviewOnce(string tag, long treasury, long sold)
        {
            WorldModel w = World();
            var st = new FactionState { Tag = tag, PolicyMargin = 0.25, MarginReviewUtc = w.UtcNow };
            var p = new Personality { Traits = new Traits { Mercantilism = 0.5, Aggression = 0.5 } };
            w.SetTreasury(tag, treasury);
            st.ProcessedUnitsSoldSinceReview = sold;
            ProcessingMargins.Review(st, p, w, w.Tuning);
            return st.PolicyMargin.Value;
        }

        [Fact]
        public void APlayerFaction_HasNoPolicy()
        {
            WorldModel w = World();
            var st = new FactionState { Tag = "P", IsPlayerFaction = true };
            Assert.Null(ProcessingMargins.Review(st, new Personality(), w, w.Tuning));
            Assert.False(st.PolicyMargin.HasValue);
        }

        [Fact]
        public void PolicyAndLeaderSettings_SurviveABrainRoundTrip_AndDefaultsAreOmitted()
        {
            var st = new FactionState
            {
                Tag = "P",
                RefiningMarginOverride = 0.6,
                AssemblyMarginOverride = 0.1,
                PolicyMargin = 0.33,
                MarginReviewUtc = new DateTime(2026, 12, 7, 10, 0, 0, DateTimeKind.Utc),
                ProcessedUnitsSoldSinceReview = 42,
                ForeignDepositsBanned = true,
                ForeignFeeToValueLimit = 0.8,
            };
            var graph = new SpatialGraph();
            string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "factions-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                var store = new FactionStore(dir);
                store.SaveBrain(FactionStore.ToBrainDoc(st, graph.OwnedBy("P"), FactionStore.DefaultLogCap));
                FactionState back = FactionStore.ApplyBrainDoc(store.LoadBrain("P"), new SpatialGraph());
                Assert.Equal(0.6, back.RefiningMarginOverride.Value, 9);
                Assert.Equal(0.1, back.AssemblyMarginOverride.Value, 9);
                Assert.Equal(0.33, back.PolicyMargin.Value, 9);
                Assert.Equal(st.MarginReviewUtc, back.MarginReviewUtc);
                Assert.Equal(DateTimeKind.Utc, back.MarginReviewUtc.Kind);
                Assert.Equal(42, back.ProcessedUnitsSoldSinceReview);
                Assert.True(back.ForeignDepositsBanned);
                Assert.Equal(0.8, back.ForeignFeeToValueLimit.Value, 9);
            }
            finally
            {
                try { System.IO.Directory.Delete(dir, true); } catch { }
            }

            BrainDoc plain = FactionStore.ToBrainDoc(new FactionState { Tag = "Q" }, graph.OwnedBy("Q"), FactionStore.DefaultLogCap);
            Assert.Null(plain.RefiningMarginOverride);
            Assert.Null(plain.AssemblyMarginOverride);
            Assert.Null(plain.PolicyMargin);
            Assert.Null(plain.MarginReviewUtc);
            Assert.Null(plain.ProcessedUnitsSoldSinceReview);
            Assert.Null(plain.ForeignDepositsBanned);
            Assert.Null(plain.ForeignFeeToValueLimit);
        }

        // ---- the miner's own rules for foreign deposits -----------------------------------------

        /// <summary>A scarcity at the miner's destination (MIN1) and at the owner's deposit (OWN1);
        /// 1.0 anywhere else.</summary>
        private sealed class OneScarcity : IPriceOracle
        {
            private readonly double _dest, _owner;
            public OneScarcity(double atDest, double atOwner = 1.0) { _dest = atDest; _owner = atOwner; }
            public double ScarcityMultiplier(string nodeId, string inventoryKey)
            {
                return nodeId == "MIN1" ? _dest : nodeId == "OWN1" ? _owner : 1.0;
            }
            public bool TryGetReferenceStock(string nodeId, string inventoryKey, out long reference) { reference = 0; return false; }
            public bool TryGetMeasuredTargetStock(string nodeId, string inventoryKey, out long target) { target = 0; return false; }
        }

        private static readonly Dictionary<string, double> IronOnly = new Dictionary<string, double> { { "Ore:Iron", 1.0 } };

        private static void Deposits(WorldModel w, out SpatialNode source, out SpatialNode dest)
        {
            source = w.Graph.Add(new Vec3(0, 0, 0), 0.5, "OWN1");
            source.OwnerFactionTag = "OWN";
            dest = w.Graph.Add(new Vec3(10, 0, 0), 0.5, "MIN1");
            dest.OwnerFactionTag = "MIN";
        }

        [Fact]
        public void FeeToValue_IsTheRateOverTheDestinationScarcity_WhenTheOwnerHasNoUseForTheOre()
        {
            WorldModel w = World();
            SpatialNode source, dest;
            Deposits(w, out source, out dest);
            w.PriceOracle = new OneScarcity(0.5);
            Assert.Equal(0.6, ForeignTripPolicy.FeeToValue(0.3, IronOnly, source, dest, w, w.Tuning), 9);
            w.PriceOracle = new OneScarcity(2.0);
            Assert.Equal(0.15, ForeignTripPolicy.FeeToValue(0.3, IronOnly, source, dest, w, w.Tuning), 9);
        }

        [Fact]
        public void AnNpcMiner_RefusesATripWhoseFeeIsWorthMoreThanTheOre_AndFliesOneThatIsNot()
        {
            WorldModel w = World();
            SpatialNode source, dest;
            Deposits(w, out source, out dest);
            var owner = new FactionState { Tag = "OWN" };   // neutral standing: rate about 0.33
            var miner = new FactionState { Tag = "MIN" };
            double ratio;

            w.PriceOracle = new OneScarcity(0.3);
            Assert.Equal("unprofitable", ForeignTripPolicy.Refusal(miner, owner, source, dest, IronOnly, w, w.Tuning, out ratio));
            Assert.True(ratio >= 1.0);

            w.PriceOracle = new OneScarcity(1.0);
            Assert.Null(ForeignTripPolicy.Refusal(miner, owner, source, dest, IronOnly, w, w.Tuning, out ratio));
        }

        [Fact]
        public void APlayerMiner_IsHeldOnlyByItsLeadersLimit_NotByTheNpcRule()
        {
            WorldModel w = World();
            SpatialNode source, dest;
            Deposits(w, out source, out dest);
            var owner = new FactionState { Tag = "OWN" };
            var player = new FactionState { Tag = "MIN", IsPlayerFaction = true };
            double ratio;
            w.PriceOracle = new OneScarcity(0.3);   // fee about 1.1 x value

            Assert.Null(ForeignTripPolicy.Refusal(player, owner, source, dest, IronOnly, w, w.Tuning, out ratio));
            player.ForeignFeeToValueLimit = 1.0;
            Assert.Equal("over_limit", ForeignTripPolicy.Refusal(player, owner, source, dest, IronOnly, w, w.Tuning, out ratio));
            player.ForeignFeeToValueLimit = 2.0;
            Assert.Null(ForeignTripPolicy.Refusal(player, owner, source, dest, IronOnly, w, w.Tuning, out ratio));
        }

        [Fact]
        public void TheBan_RefusesEveryForeignTrip_AndNoOwnOne()
        {
            WorldModel w = World();
            SpatialNode source, dest;
            Deposits(w, out source, out dest);
            var owner = new FactionState { Tag = "OWN" };
            var player = new FactionState { Tag = "MIN", IsPlayerFaction = true, ForeignDepositsBanned = true };
            double ratio;
            Assert.Equal("banned", ForeignTripPolicy.Refusal(player, owner, source, dest, IronOnly, w, w.Tuning, out ratio));
            Assert.Null(ForeignTripPolicy.Refusal(player, owner, dest, dest, IronOnly, w, w.Tuning, out ratio));
        }

        [Fact]
        public void IceForAStationShortOfFuel_IgnoresTheValueRules_ButNotTheBan()
        {
            WorldModel w = World();
            SpatialNode source, dest;
            Deposits(w, out source, out dest);
            var owner = new FactionState { Tag = "OWN" };
            var npc = new FactionState { Tag = "MIN" };
            var ice = new Dictionary<string, double> { { "Ore:Ice", 1.0 } };
            w.PriceOracle = new OneScarcity(0.1);
            double ratio;

            // No fuel reserve keys yet: ice is valued like any ore.
            Assert.Equal("unprofitable", ForeignTripPolicy.Refusal(npc, owner, source, dest, ice, w, w.Tuning, out ratio));

            w.SetFuelReserveKeys("MIN", new List<string> { "Gas:Hydrogen" });
            Assert.True(ForeignTripPolicy.IceForFuel(ice, dest, "MIN", w, w.Tuning));
            Assert.Null(ForeignTripPolicy.Refusal(npc, owner, source, dest, ice, w, w.Tuning, out ratio));

            npc.ForeignDepositsBanned = true;
            Assert.Equal("banned", ForeignTripPolicy.Refusal(npc, owner, source, dest, ice, w, w.Tuning, out ratio));

            // Stocked above the reserve target: the exemption ends.
            npc.ForeignDepositsBanned = false;
            dest.Inventory["Gas:Hydrogen"] = FuelReserve.TargetStock(dest, "Gas:Hydrogen", w.UtcNow, w.Tuning) + 1;
            Assert.False(ForeignTripPolicy.IceForFuel(ice, dest, "MIN", w, w.Tuning));
        }
    
        [Fact]
        public void AnOwnerShortOfTheOre_ChargesMore_SoTheFeeCanExceedTheOresValue()
        {
            WorldModel w = World();
            SpatialNode source, dest;
            Deposits(w, out source, out dest);
            w.PriceOracle = new OneScarcity(0.5, 3.0);
            Assert.Equal(1.8, ForeignTripPolicy.FeeToValue(0.3, IronOnly, source, dest, w, w.Tuning), 9);

            var owner = new FactionState { Tag = "OWN" };
            var miner = new FactionState { Tag = "MIN" };
            double ratio;
            Assert.Equal("unprofitable", ForeignTripPolicy.Refusal(miner, owner, source, dest, IronOnly, w, w.Tuning, out ratio));
            // The same ore, the owner long and the miner short: it flies.
            w.PriceOracle = new OneScarcity(2.0, 0.5);
            Assert.Null(ForeignTripPolicy.Refusal(miner, owner, source, dest, IronOnly, w, w.Tuning, out ratio));
        }

        [Fact]
        public void CostToValue_AddsTheTripsFuel_ToTheFee()
        {
            WorldModel w = World();
            SpatialNode source, dest;
            Deposits(w, out source, out dest);
            w.PriceOracle = new OneScarcity(1.0);
            long unit = ForeignTripPolicy.OreUnitPrice("Ore:Iron", w, w.Tuning);
            double liters = 1000;
            double litersPerUnit = w.ItemVolumes != null ? w.ItemVolumes.VolumeLitersPerUnit("Ore:Iron") : 0;
            double units = liters / (litersPerUnit > 0 ? litersPerUnit : 1.0);
            double value = units * unit;
            double fuel = value * 0.5;
            Assert.Equal(0.3 + 0.5, ForeignTripPolicy.CostToValue(0.3, IronOnly, liters, fuel, source, dest, w, w.Tuning), 6);
        }

        [Fact]
        public void TripRefusal_RefusesAnNpcTripWhoseFuelTipsItOver_AndNeverAPlayersOrIceForFuel()
        {
            WorldModel w = World();
            SpatialNode source, dest;
            Deposits(w, out source, out dest);
            w.PriceOracle = new OneScarcity(1.0);
            var owner = new FactionState { Tag = "OWN" };
            var npc = new FactionState { Tag = "MIN" };
            double liters = 1000;
            double rate = ForeignMining.FeeRate(owner, "MIN", w.Tuning);
            // Fee alone is `rate` of the value; fuel worth the rest of it tips the trip to 1.0.
            long unit = ForeignTripPolicy.OreUnitPrice("Ore:Iron", w, w.Tuning);
            double litersPerUnit = w.ItemVolumes != null ? w.ItemVolumes.VolumeLitersPerUnit("Ore:Iron") : 0;
            double loadValue = liters / (litersPerUnit > 0 ? litersPerUnit : 1.0) * unit;
            double ratio;

            Assert.Null(ForeignTripPolicy.TripRefusal(npc, owner, source, dest, IronOnly, liters, 0, w, w.Tuning, out ratio));
            Assert.Equal(rate, ratio, 6);
            Assert.Equal("unprofitable", ForeignTripPolicy.TripRefusal(npc, owner, source, dest, IronOnly, liters,
                loadValue * (1.0 - rate), w, w.Tuning, out ratio));

            var player = new FactionState { Tag = "MIN", IsPlayerFaction = true };
            Assert.Null(ForeignTripPolicy.TripRefusal(player, owner, source, dest, IronOnly, liters, loadValue * 10, w, w.Tuning, out ratio));

            var ice = new Dictionary<string, double> { { "Ore:Ice", 1.0 } };
            w.SetFuelReserveKeys("MIN", new List<string> { "Gas:Hydrogen" });
            Assert.Null(ForeignTripPolicy.TripRefusal(npc, owner, source, dest, ice, liters, 1e12, w, w.Tuning, out ratio));
        }

        // ---- hull time ---------------------------------------------------------------------------

        [Fact]
        public void MineYield_StartsAtTheFirstSample_ThenMovesByTheEmaWeight()
        {
            FactionTuning t = T();
            var st = new FactionState { Tag = "F" };
            MineYield.Record(st, 1000, 2.0, t);
            Assert.Equal(500, st.MineYieldPerHullHour, 9);
            MineYield.Record(st, 3000, 2.0, t);
            Assert.Equal(500 + t.MineYieldEmaWeight * (1500 - 500), st.MineYieldPerHullHour, 9);
            MineYield.Record(st, 0, 2.0, t);       // nothing delivered: no sample
            MineYield.Record(st, 1000, 0, t);      // start unknown: no sample
            Assert.Equal(500 + t.MineYieldEmaWeight * (1500 - 500), st.MineYieldPerHullHour, 9);
        }

        [Fact]
        public void TimeCredits_IsTheTripsHoursAtTheFactionsYield_AndNothingBeforeOneIsMeasured()
        {
            var st = new FactionState { Tag = "F" };
            Assert.Equal(0, MineYield.TimeCredits(st, 3.0), 9);
            st.MineYieldPerHullHour = 400;
            Assert.Equal(1200, MineYield.TimeCredits(st, 3.0), 9);
            FactionTuning t = T();
            Assert.Equal((1800 + t.TransitTimeMins(100) * 60) / 3600.0, MineYield.TripHours(1800, 100, t), 9);
        }

        [Fact]
        public void TripRefusal_CountsTheHullsTime()
        {
            WorldModel w = World();
            SpatialNode source, dest;
            Deposits(w, out source, out dest);
            w.PriceOracle = new OneScarcity(1.0);
            var owner = new FactionState { Tag = "OWN" };
            var npc = new FactionState { Tag = "MIN" };
            double liters = 1000, ratio;
            double rate = ForeignMining.FeeRate(owner, "MIN", w.Tuning);
            long unit = ForeignTripPolicy.OreUnitPrice("Ore:Iron", w, w.Tuning);
            double litersPerUnit = w.ItemVolumes != null ? w.ItemVolumes.VolumeLitersPerUnit("Ore:Iron") : 0;
            double loadValue = liters / (litersPerUnit > 0 ? litersPerUnit : 1.0) * unit;

            Assert.Null(ForeignTripPolicy.TripRefusal(npc, owner, source, dest, IronOnly, liters,
                loadValue * 0.1, w, w.Tuning, out ratio, loadValue * 0.1));
            Assert.Equal("unprofitable", ForeignTripPolicy.TripRefusal(npc, owner, source, dest, IronOnly, liters,
                loadValue * 0.1, w, w.Tuning, out ratio, loadValue * (0.9 - rate)));
            Assert.Equal(1.0, ratio, 6);
        }

        private static PendingFleetAction ArrivingMiner(WorldModel w, string dwellSite, DateTime started)
        {
            return new PendingFleetAction
            {
                Kind = ActionKind.Mine, ActorTag = "F", OriginNodeId = dwellSite, TargetNodeId = "Dest1",
                OriginPosKm = new Vec3(0, 0, 0), TargetPosKm = new Vec3(400, 0, 0),
                DepartedUtc = w.UtcNow.AddSeconds(-60), EstimatedArrivalUtc = w.UtcNow,
                CurrentStopKind = FleetStopKind.Service,
                Cargo = new Dictionary<string, long> { ["Ore:Iron"] = 100 },
                ReturnNodeId = dwellSite,
                MineTripStartedUtc = started,
                FleetId = "yield1",
                LastResolvedSegment = -1,
            };
        }

        [Fact]
        public void ADeliveryFromAnOwnDeposit_MeasuresTheHullHour_AndAForeignOneDoesNot()
        {
            WorldModel w = World();
            w.Graph.Add(new Vec3(0, 0, 0), 1.0, "Ore1").OwnerFactionTag = "F";
            w.Graph.Add(new Vec3(0, 50, 0), 1.0, "Other1").OwnerFactionTag = "OWN";
            w.Graph.Add(new Vec3(400, 0, 0), 1.0, "Dest1").OwnerFactionTag = "F";
            long unit = ForeignTripPolicy.OreUnitPrice("Ore:Iron", w, w.Tuning);

            var st = new FactionState { Tag = "F" };
            st.PendingFleets.Add(ArrivingMiner(w, "Other1", w.UtcNow.AddHours(-2)));
            PendingFleetResolver.ResolveArrivals(new List<FactionState> { st }, w, w.Tuning, new SeededRandom(1),
                new List<string>());
            Assert.Equal(0, st.MineYieldPerHullHour, 9);

            st = new FactionState { Tag = "F" };
            st.PendingFleets.Add(ArrivingMiner(w, "Ore1", default(DateTime)));
            PendingFleetResolver.ResolveArrivals(new List<FactionState> { st }, w, w.Tuning, new SeededRandom(1),
                new List<string>());
            Assert.Equal(0, st.MineYieldPerHullHour, 9);

            st = new FactionState { Tag = "F" };
            st.PendingFleets.Add(ArrivingMiner(w, "Ore1", w.UtcNow.AddHours(-2)));
            PendingFleetResolver.ResolveArrivals(new List<FactionState> { st }, w, w.Tuning, new SeededRandom(1),
                new List<string>());
            double expected = ItemCredits.For("Ore:Iron", 100, unit)
                              * w.PriceOracle.ScarcityMultiplier("Dest1", "Ore:Iron") / 2.0;
            Assert.True(expected > 0);
            Assert.Equal(expected, st.MineYieldPerHullHour, 3);
        }
    }
}
