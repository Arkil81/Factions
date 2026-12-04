using System;
using System.Collections.Generic;
using Factions.Core;
using Factions.Wire;
using Newtonsoft.Json;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>FAC-575 parts 4 and 5: whether a station's store may be named to a viewer, and the
    /// bounded record of what a faction's stores paid into its treasury.</summary>
    public class StoreSalesTests
    {
        private static readonly DateTime Noon = new DateTime(2026, 12, 2, 12, 0, 0, DateTimeKind.Utc);

        // ---- disclosure --------------------------------------------------------------------------

        [Fact]
        public void AStore_IsUnknownBelowIdentity_AndNamedFromIt()
        {
            // The pair: the same trading station, one tier apart. Below Identity the owner is not
            // known, so neither is whether the owner trades.
            Assert.Equal(StoreState.Unknown, StoreDisclosure.Of(IntelTier.Class, true, true));
            Assert.Equal(StoreState.Trades, StoreDisclosure.Of(IntelTier.Identity, true, true));
            Assert.Equal(StoreState.None, StoreDisclosure.Of(IntelTier.Identity, true, false));
            Assert.Equal(StoreState.Trades, StoreDisclosure.Of(IntelTier.Full, true, true));
        }

        [Fact]
        public void ANodeWithoutAStation_HasNoStoreToName()
        {
            Assert.Equal(StoreState.Unknown, StoreDisclosure.Of(IntelTier.Full, false, true));
        }

        [Fact]
        public void ListingCounts_FollowTheOfferedChannel()
        {
            Assert.True(StoreDisclosure.ShowsListingCounts(StoreState.Trades, own: true, hostile: false, live: false));
            Assert.True(StoreDisclosure.ShowsListingCounts(StoreState.Trades, own: false, hostile: false, live: true));
            // Out of contact: a count from memory is a number nobody measured.
            Assert.False(StoreDisclosure.ShowsListingCounts(StoreState.Trades, own: false, hostile: false, live: false));
            // An enemy is shown nothing, as on the market.
            Assert.False(StoreDisclosure.ShowsListingCounts(StoreState.Trades, own: false, hostile: true, live: true));
            Assert.False(StoreDisclosure.ShowsListingCounts(StoreState.None, own: true, hostile: false, live: true));
        }

        // ---- the sales ledger ---------------------------------------------------------------------

        [Fact]
        public void Record_SumsPerChannelPerDay()
        {
            var ledger = new SalesLedger();
            ledger.Record(Noon, SalesChannel.Hulls, 50000);
            ledger.Record(Noon.AddHours(1), SalesChannel.Hulls, 25000);
            ledger.Record(Noon, SalesChannel.Goods, 900);
            ledger.Record(Noon.AddDays(-3), SalesChannel.Bank, 4000);
            ledger.Record(Noon, SalesChannel.GoodsBought, 300);

            Assert.Equal(2, ledger.Days.Count);
            Assert.Equal(75000, ledger.Total(SalesChannel.Hulls, Noon, 1));
            Assert.Equal(900, ledger.Total(SalesChannel.Goods, Noon, 1));
            Assert.Equal(300, ledger.Total(SalesChannel.GoodsBought, Noon, 1));
            // Today alone leaves the bank purchase out; the week takes it in.
            Assert.Equal(0, ledger.Total(SalesChannel.Bank, Noon, 1));
            Assert.Equal(4000, ledger.Total(SalesChannel.Bank, Noon, 7));
        }

        [Fact]
        public void Record_IgnoresNothingPaid()
        {
            var ledger = new SalesLedger();
            ledger.Record(Noon, SalesChannel.Goods, 0);
            ledger.Record(Noon, SalesChannel.Goods, -5);
            Assert.True(ledger.IsEmpty);
        }

        [Fact]
        public void TheLedger_KeepsAtMostMaxDays_DroppingTheOldest()
        {
            var ledger = new SalesLedger();
            for (int d = 0; d < 40; d++) ledger.Record(Noon.AddDays(d), SalesChannel.Goods, 10);

            Assert.Equal(SalesLedger.MaxDays, ledger.Days.Count);
            Assert.Equal(SalesLedger.DayOf(Noon.AddDays(39)), ledger.Days[ledger.Days.Count - 1].Day);
            Assert.Equal(SalesLedger.DayOf(Noon.AddDays(40 - SalesLedger.MaxDays)), ledger.Days[0].Day);
            // A late record for a day the window has already dropped is not resurrected.
            ledger.Record(Noon, SalesChannel.Goods, 10);
            Assert.Equal(SalesLedger.MaxDays, ledger.Days.Count);
            Assert.Equal(SalesLedger.DayOf(Noon.AddDays(40 - SalesLedger.MaxDays)), ledger.Days[0].Day);
        }

        [Fact]
        public void A_LateRecordInsideTheWindow_LandsOnItsOwnDayInOrder()
        {
            var ledger = new SalesLedger();
            ledger.Record(Noon, SalesChannel.Goods, 10);
            ledger.Record(Noon.AddDays(-2), SalesChannel.Goods, 20);
            ledger.Record(Noon.AddDays(-1), SalesChannel.Goods, 30);

            Assert.Equal(3, ledger.Days.Count);
            Assert.True(ledger.Days[0].Day < ledger.Days[1].Day && ledger.Days[1].Day < ledger.Days[2].Day);
            Assert.Equal(60, ledger.Total(SalesChannel.Goods, Noon, 3));
        }

        // ---- persistence ----------------------------------------------------------------------------

        private static BrainDoc Save(FactionState st)
        {
            return FactionStore.ToBrainDoc(st, new SpatialGraph().OwnedBy(st.Tag), FactionStore.DefaultLogCap);
        }

        [Fact]
        public void TheLedger_RoundTripsEveryChannel()
        {
            var st = new FactionState { Tag = "ACME", IsPlayerFaction = true };
            st.Sales.Record(Noon, SalesChannel.Hulls, 1);
            st.Sales.Record(Noon, SalesChannel.Goods, 2);
            st.Sales.Record(Noon, SalesChannel.GoodsBought, 3);
            st.Sales.Record(Noon.AddDays(-1), SalesChannel.Bank, 4);

            FactionState back = FactionStore.ApplyBrainDoc(Save(st), new SpatialGraph(), null, null);

            Assert.Equal(2, back.Sales.Days.Count);
            Assert.Equal(1, back.Sales.Total(SalesChannel.Hulls, Noon, 1));
            Assert.Equal(2, back.Sales.Total(SalesChannel.Goods, Noon, 1));
            Assert.Equal(3, back.Sales.Total(SalesChannel.GoodsBought, Noon, 1));
            Assert.Equal(4, back.Sales.Total(SalesChannel.Bank, Noon, 2));
        }

        [Fact]
        public void AnEmptyLedger_IsOmittedFromTheSerializedBrain()
        {
            BrainDoc doc = Save(new FactionState { Tag = "ACME" });
            Assert.Null(doc.Sales);
            Assert.DoesNotContain("\"Sales\"", JsonConvert.SerializeObject(doc), StringComparison.Ordinal);
        }

        [Fact]
        public void ABrainWrittenBeforeTheLedger_LoadsWithAnEmptyOne()
        {
            var st = new FactionState { Tag = "ACME", IsPlayerFaction = true };
            string json = JsonConvert.SerializeObject(Save(st));
            Assert.DoesNotContain("\"Sales\"", json, StringComparison.Ordinal);

            BrainDoc doc = JsonConvert.DeserializeObject<BrainDoc>(json);
            FactionState back = FactionStore.ApplyBrainDoc(doc, new SpatialGraph(), null, null);
            Assert.True(back.Sales.IsEmpty);
        }

        [Fact]
        public void APersistedDay_OmitsItsZeroChannels()
        {
            var st = new FactionState { Tag = "ACME", IsPlayerFaction = true };
            st.Sales.Record(Noon, SalesChannel.Hulls, 7);
            string json = JsonConvert.SerializeObject(Save(st).Sales);
            Assert.Contains("\"H\":7", json, StringComparison.Ordinal);
            Assert.DoesNotContain("\"G\"", json, StringComparison.Ordinal);
            Assert.DoesNotContain("\"B\"", json, StringComparison.Ordinal);
        }
        // ---- the wire ---------------------------------------------------------------------------------

        [Fact]
        public void WireStoreState_MirrorsStoreStateByOrdinal()
        {
            foreach (StoreState st in Enum.GetValues(typeof(StoreState)))
                Assert.Equal(st.ToString(), ((WireStoreState)(byte)st).ToString());
            Assert.Equal(Enum.GetValues(typeof(StoreState)).Length, Enum.GetValues(typeof(WireStoreState)).Length);
        }

        [Fact]
        public void Wire_MapNodeCarriesTheStoreState()
        {
            // The node after the stored one reads its own id: a codec that wrote the byte and did not
            // read it would misread the second node, not the first.
            var trading = new WireMapNode { Id = "N1", Store = (byte)WireStoreState.Trades, Defence = (byte)WireDefenceBand.Light };
            var next = new WireMapNode { Id = "N2", DisplayName = "Broadmoor", Store = (byte)WireStoreState.None };
            List<WireMapNode> nodes;
            List<WireMapFaction> factions;
            Assert.True(FactionsWire.TryReadMapWorld(
                FactionsWire.WriteMapWorld(new List<WireMapNode> { trading, next }, null), out nodes, out factions));
            Assert.Equal((byte)WireStoreState.Trades, nodes[0].Store);
            Assert.Equal((byte)WireDefenceBand.Light, nodes[0].Defence);
            Assert.Equal("N2", nodes[1].Id);
            Assert.Equal("Broadmoor", nodes[1].DisplayName);
            Assert.Equal((byte)WireStoreState.None, nodes[1].Store);
        }

        [Fact]
        public void Wire_NodeDetailCarriesTheStoreAndMaskAboveTheOwnershipSeam()
        {
            // Not owned: the fields must survive the early return the writer takes at the seam.
            var foreign = new WireNodeDetail
            {
                Exists = true, Id = "N1", DisplayName = "Broadmoor", CapabilityMask = 0x0205,
                Store = (byte)WireStoreState.Trades, StoreOffers = 12, StoreOrders = 7, StoreHulls = 3,
                ZoneUntilUtcTicks = 42L,
            };
            WireNodeDetail read;
            Assert.True(FactionsWire.TryReadNodeDetailSnapshot(FactionsWire.WriteNodeDetailSnapshot(foreign), out read));
            Assert.False(read.Owned);
            Assert.Equal((ushort)0x0205, read.CapabilityMask);
            Assert.Equal((byte)WireStoreState.Trades, read.Store);
            Assert.Equal(12, read.StoreOffers);
            Assert.Equal(7, read.StoreOrders);
            Assert.Equal(3, read.StoreHulls);
            Assert.Equal(42L, read.ZoneUntilUtcTicks);

            // Owned, with the withheld sentinel: the owned block after the new fields still lines up.
            var owned = new WireNodeDetail
            {
                Exists = true, Id = "N2", Owned = true, Store = (byte)WireStoreState.None,
                StoreOffers = -1, StoreOrders = -1, StoreHulls = -1, HasStore = true, ShipyardPaused = true,
            };
            Assert.True(FactionsWire.TryReadNodeDetailSnapshot(FactionsWire.WriteNodeDetailSnapshot(owned), out read));
            Assert.True(read.Owned);
            Assert.Equal((byte)WireStoreState.None, read.Store);
            Assert.Equal(-1, read.StoreOffers);
            Assert.Equal(-1, read.StoreOrders);
            Assert.Equal(-1, read.StoreHulls);
            Assert.True(read.HasStore);
            Assert.True(read.ShipyardPaused);
        }

        [Fact]
        public void Wire_ShelfSnapshotCarriesPricesAndTheSalesLedger()
        {
            var lines = new List<WireShelfLine>
            {
                new WireShelfLine { Id = "SH-001", PrefabId = "Clipper", TargetCount = 2, UnitPrice = 125000, Role = "Trade" },
                new WireShelfLine { Id = "SH-002", PrefabId = "Tanto", UnitPrice = 0 },
            };
            var census = new List<WireShelfCensusRow>
            {
                new WireShelfCensusRow { PrefabId = "Clipper", OnSale = 2, UnitPrice = 125000 },
                new WireShelfCensusRow { PrefabId = "Smidr", OnSale = 1, Unlined = true, UnitPrice = 9 },
            };
            var sales = new List<WireSalesDay>
            {
                new WireSalesDay { Day = 739000, Hulls = 250000, Goods = 1200, GoodsBought = 300, Bank = 4000 },
                new WireSalesDay { Day = 739001, Goods = 5 },
            };

            string tag;
            int cap, today;
            bool off;
            List<WireShelfLine> readLines;
            List<WireShelfCensusRow> readCensus;
            List<WireSalesDay> readSales;
            Assert.True(FactionsWire.TryReadPlayerShelfSnapshot(
                FactionsWire.WritePlayerShelfSnapshot("EXP", 32, false, lines, census, 739001, sales),
                out tag, out cap, out off, out readLines, out readCensus, out today, out readSales));

            Assert.Equal(125000, readLines[0].UnitPrice);
            Assert.Equal("Trade", readLines[0].Role);
            Assert.Equal("SH-002", readLines[1].Id);
            Assert.Equal(0, readLines[1].UnitPrice);
            Assert.Equal(125000, readCensus[0].UnitPrice);
            Assert.True(readCensus[1].Unlined);
            Assert.Equal(9, readCensus[1].UnitPrice);
            Assert.Equal(739001, today);
            Assert.Equal(2, readSales.Count);
            Assert.Equal(739000, readSales[0].Day);
            Assert.Equal(250000, readSales[0].Hulls);
            Assert.Equal(1200, readSales[0].Goods);
            Assert.Equal(300, readSales[0].GoodsBought);
            Assert.Equal(4000, readSales[0].Bank);
            Assert.Equal(5, readSales[1].Goods);

            // The six-argument writer is the same message with an empty ledger.
            Assert.True(FactionsWire.TryReadPlayerShelfSnapshot(
                FactionsWire.WritePlayerShelfSnapshot("EXP", 32, false, lines, census),
                out tag, out cap, out off, out readLines, out readCensus, out today, out readSales));
            Assert.Empty(readSales);
            Assert.Equal(0, today);
        }

        [Fact]
        public void Wire_ShelfSnapshotRefusesAnOversizedLedger()
        {
            byte[] data = FactionsWire.WritePlayerShelfSnapshot("EXP", 32, false, null, null, 1,
                new List<WireSalesDay>(new WireSalesDay[FactionsWire.MaxSalesDaysPerMessage + 5]));
            string tag;
            int cap, today;
            bool off;
            List<WireShelfLine> readLines;
            List<WireShelfCensusRow> readCensus;
            List<WireSalesDay> readSales;
            // The writer clamps, so what it sent is still readable, at the cap.
            Assert.True(FactionsWire.TryReadPlayerShelfSnapshot(
                data, out tag, out cap, out off, out readLines, out readCensus, out today, out readSales));
            Assert.Equal(FactionsWire.MaxSalesDaysPerMessage, readSales.Count);
        }

        // ---- The client's wording of it (NodeLabels is source-included) ----------------------

        [Fact]
        public void A_foreign_stations_capabilities_are_listed_most_significant_first()
        {
            // Refinery | Shipyard: the yard leads, as on the marker.
            Assert.Equal("Shipyard, Refinery", FactionsUI.NodeLabels.CapabilityList((ushort)(1 | 4)));
            Assert.Null(FactionsUI.NodeLabels.CapabilityList(0));
        }

        [Fact]
        public void The_store_summary_says_why_counts_are_withheld()
        {
            byte trades = (byte)WireStoreState.Trades;
            Assert.Equal("sells 3 goods, buys 1, 1 hull",
                FactionsUI.NodeLabels.StoreSummary(trades, (byte)WireRelation.Neutral, 3, 1, 1));
            Assert.Contains("hostile", FactionsUI.NodeLabels.StoreSummary(trades, (byte)WireRelation.Enemy, -1, -1, -1));
            Assert.Contains("sensor", FactionsUI.NodeLabels.StoreSummary(trades, (byte)WireRelation.Neutral, -1, -1, -1));
            Assert.Contains("does not trade",
                FactionsUI.NodeLabels.StoreSummary((byte)WireStoreState.None, (byte)WireRelation.Neutral, -1, -1, -1));
            Assert.Null(FactionsUI.NodeLabels.StoreSummary((byte)WireStoreState.Unknown, 0, -1, -1, -1));
            Assert.Null(FactionsUI.NodeLabels.StoreShort((byte)WireStoreState.Unknown));
        }

        [Fact]
        public void The_legend_names_the_store_mark_the_renderer_draws()
        {
            Assert.StartsWith(FactionsUI.Map.MapLegend.StoreMark, FactionsUI.Map.MapLegend.StoreNote);
        }
    }
}
