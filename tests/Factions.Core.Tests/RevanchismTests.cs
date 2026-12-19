using System;
using System.Collections.Generic;
using System.Linq;
using Factions.Core;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>FAC-695: an NPC weights its target choice towards stations a player took from it
    /// (<see cref="SpatialNode.RetakeBy"/>), less towards a pact partner's, and an unwinnable retake blocks
    /// nothing else (operator, 2026-12-17: <i>"weighted towards lost stations so there's a revanchism
    /// drive"</i>).</summary>
    public class RevanchismTests
    {
        private sealed class Cat : IPrefabCatalogue
        {
            public long CargoLiters(string prefabId) { return 0; }
            public IReadOnlyDictionary<string, long> GasTankLiters(string prefabId) { return new Dictionary<string, long>(); }
            public long Cost(string prefabId) { return 0; }
            public string FactionHint(string prefabId) { return "All"; }
            public IReadOnlyList<WeaponBand> WeaponBands(string prefabId)
            {
                return prefabId == "Raid" ? new[] { new WeaponBand { Dps = 500f, RangeM = 800 } } : new WeaponBand[0];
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

        /// <summary>Home, a rich body of three weak valuable nodes, and a lesser body of one: every target 100 km
        /// from home, so distance ranks nothing. Without revanchism the rich body wins every comparison.</summary>
        private static FakeWorld World(bool armed = false)
        {
            var w = new FakeWorld { Treasury = 500000 };
            var field = (ZeroField)w.Influence;
            field.OverrideSample = 1.0;
            field.OverridePressure = 1.0;
            field.OverrideRivals.Add("THEM");
            SpatialNode home = w.Graph.Add(new Vec3(0, 0, 0), 0.8, "H");
            home.OwnerFactionTag = "US";
            home.HoldStrength = 0.9;
            home.ShipStock["Raid"] = 1;
            var rich = new[] { new Vec3(100, 0, 0), new Vec3(0, 0, 100), new Vec3(-100, 0, 0) };
            for (int i = 0; i < rich.Length; i++)
            {
                SpatialNode n = w.Graph.Add(rich[i], 0.95, "RICH" + i);
                n.OwnerFactionTag = "THEM"; n.HoldStrength = 0.1; n.PlanetId = "PRICH"; n.Site = StationSite.Surface;
            }
            SpatialNode lesser = w.Graph.Add(new Vec3(0, 100, 0), 0.6, "LOST0");
            lesser.OwnerFactionTag = "THEM"; lesser.HoldStrength = 0.5; lesser.PlanetId = "PLOST"; lesser.Site = StationSite.Surface;
            if (armed)
            {
                w.PrefabCatalogue = new Cat();
            }
            return w;
        }

        private static Personality Raider()
        {
            var p = new Personality { Temperature = 0.01, Traits = new Traits { Aggression = 0.95 } };
            for (int i = 0; i < DriveVector.Count; i++) p.Weights[(Drive)i] = 1.0;
            p.Weights[Drive.Rivalry] = 3.0;
            return p;
        }

        private static FactionTuning Tuning(bool revanchism)
        {
            FactionTuning t = TestSupport.Tuning();
            t.RaidReachThreshold = 0;
            if (!revanchism) { t.RevanchismQualityBoost = 0; t.RevanchismPartnerQualityBoost = 0; }
            return t;
        }

        private static FactionState Us(double relation)
        {
            var s = new FactionState { Tag = "US", RngSeed = 1 };
            s.Relations["THEM"] = relation;
            s.PactWith.Add("ALLY");
            return s;
        }

        private static CampaignObjective RichObjective()
        {
            var objective = new CampaignObjective { Kind = CampaignObjectiveKind.Terrorise };
            NodeRegion.Body("PRICH", StationSite.Surface).ApplyTo(objective);
            return objective;
        }

        private static void Fortify(SpatialNode n)
        {
            n.StationWeapons = new List<WeaponBand> { new WeaponBand { Dps = 10000000, RangeM = 800 } };
        }

        [Fact]
        public void TheBoost_IsOursThenAPartnersThenNothing()
        {
            FactionTuning t = Tuning(true);
            FactionState us = Us(-0.9);
            var n = new SpatialNode { Id = "X" };
            Assert.Equal(0, Revanchism.QualityBoost(us, n, t));
            n.RetakeBy = "US";
            Assert.Equal(t.RevanchismQualityBoost, Revanchism.QualityBoost(us, n, t));
            n.RetakeBy = "ALLY";
            Assert.Equal(t.RevanchismPartnerQualityBoost, Revanchism.QualityBoost(us, n, t));
            Assert.True(t.RevanchismPartnerQualityBoost < t.RevanchismQualityBoost);
            n.RetakeBy = "OTHER";
            Assert.Equal(0, Revanchism.QualityBoost(us, n, t));
            n.RetakeBy = "US";
            Assert.Equal(0, Revanchism.QualityBoost(new FactionState { Tag = "US", IsPlayerFaction = true }, n, t));
        }

        // Inside a campaign: our lost station first, above a richer one; a partner's loss above an equal
        // node, and below a richer one, since its weight is the smaller.
        [Fact]
        public void TheCampaignRanking_PutsOurLostStationFirst_AndWeighsAPartnersLossLess()
        {
            FakeWorld w = World();
            w.Graph.Nodes["RICH0"].ResourceValue = 0.5;
            w.Graph.Nodes["RICH1"].ResourceValue = 0.5;
            w.Graph.Nodes["RICH2"].ResourceValue = 0.5;
            w.Graph.Nodes["RICH1"].RetakeBy = "ALLY";
            w.Graph.Nodes["RICH2"].RetakeBy = "US";

            CampaignObjective flat = RichObjective();
            FactionBrain.RankCampaignCandidates(TestSupport.KnowingAll(Us(-0.9), w), flat, false, w, Tuning(false));
            Assert.Equal(new[] { "RICH0", "RICH1", "RICH2" }, flat.Candidates.ToArray());

            CampaignObjective weighted = RichObjective();
            FactionBrain.RankCampaignCandidates(TestSupport.KnowingAll(Us(-0.9), w), weighted, false, w, Tuning(true));
            Assert.Equal(new[] { "RICH2", "RICH1", "RICH0" }, weighted.Candidates.ToArray());

            w.Graph.Nodes["RICH0"].ResourceValue = 0.95;
            CampaignObjective richer = RichObjective();
            FactionBrain.RankCampaignCandidates(TestSupport.KnowingAll(Us(-0.9), w), richer, false, w, Tuning(true));
            Assert.Equal(new[] { "RICH2", "RICH0", "RICH1" }, richer.Candidates.ToArray());
        }

        // The ordinary raid nomination: the lesser body holds the station we lost, and outranks the rich one.
        [Fact]
        public void TheRaidNomination_PrefersTheRegionHoldingOurLostStation()
        {
            Decision flat = new FactionBrain().Think(TestSupport.KnowingAll(Us(-0.9), World()), Raider(), World(), new SeededRandom(1), Tuning(false));
            Assert.True(CampaignNomination.Raid(flat, World(), "RICH0").Quality
                        > CampaignNomination.Raid(flat, World(), "LOST0").Quality);

            FakeWorld w = World();
            w.Graph.Nodes["LOST0"].RetakeBy = "US";
            Decision d = new FactionBrain().Think(TestSupport.KnowingAll(Us(-0.9), w), Raider(), w, new SeededRandom(1), Tuning(true));
            Assert.True(CampaignNomination.Raid(d, w, "LOST0").Quality > CampaignNomination.Raid(d, w, "RICH0").Quality);
        }

        [Fact]
        public void TheConquestNomination_PrefersTheRegionHoldingOurLostStation()
        {
            Decision flat = new FactionBrain().Think(TestSupport.KnowingAll(Us(-0.9), World()), Raider(), World(), new SeededRandom(1), Tuning(false));
            Assert.True(CampaignNomination.Conquest(flat, World(), "RICH0").Quality
                        > CampaignNomination.Conquest(flat, World(), "LOST0").Quality);

            FakeWorld w = World();
            w.Graph.Nodes["LOST0"].RetakeBy = "US";
            Decision d = new FactionBrain().Think(TestSupport.KnowingAll(Us(-0.9), w), Raider(), w, new SeededRandom(1), Tuning(true));
            Assert.True(CampaignNomination.Conquest(d, w, "LOST0").Quality > CampaignNomination.Conquest(d, w, "RICH0").Quality);
        }

        // The counter-strike: one answer, and it goes where we were robbed.
        [Fact]
        public void TheRetaliation_AnswersAtOurLostStation()
        {
            Func<FactionState> attacked = () =>
            {
                FactionState s = Us(0.0);
                FightLedger.Append(s, new FightRecord
                {
                    Utc = new FakeWorld().UtcNow.AddMinutes(-5), Kind = ActionKind.Raid, Attacking = false,
                    OpponentTag = "THEM", NodeId = "H",
                }, 32);
                return s;
            };
            FakeWorld wf = World();
            Decision flat = new FactionBrain().Think(TestSupport.KnowingAll(attacked(), wf), Raider(), wf, new SeededRandom(1), Tuning(false));
            Assert.NotNull(CampaignNomination.Retaliation(flat, wf, "RICH0"));

            FakeWorld w = World();
            w.Graph.Nodes["LOST0"].RetakeBy = "US";
            Decision d = new FactionBrain().Think(TestSupport.KnowingAll(attacked(), w), Raider(), w, new SeededRandom(1), Tuning(true));
            Assert.NotNull(CampaignNomination.Retaliation(d, w, "LOST0"));
            Assert.Null(CampaignNomination.Retaliation(d, w, "RICH0"));
        }

        // A weight, not a gate: a retake no squadron could pass is dropped like any fortress, and the
        // attack goes elsewhere.
        [Fact]
        public void AnUnwinnableRetake_BlocksNoOtherAttack()
        {
            FakeWorld w = World(armed: true);
            w.Graph.Nodes["LOST0"].RetakeBy = "US";
            Fortify(w.Graph.Nodes["LOST0"]);
            FactionState us = TestSupport.KnowingAll(Us(-0.9), w);
            TestSupport.KnowingDefence(us, w, w.Graph.Nodes["LOST0"], Tuning(true));
            Decision d = new FactionBrain().Think(us, Raider(), w, new SeededRandom(1), Tuning(true));
            Assert.Null(CampaignNomination.Raid(d, w, "LOST0"));
            Assert.Null(CampaignNomination.Conquest(d, w, "LOST0"));
            Assert.NotNull(CampaignNomination.Raid(d, w, "RICH0"));

            FakeWorld w2 = World(armed: true);
            w2.Graph.Nodes["RICH2"].RetakeBy = "US";
            Fortify(w2.Graph.Nodes["RICH2"]);
            CampaignObjective objective = RichObjective();
            FactionState us2 = TestSupport.KnowingAll(Us(-0.9), w2);
            TestSupport.KnowingDefence(us2, w2, w2.Graph.Nodes["RICH2"], Tuning(true));
            FactionBrain.RankCampaignCandidates(us2, objective, false, w2, Tuning(true));
            Assert.DoesNotContain("RICH2", objective.Candidates);
            Assert.Equal(2, objective.Candidates.Count);
        }
    }
}
