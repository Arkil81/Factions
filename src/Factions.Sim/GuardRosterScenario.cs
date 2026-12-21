using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using Factions.Core;

namespace Factions.Sim
{
    /// <summary>FCTM's guard rosters against its attack force, over a real data directory:
    /// <c>fctm-guards &lt;dataDir&gt; [days] [seed] [minutesPerTick] [now=ISO] [npg=N]</c>.
    ///
    /// <para>Runs the same manager loop as <see cref="FuelScenario"/> over the brains, catalogue, planets
    /// and authored features in <c>dataDir</c>, with the tuning <see cref="Program.LoadSimTuning"/> builds
    /// from that directory's <c>tuning_defaults.json</c> and <c>tuning.json</c> (so the versioned defaults
    /// apply as they would at a host boot). <c>npg=</c> overrides
    /// <see cref="FactionTuning.NodesPerGuardSquadron"/> after that. Prints, per day, the hulls FCTM holds in
    /// its nest guards beside the armed hulls a raid can draw, the guard DPS held per nest, the attacks
    /// it sent and how they ended, and the nodes other NPCs took from it.</para>
    ///
    /// <para>The raid roster's derived size and the shortfall that set it, the hulls built, and the refusals by
    /// cause are printed too. <c>item_recipe_cache.json</c> in <c>dataDir</c> gives the yard its hull bills;
    /// <c>nogrow</c> forgets every shortfall each tick, so the raid roster keeps its template count;
    /// <c>holdafter=&lt;hours&gt;</c> stops the faction's fleet decisions from that hour, so no raid is refused
    /// after it; <c>log=&lt;path&gt;</c> writes the faction's decision lines.</para>
    ///
    /// <para>Provenance: FAC-697, FAC-702.</para></summary>
    internal static class GuardRosterScenario
    {
        internal static int Run(string[] args)
        {
            string dataDir = args.Length > 1 ? args[1] : null;
            if (string.IsNullOrEmpty(dataDir))
            {
                Console.Error.WriteLine("Usage: fctm-guards <dataDir> [days] [seed] [minutesPerTick] [now=ISO] [npg=N] [tag=FCTM] [log=<path>] [holdafter=<hours>] [nogrow]");
                return 2;
            }
            int days = Program.ParseOr(args, 2, 6);
            int seed = Program.ParseOr(args, 3, 1);
            int minutesPerTick = Math.Max(1, Program.ParseOr(args, 4, 3));
            DateTime now = DateTime.UtcNow;
            int npg = -1;
            int reportHours = 24;
            bool keepCooldowns = false;
            string tag = "FCTM";
            string logPath = null;
            int holdAfterHours = -1;
            bool noGrow = false;
            foreach (string a in args)
            {
                if (a == null) continue;
                if (a.StartsWith("log=", StringComparison.Ordinal)) logPath = a.Substring(4);
                if (a == "nogrow") noGrow = true;
                if (a.StartsWith("holdafter=", StringComparison.Ordinal)) holdAfterHours = int.Parse(a.Substring(10), CultureInfo.InvariantCulture);
                if (a.StartsWith("now=", StringComparison.Ordinal))
                    now = DateTime.Parse(a.Substring(4), CultureInfo.InvariantCulture,
                                         DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
                if (a.StartsWith("npg=", StringComparison.Ordinal)) npg = int.Parse(a.Substring(4), CultureInfo.InvariantCulture);
                if (a.StartsWith("tag=", StringComparison.Ordinal)) tag = a.Substring(4);
                if (a.StartsWith("report=", StringComparison.Ordinal)) reportHours = int.Parse(a.Substring(7), CultureInfo.InvariantCulture);
                if (a == "keepcooldowns") keepCooldowns = true;
            }

            var store = new FactionStore(dataDir);
            List<IndexEntry> entries = store.LoadIndex();
            if (entries.Count == 0) { Console.Error.WriteLine("No faction index found at: " + dataDir); return 1; }

            FactionTuning tuning = Program.LoadSimTuning(dataDir);
            int loadedNpg = tuning.NodesPerGuardSquadron;
            if (npg >= 0) tuning.NodesPerGuardSquadron = npg;

            CatalogueLoadStats catStats;
            SimFuelCatalogue catalogue = SimFuelCatalogue.Load(Path.Combine(dataDir, "prefab_catalogue.json"), out catStats);
            PlanetLoadStats planetStats;
            SimAbsolutePlanetCatalogue planets = SimAbsolutePlanetCatalogue.Load(Path.Combine(dataDir, "planets.json"), out planetStats);

            var world = new WorldModel(new SeededRandom(20260916 + seed))
            {
                Tuning = tuning,
                PrefabCatalogue = catalogue,
                Planets = planets,
            };
            string featurePath = Path.Combine(dataDir, WorldFeatureFile.FileName);
            if (File.Exists(featurePath))
            {
                string status;
                world.Features = new WorldFeaturePlacement(WorldFeatureFile.Parse(File.ReadAllText(featurePath), out status), planets);
            }
            world.UtcNow = now;
            // Hull bills as the live server resolved them, so the yard can place new builds; without the
            // file every placement is refused for want of a recipe and the fleet only drains.
            string recipePath = Path.Combine(dataDir, "item_recipe_cache.json");
            int prefabRecipes = 0;
            if (File.Exists(recipePath))
            {
                var cached = new CachedRecipes(recipePath);
                world.Recipes = cached;
                prefabRecipes = cached.PrefabCount;
            }

            var states = new List<FactionState>();
            Dictionary<string, Personality> personalities = Program.BuildPersonalities();
            foreach (IndexEntry e in entries)
            {
                BrainDoc doc = store.LoadBrain(e.Tag);
                if (doc == null) continue;
                FactionState st = FactionStore.ApplyBrainDoc(doc, world.Graph, tuning.CampaignCooldown);
                long treasury = Math.Max(doc.Treasury, tuning.InsolvencyFloor);
                world.SetTreasury(st.Tag, treasury);
                states.Add(st);
            }
            foreach (SpatialNode n in world.Graph.Nodes.Values)
            {
                if (n.LastReinforcedUtc == DateTime.MinValue) n.LastReinforcedUtc = world.UtcNow;
                string key;
                n.FeatureKey = world.Features.TryFeatureAt(n.Position, out key) ? key : null;
            }
            if (!keepCooldowns) foreach (FactionState st in states) st.Cooldowns.Clear();
            PendingFleetResolver.ReconcileAndResolveOnLoad(states, world, tuning, new SeededRandom(20260916 + seed), new List<string>(), null);

            FactionState me = null;
            foreach (FactionState st in states) if (string.Equals(st.Tag, tag, StringComparison.OrdinalIgnoreCase)) me = st;
            if (me == null) { Console.Error.WriteLine("No faction " + tag + " in " + dataDir); return 1; }
            var isPlayer = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            foreach (FactionState st in states) isPlayer[st.Tag] = st.IsPlayerFaction;

            CultureInfo inv = CultureInfo.InvariantCulture;
            Console.WriteLine("=== fctm-guards " + tag + ", seed " + seed + ", " + days + " days, " + minutesPerTick
                + " min/tick, now " + now.ToString("yyyy-MM-ddTHH:mm:ssZ", inv) + " ===");
            Console.WriteLine("NodesPerGuardSquadron loaded=" + loadedNpg + " run=" + tuning.NodesPerGuardSquadron
                + " TuneVersion=" + tuning.TuneVersion + " NestResponseRatio=" + tuning.NestResponseRatio.ToString(inv)
                + " prefabRecipes=" + prefabRecipes + (noGrow ? " nogrow" : "") + (holdAfterHours >= 0 ? " holdafter=" + holdAfterHours + "h" : ""));

            HullRegistry.Refresh(me, world, tuning, null);
            Console.WriteLine(Snapshot(me, world, tuning, "day 0"));

            var spawner = new SimTransitSpawner();
            var brain = new FactionBrain();
            var ops = new OperationsManager();
            var shipyard = new ShipyardManager();
            var trade = new TradeManager();
            var fleets = new FleetManager();
            var othersOnly = new List<FactionState>();
            foreach (FactionState st in states) if (!ReferenceEquals(st, me)) othersOnly.Add(st);
            var built = new SortedDictionary<string, int>(StringComparer.Ordinal);
            int refusedWeak = 0, refusedBusy = 0, refusedBeyond = 0, resized = 0;

            var seenFleets = new HashSet<string>(StringComparer.Ordinal);
            foreach (PendingFleetAction f in me.PendingFleets) seenFleets.Add(FleetKey(f));
            var seenFights = new HashSet<string>(StringComparer.Ordinal);
            foreach (FightRecord f in me.Fights) seenFights.Add(FightKey(f));
            var owned = new HashSet<string>(StringComparer.Ordinal);
            foreach (SpatialNode n in world.Graph.OwnedBy(me.Tag)) owned.Add(n.Id);

            int ticks = days * 24 * 60 / minutesPerTick;
            int ticksPerDay = 24 * 60 / minutesPerTick;
            int ticksPerReport = Math.Max(1, reportHours * 60 / minutesPerTick);
            double tickSeconds = minutesPerTick * 60.0;
            double opsInterval = tuning.OpsIntervalSeconds > 0 ? tuning.OpsIntervalSeconds : 10.0;
            double yardInterval = tuning.ShipyardIntervalSeconds > 0 ? tuning.ShipyardIntervalSeconds : 60.0;
            double tradeInterval = tuning.TradeIntervalSeconds > 0 ? tuning.TradeIntervalSeconds : 60.0;
            double fleetInterval = tuning.FleetIntervalSeconds > 0 ? tuning.FleetIntervalSeconds : 60.0;
            double opsDue = 0, yardDue = 0, tradeDue = 0, fleetDue = 0;
            var log = new List<string>();
            System.IO.StreamWriter logWriter = logPath != null ? new System.IO.StreamWriter(logPath, false) : null;

            int sent = 0, sentHulls = 0, won = 0, lostFights = 0, hullsLost = 0, defWon = 0, defLost = 0;
            int lostToNpc = 0, lostToPlayer = 0, lostToNone = 0, gained = 0;
            var sentByKind = new Dictionary<string, int>(StringComparer.Ordinal);
            var takers = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            DateTime wall = DateTime.UtcNow;

            for (int tick = 0; tick < ticks; tick++)
            {
                world.UtcNow = world.UtcNow.AddMinutes(minutesPerTick);
                world.AccrueIncome();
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
                log.Clear();
                opsDue -= tickSeconds; yardDue -= tickSeconds; tradeDue -= tickSeconds; fleetDue -= tickSeconds;
                if (opsDue <= 0) { ops.Tick(states, world, tuning, log); opsDue = opsInterval; }
                if (yardDue <= 0) { shipyard.Tick(states, world, tuning, log); yardDue = yardInterval; }
                if (tradeDue <= 0) { trade.Tick(states, world, tuning, log); tradeDue = tradeInterval; }
                // Past holdafter the faction makes no fleet decisions: no raid is wanted, so none is refused.
                bool held = holdAfterHours >= 0 && (tick + 1) * minutesPerTick >= holdAfterHours * 60;
                if (fleetDue <= 0) { fleets.Tick(held ? othersOnly : states, world, tuning, log); fleetDue = fleetInterval; }
                // The roster as it was before it was sized from shortfalls: the template's count.
                if (noGrow) me.RaidShortfalls.Clear();
                foreach (string line in log)
                {
                    if (line.IndexOf(tag, StringComparison.Ordinal) < 0) continue;
                    if (line.IndexOf(" short=weak", StringComparison.Ordinal) >= 0) refusedWeak++;
                    else if (line.IndexOf(" short=busy", StringComparison.Ordinal) >= 0) refusedBusy++;
                    else if (line.IndexOf(" short=beyond", StringComparison.Ordinal) >= 0) refusedBeyond++;
                    if (line.IndexOf("RAID_ROSTER_RESIZED", StringComparison.Ordinal) >= 0)
                    {
                        resized++;
                        Console.WriteLine("  " + world.UtcNow.ToString("MM-dd HH:mm", inv) + " " + line);
                    }
                    int at = line.IndexOf("SHIP_BUILT", StringComparison.Ordinal);
                    if (at < 0) continue;
                    int p = line.IndexOf("prefab=", at, StringComparison.Ordinal);
                    if (p < 0) continue;
                    int e2 = line.IndexOf(' ', p);
                    string prefab = e2 > p ? line.Substring(p + 7, e2 - p - 7) : line.Substring(p + 7);
                    int c0; built.TryGetValue(prefab, out c0); built[prefab] = c0 + 1;
                }
                if (logWriter != null)
                    foreach (string line in log)
                        if (line.IndexOf(tag, StringComparison.Ordinal) >= 0)
                            logWriter.WriteLine(world.UtcNow.ToString("yyyy-MM-dd HH:mm:ss", inv) + " " + line);
                // As the host decays hold: per interval, asking each owner (FactionRuntime's global pass).
                world.DecayInfluence(tuning.HoldDecayForIntervalSeconds(tickSeconds),
                                     tuning.PlayerHoldDecayForIntervalSeconds(tickSeconds), states, tickSeconds);
                world.DecayThreat(tuning.ThreatDecayForIntervalSeconds(tickSeconds));
                FactionLifecycle.Step(states, world, tuning, null);

                foreach (PendingFleetAction f in me.PendingFleets)
                {
                    if (!OffensiveDispatch.IsCombatFleetAction(f.Kind) || !seenFleets.Add(FleetKey(f))) continue;
                    sent++;
                    sentHulls += f.Squadron != null ? f.Squadron.Count : 0;
                    string k = f.Kind.ToString();
                    int c; sentByKind.TryGetValue(k, out c); sentByKind[k] = c + 1;
                }
                foreach (FightRecord f in me.Fights)
                {
                    if (!seenFights.Add(FightKey(f))) continue;
                    if (f.Attacking)
                    {
                        if (f.AttackerWon) won++; else lostFights++;
                        hullsLost += f.AttackerHullsLost;
                    }
                    else if (f.Won) defWon++; else defLost++;
                }
                var now2 = new HashSet<string>(StringComparer.Ordinal);
                foreach (SpatialNode n in world.Graph.OwnedBy(me.Tag)) now2.Add(n.Id);
                foreach (string id in owned)
                {
                    if (now2.Contains(id)) continue;
                    SpatialNode n;
                    string to = world.Graph.Nodes.TryGetValue(id, out n) ? n.OwnerFactionTag : null;
                    bool pl;
                    if (string.IsNullOrEmpty(to)) lostToNone++;
                    else if (isPlayer.TryGetValue(to, out pl) && pl) lostToPlayer++;
                    else if (string.Equals(to, NeutralFaction.Tag, StringComparison.OrdinalIgnoreCase)) lostToNone++;
                    else { lostToNpc++; int c; takers.TryGetValue(to, out c); takers[to] = c + 1; }
                }
                foreach (string id in now2) if (!owned.Contains(id)) gained++;
                owned = now2;

                if ((tick + 1) % (ticksPerDay / 4) == 0)
                    Console.Error.WriteLine("fctm-guards: " + ((tick + 1) * minutesPerTick / 60) + "h of " + (days * 24) + "h, "
                        + (DateTime.UtcNow - wall).TotalSeconds.ToString("0", inv) + "s");
                if ((tick + 1) % ticksPerReport == 0)
                {
                    int hours = (tick + 1) * minutesPerTick / 60;
                    HullRegistry.Refresh(me, world, tuning, null);
                    Console.WriteLine(Snapshot(me, world, tuning, hours % 24 == 0 ? "day " + (hours / 24) : "hour " + hours));
                    var kinds = new List<string>();
                    foreach (KeyValuePair<string, int> kv in sentByKind) kinds.Add(kv.Key + ":" + kv.Value);
                    kinds.Sort(StringComparer.Ordinal);
                    var tk = new List<string>();
                    foreach (KeyValuePair<string, int> kv in takers) tk.Add(kv.Key + ":" + kv.Value);
                    tk.Sort(StringComparer.Ordinal);
                    Console.WriteLine("  cumulative: attacks sent=" + sent + " (" + string.Join(",", kinds.ToArray()) + ") hulls sent=" + sentHulls
                        + " landed=" + won + " failed=" + lostFights + " attackerHullsLost=" + hullsLost
                        + " | defences held=" + defWon + " fell=" + defLost
                        + " | nodes lost toNpc=" + lostToNpc + " (" + string.Join(",", tk.ToArray()) + ") toPlayer=" + lostToPlayer
                        + " abandoned=" + lostToNone + " gained=" + gained + " owned=" + owned.Count
                        + "\n  built=" + Joined(built) + " refusals weak=" + refusedWeak + " busy=" + refusedBusy
                        + " beyond=" + refusedBeyond + " resized=" + resized
                        + " credits=" + world.GetTreasury(me.Tag).ToString(inv)
                        + " | wall " + (DateTime.UtcNow - wall).TotalSeconds.ToString("0", inv) + "s");
                }
            }
            if (logWriter != null) logWriter.Dispose();
            return 0;
        }

        /// <summary>One line of the faction's hull split and the guard held per nest.</summary>
        internal static string Snapshot(FactionState st, WorldModel world, FactionTuning tuning, string label)
        {
            CultureInfo inv = CultureInfo.InvariantCulture;
            var duty = new Dictionary<string, string>(StringComparer.Ordinal);
            var wantSq = new Dictionary<string, int>(StringComparer.Ordinal);
            List<FleetRoster> rosters = FleetPlanner.ActiveRosters(st, tuning);
            if (rosters != null)
                foreach (FleetRoster r in rosters)
                    if (r != null && r.Id != null) { duty[r.Id] = r.Duty; wantSq[r.Id] = r.Squadrons; }
            int armed = 0, guard = 0, raid = 0, free = 0, freeParked = 0, raidParked = 0, otherRoster = 0;
            double armedDps = 0, guardDps = 0, drawDps = 0;
            var nestDps = new SortedDictionary<string, double>(StringComparer.Ordinal);
            foreach (Hull h in st.Hulls)
            {
                double dps = ShipPool.TotalDps(world.PrefabCatalogue.WeaponBands(h.PrefabId));
                if (dps <= 0) continue;
                armed++; armedDps += dps;
                string d = null;
                if (h.RosterId != null) duty.TryGetValue(h.RosterId, out d);
                if (h.RosterId == null)
                {
                    free++;
                    if (h.State == HullState.Parked) { freeParked++; drawDps += dps; }
                }
                else if (d == RosterDuty.Guard)
                {
                    guard++; guardDps += dps;
                    double x; nestDps.TryGetValue(h.RosterId, out x); nestDps[h.RosterId] = x + dps;
                }
                else if (d == RosterDuty.Raid)
                {
                    raid++;
                    if (h.State == HullState.Parked) { raidParked++; drawDps += dps; }
                }
                else otherRoster++;
            }
            var sb = new StringBuilder();
            sb.Append(label).Append(": armed=").Append(armed).Append(" (").Append((armedDps / 1000).ToString("0", inv)).Append("k)")
              .Append(" guard=").Append(guard).Append(" (").Append((guardDps / 1000).ToString("0", inv)).Append("k)")
              .Append(" raidRoster=").Append(raid).Append(" free=").Append(free).Append(" other=").Append(otherRoster)
              .Append(" drawableParked=").Append(freeParked + raidParked).Append(" (").Append((drawDps / 1000).ToString("0", inv)).Append("k)");
            RaidRosterSizing rs = st.RaidSizing;
            if (rs != null)
            {
                long raidWanted = 0;
                FleetRoster rr = FleetPlanner.RaidTemplate(FleetPlanner.RostersFor(tuning, st.PersonalityId));
                if (rr != null && rr.Slots != null)
                    foreach (FleetRosterSlot slot in rr.Slots) if (slot != null) raidWanted += (long)slot.Count * rs.Squadrons;
                sb.Append("\n  raid roster: squadrons wanted=").Append(rs.Squadrons).Append(" floor=").Append(rs.FloorSquadrons)
                  .Append(" hulls filled=").Append(raid).Append('/').Append(raidWanted)
                  .Append(" set by=").Append(rs.Least != null ? rs.Least.Target + " " + (rs.Least.TargetTag ?? "?")
                                                  + " need=" + (rs.Least.NeedDps / 1000).ToString("0", inv) + "k" : "none")
                  .Append(" shortfalls=").Append(rs.Shortfalls);
            }
            sb.Append("\n  guard per nest kDPS [squadrons]:");
            foreach (KeyValuePair<string, int> kv in wantSq)
            {
                string d; duty.TryGetValue(kv.Key, out d);
                if (d != RosterDuty.Guard) continue;
                double x; nestDps.TryGetValue(kv.Key, out x);
                sb.Append(' ').Append(kv.Key.Substring(kv.Key.IndexOf('@') + 1)).Append('=').Append((x / 1000).ToString("0", inv))
                  .Append('[').Append(kv.Value).Append(']');
            }
            return sb.ToString();
        }

        private static string Joined(SortedDictionary<string, int> counts)
        {
            var parts = new List<string>();
            foreach (KeyValuePair<string, int> kv in counts) parts.Add(kv.Key + ":" + kv.Value);
            return parts.Count > 0 ? string.Join(",", parts.ToArray()) : "none";
        }

        /// <summary>The live server's recipe cache (<c>item_recipe_cache.json</c>), read as written.</summary>
        internal sealed class CachedRecipes : IRecipeRegistry
        {
            private readonly List<ConversionRecipe> _all;
            private readonly Dictionary<string, List<ConversionRecipe>> _byOutput =
                new Dictionary<string, List<ConversionRecipe>>(StringComparer.Ordinal);
            public int PrefabCount;

            public CachedRecipes(string path)
            {
                _all = Newtonsoft.Json.JsonConvert.DeserializeObject<List<ConversionRecipe>>(File.ReadAllText(path))
                       ?? new List<ConversionRecipe>();
                foreach (ConversionRecipe r in _all)
                {
                    if (r == null || r.Outputs == null) continue;
                    foreach (RecipeItem o in r.Outputs)
                    {
                        string key = o.TypeId + "/" + o.SubTypeId;
                        List<ConversionRecipe> list;
                        if (!_byOutput.TryGetValue(key, out list)) _byOutput[key] = list = new List<ConversionRecipe>();
                        list.Add(r);
                        if (o.TypeId == "Prefab") PrefabCount++;
                    }
                }
            }

            public IEnumerable<ConversionRecipe> GetRecipesFor(string outputTypeId, string outputSubTypeId)
            {
                List<ConversionRecipe> list;
                return _byOutput.TryGetValue(outputTypeId + "/" + outputSubTypeId, out list) ? list : new List<ConversionRecipe>();
            }
            public IEnumerable<ConversionRecipe> AllRecipes { get { return _all; } }
            public int Count { get { return _all.Count; } }
        }

        private static string FleetKey(PendingFleetAction f)
        {
            return f.FleetId ?? (f.OriginNodeId + ">" + f.TargetNodeId + "@" + f.DepartedUtc.Ticks.ToString(CultureInfo.InvariantCulture));
        }

        private static string FightKey(FightRecord f)
        {
            return f.Utc.Ticks.ToString(CultureInfo.InvariantCulture) + "|" + f.NodeId + "|" + f.OpponentTag + "|" + f.Kind
                + "|" + f.Attacking + "|" + f.AttackerDps.ToString(CultureInfo.InvariantCulture);
        }
    }
}
