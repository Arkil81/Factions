using System;
using System.Collections.Generic;
using System.Globalization;

namespace Factions.Core
{
    /// <summary>
    /// The quiet floor's standing stories (docs/news-broadcasts.md, The budget): rankings read off
    /// current state, made only on a beat when nothing has been published for
    /// <see cref="FactionTuning.NewsQuietHours"/> (<see cref="NewsContext.QuietFloorDue"/>). Each is a
    /// <see cref="NewsArchetype.Ranking"/> candidate of kind <see cref="NewsCandidateKind.Standing"/>
    /// whose stage names the ranking, and whose story key carries that name.
    /// <list type="table">
    /// <item><term>1 landholder</term><description>the faction holding the most stations</description></item>
    /// <item><term>2 wealthiest</term><description>the faction with the deepest treasury</description></item>
    /// <item><term>3 rivals</term><description>the NPC pair with the lowest mean standing, below hostile</description></item>
    /// <item><term>4 partners</term><description>the NPC pair with the highest mean standing, above the ally edge, or in a pact</description></item>
    /// <item><term>5 bank</term><description>the central bank's policy mode</description></item>
    /// </list>
    /// <para><b>A ranking repeats only when its answer changed.</b> Each candidate carries its answer
    /// (<see cref="NewsCandidate.Answer"/>: the leader, the pair, the mode); a ranking whose answer equals
    /// the one it last published (<see cref="NewsContext.Rankings"/>) makes no candidate, and none is made
    /// within <see cref="FactionTuning.NewsRefreshHours"/> of its last publication whatever the answer.
    /// A quiet floor with nothing changed stays silent.</para>
    /// <para><b>Ties.</b> A leader tied with others (at most <see cref="MaxTied"/>, and not the whole
    /// roster) is no change: a tied ranking that has published before makes no candidate. One that has
    /// never published names the tied leader with the lowest tag, its <c>{rank}</c> slot reading
    /// <i>among the ...</i>, so the wording stays true. The pair rankings take the first pair in tag order
    /// at the extreme.</para>
    /// Every candidate is marked <see cref="NewsCandidate.QuietFloor"/>: the desk publishes at most one
    /// per beat, a queued ongoing item of an open long-running story first, and drops the rest at the end
    /// of the beat.
    /// </summary>
    public sealed class RankingStoryDetector : INewsDetector
    {
        public const int Landholder = 1;
        public const int Wealthiest = 2;
        public const int Rivals = 3;
        public const int Partners = 4;
        public const int Bank = 5;
        /// <summary>Most leaders a landholder or wealthiest ranking may name as tied.</summary>
        public const int MaxTied = 3;
        /// <summary>Appended to the answer of a ranking first published while tied, so a later sole
        /// leader reads as a change.</summary>
        public const string TiedMark = "~tied";

        public string Name { get { return "ranking"; } }

        /// <summary>The ranking's name for a stage, used in the story key: <c>ranking-landholder|IMPR</c>.</summary>
        public static string KindName(int stage)
        {
            switch (stage)
            {
                case Landholder: return "landholder";
                case Wealthiest: return "wealthiest";
                case Rivals: return "rivals";
                case Partners: return "partners";
                case Bank: return "bank";
                default: return stage.ToString(CultureInfo.InvariantCulture);
            }
        }

