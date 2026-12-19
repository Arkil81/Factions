using System;
using System.Collections.Generic;
using System.Linq;
using Factions.Core;
using Newtonsoft.Json;
using Xunit;
using static Factions.Core.Tests.ArmedYard;

namespace Factions.Core.Tests
{
    /// <summary>Raids on player sites (docs/player-base-raids.md §3–§4, FAC-555): the gates, the
    /// sizing, the itinerary at a position with no node, the owner-near break-off, and the outcome.</summary>
    [Collection(FeatureSwitchCollection.Name)]
    public class SiteRaidTests : IDisposable
    {
        private static readonly DateTime T0 = new DateTime(2026, 11, 29, 17, 0, 0, DateTimeKind.Utc);
        private static readonly Vec3 SitePos = new Vec3(4000, 0, 0);

        public SiteRaidTests() { FeatureSwitch.Set(FeatureSwitch.SiteRaids, true); }
        public void Dispose() { FeatureSwitch.Set(FeatureSwitch.SiteRaids, true); }

        private static PlayerSite Site(string owner = "i77", double dps = 2000, long value = 300_000_000,
                                       bool hostile = true, bool safe = false)
        {
            var site = new PlayerSite
            {
                SiteId = owner + ":1001", OwnerKey = owner, FirstSensedUtc = T0.AddDays(-8), LastSensedUtc = T0, Hostile = hostile,
            };
            site.Grids.Add(new SiteGrid
            {
                GridEntityId = 1001, PositionKm = SitePos, Dps = dps, Value = value, LastSensedUtc = T0, SafeZoned = safe,
            });
            return site;
        }

        private static PlayerPresence Owner(double kmFromSite, long identity = 77, long faction = 0)
        {
            return new PlayerPresence
            {
                IdentityId = identity, FactionId = faction,
                PositionKm = new Vec3(SitePos.X + kmFromSite, SitePos.Y, SitePos.Z),
            };
        }

        private static WorldModel Estate(out SpatialNode home, out FactionState st, string tag = "A")
        {
            WorldModel w = TestSupport.World();
            w.Tuning.NpcAttackStrengthShare = 0;   // the attack reserve is ActiveWarTests'
            w.UtcNow = T0;
            w.Tuning.ObservationRadiusKm = 15;
            // The dispatch tests fly a leg shorter than the warning; the muster tests set it themselves.
            w.Tuning.SiteRaidMinWarningMinutes = 0;
            w.PrefabCatalogue = new ArmedCatalogue().Add("Fighter", 1000, "Small");
            w.SetTreasury(tag, 10_000_000);
            home = w.Graph.Add(new Vec3(0, 0, 0), 1.0, "HOME");
            home.OwnerFactionTag = tag; home.HoldStrength = 1.0; home.StableStationId = 1; home.Radius = 40;
            st = new FactionState { Tag = tag, RngSeed = 1 };
            return w;
        }

        // ---- gates ------------------------------------------------------------------------------

        [Fact]
        public void AnOwnerAtTheSite_IsWhatMakesItATarget()
        {
            FactionTuning t = TestSupport.Tuning();
            t.ObservationRadiusKm = 15;
            var st = new FactionState { Tag = "A" };
            st.PlayerSites.Add(Site());
            SiteRaidPick pick;

            Assert.False(SiteRaids.TryPick(st, 0, null, new List<PlayerPresence>(), null, 0, t, T0, out pick));
            Assert.False(SiteRaids.TryPick(st, 0, null, new List<PlayerPresence> { Owner(40) }, null, 0, t, T0, out pick));
            // Someone else standing on it is not the owner.
            Assert.False(SiteRaids.TryPick(st, 0, null, new List<PlayerPresence> { Owner(1, identity: 5) }, null, 0, t, T0, out pick));

            Assert.True(SiteRaids.TryPick(st, 0, null, new List<PlayerPresence> { Owner(5) }, null, 0, t, T0, out pick));
            Assert.Equal(SiteRaidMotive.Hostile, pick.Motive);
            Assert.Equal(2000 * t.RaidOverwhelmMargin, pick.WantedDps, 6);
            Assert.Equal(5, pick.OwnerKm, 6);
            Assert.False(pick.DeclaresWar);
        }

        /// <summary>A faction-keyed site answers to any member of that SE faction.</summary>
        [Fact]
        public void AFactionKeyedSite_AnswersToAnyMember()
        {
            FactionTuning t = TestSupport.Tuning();
            t.ObservationRadiusKm = 15;
            var st = new FactionState { Tag = "A" };
            st.PlayerSites.Add(Site(owner: "f900"));
            SiteRaidPick pick;
            Assert.True(SiteRaids.TryPick(st, 0, null, new List<PlayerPresence> { Owner(2, identity: 5, faction: 900) },
                                          null, 0, t, T0, out pick));
        }

        [Fact]
        public void ASafeZonedSite_IsNeverRaided()
        {
            FactionTuning t = TestSupport.Tuning();
            t.ObservationRadiusKm = 15;
            var st = new FactionState { Tag = "SPRT" };
            st.PlayerSites.Add(Site(safe: true));
            double km;
            Assert.Equal("safe_zone", SiteRaids.Refusal(st, st.PlayerSites[0], new List<PlayerPresence> { Owner(1) }, t, T0, out km));
            SiteRaidPick pick;
            Assert.False(SiteRaids.TryPick(st, 1.0, null, new List<PlayerPresence> { Owner(1) }, null, 0, t, T0, out pick));
        }

