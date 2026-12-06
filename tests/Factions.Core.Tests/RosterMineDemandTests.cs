using System;
using System.Collections.Generic;
using System.Linq;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>A Mine roster mines what the faction is short of, and a player's Mine standing orders
    /// become Mine rosters at load (FAC-605).</summary>
    public sealed class RosterMineDemandTests
    {
        private sealed class Catalogue : IPrefabCatalogue
        {
            public long CargoLiters(string prefabId) => prefabId.StartsWith("Drill") ? 30_000 : 0;
            public IReadOnlyDictionary<string, long> GasTankLiters(string prefabId) => new Dictionary<string, long>();
            public long Cost(string prefabId) => 0;
            public string FactionHint(string prefabId) => "All";
            public IReadOnlyList<WeaponBand> WeaponBands(string prefabId) => new WeaponBand[0];
            public string GridSize(string prefabId) => "Small";
            public IReadOnlyList<string> GetNamesForRole(string role, string factionHint) => new string[0];
            public IReadOnlyDictionary<ThrustDirection, IReadOnlyList<ThrustBand>> ThrustBands(string prefabId)
                => new Dictionary<ThrustDirection, IReadOnlyList<ThrustBand>>();
            public double DryMassKg(string prefabId) => 0;
            public double DrillYieldScore(string prefabId) => prefabId == "DrillBig" ? 20 : prefabId.StartsWith("Drill") ? 10 : 0;
        }

        private sealed class Volumes : IItemVolumeCatalogue
        {
            public double VolumeLitersPerUnit(string subTypeId) => 1.0;
        }

        private static readonly DateTime T0 = new DateTime(2026, 12, 5, 12, 0, 0, DateTimeKind.Utc);

        private static SpatialNode Node(WorldModel world, string id, double x, string owner = "P")
        {
            SpatialNode n = world.Graph.Add(new Vec3(x, 0, 0), 1.0, id);
            n.OwnerFactionTag = owner;
            n.HoldStrength = 1.0;
            return n;
        }

        private static SpatialNode Deposit(WorldModel world, string id, double x, params string[] ores)
        {
            SpatialNode d = Node(world, id, x);
            d.Richness = 1.0;
            d.Deposit = new NodeDeposit();
            foreach (string ore in ores) d.Deposit.Entries.Add(new DepositEntry(ore, 1.0, 100.0));
            return d;
        }

        private static WorldModel World(out FactionState st)
        {
            WorldModel world = TestSupport.World();
            world.UtcNow = T0;
            world.Tuning = TestSupport.Tuning();
            world.PrefabCatalogue = new Catalogue();
            Node(world, "Hub", 0);
            Node(world, "Other", 50);
            st = new FactionState { Tag = "P", IsPlayerFaction = true };
            return world;
        }

        private static void AddStock(FactionState st, string nodeId, string itemKey, long target)
        {
            st.AddStandingOrder(new StandingOrder
            {
                Id = st.MintStandingOrderId(), Kind = StandingOrderKind.Stock,
                NodeId = nodeId, ItemKey = itemKey, TargetQuantity = target,
            });
        }

        private static void AddRow(WorldModel world, string nodeId, string itemKey, long quantity, DemandClass cls)
        {
            world.Demand.Post(new DemandEntry
            {
                FactionTag = "P", Kind = DemandRegister.ItemKind(itemKey), NodeId = nodeId,
                ExpiresUtc = T0.AddHours(1), Quantity = quantity, Class = cls,
            });
        }

        // ---- the demand signal ----------------------------------------------------------------

        [Fact]
        public void AStockOrderOnAnOre_AsksForItsGap_AndAFullShelfAsksNothing()
        {
            FactionState st;
            WorldModel world = World(out st);
            AddStock(st, "Hub", "Ore:Iron", 500);
            world.Graph.Nodes["Hub"].Inventory["Ore:Iron"] = 200;

            Dictionary<string, Dictionary<string, double>> wants = RosterMine.OreWants(st, world, world.Tuning);
            Assert.Equal(300, wants["Hub"]["Ore:Iron"], 6);

            world.Graph.Nodes["Hub"].Inventory["Ore:Iron"] = 500;
            Assert.Empty(RosterMine.OreWants(st, world, world.Tuning));
        }

        [Fact]
        public void ARefineryShortfallSteers_AndAStockOrdersOwnRowIsNotCountedTwice()
        {
            FactionState st;
            WorldModel world = World(out st);
            AddRow(world, "Hub", "Ore:Nickel", 80, DemandClass.RecipeInput);
            AddRow(world, "Hub", "Ore:Cobalt", 999, DemandClass.StoreStock);   // a Stock order's row, read from the order instead
            AddRow(world, "Hub", "Ingot:Iron", 50, DemandClass.RecipeInput);   // not an ore

            Dictionary<string, double> hub = RosterMine.OreWants(st, world, world.Tuning)["Hub"];
            Assert.Equal(80, hub["Ore:Nickel"], 6);
            Assert.Single(hub);
        }

        [Fact]
        public void AMetalOrder_PrefersTheOreThatGivesMostMetal()
        {
            FactionState st;
            WorldModel world = World(out st);
            world.MetalYields = MetalYieldTable.Build(new Dictionary<NodeCapabilityKind, List<ConversionRecipe>>
            {
                [NodeCapabilityKind.Refinery] = new List<ConversionRecipe>
                {
                    Recipe("IronOre", "Iron", ("Iron", 0.7)),
                    Recipe("Taenite", "Taenite", ("Iron", 0.35), ("Nickel", 0.2)),
                },
            }, null);
            AddStock(st, "Hub", "Metal:Iron", 70);

            Dictionary<string, double> hub = RosterMine.OreWants(st, world, world.Tuning)["Hub"];
            Assert.Equal(100, hub["Ore:Iron"], 6);      // 70 metal / 0.7 from the best ore
            Assert.Equal(50, hub["Ore:Taenite"], 6);    // scaled by 0.35 / 0.7
        }

        private static ConversionRecipe Recipe(string id, string ore, params (string Ingot, double Amount)[] outputs)
        {
            return new ConversionRecipe
            {
                BlueprintId = id, TimeSecs = 1,
                Inputs = new[] { new RecipeItem { TypeId = "MyObjectBuilder_Ore", SubTypeId = ore, Amount = 1 } },
                Outputs = outputs.Select(o => new RecipeItem { TypeId = "MyObjectBuilder_Ingot", SubTypeId = o.Ingot, Amount = o.Amount }).ToArray(),
            };
        }

        [Fact]
        public void TheHomeStationsGapCountsInFull_AndAnotherStationsAtTheTunedShare()
        {
            var wants = new Dictionary<string, Dictionary<string, double>>
            {
                ["Hub"] = new Dictionary<string, double> { ["Ore:Iron"] = 100 },
                ["Other"] = new Dictionary<string, double> { ["Ore:Iron"] = 40, ["Ore:Nickel"] = 200 },
            };
            var tuning = new FactionTuning { RosterMineOtherStationWeight = 0.25 };

            Dictionary<string, double> mix = RosterMine.MixFor("Hub", wants, tuning);
            Assert.Equal(110, mix["Ore:Iron"], 6);
            Assert.Equal(50, mix["Ore:Nickel"], 6);
            Assert.Null(RosterMine.MixFor("Hub", new Dictionary<string, Dictionary<string, double>>(), tuning));
            Assert.Equal("Nickel:30,Iron:70".Split(',').OrderBy(x => x), RosterMine.MixText(mix).Split(',').OrderBy(x => x));
            Assert.Equal("natural", RosterMine.MixText(null));
        }

        // ---- the roster's scan ----------------------------------------------------------------

        private static WorldModel MineEstate(out FactionState st, params string[] depositOres)
        {
            WorldModel world = World(out st);
            world.Graph.Nodes["Hub"].ShipStock["Drill"] = 1;
            Deposit(world, "D1", 10, depositOres);
            st.Rosters.Add(new FleetRoster
            {
                Id = "R-001", Duty = RosterDuty.Mine, Squadrons = 1, HomeNodeId = "Hub",
                Slots = new List<FleetRosterSlot> { new FleetRosterSlot { PrefabId = "Drill", Count = 1 } },
            });
            HullRegistry.Refresh(st, world, world.Tuning, null);
            return world;
        }

        private static Dictionary<string, double> DispatchedWeights(FactionState st)
        {
            PendingFleetAction f = Assert.Single(st.PendingFleets, p => p.Kind == ActionKind.Mine);
            if (f.MineWeights != null) return f.MineWeights;
            FleetStop stop = Assert.Single(f.RemainingStops, s => s.Kind == FleetStopKind.Mine);
            return stop.MineWeights;
        }

        private static void AssertNaturalMix(WorldModel world, FactionState st)
        {
            Dictionary<string, double> natural = MineTargeting.ComputeTargetWeights(world.Graph.Nodes["D1"], world.Tuning, null);
            Dictionary<string, double> weights = DispatchedWeights(st);
            Assert.True(natural.ContainsKey("Ore:Iron"));
            Assert.Equal(natural.Keys.OrderBy(k => k), weights.Keys.OrderBy(k => k));
            foreach (KeyValuePair<string, double> kv in natural) Assert.Equal(kv.Value, weights[kv.Key], 6);
        }

        [Fact]
        public void AnOreTheStationWants_SteersTheTrip_UpToItsGap()
        {
            FactionState st;
            WorldModel world = MineEstate(out st, "Iron", "Nickel");
            AddStock(st, "Hub", "Ore:Nickel", 1000);
            var log = new List<string>();

            new OperationsManager(itemVolumes: new Volumes()).Tick(new List<FactionState> { st }, world, world.Tuning, log);

            // A 30,000 L hold against a 1,000-unit gap (1 L a unit): the trip carries the 1,000 L the
            // station wants and fills the other 29,000 L with the deposit's natural mix, so a small
            // gap does not send a whole hold after one ore.
            Dictionary<string, double> natural = MineTargeting.ComputeTargetWeights(world.Graph.Nodes["D1"], world.Tuning, null);
            Dictionary<string, double> weights = DispatchedWeights(st);
            const double hold = 30_000;
            Assert.Equal((1000 + natural["Ore:Nickel"] * (hold - 1000)) / hold, weights["Ore:Nickel"], 6);
            Assert.Equal(natural["Ore:Iron"] * (hold - 1000) / hold, weights["Ore:Iron"], 6);
            Assert.Contains(log, l => l.Contains("MINE_AUTO_SCAN order=R-001") && l.Contains("ores=Nickel:100")
                && l.Contains("remaining=gap_covered"));
        }

        [Fact]
        public void AGapLargerThanTheHold_TakesTheWholeHoldOfThatOre()
        {
            FactionState st;
            WorldModel world = MineEstate(out st, "Iron", "Nickel");
            AddStock(st, "Hub", "Ore:Nickel", 100_000);
            var log = new List<string>();

            new OperationsManager(itemVolumes: new Volumes()).Tick(new List<FactionState> { st }, world, world.Tuning, log);

            Dictionary<string, double> weights = DispatchedWeights(st);
            Assert.Equal(1.0, weights["Ore:Nickel"], 6);
            Assert.False(weights.ContainsKey("Ore:Iron"));
            Assert.DoesNotContain(log, l => l.Contains("remaining=gap_covered"));
        }

        [Fact]
        public void ADepositHoldingNoneOfTheWantedOres_IsMinedForItsNaturalMix()
        {
            FactionState st;
            WorldModel world = MineEstate(out st, "Iron");
            AddStock(st, "Hub", "Ore:Nickel", 1000);
            var log = new List<string>();

            new OperationsManager(itemVolumes: new Volumes()).Tick(new List<FactionState> { st }, world, world.Tuning, log);

            AssertNaturalMix(world, st);
            Assert.DoesNotContain(log, l => l.Contains("invalid_weights"));
        }

        [Fact]
        public void NothingWanted_MinesTheNaturalMix()
        {
            FactionState st;
            WorldModel world = MineEstate(out st, "Iron");
            var log = new List<string>();

            new OperationsManager(itemVolumes: new Volumes()).Tick(new List<FactionState> { st }, world, world.Tuning, log);

            AssertNaturalMix(world, st);
            Assert.Contains(log, l => l.Contains("MINE_AUTO_SCAN order=R-001") && l.Contains("ores=natural"));
        }

        // ---- the conversion -------------------------------------------------------------------

        private static StandingOrder AddMine(FactionState st, string hub, int priority = 0, bool paused = false)
        {
            var o = new StandingOrder
            {
                Id = st.MintStandingOrderId(), Kind = StandingOrderKind.Mine, HubNodeId = hub,
                Priority = priority, Paused = paused, PeriodSeconds = 60,
                OreWeights = new Dictionary<string, double> { ["Ore:Iron"] = 1 },
            };
            st.StandingOrders.Add(o);
            return o;
        }

        [Fact]
        public void OrdersAtOneHub_BecomeOneMineRoster_WithTheParkedDrillAndTheTopPriority()
        {
            FactionState st;
            WorldModel world = World(out st);
            world.Graph.Nodes["Hub"].ShipStock["Drill"] = 3;
            world.Graph.Nodes["Hub"].ShipStock["DrillBig"] = 1;
            AddMine(st, "Hub", priority: 2);
            AddMine(st, "Hub", priority: 5);
            AddStock(st, "Hub", "Ore:Iron", 10);
            var log = new List<string>();

            int removed = StandingMineMigration.Convert(st, world.Graph, world.PrefabCatalogue, null, log);

            Assert.Equal(2, removed);
            FleetRoster r = Assert.Single(st.Rosters);
            Assert.Equal(RosterDuty.Mine, r.Duty);
            Assert.Equal("Hub", r.HomeNodeId);
            Assert.Equal(5, r.Priority);
            Assert.Equal(1, r.Squadrons);
            Assert.Equal("Drill", Assert.Single(r.Slots).PrefabId);   // most parked, not the higher score
            Assert.DoesNotContain(st.StandingOrders, o => o.Kind == StandingOrderKind.Mine);
            Assert.Single(st.StandingOrders, o => o.Kind == StandingOrderKind.Stock);
            Assert.Equal(2, log.Count(l => l.StartsWith("STANDING_MINE_MIGRATED faction=P ") && l.Contains("roster=" + r.Id)
                                           && l.Contains("reason=converted")));

            Assert.Equal(0, StandingMineMigration.Convert(st, world.Graph, world.PrefabCatalogue, null, log));
            Assert.Single(st.Rosters);
        }

        [Fact]
        public void APausedOrder_BecomesAnIdleRoster_AndWithNoDrillParkedTheBestBuildableDrillIsPicked()
        {
            FactionState st;
            WorldModel world = World(out st);
            AddMine(st, "Hub", paused: true);

            StandingMineMigration.Convert(st, world.Graph, world.PrefabCatalogue, new[] { "Hauler", "Drill", "DrillBig" }, null);

            FleetRoster r = Assert.Single(st.Rosters);
            Assert.Equal(0, r.Squadrons);
            Assert.Equal("DrillBig", Assert.Single(r.Slots).PrefabId);
        }

        [Fact]
        public void AnOrderAtALostHub_OrWithNoDrillAnywhere_OrBesideAMineRoster_IsDroppedWithNoRoster()
        {
            FactionState st;
            WorldModel world = World(out st);
            Node(world, "Lost", 90, owner: "Q");
            AddMine(st, "Lost");
            AddMine(st, "Other");
            st.Rosters.Add(new FleetRoster { Id = "R-009", Duty = RosterDuty.Mine, Squadrons = 1, HomeNodeId = "Hub",
                Slots = new List<FleetRosterSlot> { new FleetRosterSlot { PrefabId = "Drill", Count = 1 } } });
            AddMine(st, "Hub");
            var log = new List<string>();

            Assert.Equal(3, StandingMineMigration.Convert(st, world.Graph, world.PrefabCatalogue, new[] { "Hauler" }, log));

            Assert.Equal("R-009", Assert.Single(st.Rosters).Id);
            Assert.Empty(st.StandingOrders);
            Assert.Contains(log, l => l.Contains("hub=Lost roster=none") && l.Contains("reason=hub_not_owned"));
            Assert.Contains(log, l => l.Contains("hub=Other roster=none") && l.Contains("reason=no_drill_design"));
            Assert.Contains(log, l => l.Contains("hub=Hub roster=R-009") && l.Contains("reason=existing_roster"));
        }

        [Fact]
        public void AnNpcFactionsOrders_AreLeftAlone()
        {
            FactionState st;
            WorldModel world = World(out st);
            st.IsPlayerFaction = false;
            world.Graph.Nodes["Hub"].ShipStock["Drill"] = 1;
            AddMine(st, "Hub");

            Assert.Equal(0, StandingMineMigration.Convert(st, world.Graph, world.PrefabCatalogue, null, null));
            Assert.Single(st.StandingOrders);
            Assert.Empty(st.Rosters);
        }
    }
}
