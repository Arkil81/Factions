using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>A node handed to <see cref="NeutralFaction"/>, and who held it.</summary>
    public struct NodeAbandonment
    {
        public string NodeId;
        public string PriorOwnerTag;
    }

    public sealed partial class WorldModel
    {
        /// <summary>The most abandonments held between two drains. A caller that never drains keeps
        /// only the latest ones.</summary>
        public const int RecentAbandonmentCap = 256;

        private readonly List<NodeAbandonment> _recentAbandonments = new List<NodeAbandonment>();

        /// <summary>Every node handed to UNKN since the last <see cref="ClearRecentAbandonments"/>,
        /// whatever handed it over: decay, an explicit withdraw, or the insolvency shed. Drained by
        /// <see cref="Resurgence.Step"/>. Not persisted.</summary>
        public IList<NodeAbandonment> RecentAbandonments { get { return _recentAbandonments; } }

        public void ClearRecentAbandonments() { _recentAbandonments.Clear(); }

        /// <summary>When <see cref="Resurgence"/> last ran a mutiny pass, by resurgent faction tag.
        /// Not persisted: the first pass after a boot only starts the clock.</summary>
        public readonly Dictionary<string, DateTime> MutinyPassUtc =
            new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);

        private void RecordAbandonment(string nodeId, string priorOwnerTag)
        {
            if (_recentAbandonments.Count >= RecentAbandonmentCap) _recentAbandonments.RemoveAt(0);
            _recentAbandonments.Add(new NodeAbandonment { NodeId = nodeId, PriorOwnerTag = priorOwnerTag });
        }

        /// <summary>Hands <paramref name="nodeId"/> to <paramref name="factionTag"/> whole, the way
        /// <see cref="RestoreNode"/> does: full hold, uncontested, inventory kept, the prior holder's
        /// hulls flown off on <paramref name="priorOwner"/>'s fleet list. Returns who held it, or null
        /// when nothing changed. Used by <see cref="Resurgence"/> for a mutiny and for abandoned
        /// ground that turns pirate.</summary>
        public string TurnNodeOver(string factionTag, string nodeId, FactionState priorOwner)
        {
            return TransferWhole(factionTag, nodeId, priorOwner);
        }

        /// <summary>Hands <paramref name="nodeId"/> to <paramref name="factionTag"/> with its garrison: as
        /// <see cref="TurnNodeOver"/>, but the hulls parked on it, whole and damaged, stay and change
        /// sides with it. Returns who held it, or null when nothing changed.</summary>
        public string TurnNodeOverWithGarrison(string factionTag, string nodeId)
        {
            string prior = TransferWhole(factionTag, nodeId, null, true);
            if (prior != null) Graph.Nodes[nodeId].AbandonedByTag = null;
            return prior;
        }
    }
}
