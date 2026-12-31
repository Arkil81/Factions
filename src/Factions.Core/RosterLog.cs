using System;
using System.Collections.Generic;
using System.Globalization;
using Newtonsoft.Json;

namespace Factions.Core
{
    /// <summary>What a trip was for. Byte values go on the wire and are persisted: append only.</summary>
    public enum TripWork : byte
    {
        Other = 0,
        Mining = 1,
        /// <summary>Fetching goods bought from another faction.</summary>
        Buying = 2,
        /// <summary>Taking goods to another faction for sale.</summary>
        Selling = 3,
        Hauling = 4,
        /// <summary>An empty ship sent to another station, a muster flight included.</summary>
        Moving = 5,
        Raid = 6,
        /// <summary>A raid on cargo ships in flight.</summary>
        Hunt = 7,
        Conquest = 8,
        Guard = 9,
        Patrol = 10,
        Reinforce = 11,
        Gift = 12,
    }

    /// <summary>How a trip ended. Byte values go on the wire and are persisted: append only.</summary>
    public enum TripResult : byte
    {
        Done = 0,
        /// <summary>It came home without what it was sent for; <see cref="RosterTrip.Reason"/> says why.</summary>
        Empty = 1,
        /// <summary>It was stopped before it did its work, and at least one ship came home.</summary>
        Stopped = 2,
        /// <summary>No ship came home.</summary>
        Lost = 3,
    }

    /// <summary>What trips took and brought: the part a trip under way and a history row share.</summary>
    public class TripFigures
    {
        /// <summary>Goods brought home, delivered or sold, by inventory key. Null when none.</summary>
        [JsonProperty("i", NullValueHandling = NullValueHandling.Ignore)]
        public Dictionary<string, long> Items;
        /// <summary>Credits: the base value of ore mined and of loot, the income of a sale. 0 for goods bought
        /// or hauled.</summary>
        [JsonProperty("v", DefaultValueHandling = DefaultValueHandling.Ignore)] public long Value;
        /// <summary>Credits paid: mining fees, and goods bought.</summary>
        [JsonProperty("c", DefaultValueHandling = DefaultValueHandling.Ignore)] public long Cost;
        /// <summary>Litres of gas and kilograms of reactor fuel burnt, from stock or bought.</summary>
        [JsonProperty("g", DefaultValueHandling = DefaultValueHandling.Ignore)] public long Gas;
        [JsonProperty("k", DefaultValueHandling = DefaultValueHandling.Ignore)] public long ReactorKg;
        /// <summary>Magazines loaded and not brought back.</summary>
        [JsonProperty("m", DefaultValueHandling = DefaultValueHandling.Ignore)] public long Rounds;
        /// <summary>Fights over a station, and those that did not let an attacker through (defending) or did
        /// (attacking).</summary>
        [JsonProperty("f", DefaultValueHandling = DefaultValueHandling.Ignore)] public int Fights;
        [JsonProperty("w", DefaultValueHandling = DefaultValueHandling.Ignore)] public int Won;

        public void AddItem(string key, long units)
        {
            if (string.IsNullOrEmpty(key) || units <= 0) return;
            if (Items == null) Items = new Dictionary<string, long>(StringComparer.Ordinal);
            long have;
            Items.TryGetValue(key, out have);
            Items[key] = have + units;
        }

        public void AddItems(IDictionary<string, long> items)
        {
            if (items == null) return;
            foreach (KeyValuePair<string, long> kv in items) AddItem(kv.Key, kv.Value);
        }

        protected void AddFigures(TripFigures other)
        {
            AddItems(other.Items);
            Value += other.Value;
            Cost += other.Cost;
            Gas += other.Gas;
            ReactorKg += other.ReactorKg;
            Rounds += other.Rounds;
            Fights += other.Fights;
            Won += other.Won;
        }
    }

