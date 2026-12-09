using System;
using System.Collections.Generic;
using Sandbox.Game.World;
using Torch.Commands;
using Torch.Commands.Permissions;
using VRage.Game.ModAPI;
using Factions.Core;

namespace Factions.Commands
{
    /// <summary>
    /// The chat half of a player faction buying a node from the NPC faction that holds it (FAC-566,
    /// FAC-656; docs/economy-territory.md → "Buying a node — the peaceful conquest"). Names a node by
    /// id, or takes the nearest one on the caller's map, at any distance; needs no client plugin.
    ///
    /// <para><b>Two verbs, as Expand.</b> A call without <c>confirm</c> quotes and remembers the price
    /// for the caller; only <c>confirm</c> charges, and only against that quote.</para>
    /// </summary>
    public class PlayerBuyNodeCommands : CommandModule
    {
        [Command("factions station buy", "Buy an NPC node on your map for your faction: !factions station buy [nodeId] [confirm]")]
        [Permission(MyPromoteLevel.None)]
        public void Buy(string first = null, string second = null)
        {
            if (string.Equals(first, "help", StringComparison.OrdinalIgnoreCase))
            {
                Context.Respond("!factions station buy [nodeId] quotes an NPC node on your map (the nearest one when no id is given);"
                                + " !factions station buy [nodeId] confirm buys it from your faction account. Leaders only for confirm.");
                return;
            }
            string nodeArg;
            bool commit;
            if (string.Equals(first, "confirm", StringComparison.OrdinalIgnoreCase) && string.IsNullOrEmpty(second))
            {
                nodeArg = null;
                commit = true;
            }
            else
            {
                nodeArg = string.IsNullOrEmpty(first) ? null : first;
                commit = string.Equals(second, "confirm", StringComparison.OrdinalIgnoreCase);
                if (!string.IsNullOrEmpty(second) && !commit)
                {
                    Context.Respond("Usage: !factions station buy [nodeId] (quote) or !factions station buy [nodeId] confirm (buy).");
                    return;
                }
            }

            MyFaction seFaction;
            FactionState buyer;
            string error;
            if (!PlayerCommandHelpers.TryResolveCallerSeFaction(Context, out seFaction, out buyer, out error))
            {
                Context.Respond(error);
                return;
            }

            FactionRuntime runtime = FactionsPlugin.Instance.Runtime;
            long playerIdentityId = PlayerCommandHelpers.CallerIdentity(Context);
            List<FactionKnowledge> knowledge = runtime.KnowledgeForPlayer(playerIdentityId);

            string nodeId;
            if (nodeArg != null)
            {
                nodeId = ResolveNodeId(runtime, nodeArg);
            }
            else
            {
                Vec3 posKm;
                if (!PlayerCommandHelpers.TryResolvePositionKm(Context, out posKm, out error))
                {
                    Context.Respond(error);
                    return;
                }
                SpatialNode node = runtime.NearestNodeForSale(posKm, seFaction.Tag, knowledge);
                if (node == null)
                {
                    Context.Respond("No node held by another faction is on your map. Name one: !factions station buy <nodeId>.");
                    return;
                }
                nodeId = node.Id;
            }

            if (!commit)
            {
                PlayerNodePurchaseResult quote = runtime.QuoteNodeForPlayer(
                    buyer, seFaction.Tag, playerIdentityId, seFaction.FactionId, nodeId, knowledge);
                Context.Respond(quote == null ? "Factions runtime not ready."
                    : NodePurchaseReplies.ChatQuote(seFaction.Tag, quote, NameOf(runtime, nodeId)));
                return;
            }

            string refusal = PlayerAuthority.SpendRefusal(playerIdentityId, seFaction.Tag);
            if (refusal != null) { Context.Respond(refusal); return; }

            PlayerNodePurchaseResult result = runtime.BuyNodeForPlayer(
                buyer, seFaction.Tag, playerIdentityId, seFaction.FactionId, nodeId, knowledge, null);
            Context.Respond(result == null ? "Factions runtime not ready." : NodePurchaseReplies.Result(seFaction.Tag, result, false));
        }

        /// <summary>The graph's own spelling of a typed node id ("n35" finds "N35"), or what was typed
        /// when nothing matches -- the purchase then answers it as not on the map.</summary>
        private static string ResolveNodeId(FactionRuntime runtime, string typed)
        {
            if (runtime.World == null || runtime.World.Graph.Nodes.ContainsKey(typed)) return typed;
            foreach (string id in runtime.World.Graph.Nodes.Keys)
                if (string.Equals(id, typed, StringComparison.OrdinalIgnoreCase)) return id;
            return typed;
        }

        private static string NameOf(FactionRuntime runtime, string nodeId)
        {
            SpatialNode n;
            return runtime.World != null && runtime.World.Graph.Nodes.TryGetValue(nodeId, out n) && n.StableStationId != 0
                ? n.DisplayName : null;
        }
    }
}
