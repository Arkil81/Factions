using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// Momentum classes and which stories can run long (docs/news-broadcasts.md, Long-running stories).
    /// A class is relative to the story's subjects in slot order: <c>A-gaining</c> means <c>{A}</c>'s
    /// balance rose since the story's last publication.
    /// </summary>
    public static class NewsMomentum
    {
        public const string AGaining = "A-gaining";
        public const string BGaining = "B-gaining";
        public const string Stalemate = "stalemate";
        public const string ATiring = "A-tiring";
        public const string BTiring = "B-tiring";
        public const string BothExhausted = "both-exhausted";
        public const string Tightening = "tightening";
        public const string Holding = "holding";
        public const string Easing = "easing";
        public const string Worsening = "worsening";
        public const string Steady = "steady";
        public const string Abating = "abating";
        public const string Deepening = "deepening";
        public const string Stuck = "stuck";
        public const string Recovering = "recovering";

        /// <summary>Not a momentum class: marks a stage candidate whose story came down to its stage from
        /// a higher one, so the template says the story eased rather than that it escalated.</summary>
        public const string Eased = "eased";

        /// <summary>Whether a story of <paramref name="a"/> at <paramref name="stage"/> has a balance,
        /// and so can publish ongoing and turn-of-the-tide items: a border conflict (stage 2 and 3),
        /// war-weariness, a hoard, piracy, an insolvency.</summary>
        public static bool RunsLong(NewsArchetype a, int stage)
        {
            switch (a)
            {
                case NewsArchetype.Border: return stage >= 2;
                case NewsArchetype.WarWeary: return stage >= 1;
                case NewsArchetype.Hoard: return stage >= 1;
                case NewsArchetype.Piracy: return stage >= 1;
                case NewsArchetype.Insolvent: return stage >= 1;
                default: return false;
            }
        }

        /// <summary>+1, -1, or 0 inside <see cref="FactionTuning.NewsMomentumStalemate"/>.</summary>
        public static int Direction(double delta, FactionTuning t)
        {
            if (Math.Abs(delta) <= Math.Max(0.0, t.NewsMomentumStalemate)) return 0;
            return delta > 0 ? 1 : -1;
        }

        /// <summary>The class name for a direction of <paramref name="a"/>'s balance.</summary>
        public static string Class(NewsArchetype a, int direction)
        {
            switch (a)
            {
                case NewsArchetype.Border: return direction > 0 ? AGaining : direction < 0 ? BGaining : Stalemate;
                case NewsArchetype.WarWeary: return direction > 0 ? ATiring : direction < 0 ? BTiring : BothExhausted;
                case NewsArchetype.Hoard: return direction > 0 ? Tightening : direction < 0 ? Easing : Holding;
                case NewsArchetype.Piracy: return direction > 0 ? Worsening : direction < 0 ? Abating : Steady;
                case NewsArchetype.Insolvent: return direction > 0 ? Recovering : direction < 0 ? Deepening : Stuck;
                default: return null;
            }
        }

        /// <summary>The direction a class names: +1, -1, or 0 for a steady class or none.</summary>
        public static int DirectionOf(string cls)
        {
            switch (cls)
            {
                case AGaining: case ATiring: case Tightening: case Worsening: case Recovering: return 1;
                case BGaining: case BTiring: case Easing: case Abating: case Deepening: return -1;
                default: return 0;
            }
        }
    }

    /// <summary>
    /// The dwell half of a trend detector's hysteresis (docs/news-broadcasts.md, Trend stories): a stage
    /// change counts only once its target has held for <see cref="FactionTuning.NewsTrendDwellMinutes"/>,
    /// and a turn of the tide only once the flipped class has held for four times that. Both are
    /// <see cref="SustainedCondition{TKey}"/> runs keyed by story key and target, so a target that
    /// changes mid-dwell starts again.
    ///
    /// <para>Not persisted: after a restart the timers start over, which errs toward silence. Bounded:
    /// a key is tracked only while its target differs from the story's stage, and past
    /// <see cref="Cap"/> keys every timer is dropped.</para>
    /// </summary>
    public sealed class NewsTrendTracker
    {
        public const int Cap = 4096;

        private readonly Dictionary<string, int> _pendingStage = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _pendingTide = new Dictionary<string, string>(StringComparer.Ordinal);
        private SustainedCondition<string> _stage;
        private SustainedCondition<string> _tide;
        private double _dwellMinutes = double.NaN;
        private readonly double _stageFactor;

        /// <param name="stageDwellFactor">How many <see cref="FactionTuning.NewsTrendDwellMinutes"/> a
        /// stage change must hold; 1 by default. The tide's four dwells are not scaled.</param>
        public NewsTrendTracker(double stageDwellFactor = 1.0)
        {
            _stageFactor = stageDwellFactor > 0 ? stageDwellFactor : 1.0;
        }

        /// <summary>How long a stage change must hold: <see cref="FactionTuning.NewsTrendDwellMinutes"/>
        /// times the stage dwell factor.</summary>
        public TimeSpan StageDwell(FactionTuning t)
        {
            return TimeSpan.FromMinutes(Math.Max(0.0, t.NewsTrendDwellMinutes) * _stageFactor);
        }

        /// <summary>Keys with a stage change or a tide being timed.</summary>
        public int PendingCount { get { return _pendingStage.Count + _pendingTide.Count; } }

        private void Ensure(FactionTuning t)
        {
            double dwell = Math.Max(0.0, t.NewsTrendDwellMinutes);
            if (_stage != null && dwell == _dwellMinutes) return;
            // A changed dwell restarts every timer.
            _dwellMinutes = dwell;
            _stage = new SustainedCondition<string>(TimeSpan.FromMinutes(dwell * _stageFactor), StringComparer.Ordinal);
            _tide = new SustainedCondition<string>(TimeSpan.FromMinutes(dwell * 4.0), StringComparer.Ordinal);
            _pendingStage.Clear();
            _pendingTide.Clear();
        }

        /// <summary>
        /// The stage the story at <paramref name="key"/> is confirmed at after this sample: <paramref name="target"/>
        /// once it has differed from <paramref name="current"/> for the whole dwell, <paramref name="current"/>
        /// until then.
        /// </summary>
        public int Confirm(string key, int current, int target, DateTime now, FactionTuning t)
        {
            Ensure(t);
            int pending;
            bool has = _pendingStage.TryGetValue(key, out pending);
            if (target == current)
            {
                if (has) { _stage.Forget(StageId(key, pending)); _pendingStage.Remove(key); }
                return current;
            }
            if (has && pending != target) _stage.Forget(StageId(key, pending));
            _pendingStage[key] = target;
            if (!_stage.Observe(StageId(key, target), true, now)) return current;
            _pendingStage.Remove(key);
            return target;
        }

        /// <summary>
        /// True once a flipped momentum class <paramref name="cls"/> has held for four dwells. Pass null
        /// when there is no flip; that drops any tide being timed for the key.
        /// </summary>
        public bool HoldTide(string key, string cls, DateTime now, FactionTuning t)
        {
            Ensure(t);
            string pending;
            bool has = _pendingTide.TryGetValue(key, out pending);
            if (cls == null)
            {
                if (has) { _tide.Forget(TideId(key, pending)); _pendingTide.Remove(key); }
                return false;
            }
            if (has && !string.Equals(pending, cls, StringComparison.Ordinal)) _tide.Forget(TideId(key, pending));
            _pendingTide[key] = cls;
            if (!_tide.Observe(TideId(key, cls), true, now)) return false;
            _pendingTide.Remove(key);
            return true;
        }

        /// <summary>Drops every timer for <paramref name="key"/>.</summary>
        public void Forget(string key)
        {
            if (_stage == null) return;
            int stage;
            if (_pendingStage.TryGetValue(key, out stage)) { _stage.Forget(StageId(key, stage)); _pendingStage.Remove(key); }
            string cls;
            if (_pendingTide.TryGetValue(key, out cls)) { _tide.Forget(TideId(key, cls)); _pendingTide.Remove(key); }
        }

        /// <summary>Past <see cref="Cap"/> tracked keys, drops them all.</summary>
        public void Bound()
        {
            if (PendingCount <= Cap || _stage == null) return;
            _dwellMinutes = double.NaN;
            _stage = null;
            _pendingStage.Clear();
            _pendingTide.Clear();
        }

        private static string StageId(string key, int stage) { return key + "#" + stage; }
        private static string TideId(string key, string cls) { return key + "~" + cls; }
    }
}
