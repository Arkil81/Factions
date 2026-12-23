using System.Collections.Generic;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>What a node will hand out and what it will take in at a Services Terminal
    /// (FAC-283). The host half is SE entity work with no offline harness, so these two rules are
    /// the part that can be pinned: a listing is never withdrawn from under itself, and a cargo key
    /// the node's economy cannot consume refuses the send by name rather than becoming dead
    /// stock.</summary>
    public class ShipAssetRulesTests
    {
        private static Dictionary<string, int> Ships(params object[] pairs)
        {
            var d = new Dictionary<string, int>();
            for (int i = 0; i + 1 < pairs.Length; i += 2)
                d[(string)pairs[i]] = System.Convert.ToInt32(pairs[i + 1]);
            return d;
        }

        private static List<KeyValuePair<string, long>> Census(params object[] pairs)
        {
            var list = new List<KeyValuePair<string, long>>();
            for (int i = 0; i + 1 < pairs.Length; i += 2)
                list.Add(new KeyValuePair<string, long>((string)pairs[i], System.Convert.ToInt64(pairs[i + 1])));
            return list;
        }

        // ---- withdrawable ------------------------------------------------------------------------

        [Fact]
        public void WithdrawableCount_IsStockLessListed_FlooredAtZero()
        {
            Assert.Equal(2, ShipAssetRules.WithdrawableCount(5, 3));
            Assert.Equal(5, ShipAssetRules.WithdrawableCount(5, 0));
            Assert.Equal(0, ShipAssetRules.WithdrawableCount(3, 3));
            Assert.Equal(0, ShipAssetRules.WithdrawableCount(1, 4));
            Assert.Equal(0, ShipAssetRules.WithdrawableCount(0, 0));
            // A negative listing is not a credit toward withdrawal.
            Assert.Equal(2, ShipAssetRules.WithdrawableCount(2, -3));
        }

        [Fact]
        public void WithdrawableAt_DeductsTheListing()
        {
            List<ShipAssetOffer> offers = ShipAssetRules.WithdrawableAt(
                Ships("Hauler", 4, "Escort", 1), Ships("Hauler", 3));

            Assert.Equal(2, offers.Count);
            Assert.Contains(offers, o => o.PrefabId == "Hauler" && o.Count == 1);
            Assert.Contains(offers, o => o.PrefabId == "Escort" && o.Count == 1);
        }

        [Fact]
        public void WithdrawableAt_ANodeWithOnlyListedCopies_YieldsNoRow()
        {
            List<ShipAssetOffer> offers = ShipAssetRules.WithdrawableAt(
                Ships("Hauler", 2), Ships("Hauler", 2));

            Assert.Empty(offers);
        }

        [Fact]
        public void WithdrawableAt_SkipsTheFreeBuildKey()
        {
            List<ShipAssetOffer> offers = ShipAssetRules.WithdrawableAt(
                Ships("", 3, "Hauler", 1), null);

            Assert.Single(offers);
            Assert.Equal("Hauler", offers[0].PrefabId);
        }

        [Fact]
        public void WithdrawableAt_EmptyOrNullStock_YieldsNothing()
        {
            Assert.Empty(ShipAssetRules.WithdrawableAt(null, null));
            Assert.Empty(ShipAssetRules.WithdrawableAt(Ships(), Ships("Hauler", 1)));
            Assert.Empty(ShipAssetRules.WithdrawableAt(Ships("Hauler", 0), null));
        }

        // ---- cargo filter ------------------------------------------------------------------------

        [Fact]
        public void FilterCargo_CreditsTheThreeAcceptedPrefixes()
        {
            var accepted = new Dictionary<string, long>();
            var refused = new List<string>();
            bool ok = ShipAssetRules.FilterCargo(
                Census("Ore:Iron", 500, "Ingot:Silicon", 40, "Comp:SteelPlate", 12),
                accepted, refused);

            Assert.True(ok);
            Assert.Empty(refused);
            Assert.Equal(3, accepted.Count);
            Assert.Equal(500L, accepted["Ore:Iron"]);
            Assert.Equal(40L, accepted["Ingot:Silicon"]);
            Assert.Equal(12L, accepted["Comp:SteelPlate"]);
        }

        [Fact]
        public void FilterCargo_SumsRepeatedKeysAcrossInventories()
        {
            var accepted = new Dictionary<string, long>();
            var refused = new List<string>();
            bool ok = ShipAssetRules.FilterCargo(
                Census("Ore:Iron", 100, "Ore:Iron", 250), accepted, refused);

            Assert.True(ok);
            Assert.Equal(350L, accepted["Ore:Iron"]);
        }

        [Fact]
        public void FilterCargo_SkipsGasWithoutRefusing()
        {
            var accepted = new Dictionary<string, long>();
            var refused = new List<string>();
            bool ok = ShipAssetRules.FilterCargo(
                Census("Gas:Hydrogen", 8000, "Ore:Iron", 10), accepted, refused);

            Assert.True(ok);
            Assert.Empty(refused);
            Assert.Single(accepted);
            Assert.Equal(10L, accepted["Ore:Iron"]);
        }

        [Fact]
        public void FilterCargo_RefusesABareSubtypeKey_NamingIt()
        {
            var accepted = new Dictionary<string, long>();
            var refused = new List<string>();
            // What InventoryKeyMapper emits for ammunition and bottles: no family prefix at all.
            bool ok = ShipAssetRules.FilterCargo(
                Census("NATO_25x184mm", 200, "HydrogenBottle", 1, "Ore:Iron", 10),
                accepted, refused);

            Assert.False(ok);
            Assert.Equal(2, refused.Count);
            Assert.Contains("NATO_25x184mm", refused);
            Assert.Contains("HydrogenBottle", refused);
        }

        /// <summary>FAC-732: cores fitted in a battery frame, or spare in the hold, go to the node.</summary>
        [Fact]
        public void FilterCargo_CreditsPowerCores_AndStillRefusesABottleBesideThem()
        {
            var accepted = new Dictionary<string, long>();
            var refused = new List<string>();
            // The host's key for the item: the bare subtype, as for any gas container.
            string core = InventoryKeyMapper.FromTypeIdAndSubtype(
                "MyObjectBuilder_OxygenContainerObject", "PowerCoreModule");

            Assert.True(ShipAssetRules.FilterCargo(Census(core, 4, core, 1, "Ore:Iron", 10), accepted, refused));
            Assert.Empty(refused);
            Assert.Equal(5L, accepted["PowerCoreModule"]);
            Assert.Equal(10L, accepted["Ore:Iron"]);

            Assert.False(ShipAssetRules.FilterCargo(
                Census(core, 4, "HydrogenBottle", 1), new Dictionary<string, long>(), refused));
            Assert.Equal(new[] { "HydrogenBottle" }, refused);
        }

        [Fact]
        public void IsPowerCoreKey_NamesTheCoreOnly()
        {
            Assert.True(ShipAssetRules.IsPowerCoreKey("PowerCoreModule"));
            Assert.False(ShipAssetRules.IsPowerCoreKey("Comp:PowerCell"));
            Assert.False(ShipAssetRules.IsPowerCoreKey("OxygenBottle"));
            Assert.False(ShipAssetRules.IsPowerCoreKey(null));
        }

        [Fact]
        public void FilterCargo_RefusedKeysAreDeduplicatedAndOrdered()
        {
            var refused = new List<string>();
            ShipAssetRules.FilterCargo(
                Census("Zzz", 1, "AAA", 2, "Zzz", 3), null, refused);

            Assert.Equal(new[] { "AAA", "Zzz" }, refused);
        }

        [Fact]
        public void FilterCargo_EmptyCensus_IsAccepted()
        {
            var accepted = new Dictionary<string, long>();
            var refused = new List<string>();
            Assert.True(ShipAssetRules.FilterCargo(Census(), accepted, refused));
            Assert.True(ShipAssetRules.FilterCargo(null, accepted, refused));
            Assert.Empty(accepted);
            Assert.Empty(refused);
        }

        [Fact]
        public void IsAcceptedCargoKey_MatchesOnThePrefixNotTheSubtype()
        {
            Assert.True(ShipAssetRules.IsAcceptedCargoKey("Ore:Stone"));
            Assert.True(ShipAssetRules.IsAcceptedCargoKey("Ingot:Stone"));
            Assert.True(ShipAssetRules.IsAcceptedCargoKey("Comp:Construction"));
            Assert.False(ShipAssetRules.IsAcceptedCargoKey("Stone"));
            Assert.False(ShipAssetRules.IsAcceptedCargoKey("Gas:Oxygen"));
            Assert.False(ShipAssetRules.IsAcceptedCargoKey(""));
            Assert.False(ShipAssetRules.IsAcceptedCargoKey(null));
        }

        /// <summary>FAC-574 (audit SVC-8): a withdrawal past the world's GridStorageMaxDistance is
        /// refused before the one-way conversion, not after Deploy turns the stored grid away.</summary>
        [Fact]
        public void Storage_reach_follows_the_world_setting_and_zero_is_unlimited()
        {
            Assert.True(ShipAssetRules.WithinStorageReach(9000000.0, 0.0));
            Assert.True(ShipAssetRules.WithinStorageReach(50000.0, 50000.0));
            Assert.False(ShipAssetRules.WithinStorageReach(50000.5, 50000.0));
            Assert.True(ShipAssetRules.WithinStorageReach(150.0, 50000.0));
        }

        /// <summary>The world defaults (MyObjectBuilder_SessionSettings).</summary>
        private static ShipAssetRules.RetrievalSettings VanillaRetrieval()
        {
            return new ShipAssetRules.RetrievalSettings
            {
                MinMinutes = 2f, MinutesPerPcu = 0.0005f, MinutesPerKm = 0.004f,
                TimeMultiplier = 1f, MaxMinutes = 30f, ExpediteCostPerSecond = 1000f,
            };
        }

        [Fact]
        public void Retrieval_countdown_follows_vanillas_formula()
        {
            // (2 + 0.0005*10000 + 0.004*250) * 1 = 8 min
            Assert.Equal(480L, ShipAssetRules.RetrievalSeconds(VanillaRetrieval(), 10000, 250.0));
            Assert.Equal(480000L, ShipAssetRules.ExpediteCredits(VanillaRetrieval(), 480));
        }

        [Fact]
        public void Retrieval_countdown_is_capped_and_a_zero_multiplier_is_instant()
        {
            Assert.Equal(1800L, ShipAssetRules.RetrievalSeconds(VanillaRetrieval(), 1000000, 0.0));
            ShipAssetRules.RetrievalSettings instant = VanillaRetrieval();
            instant.TimeMultiplier = 0f;
            Assert.Equal(0L, ShipAssetRules.RetrievalSeconds(instant, 10000, 250.0));
            Assert.Equal(0L, ShipAssetRules.ExpediteCredits(instant, 0));
        }

        [Fact]
        public void A_grid_stored_at_this_station_has_no_countdown()
        {
            // Without the same-station rule this hull would wait (2 + 0.0005*10000) * 1 = 7 min.
            Assert.Equal(420L, ShipAssetRules.RetrievalSeconds(VanillaRetrieval(), 10000, 0.0, storedHere: false));
            Assert.Equal(0L, ShipAssetRules.RetrievalSeconds(VanillaRetrieval(), 10000, 0.0, storedHere: true));
        }

        [Fact]
        public void Stored_at_station_is_within_the_tolerance_outside_its_grids()
        {
            Assert.True(ShipAssetRules.IsStoredAtStation(0.0));
            Assert.True(ShipAssetRules.IsStoredAtStation(ShipAssetRules.SameStationToleranceM));
            Assert.False(ShipAssetRules.IsStoredAtStation(ShipAssetRules.SameStationToleranceM + 1.0));
            Assert.False(ShipAssetRules.IsStoredAtStation(12000.0));
            // A distance that could not be measured is not a station match.
            Assert.False(ShipAssetRules.IsStoredAtStation(-1.0));
            Assert.False(ShipAssetRules.IsStoredAtStation(double.NaN));
        }
    }
}
