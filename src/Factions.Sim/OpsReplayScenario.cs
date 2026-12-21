using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using Factions.Core;
using Newtonsoft.Json;

namespace Factions.Sim
{
    /// <summary>The staged Operations sweep over a frozen data directory, driven frame by frame the
    /// way the host's scheduler drives it, with every other actor interleaved between its steps:
    /// <c>ops-replay &lt;dataDir&gt; model=&lt;production_model.json&gt; [hours=3] [seed=1]
    /// [cadence=starved|configured] [now=ISO] [frame=0.017] [stepsPerFrame=1] [out=&lt;dir&gt;] [label=..]
    /// [focus=&lt;TAG&gt;] [traceExtraction=&lt;TAG&gt;]</c>.
    ///
    /// <para>Loads brains, catalogue, planets, features and hull bills as <see cref="EconWeekScenario"/>
    /// does; the demand register starts empty, as on the host after a boot (it is not persisted). Each
    /// frame advances the clock by <c>frame</c> seconds, runs every other actor that is due, then one
    /// Operations step (<c>stepsPerFrame</c>): a sweep starts when the Operations interval has passed
    /// since the last one started. The other actors run whole: production, the yard, trade, fleets,
    /// the store, the global pass (influence snapshot, income, decay, store-only stock, lifecycle),
    /// the brain (one faction per unit, most overdue first), the flush (prunes the boards) and arrivals.
    /// <c>cadence=starved</c> runs them at the intervals production ran them at while the sweep
    /// starved the frame (arrivals 40 s, brain 60 s, fleet and flush 240 s, the rest 900 s, read
    /// from the forced-admission debts in production's perf.json); <c>configured</c> at tuning's.</para>
    ///
    /// <para>Prints one line per faction cycle attempt: when it ended, its steps and simulated seconds,
    /// whether it committed, and on a refusal the first read-set field (<see cref="OpsReadSet"/>, in the
    /// commit guard's order) that differed from the capture and the actor that last wrote it. The
    /// <c>out=</c> directory gets the cycle records, every write to a faction's read set, dropped
    /// effect groups (v0.767.0), and a summary with, per faction, the window length at which a cycle
    /// would commit half and a tenth of the time given the writes measured here.
    /// Nothing in the outcome reads the wall clock; <c>cpuMs</c> on a record is informational.
    /// Each committed cycle's own <c>OPS_TICK_PERF</c> line is printed as <c>PERF sweep=N ...</c>;
    /// <c>focus=</c> adds one <c>MINE sweep=N ...</c> line per Mine trip that faction flew, and
    /// <c>traceExtraction=</c> its <c>MINE_ORDER_SCAN</c> trace as <c>TRACE sweep=N ...</c>.</para>
    ///
    /// <para>Two limits. The Operations step rate is fixed (<c>stepsPerFrame</c>), not derived from the
    /// frame budget, so a run answers "at this rate"; the result turns on it (see FAC-714 for the rates
    /// measured on production). Fleet ids are derived from <see cref="string.GetHashCode()"/>, which
    /// .NET 9 randomizes per process, so two runs of one configuration can part after the first
    /// id-dependent decision (a dropped group whose minted id is taken, an id collision) and then
    /// differ in timing; each run is still internally consistent.</para>
    /// <para>Provenance: FAC-714.</para></summary>
    internal static class OpsReplayScenario
    {
        private sealed class ModelDoc
        {
            public double ProductivityBonus { get; set; }
            public Dictionary<string, MachineProfile> Profiles { get; set; }
            public Dictionary<string, List<ConversionRecipe>> Recipes { get; set; }
        }

        private sealed class Actor
        {
            public string Name;
            public double Interval;
            public double NextDue;
            public Action<double> Run;
        }

        private sealed class Attempt
        {
            public object Cycle;
            public string Faction;
            public int Sweep, Number, Steps, Demands, Fleets, Nodes;
            public double StartT;
            public long CpuTicks;
            public OpsReadSet Captured;
            public SortedDictionary<string, int> Phases = new SortedDictionary<string, int>(StringComparer.Ordinal);
        }

        private sealed class WriteEvent
        {
            public double T;
            public string Faction, Writer, FirstKey;
            public int Keys;
            public bool Structural;
        }

