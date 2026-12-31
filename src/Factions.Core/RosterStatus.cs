using System;
using System.Collections.Generic;
using System.Globalization;

namespace Factions.Core
{
    /// <summary>What a Mine order's last scan found: the deposits in reach, and why no trip left for each
    /// one that got none. See <see cref="StandingOrder.LastScan"/>.</summary>
    public sealed class MineScanTally
    {
        public int Deposits;
        /// <summary>Deposits per <c>MINE_AUTO_SCAN</c> reason code, the ones a trip left for excluded.</summary>
        public readonly SortedDictionary<string, int> Refused = new SortedDictionary<string, int>(StringComparer.Ordinal);
    }

    public struct RosterStatusLine
    {
        public string Text;
        /// <summary>Something the player would want to act on.</summary>
        public bool Warning;
    }

    /// <summary>A fuel the roster's ships burn, as its home station holds it.</summary>
    public struct RosterFuelReading
    {
        public string Key;
        public long Held;
        /// <summary>What the station keeps back for its own departures (<see cref="FuelReserve.KeepAt"/>).</summary>
        public long Keep;
    }

    public sealed class RosterStatusReading
    {
        public readonly List<RosterStatusLine> Lines = new List<RosterStatusLine>();
        public readonly List<RosterFuelReading> Fuel = new List<RosterFuelReading>();

        internal void Say(string text, bool warning = false)
        {
            Lines.Add(new RosterStatusLine { Text = text, Warning = warning });
        }
    }

    /// <summary>
    /// What a player roster's ships are doing now and why the parked ones wait, in sentences, with the fuel at
    /// its home station. Computed when a player asks; nothing here is kept or persisted. Problems come first,
    /// then the ships by activity, most ships first.
    ///
    /// <para>A Keep roster holds no ships: the free ships of its designs are read instead
    /// (<see cref="RosterLog.KeepRosterFor"/>).</para>
    /// </summary>
    public static class RosterStatus
    {
        /// <summary>Activity lines before the rest are summed in one.</summary>
        private const int MaxActivities = 8;

        private sealed class Activity
        {
            public string Text;
            public int Ships;
            public DateTime FirstUtc = DateTime.MaxValue;
            public string EtaWord;
        }

        public static RosterStatusReading Evaluate(FactionState owner, FleetRoster roster, IList<FactionState> states,
            WorldModel world, FactionTuning tuning)
        {
            var s = new RosterStatusReading();
            if (owner == null || roster == null || world == null || tuning == null) return s;
            bool keep = RosterDuty.HoldsNoHulls(roster.Duty);
            string homeId = RosterDispatch.HomeOf(roster);
            SpatialNode home = null;
            if (homeId != null) world.Graph.Nodes.TryGetValue(homeId, out home);
            if (home != null && !string.Equals(home.OwnerFactionTag, owner.Tag, StringComparison.OrdinalIgnoreCase)) home = null;

            // Flying ships are read off the fleets, which are never behind: the ship registry is brought up to
            // date a few minutes apart, and does not hold a Guard that is on duty.
            int away = 0;
            var live = new HashSet<string>(StringComparer.Ordinal);
            var activities = new Dictionary<string, Activity>(StringComparer.Ordinal);
            foreach (PendingFleetAction f in owner.PendingFleets)
            {
                if (f.FleetId == null || f.IsBench || f.Intercepted) continue;
                live.Add(f.FleetId);
                if (!string.Equals(RosterLog.SettledRosterOf(owner, f), roster.Id, StringComparison.Ordinal)) continue;
                int ships = FuelMeter.HullsOf(f).Count;
                if (ships == 0) continue;
                away += ships;
                bool moving;
                string text = Doing(f, world, out moving);
                Activity a;
                if (!activities.TryGetValue(text, out a)) activities[text] = a = new Activity { Text = text };
                a.Ships += ships;
                if (f.EstimatedArrivalUtc < a.FirstUtc) a.FirstUtc = f.EstimatedArrivalUtc;
                a.EtaWord = moving ? "arrives" : null;
            }

            int parked = 0, elsewhere = 0, repair = 0, listed = 0, landed = 0;
            foreach (Hull h in owner.Hulls)
            {
                if (h == null) continue;
                if (keep ? h.RosterId != null || RosterLog.KeepRosterFor(owner, h.PrefabId) != roster
                         : !string.Equals(h.RosterId, roster.Id, StringComparison.Ordinal)) continue;
                switch (h.State)
                {
                    case HullState.Parked:
                        if (home == null || string.Equals(h.Where, home.Id, StringComparison.Ordinal)) parked++;
                        else elsewhere++;
                        break;
                    case HullState.Repair: repair++; break;
                    case HullState.Listed: listed++; break;
                    default:
                        if (h.Where == null || !live.Contains(h.Where)) landed++;
                        break;
                }
            }
            int waiting = parked + elsewhere;

            Problems(s, owner, roster, home, homeId, states, world, tuning, waiting);

            var ranked = new List<Activity>(activities.Values);
            ranked.Sort((a, b) => a.Ships != b.Ships ? b.Ships.CompareTo(a.Ships) : string.CompareOrdinal(a.Text, b.Text));
            int rest = 0;
            for (int i = 0; i < ranked.Count; i++)
            {
                if (i >= MaxActivities) { rest += ranked[i].Ships; continue; }
                Activity a = ranked[i];
                string eta = "";
                if (a.EtaWord != null)
                {
                    double min = (a.FirstUtc - world.UtcNow).TotalMinutes;
                    eta = (a.Ships > 1 ? ", the first " : ", ") + a.EtaWord + " in "
                          + (min < 1 ? "less than a minute" : Num((long)Math.Round(min)) + " min");
                }
                s.Say(Ships(a.Ships) + " " + a.Text + eta + ".");
            }
            if (rest > 0) s.Say(Ships(rest) + " on other trips.");
            if (landed > 0) s.Say(Ships(landed) + " just back from a trip.");
            if (parked > 0) s.Say(Ships(parked) + " parked" + (home != null ? " at " + NameOf(home) : "") + ".");
            if (elsewhere > 0) s.Say(Ships(elsewhere) + " parked at other stations.");
            if (repair > 0) s.Say(Ships(repair) + " in a shipyard for repair or refit.");
            if (listed > 0) s.Say(Ships(listed) + " up for sale.");
            if (waiting + away + landed + repair + listed == 0) s.Say("It has no ships yet.", true);

            Fuel(s, roster, home, world, tuning);
            return s;
        }

