using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// What the engine reads between two steps that it cannot read off state: the decisions the brains
    /// chose. The caller reports each one with <see cref="OnDecision"/> where it calls
    /// <see cref="FactionBrain.Think"/>, as <see cref="NewsInputs"/> is fed; <see cref="ShockEngine.Step"/>
    /// consumes and clears it.
    ///
    /// <para>Bounded: counts per faction, at most <see cref="TagCap"/> factions, so an engine that is
    /// never stepped cannot grow it without limit.</para>
    /// </summary>
    public sealed class ShockInputs
    {
        public const int TagCap = 256;

        private readonly Dictionary<string, int[]> _decisions = new Dictionary<string, int[]>(StringComparer.Ordinal);
        private int _total;

        /// <summary>One decision by <paramref name="tag"/>.</summary>
        public void OnDecision(string tag, ActionKind kind)
        {
            if (string.IsNullOrEmpty(tag)) return;
            int k = (int)kind;
            if (k < 0 || k >= ActionKinds.Count) return;
            int[] counts;
            if (!_decisions.TryGetValue(tag, out counts))
            {
                if (_decisions.Count >= TagCap) return;
                counts = new int[ActionKinds.Count];
                _decisions[tag] = counts;
            }
            counts[k]++;
            _total++;
        }

        /// <summary>Decisions reported since the last <see cref="Clear"/>, per tag, indexed by
        /// <see cref="ActionKind"/>.</summary>
        public IEnumerable<KeyValuePair<string, int[]>> Decisions { get { return _decisions; } }

        /// <summary>Decisions reported since the last <see cref="Clear"/>.</summary>
        public int Total { get { return _total; } }

        public bool IsEmpty { get { return _total == 0; } }

        public void Clear()
        {
            _decisions.Clear();
            _total = 0;
        }
    }

    /// <summary>The <see cref="ActionKind"/> value range, for arrays indexed by kind.</summary>
    public static class ActionKinds
    {
        /// <summary>One past the largest declared <see cref="ActionKind"/> value.</summary>
        public static readonly int Count = ComputeCount();

        private static int ComputeCount()
        {
            int max = 0;
            foreach (ActionKind k in Enum.GetValues(typeof(ActionKind)))
                if ((int)k > max) max = (int)k;
            return max + 1;
        }
    }
}
