using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using Factions.Core;

namespace Factions.Sim
{
    /// <summary>Two checks on <see cref="NpcFleetSightings"/> (FAC-686).
    ///
    /// <para><c>sighting-reach &lt;dataDir&gt; &lt;routesFile&gt; [tag...]</c>: for each logged player raid route
    /// (<c>origin target prefab count dps dispatches day</c>), the best tier each named NPC's node sensors grade
    /// the squadron at anywhere along the straight line from origin to target, and its closest approach to that
    /// NPC's nearest node. Node sensors only, at the snapshot's estate; planet detours on the real route are
    /// not modelled.</para>
    ///
    /// <para><c>sighting-cost [npcs] [nodesPerNpc] [playerFleets]</c>: wall time of one pass on a synthetic
    /// world.</para></summary>
    internal static class SightingReachScenario
    {
        internal static int Reach(string dataDir, string routesPath, IList<string> tags)
        {
            var store = new FactionStore(dataDir);
            List<IndexEntry> entries = store.LoadIndex();
            if (entries.Count == 0) { Console.Error.WriteLine("No faction index at " + dataDir); return 1; }
            FactionTuning tuning = Program.LoadSimTuning(dataDir);
            CatalogueLoadStats catStats;
            SimFuelCatalogue cat = SimFuelCatalogue.Load(Path.Combine(dataDir, "prefab_catalogue.json"), out catStats);
            PlanetLoadStats planetStats;
            SimAbsolutePlanetCatalogue planets = SimAbsolutePlanetCatalogue.Load(Path.Combine(dataDir, "planets.json"), out planetStats);
            var world = new WorldModel(new SeededRandom(20261216)) { Tuning = tuning, PrefabCatalogue = cat, Planets = planets };
            world.UtcNow = new DateTime(2026, 12, 16, 19, 0, 0, DateTimeKind.Utc);
            foreach (IndexEntry e in entries)
            {
                BrainDoc doc = store.LoadBrain(e.Tag);
                if (doc != null) FactionStore.ApplyBrainDoc(doc, world.Graph, tuning.CampaignCooldown);
            }
            if (tags == null || tags.Count == 0) tags = new[] { "FCTM" };
            SensorOcclusion occlusion = SensorOcclusion.From(planets, tuning);
            var sensorsOf = new Dictionary<string, List<SensorSource>>(StringComparer.Ordinal);
            foreach (string tag in tags)
            {
                var s = new List<SensorSource>();
                FleetSensing.CollectNodeSensors(world.Graph, tag, tuning, s);
                sensorsOf[tag] = s;
                Console.Error.WriteLine(tag + " sensors=" + s.Count);
            }
            var inv = CultureInfo.InvariantCulture;
            Console.WriteLine("origin,target,prefab,hulls,dps,dispatches,day,signature," + string.Join(",", Header(tags)));
            foreach (string raw in File.ReadAllLines(routesPath))
            {
                string[] p = raw.Trim().Split(' ');
                if (p.Length < 7) continue;
                SpatialNode from, to;
                if (!world.Graph.Nodes.TryGetValue(p[0], out from) || !world.Graph.Nodes.TryGetValue(p[1], out to)) continue;
                int hulls = int.Parse(p[3], inv);
                var f = new PendingFleetAction
                {
                    ActorTag = "NBS", Kind = ActionKind.Raid, ShipPrefabId = p[2], ConvoySize = hulls,
                    OriginPosKm = from.Position, TargetPosKm = to.Position,
                    WeaponBands = new List<WeaponBand>(ShipPool.ConvoyWeaponBands(cat, p[2], hulls)),
                };
                double signature = FleetSensing.SignatureOf(f, cat, null, tuning, world.UtcNow);
                var cols = new List<string>();
                foreach (string tag in tags)
                {
                    List<SensorSource> sensors = sensorsOf[tag];
                    IntelTier best = IntelTier.None;
                    double closest = double.MaxValue;
                    for (int i = 0; i <= 100; i++)
                    {
                        double r = i / 100.0;
                        var pos = new Vec3(from.Position.X + (to.Position.X - from.Position.X) * r,
                                           from.Position.Y + (to.Position.Y - from.Position.Y) * r,
                                           from.Position.Z + (to.Position.Z - from.Position.Z) * r);
                        foreach (SensorSource s in sensors) closest = Math.Min(closest, s.PositionKm.DistanceTo(pos));
                        SensorReading reading = FleetSensing.Measure(sensors, pos, signature, 0.0, occlusion);
                        IntelTier tier = IntelGrade.ObservedTier(reading, IntelTier.None, tuning);
                        if (tier > best) best = tier;
                    }
                    cols.Add(best.ToString());
                    cols.Add(closest == double.MaxValue ? "" : closest.ToString("0", inv));
                }
                Console.WriteLine(string.Join(",", p[0], p[1], p[2], p[3], p[4], p[5], p[6],
                                              signature.ToString("0.00", inv), string.Join(",", cols)));
            }
            return 0;
        }

