using System;
using System.Collections.Generic;
using System.Linq;
using Factions.Core;
using Newtonsoft.Json;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>World shocks, slice 2: the engine, dry. Tension, the gates, eligibility and targeting,
    /// leverage, the roll's determinism, dry purity and dry spending, projections, force, restart and
    /// the operator answers (docs/world-shocks.md, Balancing and testing).</summary>
    public class ShockEngineTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        private static readonly TimeSpan Tick = TimeSpan.FromMinutes(5);
        private static readonly string[] Tags = { "ALFA", "BRAV", "CHAR", "DELT" };

        // ---- the world ----

        /// <summary>
        /// ALFA is dominant (8 nodes, most of the money); BRAV is weak and borders ALFA; DELT borders BRAV
        /// and has open ore ground beside it; CHAR borders nobody and has no ore. Every owned node but
        /// CHAR's is ore ground. Hulls: ALFA 10, DELT 6, CHAR 2, BRAV 0 (median 4).
        /// </summary>
        private static WorldModel World(out List<FactionState> states, FactionTuning t)
        {
            WorldModel world = TestSupport.World(5);
            world.Tuning = t;
            world.UtcNow = T0;
            states = new List<FactionState>();
            int[] counts = { 8, 4, 4, 4 };
            long[] money = { 900000, 20000, 30000, 50000 };
            string[] pers = { "mercantile", "settler", "settler", "default" };
            int[] hulls = { 10, 0, 2, 6 };
            for (int f = 0; f < Tags.Length; f++)
            {
                for (int i = 0; i < counts[f]; i++)
                {
                    SpatialNode n = world.Graph.Add(new Vec3(f * 1000.0 + i * 10.0, 0, 0), 0.5, "N-" + Tags[f] + "-" + i);
                    n.OwnerFactionTag = Tags[f];
                    n.HoldStrength = 0.8;
                    if (Tags[f] != "CHAR") Ore(n);
                    if (i > 0) Link(world, "N-" + Tags[f] + "-" + (i - 1), n.Id);
                }
                if (hulls[f] > 0) world.Graph.Nodes["N-" + Tags[f] + "-0"].ShipStock["Hull"] = hulls[f];
                world.SetTreasury(Tags[f], money[f]);
                var st = new FactionState { Tag = Tags[f], PersonalityId = pers[f], RngSeed = 3 + f };
                foreach (string o in Tags) if (o != Tags[f]) st.Relations[o] = 0.1;
                states.Add(st);
            }
            Link(world, "N-ALFA-7", "N-BRAV-0");
            Link(world, "N-BRAV-3", "N-DELT-0");
            SpatialNode open = world.Graph.Add(new Vec3(5000, 0, 0), 0.5, "OPEN-0");
            Ore(open);
            open.Richness = 0.9;
            Link(world, "N-DELT-3", "OPEN-0");
            return world;
        }

        private static void Ore(SpatialNode n)
        {
            n.Deposit = new NodeDeposit();
            n.Deposit.Entries.Add(new DepositEntry("Iron", 6000, 6000));
            n.Deposit.PointsExamined = 200000;
            n.Richness = 0.5;
        }

        private static void Link(WorldModel world, string a, string b)
        {
            world.Graph.Nodes[a].Neighbors.Add(b);
            world.Graph.Nodes[b].Neighbors.Add(a);
        }

        private static FactionTuning Tuning(double warmupDays = 0)
        {
            FactionTuning t = TestSupport.Tuning();
            t.ShockWarmupDays = warmupDays;
            return t;
        }

        private static ShockEngine NewEngine(FactionTuning t, int seed = 4242)
        {
            var e = new ShockEngine();
            e.Load(null, t, seed);
            return e;
        }

        /// <summary>Steps every five minutes for <paramref name="hours"/>, every faction idling, and
        /// returns every line and notice the steps produced.</summary>
        private static List<string> Drive(ShockEngine e, WorldModel world, List<FactionState> states, FactionTuning t,
                                          double hours, List<ShockNotice> notices = null, Action<ShockEngine> afterStep = null)
        {
            var lines = new List<string>();
            var inputs = new ShockInputs();
            int ticks = (int)Math.Round(hours * 12);
            for (int i = 0; i < ticks; i++)
            {
                world.UtcNow = world.UtcNow + Tick;
                foreach (string tag in Tags) inputs.OnDecision(tag, ActionKind.Idle);
                IList<ShockNotice> n = e.Step(states, world, t, inputs);
                if (notices != null) notices.AddRange(n);
                lines.AddRange(e.LastLines);
                if (afterStep != null) afterStep(e);
            }
            return lines;
        }

        private static FactionState S(List<FactionState> states, string tag) { return states.First(s => s.Tag == tag); }

        // ---- tension ----

        [Fact]
        public void Tension_AccruesWithStillnessAndIsCapped()
        {
            FactionTuning still = Tuning(100), lively = Tuning(100);
            lively.ShockTriggerIndex = 1000;   // the same world read as far below the trigger
            List<FactionState> s1, s2;
            WorldModel w1 = World(out s1, still), w2 = World(out s2, lively);
            ShockEngine a = NewEngine(still), b = NewEngine(lively);
            Drive(a, w1, s1, still, 12);
            Drive(b, w2, s2, lively, 12);
            Assert.True(a.Tension > 3 * b.Tension, "still " + a.Tension + " lively " + b.Tension);
            double beatShare = StagnationIndex.BeatHours(still) / 168.0;
            Assert.True(b.Tension >= a.Beats * still.ShockBackgroundPerWeek * beatShare * 0.99, "the background rate is earned whatever S reads");
            Assert.True(a.Tension <= a.Beats * (ShockEngine.FullTensionPerWeek + still.ShockBackgroundPerWeek) * beatShare + 1e-9);

            Drive(a, w1, s1, still, 96);
            Assert.Equal(ShockEngine.TensionPerShock, a.Tension);
        }

        // ---- the gates ----

        [Fact]
        public void Gates_WarmupHoldsAndNothingFiresInsideIt()
        {
            FactionTuning t = Tuning(3);
            t.ShockBackgroundPerWeek = 2;   // full tension well inside the warm-up
            List<FactionState> states;
            WorldModel world = World(out states, t);
            ShockEngine e = NewEngine(t);
            List<string> lines = Drive(e, world, states, t, 70);
            double left;
            Assert.Equal("warmup", e.GateRefusal(world.UtcNow, t, out left));
            Assert.InRange(left, 1.9, 2.1);
            Assert.DoesNotContain(lines, l => l.StartsWith("SHOCK_", StringComparison.Ordinal));
            Assert.Empty(e.Active);
            Assert.Equal(ShockEngine.TensionPerShock, e.Tension);
        }

        [Fact]
        public void Gates_TurbulenceAboveTheLineFiresNothing()
        {
            FactionTuning t = Tuning();
            t.ShockTurbulenceLine = -1;   // every reading is above it
            List<FactionState> states;
            WorldModel world = World(out states, t);
            ShockEngine e = NewEngine(t);
            List<string> lines = Drive(e, world, states, t, 7 * 24);
            double left;
            Assert.Equal("turbulence", e.GateRefusal(world.UtcNow, t, out left));
            Assert.DoesNotContain(lines, l => l.StartsWith("SHOCK_", StringComparison.Ordinal));
            Assert.Empty(e.History);
        }

        [Fact]
        public void Gates_MaxActiveAndTheGapEachHold()
        {
            FactionTuning t = Tuning();
            t.ShockMaxActive = 1;
            List<FactionState> states;
            WorldModel world = World(out states, t);
            ShockEngine e = NewEngine(t);
            Drive(e, world, states, t, 1);
            ShockActiveDoc a;
            Assert.Null(e.Force(ShockKind.OreStrike, "BRAV", 0.5, 48, states, world, t, out a));
            double left;
            Assert.Equal("max_active", e.GateRefusal(world.UtcNow, t, out left));

            t.ShockMaxActive = 2;
            Assert.Equal("gap", e.GateRefusal(world.UtcNow, t, out left));
            Assert.InRange(left, t.ShockMinGapHours - 0.01, t.ShockMinGapHours + 0.01);
            world.UtcNow = world.UtcNow.AddHours(t.ShockMinGapHours - 0.5);
            Assert.Equal("gap", e.GateRefusal(world.UtcNow, t, out left));
            world.UtcNow = world.UtcNow.AddHours(1);
            Assert.Null(e.GateRefusal(world.UtcNow, t, out left));
        }

        [Fact]
        public void Gates_KindCooldownAndDomainHold()
        {
            FactionTuning t = Tuning();
            List<FactionState> states;
            WorldModel world = World(out states, t);
            ShockEngine e = NewEngine(t);
            var doc = new ShocksDoc
            {
                Version = 1, Mode = "dry", Seed = 7, StartedUtc = T0.AddDays(-30),
                History = new List<ShockHistoryDoc>
                {
                    new ShockHistoryDoc { Id = 1, Kind = ShockKind.OreStrike, Subjects = new[] { "BRAV" }, StartUtc = T0.AddDays(-2), EndUtc = T0.AddDays(-1), Reason = "expired", Dry = true },
                },
            };
            e.Load(doc, t, 7);
            double cd;
            Assert.Equal("cooldown", e.KindRefusal(ShockDefinitions.Get(ShockKind.OreStrike), T0, out cd));
            Assert.InRange(cd, 3 * 24 - 0.01, 3 * 24 + 0.01);
            Assert.Null(e.KindRefusal(ShockDefinitions.Get(ShockKind.OreBust), T0, out cd));
            Assert.Equal("faction_cooldown", e.TargetCooldown(ShockDefinitions.Get(ShockKind.TechBreakthrough), "BRAV", T0, t));
            Assert.Null(e.TargetCooldown(ShockDefinitions.Get(ShockKind.OreBust), "BRAV", T0, t));   // another axis

            t.ShockTurbulenceLine = -1;   // gates shut while the tallies fill
            Drive(e, world, states, t, 3);
            t.ShockTurbulenceLine = 0.6;
            ShockActiveDoc a;
            Assert.Null(e.Force(ShockKind.DiplomaticIncident, null, 0.5, 48, states, world, t, out a));
            Assert.Equal("active", e.KindRefusal(ShockDefinitions.Get(ShockKind.DiplomaticIncident), world.UtcNow, out cd));
            Assert.Equal("domain_active", e.KindRefusal(ShockDefinitions.Get(ShockKind.FleetWindfall), world.UtcNow, out cd));
            Assert.Null(e.KindRefusal(ShockDefinitions.Get(ShockKind.Anomaly), world.UtcNow, out cd));
        }

        // ---- the roll, dry spending, no notice ----

        [Fact]
        public void Roll_AStillWorldFiresDryShocksThatSpendTensionTakeSlotsAndProduceNoNotice()
        {
            FactionTuning t = Tuning();
            List<FactionState> states;
            WorldModel world = World(out states, t);
            ShockEngine e = NewEngine(t);
            var notices = new List<ShockNotice>();
            var spends = new List<string>();
            double before = 0;
            int maxActive = 0;
            Drive(e, world, states, t, 14 * 24, notices, eng =>
            {
                // A beat earns at most a few hundredths; a choice spends one whole shock's worth.
                if (eng.LastLines.Any(l => l.StartsWith("SHOCK_BREWING", StringComparison.Ordinal))
                    && eng.Tension > Math.Max(0.0, before + 0.05 - ShockEngine.TensionPerShock) + 1e-9)
                    spends.Add(before + ">" + eng.Tension);
                if (eng.LastLines.Any(l => l.StartsWith("SHOCK_BREWING", StringComparison.Ordinal))) spends.Add("ok");
                before = eng.Tension;
                maxActive = Math.Max(maxActive, eng.Active.Count);
            });
            int fired = e.History.Count + e.Active.Count(a => a.Phase != ShockPhase.Brewing);
            Assert.True(fired >= 2, "only " + fired + " shocks fired in two still weeks");
            Assert.Empty(notices);
            Assert.All(e.History, h => Assert.True(h.Dry));
            Assert.All(e.Active, a => Assert.True(a.Dry));
            Assert.NotEmpty(spends);
            Assert.All(spends, x => Assert.Equal("ok", x));
            Assert.InRange(maxActive, 1, t.ShockMaxActive);
            var onsets = e.History.Select(h => h.StartUtc).OrderBy(x => x).ToList();
            for (int i = 1; i < onsets.Count; i++)
                Assert.True((onsets[i] - onsets[i - 1]).TotalHours >= t.ShockMinGapHours - 1e-6);
            Assert.True(e.Modifiers.IsIdentity);
            Assert.Equal(0, e.Modifiers.Count);
        }

        [Fact]
        public void Determinism_OneSeedAndStateGiveOneSchedule()
        {
            FactionTuning t = Tuning();
            List<string> a = Schedule(t, 4242), b = Schedule(t, 4242), c = Schedule(t, 99);
            Assert.Contains(a, l => l.StartsWith("SHOCK_WOULD_FIRE", StringComparison.Ordinal));
            Assert.Equal(a, b);
            Assert.NotEqual(a, c);
        }

        private static List<string> Schedule(FactionTuning t, int seed)
        {
            List<FactionState> states;
            WorldModel world = World(out states, t);
            ShockEngine e = NewEngine(t, seed);
            return Drive(e, world, states, t, 14 * 24).Where(l => l.StartsWith("SHOCK_", StringComparison.Ordinal)).ToList();
        }

        // ---- dry purity ----

        [Fact]
        public void DryPurity_AScenarioWithDryShocksFiringEndsIdenticalToOneWithoutTheEngine()
        {
            var lines = new List<string>();
            Action<int, ShockEngine, WorldModel, List<FactionState>> onTick = (tick, engine, world, states) =>
            {
                if (tick == 1)
                {
                    world.Tuning.ShockWarmupDays = 0;
                    world.Tuning.ShockMinGapHours = 1;
                }
                if (engine == null) return;
                if (tick == 6)
                {
                    ShockActiveDoc a;
                    Assert.Null(engine.Force(ShockKind.IdeologicalMovement, "CHAR", 1.0, 6, states, world, world.Tuning, out a));
                    lines.AddRange(engine.LastLines);
                    Assert.Empty(engine.LastNotices);
                }
                if (tick > 6 && tick < 60)
                {
                    foreach (ShockActiveDoc a in engine.Active)
                        if (a.Projection != null && a.Projection.Modifiers != null)
                            foreach (ShockProjectedModifierDoc m in a.Projection.Modifiers)
                                Assert.Equal(ShockChannels.Identity(m.Channel), world.Modifiers.Factor(m.Channel, m.Scope.ToScope()));
                    Assert.True(world.Modifiers.IsIdentity);
                }
            };
            string without = ShockPurityHarness.Run(null, 288, 7, onTick);
            FactionTuning t = TestSupport.Tuning();
            ShockEngine e = NewEngine(t);
            string with = ShockPurityHarness.Run(e, 288, 7, (tick, engine, world, states) =>
            {
                onTick(tick, engine, world, states);
                lines.AddRange(engine.LastLines);
            });
            Assert.Contains(lines, l => l.StartsWith("SHOCK_WOULD_FIRE id=1 kind=IdeologicalMovement subjects=CHAR", StringComparison.Ordinal));
            Assert.Contains(lines, l => l.StartsWith("SHOCK_PROJECTED id=1", StringComparison.Ordinal));
            Assert.Contains(e.History, h => h.Id == 1 && h.Dry);
            Assert.Equal(without, with);
        }

        // ---- eligibility ----

        [Fact]
        public void Eligibility_EachKindRefusesWithoutItsPrecondition()
        {
            FactionTuning t = Tuning();
            List<FactionState> states;
            WorldModel world = World(out states, t);
            ShockEngine e = NewEngine(t);
            Drive(e, world, states, t, 3);   // decision tallies for the stagnant role

            // Ore strike: the bottom half by wealth, with ore ground.
            Assert.Null(e.TargetRefusal(ShockKind.OreStrike, "BRAV", states, world, t));
            Assert.StartsWith("precondition", e.TargetRefusal(ShockKind.OreStrike, "CHAR", states, world, t));   // no ore
            // Ore bust: the dominant, with ore.
            Assert.Null(e.TargetRefusal(ShockKind.OreBust, "ALFA", states, world, t));
            Assert.StartsWith("precondition", e.TargetRefusal(ShockKind.OreBust, "BRAV", states, world, t));
            // Movement: a share past the hoard floor.
            Assert.Null(e.TargetRefusal(ShockKind.IdeologicalMovement, "ALFA", states, world, t));
            world.SetTreasury("ALFA", 10000);
            Assert.StartsWith("precondition", e.TargetRefusal(ShockKind.IdeologicalMovement, "ALFA", states, world, t));
            world.SetTreasury("ALFA", 900000);
            // Incident: a bordering faction not yet hostile; rapprochement: one that is.
            Assert.Null(e.TargetRefusal(ShockKind.DiplomaticIncident, "BRAV", states, world, t));
            Assert.StartsWith("precondition", e.TargetRefusal(ShockKind.Rapprochement, "BRAV", states, world, t));
            S(states, "BRAV").Relations["DELT"] = -0.8;
            Assert.Null(e.TargetRefusal(ShockKind.Rapprochement, "BRAV", states, world, t));
            // Realignment: two bordering factions.
            Assert.Null(e.TargetRefusal(ShockKind.AllianceRealignment, "BRAV", states, world, t));
            Assert.StartsWith("precondition", e.TargetRefusal(ShockKind.AllianceRealignment, "DELT", states, world, t));
            // Anomaly: open ore ground beside.
            Assert.Null(e.TargetRefusal(ShockKind.Anomaly, "DELT", states, world, t));
            Assert.StartsWith("precondition", e.TargetRefusal(ShockKind.Anomaly, "BRAV", states, world, t));
            // Fleet windfall: below the roster median.
            Assert.Null(e.TargetRefusal(ShockKind.FleetWindfall, "BRAV", states, world, t));
            Assert.Null(e.TargetRefusal(ShockKind.FleetWindfall, "CHAR", states, world, t));
            Assert.StartsWith("precondition", e.TargetRefusal(ShockKind.FleetWindfall, "DELT", states, world, t));   // 6 hulls, median 4
        }

        [Fact]
        public void Preconditions_AFleetWindfallNeverGoesToAResurgentFaction()
        {
            FactionTuning t = Tuning();
            List<FactionState> states;
            WorldModel world = World(out states, t);
            ShockEngine e = NewEngine(t);
            Assert.Null(e.TargetRefusal(ShockKind.FleetWindfall, "BRAV", states, world, t));
            t.ResurgentTags = new[] { "BRAV" };
            Assert.StartsWith("precondition", e.TargetRefusal(ShockKind.FleetWindfall, "BRAV", states, world, t));
        }

        // ---- targeting exclusions ----

        [Theory]
        [InlineData(ShockKind.IdeologicalMovement)]
        [InlineData(ShockKind.OreBust)]
        public void Exclusions_NeverAHarmfulTarget(ShockKind kind)
        {
            FactionTuning t = Tuning();
            Assert.Equal("player", Refusal(kind, t, (w, s) => S(s, "ALFA").IsPlayerFaction = true));
            Assert.Equal("dormant", Refusal(kind, t, (w, s) => S(s, "ALFA").DormantUntilUtc = w.UtcNow.AddDays(3)));
            Assert.Equal("at_floor", Refusal(kind, t, (w, s) => w.SetTreasury("ALFA", 0)));
            Assert.Equal("min_nodes", Refusal(kind, t, (w, s) =>
            {
                foreach (SpatialNode n in w.Graph.OwnedBy("ALFA").OrderBy(n => n.Id, StringComparer.Ordinal).Skip(3).ToList()) n.OwnerFactionTag = null;
            }));
            string implacable = Refusal(kind, t, (w, s) => S(s, "ALFA").PersonalityId = "factorum");
            if (ShockDefinitions.Get(kind).Domain == ShockDomain.Political) Assert.Equal("implacable", implacable);
            else Assert.Null(implacable);
            Assert.Null(Refusal(kind, t, (w, s) => { }));
        }

        [Fact]
        public void Exclusions_AWindfallNeverEmpowersAPlayerAnImplacableOrADormantFaction()
        {
            FactionTuning t = Tuning();
            foreach (ShockKind kind in new[] { ShockKind.FleetWindfall, ShockKind.OreStrike })
            {
                Assert.Null(Refusal(kind, t, (w, s) => { }, "BRAV"));
                // An ore windfall may go to a player faction (open question 11); granted ships never do.
                string player = Refusal(kind, t, (w, s) => S(s, "BRAV").IsPlayerFaction = true, "BRAV");
                if (ShockDefinitions.Get(kind).IsOreWindfall) Assert.Null(player);
                else Assert.Equal("player", player);
                Assert.Equal("implacable", Refusal(kind, t, (w, s) => S(s, "BRAV").PersonalityId = "factorum", "BRAV"));
                Assert.Equal("dormant", Refusal(kind, t, (w, s) => S(s, "BRAV").DormantUntilUtc = w.UtcNow.AddDays(3), "BRAV"));
            }
        }

        [Fact]
        public void Exclusions_AnExcludedFactionIsNeverACandidateAndForceRefusesIt()
        {
            FactionTuning t = Tuning();
            List<FactionState> states;
            WorldModel world = World(out states, t);
            S(states, "ALFA").IsPlayerFaction = true;
            ShockEngine e = NewEngine(t);
            Drive(e, world, states, t, 3);
            ShockEvaluation ev = e.Evaluate(states, world, t);
            Assert.All(ev.Kinds, ke => Assert.DoesNotContain(ke.Candidates, c => c.Target == "ALFA"));
            ShockActiveDoc a;
            Assert.Contains("player", e.Force(ShockKind.OreBust, "ALFA", null, null, states, world, t, out a));
            Assert.Null(a);
            Assert.Contains("no faction", e.Force(ShockKind.OreBust, "ZZZZ", null, null, states, world, t, out a));
        }

        private static string Refusal(ShockKind kind, FactionTuning t, Action<WorldModel, List<FactionState>> edit, string tag = "ALFA")
        {
            List<FactionState> states;
            WorldModel world = World(out states, t);
            ShockEngine e = NewEngine(t);
            Drive(e, world, states, t, 1);
            edit(world, states);
            return e.TargetRefusal(kind, tag, states, world, t);
        }

        // ---- leverage ----

        [Fact]
        public void Leverage_WithBordersFrozenAndMarketsMovingABorderShockOutscoresAMarketOne()
        {
            var r = new StagnationReading();
            r.Stillness[(int)StagnationIndicator.BorderChurn] = 1.0;
            r.Stillness[(int)StagnationIndicator.Concentration] = 0.0;
            r.Stillness[(int)StagnationIndicator.Mobility] = 0.0;
            r.Stillness[(int)StagnationIndicator.Standing] = 0.5;
            r.Stillness[(int)StagnationIndicator.Entropy] = 0.5;
            double border = ShockEngine.Leverage(ShockDefinitions.Get(ShockKind.FleetWindfall), r, 1.0);
            double market = ShockEngine.Leverage(ShockDefinitions.Get(ShockKind.OreStrike), r, 1.0);
            Assert.True(border > 2 * market, "border " + border + " market " + market);

            // The other way round, the market shock wins.
            r.Stillness[(int)StagnationIndicator.BorderChurn] = 0.0;
            r.Stillness[(int)StagnationIndicator.Concentration] = 1.0;
            r.Stillness[(int)StagnationIndicator.Mobility] = 1.0;
            Assert.True(ShockEngine.Leverage(ShockDefinitions.Get(ShockKind.OreStrike), r, 1.0)
                        > ShockEngine.Leverage(ShockDefinitions.Get(ShockKind.FleetWindfall), r, 1.0));
            // Leverage scales with fit; no reading reads a neutral 0.5.
            Assert.Equal(0.5 * 0.4, ShockEngine.Leverage(ShockDefinitions.Get(ShockKind.OreStrike), null, 0.4), 9);
        }

        [Fact]
        public void Leverage_TheWeakNeighbourOfTheDominantIsTheLikeliestFleetRecipient()
        {
            FactionTuning t = Tuning();
            List<FactionState> states;
            WorldModel world = World(out states, t);
            ShockEngine e = NewEngine(t);
            Drive(e, world, states, t, 3);
            ShockKindEvaluation fleet = e.Evaluate(states, world, t).Kinds.First(k => k.Definition.Kind == ShockKind.FleetWindfall);
            Assert.NotNull(fleet.Best);
            Assert.Equal("BRAV", fleet.Best.Target);
            Assert.All(fleet.Candidates.Where(c => c.Target != "BRAV"), c => Assert.True(c.Leverage < fleet.Best.Leverage));
        }

        [Fact]
        public void Leverage_ABeatenDownPirateOutscoresAFullStrengthOne()
        {
            FactionTuning t = Tuning();
            t.ResurgenceFullStrengthNodes = 10;
            List<FactionState> states;
            WorldModel world = World(out states, t);
            S(states, "BRAV").PersonalityId = "raider";   // 4 nodes
            S(states, "ALFA").PersonalityId = "raider";   // 8 nodes
            ShockFacts f = ShockFacts.Build(states, world, t, null);
            Assert.True(f.Fit(ShockRole.Pirates, "BRAV") > f.Fit(ShockRole.Pirates, "ALFA"));
            Assert.Equal(0, f.Fit(ShockRole.Pirates, "CHAR"));   // neither resurgent nor a hunter
        }

        // ---- projections ----

        [Fact]
        public void Projection_FleetWindfallStaysUnderTheMedianAndTheCapAndNamesTheRank()
        {
            FactionTuning t = Tuning();
            List<FactionState> states;
            WorldModel world = World(out states, t);
            ShockEngine e = NewEngine(t);
            ShockActiveDoc a;
            Assert.Null(e.Force(ShockKind.FleetWindfall, "BRAV", 1.0, null, states, world, t, out a));
            ShockProjectionDoc p = a.Projection;
            Assert.Equal(4, p.Hulls);                 // the median, 4, less the 0 held; under the cap of 8
            Assert.Equal(3, p.Rank);                  // behind ALFA 10 and DELT 6
            Assert.Equal("N-BRAV-0", p.Node);
            Assert.Equal(0, world.Graph.Nodes["N-BRAV-0"].ShipStock.Values.Sum());   // dry: nothing granted
            Assert.True(a.Dry);

            t.ShockFleetGrantMaxHulls = 2;
            ShockEngine e2 = NewEngine(t);
            Assert.Null(e2.Force(ShockKind.FleetWindfall, "BRAV", 1.0, null, states, world, t, out a));
            Assert.Equal(2, a.Projection.Hulls);
        }

        [Fact]
        public void Projection_OreAndStandingShocksStateTheirFirstOrderSize()
        {
            FactionTuning t = Tuning();
            List<FactionState> states;
            WorldModel world = World(out states, t);
            ShockEngine e = NewEngine(t);
            ShockActiveDoc a;
            Assert.Null(e.Force(ShockKind.OreStrike, "BRAV", 0.0, null, states, world, t, out a));
            Assert.Equal(4, a.Projection.Nodes);
            Assert.True(a.Projection.OrePerHour > 0);
            Assert.Equal(1.5, a.Projection.Modifiers.Single().Peak, 6);
            Assert.Contains(e.LastLines, l => l.StartsWith("SHOCK_PROJECTED id=" + a.Id + " kind=OreStrike modifiers=OreYield:faction:BRAV@1.500 nodes=4 ore_per_h=", StringComparison.Ordinal));

            ShockEngine e2 = NewEngine(t);
            S(states, "BRAV").Relations["ALFA"] = -0.2;   // 0.1 above the line; a full incident takes both under
            S(states, "ALFA").Relations["BRAV"] = -0.2;
            Assert.Null(e2.Force(ShockKind.DiplomaticIncident, "BRAV", 1.0, null, states, world, t, out a));
            Assert.Equal(new[] { "BRAV", "ALFA" }, a.Subjects);
            Assert.All(a.Projection.Modifiers, m => Assert.Equal(-0.35, m.Peak, 6));
            Assert.Equal(2, a.Projection.Crossings);
        }

        // ---- force, history, restart ----

        [Fact]
        public void Force_InDryModeMakesADryShockThatEndsIntoHistoryWithItsLines()
        {
            FactionTuning t = Tuning();
            List<FactionState> states;
            WorldModel world = World(out states, t);
            ShockEngine e = NewEngine(t);
            var doc = e.ToDoc();
            doc.Tension = 1.0;
            e.Load(doc, t, 4242);
            ShockActiveDoc a;
            Assert.Null(e.Force(ShockKind.Anomaly, "DELT", 0.5, 10, states, world, t, out a));
            Assert.Equal(0.0, e.Tension);
            Assert.Empty(e.LastNotices);
            Assert.Contains(e.LastLines, l => l.StartsWith("SHOCK_WOULD_FIRE id=1 kind=Anomaly subjects=DELT scope=node:OPEN-0 magnitude=0.500 hours=10.0 cause=forced,node=OPEN-0", StringComparison.Ordinal));
            Assert.Equal(10.0, (a.EndUtc - a.OnsetUtc).TotalHours, 6);
            List<string> lines = Drive(e, world, states, t, 11);
            Assert.Contains(lines, l => l == "SHOCK_WOULD_END id=1 kind=Anomaly reason=expired hours=10.0 breaker=-");
            ShockHistoryDoc h = e.History.Single();
            Assert.True(h.Dry);
            Assert.Equal("expired", h.Reason);
            Assert.Equal(1, h.Projection.Nodes);
            Assert.Empty(e.Active);
        }

        [Fact]
        public void Breaker_AHarmfulShockIsCutWhenItsTargetReachesTheFloor()
        {
            FactionTuning t = Tuning();
            List<FactionState> states;
            WorldModel world = World(out states, t);
            ShockEngine e = NewEngine(t);
            ShockActiveDoc a;
            Assert.Null(e.Force(ShockKind.OreBust, "ALFA", 0.5, 48, states, world, t, out a));
            Drive(e, world, states, t, 12);
            world.SetTreasury("ALFA", 0);
            List<string> lines = Drive(e, world, states, t, 30);
            Assert.Contains(lines, l => l.StartsWith("SHOCK_WOULD_END id=1 kind=OreBust reason=breaker", StringComparison.Ordinal) && l.EndsWith("breaker=floor", StringComparison.Ordinal));
            ShockHistoryDoc h = e.History.Single(x => x.Id == 1);
            Assert.True((h.EndUtc - h.StartUtc).TotalHours < 40, (h.EndUtc - h.StartUtc).TotalHours + " h");
        }

        [Fact]
        public void Restart_ADryShockContinuesFromTheClockAndEndsOnce()
        {
            FactionTuning t = Tuning();
            List<FactionState> states;
            WorldModel world = World(out states, t);
            ShockEngine e = NewEngine(t);
            ShockActiveDoc a;
            Assert.Null(e.Force(ShockKind.OreStrike, "BRAV", 0.3, 60, states, world, t, out a));
            DateTime end = a.EndUtc;
            Drive(e, world, states, t, 8);
            var settings = new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore };
            ShocksDoc doc = JsonConvert.DeserializeObject<ShocksDoc>(JsonConvert.SerializeObject(e.ToDoc(), settings));
            var back = new ShockEngine();
            back.Load(doc, t, 1);
            Assert.Single(back.Active);
            Assert.Equal(end, back.Active[0].EndUtc);
            Assert.Equal(ShockPhase.Plateau, back.Active[0].Phase);
            List<string> lines = Drive(back, world, states, t, 60);
            Assert.Single(lines.Where(l => l.StartsWith("SHOCK_WOULD_END id=1", StringComparison.Ordinal)));
            Assert.Equal(end, back.History.Single(h => h.Id == 1).EndUtc);
            Assert.True(back.History.Single(h => h.Id == 1).Dry);
        }

        // ---- the answers ----

        [Fact]
        public void Reports_WhyHistoryAndReviewStateWhatTheDesignAsks()
        {
            FactionTuning t = Tuning();
            List<FactionState> states;
            WorldModel world = World(out states, t);
            ShockEngine e = NewEngine(t);
            Drive(e, world, states, t, 3);
            ShockActiveDoc a;
            Assert.Null(e.Force(ShockKind.OreStrike, "BRAV", 0.5, 6, states, world, t, out a));
            Drive(e, world, states, t, 7);

            string why = ShockReport.Why(e, e.Evaluate(states, world, t), t);
            Assert.StartsWith("shocks why: mode=dry gate=", why);
            foreach (ShockDefinition d in ShockDefinitions.All()) Assert.Contains("\n  " + d.Kind + " [", why);
            Assert.Contains("refused=cooldown cooldown_left=", why);
            Assert.Contains("FleetWindfall [political windfall challenger grants] ", why);

            string history = ShockReport.History(e, world.UtcNow, 5);
            Assert.Contains("#1 OreStrike BRAV dry", history);
            Assert.Contains("projected: modifiers=OreYield:faction:BRAV@", history);

            string review = ShockReport.Review(e, states, world.UtcNow, t);
            foreach (string part in new[] { "window: recorded for", "% continuous", "index: p10=", "p50=", "p90=", "above_trigger=",
                                            "shocks: 1 (1 dry)", "/week over", "OreStrike: 1", "targets: harmful_on_player=0", "BRAV=hit:0/empowered:1",
                                            "largest projected: OreYield=", "(band 0.25..3)", "breakers: 0 cut short", "steps since boot:", "failures=0" })
                Assert.Contains(part, review);
        }

        [Fact]
        public void Definitions_EveryRowOfThisSliceIsCompleteAndInsideItsBands()
        {
            var expected = new[]
            {
                ShockKind.OreStrike, ShockKind.OreBust, ShockKind.TechBreakthrough, ShockKind.CashWindfall, ShockKind.DiplomaticIncident, ShockKind.Rapprochement,
                ShockKind.IdeologicalMovement, ShockKind.AllianceRealignment, ShockKind.FleetWindfall, ShockKind.AllianceInTheLap, ShockKind.Anomaly,
            };
            ShockKind[] all = ShockDefinitions.All().Select(d => d.Kind).ToArray();
            foreach (ShockKind k in expected) Assert.Contains(k, all);
            Assert.Equal(all.OrderBy(k => (byte)k).ToArray(), all);
            foreach (ShockDefinition d in ShockDefinitions.All())
            {
                Assert.NotNull(d.Precondition);
                Assert.True(d.RatePerWeek > 0 && d.CooldownDays > 0, d.Kind + " has no rate or cooldown");
                Assert.True(d.Affinity.Sum() > 0, d.Kind + " has no affinity");
                Assert.True(d.Envelope.PlateauMaxHours >= d.Envelope.PlateauMinHours);
                Assert.True(d.LeadMaxHours >= d.LeadMinHours);
                if (d.GrantsHulls) Assert.Equal(ShockEffectClass.Grants, d.EffectClass);
                if (d.EffectClass == ShockEffectClass.Grants || d.EffectClass == ShockEffectClass.Acts) Assert.Empty(d.Modifiers);
                else
                {
                    Assert.NotNull(d.Planner);
                    Assert.NotEmpty(d.Modifiers);
                    foreach (ShockModifierSpec m in d.Modifiers)
                    {
                        Assert.Equal(ShockChannels.Clamp(m.Channel, m.PeakMin), m.PeakMin);
                        Assert.Equal(ShockChannels.Clamp(m.Channel, m.PeakMax), m.PeakMax);
                    }
                }
                if (d.Axis == ShockAxis.Windfall) Assert.NotEqual(ShockRole.Dominant, d.Role);
            }
        }
    }
}
