using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// The magazines an armed fleet's grids are loaded from as they land in the world, one pool per
    /// fleet (its munitions id), shared by every spawn key the fleet lands under: a squadron's hulls,
    /// a later leg, and a fight site's waves. Kept by the host's spawner; SE-free so the sharing rules
    /// can be tested.
    ///
    /// <para><b>Each hull takes its share.</b> With the fleet's hull count known, a landing hull takes
    /// what is left divided by the hulls still to land, rounded up (<see cref="TakeShare"/>), so the
    /// four hulls a combat fleet flies in transit carry four shares of a twenty-hull load and the rest
    /// waits for the waves a fight site lands. With the count unknown a hull takes the whole pool.</para>
    ///
    /// <para><b>Never given out twice.</b> A pool is refreshed from the fleet's load only while no hull
    /// holds a share of it; while one does, a new spawn key joins the pool as it stands. When a hull's
    /// grids are read and closed (<see cref="HullGone"/>) the pool is dropped and its remainder goes,
    /// with what the grids held, into the despawn reading; the next spawn of the fleet takes that
    /// reading as its pool (<see cref="Stage"/>), so what is still aboard the hulls in the world is not
    /// handed out again.</para>
    /// </summary>
    public sealed class MunitionStaging
    {
        private readonly Dictionary<string, string> _idByKey = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Dictionary<string, Dictionary<string, long>> _pools =
            new Dictionary<string, Dictionary<string, long>>(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _hulls = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _holding = new Dictionary<string, int>(StringComparer.Ordinal);
        /// <summary>Pools staged from a despawn reading the fleet has not had applied yet.</summary>
        private readonly HashSet<string> _unapplied = new HashSet<string>(StringComparer.Ordinal);

        /// <summary>Stages <paramref name="id"/>'s magazines for the grids <paramref name="spawnKey"/>
        /// is about to land. The pool is <paramref name="reading"/> when one is given — what the
        /// fleet's closed grids left, read but not yet applied to the fleet — else the pool as it
        /// stands while any hull holds a share of it, else <paramref name="load"/> afresh.
        /// <paramref name="hulls"/> is the fleet's hull count (0 or 1 when unknown); the first known
        /// count is kept while hulls hold shares.</summary>
        public void Stage(string spawnKey, string id, IDictionary<string, long> load, int hulls,
                          IDictionary<string, long> reading = null)
        {
            if (string.IsNullOrEmpty(spawnKey) || string.IsNullOrEmpty(id) || (load == null && reading == null)) return;
            _idByKey[spawnKey] = id;
            int holding = HoldingOf(id);
            if (reading != null)
            {
                _pools[id] = new Dictionary<string, long>(reading, StringComparer.Ordinal);
                _unapplied.Add(id);
            }
            else if (_pools.ContainsKey(id) && holding > 0) { }
            else
            {
                _pools[id] = new Dictionary<string, long>(load, StringComparer.Ordinal);
                _unapplied.Remove(id);
                if (holding == 0) _hulls.Remove(id);
            }
            if (hulls > 1 && !_hulls.ContainsKey(id)) _hulls[id] = hulls;
        }

        /// <summary>The munitions id staged under <paramref name="spawnKey"/>, or null.</summary>
        public string IdOf(string spawnKey)
        {
            string id;
            return spawnKey != null && _idByKey.TryGetValue(spawnKey, out id) && _pools.ContainsKey(id) ? id : null;
        }

        /// <summary>The magazines not yet aboard any hull of <paramref name="id"/>, or null.</summary>
        public Dictionary<string, long> PoolOf(string id)
        {
            Dictionary<string, long> pool;
            return id != null && _pools.TryGetValue(id, out pool) ? pool : null;
        }

        /// <summary>The fleet's hull count the pool is shared by; 0 when unknown.</summary>
        public int HullsOf(string id)
        {
            int n;
            return id != null && _hulls.TryGetValue(id, out n) ? n : 0;
        }

        /// <summary>Hulls holding a share of <paramref name="id"/>'s pool now.</summary>
        public int HoldingOf(string id)
        {
            int n;
            return id != null && _holding.TryGetValue(id, out n) ? n : 0;
        }

        /// <summary>A landing hull's share, taken out of the pool: what is left over the hulls still
        /// to land, rounded up, or all of it when the hull count is unknown. Null when nothing is
        /// staged. Give back what did not fit with <see cref="Return"/>.</summary>
        public Dictionary<string, long> TakeShare(string id)
        {
            Dictionary<string, long> pool = PoolOf(id);
            if (pool == null) return null;
            int holding = HoldingOf(id);
            int hulls = HullsOf(id);
            long left = hulls > 1 ? Math.Max(1, hulls - holding) : 1;
            var share = new Dictionary<string, long>(StringComparer.Ordinal);
            var keys = new List<string>(pool.Keys);
            for (int i = 0; i < keys.Count; i++)
            {
                long have = pool[keys[i]];
                if (have <= 0) continue;
                long take = (have + left - 1) / left;
                share[keys[i]] = take;
                pool[keys[i]] = have - take;
            }
            _holding[id] = holding + 1;
            return share;
        }

        /// <summary>The despawn reading a pool was staged from, for the fleet to apply, while no hull holds
        /// a share of it: then the pool is the whole of what the fleet has, and the fleet must book what
        /// its closed grids spent even if no staged hull ever lands. Null otherwise, and once taken; the
        /// pool stays staged. With a hull holding a share, the pool's remainder reaches the fleet through
        /// that hull's own despawn reading instead.</summary>
        public Dictionary<string, long> TakeUnappliedReading(string id)
        {
            Dictionary<string, long> pool = PoolOf(id);
            if (pool == null || !_unapplied.Contains(id) || HoldingOf(id) > 0) return null;
            _unapplied.Remove(id);
            return new Dictionary<string, long>(pool, StringComparer.Ordinal);
        }

        /// <summary>Puts back into <paramref name="id"/>'s pool what a landing hull could not take.</summary>
        public void Return(string id, IDictionary<string, long> notTaken)
        {
            Dictionary<string, long> pool = PoolOf(id);
            if (pool == null || notTaken == null) return;
            foreach (KeyValuePair<string, long> kv in notTaken)
            {
                if (kv.Value <= 0) continue;
                long have;
                pool.TryGetValue(kv.Key, out have);
                pool[kv.Key] = have + kv.Value;
            }
        }

        /// <summary>A hull of <paramref name="id"/> was read and closed: it holds no share any more,
        /// and the pool is dropped — its remainder belongs to the despawn reading, which the next
        /// <see cref="Stage"/> takes back. The hull count is kept while other hulls hold shares.</summary>
        public void HullGone(string id)
        {
            if (id == null) return;
            int holding = HoldingOf(id);
            if (holding > 1) _holding[id] = holding - 1;
            else { _holding.Remove(id); _hulls.Remove(id); }
            DropPool(id);
        }

        /// <summary>Forgets <paramref name="id"/> entirely: its pool, its keys and its counts.</summary>
        public void Remove(string id)
        {
            if (id == null) return;
            DropPool(id);
            _hulls.Remove(id);
            _holding.Remove(id);
        }

        /// <summary>Every id with a pool staged.</summary>
        public ICollection<string> Ids { get { return _pools.Keys; } }

        private void DropPool(string id)
        {
            _pools.Remove(id);
            _unapplied.Remove(id);
            List<string> keys = null;
            foreach (KeyValuePair<string, string> kv in _idByKey)
                if (kv.Value == id) (keys ?? (keys = new List<string>())).Add(kv.Key);
            if (keys != null) for (int i = 0; i < keys.Count; i++) _idByKey.Remove(keys[i]);
        }
    }
}
