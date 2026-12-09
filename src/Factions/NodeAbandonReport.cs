using System;
using System.Collections.Generic;
using Factions.Core;
using Factions.Wire;

namespace Factions
{
    /// <summary>Where the ships of an abandoned node went, read from the evacuations Core recorded.</summary>
    internal struct NodeAbandonOutcome
    {
        /// <summary>Hulls flown off the node.</summary>
        public int Flown;
        /// <summary>Hulls that could reach no node of the faction and stayed.</summary>
        public int Stranded;
        /// <summary>The nodes they fly to, in ordinal order.</summary>
        public string[] Destinations;
    }

    /// <summary>
    /// The words and the log line of a player abandon (<see cref="FactionRuntime.AbandonNodeForPlayer"/>).
    /// SE-free and linked into the test project, so the preview, the reply and the log line are
    /// checked against a real <see cref="NodeAbandonPlan"/> without a server.
    /// </summary>
    internal static class NodeAbandonReport
    {
        /// <summary>The plan in <see cref="NodeAbandonText"/>'s terms, so the chat preview and the
        /// station window's confirm say the same thing. One stock line more than the preview names
        /// is passed, so it can say there are more.</summary>
        internal static NodeAbandonFacts FactsOf(NodeAbandonPlan plan)
        {
            int shown = Math.Min(plan.Stock.Count, NodeAbandonText.TopStockShown + 1);
            var top = new KeyValuePair<string, long>[shown];
            for (int i = 0; i < shown; i++) top[i] = plan.Stock[i];
            var caps = new KeyValuePair<string, int>[plan.Capabilities.Count];
            for (int i = 0; i < caps.Length; i++)
                caps[i] = new KeyValuePair<string, int>(plan.Capabilities[i].Key.ToString(), plan.Capabilities[i].Value);
            return new NodeAbandonFacts
            {
                NodeId = plan.Node.Id,
                Name = plan.Node.StableStationId != 0 ? plan.Node.DisplayName : null,
                Hulls = plan.Hulls,
                DamagedHulls = plan.DamagedHulls,
                OtherNodes = plan.OtherNodes,
                StockUnits = plan.StockUnits,
                TopStock = top,
                Capabilities = caps,
                Builds = plan.Builds,
            };
        }

        /// <summary>Sums the evacuations off <paramref name="nodeId"/> in
        /// <paramref name="evacuations"/>. Call before the host drains them.</summary>
        internal static NodeAbandonOutcome Outcome(string nodeId, IList<ShipEvacuation> evacuations)
        {
            var outcome = new NodeAbandonOutcome();
            var destinations = new SortedSet<string>(StringComparer.Ordinal);
            for (int i = 0; evacuations != null && i < evacuations.Count; i++)
            {
                ShipEvacuation e = evacuations[i];
                if (!string.Equals(e.FromNodeId, nodeId, StringComparison.Ordinal)) continue;
                if (e.ToNodeId == null) outcome.Stranded += e.Count;
                else { outcome.Flown += e.Count; destinations.Add(e.ToNodeId); }
            }
            outcome.Destinations = new string[destinations.Count];
            destinations.CopyTo(outcome.Destinations);
            return outcome;
        }

        /// <summary><c>NODE_ABANDONED_BY_PLAYER &lt;tag&gt; node=&lt;id&gt; hulls= flown= stranded=
        /// stock_left= caps= builds=</c>, without the tick prefix.</summary>
        internal static string LogLine(string tag, NodeAbandonPlan plan, NodeAbandonOutcome outcome)
        {
            return "NODE_ABANDONED_BY_PLAYER " + tag + " node=" + plan.Node.Id
                   + " hulls=" + (plan.Hulls + plan.DamagedHulls) + " flown=" + outcome.Flown
                   + " stranded=" + outcome.Stranded + " stock_left=" + plan.StockUnits
                   + " caps=" + plan.Capabilities.Count + " builds=" + plan.Builds;
        }

        /// <summary>What the player is told once the node is gone. Built from the plan taken before
        /// the station was renamed, so it names the station as the player knew it.</summary>
        internal static string Reply(NodeAbandonPlan plan, NodeAbandonOutcome outcome)
        {
            var lines = new List<string>();
            lines.Add(PlaceOf(plan.Node) + " is abandoned: it is UNKN's now, a derelict anyone may claim.");
            if (outcome.Flown > 0)
                lines.Add((outcome.Flown == 1 ? "1 ship is" : outcome.Flown + " ships are") + " flying to "
                          + string.Join(", ", outcome.Destinations) + ".");
            if (outcome.Stranded > 0)
                lines.Add((outcome.Stranded == 1 ? "1 ship" : outcome.Stranded + " ships")
                          + " could not reach any of your nodes and stayed with it.");
            var left = new List<string>();
            if (plan.StockUnits > 0) left.Add(UiText.Number(plan.StockUnits) + " stock units");
            if (plan.Capabilities.Count > 0)
                left.Add(plan.Capabilities.Count + (plan.Capabilities.Count == 1 ? " capability" : " capabilities"));
            if (plan.Builds > 0) left.Add(plan.Builds + (plan.Builds == 1 ? " queued build" : " queued builds"));
            if (left.Count > 0) lines.Add("Left on it: " + string.Join(", ", left.ToArray()) + ".");
            return string.Join("\n", lines.ToArray());
        }

        private static string PlaceOf(SpatialNode node)
        {
            return node.StableStationId != 0 && !string.IsNullOrEmpty(node.DisplayName)
                   && !string.Equals(node.DisplayName, node.Id, StringComparison.OrdinalIgnoreCase)
                ? node.DisplayName + " (" + node.Id + ")"
                : node.Id;
        }
    }
}
