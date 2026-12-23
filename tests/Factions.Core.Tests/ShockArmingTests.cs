using System;
using System.Collections.Generic;
using System.Linq;
using Factions.Core;
using Newtonsoft.Json;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>World shocks, slice 3: modifiers live and arming. Identity, the two seams, envelopes and
    /// stacking, breakers on a live shock, arming with no backlog, cancel and disarm, restart mid-shock,
    /// and the ore windfall a player faction may receive (docs/world-shocks.md, Balancing and testing).</summary>
    public class ShockArmingTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        private static readonly TimeSpan Tick = TimeSpan.FromMinutes(5);
        private static readonly string[] Tags = { "ALFA", "BRAV", "CHAR", "DELT" };

        // ---- the world (the slice 2 fixture) ----

        /// <summary>ALFA dominant (8 nodes, most of the money); BRAV weak, bordering ALFA; DELT borders
        /// BRAV with open ore ground beside it; CHAR borders nobody and has no ore.</summary>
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

        private static ShockEngine NewEngine(FactionTuning t, bool armed, DateTime armAt, int seed = 4242)
        {
            var e = new ShockEngine();
            e.Load(null, t, seed);
            if (armed)
            {
                int discarded;
                Assert.Null(e.Arm(ShockEffectClass.Modifiers, armAt, t, "test", out discarded));
            }
            return e;
        }

        private static List<string> Drive(ShockEngine e, WorldModel world, List<FactionState> states, FactionTuning t,
                                          double hours, List<ShockNotice> notices = null)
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
            }
            return lines;
        }

        private static FactionState S(List<FactionState> states, string tag) { return states.First(s => s.Tag == tag); }

        private static double Ore(WorldModel world, string tag)
        {
            return world.Modifiers.Factor(ShockChannel.OreYield, ShockScope.Faction(tag));
        }

        // ---- identity ----

        [Fact]
        public void Identity_NothingArmedAndActiveReadsIdentityOnEveryChannelAndSeam()
        {
            FactionTuning t = Tuning(100);
            List<FactionState> states;
            WorldModel world = World(out states, t);
            ShockEngine dry = NewEngine(t, false, T0);
            dry.Attach(world);
            ShockActiveDoc a;
            Assert.Null(dry.Force(ShockKind.OreStrike, "BRAV", 1.0, 48, states, world, t, out a));
            Drive(dry, world, states, t, 12);
            Assert.True(a.Dry);

            var scopes = new[]
            {
                ShockScope.World, ShockScope.Faction("BRAV"), ShockScope.Pair("BRAV", "ALFA"), ShockScope.Item("Ore/Iron"),
                ShockScope.Node("N-BRAV-0"), ShockScope.Body("Earth"), ShockScope.Zone("open"),
            };
            WorldModifiers armedEmpty = NewEngine(t, true, T0).Modifiers;
            foreach (WorldModifiers m in new[] { world.Modifiers, WorldModifiers.Identity, armedEmpty })
            {
                Assert.True(m.IsIdentity);
                for (int c = 0; c < ShockChannels.Count; c++)
                {
                    var ch = (ShockChannel)c;
                    double id = ShockChannels.IsAdditive(ch) ? 0.0 : 1.0;
                    foreach (ShockScope s in scopes) Assert.Equal(id, m.Factor(ch, s));
                    Assert.Equal(id, m.Combined(ch, scopes[4], scopes[1], scopes[5]));
                }
            }
            foreach (SpatialNode n in world.Graph.Nodes.Values)
                Assert.Equal(Economy.SourceItemYield(n, 1.0, t, ItemKind.Ore), Economy.SourceItemYield(n, 1.0, t, ItemKind.Ore, world.Modifiers));
        }

        [Fact]
        public void Identity_AnArmedEngineWithNothingActiveLeavesTheScenarioUnchanged()
        {
            // 288 ticks is one day: inside the default warm-up, so nothing is chosen; only identity is read.
            string without = ShockPurityHarness.Run(null, 288, 7);
            FactionTuning t = TestSupport.Tuning();
            ShockEngine e = NewEngine(t, true, ShockPurityHarness.T0);
            string with = ShockPurityHarness.Run(e, 288, 7, (tick, engine, world, states) =>
            {
                if (engine != null) Assert.True(world.Modifiers.IsIdentity);
            });
            Assert.True(e.IsArmed);
            Assert.Empty(e.History);
            Assert.Equal(without, with);
        }

        // ---- the seams move the simulation only when armed ----

        [Fact]
        public void Seams_StandingBiasMovesTheScenarioOnlyWhenArmed()
        {
            Func<bool?, string> run = armed =>
            {
                ShockEngine e = armed.HasValue ? NewEngine(TestSupport.Tuning(), armed.Value, ShockPurityHarness.T0) : null;
                return ShockPurityHarness.Run(e, 288, 7, (tick, engine, world, states) =>
                {
                    if (engine == null || tick != 6) return;
                    ShockActiveDoc a;
                    Assert.Null(engine.Force(ShockKind.IdeologicalMovement, "CHAR", 1.0, 20, states, world, world.Tuning, out a));
                    Assert.Equal(!armed.Value, a.Dry);
                    Assert.Contains(a.Projection.Modifiers, m => m.Channel == ShockChannel.StandingBias);
                });
            };
            string control = run(null), dry = run(false), armedRun = run(true);
            Assert.Equal(control, dry);
            Assert.NotEqual(control, armedRun);
        }

        [Fact]
        public void AStandingShock_WritesItsPeakToTheConductLedgerOnce_AndADryOneWritesNothing()
        {
            foreach (bool armed in new[] { true, false })
            {
                FactionTuning t = Tuning(100);
                List<FactionState> states;
                WorldModel world = World(out states, t);
                ShockEngine e = NewEngine(t, armed, T0);
                e.Attach(world);
                var before = new Dictionary<string, double>();
                foreach (FactionState s in states)
                    foreach (string o in Tags) if (o != s.Tag) before[s.Tag + ">" + o] = s.EarnedRelationTo(o);

                ShockActiveDoc a;
                Assert.Null(e.Force(ShockKind.DiplomaticIncident, "BRAV", 1.0, 48, states, world, t, out a));
                var lines = new List<string>(e.LastLines);
                Assert.Equal(!armed, a.Dry);
                List<ShockProjectedModifierDoc> pairs = a.Projection.Modifiers
                    .Where(m => m.Channel == ShockChannel.StandingBias && m.Scope.Kind == ShockScopeKind.FactionPair).ToList();
                Assert.Equal(2, pairs.Count);   // both directions of the incident
                lines.AddRange(Drive(e, world, states, t, 6));

                foreach (ShockProjectedModifierDoc m in pairs)
                {
                    Assert.True(m.Peak < 0);
                    string key = m.Scope.A + ">" + m.Scope.B;
                    FactionState holder = S(states, m.Scope.A);
                    if (armed)
                    {
                        Assert.Equal(before[key] + m.Peak, holder.EarnedRelations[m.Scope.B], 9);
                        Assert.Contains("mark:" + key, a.Acts);
                        Assert.Single(lines, l => l.StartsWith("SHOCK_MARK id=" + a.Id + " from=" + m.Scope.A + " toward=" + m.Scope.B + " "));
                    }
                    else
                    {
                        Assert.False(holder.EarnedRelations.ContainsKey(m.Scope.B));
                    }
                }
                if (!armed)
                {
                    Assert.Null(a.Acts);
                    Assert.DoesNotContain(lines, l => l.StartsWith("SHOCK_MARK "));
                }
            }
        }

        [Fact]
        public void Seams_OreYieldMovesTheMintOnlyWhenArmed()
        {
            FactionTuning t = Tuning(100);
            var minted = new Dictionary<string, long>();
            var factor = new Dictionary<string, double>();
            foreach (string mode in new[] { "none", "dry", "armed" })
            {
                List<FactionState> states;
                WorldModel world = World(out states, t);
                if (mode != "none")
                {
                    ShockEngine e = NewEngine(t, mode == "armed", T0);
                    e.Attach(world);
                    ShockActiveDoc a;
                    Assert.Null(e.Force(ShockKind.OreStrike, "BRAV", 1.0, 72, states, world, t, out a));
                    Drive(e, world, states, t, 12);
                }
                else world.UtcNow = T0.AddHours(12);
                var before = world.Graph.OwnedBy("BRAV").ToDictionary(n => n.Id, n => n.Inventory.Values.Sum());
                world.AccrueIncome(states);
                minted[mode] = world.Graph.OwnedBy("BRAV").Sum(n => n.Inventory.Values.Sum() - before[n.Id]);
                factor[mode] = Ore(world, "BRAV");
            }
            Assert.True(minted["none"] > 0, "the fixture mints ore on BRAV's ground");
            Assert.Equal(minted["none"], minted["dry"]);
            Assert.Equal(1.0, factor["dry"]);
            Assert.Equal(3.0, factor["armed"], 6);
            Assert.True(minted["armed"] > 2.5 * minted["none"], minted["armed"] + " against " + minted["none"]);
        }

        // ---- envelope and stacking ----

        [Fact]
        public void Envelope_RampPlateauAndDecayAtFixedTimesThenIdentityAndTheEndLine()
        {
            FactionTuning t = Tuning(100);
            List<FactionState> states;
            WorldModel world = World(out states, t);
            ShockEngine e = NewEngine(t, true, T0);
            e.Attach(world);
            var notices = new List<ShockNotice>();
            ShockActiveDoc a;
            // Ore strike: ramp 6 h, decay 36 h; 60 h forced leaves an 18 h plateau. Magnitude 1 peaks at 3.0.
            Assert.Null(e.Force(ShockKind.OreStrike, "BRAV", 1.0, 60, states, world, t, out a));
            Assert.False(a.Dry);
            Assert.Contains(e.LastLines, l => l.StartsWith("SHOCK_BEGAN id=1 kind=OreStrike subjects=BRAV scope=faction:BRAV magnitude=1.000 hours=60.0", StringComparison.Ordinal));
            Assert.Contains(e.LastNotices, n => n.ShockId == 1 && n.Phase == ShockPhase.Ramp);
            Assert.Equal(1.0, Ore(world, "BRAV"));

            Drive(e, world, states, t, 3);
            Assert.Equal(2.0, Ore(world, "BRAV"), 6);         // half the ramp
            Drive(e, world, states, t, 12);
            Assert.Equal(3.0, Ore(world, "BRAV"), 6);         // plateau (15 h)
            Drive(e, world, states, t, 27);
            Assert.Equal(2.0, Ore(world, "BRAV"), 6);         // half the decay (42 h)
            List<string> lines = Drive(e, world, states, t, 19, notices);
            Assert.Equal(1.0, Ore(world, "BRAV"));
            Assert.True(world.Modifiers.IsIdentity);
            Assert.Contains(lines, l => l == "SHOCK_ENDED id=1 kind=OreStrike reason=expired");
            Assert.Contains(notices, n => n.ShockId == 1 && n.Phase == ShockPhase.Ended && n.Reason == "expired");
            Assert.Empty(e.Active);
        }

        [Fact]
        public void Stacking_TwoShocksOnOneChannelClampToTheBand()
        {
            FactionTuning t = Tuning(100);
            List<FactionState> states;
            WorldModel world = World(out states, t);
            Func<long, ShockKind, ShockChannel, ShockScope, double, ShockActiveDoc> shock = (id, kind, ch, scope, peak) => new ShockActiveDoc
            {
                Id = id, Kind = kind, Subjects = new[] { scope.A }, Scope = ShockScopeDoc.From(scope), Phase = ShockPhase.Plateau,
                BrewUtc = T0.AddHours(-12), OnsetUtc = T0.AddHours(-12), PlateauUtc = T0.AddHours(-6), DecayUtc = T0.AddHours(30), EndUtc = T0.AddHours(40),
                Projection = new ShockProjectionDoc
                {
                    Modifiers = new List<ShockProjectedModifierDoc> { new ShockProjectedModifierDoc { Channel = ch, Scope = ShockScopeDoc.From(scope), Peak = peak } },
                },
            };
            var doc = new ShocksDoc
            {
                Version = ShockEngine.DocVersion, Mode = ShockMode.Armed, Seed = 9,
                Active = new List<ShockActiveDoc>
                {
                    shock(1, ShockKind.OreStrike, ShockChannel.OreYield, ShockScope.Faction("BRAV"), 2.5),
                    shock(2, ShockKind.TechBreakthrough, ShockChannel.OreYield, ShockScope.Faction("BRAV"), 1.5),
                    shock(3, ShockKind.DiplomaticIncident, ShockChannel.StandingBias, ShockScope.Pair("ALFA", "BRAV"), -0.3),
                    shock(4, ShockKind.IdeologicalMovement, ShockChannel.StandingBias, ShockScope.Pair("ALFA", "BRAV"), -0.3),
                    shock(5, ShockKind.Anomaly, ShockChannel.OreYield, ShockScope.Node("N-BRAV-1"), 2.0),
                },
            };
            var e = new ShockEngine();
            e.Load(doc, t, 1);
            e.Attach(world);
            Assert.Equal(3.0, Ore(world, "BRAV"));                                                            // 2.5 x 1.5 clamped
            Assert.Equal(-0.4, world.Modifiers.Factor(ShockChannel.StandingBias, ShockScope.Pair("ALFA", "BRAV")), 9);   // -0.6 clamped
            SpatialNode n1 = world.Graph.Nodes["N-BRAV-1"];
            Assert.Equal(3.0, Economy.OreYieldFactor(n1, world.Modifiers));                                  // node 2.0 x faction 3.0, clamped
            Assert.Equal(3.0, Economy.OreYieldFactor(world.Graph.Nodes["N-BRAV-0"], world.Modifiers));
            Assert.Equal(1.0, Economy.OreYieldFactor(world.Graph.Nodes["N-ALFA-0"], world.Modifiers));
            long baseline = Economy.SourceItemYield(n1, 1.0, t, ItemKind.Ore);
            long shocked = Economy.SourceItemYield(n1, 1.0, t, ItemKind.Ore, world.Modifiers);
            Assert.True(baseline > 0);
            Assert.True(Math.Abs(shocked - baseline * 3) <= 3, shocked + " against 3 x " + baseline);

            // The stacked bias reaches the drift as one term: ALFA's target toward BRAV sits 0.4 lower.
            var p = Personalities.All()["mercantile"];
            FactionState alfaArmed = S(states, "ALFA");
            List<FactionState> s2;
            WorldModel control = World(out s2, t);
            FactionState alfaControl = S(s2, "ALFA");
            for (int i = 0; i < 400; i++)
            {
                Diplomacy.Drift(alfaArmed, p, world, t);
                Diplomacy.Drift(alfaControl, p, control, t);
            }
            Assert.Equal(alfaControl.RelationTo("BRAV") - 0.4, alfaArmed.RelationTo("BRAV"), 3);
            Assert.Equal(alfaControl.RelationTo("DELT"), alfaArmed.RelationTo("DELT"));
        }

        // ---- breakers ----

        [Fact]
        public void Breaker_ALiveHarmfulShockIsCutToItsDecayWhenItsTargetReachesTheFloor()
        {
            FactionTuning t = Tuning(100);
            List<FactionState> states;
            WorldModel world = World(out states, t);
            ShockEngine e = NewEngine(t, true, T0);
            e.Attach(world);
            ShockActiveDoc a;
            Assert.Null(e.Force(ShockKind.OreBust, "ALFA", 1.0, 72, states, world, t, out a));
            Drive(e, world, states, t, 12);
            double peak = Ore(world, "ALFA");
            Assert.Equal(0.3, peak, 6);
            world.SetTreasury("ALFA", 0);
            var notices = new List<ShockNotice>();
            List<string> lines = Drive(e, world, states, t, 1);
            Assert.Contains(lines, l => l == "SHOCK_BREAKER id=1 trip=floor");
            double after = Ore(world, "ALFA");
            Assert.True(after > peak && after < 1.0, "the factor is on its way back: " + after);
            lines = Drive(e, world, states, t, 30, notices);
            Assert.Contains(lines, l => l == "SHOCK_ENDED id=1 kind=OreBust reason=breaker");
            Assert.Contains(notices, n => n.ShockId == 1 && n.Phase == ShockPhase.Ended && n.Reason == "breaker");
            Assert.True(world.Modifiers.IsIdentity);
            ShockHistoryDoc h = e.History.Single(x => x.Id == 1);
            Assert.False(h.Dry);
            Assert.True((h.EndUtc - h.StartUtc).TotalHours < 40, (h.EndUtc - h.StartUtc).TotalHours + " h");
        }

        // ---- arming ----

        [Fact]
        public void Arming_AfterALongDryRunLeavesNoBacklogAndNothingBeginsBeforeTheGap()
        {
            FactionTuning t = Tuning();
            t.ShockMinGapHours = 24;
            List<FactionState> states;
            WorldModel world = World(out states, t);
            ShockEngine e = NewEngine(t, false, T0);
            e.Attach(world);
            List<string> dryLines = Drive(e, world, states, t, 24 * 10);
            Assert.Contains(dryLines, l => l.StartsWith("SHOCK_WOULD_FIRE", StringComparison.Ordinal));
            // A dry shock running at the moment of arming, whatever the roll left behind.
            ShockActiveDoc forced = null;
            foreach (ShockKind k in new[] { ShockKind.OreStrike, ShockKind.TechBreakthrough, ShockKind.OreBust, ShockKind.Anomaly, ShockKind.IdeologicalMovement })
                if (e.Force(k, null, 0.5, 96, states, world, t, out forced) == null) break;
            Assert.NotNull(forced);
            Assert.True(forced.Dry);
            Drive(e, world, states, t, 12);   // tension back up
            Assert.Contains(e.Active, x => x.Id == forced.Id);
            Assert.True(e.Tension > 0);
            ShockKind cooled = forced.Kind;
            string forcedTarget = forced.Subjects[0];
            double cd;
            Assert.NotNull(e.KindRefusal(ShockDefinitions.Get(cooled), world.UtcNow, out cd));
            int dryActive = e.Active.Count;
            int historyBefore = e.History.Count;

            DateTime armedAt = world.UtcNow;
            int discarded;
            Assert.Null(e.Arm(ShockEffectClass.Modifiers, armedAt, t, "test", out discarded));
            Assert.Equal(dryActive, discarded);
            Assert.Empty(e.Active);
            Assert.Equal(0.0, e.Tension);
            Assert.Equal(armedAt, e.ArmedUtc);
            Assert.Equal(ShockMode.Armed, e.Mode);
            Assert.Equal("SHOCK_MODE mode=armed class=modifiers by=test discarded=" + dryActive, e.LastLines.Last());
            Assert.Equal(historyBefore + dryActive, e.History.Count);
            Assert.All(e.History.Skip(historyBefore), h => { Assert.True(h.Dry); Assert.Equal("cancelled", h.Reason); Assert.True(h.StartUtc <= armedAt); });
            Assert.Null(e.KindRefusal(ShockDefinitions.Get(cooled), world.UtcNow, out cd));   // its dry cooldown is lifted
            Assert.Null(e.TargetCooldown(ShockDefinitions.Get(cooled), forcedTarget, world.UtcNow, t));
            double gh;
            Assert.Equal("gap", e.GateRefusal(world.UtcNow, t, out gh));
            Assert.Equal(24.0, gh, 6);

            List<string> lines = Drive(e, world, states, t, 23.5);
            Assert.DoesNotContain(lines, l => l.StartsWith("SHOCK_BREWING", StringComparison.Ordinal) || l.StartsWith("SHOCK_BEGAN", StringComparison.Ordinal)
                                               || l.StartsWith("SHOCK_WOULD_FIRE", StringComparison.Ordinal));
            Assert.Empty(e.Active);
            Assert.True(world.Modifiers.IsIdentity);
            Assert.Equal("gap", e.GateRefusal(world.UtcNow, t, out gh));
        }

        [Fact]
        public void Arming_GrantsAndActsNeedModifiersArmedAndASecondArmIsRefused()
        {
            FactionTuning t = Tuning();
            ShockEngine e = NewEngine(t, false, T0);
            int d;
            Assert.NotNull(e.Arm(ShockEffectClass.Grants, T0, t, "test", out d));
            Assert.NotNull(e.Arm(ShockEffectClass.Acts, T0, t, "test", out d));
            Assert.False(e.GrantsArmed);
            Assert.Null(e.Arm(ShockEffectClass.Modifiers, T0, t, "test", out d));
            Assert.NotNull(e.Arm(ShockEffectClass.Modifiers, T0, t, "test", out d));
            Assert.True(e.IsDryFor(ShockEffectClass.Grants));
            Assert.Null(e.Arm(ShockEffectClass.Grants, T0.AddHours(1), t, "test", out d));
            Assert.Equal("SHOCK_MODE mode=armed class=grants by=test discarded=0", e.LastLines.Single());
            Assert.False(e.IsDryFor(ShockEffectClass.Grants));
            Assert.True(e.IsDryFor(ShockEffectClass.Acts));
            Assert.Equal(T0.AddHours(1), e.ArmedUtc);

            // The mode survives a restart through shocks.json.
            var settings = new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore };
            string json = JsonConvert.SerializeObject(e.ToDoc(), settings);
            var back = new ShockEngine();
            back.Load(JsonConvert.DeserializeObject<ShocksDoc>(json), t, 1);
            Assert.Equal(ShockMode.Armed, back.Mode);
            Assert.True(back.GrantsArmed);
            Assert.False(back.ActsArmed);
            Assert.Equal(T0.AddHours(1), back.ArmedUtc);
        }

        // ---- cancel and disarm ----

        [Fact]
        public void Cancel_NowGoesToIdentityAtOnceAndWithoutNowDecaysThenEnds()
        {
            FactionTuning t = Tuning(100);
            List<FactionState> states;
            WorldModel world = World(out states, t);
            ShockEngine e = NewEngine(t, true, T0);
            e.Attach(world);
            ShockActiveDoc a;
            Assert.Null(e.Force(ShockKind.OreStrike, "BRAV", 1.0, 72, states, world, t, out a));
            Drive(e, world, states, t, 12);
            Assert.Equal(3.0, Ore(world, "BRAV"), 6);
            ShockCancelResult r;
            Assert.Null(e.Cancel("1", true, world.UtcNow, t, out r));
            Assert.Equal(new long[] { 1 }, r.Ended);
            Assert.True(world.Modifiers.IsIdentity);                 // the next read, no step between
            Assert.Equal(1.0, Ore(world, "BRAV"));
            Assert.Contains(e.LastLines, l => l == "SHOCK_ENDED id=1 kind=OreStrike reason=cancelled");
            Assert.Contains(e.LastNotices, n => n.ShockId == 1 && n.Phase == ShockPhase.Ended && n.Reason == "cancelled");
            Assert.Equal("cancelled", e.History.Single(h => h.Id == 1).Reason);

            Assert.Null(e.Force(ShockKind.OreBust, "ALFA", 1.0, 72, states, world, t, out a));
            Drive(e, world, states, t, 12);
            Assert.Equal(0.3, Ore(world, "ALFA"), 6);
            Assert.Null(e.Cancel("all", false, world.UtcNow, t, out r));
            Assert.Single(r.Decaying);
            Assert.Equal(0.3, Ore(world, "ALFA"), 6);                // into the decay from where it stood
            Drive(e, world, states, t, 12);
            double mid = Ore(world, "ALFA");
            Assert.True(mid > 0.3 && mid < 1.0, mid.ToString());
            List<string> lines = Drive(e, world, states, t, 13);
            Assert.Contains(lines, l => l == "SHOCK_ENDED id=2 kind=OreBust reason=cancelled");
            Assert.True(world.Modifiers.IsIdentity);
            Assert.NotNull(e.Cancel("7", false, world.UtcNow, t, out r));
            Assert.NotNull(e.Cancel("x", false, world.UtcNow, t, out r));
        }

        [Fact]
        public void Disarm_EveryFactorIsIdentityOnTheNextReadAndLiveShocksEnd()
        {
            FactionTuning t = Tuning(100);
            List<FactionState> states;
            WorldModel world = World(out states, t);
            ShockEngine e = NewEngine(t, true, T0);
            e.Attach(world);
            ShockActiveDoc a;
            Assert.Null(e.Force(ShockKind.OreStrike, "BRAV", 1.0, 72, states, world, t, out a));
            Drive(e, world, states, t, 12);
            Assert.False(world.Modifiers.IsIdentity);
            int ended;
            Assert.Null(e.Disarm(world.UtcNow, t, "test", out ended));
            Assert.Equal(1, ended);
            Assert.True(world.Modifiers.IsIdentity);
            Assert.Equal(1.0, Ore(world, "BRAV"));
            Assert.Equal(ShockMode.Dry, e.Mode);
            Assert.Equal(ShockMode.Dry, e.ToDoc().Mode);
            Assert.Empty(e.Active);
            Assert.Equal("disarmed", e.History.Single(h => h.Id == 1).Reason);
            Assert.Contains(e.LastLines, l => l == "SHOCK_ENDED id=1 kind=OreStrike reason=disarmed");
            Assert.Equal("SHOCK_MODE mode=dry class=all by=test ended=1", e.LastLines.Last());
            Assert.NotNull(e.Disarm(world.UtcNow, t, "test", out ended));

            // A shock forced after disarming is dry again.
            Assert.Null(e.Force(ShockKind.OreBust, "ALFA", 1.0, 72, states, world, t, out a));
            Assert.True(a.Dry);
            Drive(e, world, states, t, 12);
            Assert.True(world.Modifiers.IsIdentity);
        }

        // ---- restart ----

        [Fact]
        public void Restart_MidShockTheEnvelopeContinuesFromTheClock()
        {
            FactionTuning t = Tuning(100);
            List<FactionState> states;
            WorldModel world = World(out states, t);
            ShockEngine e = NewEngine(t, true, T0);
            e.Attach(world);
            ShockActiveDoc a;
            Assert.Null(e.Force(ShockKind.OreStrike, "BRAV", 1.0, 60, states, world, t, out a));
            Drive(e, world, states, t, 3);
            var settings = new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore };
            string json = JsonConvert.SerializeObject(e.ToDoc(), settings);
            DateTime savedAt = world.UtcNow;
            double atSave = Ore(world, "BRAV");
            Assert.Equal(2.0, atSave, 6);
            Drive(e, world, states, t, 50);
            double later = Ore(world, "BRAV");
            List<string> original = Drive(e, world, states, t, 10);

            List<FactionState> s2;
            WorldModel w2 = World(out s2, t);
            w2.UtcNow = savedAt;
            var back = new ShockEngine();
            back.Load(JsonConvert.DeserializeObject<ShocksDoc>(json), t, 1);
            back.Attach(w2);
            Assert.Equal(atSave, Ore(w2, "BRAV"), 9);                  // live from the first read after the load
            Drive(back, w2, s2, t, 50);
            Assert.Equal(later, Ore(w2, "BRAV"), 9);
            Assert.True(later > 1.0 && later < 2.0, later.ToString());
            List<string> resumed = Drive(back, w2, s2, t, 10);
            Assert.DoesNotContain(resumed, l => l.StartsWith("SHOCK_BEGAN", StringComparison.Ordinal));
            Assert.Single(original, l => l == "SHOCK_ENDED id=1 kind=OreStrike reason=expired");
            Assert.Single(resumed, l => l == "SHOCK_ENDED id=1 kind=OreStrike reason=expired");
            Assert.Equal(e.History.Single(h => h.Id == 1).EndUtc, back.History.Single(h => h.Id == 1).EndUtc);
        }

        // ---- players ----

        [Fact]
        public void Players_MayReceiveAnOreWindfallButNoOtherTargetedShock()
        {
            FactionTuning t = Tuning();
            List<FactionState> states;
            WorldModel world = World(out states, t);
            S(states, "BRAV").IsPlayerFaction = true;
            S(states, "ALFA").IsPlayerFaction = true;
            ShockEngine e = NewEngine(t, true, T0);
            Drive(e, world, states, t, 2);
            ShockFacts f = ShockFacts.Build(states, world, t, e.Index);
            foreach (ShockDefinition d in ShockDefinitions.All())
            {
                bool ore = d.Kind == ShockKind.OreStrike || d.Kind == ShockKind.TechBreakthrough;
                Assert.Equal(ore, d.IsOreWindfall);
                if (ore) Assert.Null(f.Exclusion(d, "BRAV"));
                else Assert.Equal("player", f.Exclusion(d, "BRAV"));
                if (d.Axis == ShockAxis.Harm) Assert.Equal("player", f.Exclusion(d, "ALFA"));
            }
            Assert.Null(e.TargetRefusal(ShockKind.OreStrike, "BRAV", states, world, t));
            ShockEvaluation ev = e.Evaluate(states, world, t);
            Assert.Contains(ev.Kinds.Single(k => k.Definition.Kind == ShockKind.OreStrike).Candidates, c => c.Target == "BRAV");
            foreach (ShockKindEvaluation ke in ev.Kinds)
                if (!ke.Definition.IsOreWindfall)
                    Assert.DoesNotContain(ke.Candidates, c => c.Target == "BRAV" || c.Target == "ALFA");
        }
    }
}
