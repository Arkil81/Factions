using System;
using System.Collections.Generic;
using System.Linq;
using Factions.Core;
using Newtonsoft.Json;
using Xunit;
using static Factions.Core.Tests.ArmedYard;

namespace Factions.Core.Tests
{
    /// <summary>Slice 4c of FAC-617 (docs/fleet-doctrine-plan.md): a terror campaign hunts carriers in
    /// its region, at duel parity, and is scored on its hunts. Every claim is paired with the case
    /// that must not behave the same way, in the same world.</summary>
    [Collection(FeatureSwitchCollection.Name)]
    public class HuntTerrorTests : IDisposable
    {
        private static readonly DateTime T0 = new DateTime(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);
        private const string Hunter = "SPRT";
        private const string Owner = "ISBT";
        private const string Region = "Belt";
        private static readonly string FocusId = TerrorCampaigns.FocusIdPrefix + NodeRegion.Feature(Region).ToKey();

        public HuntTerrorTests() { FeatureSwitch.Set(FeatureSwitch.FleetHunts, true); }
        public void Dispose() { FeatureSwitch.Set(FeatureSwitch.FleetHunts, true); }

        // ---- prey in the region --------------------------------------------------------------------

        // Two carriers the faction sees: P1 in the Belt, P2 worth three times as much outside it. The
        // terror campaign takes P1; without the campaign the opportunist takes P2, so the region is
        // what decided it.
        [Fact]
        public void ATerrorCampaign_HuntsTheCarrierInItsRegion_NotTheRicherOneOutsideIt()
        {
            WorldModel world = World();
            FactionState st, owner;
            List<FactionState> states = States(world, out st, out owner, inRegion: true, outside: true);
            CampaignObjective objective = AddTerror(st);
            var log = new List<string>();

            new FleetManager().Tick(states, world, world.Tuning, log);

            PendingFleetAction hunt = Assert.Single(st.PendingFleets, f => f.IsHunting);
            Assert.Equal("P1", hunt.HuntPreyFleetId);
            Assert.Equal(FocusId, hunt.HuntFocusId);
            Assert.Contains(log, l => l.StartsWith("HUNT_COMMITTED SPRT prey=fleet:P1 ") && l.EndsWith(" campaign=" + FocusId));
            Assert.Equal(T0, objective.LastDispatchUtc);

            world = World();
            states = States(world, out st, out owner, inRegion: true, outside: true);
            new FleetManager().Tick(states, world, world.Tuning, new List<string>());
            PendingFleetAction plain = Assert.Single(st.PendingFleets, f => f.IsHunting);
            Assert.Equal("P2", plain.HuntPreyFleetId);
            Assert.Null(plain.HuntFocusId);
        }

        // Only the carrier outside the region: the terror campaign does not hunt it (the opportunist
        // pass may, under no campaign).
        [Fact]
        public void ATerrorCampaign_DoesNotHuntACarrierOutsideItsRegion()
        {
            WorldModel world = World();
            FactionState st, owner;
            List<FactionState> states = States(world, out st, out owner, inRegion: false, outside: true);
            CampaignObjective objective = AddTerror(st);
            var log = new List<string>();

            new FleetManager().Tick(states, world, world.Tuning, log);

            Assert.DoesNotContain(st.PendingFleets, f => f.HuntFocusId != null);
            Assert.DoesNotContain(log, l => l.Contains(" campaign=" + FocusId));
            Assert.Equal(DateTime.MinValue, objective.LastDispatchUtc);
        }

        // The hunter owns no node near the region, so no sensor of its own reaches the target there.
        // The terror campaign still hunts it; the opportunist, which has only its sensors, does not.
        [Fact]
        public void ATerrorCampaign_HuntsInARegionBeyondItsSensors_WhereTheOpportunistSeesNothing()
        {
            WorldModel world = World();
            world.Graph.Nodes["SENSOR"].OwnerFactionTag = Owner;
            FactionState st, owner;
            List<FactionState> states = States(world, out st, out owner, inRegion: true, outside: false);
            AddTerror(st);
            var log = new List<string>();

            new FleetManager().Tick(states, world, world.Tuning, log);

            PendingFleetAction hunt = Assert.Single(st.PendingFleets, f => f.IsHunting);
            Assert.Equal("P1", hunt.HuntPreyFleetId);
            Assert.Equal(FocusId, hunt.HuntFocusId);

            world = World();
            world.Graph.Nodes["SENSOR"].OwnerFactionTag = Owner;
            states = States(world, out st, out owner, inRegion: true, outside: false);
            log.Clear();
            new FleetManager().Tick(states, world, world.Tuning, log);
            Assert.DoesNotContain(st.PendingFleets, f => f.IsHunting);
            Assert.DoesNotContain(log, l => l.StartsWith("HUNT_"));
        }

