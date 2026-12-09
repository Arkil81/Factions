using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Factions.Core;

namespace Factions.Sim
{
    /// <summary>
    /// <c>shocks &lt;seed&gt; &lt;weeks&gt; [--mode off|dry|armed|compare] [--seeds n] [--trace] [skirmish]</c>:
    /// the news scenario's world (the station shell plus the resurgent pirates) run for whole weeks while
    /// the stagnation index samples it, then the index and every indicator per simulated week and in total
    /// (docs/world-shocks.md, Balancing and testing).
    ///
    /// <para><c>--mode off</c> runs the index alone, with no engine attached: the measurement of how still
    /// the scenario world is. <c>--mode dry</c> attaches a dry engine, lists the shocks it would have fired
    /// per week by kind and target, also runs the control, and states whether the two ended in identical
    /// faction state and decision sequence. <c>--mode armed</c> attaches an engine with its modifier class
    /// armed at the start, so ore and standing shocks act. <c>--mode compare</c>, the default, runs one
    /// world twice from one seed, engine absent and engine armed, and reports <c>S</c> and <c>T</c> and the
    /// break checks of the armed run against the control. Grants stay dry in every mode.</para>
    ///
    /// <para>An armed run routes the engine's notices to a news desk through <see cref="ShockStories.Submit"/>,
    /// as the host does, steps the desk every tick, and lists the shock headlines it published: what a live
    /// armed run would put in the feed. The desk observes and never writes the world.</para>
    ///
    /// <para>One tick is five minutes; hold is maintained for every faction but the pirates, as the news
    /// scenario does. <c>skirmish</c> adds the news scenario's scripted attack fleets, so borders can
    /// move.</para>
    /// </summary>
    internal static class ShocksScenario
    {
        private static readonly TimeSpan TickSpan = TimeSpan.FromMinutes(5);
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        public static int Run(string[] args)
        {
            int seed = Program.ParseOr(args, 1, 1234);
            int weeks = Math.Max(1, Program.ParseOr(args, 2, 2));
            string mode = "compare";
            int seeds = 1;
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--mode" && i + 1 < args.Length) mode = args[i + 1].ToLowerInvariant();
                if (args[i] == "--seeds" && i + 1 < args.Length) int.TryParse(args[i + 1], out seeds);
            }
            bool trace = Array.IndexOf(args, "--trace") >= 0;
            bool skirmish = Array.IndexOf(args, "skirmish") >= 0;
            if (mode != "off" && mode != "dry" && mode != "armed" && mode != "compare")
            {
                Console.Error.WriteLine("shocks: unknown --mode '" + mode + "'. Expected off, dry, armed or compare.");
                return 2;
            }
            seeds = Math.Max(1, seeds);

            var p50s = new List<double>();
            var deltas = new List<double>();
            int failures = 0;
            for (int s = 0; s < seeds; s++)
            {
                if (mode == "compare")
                {
                    Result control = Run(seed + s, weeks, EngineMode.Off, skirmish, false, true);
                    Console.WriteLine();
                    Result armed = Run(seed + s, weeks, EngineMode.Armed, skirmish, trace && seeds == 1, true);
                    PrintCompare(seed + s, control, armed);
                    if (!double.IsNaN(armed.P50)) p50s.Add(armed.P50);
                    if (!double.IsNaN(armed.P50) && !double.IsNaN(control.P50)) deltas.Add(armed.P50 - control.P50);
                    continue;
                }
                EngineMode em = mode == "dry" ? EngineMode.Dry : mode == "armed" ? EngineMode.Armed : EngineMode.Off;
                Result run = Run(seed + s, weeks, em, skirmish, trace && seeds == 1, true);
                if (!double.IsNaN(run.P50)) p50s.Add(run.P50);
                if (mode == "dry")
                {
                    Result control = Run(seed + s, weeks, EngineMode.Off, skirmish, false, false);
                    bool same = string.Equals(run.Fingerprint, control.Fingerprint, StringComparison.Ordinal);
                    Console.WriteLine("dry_purity=" + (same ? "identical" : "DIFFERS") + " seed=" + (seed + s).ToString(Inv));
                    if (!same) failures++;
                }
            }
            if (seeds > 1 && p50s.Count > 0)
            {
                p50s.Sort();
                Console.WriteLine();
                Console.WriteLine("--- across " + seeds.ToString(Inv) + " seeds ---");
                Console.WriteLine("S p50 per seed" + (mode == "compare" ? " (armed)" : "") + ": min=" + F(p50s[0]) + " p50=" + F(Pct(p50s, 0.5)) + " max=" + F(p50s[p50s.Count - 1]));
                if (deltas.Count > 0)
                {
                    deltas.Sort();
                    Console.WriteLine("S p50 armed-control per seed: min=" + F(deltas[0]) + " p50=" + F(Pct(deltas, 0.5)) + " max=" + F(deltas[deltas.Count - 1])
                                      + " falls_in=" + deltas.Count(d => d < 0).ToString(Inv) + "/" + deltas.Count.ToString(Inv));
                }
            }
            return failures == 0 ? 0 : 1;
        }

