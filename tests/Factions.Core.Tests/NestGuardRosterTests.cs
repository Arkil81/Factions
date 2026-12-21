using System;
using System.Collections.Generic;
using System.Linq;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>FAC-629 slices 2 and 3. A planner-run NPC's Guard template is instanced once per nest it
    /// owns ground in, homed inside the nest, sized by the larger of an estate floor and the threat with
    /// no maximum; its hulls muster there, and a defence of a node in the nest draws that nest's instance.</summary>
    [Collection(FeatureSwitchCollection.Name)]
    public class NestGuardRosterTests : IDisposable
    {
        private const string Personality = "testnests";
        private const string Tag = "FCTM";
        private static readonly Vec3 AlphaCenter = new Vec3(0, 0, 0);
        private static readonly Vec3 BetaCenter = new Vec3(30000, 0, 0);
        private static readonly Vec3 PlainCenter = new Vec3(60000, 0, 0);

        public NestGuardRosterTests() { FeatureSwitch.Set(FeatureSwitch.PlayerThreat, true); }
        public void Dispose() { FeatureSwitch.Set(FeatureSwitch.PlayerThreat, true); }

        private sealed class Cat : IPrefabCatalogue
        {
            public readonly Dictionary<string, float> Dps = new Dictionary<string, float>();
            public long CargoLiters(string prefabId) { return 0; }
            public IReadOnlyDictionary<string, long> GasTankLiters(string prefabId) { return new Dictionary<string, long>(); }
            public long Cost(string prefabId) { return 0; }
            public string FactionHint(string prefabId) { return "All"; }
            public IReadOnlyList<WeaponBand> WeaponBands(string prefabId)
            {
                float d;
                return Dps.TryGetValue(prefabId, out d)
                    ? new[] { new WeaponBand { Dps = d, RangeM = 800 } }
                    : new WeaponBand[0];
            }
            public string GridSize(string prefabId) { return "Small"; }
            public IReadOnlyList<string> GetNamesForRole(string role, string factionHint) { return new string[0]; }
            public IReadOnlyDictionary<ThrustDirection, IReadOnlyList<ThrustBand>> ThrustBands(string prefabId)
            {
                return new Dictionary<ThrustDirection, IReadOnlyList<ThrustBand>>();
            }
            public double DryMassKg(string prefabId) { return 0; }
            public double DrillYieldScore(string prefabId) { return 0; }
        }

        private static FleetRoster Template(string id, string duty, int squadrons)
        {
            return new FleetRoster
            {
                Id = id, Duty = duty, Squadrons = squadrons,
                Slots = new List<FleetRosterSlot> { new FleetRosterSlot { PrefabId = "Drone", Count = 10 } },
            };
        }

        /// <summary>One squadron is ten 500-DPS drones: 5,000 DPS.</summary>
        private static FactionTuning Tuning(int raidSquadrons = 2)
        {
            FactionTuning t = TestSupport.Tuning();
            t.GuardCost = 1000;
            t.FleetSpeedKmPerMin = 1200.0;
            t.GuardMaxIncomeFractionPerWindow = 0; t.GuardBudgetFloor = 0;
            t.PatrolMaxIncomeFractionPerWindow = 0; t.PatrolBudgetFloor = 0;
            t.ReinforceMaxIncomeFractionPerWindow = 0; t.ReinforceBudgetFloor = 0;
            t.NodesPerGuardSquadron = 25;
            t.NestResponseRatio = 1.5;
            t.PersonalityRosters[Personality] = new List<FleetRoster>
            {
                Template("raid", RosterDuty.Raid, raidSquadrons),
                Template("guard", RosterDuty.Guard, 1),
            };
            return t;
        }

        private static WorldFeature Feature(string name, Vec3 center, bool domain)
        {
            return new WorldFeature
            {
                Name = name, Shape = WorldFeatureShape.Sphere, Center = center, OuterRadiusKm = 900.0, Domain = domain,
            };
        }

        private static WorldModel World(FactionTuning t, bool betaIsDomain = true)
        {
            WorldModel w = TestSupport.World();
            w.Tuning = t;
            w.SetTreasury(Tag, 5000000);
            w.Features = new WorldFeaturePlacement(new[]
            {
                Feature("Alpha", AlphaCenter, true),
                Feature("Beta", BetaCenter, betaIsDomain),
                Feature("Plain", PlainCenter, false),
            }, null);
            var cat = new Cat();
            cat.Dps["Drone"] = 500f;
            w.PrefabCatalogue = cat;
            return w;
        }

        private static SpatialNode Node(WorldModel w, string id, Vec3 center, double dxKm, string owner = Tag,
                                        int yardLevel = 0)
        {
            SpatialNode n = w.Graph.Add(new Vec3(center.X + dxKm, center.Y, center.Z), 0.6, id);
            n.OwnerFactionTag = owner;
            n.HoldStrength = 0.9;
            n.Radius = 40;
            string key;
            n.FeatureKey = w.Features.TryFeatureAt(n.Position, out key) ? key : null;
            if (yardLevel > 0) n.Capabilities[NodeCapabilityKind.Shipyard] = yardLevel;
            return n;
        }

        /// <summary>Alpha: <paramref name="alphaNodes"/> nodes 10 km apart from A01, yards at A01 (level 1) and
        /// A03 (level 2). Beta: B01..B03 at -20, 0, +20 km from its centre plus
        /// <paramref name="extraBeta"/> more beyond, no yard. One owned node in a plain feature.</summary>
        private static WorldModel Estate(FactionTuning t, out FactionState st, int alphaNodes = 5, int extraBeta = 0,
                                         bool betaIsDomain = true)
        {
            WorldModel w = World(t, betaIsDomain);
            for (int i = 1; i <= alphaNodes; i++)
                Node(w, "A" + i.ToString("00"), AlphaCenter, i * 10, yardLevel: i == 1 ? 1 : i == 3 ? 2 : 0);
            Node(w, "B01", BetaCenter, -20);
            Node(w, "B02", BetaCenter, 0);
            Node(w, "B03", BetaCenter, 20);
            for (int i = 0; i < extraBeta; i++) Node(w, "B" + (i + 4).ToString("00"), BetaCenter, 30 + i * 10);
            Node(w, "P01", PlainCenter, 0);
            st = new FactionState { Tag = Tag, RngSeed = 1, MilitaryPosture = 1.0, PersonalityId = Personality };
            return w;
        }

        private static FleetRoster Roster(FactionState st, FactionTuning t, string id)
        {
            return FleetPlanner.ActiveRosters(st, t).SingleOrDefault(r => r.Id == id);
        }

        // ---- instancing ----------------------------------------------------------------------------

        [Fact]
        public void AGuardTemplate_IsInstancedPerNest_HomedAtTheBestYard_OrTheNodeNearestTheCentre()
        {
            FactionTuning t = Tuning();
            FactionState st;
            WorldModel w = Estate(t, out st);

            HullRegistry.Refresh(st, w, t, null);

            List<FleetRoster> rosters = FleetPlanner.ActiveRosters(st, t);
            Assert.Equal(new[] { "raid", "guard@Alpha", "guard@Beta" }, rosters.Select(r => r.Id).ToArray());
            Assert.Equal("A03", Roster(st, t, "guard@Alpha").HomeNodeId);   // level 2 beats level 1
            Assert.Equal("B02", Roster(st, t, "guard@Beta").HomeNodeId);    // no yard: nearest the centroid
            Assert.All(rosters.Skip(1), r => Assert.Equal(RosterDuty.Guard, r.Duty));
            Assert.Same(Roster(st, t, "guard@Beta"), st.NestGuards["Beta"]);
            // The plain feature is nobody's nest: no instance there.
            Assert.False(st.NestGuards.ContainsKey("Plain"));
        }

        [Fact]
        public void AFactionWithNoNodeInANest_KeepsTheTemplate()
        {
            FactionTuning t = Tuning();
            WorldModel w = World(t);
            Node(w, "P01", PlainCenter, 0);
            Node(w, "A01", AlphaCenter, 0, owner: "OTHER");
            var st = new FactionState { Tag = Tag, RngSeed = 1, PersonalityId = Personality };

            HullRegistry.Refresh(st, w, t, null);

            Assert.Same(t.PersonalityRosters[Personality], FleetPlanner.ActiveRosters(st, t));
            Assert.Null(st.DerivedRosters);
            Assert.Empty(st.NestGuards);
        }

        [Fact]
        public void APlayerFaction_KeepsItsOwnRosters_InANest()
        {
            FactionTuning t = Tuning();
            FactionState st;
            WorldModel w = Estate(t, out st);
            st.IsPlayerFaction = true;
            st.PersonalityId = null;
            st.Rosters.Add(Template("R-001", RosterDuty.Guard, 1));

            HullRegistry.Refresh(st, w, t, null);

            Assert.Same(st.Rosters, FleetPlanner.ActiveRosters(st, t));
            Assert.Empty(st.NestGuards);
        }

        [Fact]
        public void AGuardTemplateSwitchedOff_IsNotInstanced()
        {
            FactionTuning t = Tuning();
            t.PersonalityRosters[Personality][1].Squadrons = 0;
            FactionState st;
            WorldModel w = Estate(t, out st);

            HullRegistry.Refresh(st, w, t, null);

            Assert.Equal(new[] { "raid", "guard" }, FleetPlanner.ActiveRosters(st, t).Select(r => r.Id).ToArray());
            Assert.Empty(st.NestGuards);
        }

        // ---- sizing ----------------------------------------------------------------------------------

        [Fact]
        public void TheEstateFloor_KeepsASquadronPerTwentyFiveNodesInTheNest()
        {
            FactionTuning t = Tuning();
            FactionState st;
            WorldModel w = Estate(t, out st, alphaNodes: 60, extraBeta: 7);   // Alpha 60, Beta 10

            HullRegistry.Refresh(st, w, t, null);

            Assert.Equal(3, Roster(st, t, "guard@Alpha").Squadrons);
            Assert.Equal(1, Roster(st, t, "guard@Beta").Squadrons);       // the template's floor
            Assert.Equal(2, Roster(st, t, "raid").Squadrons);
        }

        /// <summary>FAC-697: the shipped floor is one squadron per fifty nodes, half what it was.</summary>
        [Fact]
        public void TheShippedEstateFloor_KeepsASquadronPerFiftyNodesInTheNest()
        {
            FactionTuning t = Tuning();
            t.NodesPerGuardSquadron = TestSupport.Tuning().NodesPerGuardSquadron;
            Assert.Equal(50, t.NodesPerGuardSquadron);
            FactionState st;
            WorldModel w = Estate(t, out st, alphaNodes: 50, extraBeta: 48);   // Alpha 50, Beta 51

            HullRegistry.Refresh(st, w, t, null);

            Assert.Equal(1, Roster(st, t, "guard@Alpha").Squadrons);    // 2 at 25
            Assert.Equal(2, Roster(st, t, "guard@Beta").Squadrons);     // 3 at 25
        }

        /// <summary>FAC-697: halving the floor frees the guard's surplus hulls where they are parked, and a
        /// raid can draw them there.</summary>
        [Fact]
        public void HalvingTheFloor_FreesTheGuardsSurplusHulls_ForTheDrawPool()
        {
            FactionTuning t = Tuning(raidSquadrons: 0);
            FactionState st;
            WorldModel w = Estate(t, out st, alphaNodes: 60);      // 3 squadrons at 25, 2 at 50
            SpatialNode yard = w.Graph.Nodes["A03"];
            yard.ShipStock["Drone"] = 40;
            HullRegistry.Refresh(st, w, t, null);
            Assert.Equal(30, st.Hulls.Count(h => h.RosterId == "guard@Alpha"));
            Assert.Equal(0, ShipPool.Drawable(yard, "Drone"));    // Beta's guard took the other ten

            t.NodesPerGuardSquadron = 50;
            w.UtcNow = w.UtcNow.AddSeconds(1);
            HullRegistry.Refresh(st, w, t, null);

            Assert.Equal(2, Roster(st, t, "guard@Alpha").Squadrons);
            Assert.Equal(20, st.Hulls.Count(h => h.RosterId == "guard@Alpha"));
            Assert.Equal(10, st.Hulls.Count(h => h.RosterId == null && h.Where == "A03"));
            Assert.Equal(10, ShipPool.Drawable(yard, "Drone"));
        }

        /// <summary>FAC-697: under the halved floor a defended fight still sizes the attacked nest's guard
        /// by the threat, and the guard takes the free hulls to fill it; the other nest keeps its floor.</summary>
        [Fact]
        public void UnderTheHalvedFloor_ADefendedFightStillGrowsTheAttackedNestsGuard_FromTheFreeHulls()
        {
            FactionTuning t = Tuning(raidSquadrons: 0);
            t.NodesPerGuardSquadron = 50;
            FactionState st;
            WorldModel w = Estate(t, out st, alphaNodes: 60);
            SpatialNode yard = w.Graph.Nodes["A03"];
            yard.ShipStock["Drone"] = 60;
            HullRegistry.Refresh(st, w, t, null);
            Assert.Equal(2, Roster(st, t, "guard@Alpha").Squadrons);
            Assert.Equal(30, st.Hulls.Count(h => h.RosterId == null));

            st.Fights.Add(new FightRecord
            {
                Utc = w.UtcNow.AddMinutes(-5), Kind = ActionKind.Raid, Attacking = false, OpponentTag = "NPC2",
                NodeId = "A02", AttackerDps = 30000,
            });
            w.UtcNow = w.UtcNow.AddSeconds(1);
            HullRegistry.Refresh(st, w, t, null);

            Assert.Equal(9, Roster(st, t, "guard@Alpha").Squadrons);   // ceil(30,000 x 1.5 / 5,000)
            Assert.Equal(1, Roster(st, t, "guard@Beta").Squadrons);
            Assert.Equal(50, st.Hulls.Count(h => h.RosterId == "guard@Alpha"));
            Assert.Equal(0, st.Hulls.Count(h => h.RosterId == null));
            Assert.Equal(0, ShipPool.Drawable(yard, "Drone"));
        }

        /// <summary>FAC-697: ROSTER_SPLIT names the guard hulls against the drawable ones and each nest's
        /// sizing, at once on the first pass and then not again inside the hour.</summary>
        [Fact]
        public void RosterSplit_IsWrittenOnTheFirstPass_ThenHourly_WithTheGuardAgainstTheDrawable()
        {
            FactionTuning t = Tuning(raidSquadrons: 1);
            t.NodesPerGuardSquadron = 50;
            FactionState st;
            WorldModel w = Estate(t, out st, alphaNodes: 60);
            w.Graph.Nodes["A03"].ShipStock["Drone"] = 55;
            var log = new List<string>();

            HullRegistry.Refresh(st, w, t, log);
            FleetPlanner.LogRosterSplit(st, w.PrefabCatalogue, w.UtcNow, log);

            // raid 10, Alpha's guard 2 x 10, Beta's 10; 15 free. 500 DPS a drone.
            Assert.Contains(Tag + " ROSTER_SPLIT armed=55 guard=30 raid=10 free=15 other=0 drawable=25"
                + " guard_dps=15000 drawable_dps=12500 raid_wanted=1 raid_floor=1 raid_sq_dps=5000 raid_hulls=10/10"
                + " raid_need_dps=0 refused_weak=0 refused_busy=0 raid_held=0 raid_reserve_bound=0 raid_held_dps=5000 refused_placement=0 nests=Alpha:60:2:2:10000,Beta:3:1:1:5000", log);

            log.Clear();
            w.UtcNow = w.UtcNow.AddMinutes(59);
            FleetPlanner.LogRosterSplit(st, w.PrefabCatalogue, w.UtcNow, log);
            Assert.Empty(log);
            w.UtcNow = w.UtcNow.AddMinutes(1);
            FleetPlanner.LogRosterSplit(st, w.PrefabCatalogue, w.UtcNow, log);
            Assert.Single(log);
        }

        [Fact]
        public void WithTheEstateFloorOff_ANestKeepsTheTemplateCount()
        {
            FactionTuning t = Tuning();
            t.NodesPerGuardSquadron = 0;
            FactionState st;
            WorldModel w = Estate(t, out st, alphaNodes: 60);

            HullRegistry.Refresh(st, w, t, null);

            Assert.Equal(1, Roster(st, t, "guard@Alpha").Squadrons);
        }

        /// <summary>A remembered player force far beyond any plausible fleet: every nest's guard follows it,
        /// uncapped, and the plan's lines follow the guards. Raid stays at its template count.</summary>
        [Fact]
        public void APlayerForce_RaisesEveryNestsGuard_WithNoUpperClamp_AndLeavesRaidAlone()
        {
            FactionTuning t = Tuning();
            FactionState st;
            WorldModel w = Estate(t, out st);
            var force = new PlayerForce { OwnerKey = "p:7", FirstSensedUtc = w.UtcNow, LastSensedUtc = w.UtcNow };
            force.Grids.Add(new ForceGrid { GridEntityId = 70, Dps = 50000000, LastSensedUtc = w.UtcNow });
            st.PlayerForces.Add(force);
            var log = new List<string>();

            HullRegistry.Refresh(st, w, t, null);
            FleetPlanner.Refresh(st, t, log);

            // ceil(50,000,000 x 1.5 / 5,000)
            Assert.Equal(15000, Roster(st, t, "guard@Alpha").Squadrons);
            Assert.Equal(15000, Roster(st, t, "guard@Beta").Squadrons);
            Assert.Equal(2, Roster(st, t, "raid").Squadrons);
            Assert.Equal((2 + 15000 * 2) * 10, Assert.Single(st.PlannedDoctrine).TargetCount);
            Assert.Contains(log, l => l == Tag + " FLEET_PLAN rosters=raid:2,guard@Alpha:15000,guard@Beta:15000 hulls=Drone:300020");
        }

        [Fact]
        public void WithNoThreatRemembered_OnlyTheFloorsApply()
        {
            FactionTuning t = Tuning();
            FactionState st;
            WorldModel w = Estate(t, out st);
            var log = new List<string>();

            HullRegistry.Refresh(st, w, t, null);
            FleetPlanner.Refresh(st, t, log);

            Assert.Contains(log, l => l == Tag + " FLEET_PLAN rosters=raid:2,guard@Alpha:1,guard@Beta:1 hulls=Drone:40");
        }

        [Fact]
        public void WithThePlayerThreatSwitchOff_APlayerForceSizesNothing()
        {
            FactionTuning t = Tuning();
            FactionState st;
            WorldModel w = Estate(t, out st);
            var force = new PlayerForce { OwnerKey = "p:7", FirstSensedUtc = w.UtcNow, LastSensedUtc = w.UtcNow };
            force.Grids.Add(new ForceGrid { GridEntityId = 70, Dps = 50000000, LastSensedUtc = w.UtcNow });
            st.PlayerForces.Add(force);
            FeatureSwitch.Set(FeatureSwitch.PlayerThreat, false);

            HullRegistry.Refresh(st, w, t, null);

            Assert.Equal(1, Roster(st, t, "guard@Alpha").Squadrons);
        }

        /// <summary>A defended fight counts at the nest it was fought in, inside the memory window only.</summary>
        [Fact]
        public void ADefendedFight_RaisesItsOwnNestsGuard_AndNoOtherNests()
        {
            FactionTuning t = Tuning();
            FactionState st;
            WorldModel w = Estate(t, out st);
            st.Fights.Add(new FightRecord
            {
                Utc = w.UtcNow.AddMinutes(-10), Kind = ActionKind.Raid, Attacking = false, OpponentTag = "NPC2",
                NodeId = "B03", AttackerDps = 100000,
            });
            st.Fights.Add(new FightRecord
            {
                Utc = w.UtcNow - t.DefenceMemoryWindow - TimeSpan.FromMinutes(1), Kind = ActionKind.Raid,
                Attacking = false, OpponentTag = "NPC2", NodeId = "A02", AttackerDps = 900000,
            });

            HullRegistry.Refresh(st, w, t, null);

            Assert.Equal(30, Roster(st, t, "guard@Beta").Squadrons);    // ceil(100,000 x 1.5 / 5,000)
            Assert.Equal(1, Roster(st, t, "guard@Alpha").Squadrons);    // its fight is outside the window
        }

        // ---- stationing ------------------------------------------------------------------------------

        /// <summary>Forty drones finished at Alpha's yard: raid takes twenty, Alpha's guard ten at home, and
        /// Beta's guard ten, which fly to Beta.</summary>
        [Fact]
        public void AnInstancesHullsBuiltInAnotherNest_MusterToItsHome()
        {
            FactionTuning t = Tuning();
            FactionState st;
            WorldModel w = Estate(t, out st);
            w.Graph.Nodes["A03"].ShipStock["Drone"] = 40;
            var log = new List<string>();

            HullRegistry.Refresh(st, w, t, null);
            RosterDispatch.Muster(st, w, t, log);

            Assert.Equal(20, st.Hulls.Count(h => h.RosterId == "raid"));
            Assert.Equal(10, st.Hulls.Count(h => h.RosterId == "guard@Alpha" && h.Where == "A03"));
            string muster = Assert.Single(log, l => l.Contains("ROSTER_MUSTER"));
            Assert.StartsWith(Tag + " ROSTER_MUSTER roster=guard@Beta prefab=Drone count=10 from=A03 to=B02", muster);
            PendingFleetAction flight = Assert.Single(st.PendingFleets);
            Assert.Equal("guard@Beta", flight.RosterId);
            Assert.Equal("B02", flight.TargetNodeId);
        }

        /// <summary>Beta's drones are the oldest hulls and Alpha comes first in the list, but each instance
        /// takes what is parked at its own home first, so nothing crosses between nests.</summary>
        [Fact]
        public void AHullParkedAtANestsHome_FillsThatNestsGuard_NotAnEarlierOnes()
        {
            FactionTuning t = Tuning(raidSquadrons: 0);
            FactionState st;
            WorldModel w = Estate(t, out st);
            SpatialNode alphaFar = Node(w, "X01", AlphaCenter, 70);
            w.Graph.Nodes["B02"].ShipStock["Drone"] = 10;
            alphaFar.ShipStock["Drone"] = 10;
            var log = new List<string>();

            HullRegistry.Refresh(st, w, t, null);
            RosterDispatch.Muster(st, w, t, log);

            Assert.Equal(10, st.Hulls.Count(h => h.RosterId == "guard@Beta" && h.Where == "B02"));
            Assert.Equal(10, st.Hulls.Count(h => h.RosterId == "guard@Alpha"));
            Assert.StartsWith(Tag + " ROSTER_MUSTER roster=guard@Alpha prefab=Drone count=10 from=X01 to=A03",
                              Assert.Single(log, l => l.Contains("ROSTER_MUSTER")));
        }

        // ---- shrink and rename ------------------------------------------------------------------------

        /// <summary>A brain written before instancing names its guard hulls <c>guard</c>; the instances take
        /// them over and nothing is left under the dead id.</summary>
        [Fact]
        public void HullsUnderTheTemplateId_AreTakenOverByTheInstances()
        {
            FactionTuning t = Tuning(raidSquadrons: 0);
            FactionState st;
            WorldModel w = Estate(t, out st);
            w.Graph.Nodes["A03"].ShipStock["Drone"] = 10;
            w.Graph.Nodes["B02"].ShipStock["Drone"] = 10;
            HullRegistry.Reconcile(st, w, null);
            foreach (Hull h in st.Hulls) h.RosterId = "guard";

            HullRegistry.Refresh(st, w, t, null);

            Assert.DoesNotContain(st.Hulls, h => h.RosterId == "guard");
            Assert.Equal(10, st.Hulls.Count(h => h.RosterId == "guard@Alpha" && h.Where == "A03"));
            Assert.Equal(10, st.Hulls.Count(h => h.RosterId == "guard@Beta" && h.Where == "B02"));
        }

        /// <summary>Beta stops being a nest: its instance is gone and its hulls return to the free pool
        /// rather than staying reserved under a roster nothing keeps.</summary>
        [Fact]
        public void AnInstanceThatDisappears_FreesItsHulls()
        {
            FactionTuning t = Tuning(raidSquadrons: 0);
            FactionState st;
            WorldModel w = Estate(t, out st);
            w.Graph.Nodes["A03"].ShipStock["Drone"] = 10;
            w.Graph.Nodes["B02"].ShipStock["Drone"] = 10;
            HullRegistry.Refresh(st, w, t, null);
            Assert.Equal(10, st.Hulls.Count(h => h.RosterId == "guard@Beta"));
            Assert.Equal(10, w.Graph.Nodes["B02"].RosterHeld["Drone"]);

            // Control: a later pass with Beta still a nest keeps them.
            w.UtcNow = w.UtcNow.AddSeconds(1);
            HullRegistry.Refresh(st, w, t, null);
            Assert.Equal(10, st.Hulls.Count(h => h.RosterId == "guard@Beta"));

            foreach (SpatialNode n in w.Graph.Nodes.Values)
                if (n.FeatureKey == "Beta") n.FeatureKey = null;
            w.UtcNow = w.UtcNow.AddSeconds(1);
            HullRegistry.Refresh(st, w, t, null);

            Assert.Null(Roster(st, t, "guard@Beta"));
            Assert.Equal(0, st.Hulls.Count(h => h.RosterId == "guard@Beta"));
            Assert.Equal(10, st.Hulls.Count(h => h.RosterId == null && h.Where == "B02"));
            Assert.False(w.Graph.Nodes["B02"].RosterHeld.ContainsKey("Drone"));
            Assert.Equal(10, st.Hulls.Count(h => h.RosterId == "guard@Alpha"));
        }

        // ---- the response -----------------------------------------------------------------------------

        /// <summary>Both nests' guards are parked at home, 25 minutes apart. A player attacks
        /// <paramref name="target"/>; the guard drawn is that nest's.</summary>
        private static List<string> Attack(string target, out FactionState st)
        {
            FactionTuning t = Tuning(raidSquadrons: 0);
            WorldModel w = Estate(t, out st);
            w.Graph.Nodes["A03"].ShipStock["Drone"] = 10;
            w.Graph.Nodes["B02"].ShipStock["Drone"] = 10;
            HullRegistry.Refresh(st, w, t, null);
            FleetPlanner.Refresh(st, t, null);
            Assert.True(FleetPlanner.RunsCombat(st));

            SpatialNode at = w.Graph.Nodes[target];
            st.SensedPlayers.Add(new PlayerContact
            {
                IdentityId = 7, GridEntityId = 70,
                PositionKm = new Vec3(at.Position.X + 0.5, at.Position.Y, at.Position.Z), Dps = 1000,
            });
            at.SiegeStartedUtc = w.UtcNow;
            w.RegisterPlayerAggression(target, t.PlayerAggressionMinDamage + 1);
            var log = new List<string>();
            new FleetManager().Tick(new[] { st }, w, t, log);
            return log;
        }

        [Fact]
        public void AnAttackInANest_DrawsThatNestsGuard()
        {
            FactionState st;
            List<string> log = Attack("B03", out st);

            Assert.Contains(log, l => l.StartsWith(Tag + " GUARD_ROSTER_DRAWN roster=guard@Beta hulls=3 -> B03"));
            Assert.DoesNotContain(log, l => l.Contains("GUARD_ROSTER_DRAWN roster=guard@Alpha"));
            Assert.All(st.PendingFleets.Where(f => f.Kind == ActionKind.Guard), f => Assert.Equal("guard@Beta", f.RosterId));
            Assert.Equal(10, st.Hulls.Count(h => h.RosterId == "guard@Alpha" && h.State == HullState.Parked));
        }

        [Fact]
        public void AnAttackInTheOtherNest_DrawsItsGuard()
        {
            FactionState st;
            List<string> log = Attack("A05", out st);

            Assert.Contains(log, l => l.StartsWith(Tag + " GUARD_ROSTER_DRAWN roster=guard@Alpha hulls=3 -> A05"));
            Assert.DoesNotContain(log, l => l.Contains("GUARD_ROSTER_DRAWN roster=guard@Beta"));
            Assert.Equal(10, st.Hulls.Count(h => h.RosterId == "guard@Beta" && h.State == HullState.Parked));
        }

        // ---- the parts ----------------------------------------------------------------------------------

        [Fact]
        public void GuardSquadrons_TakesTheLargestTerm()
        {
            FactionTuning t = Tuning();
            Assert.Equal(1, FleetPlanner.GuardSquadrons(1, 10, 0, 5000, t));
            Assert.Equal(3, FleetPlanner.GuardSquadrons(1, 51, 0, 5000, t));
            Assert.Equal(4, FleetPlanner.GuardSquadrons(4, 51, 0, 5000, t));
            Assert.Equal(6, FleetPlanner.GuardSquadrons(1, 10, 20000, 5000, t));   // 20,000 x 1.5 / 5,000
            Assert.Equal(1, FleetPlanner.GuardSquadrons(1, 10, 20000, 0, t));      // no catalogue DPS: no threat term
        }

        [Fact]
        public void SameTemplate_MatchesInstancesOfOneTemplateOnly()
        {
            Assert.True(FleetPlanner.SameTemplate("guard@Alpha", "guard@Beta"));
            Assert.False(FleetPlanner.SameTemplate("guard@Alpha", "guard2@Beta"));
            Assert.False(FleetPlanner.SameTemplate("guard", "guard"));
            Assert.False(FleetPlanner.SameTemplate("R-001", "R-002"));
        }
    
        // ---- war muster (FAC-686) ------------------------------------------------------------------

        /// <summary>Raid 2 + guard@Alpha 1 + guard@Beta 1 squadrons of 5,000 DPS: 20,000 planned. At war with a
        /// 100,000 DPS raider the Raid roster grows by the 80,000 shortfall (16 squadrons) and the Guards keep
        /// their nest sizes, so the threat is counted once, not once per nest.</summary>
        [Fact]
        public void AtWar_TheRaidRosterGrowsToMatchTheStrongestRaid_Once_NotPerNest()
        {
            FactionTuning t = Tuning();
            FactionState st;
            WorldModel w = Estate(t, out st);
            st.MusterThreatDps = 100000;

            HullRegistry.Refresh(st, w, t, null);
            FleetPlanner.Refresh(st, t, null);

            Assert.Equal(18, Roster(st, t, "raid").Squadrons);
            Assert.Equal(1, Roster(st, t, "guard@Alpha").Squadrons);
            Assert.Equal(1, Roster(st, t, "guard@Beta").Squadrons);
            Assert.Equal(2, t.PersonalityRosters[Personality][0].Squadrons);   // the template is not touched
            double planned = FleetPlanner.ActiveRosters(st, t).Sum(r => r.Squadrons * 5000.0);
            Assert.True(planned >= 100000 && planned < 105000, "planned " + planned);
            DoctrineLine drone = st.PlannedDoctrine.Single(l => l.PrefabId == "Drone");
            Assert.Equal(200, drone.TargetCount);
        }

        [Fact]
        public void WhenTheWarEnds_ThePlanFallsBackToTheTemplate_AndNoHullIsRemoved()
        {
            FactionTuning t = Tuning();
            FactionState st;
            WorldModel w = Estate(t, out st);
            w.Graph.Nodes["A01"].ShipStock["Drone"] = 150;
            st.MusterThreatDps = 100000;
            HullRegistry.Refresh(st, w, t, null);
            Assert.Equal(18, Roster(st, t, "raid").Squadrons);

            st.MusterThreatDps = 0;
            w.UtcNow = w.UtcNow.AddMinutes(1);
            HullRegistry.Refresh(st, w, t, null);
            FleetPlanner.Refresh(st, t, null);

            Assert.Equal(2, Roster(st, t, "raid").Squadrons);
            Assert.Equal(40, st.PlannedDoctrine.Single(l => l.PrefabId == "Drone").TargetCount);
            Assert.Equal(150, w.Graph.Nodes["A01"].ShipStock["Drone"]);
        }

        [Fact]
        public void AtWar_AFleetAlreadyStrongEnough_IsLeftAsPlanned_AndTheRatioZeroTurnsItOff()
        {
            FactionTuning t = Tuning();
            FactionState st;
            WorldModel w = Estate(t, out st);
            st.MusterThreatDps = 15000;   // below the 20,000 planned
            HullRegistry.Refresh(st, w, t, null);
            Assert.Equal(2, Roster(st, t, "raid").Squadrons);

            t.WarMusterRatio = 0;
            st.MusterThreatDps = 1000000;
            w.UtcNow = w.UtcNow.AddMinutes(1);
            HullRegistry.Refresh(st, w, t, null);
            Assert.Equal(2, Roster(st, t, "raid").Squadrons);
        }

        [Fact]
        public void AtWar_AFactionWithNoNest_StillMusters()
        {
            FactionTuning t = Tuning();
            WorldModel w = World(t);
            Node(w, "P01", PlainCenter, 0);
            var st = new FactionState { Tag = Tag, RngSeed = 1, PersonalityId = Personality };
            st.MusterThreatDps = 50000;   // planned: raid 2 + guard template 1 = 15,000

            HullRegistry.Refresh(st, w, t, null);

            Assert.Equal(9, Roster(st, t, "raid").Squadrons);
            Assert.Equal(2, t.PersonalityRosters[Personality][0].Squadrons);
        }
    
        /// <summary>Raid template: one 5,000-DPS Heavy and ten 500-DPS Drones per squadron. Mustering to
        /// 100,000 DPS adds template squadrons, so the Heavy line keeps building; the Drone count is set so
        /// the Heavies that EXIST plus the Drones planned reach the target, and falls as Heavies come out.</summary>
        [Fact]
        public void AMuster_FillsWithTheBulkHull_CountingLargeShipsOnlyAsBuilt()
        {
            FactionTuning t = Tuning();
            t.PersonalityRosters[Personality][0].Slots = new List<FleetRosterSlot>
            {
                new FleetRosterSlot { PrefabId = "Heavy", Count = 1 },
                new FleetRosterSlot { PrefabId = "Drone", Count = 10 },
            };
            FactionState st;
            WorldModel w = Estate(t, out st);
            ((Cat)w.PrefabCatalogue).Dps["Heavy"] = 5000f;
            st.MusterThreatDps = 100000;

            HullRegistry.Refresh(st, w, t, null);
            FleetPlanner.Refresh(st, t, null);
            FleetRoster raid = Roster(st, t, "raid");
            Assert.Equal(9, raid.Squadrons);                                   // (100k - 30k) / 10k = 7 added
            Assert.Equal(20, raid.Slots.Single(s => s.PrefabId == "Drone").Count);   // 180 drones in the roster
            Assert.Equal(9, st.PlannedDoctrine.Single(l => l.PrefabId == "Heavy").TargetCount);
            Assert.Equal(200, st.PlannedDoctrine.Single(l => l.PrefabId == "Drone").TargetCount);
            Assert.Equal(10, t.PersonalityRosters[Personality][0].Slots[1].Count);   // template untouched

            // Four Heavies built: 20,000 DPS of them counts, and the Drone target falls to 164.
            w.Graph.Nodes["A01"].ShipStock["Heavy"] = 4;
            w.UtcNow = w.UtcNow.AddMinutes(1);
            HullRegistry.Refresh(st, w, t, null);
            FleetPlanner.Refresh(st, t, null);
            Assert.Equal(164, st.PlannedDoctrine.Single(l => l.PrefabId == "Drone").TargetCount);
        }

        [Fact]
        public void TheMusterThreat_IsWhatTheFactionKnows_ItsWarAndItsFights_NotTheDefenceItScanned()
        {
            FactionTuning t = Tuning();
            FactionState st;
            WorldModel w = Estate(t, out st);
            var nbs = new FactionState { Tag = "NBS", IsPlayerFaction = true, RngSeed = 3 };
            var states = new[] { st, nbs };
            Assert.Equal(0, MusterThreat.Strongest(st, states, w, t).Dps);   // knows nothing of NBS

            // A station's defence is not a fleet that can come at it (review, 2026-12-17).
            SpatialNode fort = w.Graph.Add(new Vec3(500, 0, 0), 0.6, "NBS-F");
            fort.OwnerFactionTag = "NBS";
            st.Knowledge.Touch(fort, w.UtcNow, IntelTier.Armament, NodeStage.Hub, TimeSpan.FromDays(3),
                               new DefenceReading { Band = DefenceBand.Fortress, Dps = 300000f });
            Assert.Equal(0, MusterThreat.Strongest(st, states, w, t).Dps);

            st.Fights.Add(new FightRecord { Utc = w.UtcNow.AddHours(-1), Kind = ActionKind.Raid, Attacking = true,
                                            OpponentTag = "NBS", AttackerDps = 1000, DefenderDps = 250000 });
            MusterThreat.Reading r = MusterThreat.Strongest(st, states, w, t);
            Assert.Equal(250000, r.Dps);
            Assert.Equal("NBS", r.PlayerTag);
            Assert.Equal("fight", r.Source);

            t.ActiveWarWindowMinutes = 1440;
            WarLedger.RecordIncoming(st, nbs, new PendingFleetAction
            {
                ActorTag = "NBS", FleetId = "r1", Kind = ActionKind.Raid,
                WeaponBands = new List<WeaponBand> { new WeaponBand { Dps = 900000, RangeM = 800 } },
            }, w.UtcNow, t);
            r = MusterThreat.Strongest(st, states, w, t);
            Assert.Equal(900000, r.Dps);
            Assert.Equal("war", r.Source);
        }
    }
}