        [Fact]
        public void InRegion_ReadsAPositionByItsNearestNode_WithinRange()
        {
            WorldModel world = World();
            NodeRegion belt = NodeRegion.Feature(Region);
            Assert.True(HuntSensing.InRegion(world.Graph, new Vec3(-1, 0, 0), belt, 100));
            // Nearer SENSOR (no feature) than BELT.
            Assert.False(HuntSensing.InRegion(world.Graph, new Vec3(0, 4, 0), belt, 100));
            // Nearest is BELT, but farther than the cap.
            Assert.False(HuntSensing.InRegion(world.Graph, new Vec3(-50, 0, 0), belt, 100));
            Assert.False(HuntSensing.InRegion(world.Graph, new Vec3(-1, 0, 0), NodeRegion.None, 100));
        }

        // ---- parity --------------------------------------------------------------------------------

        // A carrier escorted to exactly the hunter's ceiling: an opportunist will not take it on, a
        // terror campaign does; one escorted to twice the ceiling is hunted by neither.
        [Fact]
        public void ATerrorHunt_CommitsAtDuelParity_WhereAPlainHuntRefuses()
        {
            Assert.True(TerrorHuntsAt(1.0));
            Assert.False(PlainHuntsAt(1.0));
            Assert.False(TerrorHuntsAt(2.0));
            Assert.True(PlainHuntsAt(0.1));
        }

        [Fact]
        public void Commits_TakesParityOnlyWhenAsked()
        {
            Assert.True(HuntPolicy.Commits("weaker", false));
            Assert.False(HuntPolicy.Commits("equal", false));
            Assert.True(HuntPolicy.Commits("equal", true));
            Assert.False(HuntPolicy.Commits("stronger", true));
        }

        private bool TerrorHuntsAt(double escortOverCeiling)
        {
            WorldModel world = World();
            FactionState st, owner;
            List<FactionState> states = States(world, out st, out owner, inRegion: true, outside: false);
            Escort(world, owner, escortOverCeiling);
            AddTerror(st);
            new FleetManager().Tick(states, world, world.Tuning, new List<string>());
            return st.PendingFleets.Any(f => f.HuntPreyFleetId == "P1" && f.HuntFocusId == FocusId);
        }

        private bool PlainHuntsAt(double escortOverCeiling)
        {
            WorldModel world = World();
            FactionState st, owner;
            List<FactionState> states = States(world, out st, out owner, inRegion: true, outside: false);
            Escort(world, owner, escortOverCeiling);
            new FleetManager().Tick(states, world, world.Tuning, new List<string>());
            return st.PendingFleets.Any(f => f.HuntPreyFleetId == "P1");
        }

        private static void Escort(WorldModel world, FactionState owner, double overCeiling)
        {
            double ceiling = RaidReach.CeilingDps(world.Graph.OwnedBy(Hunter), world.PrefabCatalogue, world.Tuning);
            Assert.True(ceiling > 0);
            PendingFleetAction p = owner.PendingFleets[0];
            p.WeaponBands = new List<WeaponBand> { new WeaponBand { Dps = (float)(ceiling * overCeiling), RangeM = 800 } };
            owner.PendingFleets[0] = p;
        }

        // ---- scoring -------------------------------------------------------------------------------

        // A terror campaign whose only action was a hunt the prey paid off closes on it; the same
        // campaign with the same toll paid to an opportunist hunt closes idle.
        [Fact]
        public void AHuntOnlyTerrorCampaign_ClosesOnItsHunt_NotIdle()
        {
            string withHunt = CloseAfterToll(FocusId);
            Assert.StartsWith("TERROR_CAMPAIGN CLOSED SPRT feature=Belt raids=1 won=1 lost=0", withHunt);
            Assert.Contains(" verdict=succeeded", withHunt);

            string opportunist = CloseAfterToll(null);
            Assert.StartsWith("TERROR_CAMPAIGN CLOSED SPRT feature=Belt raids=0 won=0 lost=0", opportunist);
            Assert.Contains(" verdict=idle", opportunist);
        }