        /// <summary>Operator, 2026-11-29: only Enemies, unless the raider is SPRT or FCTM, which raid
        /// regardless and declare war when they must.</summary>
        [Fact]
        public void ANonEnemyOwner_IsRaidedOnlyByTheListedFactions_WhichDeclareWar()
        {
            FactionTuning t = TestSupport.Tuning();
            t.ObservationRadiusKm = 15;
            var present = new List<PlayerPresence> { Owner(1) };
            SiteRaidPick pick;

            var merchant = new FactionState { Tag = "A" };
            merchant.PlayerSites.Add(Site(hostile: false));
            Assert.False(SiteRaids.TryPick(merchant, 1.0, null, present, null, 0, t, T0, out pick));
            double km;
            Assert.Equal("not_enemies", SiteRaids.Refusal(merchant, merchant.PlayerSites[0], present, t, T0, out km));

            var pirate = new FactionState { Tag = "SPRT" };
            pirate.PlayerSites.Add(Site(hostile: false));
            Assert.True(SiteRaids.TryPick(pirate, 1.0, null, present, null, 0, t, T0, out pick));
            Assert.Equal(SiteRaidMotive.Predation, pick.Motive);
            Assert.True(pick.DeclaresWar);

            // No appetite and no quarrel: even a pirate has no motive.
            Assert.False(SiteRaids.TryPick(pirate, 0.0, null, present, null, 0, t, T0, out pick));
        }

        [Fact]
        public void Retaliation_OutranksAStrongerClaim()
        {
            FactionTuning t = TestSupport.Tuning();
            t.ObservationRadiusKm = 15;
            var st = new FactionState { Tag = "A" };
            st.PlayerSites.Add(Site(owner: "i77", value: 300_000_000));
            PlayerSite rich = Site(owner: "i88", value: 900_000_000);
            rich.SiteId = "i88:2002";
            st.PlayerSites.Add(rich);
            var present = new List<PlayerPresence> { Owner(1), Owner(1, identity: 88) };
            SiteRaidPick pick;

            Assert.True(SiteRaids.TryPick(st, 0, null, present, null, 0, t, T0, out pick));
            Assert.Equal("i88:2002", pick.Site.SiteId);

            Assert.True(SiteRaids.TryPick(st, 0, new HashSet<string> { "i77" }, present, null, 0, t, T0, out pick));
            Assert.Equal("i77:1001", pick.Site.SiteId);
            Assert.Equal(SiteRaidMotive.Retaliation, pick.Motive);
        }

        [Fact]
        public void AnUnarmedSite_OrOneBelowTheValueFloor_IsNeverRaided()
        {
            FactionTuning t = TestSupport.Tuning();
            t.ObservationRadiusKm = 15;
            Assert.Equal(250_000_000L, t.SiteRaidMinValue);
            var pirate = new FactionState { Tag = "SPRT" };
            var present = new List<PlayerPresence> { Owner(1) };
            double km;
            SiteRaidPick pick;

            // The production case (FAC-562): 34M, no guns, and pirates need no hostile standing.
            PlayerSite unarmed = Site(dps: 0, value: 34_400_000, hostile: false);
            pirate.PlayerSites.Add(unarmed);
            Assert.Equal("unarmed", SiteRaids.Refusal(pirate, unarmed, present, t, T0, out km));
            Assert.Contains("raid=unarmed", SiteRaids.DescribeGate(pirate, unarmed, present, t, T0));
            Assert.False(SiteRaids.TryPick(pirate, 0, null, present, null, 0, t, T0, out pick));

            // Rich but unarmed is still unarmed.
            unarmed.Grids[0].Value = 900_000_000;
            Assert.Equal("unarmed", SiteRaids.Refusal(pirate, unarmed, present, t, T0, out km));

            PlayerSite small = Site(dps: 2000, value: 249_999_999);
            Assert.Equal("low_value", SiteRaids.Refusal(pirate, small, present, t, T0, out km));
            small.Grids[0].Value = 250_000_000;
            Assert.Null(SiteRaids.Refusal(pirate, small, present, t, T0, out km));
            small.Grids[0].Value = 10;
            t.SiteRaidMinValue = 0;
            Assert.Null(SiteRaids.Refusal(pirate, small, present, t, T0, out km));
        }

        [Fact]
        public void CooldownAndRefusalMemory_HoldASiteBack()
        {
            FactionTuning t = TestSupport.Tuning();
            t.ObservationRadiusKm = 15;
            var st = new FactionState { Tag = "A" };
            PlayerSite site = Site();
            st.PlayerSites.Add(site);
            var present = new List<PlayerPresence> { Owner(1) };
            double km;

            site.LastRaidUtc = T0.AddMinutes(-10);
            Assert.Equal("cooldown", SiteRaids.Refusal(st, site, present, t, T0, out km));
            site.LastRaidUtc = T0.AddMinutes(-t.SiteRaidCooldownMinutes - 1);
            Assert.Null(SiteRaids.Refusal(st, site, present, t, T0, out km));

            site.RaidRefusedUtc = T0.AddMinutes(-1);
            Assert.Equal("refused_recently", SiteRaids.Refusal(st, site, present, t, T0, out km));
        }