        internal static int Run(string[] args)
        {
            CultureInfo inv = CultureInfo.InvariantCulture;
            string dataDir = args.Length > 1 ? args[1] : null;
            if (string.IsNullOrEmpty(dataDir) || !Directory.Exists(dataDir))
            {
                Console.Error.WriteLine("Usage: ops-replay <dataDir> model=<production_model.json> [hours=3] [seed=1] [cadence=starved|configured] [now=ISO] [frame=0.017] [stepsPerFrame=1] [out=<dir>] [label=..] [traceExtraction=<TAG>] [focus=<TAG>]");
                return 1;
            }
            double hours = 3, frame = 0.017;
            int seed = 1, stepsPerFrame = 1;
            string cadence = "starved", modelPath = null, outDir = null, label = "run", traceTag = null, focusTag = null;
            DateTime now = new DateTime(2026, 12, 21, 10, 45, 0, DateTimeKind.Utc);
            foreach (string a in args)
            {
                if (a == null) continue;
                int eq = a.IndexOf('=');
                if (eq <= 0) continue;
                string k = a.Substring(0, eq), v = a.Substring(eq + 1);
                switch (k)
                {
                    case "hours": hours = double.Parse(v, inv); break;
                    case "frame": frame = double.Parse(v, inv); break;
                    case "seed": seed = int.Parse(v, inv); break;
                    case "stepsPerFrame": stepsPerFrame = Math.Max(1, int.Parse(v, inv)); break;
                    case "cadence": cadence = v; break;
                    case "model": modelPath = v; break;
                    case "out": outDir = v; break;
                    case "label": label = v; break;
                    case "traceExtraction": traceTag = v; break;
                    case "focus": focusTag = v; break;
                    case "now": now = DateTime.Parse(v, inv, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal); break;
                }
            }
            if (modelPath == null || !File.Exists(modelPath)) { Console.Error.WriteLine("model= is required"); return 1; }
            // traceExtraction=<TAG>: the faction's MINE_ORDER_SCAN lines (one per extraction order
            // walked, every candidate's outcome), as `factions debug extraction` logs them.
            // focus=<TAG>: the faction's MINE_DISPATCHED lines, one per Mine trip its cycles flew.
            if (traceTag != null) DebugTraces.Extraction = true;
            if (outDir != null) Directory.CreateDirectory(outDir);
            ModelDoc model = JsonConvert.DeserializeObject<ModelDoc>(File.ReadAllText(modelPath));

            // ---- load, as econ-week does ------------------------------------------------------------
            var store = new FactionStore(dataDir);
            List<IndexEntry> entries = store.LoadIndex();
            if (entries.Count == 0) { Console.Error.WriteLine("No faction index found at: " + dataDir); return 1; }
            FactionTuning tuning = Program.LoadSimTuning(dataDir);
            tuning.ProductionProductivityBonus = model.ProductivityBonus;
            tuning.MachineProfiles = new Dictionary<NodeCapabilityKind, MachineProfile>();
            if (model.Profiles != null)
                foreach (KeyValuePair<string, MachineProfile> kv in model.Profiles)
                {
                    NodeCapabilityKind cap;
                    if (Enum.TryParse(kv.Key, out cap)) tuning.MachineProfiles[cap] = kv.Value;
                }
            var capRecipes = new Dictionary<NodeCapabilityKind, List<ConversionRecipe>>();
            foreach (KeyValuePair<string, List<ConversionRecipe>> kv in model.Recipes)
            {
                NodeCapabilityKind cap;
                if (Enum.TryParse(kv.Key, out cap)) capRecipes[cap] = kv.Value;
            }
            CatalogueLoadStats catStats;
            SimFuelCatalogue catalogue = SimFuelCatalogue.Load(Path.Combine(dataDir, "prefab_catalogue.json"), out catStats);
            PlanetLoadStats planetStats;
            SimAbsolutePlanetCatalogue planets = SimAbsolutePlanetCatalogue.Load(Path.Combine(dataDir, "planets.json"), out planetStats);
            var world = new WorldModel(new SeededRandom(20261221 + seed)) { Tuning = tuning, PrefabCatalogue = catalogue, Planets = planets };
            string featurePath = Path.Combine(dataDir, WorldFeatureFile.FileName);
            if (File.Exists(featurePath))
            {
                string status;
                world.Features = new WorldFeaturePlacement(WorldFeatureFile.Parse(File.ReadAllText(featurePath), out status), planets);
            }
            world.UtcNow = now;
            string recipePath = Path.Combine(dataDir, "item_recipe_cache.json");
            if (File.Exists(recipePath)) world.Recipes = new GuardRosterScenario.CachedRecipes(recipePath);

            var states = new List<FactionState>();
            Dictionary<string, Personality> personalities = Program.BuildPersonalities();
            foreach (IndexEntry e in entries)
            {
                BrainDoc doc = store.LoadBrain(e.Tag);
                if (doc == null) continue;
                FactionState st = FactionStore.ApplyBrainDoc(doc, world.Graph, tuning.CampaignCooldown);
                world.SetTreasury(st.Tag, Math.Max(doc.Treasury, tuning.InsolvencyFloor));
                states.Add(st);
            }
            foreach (SpatialNode n in world.Graph.Nodes.Values)
            {
                if (n.LastReinforcedUtc == DateTime.MinValue) n.LastReinforcedUtc = world.UtcNow;
                string key;
                n.FeatureKey = world.Features.TryFeatureAt(n.Position, out key) ? key : null;
            }
            PendingFleetResolver.ReconcileAndResolveOnLoad(states, world, tuning, new SeededRandom(20261221 + seed), new List<string>(), null);
            foreach (FactionState st in states) HullRegistry.Refresh(st, world, tuning, null);
            world.ForeignMiningOn = FeatureSwitch.IsOn(FeatureSwitch.ForeignMining);
            world.MinePreemptionOn = FeatureSwitch.IsOn(FeatureSwitch.MinePreemption);
            world.FleetTrespassOn = FeatureSwitch.IsOn(FeatureSwitch.FleetTrespass);
            world.TransitStates = states;

            // ---- actors ---------------------------------------------------------------------------
            var spawner = new SimTransitSpawner();
            var brain = new FactionBrain();
            var oracle = new PriceOracle(world, tuning);
            var production = new ProductionManager(capRecipes, null, oracle);
            var ops = new OperationsManager();
            var shipyard = new ShipyardManager { CapabilityRecipes = capRecipes };
            var personalityByTag = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (FactionState st in states) personalityByTag[st.Tag] = st.PersonalityId;
            shipyard.PrefabListPicker = (role, factionTag) =>
            {
                string pid;
                personalityByTag.TryGetValue(factionTag ?? "", out pid);
                IReadOnlyList<string> names = catalogue.GetNamesForRole(role, PrefabFactionHint.Resolve(null, pid));
                if (names == null) return null;
                var priced = new List<string>(names.Count);
                foreach (string id in names)
                    if (world.Recipes != null && world.Recipes.GetRecipesFor("Prefab", id).GetEnumerator().MoveNext()) priced.Add(id);
                return priced;
            };
            var trade = new TradeManager(oracle);
            var fleets = new FleetManager();
            var stockMgr = new StoreStockManager(new NoStoreTypes("FCTM,UNKN"));
            oracle.RecomputeAll();
            var log = new List<string>();
            int arrivalsRuns = 0;
            double factionTick = tuning.FactionTickIntervalSeconds > 0 ? tuning.FactionTickIntervalSeconds : 60.0;
            foreach (FactionState st in states) st.NextTickRealUtc = now;

            bool starved = cadence != "configured";
            Func<double, double, double> pick = (starvedSeconds, configuredSeconds) => starved ? starvedSeconds : configuredSeconds;
            double opsInterval = Positive(tuning.OpsIntervalSeconds, 10.0);
            var actors = new List<Actor>
            {
                new Actor { Name = "prod", Interval = pick(900, tuning.ProductionIntervalSecondsOrDefault()),
                    Run = t => production.Tick(states, world, tuning, log) },
                new Actor { Name = "yard", Interval = pick(900, Positive(tuning.ShipyardIntervalSeconds, 60)),
                    Run = t => shipyard.Tick(states, world, tuning, log) },
                new Actor { Name = "fleet", Interval = pick(240, Positive(tuning.FleetIntervalSeconds, 1)),
                    Run = t => fleets.Tick(states, world, tuning, log) },
                new Actor { Name = "trade", Interval = pick(900, Positive(tuning.TradeIntervalSeconds, 60)),
                    Run = t => trade.Tick(states, world, tuning, log) },
                new Actor { Name = "stock", Interval = pick(900, Positive(tuning.StoreStockIntervalSeconds, 60)),
                    Run = t => stockMgr.Tick(states, world, tuning, log) },
                new Actor { Name = "globalPass", Interval = pick(900, Positive(tuning.GlobalPassIntervalSeconds, 30)),
                    Run = t =>
                    {
                        double interval = starved ? 900 : Positive(tuning.GlobalPassIntervalSeconds, 30);
                        world.BeginInfluenceSnapshotBuild();
                        while (!world.AdvanceInfluenceSnapshotBuild()) { }
                        world.CommitInfluenceSnapshotBuild();
                        world.AccrueIncome(states);
                        world.DecayInfluence(tuning.HoldDecayForIntervalSeconds(interval),
                                             tuning.PlayerHoldDecayForIntervalSeconds(interval), states, interval);
                        world.DecayThreat(tuning.ThreatDecayForIntervalSeconds(interval));
                        StoreOnlyStock.MintAll(world.Graph.Nodes.Values, tuning, world.UtcNow);
                        FactionLifecycle.Step(states, world, tuning, null);
                        oracle.RecomputeAll();
                    } },
                new Actor { Name = "brain", Interval = pick(60, factionTick / Math.Max(1, states.Count)),
                    Run = t =>
                    {
                        for (int skipped = 0; skipped < 16; skipped++)
                        {
                            int index;
                            if (!FactionTickSelection.TryPickMostOverdue(states, world.UtcNow, out index)) return;
                            FactionState st = states[index];
                            st.NextTickRealUtc = world.UtcNow.AddSeconds(factionTick);
                            if (FactionLifecycle.IsDormant(st, world.UtcNow) || FactionLifecycle.IsAutonomyDisabled(st)) continue;
                            Personality p;
                            if (!personalities.TryGetValue(st.PersonalityId ?? "default", out p)) p = personalities["default"];
                            var rng = new SeededRandom(unchecked(st.RngSeed + (int)world.UtcNow.Ticks + seed));
                            Decision d = brain.Think(st, p, world, rng, tuning);
                            Program.EnactLive(world, tuning, st, d, spawner);
                            return;
                        }
                    } },
                new Actor { Name = "flush", Interval = pick(240, Positive(tuning.FlushEveryRealSeconds, 30)),
                    Run = t => { world.Demand.Prune(world.UtcNow); world.Investments.Prune(world.UtcNow); } },
                new Actor { Name = "arrivals", Interval = pick(40, Positive(tuning.ArrivalsIntervalSeconds, 10)),
                    Run = t =>
                    {
                        arrivalsRuns++;
                        PendingFleetResolver.ResolveArrivals(states, world, tuning,
                            new SeededRandom(unchecked(seed * 1103515245 + arrivalsRuns * 7919)), new List<string>(), null);
                    } },
            };
            // Staggered as the host's registration staggers them, so equal intervals do not co-land.
            for (int i = 0; i < actors.Count; i++) actors[i].NextDue = i * 0.037;

            // ---- the Operations seam: one StepSweepOnce per call, by reflection -----------------------
            const BindingFlags NP = BindingFlags.NonPublic | BindingFlags.Instance;
            MethodInfo stepOnce = typeof(OperationsManager).GetMethod("StepSweepOnceForTesting", NP);
            FieldInfo sweepField = typeof(OperationsManager).GetField("_sweep", NP);
            if (stepOnce == null || sweepField == null) { Console.Error.WriteLine("OperationsManager has no step seam"); return 1; }
            bool structuralGuard = typeof(OperationsCycleCommitGuard).GetMethod("SetClaimBaseline") != null;
            Func<string, bool> guardKeys = structuralGuard ? (Func<string, bool>)OpsReadSet.IsStructural : null;

            StreamWriter cyclesOut = outDir != null ? new StreamWriter(Path.Combine(outDir, "cycles.tsv"), false) : null;
            StreamWriter writesOut = outDir != null ? new StreamWriter(Path.Combine(outDir, "writes.tsv"), false) : null;
            StreamWriter droppedOut = outDir != null ? new StreamWriter(Path.Combine(outDir, "dropped.tsv"), false) : null;
            if (cyclesOut != null) cyclesOut.WriteLine("label\tcadence\tsweep\tfaction\tattempt\tstartS\tendS\tsteps\tsimSeconds\tresult\tfirstField\twriter\twriterS\tchangedKeys\twriters\tdemands\tfleets\tnodes\tdropped\tcpuMs\tphases");
            if (writesOut != null) writesOut.WriteLine("tS\tfaction\twriter\tkeys\tfirstKey\tstructural");
            if (droppedOut != null) droppedOut.WriteLine("sweep\tfaction\tsignature");

            Console.WriteLine("=== ops-replay " + label + " seed " + seed + " cadence " + cadence + " hours " + hours.ToString(inv)
                + " frame " + frame.ToString(inv) + "s stepsPerFrame " + stepsPerFrame + " now " + now.ToString("yyyy-MM-ddTHH:mm:ssZ", inv)
                + " guard " + (structuralGuard ? "structural" : "full") + " ===");
            var intervals = new StringBuilder("intervals ops=" + opsInterval.ToString(inv));
            foreach (Actor a in actors) intervals.Append(' ').Append(a.Name).Append('=').Append(a.Interval.ToString("0.###", inv));
            Console.WriteLine(intervals.ToString());
            var roster = new StringBuilder("roster");
            foreach (FactionState st in states)
                roster.Append(' ').Append(st.Tag).Append(FactionLifecycle.IsDormant(st, now) ? "(dormant)" : "");
            Console.WriteLine(roster.ToString());

            // Per-faction last capture of the read set, for the write log and the last-writer map.
            var lastSeen = new Dictionary<string, OpsReadSet>(StringComparer.Ordinal);
            var lastWriter = new Dictionary<string, Dictionary<string, KeyValuePair<string, double>>>(StringComparer.Ordinal);
            var writes = new List<WriteEvent>();
            foreach (FactionState st in states)
            {
                lastSeen[st.Tag] = OpsReadSet.Capture(st, world);
                lastWriter[st.Tag] = new Dictionary<string, KeyValuePair<string, double>>(StringComparer.Ordinal);
            }
            Action<string, double, FactionState> observe = (writer, t, only) =>
            {
                foreach (FactionState st in states)
                {
                    if (only != null && st != only) continue;
                    OpsReadSet nowSet = OpsReadSet.Capture(st, world);
                    List<string> changed = lastSeen[st.Tag].Changed(nowSet);
                    lastSeen[st.Tag] = nowSet;
                    if (changed.Count == 0) continue;
                    Dictionary<string, KeyValuePair<string, double>> lw = lastWriter[st.Tag];
                    bool structural = false;
                    foreach (string k in changed)
                    {
                        lw[k] = new KeyValuePair<string, double>(writer, t);
                        if (OpsReadSet.IsStructural(k)) structural = true;
                    }
                    var ev = new WriteEvent { T = t, Faction = st.Tag, Writer = writer, FirstKey = changed[0], Keys = changed.Count, Structural = structural };
                    writes.Add(ev);
                    if (writesOut != null)
                        writesOut.WriteLine(t.ToString("0.000", inv) + "\t" + st.Tag + "\t" + writer + "\t" + changed.Count + "\t" + changed[0] + "\t" + (structural ? 1 : 0));
                }
            };

            var attempts = new List<Attempt>();
            var records = new List<string[]>();
            var perFactionAttempt = new Dictionary<string, int>(StringComparer.Ordinal);
            var droppedCount = new Dictionary<string, int>(StringComparer.Ordinal);
            var droppedSweeps = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
            var sweepLines = new List<string>();
            Attempt open = null;
            int sweep = 0;
            bool sweepActive = false;
            double sweepStart = 0, opsNextDue = 0;
            long restartsBefore = 0;
            int totalFrames = (int)Math.Ceiling(hours * 3600.0 / frame);
            double t0 = 0;

            Func<object> currentCycle = () =>
            {
                object cursor = sweepField.GetValue(ops);
                if (cursor == null) return null;
                FieldInfo cf = cursor.GetType().GetField("CurrentCycle", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);
                return cf != null ? cf.GetValue(cursor) : null;
            };
            Func<object, FactionState> cycleState = c =>
            {
                FieldInfo f = c.GetType().GetField("State", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);
                return f != null ? (FactionState)f.GetValue(c) : null;
            };

            Action<Attempt, double, string> close = (a, t, result) =>
            {
                FactionState st = states.Find(s => s.Tag == a.Faction);
                string field = "", writer = "", writerS = "", writersSeen = "";
                int changedKeys = 0;
                int dropped = -1;
                if (st != null)
                {
                    observe("ops", t, st);
                    OpsReadSet nowSet = OpsReadSet.Capture(st, world);
                    List<string> changed = a.Captured.Changed(nowSet);
                    changedKeys = changed.Count;
                    var ws = new SortedSet<string>(StringComparer.Ordinal);
                    foreach (string k in changed)
                    {
                        KeyValuePair<string, double> w;
                        if (lastWriter[a.Faction].TryGetValue(k, out w) && w.Value >= a.StartT) ws.Add(w.Key);
                    }
                    writersSeen = string.Join(",", ws);
                    if (result != "committed")
                    {
                        field = a.Captured.FirstDifference(nowSet, guardKeys) ?? (result == "refused" ? "UNNAMED" : "");
                        KeyValuePair<string, double> w;
                        if (field.Length > 0 && lastWriter[a.Faction].TryGetValue(field, out w))
                        { writer = w.Key; writerS = w.Value.ToString("0.000", inv); }
                    }
                }
                if (result == "committed")
                {
                    dropped = DroppedGroups(a.Cycle);
                    if (dropped > 0)
                        foreach (string sig in DroppedSignatures(a.Cycle))
                        {
                            string key = a.Faction + " " + sig;
                            int c; droppedCount.TryGetValue(key, out c); droppedCount[key] = c + 1;
                            HashSet<int> sw; if (!droppedSweeps.TryGetValue(key, out sw)) droppedSweeps[key] = sw = new HashSet<int>();
                            sw.Add(a.Sweep);
                            if (droppedOut != null) droppedOut.WriteLine(a.Sweep + "\t" + a.Faction + "\t" + sig);
                        }
                    // The commit published this faction's own writes: not a write another actor made
                    // while one of its cycles was open.
                    if (st != null) observe("ops-commit:" + a.Faction, t, st);
                }
                string[] rec =
                {
                    label, cadence, a.Sweep.ToString(inv), a.Faction, a.Number.ToString(inv),
                    a.StartT.ToString("0.000", inv), t.ToString("0.000", inv), a.Steps.ToString(inv),
                    (t - a.StartT).ToString("0.000", inv), result, field, writer, writerS, changedKeys.ToString(inv),
                    writersSeen, a.Demands.ToString(inv), a.Fleets.ToString(inv), a.Nodes.ToString(inv),
                    dropped < 0 ? "" : dropped.ToString(inv),
                    (a.CpuTicks * 1000.0 / Stopwatch.Frequency).ToString("0.0", inv),
                    PhaseText(a.Phases),
                };
                records.Add(rec);
                if (cyclesOut != null) cyclesOut.WriteLine(string.Join("\t", rec));
                Console.WriteLine("CYCLE sweep=" + rec[2] + " faction=" + rec[3] + " attempt=" + rec[4] + " steps=" + rec[7]
                    + " simSeconds=" + rec[8] + " end=" + rec[6] + " " + result
                    + (field.Length > 0 ? " field=" + field + " writer=" + writer + "@" + writerS : "")
                    + " changedKeys=" + changedKeys + (writersSeen.Length > 0 ? " writers=" + writersSeen : "")
                    + " demands=" + rec[15] + " fleets=" + rec[16] + (dropped >= 0 ? " dropped=" + dropped : "") + " cpuMs=" + rec[19] + " phases=" + rec[20]);
            };

            for (int f = 0; f < totalFrames; f++)
            {
                double t = t0 + f * frame;
                world.UtcNow = now.AddSeconds(t);

                bool batchOpened = false;
                foreach (Actor a in actors)
                {
                    if (t < a.NextDue) continue;
                    if (!batchOpened) { observe("ops", t, null); batchOpened = true; }
                    log.Clear();
                    a.Run(t);
                    a.NextDue = Math.Max(a.NextDue + a.Interval, t);
                    observe(a.Name, t, null);
                }

                for (int s = 0; s < stepsPerFrame; s++)
                {
                    if (!sweepActive)
                    {
                        if (t < opsNextDue) break;
                        sweep++;
                        sweepActive = true;
                        sweepStart = t;
                        opsNextDue = t + opsInterval;
                        // An expired deadline: TryAdvance opens the sweep (roster, cadence mark) and
                        // runs no step; the steps below are one StepSweepOnce each.
                        ops.TryAdvance(states, world, tuning, new FrameDeadline(Stopwatch.GetTimestamp(), 0.0), log);
                        restartsBefore = ops.LastTelemetry.Restarts;
                    }
                    log.Clear();
                    if (open != null)
                    {
                        string ph = Convert.ToString(Field(open.Cycle, "Phase"), CultureInfo.InvariantCulture) ?? "?";
                        int pc; open.Phases.TryGetValue(ph, out pc); open.Phases[ph] = pc + 1;
                    }
                    long c0 = Stopwatch.GetTimestamp();
                    bool complete = (bool)stepOnce.Invoke(ops, new object[] { states, world, tuning, log });
                    long cpu = Stopwatch.GetTimestamp() - c0;
                    // The committed cycle's own OPS_TICK_PERF line (extractMs, mineAttempts, the
                    // fallback counters), tagged with the sweep it belongs to.
                    foreach (string l in log)
                    {
                        if (l == null) continue;
                        if (l.StartsWith("OPS_TICK_PERF ", StringComparison.Ordinal))
                            Console.WriteLine("PERF sweep=" + sweep.ToString(inv) + " " + l);
                        else if (traceTag != null && l.StartsWith(traceTag + " MINE_ORDER_SCAN ", StringComparison.Ordinal))
                            Console.WriteLine("TRACE sweep=" + sweep.ToString(inv) + " " + l);
                        else if (focusTag != null && l.Contains(" " + focusTag + " MINE_DISPATCHED "))
                            Console.WriteLine("MINE sweep=" + sweep.ToString(inv) + " " + l);
                    }
                    object cur = complete ? null : currentCycle();
                    if (open != null) { open.Steps++; open.CpuTicks += cpu; }
                    if (open != null && cur != open.Cycle)
                    {
                        long restarts = ops.LastTelemetry.Restarts;
                        string result;
                        FactionState curState = cur != null ? cycleState(cur) : null;
                        if (restarts > restartsBefore) result = "refused";
                        else result = "committed";
                        restartsBefore = restarts;
                        close(open, t, result);
                        open = null;
                    }
                    if (cur != null && open == null)
                    {
                        FactionState st = cycleState(cur);
                        int n; perFactionAttempt.TryGetValue(st.Tag + "#" + sweep, out n); n++;
                        perFactionAttempt[st.Tag + "#" + sweep] = n;
                        OpsReadSet cap = OpsReadSet.Capture(st, world);
                        open = new Attempt
                        {
                            Cycle = cur, Faction = st.Tag, Sweep = sweep, Number = n, StartT = t, Captured = cap,
                            Demands = cap.DemandRows, Fleets = cap.Fleets, Nodes = cap.Nodes,
                        };
                    }
                    if (complete)
                    {
                        sweepActive = false;
                        string line = "SWEEP " + sweep + " start=" + sweepStart.ToString("0.000", inv) + " end=" + t.ToString("0.000", inv)
                            + " seconds=" + (t - sweepStart).ToString("0.000", inv) + " restarts=" + ops.LastTelemetry.Restarts;
                        sweepLines.Add(line);
                        Console.WriteLine(line);
                        break;
                    }
                }
            }
            double endT = t0 + totalFrames * frame;
            if (open != null) close(open, endT, "open-at-end");
            if (sweepActive)
            {
                string line = "SWEEP " + sweep + " start=" + sweepStart.ToString("0.000", inv) + " end=open seconds>" + (endT - sweepStart).ToString("0.000", inv)
                    + " restarts=" + ops.LastTelemetry.Restarts;
                sweepLines.Add(line);
                Console.WriteLine(line);
            }
            if (cyclesOut != null) cyclesOut.Dispose();
            if (writesOut != null) writesOut.Dispose();
            if (droppedOut != null) droppedOut.Dispose();

            string summary = Summarise(label, cadence, hours, frame, states, records, writes, sweepLines, droppedCount, droppedSweeps, endT);
            Console.WriteLine(summary);
            if (outDir != null) File.WriteAllText(Path.Combine(outDir, "summary.txt"), summary);
            return 0;
        }

