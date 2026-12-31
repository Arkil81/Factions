using System;
using System.Collections.Generic;
using System.Linq;
using Factions.Core;
using Newtonsoft.Json;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>What a player's rosters have done (<see cref="RosterLog"/>) and are doing
    /// (<see cref="RosterStatus"/>), FAC-750.</summary>
    public sealed class RosterLogTests
    {
        private static readonly DateTime Noon = new DateTime(2026, 12, 31, 12, 0, 0, DateTimeKind.Utc);

        private sealed class Catalogue : IPrefabCatalogue
        {
            public long CargoLiters(string prefabId) => 30_000;
            public IReadOnlyDictionary<string, long> GasTankLiters(string prefabId) => new Dictionary<string, long>();
            public long Cost(string prefabId) => 0;
            public string FactionHint(string prefabId) => "All";
            public IReadOnlyList<WeaponBand> WeaponBands(string prefabId) => new WeaponBand[0];
            public string GridSize(string prefabId) => "Small";
            public IReadOnlyList<string> GetNamesForRole(string role, string factionHint) => new string[0];
            public IReadOnlyDictionary<ThrustDirection, IReadOnlyList<ThrustBand>> ThrustBands(string prefabId)
                => new Dictionary<ThrustDirection, IReadOnlyList<ThrustBand>>();
            public double DryMassKg(string prefabId) => 0;
            public double DrillYieldScore(string prefabId) => prefabId == "Drill" ? 10 : 0;
        }

        private sealed class Volumes : IItemVolumeCatalogue
        {
            public double VolumeLitersPerUnit(string subTypeId) => 1.0;
        }

        private static SpatialNode Node(WorldModel world, string id, double x, string owner)
        {
            SpatialNode n = world.Graph.Add(new Vec3(x, 0, 0), 1.0, id);
            n.OwnerFactionTag = owner;
            n.HoldStrength = 1.0;
            return n;
        }

        private static void Iron(SpatialNode n)
        {
            n.Richness = 1.0;
            n.Deposit = new NodeDeposit();
            n.Deposit.Entries.Add(new DepositEntry("Iron", 1.0, 100.0));
        }

        /// <summary>P's Hub with one drill in the Mine roster R-001, and a deposit of
        /// <paramref name="depositOwner"/>'s 10 km out.</summary>
        private static WorldModel Mine(out FactionState st, string depositOwner = "P", double depositKm = 10)
        {
            WorldModel world = TestSupport.World();
            world.UtcNow = Noon;
            world.Tuning = TestSupport.Tuning();
            world.PrefabCatalogue = new Catalogue();
            Node(world, "Hub", 0, "P").ShipStock["Drill"] = 1;
            Iron(Node(world, "D1", depositKm, depositOwner));
            st = Player();
            st.Rosters.Add(Roster("R-001", RosterDuty.Mine, "Hub", "Drill"));
            HullRegistry.Refresh(st, world, world.Tuning, null);
            Assert.Equal("R-001", Assert.Single(st.Hulls).RosterId);
            return world;
        }

        private static FactionState Player() => new FactionState { Tag = "P", IsPlayerFaction = true };

        private static FleetRoster Roster(string id, string duty, string home, string design) => new FleetRoster
        {
            Id = id, Duty = duty, Squadrons = 1, HomeNodeId = home,
            Slots = new List<FleetRosterSlot> { new FleetRosterSlot { PrefabId = design, Count = 1 } },
        };

        private static List<RosterTrip> Rows(FactionState st, string roster)
        {
            List<RosterTrip> rows;
            return st.RosterLog.TryGetValue(roster, out rows) ? rows : new List<RosterTrip>();
        }

        /// <summary>Runs the clock until <paramref name="st"/> has nothing in flight.</summary>
        private static void FlyHome(FactionState st, IList<FactionState> states, WorldModel world, IPriceOracle oracle = null)
        {
            var log = new List<string>();
            for (int i = 0; i < 600 && st.PendingFleets.Count > 0; i++)
            {
                world.UtcNow = world.UtcNow.AddMinutes(1);
                PendingFleetResolver.ResolveArrivals(states, world, world.Tuning, new SeededRandom(1), log,
                    itemVolumes: new Volumes(), oracle: oracle);
            }
            Assert.Empty(st.PendingFleets);
        }

        /// <summary>Both ends of the trip fall between two updates of the ship registry.</summary>
        [Fact]
        public void ATripTheShipRegistryNeverSaw_CountsForItsRoster_AndItsShipAsLanded()
        {
            FactionState st;
            WorldModel world = Mine(out st);
            var states = new List<FactionState> { st };
            new OperationsManager(itemVolumes: new Volumes()).Tick(states, world, world.Tuning, new List<string>());
            Assert.Null(world.TransitStates);

            FlyHome(st, states, world);

            Assert.Equal((1, 0), (Assert.Single(Rows(st, "R-001")).Trips, Rows(st, "R-001")[0].Lost));
        }

        private static PendingFleetAction Fleet(string id, ActionKind kind, int ships = 1, string roster = null) => new PendingFleetAction
        {
            FleetId = id, Kind = kind, ActorTag = "P", RosterId = roster, ShipPrefabId = "Ship", ConvoySize = ships,
            TargetNodeId = "T1", DepartedUtc = Noon, EstimatedArrivalUtc = Noon.AddMinutes(30),
        };

        [Fact]
        public void AMiningTrip_IsOneRowOfItsRoster_WithTheOreItBroughtHome()
        {
            FactionState st;
            WorldModel world = Mine(out st);
            var states = new List<FactionState> { st };
            new OperationsManager(itemVolumes: new Volumes()).Tick(states, world, world.Tuning, new List<string>());
            Assert.Null(Assert.Single(st.PendingFleets).RosterId);
            Assert.Equal(HullState.Parked, Assert.Single(st.Hulls).State);
            RosterLog.Open(states, world, null);

            RosterStatusReading now = RosterStatus.Evaluate(st, st.Rosters[0], states, world, world.Tuning);
            Assert.Contains(now.Lines, l => l.Text.StartsWith("1 ship ") && l.Text.Contains("D1"));

            FlyHome(st, states, world);

            string said = RosterCommands.Run(st, world, world.Tuning, new[] { "status", "R-001" }, 0, states).Text;
            Assert.Contains("\nMining: trips 1, ships 1, Ore:", said);
            Assert.Contains("\n1 ship just back from a trip.", said);

            RosterTrip row = Assert.Single(Rows(st, "R-001"));
            Assert.Equal(TripWork.Mining, row.Work);
            Assert.Equal(TripResult.Done, row.Result);
            Assert.Equal("D1", row.NodeId);
            Assert.Equal((1, 1, 0), (row.Trips, row.Ships, row.Lost));
            Assert.True(row.Items["Ore:Iron"] > 0);
            Assert.All(row.Items, i => Assert.Equal(world.Graph.Nodes["Hub"].Inventory[i.Key], i.Value));
            Assert.Empty(st.Trips);
        }

        [Fact]
        public void APurchaseTripThatCouldNotPay_SaysSo_ForTheKeepRosterOfItsShip()
        {
            FactionTuning tuning = TestSupport.Tuning();
            WorldModel world = TradeTest.World();
            world.Tuning = tuning;
            world.SetTreasury("A", 1_000_000);
            world.SetTreasury("B", tuning.InsolvencyFloor);
            TradeTest.Node(world, "A1", "A").ShipStock["Trade"] = 1;
            TradeTest.Node(world, "B1", "B", x: 100).Inventory["Iron"] = 5000;
            TradeTest.NodeScarcityOracle oracle = new TradeTest.NodeScarcityOracle()
                .Set("A1", ItemKind.Ore, 2.0).Set("B1", ItemKind.Ore, 0.1);
            FactionState a = TradeTest.State("A"), b = TradeTest.State("B");
            a.CentralBankRecentIncome = b.CentralBankRecentIncome = 1_000_000;
            TradeTest.Whitelist(a, "B");
            TradeTest.Unserved(a, "A1", "Iron", 100);
            var states = new List<FactionState> { a, b };
            TradeTest.Manager(oracle).Tick(states, world, tuning, new List<string>());
            Assert.True(Assert.Single(a.PendingFleets).IsProcurement);
            a.IsPlayerFaction = true;
            a.Rosters.Add(Roster("R-002", RosterDuty.Keep, null, "Other"));
            a.Rosters.Add(Roster("R-003", RosterDuty.Keep, null, a.PendingFleets[0].ShipPrefabId));

            world.SetTreasury("A", tuning.InsolvencyFloor);
            FlyHome(a, states, world, oracle);

            RosterTrip row = Assert.Single(Rows(a, "R-003"));
            Assert.Equal((TripWork.Buying, TripResult.Empty, "floor"), (row.Work, row.Result, row.Reason));
            Assert.Equal(("B1", "B"), (row.NodeId, row.OtherTag));
            Assert.Equal(0, row.Lost);
            Assert.Null(row.Items);
            Assert.Equal("Came back empty: your treasury was at its floor", RosterLogText.Result(row));
            Assert.Empty(Rows(a, "R-002"));
        }

        [Fact]
        public void TheResult_ComesFromTheShipsThatLanded_AndWhatStoppedThem()
        {
            FactionState st = Player();
            st.Rosters.Add(Roster("R-001", RosterDuty.Raid, "Hub", "Ship"));
            FactionTuning tuning = TestSupport.Tuning();

            PendingFleetAction gone = Fleet("aaa", ActionKind.Raid, 3, "R-001");
            TripTally t = RosterLog.Of(st, gone.LogId);
            t.AddItem("Gold", 10);
            t.Value = 500;
            t.Rounds = 40;
            RosterLog.Close(st, gone, Noon, tuning);

            PendingFleetAction beaten = Fleet("bbb", ActionKind.Raid, 3, "R-001");
            beaten.StoppedHow = "beaten";
            RosterLog.Of(st, beaten.LogId).Landed = 1;
            RosterLog.Close(st, beaten, Noon, tuning);

            List<RosterTrip> rows = Rows(st, "R-001");
            Assert.Equal(new[] { TripResult.Lost, TripResult.Stopped }, rows.Select(r => r.Result));
            Assert.Equal(new[] { 3, 2 }, rows.Select(r => r.Lost));
            Assert.Null(rows[0].Items);
            Assert.Equal((0L, 40L), (rows[0].Value, rows[0].Rounds));
            Assert.Equal("Beaten by the defence", RosterLogText.Result(rows[1]));
        }

        [Fact]
        public void NpcFactions_AndBenchFleets_KeepNoHistory()
        {
            FactionTuning tuning = TestSupport.Tuning();
            var npc = new FactionState { Tag = "N" };
            npc.Rosters.Add(Roster("R-001", RosterDuty.Raid, "Hub", "Ship"));
            Assert.Null(RosterLog.Of(npc, "[aaa]"));
            RosterLog.Close(npc, Fleet("aaa", ActionKind.Raid, 1, "R-001"), Noon, tuning);
            Assert.Empty(npc.RosterLog);

            FactionState st = Player();
            st.Rosters.Add(Roster("R-001", RosterDuty.Raid, "Hub", "Ship"));
            PendingFleetAction bench = Fleet("bbb", ActionKind.Raid, 1, "R-001");
            bench.BenchLabel = "test";
            RosterLog.Close(st, bench, Noon, tuning);
            Assert.Empty(st.RosterLog);
        }

        [Fact]
        public void OverTheRowBound_PastHoursLoseTheirPlaces_NotTheirSums()
        {
            var rows = new List<RosterTrip>();
            for (int hour = 0; hour < 6; hour++)
                for (int node = 0; node < 5; node++)
                    RosterLog.Fold(rows, new RosterTrip
                    {
                        HourUtc = Noon.AddHours(hour), Work = TripWork.Mining, NodeId = "N" + node, Trips = 1, Ships = 1, Value = 10,
                        Items = new Dictionary<string, long> { ["Ore:Iron"] = 3 },
                    }, 12, 48, Noon.AddHours(hour));

            Assert.True(rows.Count <= 12, "rows=" + rows.Count);
            RosterTrip sum = Assert.Single(RosterLog.Totals(rows));
            Assert.Equal((30, 300L, 90L), (sum.Trips, sum.Value, sum.Items["Ore:Iron"]));
            Assert.Equal(5, rows.Count(r => r.HourUtc == Noon.AddHours(5)));
            Assert.Equal(rows.OrderBy(r => r.HourUtc).Select(r => r.HourUtc), rows.Select(r => r.HourUtc));

            RosterLog.Trim(rows, 12, 2, Noon.AddHours(5));
            Assert.Equal(Noon.AddHours(3), rows[0].HourUtc);
        }

        [Fact]
        public void HistoryAndTripsInFlight_SurviveASave()
        {
            FactionState st = Player();
            BrainDoc empty = FactionStore.ToBrainDoc(st, Enumerable.Empty<SpatialNode>(), FactionStore.DefaultLogCap);
            Assert.Null(empty.RosterLog);
            Assert.Null(empty.Trips);

            st.Rosters.Add(Roster("R-001", RosterDuty.Mine, "Hub", "Ship"));
            PendingFleetAction f = Fleet("aaa", ActionKind.Mine);
            f.RosterId = "R-001";
            TripTally done = RosterLog.Of(st, f.LogId);
            done.Landed = 1; done.Gas = 700; done.Cost = 5; done.OtherTag = "UNGD"; done.NodeId = "D1";
            done.AddItem("Ore:Iron", 12);
            RosterLog.Close(st, f, Noon, TestSupport.Tuning());
            RosterLog.Of(st, "[bbb]").Rounds = 9;

            BrainDoc doc = JsonConvert.DeserializeObject<BrainDoc>(JsonConvert.SerializeObject(
                FactionStore.ToBrainDoc(st, Enumerable.Empty<SpatialNode>(), FactionStore.DefaultLogCap)));
            FactionState back = FactionStore.ApplyBrainDoc(doc, new SpatialGraph());

            RosterTrip row = Assert.Single(back.RosterLog["R-001"]);
            Assert.Equal((Noon, TripWork.Mining, TripResult.Done, "D1", "UNGD"), (row.HourUtc, row.Work, row.Result, row.NodeId, row.OtherTag));
            Assert.Equal((1, 1, 0, 700L, 5L, 12L), (row.Trips, row.Ships, row.Lost, row.Gas, row.Cost, row.Items["Ore:Iron"]));
            Assert.Equal(9, back.Trips["[bbb]"].Rounds);
        }

        [Fact]
        public void Prune_DropsTheTripsOfFleetsThatAreGone_AndRostersThatAre()
        {
            FactionState st = Player();
            st.PendingFleets.Add(Fleet("aaa", ActionKind.Raid));
            RosterLog.Of(st, "[aaa]");
            RosterLog.Of(st, "[bbb]");
            st.RosterLog["R-009"] = new List<RosterTrip>();

            RosterLog.Prune(st);

            Assert.Equal("[aaa]", Assert.Single(st.Trips.Keys));
            Assert.Empty(st.RosterLog);
        }

        [Fact]
        public void AMineRosterWithNothingInReach_SaysThatFirst_AndWhy()
        {
            FactionState st;
            WorldModel world = Mine(out st, depositKm: 2_000);
            world.Tuning.MineSearchRadiusKm = 500;
            world.ForeignMiningOn = true;
            var rival = new FactionState { Tag = "UNGD" };
            rival.Relations["P"] = -1.0;
            Iron(Node(world, "U1", 50, "UNGD"));
            var states = new List<FactionState> { st, rival };

            RosterStatusReading s = RosterStatus.Evaluate(st, st.Rosters[0], states, world, world.Tuning);

            Assert.True(s.Lines[0].Warning);
            Assert.StartsWith("Nothing to mine", s.Lines[0].Text);
            Assert.Equal("Deposits there that are closed to you: 1 of UNGD.", s.Lines[1].Text);
            Assert.Contains("2,000 km", s.Lines[2].Text);
            Assert.StartsWith("1 ship parked at ", s.Lines[3].Text);
        }

        [Fact]
        public void AGuardOnDuty_IsReadOffItsFleet()
        {
            FactionState st;
            WorldModel world = Mine(out st);
            st.Rosters.Add(Roster("R-002", RosterDuty.Guard, "Hub", "Ship"));
            PendingFleetAction guard = Fleet("aaa", ActionKind.Guard, 2, "R-002");
            guard.TargetNodeId = "D1";
            guard.Resolved = true;
            st.PendingFleets.Add(guard);

            RosterStatusReading s = RosterStatus.Evaluate(st, st.Rosters[1], new List<FactionState> { st }, world, world.Tuning);

            Assert.Equal("2 ships on guard at D1.", s.Lines[0].Text);
        }

        [Fact]
        public void AMineRosterWithDeposits_SaysWhyItsParkedShipsStay()
        {
            FactionState st;
            WorldModel world = Mine(out st);
            world.ClosedForCombat.Add("D1");
            var states = new List<FactionState> { st };
            new OperationsManager(itemVolumes: new Volumes()).Tick(states, world, world.Tuning, new List<string>());

            RosterStatusReading s = RosterStatus.Evaluate(st, st.Rosters[0], states, world, world.Tuning);

            Assert.Equal("1 deposit in reach: 1 closed by a fight.", s.Lines[0].Text);
        }
    }
}
