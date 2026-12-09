using System;
using System.Collections.Generic;
using System.Globalization;

namespace Factions.Core
{
    /// <summary>
    /// <c>piracy</c>: raids by pirate factions inside <see cref="FactionTuning.NewsTrendWindowHours"/>,
    /// counted by <see cref="NewsTallies"/> from the step's events (a raid landed, a raid stopped, a convoy
    /// looted, a convoy that got away). A pirate is a resurgent faction or one whose personality hunts
    /// fleets (<see cref="Personalities.HuntsFleets"/>). One story for the whole system, keyed
    /// <c>piracy</c>.
    ///
    /// <para>Stage 1 <i>rising</i> at <see cref="Enter"/> raids in the window; it resolves
    /// (<i>subsiding</i>) below <see cref="Exit"/>, crediting as <c>{A}</c> the faction that stopped the
    /// most pirate raids from the window it opened on until it closed, when one did and it is a nameable
    /// NPC that is not itself a pirate (ties to the lower tag). The credit is counted in memory, so a story open across
    /// a restart credits only what was stopped since.</para>
    ///
    /// <para>It runs long. The balance is the window's raid count over <see cref="Scale"/>, so against
    /// its value at the last publication one raid more or less is the steady class and seven is a strong
    /// move: <i>worsening</i>, <i>steady</i>, <i>abating</i>.</para>
    /// </summary>
    public sealed class PiracyStoryDetector : TrendStoryDetector
    {
        /// <summary>Raids in the window that open the story.</summary>
        public const int Enter = 4;
        /// <summary>The story resolves below this many raids in the window: once a whole window has
        /// passed without one.</summary>
        public const int Exit = 1;
        /// <summary>Raids per unit of balance.</summary>
        public const double Scale = 64.0;

        private readonly Dictionary<string, int> _stops = new Dictionary<string, int>(StringComparer.Ordinal);
        private DateTime _countedTo;
        private bool _counting;

        public override string Name { get { return "piracy"; } }
        public override NewsArchetype Archetype { get { return NewsArchetype.Piracy; } }

        /// <summary>Whether <paramref name="tag"/> raids as a pirate: resurgent, or a fleet hunter.</summary>
        public static bool IsPirate(NewsContext ctx, string tag)
        {
            if (string.IsNullOrEmpty(tag)) return false;
            if (Resurgence.IsResurgent(tag, ctx.Tuning)) return true;
            FactionState s = ctx.State(tag);
            return s != null && Personalities.HuntsFleets(s.PersonalityId);
        }

        protected override void Sample(NewsContext ctx, List<NewsCandidate> found)
        {
            double window = Math.Max(0.0, ctx.Tuning.NewsTrendWindowHours);
            Func<string, bool> pirate = tag => IsPirate(ctx, tag);
            int raids = ctx.Tallies != null ? ctx.Tallies.RaidsBy(pirate, ctx.Now, window) : 0;

            string[] none = new string[0];
            string key = NewsArchetypes.StoryKey(Archetype, none);
            NewsStoryDoc story = ctx.Stories.Get(key);
            int current = story != null && story.IsOpen ? story.Stage : 0;
            int target = current >= 1 ? (raids >= Exit ? 1 : 0) : (raids >= Enter ? 1 : 0);
            // Raids stopped while the story is open, toward the resolution's credit: the whole window on
            // the first beat it is seen open, then what was stopped since the last beat.
            if (current > 0 && ctx.Tallies != null)
            {
                ctx.Tallies.StopsBetween(pirate, _counting ? _countedTo : ctx.Now.AddHours(-window), ctx.Now, _stops);
                _counting = true;
            }
            else
            {
                _stops.Clear();
                _counting = false;
            }
            _countedTo = ctx.Now;
            if (target == 0 && current == 0 && story == null) { Tracker.Forget(key); return; }

            Track(ctx, found, none, target, raids / Scale, (kind, stage) =>
            {
                string[] subjects = none;
                if (kind == NewsCandidateKind.Resolved)
                {
                    string defender = Credited(ctx);
                    if (defender != null) subjects = new[] { defender };
                }
                return new NewsCandidate
                {
                    Subjects = subjects,
                    Magnitude = kind == NewsCandidateKind.Resolved ? 0.6 : Past(raids, Enter, Enter * 3),
                    Fact = "piracy raids=" + raids.ToString(CultureInfo.InvariantCulture)
                           + " window_h=" + window.ToString("0.#", CultureInfo.InvariantCulture)
                           + (subjects.Length > 0 ? " credited=" + subjects[0] : ""),
                };
            });
        }

        /// <summary>The faction that stopped the most raids while the story was open, among nameable
        /// NPCs that are not pirates; ties to the lower tag; null when none did.</summary>
        private string Credited(NewsContext ctx)
        {
            string best = null;
            int most = 0;
            foreach (KeyValuePair<string, int> kv in _stops)
            {
                if (!ctx.IsNameable(kv.Key) || ctx.IsPlayerFaction(kv.Key) || IsPirate(ctx, kv.Key)) continue;
                if (kv.Value > most || (kv.Value == most && string.CompareOrdinal(kv.Key, best) < 0))
                {
                    best = kv.Key;
                    most = kv.Value;
                }
            }
            return best;
        }
    }
}