        [Fact]
        public void ANewlySensedSite_WaitsOutTheGrace_BeforeItsFirstRaid_AndOnlyItsFirst()
        {
            FactionTuning t = TestSupport.Tuning();
            t.ObservationRadiusKm = 15;
            Assert.Equal(10080.0, t.SiteRaidGraceMinutes);
            var st = new FactionState { Tag = "A" };
            PlayerSite site = Site();
            st.PlayerSites.Add(site);
            var present = new List<PlayerPresence> { Owner(1) };
            double km;
            SiteRaidPick pick;

            site.FirstSensedUtc = T0.AddMinutes(-5);
            Assert.Equal("grace", SiteRaids.Refusal(st, site, present, t, T0, out km));
            Assert.False(SiteRaids.TryPick(st, 0, null, present, null, 0, t, T0, out pick));
            Assert.Contains("raid=grace", SiteRaids.DescribeGate(st, site, present, t, T0));

            Assert.Null(SiteRaids.Refusal(st, site, present, t, T0.AddMinutes(t.SiteRaidGraceMinutes - 4), out km));

            // A site already raided is held by the cooldown, not the grace.
            site.LastRaidUtc = T0.AddMinutes(-t.SiteRaidCooldownMinutes - 1);
            Assert.Null(SiteRaids.Refusal(st, site, present, t, T0, out km));

            site.LastRaidUtc = null;
            t.SiteRaidGraceMinutes = 0;
            Assert.Null(SiteRaids.Refusal(st, site, present, t, T0, out km));
        }

        // ---- persistence --------------------------------------------------------------------------

        [Fact]
        public void SiteFlagsAndStamps_SurviveARestart()
        {
            var st = new FactionState { Tag = "A" };
            PlayerSite site = Site(hostile: true, safe: true);
            site.LastRaidUtc = T0; site.RaidRefusedUtc = T0.AddMinutes(5);
            st.PlayerSites.Add(site);

            string json = JsonConvert.SerializeObject(FactionStore.ToBrainDoc(st, new SpatialNode[0], 10));
            FactionState back = FactionStore.ApplyBrainDoc(JsonConvert.DeserializeObject<BrainDoc>(json), new SpatialGraph());

            PlayerSite b = back.PlayerSites.Single();
            Assert.True(b.Hostile);
            Assert.True(b.SafeZoned);
            Assert.Equal(T0, b.LastRaidUtc);
            Assert.Equal(T0.AddMinutes(5), b.RaidRefusedUtc);
        }

        /// <summary>The flags default off and are omitted, so an existing brain file reads unchanged.</summary>
        [Fact]
        public void SiteFlags_AreOmittedWhenOff()
        {
            var st = new FactionState { Tag = "A" };
            st.PlayerSites.Add(Site(hostile: false));
            string json = JsonConvert.SerializeObject(FactionStore.ToBrainDoc(st, new SpatialNode[0], 10),
                new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore });
            Assert.DoesNotContain("\"H\"", json);
            Assert.DoesNotContain("\"Sz\"", json);
            Assert.DoesNotContain("\"Raid\"", json);
        }

        // ---- dispatch -----------------------------------------------------------------------------

        private static List<string> Tick(FleetManager fm, FactionState st, WorldModel w)
        {
            var log = new List<string>();
            fm.Tick(new List<FactionState> { st }, w, w.Tuning, log);
            return log;
        }

        [Fact]
        public void ADispatch_FliesToTheSitePosition_AndOutgunsIt()
        {
            SpatialNode home; FactionState st;
            WorldModel w = Estate(out home, out st);
            home.ShipStock["Fighter"] = 10;
            st.PlayerSites.Add(Site(dps: 2000));
            w.PlayersPresent.Add(Owner(3));

            List<string> log = Tick(new FleetManager(), st, w);

            string line = log.Single(l => l.Contains("RAID_DISPATCHED"));
            Assert.Contains("target=site:i77:1001", line);
            PendingFleetAction f = st.PendingFleets.Single();
            Assert.Equal("i77:1001", f.TargetSiteId);
            Assert.Null(f.TargetNodeId);
            Assert.Equal("HOME", f.OriginNodeId);
            Assert.Equal(SitePos.X, f.TargetPosKm.X, 6);
            Assert.True(ShipPool.TotalDps(f.WeaponBands) >= 2000 * w.Tuning.RaidOverwhelmMargin,
                "gotDps " + ShipPool.TotalDps(f.WeaponBands));
            Assert.Equal(2000, f.TargetSiteDps, 6);
            Assert.Equal(FleetStopKind.Engage, f.RemainingStops[0].Kind);
            Assert.True(f.RemainingStops[0].HasPosition);
            Assert.Null(f.RemainingStops[0].NodeId);
            Assert.Equal(FleetStopKind.Return, f.RemainingStops.Last().Kind);
            Assert.Equal(T0, st.PlayerSites[0].LastRaidUtc);
            Assert.Empty(w.PendingWarDeclarations);
        }

        [Fact]
        public void TheSquadron_IsSizedToTheSitesGuns_NotToThePosture()
        {
            SpatialNode home; FactionState st;
            WorldModel w = Estate(out home, out st);
            st.MilitaryPosture = 1.0;                    // the posture floor alone would send the most
            home.ShipStock["Fighter"] = 10;              // 1000 Dps each
            st.PlayerSites.Add(Site(dps: 2000));         // wants 2500
            w.PlayersPresent.Add(Owner(3));

            Tick(new FleetManager(), st, w);

            PendingFleetAction f = st.PendingFleets.Single();
            Assert.Equal(3, f.ConvoySize);
            Assert.Equal(3000, ShipPool.TotalDps(f.WeaponBands), 6);
            Assert.Equal(7, home.ShipStock["Fighter"]);
        }