        private enum EngineMode { Off, Dry, Armed }

        /// <summary>The armed run against the control: <c>S</c> and <c>T</c> (mean, p50, p90, share over
        /// the line), the break checks, and what the engine did.</summary>
        private static void PrintCompare(int seed, Result control, Result armed)
        {
            Console.WriteLine();
            Console.WriteLine("--- compare, seed " + seed.ToString(Inv) + ": armed against control ---");
            Console.WriteLine("          S_mean S_p50  S_p90  S>trig  T_mean T_p50  T_p90  T>line  alive dormant lowest_treasury");
            Console.WriteLine(CompareRow("control", control));
            Console.WriteLine(CompareRow("armed", armed));
            Console.WriteLine("delta     " + F(armed.SMean - control.SMean) + " " + F(armed.P50 - control.P50) + " " + F(armed.SP90 - control.SP90) + " "
                              + F(armed.SAbove - control.SAbove) + "  " + F(armed.TMean - control.TMean) + " " + F(armed.TP50 - control.TP50) + " "
                              + F(armed.TP90 - control.TP90) + " " + F(armed.TAbove - control.TAbove) + "  "
                              + (armed.Alive - control.Alive).ToString(Inv).PadLeft(5) + " " + (armed.Dormant - control.Dormant).ToString(Inv).PadLeft(7));
            Console.WriteLine("armed engine: shocks=" + armed.Shocks.ToString(Inv) + " live=" + armed.LiveShocks.ToString(Inv)
                              + " breakers=" + armed.Breakers.ToString(Inv) + " notices=" + armed.Notices.ToString(Inv)
                              + " headlines=" + armed.Headlines.Count.ToString(Inv)
                              + " more_dormant_than_control=" + (armed.Dormant > control.Dormant ? "yes" : "no"));
        }

        private static string CompareRow(string label, Result r)
        {
            return label.PadRight(10) + F(r.SMean) + " " + F(r.P50) + " " + F(r.SP90) + " " + F(r.SAbove) + "  "
                   + F(r.TMean) + " " + F(r.TP50) + " " + F(r.TP90) + " " + F(r.TAbove) + "  "
                   + r.Alive.ToString(Inv).PadLeft(5) + " " + r.Dormant.ToString(Inv).PadLeft(7) + " " + r.LowestTreasury.ToString(Inv).PadLeft(15);
        }

        private sealed class Result
        {
            public double P50 = double.NaN;
            public double SMean = double.NaN, SP90 = double.NaN, SAbove = double.NaN;
            public double TMean = double.NaN, TP50 = double.NaN, TP90 = double.NaN, TAbove = double.NaN;
            public int Alive, Dormant, Shocks, LiveShocks, Breakers, Notices;
            public readonly List<NewsItem> Headlines = new List<NewsItem>();
            public long LowestTreasury;
            public string Fingerprint;
        }

        private sealed class Beat
        {
            public int Week;
            public StagnationReading Reading;
        }

