using System;
using System.Collections.Generic;
using System.Globalization;

namespace Factions.Core
{
    /// <summary>Names a faction's hulls and keeps the names on the right hulls
    /// (docs/fleet-doctrine-plan.md → Slice 2 design).
    ///
    /// <para><b>The counts are the authority.</b> <see cref="SpatialNode.ShipStock"/>,
    /// <see cref="SpatialNode.ListedForSale"/>, <see cref="SpatialNode.DamagedHulls"/> and each pending
    /// fleet's hulls (<see cref="FuelMeter.HullsOf"/>) say how many hulls of a design are where.
    /// <see cref="Reconcile"/> fits <see cref="FactionState.Hulls"/> to them. A hull already recorded
    /// at a place stays there. Surplus hulls move to the places short of that design, preferring the
    /// place they plausibly went to. A shortfall nothing fills is a new hull, and a surplus nothing
    /// takes is a hull gone. A mutation path that never heard of the registry can cost a hull its name,
    /// never cost the faction a hull.</para></summary>
    public static class HullRegistry
    {
        /// <summary>Reconciles, shares free hulls out to the rosters, and derives each node's
        /// <see cref="SpatialNode.RosterHeld"/>. Run at the start of a faction's pass by every manager
        /// that dispatches or plans hulls.</summary>
        public static void Refresh(FactionState st, WorldModel world, FactionTuning tuning, List<string> log)
        {
            if (st == null || world == null) return;
            // An NPC's Guard templates become one roster per nest before anything reads its rosters.
            FleetPlanner.DeriveRosters(st, world, tuning);
            IList<FleetRoster> rosters = FleetPlanner.ActiveRosters(st, tuning);
            if (!st.IsPlayerFaction && rosters == null)
            {
                // An NPC with no rosters has no use for names, and its stock runs to thousands of hulls
                // that would all be persisted (rule 4). It keeps none, and holds nothing back.
                if (st.Hulls.Count > 0) st.Hulls.Clear();
                DeriveHeld(st, world);
                return;
            }
            Reconcile(st, world, log);
            AutoFill(st, RosterSwap.Effective(st, rosters));
            FleetPlanner.CountRaidHeld(st, world.PrefabCatalogue);
            DeriveHeld(st, world, rosters);
        }

        private struct Place : IEquatable<Place>
        {
            public readonly string Where;
            public readonly HullState State;
            public readonly string PrefabId;

            public Place(string where, HullState state, string prefabId)
            {
                Where = where; State = state; PrefabId = prefabId;
            }

            public bool Equals(Place o)
            {
                return State == o.State && string.Equals(Where, o.Where, StringComparison.Ordinal)
                    && string.Equals(PrefabId, o.PrefabId, StringComparison.Ordinal);
            }

            public override bool Equals(object obj) { return obj is Place && Equals((Place)obj); }

            public override int GetHashCode()
            {
                unchecked
                {
                    int h = StringComparer.Ordinal.GetHashCode(Where ?? "");
                    h = h * 31 + (int)State;
                    return h * 31 + StringComparer.Ordinal.GetHashCode(PrefabId ?? "");
                }
            }
        }

