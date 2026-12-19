using System;
using System.Collections.Generic;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>FAC-696: an NPC pricing the owner's answer from an estimate commits only a squadron that out-shoots
    /// what it expects to meet, whatever the duel arithmetic says about range.</summary>
    public class FogRaidOutshootTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 12, 17, 12, 0, 0, DateTimeKind.Utc);

        private sealed class RangedCatalogue : IPrefabCatalogue
        {
            private readonly Dictionary<string, WeaponBand> _b = new Dictionary<string, WeaponBand>();
            private readonly List<string> _pool = new List<string>();
            public RangedCatalogue Add(string id, float dps, float rangeM)
            { _b[id] = new WeaponBand { Dps = dps, RangeM = rangeM }; _pool.Add(id); return this; }
            public long CargoLiters(string p) { return 0; }
            public IReadOnlyDictionary<string, long> GasTankLiters(string p) { return new Dictionary<string, long>(); }
            public long Cost(string p) { return 0; }
            public string FactionHint(string p) { return "All"; }
            public IReadOnlyList<WeaponBand> WeaponBands(string p) { WeaponBand b; return _b.TryGetValue(p, out b) ? new[] { b } : new WeaponBand[0]; }
            public string GridSize(string p) { return "Small"; }
            public IReadOnlyList<string> GetNamesForRole(string role, string hint) { return role == "Raid" ? _pool : new List<string>(); }
            public IReadOnlyDictionary<ThrustDirection, IReadOnlyList<ThrustBand>> ThrustBands(string p) { return new Dictionary<ThrustDirection, IReadOnlyList<ThrustBand>>(); }
            public double DryMassKg(string p) { return 0; }
            public double DrillYieldScore(string p) { return 0; }
        }

        private static WorldModel World(IPrefabCatalogue cat, out FactionState st, out FactionState owner, out SpatialNode origin, out SpatialNode target)
        {
            WorldModel world = TestSupport.World();
            world.Tuning.NpcAttackStrengthShare = 0;
            world.UtcNow = T0;
            world.PrefabCatalogue = cat;
            world.SetTreasury("A", 10_000_000);
            world.SetTreasury("B", 10_000_000);
            origin = world.Graph.Add(new Vec3(0, 0, 0), 1.0, "HOME");
            origin.OwnerFactionTag = "A"; origin.HoldStrength = 1.0; origin.StableStationId = 1; origin.Radius = 40;
            target = world.Graph.Add(new Vec3(4000, 0, 0), 0.6, "MARK");
            target.OwnerFactionTag = "B"; target.HoldStrength = 1.0; target.Radius = 40;
            st = new FactionState { Tag = "A", RngSeed = 1 };
            owner = new FactionState { Tag = "B", RngSeed = 2 };
            var focus = new CampaignFocus { Id = "raid:MARK", CenterNodeId = "HOME", SetAtUtc = T0, ExpiresAtUtc = T0.AddHours(2) };
            focus.RegionMembers.Add("HOME");
            var objective = new CampaignObjective { Kind = CampaignObjectiveKind.Terrorise, Cause = CampaignCause.Grudge, TargetNodeId = "MARK" };
            objective.Candidates.Add("MARK");
            focus.Objectives.Add(objective);
            st.CampaignFoci.Add(focus);
            return world;
        }

        private static List<string> N(string id, int n) { var l = new List<string>(); for (int i = 0; i < n; i++) l.Add(id); return l; }

        /// <summary>The duel arithmetic would let 25 long-range hulls take on 30 short-range ones it met, but an NPC
        /// pricing from an estimate also out-shoots what it expects to meet: 25,000 against 30,000 stays home.</summary>
        [Fact]
        public void AnNpcThatDoesNotOutshootTheExpectedResponse_StaysHome_EvenWhenTheDuelSaysItWins()
        {
            var cat = new RangedCatalogue().Add("Lancer", 1000, 3000).Add("Brawler", 1000, 100);
            FactionState st, owner; SpatialNode origin, target;
            WorldModel world = World(cat, out st, out owner, out origin, out target);
            origin.ShipStock["Lancer"] = 25;
            PartnerGuardMemory.Note(st, "F1", "B", "B", N("Brawler", 30), 30000, T0.AddHours(-1), world.Tuning, against: 60000);
            ResponseEstimate e = PartnerGuardMemory.Estimate(st, new List<FactionState> { st, owner }, target, world, world.Tuning);
            Assert.True(e.Ratio < 1.0);
            var gate = new List<WeaponBand>(e.BandsFor(25000, cat));
            Assert.True(CombatStrength.RaidCommits(gate, target, world.Tuning, 25000, world.Tuning.RaidSurvivalMargin, null));
            var log = new List<string>();
            new FleetManager().Tick(new List<FactionState> { st, owner }, world, world.Tuning, log);
            Assert.Empty(st.PendingFleets);
            Assert.Contains(log, l => l.StartsWith("A RAID_REFUSED"));
        }
    }
}
