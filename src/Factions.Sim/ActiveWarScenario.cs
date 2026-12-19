using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Factions.Core;

namespace Factions.Sim
{
    /// <summary>
    /// The active-war answer and the station limit (FAC-685) on a synthetic world: an NPC (FCTM,
    /// factorum, ~1.4M DPS of drones, no pact) and SPRT against a player faction that raids FCTM (or, in
    /// <c>sprtonly</c>, SPRT) at a set rate and captures FCTM outposts at a set rate. Runs the real <see cref="FleetManager"/> and <see cref="PendingFleetResolver"/> minute by
    /// minute and reports, per day, the answers sent, refused and landed, hulls lost, the player's
    /// stations lost, and FCTM's fleet.
    ///
    /// <para>What it does not represent: the player's raids are injected into the war ledger, not
    /// flown, so SPRT's ground takes no damage from them; the player's guard response is priced by the
    /// commit gate but never sails; no allied interceptors (MEMN, UVCO, UNGD); no Fight Control field;
    /// FCTM's yard is a flat 107 drones a day at home, not the shipyard, so the muster plan is computed but
    /// not built. A player capture is an injected change of hands, not a flown conquest. The brain does not run, so the
    /// standing campaign is a fixed SeizeRegion over the player's nodes.</para>
    ///
    /// <para>Usage: <c>active-war &lt;case&gt; [seed] [days] [prefab_catalogue.json]</c>, case one of <c>heavy</c> (38 raids a day at
    /// 5.04M DPS on FCTM, one FCTM outpost captured a day), <c>small</c> (2 a day at 150k against a 3-node
    /// player, no captures), <c>stops</c> (heavy for two days, then nothing), <c>calm</c> (heavy, with the
    /// active-war window off), <c>nocapture</c> (heavy raids, no captures), <c>sprtonly</c> (heavy, every raid
    /// on SPRT), <c>partners</c> (sprtonly, with SPRT's production pact partners IGSL and ISBT). A <c>-sensed</c> suffix runs
    /// every faction's knowledge sweep, as a server does.</para>
    /// </summary>
    internal static class ActiveWarScenario
    {
        private sealed class Cat : IPrefabCatalogue
        {
            public long CargoLiters(string prefabId) { return 0; }
            public IReadOnlyDictionary<string, long> GasTankLiters(string prefabId) { return new Dictionary<string, long>(); }
            public long Cost(string prefabId) { return 0; }
            public string FactionHint(string prefabId) { return "All"; }
            public IReadOnlyList<WeaponBand> WeaponBands(string prefabId)
            {
                float dps = prefabId == "RailDrone" ? 3100f : prefabId == "F16x" ? 7200f : 0f;
                return dps > 0 ? new[] { new WeaponBand { Dps = dps, RangeM = 800 } } : new WeaponBand[0];
            }
            public string GridSize(string prefabId) { return "Small"; }
            public IReadOnlyList<string> GetNamesForRole(string role, string factionHint) { return new string[0]; }
            public IReadOnlyDictionary<ThrustDirection, IReadOnlyList<ThrustBand>> ThrustBands(string prefabId)
            {
                return new Dictionary<ThrustDirection, IReadOnlyList<ThrustBand>>();
            }
            public double DryMassKg(string prefabId) { return 0; }
            public double DrillYieldScore(string prefabId) { return 0; }
        }

