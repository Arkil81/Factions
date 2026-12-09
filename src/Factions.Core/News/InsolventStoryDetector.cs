using System;
using System.Collections.Generic;
using System.Globalization;

namespace Factions.Core
{
    /// <summary>
    /// <c>insolvent</c>: a faction's treasury pinned at the insolvency floor. Headroom is the treasury
    /// above <see cref="FactionTuning.InsolvencyFloor"/>, measured in <see cref="FactionTuning.SeedTreasury"/>
    /// (a new faction's starting capital; the span from the floor to <see cref="FactionTuning.ReserveTreasury"/>
    /// when that is unset). Stage 1 <i>in trouble</i> at a headroom of <see cref="Enter"/> of it or less,
    /// which with the shipped tuning is a treasury at zero or below; it resolves (<i>recovered</i>) only
    /// once the headroom reaches <see cref="Exit"/> of it.
    ///
    /// <para>Player factions are not read (a player faction's money is its members' business), nor
    /// resurgent ones (pirates are poor by design).</para>
    ///
    /// <para>It runs long. The balance is the headroom as a share of the recovery headroom, 0 when
    /// pinned and 1 when recovered: <i>recovering</i>, <i>stuck</i>, <i>deepening</i>.</para>
    /// </summary>
    public sealed class InsolventStoryDetector : TrendStoryDetector
    {
        /// <summary>Headroom, as a share of the seed treasury, at or below which a faction is in
        /// trouble.</summary>
        public const double Enter = 0.05;
        /// <summary>Headroom share at which it has recovered.</summary>
        public const double Exit = 0.5;

        /// <summary>The enter and exit headrooms, in credits above the floor; false when the tuning
        /// gives no scale.</summary>
        public static bool Thresholds(FactionTuning t, out double enter, out double exit)
        {
            double scale = t.SeedTreasury > 0 ? t.SeedTreasury : (double)t.ReserveTreasury - t.InsolvencyFloor;
            enter = Enter * scale;
            exit = Exit * scale;
            return scale > 0;
        }

        public override string Name { get { return "insolvent"; } }
        public override NewsArchetype Archetype { get { return NewsArchetype.Insolvent; } }

        /// <summary>Whether a faction's money is a story: an NPC that is not resurgent.</summary>
        public static bool Reads(FactionState s, FactionTuning t)
        {
            return s != null && !s.IsPlayerFaction && !Resurgence.IsResurgent(s.Tag, t);
        }

        protected override void Sample(NewsContext ctx, List<NewsCandidate> found)
        {
            FactionTuning t = ctx.Tuning;
            var read = new List<FactionState>();
            foreach (FactionState s in Active(ctx)) if (Reads(s, t)) read.Add(s);
            var eligible = new HashSet<string>(StringComparer.Ordinal);
            for (int i = 0; i < read.Count; i++) eligible.Add(read[i].Tag);
            CloseIneligible(ctx, eligible.Contains);

            double enter, exit;
            if (!Thresholds(t, out enter, out exit)) return;

            for (int i = 0; i < read.Count; i++)
            {
                string tag = read[i].Tag;
                double headroom = (double)ctx.World.GetTreasury(tag) - t.InsolvencyFloor;
                string key = NewsArchetypes.StoryKey(Archetype, new[] { tag });
                NewsStoryDoc story = ctx.Stories.Get(key);
                int current = story != null && story.IsOpen ? story.Stage : 0;
                int target = current >= 1 ? (headroom >= exit ? 0 : 1) : (headroom <= enter ? 1 : 0);
                if (target == 0 && current == 0 && story == null) { Tracker.Forget(key); continue; }

                double balance = Math.Max(0.0, Math.Min(2.0, headroom / exit));
                Track(ctx, found, new[] { tag }, target, balance, (kind, stage) => new NewsCandidate
                {
                    Subjects = new[] { tag },
                    Magnitude = kind == NewsCandidateKind.Resolved ? 0.6 : 0.6 + 0.4 * (1.0 - MathUtil.Clamp01(headroom / enter)),
                    Fact = "insolvent " + tag + " headroom=" + headroom.ToString("0", CultureInfo.InvariantCulture)
                           + " enter=" + enter.ToString("0", CultureInfo.InvariantCulture)
                           + " exit=" + exit.ToString("0", CultureInfo.InvariantCulture),
                });
            }
        }
    }
}
