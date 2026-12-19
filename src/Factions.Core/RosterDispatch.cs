using System;
using System.Collections.Generic;
using System.Globalization;

namespace Factions.Core
{
    /// <summary>Sends squadrons from rosters (docs/fleet-doctrine-plan.md → Slice 2 design).
    ///
    /// <para>A roster's hulls are reserved (<see cref="SpatialNode.RosterHeld"/>), so only a draw made
    /// here can take them. A draw is one squadron: each slot's count of the roster's parked hulls, home
    /// first. <see cref="Muster"/> flies a roster's hulls parked away from home back to it, so a squadron
    /// can form there.</para></summary>
    public static class RosterDispatch
    {
        /// <summary>The <see cref="PendingFleetAction.RelocationRole"/> of a muster flight.</summary>
        public const string MusterRole = "Muster";

        /// <summary>Where <paramref name="r"/>'s hulls belong: its home, or for a Defend roster with
        /// none, the node it defends. Null means anywhere.</summary>
        public static string HomeOf(FleetRoster r)
        {
            if (r == null) return null;
            if (!string.IsNullOrEmpty(r.HomeNodeId)) return r.HomeNodeId;
            return string.Equals(r.Duty, RosterDuty.Defend, StringComparison.Ordinal) ? r.TargetNodeId : null;
        }

        /// <summary>The roster that serves a raid or conquest on <paramref name="targetNodeId"/>: a Raid
        /// roster bound to that node, else an unbound Raid roster, highest priority first, in either case
        /// only one with a parked hull to send. Null sends from the free pool.</summary>
        public static FleetRoster ForRaid(FactionState st, FactionTuning tuning, string targetNodeId)
        {
            return ForDuty(st, tuning, RosterDuty.Raid, targetNodeId);
        }

        /// <summary><see cref="ForRaid"/> for any duty.</summary>
        public static FleetRoster ForDuty(FactionState st, FactionTuning tuning, string duty, string targetNodeId)
        {
            List<FleetRoster> rosters = FleetPlanner.ActiveRosters(st, tuning);
            if (rosters == null) return null;
            List<FleetRoster> ranked = FleetPlanner.ByPriority(rosters);
            FleetRoster unbound = null;
            foreach (FleetRoster r in ranked)
            {
                if (!string.Equals(r.Duty, duty, StringComparison.Ordinal) || r.Squadrons <= 0) continue;
                if (!HasParked(st, r.Id)) continue;
                if (string.IsNullOrEmpty(r.TargetNodeId)) { if (unbound == null) unbound = r; continue; }
                if (targetNodeId != null && string.Equals(r.TargetNodeId, targetNodeId, StringComparison.Ordinal)) return r;
            }
            return unbound;
        }

        /// <summary>Where a squadron of <paramref name="r"/> forms: its home when the faction owns it and
        /// a roster hull is parked there, else the node of its oldest parked hull. Null when nothing is
        /// parked.</summary>
        public static SpatialNode OriginOf(FactionState st, WorldModel world, FleetRoster r)
        {
            string home = HomeOf(r);
            Hull first = null;
            foreach (Hull h in st.Hulls)
            {
                if (h.State != HullState.Parked || !string.Equals(h.RosterId, r.Id, StringComparison.Ordinal)) continue;
                if (home != null && h.Where == home) { first = h; break; }
                if (first == null || h.Serial < first.Serial) first = h;
            }
            SpatialNode node;
            if (first == null || !world.Graph.Nodes.TryGetValue(first.Where, out node)) return null;
            return string.Equals(node.OwnerFactionTag, st.Tag, StringComparison.OrdinalIgnoreCase) ? node : null;
        }

        /// <summary>True when a hull of roster <paramref name="rosterId"/> is parked.</summary>
        public static bool HasParked(FactionState st, string rosterId)
        {
            foreach (Hull h in st.Hulls)
                if (h.State == HullState.Parked && string.Equals(h.RosterId, rosterId, StringComparison.Ordinal)) return true;
            return false;
        }