    /// <summary>The running tally of one trip in flight, kept on <see cref="FactionState.Trips"/> under the
    /// fleet's <see cref="PendingFleetAction.LogId"/> until the fleet is removed.</summary>
    public sealed class TripTally : TripFigures
    {
        /// <summary>Ships landed, at home or anywhere the faction owns.</summary>
        [JsonProperty("l", DefaultValueHandling = DefaultValueHandling.Ignore)] public int Landed;
        /// <summary>Why it brought or did nothing: a code <see cref="RosterLogText.Reason"/> words.</summary>
        [JsonProperty("r", NullValueHandling = NullValueHandling.Ignore)] public string Reason;
        /// <summary>Where it worked, and whose place or fleet that was.</summary>
        [JsonProperty("n", NullValueHandling = NullValueHandling.Ignore)] public string NodeId;
        [JsonProperty("o", NullValueHandling = NullValueHandling.Ignore)] public string OtherTag;
        /// <summary>The roster the trip counts for, settled by <see cref="RosterLog.Open"/>: empty when it is no
        /// roster's, null before it is settled.</summary>
        [JsonProperty("b", NullValueHandling = NullValueHandling.Ignore)] public string RosterId;

        public TripTally Copy()
        {
            var c = new TripTally { Landed = Landed, Reason = Reason, NodeId = NodeId, OtherTag = OtherTag, RosterId = RosterId };
            c.AddFigures(this);
            return c;
        }
    }

    /// <summary>One row of a roster's history: the trips of one hour with the same work, result, reason, place
    /// and counterparty.</summary>
    public sealed class RosterTrip : TripFigures
    {
        /// <summary>Start of the hour the trips ended in.</summary>
        [JsonProperty("h")] public DateTime HourUtc;
        [JsonProperty("t")] public TripWork Work;
        [JsonProperty("e", DefaultValueHandling = DefaultValueHandling.Ignore)] public TripResult Result;
        [JsonProperty("r", NullValueHandling = NullValueHandling.Ignore)] public string Reason;
        [JsonProperty("n", NullValueHandling = NullValueHandling.Ignore)] public string NodeId;
        [JsonProperty("o", NullValueHandling = NullValueHandling.Ignore)] public string OtherTag;
        [JsonProperty("q")] public int Trips;
        /// <summary>Ships sent, and how many of them did not come home.</summary>
        [JsonProperty("s", DefaultValueHandling = DefaultValueHandling.Ignore)] public int Ships;
        [JsonProperty("x", DefaultValueHandling = DefaultValueHandling.Ignore)] public int Lost;

        public void Add(RosterTrip other)
        {
            Trips += other.Trips;
            Ships += other.Ships;
            Lost += other.Lost;
            AddFigures(other);
        }

        public RosterTrip Copy()
        {
            var c = new RosterTrip
            {
                HourUtc = HourUtc, Work = Work, Result = Result, Reason = Reason, NodeId = NodeId, OtherTag = OtherTag,
            };
            c.Add(this);
            return c;
        }
    }

    /// <summary>
    /// What a player faction's rosters have done: each fleet's trip is tallied while it flies
    /// (<see cref="FactionState.Trips"/>) and folded into hourly rows of its roster
    /// (<see cref="FactionState.RosterLog"/>) when the fleet is removed.
    ///
    /// <para><b>Whose trip it is</b> (<see cref="RosterOf"/>): the roster that sent the fleet, else the roster
    /// holding its ship, else, for a ship of the free pool, the Keep roster naming its design.</para>
    ///
    /// <para><b>Bounded</b> by <see cref="FactionTuning.RosterHistoryHours"/> and
    /// <see cref="FactionTuning.RosterHistoryRows"/> per roster, by the money ledger's rule: over the row
    /// bound, the oldest past hour still split by place is merged first, so totals survive.</para>
    ///
    /// <para>NPC factions and bench fleets are not tallied.</para>
    /// </summary>
    public static class RosterLog
    {
        /// <summary>The tally of <paramref name="tag"/>'s fleet <paramref name="logId"/>, started when there is
        /// none. Null when the faction is not a player's or the world has no roster of factions
        /// (<see cref="WorldModel.TransitStates"/>).</summary>
        public static TripTally Of(WorldModel world, string tag, string logId)
        {
            if (world == null || tag == null || string.IsNullOrEmpty(logId)) return null;
            return Of(TransitRisk.StateOf(world.TransitStates, tag), logId);
        }

