using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Factions.Core;

namespace Factions.Sim
{
    /// <summary>
    /// <c>news &lt;seed&gt; &lt;ticks&gt; [--trace]</c>: the knowledge scenario's station-shell world
    /// (six factions) plus the resurgent pirate faction, run with the news desk attached, printing every
    /// broadcast with simulated time, score and story key, then a summary. <c>--trace</c> adds every
    /// candidate and why it was not published. The balancing tool for the desk's defaults.
    ///
    /// <para>One tick is five minutes, the default news beat, so each tick is one beat. Fleet actions
    /// fly through the real resolver; every other action enacts instantly. Hold is maintained for
    /// every faction except the pirates, as the knowledge run does (the sim has no manager layer to
    /// reinforce it), so the pirates' ground decays and they are routed and return on their own
    /// clock.</para>
    /// </summary>
    internal static class NewsScenario
    {
        private static TimeSpan TickSpan = TimeSpan.FromMinutes(5);

        public static int Run(int seed, int ticks, bool trace, int tickMinutes, bool skirmish, bool trends = false)
        {
            var skirmishRng = new SeededRandom(seed ^ 0x51C1);
            TickSpan = TimeSpan.FromMinutes(Math.Max(1, tickMinutes));
            FactionTuning tuning = Program.LoadSimTuning();
            var world = new WorldModel(new SeededRandom(seed)) { Tuning = tuning };
            var brain = new FactionBrain();
            DateTime start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            world.UtcNow = start;
            Dictionary<string, Personality> ps = Program.BuildPersonalities();

            List<(FactionState st, Personality p)> factions = Program.BuildStationShell(world, ps, seed, 6);
            AddPirates(world, ps, factions, seed, tuning);
            world.DensifyTopology(true);
            var states = factions.Select(f => f.st).ToList();

            var desk = new NewsDesk();
            var inputs = new NewsInputs();
            TrendProbe probe = trends ? TrendProbe.Create(world, states, tuning) : null;
            if (trace) desk.Trace = line => Console.WriteLine("            " + line);

            Console.WriteLine("=== news, seed " + seed + ", " + ticks + " ticks of " + (int)TickSpan.TotalMinutes
                              + " min (" + (ticks * TickSpan.TotalHours).ToString("0.0", CultureInfo.InvariantCulture)
                              + " h), " + factions.Count + " factions: "
                              + string.Join(" ", factions.Select(f => f.st.Tag + "(" + f.st.PersonalityId + ")")) + " ===");
            Console.WriteLine("budget " + tuning.NewsPerHourMax.ToString(CultureInfo.InvariantCulture) + "/h, burst "
                              + tuning.NewsBurst.ToString(CultureInfo.InvariantCulture) + ", beat "
                              + tuning.NewsBeatSeconds.ToString(CultureInfo.InvariantCulture) + " s, major >= "
                              + tuning.NewsMajorScore.ToString(CultureInfo.InvariantCulture));
            if (probe != null) Console.WriteLine(probe.Describe());
            Console.WriteLine();

            var published = new List<NewsItem>();
            var eventKinds = new SortedDictionary<string, int>(StringComparer.Ordinal);
            var actions = new SortedDictionary<string, int>(StringComparer.Ordinal);
            for (int tick = 1; tick <= ticks; tick++)
            {
                world.UtcNow = world.UtcNow.Add(TickSpan);
                world.AccrueIncome();

                foreach (var f in factions)
                {
                    if (FactionLifecycle.IsDormant(f.st, world.UtcNow)) continue;
                    Decision d = brain.Think(f.st, f.p, world, new SeededRandom(f.st.RngSeed + tick), tuning);
                    Bump(actions, d.Intent.Kind.ToString());
                    if (Program.IsFleetAction(d.Intent.Kind) && !string.IsNullOrEmpty(d.Intent.TargetNodeId)
                        && d.Intent.Cost <= world.GetTreasury(f.st.Tag))
                    {
                        world.Spend(f.st.Tag, d.Intent.Cost);
                        f.st.PendingFleets.Add(PendingFleetResolver.CreatePending(
                            d.Intent.Kind, f.st.Tag, d.Intent, world, tuning, immediate: false));
                    }
                    else Program.Enact(world, tuning, f.st, d);
                }

                if (skirmish && tick % SkirmishEveryTicks == 0) DispatchSkirmish(world, tuning, factions, skirmishRng);

                PendingFleetResolver.ResolveArrivals(states, world, tuning, new SeededRandom(seed + tick), new List<string>(), null);

                // The host's diplomacy pass, with the desk's copy of the pending events taken before the
                // drain clears them.
                var hoardStrain = HoardStrain.Evaluate(states, world, tuning, null);
                world.ClearHoldingCostCharges();
                foreach (var f in factions) { Diplomacy.Drift(f.st, f.p, world, tuning, hoardStrain); Diplomacy.AccrueFatigue(f.st, world, tuning); }
                if (probe != null) probe.Apply(world, states, world.UtcNow - start);
                Diplomacy.ApplyIncidents(states, world, tuning);
                inputs.CapturePending(world);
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

                FactionLifecycle.Step(states, world, tuning, inputs.OnConquered, inputs.OnResurgence, null);

                foreach (FactionEvent e in inputs.Events) Bump(eventKinds, e.Kind.ToString());
                foreach (ResurgenceEvent e in inputs.Resurgence) Bump(eventKinds, "Resurgence." + e.Kind);
                foreach (string c in inputs.Conquered) Bump(eventKinds, "Lifecycle.Conquered");

                IList<NewsItem> now = desk.Step(states, world, tuning, inputs);
                for (int i = 0; i < now.Count; i++)
                {
                    published.Add(now[i]);
                    Console.WriteLine(Line(now[i], start));
                }
                NewsDigest digest = desk.TakeDigest(world.UtcNow);
                if (digest != null) Console.WriteLine("--- digest: " + digest.Items + " broadcast(s) ---\n" + DiscordMessage.Digest(digest));
            }

            Summary(desk, published, start, world.UtcNow, ticks);
            Console.WriteLine("inputs seen: " + string.Join("  ", eventKinds.Select(kv => kv.Key + "=" + kv.Value)));
            Console.WriteLine("actions chosen: " + string.Join("  ", actions.Select(kv => kv.Key + "=" + kv.Value)));
            return 0;
        }