        /// <summary>Takes one squadron of <paramref name="r"/>'s parked hulls out of stock and returns
        /// their designs, one entry per hull. <paramref name="sources"/> names each hull's node, and
        /// <paramref name="originNodeId"/> is where the squadron forms: home when any hull came from
        /// there. Empty when the roster has nothing parked.</summary>
        public static List<string> Draw(FactionState st, WorldModel world, FleetRoster r,
                                        out string originNodeId, out List<string> sources)
        {
            var squadron = new List<string>();
            sources = new List<string>();
            originNodeId = null;
            if (st == null || world == null || r == null || r.Slots == null) return squadron;
            string home = HomeOf(r);

            // A slot being changed to another design is filled last, from either design, so it cannot take the
            // ships a slot naming the new design outright is owed. The squadron is listed in slot order.
            var slots = new List<FleetRosterSlot>();
            foreach (FleetRosterSlot slot in r.Slots) if (slot != null && !RosterSwap.IsSwapping(slot)) slots.Add(slot);
            foreach (FleetRosterSlot slot in r.Slots) if (RosterSwap.IsSwapping(slot)) slots.Add(slot);
            var drawn = new Dictionary<FleetRosterSlot, List<KeyValuePair<string, string>>>();

            foreach (FleetRosterSlot slot in slots)
            {
                if (string.IsNullOrEmpty(slot.PrefabId) || slot.Count <= 0) continue;
                var candidates = new List<Hull>();
                foreach (Hull h in st.Hulls)
                    if (h.State == HullState.Parked
                        && string.Equals(h.RosterId, r.Id, StringComparison.Ordinal)
                        && (string.Equals(h.PrefabId, slot.PrefabId, StringComparison.Ordinal)
                            || (RosterSwap.IsSwapping(slot) && string.Equals(h.PrefabId, slot.SwapTo, StringComparison.Ordinal))))
                        candidates.Add(h);
                candidates.Sort((a, b) =>
                {
                    int ha = home != null && a.Where == home ? 0 : 1, hb = home != null && b.Where == home ? 0 : 1;
                    if (ha != hb) return ha.CompareTo(hb);
                    int oa = a.PrefabId == slot.PrefabId ? 1 : 0, ob = b.PrefabId == slot.PrefabId ? 1 : 0;
                    if (oa != ob) return oa.CompareTo(ob);
                    int c = string.CompareOrdinal(a.Where, b.Where);
                    return c != 0 ? c : a.Serial.CompareTo(b.Serial);
                });
                if (RosterSwap.IsSwapping(slot)) OwedLast(r, slot, candidates);
                List<KeyValuePair<string, string>> fromSlot;
                drawn[slot] = fromSlot = new List<KeyValuePair<string, string>>();

                int taken = 0;
                foreach (Hull h in candidates)
                {
                    if (taken >= slot.Count) break;
                    SpatialNode node;
                    if (!world.Graph.Nodes.TryGetValue(h.Where, out node)) continue;
                    if (!string.Equals(node.OwnerFactionTag, st.Tag, StringComparison.OrdinalIgnoreCase)) continue;
                    if (ShipPool.ConsumePrefab(node.ShipStock, node.ListedForSale, h.PrefabId, 1) < 1) continue;
                    AdjustHeld(node, h.PrefabId, -1);
                    // Leaves the parked bucket now, so a second draw in the same pass cannot pick it again;
                    // the next reconcile places it in the fleet.
                    h.State = HullState.Away;
                    h.Where = "";
                    fromSlot.Add(new KeyValuePair<string, string>(h.PrefabId, node.Id));
                    taken++;
                }
            }
            foreach (FleetRosterSlot slot in r.Slots)
            {
                List<KeyValuePair<string, string>> fromSlot;
                if (slot == null || !drawn.TryGetValue(slot, out fromSlot)) continue;
                foreach (KeyValuePair<string, string> ship in fromSlot) { squadron.Add(ship.Key); sources.Add(ship.Value); }
            }

            if (squadron.Count == 0) return squadron;
            originNodeId = home != null && sources.Contains(home) ? home : sources[0];
            return squadron;
        }

        /// <summary>For a slot being changed to another design: ships of the new design that the slots naming it
        /// outright still need for the roster's other squadrons move to the end of
        /// <paramref name="candidates"/>, so they are taken only when nothing else is left.</summary>
        private static void OwedLast(FleetRoster r, FleetRosterSlot swapping, List<Hull> candidates)
        {
            long owed = 0;
            foreach (FleetRosterSlot slot in r.Slots)
                if (slot != null && !RosterSwap.IsSwapping(slot) && string.Equals(slot.PrefabId, swapping.SwapTo, StringComparison.Ordinal))
                    owed += (long)Math.Max(0, slot.Count) * Math.Max(0, r.Squadrons - 1);
            if (owed <= 0) return;
            var last = new List<Hull>();
            for (int i = candidates.Count - 1; i >= 0 && last.Count < owed; i--)
            {
                if (!string.Equals(candidates[i].PrefabId, swapping.SwapTo, StringComparison.Ordinal)) continue;
                last.Add(candidates[i]);
                candidates.RemoveAt(i);
            }
            candidates.AddRange(last);
        }