        public static TripTally Of(FactionState st, string logId)
        {
            if (st == null || !st.IsPlayerFaction || string.IsNullOrEmpty(logId)) return null;
            TripTally t;
            if (!st.Trips.TryGetValue(logId, out t)) st.Trips[logId] = t = new TripTally();
            return t;
        }

        public static TripTally Of(WorldModel world, PendingFleetAction fleet)
        {
            return fleet.IsBench || fleet.FleetId == null ? null : Of(world, fleet.ActorTag, fleet.LogId);
        }

        /// <summary>Settles whose trip each new fleet of a player faction is. Run before a pass resolves anything: a
        /// short trip starts and ends between two updates of the ship registry, which would never show its ship
        /// flying. The registry is brought up to date only when there is a fleet to settle.</summary>
        public static void Open(IList<FactionState> states, WorldModel world, List<string> log)
        {
            foreach (FactionState st in states)
            {
                if (!st.IsPlayerFaction || st.Rosters.Count == 0) continue;
                bool current = false;
                foreach (PendingFleetAction f in st.PendingFleets)
                {
                    if (f.FleetId == null || f.IsBench || !FliesShips(f.Kind)) continue;
                    TripTally t;
                    if (st.Trips.TryGetValue(f.LogId, out t) && t.RosterId != null) continue;
                    if (!current) { HullRegistry.Reconcile(st, world, log); current = true; }
                    Of(st, f.LogId).RosterId = RosterOf(st, f) ?? "";
                }
            }
        }

        /// <summary>The roster <paramref name="fleet"/>'s trip was settled on, or would be now; null for none.</summary>
        public static string SettledRosterOf(FactionState st, PendingFleetAction fleet)
        {
            TripTally t;
            if (fleet.FleetId != null && st.Trips.TryGetValue(fleet.LogId, out t) && t.RosterId != null)
                return t.RosterId.Length > 0 && RosterCommands.FindRoster(st, t.RosterId) != null ? t.RosterId : null;
            return RosterOf(st, fleet);
        }

        /// <summary>Records why the trip brought or did nothing, and where.</summary>
        public static void Note(WorldModel world, PendingFleetAction fleet, string reason, string nodeId, string otherTag)
        {
            TripTally t = Of(world, fleet);
            if (t == null) return;
            if (reason != null) t.Reason = reason;
            if (nodeId != null) t.NodeId = nodeId;
            if (otherTag != null) t.OtherTag = otherTag;
        }

        /// <summary>An attack got through to its target: whatever an earlier dwell noted no longer holds.</summary>
        public static void Landed(WorldModel world, PendingFleetAction fleet, string nodeId, string otherTag)
        {
            TripTally t = Of(world, fleet);
            if (t == null) return;
            t.Reason = null;
            if (nodeId != null) t.NodeId = nodeId;
            if (otherTag != null) t.OtherTag = otherTag;
        }

        /// <summary>Goods and their worth in credits, taken as loot, mined or sold.</summary>
        public static void Gain(WorldModel world, PendingFleetAction fleet, IDictionary<string, long> items, long value)
        {
            TripTally t = Of(world, fleet);
            if (t == null) return;
            t.AddItems(items);
            t.Value += value;
        }

        public static void Paid(WorldModel world, PendingFleetAction fleet, long credits)
        {
            TripTally t = credits > 0 ? Of(world, fleet) : null;
            if (t != null) t.Cost += credits;
        }

