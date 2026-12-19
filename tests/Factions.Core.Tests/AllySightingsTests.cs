using System;
using System.Collections.Generic;
using System.Linq;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>FAC-695: an NPC keeps what it saw itself, including the fleet that attacks its station, and
    /// shares its fleet sightings with pact partners only (operator, 2026-12-17: <i>"NPC factions should only
    /// share intel if they're allies"</i>): at read time, no relay onward, at the original observation time, and
    /// not after the pact ends.</summary>
    public class AllySightingsTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 12, 17, 12, 0, 0, DateTimeKind.Utc);

        private static WorldModel World()
        {
            WorldModel w = TestSupport.World();
            w.UtcNow = T0;
            return w;
        }

        private static FactionState Npc(string tag) { return new FactionState { Tag = tag, RngSeed = tag.GetHashCode() }; }

        private static void Pact(FactionState a, FactionState b) { a.PactWith.Add(b.Tag); b.PactWith.Add(a.Tag); }

        private static TimeSpan Window(WorldModel w) { return FactionIntelEstimate.FleetWindow(w.Tuning); }

        [Fact]
        public void APartnersSighting_IsWhatTheMusterArmsAgainst_AtItsOwnTime()
        {
            WorldModel w = World();
            FactionState fctm = Npc("FCTM"), sprt = Npc("SPRT");
            var nbs = new FactionState { Tag = "NBS", IsPlayerFaction = true };
            Pact(fctm, sprt);
            DateTime seenAt = T0.AddHours(-2);
            sprt.Sightings.Record("NBS", 250000, seenAt, Window(w));

            MusterThreat.Reading r = MusterThreat.Strongest(fctm, new[] { fctm, sprt, nbs }, w, w.Tuning);
            Assert.Equal("ally_sighting", r.Source);
            Assert.Equal("NBS", r.PlayerTag);
            Assert.Equal(250000, r.Dps);

            FleetSighting seen; string by;
            Assert.True(NpcFleetSightings.TryGetShared(fctm, new[] { fctm, sprt, nbs }, "NBS", T0, Window(w), out seen, out by));
            Assert.Equal("SPRT", by);
            Assert.Equal(seenAt, seen.Utc);                       // the observation's time, not the read's
            Assert.Equal(0, fctm.Sightings.Count);                // read, never copied

            // It ages out on the observer's clock: sharing does not extend it.
            w.UtcNow = seenAt + Window(w);
            Assert.False(NpcFleetSightings.TryGetShared(fctm, new[] { fctm, sprt, nbs }, "NBS", w.UtcNow, Window(w), out seen, out by));
            Assert.Null(MusterThreat.Strongest(fctm, new[] { fctm, sprt, nbs }, w, w.Tuning).Source);
        }

        [Fact]
        public void WithoutAPact_NothingIsShared()
        {
            WorldModel w = World();
            FactionState fctm = Npc("FCTM"), sprt = Npc("SPRT");
            var nbs = new FactionState { Tag = "NBS", IsPlayerFaction = true };
            sprt.Sightings.Record("NBS", 250000, T0, Window(w));
            fctm.Relations["SPRT"] = 1.0;                          // friendly is not allied

            MusterThreat.Reading r = MusterThreat.Strongest(fctm, new[] { fctm, sprt, nbs }, w, w.Tuning);
            Assert.Null(r.Source);
            Assert.Equal(0, r.Dps);
        }

        [Fact]
        public void APartnersPartner_IsNotRelayedTo()
        {
            WorldModel w = World();
            FactionState fctm = Npc("FCTM"), sprt = Npc("SPRT"), igsl = Npc("IGSL");
            var nbs = new FactionState { Tag = "NBS", IsPlayerFaction = true };
            Pact(fctm, sprt);
            Pact(sprt, igsl);
            igsl.Sightings.Record("NBS", 400000, T0, Window(w));
            var all = new[] { fctm, sprt, igsl, nbs };

            Assert.Null(MusterThreat.Strongest(fctm, all, w, w.Tuning).Source);      // IGSL's is not FCTM's
            Assert.Equal("ally_sighting", MusterThreat.Strongest(sprt, all, w, w.Tuning).Source);
            Assert.Equal(0, sprt.Sightings.Count);                                  // nor did SPRT keep a copy to pass on
        }

        [Fact]
        public void WhenThePactEnds_SharingStops()
        {
            WorldModel w = World();
            FactionState fctm = Npc("FCTM"), sprt = Npc("SPRT");
            var nbs = new FactionState { Tag = "NBS", IsPlayerFaction = true };
            Pact(fctm, sprt);
            sprt.Sightings.Record("NBS", 250000, T0, Window(w));
            var all = new[] { fctm, sprt, nbs };
            Assert.Equal(250000, MusterThreat.Strongest(fctm, all, w, w.Tuning).Dps);

            fctm.PactWith.Remove("SPRT"); sprt.PactWith.Remove("FCTM");
            Assert.Equal(0, MusterThreat.Strongest(fctm, all, w, w.Tuning).Dps);
        }

        [Fact]
        public void ItsOwnSighting_StaysItsOwnSource_WhenAtLeastAsStrong()
        {
            WorldModel w = World();
            FactionState fctm = Npc("FCTM"), sprt = Npc("SPRT");
            var nbs = new FactionState { Tag = "NBS", IsPlayerFaction = true };
            Pact(fctm, sprt);
            fctm.Sightings.Record("NBS", 300000, T0, Window(w));
            sprt.Sightings.Record("NBS", 200000, T0, Window(w));
            MusterThreat.Reading r = MusterThreat.Strongest(fctm, new[] { fctm, sprt, nbs }, w, w.Tuning);
            Assert.Equal("sighting", r.Source);
            Assert.Equal(300000, r.Dps);
        }

        // ---- the defender sees the fleet that attacked it ------------------------------------------

        private static List<FactionState> RaidOnStation(bool raiderIsPlayer, out FactionState npc, out WorldModel w)
        {
            w = World();
            SpatialNode home = w.Graph.Add(new Vec3(0, 0, 0), 0.6, "FC1");
            home.OwnerFactionTag = "FCTM"; home.HoldStrength = 0.8; home.Radius = 40;
            home.StationWeapons = new List<WeaponBand> { new WeaponBand { Dps = 1000, RangeM = 800 } };
            SpatialNode origin = w.Graph.Add(new Vec3(50, 0, 0), 0.6, "NB1");
            origin.OwnerFactionTag = "NBS"; origin.HoldStrength = 0.8; origin.Radius = 40;
            npc = Npc("FCTM");
            var raider = new FactionState { Tag = "NBS", IsPlayerFaction = raiderIsPlayer };
            raider.PendingFleets.Add(new PendingFleetAction
            {
                Kind = ActionKind.Raid, ActorTag = "NBS", TargetTag = "FCTM", TargetNodeId = "FC1",
                OriginNodeId = "NB1", ReturnNodeId = "NB1",
                OriginPosKm = new Vec3(50, 0, 0), TargetPosKm = new Vec3(0, 0, 0),
                DepartedUtc = T0, EstimatedArrivalUtc = T0, ConvoySize = 1, FleetId = "RAID01",
                WeaponBands = new List<WeaponBand> { new WeaponBand { Dps = 90000, RangeM = 800 } },
            });
            return new List<FactionState> { npc, raider };
        }

        [Fact]
        public void TheOwner_RecordsTheStrengthOfThePlayerFleetThatAttackedIt()
        {
            FactionState npc; WorldModel w;
            List<FactionState> states = RaidOnStation(true, out npc, out w);
            PendingFleetResolver.ResolveArrivals(states, w, w.Tuning, new SeededRandom(1), new List<string>(), null);

            FleetSighting seen;
            Assert.True(npc.Sightings.TryGet("NBS", T0, Window(w), out seen));
            Assert.Equal(90000f, seen.Dps);
            Assert.Equal(T0, seen.Utc);
            Assert.Contains(npc.Tag + " player=NBS dps=90000 recorded=1",
                            w.DrainDeferredLines().Where(l => l.StartsWith("SIGHTING_FOUGHT ", StringComparison.Ordinal))
                                                  .Select(l => l.Substring("SIGHTING_FOUGHT ".Length)));
        }

        [Fact]
        public void AnNpcAttacker_IsNotASighting()
        {
            FactionState npc; WorldModel w;
            List<FactionState> states = RaidOnStation(false, out npc, out w);
            PendingFleetResolver.ResolveArrivals(states, w, w.Tuning, new SeededRandom(1), new List<string>(), null);
            Assert.Equal(0, npc.Sightings.Count);
        }
    }
}