        private static void Problems(RosterStatusReading s, FactionState owner, FleetRoster roster, SpatialNode home,
            string homeId, IList<FactionState> states, WorldModel world, FactionTuning tuning, int waiting)
        {
            if (roster.Squadrons <= 0) { s.Say("Switched off: it keeps 0 squadrons.", true); return; }
            if (homeId != null && home == null) s.Say("Its home station is no longer yours.", true);
            switch (roster.Duty)
            {
                case RosterDuty.Mine:
                    if (homeId == null) s.Say("Nothing is mined: it has no home station.", true);
                    else if (home != null) Mining(s, owner, roster, home, states, world, tuning, waiting);
                    break;
                case RosterDuty.Raid:
                    Raiding(s, owner, world);
                    break;
                case RosterDuty.Defend:
                case RosterDuty.Patrol:
                    if (string.IsNullOrEmpty(roster.TargetNodeId)) s.Say("It has no station to cover.", true);
                    break;
                case RosterDuty.Guard:
                    if (waiting > 0) s.Say("Parked ships wait for an attack on your stations.");
                    break;
                case RosterDuty.Standby:
                    s.Say("Held in reserve: it sends no ships.");
                    break;
            }
        }

        private static void Mining(RosterStatusReading s, FactionState owner, FleetRoster roster, SpatialNode home,
            IList<FactionState> states, WorldModel world, FactionTuning tuning, int waiting)
        {
            var owned = new List<SpatialNode>(world.Graph.OwnedBy(owner.Tag));
            List<SpatialNode> foreign = OperationsManager.ForeignMineableNodes(states, owner, world, tuning);
            int deposits = OperationsManager.MineCatchment(home, owned, tuning, world.Registry, foreign).Count;
            if (deposits == 0)
            {
                s.Say("Nothing to mine: no deposit within " + Num((long)tuning.MineSearchRadiusKm) + " km of "
                      + NameOf(home) + " is open to you.", true);
                string closed = ClosedNearby(owner, home, foreign, world, tuning);
                if (closed != null) s.Say(closed);
                SpatialNode own = NearestOwnDeposit(home, owned);
                if (own != null)
                    s.Say("Your nearest deposit is at " + NameOf(own) + ", "
                          + Num((long)Math.Round(own.Position.DistanceTo(home.Position))) + " km away.");
                return;
            }
            StandingOrder order = RosterMine.Find(owner, roster.Id);
            MineScanTally scan = order != null ? order.LastScan : null;
            string why = scan != null && waiting > 0 ? ScanText(scan) : "";
            s.Say(Count(deposits, "deposit") + " in reach" + (why.Length > 0 ? ": " + why : "") + ".");
        }

