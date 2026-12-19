using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using Factions.Core;

namespace Factions.Sim
{
    /// <summary><c>war-cost &lt;dataDir&gt; [raidsPerPair] [passes]</c>: wall time, per fleet pass, of the war
    /// bookkeeping every NPC runs at the top of <see cref="FleetManager"/>'s pass — the ledger prune, the
    /// answer permits, the standing against every player at war with it, and the muster threat — on a
    /// production snapshot, with every player faction raiding every NPC <c>raidsPerPair</c> times in the window
    /// and half of them answered. Also times the scan source <see cref="MusterThreat"/> no longer reads, for
    /// comparison.</summary>
    internal static class WarCostScenario
    {
        internal static int Run(string dataDir, int raids, int passes)
        {
            var store = new FactionStore(dataDir);
            List<IndexEntry> entries = store.LoadIndex();
            if (entries.Count == 0) { Console.Error.WriteLine("No faction index at " + dataDir); return 1; }
            FactionTuning tuning = Program.LoadSimTuning(dataDir);
            CatalogueLoadStats catStats;
            SimFuelCatalogue cat = SimFuelCatalogue.Load(Path.Combine(dataDir, "prefab_catalogue.json"), out catStats);
            var world = new WorldModel(new SeededRandom(20261217)) { Tuning = tuning, PrefabCatalogue = cat };
            world.UtcNow = new DateTime(2026, 12, 16, 19, 0, 0, DateTimeKind.Utc);
            var states = new List<FactionState>();
            foreach (IndexEntry e in entries)
            {
                BrainDoc doc = store.LoadBrain(e.Tag);
                if (doc != null) states.Add(FactionStore.ApplyBrainDoc(doc, world.Graph, tuning.CampaignCooldown));
            }
            var players = new List<FactionState>();
            var npcs = new List<FactionState>();
            foreach (FactionState s in states) (s.IsPlayerFaction ? players : npcs).Add(s);
            int id = 0;
            foreach (FactionState npc in npcs)
            {
                npc.WarRaids.Clear();
                foreach (FactionState p in players)
                    for (int i = 0; i < raids; i++)
                    {
                        DateTime at = world.UtcNow.AddMinutes(-(i * 60.0) % tuning.ActiveWarWindowMinutes);
                        npc.WarRaids.Add(new WarRaid { Utc = at, OpponentTag = p.Tag, FleetId = "in" + (++id), Incoming = true, Dps = 100000 + i });
                        if (i % 2 == 0)
                            npc.WarRaids.Add(new WarRaid { Utc = at, OpponentTag = p.Tag, FleetId = "out" + (++id), Incoming = false, Dps = 50000 });
                    }
            }
            var inv = CultureInfo.InvariantCulture;
            Console.Error.WriteLine("nodes=" + world.Graph.Nodes.Count + " npcs=" + npcs.Count + " players=" + players.Count
                                    + " raidsPerPair=" + raids + " passes=" + passes);
            var war = new Stopwatch();
            var muster = new Stopwatch();
            var scan = new Stopwatch();
            double sink = 0;
            for (int pass = 0; pass < passes; pass++)
            {
                foreach (FactionState npc in npcs)
                {
                    war.Start();
                    WarLedger.Prune(npc, world.UtcNow, tuning);
                    WarLedger.RefreshAnswerTargets(npc, states, world.UtcNow, tuning);
                    foreach (FactionState p in players) sink += WarLedger.Standing(npc, p.Tag, states, world.UtcNow, tuning).Room;
                    war.Stop();
                    muster.Start();
                    sink += MusterThreat.Strongest(npc, states, world, tuning).Dps;
                    muster.Stop();
                    scan.Start();
                    var sources = new List<FactionKnowledge>(1) { npc.Knowledge };
                    foreach (FactionState p in players)
                        sink += FactionIntelEstimate.Estimate(p.Tag, world.Graph, sources, null, world.UtcNow,
                                                              tuning.DiscoveryHorizon, tuning).StrengthDps;
                    scan.Stop();
                }
            }
            Console.WriteLine("war_ms_per_pass=" + (war.Elapsed.TotalMilliseconds / passes).ToString("0.000", inv)
                              + " muster_ms_per_pass=" + (muster.Elapsed.TotalMilliseconds / passes).ToString("0.000", inv)
                              + " removed_scan_ms_per_pass=" + (scan.Elapsed.TotalMilliseconds / passes).ToString("0.000", inv)
                              + " sink=" + (sink > 0 ? "1" : "0"));
            return 0;
        }
    }
}
