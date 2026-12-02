using System;
using System.Collections.Generic;
using Factions.Core;
using Xunit;
using static Factions.Core.Tests.ArmedYard;

namespace Factions.Core.Tests
{
    /// <summary>FAC-558: production ISBT built and listed RE08_LostTradeRunner, a Random Encounter
    /// wreck, and SE's store sold it as "Debris" for 102M. Encounter content is never shelved, never
    /// built for the shelf, and what is already listed is written off rather than handed to the
    /// fleet pool.</summary>
    public class EncounterShelfTests
    {
        /// <summary><see cref="ArmedCatalogue"/> plus the encounter answer, by delegation: the
        /// fixture is sealed and shared by many tests that must not learn about encounters.</summary>
        private sealed class EncounterCatalogue : IPrefabCatalogue, IEncounterPrefabCatalogue
        {
            private readonly ArmedCatalogue _inner;
            public readonly HashSet<string> Encounters = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public EncounterCatalogue(ArmedCatalogue inner) { _inner = inner; }

            public bool IsEncounterPrefab(string prefabId) => prefabId != null && Encounters.Contains(prefabId);

            public long CargoLiters(string p) => _inner.CargoLiters(p);
            public IReadOnlyDictionary<string, long> GasTankLiters(string p) => _inner.GasTankLiters(p);
            public long Cost(string p) => _inner.Cost(p);
            public string FactionHint(string p) => _inner.FactionHint(p);
            public IReadOnlyList<WeaponBand> WeaponBands(string p) => _inner.WeaponBands(p);
            public string GridSize(string p) => _inner.GridSize(p);
            public IReadOnlyList<string> GetNamesForRole(string r, string h) => _inner.GetNamesForRole(r, h);
            public IReadOnlyDictionary<ThrustDirection, IReadOnlyList<ThrustBand>> ThrustBands(string p) => _inner.ThrustBands(p);
            public double DryMassKg(string p) => _inner.DryMassKg(p);
            public double DrillYieldScore(string p) => _inner.DrillYieldScore(p);
        }

        private static EncounterCatalogue Catalogue()
        {
            var inner = new ArmedCatalogue()
                .Add("Wreck", 0, "Large", 9000)
                .Add("Freighter", 0, "Large", 5000);
            inner.Pools["Trade"] = new List<string> { "Wreck", "Freighter" };
            var cat = new EncounterCatalogue(inner);
            cat.Encounters.Add("Wreck");
            return cat;
        }

        private static void Reserve(SpatialNode n, string prefab, int count)
        {
            int s; n.ShipStock.TryGetValue(prefab, out s); n.ShipStock[prefab] = s + count;
            int r; n.ListedForSale.TryGetValue(prefab, out r); n.ListedForSale[prefab] = r + count;
        }

        private static int Of(Dictionary<string, int> d, string key) { int v; return d.TryGetValue(key, out v) ? v : 0; }

        [Fact]
        public void AnEncounterHull_IsNotShelfable_EvenWhereNoPhysicsGateApplies()
        {
            // No planet data gates nothing (IsShelfableAt's own fail-open). The encounter refusal
            // sits ahead of that, so it holds wherever the station stands.
            EncounterCatalogue cat = Catalogue();
            Assert.False(StoreShelfPlan.IsShelfableAt(cat, "Wreck", null, new Vec3(0, 0, 0), 1.05));
            Assert.True(StoreShelfPlan.IsShelfableAt(cat, "Freighter", null, new Vec3(0, 0, 0), 1.05));
        }

        [Fact]
        public void ACatalogueThatCannotSay_ShelvesAsBefore()
        {
            var inner = new ArmedCatalogue().Add("Wreck", 0, "Large", 9000);
            Assert.False(StoreShelfPlan.IsEncounter(inner, "Wreck"));
            Assert.True(StoreShelfPlan.IsShelfableAt(inner, "Wreck", null, new Vec3(0, 0, 0), 1.05));
        }

        [Fact]
        public void AListedEncounterHull_IsWrittenOff_NotHandedToTheFleet()
        {
            EncounterCatalogue cat = Catalogue();
            SpatialNode yard;
            WorldModel world = Yard(new ArmedCatalogue(), new CostRecipes(), out yard);
            world.PrefabCatalogue = cat;
            Reserve(yard, "Wreck", 1);
            Reserve(yard, "Freighter", 1);
            var log = new List<string>();

            int released = StoreShelfRelease.Run(new FactionState { Tag = "F" }, world,
                new FactionTuning { StoreShelfReleasesPerPass = 5, StoreShipSlotsSmallGrid = 5,
                                    StoreShipSlotsLargeGrid = 5, StoreShelfReleaseMarginSlots = 1,
                                    MinDryTwr = 1.05 },
                new List<SpatialNode> { yard }, log);

            Assert.Equal(1, released);
            Assert.Equal(0, Of(yard.ListedForSale, "Wreck"));
            Assert.Equal(0, Of(yard.ShipStock, "Wreck"));          // gone, not parked for dispatch
            Assert.Equal(1, Of(yard.ListedForSale, "Freighter"));  // the ordinary hull is untouched
            Assert.Equal(1, Of(yard.ShipStock, "Freighter"));
            Assert.Contains("F STORE_SHELF_WRITTEN_OFF prefab=Wreck node=YARD units=1 stock=1->0", log);
            Assert.Contains(log, l => l.Contains("STORE_SHELF_RELEASED prefab=Wreck")
                                      && l.Contains("reason=" + StoreShelfRelease.ReasonEncounter));
        }

        [Fact]
        public void AShelfBuild_NeverPicksAnEncounterHull()
        {
            // The wreck is the larger hold and costs the same, so nothing but the encounter gate
            // separates the two.
            BuildQueueEntry shelf = TickOne(destinedForSale: true);
            Assert.NotNull(shelf);
            Assert.Equal("Freighter", shelf.PrefabId);
        }

        [Fact]
        public void AShelfBuild_WithOnlyEncounterCandidates_QueuesNothing()
        {
            EncounterCatalogue cat = Catalogue();
            cat.Encounters.Add("Freighter");
            BuildQueueEntry shelf = TickOne(destinedForSale: true, cat: cat);
            Assert.Null(shelf);
        }

        private static BuildQueueEntry TickOne(bool destinedForSale, EncounterCatalogue cat = null)
        {
            cat = cat ?? Catalogue();
            var recipes = new CostRecipes();
            recipes.CostByPrefab["Wreck"] = 10;
            recipes.CostByPrefab["Freighter"] = 10;
            SpatialNode yard;
            WorldModel world = Yard(new ArmedCatalogue(), recipes, out yard);
            world.PrefabCatalogue = cat;
            world.Demand.Post(new DemandEntry
            {
                FactionTag = "F",
                Kind = "Ship:Trade",
                NodeId = yard.Id,
                ExpiresUtc = world.UtcNow.AddHours(1),
                FirstPostedUtc = world.UtcNow,
                DestinedForSale = destinedForSale,
                RequiredGridSize = "Large",
            });
            var mgr = new ShipyardManager
            {
                PrefabListPicker = (role, tag) => role == "Trade" ? new[] { "Wreck", "Freighter" } : new string[0],
            };
            var log = new List<string>();
            mgr.Tick(new List<FactionState> { new FactionState { Tag = "F" } }, world, world.Tuning, log);
            return yard.BuildQueue.Find(e => e.Role == "Trade" && e.DestinedForSale == destinedForSale);
        }
    }
}
