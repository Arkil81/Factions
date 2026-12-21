using System;
using System.Collections.Generic;
using System.Globalization;

namespace Factions.Core
{
    public enum ResurgenceEventKind
    {
        /// <summary>A resurgent faction lost its last node and went quiet.</summary>
        Routed,
        /// <summary>A node on its way to UNKN went to the resurgent faction instead.</summary>
        TurnedPirate,
        /// <summary>An undefended backwater node of another NPC faction went over.</summary>
        Mutinied,
        /// <summary>A landless resurgent faction took its first node again and was re-equipped.</summary>
        Resurged,
    }

    /// <summary>One thing <see cref="Resurgence.Step"/> did, with the DecisionLog line that states it.
    /// <see cref="NodeId"/> is set for every kind that moved a node, so the host can hand the
    /// station over.</summary>
    public sealed class ResurgenceEvent
    {
        public ResurgenceEventKind Kind;
        public string Tag;
        public string NodeId;
        public string PriorOwnerTag;
        public string Line;
    }

    /// <summary>
    /// A faction that can be beaten down but never stays gone (FAC-632; on the genesis world, SPRT).
    /// The criminal underground coalesces in abandoned and neglected ground, faster the weaker it is.
    ///
    /// <para><b>Beat-down</b> <c>b = 1 - nodes / ResurgenceFullStrengthNodes</c>, clamped to 0..1.
    /// At full strength nothing here runs.</para>
    ///
    /// <para><b>Handoff.</b> Each node handed to UNKN (<see cref="WorldModel.RecentAbandonments"/>)
    /// goes to the faction instead with chance <c>ResurgenceHandoffMaxChance * b</c> — never ground
    /// the faction itself gave up, nor ground inside a <see cref="WorldFeature.Domain"/> another
    /// faction holds.</para>
    ///
    /// <para><b>Mutiny.</b> Every <c>MutinyPassMinutes</c>, each undefended backwater node of another
    /// NPC faction (<see cref="IsMutinyCandidate"/>) goes over with <c>MutinyChancePerDay * b</c>,
    /// prorated to the pass, at most <c>MutinyMaxPerPass</c> per pass.</para>
    ///
    /// <para><b>Quiet period.</b> Wiped to zero nodes, the faction sleeps
    /// (<see cref="FactionState.DormantUntilUtc"/>) for <see cref="QuietHours"/>, which grows with
    /// each wipe inside <c>ResurgenceRepeatWindowDays</c>. Neither mechanism runs while it sleeps.</para>
    ///
    /// <para><b>Re-emergence.</b> The first node a landless faction takes brings the treasury up to
    /// <c>ResurgenceTreasury</c>, ProcessedGood for <c>ResurgenceExpandCharges</c> expansions, and
    /// <c>ResurgenceShips</c> combat hulls — enough to hold ground and grow, or it would decay straight
    /// back out (FAC-350). There is no cap on how far it grows afterwards.</para>
    ///
    /// <para>Rolls are a hash of the node and the clock, not a draw from the world's random stream,
    /// so a world without a resurgent faction runs exactly as it did.</para>
    /// </summary>
    public static class Resurgence
    {
        public static bool IsResurgent(string tag, FactionTuning t)
        {
            return ContainsTag(t == null ? null : t.ResurgentTags, tag);
        }

        /// <summary>How beaten down a faction holding <paramref name="ownedNodes"/> is: 1 with nothing,
        /// 0 at or above <see cref="FactionTuning.ResurgenceFullStrengthNodes"/>.</summary>
        public static double BeatDown(int ownedNodes, FactionTuning t)
        {
            if (t.ResurgenceFullStrengthNodes <= 0) return ownedNodes <= 0 ? 1.0 : 0.0;
            return MathUtil.Clamp01(1.0 - ownedNodes / (double)t.ResurgenceFullStrengthNodes);
        }

