using System;
using System.Collections.Generic;
using Factions.Core;

namespace Factions
{
    /// <summary>
    /// Agent: the contract boards of this server's Factions stations. The authority prices the offers
    /// and decides how an accepted one ends; this server posts them, lists what its players hold, and
    /// finishes or fails the SE contract on the authority's word. See <see cref="NexusBountyLedger"/>.
    /// </summary>
    internal sealed class AgentContracts : FactionContractStrategy.IAgentContractSource
    {
        /// <summary>Offers older than this are not posted: the authority has stopped replying.</summary>
        public static readonly TimeSpan OfferLife = TimeSpan.FromSeconds(10);

        private static readonly NLog.Logger Log = NLog.LogManager.GetLogger(FactionsPlugin.PluginName);

        private readonly Func<AgentHands> _hands;
        private readonly Func<FactionTuning> _tuning;
        private readonly HashSet<string> _registeredTags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, NexusBountyOffer> _offers =
            new Dictionary<string, NexusBountyOffer>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, NexusRepairOffer> _repairs =
            new Dictionary<string, NexusRepairOffer>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, List<NexusAcquisitionOffer>> _acquisitions =
            new Dictionary<string, List<NexusAcquisitionOffer>>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, NexusHaulOffer> _hauls =
            new Dictionary<string, NexusHaulOffer>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, long> _budgets = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        private DateTime _offersUtc;
        private readonly NexusOutbox<NexusContractEvent> _events = new NexusOutbox<NexusContractEvent>();

        public AgentContracts(Func<AgentHands> hands, Func<FactionTuning> tuning)
        {
            _hands = hands;
            _tuning = tuning;
        }

        /// <summary>The set the wrapped strategies hold: the authority's registry, refreshed from each snapshot.</summary>
        public HashSet<string> RegisteredTags { get { return _registeredTags; } }

        public FactionTuning Tuning { get { return _tuning(); } }

        public void RefreshTags()
        {
            AgentHands hands = _hands();
            if (hands != null) hands.CopyRegistryTags(_registeredTags);
        }

        public string NodeIdForStation(long stationId)
        {
            AgentHands hands = _hands();
            return hands != null ? hands.NodeIdForStation(stationId) : null;
        }

        public NexusBountyOffer BountyOffer(string nodeId)
        {
            if (nodeId == null || DateTime.UtcNow - _offersUtc > OfferLife) return null;
            NexusBountyOffer offer;
            return _offers.TryGetValue(nodeId, out offer) ? offer : null;
        }

        public NexusRepairOffer RepairOffer(string nodeId)
        {
            if (nodeId == null || DateTime.UtcNow - _offersUtc > OfferLife) return null;
            NexusRepairOffer offer;
            return _repairs.TryGetValue(nodeId, out offer) ? offer : null;
        }

        public void RepairFinished(long contractId, string factionTag, string nodeId)
        {
            _events.Add(new NexusContractEvent
            {
                Kind = NexusContractEventKind.RepairFinished, Contract = contractId, Node = nodeId, Faction = factionTag,
            });
        }

        public List<NexusAcquisitionOffer> AcquisitionOffers(string nodeId)
        {
            if (nodeId == null || DateTime.UtcNow - _offersUtc > OfferLife) return null;
            List<NexusAcquisitionOffer> offers;
            return _acquisitions.TryGetValue(nodeId, out offers) ? offers : null;
        }

        /// <summary>The authority's remaining budget for the faction, less the rewards promised here
        /// and not yet acknowledged, times the per-row share. Zero once the budget is stale or unknown:
        /// no offer is posted against a budget the authority has not stated.</summary>
        public long ContractRewardSlice(string factionTag)
        {
            long remaining;
            if (factionTag == null || DateTime.UtcNow - _offersUtc > OfferLife || !_budgets.TryGetValue(factionTag, out remaining))
                return 0;
            long pending = 0;
            List<NexusContractEvent> events = _events.Pending();
            if (events != null)
                foreach (NexusContractEvent e in events)
                    if ((e.Kind == NexusContractEventKind.AcquisitionPosted || e.Kind == NexusContractEventKind.HaulPosted)
                        && string.Equals(e.Faction, factionTag, StringComparison.OrdinalIgnoreCase))
                        pending += e.Reward;
            FactionTuning tuning = Tuning;
            return NexusContractBudget.Slice(remaining, pending, tuning != null ? tuning.BudgetMaxSharePerRow : 1.0);
        }

        public NexusHaulOffer HaulOffer(string nodeId)
        {
            if (nodeId == null || DateTime.UtcNow - _offersUtc > OfferLife) return null;
            NexusHaulOffer offer;
            return _hauls.TryGetValue(nodeId, out offer) ? offer : null;
        }

        public void DeliveryPosted(bool haul, long contractId, string factionTag, string nodeId, long reward)
        {
            _events.Add(new NexusContractEvent
            {
                Kind = haul ? NexusContractEventKind.HaulPosted : NexusContractEventKind.AcquisitionPosted,
                Contract = contractId, Node = nodeId, Faction = factionTag, Reward = reward,
            });
        }

        public void DeliveryFinished(bool haul, long contractId, string factionTag, string nodeId, string itemKey, long quantity)
        {
            _events.Add(new NexusContractEvent
            {
                Kind = haul ? NexusContractEventKind.HaulFinished : NexusContractEventKind.AcquisitionFinished,
                Contract = contractId, Node = nodeId, Faction = factionTag, Item = itemKey, Quantity = quantity,
            });
        }

        /// <summary>Contract completions not yet acknowledged, for the report; null for none.</summary>
        public List<NexusContractEvent> PendingEvents() { return _events.Pending(); }

        /// <summary>Takes the reply's offers whole, drops the acknowledged events, and carries out its
        /// outcomes.</summary>
        public void Apply(NexusStationReply reply, DateTime nowUtc)
        {
            if (reply == null) return;
            _offers.Clear();
            if (reply.Bounties != null)
                foreach (NexusBountyOffer o in reply.Bounties)
                    if (o != null && o.Node != null) _offers[o.Node] = o;
            _repairs.Clear();
            if (reply.Repairs != null)
                foreach (NexusRepairOffer o in reply.Repairs)
                    if (o != null && o.Node != null) _repairs[o.Node] = o;
            _acquisitions.Clear();
            if (reply.Acquisitions != null)
                foreach (NexusAcquisitionOffer o in reply.Acquisitions)
                {
                    if (o == null || o.Node == null || o.Item == null) continue;
                    List<NexusAcquisitionOffer> list;
                    if (!_acquisitions.TryGetValue(o.Node, out list)) _acquisitions[o.Node] = list = new List<NexusAcquisitionOffer>();
                    list.Add(o);
                }
            _hauls.Clear();
            if (reply.Hauls != null)
                foreach (NexusHaulOffer o in reply.Hauls)
                    if (o != null && o.Node != null && o.Item != null) _hauls[o.Node] = o;
            _budgets.Clear();
            if (reply.ContractBudgets != null)
                foreach (NexusContractBudget b in reply.ContractBudgets)
                    if (b != null && b.Faction != null) _budgets[b.Faction] = b.Remaining;
            _offersUtc = nowUtc;
            _events.Ack(reply.ContractsThrough);
            if (reply.BountyOutcomes == null) return;
            foreach (NexusBountyOutcome outcome in reply.BountyOutcomes)
                if (FactionContractStrategy.ApplyBountyOutcome(outcome))
                    Log.Info("NEXUS_BOUNTY_OUTCOME contract=" + outcome.Contract + " killed=" + outcome.Killed);
        }
    }
}