        public static void Fuel(WorldModel world, string tag, string logId, FuelDrawResult draw)
        {
            if (draw == null) return;
            TripTally t = Of(world, tag, logId);
            if (t == null) return;
            t.Gas += draw.DrawnGasLitres + draw.BoughtGasLitres;
            t.ReactorKg += draw.DrawnReactorKg + draw.BoughtReactorKg;
        }

        /// <summary>Magazines loaded (positive) or handed back (negative).</summary>
        public static void Rounds(WorldModel world, PendingFleetAction fleet, long magazines)
        {
            if (magazines == 0) return;
            TripTally t = Of(world, fleet);
            if (t != null) t.Rounds += magazines;
        }

        public static void Fight(FactionState st, PendingFleetAction fleet, bool won, string otherTag, string nodeId)
        {
            if (fleet.IsBench || fleet.FleetId == null) return;
            TripTally t = Of(st, fleet.LogId);
            if (t == null) return;
            t.Fights++;
            if (won) t.Won++;
            if (otherTag != null) t.OtherTag = otherTag;
            if (nodeId != null) t.NodeId = nodeId;
        }

        /// <summary>Whether a fleet of <paramref name="kind"/> flies ships that come home, so ships that did
        /// not land are lost.</summary>
        private static bool FliesShips(ActionKind kind)
        {
            switch (kind)
            {
                case ActionKind.Trade: case ActionKind.Haul: case ActionKind.Mine: case ActionKind.Ferry:
                case ActionKind.Raid: case ActionKind.Retaliate: case ActionKind.Conquer:
                case ActionKind.Guard: case ActionKind.Patrol: case ActionKind.Reinforce: case ActionKind.Gift:
                    return true;
                default:
                    return false;
            }
        }

        public static TripWork WorkOf(PendingFleetAction f)
        {
            switch (f.Kind)
            {
                case ActionKind.Mine: return TripWork.Mining;
                case ActionKind.Trade: return f.IsProcurement ? TripWork.Buying : TripWork.Selling;
                case ActionKind.Haul: return f.RelocationRole != null ? TripWork.Moving : TripWork.Hauling;
                case ActionKind.Ferry: return TripWork.Moving;
                case ActionKind.Raid:
                case ActionKind.Retaliate: return f.IsHunting ? TripWork.Hunt : TripWork.Raid;
                case ActionKind.Conquer: return TripWork.Conquest;
                case ActionKind.Guard: return TripWork.Guard;
                case ActionKind.Patrol: return TripWork.Patrol;
                case ActionKind.Reinforce: return TripWork.Reinforce;
                case ActionKind.Gift: return TripWork.Gift;
                default: return TripWork.Other;
            }
        }

        /// <summary>The roster <paramref name="fleet"/>'s trip counts for, or null.</summary>
        public static string RosterOf(FactionState st, PendingFleetAction fleet)
        {
            if (st == null) return null;
            if (!string.IsNullOrEmpty(fleet.RosterId) && RosterCommands.FindRoster(st, fleet.RosterId) != null)
                return fleet.RosterId;
            foreach (Hull h in st.Hulls)
                if (h.State == HullState.Away && h.RosterId != null
                    && string.Equals(h.Where, fleet.FleetId, StringComparison.Ordinal)) return h.RosterId;
            string design = fleet.Squadron != null && fleet.Squadron.Count > 0 ? fleet.Squadron[0] : fleet.ShipPrefabId;
            FleetRoster keep = KeepRosterFor(st, design);
            return keep != null ? keep.Id : null;
        }

        /// <summary>The Keep roster a free ship of <paramref name="prefabId"/> counts for: the highest priority
        /// one naming the design, or null.</summary>
        public static FleetRoster KeepRosterFor(FactionState st, string prefabId)
        {
            if (st == null || string.IsNullOrEmpty(prefabId)) return null;
            FleetRoster best = null;
            foreach (FleetRoster r in st.Rosters)
            {
                if (r == null || r.Slots == null || !RosterDuty.HoldsNoHulls(r.Duty)) continue;
                if (best != null && r.Priority <= best.Priority) continue;
                foreach (FleetRosterSlot slot in r.Slots)
                    if (slot != null && string.Equals(slot.PrefabId, prefabId, StringComparison.Ordinal)) { best = r; break; }
            }
            return best;
        }