        /// <summary>The quiet period after a wipe, hours: <c>ResurgenceQuietHours</c> times
        /// <c>ResurgenceRepeatFactor</c> per earlier wipe still inside the window, capped at
        /// <c>ResurgenceQuietMaxFactor</c>. Counts the wipes in
        /// <see cref="FactionState.ResurgenceWipesUtc"/>, the current one included.</summary>
        public static double QuietHours(FactionState s, FactionTuning t)
        {
            int earlier = Math.Max(0, s.ResurgenceWipesUtc.Count - 1);
            double factor = Math.Pow(Math.Max(1.0, t.ResurgenceRepeatFactor), earlier);
            if (t.ResurgenceQuietMaxFactor > 0) factor = Math.Min(factor, t.ResurgenceQuietMaxFactor);
            return Math.Max(0.0, t.ResurgenceQuietHours) * factor;
        }

        /// <summary>Run once per global pass, after the lifecycle step. Drains
        /// <see cref="WorldModel.RecentAbandonments"/> whether or not a resurgent faction exists.
        /// <paramref name="combatHullPool"/> names the hulls a faction may field, best first (the
        /// host's prefab picker); null grants no hulls.</summary>
        public static void Step(IList<FactionState> roster, WorldModel world, FactionTuning t,
                                Func<string, IList<string>> combatHullPool = null,
                                Action<ResurgenceEvent> onEvent = null)
        {
            var abandoned = new List<NodeAbandonment>(world.RecentAbandonments);
            world.ClearRecentAbandonments();
            if (t == null || t.ResurgentTags == null || t.ResurgentTags.Length == 0 || roster == null) return;

            DateTime now = world.UtcNow;
            for (int ti = 0; ti < t.ResurgentTags.Length; ti++)
            {
                FactionState s = StateOf(roster, t.ResurgentTags[ti]);
                if (s == null || s.IsPlayerFaction) continue;
                StepFaction(s, roster, world, t, abandoned, now, combatHullPool, onEvent);
            }
        }

        private static void StepFaction(FactionState s, IList<FactionState> roster, WorldModel world,
                                        FactionTuning t, List<NodeAbandonment> abandoned, DateTime now,
                                        Func<string, IList<string>> combatHullPool,
                                        Action<ResurgenceEvent> onEvent)
        {
            PruneWipes(s, t, now);
            int owned = CountOwned(world, s.Tag);
            if (owned == 0)
            {
                // MinValue: it held ground until now. MaxValue: an older build collapsed it for good.
                if (s.DormantUntilUtc == DateTime.MinValue || s.DormantUntilUtc == DateTime.MaxValue)
                {
                    s.ResurgenceWipesUtc.Add(now);
                    double quiet = QuietHours(s, t);
                    s.DormantUntilUtc = now.AddHours(quiet);
                    Emit(onEvent, ResurgenceEventKind.Routed, s.Tag, null, null,
                        "FACTION_ROUTED " + s.Tag + " quiet_h=" + F1(quiet)
                        + " wipes=" + s.ResurgenceWipesUtc.Count
                        + " until=" + s.DormantUntilUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture));
                }
            }
            else if (s.DormantUntilUtc != DateTime.MinValue)
            {
                s.DormantUntilUtc = DateTime.MinValue;   // it holds ground again, however it got it
            }

            if (FactionLifecycle.IsDormant(s, now))
            {
                world.MutinyPassUtc[s.Tag] = now;   // the quiet period does not bank mutiny chances
                return;
            }

            if (BeatDown(owned, t) <= 0)
            {
                world.MutinyPassUtc[s.Tag] = now;
                return;
            }

            // Handoff: ground already on its way to UNKN.
            for (int i = 0; i < abandoned.Count; i++)
            {
                NodeAbandonment a = abandoned[i];
                if (string.Equals(a.PriorOwnerTag, s.Tag, StringComparison.OrdinalIgnoreCase)) continue;
                SpatialNode n;
                if (a.NodeId == null || !world.Graph.Nodes.TryGetValue(a.NodeId, out n)) continue;
                if (n.OwnerFactionTag != NeutralFaction.Tag) continue;
                if (InForeignDomain(world, n, s.Tag)) continue;
                double b = BeatDown(owned, t);
                if (Roll("handoff", n.Id, now) >= MathUtil.Clamp01(t.ResurgenceHandoffMaxChance * b)) continue;
                if (TakeNode(s, roster, world, t, n, null, ResurgenceEventKind.TurnedPirate, a.PriorOwnerTag,
                             b, owned, combatHullPool, onEvent))
                    owned++;
            }

