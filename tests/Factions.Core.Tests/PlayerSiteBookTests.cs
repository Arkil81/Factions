using System;
using System.Collections.Generic;
using Factions.Core;
using Newtonsoft.Json;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>
    /// Slice 1 of docs/player-base-raids.md: a faction folds the static player grids it senses into
    /// sites keyed by owner, remembers each grid on its own clock, and persists them. Fixed clock
    /// throughout.
    /// </summary>
    public sealed class PlayerSiteBookTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 11, 29, 12, 0, 0, DateTimeKind.Utc);
        private const long FactionA = 144115188075855900;
        private const long Alice = 144115188075856001;
        private const long Bob = 144115188075856002;

        private static FactionTuning Tuning()
        {
            return new FactionTuning
            {
                PlayerSiteClusterRadiusM = 1000,
                PlayerSiteMemoryHours = 168,
                PlayerSiteCap = 32,
                PlayerSiteGridCap = 64,
            };
        }

        private static PlayerContact Grid(long eid, double xKm, long identity = Alice, long faction = FactionA,
                                          bool isStatic = true, double dps = 0, long value = 0)
        {
            return new PlayerContact
            {
                IdentityId = identity, GridEntityId = eid, PositionKm = new Vec3(xKm, 0, 0),
                IsStatic = isStatic, Dps = dps, Value = value, OwnerFactionId = faction,
            };
        }

        private static List<PlayerSite> Observe(List<PlayerSite> sites, DateTime now, PlayerSiteChanges changes,
                                                params PlayerContact[] sensed)
        {
            PlayerSiteBook.Observe(sites, sensed, Tuning(), now, changes);
            return sites;
        }

        [Fact]
        public void OwnerKey_IsTheSeFaction_ElseTheIdentity()
        {
            Assert.Equal("f" + FactionA, PlayerSiteBook.OwnerKeyOf(FactionA, Alice));
            Assert.Equal("i" + Alice, PlayerSiteBook.OwnerKeyOf(0, Alice));
            Assert.Null(PlayerSiteBook.OwnerKeyOf(0, 0));
        }

        [Fact]
        public void AStaticGridBecomesASite_AShipDoesNot()
        {
            var changes = new PlayerSiteChanges();
            List<PlayerSite> sites = Observe(new List<PlayerSite>(), T0, changes,
                Grid(11, 100, dps: 5000, value: 2000000),
                Grid(12, 300, isStatic: false, dps: 90000));

            PlayerSite site = Assert.Single(sites);
            Assert.Equal("f" + FactionA + ":11", site.SiteId);
            Assert.Equal(5000, site.DefenceDps);
            Assert.Equal(2000000, site.Value);
            Assert.Same(site, Assert.Single(changes.Sensed));
        }

        [Fact]
        public void GridsWithinTheRadiusShareASite_OneOwnerApart_OrFarApart_DoNot()
        {
            List<PlayerSite> sites = Observe(new List<PlayerSite>(), T0, null,
                Grid(11, 100.0, dps: 1000),
                Grid(12, 100.5, dps: 2000),                       // 500 m: same base
                Grid(13, 100.2, identity: Bob, faction: 0),      // Bob's, beside it
                Grid(14, 105.0));                                // 5 km out: another base

            Assert.Equal(3, sites.Count);
            PlayerSite alice = sites.Find(s => s.SiteId.EndsWith(":11"));
            Assert.Equal(2, alice.Grids.Count);
            Assert.Equal(3000, alice.DefenceDps);
            Assert.Contains(sites, s => s.OwnerKey == "i" + Bob);
        }

        [Fact]
        public void APartialSighting_KeepsTheRestOfTheSite_UntilItsMemoryRunsOut()
        {
            var sites = new List<PlayerSite>();
            Observe(sites, T0, null, Grid(11, 100.0, dps: 1000), Grid(12, 100.5, dps: 2000));

            // Only grid 11 is in view a day later: grid 12 is still remembered.
            Observe(sites, T0.AddHours(24), null, Grid(11, 100.0, dps: 1000));
            Assert.Equal(3000, Assert.Single(sites).DefenceDps);

            // Past grid 12's memory it is gone, and the site stands on grid 11.
            Observe(sites, T0.AddHours(24 + 168.5), null, Grid(11, 100.0, dps: 1000));
            PlayerSite site = Assert.Single(sites);
            Assert.Single(site.Grids);
            Assert.Equal(1000, site.DefenceDps);
        }

        [Fact]
        public void ASiteUnseenPastItsMemory_IsLost()
        {
            var sites = new List<PlayerSite>();
            Observe(sites, T0, null, Grid(11, 100));

            var changes = new PlayerSiteChanges();
            Observe(sites, T0.AddHours(168.5), changes);

            Assert.Empty(sites);
            KeyValuePair<PlayerSite, string> lost = Assert.Single(changes.Lost);
            Assert.Equal(PlayerSiteBook.LostMemory, lost.Value);
        }

        [Fact]
        public void AGridBetweenTwoSites_MergesThemUnderTheOlderId()
        {
            var sites = new List<PlayerSite>();
            Observe(sites, T0, null, Grid(11, 100.0));
            Observe(sites, T0.AddMinutes(5), null, Grid(21, 101.8));
            Assert.Equal(2, sites.Count);

            var changes = new PlayerSiteChanges();
            Observe(sites, T0.AddMinutes(10), changes, Grid(31, 100.9));

            PlayerSite site = Assert.Single(sites);
            Assert.Equal("f" + FactionA + ":11", site.SiteId);
            Assert.Equal(3, site.Grids.Count);
            Assert.Equal(T0, site.FirstSensedUtc);
            KeyValuePair<PlayerSite, string> lost = Assert.Single(changes.Lost);
            Assert.Equal("f" + FactionA + ":21", lost.Key.SiteId);
            Assert.Equal(PlayerSiteBook.LostMerged, lost.Value);
            Assert.Empty(changes.Sensed);
        }

        [Fact]
        public void PastTheCap_TheLeastRecentlySensedSiteGoes()
        {
            FactionTuning tuning = Tuning();
            tuning.PlayerSiteCap = 2;
            var sites = new List<PlayerSite>();
            PlayerSiteBook.Observe(sites, new[] { Grid(11, 100) }, tuning, T0, null);
            PlayerSiteBook.Observe(sites, new[] { Grid(21, 200) }, tuning, T0.AddMinutes(1), null);

            var changes = new PlayerSiteChanges();
            PlayerSiteBook.Observe(sites, new[] { Grid(31, 300) }, tuning, T0.AddMinutes(2), changes);

            Assert.Equal(2, sites.Count);
            Assert.DoesNotContain(sites, s => s.SiteId.EndsWith(":11"));
            Assert.Equal(PlayerSiteBook.LostCap, Assert.Single(changes.Lost).Value);
        }

        [Fact]
        public void AGridThatChangesOwner_LeavesItsOldSite()
        {
            var sites = new List<PlayerSite>();
            Observe(sites, T0, null, Grid(11, 100.0), Grid(12, 100.3));
            Observe(sites, T0.AddMinutes(1), null, Grid(12, 100.3, identity: Bob, faction: 0));

            Assert.Equal(2, sites.Count);
            Assert.Single(sites.Find(s => s.OwnerKey == "f" + FactionA).Grids);
            Assert.Equal(12, Assert.Single(sites.Find(s => s.OwnerKey == "i" + Bob).Grids).GridEntityId);
        }

        [Fact]
        public void SitesSurviveTheBrainFile_AndAnEmptyBookWritesNothing()
        {
            var st = new FactionState { Tag = "ISBT" };
            Assert.DoesNotContain("PlayerSites", JsonConvert.SerializeObject(
                FactionStore.ToBrainDoc(st, new SpatialNode[0], 10), new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore }));

            PlayerSiteBook.Observe(st.PlayerSites,
                new[] { Grid(11, 100.0, dps: 4321.5, value: 7000000), Grid(12, 100.4) }, Tuning(), T0, null);

            string json = JsonConvert.SerializeObject(FactionStore.ToBrainDoc(st, new SpatialNode[0], 10));
            FactionState back = FactionStore.ApplyBrainDoc(JsonConvert.DeserializeObject<BrainDoc>(json), new SpatialGraph());

            PlayerSite site = Assert.Single(back.PlayerSites);
            Assert.Equal("f" + FactionA + ":11", site.SiteId);
            Assert.Equal("f" + FactionA, site.OwnerKey);
            Assert.Equal(T0, site.FirstSensedUtc);
            Assert.Equal(2, site.Grids.Count);
            Assert.Equal(4321.5, site.DefenceDps);
            Assert.Equal(7000000, site.Value);
            Assert.Equal(100.4, site.Grids[1].PositionKm.X, 3);
            Assert.Equal(T0, site.Grids[1].LastSensedUtc);
        }

        [Fact]
        public void TheAgentContactCarriesTheSiteFields()
        {
            PlayerContact c = Grid(11, 100.0, dps: 4321.5, value: 7000000);
            string json = JsonConvert.SerializeObject(NexusPlayerContact.From(c));
            PlayerContact back = JsonConvert.DeserializeObject<NexusPlayerContact>(json).ToContact();

            Assert.True(back.IsStatic);
            Assert.Equal(4321.5, back.Dps);
            Assert.Equal(7000000, back.Value);
            Assert.Equal(FactionA, back.OwnerFactionId);
            Assert.Equal(c.OwnerKey, back.OwnerKey);
        }

        [Fact]
        public void Describe_ListsEachFactionsSites()
        {
            var isbt = new FactionState { Tag = "ISBT" };
            PlayerSiteBook.Observe(isbt.PlayerSites, new[] { Grid(11, 100.0, dps: 5000, value: 2000000) }, Tuning(), T0, null);
            var states = new List<FactionState> { isbt, new FactionState { Tag = "UNGD" } };

            string all = PlayerSiteBook.Describe(states, null, T0.AddMinutes(30));
            Assert.StartsWith("sites: factions=1 sites=1", all);
            Assert.Contains("ISBT f" + FactionA + ":11 owner=f" + FactionA + " grids=1 dps=5000 value=2000000 seenAgoMin=30", all);

            Assert.StartsWith("sites: factions=0 sites=0 tag=UNGD", PlayerSiteBook.Describe(states, "UNGD", T0));
        }
    }
}
