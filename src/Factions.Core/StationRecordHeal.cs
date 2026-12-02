using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>Which player-faction nodes have lost their SE station record.
    ///
    /// <para>Nexus <c>SaveSync</c> rebuilds every shard from the controller's one stored checkpoint on
    /// each load and keeps a shard's own <c>Stations</c> list only for factions that are not
    /// <c>PlayerMade</c>. A player faction's list is therefore whatever the shard that published last
    /// held, so a record that existed on one shard only is dropped the first time another shard
    /// publishes after it. The node keeps its <see cref="SpatialNode.StableStationId"/>, and the
    /// materialiser then refuses it for good: no faction holds that station.</para>
    ///
    /// <para>The authority rebuilds each such record from its node, and the snapshot mirror carries it
    /// to every agent, so every shard publishes a checkpoint holding it. Player factions only: an NPC
    /// faction's list is kept per shard, and a record missing there may be one a purge removed on
    /// purpose.</para>
    ///
    /// <para>Provenance: FAC-556.</para></summary>
    public static class StationRecordHeal
    {
        /// <summary>Nodes owned by a player faction whose <see cref="SpatialNode.StableStationId"/> no
        /// faction holds, in id order so a log over them reads the same every run.</summary>
        public static List<SpatialNode> MissingPlayerRecords(IEnumerable<SpatialNode> nodes,
            Func<string, bool> isPlayerFaction, Func<long, bool> isHeld)
        {
            var missing = new List<SpatialNode>();
            if (nodes == null || isPlayerFaction == null || isHeld == null) return missing;
            foreach (SpatialNode n in nodes)
            {
                if (n == null || n.StableStationId == 0 || string.IsNullOrEmpty(n.OwnerFactionTag)) continue;
                if (string.IsNullOrEmpty(n.StationPrefabId)) continue;
                if (!isPlayerFaction(n.OwnerFactionTag)) continue;
                if (isHeld(n.StableStationId)) continue;
                missing.Add(n);
            }
            missing.Sort((a, b) => string.CompareOrdinal(a.Id, b.Id));
            return missing;
        }
    }
}