        /// <summary>The scan's refusals in words, most deposits first; empty when there were none.</summary>
        internal static string ScanText(MineScanTally scan)
        {
            var parts = new List<KeyValuePair<string, int>>(scan.Refused);
            parts.Sort((a, b) => a.Value != b.Value ? b.Value.CompareTo(a.Value) : string.CompareOrdinal(a.Key, b.Key));
            var text = new List<string>();
            foreach (KeyValuePair<string, int> p in parts) text.Add(Num(p.Value) + " " + ScanReason(p.Key));
            return string.Join(", ", text.ToArray());
        }

        private static string ScanReason(string code)
        {
            switch (code)
            {
                case "full": return "already full";
                case "no_ship_demand_staged": return "with no idle ship to send";
                case "no_route_ship_demand_staged": return "that no ship of yours can fly to and back loaded";
                case "closed_for_combat": return "closed by a fight";
                case "cooldown_until": return "resting";
                case "unaffordable": return "whose fee you cannot pay";
                case "foreign_unprofitable": return "whose fee is more than the ore is worth";
                case "foreign_fee_budget": return "waiting for your mining fee budget";
                case "foreign_over_limit": return "with a fee above your limit";
                case "foreign_banned": return "at other factions' stations, which you have barred";
                case "foreign_stockpiled": return "with ore you already hold enough of";
                case "sourceclosed": return "whose owner does not let you mine";
                default: return code.Replace('_', ' ');
            }
        }

        private static string ClosedNearby(FactionState owner, SpatialNode home, List<SpatialNode> open, WorldModel world,
            FactionTuning tuning)
        {
            var byTag = new SortedDictionary<string, int>(StringComparer.Ordinal);
            var openIds = new HashSet<string>(StringComparer.Ordinal);
            foreach (SpatialNode n in open) openIds.Add(n.Id);
            foreach (SpatialNode n in world.Graph.Nodes.Values)
            {
                if (!ForeignMining.IsForeign(n, owner.Tag) || !NodeContent.IsMineable(n) || openIds.Contains(n.Id)) continue;
                if (tuning.MineSearchRadiusKm > 0 && n.Position.DistanceTo(home.Position) > tuning.MineSearchRadiusKm) continue;
                int c;
                byTag.TryGetValue(n.OwnerFactionTag, out c);
                byTag[n.OwnerFactionTag] = c + 1;
            }
            if (byTag.Count == 0) return null;
            var parts = new List<string>();
            foreach (KeyValuePair<string, int> kv in byTag) parts.Add(Num(kv.Value) + " of " + kv.Key);
            return "Deposits there that are closed to you: " + string.Join(", ", parts.ToArray()) + ".";
        }

        private static SpatialNode NearestOwnDeposit(SpatialNode home, List<SpatialNode> owned)
        {
            SpatialNode best = null;
            double bestKm = double.MaxValue;
            foreach (SpatialNode n in owned)
            {
                if (!NodeContent.IsMineable(n)) continue;
                double km = n.Position.DistanceTo(home.Position);
                if (km < bestKm || (km == bestKm && string.CompareOrdinal(n.Id, best.Id) < 0)) { best = n; bestKm = km; }
            }
            return best;
        }

        private static void Raiding(RosterStatusReading s, FactionState owner, WorldModel world)
        {
            bool ordered = false;
            foreach (CampaignFocus focus in owner.CampaignFoci)
            {
                if (!focus.PlayerIssued) continue;
                foreach (CampaignObjective o in focus.Objectives)
                {
                    if (o.Kind == CampaignObjectiveKind.DefendRegion) continue;
                    ordered = true;
                    string why = HoldText(o);
                    if (why == null) continue;
                    SpatialNode target = null;
                    if (o.TargetNodeId != null) world.Graph.Nodes.TryGetValue(o.TargetNodeId, out target);
                    s.Say("Not sent" + (target != null ? " to " + NameOf(target) : "") + ": " + why + ".", true);
                }
            }
            if (!ordered) s.Say("Waits for a raid or conquest order.");
        }

        private static string HoldText(CampaignObjective o)
        {
            switch (o.Hold)
            {
                case CampaignHold.NoTarget: return "no target it may strike right now";
                case CampaignHold.Treasury: return "your treasury cannot pay for a strike";
                case CampaignHold.Budget: return "your budget for strikes is spent for now";
                case CampaignHold.NoShips: return "no station has a ship fit for it";
                case CampaignHold.HomeThreat: return "one of your stations is under attack";
            }
            return o.LastOutcome == CampaignOutcome.Refused ? "the defence there is too strong for its ships" : null;
        }