        /// <summary>Fits <see cref="FactionState.Hulls"/> to the counts. Writes <c>HULL_REGISTRY</c> when
        /// a hull was named or lost.</summary>
        public static void Reconcile(FactionState st, WorldModel world, List<string> log)
        {
            // A ship in the yard for a design swap is named by its refit, so it is placed outright and takes no
            // part in the matching: it must come out as the ship that went in.
            Dictionary<long, Hull> bySerial = null;
            HashSet<Hull> pinned = null;

            var want = new Dictionary<Place, int>();
            var order = new List<Place>();
            Action<Place, int> add = (p, n) =>
            {
                if (n <= 0 || string.IsNullOrEmpty(p.PrefabId)) return;
                int have;
                if (!want.TryGetValue(p, out have)) { order.Add(p); have = 0; }
                want[p] = have + n;
            };

            foreach (SpatialNode node in world.Graph.Nodes.Values)
            {
                if (!string.Equals(node.OwnerFactionTag, st.Tag, StringComparison.OrdinalIgnoreCase)) continue;
                foreach (KeyValuePair<string, int> kv in node.ShipStock)
                {
                    int listed;
                    node.ListedForSale.TryGetValue(kv.Key, out listed);
                    if (listed > kv.Value) listed = kv.Value;
                    if (listed < 0) listed = 0;
                    add(new Place(node.Id, HullState.Parked, kv.Key), kv.Value - listed);
                    add(new Place(node.Id, HullState.Listed, kv.Key), listed);
                }
                foreach (DamagedHull dh in node.DamagedHulls)
                {
                    if (dh == null) continue;
                    if (dh.HullSerial > 0)
                    {
                        if (bySerial == null)
                        {
                            bySerial = new Dictionary<long, Hull>();
                            pinned = new HashSet<Hull>();
                            foreach (Hull h in st.Hulls) bySerial[h.Serial] = h;
                        }
                        Hull named;
                        if (bySerial.TryGetValue(dh.HullSerial, out named) && pinned.Add(named))
                        {
                            named.PrefabId = dh.PrefabId;
                            named.Where = node.Id;
                            named.State = HullState.Repair;
                            continue;
                        }
                    }
                    add(new Place(node.Id, HullState.Repair, dh.PrefabId), 1);
                }
            }

            var fleets = new Dictionary<string, PendingFleetAction>(StringComparer.Ordinal);
            foreach (PendingFleetAction f in st.PendingFleets)
            {
                if (string.IsNullOrEmpty(f.FleetId)) continue;
                fleets[f.FleetId] = f;
                if (f.Resolved || f.Intercepted || f.IsBench) continue;
                foreach (string prefab in FuelMeter.HullsOf(f)) add(new Place(f.FleetId, HullState.Away, prefab), 1);
            }

            var at = new Dictionary<Place, List<Hull>>();
            foreach (Hull h in st.Hulls)
            {
                if (pinned != null && pinned.Contains(h)) continue;
                var p = new Place(h.Where, h.State, h.PrefabId);
                List<Hull> list;
                if (!at.TryGetValue(p, out list)) { list = new List<Hull>(); at[p] = list; }
                list.Add(h);
            }

            // Surplus per place, and the hulls that might be part of it, by design.
            var surplus = new Dictionary<Place, int>();
            var candidates = new Dictionary<string, List<Hull>>(StringComparer.Ordinal);
            foreach (KeyValuePair<Place, List<Hull>> kv in at)
            {
                int w;
                want.TryGetValue(kv.Key, out w);
                if (kv.Value.Count <= w) continue;
                surplus[kv.Key] = kv.Value.Count - w;
                List<Hull> c;
                if (!candidates.TryGetValue(kv.Key.PrefabId, out c)) { c = new List<Hull>(); candidates[kv.Key.PrefabId] = c; }
                c.AddRange(kv.Value);
            }

            // Departures first, so a hull that left a node is matched to the fleet it left in before
            // anything at another node can claim it.
            var shortfalls = new List<KeyValuePair<Place, int>>();
            foreach (Place p in order)
            {
                List<Hull> here;
                int have = at.TryGetValue(p, out here) ? here.Count : 0;
                if (want[p] > have) shortfalls.Add(new KeyValuePair<Place, int>(p, want[p] - have));
            }
            shortfalls.Sort((a, b) =>
            {
                int sa = a.Key.State == HullState.Away ? 0 : 1, sb = b.Key.State == HullState.Away ? 0 : 1;
                if (sa != sb) return sa.CompareTo(sb);
                int c = string.CompareOrdinal(a.Key.Where, b.Key.Where);
                return c != 0 ? c : string.CompareOrdinal(a.Key.PrefabId, b.Key.PrefabId);
            });

            int minted = 0;
            foreach (KeyValuePair<Place, int> sf in shortfalls)
            {
                Place dest = sf.Key;
                List<Hull> pool;
                candidates.TryGetValue(dest.PrefabId, out pool);
                for (int n = 0; n < sf.Value; n++)
                {
                    Hull best = null;
                    int bestScore = int.MinValue;
                    if (pool != null)
                        foreach (Hull h in pool)
                        {
                            int left;
                            if (!surplus.TryGetValue(new Place(h.Where, h.State, h.PrefabId), out left) || left <= 0) continue;
                            int score = Score(dest, h, fleets);
                            if (score > bestScore || (score == bestScore && h.Serial < best.Serial))
                            {
                                best = h; bestScore = score;
                            }
                        }
                    if (best != null)
                    {
                        var src = new Place(best.Where, best.State, best.PrefabId);
                        surplus[src] = surplus[src] - 1;
                        pool.Remove(best);
                        best.Where = dest.Where;
                        best.State = dest.State;
                        continue;
                    }
                    st.Hulls.Add(new Hull
                    {
                        Serial = st.NextHullSerial++, PrefabId = dest.PrefabId, Where = dest.Where, State = dest.State,
                    });
                    minted++;
                }
            }

            // What no shortfall took is gone. Of identical hulls, a free one is assumed gone before one a
            // roster holds, and a newer one before an older one.
            int lost = 0;
            foreach (KeyValuePair<Place, int> kv in surplus)
            {
                int left = kv.Value;
                if (left <= 0) continue;
                List<Hull> here = at[kv.Key];
                var stillHere = new List<Hull>();
                foreach (Hull h in here)
                    if (h.Where == kv.Key.Where && h.State == kv.Key.State) stillHere.Add(h);
                stillHere.Sort((a, b) =>
                {
                    int ra = a.RosterId == null ? 0 : 1, rb = b.RosterId == null ? 0 : 1;
                    return ra != rb ? ra.CompareTo(rb) : b.Serial.CompareTo(a.Serial);
                });
                for (int i = 0; i < left && i < stillHere.Count; i++)
                {
                    st.Hulls.Remove(stillHere[i]);
                    lost++;
                }
            }

            if ((minted > 0 || lost > 0) && log != null)
                log.Add(st.Tag + " HULL_REGISTRY named=" + minted.ToString(CultureInfo.InvariantCulture)
                        + " gone=" + lost.ToString(CultureInfo.InvariantCulture)
                        + " hulls=" + st.Hulls.Count.ToString(CultureInfo.InvariantCulture));
        }