        [Fact]
        public void TheSquadron_TakesTheWeakestHullThatCovers_NotTheStrongest()
        {
            SpatialNode home; FactionState st;
            WorldModel w = Estate(out home, out st);
            w.PrefabCatalogue = new ArmedCatalogue().Add("Fighter", 1000, "Small").Add("Dreadnought", 60000, "Large");
            home.ShipStock["Fighter"] = 5;
            home.ShipStock["Dreadnought"] = 1;
            st.PlayerSites.Add(Site(dps: 600));          // wants 750
            w.PlayersPresent.Add(Owner(3));

            Tick(new FleetManager(), st, w);

            PendingFleetAction f = st.PendingFleets.Single();
            Assert.Equal(1, f.ConvoySize);
            Assert.Equal("Fighter", f.ShipPrefabId);
            Assert.Equal(1, home.ShipStock["Dreadnought"]);
        }

        [Fact]
        public void TheSwitchOff_DispatchesNothing()
        {
            FeatureSwitch.Set(FeatureSwitch.SiteRaids, false);
            SpatialNode home; FactionState st;
            WorldModel w = Estate(out home, out st);
            home.ShipStock["Fighter"] = 10;
            st.PlayerSites.Add(Site());
            w.PlayersPresent.Add(Owner(3));

            Tick(new FleetManager(), st, w);
            Assert.Empty(st.PendingFleets);
        }

        [Fact]
        public void ShortOfTheMargin_TheRaidIsRefused_AndTheSiteRemembersIt()
        {
            SpatialNode home; FactionState st;
            WorldModel w = Estate(out home, out st);
            home.ShipStock["Fighter"] = 1;               // 1000 Dps against a site needing 2500
            st.PlayerSites.Add(Site(dps: 2000));
            w.PlayersPresent.Add(Owner(3));

            List<string> log = Tick(new FleetManager(), st, w);

            Assert.Empty(st.PendingFleets);
            Assert.Contains(log, l => l.Contains("RAID_REFUSED target=site:i77:1001"));
            Assert.Equal(T0, st.PlayerSites[0].RaidRefusedUtc);
            Assert.Equal(1, home.ShipStock["Fighter"]);  // the hull was handed back
        }

        [Fact]
        public void APirateRaidingANonEnemy_QueuesAWarDeclaration()
        {
            SpatialNode home; FactionState st;
            WorldModel w = Estate(out home, out st, tag: "SPRT");
            st.PersonalityId = Personalities.All().Values.OrderByDescending(p => p.Traits.Aggression).First().Id;
            home.ShipStock["Fighter"] = 10;
            st.PlayerSites.Add(Site(hostile: false));
            w.PlayersPresent.Add(Owner(3));

            Tick(new FleetManager(), st, w);

            Assert.Single(st.PendingFleets);
            WarDeclaration d = w.PendingWarDeclarations.Single();
            Assert.Equal("SPRT", d.FactionTag);
            Assert.Equal("i77", d.OwnerKey);
        }

        /// <summary>A registered player faction's members see the NPC's standing, re-projected every
        /// pass, so the war goes on the standing and no field write is queued.</summary>
        [Fact]
        public void WarOnARegisteredPlayerFaction_GoesOnTheStanding()
        {
            SpatialNode home; FactionState st;
            WorldModel w = Estate(out home, out st, tag: "SPRT");
            st.PersonalityId = Personalities.All().Values.OrderByDescending(p => p.Traits.Aggression).First().Id;
            home.ShipStock["Fighter"] = 10;
            st.PlayerSites.Add(Site(owner: "f900", hostile: false));
            w.PlayersPresent.Add(Owner(3, identity: 5, faction: 900));
            var player = new FactionState { Tag = "PLYR", IsPlayerFaction = true, FactionId = 900 };

            var log = new List<string>();
            new FleetManager().Tick(new List<FactionState> { st, player }, w, w.Tuning, log);

            Assert.Single(st.PendingFleets);
            Assert.Empty(w.PendingWarDeclarations);
            Assert.True(st.RelationTo("PLYR") < w.Tuning.HostileRelationThreshold, "standing " + st.RelationTo("PLYR"));
            Assert.Contains(log, l => l.Contains("RAID_DISPATCHED") && l.Contains("declaresWar=standing"));
        }

        // ---- notices (slice 5) ------------------------------------------------------------------

        [Fact]
        public void ADispatch_QueuesALaunchNotice_ForTheOwner()
        {
            SpatialNode home; FactionState st;
            WorldModel w = Estate(out home, out st);
            home.ShipStock["Fighter"] = 10;
            PlayerSite site = Site();
            site.Grids.Add(new SiteGrid { GridEntityId = 2002, PositionKm = SitePos, Dps = 0, Value = 900_000_000, LastSensedUtc = T0 });
            st.PlayerSites.Add(site);
            w.PlayersPresent.Add(Owner(3));

            Tick(new FleetManager(), st, w);

            SiteRaidNotice n = w.PendingSiteRaidNotices.Single();
            Assert.Equal(SiteRaidNoticeKind.Launched, n.Kind);
            Assert.Equal("A", n.FactionTag);
            Assert.Equal("i77", n.OwnerKey);
            Assert.Equal("i77:1001", n.SiteId);
            Assert.Equal(2002, n.GridEntityId);                  // the most valuable grid names the base
            Assert.Equal(st.PendingFleets[0].EstimatedArrivalUtc, n.EtaUtc);
            Assert.False(n.DeclaredWar);
        }

