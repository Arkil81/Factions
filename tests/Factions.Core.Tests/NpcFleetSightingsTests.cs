using System;
using System.Collections.Generic;
using Factions.Core;
using Newtonsoft.Json;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>FAC-686: an NPC learns a player's fleet strength from fleets its own sensors grade at Armament,
    /// and musters against it without being raided.</summary>
    public class NpcFleetSightingsTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);

        private static WorldModel World(out FactionState npc, out FactionState player)
        {
            WorldModel w = TestSupport.World();
            w.UtcNow = T0;
            SpatialNode home = w.Graph.Add(new Vec3(0, 0, 0), 0.6, "HOME");
            home.OwnerFactionTag = "FCTM"; home.HoldStrength = 0.9; home.Radius = 5;
            npc = new FactionState { Tag = "FCTM", RngSeed = 1 };
            player = new FactionState { Tag = "NBS", IsPlayerFaction = true, RngSeed = 2 };
            return w;
        }

        private static PendingFleetAction Raid(string id, Vec3 at, float dps)
        {
            return new PendingFleetAction
            {
                ActorTag = "NBS", FleetId = id, Kind = ActionKind.Raid, ConvoySize = 1,
                OriginPosKm = at, TargetPosKm = at, DepartedUtc = T0.AddHours(-1), EstimatedArrivalUtc = T0.AddHours(1),
                WeaponBands = new List<WeaponBand> { new WeaponBand { Dps = dps, RangeM = 800 } },
            };
        }

        [Fact]
        public void AFleetThroughTheSensorRange_IsRecorded_AFarOneIsNot()
        {
            FactionState fctm, nbs;
            WorldModel w = World(out fctm, out nbs);
            FactionTuning t = w.Tuning;
            nbs.PendingFleets.Add(Raid("FAR", new Vec3(5000, 0, 0), 900000));
            NpcFleetSightings.PassStats far = NpcFleetSightings.Observe(new[] { fctm, nbs }, w, t, w.UtcNow);
            Assert.Equal(1, far.PlayerFleets);
            Assert.Equal(0, fctm.Sightings.Count);

            nbs.PendingFleets.Add(Raid("NEAR", new Vec3(1, 0, 0), 5000));
            NpcFleetSightings.Observe(new[] { fctm, nbs }, w, t, w.UtcNow);
            FleetSighting seen;
            Assert.True(fctm.Sightings.TryGet("NBS", T0, FactionIntelEstimate.FleetWindow(t), out seen));
            Assert.Equal(5000f, seen.Dps);
            Assert.Equal(0, nbs.Sightings.Count);                         // a player's own record is not this one
        }

        [Fact]
        public void ASighting_IsWhatTheMusterArmsAgainst_WithoutARaid()
        {
            FactionState fctm, nbs;
            WorldModel w = World(out fctm, out nbs);
            nbs.PendingFleets.Add(Raid("NEAR", new Vec3(1, 0, 0), 250000));
            NpcFleetSightings.Observe(new[] { fctm, nbs }, w, w.Tuning, w.UtcNow);
            MusterThreat.Reading r = MusterThreat.Strongest(fctm, new[] { fctm, nbs }, w, w.Tuning);
            Assert.Equal("sighting", r.Source);
            Assert.Equal("NBS", r.PlayerTag);
            Assert.Equal(250000, r.Dps);

            w.UtcNow = T0 + FactionIntelEstimate.FleetWindow(w.Tuning) + TimeSpan.FromMinutes(1);
            nbs.PendingFleets.Clear();
            NpcFleetSightings.Observe(new[] { fctm, nbs }, w, w.Tuning, w.UtcNow);
            Assert.Equal(0, fctm.Sightings.Count);                        // aged out, bounded
        }

        [Fact]
        public void TheRecord_SurvivesARestart_AndIsOmittedWhenEmpty()
        {
            FactionState fctm, nbs;
            WorldModel w = World(out fctm, out nbs);
            fctm.Sightings.Record("NBS", 123456, T0, FactionIntelEstimate.FleetWindow(w.Tuning));
            string json = JsonConvert.SerializeObject(FactionStore.ToBrainDoc(fctm, new SpatialNode[0], 10));
            FactionState back = FactionStore.ApplyBrainDoc(JsonConvert.DeserializeObject<BrainDoc>(json), w.Graph);
            FleetSighting seen;
            Assert.True(back.Sightings.TryGet("NBS", T0, FactionIntelEstimate.FleetWindow(w.Tuning), out seen));
            Assert.Equal(123456f, seen.Dps);
            Assert.Equal(T0, seen.Utc);
            Assert.DoesNotContain("Sightings", JsonConvert.SerializeObject(
                FactionStore.ToBrainDoc(new FactionState { Tag = "X" }, new SpatialNode[0], 10)));
        }

        /// <summary>A pass grades the stretch flown since the last one, so a fleet that crossed the sensor's
        /// range between two passes is seen.</summary>
        [Fact]
        public void AFleetThatCrossedTheRangeBetweenTwoPasses_IsSeen()
        {
            FactionState fctm, nbs;
            WorldModel w = World(out fctm, out nbs);
            FactionTuning t = w.Tuning;
            var crossing = Raid("X", new Vec3(-600, 1, 0), 7000);
            crossing.TargetPosKm = new Vec3(600, 1, 0);
            crossing.DepartedUtc = T0.AddMinutes(-1);
            crossing.EstimatedArrivalUtc = T0.AddMinutes(1);
            nbs.PendingFleets.Add(crossing);
            Assert.True(crossing.CurrentPosKm(T0.AddMinutes(-1), t).X < -100);
            Assert.True(crossing.CurrentPosKm(T0.AddMinutes(1), t).X > 100);
            w.UtcNow = T0.AddMinutes(1);
            NpcFleetSightings.Observe(new[] { fctm, nbs }, w, t, w.UtcNow);
            Assert.Equal(0, fctm.Sightings.Count);                         // a sample at either end sees nothing
            NpcFleetSightings.Observe(new[] { fctm, nbs }, w, t, T0.AddMinutes(-1));
            Assert.Equal(1, fctm.Sightings.Count);                         // the track passes over the node
        }

        [Fact]
        public void TheManager_RunsThePassOnItsInterval()
        {
            FactionState fctm, nbs;
            WorldModel w = World(out fctm, out nbs);
            FactionTuning t = w.Tuning;
            t.NpcSightingIntervalSeconds = 60;
            var fm = new FleetManager();
            fm.Tick(new[] { fctm, nbs }, w, t, new List<string>());
            nbs.PendingFleets.Add(Raid("NEAR", new Vec3(1, 0, 0), 5000));
            w.UtcNow = T0.AddSeconds(30);
            fm.Tick(new[] { fctm, nbs }, w, t, new List<string>());
            Assert.Equal(0, fctm.Sightings.Count);
            w.UtcNow = T0.AddSeconds(61);
            fm.Tick(new[] { fctm, nbs }, w, t, new List<string>());
            Assert.Equal(1, fctm.Sightings.Count);
        }
    }
}
