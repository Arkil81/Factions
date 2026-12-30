using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// What each faction thinks of each other, posted by <see cref="Diplomacy.Drift"/> as it computes it.
    /// A brain holds only its own <see cref="FactionState.Relations"/>; an act whose effect is on the other
    /// side's view of it (a gift) is aimed from here. A copy, so a reader never holds another faction's state.
    /// </summary>
    public sealed class StandingBoard
    {
        private readonly Dictionary<string, Dictionary<string, double>> _rows =
            new Dictionary<string, Dictionary<string, double>>(StringComparer.Ordinal);
        private readonly HashSet<string> _leaderHeld = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>Replaces <paramref name="holder"/>'s row with its standings as they are now.</summary>
        public void Post(FactionState holder)
        {
            if (holder == null || holder.Tag == null) return;
            Dictionary<string, double> row;
            if (!_rows.TryGetValue(holder.Tag, out row))
            {
                row = new Dictionary<string, double>(StringComparer.Ordinal);
                _rows[holder.Tag] = row;
            }
            else row.Clear();
            foreach (KeyValuePair<string, double> kv in holder.Relations) row[kv.Key] = kv.Value;
            if (Diplomacy.HoldsLeaderStance(holder)) _leaderHeld.Add(holder.Tag); else _leaderHeld.Remove(holder.Tag);
        }

        /// <summary>True when <paramref name="holderTag"/> is a faction whose stance is its leader's and that
        /// stance toward <paramref name="towardTag"/> is below <paramref name="line"/>: a declared war that
        /// stands until the leader ends it.</summary>
        public bool LeaderStanceBelow(string holderTag, string towardTag, double line)
        {
            double standing;
            return holderTag != null && _leaderHeld.Contains(holderTag)
                && TryGet(holderTag, towardTag, out standing) && standing < line;
        }

        /// <summary>The standing <paramref name="holderTag"/> holds toward <paramref name="towardTag"/>.
        /// False when the holder has posted nothing yet; a posted holder with no entry reads 0, as
        /// <see cref="FactionState.RelationTo"/> does.</summary>
        public bool TryGet(string holderTag, string towardTag, out double standing)
        {
            standing = 0.0;
            Dictionary<string, double> row;
            if (holderTag == null || towardTag == null || !_rows.TryGetValue(holderTag, out row)) return false;
            row.TryGetValue(towardTag, out standing);
            return true;
        }

        /// <summary>The player factions that have posted: those whose stance is their leader's.</summary>
        public IEnumerable<string> LeaderHeld { get { return _leaderHeld; } }

        public void Clear() { _rows.Clear(); _leaderHeld.Clear(); }
    }
}
