using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Factions.Core;
using Newtonsoft.Json;
using Xunit;
using static Factions.Core.Tests.ArmedYard;

namespace Factions.Core.Tests
{
    /// <summary>Slice 4a of FAC-617 (docs/fleet-doctrine-plan.md): a hunter robs NPC carriers. Every
    /// claim is paired with the case that must not behave the same way, in the same world.</summary>
    [Collection(FeatureSwitchCollection.Name)]
    public class HuntCarrierTests : IDisposable
    {
        private static readonly DateTime T0 = new DateTime(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);
        private const string Hunter = "SPRT";
        private const string Owner = "ISBT";

        public HuntCarrierTests() { FeatureSwitch.Set(FeatureSwitch.FleetHunts, true); }
        public void Dispose() { FeatureSwitch.Set(FeatureSwitch.FleetHunts, true); }

        // ---- choosing and committing ---------------------------------------------------------------

        // A carrier flying past the hunter's sensor node toward its yard: the yard is far enough down
        // the track to be there first, so the hunter commits an ambush.
        [Fact]
        public void AHunter_CommitsOnAWeakerNpcCarrier_AsAnAmbushAheadOfIt()
        {
            WorldModel world = World();
            FactionState st, owner;
            List<FactionState> states = States(world, out st, out owner);
            var log = new List<string>();

            new FleetManager().Tick(states, world, world.Tuning, log);

            PendingFleetAction hunt = Assert.Single(st.PendingFleets, f => f.IsHunting);
            Assert.Equal("P1", hunt.HuntPreyFleetId);
            Assert.Equal(Owner, hunt.HuntPreyTag);
            Assert.Equal(ActionKind.Raid, hunt.Kind);
            Assert.Null(hunt.TargetNodeId);
            Assert.Equal("YARD", hunt.OriginNodeId);
            FleetStop ambush = Assert.Single(hunt.RemainingStops, s => s.Kind == FleetStopKind.Intercept);
            Assert.True(ambush.HasPosition);
            Assert.Equal(ambush.PositionKm.X, hunt.TargetPosKm.X, 3);
            // Ahead of the carrier, short of the yard's far side.
            Assert.InRange(ambush.PositionKm.X, 500, 3500);
            Assert.Equal(FleetStopKind.Return, hunt.RemainingStops[hunt.RemainingStops.Count - 1].Kind);
            Assert.Contains(log, l => l.StartsWith("HUNT_COMMITTED SPRT prey=fleet:P1 owner=ISBT kind=Haul")
                                      && l.Contains("meet=ambush"));
            Assert.True(st.HuntOwnerStamps.ContainsKey(Owner));
            Assert.Equal(10_000_000 - world.Tuning.RaidCost, world.GetTreasury(Hunter));
        }

        /// <summary>With the hulls free, a hunt is drawn to take its prey without a fight (FAC-702): the carrier
        /// classes <c>weaker</c> against what flies, more than a fighter past the overwhelm margin's size.</summary>
        [Fact]
        public void WithHullsFree_AHuntIsSizedToRobWithoutAFight()
        {
            WorldModel world = World();
            FactionState st, owner;
            List<FactionState> states = States(world, out st, out owner);
            PendingFleetAction armed = owner.PendingFleets[0];
            armed.WeaponBands = new List<WeaponBand> { new WeaponBand { Dps = 3000, RangeM = 800 } };
            owner.PendingFleets[0] = armed;
            var log = new List<string>();

            new FleetManager().Tick(states, world, world.Tuning, log);

            PendingFleetAction hunt = Assert.Single(st.PendingFleets, f => f.IsHunting);
            double have = ShipPool.TotalDps(hunt.WeaponBands);
            string line = Assert.Single(log, l => l.StartsWith("HUNT_COMMITTED SPRT"));
            int at = line.IndexOf(" preyDps=", StringComparison.Ordinal) + 9;
            double prey = double.Parse(line.Substring(at, line.IndexOf(' ', at) - at), System.Globalization.CultureInfo.InvariantCulture);
            Assert.True(prey > 0, line);
            Assert.True(have > prey * world.Tuning.RaidOverwhelmMargin + 1000, "have " + have + " prey " + prey);
            Assert.True(have >= HuntPolicy.LeastLossDps(prey, world.Tuning), "have " + have + " prey " + prey);
            Assert.Equal("weaker", PendingFleetResolver.ClassifyConvoy(prey, have, world.Tuning));
        }

