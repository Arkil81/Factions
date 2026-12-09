using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>A feature authored <see cref="WorldFeature.Domain"/> and held by one NPC faction is
    /// closed to every other NPC faction's Claim and Expand, and a faction buys back the ground it lost
    /// to decay as upkeep (FAC-628 slices 1-2).</summary>
    public class NestDomainTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        private static readonly Vec3 NestCenter = new Vec3(2000, 0, 0);

        private static WorldFeature Nest(bool domain = true)
        {
            return new WorldFeature
            {
                Name = "Nest",
                Shape = WorldFeatureShape.Sphere,
                Center = NestCenter,
                OuterRadiusKm = 750.0,
                Domain = domain,
            };
        }

        private static WorldModel World(bool domain = true, params string[] playerTags)
        {
            WorldModel w = TestSupport.World();
            FactionTuning t = TestSupport.Tuning();
            t.ClaimCost = 100;
            t.ReinforceMaxIncomeFractionPerWindow = 0; t.ReinforceBudgetFloor = 0;   // budget out of the way
            w.Tuning = t;
            w.UtcNow = T0;
            w.Features = new WorldFeaturePlacement(new[] { Nest(domain) }, null);
            var players = new HashSet<string>(playerTags);
            w.PlayerFactionTag = players.Contains;
            return w;
        }

        private static SpatialNode Node(WorldModel w, string id, string owner, double dxKm, double rv = 0.5)
        {
            SpatialNode n = w.Graph.Add(new Vec3(NestCenter.X + dxKm, 0, 0), rv, id);
            n.OwnerFactionTag = owner;
            n.HoldStrength = 1.0;
            n.FeatureKey = w.Features.TryFeatureAt(n.Position, out string key) ? key : null;
            return n;
        }

        // ---- the holder ----------------------------------------------------------------------

        [Fact]
        public void TheFactionHoldingTheWholeNest_HoldsTheDomain()
        {
            WorldModel w = World();
            Node(w, "N1", "FCTM", 0);
            Node(w, "N2", "FCTM", 100);
            Assert.Equal("Nest", w.Graph.Nodes["N1"].FeatureKey);
            Assert.Equal("FCTM", w.DomainHolderOf("Nest"));
        }

        /// <summary>The runtime source of a node's feature: the boot reclassify pass.</summary>
        [Fact]
        public void TheBootReclassify_RecordsTheNest()
        {
            WorldModel w = World();
            SpatialNode n = w.Graph.Add(new Vec3(NestCenter.X + 10, 0, 0), 0.5, "N1");
            n.OwnerFactionTag = "FCTM";
            w.ReclassifyNodes(true);
            Assert.Equal("Nest", n.FeatureKey);
        }

        [Fact]
        public void AnUnflaggedFeature_IsNobodysDomain()
        {
            WorldModel w = World(domain: false);
            Node(w, "N1", "FCTM", 0);
            Assert.Null(w.DomainHolderOf("Nest"));
        }

        [Fact]
        public void TwoThirdsHolds_HalfDoesNot()
        {
            WorldModel w = World();
            Node(w, "N1", "FCTM", 0);
            Node(w, "N2", "FCTM", 100);
            Node(w, "N3", "SPRT", 200);
            Assert.Equal("FCTM", w.DomainHolderOf("Nest"));

            w.UtcNow = T0.AddSeconds(1);   // the holder map is per clock value
            Node(w, "N4", "SPRT", 300);
            Assert.Null(w.DomainHolderOf("Nest"));
        }

        [Fact]
        public void APlayerFaction_IsNeverTheHolder()
        {
            WorldModel w = World(true, "PLYR");
            Node(w, "N1", "PLYR", 0);
            Node(w, "N2", "PLYR", 100);
            Assert.Null(w.DomainHolderOf("Nest"));
        }

        /// <summary>A collapse does not open the nest: ground the holder lost to decay still counts as
        /// its own while it exists.</summary>
        [Fact]
        public void GroundTheHolderLostToDecay_StillCountsAsItsOwn()
        {
            WorldModel w = World();
            Node(w, "N1", "FCTM", 0);
            Node(w, "N2", NeutralFaction.Tag, 100).AbandonedByTag = "FCTM";
            Node(w, "N3", NeutralFaction.Tag, 200).AbandonedByTag = "FCTM";
            Node(w, "N4", "SPRT", 300);
            Assert.Equal("FCTM", w.DomainHolderOf("Nest"));
        }

        // ---- denial --------------------------------------------------------------------------

        [Fact]
        public void ARivalNpcCannotClaimADerelictInTheDomain_TheHolderCan()
        {
            WorldModel w = World();
            Node(w, "N1", "FCTM", 0);
            Node(w, "N2", NeutralFaction.Tag, 100);

            Assert.True(w.IsDomainClosedTo(w.Graph.Nodes["N2"], "SPRT"));
            Assert.False(w.TryClaim("SPRT", "N2", false));
            Assert.Equal(NeutralFaction.Tag, w.Graph.Nodes["N2"].OwnerFactionTag);

            Assert.True(w.TryClaim("FCTM", "N2", false));
            Assert.Equal("FCTM", w.Graph.Nodes["N2"].OwnerFactionTag);
        }

        [Fact]
        public void APlayerIsNeverHeldOff_ByFactionOrByPresence()
        {
            WorldModel w = World(true, "PLYR");
            Node(w, "N1", "FCTM", 0);
            Node(w, "N2", NeutralFaction.Tag, 100);
            Node(w, "N3", NeutralFaction.Tag, 200);

            Assert.False(w.IsDomainClosedTo(w.Graph.Nodes["N2"], "PLYR"));
            Assert.True(w.TryClaim("PLYR", "N2", false));
            Assert.True(w.TryClaim("SPRT", "N3", true));   // presence claim answers the domain
        }

        [Fact]
        public void ARivalCannotExpandInsideTheDomain_TheHolderCan()
        {
            WorldModel w = World();
            Node(w, "N1", "FCTM", 0);
            Node(w, "N2", "FCTM", 50);
            Node(w, "N3", "FCTM", -50);
            SpatialNode rival = Node(w, "R1", "SPRT", 10);   // one rival post deep inside: 3 of 4 is FCTM's

            Assert.Equal("FCTM", w.DomainHolderOf("Nest"));
            Assert.Null(w.ExpandFrom("SPRT", rival.Id));
            Assert.NotNull(w.ExpandFrom("FCTM", "N1"));
        }

        // ---- the decay stamp -----------------------------------------------------------------

        [Fact]
        public void DecayStampsWhoLostTheNode_WithdrawDoesNot()
        {
            WorldModel w = World();
            SpatialNode decayed = Node(w, "N1", "FCTM", 0);
            decayed.HoldStrength = 0.01;
            decayed.LastReinforcedUtc = DateTime.MinValue;
            w.DecayInfluence(0.5);
            Assert.Equal(NeutralFaction.Tag, decayed.OwnerFactionTag);
            Assert.Equal("FCTM", decayed.AbandonedByTag);

            SpatialNode withdrawn = Node(w, "N2", "FCTM", 100);
            withdrawn.AbandonedByTag = "STALE";
            w.Withdraw("FCTM", "N2");
            Assert.Equal(NeutralFaction.Tag, withdrawn.OwnerFactionTag);
            Assert.Null(withdrawn.AbandonedByTag);
        }

        [Fact]
        public void AbandonedByTag_RoundTripsWhileUnknHoldsTheNode()
        {
            var graph = new SpatialGraph();
            SpatialNode derelict = graph.Add(new Vec3(0, 0, 0), 0.5, "N001");
            derelict.OwnerFactionTag = NeutralFaction.Tag;
            derelict.AbandonedByTag = "FCTM";

            var unkn = new FactionState { Tag = NeutralFaction.Tag };
            string dir = Path.Combine(Path.GetTempPath(), "factions-test-" + Guid.NewGuid().ToString("N"));
            try
            {
                var store = new FactionStore(dir);
                store.SaveBrain(FactionStore.ToBrainDoc(unkn, graph.OwnedBy(NeutralFaction.Tag), FactionStore.DefaultLogCap));
                var reloaded = new SpatialGraph();
                FactionStore.ApplyBrainDoc(store.LoadBrain(NeutralFaction.Tag), reloaded);
                Assert.Equal("FCTM", reloaded.Nodes["N001"].AbandonedByTag);
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        // ---- recovery ------------------------------------------------------------------------

        private static FactionState Npc(string tag) { return new FactionState { Tag = tag, RngSeed = 1 }; }

        [Fact]
        public void TheManagerBuysBackGroundLostToDecay_BestFirst_TwoPerPass()
        {
            WorldModel w = World();
            w.SetTreasury("FCTM", 10_000);
            Node(w, "N0", "FCTM", 0);
            Node(w, "L1", NeutralFaction.Tag, 100, rv: 0.3).AbandonedByTag = "FCTM";
            Node(w, "L2", NeutralFaction.Tag, 200, rv: 0.9).AbandonedByTag = "FCTM";
            Node(w, "L3", NeutralFaction.Tag, 300, rv: 0.6).AbandonedByTag = "FCTM";
            FactionState st = Npc("FCTM");
            var log = new List<string>();

            new FleetManager().Tick(new[] { st }, w, w.Tuning, log);

            Assert.Equal("FCTM", w.Graph.Nodes["L2"].OwnerFactionTag);
            Assert.Equal("FCTM", w.Graph.Nodes["L3"].OwnerFactionTag);
            Assert.Equal(NeutralFaction.Tag, w.Graph.Nodes["L1"].OwnerFactionTag);   // the cap
            Assert.Contains(log, l => l == "FCTM GROUND_RECOVERED node=L2 cost=100");
            Assert.Contains(log, l => l == "FCTM GROUND_RECOVERED node=L3 cost=100");
            Assert.Equal(10_000 - 200, w.GetTreasury("FCTM"));
            Assert.Equal(new[] { "L2", "L3" }, w.TakeRecoveredNodes());
        }

        [Fact]
        public void GroundWithoutTheStamp_OrThatMintsNothing_OrSomeoneElses_IsNotBoughtBack()
        {
            WorldModel w = World();
            w.SetTreasury("FCTM", 10_000);
            Node(w, "N0", "FCTM", 0);
            Node(w, "W1", NeutralFaction.Tag, 100);                                     // withdrawn: no stamp
            SpatialNode sterile = Node(w, "S1", NeutralFaction.Tag, 200, rv: 0.0);
            sterile.AbandonedByTag = "FCTM";
            sterile.Richness = 0;
            Node(w, "O1", NeutralFaction.Tag, 300).AbandonedByTag = "SPRT";             // SPRT's, in FCTM's nest
            FactionState st = Npc("FCTM");
            var log = new List<string>();

            new FleetManager().Tick(new[] { st }, w, w.Tuning, log);

            Assert.DoesNotContain(log, l => l.Contains("GROUND_RECOVERED"));
            Assert.Null(w.TakeRecoveredNodes());
        }

        [Fact]
        public void AFactionCannotBuyBackGroundInsideAnotherNpcsDomain()
        {
            WorldModel w = World();
            w.SetTreasury("SPRT", 10_000);
            Node(w, "N1", "FCTM", 0);
            Node(w, "N2", "FCTM", 50);
            Node(w, "N3", "FCTM", 100);
            Node(w, "L1", NeutralFaction.Tag, 200).AbandonedByTag = "SPRT";
            var log = new List<string>();

            new FleetManager().Tick(new[] { Npc("SPRT") }, w, w.Tuning, log);

            Assert.Equal(NeutralFaction.Tag, w.Graph.Nodes["L1"].OwnerFactionTag);
        }

        [Fact]
        public void APlayerFaction_DoesNotBuyBackOnItsOwn()
        {
            WorldModel w = World(true, "PLYR");
            w.SetTreasury("PLYR", 10_000);
            Node(w, "L1", NeutralFaction.Tag, 100).AbandonedByTag = "PLYR";
            var st = new FactionState { Tag = "PLYR", RngSeed = 1, IsPlayerFaction = true };
            var log = new List<string>();

            new FleetManager().Tick(new[] { st }, w, w.Tuning, log);

            Assert.Equal(NeutralFaction.Tag, w.Graph.Nodes["L1"].OwnerFactionTag);
        }
    }
}
