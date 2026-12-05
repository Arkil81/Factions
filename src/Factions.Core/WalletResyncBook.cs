using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// The SE accounts whose balance changed within <see cref="Window"/>, for the host to re-send to
    /// clients when one connects (FAC-608). SE's client applies a balance change as a delta and
    /// dereferences a null account when it refuses one -- an account it does not hold, or a debit its
    /// copy cannot cover -- so a client that missed changes while switching shards crashes on the next
    /// debit. Re-sending the accounts that moved recently brings its copies back to the server's.
    ///
    /// <para>Thread-safe: SE raises balance changes on whichever thread wrote the balance.</para>
    /// </summary>
    public sealed class WalletResyncBook
    {
        private readonly object _gate = new object();
        private readonly Dictionary<long, DateTime> _changed = new Dictionary<long, DateTime>();
        private readonly List<long> _expired = new List<long>();

        public WalletResyncBook(TimeSpan window)
        {
            if (window <= TimeSpan.Zero) throw new ArgumentOutOfRangeException("window");
            Window = window;
        }

        /// <summary>How long a change keeps its account in the resync set.</summary>
        public TimeSpan Window { get; private set; }

        /// <summary>Notes that <paramref name="owner"/>'s balance changed at <paramref name="nowUtc"/>.</summary>
        public void Record(long owner, DateTime nowUtc)
        {
            if (owner == 0) return;
            lock (_gate) _changed[owner] = nowUtc;
        }

        /// <summary>Fills <paramref name="into"/> with every account that changed within the window
        /// before <paramref name="nowUtc"/>, oldest change first, and forgets the rest.</summary>
        public void Recent(DateTime nowUtc, List<long> into)
        {
            into.Clear();
            lock (_gate)
            {
                _expired.Clear();
                foreach (KeyValuePair<long, DateTime> kv in _changed)
                {
                    if (nowUtc - kv.Value > Window) _expired.Add(kv.Key);
                    else into.Add(kv.Key);
                }
                foreach (long owner in _expired) _changed.Remove(owner);
                into.Sort((a, b) => _changed[a].CompareTo(_changed[b]));
            }
        }

        /// <summary>Accounts held, expired or not.</summary>
        public int Count
        {
            get { lock (_gate) return _changed.Count; }
        }
    }
}