        internal const int SkirmishEveryTicks = 6;
        private static readonly ActionKind[] SkirmishKinds = { ActionKind.Raid, ActionKind.Conquer, ActionKind.Raid, ActionKind.Conquer };

        /// <summary>
        /// The scripted fleet driver behind <c>skirmish</c>: one attack fleet every
        /// <see cref="SkirmishEveryTicks"/> ticks, from a random faction at the nearest foreign station,
        /// flown and resolved by the real resolver. The sim has no manager layer, and that layer is
        /// what turns a brain's Campaign into fleets, so without this the world fights no battles at all.
        /// It is a probe, not organic traffic: the desk's reaction is real, the war is not.
        /// </summary>
        internal static void DispatchSkirmish(WorldModel world, FactionTuning tuning,
                                             List<(FactionState st, Personality p)> factions, SeededRandom rng)
        {
            FactionState attacker = factions[(int)(rng.NextDouble() * factions.Count) % factions.Count].st;
            if (FactionLifecycle.IsDormant(attacker, world.UtcNow)) return;
            SpatialNode home = null, target = null;
            double best = double.MaxValue;
            var owned = world.Graph.OwnedBy(attacker.Tag).ToList();
            if (owned.Count == 0) return;
            foreach (SpatialNode o in owned)
                foreach (SpatialNode n in world.Graph.Nodes.Values)
                {
                    if (n == null || n.OwnerFactionTag == null || n.OwnerFactionTag == attacker.Tag
                        || n.OwnerFactionTag == NeutralFaction.Tag) continue;
                    double d = Sensing.DistanceSquared(o.Position, n.Position);
                    if (d < best) { best = d; home = o; target = n; }
                }
            if (target == null) return;
            ActionKind kind = SkirmishKinds[(int)(rng.NextDouble() * SkirmishKinds.Length) % SkirmishKinds.Length];
            var intent = new FactionIntent { Kind = kind, TargetNodeId = target.Id, TargetFactionTag = target.OwnerFactionTag, Cost = 0 };
            attacker.PendingFleets.Add(PendingFleetResolver.CreatePending(kind, attacker.Tag, intent, world, tuning,
                immediate: false, overrideOriginNodeId: home.Id));
        }

