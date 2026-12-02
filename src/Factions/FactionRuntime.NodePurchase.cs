using System;
using Factions.Core;
using Sandbox.Game.World;
using VRage.Game;

namespace Factions
{
    /// <summary>
    /// A player faction buying a node from the NPC faction that holds it, and the operator giving one
    /// away. Design: docs/economy-territory.md → "Buying a node — the peaceful conquest". The price,
    /// the refusals and the charge are Core's (<see cref="PlayerNodePurchaseService"/>); this half finds
    /// the node the player is standing at and moves the SE station with the model owner.
    /// </summary>
    public sealed partial class FactionRuntime
    {
        private PlayerNodePurchaseService _nodePurchase;

        private PlayerNodePurchaseService NodePurchase
        {
            get
            {
                if (_nodePurchase == null && _world != null)
                    _nodePurchase = new PlayerNodePurchaseService(_world, _economy, msg => _log.Write("t" + _simTick + " " + msg));
                return _nodePurchase;
            }
        }

        /// <summary>The node held by some other faction nearest <paramref name="posKm"/> within
        /// <see cref="FactionTuning.NodePurchaseRadiusKm"/>, or null. Unowned and derelict ground is
        /// skipped: it is claimed, not bought.</summary>
        public SpatialNode NodeForSaleNear(Vec3 posKm, string buyerTag)
        {
            if (_world == null) return null;
            double radius = Math.Max(0.0, _world.Tuning.NodePurchaseRadiusKm);
            SpatialNode best = null;
            double bestKm = double.MaxValue;
            foreach (SpatialNode n in _world.Graph.Nodes.Values)
            {
                if (n.OwnerFactionTag == null || NeutralFaction.IsClaimable(n.OwnerFactionTag)
                    || string.Equals(n.OwnerFactionTag, buyerTag, StringComparison.OrdinalIgnoreCase)) continue;
                double km = n.Position.DistanceTo(posKm);
                if (km <= radius && km < bestKm) { best = n; bestKm = km; }
            }
            return best;
        }

        private PlayerNodePurchaseRequest PurchaseRequest(FactionState buyer, string buyerTag, long playerIdentityId,
                                                          long factionIdentityId, string nodeId)
        {
            SpatialNode node;
            string owner = nodeId != null && _world.Graph.Nodes.TryGetValue(nodeId, out node) ? node.OwnerFactionTag : null;
            return new PlayerNodePurchaseRequest
            {
                FactionTag = buyerTag,
                Buyer = buyer,
                FactionIdentityId = factionIdentityId,
                PlayerIdentityId = playerIdentityId,
                NodeId = nodeId,
                Seller = owner != null ? FindFaction(owner) : null,
            };
        }

        /// <summary>The price of <paramref name="nodeId"/> to the player's faction, remembered for the
        /// player when it is for sale. Charges nothing.</summary>
        public PlayerNodePurchaseResult QuoteNodeForPlayer(FactionState buyer, string buyerTag, long playerIdentityId,
                                                           long factionIdentityId, string nodeId)
        {
            if (NodePurchase == null) return null;
            return NodePurchase.Quote(PurchaseRequest(buyer, buyerTag, playerIdentityId, factionIdentityId, nodeId));
        }

        /// <summary>Buys <paramref name="nodeId"/> against the player's standing quote. On success the
        /// station is renamed into the buyer's identity, the seller's evacuating hulls are logged, and
        /// the change of hands is written out.</summary>
        public PlayerNodePurchaseResult BuyNodeForPlayer(FactionState buyer, string buyerTag, long playerIdentityId,
                                                         long factionIdentityId, string nodeId)
        {
            if (NodePurchase == null) return null;
            PlayerNodePurchaseResult result = NodePurchase.Commit(
                PurchaseRequest(buyer, buyerTag, playerIdentityId, factionIdentityId, nodeId),
                () => EnsurePlayerFactionRegistered(buyerTag, factionIdentityId));
            if (result == null || !result.Ok) return result;

            FactionState owner = FindFaction(buyerTag);
            if (owner != null) RenameStationForNewOwner(nodeId, owner, "STATION_SOLD");
            LogShipEvacuations();
            Flush();
            return result;
        }

        /// <summary>The roster state for <paramref name="tag"/>, registering an SE player faction that
        /// is not on the roster yet. Null for an unknown tag or an SE NPC faction the roster lacks.
        /// A roster faction the simulation runs comes back as it is; a caller acting for a player
        /// checks <see cref="FactionState.IsPlayerFaction"/>.</summary>
        internal FactionState FindOrRegisterPlayerFaction(string tag)
        {
            FactionState existing = FindFaction(tag);
            if (existing != null) return existing;
            if (string.IsNullOrEmpty(tag) || MySession.Static == null || MySession.Static.Factions == null) return null;
            MyFaction se = MySession.Static.Factions.TryGetFactionByTag(tag);
            if (se == null || se.FactionType != MyFactionTypes.PlayerMade) return null;
            return EnsurePlayerFactionRegistered(se.Tag, se.FactionId);
        }
    }
}
