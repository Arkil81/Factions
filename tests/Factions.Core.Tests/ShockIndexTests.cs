using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Factions.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>World shocks, slice 1: the stagnation index, its persistence, identity modifiers and dry
    /// purity (docs/world-shocks.md, Balancing and testing).</summary>
    public class ShockIndexTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        private static readonly TimeSpan Tick = TimeSpan.FromMinutes(5);
        private static readonly string[] Tags = { "ALFA", "BRAV", "CHAR", "DELT" };

        // ---- helpers ----

        private static WorldModel World(out List<FactionState> states, params long[] treasuries)
        {
            WorldModel world = TestSupport.World(3);
            world.UtcNow = T0;
            states = new List<FactionState>();
            for (int f = 0; f < Tags.Length; f++)
            {
                for (int i = 0; i < 4; i++)
                {
                    SpatialNode n = world.Graph.Add(new Vec3(f * 100.0 + i * 10.0, 0, 0), 0.5, "N-" + Tags[f] + "-" + i);
                    n.OwnerFactionTag = Tags[f];
                    n.HoldStrength = 0.8;
                }
                world.SetTreasury(Tags[f], treasuries[f]);
                var st = new FactionState { Tag = Tags[f], PersonalityId = "default", RngSeed = 5 + f };
                for (int g = 0; g < Tags.Length; g++)
                    if (g != f) st.Relations[Tags[g]] = -0.2 + 0.1 * g;
                states.Add(st);
            }
            return world;
        }

        /// <summary>Steps <paramref name="engine"/> every five minutes for <paramref name="hours"/>,
        /// calling <paramref name="each"/> before each step with the elapsed time.</summary>
        private static void Drive(ShockEngine engine, WorldModel world, List<FactionState> states, FactionTuning t,
                                  double hours, Action<TimeSpan, ShockInputs> each)
        {
            var inputs = new ShockInputs();
            DateTime start = world.UtcNow;
            int ticks = (int)(hours * 12);
            for (int i = 1; i <= ticks; i++)
            {
                world.UtcNow = start + TimeSpan.FromTicks(Tick.Ticks * i);
                if (each != null) each(world.UtcNow - T0, inputs);
                engine.Step(states, world, t, inputs);
            }
        }

        private static ShockEngine NewEngine(FactionTuning t, int seed = 99)
        {
            var e = new ShockEngine();
            e.Load(null, t, seed);
            return e;
        }

        // ---- the index ----

        [Fact]
        public void Index_AFrozenWorldReadsNearOne()
        {
            List<FactionState> states;
            WorldModel world = World(out states, 900000, 50000, 30000, 20000);
            FactionTuning t = TestSupport.Tuning();
            ShockEngine e = NewEngine(t);
            Drive(e, world, states, t, 96, (at, inputs) =>
            {
                foreach (string tag in Tags) inputs.OnDecision(tag, ActionKind.Idle);
            });

            StagnationReading r = e.Latest;
            Assert.NotNull(r);
            Assert.Equal(1.0, r.Get(StagnationIndicator.BorderChurn).Value, 6);
            Assert.Equal(1.0, r.Get(StagnationIndicator.Concentration).Value, 6);
            Assert.Equal(1.0, r.Get(StagnationIndicator.Mobility).Value, 6);
            Assert.Equal(1.0, r.Get(StagnationIndicator.Standing).Value, 6);
            Assert.Equal(1.0, r.Get(StagnationIndicator.Entropy).Value, 6);
            Assert.Null(r.Get(StagnationIndicator.BankDwell));          // no income pass ran
            Assert.Null(r.Get(StagnationIndicator.PriceVolatility));
            Assert.Equal(5, r.Available);
            Assert.True(r.S > 0.98, "S=" + r.S);
            Assert.Equal(0.0, r.T, 6);
            Assert.Equal(StagnationIndex.SampleCap(t), r.Samples);
        }

        [Fact]
        public void Index_AChurningWorldReadsNearZero()
        {
            List<FactionState> states;
            WorldModel world = World(out states, 100000, 250000, 250000, 400000);
            FactionTuning t = TestSupport.Tuning();
            ShockEngine e = NewEngine(t);
            ActionKind[] varied = { ActionKind.Expand, ActionKind.Claim, ActionKind.Reinforce, ActionKind.Guard,
                                    ActionKind.Raid, ActionKind.Trade, ActionKind.Develop, ActionKind.Patrol };
            int lastFlip = -1;
            Drive(e, world, states, t, 96, (at, inputs) =>
            {
                // Money drifts from DELT to ALFA over the run.
                double f = Math.Min(1.0, at.TotalHours / 96.0);
                world.SetTreasury("ALFA", (long)(100000 + 300000 * f));
                world.SetTreasury("DELT", (long)(400000 - 300000 * f));
                // A node changes hands every six hours.
                int flip = (int)(at.TotalHours / 6.0);
                if (flip != lastFlip)
                {
                    lastFlip = flip;
                    SpatialNode n = world.Graph.Nodes["N-" + Tags[flip % 4] + "-" + (flip / 4 % 4)];
                    n.OwnerFactionTag = Tags[(flip + 1) % 4];
                }
                // Standings swing every beat.
                double swing = ((int)(at.TotalMinutes / 30.0)) % 2 == 0 ? 0.3 : -0.3;
                foreach (FactionState st in states)
                    foreach (string other in Tags) if (other != st.Tag) st.Relations[other] = swing;
                // Every brain does something different each time.
                foreach (string tag in Tags) foreach (ActionKind k in varied) inputs.OnDecision(tag, k);
            });

            StagnationReading r = e.Latest;
            Assert.Equal(0.0, r.Get(StagnationIndicator.BorderChurn).Value, 6);
            Assert.Equal(0.0, r.Get(StagnationIndicator.Mobility).Value, 6);
            Assert.Equal(0.0, r.Get(StagnationIndicator.Standing).Value, 6);
            Assert.Equal(0.0, r.Get(StagnationIndicator.Entropy).Value, 6);
            Assert.True(r.Get(StagnationIndicator.Concentration).Value < 0.25);
            Assert.True(r.S < 0.1, "S=" + r.S);
            Assert.True(r.T > t.ShockTurbulenceLine, "T=" + r.T);
        }

        /// <summary>Border churn counts ground one faction lost to another, not ground nobody held.</summary>
        [Fact]
        public void Index_OnlyATakeoverIsBorderChurn()
        {
            FactionTuning t = TestSupport.Tuning();
            List<FactionState> states;
            WorldModel world = World(out states, 1000, 1000, 1000, 1000);
            SpatialNode empty = world.Graph.Add(new Vec3(9000, 0, 0), 0.5, "N-EMPTY");
            SpatialNode derelict = world.Graph.Add(new Vec3(9010, 0, 0), 0.5, "N-DERELICT");
            derelict.OwnerFactionTag = NeutralFaction.Tag;
            ShockEngine e = NewEngine(t);
            Drive(e, world, states, t, 1, null);

            empty.OwnerFactionTag = Tags[0];                                            // claimed
            derelict.OwnerFactionTag = Tags[1];                                         // salvaged
            world.Graph.Add(new Vec3(9020, 0, 0), 0.5, "N-NEW").OwnerFactionTag = Tags[2];   // founded
            world.Graph.Nodes["N-" + Tags[3] + "-0"].OwnerFactionTag = NeutralFaction.Tag;   // abandoned
            Drive(e, world, states, t, 1, null);
            Assert.Equal(0, e.Latest.ChangesInWindow);

            world.Graph.Nodes["N-" + Tags[3] + "-1"].OwnerFactionTag = Tags[0];         // taken
            Drive(e, world, states, t, 1, null);
            Assert.Equal(1, e.Latest.ChangesInWindow);
        }

        [Fact]
        public void Index_AMissingIndicatorRenormalisesTheWeights()
        {
            var stillness = new double?[StagnationIndicators.Count];
            stillness[(int)StagnationIndicator.BorderChurn] = 1.0;
            stillness[(int)StagnationIndicator.Mobility] = 0.0;
            int used;
            double s = StagnationIndex.Combine(stillness, out used);
            double wc = StagnationIndicators.Weight(StagnationIndicator.BorderChurn);
            double wm = StagnationIndicators.Weight(StagnationIndicator.Mobility);
            Assert.Equal(2, used);
            Assert.Equal(wc / (wc + wm), s, 12);

            // Every indicator at one value reads that value, whichever are missing.
            for (int missing = 0; missing < StagnationIndicators.Count; missing++)
            {
                var v = new double?[StagnationIndicators.Count];
                for (int i = 0; i < v.Length; i++) v[i] = i == missing ? (double?)null : 0.7;
                Assert.Equal(0.7, StagnationIndex.Combine(v, out used), 12);
                Assert.Equal(StagnationIndicators.Count - 1, used);
            }

            Assert.True(double.IsNaN(StagnationIndex.Combine(new double?[StagnationIndicators.Count], out used)));
            Assert.Equal(0, used);
        }

        [Fact]
        public void Turbulence_AnyOneTurbulentPartDrivesItUp()
        {
            Assert.Equal(0.0, StagnationIndex.Turbulence(0, 0, 0), 12);
            Assert.Equal(1.0, StagnationIndex.Turbulence(1, 0, 0), 12);
            Assert.Equal(0.75, StagnationIndex.Turbulence(0.5, 0.5, 0), 12);
        }

        [Fact]
        public void BankDwell_RisesWhileTheBankHoldsAndResetsWhenItActs()
        {
            WorldModel world = TestSupport.World();
            world.UtcNow = T0;
            world.HoldingCostOn = false;
            FactionTuning t = world.Tuning;
            t.UpkeepPerSource = 0; t.DebtInterestRate = 0; t.LoanAmount = 0;
            t.BaseYield = 0; t.OreYield = 0; t.ProcessedGoodYield = 0; t.UpkeepOre = 0; t.UpkeepProcessedGood = 0;
            t.CentralBankGrantAmount = 0; t.CentralBankSupportLoanAmount = 0;
            t.CentralBankGrantTreasuryBuffer = 0; t.CentralBankGrantRunwayTicks = 0; t.CentralBankGrantCollateralFraction = 0;
            t.CentralBankSupportTreasuryBuffer = 0; t.CentralBankSupportRunwayTicks = 0;
            t.CentralBankReserveRatio = 1.0; t.CentralBankMaxAdjustmentFractionPerTick = 0.1;
            t.CentralBankTerritoryNodeValue = 1000; t.CentralBankFoundedNodeValue = 0; t.CentralBankCapabilityLevelValue = 0;
            t.CentralBankShipValue = 1000; t.CentralBankContractionBand = 0.05;
            SpatialNode n = world.Graph.Add(new Vec3(0, 0, 0), 0.5, "A1");
            n.OwnerFactionTag = "A";
            n.HoldStrength = 0.8;
            var states = new List<FactionState> { new FactionState { Tag = "A", PersonalityId = "default" } };
            ShockEngine e = NewEngine(t);

            Drive(e, world, states, t, 24, (at, inputs) => { world.SetTreasury("A", 1040); world.AccrueIncome(states); });
            Assert.Equal("hold", world.LastPolicyMode);
            StagnationReading r = e.Latest;
            Assert.True(r.BankDwellHours.Value > 23.0 && r.BankDwellHours.Value <= 24.0, "dwell=" + r.BankDwellHours);
            Assert.Equal(r.BankDwellHours.Value / StagnationIndicators.BankStillHours, r.Get(StagnationIndicator.BankDwell).Value, 9);

            Drive(e, world, states, t, 1, (at, inputs) => { world.SetTreasury("A", 500); world.AccrueIncome(states); });
            Assert.Equal("expand", world.LastPolicyMode);
            Assert.Equal(0.0, e.Latest.Get(StagnationIndicator.BankDwell).Value, 12);
            Assert.Equal(DateTime.MinValue, e.Index.BankHoldSinceUtc);
        }

        [Fact]
        public void Tallies_DecayAboutFivePercentOverOneWindow()
        {
            List<FactionState> states;
            WorldModel world = World(out states, 1000, 1000, 1000, 1000);
            FactionTuning t = TestSupport.Tuning();
            ShockEngine e = NewEngine(t);
            var inputs = new ShockInputs();
            for (int i = 0; i < 100; i++) inputs.OnDecision("ALFA", ActionKind.Trade);
            e.Step(states, world, t, inputs);
            Assert.True(inputs.IsEmpty, "the step consumes its inputs");
            Assert.Equal(100.0, e.Index.TallyOf("ALFA", ActionKind.Trade), 9);

            world.UtcNow = T0.AddHours(t.ShockWindowHours);
            e.Step(states, world, t, new ShockInputs());
            Assert.Equal(100.0 * Math.Exp(-3.0), e.Index.TallyOf("ALFA", ActionKind.Trade), 6);
        }

        [Fact]
        public void Window_HoldsOneRowPerBeatAndNoMore()
        {
            List<FactionState> states;
            WorldModel world = World(out states, 1000, 1000, 1000, 1000);
            FactionTuning t = TestSupport.Tuning();
            ShockEngine e = NewEngine(t);
            Drive(e, world, states, t, 10, null);
            Assert.Equal(20, e.Beats);                        // a beat at 30 min, ... 10 h; the first tick is the first beat
            Drive(e, world, states, t, 200, null);
            Assert.Equal(StagnationIndex.SampleCap(t), e.Index.Samples.Count);
            Assert.True((world.UtcNow - e.Index.Samples[0].Utc).TotalHours < t.ShockWindowHours + 1e-9);
        }

        [Fact]
        public void StagnationLine_HasEveryFieldInTheDesignedOrder()
        {
            var r = new StagnationReading { S = 0.71234, T = 0.05 };
            r.Stillness[(int)StagnationIndicator.BorderChurn] = 0.95;
            r.Stillness[(int)StagnationIndicator.Concentration] = 0.4;
            r.Stillness[(int)StagnationIndicator.Standing] = 0.88;
            r.Stillness[(int)StagnationIndicator.Entropy] = 0.7;
            r.Stillness[(int)StagnationIndicator.BankDwell] = 1.0;
            Assert.Equal("STAGNATION index=0.712 turbulence=0.050 churn=0.950 conc=0.400 mobility=- standing=0.880 entropy=0.700 bank=1.000",
                         ShockReport.StagnationLine(r));
        }

        [Fact]
        public void Engine_WritesOneStagnationLinePerBeatOnly()
        {
            List<FactionState> states;
            WorldModel world = World(out states, 1000, 1000, 1000, 1000);
            FactionTuning t = TestSupport.Tuning();
            ShockEngine e = NewEngine(t);
            int lines = 0;
            Drive(e, world, states, t, 24, (at, inputs) => { });
            var inputs2 = new ShockInputs();
            for (int i = 1; i <= 288; i++)
            {
                world.UtcNow = world.UtcNow.Add(Tick);
                e.Step(states, world, t, inputs2);
                lines += e.LastLines.Count(l => l.StartsWith("STAGNATION ", StringComparison.Ordinal));
            }
            Assert.Equal(48, lines);
        }

        // ---- identity ----

        [Fact]
        public void Identity_EveryChannelReadsIdentityWithNoEngineAndWithADryOne()
        {
            List<FactionState> states;
            WorldModel world = World(out states, 1000, 1000, 1000, 1000);
            AssertIdentity(world.Modifiers);
            Assert.Same(WorldModifiers.Identity, world.Modifiers);

            FactionTuning t = TestSupport.Tuning();
            ShockEngine e = NewEngine(t);
            e.Attach(world);
            Assert.Same(e.Modifiers, world.Modifiers);
            Drive(e, world, states, t, 6, null);
            Assert.Equal(ShockMode.Dry, e.Mode);
            AssertIdentity(world.Modifiers);

            // Dry is identity whatever the table holds.
            e.Modifiers.Rebuild(new[] { new ShockModifierValue(ShockChannel.OreYield, ShockScope.Faction("ALFA"), 2.0) });
            Assert.Equal(1, e.Modifiers.Count);
            AssertIdentity(world.Modifiers);

            world.Modifiers = null;
            Assert.Same(WorldModifiers.Identity, world.Modifiers);
        }

        [Fact]
        public void Modifiers_ArmedAndPopulatedReadTheFactor_StackAndClamp_AndDisarmIsIdentityAtOnce()
        {
            var m = new WorldModifiers();
            ShockScope alfa = ShockScope.Faction("ALFA");
            m.Rebuild(new[]
            {
                new ShockModifierValue(ShockChannel.OreYield, alfa, 2.0),
                new ShockModifierValue(ShockChannel.OreYield, alfa, 2.0),             // 4.0, clamped to 3.0
                new ShockModifierValue(ShockChannel.StandingBias, ShockScope.Pair("ALFA", "BRAV"), 0.3),
                new ShockModifierValue(ShockChannel.StandingBias, ShockScope.Pair("ALFA", "BRAV"), 0.3),   // 0.6, clamped to 0.4
                new ShockModifierValue(ShockChannel.MineRate, alfa, 1.0),             // identity: dropped
            });
            AssertIdentity(m);                                                        // not armed yet
            m.SetArmed(true);
            Assert.Equal(3.0, m.Factor(ShockChannel.OreYield, alfa), 12);
            Assert.Equal(0.4, m.Factor(ShockChannel.StandingBias, ShockScope.Pair("ALFA", "BRAV")), 12);
            Assert.Equal(0.0, m.Factor(ShockChannel.StandingBias, ShockScope.Pair("BRAV", "ALFA")), 12);
            Assert.Equal(1.0, m.Factor(ShockChannel.OreYield, ShockScope.Faction("BRAV")), 12);
            Assert.Equal(2, m.Count);
            m.SetArmed(false);
            AssertIdentity(m);
            m.SetArmed(true);
            m.Clear();
            AssertIdentity(m);

            // The shared identity instance cannot be armed or filled.
            WorldModifiers.Identity.SetArmed(true);
            WorldModifiers.Identity.Rebuild(new[] { new ShockModifierValue(ShockChannel.OreYield, alfa, 2.0) });
            AssertIdentity(WorldModifiers.Identity);
            Assert.Equal(0, WorldModifiers.Identity.Count);
        }

        private static void AssertIdentity(WorldModifiers m)
        {
            Assert.True(m.IsIdentity);
            ShockScope[] scopes =
            {
                ShockScope.World, ShockScope.Faction("ALFA"), ShockScope.Pair("ALFA", "BRAV"), ShockScope.Item("Ore/Iron"),
                ShockScope.Node("N-ALFA-0"), ShockScope.Body("Agni"), ShockScope.Zone("open"),
            };
            foreach (ShockChannel c in Enum.GetValues(typeof(ShockChannel)))
                foreach (ShockScope s in scopes)
                    Assert.Equal(ShockChannels.IsAdditive(c) ? 0.0 : 1.0, m.Factor(c, s));
        }

        // ---- dry purity and determinism ----

        [Fact]
        public void DryPurity_AScenarioEndsIdenticalWithAndWithoutTheEngine()
        {
            string without = ShockPurityHarness.Run(null);
            FactionTuning t = TestSupport.Tuning();
            ShockEngine e = NewEngine(t);
            string with = ShockPurityHarness.Run(e);
            Assert.True(e.Beats > 40, "the engine took " + e.Beats + " beats, so the run proves nothing");
            Assert.True(e.Index.TalliedFactions > 0, "no decision reached the engine");
            Assert.Equal(without, with);
        }

        [Fact]
        public void Determinism_OneScenarioGivesOneSequenceOfReadings()
        {
            FactionTuning t = TestSupport.Tuning();
            List<string> a = RecordLines(t), b = RecordLines(t);
            Assert.True(a.Count > 40);
            Assert.Equal(a, b);
        }

        private static List<string> RecordLines(FactionTuning t)
        {
            var lines = new List<string>();
            ShockEngine e = NewEngine(t);
            ShockPurityHarness.Run(e, 288, 7, (tick, engine, world, states) => { });
            // The harness steps the engine itself; replay the window's rows as the record.
            foreach (ShockSampleDoc s in e.Index.Samples)
                lines.Add(s.Utc.Ticks + " " + s.S + " " + s.T + " " + s.Churn + " " + s.Conc + " " + s.Mobility + " " + s.Standing + " " + s.Entropy + " " + s.Changes + " " + s.Moved);
            return lines;
        }

        // ---- persistence ----

        [Fact]
        public void LeanJson_AnIdleEngineWritesNoEmptyCollection()
        {
            FactionTuning t = TestSupport.Tuning();
            ShockEngine e = NewEngine(t, 1234);
            JObject o = JObject.Parse(JsonConvert.SerializeObject(e.ToDoc(), new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore }));
            Assert.Equal(new[] { "Mode", "Seed", "Version" }, o.Properties().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray());
            Assert.Equal("dry", (string)o["Mode"]);
            Assert.Equal(1234, (int)o["Seed"]);

            // After it has sampled, the window appears and nothing else empty does.
            List<FactionState> states;
            WorldModel world = World(out states, 1000, 1000, 1000, 1000);
            Drive(e, world, states, t, 2, null);
            o = JObject.Parse(JsonConvert.SerializeObject(e.ToDoc(), new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore }));
            Assert.NotNull(o["Samples"]);
            Assert.NotNull(o["StartedUtc"]);
            Assert.Null(o["Active"]);
            Assert.Null(o["History"]);
            Assert.Null(o["Tallies"]);
            Assert.Null(o["GrantsArmed"]);
            Assert.True((double)o["Tension"] > 0);    // a scalar, earned from the first beat
            Assert.Null(o["Seq"]);
            JObject first = (JObject)o["Samples"][0];
            Assert.Null(first["Changes"]);              // the first beat has no baseline
            Assert.Null(first["Price"]);
            Assert.Null(first["Bank"]);
        }

        /// <summary>A seed taken before the world was known is replaced once; one of its own is kept.</summary>
        [Fact]
        public void Seed_AnUnseededEngineTakesTheWorldsSeedOnceAndKeepsIt()
        {
            FactionTuning t = TestSupport.Tuning();
            ShockEngine e = NewEngine(t, ShockEngine.UnseededSeed);
            Assert.False(e.SeedFromWorld(ShockEngine.UnseededSeed));   // an empty world has no seed to give
            long before = e.Revision;
            Assert.True(e.SeedFromWorld(777));
            Assert.Equal(777, e.Seed);
            Assert.True(e.Revision > before);
            Assert.False(e.SeedFromWorld(888));

            // A file written while unseeded is reseeded on the next load; a seeded one is not.
            var old = new ShockEngine();
            old.Load(new ShocksDoc { Version = ShockEngine.DocVersion, Seed = 1, Seq = 4 }, t, ShockEngine.UnseededSeed);
            Assert.True(old.SeedFromWorld(888));
            Assert.Equal(4, old.Seq);
            var kept = new ShockEngine();
            kept.Load(e.ToDoc(), t, ShockEngine.UnseededSeed);
            Assert.False(kept.SeedFromWorld(888));
            Assert.Equal(777, kept.Seed);
        }

        [Fact]
        public void Restart_TheWindowTalliesAndSeedSurviveAndTheIndexContinues()
        {
            string dir = Path.Combine(Path.GetTempPath(), "factions-shocks-" + Guid.NewGuid().ToString("N"));
            try
            {
                FactionTuning t = TestSupport.Tuning();
                var store = new FactionStore(dir);
                Assert.Null(store.LoadShocks());

                // Two identical frozen worlds; one engine runs straight through, the other is saved and
                // reloaded halfway.
                List<FactionState> sa, sb;
                WorldModel wa = World(out sa, 900000, 50000, 30000, 20000);
                WorldModel wb = World(out sb, 900000, 50000, 30000, 20000);
                ShockEngine straight = NewEngine(t, 42);
                ShockEngine first = NewEngine(t, 42);
                Action<TimeSpan, ShockInputs> idle = (at, inputs) =>
                {
                    foreach (string tag in Tags) inputs.OnDecision(tag, at.TotalHours < 30 ? ActionKind.Idle : ActionKind.Trade);
                };
                Drive(straight, wa, sa, t, 48, idle);
                Drive(first, wb, sb, t, 48, idle);

                store.SaveShocks(first.ToDoc());
                ShocksDoc doc = store.LoadShocks();
                Assert.NotNull(doc);
                var second = new ShockEngine();
                second.Load(doc, t, 7);
                Assert.Equal(42, second.Seed);
                Assert.Equal(ShockMode.Dry, second.Mode);
                Assert.Equal(first.Index.Samples.Count, second.Index.Samples.Count);
                Assert.Equal(first.StartedUtc, second.StartedUtc);
                foreach (string tag in Tags)
                {
                    Assert.Equal(first.Index.TallyOf(tag, ActionKind.Idle), second.Index.TallyOf(tag, ActionKind.Idle));
                    Assert.Equal(first.Index.TallyOf(tag, ActionKind.Trade), second.Index.TallyOf(tag, ActionKind.Trade));
                }

                Drive(straight, wa, sa, t, 24, idle);
                Drive(second, wb, sb, t, 24, idle);
                Assert.Equal(straight.Index.Samples.Count, second.Index.Samples.Count);
                Assert.Equal(straight.Index.LastSampleUtc, second.Index.LastSampleUtc);
                Assert.Equal(straight.Latest.S, second.Latest.S, 9);
                Assert.Equal(straight.Latest.Get(StagnationIndicator.Entropy).Value, second.Latest.Get(StagnationIndicator.Entropy).Value, 9);
                // The beat after the reload had no baseline; every other row diffed.
                Assert.Equal(1, second.Index.Samples.Count(s => !s.Changes.HasValue) - straight.Index.Samples.Count(s => !s.Changes.HasValue));
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        [Fact]
        public void Load_AMissingOrUnreadableFileOrAnUnknownModeIsDry()
        {
            string dir = Path.Combine(Path.GetTempPath(), "factions-shocks-" + Guid.NewGuid().ToString("N"));
            try
            {
                FactionTuning t = TestSupport.Tuning();
                var store = new FactionStore(dir);
                Directory.CreateDirectory(dir);
                File.WriteAllText(store.ShocksPath, "{ this is not json");
                Assert.Null(store.LoadShocks());

                var e = new ShockEngine();
                e.Load(null, t, 5);
                Assert.Equal(ShockMode.Dry, e.Mode);
                Assert.Equal(5, e.Seed);

                File.WriteAllText(store.ShocksPath, "{\"Version\":1,\"Mode\":\"ARMEDX\",\"Seed\":9,"
                    + "\"Active\":[null,{\"Id\":3,\"Kind\":200},{\"Id\":4,\"Kind\":27}],"
                    + "\"Samples\":[null,{\"Utc\":\"2026-01-01T00:30:00Z\",\"S\":0.5}],"
                    + "\"Tallies\":{\"ALFA\":{\"Idle\":3.0,\"NotAKind\":2.0,\"Trade\":-1.0}}}");
                ShocksDoc doc = store.LoadShocks();
                e.Load(doc, t, 5);
                Assert.Equal(ShockMode.Dry, e.Mode);
                Assert.Equal(9, e.Seed);
                Assert.Single(e.Active);
                Assert.Equal(ShockKind.FleetWindfall, e.Active[0].Kind);
                Assert.Equal(4, e.Seq);
                Assert.Single(e.Index.Samples);
                Assert.Equal(3.0, e.Index.TallyOf("ALFA", ActionKind.Idle), 12);
                Assert.Equal(0.0, e.Index.TallyOf("ALFA", ActionKind.Trade), 12);

                doc.Mode = "armed";
                e.Load(doc, t, 5);
                Assert.Equal(ShockMode.Armed, e.Mode);
                AssertIdentity(e.Modifiers);                       // armed, but nothing active
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
        }

        // ---- the foundation's pins ----

        [Fact]
        public void Enums_AreAppendOnlyAndCountsMatch()
        {
            Assert.Equal(24, Enum.GetValues(typeof(ShockKind)).Length - 1);
            Assert.Equal(1, (byte)ShockKind.OreStrike);
            Assert.Equal(9, (byte)ShockKind.CashWindfall);
            Assert.Equal(20, (byte)ShockKind.DiplomaticIncident);
            Assert.Equal(27, (byte)ShockKind.FleetWindfall);
            Assert.Equal(29, (byte)ShockKind.AllianceInTheLap);
            Assert.Equal(30, (byte)ShockKind.MassMutiny);
            Assert.Equal(43, (byte)ShockKind.Anomaly);
            Assert.Equal(ShockChannels.Count, Enum.GetValues(typeof(ShockChannel)).Length);
            Assert.Equal(StagnationIndicators.Count, Enum.GetValues(typeof(StagnationIndicator)).Length);
            Assert.Equal(9, (byte)ShockChannel.TemperatureDelta);
            Assert.Equal(6, (byte)StagnationIndicator.PriceVolatility);
        }

        [Fact]
        public void Definitions_TheTableHoldsOnlyDeclaredKindsInOrder()
        {
            IList<ShockDefinition> all = ShockDefinitions.All();
            Assert.Same(all.Count == 0 ? null : all[0], all.Count == 0 ? null : ShockDefinitions.Get(all[0].Kind));
            for (int i = 1; i < all.Count; i++) Assert.True((byte)all[i - 1].Kind < (byte)all[i].Kind);
            foreach (ShockDefinition d in all)
            {
                Assert.NotEqual(ShockKind.None, d.Kind);
                Assert.Equal(StagnationIndicators.Count, d.Affinity.Length);
            }
            Assert.Null(ShockDefinitions.Get(ShockKind.None));
        }

        [Fact]
        public void Tuning_EveryShockKeyShipsInTheDefaultsFileAtItsInitialiser()
        {
            JObject defaults = JObject.Parse(File.ReadAllText(TestSupport.RepoFile("instance/tuning_defaults.json")));
            var fresh = new FactionTuning();
            FactionTuning loaded = TestSupport.Tuning();
            FieldInfo[] fields = typeof(FactionTuning).GetFields(BindingFlags.Public | BindingFlags.Instance)
                .Where(f => f.Name.StartsWith("Shock", StringComparison.Ordinal)).ToArray();
            Assert.Equal(15, fields.Length);
            foreach (FieldInfo f in fields)
            {
                Assert.True(defaults[f.Name] != null, f.Name + " is missing from tuning_defaults.json");
                Assert.Equal(Convert.ToDouble(f.GetValue(fresh)), Convert.ToDouble(f.GetValue(loaded)));
                Assert.Equal(Convert.ToDouble(f.GetValue(fresh)), (double)defaults[f.Name]);
            }
        }

        [Fact]
        public void Describe_ShowsModeIndicesAndEveryIndicator()
        {
            List<FactionState> states;
            WorldModel world = World(out states, 900000, 50000, 30000, 20000);
            FactionTuning t = TestSupport.Tuning();
            ShockEngine e = NewEngine(t, 77);
            Assert.Contains("no beat sampled", ShockReport.Describe(e, world.UtcNow, t));
            Drive(e, world, states, t, 24, (at, inputs) => { foreach (string tag in Tags) inputs.OnDecision(tag, ActionKind.Idle); });
            string text = ShockReport.Describe(e, world.UtcNow, t);
            Assert.StartsWith("shocks: mode=dry grants=dry acts=dry seed=77", text);
            foreach (string key in new[] { "index=", "turbulence=", "churn=", "conc=", "mobility=", "standing=", "entropy=", "bank=", "price=", "tension=", "active=0", "brewing=0" })
                Assert.Contains(key, text);
            Assert.Contains("Shock engine loaded: mode=dry", ShockReport.LoadedLine(e, false));
            Assert.Contains("file=absent", ShockReport.LoadedLine(e, false));
        }
    }
}