        /// <summary>
        /// The scripted level driver behind <c>trends</c>: it writes the levels the trend detectors read,
        /// on a fixed timeline, so a world that fights no battles still shows every trend archetype,
        /// ongoing items and a turn of the tide. A probe like <c>skirmish</c>: the desk's reaction is
        /// real, the levels are not.
        /// <list type="bullet">
        /// <item>hoard: the hoarder's share climbs to 0.6 by day 2, holds to day 4, falls to 0.05 by day 5.5;</item>
        /// <item>war: the pair exchange blows from hour 3; fatigue from hour 12 (the war-weary story follows);
        /// the second side takes a station every 8 h on days 2-3, the first takes them back every 6 h from
        /// the start of day 4 to the middle of day 6 (the tide); a truce at the end of day 6;</item>
        /// <item>standing: a third pair sours on day 1, thaws on day 3, and warms on days 4-5; the same pair
        /// trades every 30 minutes on days 4-5.5 (trade ties);</item>
        /// <item>piracy: the pirates raid hourly on days 1-2.5, every 30 minutes to day 3.5, every 90
        /// minutes to day 4.5 (half of those stopped by the standing pair's first faction), then stop;</item>
        /// <item>insolvent: a sixth faction is pinned at the insolvency floor from day 1.5 to day 4, then
        /// climbs past the recovery line by day 5;</item>
        /// <item>fortunes: the hoarder takes three stations from the standing pair's first faction at
        /// day 6.25.</item>
        /// </list>
        /// The script writes after the diplomacy pass each tick, so drift and fatigue accrual do not undo it.
        /// </summary>
        private sealed class TrendProbe
        {
            private string _hoarder, _p, _q, _r, _s, _broke, _pirate;

            public static TrendProbe Create(WorldModel world, List<FactionState> states, FactionTuning tuning)
            {
                var npc = states.Where(s => !Resurgence.IsResurgent(s.Tag, tuning)).Select(s => s.Tag).ToList();
                if (npc.Count < 5) return null;
                // The war pair: the two most pressed on each other, so the border story can open as a dispute.
                string bp = npc[1], bq = npc[2];
                double best = -1;
                for (int i = 1; i < npc.Count; i++)
                    for (int j = i + 1; j < npc.Count; j++)
                    {
                        double level = Math.Min(world.Influence.Pressure(npc[i], npc[j]), world.Influence.Pressure(npc[j], npc[i]));
                        if (level > best) { best = level; bp = npc[i]; bq = npc[j]; }
                    }
                var rest = npc.Where(t => t != npc[0] && t != bp && t != bq).ToList();
                string pirate = states.Where(s => Resurgence.IsResurgent(s.Tag, tuning)).Select(s => s.Tag).FirstOrDefault();
                return new TrendProbe
                {
                    _hoarder = npc[0], _p = bp, _q = bq, _r = rest[0], _s = rest[1],
                    _broke = rest.Count > 2 ? rest[2] : null, _pirate = pirate,
                };
            }

            public string Describe()
            {
                return "trend probe: hoarder " + _hoarder + ", war " + _p + "/" + _q + ", standing and trade " + _r + "/" + _s
                       + ", insolvent " + (_broke ?? "-") + ", pirates " + (_pirate ?? "-");
            }

