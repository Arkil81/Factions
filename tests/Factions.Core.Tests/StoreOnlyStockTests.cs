using System;
using System.Collections.Generic;
using System.IO;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>Kelp Crisp minted at every founded station for players to buy (operator,
    /// 2026-11-29: "Crisps are for players, not workers").</summary>
    public class StoreOnlyStockTests
    {
        private const string Kelp = StoreOnlyStock.KelpCrispKey;
        private static readonly DateTime T0 = new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc);

        private static SpatialNode Station(string id = "N1")
        {
            return new SpatialNode { Id = id, OwnerFactionTag = "ACME", StableStationId = 42 };
        }

        private static FactionTuning Tuning() { return new FactionTuning(); }

        [Fact]
        public void TheDefaults_AreTenAnHour_AndADayOfShelf()
        {
            var t = Tuning();
            Assert.Equal(10.0, t.KelpCrispPerHour);
            Assert.Equal(240, t.KelpCrispShelfCap);
        }

        // The first pass only stamps, so a load or a new founding mints nothing for time it was not
        // standing; after that ten an hour, in whole units, the fraction carried.
        [Fact]
        public void AStation_MintsTenAnHour_AfterAFirstPassThatOnlyStamps()
        {
            var n = Station(); var t = Tuning();
            Assert.Equal(0, StoreOnlyStock.Mint(n, t, T0));
            Assert.Equal(T0, n.StoreOnlyStockAtUtc);

            Assert.Equal(1, StoreOnlyStock.Mint(n, t, T0.AddMinutes(9)));    // 1.5 owed: 1 minted
            Assert.Equal(1, StoreOnlyStock.Mint(n, t, T0.AddMinutes(12)));   // the carried half + 0.5
            Assert.Equal(T0.AddMinutes(12), n.StoreOnlyStockAtUtc);
            for (int m = 15; m <= 60; m += 3) StoreOnlyStock.Mint(n, t, T0.AddMinutes(m));
            Assert.Equal(10, StoreOnlyStock.Held(n, Kelp));
        }

        // A pass charges at most an hour, so a server that was down mints no backlog.
        [Fact]
        public void ALongGap_MintsAtMostAnHour()
        {
            var n = Station(); var t = Tuning();
            StoreOnlyStock.Mint(n, t, T0);
            Assert.Equal(10, StoreOnlyStock.Mint(n, t, T0.AddHours(30)));
        }

        [Fact]
        public void AFullShelf_StopsTheMint_AndASaleRestartsItWithoutABacklog()
        {
            var n = Station(); var t = Tuning();
            n.StoreOnlyStock[Kelp] = 238;
            StoreOnlyStock.Mint(n, t, T0);
            Assert.Equal(2, StoreOnlyStock.Mint(n, t, T0.AddHours(1)));
            Assert.Equal(240, StoreOnlyStock.Held(n, Kelp));
            Assert.Equal(0, StoreOnlyStock.Mint(n, t, T0.AddHours(5)));

            Assert.Equal(0, StoreOnlyStock.TakeSold(n, Kelp, 100));
            Assert.Equal(0, StoreOnlyStock.Mint(n, t, T0.AddHours(5).AddSeconds(1)));  // clock stamped at full
            Assert.Equal(10, StoreOnlyStock.Mint(n, t, T0.AddHours(6)));
        }

        [Fact]
        public void OnlyAFoundedOwnedStation_Mints_AndARateOfZeroTurnsItOff()
        {
            var t = Tuning();
            var unfounded = new SpatialNode { Id = "N2", OwnerFactionTag = "ACME" };
            var unowned = new SpatialNode { Id = "N3", StableStationId = 7 };
            var station = Station();
            var nodes = new[] { unfounded, unowned, station };
            StoreOnlyStock.MintAll(nodes, t, T0);
            Assert.Equal(10, StoreOnlyStock.MintAll(nodes, t, T0.AddHours(1)));
            Assert.Equal(10, StoreOnlyStock.Held(station, Kelp));

            t.KelpCrispPerHour = 0;
            Assert.Equal(0, StoreOnlyStock.MintAll(nodes, t, T0.AddHours(2)));
        }

        // The whole point of the separate stock: the economy's own dictionary never sees a crisp, so
        // nothing that walks it (hauling, demand netting, wealth, worker food) can.
        [Fact]
        public void TheMint_NeverTouchesTheEconomysStock()
        {
            var n = Station(); var t = Tuning();
            StoreOnlyStock.Mint(n, t, T0);
            StoreOnlyStock.Mint(n, t, T0.AddHours(1));
            Assert.False(n.Inventory.ContainsKey(Kelp));
            Assert.Empty(n.Inventory);
        }

        [Fact]
        public void ASale_DrawsTheShelfFirst_AndReturnsWhatTheEconomysStockMustCover()
        {
            var n = Station();
            n.StoreOnlyStock[Kelp] = 5;
            Assert.Equal(3, StoreOnlyStock.TakeSold(n, Kelp, 8));
            Assert.False(n.StoreOnlyStock.ContainsKey(Kelp));
            Assert.Equal(4, StoreOnlyStock.TakeSold(n, Kelp, 4));
            Assert.Equal(6, StoreOnlyStock.TakeSold(n, "Comp:SteelPlate", 6));
        }

        // ---- the store row ------------------------------------------------------------------

        private sealed class Prices : IItemPriceCatalogue
        {
            public readonly Dictionary<string, long> Map = new Dictionary<string, long>(StringComparer.Ordinal);
            public long BasePrice(string k) { long v; return Map.TryGetValue(k ?? "", out v) ? v : 0; }
        }

        private sealed class Policy : IStationListingPolicy
        {
            public readonly HashSet<string> Blocked = new HashSet<string>(StringComparer.Ordinal);
            public long Cap = 1000000;
            public bool CanList(string k) { return !Blocked.Contains(k); }
            public long ListingCap(string k) { return Cap; }
        }

        private sealed class Oracle : IPriceOracle
        {
            public double ScarcityMultiplier(string nodeId, string k) { return 2.0; }
            public bool TryGetReferenceStock(string nodeId, string k, out long r) { r = 0; return false; }
            public bool TryGetMeasuredTargetStock(string nodeId, string k, out long t) { t = 0; return false; }
        }

        private static List<StationListing> Rows(SpatialNode n, Prices p, Policy pol)
        {
            var into = new List<StationListing>();
            int a, b, c, d;
            StationListings.Build(n, null, new Oracle(), p, new DemandRegister(), pol, T0, into,
                out a, StationListings.Uncapped, true, false, out b, out c, out d);
            return into;
        }

        // The shelf sells at its base price: the oracle's scarcity (2x here) prices what the economy
        // needs, and nothing in the economy needs a crisp.
        [Fact]
        public void TheShelf_IsOfferedAtItsBasePrice()
        {
            var n = Station(); var p = new Prices(); var pol = new Policy();
            p.Map[Kelp] = 300;
            n.StoreOnlyStock[Kelp] = 12;

            List<StationListing> rows = Rows(n, p, pol);
            StationListing row = Assert.Single(rows);
            Assert.Equal(Kelp, row.InvKey);
            Assert.Equal(StationListingSide.Offer, row.Side);
            Assert.Equal(12, row.Quantity);
            Assert.Equal(300, row.UnitPrice);
        }

        // One key, one row: crisps a player sold the station join the shelf's row rather than list
        // twice, and the cap and the listing policy still bind.
        [Fact]
        public void ShelfAndStockOfOneKey_ShareOneRow_AndThePolicyStillBinds()
        {
            var n = Station(); var p = new Prices(); var pol = new Policy();
            p.Map[Kelp] = 300;
            n.StoreOnlyStock[Kelp] = 12;
            n.Inventory[Kelp] = 5;

            StationListing row = Assert.Single(Rows(n, p, pol));
            Assert.Equal(17, row.Quantity);

            pol.Cap = 10;
            Assert.Equal(10, Assert.Single(Rows(n, p, pol)).Quantity);

            pol.Blocked.Add(Kelp);
            Assert.Empty(Rows(n, p, pol));
        }

        [Fact]
        public void AShelfWithNoPrice_ListsNothing()
        {
            var n = Station(); var p = new Prices(); var pol = new Policy();
            n.StoreOnlyStock[Kelp] = 12;
            Assert.Empty(Rows(n, p, pol));
        }

        // ---- persistence --------------------------------------------------------------------

        [Fact]
        public void TheShelf_RoundTripsThroughTheBrainFile_AndAnEmptyShelfWritesNothing()
        {
            var graph = new SpatialGraph();
            SpatialNode a = graph.Add(new Vec3(1, 2, 3), 0.5, "N1");
            a.OwnerFactionTag = "EXP";
            a.StoreOnlyStock[Kelp] = 37;
            a.StoreOnlyStockAtUtc = T0;
            SpatialNode b = graph.Add(new Vec3(4, 5, 6), 0.5, "N2");
            b.OwnerFactionTag = "EXP";

            var st = new FactionState { Tag = "EXP", FactionId = 7, PersonalityId = "settler", RngSeed = 1 };
            string dir = Path.Combine(Path.GetTempPath(), "factions-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                var store = new FactionStore(dir);
                store.SaveBrain(FactionStore.ToBrainDoc(st, graph.OwnedBy("EXP"), FactionStore.DefaultLogCap));
                string json = File.ReadAllText(Directory.GetFiles(dir, "EXP*.json", SearchOption.AllDirectories)[0]);
                Assert.Equal(1, Count(json, "\"StoreOnlyStock\""));

                var reloaded = new SpatialGraph();
                FactionStore.ApplyBrainDoc(store.LoadBrain("EXP"), reloaded);
                Assert.Equal(37, StoreOnlyStock.Held(reloaded.Nodes["N1"], Kelp));
                Assert.Equal(default(DateTime), reloaded.Nodes["N1"].StoreOnlyStockAtUtc);
                Assert.Empty(reloaded.Nodes["N2"].StoreOnlyStock);
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        private static int Count(string s, string needle)
        {
            int c = 0;
            for (int i = s.IndexOf(needle, StringComparison.Ordinal); i >= 0; i = s.IndexOf(needle, i + needle.Length, StringComparison.Ordinal)) c++;
            return c;
        }
    }
}