        private static double Positive(double v, double fallback) { return v > 0 ? v : fallback; }

        private static string PhaseText(SortedDictionary<string, int> phases)
        {
            var parts = new List<string>();
            foreach (KeyValuePair<string, int> kv in phases) parts.Add(kv.Key + ":" + kv.Value.ToString(CultureInfo.InvariantCulture));
            return string.Join(",", parts);
        }

        /// <summary>SE's "None" faction type for the listed tags (no store), as econ-week assumes:
        /// the snapshot does not carry SE's faction types.</summary>
        private sealed class NoStoreTypes : IFactionTypeCatalogue
        {
            private readonly HashSet<string> _none = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            public NoStoreTypes(string csv)
            {
                foreach (string s in (csv ?? "").Split(','))
                    if (s.Trim().Length > 0) _none.Add(s.Trim());
            }
            public bool TryGetFactionType(string factionTag, out string factionType)
            {
                factionType = factionTag != null && _none.Contains(factionTag) ? PrefabFactionHint.NoSeType : null;
                return factionType != null;
            }
            public IReadOnlyList<string> OfferInvKeys(string factionType) { return new string[0]; }
            public IReadOnlyList<string> OrderInvKeys(string factionType) { return new string[0]; }
        }

        private static int DroppedGroups(object cycle)
        {
            object fx = Field(cycle, "Effects");
            if (fx == null) return -1;
            PropertyInfo p = fx.GetType().GetProperty("DroppedGroups");
            return p != null ? (int)p.GetValue(fx) : -1;
        }