        private static Result Run(int seed, int weeks, EngineMode engineMode, bool skirmish, bool trace, bool print)
        {
            bool withEngine = engineMode != EngineMode.Off;
            var skirmishRng = new SeededRandom(seed ^ 0x51C1);
            FactionTuning tuning = Program.LoadSimTuning();
            var world = new WorldModel(new SeededRandom(seed)) { Tuning = tuning };
            var brain = new FactionBrain();
            DateTime start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            world.UtcNow = start;
            Dictionary<string, Personality> ps = Program.BuildPersonalities();
            List<(FactionState st, Personality p)> factions = Program.BuildStationShell(world, ps, seed, 6);
            NewsScenario.AddPirates(world, ps, factions, seed, tuning);
            world.DensifyTopology(true);
            var states = factions.Select(f => f.st).ToList();

            ShockEngine engine = null;
            StagnationIndex index = null;
            if (withEngine)
            {
                engine = new ShockEngine();
                engine.Load(null, tuning, seed);
                if (engineMode == EngineMode.Armed)
                {
                    int discarded;
                    engine.Arm(ShockEffectClass.Modifiers, start, tuning, "sim", out discarded);
                }
                engine.Attach(world);
                if (trace && print) engine.Trace = line => Console.WriteLine(Stamp(world.UtcNow, start) + "  " + line);
            }
            else index = new StagnationIndex();
            NewsDesk desk = engineMode == EngineMode.Armed ? new NewsDesk() : null;
            var newsInputs = new NewsInputs();
            var result = new Result();
            var inputs = new ShockInputs();
            var beats = new List<Beat>();
            var decisions = new StringBuilder();
            DateTime nextBeat = start;
            int ticks = weeks * (int)(TimeSpan.FromDays(7).Ticks / TickSpan.Ticks);

            if (print)
            {
                Console.WriteLine("=== shocks, seed " + seed.ToString(Inv) + ", " + weeks.ToString(Inv) + " week(s), mode "
                                  + engineMode.ToString().ToLowerInvariant() + (skirmish ? ", skirmish" : "") + ", "
                                  + factions.Count.ToString(Inv) + " factions: "
                                  + string.Join(" ", factions.Select(f => f.st.Tag + "(" + f.st.PersonalityId + ")")) + " ===");
                Console.WriteLine("beat " + tuning.ShockBeatMinutes.ToString("0.#", Inv) + " min, window "
                                  + tuning.ShockWindowHours.ToString("0.#", Inv) + " h, trigger "
                                  + tuning.ShockTriggerIndex.ToString("0.00", Inv) + ", turbulence line "
                                  + tuning.ShockTurbulenceLine.ToString("0.00", Inv));
                Console.WriteLine();
            }

            for (int tick = 1; tick <= ticks; tick++)
            {
                world.UtcNow = world.UtcNow.Add(TickSpan);
                world.AccrueIncome();

                foreach (var f in factions)
                {
                    if (FactionLifecycle.IsDormant(f.st, world.UtcNow)) continue;
                    Decision d = brain.Think(f.st, f.p, world, new SeededRandom(f.st.RngSeed + tick), tuning);
                    inputs.OnDecision(f.st.Tag, d.Intent.Kind);
                    decisions.Append(tick).Append(' ').Append(f.st.Tag).Append(' ').Append(d.Intent.Kind)
                             .Append(' ').Append(d.Intent.TargetNodeId).Append('\n');
                    if (Program.IsFleetAction(d.Intent.Kind) && !string.IsNullOrEmpty(d.Intent.TargetNodeId)
                        && d.Intent.Cost <= world.GetTreasury(f.st.Tag))
                    {
                        world.Spend(f.st.Tag, d.Intent.Cost);
                        f.st.PendingFleets.Add(PendingFleetResolver.CreatePending(
                            d.Intent.Kind, f.st.Tag, d.Intent, world, tuning, immediate: false));
                    }
                    else Program.Enact(world, tuning, f.st, d);
                }

                if (skirmish && tick % NewsScenario.SkirmishEveryTicks == 0)
                    NewsScenario.DispatchSkirmish(world, tuning, factions, skirmishRng);

                PendingFleetResolver.ResolveArrivals(states, world, tuning, new SeededRandom(seed + tick), new List<string>(), null);

                var hoardStrain = HoardStrain.Evaluate(states, world, tuning, null);
                world.ClearHoldingCostCharges();
                foreach (var f in factions) { Diplomacy.Drift(f.st, f.p, world, tuning, hoardStrain); Diplomacy.AccrueFatigue(f.st, world, tuning); }
                Diplomacy.ApplyIncidents(states, world, tuning);
                FactionEventLog.Drain(states, world, tuning.RecentEventCap);
                MoneyLedger.Drain(states, world, tuning.MoneyLedgerCap, tuning.MoneyLedgerHours);
                Diplomacy.ProcessProposals(states, world, tuning, null, null);

                foreach (SpatialNode n in world.Graph.Nodes.Values)
                    if (n != null && n.OwnerFactionTag != null && n.OwnerFactionTag != NeutralFaction.Tag
                        && !Resurgence.IsResurgent(n.OwnerFactionTag, tuning))
                        n.LastReinforcedUtc = world.UtcNow;
                world.DecayInfluence(tuning.HoldDecayForIntervalSeconds(TickSpan.TotalSeconds),
                                     tuning.PlayerHoldDecayForIntervalSeconds(TickSpan.TotalSeconds),
                                     null, TickSpan.TotalSeconds);
                world.DecayThreat(tuning.ThreatDecayForIntervalSeconds(TickSpan.TotalSeconds));

                FactionLifecycle.Step(states, world, tuning, null, null, null);

                StagnationReading reading = null;
                if (engine != null)
                {
                    engine.Step(states, world, tuning, inputs);
                    foreach (string line in engine.LastLines)
                    {
                        if (line.StartsWith("STAGNATION", StringComparison.Ordinal)) reading = engine.Latest;
                        else if (trace && print) Console.WriteLine(Stamp(world.UtcNow, start) + "  " + line);
                    }
                    if (desk != null)
                    {
                        result.Notices += ShockStories.Submit(desk, engine.LastNotices, states);
                        foreach (NewsItem item in desk.Step(states, world, tuning, newsInputs))
                        {
                            if (!IsShockHeadline(item)) continue;
                            result.Headlines.Add(item);
                            if (trace && print) Console.WriteLine(HeadlineLine(item, start));
                        }
                    }
                }
                else
                {
                    index.Observe(inputs, world.UtcNow, tuning);
                    inputs.Clear();
                    if (!index.HasBaseline) index.TakeBaseline(states, world, tuning);
                    if (world.UtcNow >= nextBeat)
                    {
                        nextBeat = nextBeat.AddMinutes(Math.Max(1.0, tuning.ShockBeatMinutes));
                        reading = index.Sample(states, world, tuning);
                    }
                }
                if (reading != null)
                {
                    int week = (int)((world.UtcNow - start).TotalDays / 7.0);
                    if (week >= weeks) week = weeks - 1;
                    beats.Add(new Beat { Week = week, Reading = reading });
                    if (trace && print)
                        Console.WriteLine(Stamp(world.UtcNow, start) + "  " + ShockReport.StagnationLine(reading));
                }
            }

            result.Fingerprint = Fingerprint(states, world, decisions);
            List<double> all = beats.Select(b => b.Reading.S).Where(v => !double.IsNaN(v)).OrderBy(v => v).ToList();
            if (all.Count > 0)
            {
                result.P50 = Pct(all, 0.5);
                result.SMean = Mean(all);
                result.SP90 = Pct(all, 0.9);
                result.SAbove = all.Count(v => v > tuning.ShockTriggerIndex) / (double)all.Count;
            }
            List<double> allT = beats.Select(b => b.Reading.T).Where(v => !double.IsNaN(v)).OrderBy(v => v).ToList();
            if (allT.Count > 0)
            {
                result.TMean = Mean(allT);
                result.TP50 = Pct(allT, 0.5);
                result.TP90 = Pct(allT, 0.9);
                result.TAbove = allT.Count(v => v > tuning.ShockTurbulenceLine) / (double)allT.Count;
            }
            result.Alive = states.Count(st => !FactionLifecycle.IsDormant(st, world.UtcNow));
            result.Dormant = states.Count - result.Alive;
            result.LowestTreasury = states.Count == 0 ? 0 : states.Min(st => world.GetTreasury(st.Tag));
            if (engine != null)
            {
                foreach (ShockHistoryDoc h in engine.History)
                {
                    result.Shocks++;
                    if (!h.Dry) result.LiveShocks++;
                    if (h.Projection != null && h.Projection.Breaker != null) result.Breakers++;
                }
                foreach (ShockActiveDoc a in engine.Active)
                    if (a.Phase != ShockPhase.Brewing)
                    {
                        result.Shocks++;
                        if (!a.Dry) result.LiveShocks++;
                        if (a.Projection != null && a.Projection.Breaker != null) result.Breakers++;
                    }
            }
            if (!print) return result;

            if (trace) Console.WriteLine();
            Console.WriteLine("week  beats  S_mean S_p50  S_p90  S>trig  T_mean T_p90  T>line  churn  conc   mobil  stand  entro  bank   chg/wk xg/wk H      bits   idle");
            for (int w = 0; w < weeks; w++)
                Console.WriteLine(Row("w" + (w + 1).ToString("00", Inv), beats.Where(b => b.Week == w).ToList(), tuning));
            Console.WriteLine(Row("all", beats, tuning));
            if (engine != null) PrintWouldFire(engine, start, weeks, world.UtcNow);
            if (desk != null) PrintHeadlines(result, start);
            Console.WriteLine();
            Console.WriteLine("factions alive=" + states.Count(s => !FactionLifecycle.IsDormant(s, world.UtcNow)).ToString(Inv)
                              + " dormant=" + states.Count(s => FactionLifecycle.IsDormant(s, world.UtcNow)).ToString(Inv)
                              + " nodes_owned=" + world.Graph.Nodes.Values.Count(n => n != null && n.OwnerFactionTag != null).ToString(Inv)
                              + " lowest_treasury=" + states.Min(s => world.GetTreasury(s.Tag)).ToString(Inv)
                              + " bank_mode=" + (string.IsNullOrEmpty(world.LastPolicyMode) ? "-" : world.LastPolicyMode));
            return result;
        }