        private static IEnumerable<string> Header(IList<string> tags)
        {
            foreach (string t in tags) { yield return t + "Tier"; yield return t + "ClosestKm"; }
        }

        internal static int Cost(int npcs, int nodesPerNpc, int playerFleets)
        {
            FactionTuning t = Program.LoadSimTuning();
            var world = new WorldModel(new SeededRandom(7)) { Tuning = t, PrefabCatalogue = new NullCat() };
            world.UtcNow = new DateTime(2026, 12, 16, 12, 0, 0, DateTimeKind.Utc);
            var rng = new Random(7);
            var states = new List<FactionState>();
            for (int i = 0; i < npcs; i++)
            {
                var st = new FactionState { Tag = "N" + i, RngSeed = i };
                for (int k = 0; k < nodesPerNpc; k++)
                {
                    SpatialNode n = world.Graph.Add(new Vec3(rng.Next(-2000, 2000), rng.Next(-2000, 2000), rng.Next(-2000, 2000)), 0.5, st.Tag + "_" + k);
                    n.OwnerFactionTag = st.Tag;
                }
                states.Add(st);
            }
            var players = new FactionState { Tag = "PLY", IsPlayerFaction = true };
            for (int i = 0; i < playerFleets; i++)
            {
                var at = new Vec3(rng.Next(-2000, 2000), rng.Next(-2000, 2000), rng.Next(-2000, 2000));
                var to = new Vec3(rng.Next(-2000, 2000), rng.Next(-2000, 2000), rng.Next(-2000, 2000));
                players.PendingFleets.Add(new PendingFleetAction
                {
                    ActorTag = "PLY", FleetId = "F" + i, Kind = ActionKind.Raid, ConvoySize = 1 + rng.Next(40),
                    OriginPosKm = at, TargetPosKm = to,
                    DepartedUtc = world.UtcNow.AddMinutes(-5), EstimatedArrivalUtc = world.UtcNow.AddMinutes(30),
                    WeaponBands = new List<WeaponBand> { new WeaponBand { Dps = 1000 + rng.Next(100000), RangeM = 800 } },
                });
            }
            states.Add(players);
            NpcFleetSightings.Observe(states, world, t, world.UtcNow.AddSeconds(-t.NpcSightingIntervalSeconds));   // warm-up
            const int runs = 20;
            var sw = Stopwatch.StartNew();
            NpcFleetSightings.PassStats stats = default(NpcFleetSightings.PassStats);
            for (int r = 0; r < runs; r++) stats = NpcFleetSightings.Observe(states, world, t, world.UtcNow.AddSeconds(-t.NpcSightingIntervalSeconds));
            sw.Stop();
            var inv = CultureInfo.InvariantCulture;
            Console.WriteLine("npcs=" + npcs + " nodes=" + npcs * nodesPerNpc + " playerFleets=" + stats.PlayerFleets
                              + " tests=" + stats.Tests + " msPerPass=" + (sw.Elapsed.TotalMilliseconds / runs).ToString("0.00", inv)
                              + " everySeconds=" + t.NpcSightingIntervalSeconds.ToString("0", inv));
            return 0;
        }

        private sealed class NullCat : IPrefabCatalogue
        {
            public long CargoLiters(string prefabId) { return 0; }
            public IReadOnlyDictionary<string, long> GasTankLiters(string prefabId) { return new Dictionary<string, long>(); }
            public long Cost(string prefabId) { return 0; }
            public string FactionHint(string prefabId) { return "All"; }
            public IReadOnlyList<WeaponBand> WeaponBands(string prefabId) { return new WeaponBand[0]; }
            public string GridSize(string prefabId) { return "Small"; }
            public IReadOnlyList<string> GetNamesForRole(string role, string factionHint) { return new string[0]; }
            public IReadOnlyDictionary<ThrustDirection, IReadOnlyList<ThrustBand>> ThrustBands(string prefabId)
            {
                return new Dictionary<ThrustDirection, IReadOnlyList<ThrustBand>>();
            }
            public double DryMassKg(string prefabId) { return 0; }
            public double DrillYieldScore(string prefabId) { return 0; }
        }
    }
}