        /// <summary>Folds the trip of <paramref name="fleet"/>, which is being removed from
        /// <paramref name="st"/>'s pending fleets, into its roster's history.</summary>
        public static void Close(FactionState st, PendingFleetAction fleet, DateTime nowUtc, FactionTuning tuning)
        {
            if (st == null || !st.IsPlayerFaction || fleet.FleetId == null) return;
            string rosterId = SettledRosterOf(st, fleet);
            TripTally t;
            if (st.Trips.TryGetValue(fleet.LogId, out t)) st.Trips.Remove(fleet.LogId);
            if (fleet.IsBench || !FliesShips(fleet.Kind) || tuning == null) return;
            if (rosterId == null) return;
            if (t == null) t = new TripTally();

            int ships = fleet.Squadron != null && fleet.Squadron.Count > 0 ? fleet.Squadron.Count : Math.Max(1, fleet.ConvoySize);
            var row = new RosterTrip
            {
                HourUtc = MoneyLedger.HourOf(nowUtc), Work = WorkOf(fleet), Trips = 1, Ships = ships,
                Lost = Math.Max(0, ships - t.Landed),
                NodeId = t.NodeId ?? fleet.TargetNodeId, OtherTag = t.OtherTag,
                Items = t.Items != null ? new Dictionary<string, long>(t.Items, StringComparer.Ordinal) : null,
                Value = t.Value, Cost = t.Cost, Gas = t.Gas, ReactorKg = t.ReactorKg, Rounds = Math.Max(0, t.Rounds),
                Fights = t.Fights, Won = t.Won,
            };
            // Loot taken by ships that never came home is not loot.
            if (row.Lost >= row.Ships) { row.Items = null; row.Value = 0; }
            row.Result = ResultOf(fleet, t, row, out row.Reason);
            List<RosterTrip> rows;
            if (!st.RosterLog.TryGetValue(rosterId, out rows)) st.RosterLog[rosterId] = rows = new List<RosterTrip>();
            Fold(rows, row, tuning.RosterHistoryRows, tuning.RosterHistoryHours, nowUtc);
        }

        private static TripResult ResultOf(PendingFleetAction fleet, TripTally t, RosterTrip row, out string reason)
        {
            reason = null;
            if (row.Lost >= row.Ships) return TripResult.Lost;
            if (fleet.StoppedHow != null) { reason = fleet.StoppedHow; return TripResult.Stopped; }
            if (fleet.RetreatReason != null) { reason = "retreated"; return TripResult.Stopped; }
            if (t.Reason == RosterLogText.Captured) { reason = t.Reason; return TripResult.Done; }
            bool brought = row.Items != null || row.Value > 0;
            // A trip with several stops notes a reason at each one that gave it nothing; one that brought
            // goods from another stop is not an empty trip.
            if (brought)
            {
                if (t.Reason == RosterLogText.Robbed) reason = t.Reason;
                return TripResult.Done;
            }
            if (t.Reason != null)
            {
                reason = t.Reason;
                return RosterLogText.StopsTheTrip(t.Reason) ? TripResult.Stopped : TripResult.Empty;
            }
            switch (row.Work)
            {
                case TripWork.Mining:
                case TripWork.Buying:
                case TripWork.Selling:
                case TripWork.Hauling:
                case TripWork.Hunt:
                    return TripResult.Empty;
                default:
                    return TripResult.Done;
            }
        }

