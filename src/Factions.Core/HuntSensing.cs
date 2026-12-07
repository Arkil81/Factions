using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>A carrier in flight, as the hunt pass sees it: where it is in the roster and where it
    /// is now.</summary>
    public struct HuntPrey
    {
        public int Si;
        public int Fi;
        public Vec3 PosKm;
    }

    /// <summary>
    /// Which carriers a hunter knows about (FAC-617 slice 4a, docs/fleet-doctrine-plan.md). No faction
    /// keeps a detected-fleet set, so this is answered by geometry each pass, as
    /// <see cref="FleetSensing"/> says it must be: in-flight NPC carriers within
    /// <see cref="FactionTuning.HuntRangeKm"/> of a node the hunter owns, prefiltered by distance, then
    /// the sensor test at the carrier's own signature.
    ///
    /// <para><see cref="Carriers"/> and <see cref="Claims"/> are built once per manager pass and shared
    /// by every hunter in it; <see cref="Detected"/> is per hunter.</para>
    /// </summary>
    public static class HuntSensing
    {
        /// <summary>The fleet kinds a hunt takes as prey: carriers. Armed squadrons are not prey.</summary>
        public static bool IsCarrier(ActionKind k)
        {
            return k == ActionKind.Trade || k == ActionKind.Haul || k == ActionKind.Ferry || k == ActionKind.Mine;
        }

        /// <summary>Every NPC-owned carrier in flight that a hunt could plan against: not resolved, not
        /// already held on an <see cref="FleetStopKind.Intercept"/> leg, not a bench fleet, not
        /// materialised (the grids decide a fleet a player can see), and not sitting at the end of its
        /// leg.</summary>
        public static List<HuntPrey> Carriers(IList<FactionState> states, DateTime nowUtc, FactionTuning t)
        {
            var list = new List<HuntPrey>();
            if (states == null) return list;
            for (int si = 0; si < states.Count; si++)
            {
                FactionState s = states[si];
                if (s == null || s.IsPlayerFaction) continue;
                for (int fi = 0; fi < s.PendingFleets.Count; fi++)
                {
                    PendingFleetAction f = s.PendingFleets[fi];
                    if (!IsCarrier(f.Kind) || f.Resolved || f.Intercepted || f.IsBench) continue;
                    if (f.CurrentStopKind == FleetStopKind.Intercept || f.CurrentStopKind == FleetStopKind.Return) continue;
                    if (f.MaterialisedEntityId != 0 || f.HasArrived(nowUtc)) continue;
                    if (string.IsNullOrEmpty(f.FleetId)) continue;
                    list.Add(new HuntPrey { Si = si, Fi = fi, PosKm = f.CurrentPosKm(nowUtc, t) });
                }
            }
            return list;
        }

        /// <summary>The prey every live hunt has claimed, as <see cref="HuntPolicy.PreyKey"/>s.</summary>
        public static HashSet<string> Claims(IList<FactionState> states)
        {
            var claims = new HashSet<string>(StringComparer.Ordinal);
            if (states == null) return claims;
            for (int si = 0; si < states.Count; si++)
            {
                FactionState s = states[si];
                if (s == null) continue;
                for (int fi = 0; fi < s.PendingFleets.Count; fi++)
                {
                    PendingFleetAction f = s.PendingFleets[fi];
                    if (HuntPolicy.IsLiveHunt(f)) claims.Add(HuntPolicy.PreyKey(f.HuntPreyTag, f.HuntPreyFleetId));
                }
            }
            return claims;
        }

        /// <summary>The carriers <paramref name="hunter"/> may hunt and can see right now: owned by a
        /// faction it stands hostile to (<see cref="HuntPolicy.IsPreyOwner"/>), unclaimed, within
        /// <see cref="FactionTuning.HuntRangeKm"/> of one of its nodes, and detected by its sensors.</summary>
        public static List<HuntPrey> Detected(FactionState hunter, IList<FactionState> states, List<HuntPrey> carriers,
                                              HashSet<string> claims, WorldModel world, FactionTuning t)
        {
            return Detected(hunter, states, carriers, claims, world, t, NodeRegion.None);
        }

        /// <summary>
        /// <see cref="Detected(FactionState, IList{FactionState}, List{HuntPrey}, HashSet{string}, WorldModel, FactionTuning)"/>
        /// with the range test swapped for a region when <paramref name="region"/> is not
        /// <see cref="NodeRegion.None"/>: a terror campaign's prey (FAC-617 slice 4c) is the carriers
        /// <see cref="InRegion"/> of its objective, wherever the hunter's own nodes are. The owner gate
        /// and the claim are the same; the sensor test is not applied, because the campaign watches the
        /// region it terrorises. An antagonist owns no node there, so its own sensors would leave every
        /// target in the region unseen. <see cref="NodeRegion.None"/> is the opportunist's pass, which
        /// keeps the sensor test.
        /// </summary>
        public static List<HuntPrey> Detected(FactionState hunter, IList<FactionState> states, List<HuntPrey> carriers,
                                              HashSet<string> claims, WorldModel world, FactionTuning t, NodeRegion region)
        {
            var seen = new List<HuntPrey>();
            if (hunter == null || carriers == null || carriers.Count == 0 || world == null || t == null) return seen;
            DateTime now = world.UtcNow;
            bool regional = !region.IsNone;

            var owned = new List<Vec3>();
            if (!regional)
            {
                foreach (SpatialNode n in world.Graph.OwnedBy(hunter.Tag)) owned.Add(n.Position);
                if (owned.Count == 0) return seen;
            }
            double rangeSq = t.HuntRangeKm > 0 ? t.HuntRangeKm * t.HuntRangeKm : double.MaxValue;

            List<SensorSource> sensors = null;
            for (int i = 0; i < carriers.Count; i++)
            {
                HuntPrey c = carriers[i];
                FactionState owner = states[c.Si];
                if (!HuntPolicy.IsPreyOwner(hunter, owner, t, now)) continue;
                PendingFleetAction f = owner.PendingFleets[c.Fi];
                if (claims != null && claims.Contains(HuntPolicy.PreyKey(owner.Tag, f.FleetId))) continue;

                bool inRange = false;
                if (regional) inRange = InRegion(world.Graph, c.PosKm, region, rangeSq);
                else
                    for (int k = 0; k < owned.Count && !inRange; k++)
                        if (owned[k].DistanceSquaredTo(c.PosKm) <= rangeSq) inRange = true;
                if (!inRange) continue;
                if (regional) { seen.Add(c); continue; }

                if (sensors == null)
                {
                    sensors = new List<SensorSource>();
                    PlayerSensing.CollectFactionSensors(world.Graph, hunter, t, now, sensors);
                }
                double signature = FleetSensing.SignatureOf(f, world.PrefabCatalogue, world.ItemVolumes, t, now);
                if (!FleetSensing.IsDetectedBy(sensors, c.PosKm, signature)) continue;
                seen.Add(c);
            }
            return seen;
        }

        /// <summary>
        /// Whether a point in flight stands in <paramref name="region"/>. A region is a set of nodes
        /// (<see cref="NodeRegion"/>) with no extent of its own, so a position is read the way the
        /// dwelling-hostile index files a hunter holding off any node: by the nearest node in the
        /// graph. True when that node is in the region and no farther than
        /// <paramref name="maxDistanceSq"/> (km²), so a carrier crossing empty space is not counted in
        /// whichever region happens to be nearest. Ties break on the node id. One pass over the
        /// graph per call; asked only for carriers that already passed the owner gate and the claim.
        /// </summary>
        public static bool InRegion(SpatialGraph graph, Vec3 posKm, NodeRegion region, double maxDistanceSq)
        {
            if (graph == null || region.IsNone) return false;
            SpatialNode best = null;
            double bestSq = double.MaxValue;
            foreach (SpatialNode n in graph.Nodes.Values)
            {
                if (n == null) continue;
                double d = n.Position.DistanceSquaredTo(posKm);
                if (d > bestSq) continue;
                if (d == bestSq && best != null && string.CompareOrdinal(n.Id, best.Id) >= 0) continue;
                bestSq = d;
                best = n;
            }
            return best != null && bestSq <= maxDistanceSq && region.Contains(best);
        }
    }

    /// <summary>Where and when a hunter can meet its prey, from <see cref="HuntPlanner.Plan"/>.</summary>
    public struct HuntMeeting
    {
        public bool Found;
        /// <summary>True when the prey is met on its dwell (a Mine dwell at its deposit); false for an
        /// ambush on its current leg.</summary>
        public bool AtDwell;
        public Vec3 PointKm;
        /// <summary>The node the hunter would sail from; null when planned from its own position.</summary>
        public string OriginNodeId;
        public DateTime HunterAtUtc;
        public DateTime PreyAtUtc;
        /// <summary>How long the hunter waits at the point: the dwell's end, or the prey's expected time
        /// plus <see cref="FactionTuning.HuntArrivalMarginSeconds"/>.</summary>
        public DateTime HoldUntilUtc;
        public double DistanceKm;
    }

    /// <summary>
    /// The geometry of a hunt (FAC-617 slice 4a). Every fleet flies the speed of the ground under it,
    /// so nothing overtakes anything: a hunter meets its prey either on a dwell, or ahead of it on the
    /// leg it is flying now. The plan reads the prey's leg and dwell end, which a sensor would not
    /// reveal; that is accepted (raiders read transponders) and the prey must still be detected to be
    /// chosen.
    /// </summary>
    public static class HuntPlanner
    {
        /// <summary>Transit minutes between two points, the way the FAC-309 patrol diversion prices a
        /// mid-leg position: the tiers read from the two ends.</summary>
        public static double EtaMinutes(WorldModel world, FactionTuning t, Vec3 fromKm, Vec3 toKm)
        {
            if (t == null || t.FleetSpeedKmPerMin <= 0) return 0;
            return t.TransitTimeMins(LegZoneProfile.FromEndpoints(world != null ? world.Planets : null, t, fromKm, toKm));
        }

        /// <summary>
        /// The earliest feasible meeting with <paramref name="prey"/>: from <paramref name="fromKm"/>
        /// when given (a hunter already flying), otherwise from the nearest of <paramref name="origins"/>
        /// to each candidate point (where <see cref="OffensiveDispatch.FindBestOriginNode"/> will sail
        /// from).
        /// <list type="number">
        /// <item>A Mine dwell: the deposit, when the hunter arrives
        /// <see cref="FactionTuning.HuntArrivalMarginSeconds"/> before the dwell ends.</item>
        /// <item>Otherwise <see cref="FactionTuning.HuntAmbushSamples"/> points on the rest of the
        /// current leg, sampled evenly in time and excluding its end (the prey's destination); the
        /// earliest where the hunter's arrival plus the margin precedes the prey's.</item>
        /// </list>
        /// Not found when neither has a feasible point.
        /// </summary>
        public static HuntMeeting Plan(PendingFleetAction prey, IList<SpatialNode> origins, Vec3? fromKm,
                                       WorldModel world, FactionTuning t, DateTime nowUtc)
        {
            var none = new HuntMeeting();
            if (t == null || prey.Resolved || prey.Intercepted || prey.HasArrived(nowUtc)) return none;
            double margin = Math.Max(0, t.HuntArrivalMarginSeconds);

            if (prey.CurrentStopKind == FleetStopKind.Mine)
            {
                HuntMeeting m = At(prey.TargetPosKm, origins, fromKm, world, t, nowUtc);
                if (!m.Found || m.HunterAtUtc.AddSeconds(margin) > prey.EstimatedArrivalUtc) return none;
                m.AtDwell = true;
                m.PreyAtUtc = nowUtc;
                m.HoldUntilUtc = prey.EstimatedArrivalUtc;
                return m;
            }
            if (PendingFleetResolver.IsDwellStop(prey.CurrentStopKind)) return none;

            int n = Math.Max(1, t.HuntAmbushSamples);
            double remainingS = (prey.EstimatedArrivalUtc - nowUtc).TotalSeconds;
            for (int k = 1; k <= n; k++)
            {
                DateTime tk = nowUtc.AddSeconds(remainingS * k / (n + 1));
                HuntMeeting m = At(prey.CurrentPosKm(tk, t), origins, fromKm, world, t, nowUtc);
                if (!m.Found || m.HunterAtUtc.AddSeconds(margin) > tk) continue;
                m.PreyAtUtc = tk;
                m.HoldUntilUtc = tk.AddSeconds(margin);
                return m;
            }
            return none;
        }

        private static HuntMeeting At(Vec3 point, IList<SpatialNode> origins, Vec3? fromKm, WorldModel world,
                                      FactionTuning t, DateTime nowUtc)
        {
            var m = new HuntMeeting();
            Vec3 from;
            if (fromKm.HasValue) from = fromKm.Value;
            else
            {
                SpatialNode best = null;
                double bestSq = double.MaxValue;
                if (origins != null)
                    for (int i = 0; i < origins.Count; i++)
                    {
                        double d = origins[i].Position.DistanceSquaredTo(point);
                        if (d < bestSq) { bestSq = d; best = origins[i]; }
                    }
                if (best == null) return m;
                from = best.Position;
                m.OriginNodeId = best.Id;
            }
            m.Found = true;
            m.PointKm = point;
            m.DistanceKm = from.DistanceTo(point);
            m.HunterAtUtc = nowUtc.AddMinutes(EtaMinutes(world, t, from, point));
            return m;
        }

        /// <summary>When <paramref name="f"/> reaches the end of its current semantic leg: its arrival,
        /// or for a leg routed round a planet the end of the whole clearance chain.</summary>
        public static DateTime ArrivalAtMeet(PendingFleetAction f, FactionTuning t)
        {
            if (f.CurrentStopKind == FleetStopKind.Navigation && f.RouteDistanceKm > 0 && t != null)
                return f.RouteDepartedUtc.AddMinutes(f.LegZones != null
                    ? t.TransitElapsedMinsAtDistance(f.LegZones, f.RouteDistanceKm)
                    : t.TransitElapsedMinsAtDistance(f.RouteDistanceKm, f.RouteDistanceKm));
            return f.EstimatedArrivalUtc;
        }

        /// <summary>Queues the ambush hold at <paramref name="meetKm"/> ahead of the hunter's way home:
        /// an <see cref="FleetStopKind.Intercept"/> dwell lasting from its planned arrival until
        /// <paramref name="holdUntilUtc"/>, never shorter than
        /// <see cref="FactionTuning.HuntArrivalMarginSeconds"/>.</summary>
        public static void InstallAmbush(ref PendingFleetAction f, Vec3 meetKm, DateTime holdUntilUtc, FactionTuning t)
        {
            if (f.RemainingStops == null) f.RemainingStops = new List<FleetStop>();
            double margin = t != null ? Math.Max(1.0, t.HuntArrivalMarginSeconds) : 1.0;
            double hold = Math.Max(margin, (holdUntilUtc - ArrivalAtMeet(f, t)).TotalSeconds);
            int at = f.RemainingStops.FindIndex(s => s.Kind == FleetStopKind.Return);
            if (at < 0) at = f.RemainingStops.Count;
            f.RemainingStops.Insert(at, new FleetStop
            {
                Kind = FleetStopKind.Intercept,
                HasPosition = true,
                PositionKm = meetKm,
                DurationSeconds = hold,
            });
        }

        /// <summary>The point a hunt is flying to or holding at: its own position on its ambush dwell,
        /// else the queued ambush stop's.</summary>
        public static bool TryMeetPoint(PendingFleetAction hunter, out Vec3 meetKm)
        {
            meetKm = new Vec3();
            if (hunter.CurrentStopKind == FleetStopKind.Intercept) { meetKm = hunter.TargetPosKm; return true; }
            if (hunter.RemainingStops == null) return false;
            for (int i = 0; i < hunter.RemainingStops.Count; i++)
            {
                FleetStop s = hunter.RemainingStops[i];
                if (s.Kind == FleetStopKind.Intercept && s.HasPosition) { meetKm = s.PositionKm; return true; }
            }
            return false;
        }

        /// <summary>Whether the prey will still pass within <see cref="FactionTuning.HuntCatchKm"/> of
        /// <paramref name="meetKm"/>: its Mine dwell is there, or the rest of its current leg runs past
        /// it. False once it has changed leg, turned, or gone past the point.</summary>
        public static bool StillOnTrack(Vec3 meetKm, PendingFleetAction prey, DateTime nowUtc, FactionTuning t)
        {
            double catchKm = Math.Max(0, t.HuntCatchKm);
            if (prey.CurrentStopKind == FleetStopKind.Mine || prey.HasArrived(nowUtc))
                return prey.TargetPosKm.DistanceTo(meetKm) <= catchKm;
            if (PendingFleetResolver.IsDwellStop(prey.CurrentStopKind)) return false;
            Vec3 c = ClosestOnSegment(meetKm, prey.CurrentPosKm(nowUtc, t), prey.TargetPosKm);
            return c.DistanceTo(meetKm) <= catchKm;
        }

        /// <summary>Whether a hunter holding its ambush has met its prey: the prey's track since the
        /// later of the hold's start and its own leg's start passes within
        /// <see cref="FactionTuning.HuntCatchKm"/> (the whole stretch, so a fast pass between two
        /// resolver ticks is not missed), or, on a Mine dwell, the miner is within it now.
        /// <paramref name="atKm"/> is where on the track it was caught.</summary>
        public static bool Caught(PendingFleetAction hunter, PendingFleetAction prey, DateTime nowUtc, FactionTuning t,
                                  out Vec3 atKm)
        {
            atKm = new Vec3();
            if (hunter.CurrentStopKind != FleetStopKind.Intercept) return false;
            Vec3 hpos = hunter.TargetPosKm;
            double catchKm = Math.Max(0, t.HuntCatchKm);
            if (prey.CurrentStopKind == FleetStopKind.Mine)
            {
                Vec3 cur = prey.CurrentPosKm(nowUtc, t);
                if (cur.DistanceTo(hpos) > catchKm) return false;
                atKm = cur;
                return true;
            }
            if (PendingFleetResolver.IsDwellStop(prey.CurrentStopKind)) return false;
            DateTime since = hunter.DepartedUtc > prey.DepartedUtc ? hunter.DepartedUtc : prey.DepartedUtc;
            if (since > nowUtc) since = nowUtc;
            Vec3 c = ClosestOnSegment(hpos, prey.CurrentPosKm(since, t), prey.CurrentPosKm(nowUtc, t));
            if (c.DistanceTo(hpos) > catchKm) return false;
            atKm = c;
            return true;
        }

        /// <summary>The point of segment <paramref name="a"/>–<paramref name="b"/> nearest
        /// <paramref name="p"/>.</summary>
        public static Vec3 ClosestOnSegment(Vec3 p, Vec3 a, Vec3 b)
        {
            double dx = b.X - a.X, dy = b.Y - a.Y, dz = b.Z - a.Z;
            double len2 = dx * dx + dy * dy + dz * dz;
            if (len2 <= 0) return a;
            double u = ((p.X - a.X) * dx + (p.Y - a.Y) * dy + (p.Z - a.Z) * dz) / len2;
            if (u < 0) u = 0; else if (u > 1) u = 1;
            return new Vec3(a.X + dx * u, a.Y + dy * u, a.Z + dz * u);
        }
    }

    /// <summary>
    /// The passage offer at a hunt's meeting (FAC-617 slice 4a, operator 2026-12-06: NPC convoys pay
    /// too). The toll is <see cref="FactionTuning.HuntTollCargoFraction"/> of the cargo's value,
    /// floored and capped; the owner pays when its treasury covers it and it is cheaper than what the
    /// robbery would cost: the <see cref="FactionTuning.RaidLootFraction"/> share of the cargo plus the
    /// expected hull loss at <see cref="FactionTuning.ConvoyWeakHullLossChance"/>.
    /// </summary>
    public static class HuntToll
    {
        /// <summary>Why the owner refuses to pay: it cannot afford the toll.</summary>
        public const string RefusedTreasury = "treasury";
        /// <summary>Why the owner refuses to pay: the toll costs more than the robbery would.</summary>
        public const string RefusedDearer = "dearer";

        /// <summary>The carrier's cargo at the item price catalogue, or its booked credit value when it
        /// carries no items.</summary>
        public static long CargoValue(PendingFleetAction prey, WorldModel world, IItemPriceCatalogue prices)
        {
            if (prey.Cargo != null && prey.Cargo.Count > 0 && world != null)
            {
                long v = PendingFleetResolver.CargoValueOf(prey.Cargo, world, prices ?? world.PriceCatalogue);
                if (v > 0) return v;
            }
            return Math.Max(0, prey.CargoValue);
        }

        /// <summary>What the hulls are worth at the prefab catalogue's cost.</summary>
        public static long HullValue(PendingFleetAction prey, IPrefabCatalogue cat)
        {
            if (cat == null) return 0;
            long v = 0;
            if (prey.Squadron != null && prey.Squadron.Count > 0)
            {
                IReadOnlyList<string> hulls = prey.HullsToReturn;
                for (int i = 0; i < hulls.Count; i++) v += Math.Max(0, cat.Cost(hulls[i]));
                return v;
            }
            if (string.IsNullOrEmpty(prey.ShipPrefabId)) return 0;
            return Math.Max(0, cat.Cost(prey.ShipPrefabId)) * Math.Max(1, prey.ConvoySize);
        }

        public static long Toll(long cargoValue, FactionTuning t)
        {
            long toll = (long)Math.Round(Math.Max(0, cargoValue) * Math.Max(0, t.HuntTollCargoFraction));
            if (toll < t.HuntTollMin) toll = t.HuntTollMin;
            if (t.HuntTollMax > 0 && toll > t.HuntTollMax) toll = t.HuntTollMax;
            return Math.Max(0, toll);
        }

        public static long ExpectedRobbery(long cargoValue, long hullValue, FactionTuning t)
        {
            return (long)Math.Round(Math.Max(0, cargoValue) * Math.Max(0, t.RaidLootFraction)
                                    + Math.Max(0, hullValue) * Math.Max(0, t.ConvoyWeakHullLossChance));
        }

        /// <summary>Null when the owner pays, else <see cref="RefusedTreasury"/> or
        /// <see cref="RefusedDearer"/>.</summary>
        public static string Refusal(long toll, long expectedRobbery, long treasury)
        {
            if (treasury < toll) return RefusedTreasury;
            if (toll >= expectedRobbery) return RefusedDearer;
            return null;
        }
    }
}