        internal static int Run(string scenario, int seed, int days, string cataloguePath)
        {
            if (days <= 0) days = 4;
            // "<case>-flat": the revanchism weights at zero, the before half of an A/B (FAC-695).
            bool sensed = scenario != null && scenario.EndsWith("-sensed", StringComparison.Ordinal);
            if (sensed) scenario = scenario.Substring(0, scenario.Length - 7);
            bool flat = scenario != null && scenario.EndsWith("-flat", StringComparison.Ordinal);
            if (flat) scenario = scenario.Substring(0, scenario.Length - 5);
            bool small = scenario == "small";
            int raidsPerDay = small ? 2 : 38;
            int raidDays = scenario == "stops" ? 2 : days;
            int capturesPerDay = small || scenario == "nocapture" ? 0 : 1;
            bool partners = scenario == "partners";
            bool onSprt = scenario == "sprtonly" || partners;
            float raidDps = small ? 150000f : 5040000f;

            FactionTuning t = Program.LoadSimTuning();
            if (scenario == "calm") t.ActiveWarWindowMinutes = 0;
            if (flat) { t.RevanchismQualityBoost = 0; t.RevanchismPartnerQualityBoost = 0; }
            t.RaidMaxIncomeFractionPerWindow = 0; t.RaidBudgetFloor = 1000000000; t.RaidWealthFractionPerWindow = 0;
            IPrefabCatalogue cat = new Cat();
            string drone = "RailDrone", guard = "F16x";
            if (!string.IsNullOrEmpty(cataloguePath))
            {
                CatalogueLoadStats stats;
                cat = SimFuelCatalogue.Load(cataloguePath, out stats);
                drone = "DS_Factorum_RailDrone";
            }
            var world = new WorldModel(new SeededRandom(seed)) { Tuning = t, PrefabCatalogue = cat };
            DateTime t0 = new DateTime(2026, 12, 10, 0, 0, 0, DateTimeKind.Utc);
            world.UtcNow = t0;
            var rng = new Random(seed);

            // FCTM: eleven nodes, ~1.4M DPS of drones, the bulk at four depots.
            double perDrone = ShipPool.TotalDps(ShipPool.ConvoyWeaponBands(cat, drone, 1));
            int fleet = (int)(1400000 / Math.Max(1, perDrone));
            int[] drones = { fleet * 35 / 100, fleet * 30 / 100, fleet * 20 / 100, fleet * 15 / 100, 0, 0, 0, 0, 0, 0, 0 };
            for (int i = 0; i < drones.Length; i++)
            {
                SpatialNode n = Node(world, "F" + i, "FCTM", new Vec3(-400 + rng.Next(-80, 80), rng.Next(-80, 80), i * 30), 20000);
                if (drones[i] > 0) n.ShipStock[drone] = drones[i];
            }
            for (int i = 0; i < 3; i++) Node(world, "S" + i, "SPRT", new Vec3(-200, 100 + i * 30, 0), 5000);
            // FCTM outposts the player captures, and FCTM may retake.
            for (int i = 0; i < 10; i++)
            {
                SpatialNode o = Node(world, "O" + i, "FCTM", new Vec3(0 + rng.Next(-60, 60), rng.Next(-60, 60), i * 20), 1300);
                o.OwnedSinceUtc = t0.AddDays(-5);
            }

            // The player: NBS-like (twelve lightly gunned nodes, 82 F16x parked at a depot) or a small
            // faction (three nodes, ten F16x).
            int playerNodes = small ? 3 : 12;
            var candidates = new List<string>();
            for (int i = 0; i < playerNodes; i++)
            {
                SpatialNode n = Node(world, "P" + i, "PLY", new Vec3(300 + rng.Next(-60, 60), rng.Next(-60, 60), i * 20), small ? 5000 : 1300);
                n.OwnedSinceUtc = t0.AddDays(-5);
                candidates.Add(n.Id);
            }
            world.Graph.Nodes["P0"].ShipStock[guard] = small ? 10 : 82;
            foreach (SpatialNode a in world.Graph.Nodes.Values)
                foreach (SpatialNode b in world.Graph.Nodes.Values)
                    if (string.CompareOrdinal(a.Id, b.Id) < 0) world.Graph.Connect(a.Id, b.Id);
            world.SetTreasury("FCTM", 10000000000L);
            world.SetTreasury("SPRT", 150000000L);
            world.SetTreasury("PLY", 1000000000L);

            var fctm = new FactionState { Tag = "FCTM", PersonalityId = "factorum", RngSeed = seed + 1 };
            var sprt = new FactionState { Tag = "SPRT", PersonalityId = "raider", RngSeed = seed + 2 };
            var ply = new FactionState { Tag = "PLY", IsPlayerFaction = true, RngSeed = seed + 3 };
            fctm.Relations["PLY"] = -1; sprt.Relations["PLY"] = -1;
            var objective = new CampaignObjective { Kind = CampaignObjectiveKind.SeizeRegion, Cause = CampaignCause.Predation };
            foreach (string c in candidates) objective.Candidates.Add(c);
            for (int i = 0; i < 10; i++) objective.Candidates.Add("O" + i);
            var focus = new CampaignFocus { Id = "conquest:sim", CenterNodeId = "F0", SetAtUtc = t0, ExpiresAtUtc = t0.AddDays(days + 1) };
            focus.RegionMembers.Add("F0");
            focus.Objectives.Add(objective);
            fctm.CampaignFoci.Add(focus);
            var states = new List<FactionState> { fctm, sprt, ply };
            // SPRT's pact partners as on production (12-16): IGSL at 1.0 with the player, ISBT at 0.787, their
            // armed stock from the brains, at four nodes each. Their campaign candidates are re-ranked through
            // the brain's own target gate every hour (OffensiveCampaigns.IsCampaignTarget); nomination itself
            // is not run.
            var partnerObjectives = new List<KeyValuePair<FactionState, CampaignObjective>>();
            if (partners)
            {
                string[][] stock =
                {
                    new[] { "IGSL", "1.0", "Wakizashi:94", "Nagamaki:75", "Yari:38", "DS_Sentinel:26" },
                    new[] { "ISBT", "0.787", "Wakizashi:211", "Yari:120", "Nagamaki:6" },
                };
                sprt.PactWith.Add("IGSL"); sprt.PactWith.Add("ISBT");
                for (int k = 0; k < stock.Length; k++)
                {
                    string tag = stock[k][0];
                    var pst = new FactionState { Tag = tag, PersonalityId = tag == "IGSL" ? "mercantile" : "default", RngSeed = seed + 10 + k };
                    pst.Relations["PLY"] = double.Parse(stock[k][1], CultureInfo.InvariantCulture);
                    pst.PactWith.Add("SPRT"); pst.PactWith.Add(k == 0 ? "ISBT" : "IGSL");
                    world.SetTreasury(tag, 1000000000L);
                    for (int i = 0; i < 4; i++)
                    {
                        SpatialNode n = Node(world, tag.Substring(0, 2) + i, tag, new Vec3(100 + rng.Next(-60, 60), 200 + k * 100 + rng.Next(-40, 40), i * 25), 8000);
                        for (int j = 2; j < stock[k].Length; j++)
                        {
                            string[] ps = stock[k][j].Split(':');
                            n.ShipStock[ps[0]] = int.Parse(ps[1], CultureInfo.InvariantCulture) / 4;
                        }
                        foreach (SpatialNode other in world.Graph.Nodes.Values)
                            if (other.Id != n.Id) world.Graph.Connect(n.Id, other.Id);
                    }
                    var pob = new CampaignObjective { Kind = CampaignObjectiveKind.Terrorise, Cause = CampaignCause.Predation };
                    var pfocus = new CampaignFocus { Id = "raid:" + tag, CenterNodeId = tag.Substring(0, 2) + "0", SetAtUtc = t0, ExpiresAtUtc = t0.AddDays(days + 1) };
                    pfocus.RegionMembers.Add(pfocus.CenterNodeId);
                    pfocus.Objectives.Add(pob);
                    pst.CampaignFoci.Add(pfocus);
                    partnerObjectives.Add(new KeyValuePair<FactionState, CampaignObjective>(pst, pob));
                    states.Add(pst);
                }
            }

            var fleets = new FleetManager();
            // "<case>-sensed": every faction's knowledge sweep runs on the host's cadence (owned nodes and fleet
            // legs, armament readings from the gate's census), as on a server; without it nobody senses anything.
            NodeProximityIndex sweepIndex = sensed
                ? NodeProximityIndex.Build(world.Graph, Math.Max(50.0, t.SensorNodePassiveRangeKm * Signature.Max)) : null;
            var log = new List<string>();
            var inv = CultureInfo.InvariantCulture;
            Console.WriteLine("drone=" + drone + " dpsEach=" + perDrone.ToString("0", CultureInfo.InvariantCulture) + " fleet=" + fleet
                              + " guardDps=" + ShipPool.TotalDps(ShipPool.ConvoyWeaponBands(cat, guard, 1)).ToString("0", CultureInfo.InvariantCulture));
            Console.WriteLine("case=" + scenario + " seed=" + seed + " raidsPerDay=" + raidsPerDay + " raidDps=" + raidDps
                              + " raidDays=" + raidDays + " window=" + t.ActiveWarWindowMinutes);
            Console.WriteLine("day,playerRaids,playerCaptures,answersSent,warAllowanceHeld,warSizeRefused,reserveRefused,otherRefused,answersLanded,hullsLostPerAnswer,captureLimitHeld,captureHeld,playerStationsLost,retakes,fctmDrones,maxConvoy,musterThreat,musterAddedDps,answersByTag,outpostsHeldByFctm,npcDispatches,probes,npcLanded,npcHullsLost,fleetTickUs,atkPly,probesPly,refPly,landPly,atkLostPly,plyHulls,plyGuardsSent,plyGuardHullsSent,plyShipsLost");
            int injected = 0, captured = 0;
            for (int day = 0; day < days; day++)
            {
                int raids = 0, sent = 0, heldWar = 0, sizeRef = 0, reserveRef = 0, otherRef = 0, landed = 0, lost = 0, maxConvoy = 0;
                int npcDispatches = 0, probes = 0;
                int atkPly = 0, probesPly = 0, refPly = 0, plyGuards = 0, plyGuardHulls = 0, plyShipsLost = 0;
                long tickTicks = 0, tickCount = 0;
                int caps = 0, limitHeld = 0, captureHeld = 0;
                var byTag = new SortedDictionary<string, int>(StringComparer.Ordinal);
                DateTime dayStart = world.UtcNow;
                for (int minute = 0; minute < 24 * 60; minute++)
                {
                    world.UtcNow = world.UtcNow.AddMinutes(1);
                    if (day < raidDays && minute % (24 * 60 / raidsPerDay) == 0)
                    {
                        var raid = new PendingFleetAction
                        {
                            ActorTag = "PLY", FleetId = "R" + (++injected), Kind = ActionKind.Raid,
                            WeaponBands = new List<WeaponBand> { new WeaponBand { Dps = raidDps, RangeM = 800 } },
                        };
                        WarLedger.RecordIncoming(onSprt ? sprt : fctm, ply, raid, world.UtcNow, t);
                        raids++;
                    }
                    if (day < raidDays && capturesPerDay > 0 && minute % (24 * 60 / capturesPerDay) == 360 && captured < 10)
                    {
                        string target = "O" + captured;
                        if (world.Graph.Nodes[target].OwnerFactionTag == "FCTM" && world.CaptureNode("PLY", target) != null) { caps++; }
                        captured++;
                    }
                    // The brain does not run, so the standing objective's order is re-ranked here by the one
                    // term the ranking would add over equal-value nodes: the revanchism weight. Stable, so with
                    // the weights at zero the order is the authored one.
                    if (minute % 60 == 0)
                    {
                        List<string> order = objective.Candidates
                            .Select((id, ix) => new { id, ix, w = Revanchism.QualityBoost(fctm, world.Graph.Nodes[id], t) })
                            .OrderByDescending(x => x.w).ThenBy(x => x.ix).Select(x => x.id).ToList();
                        objective.Candidates.Clear();
                        objective.Candidates.AddRange(order);
                    }
                    if (minute % 60 == 0)
                        foreach (KeyValuePair<FactionState, CampaignObjective> po in partnerObjectives)
                        {
                            po.Value.Candidates.Clear();
                            foreach (string c in candidates)
                                if (OffensiveCampaigns.IsCampaignTarget(po.Key, world.Graph.Nodes[c], t, world.UtcNow, false))
                                    po.Value.Candidates.Add(c);
                        }
                    if (sensed && minute % 3 == 0)
                    {
                        Func<SpatialNode, DefenceReading> defenceOf = NodeDefence.Readings(cat, t, states);
                        foreach (FactionState ks in states)
                        {
                            KnowledgeSweep.SweepOwnedNodes(world.Graph, sweepIndex, ks, t, world.UtcNow, null, null, defenceOf);
                            foreach (PendingFleetAction kf in ks.PendingFleets)
                                if (!kf.Intercepted && !kf.Resolved)
                                    KnowledgeSweep.SweepFleetSegment(world.Graph, sweepIndex, ks, kf.CurrentPosKm(world.UtcNow.AddMinutes(-3), t),
                                        kf.CurrentPosKm(world.UtcNow, t), t, world.UtcNow, null, null, null, null, defenceOf);
                        }
                    }
                    var arrivals = new List<string>();
                    PendingFleetResolver.ResolveArrivals(states, world, t, new SeededRandom(unchecked(seed * 7919 + day * 1440 + minute)), arrivals, null);
                    foreach (string a in arrivals) if (a.StartsWith("CAPTURE_HELD", StringComparison.Ordinal)) captureHeld++;
                    foreach (string a in arrivals)
                    {
                        if (!a.StartsWith("SHIP_LOST ", StringComparison.Ordinal) || !a.Contains("] PLY ")) continue;
                        int at = a.IndexOf(" count=", StringComparison.Ordinal);
                        if (at < 0) continue;
                        string s = a.Substring(at + 7); int sp = s.IndexOf(' ');
                        int c; if (int.TryParse(sp > 0 ? s.Substring(0, sp) : s, out c)) plyShipsLost += c;
                    }
                    {
                        log.Clear();
                        long tickStart = System.Diagnostics.Stopwatch.GetTimestamp();
                        fleets.Tick(states, world, t, log);
                        tickTicks += System.Diagnostics.Stopwatch.GetTimestamp() - tickStart;
                        tickCount++;
                        foreach (string l in log)
                        {
                            if (l.StartsWith("FLEET_DISPATCH ", StringComparison.Ordinal) && !l.StartsWith("FLEET_DISPATCH PLY", StringComparison.Ordinal))
                            {
                                npcDispatches++;
                                if (l.EndsWith(" response=unknown", StringComparison.Ordinal) || l.EndsWith(" response=stale", StringComparison.Ordinal)) probes++;
                                if (l.Contains(" targetTag=PLY "))
                                {
                                    atkPly++;
                                    if (l.EndsWith(" response=unknown", StringComparison.Ordinal) || l.EndsWith(" response=stale", StringComparison.Ordinal)) probesPly++;
                                }
                            }
                            if (l.Contains(" RAID_REFUSED ") && l.Contains(" targetTag=PLY ") && !l.StartsWith("PLY ", StringComparison.Ordinal)) refPly++;
                            if (l.StartsWith("PLY GUARD_DISPATCH ", StringComparison.Ordinal))
                            {
                                plyGuards++;
                                int at = l.IndexOf(" count=", StringComparison.Ordinal);
                                if (at > 0)
                                {
                                    string s = l.Substring(at + 7); int sp = s.IndexOf(' ');
                                    int c; if (int.TryParse(sp > 0 ? s.Substring(0, sp) : s, out c)) plyGuardHulls += c;
                                }
                            }
                            if (l.Contains(" WAR_RESPONSE target=")) { sent++; string who = l.Substring(0, l.IndexOf(' ')); int had; byTag.TryGetValue(who, out had); byTag[who] = had + 1; }
                            else if (l.Contains("NODE_RAID_HELD") && l.Contains("why=capture_limit")) limitHeld++;
                            else if (l.StartsWith("CAPTURE_HELD", StringComparison.Ordinal)) captureHeld++;
                            else if (l.Contains(" NODE_RAID_HELD") && l.Contains("why=war_allowance")) heldWar++;
                            else if (l.Contains(" RAID_REFUSED "))
                            {
                                if (l.Contains("why=war_size")) sizeRef++; else if (l.Contains("why=reserve")) reserveRef++; else otherRef++;
                            }
                            if (l.StartsWith("FLEET_DISPATCH FCTM", StringComparison.Ordinal))
                            {
                                int at = l.IndexOf(" convoySize=", StringComparison.Ordinal);
                                if (at > 0)
                                {
                                    string s = l.Substring(at + 12); int sp = s.IndexOf(' ');
                                    int c; if (int.TryParse(sp > 0 ? s.Substring(0, sp) : s, out c) && c > maxConvoy) maxConvoy = c;
                                }
                            }
                        }
                        if (scenario == "calm") sent += log.Count(l => l.StartsWith("FLEET_DISPATCH FCTM", StringComparison.Ordinal));
                    }
                }
                // Replenishment: a flat yard at home.
                SpatialNode home = world.Graph.Nodes["F0"];
                int have; home.ShipStock.TryGetValue(drone, out have);
                home.ShipStock[drone] = have + 107;

                DateTime since = world.UtcNow.AddDays(-1);
                int npcLanded = 0, npcLost = 0;
                foreach (FactionState ns in states)
                {
                    if (ns.IsPlayerFaction) continue;
                    foreach (FightRecord f in ns.Fights)
                    {
                        if (!f.Attacking || f.Utc < since) continue;
                        if (f.AttackerRatio > 0.5) npcLanded++;
                        npcLost += f.AttackerHullsLost;
                    }
                }
                foreach (FightRecord f in fctm.Fights)
                {
                    if (!f.Attacking || f.Utc < since || f.OpponentTag != "PLY") continue;
                    if (f.AttackerRatio > 0.5) landed++;
                    lost += f.AttackerHullsLost;
                }
                int landPly = 0, atkLostPly = 0;
                foreach (FactionState ns in states)
                {
                    if (ns.IsPlayerFaction) continue;
                    foreach (FightRecord f in ns.Fights)
                    {
                        if (!f.Attacking || f.Utc < since || f.OpponentTag != "PLY") continue;
                        if (f.AttackerWon) landPly++;
                        atkLostPly += f.AttackerHullsLost;
                    }
                }
                int plyHulls = 0;
                foreach (SpatialNode n in world.Graph.Nodes.Values)
                    if (n.OwnerFactionTag == "PLY") foreach (int v in n.ShipStock.Values) plyHulls += v;
                foreach (PendingFleetAction f in ply.PendingFleets)
                    if (!f.Resolved && !f.Intercepted && f.Squadron != null) plyHulls += f.Squadron.Count;
                StationTakeLimit.Absorb(world, states, t);
                int stationsLost = ply.StationTakes.Count(k => !k.ByPlayer && k.Utc >= dayStart);
                int retakes = ply.StationTakes.Count(k => !k.ByPlayer && k.Utc >= dayStart && k.NodeId != null && k.NodeId.StartsWith("O", StringComparison.Ordinal));
                int dronesNow = 0;
                foreach (SpatialNode n in world.Graph.Nodes.Values)
                {
                    int d; if (n.OwnerFactionTag == "FCTM" && n.ShipStock.TryGetValue(drone, out d)) dronesNow += d;
                }
                foreach (PendingFleetAction f in fctm.PendingFleets)
                    if (!f.Resolved && f.Squadron != null) dronesNow += f.Squadron.Count(h => h == drone);
                Console.WriteLine(string.Join(",", (day + 1).ToString(inv), raids.ToString(inv), caps.ToString(inv), sent.ToString(inv), heldWar.ToString(inv),
                    sizeRef.ToString(inv), reserveRef.ToString(inv), otherRef.ToString(inv), landed.ToString(inv),
                    (landed + 0 > 0 || sent > 0 ? ((double)lost / Math.Max(1, sent)).ToString("0.0", inv) : "0"),
                    limitHeld.ToString(inv), captureHeld.ToString(inv), stationsLost.ToString(inv), retakes.ToString(inv),
                    dronesNow.ToString(inv), maxConvoy.ToString(inv), ((long)fctm.MusterThreatDps).ToString(inv),
                    ((long)fctm.MusterAddedDps).ToString(inv),
                    string.Join(" ", byTag.Select(kv => kv.Key + ":" + kv.Value.ToString(inv))),
                    world.Graph.Nodes.Values.Count(n => n.Id.StartsWith("O", StringComparison.Ordinal) && n.OwnerFactionTag == "FCTM").ToString(inv),
                    npcDispatches.ToString(inv), probes.ToString(inv), npcLanded.ToString(inv), npcLost.ToString(inv),
                    (tickCount > 0 ? tickTicks * 1e6 / System.Diagnostics.Stopwatch.Frequency / tickCount : 0).ToString("0", inv),
                    atkPly.ToString(inv), probesPly.ToString(inv), refPly.ToString(inv), landPly.ToString(inv), atkLostPly.ToString(inv),
                    plyHulls.ToString(inv), plyGuards.ToString(inv), plyGuardHulls.ToString(inv), plyShipsLost.ToString(inv)));
            }
            return 0;
        }

        private static SpatialNode Node(WorldModel w, string id, string owner, Vec3 pos, float stationDps)
        {
            SpatialNode n = w.Graph.Add(pos, 0.6, id);
            n.OwnerFactionTag = owner; n.HoldStrength = 0.9; n.Radius = 40; n.StableStationId = Math.Abs(id.GetHashCode()) + 1;
            n.StationWeapons = new List<WeaponBand> { new WeaponBand { Dps = stationDps, RangeM = 800 } };
            return n;
        }
    }
}