        [Fact]
        public void ARefusal_TellsTheOwnerNothing()
        {
            SpatialNode home; FactionState st;
            WorldModel w = Estate(out home, out st);
            home.ShipStock["Fighter"] = 1;
            st.PlayerSites.Add(Site(dps: 2000));
            w.PlayersPresent.Add(Owner(3));

            Tick(new FleetManager(), st, w);
            Assert.Empty(w.PendingSiteRaidNotices);
        }

        [Fact]
        public void ABreakOff_QueuesATurnedBackNotice_EvenForAForgottenSite()
        {
            SpatialNode home; FactionState st;
            WorldModel w = Estate(out home, out st);
            home.ShipStock["Fighter"] = 10;
            st.PlayerSites.Add(Site());
            w.PlayersPresent.Add(Owner(3));
            var fm = new FleetManager();
            Tick(fm, st, w);
            w.PendingSiteRaidNotices.Clear();

            st.PlayerSites.Clear();                               // forgotten: the owner comes from the id
            w.UtcNow = T0.AddSeconds(30);
            Tick(fm, st, w);

            SiteRaidNotice n = w.PendingSiteRaidNotices.Single();
            Assert.Equal(SiteRaidNoticeKind.BrokeOff, n.Kind);
            Assert.Equal("i77", n.OwnerKey);
            Assert.Equal(1001, n.GridEntityId);
        }

        [Fact]
        public void TheNoticeSays_WhoWhereWhenAndWhy()
        {
            var n = new SiteRaidNotice
            {
                Kind = SiteRaidNoticeKind.Launched, FactionTag = "SPRT", SiteId = "i77:1001",
                Motive = SiteRaidMotive.Predation, EtaUtc = T0.AddMinutes(4.2), DeclaredWar = true,
            };
            Assert.Equal("[SPRT] has declared war on you. [SPRT] raiders are on their way to your base Homestead, "
                         + "about 5 minutes out. They are after what it holds.",
                         SiteRaids.NoticeText(n, "Homestead", T0));

            n.DeclaredWar = false; n.Motive = SiteRaidMotive.Retaliation; n.EtaUtc = T0.AddSeconds(20);
            Assert.Equal("[SPRT] raiders are on their way to your base, less than a minute out. "
                         + "They are answering your attack on them.", SiteRaids.NoticeText(n, null, T0));

            n.Motive = SiteRaidMotive.Hostile;
            Assert.EndsWith("You are at war with them.", SiteRaids.NoticeText(n, null, T0));

            n.Kind = SiteRaidNoticeKind.BrokeOff;
            Assert.Equal("The [SPRT] raiders bound for your base Homestead have turned back.",
                         SiteRaids.NoticeText(n, "Homestead", T0));
        }

        [Fact]
        public void ASiteId_ParsesBackToItsOwnerAndGrid()
        {
            string owner; long grid;
            Assert.True(SiteRaids.ParseSiteId("f900:123456789", out owner, out grid));
            Assert.Equal("f900", owner);
            Assert.Equal(123456789, grid);
            Assert.False(SiteRaids.ParseSiteId("nonsense", out owner, out grid));
        }

        // ---- break-off and outcome --------------------------------------------------------------

        [Fact]
        public void TheOwnerLeaving_TurnsTheRaidHome()
        {
            SpatialNode home; FactionState st;
            WorldModel w = Estate(out home, out st);
            home.ShipStock["Fighter"] = 10;
            st.PlayerSites.Add(Site());
            w.PlayersPresent.Add(Owner(3));
            var fm = new FleetManager();
            Tick(fm, st, w);
            PendingFleetAction sent = st.PendingFleets.Single();

            w.UtcNow = T0 + TimeSpan.FromTicks((sent.EstimatedArrivalUtc - T0).Ticks / 2);
            w.PlayersPresent.Clear();
            List<string> log = Tick(fm, st, w);

            Assert.Contains(log, l => l.Contains("RAID_BROKE_OFF") && l.Contains("reason=owner_absent") && l.Contains("leg=outbound"));
            PendingFleetAction f = st.PendingFleets.Single();
            Assert.Equal("owner_absent", f.RetreatReason);
            Assert.Equal(FleetStopKind.Return, f.CurrentStopKind);
            Assert.Equal("HOME", f.TargetNodeId);
            Assert.True(f.RemainingStops == null || f.RemainingStops.All(s => s.Kind != FleetStopKind.Engage));
            // It turned round mid-way, not at the site.
            Assert.True(f.OriginPosKm.X > 0 && f.OriginPosKm.X < SitePos.X, "turned at x=" + f.OriginPosKm.X);
        }

