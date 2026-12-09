using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>One defence response a planner-run faction sent to a node: when, and the Guard fleets
    /// it was made of. Escalation counts the ones that no longer stand there.</summary>
    public sealed class NestResponseRecord
    {
        public string NodeId;
        public DateTime Utc;
        public readonly List<string> FleetIds = new List<string>();
    }

    /// <summary>How big a defence a planner-run NPC sends (docs/fleet-doctrine-plan.md → Slice 3): a
    /// share of its fleet sized to the attacker, not everything it can reach.
    ///
    /// <para>The response is <see cref="FactionTuning.NestResponseRatio"/> times the attacker's DPS,
    /// counting whatever already guards the node. Each earlier response at the same node inside
    /// <see cref="FactionTuning.NestResponseWindowHours"/> whose Guards no longer stand there adds
    /// <see cref="FactionTuning.NestResponseEscalation"/>: a new response is only sent when nothing
    /// standing is enough, so a response that is gone while the node is attacked again was beaten or
    /// outlasted. A response still standing does not count, so a guard on station never escalates the
    /// marshal that would top it up.</para></summary>
    public static class NestResponse
    {
        /// <summary>True when <paramref name="st"/> sizes its defences here rather than by the
        /// destroy-the-raider rule.</summary>
        public static bool Applies(FactionState st)
        {
            return FleetPlanner.RunsCombat(st);
        }

        /// <summary>The multiple of the attacker's DPS a response at <paramref name="nodeId"/> is sized
        /// to now.</summary>
        public static double Ratio(FactionState st, string nodeId, FactionTuning tuning, DateTime nowUtc)
        {
            double ratio = tuning.NestResponseRatio > 0 ? tuning.NestResponseRatio : 1.0;
            if (st == null || nodeId == null || tuning.NestResponseEscalation <= 0) return ratio;
            return ratio + tuning.NestResponseEscalation * LostAt(st, nodeId, tuning, nowUtc);
        }

        /// <summary>Earlier responses at <paramref name="nodeId"/> inside the window none of whose
        /// Guards is still flying to or standing at it.</summary>
        public static int LostAt(FactionState st, string nodeId, FactionTuning tuning, DateTime nowUtc)
        {
            if (st == null || nodeId == null) return 0;
            DateTime since = nowUtc.AddHours(-Math.Max(0, tuning.NestResponseWindowHours));
            var standing = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < st.PendingFleets.Count; i++)
            {
                PendingFleetAction f = st.PendingFleets[i];
                if (f.Kind == ActionKind.Guard && f.FleetId != null
                    && string.Equals(f.TargetNodeId, nodeId, StringComparison.Ordinal))
                    standing.Add(f.FleetId);
            }
            int lost = 0;
            for (int i = 0; i < st.NestResponses.Count; i++)
            {
                NestResponseRecord r = st.NestResponses[i];
                if (r.Utc < since || !string.Equals(r.NodeId, nodeId, StringComparison.Ordinal)) continue;
                bool stands = false;
                for (int k = 0; k < r.FleetIds.Count && !stands; k++) stands = standing.Contains(r.FleetIds[k]);
                if (!stands) lost++;
            }
            return lost;
        }

        /// <summary>Files one response, then prunes to the window and the cap. Fleets recorded at the
        /// same node at the same instant join that response: a marshal that draws a second roster is
        /// still one response, and is escalated for once if lost.</summary>
        public static void Record(FactionState st, string nodeId, IList<string> fleetIds, FactionTuning tuning,
                                  DateTime nowUtc)
        {
            if (st == null || nodeId == null) return;
            NestResponseRecord r = null;
            for (int i = st.NestResponses.Count - 1; i >= 0 && r == null; i--)
                if (st.NestResponses[i].Utc == nowUtc
                    && string.Equals(st.NestResponses[i].NodeId, nodeId, StringComparison.Ordinal))
                    r = st.NestResponses[i];
            bool fresh = r == null;
            if (fresh) r = new NestResponseRecord { NodeId = nodeId, Utc = nowUtc };
            if (fleetIds != null)
                for (int i = 0; i < fleetIds.Count; i++)
                    if (fleetIds[i] != null) r.FleetIds.Add(fleetIds[i]);
            if (fresh) st.NestResponses.Add(r);
            Prune(st, tuning, nowUtc);
        }

        /// <summary>Drops responses older than the window, then the oldest past the cap.</summary>
        public static void Prune(FactionState st, FactionTuning tuning, DateTime nowUtc)
        {
            if (st == null) return;
            DateTime since = nowUtc.AddHours(-Math.Max(0, tuning.NestResponseWindowHours));
            st.NestResponses.RemoveAll(r => r.Utc < since);
            int cap = Math.Max(0, tuning.NestResponseCap);
            if (st.NestResponses.Count > cap) st.NestResponses.RemoveRange(0, st.NestResponses.Count - cap);
        }

        /// <summary>A player attacker at <paramref name="node"/>, as <paramref name="st"/> senses it:
        /// one band per armed mobile player ship within <see cref="FactionTuning.PlayerAttackSenseRadiusKm"/>
        /// of the node, at its summed DPS. Its range is unknown, so each band reaches every bracket. Empty
        /// when nothing armed is sensed there, which leaves the attacker unmeasured.</summary>
        /// <summary>An intruder at <paramref name="node"/>, as <paramref name="st"/> senses it: the ship
        /// the trespass ladder is holding there (<paramref name="intruderGridId"/>), when the faction
        /// senses it armed, else <see cref="PlayerAttackerBands"/>. Empty when nothing armed is sensed,
        /// which leaves the intruder unmeasured.</summary>
        public static List<WeaponBand> IntruderBands(FactionState st, SpatialNode node, long intruderGridId,
                                                     FactionTuning tuning)
        {
            if (st != null && intruderGridId != 0)
                for (int i = 0; i < st.SensedPlayers.Count; i++)
                {
                    PlayerContact c = st.SensedPlayers[i];
                    if (c.GridEntityId != intruderGridId) continue;
                    if (c.IsStatic || c.Dps <= 0) break;
                    return new List<WeaponBand> { new WeaponBand { Dps = (float)c.Dps, RangeM = float.MaxValue } };
                }
            return PlayerAttackerBands(st, node, tuning);
        }

        public static List<WeaponBand> PlayerAttackerBands(FactionState st, SpatialNode node, FactionTuning tuning)
        {
            var bands = new List<WeaponBand>();
            if (st == null || node == null || tuning == null || tuning.PlayerAttackSenseRadiusKm <= 0) return bands;
            double radiusSq = tuning.PlayerAttackSenseRadiusKm * tuning.PlayerAttackSenseRadiusKm;
            for (int i = 0; i < st.SensedPlayers.Count; i++)
            {
                PlayerContact c = st.SensedPlayers[i];
                if (c.IsStatic || c.Dps <= 0) continue;
                if (Sensing.DistanceSquared(c.PositionKm, node.Position) > radiusSq) continue;
                bands.Add(new WeaponBand { Dps = (float)c.Dps, RangeM = float.MaxValue });
            }
            return bands;
        }
    }
}