        /// <summary>Drops the tallies of fleets that left without <see cref="Close"/> (an attack a truce
        /// called off) and the history of rosters that are gone.</summary>
        public static void Prune(FactionState st)
        {
            if (st == null || !st.IsPlayerFaction) return;
            if (st.Trips.Count > st.PendingFleets.Count)
            {
                var live = new HashSet<string>(StringComparer.Ordinal);
                foreach (PendingFleetAction f in st.PendingFleets) live.Add(f.LogId);
                foreach (string id in new List<string>(st.Trips.Keys)) if (!live.Contains(id)) st.Trips.Remove(id);
            }
            if (st.RosterLog.Count == 0) return;
            foreach (string id in new List<string>(st.RosterLog.Keys))
                if (RosterCommands.FindRoster(st, id) == null) st.RosterLog.Remove(id);
        }

        /// <summary>Adds <paramref name="row"/> to <paramref name="rows"/>, hour order kept, and trims them.</summary>
        public static void Fold(List<RosterTrip> rows, RosterTrip row, int cap, int hours, DateTime nowUtc)
        {
            for (int i = rows.Count - 1; i >= 0; i--)
            {
                if (rows[i].HourUtc < row.HourUtc) break;
                if (rows[i].HourUtc != row.HourUtc || !SameKind(rows[i], row)
                    || !string.Equals(rows[i].NodeId, row.NodeId, StringComparison.Ordinal)
                    || !string.Equals(rows[i].OtherTag, row.OtherTag, StringComparison.Ordinal)) continue;
                rows[i].Add(row);
                Trim(rows, cap, hours, nowUtc);
                return;
            }
            int at = rows.Count;
            while (at > 0 && rows[at - 1].HourUtc > row.HourUtc) at--;
            rows.Insert(at, row);
            Trim(rows, cap, hours, nowUtc);
        }

        private static bool SameKind(RosterTrip a, RosterTrip b)
        {
            return a.Work == b.Work && a.Result == b.Result && string.Equals(a.Reason, b.Reason, StringComparison.Ordinal);
        }

        /// <summary>Rows older than <paramref name="hours"/> go first. Then, over <paramref name="cap"/>, the
        /// oldest past hours lose their places one by one, each merged to a row per work, result and reason;
        /// only when all have do the oldest rows go.</summary>
        public static void Trim(List<RosterTrip> rows, int cap, int hours, DateTime nowUtc)
        {
            DateTime current = MoneyLedger.HourOf(nowUtc);
            if (hours > 0)
            {
                DateTime oldest = current.AddHours(-hours);
                rows.RemoveAll(r => r.HourUtc < oldest);
            }
            if (cap < 0) return;
            int start = 0;
            while (rows.Count > cap && start < rows.Count && rows[start].HourUtc < current)
            {
                int end = start;
                while (end < rows.Count && rows[end].HourUtc == rows[start].HourUtc) end++;
                var merged = new List<RosterTrip>();
                for (int i = start; i < end; i++)
                {
                    RosterTrip into = merged.Find(m => SameKind(m, rows[i]));
                    if (into != null) { into.Add(rows[i]); continue; }
                    RosterTrip first = rows[i].Copy();
                    first.NodeId = null;
                    first.OtherTag = null;
                    merged.Add(first);
                }
                rows.RemoveRange(start, end - start);
                rows.InsertRange(start, merged);
                start += merged.Count;
            }
            if (rows.Count > cap) rows.RemoveRange(0, rows.Count - cap);
        }

        /// <summary><paramref name="rows"/> summed per kind of work, most trips first.</summary>
        public static List<RosterTrip> Totals(IList<RosterTrip> rows)
        {
            var totals = new List<RosterTrip>();
            if (rows == null) return totals;
            foreach (RosterTrip r in rows)
            {
                RosterTrip t = totals.Find(x => x.Work == r.Work);
                if (t == null) totals.Add(t = new RosterTrip { Work = r.Work });
                t.Add(r);
            }
            totals.Sort((a, b) => a.Trips != b.Trips ? b.Trips.CompareTo(a.Trips) : a.Work.CompareTo(b.Work));
            return totals;
        }
    }