        [Fact]
        public void ARaidHoldsItsDwellAtTheSite_ThenFilesTheOutcome_AndComesHome()
        {
            SpatialNode home; FactionState st;
            WorldModel w = Estate(out home, out st);
            home.ShipStock["Fighter"] = 10;
            st.PlayerSites.Add(Site(dps: 2000));
            w.PlayersPresent.Add(Owner(3));
            var fm = new FleetManager();
            Tick(fm, st, w);
            int stockAfterDispatch = home.ShipStock["Fighter"];
            var states = new List<FactionState> { st };
            var log = new List<string>();

            // Arrival: the dwell starts at the site's position.
            w.UtcNow = st.PendingFleets[0].EstimatedArrivalUtc.AddSeconds(1);
            PendingFleetResolver.ResolveArrivals(states, w, w.Tuning, new SeededRandom(3), log);
            PendingFleetAction f = st.PendingFleets.Single();
            Assert.Equal(FleetStopKind.Engage, f.CurrentStopKind);
            Assert.Null(f.TargetNodeId);
            Assert.Equal(SitePos.X, f.TargetPosKm.X, 6);
            Assert.DoesNotContain(log, l => l.Contains("FLEET_ITINERARY_ABORTED"));

            // The guns came off while it held: the site is re-sensed weaker.
            st.PlayerSites[0].Grids[0].Dps = 500;
            w.UtcNow = f.EstimatedArrivalUtc.AddSeconds(1);
            PendingFleetResolver.ResolveArrivals(states, w, w.Tuning, new SeededRandom(3), log);

            string ended = log.Single(l => l.StartsWith("SITE_RAID_ENDED"));
            Assert.Contains("target=site:i77:1001", ended);
            Assert.Contains("dpsBefore=2000", ended);
            Assert.Contains("dpsAfter=500", ended);
            Assert.Contains("won=yes", ended);
            FightRecord rec = st.Fights.Last();
            Assert.True(rec.Attacking);
            Assert.Equal("site:i77:1001", rec.RegionKey);
            Assert.Null(rec.NodeId);
            Assert.Equal("i77", rec.OpponentTag);

            // Home again, hulls back in stock, no node anywhere touched.
            f = st.PendingFleets.Single();
            Assert.Equal(FleetStopKind.Return, f.CurrentStopKind);
            w.UtcNow = f.EstimatedArrivalUtc.AddSeconds(1);
            PendingFleetResolver.ResolveArrivals(states, w, w.Tuning, new SeededRandom(3), log);
            Assert.True(home.ShipStock["Fighter"] > stockAfterDispatch);
            Assert.Equal(1.0, home.HoldStrength, 6);
        }

        [Fact]
        public void ASiteRaid_SurvivesARestartMidFlight()
        {
            SpatialNode home; FactionState st;
            WorldModel w = Estate(out home, out st);
            home.ShipStock["Fighter"] = 10;
            st.PlayerSites.Add(Site());
            w.PlayersPresent.Add(Owner(3));
            Tick(new FleetManager(), st, w);

            string json = JsonConvert.SerializeObject(FactionStore.ToBrainDoc(st, new SpatialNode[0], 10));
            FactionState back = FactionStore.ApplyBrainDoc(JsonConvert.DeserializeObject<BrainDoc>(json), w.Graph);

            PendingFleetAction f = back.PendingFleets.Single();
            Assert.Equal("i77:1001", f.TargetSiteId);
            Assert.Equal(2000, f.TargetSiteDps, 6);
            Assert.Equal(FleetStopKind.Engage, f.RemainingStops[0].Kind);
            Assert.True(f.RemainingStops[0].HasPosition);
        }

        // ---- admin cancel -----------------------------------------------------------------------

        [Fact]
        public void AnAdminCancel_TurnsTheRaidHome_TellsTheOwner_AndRestartsTheCooldown()
        {
            SpatialNode home; FactionState st;
            WorldModel w = Estate(out home, out st);
            home.ShipStock["Fighter"] = 10;
            PlayerSite site = Site();
            st.PlayerSites.Add(site);
            w.PlayersPresent.Add(Owner(3));
            var fm = new FleetManager();
            Tick(fm, st, w);
            PendingFleetAction sent = st.PendingFleets.Single();
            w.PendingSiteRaidNotices.Clear();
            var states = new List<FactionState> { st };

            Assert.Contains(sent.FleetId, RaidCancel.Describe(states, w.UtcNow));
            Assert.Contains("nothing in flight matches", RaidCancel.Cancel(states, w, w.Tuning, "B", new List<string>()));

            w.UtcNow = T0 + TimeSpan.FromTicks((sent.EstimatedArrivalUtc - T0).Ticks / 2);
            var log = new List<string>();
            string reply = RaidCancel.Cancel(states, w, w.Tuning, "[" + sent.FleetId + "]", log);

            Assert.Contains("turned home 1", reply);
            Assert.Contains(log, l => l.Contains("RAID_CANCELLED") && l.Contains("target=site:i77:1001") && l.Contains("leg=outbound"));
            PendingFleetAction f = st.PendingFleets.Single();
            Assert.Equal(RaidCancel.Reason, f.RetreatReason);
            Assert.Equal(FleetStopKind.Return, f.CurrentStopKind);
            Assert.True(f.RemainingStops == null || f.RemainingStops.All(s => s.Kind != FleetStopKind.Engage));
            Assert.Equal(SiteRaidNoticeKind.BrokeOff, w.PendingSiteRaidNotices.Single().Kind);
            Assert.Equal(w.UtcNow, site.LastRaidUtc);
            // Turned home, it is no longer an attack in flight.
            Assert.Contains("in flight=0", RaidCancel.Describe(states, w.UtcNow));
            Assert.Contains("nothing in flight", RaidCancel.Cancel(states, w, w.Tuning, "all", new List<string>()));

            // Home again, the site is on cooldown from the cancel, not open to a relaunch.
            st.PendingFleets.Clear();
            double km;
            Assert.Equal("cooldown", SiteRaids.Refusal(st, site, w.PlayersPresent, w.Tuning, w.UtcNow.AddMinutes(30), out km));
        }

