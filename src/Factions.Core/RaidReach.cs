using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>Whether a node is ground a faction's raids could pass at all: the offensive commit
    /// gate's question, asked of the strongest squadron the faction could ever field there rather
    /// than of the one it can assemble today.
    ///
    /// <para><b>Nomination's filter, not a second gate.</b> The brain nominates a region and ranks its
    /// nodes; <c>FleetManager</c>'s commit gate then refuses any squadron the defence would destroy.
    /// Without this the two disagree forever on a fortress: the region is nominated, its top node is
    /// refused, the refusal stamps the tempo, and the next tempo picks the same node. This removes only
    /// the ground no squadron could pass, so every other refusal stays the gate's.</para>
    ///
    /// <para><b>An upper bound on the attacker.</b> The ceiling is every
    /// available combat hull parked anywhere in the faction's estate — the draw pool a squadron is
    /// assembled from, with no hull ceiling — with no route, cargo-slot or availability-on-the-day
    /// discount, and the defence is the node's own (station and fieldable parked stock), without the
    /// guard response the gate adds. So a node this calls contestable can still be refused; a node it
    /// calls uncontestable is one the gate would refuse whatever was sent.</para>
    ///
    /// <para><b>And what the gate already said.</b> The bound above cannot see the defender's guard
    /// response — the hulls its other nodes would sail in — because pricing it walks the owner's whole
    /// estate per target, too much for every node a think considers. UNGD's N034 on production stood at
    /// 43k of its own and 2.77M with the response from its depot next door. So a node the gate refused
    /// is remembered for <see cref="FactionTuning.RaidRefusalMemory"/> (<see cref="RecordRefusal"/>,
    /// <see cref="RecentlyRefused"/>) and skipped in the same places: one refusal per node per window
    /// instead of one per tempo.</para>
    ///
    /// <para>Reads the node's defence live, as the commit gate does. When the gates move to remembered
    /// defence this is the one place nomination reads it.</para>
    ///
    /// <para>Provenance: FAC-552.</para></summary>
    public static class RaidReach
    {
        /// <summary>Summed DPS of every available combat hull across <paramref name="owned"/>: the
        /// strongest squadron the faction could send, since a squadron has no hull ceiling. 0 when
        /// nothing there can fight or no catalogue is wired.</summary>
        public static double CeilingDps(IEnumerable<SpatialNode> owned, IPrefabCatalogue catalogue, FactionTuning tuning)
        {
            if (owned == null || catalogue == null || tuning == null) return 0;

            var byDps = new Dictionary<string, double>(StringComparer.Ordinal);
            var counts = new List<KeyValuePair<double, int>>();
            foreach (SpatialNode n in owned)
            {
                foreach (KeyValuePair<string, int> kv in n.ShipStock)
                {
                    if (string.IsNullOrEmpty(kv.Key) || kv.Value <= 0) continue;
                    if (!ShipPool.IsCombatSuitable(catalogue, kv.Key)) continue;
                    int available = ShipPool.Available(n, kv.Key);
                    if (available <= 0) continue;
                    double dps;
                    if (!byDps.TryGetValue(kv.Key, out dps))
                    {
                        dps = ShipPool.TotalDps(catalogue.WeaponBands(kv.Key));
                        byDps[kv.Key] = dps;
                    }
                    counts.Add(new KeyValuePair<double, int>(dps, available));
                }
            }
            double sum = 0;
            for (int i = 0; i < counts.Count; i++) sum += counts[i].Key * counts[i].Value;
            return sum;
        }

        /// <summary>Notes that the commit gate refused <paramref name="s"/>'s squadron at
        /// <paramref name="nodeId"/>, dropping entries the memory has already let go of so the map
        /// stays as small as the set of nodes refused inside one window.</summary>
        public static void RecordRefusal(FactionState s, string nodeId, DateTime nowUtc, FactionTuning tuning)
        {
            if (s == null || string.IsNullOrEmpty(nodeId) || tuning == null) return;
            if (tuning.RaidRefusalMemory <= TimeSpan.Zero) return;
            if (s.RaidRefusedUtc.Count > 0)
            {
                List<string> stale = null;
                foreach (KeyValuePair<string, DateTime> kv in s.RaidRefusedUtc)
                    if (nowUtc - kv.Value >= tuning.RaidRefusalMemory)
                        (stale ?? (stale = new List<string>())).Add(kv.Key);
                if (stale != null) foreach (string k in stale) s.RaidRefusedUtc.Remove(k);
            }
            s.RaidRefusedUtc[nodeId] = nowUtc;
        }

        /// <summary>Whether the commit gate refused <paramref name="s"/> at <paramref name="nodeId"/>
        /// within <see cref="FactionTuning.RaidRefusalMemory"/>.</summary>
        public static bool RecentlyRefused(FactionState s, string nodeId, DateTime nowUtc, FactionTuning tuning)
        {
            if (s == null || nodeId == null || tuning == null) return false;
            if (tuning.RaidRefusalMemory <= TimeSpan.Zero) return false;
            DateTime at;
            return s.RaidRefusedUtc.TryGetValue(nodeId, out at) && nowUtc - at < tuning.RaidRefusalMemory;
        }

        /// <summary>Both filters at once: a node <paramref name="s"/> may nominate or rank for a
        /// brain-issued campaign. With <paramref name="response"/> (a hunter's,
        /// <see cref="HuntPolicy"/>) the node's defence includes its owner's guard response.</summary>
        public static bool IsTarget(FactionState s, SpatialNode target, double ceilingDps, IPrefabCatalogue catalogue,
            DateTime nowUtc, FactionTuning tuning, HuntPolicy.GuardResponseCache response = null)
        {
            if (target == null) return false;
            if (RecentlyRefused(s, target.Id, nowUtc, tuning)) return false;
            // An NPC weighs the defence it last read there, not the one standing now (FAC-696).
            if (s != null && !s.IsPlayerFaction && s.Knowledge != null)
                return CanContestKnown(s, target, ceilingDps, nowUtc, tuning,
                                       response != null ? response.BandsFor(target) : null);
            return response != null
                ? CanContest(target, ceilingDps, catalogue, tuning, response.BandsFor(target))
                : CanContest(target, ceilingDps, catalogue, tuning);
        }

        /// <summary>As <see cref="CanContest(SpatialNode, double, IPrefabCatalogue, FactionTuning, List{WeaponBand})"/>,
        /// with the node's own defence as <paramref name="s"/> last read it (<see cref="KnowledgeView.TryKnownDefenceDps"/>),
        /// one 800 m band of that DPS: what it has no fresh reading of is not ruled out here, the raid gate probes it.</summary>
        public static bool CanContestKnown(FactionState s, SpatialNode target, double ceilingDps, DateTime nowUtc,
            FactionTuning tuning, List<WeaponBand> responseBands)
        {
            if (s == null || target == null || tuning == null) return true;
            if (tuning.RaidCommitRatio <= 0) return true;
            if (ceilingDps <= 0) return true;
            var bands = new List<WeaponBand>();
            double known;
            if (KnowledgeView.TryKnownDefenceDps(s.Tag, new List<FactionKnowledge> { s.Knowledge }, target, nowUtc, tuning, out known)
                && known > 0)
                bands.Add(new WeaponBand { Dps = (float)known, RangeM = 800 });
            if (responseBands != null) bands.AddRange(responseBands);
            if (ShipPool.TotalDps(bands) <= 0) return true;
            return CombatStrength.Survives(bands, target, tuning, ceilingDps, tuning.RaidSurvivalMargin);
        }

        /// <summary>As <see cref="CanContest(SpatialNode, double, IPrefabCatalogue, FactionTuning)"/>,
        /// with <paramref name="responseBands"/> — the hulls the owner would sail in — added to the
        /// node's own defence, as the dispatch gate adds them.</summary>
        public static bool CanContest(SpatialNode target, double ceilingDps, IPrefabCatalogue catalogue,
            FactionTuning tuning, List<WeaponBand> responseBands)
        {
            if (responseBands == null || responseBands.Count == 0) return CanContest(target, ceilingDps, catalogue, tuning);
            if (target == null || catalogue == null || tuning == null) return true;
            if (tuning.RaidCommitRatio <= 0) return true;
            if (ceilingDps <= 0) return true;
            List<WeaponBand> bands = CombatStrength.NodeDefenceBands(target, catalogue, tuning, null);
            bands.AddRange(responseBands);
            if (ShipPool.TotalDps(bands) <= 0) return true;
            return CombatStrength.Survives(bands, target, tuning, ceilingDps, tuning.RaidSurvivalMargin);
        }

        /// <summary>False only when a squadron of <paramref name="ceilingDps"/> would be destroyed by
        /// <paramref name="target"/>'s own defence under <see cref="FactionTuning.RaidSurvivalMargin"/>
        /// — ground no raid this faction could field would ever be admitted to. True whenever there is
        /// nothing to weigh: the commit gate is off (<see cref="FactionTuning.RaidCommitRatio"/> at or
        /// below zero), the faction has no combat stock (the stock gates decide that case), or the node
        /// has no defence.</summary>
        public static bool CanContest(SpatialNode target, double ceilingDps, IPrefabCatalogue catalogue, FactionTuning tuning)
        {
            if (target == null || catalogue == null || tuning == null) return true;
            if (tuning.RaidCommitRatio <= 0) return true;
            if (ceilingDps <= 0) return true;
            if (CombatStrength.OfNodeDefence(target, catalogue, tuning) <= 0) return true;
            List<WeaponBand> bands = CombatStrength.NodeDefenceBands(target, catalogue, tuning, null);
            return CombatStrength.Survives(bands, target, tuning, ceilingDps, tuning.RaidSurvivalMargin);
        }
    }
}