        /// <summary>Puts a drawn squadron back: each hull into its source node's stock and back under
        /// its roster's reservation. For a fleet refused before it departed.</summary>
        public static void HandBack(WorldModel world, IList<string> squadron, IList<string> sources)
        {
            if (world == null || squadron == null || sources == null) return;
            for (int i = 0; i < squadron.Count && i < sources.Count; i++)
            {
                SpatialNode node;
                if (!world.Graph.Nodes.TryGetValue(sources[i], out node)) continue;
                ShipPool.Return(node, squadron[i], 1);
                AdjustHeld(node, squadron[i], +1);
            }
        }

        /// <summary>Makes <paramref name="r"/>'s parked hulls drawable from ordinary stock for one
        /// marshal: their share of each node's <see cref="SpatialNode.RosterHeld"/> is lifted and returned,
        /// keyed by node then design. Hand the result to <see cref="Settle"/> when the marshal is done,
        /// whatever it decided.</summary>
        public static Dictionary<string, Dictionary<string, int>> Release(FactionState st, WorldModel world, FleetRoster r)
        {
            var released = new Dictionary<string, Dictionary<string, int>>(StringComparer.Ordinal);
            if (st == null || world == null || r == null) return released;
            foreach (Hull h in st.Hulls)
            {
                if (h.State != HullState.Parked || !string.Equals(h.RosterId, r.Id, StringComparison.Ordinal)) continue;
                SpatialNode node;
                if (h.Where == null || !world.Graph.Nodes.TryGetValue(h.Where, out node)) continue;
                int held;
                node.RosterHeld.TryGetValue(h.PrefabId, out held);
                if (held <= 0) continue;
                AdjustHeld(node, h.PrefabId, -1);
                Dictionary<string, int> byPrefab;
                if (!released.TryGetValue(node.Id, out byPrefab))
                    released[node.Id] = byPrefab = new Dictionary<string, int>(StringComparer.Ordinal);
                int n;
                byPrefab.TryGetValue(h.PrefabId, out n);
                byPrefab[h.PrefabId] = n + 1;
            }
            return released;
        }

        /// <summary>Ends a <see cref="Release"/>. <paramref name="drawn"/> counts, by node then design,
        /// the hulls the marshal actually sent. The roster's hulls are taken first: that many of its
        /// parked hulls leave the parked bucket (as a <see cref="Draw"/> does) and the rest go back under
        /// its reservation. Returns the number of roster hulls sent per node. With
        /// <paramref name="consume"/>, the hulls charged to this roster are taken off
        /// <paramref name="drawn"/>, so several rosters released for one marshal settle in turn against
        /// the same count without two of them claiming one hull.</summary>
        public static Dictionary<string, int> Settle(FactionState st, WorldModel world, FleetRoster r,
            Dictionary<string, Dictionary<string, int>> released, Dictionary<string, Dictionary<string, int>> drawn,
            bool consume = false)
        {
            var sent = new Dictionary<string, int>(StringComparer.Ordinal);
            if (st == null || world == null || r == null || released == null) return sent;
            foreach (KeyValuePair<string, Dictionary<string, int>> at in released)
            {
                SpatialNode node;
                if (!world.Graph.Nodes.TryGetValue(at.Key, out node)) continue;
                Dictionary<string, int> drawnHere = null;
                if (drawn != null) drawn.TryGetValue(at.Key, out drawnHere);
                foreach (KeyValuePair<string, int> kv in at.Value)
                {
                    int took = 0;
                    if (drawnHere != null) drawnHere.TryGetValue(kv.Key, out took);
                    int fromRoster = Math.Min(kv.Value, Math.Max(0, took));
                    if (consume && fromRoster > 0) drawnHere[kv.Key] = took - fromRoster;
                    if (kv.Value - fromRoster > 0) AdjustHeld(node, kv.Key, kv.Value - fromRoster);
                    if (fromRoster <= 0) continue;
                    int marked = 0;
                    foreach (Hull h in st.Hulls)
                    {
                        if (marked >= fromRoster) break;
                        if (h.State != HullState.Parked || h.Where != node.Id || h.PrefabId != kv.Key
                            || !string.Equals(h.RosterId, r.Id, StringComparison.Ordinal)) continue;
                        h.State = HullState.Away;
                        h.Where = "";
                        marked++;
                    }
                    int prior;
                    sent.TryGetValue(node.Id, out prior);
                    sent[node.Id] = prior + marked;
                }
            }
            return sent;
        }