        /// <summary>How plausibly hull <paramref name="h"/> is the one that arrived at
        /// <paramref name="dest"/>. Higher is likelier.</summary>
        private static int Score(Place dest, Hull h, Dictionary<string, PendingFleetAction> fleets)
        {
            int score = 0;
            if (dest.State == HullState.Away)
            {
                PendingFleetAction f;
                bool known = fleets.TryGetValue(dest.Where, out f);
                string fleetRoster = known ? f.RosterId : null;
                if (h.State != HullState.Away && known
                    && string.Equals(h.Where, f.OriginNodeId, StringComparison.Ordinal))
                    score += 8;
                if (string.Equals(h.RosterId, fleetRoster, StringComparison.Ordinal)) score += 4;
                else if (h.RosterId == null) score += 2;
                return score;
            }

            if (h.State != HullState.Away && string.Equals(h.Where, dest.Where, StringComparison.Ordinal))
                return 8;
            if (h.State == HullState.Away)
            {
                PendingFleetAction f;
                if (fleets.TryGetValue(h.Where, out f)
                    && string.Equals(f.ReturnNodeId ?? f.OriginNodeId, dest.Where, StringComparison.Ordinal))
                    return 6;
                return 2;
            }
            return 0;
        }

        /// <summary>Releases hulls their roster no longer wants, then gives free hulls to the rosters
        /// with vacancies, highest priority first. A hull a player placed by hand
        /// (<see cref="Hull.Manual"/>) is neither taken nor released here, unless its roster is gone or
        /// holds no hulls (<see cref="RosterDuty.HoldsNoHulls"/>).
        ///
        /// <para>The instances of one template (<see cref="FleetPlanner.SameTemplate"/>) share its rank.
        /// Among them, each first takes the free hulls parked at its own home and only then any other, so
        /// a hull built in one nest fills that nest's guard rather than flying to another's.</para></summary>
        public static void AutoFill(FactionState st, IList<FleetRoster> rosters)
        {
            var byId = new Dictionary<string, FleetRoster>(StringComparer.Ordinal);
            var wanted = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
            if (rosters != null)
                foreach (FleetRoster r in rosters)
                {
                    if (r == null || string.IsNullOrEmpty(r.Id) || byId.ContainsKey(r.Id)) continue;
                    byId[r.Id] = r;
                    var w = new Dictionary<string, int>(StringComparer.Ordinal);
                    if (r.Squadrons > 0 && r.Slots != null && !RosterDuty.HoldsNoHulls(r.Duty))
                        foreach (FleetRosterSlot slot in r.Slots)
                        {
                            if (slot == null || string.IsNullOrEmpty(slot.PrefabId) || slot.Count <= 0) continue;
                            int have;
                            w.TryGetValue(slot.PrefabId, out have);
                            w[slot.PrefabId] = (int)Math.Min(int.MaxValue, have + (long)slot.Count * r.Squadrons);
                        }
                    wanted[r.Id] = w;
                }

            // Release: a roster that is gone or holds no hulls (hand-placed members too), or a member past
            // its roster's count for that design.
            var members = new Dictionary<string, Dictionary<string, List<Hull>>>(StringComparer.Ordinal);
            foreach (Hull h in st.Hulls)
            {
                if (h.RosterId == null) continue;
                FleetRoster holder;
                if (!byId.TryGetValue(h.RosterId, out holder) || RosterDuty.HoldsNoHulls(holder.Duty))
                {
                    h.RosterId = null; h.Manual = false; continue;
                }
                Dictionary<string, List<Hull>> m;
                if (!members.TryGetValue(h.RosterId, out m)) { m = new Dictionary<string, List<Hull>>(StringComparer.Ordinal); members[h.RosterId] = m; }
                List<Hull> l;
                if (!m.TryGetValue(h.PrefabId, out l)) { l = new List<Hull>(); m[h.PrefabId] = l; }
                l.Add(h);
            }
            foreach (KeyValuePair<string, Dictionary<string, List<Hull>>> rm in members)
                foreach (KeyValuePair<string, List<Hull>> pm in rm.Value)
                {
                    int cap;
                    wanted[rm.Key].TryGetValue(pm.Key, out cap);
                    if (pm.Value.Count <= cap) continue;
                    // Non-manual hulls go first, then the newest.
                    pm.Value.Sort((a, b) =>
                    {
                        int ma = a.Manual ? 1 : 0, mb = b.Manual ? 1 : 0;
                        return ma != mb ? ma.CompareTo(mb) : b.Serial.CompareTo(a.Serial);
                    });
                    int excess = pm.Value.Count - cap;
                    for (int i = 0; i < excess; i++)
                    {
                        if (pm.Value[i].Manual) break;
                        pm.Value[i].RosterId = null;
                    }
                }

            if (byId.Count == 0) return;

            var ranked = new List<FleetRoster>(byId.Values);
            var listIndex = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < rosters.Count; i++)
                if (rosters[i] != null && rosters[i].Id != null && !listIndex.ContainsKey(rosters[i].Id)) listIndex[rosters[i].Id] = i;
            ranked.Sort((a, b) =>
            {
                int c = b.Priority.CompareTo(a.Priority);
                return c != 0 ? c : listIndex[a.Id].CompareTo(listIndex[b.Id]);
            });