        // ---- owner gap and muster ----------------------------------------------------------------

        [Fact]
        public void ARaidOnAnyOfAnOwnersSites_ByAnyFaction_HoldsEveryFactionOffThemForTheGap()
        {
            SpatialNode home; FactionState a;
            WorldModel w = Estate(out home, out a);
            var b = new FactionState { Tag = "B", RngSeed = 2 };
            PlayerSite raided = Site();
            raided.LastRaidUtc = T0.AddMinutes(-30);
            a.PlayerSites.Add(raided);
            PlayerSite other = Site();
            other.SiteId = "i77:2002";
            b.PlayerSites.Add(other);
            PlayerSite stranger = Site(owner: "i88");
            b.PlayerSites.Add(stranger);
            w.PlayersPresent.Add(Owner(3));
            w.PlayersPresent.Add(Owner(3, identity: 88));
            var states = new List<FactionState> { a, b };
            double km;

            Dictionary<string, DateTime> last = SiteRaids.OwnerLastRaids(states);
            Assert.Equal(T0.AddMinutes(-30), last["i77"]);
            Assert.False(last.ContainsKey("i88"));
            Assert.Equal("owner_gap", SiteRaids.Refusal(b, other, w.PlayersPresent, w.Tuning, T0, last, out km));
            Assert.Null(SiteRaids.Refusal(b, stranger, w.PlayersPresent, w.Tuning, T0, last, out km));
            Assert.Null(SiteRaids.Refusal(b, other, w.PlayersPresent, w.Tuning, T0.AddMinutes(w.Tuning.SiteRaidOwnerGapMinutes - 29), last, out km));
            Assert.Contains("owner_gap", SiteRaids.DescribeGate(b, other, w.PlayersPresent, w.Tuning, T0, last));

            // The faction that raided waits out its own longer cooldown on that site, as before.
            Assert.Equal("cooldown", SiteRaids.Refusal(a, raided, w.PlayersPresent, w.Tuning, T0.AddMinutes(20), last, out km));

            w.Tuning.SiteRaidOwnerGapMinutes = 0;
            Assert.Null(SiteRaids.Refusal(b, other, w.PlayersPresent, w.Tuning, T0, last, out km));
        }

        [Fact]
        public void TheFleetManager_HoldsBackASecondFaction_FromAnOwnerJustRaided()
        {
            SpatialNode home; FactionState a;
            WorldModel w = Estate(out home, out a);
            home.ShipStock["Fighter"] = 10;
            SpatialNode bHome = w.Graph.Add(new Vec3(0, 50, 0), 1.0, "BHOME");
            bHome.OwnerFactionTag = "B"; bHome.HoldStrength = 1.0; bHome.StableStationId = 2; bHome.Radius = 40;
            bHome.ShipStock["Fighter"] = 10;
            w.SetTreasury("B", 10_000_000);
            var b = new FactionState { Tag = "B", RngSeed = 2 };
            a.PlayerSites.Add(Site());
            PlayerSite other = Site();
            other.SiteId = "i77:2002";
            b.PlayerSites.Add(other);
            w.PlayersPresent.Add(Owner(3));

            var log = new List<string>();
            new FleetManager().Tick(new List<FactionState> { a, b }, w, w.Tuning, log);

            Assert.Single(log, l => l.Contains("RAID_DISPATCHED"));
            Assert.Equal(1, a.PendingFleets.Count + b.PendingFleets.Count);
        }

        private static WorldModel NearEstate(out SpatialNode home, out FactionState st)
        {
            WorldModel w = Estate(out home, out st);
            home.Position = new Vec3(SitePos.X - 60, 0, 0);
            w.Tuning.SiteRaidMinWarningMinutes = 10;
            home.ShipStock["Fighter"] = 10;
            st.PlayerSites.Add(Site());
            w.PlayersPresent.Add(Owner(3));
            return w;
        }

        [Fact]
        public void AShortFlight_MustersFirst_SoTheOwnerGetsTheWarningTheyAreOwed()
        {
            SpatialNode home; FactionState st;
            WorldModel w = NearEstate(out home, out st);
            double flight = w.Tuning.TransitTimeMins(60);
            Assert.True(flight < w.Tuning.SiteRaidMinWarningMinutes, "flight " + flight);
            var fm = new FleetManager();

            List<string> log = Tick(fm, st, w);

            Assert.Empty(st.PendingFleets);
            Assert.Contains(log, l => l.Contains("RAID_MUSTERING") && l.Contains("target=site:i77:1001"));
            SiteRaidNotice n = w.PendingSiteRaidNotices.Single();
            Assert.Equal(SiteRaidNoticeKind.Mustering, n.Kind);
            Assert.Equal(T0.AddMinutes(w.Tuning.SiteRaidMinWarningMinutes), n.EtaUtc);
            Assert.Equal(T0, st.PlayerSites[0].LastRaidUtc);          // the gap and cooldown run from the warning
            Assert.Contains("mustering -> site:i77:1001", fm.DescribeSiteRaidMusters(T0).Single());
            w.PendingSiteRaidNotices.Clear();

            DateTime launch = T0.AddMinutes(w.Tuning.SiteRaidMinWarningMinutes - flight);
            w.UtcNow = launch.AddSeconds(-1);
            Tick(fm, st, w);
            Assert.Empty(st.PendingFleets);

            w.UtcNow = launch.AddSeconds(1);
            log = Tick(fm, st, w);
            PendingFleetAction f = st.PendingFleets.Single();
            Assert.Contains(log, l => l.Contains("RAID_DISPATCHED"));
            Assert.True(f.EstimatedArrivalUtc >= T0.AddMinutes(w.Tuning.SiteRaidMinWarningMinutes),
                "eta " + f.EstimatedArrivalUtc.ToString("o"));
            Assert.Equal(SiteRaidNoticeKind.Launched, w.PendingSiteRaidNotices.Single().Kind);
            Assert.Empty(fm.DescribeSiteRaidMusters(w.UtcNow));
        }

