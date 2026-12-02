using System;
using System.Collections.Generic;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>FAC-552: the strongest squadron a faction could field, and whether a node's own
    /// defence destroys it.</summary>
    public class RaidReachTests
    {
        private sealed class Cat : IPrefabCatalogue
        {
            public readonly Dictionary<string, double> Dps = new Dictionary<string, double>();
            public long CargoLiters(string prefabId) { return 0; }
            public IReadOnlyDictionary<string, long> GasTankLiters(string prefabId) { return new Dictionary<string, long>(); }
            public long Cost(string prefabId) { return 0; }
            public string FactionHint(string prefabId) { return "All"; }
            public IReadOnlyList<WeaponBand> WeaponBands(string prefabId)
            {
                double dps;
                return Dps.TryGetValue(prefabId, out dps) && dps > 0
                    ? new[] { new WeaponBand { Dps = (float)dps, RangeM = 800 } } : new WeaponBand[0];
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

        private static SpatialNode Node(SpatialGraph g, string id)
        {
            SpatialNode n = g.Add(new Vec3(0, 0, 0), 0.5, id);
            n.OwnerFactionTag = "US";
            return n;
        }

        // The squadron is drawn from one pool across the estate (FAC-422), strongest first, so the
        // ceiling is the best hulls wherever they are parked -- and no more of them than one squadron
        // carries, however many sit in stock. SPRT's 40 extra Wakizashi did not move it past 23.
        [Fact]
        public void Ceiling_IsTheStrongestHullsAcrossTheEstate_UpToOneSquadron()
        {
            var g = new SpatialGraph();
            SpatialNode a = Node(g, "A");
            SpatialNode b = Node(g, "B");
            a.ShipStock["Heavy"] = 3;
            b.ShipStock["Light"] = 50;
            b.ShipStock["Hauler"] = 10;   // unarmed: not a combat hull
            var cat = new Cat();
            cat.Dps["Heavy"] = 1000;
            cat.Dps["Light"] = 100;
            var t = TestSupport.Tuning();
            t.RaidSquadronMaxFighters = 4;
            t.RaidSquadronMaxHulls = 24;

            Assert.Equal(24, RaidReach.SquadronHullCap(t));
            Assert.Equal(3 * 1000 + 21 * 100, RaidReach.CeilingDps(new[] { a, b }, cat, t), 3);
        }

        // Paired: the fortress refuses and the soft node admits under the one ceiling, so neither
        // answer can be a constant.
        [Fact]
        public void CanContest_IsFalseForAFortress_AndTrueForSoftGround()
        {
            var g = new SpatialGraph();
            SpatialNode fortress = Node(g, "F");
            fortress.OwnerFactionTag = "THEM";
            fortress.StationWeapons = new List<WeaponBand> { new WeaponBand { Dps = 2843304, RangeM = 800 } };
            SpatialNode soft = Node(g, "S");
            soft.OwnerFactionTag = "THEM";
            soft.StationWeapons = new List<WeaponBand> { new WeaponBand { Dps = 1575, RangeM = 800 } };
            var cat = new Cat();
            var t = TestSupport.Tuning();
            double ceiling = 23 * 13022;   // SPRT's squadron at the cap

            Assert.False(RaidReach.CanContest(fortress, ceiling, cat, t));
            Assert.True(RaidReach.CanContest(soft, ceiling, cat, t));
        }

        // Nothing to weigh is not a refusal: with no combat stock the stock gates decide, and with
        // the commit gate off nothing is refused at all.
        [Fact]
        public void CanContest_IsTrue_WithNoCeiling_OrWithTheCommitGateOff()
        {
            var g = new SpatialGraph();
            SpatialNode fortress = Node(g, "F");
            fortress.OwnerFactionTag = "THEM";
            fortress.StationWeapons = new List<WeaponBand> { new WeaponBand { Dps = 2843304, RangeM = 800 } };
            var cat = new Cat();
            var t = TestSupport.Tuning();

            Assert.True(RaidReach.CanContest(fortress, 0, cat, t));
            t.RaidCommitRatio = 0;
            Assert.True(RaidReach.CanContest(fortress, 1000, cat, t));
        }
        [Fact]
        public void ARefusal_IsRememberedForTheWindow_AndPrunedAfterIt()
        {
            var t = TestSupport.Tuning();
            t.RaidRefusalMemory = TimeSpan.FromHours(1);
            var s = new FactionState { Tag = "US" };
            var now = new DateTime(2026, 11, 29, 15, 0, 0, DateTimeKind.Utc);

            RaidReach.RecordRefusal(s, "N602", now, t);
            Assert.True(RaidReach.RecentlyRefused(s, "N602", now.AddMinutes(59), t));
            Assert.False(RaidReach.RecentlyRefused(s, "N602", now.AddHours(1), t));
            Assert.False(RaidReach.RecentlyRefused(s, "N034", now, t));

            RaidReach.RecordRefusal(s, "N034", now.AddHours(1), t);   // prunes the lapsed N602
            Assert.Equal(new[] { "N034" }, new List<string>(s.RaidRefusedUtc.Keys).ToArray());
        }

        [Fact]
        public void WithTheMemoryOff_NothingIsRemembered()
        {
            var t = TestSupport.Tuning();
            t.RaidRefusalMemory = TimeSpan.Zero;
            var s = new FactionState { Tag = "US" };
            var now = new DateTime(2026, 11, 29, 15, 0, 0, DateTimeKind.Utc);

            RaidReach.RecordRefusal(s, "N602", now, t);
            Assert.Empty(s.RaidRefusedUtc);
            Assert.False(RaidReach.RecentlyRefused(s, "N602", now, t));
        }
    }
}