            var count = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
            foreach (Hull h in st.Hulls)
            {
                if (h.RosterId == null) continue;
                Dictionary<string, int> c;
                if (!count.TryGetValue(h.RosterId, out c)) { c = new Dictionary<string, int>(StringComparer.Ordinal); count[h.RosterId] = c; }
                int n;
                c.TryGetValue(h.PrefabId, out n);
                c[h.PrefabId] = n + 1;
            }

            for (int g = 0; g < ranked.Count; )
            {
                int end = g + 1;
                while (end < ranked.Count && ranked[end].Priority == ranked[g].Priority
                       && FleetPlanner.SameTemplate(ranked[end].Id, ranked[g].Id)) end++;
                if (end - g > 1)
                    for (int k = g; k < end; k++) Fill(st, ranked[k], wanted[ranked[k].Id], count, true);
                for (int k = g; k < end; k++) Fill(st, ranked[k], wanted[ranked[k].Id], count, false);
                g = end;
            }
        }

        /// <summary>Gives <paramref name="r"/> free hulls up to <paramref name="want"/>; with
        /// <paramref name="homeOnly"/>, only hulls parked at its home.</summary>
        private static void Fill(FactionState st, FleetRoster r, Dictionary<string, int> want,
                                 Dictionary<string, Dictionary<string, int>> count, bool homeOnly)
        {
            if (homeOnly && r.HomeNodeId == null) return;
            Dictionary<string, int> have;
            if (!count.TryGetValue(r.Id, out have)) { have = new Dictionary<string, int>(StringComparer.Ordinal); count[r.Id] = have; }
            foreach (KeyValuePair<string, int> w in want)
            {
                int n;
                have.TryGetValue(w.Key, out n);
                while (n < w.Value)
                {
                    Hull pick = PickFree(st.Hulls, w.Key, r.HomeNodeId, homeOnly);
                    if (pick == null) break;
                    pick.RosterId = r.Id;
                    n++;
                }
                have[w.Key] = n;
            }
        }