        public void Detect(NewsContext ctx, List<NewsCandidate> found)
        {
            if (!ctx.QuietFloorDue) return;
            List<FactionState> active = TrendStoryDetector.Active(ctx);
            if (active.Count < 2) return;

            // Largest landholder and wealthiest.
            Leaders(ctx, found, active, Landholder, s => ctx.NodeCount(s.Tag), 2, 0.9,
                "the system's largest landholder", "among the system's largest landholders");
            Leaders(ctx, found, active, Wealthiest, s => ctx.World.GetTreasury(s.Tag), 1, 0.8,
                "the wealthiest faction in the system", "among the wealthiest factions in the system");

            // Rivals and partners: NPC pairs only, by mean standing.
            FactionTuning t = ctx.Tuning;
            FactionState ra = null, rb = null, pa = null, pb = null;
            double low = t.HostileRelationThreshold, high = t.AllyRelationThreshold;
            bool bands = high > low;
            for (int i = 0; i < active.Count; i++)
            {
                if (!StandingStoryDetector.Reads(active[i], t)) continue;
                for (int j = i + 1; j < active.Count; j++)
                {
                    if (!StandingStoryDetector.Reads(active[j], t)) continue;
                    double mean = StandingStoryDetector.Mean(active[i], active[j]);
                    if (bands && mean < low) { low = mean; ra = active[i]; rb = active[j]; }
                    bool pact = Diplomacy.InPactWith(active[i], active[j].Tag) && Diplomacy.InPactWith(active[j], active[i].Tag);
                    if ((bands && mean > high) || (pact && pa == null)) { high = Math.Max(high, mean); pa = active[i]; pb = active[j]; }
                }
            }
            if (ra != null && Wants(ctx, Rivals, ra.Tag + "|" + rb.Tag))
                found.Add(Make(ctx, Rivals, new[] { ra.Tag, rb.Tag }, 0.85, false, ra.Tag + "|" + rb.Tag,
                    "ranking rivals " + ra.Tag + "/" + rb.Tag + " mean=" + low.ToString("0.000", CultureInfo.InvariantCulture)));
            if (pa != null && Wants(ctx, Partners, pa.Tag + "|" + pb.Tag))
                found.Add(Make(ctx, Partners, new[] { pa.Tag, pb.Tag }, 0.7, false, pa.Tag + "|" + pb.Tag,
                    "ranking partners " + pa.Tag + "/" + pb.Tag + " mean=" + StandingStoryDetector.Mean(pa, pb).ToString("0.000", CultureInfo.InvariantCulture)));

            // The bank's mode.
            string mode = ctx.World.LastPolicyMode;
            string policy = BankPolicyStoryDetector.PolicyWords(mode);
            if (policy != null && Wants(ctx, Bank, mode))
                found.Add(Make(ctx, Bank, new string[0], 0.6, false, mode, "ranking bank mode=" + mode)
                    .WithSlot("policy", policy));
        }

        /// <summary>Whether ranking <paramref name="stage"/> may publish <paramref name="answer"/> now:
        /// it has never published, or its answer changed and its last publication is at least
        /// <see cref="FactionTuning.NewsRefreshHours"/> old.</summary>
        public static bool Wants(NewsContext ctx, int stage, string answer)
        {
            NewsRankingDoc last = ctx.Rankings != null ? ctx.Rankings.Get(KindName(stage)) : null;
            if (last == null) return true;
            if ((ctx.Now - last.LastPublishedUtc).TotalHours < ctx.Tuning.NewsRefreshHours) return false;
            return !string.Equals(last.Answer, answer, StringComparison.Ordinal);
        }

        /// <summary>The faction with the highest <paramref name="measure"/>, at least
        /// <paramref name="floor"/>; with a tie, the rule in the class summary.</summary>
        private void Leaders(NewsContext ctx, List<NewsCandidate> found, List<FactionState> active, int stage,
                             Func<FactionState, long> measure, long floor, double magnitude, string alone, string tied)
        {
            long max = long.MinValue;
            foreach (FactionState s in active) max = Math.Max(max, measure(s));
            if (max < floor) return;
            var leaders = new List<FactionState>();
            foreach (FactionState s in active) if (measure(s) == max) leaders.Add(s);   // tag order
            if (leaders.Count > MaxTied || leaders.Count == active.Count) return;

            FactionState lead = leaders[0];
            string answer;
            if (leaders.Count > 1)
            {
                if (ctx.Rankings != null && ctx.Rankings.Get(KindName(stage)) != null) return;   // a tie is no change
                answer = lead.Tag + TiedMark;
            }
            else answer = lead.Tag;
            if (!Wants(ctx, stage, answer)) return;
            found.Add(Make(ctx, stage, new[] { lead.Tag }, magnitude, lead.IsPlayerFaction, answer,
                "ranking " + KindName(stage) + " " + lead.Tag + " value=" + max.ToString(CultureInfo.InvariantCulture)
                + " tied=" + leaders.Count.ToString(CultureInfo.InvariantCulture))
                .WithSlot("rank", leaders.Count == 1 ? alone : tied));
        }

        private NewsCandidate Make(NewsContext ctx, int stage, string[] subjects, double magnitude, bool player,
                                   string answer, string fact)
        {
            return new NewsCandidate
            {
                Archetype = NewsArchetype.Ranking,
                Kind = NewsCandidateKind.Standing,
                Stage = stage,
                Subjects = subjects,
                Magnitude = magnitude,
                NamesPlayerFaction = player,
                QuietFloor = true,
                Answer = answer,
                Fact = fact,
                Origin = Name,
            };
        }
    }
}