            public void Apply(WorldModel world, List<FactionState> states, TimeSpan elapsed)
            {
                double h = elapsed.TotalHours, d = elapsed.TotalDays;
                FactionState p = states.First(x => x.Tag == _p), q = states.First(x => x.Tag == _q);
                FactionState r = states.First(x => x.Tag == _r), s = states.First(x => x.Tag == _s);

                // Hoard.
                if (h >= 6)
                {
                    double share = d < 2 ? 0.15 + 0.45 * (h - 6) / 42.0 : d < 4 ? 0.6 : d < 5.5 ? 0.6 - 0.55 * (d - 4) / 1.5 : 0.05;
                    long others = states.Where(x => x.Tag != _hoarder).Sum(x => Math.Max(0L, world.GetTreasury(x.Tag)));
                    world.SetTreasury(_hoarder, (long)(share / (1.0 - share) * others));
                }

                // War.
                if (d < 6)
                {
                    if (h >= 3) { p.LastHostileActUtc[_q] = world.UtcNow; q.LastHostileActUtc[_p] = world.UtcNow; }
                    p.Relations[_q] = -0.6; q.Relations[_p] = -0.6;
                    if (h >= 12)
                    {
                        double days = (h - 12) / 24.0;
                        p.Fatigue[_q] = Math.Min(0.9, 0.06 + 0.16 * days);
                        q.Fatigue[_p] = Math.Min(0.9, 0.06 + 0.10 * days);
                    }
                    bool tick8 = Math.Abs(h % 8.0) < 1e-6, tick6 = Math.Abs(h % 6.0) < 1e-6;
                    if (d >= 1 && d < 3 && tick8) Take(world, _q, _p);
                    if (d >= 3 && d < 5.5 && tick6) Take(world, _p, _q);
                }
                else if (Math.Abs(d - 6) < 1e-6)
                {
                    p.TruceUntil[_q] = world.UtcNow.AddDays(3); q.TruceUntil[_p] = world.UtcNow.AddDays(3);
                }
                if (d >= 6) { p.Fatigue.Remove(_q); q.Fatigue.Remove(_p); }

                // Standing, and trade between the same pair while they are warm.
                double rel = d >= 1 && d < 3 ? -0.6 : d >= 4 && d < 5.5 ? 0.6 : 0.0;
                r.Relations[_s] = rel; s.Relations[_r] = rel;
                if (d >= 4 && d < 5.5 && Every(h, 0.5)) world.RecordEvent(FactionEventKind.TradeResolved, _r, _s, null, 1000);

                // Piracy.
                if (_pirate != null && d >= 1 && d < 4.5)
                {
                    double every = d < 2.5 ? 1.0 : d < 3.5 ? 0.5 : 1.5;
                    if (Every(h, every))
                    {
                        bool stopped = d >= 3.5 && ((int)Math.Round(h / every)) % 2 == 0;
                        world.RecordEvent(stopped ? FactionEventKind.RaidRepelled : FactionEventKind.RaidResolved,
                            _pirate, stopped ? _r : _q, null);
                    }
                }

                // Insolvent.
                if (_broke != null && d >= 1.5 && d < 5.25)
                {
                    double enter, exit;
                    if (InsolventStoryDetector.Thresholds(world.Tuning, out enter, out exit))
                    {
                        double headroom = d < 4 ? 0.0 : 1.2 * exit * Math.Min(1.0, d - 4);
                        world.SetTreasury(_broke, world.Tuning.InsolvencyFloor + (long)headroom);
                    }
                }

                // Fortunes.
                if (Math.Abs(d - 6.25) < 1e-6) for (int i = 0; i < 3; i++) Take(world, _hoarder, _r);
            }

            /// <summary>Whether hour <paramref name="h"/> falls on a multiple of <paramref name="every"/> hours.</summary>
            private static bool Every(double h, double every)
            {
                double k = h / every;
                return Math.Abs(k - Math.Round(k)) < 1e-6;
            }

            private static void Take(WorldModel world, string winner, string loser)
            {
                SpatialNode n = world.Graph.OwnedBy(loser).OrderBy(x => x.Id, StringComparer.Ordinal).FirstOrDefault();
                if (n == null || world.Graph.OwnedBy(loser).Count() <= 1) return;
                n.OwnerFactionTag = winner;
                world.RecordEvent(FactionEventKind.NodeConquered, winner, loser, n.Id);
            }
        }

