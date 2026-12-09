using System;
using System.Collections.Generic;
using System.Linq;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>While one of a faction's own nodes is under attack with no defence committed to it, its
    /// offence waits -- for at most <see cref="FleetManager.HomeThreatHoldCap"/> -- and a held
    /// campaign's clock does not run (FAC-628 slice 3).</summary>
    public class DefenceBeforeOffenceTests
    {
        private sealed class Cat : IPrefabCatalogue
        {
            public long CargoLiters(string prefabId) { return 0; }
            public IReadOnlyDictionary<string, long> GasTankLiters(string prefabId) { return new Dictionary<string, long>(); }
            public long Cost(string prefabId) { return 0; }
            public string FactionHint(string prefabId) { return "All"; }
            public IReadOnlyList<WeaponBand> WeaponBands(string prefabId)
            {
                return new[] { new WeaponBand { Dps = 500f, RangeM = 800 } };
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

        private static FactionTuning Tuning(bool guardCanReach)
        {
            FactionTuning t = TestSupport.Tuning();
            t.FleetSpeedKmPerMin = 1200.0;
            t.RaidCost = 1000;
            t.OffensiveTempo = TimeSpan.FromMinutes(10);
            t.RaidMaxIncomeFractionPerWindow = 0; t.RaidBudgetFloor = 1000000; t.RaidWealthFractionPerWindow = 0;
            t.GuardMaxIncomeFractionPerWindow = 0; t.GuardBudgetFloor = 0;
            t.PatrolMaxIncomeFractionPerWindow = 0; t.PatrolBudgetFloor = 0;
            t.ReinforceMaxIncomeFractionPerWindow = 0; t.ReinforceBudgetFloor = 0;
            // Out of reach, H2 is 50 000 km off: about 42 min of flight, which this cap refuses.
            if (!guardCanReach) t.GuardResponseMaxTransitMinutes = 5;
            return t;
        }

        private static SpatialNode AddNode(WorldModel w, string id, string owner, Vec3 pos)
        {
            SpatialNode n = w.Graph.Add(pos, 0.6, id);
            n.OwnerFactionTag = owner;
            n.HoldStrength = 0.9;
            n.Radius = 40;
            return n;
        }

        /// <summary>US holds HOME (stocked) and H2, far off unless <paramref name="h2Near"/>; THEM holds T1 beside HOME. A player is
        /// attacking H2, and US runs one offensive campaign on T1 of <paramref name="cause"/>.</summary>
        private static WorldModel World(FactionTuning t, CampaignCause cause, out FactionState st, out CampaignFocus focus,
                                        bool h2Near = false)
        {
            WorldModel w = TestSupport.World();
            w.Tuning = t;
            w.SetTreasury("US", 5000000);
            SpatialNode home = AddNode(w, "HOME", "US", new Vec3(0, 0, 0));
            AddNode(w, "H2", "US", new Vec3(h2Near ? 30 : 50000, 0, 0));
            AddNode(w, "T1", "THEM", new Vec3(10, 0, 0));
            w.Graph.Connect("HOME", "T1");
            w.PrefabCatalogue = new Cat();
            home.ShipStock["Gunship"] = 6;
            st = new FactionState { Tag = "US", RngSeed = 1 };
            st.Relations["THEM"] = -0.9;

            var objective = new CampaignObjective { Kind = CampaignObjectiveKind.Terrorise, Cause = cause };
            objective.Candidates.Add("T1");
            focus = new CampaignFocus
            {
                Id = "raid:test", CenterNodeId = "HOME", SetAtUtc = w.UtcNow, ExpiresAtUtc = w.UtcNow.AddHours(2),
            };
            focus.RegionMembers.Add("HOME");
            focus.Objectives.Add(objective);
            st.CampaignFoci.Add(focus);

            Attack(w, t);
            return w;
        }

        private static void Attack(WorldModel w, FactionTuning t)
        {
            SpatialNode h2 = w.Graph.Nodes["H2"];
            if (h2.SiegeStartedUtc == DateTime.MinValue) h2.SiegeStartedUtc = w.UtcNow;
            w.RegisterPlayerAggression("H2", t.PlayerAggressionMinDamage + 1);
        }

        private static int Strikes(FactionState st)
        {
            return st.PendingFleets.Count(f => f.Kind == ActionKind.Raid || f.Kind == ActionKind.Retaliate);
        }

        [Fact]
        public void AnUnansweredAttackOnAnOwnNode_HoldsTheOffence()
        {
            FactionTuning t = Tuning(guardCanReach: false);
            FactionState st; CampaignFocus focus;
            WorldModel w = World(t, CampaignCause.Predation, out st, out focus);
            var log = new List<string>();

            new FleetManager().Tick(new[] { st }, w, t, log);

            Assert.True(w.IsUnderPlayerAttack(w.Graph.Nodes["H2"]));
            Assert.Equal(0, Strikes(st));
            Assert.Equal(CampaignHold.HomeThreat, focus.Objectives[0].Hold);
            Assert.Contains(log, l => l == "US OFFENSIVE_HELD reason=home_threat node=H2");
        }

        [Fact]
        public void AnAnsweredAttack_HoldsNothing()
        {
            FactionTuning t = Tuning(guardCanReach: true);
            FactionState st; CampaignFocus focus;
            WorldModel w = World(t, CampaignCause.Predation, out st, out focus, h2Near: true);
            var log = new List<string>();

            new FleetManager().Tick(new[] { st }, w, t, log);

            Assert.Contains(log, l => l.Contains("GUARD_DISPATCH") && l.Contains("-> H2"));
            Assert.DoesNotContain(log, l => l.Contains("OFFENSIVE_HELD"));
            Assert.NotEqual(CampaignHold.HomeThreat, focus.Objectives[0].Hold);
        }

        [Fact]
        public void ARetaliation_IsNotHeld()
        {
            FactionTuning t = Tuning(guardCanReach: false);
            FactionState st; CampaignFocus focus;
            WorldModel w = World(t, CampaignCause.Retaliation, out st, out focus);

            new FleetManager().Tick(new[] { st }, w, t, new List<string>());

            Assert.Single(st.PendingFleets.Where(f => f.Kind == ActionKind.Retaliate));
        }

        [Fact]
        public void AHeldCampaignsClock_DoesNotRun()
        {
            FactionTuning t = Tuning(guardCanReach: false);
            FactionState st; CampaignFocus focus;
            WorldModel w = World(t, CampaignCause.Predation, out st, out focus);
            DateTime expires = focus.ExpiresAtUtc;
            var fm = new FleetManager();
            fm.Tick(new[] { st }, w, t, new List<string>());

            w.UtcNow = w.UtcNow.AddMinutes(5);
            Attack(w, t);
            fm.Tick(new[] { st }, w, t, new List<string>());

            Assert.Equal(expires.AddMinutes(5), focus.ExpiresAtUtc);
        }

        [Fact]
        public void TheHoldEnds_AtTheCap_AndTheOffenceGoesOn()
        {
            FactionTuning t = Tuning(guardCanReach: false);
            FactionState st; CampaignFocus focus;
            WorldModel w = World(t, CampaignCause.Predation, out st, out focus);
            var fm = new FleetManager();
            fm.Tick(new[] { st }, w, t, new List<string>());
            Assert.Equal(0, Strikes(st));

            w.UtcNow = w.UtcNow.Add(FleetManager.HomeThreatHoldCap).AddSeconds(1);
            Attack(w, t);
            var log = new List<string>();
            fm.Tick(new[] { st }, w, t, log);

            Assert.True(w.IsUnderPlayerAttack(w.Graph.Nodes["H2"]));
            Assert.Contains(log, l => l == "US OFFENSIVE_RESUMED reason=cap node=H2");
            Assert.Equal(1, Strikes(st));
        }

        [Fact]
        public void TheHoldEnds_WhenTheThreatClears()
        {
            FactionTuning t = Tuning(guardCanReach: false);
            FactionState st; CampaignFocus focus;
            WorldModel w = World(t, CampaignCause.Predation, out st, out focus);
            var fm = new FleetManager();
            fm.Tick(new[] { st }, w, t, new List<string>());

            w.Graph.Nodes["H2"].OwnerFactionTag = NeutralFaction.Tag;   // lost, so no longer an own node
            var log = new List<string>();
            fm.Tick(new[] { st }, w, t, log);

            Assert.Contains(log, l => l == "US OFFENSIVE_RESUMED reason=clear");
            Assert.Equal(1, Strikes(st));
        }
    }
}
