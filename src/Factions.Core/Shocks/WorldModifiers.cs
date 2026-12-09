using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>One channel's stacked value at one scope, as <see cref="WorldModifiers.Rebuild"/> takes it.</summary>
    public struct ShockModifierValue
    {
        public ShockChannel Channel;
        public ShockScope Scope;
        /// <summary>A factor for a multiplicative channel, an offset for an additive one.</summary>
        public double Value;

        public ShockModifierValue(ShockChannel channel, ShockScope scope, double value)
        {
            Channel = channel;
            Scope = scope;
            Value = value;
        }
    }

    /// <summary>
    /// The temporary factors shocks lay on the simulation (docs/world-shocks.md, Modifiers), read by a
    /// seam as <c>effective = base × world.Modifiers.Factor(channel, scope)</c> (or
    /// <c>base + Factor</c> for an additive channel).
    ///
    /// <para><b>Identity unless armed and populated.</b> In dry mode, with no engine attached, with
    /// nothing active, or after <see cref="Clear"/>, every channel at every scope reads
    /// <see cref="ShockChannels.Identity"/>, so a world with this object is the world without it. That
    /// read is one flag check. Nothing here is written into <see cref="FactionState"/>,
    /// <see cref="WorldModel"/>, a ledger or <see cref="FactionTuning"/>.</para>
    ///
    /// <para>The table is rebuilt once per engine beat, not per read. A read is one dictionary lookup
    /// for the exact (channel, scope) asked; a scope the table does not hold reads identity.</para>
    /// </summary>
    public sealed partial class WorldModifiers
    {
        /// <summary>The shared always-identity instance a world holds when no engine is attached.
        /// <see cref="SetArmed"/> and <see cref="Rebuild"/> on it do nothing.</summary>
        public static readonly WorldModifiers Identity = new WorldModifiers(true);

        private readonly bool _frozen;
        private readonly Dictionary<Key, double> _table = new Dictionary<Key, double>();
        private bool _armed;
        private bool _live;

        public WorldModifiers() : this(false) { }

        private WorldModifiers(bool frozen) { _frozen = frozen; }

        /// <summary>True when the modifier class is armed. False in dry mode, whatever the table holds.</summary>
        public bool Armed { get { return _armed; } }

        /// <summary>True when every read answers identity.</summary>
        public bool IsIdentity { get { return !_live; } }

        /// <summary>Entries in the table, armed or not.</summary>
        public int Count { get { return _table.Count; } }

        /// <summary>
        /// The factor (multiplicative channel) or offset (additive channel) in force for
        /// <paramref name="channel"/> at exactly <paramref name="scope"/>;
        /// <see cref="ShockChannels.Identity"/> when nothing applies.
        /// </summary>
        public double Factor(ShockChannel channel, ShockScope scope)
        {
            if (!_live) return ShockChannels.Identity(channel);
            double v;
            return _table.TryGetValue(new Key(channel, scope), out v) ? v : ShockChannels.Identity(channel);
        }

        /// <summary>
        /// The value in force for <paramref name="channel"/> at a reader that sits in several scopes at
        /// once (a node, its owner and its body): the values at each scope stacked as
        /// <see cref="Rebuild"/> stacks them (factors multiply, offsets sum) and clamped to the
        /// channel's band, so two shocks reaching one reader through different scopes still stay
        /// inside the band. <see cref="ShockChannels.Identity"/> when nothing applies.
        /// </summary>
        public double Combined(ShockChannel channel, ShockScope a, ShockScope b, ShockScope c)
        {
            double id = ShockChannels.Identity(channel);
            if (!_live) return id;
            bool additive = ShockChannels.IsAdditive(channel);
            double v = id;
            int hits = 0;
            double x;
            if (_table.TryGetValue(new Key(channel, a), out x)) { v = additive ? v + x : v * x; hits++; }
            if (_table.TryGetValue(new Key(channel, b), out x)) { v = additive ? v + x : v * x; hits++; }
            if (_table.TryGetValue(new Key(channel, c), out x)) { v = additive ? v + x : v * x; hits++; }
            return hits == 0 ? id : ShockChannels.Clamp(channel, v);
        }

        /// <summary>Arms or disarms the modifier class. Disarmed, every read is identity at once.</summary>
        public void SetArmed(bool armed)
        {
            if (_frozen) return;
            _armed = armed;
            _live = _armed && _table.Count > 0;
        }

        /// <summary>
        /// Replaces the table with <paramref name="values"/>. Values on one channel and scope stack:
        /// factors multiply, offsets sum, and the result is clamped to the channel's band
        /// (<see cref="ShockChannels.Clamp"/>). An entry that stacks to identity is dropped.
        /// </summary>
        public void Rebuild(IEnumerable<ShockModifierValue> values)
        {
            if (_frozen) return;
            _table.Clear();
            if (values != null)
            {
                foreach (ShockModifierValue m in values)
                {
                    if (double.IsNaN(m.Value) || double.IsInfinity(m.Value)) continue;
                    var key = new Key(m.Channel, m.Scope);
                    double prev;
                    bool additive = ShockChannels.IsAdditive(m.Channel);
                    if (_table.TryGetValue(key, out prev)) _table[key] = additive ? prev + m.Value : prev * m.Value;
                    else _table[key] = m.Value;
                }
                var keys = new List<Key>(_table.Keys);
                foreach (Key k in keys)
                {
                    double v = ShockChannels.Clamp(k.Channel, _table[k]);
                    if (v == ShockChannels.Identity(k.Channel)) _table.Remove(k);
                    else _table[k] = v;
                }
            }
            _live = _armed && _table.Count > 0;
        }

        /// <summary>Empties the table; every read is identity at once.</summary>
        public void Clear()
        {
            if (_frozen) return;
            _table.Clear();
            _live = false;
        }

        /// <summary>The table's entries, for the bridge verb and the dashboard. Order unspecified.</summary>
        public List<ShockModifierValue> Snapshot()
        {
            var list = new List<ShockModifierValue>(_table.Count);
            foreach (KeyValuePair<Key, double> kv in _table)
                list.Add(new ShockModifierValue(kv.Key.Channel, kv.Key.Scope, kv.Value));
            return list;
        }

        private struct Key : IEquatable<Key>
        {
            public readonly ShockChannel Channel;
            public readonly ShockScope Scope;

            public Key(ShockChannel channel, ShockScope scope)
            {
                Channel = channel;
                Scope = scope;
            }

            public bool Equals(Key other) { return Channel == other.Channel && Scope.Equals(other.Scope); }
            public override bool Equals(object obj) { return obj is Key && Equals((Key)obj); }
            public override int GetHashCode() { unchecked { return (int)Channel * 7919 + Scope.GetHashCode(); } }
        }
    }
}
