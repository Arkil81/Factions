using System;
using System.Collections.Generic;
using System.Linq;
using Factions.Core;
using Newtonsoft.Json;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>
    /// Covers <see cref="FleetMunitions"/> and <see cref="DuelMunitions"/> (FAC-386): a full load
    /// drawn from the departure node, combat fleets' priority on that stock, a short departure,
    /// the duel firing only what a fleet carries, and the unspent remainder coming home.
    /// </summary>
    [Collection(DebugTracesCollection.Name)]
    public class MunitionsTests : IDisposable
    {
        private const string Nato = "NATO_25x184mm";
        private const string Gunship = "Gunship";
        private const string Freighter = "Freighter";
        private const string Artillery = "Artillery";
        private const string Shell = "LargeCalibreAmmo";
        private const string BeamShip = "BeamShip";
        private const string BeamGunship = "BeamGunship";
        private const string EnergyCharge = "ANEWS_EnergyChargeMag";
        private const string F16x = "F16x";
        private const string Wakizashi = "Wakizashi";

        public MunitionsTests() { DebugTraces.ResetToDefaults(); }
        public void Dispose() { DebugTraces.ResetToDefaults(); }

        // ---- fixtures -----------------------------------------------------------------------

        /// <summary>A gunship firing 24 magazines of NATO at 0.1 a second, and a freighter carrying
        /// one small gun on the same magazine. Anything else is unarmed.</summary>
        private sealed class ArmedCatalogue : IPrefabCatalogue, IMunitionPrefabCatalogue
        {
            public long CargoLiters(string prefabId) { return prefabId == Freighter ? 100000 : 0; }
            public IReadOnlyDictionary<string, long> GasTankLiters(string prefabId) { return new Dictionary<string, long>(); }
            public long Cost(string prefabId) { return 0; }
            public string FactionHint(string prefabId) { return "All"; }
            public string GridSize(string prefabId) { return "Large"; }
            public IReadOnlyList<string> GetNamesForRole(string role, string factionHint) { return new string[0]; }
            public double DrillYieldScore(string prefabId) { return 0; }
            public IReadOnlyDictionary<ThrustDirection, IReadOnlyList<ThrustBand>> ThrustBands(string prefabId)
            {
                return new Dictionary<ThrustDirection, IReadOnlyList<ThrustBand>>();
            }
            public double DryMassKg(string prefabId) { return 100000; }

            public IReadOnlyList<WeaponBand> WeaponBands(string prefabId)
            {
                if (prefabId == F16x) return new[] { new WeaponBand { Dps = 7200, RangeM = 800 } };
                if (prefabId == Wakizashi)
                    return new[] { new WeaponBand { Dps = 11688.2344f, RangeM = 800 }, new WeaponBand { Dps = 1333.33337f, RangeM = 1400 } };
                if (prefabId == Gunship) return new[] { new WeaponBand { Dps = 100, RangeM = 2000 } };
                if (prefabId == Freighter) return new[] { new WeaponBand { Dps = 10, RangeM = 2000 } };
                return new WeaponBand[0];
            }

            public IReadOnlyList<MunitionSlot> MunitionSlots(string prefabId)
            {
                if (prefabId == F16x)        // production's catalogue row; 8 small gatlings of 4 magazines each
                    return new[] { new MunitionSlot { MagazineKey = Nato, RangeM = 800, Dps = 7200, MagazinesPerSecond = 0.5714286f, FullLoad = 32, Guns = 8 } };
                if (prefabId == Gunship)
                    return new[] { new MunitionSlot { MagazineKey = Nato, RangeM = 2000, Dps = 100, MagazinesPerSecond = 0.1f, FullLoad = 24 } };
                if (prefabId == Freighter)
                    return new[] { new MunitionSlot { MagazineKey = Nato, RangeM = 2000, Dps = 10, MagazinesPerSecond = 0.01f, FullLoad = 8 } };
                if (prefabId == Artillery)   // the Naginata's artillery slot, as scanned live
                    return new[] { new MunitionSlot { MagazineKey = Shell, RangeM = 2000, Dps = 41777.79f, MagazinesPerSecond = 2.45751619f, FullLoad = 99 } };
                if (prefabId == BeamShip)    // an AnEWS laser: its magazine is generated from power
                    return new[] { EnergySlot() };
                if (prefabId == BeamGunship)
                    return new[]
                    {
                        new MunitionSlot { MagazineKey = Nato, RangeM = 2000, Dps = 100, MagazinesPerSecond = 0.1f, FullLoad = 24 },
                        EnergySlot(),
                    };
                return null;
            }
        }

        private static MunitionSlot EnergySlot()
        {
            return new MunitionSlot
            {
                MagazineKey = EnergyCharge, RangeM = 2000, Dps = 5000, MagazinesPerSecond = 6f, FullLoad = 10,
                SelfSupplied = true,
            };
        }

        private sealed class FixedRandom : IRandom
        {
            private readonly double _v;
            public FixedRandom(double v) { _v = v; }
            public double NextDouble() { return _v; }
        }

        private static WorldModel World(int mode = MunitionDrawModes.Draw)
        {
            WorldModel w = TestSupport.World();
            w.PrefabCatalogue = new ArmedCatalogue();
            w.Tuning.MunitionDrawMode = mode;
            w.Tuning.CombatTurnFireSeconds = 30.0;
            return w;
        }

        private static SpatialNode AddNode(WorldModel w, string id, string owner, Vec3 pos)
        {
            SpatialNode n = w.Graph.Add(pos, 0.6, id);
            n.OwnerFactionTag = owner;
            n.HoldStrength = 0.8;
            n.Radius = 40;
            return n;
        }

        private static PendingFleetAction Fleet(ActionKind kind, string prefab, string origin, string tag = "RVN")
        {
            return new PendingFleetAction
            {
                Kind = kind, ActorTag = tag, OriginNodeId = origin, ShipPrefabId = prefab, ConvoySize = 1,
                FleetId = "F" + kind,
            };
        }

        private static long Stock(WorldModel w, string node)
        {
            long have;
            w.Graph.Nodes[node].Inventory.TryGetValue(Nato, out have);
            return have;
        }

        // ---- arming ---------------------------------------------------------------------------

        [Fact]
        public void Arm_DrawsAFullLoadFromTheOwnedOrigin()
        {
            WorldModel w = World();
            AddNode(w, "N1", "RVN", new Vec3(0, 0, 0)).Inventory[Nato] = 100;
            PendingFleetAction raid = Fleet(ActionKind.Raid, Gunship, "N1");
            var log = new List<string>();

            FleetMunitions.Arm(ref raid, w, w.Tuning, log);

            Assert.True(raid.MunitionsArmed);
            Assert.Equal(24, raid.Munitions[Nato]);
            Assert.Equal(76, Stock(w, "N1"));
            Assert.Empty(log);   // a full departure is routine and says nothing by default
        }

        [Fact]
        public void Arm_CombatFleetShortOfStock_DepartsShortAndSaysSo()
        {
            WorldModel w = World();
            AddNode(w, "N1", "RVN", new Vec3(0, 0, 0)).Inventory[Nato] = 10;
            PendingFleetAction guard = Fleet(ActionKind.Guard, Gunship, "N1");
            var log = new List<string>();

            FleetMunitions.Arm(ref guard, w, w.Tuning, log);

            Assert.True(guard.MunitionsArmed);             // departs anyway: never refused
            Assert.Equal(10, guard.Munitions[Nato]);       // with only what the node had
            Assert.Equal(0, Stock(w, "N1"));
            string line = Assert.Single(log);
            Assert.StartsWith("MUNITIONS_SHORT ", line);
            Assert.Contains("kind=Guard", line);
            Assert.Contains("loaded=10/24", line);
            Assert.Contains("short=" + Nato + "=10/24", line);
        }

        [Fact]
        public void Arm_NodeWithNothing_ArmsTheFleetWithAnEmptyLoad()
        {
            WorldModel w = World();
            AddNode(w, "N1", "RVN", new Vec3(0, 0, 0));
            PendingFleetAction raid = Fleet(ActionKind.Raid, Gunship, "N1");

            FleetMunitions.Arm(ref raid, w, w.Tuning, new List<string>());

            // Armed, holding zero: it fires nothing. Not "unarmed", which would fire without limit.
            Assert.True(raid.MunitionsArmed);
            Assert.Equal(0, raid.Munitions[Nato]);
        }

        [Fact]
        public void Arm_NonCombatShortfall_IsSilentUnlessTheTraceIsOn()
        {
            WorldModel w = World();
            AddNode(w, "N1", "RVN", new Vec3(0, 0, 0)).Inventory[Nato] = 3;
            PendingFleetAction trade = Fleet(ActionKind.Trade, Freighter, "N1");
            var log = new List<string>();
            FleetMunitions.Arm(ref trade, w, w.Tuning, log);
            Assert.Equal(3, trade.Munitions[Nato]);
            Assert.Empty(log);

            DebugTraces.Munitions = true;
            PendingFleetAction second = Fleet(ActionKind.Trade, Freighter, "N1");
            FleetMunitions.Arm(ref second, w, w.Tuning, log);
            Assert.StartsWith("MUNITIONS_SHORT ", Assert.Single(log));
        }

        [Fact]
        public void CombatHasPriority_AConvoyDispatchedFirstLeavesTheGuardItsLoad()
        {
            // The node holds exactly one gunship's full load, and that gunship is parked there. An
            // armed convoy leaves first; the Guard that follows must still arm in full.
            WorldModel w = World();
            SpatialNode node = AddNode(w, "N1", "RVN", new Vec3(0, 0, 0));
            node.Inventory[Nato] = 24;
            node.ShipStock[Gunship] = 1;

            PendingFleetAction trade = Fleet(ActionKind.Trade, Freighter, "N1");
            FleetMunitions.Arm(ref trade, w, w.Tuning, new List<string>());
            Assert.True(trade.MunitionsArmed);
            Assert.Equal(0, trade.Munitions[Nato]);        // the convoy flies short

            node.ShipStock.Remove(Gunship);                // the dispatcher takes the hull
            PendingFleetAction guard = Fleet(ActionKind.Guard, Gunship, "N1");
            var log = new List<string>();
            FleetMunitions.Arm(ref guard, w, w.Tuning, log);
            Assert.Equal(24, guard.Munitions[Nato]);       // the Guard arms in full
            Assert.Empty(log);
        }

        [Fact]
        public void CombatPriority_StockAboveTheReserveIsTheConvoys()
        {
            WorldModel w = World();
            SpatialNode node = AddNode(w, "N1", "RVN", new Vec3(0, 0, 0));
            node.Inventory[Nato] = 30;
            node.ShipStock[Gunship] = 1;

            PendingFleetAction trade = Fleet(ActionKind.Trade, Freighter, "N1");
            FleetMunitions.Arm(ref trade, w, w.Tuning, new List<string>());
            Assert.Equal(6, trade.Munitions[Nato]);        // 30 - 24 reserved
            Assert.Equal(24, Stock(w, "N1"));
        }

        [Fact]
        public void Arm_ModeOff_TouchesNothing()
        {
            WorldModel w = World(MunitionDrawModes.Off);
            AddNode(w, "N1", "RVN", new Vec3(0, 0, 0)).Inventory[Nato] = 100;
            PendingFleetAction raid = Fleet(ActionKind.Raid, Gunship, "N1");

            FleetMunitions.Arm(ref raid, w, w.Tuning, new List<string>());

            Assert.False(raid.MunitionsArmed);
            Assert.Null(raid.Munitions);
            Assert.Equal(100, Stock(w, "N1"));
        }

        [Fact]
        public void Arm_UnarmedHull_IsNotArmed()
        {
            WorldModel w = World();
            AddNode(w, "N1", "RVN", new Vec3(0, 0, 0)).Inventory[Nato] = 100;
            PendingFleetAction haul = Fleet(ActionKind.Haul, "Barge", "N1");

            FleetMunitions.Arm(ref haul, w, w.Tuning, new List<string>());

            Assert.False(haul.MunitionsArmed);
            Assert.Equal(100, Stock(w, "N1"));
        }

        [Fact]
        public void Arm_Twice_DrawsOnce()
        {
            WorldModel w = World();
            AddNode(w, "N1", "RVN", new Vec3(0, 0, 0)).Inventory[Nato] = 100;
            PendingFleetAction raid = Fleet(ActionKind.Raid, Gunship, "N1");

            FleetMunitions.Arm(ref raid, w, w.Tuning, new List<string>());
            FleetMunitions.Arm(ref raid, w, w.Tuning, new List<string>());

            Assert.Equal(76, Stock(w, "N1"));
        }

        [Fact]
        public void Arm_ForeignOrigin_DrawsNothing()
        {
            WorldModel w = World();
            AddNode(w, "N1", "MERC", new Vec3(0, 0, 0)).Inventory[Nato] = 100;
            PendingFleetAction raid = Fleet(ActionKind.Raid, Gunship, "N1");
            var log = new List<string>();

            FleetMunitions.Arm(ref raid, w, w.Tuning, log);

            Assert.Equal(0, raid.Munitions[Nato]);
            Assert.Equal(100, Stock(w, "N1"));
            Assert.Contains("node_not_owned", Assert.Single(log));
        }

        [Fact]
        public void Arm_SquadronDrawsForEveryMember()
        {
            WorldModel w = World();
            AddNode(w, "N1", "RVN", new Vec3(0, 0, 0)).Inventory[Nato] = 100;
            PendingFleetAction raid = Fleet(ActionKind.Raid, Gunship, "N1");
            raid.Squadron = new List<string> { Gunship, Gunship, Freighter };

            FleetMunitions.Arm(ref raid, w, w.Tuning, new List<string>());

            Assert.Equal(24 + 24 + 8, raid.Munitions[Nato]);
        }

        // ---- sortie sizing ----------------------------------------------------------------------

        private static MunitionSlot Slot(float perSecond, int inventory, float rangeM)
        {
            return new MunitionSlot { MagazineKey = Shell, RangeM = rangeM, Dps = 1, MagazinesPerSecond = perSecond, FullLoad = inventory };
        }

        [Fact]
        public void SortieLoad_AHeavyGunCarriesAFullDuelOfFire()
        {
            // The Naginata's artillery: 99 shells in its turrets, 2.4575 a second across them. At
            // 30 s a turn over the three brackets it reaches, one duel takes 222 shells.
            WorldModel w = World();
            Assert.Equal(222, FleetMunitions.SortieLoad(Slot(2.45751619f, 99, 2000), w.Tuning));
        }

        [Fact]
        public void SortieLoad_CountsOnlyTheTurnsTheSlotReaches()
        {
            // 1400 m reaches the 800 m and point-blank brackets, not 2000 m: 1.5 x 30 x 2.
            WorldModel w = World();
            Assert.Equal(90, FleetMunitions.SortieLoad(Slot(1.5f, 30, 1400), w.Tuning));
        }

        [Fact]
        public void SortieLoad_NeverBelowWhatTheWeaponsHold()
        {
            // A gatling's 24 magazines outlast a duel (0.1 x 90 = 9); it keeps the 24.
            WorldModel w = World();
            Assert.Equal(24, FleetMunitions.SortieLoad(Slot(0.1f, 24, 2000), w.Tuning));
        }

        [Fact]
        public void SortieLoad_ScalesWithDuels_AndZeroFallsBackToTheInventory()
        {
            WorldModel w = World();
            w.Tuning.MunitionSortieDuels = 2.0;
            Assert.Equal(443, FleetMunitions.SortieLoad(Slot(2.45751619f, 99, 2000), w.Tuning));
            w.Tuning.MunitionSortieDuels = 0;
            Assert.Equal(99, FleetMunitions.SortieLoad(Slot(2.45751619f, 99, 2000), w.Tuning));
        }

        [Fact]
        public void Arm_DrawsTheEstimatedSortieNotTheTurretInventory()
        {
            WorldModel w = World();
            AddNode(w, "N1", "RVN", new Vec3(0, 0, 0)).Inventory[Shell] = 1000;
            PendingFleetAction guard = Fleet(ActionKind.Guard, Artillery, "N1");

            FleetMunitions.Arm(ref guard, w, w.Tuning, new List<string>());

            Assert.Equal(222, guard.Munitions[Shell]);
            Assert.Equal(1000 - 222, w.Graph.Nodes["N1"].Inventory[Shell]);
        }

        [Fact]
        public void Duel_AnArtilleryLoadLastsTheWholeDuel()
        {
            // With the old turret-inventory load (99) the artillery ran dry inside T2; sized for a
            // duel it fires at full Dps through all three turns.
            WorldModel w = World();
            var fleets = new List<FactionState> { new FactionState { Tag = "RVN" } };
            fleets[0].PendingFleets.Add(new PendingFleetAction
            {
                Kind = ActionKind.Guard, ActorTag = "RVN", ShipPrefabId = Artillery, ConvoySize = 1,
                MunitionsArmed = true, Munitions = new Dictionary<string, long> { { Shell, 222 } },
            });
            DuelMunitions side = DuelMunitions.ForSide(fleets, new[] { (0, 0) }, f => f.WeaponBands, null, 1.0, w, w.Tuning);

            Assert.Equal(41777.79, side.Fire(2000), 0);
            Assert.Equal(41777.79, side.Fire(800), 0);
            Assert.Equal(41777.79, side.Fire(0), 0);
        }

        // ---- siege sizing and retreat ---------------------------------------------------------

        private static List<FleetStop> Siege(int dwells, string target, string home)
        {
            var stops = new List<FleetStop>();
            for (int i = 0; i < dwells; i++) stops.Add(new FleetStop { NodeId = target, Kind = FleetStopKind.Engage, DurationSeconds = 300 });
            stops.Add(new FleetStop { NodeId = home, Kind = FleetStopKind.Return });
            return stops;
        }

        [Fact]
        public void FightsPlanned_CountsTheItinerarysEngageDwells()
        {
            PendingFleetAction raid = Fleet(ActionKind.Raid, Gunship, "N1");
            raid.RemainingStops = Siege(3, "T", "N1");
            Assert.Equal(3, FleetMunitions.FightsPlanned(raid));

            raid.CurrentStopKind = FleetStopKind.Engage;
            raid.RemainingStops = Siege(2, "T", "N1");
            Assert.Equal(3, FleetMunitions.FightsPlanned(raid));   // the one it is on counts too

            Assert.Equal(1, FleetMunitions.FightsPlanned(Fleet(ActionKind.Guard, Gunship, "N1")));
        }

        [Fact]
        public void Arm_ARaidCarriesEverySiegeCycle_AGuardOneDuel()
        {
            WorldModel w = World();
            AddNode(w, "N1", "RVN", new Vec3(0, 0, 0)).Inventory[Shell] = 5000;
            PendingFleetAction raid = Fleet(ActionKind.Raid, Artillery, "N1");
            raid.RemainingStops = Siege(3, "T", "N1");
            PendingFleetAction guard = Fleet(ActionKind.Guard, Artillery, "N1");

            FleetMunitions.Arm(ref raid, w, w.Tuning, new List<string>());
            FleetMunitions.Arm(ref guard, w, w.Tuning, new List<string>());

            Assert.Equal(664, raid.Munitions[Shell]);    // 2.4575 x 30 x 3 turns x 3 dwells
            Assert.Equal(222, guard.Munitions[Shell]);   // one duel
        }

        [Fact]
        public void BeginRetreat_EndsTheDwellAndDropsTheSiege()
        {
            WorldModel w = World();
            PendingFleetAction raid = Fleet(ActionKind.Raid, Gunship, "N1");
            raid.CurrentStopKind = FleetStopKind.Engage;
            raid.EstimatedArrivalUtc = w.UtcNow.AddMinutes(4);
            raid.RemainingStops = Siege(2, "T", "N1");

            Assert.True(PendingFleetResolver.BeginRetreat(ref raid, w.UtcNow, w.Tuning, "out_of_ammo"));

            Assert.Equal("out_of_ammo", raid.RetreatReason);
            Assert.Equal(w.UtcNow, raid.EstimatedArrivalUtc);
            Assert.Equal(FleetStopKind.Return, Assert.Single(raid.RemainingStops).Kind);
            Assert.False(PendingFleetResolver.BeginRetreat(ref raid, w.UtcNow, w.Tuning, "out_of_ammo"));   // once
        }

        [Fact]
        public void BeginRetreat_AGuardsDutyWindowEnds_AndATransitIsLeftAlone()
        {
            WorldModel w = World();
            PendingFleetAction guard = Fleet(ActionKind.Guard, Gunship, "N1");
            guard.DepartedUtc = w.UtcNow.AddMinutes(-2);
            guard.EstimatedArrivalUtc = w.UtcNow.AddMinutes(-1);
            Assert.True(guard.IsActiveGuard(w.UtcNow, w.Tuning));

            Assert.True(PendingFleetResolver.BeginRetreat(ref guard, w.UtcNow, w.Tuning, "out_of_ammo"));
            Assert.False(guard.IsActiveGuard(w.UtcNow, w.Tuning));

            PendingFleetAction flying = Fleet(ActionKind.Raid, Gunship, "N1");
            flying.CurrentStopKind = FleetStopKind.Service;
            flying.EstimatedArrivalUtc = w.UtcNow.AddMinutes(3);
            Assert.False(PendingFleetResolver.BeginRetreat(ref flying, w.UtcNow, w.Tuning, "out_of_ammo"));
            Assert.Null(flying.RetreatReason);
        }

        private static (List<FactionState> states, List<string> log) EngageLegResolves(WorldModel w, PendingFleetAction raid, bool withGuard)
        {
            var stDefender = new FactionState { Tag = "MERC" };
            var stRaider = new FactionState { Tag = "RVN" };
            if (withGuard)
                stDefender.PendingFleets.Add(new PendingFleetAction
                {
                    Kind = ActionKind.Guard, ActorTag = "MERC", TargetNodeId = "MERC1",
                    DepartedUtc = w.UtcNow.AddMinutes(-5), EstimatedArrivalUtc = w.UtcNow.AddMinutes(-5),
                    Resolved = true, WeaponBands = new List<WeaponBand> { new WeaponBand { Dps = 500, RangeM = 2000 } },
                });
            stRaider.PendingFleets.Add(raid);
            var states = new List<FactionState> { stDefender, stRaider };
            var log = new List<string>();
            PendingFleetResolver.ResolveArrivals(states, w, w.Tuning, new FixedRandom(0.5), log, null);
            return (states, log);
        }

        private static PendingFleetAction RaidOnItsEngageLeg(WorldModel w, int moreDwells)
        {
            return new PendingFleetAction
            {
                Kind = ActionKind.Raid, ActorTag = "RVN", TargetTag = "MERC", TargetNodeId = "MERC1",
                OriginNodeId = "RVN1", ReturnNodeId = "RVN1", FleetId = "RAID02",
                OriginPosKm = new Vec3(0, 0, 0), TargetPosKm = new Vec3(0, 0, 0),
                DepartedUtc = w.UtcNow.AddMinutes(-5), EstimatedArrivalUtc = w.UtcNow,
                CurrentStopKind = FleetStopKind.Engage, RemainingStops = Siege(moreDwells, "MERC1", "RVN1"),
                ShipPrefabId = Gunship, ConvoySize = 1,
                WeaponBands = new List<WeaponBand> { new WeaponBand { Dps = 100, RangeM = 2000 } },
            };
        }

        [Fact]
        public void ARetreatingRaid_ForfeitsItsFight_AndIsNotDuelledLeaving()
        {
            WorldModel w = World();
            AddNode(w, "MERC1", "MERC", new Vec3(0, 0, 0));
            AddNode(w, "RVN1", "RVN", new Vec3(0, 0, 0));
            PendingFleetAction raid = RaidOnItsEngageLeg(w, 0);
            raid.MunitionsArmed = true;
            raid.Munitions = new Dictionary<string, long> { { Nato, 0 } };
            raid.RetreatReason = "out_of_ammo";

            var result = EngageLegResolves(w, raid, withGuard: true);
            string log = string.Join("\n", result.log);

            Assert.Contains("FLEET_RETREATED [RAID02] RVN kind=Raid @MERC1 reason=out_of_ammo", log);
            Assert.DoesNotContain("RAID_RESOLVED", log);
            Assert.DoesNotContain("GUARD_INTERCEPT", log);
            Assert.DoesNotContain("RAID_BREAKS_GUARD", log);
            Assert.Equal(0.8, w.Graph.Nodes["MERC1"].HoldStrength);   // nothing stripped
        }

        [Fact]
        public void ARaidThatEmptiedItsMagazines_BreaksOffTheSiege()
        {
            WorldModel w = World();
            AddNode(w, "MERC1", "MERC", new Vec3(0, 0, 0));
            AddNode(w, "RVN1", "RVN", new Vec3(0, 0, 0));
            PendingFleetAction raid = RaidOnItsEngageLeg(w, 2);
            raid.MunitionsArmed = true;
            raid.Munitions = new Dictionary<string, long> { { Nato, 0 } };

            var result = EngageLegResolves(w, raid, withGuard: false);

            Assert.Contains("siege_broken_off dropped=2 out_of_ammo", string.Join("\n", result.log));
        }

        [Fact]
        public void ARaidWithAmmunitionLeft_HoldsTheSiege()
        {
            // The control: same raid, magazines to spare, keeps its remaining dwells.
            WorldModel w = World();
            AddNode(w, "MERC1", "MERC", new Vec3(0, 0, 0));
            AddNode(w, "RVN1", "RVN", new Vec3(0, 0, 0));
            PendingFleetAction raid = RaidOnItsEngageLeg(w, 2);
            raid.MunitionsArmed = true;
            raid.Munitions = new Dictionary<string, long> { { Nato, 500 } };

            var result = EngageLegResolves(w, raid, withGuard: false);
            string log = string.Join("\n", result.log);

            Assert.DoesNotContain("siege_broken_off", log);
            Assert.Contains("siege_holds", log);
        }

        // ---- shortfall demand -------------------------------------------------------------------

        private static bool TryDemand(WorldModel w, string kind, string node, out DemandEntry entry)
        {
            return w.Demand.TryGet("RVN", kind, node, null, out entry);
        }

        [Fact]
        public void ShortCombatDeparture_AsksForTheMissingMagazinesAtItsNode()
        {
            WorldModel w = World();
            AddNode(w, "N1", "RVN", new Vec3(0, 0, 0)).Inventory[Nato] = 10;
            PendingFleetAction guard = Fleet(ActionKind.Guard, Gunship, "N1");
            var log = new List<string>();

            FleetMunitions.Arm(ref guard, w, w.Tuning, log);

            DemandEntry need, item;
            Assert.True(TryDemand(w, DemandRegister.NeedKind(Nato), "N1", out need));
            Assert.Equal(14, need.Quantity);                       // 24 wanted, 10 drawn
            Assert.Equal(DemandClass.Fuel, need.Class);
            Assert.True(TryDemand(w, DemandRegister.ItemKind(Nato), "N1", out item));
            Assert.Equal(24, item.Quantity);                       // gross: MatchVectors nets stock
            Assert.Equal(DemandClass.Fuel, item.Class);
            Assert.Equal(w.UtcNow.AddMinutes(60), item.ExpiresUtc);
            Assert.Contains(" demanded=1", Assert.Single(log));
        }

        [Fact]
        public void FullDeparture_AsksForNothing()
        {
            WorldModel w = World();
            AddNode(w, "N1", "RVN", new Vec3(0, 0, 0)).Inventory[Nato] = 100;
            PendingFleetAction guard = Fleet(ActionKind.Guard, Gunship, "N1");

            FleetMunitions.Arm(ref guard, w, w.Tuning, new List<string>());

            DemandEntry any;
            Assert.False(TryDemand(w, DemandRegister.NeedKind(Nato), "N1", out any));
            Assert.False(TryDemand(w, DemandRegister.ItemKind(Nato), "N1", out any));
        }

        [Fact]
        public void ShortNonCombatDeparture_AsksForNothing()
        {
            // A convoy flies short whenever combat holds the stock; that is the priority working,
            // not a supply gap.
            WorldModel w = World();
            SpatialNode node = AddNode(w, "N1", "RVN", new Vec3(0, 0, 0));
            node.Inventory[Nato] = 24;
            node.ShipStock[Gunship] = 1;
            PendingFleetAction trade = Fleet(ActionKind.Trade, Freighter, "N1");

            FleetMunitions.Arm(ref trade, w, w.Tuning, new List<string>());

            DemandEntry any;
            Assert.False(TryDemand(w, DemandRegister.NeedKind(Nato), "N1", out any));
        }

        [Fact]
        public void ShortDepartureFromAForeignNode_AsksForNothing()
        {
            WorldModel w = World();
            AddNode(w, "N1", "MERC", new Vec3(0, 0, 0));
            PendingFleetAction raid = Fleet(ActionKind.Raid, Gunship, "N1");

            FleetMunitions.Arm(ref raid, w, w.Tuning, new List<string>());

            DemandEntry any;
            Assert.False(w.Demand.TryGet("RVN", DemandRegister.NeedKind(Nato), "N1", null, out any));
            Assert.False(w.Demand.TryGet("MERC", DemandRegister.NeedKind(Nato), "N1", null, out any));
        }

        [Fact]
        public void ShortfallDemand_NeverLowersARowAlreadyThere()
        {
            WorldModel w = World();
            AddNode(w, "N1", "RVN", new Vec3(0, 0, 0));
            w.Demand.Post(new DemandEntry
            {
                FactionTag = "RVN", Kind = DemandRegister.ItemKind(Nato), NodeId = "N1",
                ExpiresUtc = w.UtcNow.AddHours(3), Quantity = 500, Class = DemandClass.Catalog,
            });
            w.Demand.Post(DemandEntry.ForNeed("RVN", Nato, "N1", w.UtcNow.AddMinutes(5), 40, DemandClass.Fuel));
            PendingFleetAction guard = Fleet(ActionKind.Guard, Gunship, "N1");

            FleetMunitions.Arm(ref guard, w, w.Tuning, new List<string>());

            DemandEntry item, need;
            Assert.True(TryDemand(w, DemandRegister.ItemKind(Nato), "N1", out item));
            Assert.Equal(500, item.Quantity);                     // untouched...
            Assert.Equal(DemandClass.Catalog, item.Class);        // ...and not restamped
            Assert.True(TryDemand(w, DemandRegister.NeedKind(Nato), "N1", out need));
            Assert.Equal(40, need.Quantity);                      // the larger need stands
            Assert.Equal(w.UtcNow.AddMinutes(60), need.ExpiresUtc);
        }

        [Fact]
        public void ShortfallDemand_ZeroMinutesPostsNothing()
        {
            WorldModel w = World();
            w.Tuning.MunitionShortfallDemandMinutes = 0;
            AddNode(w, "N1", "RVN", new Vec3(0, 0, 0));
            PendingFleetAction guard = Fleet(ActionKind.Guard, Gunship, "N1");
            var log = new List<string>();

            FleetMunitions.Arm(ref guard, w, w.Tuning, log);

            DemandEntry any;
            Assert.False(TryDemand(w, DemandRegister.NeedKind(Nato), "N1", out any));
            Assert.DoesNotContain("demanded=", Assert.Single(log));
        }

        // ---- standing reserve -------------------------------------------------------------------

        private static int PostReserve(WorldModel w, SpatialNode node, IDictionary<string, DemandEntry> rows = null)
        {
            var ctx = new LiveProductionExecutionContext(w, new List<string>());
            return FleetMunitions.PostReserveForNode("RVN", node, w.PrefabCatalogue, ctx, w.Tuning,
                w.UtcNow.AddMinutes(10), rows, new Dictionary<string, Dictionary<string, long>>());
        }

        private static SpatialNode FoundedWithGunships(WorldModel w, int gunships, long stock)
        {
            SpatialNode node = AddNode(w, "N1", "RVN", new Vec3(0, 0, 0));
            node.StableStationId = 42;
            node.ShipStock[Gunship] = gunships;
            if (stock > 0) node.Inventory[Nato] = stock;
            return node;
        }

        [Fact]
        public void Reserve_AsksForAFullLoadPerParkedCombatHull()
        {
            WorldModel w = World();
            SpatialNode node = FoundedWithGunships(w, 2, 10);

            Assert.Equal(1, PostReserve(w, node));

            DemandEntry need, item;
            Assert.True(TryDemand(w, DemandRegister.NeedKind(Nato), "N1", out need));
            Assert.Equal(2 * 24 - 10, need.Quantity);
            Assert.Equal(DemandClass.Fuel, need.Class);
            Assert.True(TryDemand(w, DemandRegister.ItemKind(Nato), "N1", out item));
            Assert.Equal(2 * 24, item.Quantity);                   // gross
        }

        [Fact]
        public void Reserve_ScalesWithTheLoadsSetting()
        {
            WorldModel w = World();
            w.Tuning.MunitionReserveLoads = 2.0;
            SpatialNode node = FoundedWithGunships(w, 1, 0);

            PostReserve(w, node);

            DemandEntry item;
            Assert.True(TryDemand(w, DemandRegister.ItemKind(Nato), "N1", out item));
            Assert.Equal(48, item.Quantity);
        }

        [Fact]
        public void Reserve_ANodeHoldingItsTargetAsksNothing()
        {
            WorldModel w = World();
            SpatialNode node = FoundedWithGunships(w, 1, 24);
            Assert.Equal(0, PostReserve(w, node));
            DemandEntry any;
            Assert.False(TryDemand(w, DemandRegister.NeedKind(Nato), "N1", out any));
        }

        [Fact]
        public void Reserve_NothingForAnUnfoundedNode_ModeOff_OrZeroLoads()
        {
            WorldModel w = World();
            SpatialNode node = FoundedWithGunships(w, 1, 0);
            node.StableStationId = 0;
            Assert.Equal(0, PostReserve(w, node));

            node.StableStationId = 42;
            w.Tuning.MunitionReserveLoads = 0;
            Assert.Equal(0, PostReserve(w, node));

            w.Tuning.MunitionReserveLoads = 1.0;
            w.Tuning.MunitionDrawMode = MunitionDrawModes.Off;
            Assert.Equal(0, PostReserve(w, node));

            DemandEntry any;
            Assert.False(TryDemand(w, DemandRegister.NeedKind(Nato), "N1", out any));
        }

        [Fact]
        public void Reserve_OnlyCombatHullsCount()
        {
            // An unarmed hauler parked at the node asks for no ammunition.
            WorldModel w = World();
            SpatialNode node = AddNode(w, "N1", "RVN", new Vec3(0, 0, 0));
            node.StableStationId = 42;
            node.ShipStock["Barge"] = 3;
            Assert.Equal(0, PostReserve(w, node));
        }

        [Fact]
        public void Reserve_LeavesACoveringItemRowAlone()
        {
            WorldModel w = World();
            SpatialNode node = FoundedWithGunships(w, 1, 0);
            var catalogRow = new DemandEntry
            {
                FactionTag = "RVN", Kind = DemandRegister.ItemKind(Nato), NodeId = "N1",
                ExpiresUtc = w.UtcNow.AddHours(3), Quantity = 500, Class = DemandClass.Catalog,
            };
            w.Demand.Post(catalogRow);
            var rows = new Dictionary<string, DemandEntry> { { "N1|" + catalogRow.Kind, catalogRow } };

            PostReserve(w, node, rows);

            DemandEntry item, need;
            Assert.True(TryDemand(w, DemandRegister.ItemKind(Nato), "N1", out item));
            Assert.Equal(500, item.Quantity);
            Assert.Equal(DemandClass.Catalog, item.Class);
            Assert.True(TryDemand(w, DemandRegister.NeedKind(Nato), "N1", out need));
            Assert.Equal(24, need.Quantity);                      // the need row still stands
        }

        // ---- returning ------------------------------------------------------------------------

        [Fact]
        public void Credit_ReturnsWhatIsAboard_OnceAndNeverMore()
        {
            WorldModel w = World();
            SpatialNode home = AddNode(w, "N1", "RVN", new Vec3(0, 0, 0));
            PendingFleetAction raid = Fleet(ActionKind.Raid, Gunship, "N1");
            raid.MunitionsArmed = true;
            raid.Munitions = new Dictionary<string, long> { { Nato, 17 } };

            Assert.Equal(17, FleetMunitions.Credit(ref raid, home, 1, w, null));
            Assert.Equal(0, FleetMunitions.Credit(ref raid, home, 1, w, null));   // a second path returns nothing
            Assert.Equal(17, Stock(w, "N1"));
        }

        [Fact]
        public void Credit_PartOfASquadron_ReturnsOnlyTheLandedShare()
        {
            WorldModel w = World();
            SpatialNode home = AddNode(w, "N1", "RVN", new Vec3(0, 0, 0));
            PendingFleetAction raid = Fleet(ActionKind.Raid, Gunship, "N1");
            raid.Squadron = new List<string> { Gunship, Gunship, Gunship, Gunship };
            raid.MunitionsArmed = true;
            raid.Munitions = new Dictionary<string, long> { { Nato, 40 } };

            FleetMunitions.Credit(ref raid, home, 2, w, null);

            Assert.Equal(20, Stock(w, "N1"));
        }

        [Fact]
        public void Credit_NeverArmed_ReturnsNothing()
        {
            WorldModel w = World();
            SpatialNode home = AddNode(w, "N1", "RVN", new Vec3(0, 0, 0));
            PendingFleetAction raid = Fleet(ActionKind.Raid, Gunship, "N1");

            Assert.Equal(0, FleetMunitions.Credit(ref raid, home, 1, w, null));
            Assert.Equal(0, Stock(w, "N1"));
        }

        [Fact]
        public void ApplyObserved_CannotRaiseTheLoad_AndAMissingKeyIsSpent()
        {
            // A prefab spawns with its own magazines; a read of the live grid that finds more than
            // the fleet drew must not hand the surplus back.
            PendingFleetAction raid = Fleet(ActionKind.Raid, Gunship, "N1");
            raid.MunitionsArmed = true;
            raid.Munitions = new Dictionary<string, long> { { Nato, 10 }, { "Missile200mm", 4 } };

            long spent = FleetMunitions.ApplyObserved(ref raid,
                new Dictionary<string, long> { { Nato, 50 } });

            Assert.Equal(10, raid.Munitions[Nato]);
            Assert.Equal(0, raid.Munitions["Missile200mm"]);
            Assert.Equal(4, spent);
        }

        // ---- the duel ---------------------------------------------------------------------------

        private static (List<FactionState> states, List<string> log) RaidOnWeakGuard(WorldModel w, Dictionary<string, long> raidLoad)
        {
            var stDefender = new FactionState { Tag = "MERC" };
            var stRaider = new FactionState { Tag = "RVN" };
            AddNode(w, "MERC1", "MERC", new Vec3(0, 0, 0));
            AddNode(w, "RVN1", "RVN", new Vec3(0, 0, 0));
            DateTime now = w.UtcNow;
            stDefender.PendingFleets.Add(new PendingFleetAction
            {
                Kind = ActionKind.Guard, ActorTag = "MERC", TargetNodeId = "MERC1",
                DepartedUtc = now.AddMinutes(-5), EstimatedArrivalUtc = now.AddMinutes(-5),
                Resolved = true, WeaponBands = new List<WeaponBand> { new WeaponBand { Dps = 1, RangeM = 2000 } },
            });
            var raid = new PendingFleetAction
            {
                Kind = ActionKind.Raid, ActorTag = "RVN", TargetTag = "MERC", TargetNodeId = "MERC1",
                OriginNodeId = "RVN1", ReturnNodeId = "RVN1",
                OriginPosKm = new Vec3(0, 0, 0), TargetPosKm = new Vec3(0, 0, 0),
                DepartedUtc = now, EstimatedArrivalUtc = now,
                ShipPrefabId = Gunship, ConvoySize = 1, FleetId = "RAID01",
                WeaponBands = new List<WeaponBand> { new WeaponBand { Dps = 100, RangeM = 2000 } },
            };
            if (raidLoad != null)
            {
                raid.MunitionsArmed = true;
                raid.Munitions = raidLoad;
            }
            stRaider.PendingFleets.Add(raid);
            var states = new List<FactionState> { stDefender, stRaider };
            var log = new List<string>();
            PendingFleetResolver.ResolveArrivals(states, w, w.Tuning, new FixedRandom(0.5), log, null);
            return (states, log);
        }

        [Fact]
        public void Duel_ArmedWithNothing_LandsNoDamage()
        {
            WorldModel w = World();
            var result = RaidOnWeakGuard(w, new Dictionary<string, long> { { Nato, 0 } });
            string log = string.Join("\n", result.log);

            // Every gun reaches 2000 m, so both sides hold the fight there every turn.
            Assert.Contains("T1(2000m set=both) atk=0 ", log);
            Assert.Contains("T3(2000m set=both) atk=0 ", log);
            Assert.DoesNotContain("GUARD_INTERCEPT", log);   // it cannot beat even a 1-Dps guard...
        }

        [Fact]
        public void Duel_NeverArmedRaid_FiresWithoutLimit_AsBefore()
        {
            WorldModel w = World();
            var result = RaidOnWeakGuard(w, null);
            Assert.Contains("T1(2000m set=both) atk=35", string.Join("\n", result.log));
        }

        [Fact]
        public void Duel_FiresOnlyWhatFinishesTheTarget_AndTheRestComesHome()
        {
            // A full turn is 0.1 magazines/s x 30 s = 3 magazines for 35 damage. The 1-Dps guard
            // needs 1 / (0.35 x 0.8) = 3.57 Dps at the lowest roll: 3.6% of the volley, 0.11 of a
            // magazine, which opens one. The guard still dies in T1 and 23 of the 24 come home.
            WorldModel w = World();
            var result = RaidOnWeakGuard(w, new Dictionary<string, long> { { Nato, 24 } });
            string log = string.Join("\n", result.log);

            Assert.Contains("T1(2000m set=both) atk=1 ", log);
            Assert.Contains("defence=Destroyed", log);
            // Home already, or still aboard a raid holding its dwell: either way 23 are left.
            long aboard = result.states[1].PendingFleets
                .Where(f => f.Munitions != null).Sum(f => f.Munitions.Values.Sum());
            Assert.Equal(23, Stock(w, "RVN1") + aboard);
        }

        // ---- target-sized fire ----------------------------------------------------------------

        [Fact]
        public void ShareToFinish_SizesTheVolleyForTheLowestRoll()
        {
            FactionTuning t = World().Tuning;   // CombatBaseDamageFraction 0.35, CombatVariance 0.2
            // 28 capacity needs 28 / 0.28 = 100 Dps at the lowest roll: a tenth of a 1000-Dps volley.
            Assert.Equal(0.1, DuelMunitions.ShareToFinish(0, 1000, 28, t), 5);
            Assert.True(DuelMunitions.ShareToFinish(0, 1000, 28, t) * 1000 * 0.35 * 0.8 >= 28);
            // Free fire counts first: 60 of the 100 needed costs nothing.
            Assert.Equal(0.04, DuelMunitions.ShareToFinish(60, 1000, 28, t), 5);
            Assert.Equal(0.0, DuelMunitions.ShareToFinish(100.5, 1000, 28, t));
            // More than the volley can do, or a dead target, or nothing armed.
            Assert.Equal(1.0, DuelMunitions.ShareToFinish(0, 1000, 5000, t));
            Assert.Equal(0.0, DuelMunitions.ShareToFinish(0, 1000, 0, t));
            Assert.Equal(1.0, DuelMunitions.ShareToFinish(0, 0, 28, t));
        }

        [Fact]
        public void Fire_AShareSpendsThatShare_AndLandsThatShare()
        {
            WorldModel w = World();
            var fleets = new List<FactionState> { new FactionState { Tag = "RVN" } };
            fleets[0].PendingFleets.Add(new PendingFleetAction
            {
                Kind = ActionKind.Raid, ActorTag = "RVN", ShipPrefabId = Gunship, ConvoySize = 10,
                MunitionsArmed = true, Munitions = new Dictionary<string, long> { { Nato, 240 } },
            });
            DuelMunitions side = DuelMunitions.ForSide(fleets, new[] { (0, 0) }, f => f.WeaponBands, null, 1.0, w, w.Tuning);

            Assert.Equal(1000.0, side.ArmedDps(2000), 6);
            Assert.Equal(0.0, side.FreeDps(2000), 6);
            Assert.Equal(250.0, side.Fire(2000, 0.25), 6);    // a quarter of 10 x 100 Dps
            Assert.Equal(1000.0, side.Fire(2000), 6);         // then a full turn: 30 magazines
            Assert.Equal(38, side.Commit(fleets, w, null));    // 7.5 + 30, the opened one counted
            Assert.Equal(202, fleets[0].PendingFleets[0].Munitions[Nato]);
        }

        [Fact]
        public void Fire_AHoldUnderOneTurn_StillLandsTheSameDamagePerMagazine()
        {
            // 10 gunships ask 30 magazines a turn and hold 6: they can fire a fifth of their 1000 Dps.
            // A 27-capacity target needs 96.4 Dps at the lowest roll, 48% of that fifth: 2.9 magazines,
            // the third one opened.
            WorldModel w = World();
            var armed = ArmedSide(w, Gunship, 10, 6);
            Assert.Equal(200.0, armed.side.ArmedDps(2000), 3);   // 0.1f magazines/s in float
            double share = DuelMunitions.ShareToFinish(0, armed.side.ArmedDps(2000), 27, w.Tuning);
            Assert.Equal(27 / 0.28, armed.side.Fire(2000, share), 3);
            Assert.Equal(3, armed.side.Commit(armed.states, w, null));
        }

        private static ShipDuel.Result DuelOf(WorldModel w, DuelMunitions attacker, List<WeaponBand> attackerBands,
                                              DuelMunitions defender, List<WeaponBand> defenderBands, long flat)
        {
            return ShipDuel.Fight(attackerBands, defenderBands, flat, w.Tuning, new FixedRandom(0.5), attacker, defender,
                                  false, new DuelStance { Mobility = 1 }, new DuelStance { Mobility = 1 });
        }

        private static (List<FactionState> states, DuelMunitions side) ArmedSide(WorldModel w, string prefab, int hulls, long load)
        {
            var states = new List<FactionState> { new FactionState { Tag = "RVN" } };
            states[0].PendingFleets.Add(new PendingFleetAction
            {
                Kind = ActionKind.Raid, ActorTag = "RVN", ShipPrefabId = prefab, ConvoySize = hulls,
                MunitionsArmed = true, Munitions = new Dictionary<string, long> { { Nato, load } },
            });
            return (states, DuelMunitions.ForSide(states, new[] { (0, 0) }, f => f.WeaponBands, null, 1.0, w, w.Tuning));
        }

        [Fact]
        public void Duel_ATargetTheVolleyCannotFinish_TakesTheFullVolley_AsBefore()
        {
            WorldModel w = World();
            var armed = ArmedSide(w, Gunship, 1, 24);
            var guns = new List<WeaponBand> { new WeaponBand { Dps = 100, RangeM = 2000 } };
            var wall = new List<WeaponBand> { new WeaponBand { Dps = 10000, RangeM = 2000 } };

            ShipDuel.Result r = DuelOf(w, armed.side, guns, null, wall, 0);

            Assert.StartsWith("T1(2000m) atk=35 ", r.TurnSummary);   // 100 x 0.35, the whole volley
            Assert.True(r.AttackerDestroyed);
            Assert.Equal(3, armed.side.Commit(armed.states, w, null));
        }

        [Fact]
        public void Duel_TheDefenderAlsoFiresOnlyWhatFinishesTheAttacker()
        {
            WorldModel w = World();
            var armed = ArmedSide(w, Gunship, 1, 24);
            var guns = new List<WeaponBand> { new WeaponBand { Dps = 100, RangeM = 2000 } };
            var pest = new List<WeaponBand> { new WeaponBand { Dps = 1, RangeM = 2000 } };

            ShipDuel.Result r = DuelOf(w, null, pest, armed.side, guns, 0);

            Assert.True(r.AttackerDestroyed);
            Assert.Contains("def=1", r.TurnSummary);
            Assert.Equal(1, armed.side.Commit(armed.states, w, null));   // 0.11 of a magazine, opened
        }

        [Fact]
        public void Duel_AStationFloorThatFinishesTheAttacker_SpendsNoMagazine()
        {
            // The floor's 10 Dps is free fire, and alone is more than the 3.57 the 1-Dps attacker needs.
            WorldModel w = World();
            var armed = ArmedSide(w, Gunship, 1, 24);
            var guns = new List<WeaponBand> { new WeaponBand { Dps = 100, RangeM = 2000 } };
            var pest = new List<WeaponBand> { new WeaponBand { Dps = 1, RangeM = 2000 } };

            ShipDuel.Result r = DuelOf(w, null, pest, armed.side, guns, 10);

            Assert.True(r.AttackerDestroyed);
            Assert.Equal(0, armed.side.Commit(armed.states, w, null));
        }

        /// <summary>
        /// Production, 2026-12-16 08:33–08:56 UTC: NBS raid 844CCE, 700 F16x, left N010 with 27,813 of
        /// the 72,100 NATO magazines its three planned fights asked for, and met one Wakizashi guard,
        /// then two, then the SPRT station (24 Dps, the launch's wantDps). Each fight ended in T1 at
        /// 800 m (the logged plan). The full volley the old duel fired spent 12,001 magazines on each
        /// guard and the last 3,811 on the station; the target-sized volley spends 111, 222 and 1.
        /// Shields are left out: the logged figures do not carry them.
        /// </summary>
        [Fact]
        public void Raid844CCE_SpendsWhatItsTargetsTook()
        {
            WorldModel w = World();
            w.Tuning.CombatRangeBracketsM = new[] { 800.0, 800.0, 800.0 };
            var raid = ArmedSide(w, F16x, 700, 27813);
            var raidBands = new List<WeaponBand> { new WeaponBand { Dps = 7200 * 700, RangeM = 800 } };
            List<WeaponBand> oneGuard = w.PrefabCatalogue.WeaponBands(Wakizashi).ToList();
            List<WeaponBand> twoGuards = oneGuard.Select(b => new WeaponBand { Dps = b.Dps * 2, RangeM = b.RangeM }).ToList();

            // Before: the old turn, every gun in range firing in full.
            var before = ArmedSide(w, F16x, 700, 27813);
            var spentBefore = new List<long>();
            for (int fight = 0; fight < 3; fight++)
            {
                before.side.Fire(800);
                spentBefore.Add(before.side.Commit(before.states, w, null));
                before = (before.states, DuelMunitions.ForSide(before.states, new[] { (0, 0) }, f => f.WeaponBands, null, 1.0, w, w.Tuning));
            }
            // A turn is 0.5714286f x 30 x 700 = 12,000.0008 magazines in float, and an opened magazine counts.
            Assert.Equal(new long[] { 12001, 12001, 3811 }, spentBefore);

            // After: the duel as it now runs.
            var spentAfter = new List<long>();
            var targets = new[] { (oneGuard, 0L), (twoGuards, 0L), (new List<WeaponBand>(), 24L) };
            foreach (var target in targets)
            {
                var side = DuelMunitions.ForSide(raid.states, new[] { (0, 0) }, f => f.WeaponBands, null, 1.0, w, w.Tuning);
                ShipDuel.Result r = DuelOf(w, side, raidBands, null, target.Item1, target.Item2);
                Assert.True(r.DefenderDestroyed);
                Assert.Equal(1.0, r.AttackerRatio, 2);
                spentAfter.Add(side.Commit(raid.states, w, null));
            }
            Assert.Equal(new long[] { 111, 222, 1 }, spentAfter);
            Assert.Equal(27813 - 334, raid.states[0].PendingFleets[0].Munitions[Nato]);

            // The loads: three planned fights in full, against one magazine per gun once the target is scouted.
            var hulls = Enumerable.Repeat(F16x, 700).ToList();
            WorldModel kw = World();
            Assert.Equal(72100, FleetMunitions.FullLoad(kw.PrefabCatalogue, hulls, kw.Tuning, 3)[Nato]);
            var known = KnownTargetRaid(kw, F16x, 700, 13021.57f, 1);
            double expected;
            double scale = FleetMunitions.TargetLoadScale(known.raid, hulls, 3, kw, kw.Tuning, known.actor, out expected);
            Assert.Equal(0.013841, scale, 5);
            Assert.Equal(5600, FleetMunitions.TargetLoad(kw.PrefabCatalogue, hulls, kw.Tuning, 3, scale)[Nato]);
        }

        // ---- target-sized loads ---------------------------------------------------------------

        private static (FactionState actor, PendingFleetAction raid) KnownTargetRaid(WorldModel w, string prefab, int hulls,
                                                                                     float knownDps, double ageHours)
        {
            var actor = new FactionState { Tag = "RVN" };
            AddNode(w, "RVN1", "RVN", new Vec3(0, 0, 0)).Inventory[Nato] = 1000000;
            SpatialNode target = AddNode(w, "MERC1", "MERC", new Vec3(0, 0, 100));
            if (knownDps >= 0)
                actor.Knowledge.Touch(target, w.UtcNow.AddHours(-ageHours), IntelTier.Armament, NodeStage.Settlement,
                                      TimeSpan.FromHours(72), new DefenceReading { Band = DefenceBand.Contested, Dps = knownDps });
            var raid = new PendingFleetAction
            {
                Kind = ActionKind.Raid, ActorTag = "RVN", OriginNodeId = "RVN1", TargetNodeId = "MERC1", TargetTag = "MERC",
                ShipPrefabId = prefab, ConvoySize = hulls, FleetId = "RAID02",
            };
            return (actor, raid);
        }

        [Fact]
        public void Arm_ARaidOnAKnownWeakTarget_TakesOneMagazinePerGun()
        {
            // 844CCE's shape: 700 F16x at a node known to hold one Wakizashi. A full load for one fight
            // is 35 a hull; the target needs 333 over the whole raid, so each hull takes one magazine
            // for each of its 8 guns.
            WorldModel w = World();
            var setup = KnownTargetRaid(w, F16x, 700, 13021.57f, 1);
            PendingFleetAction raid = setup.raid;
            var log = new List<string>();
            FleetMunitions.Arm(ref raid, w, w.Tuning, log, setup.actor);

            Assert.Equal(700 * 8, raid.Munitions[Nato]);
            Assert.Equal(35, FleetMunitions.FullLoad(w.PrefabCatalogue, new[] { F16x }, w.Tuning)[Nato]);
        }

        [Fact]
        public void Arm_ASmallRaidOnAKnownTarget_TakesWhatTheTargetNeeds_AboveOnePerGun()
        {
            // 10 F16x against one Wakizashi: 3 x 13,021.57 / 0.28 = 139,517 Dps-turns of 144,000 a full
            // fight sustains, 96.9% of 342.9 magazines: 333, above the 80 guns and below the 350 in full.
            WorldModel w = World();
            var setup = KnownTargetRaid(w, F16x, 10, 13021.57f, 1);
            PendingFleetAction raid = setup.raid;
            FleetMunitions.Arm(ref raid, w, w.Tuning, new List<string>(), setup.actor);
            Assert.Equal(333, raid.Munitions[Nato]);
        }

        [Fact]
        public void Arm_ASlotWhoseGunsWereNotCounted_KeepsItsInventoryAsTheLeast()
        {
            WorldModel w = World();
            var setup = KnownTargetRaid(w, Artillery, 1, 1f, 1);
            w.Graph.Nodes["RVN1"].Inventory[Shell] = 1000;
            PendingFleetAction raid = setup.raid;
            FleetMunitions.Arm(ref raid, w, w.Tuning, new List<string>(), setup.actor);
            Assert.Equal(99, raid.Munitions[Shell]);
        }

        [Fact]
        public void Arm_AKnownStrongerTarget_TakesThePartOfAFullLoadItNeeds()
        {
            // One Naginata artillery slot: 221.2 magazines a fight in full, 125,333 Dps-turns of fire.
            // 8000 Dps known, x3 safety at the lowest roll = 85,714: 68% of it, 152 magazines.
            WorldModel w = World();
            var setup = KnownTargetRaid(w, Artillery, 1, 8000f, 1);
            w.Graph.Nodes["RVN1"].Inventory[Shell] = 1000;
            PendingFleetAction raid = setup.raid;
            FleetMunitions.Arm(ref raid, w, w.Tuning, new List<string>(), setup.actor);

            Assert.Equal(152, raid.Munitions[Shell]);
            Assert.Equal(222, FleetMunitions.FullLoad(w.PrefabCatalogue, new[] { Artillery }, w.Tuning)[Shell]);
        }

        [Theory]
        [InlineData(-1f, 1.0)]       // no reading of the target's defence
        [InlineData(13021.57f, 80)]  // a reading older than IntelStaleAfterHours (72)
        public void Arm_ARaidWithNoFreshReading_TakesTheFullLoad(float knownDps, double ageHours)
        {
            WorldModel w = World();
            var setup = KnownTargetRaid(w, F16x, 10, knownDps, ageHours);
            PendingFleetAction raid = setup.raid;
            FleetMunitions.Arm(ref raid, w, w.Tuning, new List<string>(), setup.actor);
            Assert.Equal(10 * 35, raid.Munitions[Nato]);
        }

        [Fact]
        public void Arm_ARaidOnAStagingLeg_IsSizedToItsEngageStops()
        {
            // Dispatched with no target node yet (FLEET_DISPATCH targetNode=unknown): the siege it
            // queued names the node, and a node it knows nothing of keeps the full load.
            WorldModel w = World();
            var setup = KnownTargetRaid(w, F16x, 700, 13021.57f, 1);
            AddNode(w, "DARK1", "MERC", new Vec3(0, 0, 200));
            PendingFleetAction raid = setup.raid;
            raid.TargetNodeId = null;
            raid.RemainingStops = new List<FleetStop>
            {
                new FleetStop { NodeId = "MERC1", Kind = FleetStopKind.Service },
                new FleetStop { NodeId = "MERC1", Kind = FleetStopKind.Engage },
                new FleetStop { NodeId = "MERC1", Kind = FleetStopKind.Engage },
                new FleetStop { NodeId = "MERC1", Kind = FleetStopKind.Engage },
            };
            PendingFleetAction other = raid;
            other.RemainingStops = new List<FleetStop>(raid.RemainingStops) { new FleetStop { NodeId = "DARK1", Kind = FleetStopKind.Engage } };
            FleetMunitions.Arm(ref raid, w, w.Tuning, new List<string>(), setup.actor);
            FleetMunitions.Arm(ref other, w, w.Tuning, new List<string>(), setup.actor);

            Assert.Equal(700 * 8, raid.Munitions[Nato]);       // three fights: 997 wanted, 5,600 guns
            Assert.Equal(700 * 138, other.Munitions[Nato]);    // four fights in full: 34.29 x 4, rounded up
        }

        [Fact]
        public void Arm_AKnownNpcTarget_TakesOneMagazinePerGun_EvenWithPlayersInTheWorld()
        {
            WorldModel w = World();
            w.PlayerFactionTag = t => t == "PLY";
            var setup = KnownTargetRaid(w, F16x, 700, 13021.57f, 1);
            PendingFleetAction raid = setup.raid;
            var log = new List<string>();
            FleetMunitions.Arm(ref raid, w, w.Tuning, log, setup.actor);
            Assert.False(FleetMunitions.FightsAPlayer(raid, w));
            Assert.Equal(700 * 8, raid.Munitions[Nato]);
        }

        [Fact]
        public void Arm_AKnownPlayerOwnedTarget_FillsEveryGun()
        {
            // The same raid on a player's node: what the target needs (333) is under every gun's
            // inventory, so each hull takes the 32 its guns hold, still under the 35 of a full sortie.
            WorldModel w = World();
            w.PlayerFactionTag = t => t == "MERC";
            var setup = KnownTargetRaid(w, F16x, 700, 13021.57f, 1);
            PendingFleetAction raid = setup.raid;
            var log = new List<string>();
            FleetMunitions.Arm(ref raid, w, w.Tuning, log, setup.actor);
            Assert.True(FleetMunitions.FightsAPlayer(raid, w));
            Assert.Equal(700 * 32, raid.Munitions[Nato]);
        }

        /// <summary>An attack's load is written on departure even when the stock covers it, with the full sortie
        /// and the attacked faction beside it: production reads the sized load and the full guns from it.</summary>
        [Fact]
        public void AnAttacksLoad_IsWrittenOnDeparture_WithTheFullSortieBesideIt()
        {
            foreach (bool player in new[] { false, true })
            {
                WorldModel w = World();
                w.PlayerFactionTag = t => player && t == "MERC";
                var setup = KnownTargetRaid(w, F16x, 700, 13021.57f, 1);
                PendingFleetAction raid = setup.raid;
                var log = new List<string>();
                FleetMunitions.Arm(ref raid, w, w.Tuning, log, setup.actor);
                string line = Assert.Single(log);
                Assert.StartsWith("MUNITIONS_DRAWN [RAID02] RVN kind=Raid node=RVN1 ", line);
                Assert.EndsWith(player
                    ? " loaded=22400/22400 expected_dps=13022 full_guns full=24500 target=MERC"
                    : " loaded=5600/5600 expected_dps=13022 full=24500 target=MERC", line);
            }
        }

        [Fact]
        public void ShortfallDemand_FollowsTheLoadForTheTargetsOwner()
        {
            // 1,000 magazines at home: the NPC target's 5,600 and the player's 22,400 are each asked
            // for in full, gross, and the gap as a need.
            foreach (bool player in new[] { false, true })
            {
                WorldModel w = World();
                w.PlayerFactionTag = t => player && t == "MERC";
                var setup = KnownTargetRaid(w, F16x, 700, 13021.57f, 1);
                w.Graph.Nodes["RVN1"].Inventory[Nato] = 1000;
                PendingFleetAction raid = setup.raid;
                var log = new List<string>();
                FleetMunitions.Arm(ref raid, w, w.Tuning, log, setup.actor);

                long load = player ? 22400 : 5600;
                DemandEntry need, item;
                Assert.True(TryDemand(w, DemandRegister.NeedKind(Nato), "RVN1", out need));
                Assert.Equal(load - 1000, need.Quantity);
                Assert.True(TryDemand(w, DemandRegister.ItemKind(Nato), "RVN1", out item));
                Assert.Equal(load, item.Quantity);
                string line = Assert.Single(log, l => l.StartsWith("MUNITIONS_SHORT "));
                Assert.Contains(" loaded=1000/" + load, line);
                Assert.Equal(player, line.Contains(" expected_dps=13022 full_guns"));
            }
        }

        [Fact]
        public void Arm_APlayerOwnerKnownOnlyFromItsState_AlsoFillsEveryGun()
        {
            WorldModel w = World();
            var setup = KnownTargetRaid(w, F16x, 10, 1f, 1);
            w.TransitStates = new List<FactionState> { new FactionState { Tag = "MERC", IsPlayerFaction = true }, setup.actor };
            PendingFleetAction raid = setup.raid;
            FleetMunitions.Arm(ref raid, w, w.Tuning, new List<string>(), setup.actor);
            Assert.Equal(10 * 32, raid.Munitions[Nato]);
        }

        [Fact]
        public void Arm_APlayerBase_FillsEveryGun()
        {
            // A site raid on a player's base sized to its book's defence (no grids: 0 Dps).
            WorldModel w = World();
            var setup = KnownTargetRaid(w, F16x, 10, -1f, 1);
            setup.actor.PlayerSites.Add(new PlayerSite { SiteId = "SITE1" });
            PendingFleetAction raid = setup.raid;
            raid.TargetSiteId = "SITE1";
            var log = new List<string>();
            FleetMunitions.Arm(ref raid, w, w.Tuning, log, setup.actor);
            Assert.True(FleetMunitions.FightsAPlayer(raid, w));
            Assert.Equal(10 * 32, raid.Munitions[Nato]);
        }

        [Fact]
        public void Arm_ARaidWithStopsAtAnNpcAndAPlayerNode_FillsEveryGun()
        {
            // Two planned fights, both scouted: the NPC stop alone would take one magazine per gun,
            // the player's stop raises the least to every gun's inventory, under the 69 of two sorties.
            WorldModel w = World();
            w.PlayerFactionTag = t => t == "PLY";
            var setup = KnownTargetRaid(w, F16x, 700, 13021.57f, 1);
            SpatialNode player = AddNode(w, "PLY1", "PLY", new Vec3(0, 0, 200));
            setup.actor.Knowledge.Touch(player, w.UtcNow.AddHours(-1), IntelTier.Armament, NodeStage.Settlement,
                                        TimeSpan.FromHours(72), new DefenceReading { Band = DefenceBand.Contested, Dps = 100 });
            PendingFleetAction mixed = setup.raid;
            mixed.TargetNodeId = null;
            mixed.RemainingStops = new List<FleetStop>
            {
                new FleetStop { NodeId = "MERC1", Kind = FleetStopKind.Engage },
                new FleetStop { NodeId = "PLY1", Kind = FleetStopKind.Engage },
            };
            PendingFleetAction npcOnly = mixed;
            npcOnly.RemainingStops = new List<FleetStop>
            {
                new FleetStop { NodeId = "MERC1", Kind = FleetStopKind.Engage },
                new FleetStop { NodeId = "MERC1", Kind = FleetStopKind.Engage },
            };
            FleetMunitions.Arm(ref mixed, w, w.Tuning, new List<string>(), setup.actor);
            FleetMunitions.Arm(ref npcOnly, w, w.Tuning, new List<string>(), setup.actor);
            Assert.Equal(700 * 32, mixed.Munitions[Nato]);
            Assert.Equal(700 * 8, npcOnly.Munitions[Nato]);
        }

        [Fact]
        public void Arm_AnUnscoutedPlayerTarget_StillTakesTheFullSortie()
        {
            WorldModel w = World();
            w.PlayerFactionTag = t => t == "MERC";
            var setup = KnownTargetRaid(w, F16x, 10, -1f, 1);
            PendingFleetAction raid = setup.raid;
            FleetMunitions.Arm(ref raid, w, w.Tuning, new List<string>(), setup.actor);
            Assert.Equal(10 * 35, raid.Munitions[Nato]);
        }

        [Fact]
        public void Arm_AGuardTakesTheFullLoad_WhateverItKnows()
        {
            WorldModel w = World();
            var setup = KnownTargetRaid(w, F16x, 10, 1f, 1);
            PendingFleetAction guard = setup.raid;
            guard.Kind = ActionKind.Guard;
            FleetMunitions.Arm(ref guard, w, w.Tuning, new List<string>(), setup.actor);
            Assert.Equal(10 * 35, guard.Munitions[Nato]);
        }

        [Fact]
        public void Arm_FindsTheActorInTheTransitStates_WhenNoneIsGiven()
        {
            WorldModel w = World();
            var setup = KnownTargetRaid(w, F16x, 10, 1f, 1);
            w.TransitStates = new List<FactionState> { new FactionState { Tag = "MERC" }, setup.actor };
            PendingFleetAction raid = setup.raid;
            FleetMunitions.Arm(ref raid, w, w.Tuning, new List<string>());
            Assert.Equal(10 * 8, raid.Munitions[Nato]);
        }

        [Fact]
        public void Arm_ASafetyOfZero_TurnsTargetSizingOff()
        {
            WorldModel w = World();
            w.Tuning.MunitionTargetSafety = 0;
            var setup = KnownTargetRaid(w, F16x, 10, 1f, 1);
            PendingFleetAction raid = setup.raid;
            FleetMunitions.Arm(ref raid, w, w.Tuning, new List<string>(), setup.actor);
            Assert.Equal(10 * 35, raid.Munitions[Nato]);
        }

        [Fact]
        public void StandingReserve_StillCoversATargetSizedLoad()
        {
            // The reserve holds one full load per parked combat hull; a target-sized raid never asks more.
            WorldModel w = World();
            var setup = KnownTargetRaid(w, Artillery, 1, 8000f, 1);
            long reservePerHull = FleetMunitions.FullLoad(w.PrefabCatalogue, new[] { Artillery }, w.Tuning)[Shell];
            double expected;
            double scale = FleetMunitions.TargetLoadScale(setup.raid, new[] { Artillery }, 1, w, w.Tuning, setup.actor, out expected);
            Assert.Equal(8000, expected, 0);
            Assert.True(FleetMunitions.TargetLoad(w.PrefabCatalogue, new[] { Artillery }, w.Tuning, 1, scale)[Shell] <= reservePerHull);
            Assert.Equal(reservePerHull, FleetMunitions.TargetLoad(w.PrefabCatalogue, new[] { Artillery }, w.Tuning, 1, 1.0)[Shell]);
        }

        // ---- launchable loadout -----------------------------------------------------------------

        [Fact]
        public void RosterArmament_CountsTheShipsTheHomeStockArms_AndNamesTheShortMagazine()
        {
            WorldModel w = World();
            var owner = new FactionState { Tag = "RVN" };
            AddNode(w, "RVN1", "RVN", new Vec3(0, 0, 0)).Inventory[Nato] = 100;   // 4 gunship loads
            var roster = new FleetRoster { Id = "R-001", Duty = RosterDuty.Raid, Squadrons = 1, HomeNodeId = "RVN1" };
            roster.Slots.Add(new FleetRosterSlot { PrefabId = Gunship, Count = 6 });
            for (int i = 0; i < 6; i++)
                owner.Hulls.Add(new Hull { Serial = i + 1, PrefabId = Gunship, Where = "RVN1", State = HullState.Parked, RosterId = "R-001" });
            owner.Hulls.Add(new Hull { Serial = 9, PrefabId = Gunship, Where = "RVN1", State = HullState.Away, RosterId = "R-001" });
            owner.Hulls.Add(new Hull { Serial = 10, PrefabId = Gunship, Where = "RVN1", State = HullState.Parked });

            RosterArmamentReading r = RosterArmament.Evaluate(owner, roster, w, w.Tuning);

            Assert.True(r.Applies);
            Assert.Equal(6, r.Ships);
            Assert.Equal(4, r.Armable);
            Assert.Equal(Nato, r.ShortKey);
            Assert.Equal(144, r.Needed);
            Assert.Equal(100, r.Held);
            Assert.Equal(" armable=4/6 short=" + Nato + ":100/144", RosterArmament.Describe(r));

            w.Graph.Nodes["RVN1"].Inventory[Nato] = 500;
            r = RosterArmament.Evaluate(owner, roster, w, w.Tuning);
            Assert.Equal(" armable=6/6", RosterArmament.Describe(r));
        }

        [Fact]
        public void RosterArmament_ReadsNothing_WithoutAnOwnedHomeOrAnArmedShip()
        {
            WorldModel w = World();
            var owner = new FactionState { Tag = "RVN" };
            AddNode(w, "MERC1", "MERC", new Vec3(0, 0, 0));
            var roster = new FleetRoster { Id = "R-001", Duty = RosterDuty.Raid, HomeNodeId = "MERC1" };
            owner.Hulls.Add(new Hull { Serial = 1, PrefabId = Gunship, State = HullState.Parked, RosterId = "R-001" });
            Assert.False(RosterArmament.Evaluate(owner, roster, w, w.Tuning).Applies);

            AddNode(w, "RVN1", "RVN", new Vec3(0, 0, 0));
            roster.HomeNodeId = "RVN1";
            owner.Hulls[0].PrefabId = "Unarmed";
            Assert.False(RosterArmament.Evaluate(owner, roster, w, w.Tuning).Applies);
            Assert.Equal("", RosterArmament.Describe(RosterArmament.Evaluate(owner, roster, w, w.Tuning)));

            w.Tuning.MunitionDrawMode = MunitionDrawModes.Off;
            owner.Hulls[0].PrefabId = Gunship;
            Assert.False(RosterArmament.Evaluate(owner, roster, w, w.Tuning).Applies);
        }

        [Fact]
        public void Duel_RunsDryMidFight_AndFiresTheFractionItHas()
        {
            // 1.5 magazines against a 3-magazine turn: half a turn of fire, half the damage.
            WorldModel w = World();
            var fleets = new List<FactionState> { new FactionState { Tag = "RVN" } };
            fleets[0].PendingFleets.Add(new PendingFleetAction
            {
                Kind = ActionKind.Raid, ActorTag = "RVN", ShipPrefabId = Gunship, ConvoySize = 1,
                MunitionsArmed = true, Munitions = new Dictionary<string, long> { { Nato, 1 } },
            });
            DuelMunitions side = DuelMunitions.ForSide(fleets, new[] { (0, 0) }, f => f.WeaponBands, null, 1.0, w, w.Tuning);

            Assert.Equal(100.0 / 3.0, side.Fire(2000), 3);   // 1 of the 3 a turn needs
            Assert.Equal(0.0, side.Fire(2000), 6);           // then nothing
            Assert.Equal(1, side.Commit(fleets, w, null));
            Assert.Equal(0, fleets[0].PendingFleets[0].Munitions[Nato]);
        }

        [Fact]
        public void DuelSide_OutOfRangeSlotSpendsNothing()
        {
            WorldModel w = World();
            var fleets = new List<FactionState> { new FactionState { Tag = "RVN" } };
            fleets[0].PendingFleets.Add(new PendingFleetAction
            {
                Kind = ActionKind.Raid, ActorTag = "RVN", ShipPrefabId = Gunship, ConvoySize = 1,
                MunitionsArmed = true, Munitions = new Dictionary<string, long> { { Nato, 24 } },
            });
            DuelMunitions side = DuelMunitions.ForSide(fleets, new[] { (0, 0) }, f => f.WeaponBands, null, 1.0, w, w.Tuning);

            Assert.Equal(0.0, side.Fire(5000), 6);
            Assert.Equal(0, side.Commit(fleets, w, null));
        }

        [Fact]
        public void DuelSide_StationBandsFireWithoutLimit()
        {
            WorldModel w = World();
            var fleets = new List<FactionState> { new FactionState { Tag = "MERC" } };
            fleets[0].PendingFleets.Add(new PendingFleetAction
            {
                Kind = ActionKind.Guard, ActorTag = "MERC", ShipPrefabId = Gunship, ConvoySize = 1,
                MunitionsArmed = true, Munitions = new Dictionary<string, long> { { Nato, 0 } },
            });
            var station = new List<WeaponBand> { new WeaponBand { Dps = 40, RangeM = 2000 } };
            DuelMunitions side = DuelMunitions.ForSide(fleets, new[] { (0, 0) }, f => f.WeaponBands, station, 1.0, w, w.Tuning);

            Assert.Equal(40.0, side.Fire(2000), 6);
            Assert.Equal(40.0, side.Fire(2000), 6);
        }

        [Fact]
        public void DuelSide_NoArmedFleet_IsNull_SoTheDuelIsUnchanged()
        {
            WorldModel w = World();
            var fleets = new List<FactionState> { new FactionState { Tag = "RVN" } };
            fleets[0].PendingFleets.Add(Fleet(ActionKind.Raid, Gunship, "N1"));
            Assert.Null(DuelMunitions.ForSide(fleets, new[] { (0, 0) }, f => f.WeaponBands, null, 1.0, w, w.Tuning));

            WorldModel off = World(MunitionDrawModes.Off);
            PendingFleetAction armed = Fleet(ActionKind.Raid, Gunship, "N1");
            armed.MunitionsArmed = true;
            armed.Munitions = new Dictionary<string, long> { { Nato, 0 } };
            fleets[0].PendingFleets[0] = armed;
            Assert.Null(DuelMunitions.ForSide(fleets, new[] { (0, 0) }, f => f.WeaponBands, null, 1.0, off, off.Tuning));
        }

        // ---- persistence ----------------------------------------------------------------------

        [Fact]
        public void Persistence_AnArmedFleetWithAnEmptyLoadStaysArmed()
        {
            var st = new FactionState { Tag = "RVN" };
            PendingFleetAction empty = Fleet(ActionKind.Raid, Gunship, "N1");
            empty.MunitionsArmed = true;
            empty.Munitions = new Dictionary<string, long> { { Nato, 0 } };
            PendingFleetAction loaded = Fleet(ActionKind.Guard, Gunship, "N1");
            loaded.MunitionsArmed = true;
            loaded.Munitions = new Dictionary<string, long> { { Nato, 12 } };
            loaded.RetreatReason = "out_of_ammo";
            st.PendingFleets.Add(empty);
            st.PendingFleets.Add(loaded);
            st.PendingFleets.Add(Fleet(ActionKind.Trade, Freighter, "N1"));

            BrainDoc doc = FactionStore.ToBrainDoc(st, new SpatialNode[0], 10);
            string json = JsonConvert.SerializeObject(doc);
            FactionState back = FactionStore.ApplyBrainDoc(JsonConvert.DeserializeObject<BrainDoc>(json), new SpatialGraph());

            Assert.True(back.PendingFleets[0].MunitionsArmed);
            Assert.NotNull(back.PendingFleets[0].Munitions);
            Assert.False(back.PendingFleets[0].Munitions.ContainsKey(Nato));  // zero dropped; reads as empty
            Assert.Equal(12, back.PendingFleets[1].Munitions[Nato]);
            Assert.Equal("out_of_ammo", back.PendingFleets[1].RetreatReason);
            Assert.Null(back.PendingFleets[0].RetreatReason);
            Assert.False(back.PendingFleets[2].MunitionsArmed);
            Assert.Null(back.PendingFleets[2].Munitions);
        }

        [Fact]
        public void Persistence_UnfiledLossesAndAFightsHullCountRoundTrip_AndZeroIsOmitted()
        {
            var st = new FactionState { Tag = "RVN" };
            PendingFleetAction raid = Fleet(ActionKind.Raid, Gunship, "N1");
            raid.HullsLostUnfiled = 2;
            raid.HullsSailedUnfiled = 9;
            st.PendingFleets.Add(raid);
            st.PendingFleets.Add(Fleet(ActionKind.Guard, Gunship, "N1"));
            st.Fights.Add(new FightRecord { Utc = new DateTime(2026, 12, 16, 8, 42, 17, DateTimeKind.Utc), Kind = ActionKind.Raid,
                                            Attacking = true, OpponentTag = "SPRT", AttackerHulls = 700, AttackerHullsLost = 3 });
            st.Fights.Add(new FightRecord { Utc = new DateTime(2026, 12, 16, 8, 47, 37, DateTimeKind.Utc), Kind = ActionKind.Raid,
                                            Attacking = true, OpponentTag = "SPRT" });

            string json = JsonConvert.SerializeObject(FactionStore.ToBrainDoc(st, new SpatialNode[0], 10));
            FactionState back = FactionStore.ApplyBrainDoc(JsonConvert.DeserializeObject<BrainDoc>(json), new SpatialGraph());

            Assert.Equal(2, back.PendingFleets[0].HullsLostUnfiled);
            Assert.Equal(0, back.PendingFleets[1].HullsLostUnfiled);
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(json, "HullsLostUnfiled"));
            Assert.Equal(9, back.PendingFleets[0].HullsSailedUnfiled);
            Assert.Single(System.Text.RegularExpressions.Regex.Matches(json, "HullsSailedUnfiled"));
            FightRecord filed = back.Fights.Single(f => f.AttackerHulls == 700);
            Assert.Equal(3, filed.AttackerHullsLost);
            Assert.Contains(back.Fights, f => f.AttackerHulls == 0);
        }

        [Fact]
        public void Persistence_AnUnarmedFleetWritesNoMunitionKeys()
        {
            var st = new FactionState { Tag = "RVN" };
            st.PendingFleets.Add(Fleet(ActionKind.Trade, Freighter, "N1"));
            string json = JsonConvert.SerializeObject(FactionStore.ToBrainDoc(st, new SpatialNode[0], 10));
            Assert.DoesNotContain("Munitions", json);
        }

        // ---- self-supplied magazines (FAC-478) ------------------------------------------------

        [Fact]
        public void SelfSupplied_AMagazineAWeaponMakesItselfIsNeverDrawn()
        {
            WorldModel w = World();
            Dictionary<string, long> load = FleetMunitions.FullLoad(w.PrefabCatalogue, new[] { BeamShip }, w.Tuning);

            Assert.Empty(load);
        }

        [Fact]
        public void SelfSupplied_AnEnergyHullFightsAtFullDpsWithAnEmptyHold()
        {
            // The defect: an armed fleet fights only through its slots, so a weapon whose magazine
            // the node never stocks scored zero.
            WorldModel w = World();
            var fleets = new List<FactionState> { new FactionState { Tag = "RVN" } };
            fleets[0].PendingFleets.Add(new PendingFleetAction
            {
                Kind = ActionKind.Guard, ActorTag = "RVN", ShipPrefabId = BeamShip, ConvoySize = 1,
                MunitionsArmed = true, Munitions = new Dictionary<string, long>(),
            });
            DuelMunitions side = DuelMunitions.ForSide(fleets, new[] { (0, 0) }, f => f.WeaponBands, null, 1.0, w, w.Tuning);

            Assert.Equal(5000, side.Fire(2000), 0);
            Assert.Equal(5000, side.Fire(2000), 0);
        }

        [Fact]
        public void SelfSupplied_AHauledSlotStillRunsDryBesideIt()
        {
            // The NATO gun has nothing loaded; the energy weapon beside it fires regardless, and
            // only the NATO magazine is drawn for a sortie.
            WorldModel w = World();
            var fleets = new List<FactionState> { new FactionState { Tag = "RVN" } };
            fleets[0].PendingFleets.Add(new PendingFleetAction
            {
                Kind = ActionKind.Guard, ActorTag = "RVN", ShipPrefabId = BeamGunship, ConvoySize = 1,
                MunitionsArmed = true, Munitions = new Dictionary<string, long>(),
            });
            DuelMunitions side = DuelMunitions.ForSide(fleets, new[] { (0, 0) }, f => f.WeaponBands, null, 1.0, w, w.Tuning);
            Dictionary<string, long> load = FleetMunitions.FullLoad(w.PrefabCatalogue, new[] { BeamGunship }, w.Tuning);

            Assert.Equal(5000, side.Fire(2000), 0);
            Assert.Equal(new[] { Nato }, load.Keys);
        }
    }
}