        private static string CloseAfterToll(string huntFocusId)
        {
            WorldModel world = World();
            FactionState st, owner;
            List<FactionState> states = AtTheMeeting(world, out st, out owner, huntFocusId);
            CampaignFocus focus = AddTerrorFocus(st, T0.AddMinutes(-30), T0.AddMinutes(1));
            var log = new List<string>();
            PendingFleetResolver.ResolveArrivals(states, world, world.Tuning, new SeededRandom(1), log);
            Assert.Contains(log, l => l.StartsWith("HUNT_TOLL_PAID SPRT prey=fleet:P1"));
            FightRecord fight = Assert.Single(st.Fights);
            Assert.Equal("hunt:P1", fight.RegionKey);
            Assert.Equal(huntFocusId, fight.FocusId);

            world.UtcNow = T0.AddMinutes(2);
            log.Clear();
            Assert.Equal(1, OffensiveCampaigns.Maintain(st, world.Tuning, world.UtcNow, id => true, world,
                                                        world.PrefabCatalogue, log));
            Assert.DoesNotContain(st.CampaignFoci, f => f.Id == focus.Id);
            return Assert.Single(log, l => l.StartsWith("TERROR_CAMPAIGN CLOSED"));
        }

        // The robbery path files the focus on the hunter's copy only; the victim's copy names no
        // campaign of its own.
        [Fact]
        public void ARobbedCarrier_FilesTheCampaignOnTheHuntersCopyOnly()
        {
            WorldModel world = World();
            world.Tuning.InterceptWindowSeconds = 0;
            FactionState st, owner;
            List<FactionState> states = AtTheMeeting(world, out st, out owner, FocusId);
            world.SetTreasury(Owner, 1000);

            PendingFleetResolver.ResolveArrivals(states, world, world.Tuning, new SeededRandom(1), new List<string>());

            FightRecord mine = Assert.Single(st.Fights, f => f.Attacking && f.RegionKey == "hunt:P1");
            Assert.Equal(FocusId, mine.FocusId);
            FightRecord theirs = Assert.Single(owner.Fights, f => !f.Attacking && f.RegionKey == "hunt:P1");
            Assert.Null(theirs.FocusId);
        }

        // ---- fallback ------------------------------------------------------------------------------

        // No carrier to catch: the terror campaign raids its region's node, inside the hunter's
        // node-raid cooldown too (terror is exempt). With a catchable carrier the same tempo hunts it
        // instead and sends no node raid.
        [Fact]
        public void WithNoCatchablePrey_TheCampaignFallsBackToANodeRaid()
        {
            WorldModel world = World();
            FactionState st, owner;
            List<FactionState> states = States(world, out st, out owner, inRegion: false, outside: false);
            AddMark(world);
            st.Fights.Add(new FightRecord { Utc = T0.AddHours(-1), Kind = ActionKind.Raid, Attacking = true, NodeId = "ELSEWHERE" });
            Assert.True(HuntPolicy.InNodeRaidCooldown(st, T0, world.Tuning));
            CampaignObjective objective = AddTerror(st);
            objective.Candidates.Add("MARK");

            new FleetManager().Tick(states, world, world.Tuning, new List<string>());

            PendingFleetAction raid = Assert.Single(st.PendingFleets);
            Assert.False(raid.IsHunting);
            Assert.Equal("MARK", raid.TargetNodeId);

            world = World();
            states = States(world, out st, out owner, inRegion: true, outside: false);
            AddMark(world);
            objective = AddTerror(st);
            objective.Candidates.Add("MARK");
            new FleetManager().Tick(states, world, world.Tuning, new List<string>());
            PendingFleetAction hunt = Assert.Single(st.PendingFleets);
            Assert.True(hunt.IsHunting);
            Assert.Equal(FocusId, hunt.HuntFocusId);
        }

        // ---- the switch ----------------------------------------------------------------------------

        // Switch off: the same terror campaign with a carrier in its region raids its node as before,
        // and nothing hunts.
        [Fact]
        public void WithTheSwitchOff_ATerrorCampaignRaidsItsNode_AndHuntsNothing()
        {
            FeatureSwitch.Set(FeatureSwitch.FleetHunts, false);
            WorldModel world = World();
            FactionState st, owner;
            List<FactionState> states = States(world, out st, out owner, inRegion: true, outside: false);
            AddMark(world);
            CampaignObjective objective = AddTerror(st);
            objective.Candidates.Add("MARK");
            var log = new List<string>();

            new FleetManager().Tick(states, world, world.Tuning, log);

            PendingFleetAction raid = Assert.Single(st.PendingFleets);
            Assert.False(raid.IsHunting);
            Assert.Equal("MARK", raid.TargetNodeId);
            Assert.DoesNotContain(log, l => l.Contains("HUNT_"));
        }

