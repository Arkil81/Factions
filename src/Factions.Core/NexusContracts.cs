using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>A Guard bounty the authority prices for a station standing on an agent: the incoming
    /// fleet it targets, where that fleet is now, and what killing it pays. The agent posts it as an
    /// SE contract and decides nothing about it.</summary>
    public sealed class NexusBountyOffer
    {
        public string Node;
        public string Fleet;
        /// <summary>The fleet's faction tag.</summary>
        public string Raider;
        /// <summary>The fleet's interpolated position, in metres.</summary>
        public double X, Y, Z;
        public long Reward;

        /// <summary>The offer for a threat against <paramref name="node"/>, or null when the threat
        /// carries no fleet id. <paramref name="node"/> may be null: the urgency premium is then zero.</summary>
        public static NexusBountyOffer For(string nodeId, PendingFleetAction threat, SpatialNode node,
                                           FactionTuning tuning, DateTime nowUtc)
        {
            if (tuning == null || string.IsNullOrEmpty(threat.FleetId)) return null;
            Vec3 posKm = threat.CurrentPosKm(nowUtc, tuning);
            double urgency = node != null ? ContractEconomy.HoldUrgency(tuning.HoldMaintenanceThreshold, node.HoldStrength) : 0.0;
            return new NexusBountyOffer
            {
                Node = nodeId,
                Fleet = threat.FleetId,
                Raider = threat.ActorTag,
                X = posKm.X * 1000.0,
                Y = posKm.Y * 1000.0,
                Z = posKm.Z * 1000.0,
                Reward = ContractEconomy.ComputePremiumReward(tuning.GuardCost, urgency, tuning.ContractRewardPremiumMax),
            };
        }
    }

    /// <summary>A Reinforce-via-Repair contract the authority prices for a station: its owner can pay
    /// for the reinforce, and the reward carries the hold-urgency premium. The agent places the grid
    /// to repair itself, as that needs its own world.</summary>
    public sealed class NexusRepairOffer
    {
        public string Node;
        /// <summary>The owning faction's tag: the one that pays for the reinforce.</summary>
        public string Faction;
        public long Reward;

        /// <summary>The offer for <paramref name="nodeId"/>, or null when <paramref name="factionTag"/>'s
        /// treasury cannot pay <see cref="FactionTuning.ReinforceCost"/>. An insolvent faction gets no
        /// maintenance from a player either. <paramref name="node"/> may be null: the urgency premium
        /// is then zero.</summary>
        public static NexusRepairOffer For(string nodeId, string factionTag, long treasury, SpatialNode node,
                                           FactionTuning tuning)
        {
            if (tuning == null || string.IsNullOrEmpty(factionTag) || treasury < tuning.ReinforceCost) return null;
            double urgency = node != null ? ContractEconomy.HoldUrgency(tuning.HoldMaintenanceThreshold, node.HoldStrength) : 0.0;
            return new NexusRepairOffer
            {
                Node = nodeId,
                Faction = factionTag,
                Reward = ContractEconomy.ComputePremiumReward(tuning.ReinforceCost, urgency, tuning.ContractRewardPremiumMax),
            };
        }
    }

    /// <summary>One item an agent station may ask players to bring, priced by the authority: the node's
    /// own outstanding demand, its catalogue base price, and the scarcity at the midpoint of the whole
    /// request. The agent checks the item against its own SE definitions and trims the quantity to
    /// what the faction can still promise.</summary>
    public sealed class NexusAcquisitionOffer
    {
        /// <summary>Candidates sent per node; the agent takes the first its SE definitions allow.</summary>
        public const int MaxPerNode = 8;

        public string Node;
        public string Faction;
        /// <summary>The prefixed inventory key, e.g. <c>Ingot:Iron</c>.</summary>
        public string Item;
        public long Quantity;
        /// <summary>0 when the catalogue has no price: the agent falls back to SE's minimal price.</summary>
        public long BasePrice;
        public double Scarcity;

        /// <summary>The node's item demands, largest first, at most <paramref name="max"/>; null for none.
        /// <paramref name="scarcity"/> takes the inventory key and the requested units.</summary>
        public static List<NexusAcquisitionOffer> For(string nodeId, string factionTag, IList<DemandEntry> demands,
                                                      Func<string, long> basePrice, Func<string, long, double> scarcity,
                                                      int max)
        {
            if (demands == null || nodeId == null || max <= 0) return null;
            var mine = new List<DemandEntry>();
            for (int i = 0; i < demands.Count; i++)
            {
                DemandEntry d = demands[i];
                if (d.Kind == null || !d.Kind.StartsWith("Item:", StringComparison.Ordinal)) continue;
                if (!string.Equals(d.NodeId, nodeId, StringComparison.OrdinalIgnoreCase)) continue;
                mine.Add(d);
            }
            if (mine.Count == 0) return null;
            mine.Sort((a, b) => b.Quantity.CompareTo(a.Quantity));
            var offers = new List<NexusAcquisitionOffer>(Math.Min(max, mine.Count));
            for (int i = 0; i < mine.Count && offers.Count < max; i++)
            {
                string key = mine[i].Kind.Substring(5);
                long qty = Math.Min(Math.Max(mine[i].Quantity, 1L), int.MaxValue);
                offers.Add(new NexusAcquisitionOffer
                {
                    Node = nodeId,
                    Faction = factionTag,
                    Item = key,
                    Quantity = qty,
                    BasePrice = basePrice != null ? basePrice(key) : 0,
                    Scarcity = scarcity != null ? scarcity(key, qty) : 1.0,
                });
            }
            return offers;
        }
    }

    /// <summary>A Haul contract a source station offers: carry <see cref="Quantity"/> of <see cref="Item"/>
    /// from its node's surplus to <see cref="Need"/>, a node of the same faction with an outstanding
    /// demand for it. The authority prices it for its own stations and for the agents' alike.</summary>
    public sealed class NexusHaulOffer
    {
        /// <summary>The source node: the station posting the contract.</summary>
        public string Node;
        public string Faction;
        /// <summary>The node whose demand the delivery meets.</summary>
        public string Need;
        /// <summary>The SE station id of <see cref="Need"/>: the drop-off.</summary>
        public long NeedStation;
        /// <summary>The item key the need node is credited under.</summary>
        public string Item;
        public long Quantity;
        /// <summary>0 when the catalogue has no price: the poster falls back to SE's minimal price.</summary>
        public long BasePrice;
        public double Scarcity;
        /// <summary>The flat travel payment, <see cref="FactionTuning.HaulContractRewardPerKm"/> per km.</summary>
        public long KmPremium;
        public long TimeoutSeconds;
        public double DistanceKm;

        /// <summary>The Haul <paramref name="sourceNodeId"/> offers now, or null. Only a demand at a node
        /// <paramref name="needHere"/> accepts is matched (null accepts any), and only one whose node has
        /// a station to deliver to.</summary>
        public static NexusHaulOffer For(string factionTag, string sourceNodeId, List<DemandEntry> demands,
                                         Func<string, bool> needHere, WorldModel world, Func<string, long> basePrice)
        {
            if (world == null || world.Graph == null || world.Tuning == null || demands == null || sourceNodeId == null)
                return null;
            List<DemandEntry> eligible = demands;
            if (needHere != null)
            {
                eligible = new List<DemandEntry>();
                for (int i = 0; i < demands.Count; i++)
                    if (demands[i].NodeId != null && needHere(demands[i].NodeId)) eligible.Add(demands[i]);
            }
            MaterialVector v;
            if (!OperationsManager.TryFindDemand(factionTag, sourceNodeId, eligible, world, out v)) return null;
            SpatialNode source, dest;
            if (!world.Graph.Nodes.TryGetValue(sourceNodeId, out source)
                || !world.Graph.Nodes.TryGetValue(v.NeedNodeId, out dest)
                || dest.StableStationId == 0)
                return null;

            FactionTuning tuning = world.Tuning;
            long qty = Math.Min(Math.Max(v.Quantity, 1L), int.MaxValue);
            double distanceKm = source.Position.DistanceTo(dest.Position);
            double scarcity = world.PriceOracle != null
                ? RowScarcity.ForOrder(world.PriceOracle, v.NeedNodeId, v.ItemKey, world.GetNodeInventory(v.NeedNodeId, v.ItemKey), qty)
                : 1.0;
            // Reuses the TransitTimeMins formula the NPC Haul convoy runs on, scaled up (a player is
            // not as direct as an abstract convoy) and floored so a short hop still gives reasonable time.
            long timeout = (long)Math.Max(
                tuning.HaulContractMinTimeoutMinutes * 60,
                tuning.TransitTimeMins(world.ZonesFor(source.Position, dest.Position)) * 60 * tuning.HaulContractTimeMultiplier);
            return new NexusHaulOffer
            {
                Node = sourceNodeId,
                Faction = factionTag,
                Need = v.NeedNodeId,
                NeedStation = dest.StableStationId,
                Item = v.ItemKey,
                Quantity = qty,
                BasePrice = basePrice != null ? basePrice(v.ItemKey) : 0,
                Scarcity = scarcity,
                KmPremium = (long)(distanceKm * tuning.HaulContractRewardPerKm),
                TimeoutSeconds = timeout,
                DistanceKm = distanceKm,
            };
        }
    }

    /// <summary>What a faction may still promise across contract rewards this window, as the authority
    /// reckons it after booking every promise it has been told of.</summary>
    public sealed class NexusContractBudget
    {
        public string Faction;
        /// <summary><see cref="long.MaxValue"/> when the faction is uncapped.</summary>
        public long Remaining;

        /// <summary>One contract's slice: <paramref name="remaining"/> less the promises made here and
        /// not yet acknowledged, times the per-row share. Mirrors the authority's own per-contract slice.</summary>
        public static long Slice(long remaining, long pending, double share)
        {
            if (remaining == long.MaxValue) return remaining;
            long left = Math.Max(0L, remaining - Math.Max(0L, pending));
            if (share <= 0 || share >= 1.0) return left;
            long slice = (long)(left * share);
            return slice > 0 ? slice : left;
        }
    }

    /// <summary>An Acquisition or Haul contract a player on an agent has accepted and not yet ended: the
    /// authority holds the (node, item) pair against its own haulers while it is.</summary>
    public sealed class NexusHeldDelivery
    {
        public long Contract;
        public string Faction;
        public string Node;
        public string Item;
    }

    /// <summary>
    /// Authority: which (faction, node, item) pairs players on agents hold, per agent. Each report
    /// replaces that agent's list; a pair is claimed when any agent first holds it and released when
    /// none does. Not persisted: an authority restart starts empty and the next report claims again.
    /// </summary>
    public sealed class NexusDeliveryClaims
    {
        private readonly Dictionary<byte, HashSet<string>> _byHome = new Dictionary<byte, HashSet<string>>();
        private readonly Dictionary<string, NexusHeldDelivery> _pair = new Dictionary<string, NexusHeldDelivery>(StringComparer.OrdinalIgnoreCase);

        private static string Key(NexusHeldDelivery d) { return d.Faction + "|" + d.Node + "|" + d.Item; }

        /// <summary>Replaces <paramref name="home"/>'s held list; fills the pairs newly held by any agent
        /// and those no agent holds any more.</summary>
        public void Report(byte home, IList<NexusHeldDelivery> held, List<NexusHeldDelivery> claimed,
                           List<NexusHeldDelivery> released)
        {
            var now = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (held != null)
                for (int i = 0; i < held.Count; i++)
                {
                    NexusHeldDelivery d = held[i];
                    if (d == null || d.Faction == null || d.Node == null || d.Item == null) continue;
                    string k = Key(d);
                    if (!now.Add(k)) continue;
                    if (!_pair.ContainsKey(k))
                    {
                        _pair[k] = d;
                        if (claimed != null) claimed.Add(d);
                    }
                }
            HashSet<string> before;
            _byHome.TryGetValue(home, out before);
            _byHome[home] = now;
            if (before == null) return;
            foreach (string k in before)
            {
                if (now.Contains(k) || HeldElsewhere(home, k)) continue;
                NexusHeldDelivery d;
                if (_pair.TryGetValue(k, out d))
                {
                    _pair.Remove(k);
                    if (released != null) released.Add(d);
                }
            }
        }

        private bool HeldElsewhere(byte home, string key)
        {
            foreach (KeyValuePair<byte, HashSet<string>> kv in _byHome)
                if (kv.Key != home && kv.Value.Contains(key)) return true;
            return false;
        }

        public int Count { get { return _pair.Count; } }
    }

    public enum NexusContractEventKind
    {
        None = 0,
        /// <summary>A Reinforce-via-Repair contract was finished: the faction pays the reinforce and
        /// the node is reinforced.</summary>
        RepairFinished = 1,
        /// <summary>An Acquisition contract was posted: its reward is promised against the faction's
        /// contract budget.</summary>
        AcquisitionPosted = 2,
        /// <summary>An Acquisition contract was finished: the items are credited to the node.</summary>
        AcquisitionFinished = 3,
        /// <summary>A Haul contract was posted: its reward is promised against the faction's budget.</summary>
        HaulPosted = 4,
        /// <summary>A Haul contract was finished: the items are credited to the need node.</summary>
        HaulFinished = 5,
    }

    /// <summary>A contract completion on an agent that the authority books exactly once.</summary>
    public sealed class NexusContractEvent : INexusSequenced
    {
        public long Seq;
        public NexusContractEventKind Kind;
        /// <summary>The SE contract id on the agent.</summary>
        public long Contract;
        public string Node;
        public string Faction;
        /// <summary>The item key the node is credited under; Acquisition only.</summary>
        public string Item;
        public long Quantity;
        /// <summary>The promised reward; <see cref="NexusContractEventKind.AcquisitionPosted"/> only.</summary>
        public long Reward;

        long INexusSequenced.Sequence { get { return Seq; } set { Seq = value; } }
    }

    /// <summary>A Guard bounty a player on an agent has accepted and not yet finished. The agent lists
    /// every one in each report.</summary>
    public sealed class NexusHeldBounty
    {
        /// <summary>The SE contract id on the agent.</summary>
        public long Contract;
        public string Fleet;
        /// <summary>The issuing faction's tag: the one that pays for the Guard the player did.</summary>
        public string Faction;
    }

    /// <summary>How a held bounty ended, decided by the authority. The agent finishes or fails the SE
    /// contract and stops listing it.</summary>
    public sealed class NexusBountyOutcome
    {
        public long Contract;
        /// <summary>True when the target fleet was destroyed; false when it resolved some other way.</summary>
        public bool Killed;
    }

    /// <summary>One bounty the authority books: the issuer pays the Guard cost.</summary>
    public struct NexusBountySettlement
    {
        public byte Home;
        public long Contract;
        public string Faction;
        public string Fleet;
    }

    /// <summary>
    /// The authority's side of Guard bounties held on agents.
    ///
    /// <para>The agent lists its accepted bounties whole in every report; nothing is sequenced. A
    /// fleet destroyed while a bounty on it is held settles that bounty at once: the issuer pays and
    /// the outcome is sent until the agent's list stops naming the contract. A fleet that is no longer
    /// pending and was not destroyed fails the bounty. A kill seen before the agent first lists the
    /// bounty is remembered for <see cref="KillMemory"/>, so a player who accepts and kills inside one
    /// report interval is still paid.</para>
    ///
    /// <para><b>Restarts.</b> Nothing is persisted. An agent that restarts loses its contract tracking
    /// and lists nothing, which drops its outcomes. An authority that restarts forgets its kills: a
    /// held bounty whose fleet is gone by then fails.</para>
    /// </summary>
    public sealed class NexusBountyLedger
    {
        public static readonly TimeSpan KillMemory = TimeSpan.FromMinutes(10);

        private sealed class Held
        {
            public NexusHeldBounty Bounty;
            public bool Decided;
            public bool Killed;
        }

        private readonly Dictionary<byte, Dictionary<long, Held>> _byHome = new Dictionary<byte, Dictionary<long, Held>>();
        private readonly Dictionary<string, DateTime> _killedUtc = new Dictionary<string, DateTime>(StringComparer.Ordinal);

        /// <summary>Bounties held over every agent.</summary>
        public int Count
        {
            get
            {
                int n = 0;
                foreach (Dictionary<long, Held> h in _byHome.Values) n += h.Count;
                return n;
            }
        }

        /// <summary>Takes one agent's held list whole and returns the bounties this settles.
        /// <paramref name="fleetPending"/> answers whether a fleet id is still in flight.</summary>
        public List<NexusBountySettlement> Report(byte home, IList<NexusHeldBounty> held,
                                                 Func<string, bool> fleetPending, DateTime nowUtc)
        {
            var settled = new List<NexusBountySettlement>();
            PruneKills(nowUtc);
            Dictionary<long, Held> before;
            _byHome.TryGetValue(home, out before);
            var after = new Dictionary<long, Held>();
            if (held != null)
            {
                for (int i = 0; i < held.Count; i++)
                {
                    NexusHeldBounty b = held[i];
                    if (b == null || b.Contract == 0 || string.IsNullOrEmpty(b.Fleet) || after.ContainsKey(b.Contract)) continue;
                    Held h;
                    if (before == null || !before.TryGetValue(b.Contract, out h) || h.Bounty.Fleet != b.Fleet)
                        h = new Held { Bounty = b };
                    after[b.Contract] = h;
                    if (h.Decided) continue;
                    if (_killedUtc.ContainsKey(b.Fleet)) Decide(home, h, true, settled);
                    else if (fleetPending != null && !fleetPending(b.Fleet)) Decide(home, h, false, settled);
                }
            }
            if (after.Count > 0) _byHome[home] = after;
            else _byHome.Remove(home);
            return settled;
        }

        /// <summary>The fleet's grid was destroyed. Returns the held bounties this settles.</summary>
        public List<NexusBountySettlement> Destroyed(string fleetId, DateTime nowUtc)
        {
            var settled = new List<NexusBountySettlement>();
            if (string.IsNullOrEmpty(fleetId)) return settled;
            _killedUtc[fleetId] = nowUtc;
            foreach (KeyValuePair<byte, Dictionary<long, Held>> home in _byHome)
                foreach (Held h in home.Value.Values)
                    if (!h.Decided && h.Bounty.Fleet == fleetId) Decide(home.Key, h, true, settled);
            return settled;
        }

        /// <summary>The outcomes owed to <paramref name="home"/>; null for none.</summary>
        public List<NexusBountyOutcome> OutcomesFor(byte home)
        {
            Dictionary<long, Held> held;
            if (!_byHome.TryGetValue(home, out held)) return null;
            List<NexusBountyOutcome> list = null;
            foreach (Held h in held.Values)
            {
                if (!h.Decided) continue;
                if (list == null) list = new List<NexusBountyOutcome>();
                list.Add(new NexusBountyOutcome { Contract = h.Bounty.Contract, Killed = h.Killed });
            }
            return list;
        }

        private static void Decide(byte home, Held h, bool killed, List<NexusBountySettlement> settled)
        {
            h.Decided = true;
            h.Killed = killed;
            if (killed)
                settled.Add(new NexusBountySettlement
                {
                    Home = home, Contract = h.Bounty.Contract, Faction = h.Bounty.Faction, Fleet = h.Bounty.Fleet,
                });
        }

        private void PruneKills(DateTime nowUtc)
        {
            if (_killedUtc.Count == 0) return;
            List<string> old = null;
            foreach (KeyValuePair<string, DateTime> kv in _killedUtc)
                if (nowUtc - kv.Value > KillMemory) (old ?? (old = new List<string>())).Add(kv.Key);
            if (old != null) foreach (string k in old) _killedUtc.Remove(k);
        }
    }
}
