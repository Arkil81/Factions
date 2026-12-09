using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// What a faction keeps about a node, keyed by its id, that goes when the node is deleted.
    ///
    /// <para>A deleted node's id is free again (<see cref="SpatialGraph.Add"/> skips only ids still in
    /// the graph), so the next node minted can carry it. Anything left behind under that id would
    /// then describe a different place: a remembered station shows up on the map as the new node, a
    /// reinforce cooldown or raid refusal holds back a mission to it. Deleting the node deletes these
    /// records, memories included.</para>
    ///
    /// <para>Player scanner memories live in <see cref="PlayerKnowledgeStore"/>, which the host owns;
    /// it calls <see cref="PlayerKnowledgeStore.Forget"/> beside this.</para>
    /// </summary>
    public static class NodeRecords
    {
        /// <summary>Removes <paramref name="nodeId"/> from every faction's node-keyed records. Returns
        /// how many records went, across all factions.</summary>
        public static int Forget(IList<FactionState> states, string nodeId)
        {
            if (states == null || string.IsNullOrEmpty(nodeId)) return 0;
            int removed = 0;
            for (int i = 0; i < states.Count; i++)
            {
                FactionState s = states[i];
                if (s == null) continue;
                if (s.Knowledge.Forget(nodeId)) removed++;
                if (s.PatrolNodeCooldowns.Remove(nodeId)) removed++;
                if (s.ReinforceNodeCooldowns.Remove(nodeId)) removed++;
                if (s.ReinforcePresenceSeconds.Remove(nodeId)) removed++;
                if (s.ReinforceOptIn.Remove(nodeId)) removed++;
                if (s.ReinforceOptOut.Remove(nodeId)) removed++;
                if (s.PerceivedThreatBonusByNode.Remove(nodeId)) removed++;
                if (s.RaidRefusedUtc.Remove(nodeId)) removed++;
                removed += s.NestResponses.RemoveAll(r => r != null && r.NodeId == nodeId);
            }
            return removed;
        }

        /// <summary>Removes every faction's memory of <paramref name="nodeId"/> last seen before
        /// <paramref name="beforeUtc"/> (<see cref="FactionKnowledge.ForgetBefore"/>). For memories
        /// of a node deleted before <see cref="Forget"/> ran on deletion, whose id has since been
        /// minted again. Returns how many factions had one.</summary>
        public static int ForgetMemoriesBefore(IList<FactionState> states, string nodeId, DateTime beforeUtc)
        {
            if (states == null || string.IsNullOrEmpty(nodeId)) return 0;
            int removed = 0;
            for (int i = 0; i < states.Count; i++)
                if (states[i] != null && states[i].Knowledge.ForgetBefore(nodeId, beforeUtc)) removed++;
            return removed;
        }
    }
}