        /// <summary>The resurgent faction: two weak stations inside the shell.</summary>
        internal static void AddPirates(WorldModel world, Dictionary<string, Personality> ps,
                                       List<(FactionState st, Personality p)> factions, int seed, FactionTuning tuning)
        {
            if (tuning.ResurgentTags == null || tuning.ResurgentTags.Length == 0) return;
            string tag = tuning.ResurgentTags[0];
            var rng = new SeededRandom(seed ^ 0x5A17);
            for (int i = 0; i < 2; i++)
            {
                var pos = new Vec3((rng.NextDouble() - 0.5) * 400.0, (rng.NextDouble() - 0.5) * 80.0, (rng.NextDouble() - 0.5) * 400.0);
                // Engine-style ids, not scan-backed: their hold decays, so the pirates can be routed.
                SpatialNode n = world.Graph.Add(pos, 0.3 + rng.NextDouble() * 0.3, "N9" + i.ToString("00", CultureInfo.InvariantCulture));
                n.OwnerFactionTag = tag;
                n.HoldStrength = 0.5;
            }
            world.SetTreasury(tag, 150000);
            factions.Add((new FactionState { Tag = tag, PersonalityId = "raider", RngSeed = seed + 97 }, ps["raider"]));
        }

        private static void Bump(SortedDictionary<string, int> tally, string key)
        {
            int n;
            tally.TryGetValue(key, out n);
            tally[key] = n + 1;
        }

        private static string Line(NewsItem item, DateTime start)
        {
            TimeSpan at = item.Utc - start;
            return "d" + ((int)at.TotalDays + 1).ToString("00", CultureInfo.InvariantCulture)
                   + " " + item.Utc.ToString("HH:mm", CultureInfo.InvariantCulture)
                   + "  #" + item.Id.ToString(CultureInfo.InvariantCulture).PadLeft(3)
                   + (item.Major ? "  MAJOR " : "        ")
                   + item.Score.ToString("0.000", CultureInfo.InvariantCulture)
                   + "  " + item.StoryKey.PadRight(30)
                   + "  " + item.Headline
                   + (item.SourceName != null ? "  [" + item.SourceName + (item.Claim ? ", claim" : "") + "]" : "");
        }

        private static void Summary(NewsDesk desk, List<NewsItem> items, DateTime start, DateTime end, int ticks)
        {
            double hours = Math.Max(1e-9, (end - start).TotalHours);
            NewsDeskStats s = desk.Stats;

            // Longest silence, counting from the start and to the end of the run.
            TimeSpan longest = TimeSpan.Zero;
            DateTime prev = start;
            foreach (NewsItem i in items)
            {
                if (i.Utc - prev > longest) longest = i.Utc - prev;
                prev = i.Utc;
            }
            if (end - prev > longest) longest = end - prev;

            // Busiest clock hour, the figure the cap bounds.
            int busiest = items.GroupBy(i => (long)((i.Utc - start).TotalHours)).Select(g => g.Count()).DefaultIfEmpty(0).Max();
            int distinct = items.Select(i => i.Headline).Distinct().Count();

            Console.WriteLine();
            Console.WriteLine("--- summary ---");
            Console.WriteLine("broadcasts=" + items.Count + " over " + hours.ToString("0.0", CultureInfo.InvariantCulture) + " h"
                              + "  per_hour=" + (items.Count / hours).ToString("0.00", CultureInfo.InvariantCulture)
                              + "  busiest_hour=" + busiest
                              + "  major=" + s.PublishedMajor
                              + "  distinct_headlines=" + distinct
                              + "  longest_silence_h=" + longest.TotalHours.ToString("0.0", CultureInfo.InvariantCulture));
            Console.WriteLine("candidates=" + s.Candidates + "  merged=" + s.Merged + "  expired=" + s.Expired
                              + "  dropped_queue_full=" + s.Dropped + "  rejected=" + s.Rejected
                              + "  borrowed=" + s.Borrowed + "  standing=" + s.StandingTaken
                              + "  suppressed_recent=" + s.Suppressed + "  fed_to_war=" + s.Fed + "  superseded=" + s.Superseded
                              + "  baselined=" + s.Baselined
                              + "  open_stories=" + desk.Stories.All.Count(x => x.IsOpen));
            Console.WriteLine("by archetype: " + string.Join("  ",
                s.ByArchetype.OrderByDescending(kv => kv.Value).ThenBy(kv => (int)kv.Key)
                 .Select(kv => NewsArchetypes.Key(kv.Key) + "=" + kv.Value)));
            Console.WriteLine("by kind: " + string.Join("  ",
                items.GroupBy(i => i.Kind).OrderBy(g => (int)g.Key).Select(g => g.Key.ToString().ToLowerInvariant() + "=" + g.Count())));
        }
    }
}