        [Fact]
        public void APlayerFactionsCarrier_IsNotPrey()
        {
            WorldModel world = World();
            FactionState st, owner;
            List<FactionState> states = States(world, out st, out owner);
            owner.IsPlayerFaction = true;
            var log = new List<string>();

            new FleetManager().Tick(states, world, world.Tuning, log);

            Assert.DoesNotContain(st.PendingFleets, f => f.IsHunting);
            Assert.DoesNotContain(log, l => l.StartsWith("HUNT_COMMITTED"));
        }

        [Fact]
        public void ANonHostileOwnersCarrier_IsNotPrey_AndNorIsOneUnderTruce()
        {
            WorldModel world = World();
            FactionState st, owner;
            List<FactionState> states = States(world, out st, out owner);
            st.Relations[Owner] = 0.0;
            new FleetManager().Tick(states, world, world.Tuning, new List<string>());
            Assert.DoesNotContain(st.PendingFleets, f => f.IsHunting);

            world = World();
            states = States(world, out st, out owner);
            st.TruceUntil[Owner] = T0.AddHours(1);
            new FleetManager().Tick(states, world, world.Tuning, new List<string>());
            Assert.DoesNotContain(st.PendingFleets, f => f.IsHunting);
        }

        // The carrier is escorted beyond anything the hunter can field: no commit.
        [Fact]
        public void AnEscortedCarrier_StrongerThanTheHuntersCeiling_IsNotHunted()
        {
            WorldModel world = World();
            FactionState st, owner;
            List<FactionState> states = States(world, out st, out owner);
            PendingFleetAction prey = owner.PendingFleets[0];
            prey.WeaponBands = new List<WeaponBand> { new WeaponBand { Dps = 1_000_000, RangeM = 800 } };
            owner.PendingFleets[0] = prey;

            new FleetManager().Tick(states, world, world.Tuning, new List<string>());

            Assert.DoesNotContain(st.PendingFleets, f => f.IsHunting);
        }

        [Fact]
        public void WithTheSwitchOff_NoHuntIsChosen()
        {
            FeatureSwitch.Set(FeatureSwitch.FleetHunts, false);
            WorldModel world = World();
            FactionState st, owner;
            List<FactionState> states = States(world, out st, out owner);
            var log = new List<string>();

            new FleetManager().Tick(states, world, world.Tuning, log);

            Assert.DoesNotContain(st.PendingFleets, f => f.IsHunting);
            Assert.DoesNotContain(log, l => l.Contains("HUNT_"));
            Assert.Equal(10_000_000, world.GetTreasury(Hunter));
        }

        // ---- concurrency and the claim -------------------------------------------------------------

        [Fact]
        public void AHunterAtItsConcurrencyCap_CommitsNothing_OneBelowItCommits()
        {
            WorldModel world = World();
            FactionState st, owner;
            List<FactionState> states = States(world, out st, out owner);
            for (int i = 0; i < world.Tuning.HuntMaxConcurrent; i++) st.PendingFleets.Add(LiveHunt("X" + i, "Q" + i));
            new FleetManager().Tick(states, world, world.Tuning, new List<string>());
            Assert.Equal(world.Tuning.HuntMaxConcurrent, st.PendingFleets.Count(f => f.IsHunting));

            world = World();
            states = States(world, out st, out owner);
            for (int i = 0; i < world.Tuning.HuntMaxConcurrent - 1; i++) st.PendingFleets.Add(LiveHunt("X" + i, "Q" + i));
            new FleetManager().Tick(states, world, world.Tuning, new List<string>());
            Assert.Equal(world.Tuning.HuntMaxConcurrent, st.PendingFleets.Count(f => f.IsHunting));
            Assert.Contains(st.PendingFleets, f => f.HuntPreyFleetId == "P1");
        }

