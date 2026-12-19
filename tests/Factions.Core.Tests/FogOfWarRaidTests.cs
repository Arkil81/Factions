using System;
using System.Collections.Generic;
using Factions.Core;
using Newtonsoft.Json;
using Xunit;
using static Factions.Core.Tests.ArmedYard;

namespace Factions.Core.Tests
{
    /// <summary>FAC-696: an NPC's raid gate prices the target owner's Guard response from what the NPC and its
    /// active pact partners have met defending that owner, never from the owner's parked ships. Unknown is not
    /// undefended: a raid sent while nothing is known is a probe sized to what stands at the node, marked on its
    /// dispatch line, and what it meets prices the next.</summary>
    public class FogOfWarRaidTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 12, 17, 12, 0, 0, DateTimeKind.Utc);

        private static WorldModel World(out FactionState st, out FactionState owner, out SpatialNode origin,
            out SpatialNode target, out SpatialNode depot, int depotHulls)
        {
            WorldModel world = TestSupport.World();
            world.Tuning.NpcAttackStrengthShare = 0;
            world.UtcNow = T0;
            world.PrefabCatalogue = new ArmedCatalogue().Add("Fighter", 1000, "Small");
            world.SetTreasury("A", 10_000_000);
            world.SetTreasury("B", 10_000_000);
            origin = world.Graph.Add(new Vec3(0, 0, 0), 1.0, "HOME");
            origin.OwnerFactionTag = "A"; origin.HoldStrength = 1.0; origin.StableStationId = 1; origin.Radius = 40;
            origin.ShipStock["Fighter"] = 1;
            target = world.Graph.Add(new Vec3(4000, 0, 0), 0.6, "MARK");
            target.OwnerFactionTag = "B"; target.HoldStrength = 1.0; target.Radius = 40;
            depot = world.Graph.Add(new Vec3(4000, 1, 0), 0.6, "DEPOT");
            depot.OwnerFactionTag = "B"; depot.HoldStrength = 1.0; depot.Radius = 40;
            if (depotHulls > 0) depot.ShipStock["Fighter"] = depotHulls;
            st = new FactionState { Tag = "A", RngSeed = 1 };
            owner = new FactionState { Tag = "B", RngSeed = 2 };
            var focus = new CampaignFocus { Id = "raid:MARK", CenterNodeId = "HOME", SetAtUtc = T0, ExpiresAtUtc = T0.AddHours(2) };
            focus.RegionMembers.Add("HOME");
            var objective = new CampaignObjective
            {
                Kind = CampaignObjectiveKind.Terrorise, Cause = CampaignCause.Grudge, TargetNodeId = "MARK",
            };
            objective.Candidates.Add("MARK");
            focus.Objectives.Add(objective);
            st.CampaignFoci.Add(focus);
            return world;
        }

        private static List<string> Fighters(int n)
        {
            var l = new List<string>();
            for (int i = 0; i < n; i++) l.Add("Fighter");
            return l;
        }

        /// <summary>Thirty fighters parked a kilometre away, none of them ever met: the NPC does not know
        /// they are there, so it sends a probe sized to the node, which is marked, and the depot is untouched.
        /// The owner's estate used to refuse this raid with responseDps=30000.</summary>
        [Fact]
        public void AnOwnerNeverMet_IsProbed_NotPricedFromItsParkedShips()
        {
            FactionState st, owner; SpatialNode origin, target, depot;
            WorldModel world = World(out st, out owner, out origin, out target, out depot, 30);
            var log = new List<string>();
            new FleetManager().Tick(new List<FactionState> { st, owner }, world, world.Tuning, log);
            Assert.Single(st.PendingFleets);
            Assert.Contains(log, l => l.StartsWith("FLEET_DISPATCH ") && l.Contains(" intel=none age_h=na resp_dps=unknown ")
                                      && l.EndsWith(" response=unknown"));
            Assert.DoesNotContain(log, l => l.Contains("RAID_REFUSED"));
            Assert.Equal(30, depot.ShipStock["Fighter"]);
        }

        /// <summary>The owner's Guards met twelve hours ago are priced although the depot is empty now: the
        /// gate reads what was met, not what is parked.</summary>
        [Fact]
        public void TheOwnersGuardsMetInsideTheWindow_ArePriced_WhateverIsParkedNow()
        {
            FactionState st, owner; SpatialNode origin, target, depot;
            WorldModel world = World(out st, out owner, out origin, out target, out depot, 0);
            Assert.True(PartnerGuardMemory.Note(st, "F1", "B", "B", Fighters(30), 30000, T0.AddHours(-12), world.Tuning));
            var log = new List<string>();
            new FleetManager().Tick(new List<FactionState> { st, owner }, world, world.Tuning, log);
            Assert.Empty(st.PendingFleets);
            Assert.Contains(log, l => l.StartsWith("A RAID_REFUSED") && l.Contains("responseDps=30000"));
        }

        /// <summary>The age is respected: the same meeting four days ago is outside the 72-hour window, so the
        /// response is unknown again and a probe goes.</summary>
        [Fact]
        public void AMeetingOutsideTheWindow_IsForgotten_AndAProbeGoes()
        {
            FactionState st, owner; SpatialNode origin, target, depot;
            WorldModel world = World(out st, out owner, out origin, out target, out depot, 0);
            PartnerGuardMemory.Note(st, "F1", "B", "B", Fighters(30), 30000, T0.AddHours(-96), world.Tuning);
            var log = new List<string>();
            new FleetManager().Tick(new List<FactionState> { st, owner }, world, world.Tuning, log);
            Assert.Single(st.PendingFleets);
            Assert.Contains(log, l => l.StartsWith("FLEET_DISPATCH ") && l.EndsWith(" response=unknown"));
        }

        /// <summary>A pact partner's meeting is shared; a stranger's is not.</summary>
        [Fact]
        public void AnAllysMeeting_IsShared_AndAStrangersIsNot()
        {
            FactionState st, owner; SpatialNode origin, target, depot;
            WorldModel world = World(out st, out owner, out origin, out target, out depot, 0);
            var ally = new FactionState { Tag = "C", RngSeed = 3 };
            PartnerGuardMemory.Note(ally, "F9", "B", "B", Fighters(30), 30000, T0.AddHours(-1), world.Tuning);

            var stranger = new List<FactionState> { st, owner, ally };
            var log = new List<string>();
            new FleetManager().Tick(stranger, world, world.Tuning, log);
            Assert.Single(st.PendingFleets);
            Assert.Contains(log, l => l.StartsWith("FLEET_DISPATCH A") && l.EndsWith(" response=unknown"));

            world = World(out st, out owner, out origin, out target, out depot, 0);
            st.PactWith.Add("C"); ally.PactWith.Add("A");
            log = new List<string>();
            new FleetManager().Tick(new List<FactionState> { st, owner, ally }, world, world.Tuning, log);
            Assert.Empty(st.PendingFleets);
            Assert.Contains(log, l => l.StartsWith("A RAID_REFUSED") && l.Contains("responseDps=30000"));
        }

        /// <summary>An attack that reached the owner's ground and met no Guard is knowledge: the response is
        /// known to be nothing, which a later Guard meeting of the same fleet overwrites. It survives a restart.</summary>
        [Fact]
        public void AResponseOfNothing_IsKnown_UntilTheSameFleetMeetsGuards_AndPersists()
        {
            FactionState st, owner; SpatialNode origin, target, depot;
            WorldModel world = World(out st, out owner, out origin, out target, out depot, 0);
            var states = new List<FactionState> { st, owner };
            bool known;
            Assert.Empty(PartnerGuardMemory.ExpectedResponse(st, states, target, T0, world.Tuning, out known));
            Assert.False(known);

            Assert.True(PartnerGuardMemory.NoteNone(st, "F1", "B", T0, world.Tuning));
            Assert.Empty(PartnerGuardMemory.ExpectedResponse(st, states, target, T0, world.Tuning, out known));
            Assert.True(known);

            FactionState back = FactionStore.ApplyBrainDoc(JsonConvert.DeserializeObject<BrainDoc>(
                JsonConvert.SerializeObject(FactionStore.ToBrainDoc(st, new SpatialNode[0], 10))), world.Graph);
            PartnerGuardMemory.ExpectedResponse(back, new List<FactionState> { back, owner }, target, T0, world.Tuning, out known);
            Assert.True(known);

            Assert.True(PartnerGuardMemory.Note(st, "F1", "B", "B", Fighters(3), 3000, T0, world.Tuning));
            Assert.False(PartnerGuardMemory.NoteNone(st, "F1", "B", T0, world.Tuning));
            Assert.Equal(3, PartnerGuardMemory.ExpectedResponse(st, states, target, T0, world.Tuning, out known).Count);
        }

        /// <summary>Nomination reads the same memory: a hunter's response cache prices nothing for an owner it has
        /// never met, however much is parked, and the met response once it has met it.</summary>
        [Fact]
        public void AHuntersNominationCache_ReadsWhatItMet()
        {
            FactionState st, owner; SpatialNode origin, target, depot;
            WorldModel world = World(out st, out owner, out origin, out target, out depot, 30);
            Assert.Empty(new HuntPolicy.GuardResponseCache(world, world.Tuning, st).BandsFor(target));
            Assert.NotEmpty(new HuntPolicy.GuardResponseCache(world, world.Tuning).BandsFor(target));
            PartnerGuardMemory.Note(st, "F1", "B", "B", Fighters(5), 5000, T0.AddHours(-1), world.Tuning);
            Assert.Equal(5000, ShipPool.TotalDps(new HuntPolicy.GuardResponseCache(world, world.Tuning, st).BandsFor(target)), 0);
        }
        /// <summary>The owner's marshal sizes its Guard to beat what comes, so a response met is a floor: met at
        /// twice the raid it answered, one fighter expects at least the two met and stays home. It is not unbounded: the answer grows
        /// with the squadron only up to what the owner is expected to be able to field -- the strongest answer met, times
        /// RaidResponseMargin plus RaidResponseMarginPerDay for its age (1.5 + 1/24 at an hour: 3,083) -- so a squadron
        /// that beats that goes. Without the bound every size is refused for as long as the meeting is remembered.</summary>
        [Theory]
        [InlineData(1, false)]
        [InlineData(50, true)]
        public void AResponseMetInProportion_IsExpectedInProportion_UpToWhatTheOwnerCanField(int fighters, bool goes)
        {
            FactionState st, owner; SpatialNode origin, target, depot;
            WorldModel world = World(out st, out owner, out origin, out target, out depot, 0);
            origin.ShipStock["Fighter"] = fighters;
            PartnerGuardMemory.Note(st, "F1", "B", "B", Fighters(2), 2000, T0.AddHours(-1), world.Tuning, against: 1000);
            var log = new List<string>();
            new FleetManager().Tick(new List<FactionState> { st, owner }, world, world.Tuning, log);
            if (goes)
                Assert.Contains(log, l => l.StartsWith("FLEET_DISPATCH A") && l.Contains(" intel=own age_h=1.0 ")
                                          && l.Contains(" resp_ratio=2.00 resp_cap=3083"));
            else
            {
                Assert.Empty(st.PendingFleets);
                Assert.Contains(log, l => l.StartsWith("A RAID_REFUSED") && l.Contains(" intel=own age_h=1.0 resp_dps=2000 resp_ratio=2.00"));
            }
        }

        /// <summary>An owner seen answering at least in kind meets a squadron sized to beat what was met with more than
        /// it sends, whenever it has more than it showed: the squadron is drawn at the largest the reserve allows (23),
        /// then trimmed to the least that expects no more loss than any size would (FAC-702), not the three fighters
        /// that would beat the two met.</summary>
        [Fact]
        public void AnOwnerThatAnswersInProportion_IsRaidedWithTheMostTheReserveAllows()
        {
            FactionState st, owner; SpatialNode origin, target, depot;
            WorldModel world = World(out st, out owner, out origin, out target, out depot, 0);
            world.Tuning.NpcAttackStrengthShare = 0.5;
            origin.ShipStock["Fighter"] = 50;
            PartnerGuardMemory.Note(st, "F1", "B", "B", Fighters(2), 2000, T0.AddHours(-1), world.Tuning, against: 1000);
            var log = new List<string>();
            new FleetManager().Tick(new List<FactionState> { st, owner }, world, world.Tuning, log);
            // The reserve allows 23; past 6 the duel expects the same one hull lost, so 6 fly.
            Assert.Contains(log, l => l.StartsWith("FLEET_DISPATCH A") && l.Contains(" convoySize=6 ")
                                      && l.Contains(" expLost=1/6 lossFloor=1 "));
        }

        /// <summary>An owner that answered a raid with less than came, and did not stop it, could not face that much:
        /// what it can field is bounded by that raid -- once two separate fights say so (RaidHeldBackMeetings); one may
        /// only mean its Guards were elsewhere that hour, and bounds nothing. A squadron at least that strong expects no more than the largest answer met; a smaller
        /// one expects the proportional answer up to that bound. A hold-back below a raid answered in full says where
        /// its Guards were that day, not what it has, and bounds nothing.</summary>
        [Fact]
        public void AnOwnerThatHeldBack_IsBoundedByTheRaidItHeldBackFrom()
        {
            FactionState st, owner; SpatialNode origin, target, depot;
            WorldModel world = World(out st, out owner, out origin, out target, out depot, 0);
            var states = new List<FactionState> { st, owner };
            PartnerGuardMemory.Note(st, "F1", "B", "B", Fighters(30), 30000, T0.AddHours(-3), world.Tuning, against: 12000);
            PartnerGuardMemory.Note(st, "F2", "B", "B", Fighters(1), 1000, T0.AddHours(-2), world.Tuning, against: 80000);
            // Answered with less and the raid was stopped anyway: the owner's guns, not its stock, decided it.
            Assert.Equal(0, PartnerGuardMemory.Estimate(st, states, target, world, world.Tuning).HeldBackAt);
            PartnerGuardMemory.MarkPrevailed(st, "F2");
            // One fight: a lucky one, perhaps. It bounds nothing yet.
            Assert.Equal(0, PartnerGuardMemory.Estimate(st, states, target, world, world.Tuning).HeldBackAt);
            PartnerGuardMemory.Note(st, "F2b", "B", "B", Fighters(1), 1000, T0.AddHours(-2), world.Tuning, against: 70000);
            PartnerGuardMemory.MarkPrevailed(st, "F2b");
            // Two: the larger of the two smallest is the bound, so neither alone sets it.
            ResponseEstimate e = PartnerGuardMemory.Estimate(st, states, target, world, world.Tuning);
            Assert.Equal(80000, e.HeldBackAt, 0);
            Assert.Equal(80000, e.CapacityDps, 0);
            Assert.Equal(30000, e.DpsFor(80000), 0);
            Assert.Equal(80000, e.DpsFor(60000), 0);
            Assert.Equal(30000, e.DpsFor(5000), 0);

            PartnerGuardMemory.NoteNone(st, "F3", "B", T0.AddHours(-1), world.Tuning, 4000);
            PartnerGuardMemory.MarkPrevailed(st, "F3");
            e = PartnerGuardMemory.Estimate(st, states, target, world, world.Tuning);
            Assert.Equal(80000, e.HeldBackAt, 0);
        }

        /// <summary>What was met bounds the owner less the older it is: the margin on it grows by
        /// RaidResponseMarginPerDay for every day of the meeting's age.</summary>
        [Fact]
        public void TheMarginOnWhatWasMet_GrowsWithItsAge()
        {
            FactionState st, owner; SpatialNode origin, target, depot;
            WorldModel world = World(out st, out owner, out origin, out target, out depot, 0);
            var states = new List<FactionState> { st, owner };
            PartnerGuardMemory.Note(st, "F1", "B", "B", Fighters(2), 2000, T0.AddHours(-1), world.Tuning, against: 1000);
            ResponseEstimate fresh = PartnerGuardMemory.Estimate(st, states, target, world, world.Tuning);
            world.UtcNow = T0.AddHours(47);
            ResponseEstimate old = PartnerGuardMemory.Estimate(st, states, target, world, world.Tuning);
            Assert.Equal(1.5 + 1.0 / 24, fresh.Margin, 6);
            Assert.Equal(1.5 + 2.0, old.Margin, 6);
            Assert.Equal(2000 * 3.5, old.CapacityDps, 3);
            Assert.True(old.DpsFor(1e6) > fresh.DpsFor(1e6));
        }

        /// <summary>A raid that would take more than RaidFreshLookShare of the attack ships flies only on a fresh look
        /// at the owner. The same meeting an hour old commits the reserve's 23 fighters; twenty hours old, what flies is a
        /// probe of one hull, marked response=stale, and what it meets and sees is the look the next decision reads.</summary>
        [Theory]
        [InlineData(1, false)]
        [InlineData(20, true)]
        public void ALargeRaid_OnAnOldLook_ProbesFirst(int ageHours, bool probes)
        {
            FactionState st, owner; SpatialNode origin, target, depot;
            WorldModel world = World(out st, out owner, out origin, out target, out depot, 0);
            world.Tuning.NpcAttackStrengthShare = 0.5;
            origin.ShipStock["Fighter"] = 50;
            PartnerGuardMemory.Note(st, "F1", "B", "B", Fighters(2), 2000, T0.AddHours(-ageHours), world.Tuning, against: 1000);
            var log = new List<string>();
            new FleetManager().Tick(new List<FactionState> { st, owner }, world, world.Tuning, log);
            PendingFleetAction raid = Assert.Single(st.PendingFleets);
            if (probes)
            {
                Assert.Contains(log, l => l.StartsWith("FLEET_DISPATCH A") && l.EndsWith(" response=stale")
                                          && l.Contains(" look_h=" + ageHours + ".0"));
                Assert.Equal(1, raid.ConvoySize);
            }
            else
                Assert.Contains(log, l => l.StartsWith("FLEET_DISPATCH A") && l.Contains(" convoySize=6 ")
                                          && !l.Contains("response="));
        }

        /// <summary>A fresh armament reading of the owner's nodes in response range is a floor on its answer: never
        /// met, the owner is known from what was read and nothing is probed; read at 2,000 parked, two fighters stay
        /// home. Past the staleness window (72 h) a reading still bounds the answer for as long again as a meeting is remembered
        /// (to 144 h); older than that it is not knowledge, and a probe goes.</summary>
        [Theory]
        [InlineData(2, true)]
        [InlineData(100, true)]
        [InlineData(150, false)]
        public void AFreshReadingOfTheOwnersNodes_IsAFloorOnItsAnswer(int ageHours, bool fresh)
        {
            FactionState st, owner; SpatialNode origin, target, depot;
            WorldModel world = World(out st, out owner, out origin, out target, out depot, 2);
            origin.ShipStock["Fighter"] = 2;
            st.Knowledge.Touch(depot, T0.AddHours(-ageHours), IntelTier.Armament, NodeStage.None, TimeSpan.FromHours(72),
                new DefenceReading { Band = DefenceBand.Light, Dps = (float)(20000 + CombatStrength.OfStation(depot, world.Tuning)) });
            var log = new List<string>();
            new FleetManager().Tick(new List<FactionState> { st, owner }, world, world.Tuning, log);
            if (fresh)
            {
                Assert.Empty(st.PendingFleets);
                Assert.Contains(log, l => l.StartsWith("A RAID_REFUSED") && l.Contains(" intel=sensed age_h=" + ageHours + ".0 resp_dps=20000 ")
                                          && l.Contains(" sensed_dps=20000/all"));
            }
            else
                Assert.Contains(log, l => l.StartsWith("FLEET_DISPATCH A") && l.EndsWith(" response=unknown"));
        }
    }
}