        // ---- persistence ---------------------------------------------------------------------------

        [Fact]
        public void TheCampaignOnAHuntAndItsFight_RoundTrip_AndAnOldFightRecordStillLoads()
        {
            var graph = new SpatialGraph();
            var st = new FactionState { Tag = Hunter, PersonalityId = "factorum" };
            st.PendingFleets.Add(new PendingFleetAction
            {
                Kind = ActionKind.Raid, ActorTag = Hunter, FleetId = "H1",
                HuntPreyFleetId = "P1", HuntPreyTag = Owner, HuntFocusId = FocusId,
            });
            st.Fights.Add(new FightRecord { Utc = T0, Kind = ActionKind.Raid, Attacking = true, RegionKey = "hunt:P1", FocusId = FocusId, AttackerRatio = 1 });
            st.Fights.Add(new FightRecord { Utc = T0, Kind = ActionKind.Raid, Attacking = true, RegionKey = "hunt:P2", AttackerRatio = 1 });

            string json = JsonConvert.SerializeObject(FactionStore.ToBrainDoc(st, graph.OwnedBy(Hunter), FactionStore.DefaultLogCap));
            // Lean: written once for the fight and once for the fleet, never for the record without one.
            Assert.Equal(1, Count(json, "\"Focus\":"));
            Assert.Equal(1, Count(json, "\"HuntFocusId\":"));

            FactionState loaded = FactionStore.ApplyBrainDoc(JsonConvert.DeserializeObject<BrainDoc>(json), new SpatialGraph());
            Assert.Equal(FocusId, loaded.PendingFleets.Single(f => f.FleetId == "H1").HuntFocusId);
            Assert.Equal(FocusId, loaded.Fights.Single(f => f.RegionKey == "hunt:P1").FocusId);
            // The record written without the field is the shape every older brain file holds.
            FightRecord old = loaded.Fights.Single(f => f.RegionKey == "hunt:P2");
            Assert.Null(old.FocusId);
            Assert.True(old.AttackerWon);
        }

        private static int Count(string s, string needle)
        {
            int n = 0, at = 0;
            while ((at = s.IndexOf(needle, at, StringComparison.Ordinal)) >= 0) { n++; at += needle.Length; }
            return n;
        }

        // ---- fixtures ------------------------------------------------------------------------------

        // BELT (the region's node, ISBT's) and the hunter's SENSOR sit by the start of track y=0; P1
        // starts beside BELT. OUT (ISBT's, no feature) and SENSOR2 sit by the start of track y=1000,
        // where P2 starts. YARD, 3000 km down track y=0, holds the fighters.
        private static WorldModel World()
        {
            var cat = new ArmedCatalogue().Add("Fighter", 1000, "Small").Add("Hauler", 0, "Large", 100000);
            WorldModel world = TestSupport.World();
            world.Tuning.NpcAttackStrengthShare = 0;   // the attack reserve is ActiveWarTests'
            world.UtcNow = T0;
            world.PrefabCatalogue = cat;
            Node(world, "BELT", new Vec3(0, 0, 0), Owner).FeatureKey = Region;
            Node(world, "SENSOR", new Vec3(0, 5, 0), Hunter);
            Node(world, "YARD", new Vec3(3000, 50, 0), Hunter).ShipStock["Fighter"] = 10;
            Node(world, "DEST", new Vec3(6000, 0, 0), Owner);
            Node(world, "OUT", new Vec3(0, 1000, 0), Owner);
            Node(world, "SENSOR2", new Vec3(0, 1005, 0), Hunter);
            Node(world, "DEST2", new Vec3(6000, 1000, 0), Owner);
            world.SetTreasury(Hunter, 10_000_000);
            world.SetTreasury(Owner, 10_000_000);
            return world;
        }

        private static SpatialNode Node(WorldModel world, string id, Vec3 pos, string owner)
        {
            SpatialNode n = world.Graph.Add(pos, 0.6, id);
            n.OwnerFactionTag = owner; n.HoldStrength = 1.0; n.Radius = 40;
            return n;
        }