        // Two hunters see the same carrier in the same pass: exactly one takes it.
        [Fact]
        public void APreyIsHuntedByOneHunterOnly()
        {
            WorldModel world = World();
            FactionState st, owner;
            List<FactionState> states = States(world, out st, out owner);
            SpatialNode yard2 = world.Graph.Add(new Vec3(3000, -50, 0), 0.6, "YARD2");
            yard2.OwnerFactionTag = "RDR2"; yard2.HoldStrength = 1.0; yard2.Radius = 40; yard2.ShipStock["Fighter"] = 10;
            SpatialNode sensor2 = world.Graph.Add(new Vec3(0, -1, 0), 0.6, "SENSOR2");
            sensor2.OwnerFactionTag = "RDR2"; sensor2.HoldStrength = 1.0; sensor2.Radius = 40;
            world.SetTreasury("RDR2", 10_000_000);
            var second = new FactionState { Tag = "RDR2", RngSeed = 2, PersonalityId = "raider" };
            second.Relations[Owner] = -0.9;
            states.Add(second);

            new FleetManager().Tick(states, world, world.Tuning, new List<string>());

            int hunts = st.PendingFleets.Count(f => f.HuntPreyFleetId == "P1")
                        + second.PendingFleets.Count(f => f.HuntPreyFleetId == "P1");
            Assert.Equal(1, hunts);
        }

        // ---- the meeting's geometry ----------------------------------------------------------------

        [Fact]
        public void AnAmbush_IsPlannedOnlyFromAPointAheadOfThePrey()
        {
            WorldModel world = World();
            PendingFleetAction prey = Carrier(world, Owner, "P1", new Vec3(-1, 0, 0), new Vec3(6000, 0, 0), T0);
            SpatialNode yard = world.Graph.Nodes["YARD"];
            SpatialNode sensor = world.Graph.Nodes["SENSOR"];

            HuntMeeting ahead = HuntPlanner.Plan(prey, new List<SpatialNode> { yard }, null, world, world.Tuning, T0);
            Assert.True(ahead.Found);
            Assert.False(ahead.AtDwell);
            Assert.True(ahead.HunterAtUtc.AddSeconds(world.Tuning.HuntArrivalMarginSeconds) <= ahead.PreyAtUtc);

            // From the carrier's own side of the track nothing catches it: every fleet flies the same
            // speed, so a hunter starting beside it never gets ahead by the margin.
            HuntMeeting behind = HuntPlanner.Plan(prey, new List<SpatialNode> { sensor }, null, world, world.Tuning, T0);
            Assert.False(behind.Found);
        }

        [Fact]
        public void AMinerOnItsDwell_IsMetAtItsDeposit_WhenTheHunterArrivesBeforeTheDwellEnds()
        {
            WorldModel world = World();
            SpatialNode yard = world.Graph.Nodes["YARD"];
            var miner = new PendingFleetAction
            {
                Kind = ActionKind.Mine, ActorTag = Owner, FleetId = "M1", CurrentStopKind = FleetStopKind.Mine,
                OriginPosKm = new Vec3(2000, 0, 0), TargetPosKm = new Vec3(2000, 0, 0),
                DepartedUtc = T0.AddMinutes(-1), EstimatedArrivalUtc = T0.AddMinutes(30), ShipPrefabId = "Hauler",
            };

            HuntMeeting m = HuntPlanner.Plan(miner, new List<SpatialNode> { yard }, null, world, world.Tuning, T0);
            Assert.True(m.Found);
            Assert.True(m.AtDwell);
            Assert.Equal(2000, m.PointKm.X, 3);
            Assert.Equal(miner.EstimatedArrivalUtc, m.HoldUntilUtc);

            miner.EstimatedArrivalUtc = T0.AddSeconds(5);
            Assert.False(HuntPlanner.Plan(miner, new List<SpatialNode> { yard }, null, world, world.Tuning, T0).Found);
        }

        // ---- the toll ------------------------------------------------------------------------------