        /// <summary>The dry shocks the engine would have fired, per simulated week by kind and target,
        /// then totals by kind and by target, and how many a breaker would have cut short.</summary>
        private static void PrintWouldFire(ShockEngine engine, DateTime start, int weeks, DateTime now)
        {
            var rows = new List<(ShockKind kind, string target, DateTime at, bool dry, string breaker, int hulls)>();
            foreach (ShockHistoryDoc h in engine.History)
                rows.Add((h.Kind, h.Subjects != null && h.Subjects.Length > 0 ? h.Subjects[0] : "-", h.StartUtc, h.Dry,
                          h.Projection != null ? h.Projection.Breaker : null, h.Projection != null ? h.Projection.Hulls : 0));
            foreach (ShockActiveDoc a in engine.Active)
                if (a.Phase != ShockPhase.Brewing)
                    rows.Add((a.Kind, a.Subjects != null && a.Subjects.Length > 0 ? a.Subjects[0] : "-", a.OnsetUtc, a.Dry,
                              a.Projection != null ? a.Projection.Breaker : null, a.Projection != null ? a.Projection.Hulls : 0));
            Console.WriteLine();
            Console.WriteLine("shocks (dry and live): " + rows.Count.ToString(Inv) + ", " + rows.Count(r => !r.dry).ToString(Inv)
                              + " not dry; tension now " + engine.Tension.ToString("0.000", Inv)
                              + "; brewing " + engine.Active.Count(a => a.Phase == ShockPhase.Brewing).ToString(Inv));
            for (int w = 0; w < weeks; w++)
            {
                var inWeek = rows.Where(r => Math.Min(weeks - 1, (int)((r.at - start).TotalDays / 7.0)) == w).OrderBy(r => r.at).ToList();
                Console.WriteLine("w" + (w + 1).ToString("00", Inv) + "  " + inWeek.Count.ToString(Inv).PadLeft(2) + "  "
                                  + (inWeek.Count == 0 ? "-" : string.Join(", ", inWeek.Select(r => r.kind + ">" + r.target
                                      + (r.hulls > 0 ? "(" + r.hulls.ToString(Inv) + " hulls)" : "")
                                      + (r.breaker != null ? "[" + r.breaker + "]" : "")))));
            }
            Console.WriteLine("by kind:   " + (rows.Count == 0 ? "-" : string.Join(" ", rows.GroupBy(r => r.kind).OrderBy(g => (byte)g.Key)
                                                                         .Select(g => g.Key + "=" + g.Count().ToString(Inv)))));
            Console.WriteLine("by target: " + (rows.Count == 0 ? "-" : string.Join(" ", rows.GroupBy(r => r.target).OrderBy(g => g.Key, StringComparer.Ordinal)
                                                                         .Select(g => g.Key + "=" + g.Count().ToString(Inv)))));
            Console.WriteLine("breakers:  " + rows.Count(r => r.breaker != null).ToString(Inv));
        }