        /// <summary>The free hull of <paramref name="prefabId"/> a roster homed at
        /// <paramref name="homeNodeId"/> should take: parked at home, then parked anywhere, then away,
        /// then in repair; the oldest first. With <paramref name="homeOnly"/>, parked at home or none. A
        /// shelf hull is for sale and never taken.</summary>
        private static Hull PickFree(List<Hull> hulls, string prefabId, string homeNodeId, bool homeOnly = false)
        {
            Hull best = null;
            int bestRank = int.MaxValue;
            foreach (Hull h in hulls)
            {
                if (h.RosterId != null || h.Manual || h.State == HullState.Listed) continue;
                if (!string.Equals(h.PrefabId, prefabId, StringComparison.Ordinal)) continue;
                int rank;
                if (h.State == HullState.Parked)
                    rank = homeNodeId != null && string.Equals(h.Where, homeNodeId, StringComparison.Ordinal) ? 0 : 1;
                else rank = h.State == HullState.Away ? 2 : 3;
                if (homeOnly && rank != 0) continue;
                if (rank < bestRank || (rank == bestRank && h.Serial < best.Serial)) { best = h; bestRank = rank; }
            }
            return best;
        }

        /// <summary>Rebuilds <see cref="SpatialNode.RosterHeld"/> on the faction's nodes from the hulls
        /// rosters hold there.</summary>
        public static void DeriveHeld(FactionState st, WorldModel world, IList<FleetRoster> rosters = null)
        {
            // A Mine roster's hulls parked at its home are left drawable: mining from there is its duty.
            Dictionary<string, string> mineHome = null;
            if (rosters != null)
                foreach (FleetRoster r in rosters)
                {
                    if (r == null || r.Id == null || !string.Equals(r.Duty, RosterDuty.Mine, StringComparison.Ordinal)) continue;
                    string home = RosterDispatch.HomeOf(r);
                    if (home == null) continue;
                    if (mineHome == null) mineHome = new Dictionary<string, string>(StringComparer.Ordinal);
                    mineHome[r.Id] = home;
                }
            foreach (SpatialNode node in world.Graph.Nodes.Values)
                if (node.RosterHeld.Count > 0
                    && string.Equals(node.OwnerFactionTag, st.Tag, StringComparison.OrdinalIgnoreCase))
                    node.RosterHeld.Clear();
            foreach (Hull h in st.Hulls)
            {
                if (h.RosterId == null || h.State != HullState.Parked) continue;
                string mineAt;
                if (mineHome != null && mineHome.TryGetValue(h.RosterId, out mineAt)
                    && string.Equals(mineAt, h.Where, StringComparison.Ordinal)) continue;
                SpatialNode node;
                if (!world.Graph.Nodes.TryGetValue(h.Where, out node)) continue;
                int n;
                node.RosterHeld.TryGetValue(h.PrefabId, out n);
                node.RosterHeld[h.PrefabId] = n + 1;
            }
        }

        /// <summary>The hull <paramref name="id"/> (<c>H123</c>, case ignored) of <paramref name="st"/>, or null.</summary>
        public static Hull Find(FactionState st, string id)
        {
            if (st == null || string.IsNullOrEmpty(id)) return null;
            foreach (Hull h in st.Hulls)
                if (string.Equals(h.Id, id, StringComparison.OrdinalIgnoreCase)) return h;
            return null;
        }
    }
}
