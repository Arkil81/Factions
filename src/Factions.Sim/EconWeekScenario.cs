using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Factions.Core;
using Newtonsoft.Json;

namespace Factions.Sim
{
    /// <summary>Every NPC faction's economy over a real data directory, with production and the store
    /// in the loop: <c>econ-week &lt;dataDir&gt; [days] [seed] [minutesPerTick] model=&lt;production_model.json&gt;
    /// [now=ISO] [log=&lt;path&gt;]</c>.
    ///
    /// <para>Loads brains, catalogue, planets, features and hull bills as <see cref="GuardRosterScenario"/>
    /// does, and the capability recipes and machine profiles from the host's
    /// <c>production_model.json</c>. Each tick advances the clock, prunes both boards (the host's flush
    /// prunes every 60 s, so a manager never sees a row that expired before it ran), recomputes the price
    /// oracle, then runs production, Operations, the shipyard, trade, fleets and the store, each when its
    /// interval is due. One manager runs at most once per tick, so <c>minutesPerTick</c> is the slowest
    /// cadence any of them can have: 7 minutes is production's measured 420 s.</para>
    ///
    /// <para>Prints per faction, per day and at the end: hulls built by role (sale builds apart), hulls
    /// parked, build queue length, prototech scrap and parts, platinum and uranium ingots, ore held, and
    /// treasury. Provenance: FAC-707.</para></summary>
    internal static class EconWeekScenario
    {
        private sealed class ModelDoc
        {
            public double ProductivityBonus { get; set; }
            public Dictionary<string, MachineProfile> Profiles { get; set; }
            public Dictionary<string, List<ConversionRecipe>> Recipes { get; set; }
        }

        private sealed class Tally
        {
            public readonly SortedDictionary<string, int> Built = new SortedDictionary<string, int>(StringComparer.Ordinal);
            public int SaleQueued, FleetQueued, StoreDemands, RefinePt, RefineU;
            // Build entries by purpose, tracked by reference across ticks: opened, and closed (left the
            // queue: completed, expired or cancelled). Proto is the prototech parts and scrap on the
            // BOMs of the entries opened.
            public int SaleOpened, SaleClosed, FleetOpened, FleetClosed;
            public long SaleProto, FleetProto;
            public readonly HashSet<BuildQueueEntry> Open = new HashSet<BuildQueueEntry>();
        }

        /// <summary>Answers SE's "None" type for the listed tags and nothing for the rest, which
        /// <see cref="FactionStorePolicy.HasPlayerStore"/> reads as "has a store".</summary>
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

        private static long ProtoOnBom(BuildQueueEntry e)
        {
            long n = 0;
            foreach (KeyValuePair<string, long> kv in e.Bom)
                if (kv.Key.StartsWith("Comp:Prototech", StringComparison.Ordinal) || kv.Key == "Ingot:PrototechScrap")
                    n += kv.Value;
            return n;
        }

        private static void TrackBuilds(FactionState st, WorldModel world, Tally t)
        {
            var now = new HashSet<BuildQueueEntry>();
            foreach (SpatialNode n in world.Graph.OwnedBy(st.Tag))
                foreach (BuildQueueEntry e in n.BuildQueue)
                {
                    now.Add(e);
                    if (t.Open.Contains(e)) continue;
                    if (e.DestinedForSale) { t.SaleOpened++; t.SaleProto += ProtoOnBom(e); }
                    else { t.FleetOpened++; t.FleetProto += ProtoOnBom(e); }
                }
            foreach (BuildQueueEntry e in t.Open)
                if (!now.Contains(e)) { if (e.DestinedForSale) t.SaleClosed++; else t.FleetClosed++; }
            t.Open.Clear();
            foreach (BuildQueueEntry e in now) t.Open.Add(e);
        }