        /// <summary>One line per dropped effect group: the fleets it would have sent (kind, target,
        /// pickup item, cargo keys), else the inventory keys it would have moved.</summary>
        private static List<string> DroppedSignatures(object cycle)
        {
            var result = new List<string>();
            object fx = Field(cycle, "Effects");
            if (fx == null) return result;
            var groups = Field(fx, "_groups") as System.Collections.IEnumerable;
            if (groups == null) return result;
            foreach (object g in groups)
            {
                object droppedObj = Field(g, "Dropped");
                if (!(droppedObj is bool) || !(bool)droppedObj) continue;
                var sb = new StringBuilder();
                var fleetList = Field(g, "Fleets") as List<PendingFleetAction>;
                if (fleetList != null && fleetList.Count > 0)
                {
                    foreach (PendingFleetAction pf in fleetList)
                    {
                        var cargo = new List<string>(pf.Cargo != null ? pf.Cargo.Keys : (IEnumerable<string>)new string[0]);
                        cargo.Sort(StringComparer.Ordinal);
                        if (sb.Length > 0) sb.Append(';');
                        var stops = new List<string>();
                        if (pf.RemainingStops != null) foreach (FleetStop s in pf.RemainingStops) stops.Add(s.NodeId);
                        sb.Append(pf.Kind).Append('>').Append(pf.TargetNodeId).Append(" via ").Append(string.Join("/", stops))
                          .Append(':').Append(pf.PickupItemKey).Append('[').Append(string.Join(",", cargo)).Append(']');
                    }
                }
                else
                {
                    var inv = Field(g, "Inventory") as System.Collections.IEnumerable;
                    var keys = new List<string>();
                    if (inv != null) foreach (object kv in inv) keys.Add(Convert.ToString(kv.GetType().GetProperty("Key").GetValue(kv), CultureInfo.InvariantCulture));
                    keys.Sort(StringComparer.Ordinal);
                    sb.Append("inventory[").Append(string.Join(",", keys)).Append(']');
                }
                result.Add(sb.ToString());
            }
            return result;
        }