        [Fact]
        public void TheOwnerPaysTheToll_WhenItCanAndItIsCheaper_AndTheCarrierFliesOnUntouched()
        {
            WorldModel world = World();
            FactionState st, owner;
            List<FactionState> states = AtTheMeeting(world, out st, out owner);
            PendingFleetAction before = owner.PendingFleets[0];
            long value = HuntToll.CargoValue(before, world, null);
            long toll = HuntToll.Toll(value, world.Tuning);
            Assert.True(toll < HuntToll.ExpectedRobbery(value, 0, world.Tuning));
            var log = new List<string>();

            PendingFleetResolver.ResolveArrivals(states, world, world.Tuning, new SeededRandom(1), log);

            Assert.Equal(10_000_000 - toll, world.GetTreasury(Owner));
            Assert.Equal(10_000_000 + toll, world.GetTreasury(Hunter));
            PendingFleetAction prey = owner.PendingFleets.Single(f => f.FleetId == "P1");
            Assert.False(prey.Intercepted);
            Assert.Equal(FleetStopKind.Service, prey.CurrentStopKind);
            Assert.Null(prey.InterceptedByFleetId);
            Assert.Equal(before.Cargo["IronIngot"], prey.Cargo["IronIngot"]);
            Assert.Empty(world.Incidents);
            Assert.Contains(log, l => l.StartsWith("HUNT_TOLL_PAID SPRT prey=fleet:P1 payer=ISBT amount=" + toll));

            PendingFleetAction hunter = st.PendingFleets.Single(f => f.FleetId == "H1");
            Assert.Equal(PendingFleetResolver.HuntTollRetreat, hunter.RetreatReason);
            Assert.Equal(FleetStopKind.Return, hunter.CurrentStopKind);
            FightRecord fight = Assert.Single(st.Fights);
            Assert.Equal("hunt:P1", fight.RegionKey);
            Assert.True(fight.AttackerWon);
            Assert.Empty(owner.Fights);
        }

        // The same meeting with an owner that cannot afford the toll: the robbery runs instead, the
        // incident is filed against the owner, and nobody declares war.
        [Fact]
        public void AnOwnerThatCannotPay_IsRobbed_AndTheIncidentNamesIt_WithoutAWar()
        {
            WorldModel world = World();
            world.Tuning.InterceptWindowSeconds = 0;
            FactionState st, owner;
            List<FactionState> states = AtTheMeeting(world, out st, out owner);
            world.SetTreasury(Owner, 1000);
            double earnedBefore = owner.EarnedRelationTo(Hunter);
            long cargoBefore = owner.PendingFleets[0].Cargo["IronIngot"];
            var log = new List<string>();

            PendingFleetResolver.ResolveArrivals(states, world, world.Tuning, new SeededRandom(1), log);

            Assert.Equal(1000, world.GetTreasury(Owner));
            Assert.Contains(log, l => l.StartsWith("HUNT_CAUGHT SPRT prey=fleet:P1 owner=ISBT")
                                      && l.Contains("refused=" + HuntToll.RefusedTreasury));
            Assert.Contains(log, l => l.Contains("RAID_LOOTS"));
            Assert.DoesNotContain(log, l => l.StartsWith("HUNT_TOLL_PAID"));
            PendingFleetAction prey = owner.PendingFleets.Single(f => f.FleetId == "P1");
            Assert.True(prey.Cargo == null || !prey.Cargo.ContainsKey("IronIngot") || prey.Cargo["IronIngot"] < cargoBefore);

            RaidIncident incident = Assert.Single(world.Incidents);
            Assert.Equal(Hunter, incident.Attacker);
            Assert.Equal(Owner, incident.Victim);
            Assert.Null(incident.NodeId);
            Assert.Equal(earnedBefore, owner.EarnedRelationTo(Hunter));

            Assert.Contains(st.Fights, f => f.Attacking && f.RegionKey == "hunt:P1" && f.NodeId == null);
            Assert.Contains(owner.Fights, f => !f.Attacking && f.OpponentTag == Hunter && f.RegionKey == "hunt:P1");
            // The hunt is over: the hunter turns home and no longer holds the claim.
            PendingFleetAction after = st.PendingFleets.Single(f => f.FleetId == "H1");
            Assert.False(HuntPolicy.IsLiveHunt(after));
            Assert.Equal(FleetStopKind.Return, after.CurrentStopKind);
        }

