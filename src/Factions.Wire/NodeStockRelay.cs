using System;

namespace Factions.Wire
{
    /// <summary>
    /// A Nexus agent's step on a store block's <see cref="WireMessageKind.NodeStockRequest"/> before
    /// it goes to the authority.
    ///
    /// <para>A store block asks by station id when the client's SE faction table maps its grid to a
    /// station, and by the grid's own entity id when it does not. That grid stands on the agent:
    /// the authority has never seen it, and its SE station record names whatever grid stands for the
    /// station there, if any. A grid id from an agent therefore resolves to no node on the authority,
    /// and the store shows no Withdraw or Deposit tab (FAC-541). The agent knows which node its own
    /// standing station grids belong to, so it names the node; the authority then resolves by node
    /// id, as it does for the node window, and still runs every gate itself.</para>
    /// </summary>
    public static class NodeStockRelay
    {
        /// <summary>The request to forward: <paramref name="request"/> with the node named when it
        /// asks by station or grid id alone and <paramref name="nodeForGrid"/> knows that id; the
        /// request unchanged otherwise, including when it is unreadable — the authority refuses
        /// those and says so. The station id is kept, so the authority's trace still shows what the
        /// block asked by.</summary>
        public static byte[] NameNode(byte[] request, Func<long, string> nodeForGrid)
        {
            long stationId;
            string nodeId;
            if (nodeForGrid == null || !FactionsWire.TryReadNodeStockRequest(request, out stationId, out nodeId))
                return request;
            if (!string.IsNullOrEmpty(nodeId) || stationId == 0L) return request;
            string node = nodeForGrid(stationId);
            return string.IsNullOrEmpty(node) ? request : FactionsWire.WriteNodeStockRequest(stationId, node);
        }
    }
}