        /// <summary>True for an item one of the shock archetypes published.</summary>
        private static bool IsShockHeadline(NewsItem item)
        {
            return item.Archetype == NewsArchetype.ShockWarning || item.Archetype == NewsArchetype.ShockBegins
                   || item.Archetype == NewsArchetype.ShockEnds;
        }

        private static string HeadlineLine(NewsItem item, DateTime start)
        {
            return Stamp(item.Utc, start) + "  NEWS " + item.StoryKey + (item.Major ? " MAJOR" : "") + "  " + item.Headline
                   + (item.SourceName != null ? "  [" + item.SourceName + "]" : "");
        }

        /// <summary>The shock headlines the armed run's desk published, oldest first.</summary>
        private static void PrintHeadlines(Result r, DateTime start)
        {
            Console.WriteLine();
            Console.WriteLine("shock headlines: " + r.Headlines.Count.ToString(Inv) + " published of " + r.Notices.ToString(Inv) + " notices submitted");
            foreach (NewsItem item in r.Headlines) Console.WriteLine("  " + HeadlineLine(item, start));
        }

        private static string Row(string label, List<Beat> beats, FactionTuning t)
        {
            if (beats.Count == 0) return label.PadRight(6) + "0";
            List<double> s = beats.Select(b => b.Reading.S).Where(v => !double.IsNaN(v)).OrderBy(v => v).ToList();
            List<double> tt = beats.Select(b => b.Reading.T).OrderBy(v => v).ToList();
            int changes = beats.Sum(b => b.Reading.Changes ?? 0);
            int crossings = beats.Sum(b => b.Reading.Crossings ?? 0);
            double weeksCovered = beats.Count * Math.Max(1.0, t.ShockBeatMinutes) / (60.0 * 24.0 * 7.0);
            var sb = new StringBuilder();
            sb.Append(label.PadRight(6)).Append(beats.Count.ToString(Inv).PadRight(7))
              .Append(F(Mean(s))).Append(' ').Append(F(Pct(s, 0.5))).Append(' ').Append(F(Pct(s, 0.9))).Append(' ')
              .Append(F(s.Count == 0 ? double.NaN : s.Count(v => v > t.ShockTriggerIndex) / (double)s.Count)).Append("  ")
              .Append(F(Mean(tt))).Append(' ').Append(F(Pct(tt, 0.9))).Append(' ')
              .Append(F(tt.Count(v => v > t.ShockTurbulenceLine) / (double)tt.Count)).Append("  ");
            for (int i = 0; i < 6; i++)
                sb.Append(F(Mean(beats.Select(b => b.Reading.Stillness[i]).Where(v => v.HasValue).Select(v => v.Value).ToList()))).Append(' ');
            sb.Append((weeksCovered > 0 ? changes / weeksCovered : 0).ToString("0.0", Inv).PadLeft(6)).Append(' ')
              .Append((weeksCovered > 0 ? crossings / weeksCovered : 0).ToString("0.0", Inv).PadLeft(5)).Append(' ')
              .Append(F(Mean(beats.Where(b => b.Reading.Herfindahl.HasValue).Select(b => b.Reading.Herfindahl.Value).ToList()))).Append(' ')
              .Append(F(Mean(beats.Where(b => b.Reading.EntropyBits.HasValue).Select(b => b.Reading.EntropyBits.Value).ToList()))).Append(' ')
              .Append(F(Mean(beats.Where(b => b.Reading.IdleShare.HasValue).Select(b => b.Reading.IdleShare.Value).ToList())));
            return sb.ToString();
        }

