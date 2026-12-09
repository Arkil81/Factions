using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// <c>bank-policy</c>: the central bank's policy mode (<see cref="WorldModel.LastPolicyMode"/>, the
    /// value <see cref="CentralBankSnapshot.LastPolicyMode"/> reports) changing. Stage 1
    /// <c>expand</c>, 2 <c>hold</c>, 3 <c>contract</c>; one event story per change, read on the beat.
    ///
    /// <para>A new mode counts once it has held for four <see cref="FactionTuning.NewsTrendDwellMinutes"/>,
    /// so a money supply hovering at its target does not flip the story back and forth. The first mode
    /// read after the desk starts is the baseline and makes no story; the mode last announced is not
    /// persisted, so a change across a restart is not told.</para>
    /// </summary>
    public sealed class BankPolicyStoryDetector : INewsDetector
    {
        public const int Expand = 1;
        public const int Hold = 2;
        public const int Contract = 3;

        private string _announced;
        private string _pending;
        private DateTime _pendingSince;

        public string Name { get { return "bank-policy"; } }

        /// <summary>The stage a mode is told at; 0 for an empty or unknown mode.</summary>
        public static int StageOf(string mode)
        {
            switch (mode)
            {
                case "expand": return Expand;
                case "hold": return Hold;
                case "contract": return Contract;
                default: return 0;
            }
        }

        /// <summary>What the bank is doing, for the bank ranking's <c>{policy}</c> slot; null for an
        /// empty or unknown mode.</summary>
        public static string PolicyWords(string mode)
        {
            switch (StageOf(mode))
            {
                case Expand: return "expanding the money supply";
                case Hold: return "holding the money supply steady";
                case Contract: return "draining money from circulation";
                default: return null;
            }
        }

        public void Detect(NewsContext ctx, List<NewsCandidate> found)
        {
            if (!ctx.IsBeat || ctx.World == null) return;
            string mode = ctx.World.LastPolicyMode;
            int stage = StageOf(mode);
            if (stage == 0) return;
            if (_announced == null) { _announced = mode; return; }
            if (string.Equals(mode, _announced, StringComparison.Ordinal)) { _pending = null; return; }
            if (!string.Equals(mode, _pending, StringComparison.Ordinal)) { _pending = mode; _pendingSince = ctx.Now; }
            if ((ctx.Now - _pendingSince).TotalMinutes < Math.Max(0.0, ctx.Tuning.NewsTrendDwellMinutes) * 4.0) return;

            string from = _announced;
            _announced = mode;
            _pending = null;
            found.Add(new NewsCandidate
            {
                Archetype = NewsArchetype.BankPolicy,
                Kind = NewsCandidateKind.Event,
                Stage = stage,
                Subjects = new string[0],
                Magnitude = 0.8,
                Fact = "bank policy " + from + " -> " + mode,
                Origin = Name,
            });
        }
    }
}
