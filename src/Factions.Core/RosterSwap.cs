using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Factions.Core
{
    /// <summary>One component of a swap's price.</summary>
    public sealed class RosterSwapLine
    {
        public string Key;
        public long PerShip;
        /// <summary><see cref="PerShip"/> times the ships to convert.</summary>
        public long Total;
        /// <summary>Units the faction holds across its stations that no build has reserved.</summary>
        public long Held;
    }

    /// <summary>What replacing a roster's design would cost and what would keep it from starting.</summary>
    public sealed class RosterSwapQuote
    {
        public bool Ok;
        /// <summary>Why the swap would be refused; null when <see cref="Ok"/>.</summary>
        public string Refusal;
        public string RosterId;
        public string From;
        /// <summary>The design that will be fitted: the latest version of the one asked for.</summary>
        public string To;
        /// <summary>The swap already running on this slot, or null.</summary>
        public string CurrentTo;
        public int CurrentCap;
        /// <summary>Ships still of the old design, those in the yard included.</summary>
        public int Ships;
        /// <summary>Of those, parked or in the yard for the running swap; and of these, at a yard that can do
        /// the work.</summary>
        public int Parked, AtYard;
        public int Busy, Vacant;
        public double HoursPerShip;
        public readonly List<RosterSwapLine> Needed = new List<RosterSwapLine>();
        public readonly List<RosterSwapLine> Returned = new List<RosterSwapLine>();
        public bool OldHasRecipe;
        public string HoldCode = "", HoldText = "";
        /// <summary>The yard the first ship would go to; null when none qualifies.</summary>
        public SpatialNode Yard;
        /// <summary>True when the roster's station cannot do the work and ships are flown to one that can.</summary>
        public bool Ferried;
    }

    /// <summary>Where one running swap stands. <see cref="Converted"/>, <see cref="WaitingParts"/>,
    /// <see cref="Working"/>, <see cref="InTransit"/>, <see cref="Waiting"/>, <see cref="Busy"/> and
    /// <see cref="Vacant"/> add up to <see cref="Wanted"/>.</summary>
    public sealed class RosterSwapReading
    {
        public string From, To;
        public int Cap, Wanted, Converted, WaitingParts, Working, InTransit, Waiting, Busy, Vacant;
        /// <summary>Of <see cref="Waiting"/>, those parked at a yard that can do the work.</summary>
        public int WaitingAtYard;
        /// <summary>Why no further ship goes in; empty when ships are going in or the cap is full.</summary>
        public string HoldCode = "", HoldText = "";
        /// <summary>The component the ships in the yard lack most of; empty when nothing is lacking.</summary>
        public string ShortKey = "";
        public long ShortNeeded, ShortHeld;
        /// <summary>Whole minutes until the next ship is done, rounded up; -1 when none is being worked.</summary>
        public int NextDoneMinutes = -1;
    }

    /// <summary>Replaces one design in a player's roster with another by refitting the ships it has, a set
    /// number at a time (docs/roster-design-swap.md).
    ///
    /// <para>The slot keeps naming the old design and carries <see cref="FleetRosterSlot.SwapTo"/> until the
    /// last ship of it is gone. <see cref="Effective"/> is what auto-fill and the fleet plan read meanwhile:
    /// the old ships the roster still has, and the new design for the rest, so no ship is released and
    /// nothing but a vacancy is built. <see cref="Advance"/> moves the work on.</para></summary>
    public static class RosterSwap
    {
        /// <summary>The <see cref="PendingFleetAction.RelocationRole"/> of a flight to the yard that will
        /// refit the ships.</summary>
        public const string FerryRole = "Refit";

        public const string HoldPaused = "paused";
        public const string HoldNoSquadrons = "no_squadrons";
        public const string HoldDesignUnavailable = "design_unavailable";
        public const string HoldBanned = "banned";
        public const string HoldOverCeiling = "over_ceiling";
        public const string HoldNoRecipe = "no_recipe";
        public const string HoldNoShipyard = "no_shipyard";
        public const string HoldShipyardPaused = "shipyard_paused";
        public const string HoldCannotLeave = "cannot_leave_shipyard";
        public const string HoldUnreachable = "shipyard_unreachable";
        public const string HoldShipsBusy = "ships_busy";

        /// <summary>Why no ship goes in: the code a log line and the client read, and the sentence a player
        /// does.</summary>
        private sealed class Hold
        {
            public readonly string Code, Text;
            public Hold(string code, string text) { Code = code; Text = text; }
        }

        public static bool IsSwapping(FleetRosterSlot slot)
        {
            return slot != null && !string.IsNullOrEmpty(slot.SwapTo);
        }

        public static bool AnySwap(FleetRoster r)
        {
            if (r == null || r.Slots == null) return false;
            foreach (FleetRosterSlot s in r.Slots) if (IsSwapping(s)) return true;
            return false;
        }

        // ---- what the roster keeps ---------------------------------------------------------------

        /// <summary>How one swapping slot's wanted ships divide.</summary>
        private sealed class Share
        {
            public FleetRosterSlot Slot;
            public int Wanted;
            /// <summary>Ships of the old design the slot keeps.</summary>
            public int Keep;
            /// <summary>Ships of the new design standing in this slot's place.</summary>
            public int Converted;
            public int Vacant { get { return Math.Max(0, Wanted - Keep - Converted); } }
        }

        private static int Wanted(FleetRoster r, FleetRosterSlot slot)
        {
            return (int)Math.Min(int.MaxValue, (long)Math.Max(0, slot.Count) * Math.Max(0, r.Squadrons));
        }

        private static bool IsMember(Hull h, FleetRoster r, string prefabId)
        {
            return string.Equals(h.RosterId, r.Id, StringComparison.Ordinal)
                && string.Equals(h.PrefabId, prefabId, StringComparison.Ordinal);
        }

        private static int Members(FactionState st, FleetRoster r, string prefabId)
        {
            int n = 0;
            foreach (Hull h in st.Hulls) if (IsMember(h, r, prefabId)) n++;
            return n;
        }

        private static FleetRosterSlot PlainSlot(FleetRoster r, string prefabId)
        {
            foreach (FleetRosterSlot s in r.Slots)
                if (s != null && !IsSwapping(s) && string.Equals(s.PrefabId, prefabId, StringComparison.Ordinal)) return s;
            return null;
        }

        /// <summary>One share per swapping slot, in slot order. A ship of the new design beyond what the plain
        /// slots and the converted places hold (one a player placed by hand) takes the place of an old one.</summary>
        private static List<Share> Shares(FactionState st, FleetRoster r)
        {
            var shares = new List<Share>();
            var spare = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (FleetRosterSlot slot in r.Slots)
            {
                if (!IsSwapping(slot) || string.IsNullOrEmpty(slot.PrefabId)) continue;
                int wanted = Wanted(r, slot);
                shares.Add(new Share { Slot = slot, Wanted = wanted, Keep = Math.Min(Members(st, r, slot.PrefabId), wanted) });
                if (spare.ContainsKey(slot.SwapTo)) continue;
                FleetRosterSlot plain = PlainSlot(r, slot.SwapTo);
                spare[slot.SwapTo] = Math.Max(0, Members(st, r, slot.SwapTo) - (plain != null ? Wanted(r, plain) : 0));
            }
            foreach (Share s in shares)
            {
                int have = spare[s.Slot.SwapTo];
                s.Converted = Math.Min(have, s.Wanted - s.Keep);
                spare[s.Slot.SwapTo] = have - s.Converted;
            }
            foreach (Share s in shares)
            {
                int have = spare[s.Slot.SwapTo];
                int displaced = Math.Min(have, s.Keep);
                if (displaced <= 0) continue;
                s.Keep -= displaced;
                s.Converted += displaced;
                spare[s.Slot.SwapTo] = have - displaced;
            }
            return shares;
        }

        private static Share ShareOf(FactionState st, FleetRoster r, FleetRosterSlot slot)
        {
            foreach (Share s in Shares(st, r)) if (s.Slot == slot) return s;
            return new Share { Slot = slot, Wanted = Wanted(r, slot), Keep = Math.Min(Members(st, r, slot.PrefabId), Wanted(r, slot)) };
        }

        /// <summary>Ships of the new design standing in <paramref name="slot"/>'s place.</summary>
        public static int Converted(FactionState st, FleetRoster r, FleetRosterSlot slot)
        {
            return IsSwapping(slot) ? ShareOf(st, r, slot).Converted : 0;
        }

        /// <summary>The ships <paramref name="slot"/> has, of the roster's <paramref name="members"/> by design: a slot
        /// naming the design another one is being changed to does not count that slot's converted ships.</summary>
        public static int Have(FactionState st, FleetRoster r, FleetRosterSlot slot, IDictionary<string, int> members)
        {
            int n = 0;
            if (slot == null || string.IsNullOrEmpty(slot.PrefabId) || members == null) return 0;
            members.TryGetValue(slot.PrefabId, out n);
            if (IsSwapping(slot) || n == 0 || !AnySwap(r)) return n;
            foreach (Share s in Shares(st, r))
                if (string.Equals(s.Slot.SwapTo, slot.PrefabId, StringComparison.Ordinal)) n -= s.Converted;
            return Math.Max(0, n);
        }

        /// <summary><paramref name="rosters"/> as auto-fill and the fleet plan should read them: a roster with a
        /// swap is replaced by a copy whose counts are totals over its squadrons, the swapping slot split into
        /// the old ships it still has and the new design for the rest. The list itself is returned when no
        /// roster has one. With a <paramref name="catalogue"/> (the plan, whose lines count every version of a
        /// design together), a swap between versions of one design counts whole under the new one.</summary>
        public static IList<FleetRoster> Effective(FactionState st, IList<FleetRoster> rosters, IPrefabCatalogue catalogue = null)
        {
            if (st == null || rosters == null) return rosters;
            List<FleetRoster> result = null;
            for (int i = 0; i < rosters.Count; i++)
            {
                FleetRoster r = rosters[i];
                if (!AnySwap(r) || r.Squadrons <= 0 || RosterDuty.HoldsNoHulls(r.Duty)) continue;
                if (result == null) result = new List<FleetRoster>(rosters);
                var copy = new FleetRoster
                {
                    Id = r.Id, Name = r.Name, Duty = r.Duty, Squadrons = 1, HomeNodeId = r.HomeNodeId,
                    TargetNodeId = r.TargetNodeId, Priority = r.Priority, Slots = new List<FleetRosterSlot>(),
                };
                List<Share> shares = Shares(st, r);
                foreach (FleetRosterSlot slot in r.Slots)
                {
                    if (slot == null) continue;
                    Share share = null;
                    foreach (Share s in shares) if (s.Slot == slot) share = s;
                    if (share == null)
                    {
                        copy.Slots.Add(new FleetRosterSlot { PrefabId = slot.PrefabId, Count = Wanted(r, slot), Concurrent = slot.Concurrent });
                        continue;
                    }
                    int keep = catalogue != null && PrefabVersions.SameFamily(catalogue, slot.PrefabId, slot.SwapTo) ? 0 : share.Keep;
                    if (keep > 0)
                        copy.Slots.Add(new FleetRosterSlot { PrefabId = slot.PrefabId, Count = keep, Concurrent = slot.Concurrent });
                    if (share.Wanted > keep)
                        copy.Slots.Add(new FleetRosterSlot { PrefabId = slot.SwapTo, Count = share.Wanted - keep, Concurrent = slot.Concurrent });
                }
                result[i] = copy;
            }
            return result ?? rosters;
        }

        // ---- which yards can do the work ---------------------------------------------------------

        private static string NameOf(SpatialNode node)
        {
            return string.IsNullOrEmpty(node.DisplayName) ? node.Id : node.DisplayName;
        }

        private static string NamesOf(List<SpatialNode> nodes)
        {
            var sb = new StringBuilder();
            int shown = Math.Min(3, nodes.Count);
            for (int i = 0; i < shown; i++)
            {
                if (i > 0) sb.Append(i == nodes.Count - 1 ? " and " : ", ");
                sb.Append(NameOf(nodes[i]));
            }
            if (nodes.Count > shown) sb.Append(" and ").Append((nodes.Count - shown).ToString(CultureInfo.InvariantCulture)).Append(" more");
            return sb.ToString();
        }

        /// <summary>Why <paramref name="to"/> may not be fitted to any ship of <paramref name="factionTag"/>'s: the
        /// checks a build of it passes. Null when it may.</summary>
        private static Hold DesignHold(WorldModel world, string factionTag, string to)
        {
            var owned = world.PrefabCatalogue as IOwnedPrefabCatalogue;
            if (!ShipyardManager.FitsAnyPlayerRole(world.PrefabCatalogue, to)
                || (owned != null && !PrefabVersions.VisibleTo(owned.OwnerFactionTag(to), factionTag)))
                return new Hold(HoldDesignUnavailable, "Your yards can no longer build " + to + ".");
            if (world.IsPrefabBanned(to)) return new Hold(HoldBanned, to + " is banned on this server.");
            if (world.IsPrefabOverCeiling(to))
                return new Hold(HoldOverCeiling, to + " is over this server's performance limit.");
            return ShipyardManager.HasBuildRecipe(world.Recipes, to)
                ? null : new Hold(HoldNoRecipe, "There is no build recipe for " + to + ".");
        }

        /// <summary>The node <paramref name="r"/>'s ships belong at, when the faction owns it.</summary>
        private static SpatialNode Home(FactionState st, WorldModel world, FleetRoster r)
        {
            string id = RosterDispatch.HomeOf(r);
            SpatialNode node;
            if (id == null || !world.Graph.Nodes.TryGetValue(id, out node)) return null;
            return string.Equals(node.OwnerFactionTag, st.Tag, StringComparison.OrdinalIgnoreCase) ? node : null;
        }

        /// <summary>The faction's yards, in id order, that can refit a ship to <paramref name="to"/> and send it to
        /// <paramref name="home"/>. With none, <paramref name="hold"/> says what the nearest miss lacked.</summary>
        private static List<SpatialNode> Yards(FactionState st, WorldModel world, FactionTuning tuning, string to,
                                               SpatialNode home, out Hold hold)
        {
            List<SpatialNode> yards = new List<SpatialNode>(), paused = new List<SpatialNode>(),
                              stuck = new List<SpatialNode>(), far = new List<SpatialNode>();
            foreach (SpatialNode node in world.Graph.OwnedBy(st.Tag))
            {
                if (!RepairTransfer.HasYard(node)) continue;
                List<SpatialNode> into =
                    node.ShipyardPaused ? paused
                    : !ShipyardManager.CanFlyFromYard(world, tuning, node, to) ? stuck
                    : home != null && home != node && !CanFly(world, tuning, node, home, to) ? far
                    : yards;
                into.Add(node);
            }
            foreach (List<SpatialNode> l in new[] { yards, paused, stuck, far })
                l.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
            hold = yards.Count > 0 ? null
                 : far.Count > 0 ? new Hold(HoldUnreachable, to + " cannot fly from " + NamesOf(far) + " to " + NameOf(home) + ".")
                 : stuck.Count > 0 ? new Hold(HoldCannotLeave, to + " cannot fly out of " + NamesOf(stuck) + ".")
                 : paused.Count > 0 ? new Hold(HoldShipyardPaused, paused.Count == 1
                     ? "The shipyard at " + NamesOf(paused) + " is paused."
                     : "The shipyards at " + NamesOf(paused) + " are paused.")
                 : new Hold(HoldNoShipyard, "None of your stations has a shipyard.");
            return yards;
        }

        private static bool CanFly(WorldModel world, FactionTuning tuning, SpatialNode from, SpatialNode to, string prefabId)
        {
            return ShipPool.IsRouteFeasible(world.PrefabCatalogue, prefabId,
                ShipPool.RouteEnvironment.From(world.Planets, from.Position, to.Position, tuning.MinDryTwr));
        }

        // ---- the work ----------------------------------------------------------------------------

        private static bool Covers(DamagedHull dh, FleetRoster r, FleetRosterSlot slot)
        {
            return dh != null && dh.IsRefit && string.Equals(dh.RosterId, r.Id, StringComparison.Ordinal)
                && string.Equals(dh.PrefabId, slot.PrefabId, StringComparison.Ordinal)
                && string.Equals(dh.RefitTo, slot.SwapTo, StringComparison.Ordinal);
        }

        /// <summary>Ships of <paramref name="slot"/> in a yard for its swap.</summary>
        public static int InYard(FactionState st, WorldModel world, FleetRoster r, FleetRosterSlot slot)
        {
            int n = 0;
            foreach (SpatialNode node in world.Graph.OwnedBy(st.Tag))
                foreach (DamagedHull dh in node.DamagedHulls) if (Covers(dh, r, slot)) n++;
            return n;
        }

        private static int InTransit(FactionState st, FleetRoster r, FleetRosterSlot slot)
        {
            int n = 0;
            foreach (PendingFleetAction f in st.PendingFleets)
                if (string.Equals(f.RelocationRole, FerryRole, StringComparison.Ordinal) && !f.Resolved && !f.Intercepted
                    && string.Equals(f.RosterId, r.Id, StringComparison.Ordinal)
                    && string.Equals(f.ShipPrefabId, slot.PrefabId, StringComparison.Ordinal))
                    n += Math.Max(0, f.ConvoySize);
            return n;
        }

        /// <summary>The roster's parked ships of the old design standing at one of <paramref name="yards"/>, in the
        /// order they are taken: those away from <paramref name="home"/> first.</summary>
        private static List<Hull> AtYards(FactionState st, FleetRoster r, FleetRosterSlot slot, List<SpatialNode> yards,
                                          SpatialNode home)
        {
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (SpatialNode y in yards) ids.Add(y.Id);
            var hulls = new List<Hull>();
            if (ids.Count == 0) return hulls;
            foreach (Hull h in st.Hulls)
                if (h.State == HullState.Parked && h.Where != null && ids.Contains(h.Where) && IsMember(h, r, slot.PrefabId))
                    hulls.Add(h);
            hulls.Sort((a, b) =>
            {
                int ha = home != null && a.Where == home.Id ? 1 : 0, hb = home != null && b.Where == home.Id ? 1 : 0;
                if (ha != hb) return ha.CompareTo(hb);
                int c = string.CompareOrdinal(a.Where, b.Where);
                return c != 0 ? c : a.Serial.CompareTo(b.Serial);
            });
            return hulls;
        }

        /// <summary>The roster's ships of an old design that stand at a yard and go in next, up to what each
        /// swap's cap has room for. <see cref="RosterDispatch.Muster"/> leaves them where they are.</summary>
        public static HashSet<Hull> HeldForYard(FactionState st, WorldModel world, FactionTuning tuning, FleetRoster r)
        {
            var held = new HashSet<Hull>();
            if (!AnySwap(r) || r.Squadrons <= 0) return held;
            SpatialNode home = Home(st, world, r);
            foreach (FleetRosterSlot slot in r.Slots)
            {
                if (!IsSwapping(slot) || slot.SwapCap <= 0 || DesignHold(world, st.Tag, slot.SwapTo) != null) continue;
                int open = slot.SwapCap - InYard(st, world, r, slot) - InTransit(st, r, slot);
                if (open <= 0) continue;
                Hold hold;
                foreach (Hull h in AtYards(st, r, slot, Yards(st, world, tuning, slot.SwapTo, home, out hold), home))
                {
                    if (open-- <= 0) break;
                    held.Add(h);
                }
            }
            return held;
        }

        /// <summary>One pass over every swap of <paramref name="st"/>'s rosters: ships whose swap has ended leave the
        /// yard as they went in, a swap with no old ship left is closed, and the others take ships into the yard
        /// or fly them to one, up to the cap. Runs on the shipyard pass, after <see cref="HullRegistry.Refresh"/>
        /// and before <see cref="HullDamage.ServiceRepairs"/>. Answers how many ships went in.</summary>
        public static int Advance(FactionState st, WorldModel world, FactionTuning tuning, List<string> log)
        {
            if (st == null || world == null || tuning == null || !st.IsPlayerFaction) return 0;
            ReturnOrphans(st, world, log);
            int taken = 0;
            foreach (FleetRoster r in st.Rosters)
            {
                if (!AnySwap(r) || r.Squadrons <= 0 || RosterDuty.HoldsNoHulls(r.Duty)) continue;
                foreach (FleetRosterSlot slot in new List<FleetRosterSlot>(r.Slots))
                {
                    if (!IsSwapping(slot) || slot.Count <= 0) continue;
                    if (Members(st, r, slot.PrefabId) == 0) { Complete(st, r, slot, log); continue; }
                    if (slot.SwapCap > 0 && DesignHold(world, st.Tag, slot.SwapTo) == null)
                        taken += Work(st, world, tuning, r, slot, log);
                    LogHold(st, r, slot, Read(st, world, tuning, r, slot).HoldCode, log);
                }
            }
            return taken;
        }

        private static int Work(FactionState st, WorldModel world, FactionTuning tuning, FleetRoster r, FleetRosterSlot slot,
                                List<string> log)
        {
            int open = slot.SwapCap - InYard(st, world, r, slot) - InTransit(st, r, slot);
            if (open <= 0) return 0;
            SpatialNode home = Home(st, world, r);
            Hold hold;
            List<SpatialNode> yards = Yards(st, world, tuning, slot.SwapTo, home, out hold);
            if (yards.Count == 0) return 0;

            bool hasRecipe;
            Dictionary<string, long> bill = HullRefit.NetBill(world.Recipes, slot.PrefabId, slot.SwapTo, out hasRecipe);
            if (!hasRecipe) return 0;
            double share = HullRefit.Share(world.Recipes, slot.SwapTo, bill);
            int taken = 0;
            foreach (Hull h in AtYards(st, r, slot, yards, home))
            {
                if (open <= 0) break;
                SpatialNode yard = world.Graph.Nodes[h.Where];
                if (ShipPool.ConsumePrefab(yard.ShipStock, yard.ListedForSale, h.PrefabId, 1) < 1) continue;
                if (yard.ShipStock[h.PrefabId] <= 0) yard.ShipStock.Remove(h.PrefabId);
                RosterDispatch.AdjustHeld(yard, h.PrefabId, -1);
                h.State = HullState.Repair;
                var dh = new DamagedHull
                {
                    PrefabId = h.PrefabId, Integrity = 1.0, QueuedUtc = world.UtcNow, RefitTo = slot.SwapTo,
                    RefitShare = share, RosterId = r.Id, HullSerial = h.Serial,
                };
                foreach (KeyValuePair<string, long> kv in bill) if (kv.Value > 0) dh.Bill[kv.Key] = kv.Value;
                yard.DamagedHulls.Add(dh);
                open--;
                taken++;
                if (log != null)
                    log.Add(st.Tag + " REFIT_QUEUED prefab=" + dh.PrefabId + " to=" + dh.RefitTo + " node=" + yard.Id
                            + " bill_units=" + dh.BillUnits().ToString(CultureInfo.InvariantCulture)
                            + " hours=" + HullDamage.WorkTime(dh).TotalHours.ToString("0.0", CultureInfo.InvariantCulture)
                            + " roster=" + r.Id + " hull=" + h.Id);
            }
            // With a yard at home the muster brings every other ship there.
            if (open > 0 && (home == null || !yards.Contains(home))) Ferry(st, world, tuning, r, slot, yards, open, log);
            return taken;
        }

        /// <summary>Flies up to <paramref name="open"/> parked ships of the old design, from nodes whose yard cannot
        /// do the work, to the nearest that can.</summary>
        private static void Ferry(FactionState st, WorldModel world, FactionTuning tuning, FleetRoster r, FleetRosterSlot slot,
                                  List<SpatialNode> yards, int open, List<string> log)
        {
            var byNode = new SortedDictionary<string, List<Hull>>(StringComparer.Ordinal);
            foreach (Hull h in st.Hulls)
            {
                if (h.State != HullState.Parked || h.Where == null || !IsMember(h, r, slot.PrefabId)) continue;
                List<Hull> here;
                if (!byNode.TryGetValue(h.Where, out here)) byNode[h.Where] = here = new List<Hull>();
                here.Add(h);
            }
            foreach (KeyValuePair<string, List<Hull>> at in byNode)
            {
                if (open <= 0) return;
                SpatialNode from;
                if (!world.Graph.Nodes.TryGetValue(at.Key, out from) || yards.Contains(from)
                    || !string.Equals(from.OwnerFactionTag, st.Tag, StringComparison.OrdinalIgnoreCase)) continue;
                SpatialNode yard = RepairTransfer.NearestYard(world, tuning, from, slot.PrefabId, yards);
                if (yard == null) continue;
                at.Value.Sort((a, b) => a.Serial.CompareTo(b.Serial));
                int took = 0;
                foreach (Hull h in at.Value)
                {
                    if (took >= open) break;
                    if (ShipPool.ConsumePrefab(from.ShipStock, from.ListedForSale, h.PrefabId, 1) < 1) break;
                    RosterDispatch.AdjustHeld(from, h.PrefabId, -1);
                    h.State = HullState.Away;
                    h.Where = "";
                    took++;
                }
                if (took == 0) continue;
                open -= took;
                string fleetLogId = RosterDispatch.FlyForRoster(st, world, tuning, from, yard, slot.PrefabId, took,
                    FerryRole, from.Id + ":refit:" + r.Id + ":" + slot.PrefabId, r.Id, log);
                if (log != null)
                    log.Add(st.Tag + " ROSTER_SWAP_FERRY roster=" + r.Id + " prefab=" + slot.PrefabId + " to_design=" + slot.SwapTo
                            + " count=" + took.ToString(CultureInfo.InvariantCulture)
                            + " from=" + from.Id + " to=" + yard.Id + " fleet=" + fleetLogId);
            }
        }

        private static void LogHold(FactionState st, FleetRoster r, FleetRosterSlot slot, string code, List<string> log)
        {
            if (code == HoldPaused || code == HoldShipsBusy || code == HoldNoSquadrons) code = "";
            if (string.Equals(code, slot.SwapHoldLogged ?? "", StringComparison.Ordinal)) return;
            slot.SwapHoldLogged = code;
            if (log != null)
                log.Add(st.Tag + " ROSTER_SWAP_HELD roster=" + r.Id + " from=" + slot.PrefabId + " to=" + slot.SwapTo
                        + " reason=" + (code.Length > 0 ? code : "none"));
        }

        /// <summary>Takes every ship out of the yards whose swap no longer covers it: the swap was cancelled or
        /// retargeted, the roster is gone, or the ship left the roster.</summary>
        public static void ReturnOrphans(FactionState st, WorldModel world, IList<string> log)
        {
            if (st == null || world == null) return;
            foreach (SpatialNode node in world.Graph.OwnedBy(st.Tag))
                for (int i = node.DamagedHulls.Count - 1; i >= 0; i--)
                {
                    DamagedHull dh = node.DamagedHulls[i];
                    if (dh == null || !dh.IsRefit || string.IsNullOrEmpty(dh.RosterId)) continue;
                    FleetRoster r = RosterCommands.FindRoster(st, dh.RosterId);
                    bool covered = false;
                    if (r != null && r.Slots != null)
                        foreach (FleetRosterSlot slot in r.Slots) if (IsSwapping(slot) && Covers(dh, r, slot)) covered = true;
                    Hull hull = BySerial(st, dh.HullSerial);
                    if (covered && hull != null && string.Equals(hull.RosterId, dh.RosterId, StringComparison.Ordinal)) continue;
                    ReturnFromYard(st, world, node, dh, hull, log);
                }
        }

        private static Hull BySerial(FactionState st, long serial)
        {
            if (serial <= 0) return null;
            foreach (Hull h in st.Hulls) if (h.Serial == serial) return h;
            return null;
        }

        /// <summary>The ship leaves the yard as the design it went in as, and every part collected for it goes
        /// back into the node's inventory.</summary>
        private static void ReturnFromYard(FactionState st, WorldModel world, SpatialNode node, DamagedHull dh, Hull hull,
                                           IList<string> log)
        {
            foreach (KeyValuePair<string, long> kv in dh.Collected)
                if (kv.Value > 0) world.AddNodeInventory(node.Id, kv.Key, kv.Value);
            node.DamagedHulls.Remove(dh);
            ShipPool.Return(node, dh.PrefabId, 1);
            Park(hull, node, dh.PrefabId);
            if (log != null)
                log.Add(st.Tag + " REFIT_CANCELLED prefab=" + dh.PrefabId + " to=" + dh.RefitTo + " node=" + node.Id
                        + " reason=swap_ended roster=" + dh.RosterId
                        + " hull=H" + dh.HullSerial.ToString(CultureInfo.InvariantCulture));
        }

        private static void Park(Hull hull, SpatialNode node, string prefabId)
        {
            if (hull == null) return;
            hull.PrefabId = prefabId;
            hull.State = HullState.Parked;
            hull.Where = node.Id;
            if (hull.RosterId != null) RosterDispatch.AdjustHeld(node, prefabId, +1);
        }

        /// <summary>Records on the registry that a finished refit made its ship the new design: same id, name and
        /// roster. Called by <see cref="HullDamage.ServiceRepairs"/> once the ship is back in stock.</summary>
        internal static void Finished(FactionState st, SpatialNode node, DamagedHull dh)
        {
            if (st != null) Park(BySerial(st, dh.HullSerial), node, dh.RefitTo);
        }

        private static void Complete(FactionState st, FleetRoster r, FleetRosterSlot slot, IList<string> log)
        {
            string from = slot.PrefabId, to = slot.SwapTo;
            int count = ShareOf(st, r, slot).Converted;
            FleetRosterSlot plain = PlainSlot(r, to);
            Clear(slot);
            if (plain != null)
            {
                plain.Count = (int)Math.Min(int.MaxValue, (long)plain.Count + slot.Count);
                r.Slots.Remove(slot);
            }
            else slot.PrefabId = to;
            if (log != null)
                log.Add(st.Tag + " ROSTER_SWAP_DONE roster=" + r.Id + " from=" + from + " to=" + to
                        + " count=" + count.ToString(CultureInfo.InvariantCulture));
        }

        private static void Clear(FleetRosterSlot slot)
        {
            slot.SwapTo = null;
            slot.SwapCap = 0;
            slot.SwapHoldLogged = null;
        }

        // ---- the player's changes ----------------------------------------------------------------

        /// <summary>What ending a swap left behind.</summary>
        public sealed class EndResult
        {
            /// <summary>Converted ships the roster keeps, in a slot of the new design.</summary>
            public int Kept;
            /// <summary>Converted ships that do not divide among the squadrons; auto-fill frees them.</summary>
            public int Freed;
            public int FromYard;
        }

        /// <summary>Ends the swap of <paramref name="slot"/>. Ships in the yard come out as the old design. With
        /// <paramref name="split"/> the converted ships get a slot of the new design, taken off this slot's
        /// count: per squadron, the whole number that divides. Without it the slot keeps its full count.</summary>
        public static EndResult End(FactionState st, WorldModel world, FleetRoster r, FleetRosterSlot slot, bool split,
                                    IList<string> log)
        {
            var result = new EndResult();
            if (!IsSwapping(slot)) return result;
            string to = slot.SwapTo;
            int converted = ShareOf(st, r, slot).Converted;
            result.FromYard = InYard(st, world, r, slot);
            FleetRosterSlot plain = PlainSlot(r, to);
            Clear(slot);
            ReturnOrphans(st, world, log);

            if (split && converted > 0 && r.Squadrons > 0)
            {
                int per = Math.Min(converted / r.Squadrons, slot.Count);
                result.Kept = per * r.Squadrons;
                result.Freed = converted - result.Kept;
                if (per > 0)
                {
                    if (plain != null) plain.Count = (int)Math.Min(int.MaxValue, (long)plain.Count + per);
                    else
                        r.Slots.Insert(r.Slots.IndexOf(slot) + 1,
                            new FleetRosterSlot { PrefabId = to, Count = per, Concurrent = slot.Concurrent });
                    slot.Count -= per;
                    if (slot.Count <= 0) r.Slots.Remove(slot);
                }
            }
            if (log != null)
                log.Add(st.Tag + " ROSTER_SWAP_CANCELLED roster=" + r.Id + " from=" + slot.PrefabId + " to=" + to
                        + " converted=" + converted.ToString(CultureInfo.InvariantCulture)
                        + " remaining=" + Members(st, r, slot.PrefabId).ToString(CultureInfo.InvariantCulture)
                        + " returned_from_yard=" + result.FromYard.ToString(CultureInfo.InvariantCulture)
                        + " freed=" + result.Freed.ToString(CultureInfo.InvariantCulture));
            return result;
        }

        /// <summary>Starts replacing <paramref name="from"/> with <paramref name="to"/>, or changes the target or the
        /// cap of the swap already running there. Returns the reply; <paramref name="ok"/> is false when
        /// refused, with nothing changed.</summary>
        public static string Start(FactionState st, WorldModel world, FactionTuning tuning, FleetRoster r, string from,
                                   string to, int cap, IList<string> log, out bool ok)
        {
            ok = false;
            FleetRosterSlot slot;
            string latest, error;
            if (!TryCheck(st, world, r, from, to, out slot, out latest, out error)) return error;
            if (cap < 1) return "cap= takes a whole number, 1 or more: how many ships to refit at once.";
            ok = true;
            if (string.Equals(slot.SwapTo, latest, StringComparison.Ordinal)) return SetCap(st, r, slot, cap, log);

            string old = slot.PrefabId, before = "";
            if (IsSwapping(slot))
            {
                string was = slot.SwapTo;
                before = "The change to " + was + " is ended: " + DescribeEnd(End(st, world, r, slot, true, log), old, was) + " ";
                if (!r.Slots.Contains(slot)) return before + "No " + old + " is left to replace.";
            }
            RosterSwapQuote quote = Quote(st, world, tuning, r, old, latest);
            slot.SwapTo = latest;
            slot.SwapCap = cap;
            if (log != null)
                log.Add(st.Tag + " ROSTER_SWAP_STARTED roster=" + r.Id + " from=" + old + " to=" + latest
                        + " cap=" + cap.ToString(CultureInfo.InvariantCulture)
                        + " ships=" + quote.Ships.ToString(CultureInfo.InvariantCulture)
                        + " vacant=" + quote.Vacant.ToString(CultureInfo.InvariantCulture)
                        + " bill_units=" + Units(quote.Needed).ToString(CultureInfo.InvariantCulture)
                        + " return_units=" + Units(quote.Returned).ToString(CultureInfo.InvariantCulture));
            if (quote.Ships == 0)
            {
                Complete(st, r, slot, log);
                return before + "Roster " + r.Id + " has no " + old + " to refit; its slot now names " + latest + ".";
            }
            return before + "Roster " + r.Id + " replaces " + old + " with " + latest + ": " + quote.Ships + " ship(s), up to "
                   + cap + " at a time." + (quote.HoldText.Length > 0 ? " Not yet: " + quote.HoldText : "");
        }

        /// <summary>Changes how many ships a running swap refits at once; 0 pauses it.</summary>
        public static string SetCap(FactionState st, FleetRoster r, FleetRosterSlot slot, int cap, IList<string> log)
        {
            slot.SwapCap = Math.Max(0, cap);
            if (log != null)
                log.Add(st.Tag + " ROSTER_SWAP_CAP roster=" + r.Id + " from=" + slot.PrefabId + " to=" + slot.SwapTo
                        + " cap=" + slot.SwapCap.ToString(CultureInfo.InvariantCulture));
            return slot.SwapCap == 0
                ? "Roster " + r.Id + " takes no more " + slot.PrefabId + " in to become " + slot.SwapTo + "; ships already in the yard finish."
                : "Roster " + r.Id + " refits up to " + slot.SwapCap + " " + slot.PrefabId + " to " + slot.SwapTo + " at a time.";
        }

        public static string DescribeEnd(EndResult end, string from, string to)
        {
            var sb = new StringBuilder();
            sb.Append(end.Kept.ToString(CultureInfo.InvariantCulture)).Append(" ship(s) stay ").Append(to);
            if (end.FromYard > 0)
                sb.Append(", ").Append(end.FromYard.ToString(CultureInfo.InvariantCulture))
                  .Append(" came out of the yard as ").Append(from).Append(" with the parts returned");
            if (end.Freed > 0)
                sb.Append(", ").Append(end.Freed.ToString(CultureInfo.InvariantCulture)).Append(' ').Append(to)
                  .Append(" do not divide among the squadrons and go to the free pool");
            return sb.Append('.').ToString();
        }

        /// <summary>The slot of <paramref name="r"/> naming <paramref name="prefabId"/>, case ignored, or null.</summary>
        public static FleetRosterSlot FindSlot(FleetRoster r, string prefabId)
        {
            if (r == null || r.Slots == null || string.IsNullOrEmpty(prefabId)) return null;
            foreach (FleetRosterSlot s in r.Slots)
                if (s != null && string.Equals(s.PrefabId, prefabId, StringComparison.OrdinalIgnoreCase)) return s;
            return null;
        }

        private static bool TryCheck(FactionState st, WorldModel world, FleetRoster r, string from, string to,
                                     out FleetRosterSlot slot, out string latest, out string error)
        {
            slot = null;
            latest = null;
            error = null;
            if (r == null) { error = "No such roster."; return false; }
            if (RosterDuty.HoldsNoHulls(r.Duty))
            {
                error = "Roster " + r.Id + " keeps its ships free for any work, so it has none of its own to refit.";
                return false;
            }
            foreach (FleetRosterSlot s in r.Slots)
                if (IsSwapping(s) && string.Equals(s.SwapTo, from, StringComparison.OrdinalIgnoreCase))
                {
                    error = s.SwapTo + " is what " + s.PrefabId + " is being replaced with; let that finish or cancel it first.";
                    return false;
                }
            slot = FindSlot(r, from);
            if (slot == null) { error = "Roster " + r.Id + " has no slot for '" + from + "'."; return false; }
            if (r.Squadrons <= 0 || slot.Count <= 0) { error = "Roster " + r.Id + " has no squadrons; set squadrons= first."; return false; }
            if (string.IsNullOrEmpty(to)) { error = "Name the design to replace " + slot.PrefabId + " with."; return false; }
            // The running swap answers whatever became of its design since: what holds it is not a refusal.
            if (string.Equals(slot.SwapTo, to, StringComparison.OrdinalIgnoreCase)) { latest = slot.SwapTo; return true; }
            latest = PrefabVersions.LatestFor(world.PrefabCatalogue, to, st.Tag);
            if (string.Equals(latest, slot.PrefabId, StringComparison.OrdinalIgnoreCase))
            {
                error = "The slot already names " + slot.PrefabId + ".";
                return false;
            }
            Hold hold = DesignHold(world, st.Tag, latest);
            if (hold != null)
            {
                error = hold.Code == HoldDesignUnavailable ? "'" + to + "' is not a design your yards can build." : hold.Text;
                return false;
            }
            FleetRosterSlot target = FindSlot(r, latest);
            if (IsSwapping(target))
            {
                error = latest + " is itself being replaced with " + target.SwapTo + " in this roster; let that finish or cancel it first.";
                return false;
            }
            return true;
        }

        // ---- what a player reads -----------------------------------------------------------------

        /// <summary>The price of replacing <paramref name="from"/> with <paramref name="to"/> in
        /// <paramref name="r"/>, and what would hold the first ship back. Changes nothing.</summary>
        public static RosterSwapQuote Quote(FactionState st, WorldModel world, FactionTuning tuning, FleetRoster r,
                                            string from, string to)
        {
            var q = new RosterSwapQuote { RosterId = r != null ? r.Id : null, From = from, To = to };
            FleetRosterSlot slot;
            string latest, error;
            if (!TryCheck(st, world, r, from, to, out slot, out latest, out error)) { q.Refusal = error; return q; }
            q.Ok = true;
            q.From = slot.PrefabId;
            q.To = latest;
            q.CurrentTo = slot.SwapTo;
            q.CurrentCap = slot.SwapCap;

            SpatialNode home = Home(st, world, r);
            Hold hold;
            List<SpatialNode> yards = Yards(st, world, tuning, latest, home, out hold);
            Hold design = DesignHold(world, st.Tag, latest);
            if (design != null) hold = design;

            foreach (Hull h in st.Hulls)
            {
                if (!IsMember(h, r, slot.PrefabId)) continue;
                q.Ships++;
                // A ship in the yard for another target comes out, parked, when this one is confirmed.
                SpatialNode at = h.State == HullState.Parked || InYardFor(world, h, r.Id) ? NodeAt(world, h.Where) : null;
                if (at == null) { q.Busy++; continue; }
                q.Parked++;
                if (yards.Contains(at)) q.AtYard++;
            }
            q.Vacant = Math.Max(0, Wanted(r, slot) - ShareOf(st, r, slot).Converted - q.Ships);

            bool has;
            Dictionary<string, long> bill = HullRefit.NetBill(world.Recipes, slot.PrefabId, latest, out has);
            Dictionary<string, long> back = has ? HullRefit.Surplus(world.Recipes, slot.PrefabId, latest) : new Dictionary<string, long>();
            q.OldHasRecipe = ShipyardManager.HasBuildRecipe(world.Recipes, slot.PrefabId);
            q.HoursPerShip = HullDamage.WorkTime(new DamagedHull
            {
                RefitTo = latest, RefitShare = HullRefit.Share(world.Recipes, latest, bill),
            }).TotalHours;
            Fill(q.Needed, bill, q.Ships, st, world);
            Fill(q.Returned, back, q.Ships, st, world);

            if (q.Ships == 0) return q;
            if (hold == null) q.Yard = NextYard(st, world, tuning, r, slot, yards, home, out hold);
            if (hold != null) { q.HoldCode = hold.Code; q.HoldText = hold.Text; }
            q.Ferried = q.Yard != null && home != null && !yards.Contains(home);
            return q;
        }

        private static SpatialNode NodeAt(WorldModel world, string id)
        {
            SpatialNode node;
            return id != null && world.Graph.Nodes.TryGetValue(id, out node) ? node : null;
        }

        private static bool InYardFor(WorldModel world, Hull h, string rosterId)
        {
            SpatialNode node = h.State == HullState.Repair ? NodeAt(world, h.Where) : null;
            if (node == null) return false;
            foreach (DamagedHull dh in node.DamagedHulls)
                if (dh != null && dh.HullSerial == h.Serial && string.Equals(dh.RosterId, rosterId, StringComparison.Ordinal)) return true;
            return false;
        }

        /// <summary>The yard the next parked ship goes to. Null, with the reason in <paramref name="hold"/>, when no
        /// ship is parked or none that is can get to a yard.</summary>
        private static SpatialNode NextYard(FactionState st, WorldModel world, FactionTuning tuning, FleetRoster r,
                                            FleetRosterSlot slot, List<SpatialNode> yards, SpatialNode home, out Hold hold)
        {
            hold = null;
            List<Hull> there = AtYards(st, r, slot, yards, home);
            if (there.Count > 0) return world.Graph.Nodes[there[0].Where];
            var tried = new List<SpatialNode>();
            foreach (Hull h in st.Hulls)
            {
                if (!IsMember(h, r, slot.PrefabId) || (h.State != HullState.Parked && !InYardFor(world, h, r.Id))) continue;
                SpatialNode from = NodeAt(world, h.Where);
                if (from == null || tried.Contains(from)) continue;
                // Parked away from a home that can do the work: only the muster, which flies home, moves it.
                SpatialNode yard = yards.Contains(from) ? from
                    : home != null && yards.Contains(home) ? (CanFly(world, tuning, from, home, slot.PrefabId) ? home : null)
                    : RepairTransfer.NearestYard(world, tuning, from, slot.PrefabId, yards);
                if (yard != null) return yard;
                tried.Add(from);
            }
            hold = tried.Count > 0
                ? new Hold(HoldUnreachable, slot.PrefabId + " cannot fly from " + NamesOf(tried) + " to " + NamesOf(yards) + ".")
                : new Hold(HoldShipsBusy, "The remaining ships are flying or in repair.");
            return null;
        }

        private static void Fill(List<RosterSwapLine> lines, Dictionary<string, long> items, int ships, FactionState st, WorldModel world)
        {
            foreach (KeyValuePair<string, long> kv in items)
                if (kv.Value > 0)
                    lines.Add(new RosterSwapLine { Key = kv.Key, PerShip = kv.Value, Total = kv.Value * ships, Held = Held(st, world, kv.Key) });
            lines.Sort((a, b) =>
            {
                int c = b.PerShip.CompareTo(a.PerShip);
                return c != 0 ? c : string.CompareOrdinal(a.Key, b.Key);
            });
        }

        private static long Units(List<RosterSwapLine> lines)
        {
            long n = 0;
            foreach (RosterSwapLine l in lines) n += l.Total;
            return n;
        }

        private static long Held(FactionState st, WorldModel world, string key)
        {
            long held = 0;
            foreach (SpatialNode node in world.Graph.OwnedBy(st.Tag))
            {
                long have;
                if (!node.Inventory.TryGetValue(key, out have) || have <= 0) continue;
                held += Math.Max(0, have - node.BuildQueueReserved(key, world.UtcNow));
            }
            return held;
        }

        /// <summary>One reading per swapping slot of <paramref name="r"/>, in slot order.</summary>
        public static List<RosterSwapReading> Evaluate(FactionState st, WorldModel world, FactionTuning tuning, FleetRoster r)
        {
            var readings = new List<RosterSwapReading>();
            if (st == null || world == null || tuning == null || !AnySwap(r)) return readings;
            foreach (FleetRosterSlot slot in r.Slots)
                if (IsSwapping(slot)) readings.Add(Read(st, world, tuning, r, slot));
            return readings;
        }

        private static RosterSwapReading Read(FactionState st, WorldModel world, FactionTuning tuning, FleetRoster r, FleetRosterSlot slot)
        {
            Share share = ShareOf(st, r, slot);
            var x = new RosterSwapReading
            {
                From = slot.PrefabId, To = slot.SwapTo, Cap = slot.SwapCap, Wanted = share.Wanted,
                Converted = share.Converted, Vacant = share.Vacant,
            };

            var lacking = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (SpatialNode node in world.Graph.OwnedBy(st.Tag))
                foreach (DamagedHull dh in node.DamagedHulls)
                {
                    if (!Covers(dh, r, slot)) continue;
                    if (dh.PartsComplete)
                    {
                        x.Working++;
                        int minutes = (int)Math.Max(0, Math.Ceiling((HullDamage.DoneUtc(dh) - world.UtcNow).TotalMinutes));
                        if (x.NextDoneMinutes < 0 || minutes < x.NextDoneMinutes) x.NextDoneMinutes = minutes;
                        continue;
                    }
                    x.WaitingParts++;
                    foreach (KeyValuePair<string, long> kv in dh.Bill)
                    {
                        long have, so;
                        dh.Collected.TryGetValue(kv.Key, out have);
                        if (kv.Value <= have) continue;
                        lacking.TryGetValue(kv.Key, out so);
                        lacking[kv.Key] = so + kv.Value - have;
                    }
                }
            long worst = long.MinValue;
            foreach (KeyValuePair<string, long> kv in lacking)
            {
                long held = Held(st, world, kv.Key), gap = kv.Value - held;
                if (gap < worst || (gap == worst && string.CompareOrdinal(kv.Key, x.ShortKey) >= 0)) continue;
                worst = gap;
                x.ShortKey = kv.Key; x.ShortNeeded = kv.Value; x.ShortHeld = held;
            }

            int notParked = 0;
            foreach (Hull h in st.Hulls) if (h.State != HullState.Parked && IsMember(h, r, slot.PrefabId)) notParked++;
            x.InTransit = InTransit(st, r, slot);
            int outOfService = x.WaitingParts + x.Working + x.InTransit;
            int left = Math.Max(0, share.Keep - outOfService);
            x.Busy = Math.Min(left, Math.Max(0, notParked - outOfService));
            x.Waiting = left - x.Busy;

            SpatialNode home = Home(st, world, r);
            Hold hold, noYard;
            List<SpatialNode> yards = Yards(st, world, tuning, x.To, home, out noYard);
            x.WaitingAtYard = Math.Min(x.Waiting, AtYards(st, r, slot, yards, home).Count);

            if (r.Squadrons <= 0) hold = new Hold(HoldNoSquadrons, "The roster has no squadrons.");
            else if (left == 0) hold = null;
            else if (x.Cap <= 0) hold = new Hold(HoldPaused, "Paused.");
            else
            {
                hold = DesignHold(world, st.Tag, x.To) ?? noYard;
                if (hold == null && outOfService < x.Cap) NextYard(st, world, tuning, r, slot, yards, home, out hold);
            }
            if (hold != null) { x.HoldCode = hold.Code; x.HoldText = hold.Text; }
            return x;
        }

        /// <summary>A quote as chat shows it.</summary>
        public static string Describe(FleetRoster r, RosterSwapQuote q)
        {
            if (!q.Ok) return q.Refusal;
            CultureInfo inv = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            sb.Append(r.Id);
            if (!string.IsNullOrEmpty(r.Name)) sb.Append(" \"").Append(r.Name).Append('"');
            sb.Append(": replace ").Append(q.From).Append(" with ").Append(q.To).Append(", ")
              .Append(q.Ships.ToString(inv)).Append(" ship(s): ").Append(q.Parked.ToString(inv)).Append(" parked, ")
              .Append(q.Busy.ToString(inv)).Append(" flying or in repair.");
            if (q.Vacant > 0) sb.Append(' ').Append(q.Vacant.ToString(inv)).Append(" empty place(s) are built as ").Append(q.To).Append('.');
            if (!string.IsNullOrEmpty(q.CurrentTo) && !string.Equals(q.CurrentTo, q.To, StringComparison.Ordinal))
                sb.Append(" This ends the change to ").Append(q.CurrentTo).Append('.');
            sb.AppendLine();
            sb.Append("Each ship takes ").Append(List(q.Needed, false)).Append("; returns ").Append(List(q.Returned, false))
              .Append("; ").Append(q.HoursPerShip.ToString("0.0", inv)).Append(" h in the yard once the parts are in.");
            if (!q.OldHasRecipe) sb.Append(' ').Append(q.From).Append(" has no recipe, so nothing is credited for it.");
            sb.AppendLine();
            sb.Append("All of them take ").Append(List(q.Needed, true)).AppendLine(".");
            if (q.HoldText.Length > 0) sb.Append("Not yet: ").AppendLine(q.HoldText);
            else if (q.Yard != null)
                sb.Append(q.Ferried ? "Ships fly to the yard at " : "The yard is at ").Append(NameOf(q.Yard))
                  .AppendLine(q.Ferried ? " and come back converted." : ".");
            sb.Append("Nothing has changed. To start: roster swap ").Append(r.Id).Append(' ').Append(q.From).Append(' ')
              .Append(q.To).Append(" cap=<how many at a time> confirm");
            return sb.ToString();
        }

        private static string List(List<RosterSwapLine> lines, bool total)
        {
            if (lines.Count == 0) return "nothing";
            var sb = new StringBuilder();
            foreach (RosterSwapLine l in lines)
            {
                if (sb.Length > 0) sb.Append(", ");
                sb.Append((total ? l.Total : l.PerShip).ToString(CultureInfo.InvariantCulture)).Append(' ').Append(Item(l.Key));
                if (total) sb.Append(" (have ").Append(l.Held.ToString(CultureInfo.InvariantCulture)).Append(')');
            }
            return sb.ToString();
        }

        private static string Item(string key)
        {
            int colon = key == null ? -1 : key.IndexOf(':');
            return colon < 0 ? key : key.Substring(colon + 1);
        }

        /// <summary>A running swap as chat shows it.</summary>
        public static string Describe(RosterSwapReading x)
        {
            CultureInfo inv = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            sb.Append(x.From).Append(" -> ").Append(x.To).Append(": ").Append(x.Converted.ToString(inv)).Append('/')
              .Append(x.Wanted.ToString(inv)).Append(" done, ").Append(x.Working.ToString(inv)).Append(" in work, ")
              .Append(x.WaitingParts.ToString(inv)).Append(" waiting for parts, ").Append(x.InTransit.ToString(inv))
              .Append(" on the way to a yard, ").Append(x.Waiting.ToString(inv)).Append(" to go, ")
              .Append(x.Busy.ToString(inv)).Append(" flying or in repair, ").Append(x.Vacant.ToString(inv))
              .Append(" empty; up to ").Append(x.Cap.ToString(inv)).Append(" at a time.");
            if (x.ShortKey.Length > 0)
                sb.Append(" Short of ").Append(Item(x.ShortKey)).Append(": ").Append(x.ShortNeeded.ToString(inv))
                  .Append(" needed, ").Append(x.ShortHeld.ToString(inv)).Append(" held.");
            if (x.NextDoneMinutes >= 0) sb.Append(" Next one done in ").Append(x.NextDoneMinutes.ToString(inv)).Append(" min.");
            if (x.HoldText.Length > 0) sb.Append(' ').Append(x.HoldText);
            return sb.ToString();
        }
    }
}
