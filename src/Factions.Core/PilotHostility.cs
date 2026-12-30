using System;
using System.Collections.Generic;
using System.Globalization;

namespace Factions.Core
{
    /// <summary>
    /// The pilots an NPC faction holds as enemies for attacking it, whatever it thinks of their faction.
    /// A member of a player faction is judged by the faction's standing; an attack on the NPC's station
    /// or ship sets that aside for this one pilot until <see cref="Hold"/> has passed since the last one.
    /// What is an attack is <see cref="SelfDefenceFire"/>'s to say.
    ///
    /// <para>A pact partner whose Guards defend the attacked faction holds the pilot too, for as long as that
    /// faction does (<see cref="GuardSenders"/>).</para>
    ///
    /// <para>SE-free and in memory: a restart forgets it. Not thread-safe: the host locks.</para>
    ///
    /// <para>Provenance: FAC-748. Design: docs/player-progression.md, "Reputation and standing".</para>
    /// </summary>
    public sealed class PilotHostility
    {
        /// <summary>How long after an attack the pilot stays an enemy: as long as the station remembers it.</summary>
        public static readonly TimeSpan Hold = SelfDefenceFire.AttackMemory;

        /// <summary>One faction holding one pilot, until when.</summary>
        public struct Held
        {
            public long IdentityId;
            public string NpcTag;
            public DateTime Until;
        }

        private readonly Dictionary<string, Held> _until = new Dictionary<string, Held>(StringComparer.OrdinalIgnoreCase);

        public int Count { get { return _until.Count; } }

        /// <summary>The pilot attacked the faction now. True when they were not already held for it.</summary>
        public bool Mark(long identityId, string npcTag, DateTime nowUtc)
        {
            return MarkUntil(identityId, npcTag, nowUtc + Hold, nowUtc);
        }

        /// <summary>Holds the pilot until <paramref name="untilUtc"/>, or longer where they already are. True when they
        /// were not already held.</summary>
        public bool MarkUntil(long identityId, string npcTag, DateTime untilUtc, DateTime nowUtc)
        {
            if (identityId == 0 || string.IsNullOrEmpty(npcTag) || untilUtc <= nowUtc) return false;
            string key = Key(identityId, npcTag);
            Held held;
            bool fresh = !_until.TryGetValue(key, out held) || nowUtc >= held.Until;
            if (fresh || untilUtc > held.Until)
                _until[key] = new Held { IdentityId = identityId, NpcTag = npcTag, Until = untilUtc };
            return fresh;
        }

        public bool Holds(long identityId, string npcTag, DateTime nowUtc)
        {
            Held held;
            return _until.Count > 0 && npcTag != null && _until.TryGetValue(Key(identityId, npcTag), out held) && nowUtc < held.Until;
        }

        /// <summary>Every hold still running.</summary>
        public List<Held> Running(DateTime nowUtc)
        {
            var running = new List<Held>();
            foreach (Held h in _until.Values)
                if (nowUtc < h.Until) running.Add(h);
            return running;
        }

        /// <summary>The NPC pact partners of <paramref name="owner"/> with a Guard standing at one of its nodes or on
        /// its way there.</summary>
        public static List<string> GuardSenders(FactionState owner, IList<FactionState> states, SpatialGraph graph)
        {
            var senders = new List<string>();
            if (owner == null || states == null || graph == null) return senders;
            for (int i = 0; i < states.Count; i++)
            {
                FactionState s = states[i];
                if (s == null || s.IsPlayerFaction || !PartnerGuardMemory.InPact(s, owner)) continue;
                foreach (PendingFleetAction f in s.PendingFleets)
                {
                    SpatialNode node;
                    if (f.Kind != ActionKind.Guard || f.Intercepted || f.TargetNodeId == null
                        || !graph.Nodes.TryGetValue(f.TargetNodeId, out node)
                        || !string.Equals(node.OwnerFactionTag, owner.Tag, StringComparison.OrdinalIgnoreCase)) continue;
                    senders.Add(s.Tag);
                    break;
                }
            }
            return senders;
        }

        /// <summary>Drops what has run out.</summary>
        public void Prune(DateTime nowUtc)
        {
            if (_until.Count == 0) return;
            var over = new List<string>();
            foreach (KeyValuePair<string, Held> kv in _until)
                if (nowUtc >= kv.Value.Until) over.Add(kv.Key);
            for (int i = 0; i < over.Count; i++) _until.Remove(over[i]);
        }

        private static string Key(long identityId, string npcTag)
        {
            return identityId.ToString(CultureInfo.InvariantCulture) + "|" + npcTag;
        }
    }
}