        [Fact]
        public void ALongFlight_LeavesAtOnce()
        {
            SpatialNode home; FactionState st;
            WorldModel w = Estate(out home, out st);
            home.ShipStock["Fighter"] = 10;
            st.PlayerSites.Add(Site());
            w.PlayersPresent.Add(Owner(3));
            w.Tuning.SiteRaidMinWarningMinutes = w.Tuning.TransitTimeMins(SitePos.X) - 0.5;

            Tick(new FleetManager(), st, w);

            Assert.Single(st.PendingFleets);
            Assert.Equal(SiteRaidNoticeKind.Launched, w.PendingSiteRaidNotices.Single().Kind);
        }

        [Fact]
        public void AMuster_IsDropped_WhenTheOwnerLeaves_AndTheOwnerIsToldItTurnedBack()
        {
            SpatialNode home; FactionState st;
            WorldModel w = NearEstate(out home, out st);
            var fm = new FleetManager();
            Tick(fm, st, w);
            w.PendingSiteRaidNotices.Clear();

            w.PlayersPresent.Clear();
            w.UtcNow = T0.AddMinutes(1);
            List<string> log = Tick(fm, st, w);

            Assert.Empty(st.PendingFleets);
            Assert.Contains(log, l => l.Contains("RAID_MUSTER_DROPPED") && l.Contains("reason=" + FleetManager.OwnerAbsentReason));
            Assert.Equal(SiteRaidNoticeKind.BrokeOff, w.PendingSiteRaidNotices.Single().Kind);
            Assert.Empty(fm.DescribeSiteRaidMusters(w.UtcNow));
        }

        [Fact]
        public void AnAdminCancel_DropsAMuster()
        {
            SpatialNode home; FactionState st;
            WorldModel w = NearEstate(out home, out st);
            var fm = new FleetManager();
            Tick(fm, st, w);
            w.PendingSiteRaidNotices.Clear();
            var states = new List<FactionState> { st };
            var reply = new List<string>();

            Assert.Equal(0, fm.CancelSiteRaidMusters(states, "B", w, new List<string>(), reply));
            w.UtcNow = T0.AddMinutes(2);
            var log = new List<string>();
            Assert.Equal(1, fm.CancelSiteRaidMusters(states, "a", w, log, reply));

            Assert.Contains(log, l => l.Contains("RAID_MUSTER_DROPPED") && l.Contains("reason=" + RaidCancel.Reason));
            Assert.Equal(SiteRaidNoticeKind.BrokeOff, w.PendingSiteRaidNotices.Single().Kind);
            Assert.Equal(w.UtcNow, st.PlayerSites[0].LastRaidUtc);
            w.UtcNow = T0.AddMinutes(20);
            Tick(fm, st, w);
            Assert.Empty(st.PendingFleets);
        }

        [Fact]
        public void TheMusterNotice_SaysWhenTheyWillBeThere()
        {
            var n = new SiteRaidNotice
            {
                Kind = SiteRaidNoticeKind.Mustering, FactionTag = "SPRT", OwnerKey = "i77", SiteId = "i77:1001",
                Motive = SiteRaidMotive.Predation, EtaUtc = T0.AddMinutes(10),
            };
            Assert.Equal("[SPRT] raiders are gathering to strike your base Home. They will be there in about 10 minutes. "
                         + "They are after what it holds.", SiteRaids.NoticeText(n, "Home", T0));
        }

        [Fact]
        public void AnAdminCancel_OnTheDwell_EndsTheEngagement()
        {
            SpatialNode home; FactionState st;
            WorldModel w = Estate(out home, out st);
            home.ShipStock["Fighter"] = 10;
            st.PlayerSites.Add(Site());
            w.PlayersPresent.Add(Owner(3));
            var fm = new FleetManager();
            Tick(fm, st, w);
            var states = new List<FactionState> { st };
            w.UtcNow = st.PendingFleets[0].EstimatedArrivalUtc.AddSeconds(1);
            PendingFleetResolver.ResolveArrivals(states, w, w.Tuning, new SeededRandom(3), new List<string>());
            Assert.Equal(FleetStopKind.Engage, st.PendingFleets.Single().CurrentStopKind);

            var log = new List<string>();
            RaidCancel.Cancel(states, w, w.Tuning, "A", log);

            Assert.Contains(log, l => l.Contains("RAID_CANCELLED") && l.Contains("leg=engage"));
            PendingFleetAction f = st.PendingFleets.Single();
            Assert.Equal(RaidCancel.Reason, f.RetreatReason);
            Assert.True(f.EstimatedArrivalUtc <= w.UtcNow);
        }
    }
}
