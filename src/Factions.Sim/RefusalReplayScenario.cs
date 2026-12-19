using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Factions.Core;

namespace Factions.Sim
{
    /// <summary>Replays logged RAID_REFUSED decisions against a loaded state snapshot: for each
    /// (kind, actor, target) line, prices the target's defence the way the offensive commit gate does
    /// (node defence plus the owner's projected guard response), sizes a squadron through
    /// <see cref="OffensiveDispatch.Dispatch"/>, and asks <see cref="CombatStrength.Survives"/> (the gate
    /// before the expected-duel rule) and <see cref="CombatStrength.RaidCommits"/> (the gate now). The
    /// commit callback always declines, so every replay sees the same world. The raid roster the live
    /// gate would fly is passed, after the hull registry has derived roster reservations. The gate is asked
    /// under the learned tactic matchup, as live.
    ///
    /// <para>Usage: <c>replay-refusals &lt;dataDir&gt; &lt;refusalsFile&gt;</c>, where dataDir holds
    /// index.json, brains/, prefab_catalogue.json, planets.json and tuning_defaults.json, and each
    /// refusals line is <c>kind actor target</c>.</para></summary>
    internal static class RefusalReplayScenario
    {
        /// <summary>The share of its capacity the squadron keeps in its expected duel, for the hull-loss estimate.</summary>
        private static string KeptShare(List<WeaponBand> bands, SpatialNode target, FactionTuning tuning, double have, DuelMatchup matchup)
        {
            ShipDuel.Result? r = CombatStrength.ExpectedDuel(bands, target, tuning, have, matchup);
            return r.HasValue ? r.Value.AttackerRatio.ToString("0.000", CultureInfo.InvariantCulture) : "";
        }

        private static string Expected(List<WeaponBand> bands, SpatialNode target, FactionTuning tuning, double have, DuelMatchup matchup)
        {
            ShipDuel.Result? r = CombatStrength.ExpectedDuel(bands, target, tuning, have, matchup);
            return r.HasValue ? CombatStrength.ExpectedOutcome(r.Value, bands, target, tuning) : "none";
        }