            // Mutiny: undefended backwaters of other NPC factions.
            DateTime last;
            if (!world.MutinyPassUtc.TryGetValue(s.Tag, out last))
            {
                world.MutinyPassUtc[s.Tag] = now;   // first pass after a boot only starts the clock
                return;
            }
            double minutes = (now - last).TotalMinutes;
            if (minutes < Math.Max(1.0, t.MutinyPassMinutes)) return;
            world.MutinyPassUtc[s.Tag] = now;
            // A stalled host does not bank chances either: at most two passes' worth per pass.
            double hours = Math.Min(minutes, 2.0 * Math.Max(1.0, t.MutinyPassMinutes)) / 60.0;

            double bNow = BeatDown(owned, t);
            double daily = MathUtil.Clamp01(t.MutinyChancePerDay * bNow);
            if (daily <= 0 || t.MutinyMaxPerPass <= 0) return;
            double pPass = 1.0 - Math.Pow(1.0 - daily, hours / 24.0);

            MutinyWatch watch = MutinyWatch.Build(roster, world, t, now, s.Tag);
            var candidates = new List<SpatialNode>();
            foreach (SpatialNode n in world.Graph.Nodes.Values)
                if (IsMutinyCandidate(n, s.Tag, roster, world, t, now, watch)) candidates.Add(n);
            candidates.Sort((x, y) => string.CompareOrdinal(x.Id, y.Id));

            int turned = 0;
            for (int i = 0; i < candidates.Count && turned < t.MutinyMaxPerPass; i++)
            {
                SpatialNode n = candidates[i];
                if (Roll("mutiny", n.Id, now) >= pPass) continue;
                string prior = n.OwnerFactionTag;
                if (TakeNode(s, roster, world, t, n, StateOf(roster, prior), ResurgenceEventKind.Mutinied, prior,
                             BeatDown(owned, t), owned, combatHullPool, onEvent))
                {
                    owned++;
                    turned++;
                }
            }
        }

        /// <summary>Whether <paramref name="n"/> can mutiny to <paramref name="resurgentTag"/>: owned by
        /// an NPC faction that is neither the resurgent one, UNKN, a player faction nor in
        /// <c>MutinyExemptTags</c>; not a scan-backed station; not inside a domain another faction
        /// holds; not changed hands inside <c>MutinyQuietHours</c>; <b>undefended</b> — no combat hull
        /// in stock and no Guard fleet standing on it; and a <b>backwater</b> — no patrol of any
        /// faction but the resurgent one has been sent through a node within
        /// <c>MutinyPatrolRadiusKm</c> for <c>MutinyQuietHours</c>, and no player is within
        /// <c>MutinyMinPlayerKm</c>. <paramref name="watch"/> is built once per pass; null builds
        /// one.</summary>
        public static bool IsMutinyCandidate(SpatialNode n, string resurgentTag, IList<FactionState> roster,
                                             WorldModel world, FactionTuning t, DateTime now,
                                             MutinyWatch watch = null)
        {
            if (!MayTurn(n, resurgentTag, roster, world, t, now)) return false;
            if (HasCombatHull(n, world.PrefabCatalogue)) return false;
            MutinyWatch w = watch ?? MutinyWatch.Build(roster, world, t, now, resurgentTag);
            if (w.Guarded.Contains(n.Id)) return false;
            return !w.PatrolledNear(n.Position);
        }

        /// <summary>Whether <paramref name="n"/> may turn to <paramref name="resurgentTag"/> at all, its
        /// defences aside: the owner, scan-backing, domain, <c>MutinyQuietHours</c> and
        /// <c>MutinyMinPlayerKm</c> rules of <see cref="IsMutinyCandidate"/>. What a mass mutiny
        /// (docs/world-shocks.md, Acts) asks of a garrisoned station.</summary>
        public static bool MayTurn(SpatialNode n, string resurgentTag, IList<FactionState> roster,
                                   WorldModel world, FactionTuning t, DateTime now)
        {
            string owner = n.OwnerFactionTag;
            if (owner == null || owner == NeutralFaction.Tag) return false;
            if (string.Equals(owner, resurgentTag, StringComparison.OrdinalIgnoreCase)) return false;
            if (IsResurgent(owner, t) || ContainsTag(t.MutinyExemptTags, owner)) return false;
            FactionState ownerState = StateOf(roster, owner);
            if (ownerState == null || ownerState.IsPlayerFaction) return false;
            if (SourceMapping.IsScanBacked(n.Id)) return false;
            if (InForeignDomain(world, n, resurgentTag)) return false;
            if (n.OwnedSinceUtc > now.AddHours(-Math.Max(0.0, t.MutinyQuietHours))) return false;

            if (t.MutinyMinPlayerKm > 0)
            {
                double minSq = t.MutinyMinPlayerKm * t.MutinyMinPlayerKm;
                for (int i = 0; i < world.PlayersPresent.Count; i++)
                    if (world.PlayersPresent[i].PositionKm.DistanceSquaredTo(n.Position) < minSq) return false;
            }
            return true;
        }