        private static object Field(object o, string name)
        {
            if (o == null) return null;
            FieldInfo f = o.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);
            return f != null ? f.GetValue(o) : null;
        }

        private static string Summarise(string label, string cadence, double hours, double frame, List<FactionState> states,
            List<string[]> records, List<WriteEvent> writes, List<string> sweepLines,
            Dictionary<string, int> droppedCount, Dictionary<string, HashSet<int>> droppedSweeps, double endT)
        {
            CultureInfo inv = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            sb.AppendLine("=== summary " + label + " cadence " + cadence + " hours " + hours.ToString(inv) + " ===");
            foreach (string s in sweepLines) sb.AppendLine(s);

            sb.AppendLine("-- per faction: attempts committed refused restartsPerSimHour medianSteps medianSeconds maxSeconds");
            var byFaction = new Dictionary<string, List<string[]>>(StringComparer.Ordinal);
            foreach (string[] r in records)
            {
                List<string[]> l; if (!byFaction.TryGetValue(r[3], out l)) byFaction[r[3]] = l = new List<string[]>();
                l.Add(r);
            }
            foreach (FactionState st in states)
            {
                List<string[]> l; if (!byFaction.TryGetValue(st.Tag, out l)) continue;
                int committed = 0, refused = 0;
                var steps = new List<double>(); var secs = new List<double>();
                foreach (string[] r in l)
                {
                    if (r[9] == "committed") committed++; else if (r[9] == "refused") refused++;
                    steps.Add(double.Parse(r[7], inv)); secs.Add(double.Parse(r[8], inv));
                }
                double max = 0; foreach (double s in secs) max = Math.Max(max, s);
                sb.AppendLine(st.Tag + " attempts=" + l.Count + " committed=" + committed + " refused=" + refused
                    + " restartsPerSimHour=" + (refused / hours).ToString("0.0", inv)
                    + " medianSteps=" + Median(steps).ToString("0", inv) + " medianSeconds=" + Median(secs).ToString("0.0", inv)
                    + " maxSeconds=" + max.ToString("0.0", inv));
            }

            sb.AppendLine("-- refusals by first differing field class and writer");
            var hist = new SortedDictionary<string, int>(StringComparer.Ordinal);
            foreach (string[] r in records)
            {
                if (r[9] != "refused") continue;
                string k = r[3] + " " + OpsReadSet.FieldClass(r[10]) + " by " + (r[11].Length > 0 ? r[11] : "?");
                int c; hist.TryGetValue(k, out c); hist[k] = c + 1;
            }
            foreach (KeyValuePair<string, int> kv in hist) sb.AppendLine(kv.Value + "\t" + kv.Key);

            sb.AppendLine("-- writes to each faction's read set by other actors (own commits excluded): count, per hour, by writer");
            sb.AppendLine("-- and the window at which a cycle commits half / a tenth of the time (survival over the measured write times, 1 s stride)");
            foreach (FactionState st in states)
            {
                var times = new List<double>(); var timesStructural = new List<double>();
                var byWriter = new SortedDictionary<string, int>(StringComparer.Ordinal);
                foreach (WriteEvent w in writes)
                {
                    if (w.Faction != st.Tag || w.Writer.StartsWith("ops-commit:" + st.Tag, StringComparison.Ordinal)) continue;
                    times.Add(w.T);
                    if (w.Structural) timesStructural.Add(w.T);
                    int c; byWriter.TryGetValue(w.Writer, out c); byWriter[w.Writer] = c + 1;
                }
                times.Sort(); timesStructural.Sort();
                double half = WriteWindowSurvival.WindowAt(times, 0, endT, 0.5, 1.0, 1.0, 3600);
                double tenth = WriteWindowSurvival.WindowAt(times, 0, endT, 0.1, 1.0, 1.0, 3600);
                double halfS = WriteWindowSurvival.WindowAt(timesStructural, 0, endT, 0.5, 1.0, 1.0, 3600);
                var wsb = new StringBuilder();
                foreach (KeyValuePair<string, int> kv in byWriter) wsb.Append(kv.Key).Append('=').Append(kv.Value).Append(' ');
                List<string[]> l; byFaction.TryGetValue(st.Tag, out l);
                var secs = new List<double>(); var steps = new List<double>();
                if (l != null) foreach (string[] r in l) { secs.Add(double.Parse(r[8], inv)); steps.Add(double.Parse(r[7], inv)); }
                double med = Median(secs);
                sb.AppendLine(st.Tag + " writes=" + times.Count + " perHour=" + (times.Count / hours).ToString("0.0", inv)
                    + " commitHalfAtS=" + half.ToString("0", inv) + " (" + (half / frame).ToString("0", inv) + " steps)"
                    + " commitTenthAtS=" + tenth.ToString("0", inv) + " (" + (tenth / frame).ToString("0", inv) + " steps)"
                    + " structuralHalfAtS=" + halfS.ToString("0", inv)
                    + " cycleMedianS=" + (l != null ? med.ToString("0.0", inv) : "-") + " cycleMedianSteps=" + (l != null ? Median(steps).ToString("0", inv) : "-")
                    + " ratio=" + (l != null && half > 0 ? (med / half).ToString("0.00", inv) : "-")
                    + " by " + wsb.ToString().TrimEnd());
            }

            if (droppedCount.Count > 0)
            {
                int recurring = 0, maxSweeps = 0;
                foreach (KeyValuePair<string, HashSet<int>> kv in droppedSweeps)
                {
                    if (kv.Value.Count >= 2) recurring++;
                    maxSweeps = Math.Max(maxSweeps, kv.Value.Count);
                }
                int total = 0; foreach (int c in droppedCount.Values) total += c;
                sb.AppendLine("-- dropped effect groups: total=" + total + " distinct=" + droppedCount.Count
                    + " inTwoOrMoreSweeps=" + recurring + " maxSweepsForOne=" + maxSweeps);
                var top = new List<KeyValuePair<string, HashSet<int>>>(droppedSweeps);
                top.Sort((a, b) => b.Value.Count != a.Value.Count ? b.Value.Count.CompareTo(a.Value.Count) : string.CompareOrdinal(a.Key, b.Key));
                for (int i = 0; i < Math.Min(10, top.Count); i++)
                    sb.AppendLine(top[i].Value.Count + " sweeps\t" + top[i].Key);
            }
            return sb.ToString();
        }

        private static double Median(List<double> v)
        {
            if (v.Count == 0) return 0;
            var s = new List<double>(v); s.Sort();
            return s.Count % 2 == 1 ? s[s.Count / 2] : (s[s.Count / 2 - 1] + s[s.Count / 2]) / 2.0;
        }
    }
}