        internal static void AdjustHeld(SpatialNode node, string prefabId, int delta)
        {
            int n;
            node.RosterHeld.TryGetValue(prefabId, out n);
            n += delta;
            if (n > 0) node.RosterHeld[prefabId] = n;
            else node.RosterHeld.Remove(prefabId);
        }

        /// <summary>Flies every roster's parked hulls that sit away from home back to it, one flight per
        /// design and node. A home the faction no longer owns musters nothing. A ship waiting at a yard to be
        /// refitted to the roster's new design stays there (<see cref="RosterSwap.HeldForYard"/>). Writes
        /// <c>ROSTER_MUSTER</c> per flight.</summary>
        public static void Muster(FactionState st, WorldModel world, FactionTuning tuning, List<string> log)
        {
            List<FleetRoster> rosters = FleetPlanner.ActiveRosters(st, tuning);
            if (rosters == null) return;
            foreach (FleetRoster r in rosters)
            {
                string home = HomeOf(r);
                SpatialNode homeNode;
                if (home == null || !world.Graph.Nodes.TryGetValue(home, out homeNode)
                    || !string.Equals(homeNode.OwnerFactionTag, st.Tag, StringComparison.OrdinalIgnoreCase))
                    continue;

                HashSet<Hull> held = RosterSwap.AnySwap(r) ? RosterSwap.HeldForYard(st, world, tuning, r) : null;
                var groups = new SortedDictionary<string, int>(StringComparer.Ordinal);
                foreach (Hull h in st.Hulls)
                    if (h.State == HullState.Parked && h.Where != home && (held == null || !held.Contains(h))
                        && string.Equals(h.RosterId, r.Id, StringComparison.Ordinal))
                    {
                        string key = h.Where + "\u0001" + h.PrefabId;
                        int n;
                        groups.TryGetValue(key, out n);
                        groups[key] = n + 1;
                    }

                foreach (KeyValuePair<string, int> g in groups)
                {
                    string[] parts = g.Key.Split('\u0001');
                    SpatialNode from;
                    if (!world.Graph.Nodes.TryGetValue(parts[0], out from)) continue;
                    int took = 0;
                    for (int i = 0; i < g.Value; i++)
                    {
                        if (ShipPool.ConsumePrefab(from.ShipStock, from.ListedForSale, parts[1], 1) < 1) break;
                        AdjustHeld(from, parts[1], -1);
                        took++;
                    }
                    if (took == 0) continue;
                    int marked = 0;
                    foreach (Hull h in st.Hulls)
                    {
                        if (marked >= took) break;
                        if (h.State != HullState.Parked || h.Where != from.Id || h.PrefabId != parts[1]
                            || (held != null && held.Contains(h))
                            || !string.Equals(h.RosterId, r.Id, StringComparison.Ordinal)) continue;
                        h.State = HullState.Away;
                        h.Where = "";
                        marked++;
                    }
                    string fleetLogId = FlyForRoster(st, world, tuning, from, homeNode, parts[1], took, MusterRole,
                        from.Id + ":muster:" + r.Id + ":" + parts[1], r.Id, log);
                    if (log != null)
                        log.Add(st.Tag + " ROSTER_MUSTER roster=" + r.Id + " prefab=" + parts[1]
                                + " count=" + took.ToString(CultureInfo.InvariantCulture)
                                + " from=" + from.Id + " to=" + home + " fleet=" + fleetLogId);
                }
            }
        }

        /// <summary>Flies <paramref name="count"/> whole hulls, already taken out of stock, between two of the
        /// faction's nodes as a flight of roster <paramref name="rosterId"/>. Returns the fleet's log id.</summary>
        internal static string FlyForRoster(FactionState st, WorldModel world, FactionTuning tuning, SpatialNode from,
            SpatialNode to, string prefabId, int count, string role, string idSalt, string rosterId, List<string> log)
        {
            PendingFleetAction fleet = HullRelocation.Fly(st, world, tuning, from, to, prefabId, count, 1.0, role, idSalt, log);
            int last = st.PendingFleets.Count - 1;
            if (last >= 0 && st.PendingFleets[last].FleetId == fleet.FleetId)
            {
                PendingFleetAction tagged = st.PendingFleets[last];
                tagged.RosterId = rosterId;
                st.PendingFleets[last] = tagged;
            }
            return fleet.LogId;
        }
    }
}