        internal static int Run(string[] args)
        {
            CultureInfo inv = CultureInfo.InvariantCulture;
            string dataDir = args.Length > 1 ? args[1] : null;
            if (string.IsNullOrEmpty(dataDir) || !Directory.Exists(dataDir))
            {
                Console.Error.WriteLine("Usage: econ-week <dataDir> [days] [seed] [minutesPerTick] model=<production_model.json> [now=ISO] [log=<path>] [noStore=FCTM,UNKN]");
                return 1;
            }
            int days = Program.ParseOr(args, 2, 8);
            int seed = Program.ParseOr(args, 3, 1);
            int minutesPerTick = Math.Max(1, Program.ParseOr(args, 4, 7));
            DateTime now = DateTime.UtcNow;
            string modelPath = null, logPath = null;
            // SE's faction types are not in the snapshot. The tags whose SE type is "None" -- no store,
            // no trade with players (FactionStorePolicy) -- default to the two the live world has.
            string noStore = "FCTM,UNKN";
            foreach (string a in args)
            {
                if (a == null) continue;
                if (a.StartsWith("noStore=", StringComparison.Ordinal)) noStore = a.Substring(8);
                if (a.StartsWith("model=", StringComparison.Ordinal)) modelPath = a.Substring(6);
                if (a.StartsWith("log=", StringComparison.Ordinal)) logPath = a.Substring(4);
                if (a.StartsWith("now=", StringComparison.Ordinal))
                    now = DateTime.Parse(a.Substring(4), inv, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
            }
            if (modelPath == null || !File.Exists(modelPath)) { Console.Error.WriteLine("model= is required"); return 1; }
            ModelDoc model = JsonConvert.DeserializeObject<ModelDoc>(File.ReadAllText(modelPath));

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
            var world = new WorldModel(new SeededRandom(20260916 + seed)) { Tuning = tuning, PrefabCatalogue = catalogue, Planets = planets };
            string featurePath = Path.Combine(dataDir, WorldFeatureFile.FileName);
            if (File.Exists(featurePath))
            {
                string status;
                world.Features = new WorldFeaturePlacement(WorldFeatureFile.Parse(File.ReadAllText(featurePath), out status), planets);
            }
            world.UtcNow = now;
            string recipePath = Path.Combine(dataDir, "item_recipe_cache.json");
            int prefabRecipes = 0;
            if (File.Exists(recipePath)) { var cached = new GuardRosterScenario.CachedRecipes(recipePath); world.Recipes = cached; prefabRecipes = cached.PrefabCount; }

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
            foreach (FactionState st in states) st.Cooldowns.Clear();
            PendingFleetResolver.ReconcileAndResolveOnLoad(states, world, tuning, new SeededRandom(20260916 + seed), new List<string>(), null);

            Console.WriteLine("=== econ-week seed " + seed + ", " + days + " days, " + minutesPerTick + " min/tick, now "
                + now.ToString("yyyy-MM-ddTHH:mm:ssZ", inv) + " ===");
            Console.WriteLine("TuneVersion=" + tuning.TuneVersion + " capKinds=" + capRecipes.Count + " prefabRecipes=" + prefabRecipes
                + " intervals prod=" + tuning.ProductionIntervalSecondsOrDefault().ToString(inv)
                + " ops=" + tuning.OpsIntervalSeconds.ToString(inv) + " yard=" + tuning.ShipyardIntervalSeconds.ToString(inv)
                + " trade=" + tuning.TradeIntervalSeconds.ToString(inv) + " fleet=" + tuning.FleetIntervalSeconds.ToString(inv)
                + " stock=" + tuning.StoreStockIntervalSeconds.ToString(inv));
            var tallies = new Dictionary<string, Tally>(StringComparer.OrdinalIgnoreCase);
            foreach (FactionState st in states) if (!st.IsPlayerFaction) tallies[st.Tag] = new Tally();
            foreach (FactionState st in states)
                if (!st.IsPlayerFaction) { HullRegistry.Refresh(st, world, tuning, null); Console.WriteLine(Report(st, world, tallies[st.Tag], "day 0")); }

            var spawner = new SimTransitSpawner();
            var brain = new FactionBrain();
            var oracle = new PriceOracle(world, tuning);
            var production = new ProductionManager(capRecipes, null, oracle);
            var ops = new OperationsManager();
            var shipyard = new ShipyardManager { CapabilityRecipes = capRecipes };
            // The host's catalogue picker (FactionRuntime): an unwired picker makes every build a free
            // build, whose "" key no shelf counts, so a store slot would never read as filled. Narrowed
            // to hulls the recipe cache can price: the host registers a custom prefab's recipe from its
            // grids on load and never caches it, so here such a hull would also build free.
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
            var stock = new StoreStockManager(new NoStoreTypes(noStore));
            oracle.RecomputeAll();

            int ticks = days * 24 * 60 / minutesPerTick;
            double tickSeconds = minutesPerTick * 60.0;
            double prodDue = 0, opsDue = 0, yardDue = 0, tradeDue = 0, fleetDue = 0, stockDue = 0;
            var log = new List<string>();
            StreamWriter logWriter = logPath != null ? new StreamWriter(logPath, false) : null;
            DateTime wall = DateTime.UtcNow;
            int lastDay = 0;
            var opsWork = new long[6];

            for (int tick = 0; tick < ticks; tick++)
            {
                world.UtcNow = world.UtcNow.AddSeconds(tickSeconds);
                world.AccrueIncome();
                world.Demand.Prune(world.UtcNow);
                world.Investments.Prune(world.UtcNow);
                PendingFleetResolver.ResolveArrivals(states, world, tuning,
                    new SeededRandom(unchecked(tick * 1103515245 + seed)), new List<string>(), null);
                foreach (FactionState st in states)
                {
                    if (FactionLifecycle.IsDormant(st, world.UtcNow)) continue;
                    Personality p;
                    if (!personalities.TryGetValue(st.PersonalityId ?? "default", out p)) p = personalities["default"];
                    Decision d = brain.Think(st, p, world, new SeededRandom(unchecked(st.RngSeed + tick + seed * 7919)), tuning);
                    Program.EnactLive(world, tuning, st, d, spawner);
                }
                oracle.RecomputeAll();
                log.Clear();
                prodDue -= tickSeconds; opsDue -= tickSeconds; yardDue -= tickSeconds;
                tradeDue -= tickSeconds; fleetDue -= tickSeconds; stockDue -= tickSeconds;
                if (prodDue <= 0) { production.Tick(states, world, tuning, log); prodDue = tuning.ProductionIntervalSecondsOrDefault(); }
                if (opsDue <= 0)
                {
                    ops.Tick(states, world, tuning, log);
                    opsDue = Positive(tuning.OpsIntervalSeconds, 10.0);
                    OperationsTickTelemetry ot = ops.LastTelemetry;
                    opsWork[0]++; opsWork[1] += ot.Demands; opsWork[2] += ot.Targets; opsWork[3] += ot.Vectors;
                    opsWork[4] += ot.CandidateSources; opsWork[5] += ot.ShipSuitabilityChecks;
                }
                if (yardDue <= 0) { shipyard.Tick(states, world, tuning, log); yardDue = Positive(tuning.ShipyardIntervalSeconds, 60.0); }
                if (tradeDue <= 0) { trade.Tick(states, world, tuning, log); tradeDue = Positive(tuning.TradeIntervalSeconds, 60.0); }
                if (fleetDue <= 0) { fleets.Tick(states, world, tuning, log); fleetDue = Positive(tuning.FleetIntervalSeconds, 60.0); }
                if (stockDue <= 0) { stock.Tick(states, world, tuning, log); stockDue = Positive(tuning.StoreStockIntervalSeconds, 60.0); }

                foreach (string line in log)
                {
                    int sp = line.IndexOf(' ');
                    if (sp <= 0) continue;
                    Tally t;
                    if (!tallies.TryGetValue(line.Substring(0, sp), out t)) continue;
                    if (line.IndexOf(" SHIP_BUILT ", StringComparison.Ordinal) >= 0)
                    {
                        string role = Field(line, "role=") ?? "?";
                        int c; t.Built.TryGetValue(role, out c); t.Built[role] = c + 1;
                    }
                    else if (line.IndexOf(" SHELF_BUILD_QUEUED ", StringComparison.Ordinal) >= 0) t.SaleQueued++;
                    else if (line.IndexOf(" BUILD_QUEUED", StringComparison.Ordinal) >= 0) t.FleetQueued++;
                    else if (line.IndexOf(" STORE_SHIP_DEMAND ", StringComparison.Ordinal) >= 0) t.StoreDemands++;
                    if (line.IndexOf("REFINE_DEMAND Ingot:Platinum", StringComparison.Ordinal) >= 0) t.RefinePt++;
                    if (line.IndexOf("REFINE_DEMAND Ingot:Uranium", StringComparison.Ordinal) >= 0) t.RefineU++;
                }
                foreach (FactionState st in states)
                {
                    Tally bt;
                    if (tallies.TryGetValue(st.Tag, out bt)) TrackBuilds(st, world, bt);
                }
                if (logWriter != null)
                    foreach (string line in log)
                        logWriter.WriteLine(world.UtcNow.ToString("yyyy-MM-dd HH:mm:ss", inv) + " " + line);

                world.DecayInfluence(tuning.HoldDecayForIntervalSeconds(tickSeconds),
                                     tuning.PlayerHoldDecayForIntervalSeconds(tickSeconds), states, tickSeconds);
                world.DecayThreat(tuning.ThreatDecayForIntervalSeconds(tickSeconds));
                FactionLifecycle.Step(states, world, tuning, null);

                int day = (int)(((tick + 1) * tickSeconds) / 86400.0);
                if (day > lastDay)
                {
                    lastDay = day;
                    Console.Error.WriteLine("econ-week: day " + day + " of " + days + ", wall "
                        + (DateTime.UtcNow - wall).TotalSeconds.ToString("0", inv) + "s");
                    foreach (FactionState st in states)
                        if (!st.IsPlayerFaction) { HullRegistry.Refresh(st, world, tuning, null); Console.WriteLine(Report(st, world, tallies[st.Tag], "day " + day)); }
                    // The work one Operations pass reads, averaged over the day's passes: what a live
                    // sweep spends its frames on (FAC-714). Per faction, the log= file carries each
                    // pass's OPS_TICK_PERF line.
                    long passes = Math.Max(1, opsWork[0]);
                    Console.WriteLine("day " + day + " ops work per pass: passes=" + opsWork[0]
                        + " demands=" + (opsWork[1] / passes) + " targets=" + (opsWork[2] / passes)
                        + " vectors=" + (opsWork[3] / passes) + " candidateSources=" + (opsWork[4] / passes)
                        + " suitabilityChecks=" + (opsWork[5] / passes));
                    Array.Clear(opsWork, 0, opsWork.Length);
                }
            }
            if (logWriter != null) logWriter.Dispose();
            return 0;
        }

        private static double Positive(double v, double fallback) { return v > 0 ? v : fallback; }

        private static string Field(string line, string name)
        {
            int at = line.IndexOf(name, StringComparison.Ordinal);
            if (at < 0) return null;
            int start = at + name.Length;
            int end = line.IndexOf(' ', start);
            return end > start ? line.Substring(start, end - start) : line.Substring(start);
        }

        private static string Report(FactionState st, WorldModel world, Tally t, string label)
        {
            CultureInfo inv = CultureInfo.InvariantCulture;
            long ptIngot = 0, uIngot = 0, scrap = 0, parts = 0, ore = 0, ptOre = 0, uOre = 0;
            int queue = 0, saleQueue = 0, nodes = 0, listed = 0, shipStock = 0, yards = 0;
            foreach (SpatialNode n in world.Graph.OwnedBy(st.Tag))
            {
                nodes++;
                foreach (KeyValuePair<string, long> kv in n.Inventory)
                {
                    string k = kv.Key;
                    if (k == "Ingot:Platinum") ptIngot += kv.Value;
                    else if (k == "Ingot:Uranium") uIngot += kv.Value;
                    else if (k == "Ingot:PrototechScrap") scrap += kv.Value;
                    else if (k.StartsWith("Comp:Prototech", StringComparison.Ordinal)) parts += kv.Value;
                    else if (k.StartsWith("Ore:", StringComparison.Ordinal))
                    {
                        ore += kv.Value;
                        if (k.IndexOf("(Pt", StringComparison.Ordinal) >= 0 || k == "Ore:Platinum") ptOre += kv.Value;
                        if (k.IndexOf("(U", StringComparison.Ordinal) >= 0 || k == "Ore:Uranium") uOre += kv.Value;
                    }
                }
                int yardLevel;
                if (n.Capabilities.TryGetValue(NodeCapabilityKind.Shipyard, out yardLevel) && yardLevel >= 1) yards++;
                queue += n.BuildQueue.Count;
                foreach (BuildQueueEntry e in n.BuildQueue) if (e.DestinedForSale) saleQueue++;
                foreach (KeyValuePair<string, int> kv in n.ListedForSale) listed += kv.Value;
                foreach (KeyValuePair<string, int> kv in n.ShipStock) shipStock += kv.Value;
            }
            int parked = 0;
            foreach (Hull h in st.Hulls) if (h.State == HullState.Parked) parked++;
            var built = new List<string>();
            foreach (KeyValuePair<string, int> kv in t.Built) built.Add(kv.Key + ":" + kv.Value);
            var sb = new StringBuilder();
            sb.Append(label).Append(' ').Append(st.Tag)
              .Append(" nodes=").Append(nodes)
              .Append(" built=[").Append(string.Join(",", built.ToArray())).Append(']')
              .Append(" queuedSale=").Append(t.SaleQueued).Append(" queuedFleet=").Append(t.FleetQueued)
              .Append(" storeDemands=").Append(t.StoreDemands)
              .Append(" queue=").Append(queue).Append(" saleQueue=").Append(saleQueue)
              .Append(" listed=").Append(listed)
              .Append(" shelfTarget=").Append(yards * (world.Tuning.StoreShipSlotsSmallGrid + world.Tuning.StoreShipSlotsLargeGrid))
              .Append(" saleOpened=").Append(t.SaleOpened).Append(" saleClosed=").Append(t.SaleClosed)
              .Append(" fleetOpened=").Append(t.FleetOpened).Append(" fleetClosed=").Append(t.FleetClosed)
              .Append(" saleProto=").Append(t.SaleProto.ToString(inv)).Append(" fleetProto=").Append(t.FleetProto.ToString(inv))
              .Append(" hulls=").Append(st.Hulls.Count).Append(" parked=").Append(parked).Append(" shipStock=").Append(shipStock)
              .Append(" scrap=").Append(scrap.ToString(inv)).Append(" parts=").Append(parts.ToString(inv))
              .Append(" ingotPt=").Append(ptIngot.ToString(inv)).Append(" ingotU=").Append(uIngot.ToString(inv))
              .Append(" ore=").Append(ore.ToString(inv)).Append(" orePt=").Append(ptOre.ToString(inv)).Append(" oreU=").Append(uOre.ToString(inv))
              .Append(" refinePt=").Append(t.RefinePt).Append(" refineU=").Append(t.RefineU)
              .Append(" treasury=").Append(world.GetTreasury(st.Tag).ToString(inv));
            return sb.ToString();
        }
    }
}