        // A lightly defended node of the region for the campaign to raid.
        private static void AddMark(WorldModel world)
        {
            SpatialNode mark = Node(world, "MARK", new Vec3(4000, -2000, 0), Owner);
            mark.FeatureKey = Region;
            mark.StationWeapons = new List<WeaponBand> { new WeaponBand { Dps = 100, RangeM = 800 } };
        }

        private static List<FactionState> States(WorldModel world, out FactionState hunter, out FactionState owner,
                                                 bool inRegion, bool outside)
        {
            hunter = new FactionState { Tag = Hunter, RngSeed = 1, PersonalityId = "factorum" };
            hunter.Relations[Owner] = -0.9;
            owner = new FactionState { Tag = Owner, RngSeed = 3, PersonalityId = "mercantile" };
            if (inRegion)
                owner.PendingFleets.Add(Carrier(world, "P1", new Vec3(-1, 0, 0), new Vec3(6000, 0, 0), "DEST", 100_000, T0));
            if (outside)
                owner.PendingFleets.Add(Carrier(world, "P2", new Vec3(-1, 1000, 0), new Vec3(6000, 1000, 0), "DEST2", 300_000, T0));
            return new List<FactionState> { hunter, owner };
        }

        private static CampaignObjective AddTerror(FactionState st)
        {
            CampaignFocus focus = AddTerrorFocus(st, T0.AddMinutes(-30), T0.AddHours(2));
            return focus.Objectives[0];
        }

        private static CampaignFocus AddTerrorFocus(FactionState st, DateTime setAt, DateTime expires)
        {
            var objective = new CampaignObjective { Kind = CampaignObjectiveKind.Terrorise, Cause = CampaignCause.Terror };
            NodeRegion.Feature(Region).ApplyTo(objective);
            var focus = new CampaignFocus { Id = FocusId, CenterNodeId = "YARD", SetAtUtc = setAt, ExpiresAtUtc = expires };
            focus.RegionMembers.Add("YARD");
            focus.Objectives.Add(objective);
            st.CampaignFoci.Add(focus);
            return focus;
        }

        // A hunter already holding its ambush at the origin, and the carrier just past it.
        private static List<FactionState> AtTheMeeting(WorldModel world, out FactionState hunter, out FactionState owner,
                                                       string huntFocusId)
        {
            List<FactionState> states = States(world, out hunter, out owner, inRegion: false, outside: false);
            owner.PendingFleets.Add(Carrier(world, "P1", new Vec3(-5, 0, 0), new Vec3(6000, 0, 0), "DEST", 100_000, T0.AddSeconds(-10)));
            hunter.PendingFleets.Add(new PendingFleetAction
            {
                Kind = ActionKind.Raid, ActorTag = Hunter, FleetId = "H1",
                HuntPreyFleetId = "P1", HuntPreyTag = Owner, HuntFocusId = huntFocusId,
                CurrentStopKind = FleetStopKind.Intercept,
                OriginPosKm = new Vec3(0, 0, 0), TargetPosKm = new Vec3(0, 0, 0),
                OriginNodeId = "YARD", ReturnNodeId = "YARD",
                DepartedUtc = T0.AddSeconds(-60), EstimatedArrivalUtc = T0.AddSeconds(60),
                WeaponBands = new List<WeaponBand> { new WeaponBand { Dps = 5000, RangeM = 800 } },
                ShipPrefabId = "Fighter", ConvoySize = 5,
                RemainingStops = new List<FleetStop>
                {
                    new FleetStop { NodeId = "YARD", Kind = FleetStopKind.Return, PositionKm = new Vec3(3000, 50, 0) },
                },
            });
            return states;
        }

        private static PendingFleetAction Carrier(WorldModel world, string id, Vec3 from, Vec3 to, string dest,
                                                  long ingots, DateTime departed)
        {
            return new PendingFleetAction
            {
                Kind = ActionKind.Haul, ActorTag = Owner, FleetId = id,
                CurrentStopKind = FleetStopKind.Service,
                OriginPosKm = from, TargetPosKm = to, TargetNodeId = dest, TargetTag = Owner,
                DepartedUtc = departed,
                EstimatedArrivalUtc = departed.AddMinutes(world.Tuning.TransitTimeMins(from.DistanceTo(to))),
                ShipPrefabId = "Hauler", ConvoySize = 1,
                Cargo = new Dictionary<string, long> { { "IronIngot", ingots } },
                CargoValue = ingots * 10,
            };
        }
    }
}