        /// <summary>The state of every resurgent faction, one line each, for the bridge verb
        /// <c>factions resurgence</c>: nodes held, beat-down, whether it sleeps, the handoff chance,
        /// and the mutiny candidate pool with the rate it implies. Reads only.</summary>
        public static string Describe(IList<FactionState> roster, WorldModel world, FactionTuning t)
        {
            if (t == null || t.ResurgentTags == null || t.ResurgentTags.Length == 0)
                return "resurgence: off (ResurgentTags is empty)";
            DateTime now = world.UtcNow;
            var sb = new System.Text.StringBuilder();
            for (int ti = 0; ti < t.ResurgentTags.Length; ti++)
            {
                if (sb.Length > 0) sb.Append('\n');
                string tag = t.ResurgentTags[ti];
                FactionState s = StateOf(roster, tag);
                if (s == null) { sb.Append(tag).Append(": not on the roster"); continue; }
                int owned = CountOwned(world, s.Tag);
                double b = BeatDown(owned, t);
                string state = FactionLifecycle.IsDormant(s, now)
                    ? "quiet until " + s.DormantUntilUtc.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)
                    : (owned == 0 ? "landless, awake" : "awake");
                int candidates = 0;
                MutinyWatch watch = MutinyWatch.Build(roster, world, t, now, s.Tag);
                foreach (SpatialNode n in world.Graph.Nodes.Values)
                    if (IsMutinyCandidate(n, s.Tag, roster, world, t, now, watch)) candidates++;
                double daily = MathUtil.Clamp01(t.MutinyChancePerDay * b);
                double perPass = 1.0 - Math.Pow(1.0 - daily, Math.Max(1.0, t.MutinyPassMinutes) / 1440.0);
                double passesPerDay = 1440.0 / Math.Max(1.0, t.MutinyPassMinutes);
                double expectedPerDay = Math.Min(candidates * perPass, Math.Max(0, t.MutinyMaxPerPass)) * passesPerDay;
                DateTime last;
                string next = world.MutinyPassUtc.TryGetValue(s.Tag, out last)
                    ? last.AddMinutes(Math.Max(1.0, t.MutinyPassMinutes)).ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture)
                    : "clock not started";
                sb.Append(s.Tag).Append(": nodes=").Append(owned)
                  .Append(" b=").Append(F2(b))
                  .Append(" state=").Append(state)
                  .Append(" wipes=").Append(s.ResurgenceWipesUtc.Count)
                  .Append(" handoff_chance=").Append(F2(MathUtil.Clamp01(t.ResurgenceHandoffMaxChance * b)))
                  .Append(" mutiny_candidates=").Append(candidates)
                  .Append(" per_node_per_pass=").Append(perPass.ToString("0.00000", CultureInfo.InvariantCulture))
                  .Append(" expected_mutinies_per_day=").Append(F2(expectedPerDay))
                  .Append(" next_pass=").Append(next);
            }
            return sb.ToString();
        }

        private static bool TakeNode(FactionState s, IList<FactionState> roster, WorldModel world, FactionTuning t,
                                     SpatialNode n, FactionState priorState, ResurgenceEventKind kind,
                                     string priorOwnerTag, double beatDown, int ownedBefore,
                                     Func<string, IList<string>> combatHullPool, Action<ResurgenceEvent> onEvent)
        {
            double hold = n.HoldStrength;
            if (world.TurnNodeOver(s.Tag, n.Id, priorState) == null) return false;
            n.AbandonedByTag = null;
            n.AbandonedUtc = default(DateTime);

            if (kind == ResurgenceEventKind.Mutinied)
                Emit(onEvent, kind, s.Tag, n.Id, priorOwnerTag,
                    "NODE_MUTINIED " + priorOwnerTag + " " + n.Id + " -> " + s.Tag
                    + " hold=" + F2(hold) + " b=" + F2(beatDown));
            else
                Emit(onEvent, kind, s.Tag, n.Id, priorOwnerTag,
                    "NODE_TURNED_PIRATE " + n.Id + " -> " + s.Tag + " from=" + (priorOwnerTag ?? "-")
                    + " b=" + F2(beatDown));

            if (ownedBefore == 0) Reequip(s, world, t, n, kind, combatHullPool, onEvent);
            return true;
        }

        private static void Reequip(FactionState s, WorldModel world, FactionTuning t, SpatialNode n,
                                    ResurgenceEventKind via, Func<string, IList<string>> combatHullPool,
                                    Action<ResurgenceEvent> onEvent)
        {
            s.DormantUntilUtc = DateTime.MinValue;

            long treasury = world.GetTreasury(s.Tag);
            long topUp = t.ResurgenceTreasury > treasury ? t.ResurgenceTreasury - treasury : 0;
            if (topUp > 0) world.AddTreasury(s.Tag, topUp, MoneyCause.Resurgence, n.Id);

            long goods = Math.Max(0, t.ResurgenceExpandCharges) * Math.Max(0L, t.ExpandItemCostProcessedGood);
            if (goods > 0) world.AddInventory(s.Tag, ItemKind.ProcessedGood, goods);

            string hull = null;
            int hulls = 0;
            if (t.ResurgenceShips > 0 && combatHullPool != null)
                hull = HullGrant.Grant(n, combatHullPool(s.Tag), world.PrefabCatalogue, t.ResurgenceShips, out hulls);

            Emit(onEvent, ResurgenceEventKind.Resurged, s.Tag, n.Id, null,
                "FACTION_RESURGED " + s.Tag + " node=" + n.Id
                + " via=" + (via == ResurgenceEventKind.Mutinied ? "mutiny" : "abandoned")
                + " treasury=" + world.GetTreasury(s.Tag).ToString(CultureInfo.InvariantCulture)
                + " goods=" + goods.ToString(CultureInfo.InvariantCulture)
                + " hulls=" + hulls + (hull != null ? " hull=" + hull : ""));
        }

        private static bool HasCombatHull(SpatialNode n, IPrefabCatalogue catalogue)
        {
            foreach (KeyValuePair<string, int> kv in n.ShipStock)
                if (kv.Value > 0 && !string.IsNullOrEmpty(kv.Key) && ShipPool.IsCombatSuitable(catalogue, kv.Key))
                    return true;
            return false;
        }

        private static bool InForeignDomain(WorldModel world, SpatialNode n, string tag)
        {
            string holder = world.DomainHolderOf(n.FeatureKey);
            return holder != null && !string.Equals(holder, tag, StringComparison.OrdinalIgnoreCase);
        }

        private static void PruneWipes(FactionState s, FactionTuning t, DateTime now)
        {
            DateTime cutoff = now.AddDays(-Math.Max(0.0, t.ResurgenceRepeatWindowDays));
            s.ResurgenceWipesUtc.RemoveAll(w => w < cutoff);
            while (s.ResurgenceWipesUtc.Count > FactionState.ResurgenceWipeCap) s.ResurgenceWipesUtc.RemoveAt(0);
        }

        private static int CountOwned(WorldModel world, string tag)
        {
            int c = 0;
            foreach (SpatialNode n in world.Graph.Nodes.Values)
                if (string.Equals(n.OwnerFactionTag, tag, StringComparison.Ordinal)) c++;
            return c;
        }

        private static FactionState StateOf(IList<FactionState> roster, string tag)
        {
            if (tag == null) return null;
            for (int i = 0; i < roster.Count; i++)
                if (roster[i] != null && string.Equals(roster[i].Tag, tag, StringComparison.OrdinalIgnoreCase))
                    return roster[i];
            return null;
        }

        private static bool ContainsTag(string[] tags, string tag)
        {
            if (tags == null || tag == null) return false;
            for (int i = 0; i < tags.Length; i++)
                if (string.Equals(tags[i], tag, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>A uniform 0..1 value fixed by <paramref name="salt"/>, the node and the clock
        /// (FNV-1a), so a roll is reproducible and draws nothing from any shared random stream.</summary>
        internal static double Roll(string salt, string nodeId, DateTime now)
        {
            unchecked
            {
                ulong h = 14695981039346656037UL;
                string key = salt + "|" + nodeId;
                for (int i = 0; i < key.Length; i++) { h ^= key[i]; h *= 1099511628211UL; }
                long ticks = now.Ticks;
                for (int i = 0; i < 8; i++) { h ^= (byte)(ticks >> (8 * i)); h *= 1099511628211UL; }
                h ^= h >> 33; h *= 0xff51afd7ed558ccdUL; h ^= h >> 33;
                return (h >> 11) * (1.0 / (1UL << 53));
            }
        }

        private static void Emit(Action<ResurgenceEvent> onEvent, ResurgenceEventKind kind, string tag,
                                 string nodeId, string prior, string line)
        {
            if (onEvent == null) return;
            onEvent(new ResurgenceEvent { Kind = kind, Tag = tag, NodeId = nodeId, PriorOwnerTag = prior, Line = line });
        }

        private static string F1(double v) { return v.ToString("0.0", CultureInfo.InvariantCulture); }
        private static string F2(double v) { return v.ToString("0.00", CultureInfo.InvariantCulture); }
    }

    /// <summary>What a mutiny pass reads about who is watching, built once per pass: the nodes a
    /// Guard fleet stands on, and where a patrol of any faction but the resurgent one was sent
    /// inside <see cref="FactionTuning.MutinyQuietHours"/>. A patrol's dispatch time is read off
    /// <see cref="FactionState.PatrolNodeCooldowns"/> (expiry minus
    /// <see cref="FactionTuning.PatrolNodeCooldown"/>), stamped on every node of its circuit.</summary>
    public sealed class MutinyWatch
    {
        public readonly HashSet<string> Guarded = new HashSet<string>(StringComparer.Ordinal);
        public readonly List<Vec3> RecentPatrolStops = new List<Vec3>();
        private double _radiusSq;

        public static MutinyWatch Build(IList<FactionState> roster, WorldModel world, FactionTuning t,
                                        DateTime now, string resurgentTag)
        {
            var w = new MutinyWatch();
            w._radiusSq = Math.Max(0.0, t.MutinyPatrolRadiusKm) * Math.Max(0.0, t.MutinyPatrolRadiusKm);
            DateTime since = now.AddHours(-Math.Max(0.0, t.MutinyQuietHours));
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (int si = 0; si < roster.Count; si++)
            {
                FactionState st = roster[si];
                if (st == null) continue;
                List<PendingFleetAction> fleets = st.PendingFleets;
                for (int fi = 0; fi < fleets.Count; fi++)
                {
                    PendingFleetAction f = fleets[fi];
                    if (f.Kind == ActionKind.Guard && !f.Intercepted && f.TargetNodeId != null)
                        w.Guarded.Add(f.TargetNodeId);
                }
                if (string.Equals(st.Tag, resurgentTag, StringComparison.OrdinalIgnoreCase)) continue;
                foreach (KeyValuePair<string, DateTime> kv in st.PatrolNodeCooldowns)
                {
                    if (kv.Value - t.PatrolNodeCooldown <= since || !seen.Add(kv.Key)) continue;
                    SpatialNode n;
                    if (world.Graph.Nodes.TryGetValue(kv.Key, out n)) w.RecentPatrolStops.Add(n.Position);
                }
            }
            return w;
        }

        /// <summary>Whether a recent patrol stop lies within <see cref="FactionTuning.MutinyPatrolRadiusKm"/>
        /// of <paramref name="pos"/>, the node itself included.</summary>
        public bool PatrolledNear(Vec3 pos)
        {
            for (int i = 0; i < RecentPatrolStops.Count; i++)
                if (RecentPatrolStops[i].DistanceSquaredTo(pos) <= _radiusSq) return true;
            return false;
        }
    }
}
