using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// NPC factions see player fleets that pass through their sensor range (FAC-686; operator, 2026-12-16:
    /// FCTM must be able to learn how strong a player is without being raided). The record is the one a
    /// player keeps (<see cref="FleetSightings"/>): per player faction, the strongest armed fleet graded at
    /// <see cref="IntelTier.Armament"/> inside <see cref="FactionIntelEstimate.FleetWindow"/>, and when. It is a
    /// fact about the faction, not a remembered fleet. <see cref="MusterThreat"/> reads it.
    ///
    /// <para><b>The same fog as a player's.</b> Sensors are the faction's own estate and fleets
    /// (<see cref="PlayerSensing.CollectFactionSensors"/>), the target's loudness is its own record
    /// (<see cref="FleetSensing.SignatureOf"/>), planets occlude (<see cref="SensorOcclusion.From"/>), and the
    /// margin is graded by <see cref="IntelGrade.ObservedTier"/> with no hysteresis carried between passes.
    /// Only abstract fleets are seen here: a player's own grid is sensed through
    /// <see cref="FactionState.PlayerForces"/>, which carries an owner, not a faction.</para>
    ///
    /// <para><b>A track, not a sample.</b> A pass every <see cref="FactionTuning.NpcSightingIntervalSeconds"/>
    /// grades each fleet at its closest approach along the stretch it flew since the last pass, so a fast
    /// fleet crossing a sensor between two passes is not missed.</para>
    ///
    /// <para><b>Cost.</b> Nothing when no player fleet is armed and in flight. Otherwise one sensor list per
    /// NPC (a walk of the graph), a box test per NPC and track, and a segment test per sensor only for a
    /// track that comes within the estate's strongest reach.</para>
    /// </summary>
    public static class NpcFleetSightings
    {
        /// <summary>The sighting of <paramref name="playerTag"/> that <paramref name="st"/> may act on: the
        /// strongest held inside <paramref name="window"/> by itself or by an NPC in an active pact with it
        /// (<see cref="WarLedger.AreAllies"/>, the counter-strike's test). <paramref name="sourceTag"/> names
        /// whose it is.
        ///
        /// <para><b>Shared at read time, never copied.</b> A partner's store holds only what its own sensors
        /// and fights recorded, and nothing here writes to any store, so a sighting reaches a partner of its
        /// observer and goes no further (A's reaches B, not B's partner C), keeps the time it was made
        /// (sharing never extends its age), and stops reaching a partner the moment the pact ends. NPC
        /// factions share intel with allies only (operator, 2026-12-17: fog of war).</para>
        /// <para>Provenance: FAC-695.</para></summary>
        public static bool TryGetShared(FactionState st, IList<FactionState> states, string playerTag, DateTime nowUtc,
            TimeSpan window, out FleetSighting sighting, out string sourceTag)
        {
            sighting = default(FleetSighting);
            sourceTag = null;
            if (st == null || string.IsNullOrEmpty(playerTag)) return false;
            FleetSighting seen;
            if (st.Sightings.TryGet(playerTag, nowUtc, window, out seen)) { sighting = seen; sourceTag = st.Tag; }
            if (states == null) return sourceTag != null;
            for (int i = 0; i < states.Count; i++)
            {
                FactionState p = states[i];
                if (p == null || p == st || p.IsPlayerFaction || !WarLedger.AreAllies(st, p)) continue;
                if (!p.Sightings.TryGet(playerTag, nowUtc, window, out seen)) continue;
                if (sourceTag == null || seen.Dps > sighting.Dps || (seen.Dps == sighting.Dps && seen.Utc > sighting.Utc))
                {
                    sighting = seen;
                    sourceTag = p.Tag;
                }
            }
            return sourceTag != null;
        }

        /// <summary>An NPC that fought a player's fleet saw it: its DPS goes into the NPC's own sightings at
        /// the time of the fight, as the sensor pass would have recorded it. Covers the fleet that took or
        /// raided its station whatever its sensors managed on the way in. Nothing for a player defender,
        /// an NPC attacker, or a window of zero.</summary>
        public static bool RecordFought(FactionState defender, FactionState attackerFaction, double attackerDps,
            DateTime nowUtc, FactionTuning t, Action<string> log = null)
        {
            if (defender == null || defender.IsPlayerFaction || attackerFaction == null || !attackerFaction.IsPlayerFaction)
                return false;
            TimeSpan window = FactionIntelEstimate.FleetWindow(t);
            if (window <= TimeSpan.Zero) return false;
            bool recorded = defender.Sightings.Record(attackerFaction.Tag, attackerDps, nowUtc, window);
            // Once per fight a player fleet brings to an NPC: recorded=0 is a stronger sighting already held.
            if (log != null)
                log("SIGHTING_FOUGHT " + defender.Tag + " player=" + attackerFaction.Tag
                    + " dps=" + attackerDps.ToString("0", System.Globalization.CultureInfo.InvariantCulture)
                    + " recorded=" + (recorded ? "1" : "0"));
            return recorded;
        }

        /// <summary>What one pass did, for the cost check.</summary>
        public struct PassStats
        {
            public int PlayerFleets;
            public int Observers;
            public long Tests;
            public int Recorded;
        }

        private struct Target
        {
            public string Tag;
            public Vec3 From, To;
            public Vec3 Min, Max;
            public double Signature;
            public double Dps;
        }

        /// <summary>One pass: each armed player fleet's track since <paramref name="sinceUtc"/> (where its
        /// record put it then, to where it is now) against every NPC's sensors. A fleet is graded at its
        /// closest approach to each sensor, so one that crossed a sensor's range between two passes is
        /// seen.</summary>
        public static PassStats Observe(IList<FactionState> states, WorldModel world, FactionTuning t, DateTime sinceUtc)
        {
            var stats = new PassStats();
            if (states == null || world == null || t == null) return stats;
            DateTime now = world.UtcNow;
            if (sinceUtc > now) sinceUtc = now;
            var targets = new List<Target>();
            for (int si = 0; si < states.Count; si++)
            {
                FactionState p = states[si];
                if (p == null || !p.IsPlayerFaction || string.IsNullOrEmpty(p.Tag)) continue;
                for (int fi = 0; fi < p.PendingFleets.Count; fi++)
                {
                    PendingFleetAction f = p.PendingFleets[fi];
                    if (f.Resolved || f.Intercepted || f.IsBench) continue;
                    double dps = ShipPool.TotalDps(f.WeaponBands);
                    if (dps <= 0) continue;
                    DateTime from = f.DepartedUtc > sinceUtc ? f.DepartedUtc : sinceUtc;
                    if (from > now) from = now;
                    Vec3 a = f.CurrentPosKm(from, t), b = f.CurrentPosKm(now, t);
                    targets.Add(new Target
                    {
                        Tag = p.Tag, From = a, To = b,
                        Min = new Vec3(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Min(a.Z, b.Z)),
                        Max = new Vec3(Math.Max(a.X, b.X), Math.Max(a.Y, b.Y), Math.Max(a.Z, b.Z)),
                        Signature = FleetSensing.SignatureOf(f, world.PrefabCatalogue, world.ItemVolumes, t, now),
                        Dps = dps,
                    });
                }
            }
            stats.PlayerFleets = targets.Count;
            TimeSpan window = FactionIntelEstimate.FleetWindow(t);
            if (targets.Count == 0)
            {
                for (int si = 0; si < states.Count; si++)
                    if (states[si] != null && !states[si].IsPlayerFaction) states[si].Sightings.Compact(now, window);
                return stats;
            }

            SensorOcclusion occlusion = SensorOcclusion.From(world.Planets, t);
            var sensors = new List<SensorSource>();
            for (int si = 0; si < states.Count; si++)
            {
                FactionState st = states[si];
                if (st == null || st.IsPlayerFaction) continue;
                st.Sightings.Compact(now, window);
                if (FactionLifecycle.IsDormant(st, now)) continue;
                sensors.Clear();
                PlayerSensing.CollectFactionSensors(world.Graph, st, t, now, sensors);
                if (sensors.Count == 0) continue;
                stats.Observers++;
                // The estate's box and its strongest sensor: a track that stays further from the box than
                // that sensor reaches is out of range of all of them, and costs six comparisons.
                double maxStrength = 0;
                var lo = new Vec3(double.MaxValue, double.MaxValue, double.MaxValue);
                var hi = new Vec3(double.MinValue, double.MinValue, double.MinValue);
                for (int k = 0; k < sensors.Count; k++)
                {
                    SensorSource s = sensors[k];
                    if (s.StrengthKm > maxStrength) maxStrength = s.StrengthKm;
                    lo = new Vec3(Math.Min(lo.X, s.PositionKm.X), Math.Min(lo.Y, s.PositionKm.Y), Math.Min(lo.Z, s.PositionKm.Z));
                    hi = new Vec3(Math.Max(hi.X, s.PositionKm.X), Math.Max(hi.Y, s.PositionKm.Y), Math.Max(hi.Z, s.PositionKm.Z));
                }
                for (int i = 0; i < targets.Count; i++)
                {
                    Target tg = targets[i];
                    double reach = Sensing.DetectionRangeKm(maxStrength, tg.Signature);
                    if (tg.Max.X < lo.X - reach || tg.Min.X > hi.X + reach
                        || tg.Max.Y < lo.Y - reach || tg.Min.Y > hi.Y + reach
                        || tg.Max.Z < lo.Z - reach || tg.Min.Z > hi.Z + reach) continue;
                    SensorReading best = SensorReading.NotDetected;
                    for (int k = 0; k < sensors.Count; k++)
                    {
                        SensorSource s = sensors[k];
                        stats.Tests++;
                        double range = Sensing.DetectionRangeKm(s.StrengthKm, tg.Signature);
                        if (Sensing.DistanceToSegmentSquared(s.PositionKm, tg.From, tg.To) > range * range) continue;
                        Vec3 closest = ClosestOnSegment(s.PositionKm, tg.From, tg.To);
                        SensorReading r = Sensing.Measure(s.PositionKm, s.StrengthKm, closest, tg.Signature, 0.0, occlusion);
                        if (r.Detected && (!best.Detected || r.MarginDb > best.MarginDb)) best = r;
                    }
                    if (IntelGrade.ObservedTier(best, IntelTier.None, t) < IntelTier.Armament) continue;
                    if (st.Sightings.Record(tg.Tag, tg.Dps, now, window)) stats.Recorded++;
                }
            }
            return stats;
        }

        private static Vec3 ClosestOnSegment(Vec3 p, Vec3 a, Vec3 b)
        {
            double abx = b.X - a.X, aby = b.Y - a.Y, abz = b.Z - a.Z;
            double lengthSq = abx * abx + aby * aby + abz * abz;
            if (lengthSq <= 0) return a;
            double u = ((p.X - a.X) * abx + (p.Y - a.Y) * aby + (p.Z - a.Z) * abz) / lengthSq;
            if (u < 0) u = 0; else if (u > 1) u = 1;
            return new Vec3(a.X + abx * u, a.Y + aby * u, a.Z + abz * u);
        }
    }
}
