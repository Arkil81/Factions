using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>What one <see cref="OwnFactionReputation.RunPass"/> did.</summary>
    public sealed class OwnFactionReputationPassResult
    {
        /// <summary>Member rows moved to the target.</summary>
        public int Written;
        /// <summary>Rows already at the target, sent again because a member arrived on this server.</summary>
        public int Resent;
        /// <summary>Former members' rows put back to the non-member value.</summary>
        public int Released;
    }

    /// <summary>
    /// Holds each player-faction member's SE reputation toward their <b>own</b> faction at one value.
    ///
    /// <para>SE offers a station contract only to a player whose reputation with the station's owner
    /// meets the contract type's <c>MinReputationRequirement</c>, on the client and again on the
    /// server, and does not ask whether the player is a member. A pair with no row reads as hostile and
    /// SE applies no gain toward a <c>PlayerMade</c> faction, so without this a member is refused most
    /// contracts at their own faction's stations.</para>
    ///
    /// <para>Every server of a cluster runs its own pass. Nexus carries a stored value to the other
    /// servers but not to the clients connected to them, so a row that is already right is still sent
    /// once for each member who arrives here. The writes are absolute, so several servers making the
    /// same one agree.</para>
    /// </summary>
    public sealed class OwnFactionReputation
    {
        private readonly IPersonalReputationField _field;
        private readonly Dictionary<string, PlayerFactionMember> _held =
            new Dictionary<string, PlayerFactionMember>(StringComparer.Ordinal);
        private readonly HashSet<string> _announced = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>Receives one line per change; null builds none.</summary>
        public Action<string> Trace;

        public OwnFactionReputation(IPersonalReputationField field)
        {
            if (field == null) throw new ArgumentNullException("field");
            _field = field;
        }

        private static string Key(long identityId, string tag)
        {
            return identityId + "|" + tag;
        }

        /// <summary>Takes over rows left at <paramref name="target"/> by an earlier session, so the next
        /// pass releases whoever is no longer a member. SE itself never gives a player that value toward
        /// a player faction: a relation change writes only its hostile or neutral middle.</summary>
        public void Adopt(IEnumerable<long> identities, IList<string> playerFactionTags, int target)
        {
            if (identities == null || playerFactionTags == null) return;
            foreach (long id in identities)
            {
                if (id == 0) continue;
                for (int i = 0; i < playerFactionTags.Count; i++)
                {
                    int value;
                    if (_field.TryRead(id, playerFactionTags[i], out value) && value == target)
                        _held[Key(id, playerFactionTags[i])] = new PlayerFactionMember(id, playerFactionTags[i]);
                }
            }
        }

        /// <param name="members">Every human member of every player faction.</param>
        /// <param name="online">Identities connected to this server.</param>
        /// <param name="target">The value a member holds toward their own faction.</param>
        /// <param name="released">The value a former member is put back to.</param>
        public OwnFactionReputationPassResult RunPass(IList<PlayerFactionMember> members, ICollection<long> online,
                                                      int target, int released)
        {
            var result = new OwnFactionReputationPassResult();
            var current = new HashSet<string>(StringComparer.Ordinal);

            if (members != null)
                for (int i = 0; i < members.Count; i++)
                {
                    PlayerFactionMember m = members[i];
                    if (m.IdentityId == 0 || string.IsNullOrEmpty(m.FactionTag)) continue;
                    string key = Key(m.IdentityId, m.FactionTag);
                    current.Add(key);

                    int value;
                    if (!_field.TryRead(m.IdentityId, m.FactionTag, out value)) continue;
                    _held[key] = m;
                    bool here = online != null && online.Contains(m.IdentityId);
                    if (!here) _announced.Remove(key);

                    if (value != target)
                    {
                        if (!_field.Write(m.IdentityId, m.FactionTag, target)) continue;
                        result.Written++;
                        if (here) _announced.Add(key);
                        Note("OWNREP_SET", m, value, target);
                    }
                    else if (here && !_announced.Contains(key))
                    {
                        if (!_field.Resend(m.IdentityId, m.FactionTag)) continue;
                        result.Resent++;
                        _announced.Add(key);
                        Note("OWNREP_RESEND", m, value, target);
                    }
                }

            var gone = new List<string>();
            foreach (string key in _held.Keys)
                if (!current.Contains(key)) gone.Add(key);
            foreach (string key in gone)
            {
                PlayerFactionMember m = _held[key];
                int value;
                // Gone with its faction, or already moved by someone else: nothing of ours to undo.
                if (_field.TryRead(m.IdentityId, m.FactionTag, out value) && value == target)
                {
                    if (!_field.Write(m.IdentityId, m.FactionTag, released)) continue;
                    result.Released++;
                    Note("OWNREP_RELEASE", m, value, released);
                }
                _held.Remove(key);
                _announced.Remove(key);
            }
            return result;
        }

        private void Note(string verb, PlayerFactionMember m, int from, int to)
        {
            Action<string> trace = Trace;
            if (trace != null)
                trace(verb + " identity=" + m.IdentityId + " faction=" + m.FactionTag + " value=" + from + " -> " + to);
        }
    }
}