        // With an interception window the refusal holds both fleets where the carrier was caught, off
        // any node, and the carrier's leg is queued behind the hold.
        [Fact]
        public void ARefusalWithAWindow_HoldsTheCarrierWhereItWasCaught()
        {
            WorldModel world = World();
            FactionState st, owner;
            List<FactionState> states = AtTheMeeting(world, out st, out owner);
            world.SetTreasury(Owner, 1000);

            PendingFleetResolver.ResolveArrivals(states, world, world.Tuning, new SeededRandom(1), new List<string>());

            PendingFleetAction prey = owner.PendingFleets.Single(f => f.FleetId == "P1");
            Assert.Equal(FleetStopKind.Intercept, prey.CurrentStopKind);
            Assert.Equal("H1", prey.InterceptedByFleetId);
            Assert.Null(prey.TargetNodeId);
            Assert.True(prey.TargetPosKm.DistanceTo(new Vec3(0, 0, 0)) <= world.Tuning.HuntCatchKm);
            Assert.Equal(FleetStopKind.Service, prey.RemainingStops[0].Kind);
            Assert.Equal("DEST", prey.RemainingStops[0].NodeId);
            Assert.Equal(T0.AddSeconds(world.Tuning.InterceptWindowSeconds),
                         st.PendingFleets.Single(f => f.FleetId == "H1").EstimatedArrivalUtc);

            // When the window ends the encounter is decided and the incident filed.
            world.UtcNow = T0.AddSeconds(world.Tuning.InterceptWindowSeconds + 1);
            var log = new List<string>();
            PendingFleetResolver.ResolveArrivals(states, world, world.Tuning, new SeededRandom(1), log);
            Assert.Contains(log, l => l.Contains("RAID_LOOTS"));
            Assert.Single(world.Incidents, i => i.Victim == Owner && i.Attacker == Hunter);
        }

        // A robbery decided when the window ends is the hunt's one ending: the hunter leaves its hold
        // for home, so neither the robbed ship flying on nor one whose hull was lost reads
        // as HUNT_LOST on a later pass.
        [Theory]
        [InlineData(0.0)]
        [InlineData(1.0)]
        public void ARobberyAfterTheWindow_IsTheHuntsOnlyEnding(double hullLossChance)
        {
            WorldModel world = World();
            world.Tuning.ConvoyWeakHullLossChance = hullLossChance;
            world.Tuning.ConvoyWeakHullLossChanceFriendly = hullLossChance;
            FactionState st, owner;
            List<FactionState> states = AtTheMeeting(world, out st, out owner);
            world.SetTreasury(Owner, 1000);
            var log = new List<string>();

            PendingFleetResolver.ResolveArrivals(states, world, world.Tuning, new SeededRandom(1), log);
            world.UtcNow = T0.AddSeconds(world.Tuning.InterceptWindowSeconds + 1);
            PendingFleetResolver.ResolveArrivals(states, world, world.Tuning, new SeededRandom(1), log);

            Assert.Contains(log, l => l.Contains("RAID_LOOTS"));
            PendingFleetAction after = st.PendingFleets.Single(f => f.FleetId == "H1");
            Assert.False(HuntPolicy.IsLiveHunt(after));
            Assert.Equal(PendingFleetResolver.HuntRobbedRetreat, after.RetreatReason);

            for (int s = 1; s <= 12; s++)
            {
                world.UtcNow = T0.AddSeconds(world.Tuning.InterceptWindowSeconds + 1 + s * 10);
                PendingFleetResolver.ResolveArrivals(states, world, world.Tuning, new SeededRandom(s), log);
            }
            Assert.Single(log, l => l.StartsWith("HUNT_CAUGHT SPRT prey=fleet:P1"));
            Assert.DoesNotContain(log, l => l.StartsWith("HUNT_LOST"));
            Assert.DoesNotContain(log, l => l.StartsWith("HUNT_TOLL_PAID"));
        }