        private static void Fuel(RosterStatusReading s, FleetRoster roster, SpatialNode home, WorldModel world, FactionTuning tuning)
        {
            if (home == null || roster.Slots == null || tuning.FuelDrawMode < FuelDrawModes.Draw) return;
            var designs = new List<string>();
            foreach (FleetRosterSlot slot in roster.Slots) if (slot != null && slot.PrefabId != null) designs.Add(slot.PrefabId);
            foreach (string key in FuelReserve.HullKeys(world.PrefabCatalogue, designs))
            {
                long held;
                home.Inventory.TryGetValue(key, out held);
                s.Fuel.Add(new RosterFuelReading
                {
                    Key = key, Held = Math.Max(0, held), Keep = FuelReserve.KeepAt(home, key, world.UtcNow, tuning),
                });
            }
        }

        /// <summary>What <paramref name="f"/> is doing, after "3 ships ". <paramref name="moving"/> is true
        /// when it is under way to a place, so its arrival time means something.</summary>
        private static string Doing(PendingFleetAction f, WorldModel world, out bool moving)
        {
            moving = true;
            string at = At(f.TargetNodeId ?? NextNode(f, null), world);
            if (f.CurrentStopKind == FleetStopKind.Intercept) { moving = false; return "held up by another fleet" + at; }
            bool home = f.CurrentStopKind == FleetStopKind.Return;
            switch (RosterLog.WorkOf(f))
            {
                case TripWork.Mining:
                    if (f.CurrentStopKind == FleetStopKind.Mine) { moving = false; return "mining" + at; }
                    string site = NextNode(f, FleetStopKind.Mine);
                    return site != null ? "flying to mine" + At(site, world) : "bringing ore" + To(at);
                case TripWork.Buying:
                    if (home) return (f.Cargo != null && f.Cargo.Count > 0 ? "bringing goods" : "flying home empty") + To(at);
                    return "flying to buy goods" + At(NextNode(f, FleetStopKind.Pickup) ?? f.TargetNodeId, world);
                case TripWork.Selling:
                    if (home) return "flying home" + To(at);
                    return (f.CurrentStopKind == FleetStopKind.Pickup ? "collecting goods" + at : "taking goods" + To(at));
                case TripWork.Hauling:
                    return f.CurrentStopKind == FleetStopKind.Pickup ? "collecting goods" + at : "hauling goods" + To(at);
                case TripWork.Moving:
                    return "moving" + To(at);
                case TripWork.Hunt:
                    if (home) return "flying home" + To(at);
                    moving = false;
                    return "hunting cargo ships";
                case TripWork.Raid:
                case TripWork.Conquest:
                    if (home) return "flying home" + To(at);
                    if (f.CurrentStopKind == FleetStopKind.Engage) { moving = false; return "fighting" + at; }
                    return "flying to attack" + At(NextNode(f, FleetStopKind.Engage) ?? f.TargetNodeId, world);
                case TripWork.Guard:
                    if (home) return "flying home" + To(at);
                    if (f.Resolved) { moving = false; return "on guard" + at; }
                    return "flying to guard duty" + at;
                case TripWork.Patrol:
                    if (home) return "flying home" + To(at);
                    if (f.HasArrived(world.UtcNow)) { moving = false; return "on patrol" + at; }
                    return "on patrol, flying" + To(at);
                default:
                    return "flying" + To(at);
            }
        }

        private static string NextNode(PendingFleetAction f, FleetStopKind? kind)
        {
            if (f.RemainingStops == null) return null;
            foreach (FleetStop stop in f.RemainingStops)
                if (stop.NodeId != null && (kind == null || stop.Kind == kind.Value)) return stop.NodeId;
            return null;
        }

        private static string At(string nodeId, WorldModel world)
        {
            SpatialNode n;
            return nodeId != null && world.Graph.Nodes.TryGetValue(nodeId, out n) ? " at " + NameOf(n) : "";
        }

        private static string To(string at) { return at.Length == 0 ? "" : " to " + at.Substring(4); }

        private static string NameOf(SpatialNode n) { return string.IsNullOrEmpty(n.DisplayName) ? n.Id : n.DisplayName; }

        private static string Ships(int n) { return Count(n, "ship"); }

        private static string Count(int n, string noun) { return Num(n) + " " + noun + (n == 1 ? "" : "s"); }

        private static string Num(long n) { return n.ToString("#,0", CultureInfo.InvariantCulture); }
    }
}