        /// <summary>The run's end state and decision sequence, for the dry-purity comparison.</summary>
        private static string Fingerprint(List<FactionState> states, WorldModel world, StringBuilder decisions)
        {
            var sb = new StringBuilder();
            sb.Append(decisions);
            foreach (FactionState st in states)
            {
                sb.Append(st.Tag).Append(" treasury=").Append(world.GetTreasury(st.Tag))
                  .Append(" dormant=").Append(st.DormantUntilUtc.Ticks);
                foreach (var kv in st.Relations.OrderBy(k => k.Key, StringComparer.Ordinal))
                    sb.Append(' ').Append(kv.Key).Append('=').Append(kv.Value.ToString("R", Inv));
                sb.Append('\n');
            }
            foreach (SpatialNode n in world.Graph.Nodes.Values.OrderBy(x => x.Id, StringComparer.Ordinal))
                sb.Append(n.Id).Append(' ').Append(n.OwnerFactionTag).Append(' ').Append(n.HoldStrength.ToString("R", Inv)).Append('\n');
            return sb.ToString();
        }

        private static string Stamp(DateTime now, DateTime start)
        {
            TimeSpan at = now - start;
            return "d" + ((int)at.TotalDays + 1).ToString("00", Inv) + " " + now.ToString("HH:mm", Inv);
        }

        private static double Mean(List<double> v) { return v.Count == 0 ? double.NaN : v.Average(); }

        private static double Pct(List<double> sorted, double q)
        {
            if (sorted.Count == 0) return double.NaN;
            int i = (int)Math.Round(q * (sorted.Count - 1));
            return sorted[Math.Max(0, Math.Min(sorted.Count - 1, i))];
        }

        private static string F(double v) { return double.IsNaN(v) ? "  -   " : v.ToString("0.000", Inv).PadLeft(6); }
    }
}