        [Fact]
        public void AMaterialisedCarrier_IsLeftToTheGrids()
        {
            WorldModel world = World();
            FactionState st, owner;
            List<FactionState> states = AtTheMeeting(world, out st, out owner);
            PendingFleetAction p = owner.PendingFleets[0];
            p.MaterialisedEntityId = 42;
            owner.PendingFleets[0] = p;
            var log = new List<string>();

            PendingFleetResolver.ResolveArrivals(states, world, world.Tuning, new SeededRandom(1), log);

            Assert.DoesNotContain(log, l => l.StartsWith("HUNT_"));
            Assert.Equal(10_000_000, world.GetTreasury(Owner));
            Assert.True(st.PendingFleets.Single(f => f.FleetId == "H1").IsHunting);
        }

        [Fact]
        public void APreyThatIsGone_EndsTheHunt_AndTheHunterGoesHome()
        {
            WorldModel world = World();
            FactionState st, owner;
            List<FactionState> states = AtTheMeeting(world, out st, out owner);
            owner.PendingFleets.Clear();
            var log = new List<string>();

            PendingFleetResolver.ResolveArrivals(states, world, world.Tuning, new SeededRandom(1), log);

            Assert.Contains(log, l => l.StartsWith("HUNT_LOST SPRT prey=fleet:P1 owner=ISBT reason=gone"));
            Assert.Equal(FleetStopKind.Return, st.PendingFleets.Single(f => f.FleetId == "H1").CurrentStopKind);
        }

        // ---- persistence ---------------------------------------------------------------------------

        [Fact]
        public void TheHuntAndTheOwnerStamps_RoundTripThroughTheBrainFile()
        {
            var graph = new SpatialGraph();
            var st = new FactionState { Tag = Hunter, PersonalityId = "raider" };
            st.PendingFleets.Add(LiveHunt("H1", "P1"));
            st.PendingFleets.Add(new PendingFleetAction { Kind = ActionKind.Raid, ActorTag = Hunter, FleetId = "R2", TargetNodeId = "N1" });
            st.HuntOwnerStamps[Owner] = T0;

            string dir = Path.Combine(Path.GetTempPath(), "factions-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                var store = new FactionStore(dir);
                BrainDoc doc = FactionStore.ToBrainDoc(st, graph.OwnedBy(Hunter), FactionStore.DefaultLogCap);
                store.SaveBrain(doc);
                FactionState loaded = FactionStore.ApplyBrainDoc(store.LoadBrain(Hunter), new SpatialGraph());

                PendingFleetAction h = loaded.PendingFleets.Single(f => f.FleetId == "H1");
                Assert.Equal("P1", h.HuntPreyFleetId);
                Assert.Equal(Owner, h.HuntPreyTag);
                Assert.False(loaded.PendingFleets.Single(f => f.FleetId == "R2").IsHunting);
                Assert.Equal(T0, loaded.HuntOwnerStamps[Owner]);
            }
            finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }

            // Lean: a faction that never hunted writes neither key.
            var plain = new FactionState { Tag = "B" };
            plain.PendingFleets.Add(new PendingFleetAction { Kind = ActionKind.Haul, ActorTag = "B", FleetId = "F" });
            string json = JsonConvert.SerializeObject(FactionStore.ToBrainDoc(plain, graph.OwnedBy("B"), FactionStore.DefaultLogCap));
            Assert.DoesNotContain("HuntPrey", json);
            Assert.DoesNotContain("HuntOwnerStamps", json);
        }

        [Fact]
        public void ABrainFileWrittenBeforeHunts_StillLoads()
        {
            string path = Path.Combine(AppContext.BaseDirectory, "Fixtures", "UNKN.brain.json");
            BrainDoc doc = JsonConvert.DeserializeObject<BrainDoc>(File.ReadAllText(path));
            FactionState loaded = FactionStore.ApplyBrainDoc(doc, new SpatialGraph());
            Assert.Empty(loaded.HuntOwnerStamps);
            Assert.DoesNotContain(loaded.PendingFleets, f => f.IsHunting);
        }

