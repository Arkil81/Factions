using System;
using System.Collections.Generic;
using Factions.Core;
using Factions.Wire;

namespace Factions
{
    /// <summary>
    /// A player faction giving up a node it owns: <c>!factions station abandon</c>, the station
    /// window's Abandon button and the <c>factions abandon</c> bridge verb all land here. The commit
    /// is the brain's own Withdraw sequence (<see cref="PlayerNodeAbandonment"/> → <c>Withdraw</c>, then
    /// <see cref="RenameAbandonedStation"/> and <see cref="LogShipEvacuations"/>), so a node a player
    /// gives up is handled exactly as one the brain, the insolvency shed or decay gives up. Every
    /// manager that keeps per-node state (holds, standing orders, rosters, the build queue, the store)
    /// already re-checks ownership each pass for those paths, so nothing extra is torn down here.
    /// Design: docs/economy-territory.md → Abandoning a node.
    /// </summary>
    public sealed partial class FactionRuntime
    {
        /// <summary>Without <paramref name="confirm"/>, what abandoning <paramref name="nodeId"/> would
        /// take and leave, followed by <paramref name="confirmCommand"/> when given; changes nothing.
        /// With it, abandons the node and says what happened. The caller has already checked the
        /// player may command <paramref name="owner"/> (<see cref="PlayerAuthority.SpendRefusal"/>) for
        /// the confirm.</summary>
        public string AbandonNodeForPlayer(FactionState owner, string nodeId, bool confirm, string confirmCommand)
        {
            if (_world == null) return "Factions is not ready.";
            if (!confirm)
            {
                NodeAbandonPlan preview = PlayerNodeAbandonment.Plan(_world, owner, nodeId);
                if (!preview.Ok) return preview.Refusal;
                string text = NodeAbandonText.Preview(NodeAbandonReport.FactsOf(preview));
                return string.IsNullOrEmpty(confirmCommand) ? text : text + "\nTo abandon it: " + confirmCommand;
            }

            NodeAbandonPlan plan = PlayerNodeAbandonment.Commit(_world, owner, nodeId);
            if (!plan.Ok) return plan.Refusal;

            SpatialNode node = plan.Node;
            NodeAbandonOutcome outcome = NodeAbandonReport.Outcome(node.Id, _world.ShipEvacuations);
            _log.Write("t" + _simTick + " " + NodeAbandonReport.LogLine(owner.Tag, plan, outcome));
            string reply = NodeAbandonReport.Reply(plan, outcome);
            RenameAbandonedStation(node.Id);
            LogShipEvacuations();
            Flush();
            return reply;
        }

        /// <summary>Bridge verb <c>factions abandon &lt;tag&gt; &lt;nodeId&gt; [confirm]</c>: the player
        /// abandon for a player faction, without a player, so it can be exercised headless. An NPC
        /// faction is refused: what it gives up is its brain's decision.</summary>
        public string AdminAbandonNode(string tag, string nodeId, bool confirm)
        {
            if (_world == null) return "abandon: no session loaded.";
            FactionState owner = FindFaction(tag);
            if (owner == null) return "abandon: no faction '" + tag + "' on the roster.";
            if (!owner.IsPlayerFaction)
                return "abandon: " + owner.Tag + " is run by the simulation; its brain decides what it gives up.";
            return "abandon: " + AbandonNodeForPlayer(owner, nodeId, confirm,
                "factions abandon " + owner.Tag + " " + nodeId + " confirm");
        }
    }
}