        internal static int Run(string dataDir, string refusalsPath, bool oldGate = false)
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
            var states = new Dictionary<string, FactionState>(StringComparer.Ordinal);
            foreach (IndexEntry e in entries)
            {
                BrainDoc doc = store.LoadBrain(e.Tag);
                if (doc == null) continue;
                FactionState st = FactionStore.ApplyBrainDoc(doc, world.Graph, tuning.CampaignCooldown);
                world.SetTreasury(st.Tag, Math.Max(doc.Treasury, tuning.InsolvencyFloor));
                states[st.Tag] = st;
            }
            // Roster reservations are derived, not persisted: the live sweep runs this before any draw.
            foreach (FactionState st in states.Values) HullRegistry.Refresh(st, world, tuning, null);
            var stateList = new List<FactionState>(states.Values);
            var inv = CultureInfo.InvariantCulture;
            Console.Error.WriteLine("loaded factions=" + states.Count + " nodes=" + world.Graph.Nodes.Count);
            Console.WriteLine("kind,actor,target,defenceDps,responseDps,wantDps,hulls,haveDps,survives,commits,expected,kept");
            foreach (string raw in File.ReadAllLines(refusalsPath))
            {
                string[] p = raw.Trim().Split(' ');
                if (p.Length < 3) continue;
                ActionKind kind = p[0] == "Retaliate" ? ActionKind.Retaliate : p[0] == "Conquer" ? ActionKind.Conquer : ActionKind.Raid;
                FactionState actor;
                SpatialNode target;
                if (!states.TryGetValue(p[1], out actor) || !world.Graph.Nodes.TryGetValue(p[2], out target))
                {
                    Console.WriteLine(p[0] + "," + p[1] + "," + p[2] + ",missing,,,,,");
                    continue;
                }
                FactionState owner;
                states.TryGetValue(target.OwnerFactionTag ?? "", out owner);
                double nodeDps = CombatStrength.OfNodeDefence(target, cat, tuning, null);
                List<WeaponBand> bands = CombatStrength.NodeDefenceBands(target, cat, tuning, null);
                List<string> response = FleetManager.ProjectedGuardResponse(world, tuning, target, null,
                    owner != null ? owner.CentralBankRecentIncome : 0);
                // "noresponse": drop the snapshot's projected owner response, to replay a raid flown when it was small.
                for (int pi = 3; pi < p.Length; pi++) if (p[pi] == "noresponse") response.Clear();
                // "extra=a,b": partner Guards the attacker has met (PartnerGuardMemory), priced as the gate does.
                for (int pi = 3; pi < p.Length; pi++)
                    if (p[pi].StartsWith("extra=", StringComparison.Ordinal))
                        response.AddRange(p[pi].Substring(6).Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries));
                double responseDps = 0;
                foreach (string h in response)
                {
                    IReadOnlyList<WeaponBand> b = ShipPool.ConvoyWeaponBands(cat, h, 1);
                    bands.AddRange(b);
                    responseDps += ShipPool.TotalDps(b);
                }
                double defence = nodeDps + responseDps;
                double want = defence > 0
                    ? CombatStrength.DpsForDamage(CombatStrength.DamageToDestroy(defence, tuning.RaidOverwhelmMargin), tuning)
                    : 0;
                bool sizeToDefence = owner != null && owner.IsPlayerFaction;
                if (sizeToDefence && want < 1) want = 1;
                var intent = new FactionIntent { Kind = kind, TargetNodeId = target.Id, TargetFactionTag = target.OwnerFactionTag, Cost = 0 };
                if (p.Length >= 4 && p[3].StartsWith("squadron=", StringComparison.Ordinal))
                {
                    var given = new List<string>(p[3].Substring(9).Split(','));
                    var fleetGiven = new PendingFleetAction { Kind = kind, ActorTag = actor.Tag, TargetNodeId = target.Id, Squadron = given,
                        ConvoySize = given.Count, WeaponBands = new List<WeaponBand>() };
                    foreach (string h in given) fleetGiven.WeaponBands.AddRange(cat.WeaponBands(h));
                    double g = ShipPool.TotalDps(fleetGiven.WeaponBands);
                    DuelMatchup gm = FleetManager.RaidMatchup(world, stateList, target, fleetGiven, actor, tuning, response);
                    ShipDuel.Result? er = CombatStrength.ExpectedDuel(bands, target, tuning, g, gm);
                    Console.WriteLine(string.Join(",", p[0], p[1], p[2], defence.ToString("0", inv), responseDps.ToString("0", inv), "given",
                        given.Count.ToString(inv), g.ToString("0", inv),
                        CombatStrength.Survives(bands, target, tuning, g, tuning.RaidSurvivalMargin, gm) ? "1" : "0",
                        CombatStrength.RaidCommits(bands, target, tuning, g, tuning.RaidSurvivalMargin, gm) ? "1" : "0",
                        Expected(bands, target, tuning, g, gm))
                        + " atk=" + gm.Attacker.Arm + "/" + gm.Attacker.BreakOff + "/" + gm.Attacker.Mobility.ToString("0.0", inv)
                        + " def=" + gm.Defender.Arm + "/" + gm.Defender.BreakOff + "/" + gm.Defender.Mobility.ToString("0.0", inv)
                        + " turns=" + string.Join(";", CombatStrength.DuelTurnDamage(bands, target, tuning, gm))
                        + " plan=" + (er.HasValue ? er.Value.TurnSummary : "")
                        + " commitNeed=" + CombatStrength.CommitDps(bands, target, tuning, g, tuning.RaidSurvivalMargin, gm).ToString("0", inv));
                    continue;
                }
                int hulls = 0; double have = 0; bool survives = false, commits = false;
                DuelMatchup matchup = null;
                PendingFleetAction fleet;
                for (int sizing = 0; sizing < 2; sizing++)
                {
                    OffensiveDispatch.Dispatch(actor, intent, world, tuning, false, cat, null, null, null, null, null,
                        out fleet, null, want,
                        commit: c =>
                        {
                            hulls = c.ConvoySize;
                            have = ShipPool.TotalDps(c.WeaponBands);
                            matchup = FleetManager.RaidMatchup(world, stateList, target, c, actor, tuning, response);
                            survives = CombatStrength.Survives(bands, target, tuning, have, tuning.RaidSurvivalMargin, matchup);
                            commits = CombatStrength.RaidCommits(bands, target, tuning, have, tuning.RaidSurvivalMargin, matchup);
                            return false;
                        },
                        sizeToTarget: sizeToDefence,
                        roster: RosterDispatch.ForRaid(actor, tuning, target.Id));
                    if ((oldGate ? survives : commits) || sizing > 0 || want <= 0) break;
                    double needed = oldGate
                        ? CombatStrength.SurvivalDps(bands, target, tuning, have, tuning.RaidSurvivalMargin, matchup)
                        : CombatStrength.CommitDps(bands, target, tuning, have, tuning.RaidSurvivalMargin, matchup);
                    if (double.IsInfinity(needed) || needed <= have) break;
                    want = needed;
                }
                Console.WriteLine(string.Join(",", p[0], p[1], p[2],
                    defence.ToString("0", inv), responseDps.ToString("0", inv), want.ToString("0", inv),
                    hulls.ToString(inv), have.ToString("0", inv), survives ? "1" : "0", commits ? "1" : "0",
                    Expected(bands, target, tuning, have, matchup), KeptShare(bands, target, tuning, have, matchup)));
            }
            return 0;
        }
    }
}
