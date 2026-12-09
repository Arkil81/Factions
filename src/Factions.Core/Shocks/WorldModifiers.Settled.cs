using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// Settled trait offsets: the permanent half of a succession (docs/world-shocks.md, Acts). Unlike the
    /// temporary table they are not gated on the modifier class: an act once performed stays when the engine
    /// is disarmed. Only <see cref="EffectivePersonality.Resolve(Personality,string,WorldModifiers)"/> reads
    /// them; no seam does, so <see cref="WorldModifiers.IsIdentity"/> ignores them.
    /// </summary>
    public sealed partial class WorldModifiers
    {
        private readonly Dictionary<string, double[]> _settled = new Dictionary<string, double[]>(StringComparer.Ordinal);

        /// <summary>True when any faction holds a settled trait offset.</summary>
        public bool HasSettled { get { return _settled.Count > 0; } }

        /// <summary>True when <paramref name="tag"/> holds a settled trait offset.</summary>
        public bool HasSettledFor(string tag)
        {
            return tag != null && _settled.Count > 0 && _settled.ContainsKey(tag);
        }

        /// <summary>The settled offset on <paramref name="trait"/> of <paramref name="tag"/>; 0 when none.</summary>
        public double Settled(string tag, PersonalityTrait trait)
        {
            double[] v;
            int i = (int)trait;
            return tag != null && _settled.TryGetValue(tag, out v) && i >= 0 && i < v.Length ? v[i] : 0.0;
        }

        /// <summary>Sets the settled offset on <paramref name="trait"/> of <paramref name="tag"/>, clamped to
        /// the <see cref="ShockChannel.TraitDelta"/> band. A faction whose every offset is 0 is dropped.</summary>
        public void SetSettled(string tag, PersonalityTrait trait, double offset)
        {
            if (_frozen || tag == null || double.IsNaN(offset) || double.IsInfinity(offset)) return;
            int i = (int)trait;
            if (i < 0 || i >= EffectivePersonality.Traits.Length) return;
            double[] v;
            if (!_settled.TryGetValue(tag, out v))
            {
                v = new double[EffectivePersonality.Traits.Length];
                _settled[tag] = v;
            }
            v[i] = ShockChannels.Clamp(ShockChannel.TraitDelta, offset);
            foreach (double x in v) if (x != 0) return;
            _settled.Remove(tag);
        }

        /// <summary>A copy of every faction's settled offsets, indexed by <see cref="PersonalityTrait"/>,
        /// tags in ordinal order.</summary>
        public SortedDictionary<string, double[]> SettledSnapshot()
        {
            var copy = new SortedDictionary<string, double[]>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, double[]> kv in _settled) copy[kv.Key] = (double[])kv.Value.Clone();
            return copy;
        }

        /// <summary>Drops every settled offset.</summary>
        public void ClearSettled()
        {
            if (_frozen) return;
            _settled.Clear();
        }
    }
}