        // ---- fixtures ------------------------------------------------------------------------------

        // SENSOR sits on the carrier's track and sees it; YARD, 3000 km down the track, holds the
        // fighters. The carrier flies -x to +x from beside SENSOR toward DEST.
        private static WorldModel World()
        {
            var cat = new ArmedCatalogue().Add("Fighter", 1000, "Small").Add("Hauler", 0, "Large", 100000);
            WorldModel world = TestSupport.World();
            world.UtcNow = T0;
            world.PrefabCatalogue = cat;
            SpatialNode sensor = world.Graph.Add(new Vec3(0, 0, 0), 0.6, "SENSOR");
            sensor.OwnerFactionTag = Hunter; sensor.HoldStrength = 1.0; sensor.Radius = 40;
            SpatialNode yard = world.Graph.Add(new Vec3(3000, 50, 0), 0.6, "YARD");
            yard.OwnerFactionTag = Hunter; yard.HoldStrength = 1.0; yard.Radius = 40;
            yard.ShipStock["Fighter"] = 10;
            SpatialNode dest = world.Graph.Add(new Vec3(6000, 0, 0), 0.6, "DEST");
            dest.OwnerFactionTag = Owner; dest.HoldStrength = 1.0; dest.Radius = 40;
            world.SetTreasury(Hunter, 10_000_000);
            world.SetTreasury(Owner, 10_000_000);
            return world;
        }

        private static List<FactionState> States(WorldModel world, out FactionState hunter, out FactionState owner)
        {
            hunter = new FactionState { Tag = Hunter, RngSeed = 1, PersonalityId = "raider" };
            hunter.Relations[Owner] = -0.9;
            owner = new FactionState { Tag = Owner, RngSeed = 3, PersonalityId = "mercantile" };
            owner.PendingFleets.Add(Carrier(world, Owner, "P1", new Vec3(-1, 0, 0), new Vec3(6000, 0, 0), T0));
            return new List<FactionState> { hunter, owner };
        }

        // A hunter already holding its ambush at the origin, and the carrier just past it.
        private static List<FactionState> AtTheMeeting(WorldModel world, out FactionState hunter, out FactionState owner)
        {
            List<FactionState> states = States(world, out hunter, out owner);
            owner.PendingFleets[0] = Carrier(world, Owner, "P1", new Vec3(-5, 0, 0), new Vec3(6000, 0, 0), T0.AddSeconds(-10));
            hunter.PendingFleets.Add(new PendingFleetAction
            {
                Kind = ActionKind.Raid, ActorTag = Hunter, FleetId = "H1",
                HuntPreyFleetId = "P1", HuntPreyTag = Owner,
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

        private static PendingFleetAction Carrier(WorldModel world, string tag, string id, Vec3 from, Vec3 to, DateTime departed)
        {
            return new PendingFleetAction
            {
                Kind = ActionKind.Haul, ActorTag = tag, FleetId = id,
                CurrentStopKind = FleetStopKind.Service,
                OriginPosKm = from, TargetPosKm = to, TargetNodeId = "DEST", TargetTag = tag,
                DepartedUtc = departed,
                EstimatedArrivalUtc = departed.AddMinutes(world.Tuning.TransitTimeMins(from.DistanceTo(to))),
                ShipPrefabId = "Hauler", ConvoySize = 1,
                Cargo = new Dictionary<string, long> { { "IronIngot", 100_000 } },
                CargoValue = 1_000_000,
            };
        }

        private static PendingFleetAction LiveHunt(string fleetId, string preyId)
        {
            return new PendingFleetAction
            {
                Kind = ActionKind.Raid, ActorTag = Hunter, FleetId = fleetId,
                HuntPreyFleetId = preyId, HuntPreyTag = Owner,
                CurrentStopKind = FleetStopKind.Service,
                DepartedUtc = T0, EstimatedArrivalUtc = T0.AddMinutes(5),
            };
        }
    }
}