    /// <summary>The words for a roster's trips, as a player reads them.</summary>
    public static class RosterLogText
    {
        public const string Recalled = "recalled", ShieldHeld = "shield_held", ChangedHands = "changed_hands",
                            Robbed = "robbed", BuyerRefused = "buyer_refused", BuyerMoney = "buyer_money",
                            Captured = "captured";

        public static string Work(TripWork w)
        {
            switch (w)
            {
                case TripWork.Mining: return "Mining";
                case TripWork.Buying: return "Buying goods";
                case TripWork.Selling: return "Selling goods";
                case TripWork.Hauling: return "Hauling";
                case TripWork.Moving: return "Moving ships";
                case TripWork.Raid: return "Raid";
                case TripWork.Hunt: return "Hunting cargo ships";
                case TripWork.Conquest: return "Conquest";
                case TripWork.Guard: return "Guard duty";
                case TripWork.Patrol: return "Patrol";
                case TripWork.Reinforce: return "Reinforcing";
                case TripWork.Gift: return "Gift";
                default: return "Other";
            }
        }

        /// <summary>Whether a trip that ended for this reason was stopped, rather than came home with
        /// nothing.</summary>
        internal static bool StopsTheTrip(string reason)
        {
            return reason == Recalled || reason == ShieldHeld || reason == ChangedHands || reason == Robbed;
        }

        public static string Result(RosterTrip r)
        {
            string why = Reason(r.Reason);
            switch (r.Result)
            {
                case TripResult.Lost:
                    return r.Ships > r.Trips ? "Lost, no ship came home" : "Ship lost";
                case TripResult.Stopped:
                    return why.Length > 0 ? Capital(why) : "Turned back";
                case TripResult.Empty:
                    return (r.Work == TripWork.Selling ? "Nothing sold" : "Came back empty") + (why.Length > 0 ? ": " + why : "");
                default:
                    return Done(r.Work) + (why.Length > 0 ? ", " + why : "");
            }
        }

        private static string Done(TripWork work)
        {
            switch (work)
            {
                case TripWork.Raid: case TripWork.Conquest: return "Reached its target";
                case TripWork.Hunt: return "Took cargo";
                case TripWork.Buying: return "Bought";
                case TripWork.Selling: return "Sold";
                case TripWork.Hauling: case TripWork.Gift: return "Delivered";
                default: return "Done";
            }
        }

        /// <summary>A reason code in words, lower case; empty when there is none.</summary>
        public static string Reason(string code)
        {
            switch (code)
            {
                case null: case "": return "";
                case "budget": return "your purchase budget for the period was spent";
                case "floor": return "your treasury was at its floor";
                case "unaffordable": return "you could not pay the mining fee";
                case "stock": return "the seller had none left";
                case "held": case "claimed": return "the seller's stock was promised to others";
                case "seller": case "refused": return "the seller would not sell to you";
                case "consent": return "the seller needed its stock itself";
                case BuyerRefused: return "the buyer does not trade with you";
                case BuyerMoney: return "the buyer had no money to spend on it";
                case "unpriced": return "the goods had no price";
                case "nothing": return "there was nothing on order";
                case "mass": return "the load was too heavy for the ship";
                case "tank": case "hold": return "the ship had no room for the goods";
                case "switched_off": return "mining at other factions' stations is switched off";
                case "closed": return "the owner does not let you mine there";
                case "retreated": return "broke off and flew home";
                case "broke_off": return "broke off the fight";
                case "beaten": return "beaten by the defence";
                case "repelled": return "driven off by the defence";
                case Recalled: return "called back";
                case ShieldHeld: return "the station's shield held";
                case ChangedHands: return "the target changed hands first";
                case Robbed: return "robbed on the way";
                case Captured: return "took the station";
                default: return code.Replace('_', ' ');
            }
        }

        internal static string Capital(string s)
        {
            return s.Length == 0 ? s : char.ToUpper(s[0], CultureInfo.InvariantCulture) + s.Substring(1);
        }
    }
}
