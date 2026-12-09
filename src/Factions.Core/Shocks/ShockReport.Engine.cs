using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Factions.Core
{
    /// <summary>The shock lines and the <c>why</c>, <c>history</c>, <c>review</c> and <c>force</c> answers
    /// (docs/world-shocks.md, Logging and Operator controls).</summary>
    public static partial class ShockReport
    {
        // ---- DecisionLog lines ----

        /// <summary><c>SHOCK_BREWING id= kind= subjects= scope= onset_h= dry=</c>: a shock chosen, waiting out its lead.</summary>
        public static string BrewingLine(ShockActiveDoc a, DateTime now)
        {
            return "SHOCK_BREWING id=" + a.Id.ToString(Inv) + " kind=" + a.Kind + " subjects=" + Subjects(a.Subjects)
                   + " scope=" + ScopeText(a.Scope) + " onset_h=" + (a.OnsetUtc - now).TotalHours.ToString("0.0", Inv)
                   + " dry=" + (a.Dry ? "1" : "0");
        }

        /// <summary><c>SHOCK_WOULD_FIRE id= kind= subjects= scope= magnitude= hours= cause= leverage=</c>:
        /// the onset of a dry shock, what <c>SHOCK_BEGAN</c> would have said.</summary>
        public static string WouldFireLine(ShockActiveDoc a) { return "SHOCK_WOULD_FIRE" + OnsetFields(a); }

        /// <summary><c>SHOCK_BEGAN id= kind= subjects= scope= magnitude= hours= cause= leverage=</c>.</summary>
        public static string BeganLine(ShockActiveDoc a) { return "SHOCK_BEGAN" + OnsetFields(a); }

        private static string OnsetFields(ShockActiveDoc a)
        {
            return " id=" + a.Id.ToString(Inv) + " kind=" + a.Kind + " subjects=" + Subjects(a.Subjects)
                   + " scope=" + ScopeText(a.Scope) + " magnitude=" + a.Magnitude.ToString("0.000", Inv)
                   + " hours=" + (a.EndUtc - a.OnsetUtc).TotalHours.ToString("0.0", Inv)
                   + " cause=" + (string.IsNullOrEmpty(a.Cause) ? "-" : a.Cause.Replace(' ', '_'))
                   + " leverage=" + a.Leverage.ToString("0.000", Inv);
        }

        /// <summary><c>SHOCK_PROJECTED id= kind= modifiers= nodes= ore_per_h= crossings= hulls= credits= rank= node= ref_units= target_shift=</c>,
        /// then <c>mine_per_h= convoys= food_per_h=</c> when it lays a natural channel: a dry shock's
        /// first-order effect, read off state at its onset. <c>modifiers</c> lists each <c>scope@peak</c>.</summary>
        public static string ProjectedLine(ShockActiveDoc a)
        {
            ShockProjectionDoc p = a.Projection ?? new ShockProjectionDoc();
            return "SHOCK_PROJECTED id=" + a.Id.ToString(Inv) + " kind=" + a.Kind
                   + " modifiers=" + ModifierList(p)
                   + " nodes=" + p.Nodes.ToString(Inv)
                   + " ore_per_h=" + p.OrePerHour.ToString("0.0", Inv)
                   + " crossings=" + p.Crossings.ToString(Inv)
                   + " hulls=" + p.Hulls.ToString(Inv)
                   + " credits=" + p.Credits.ToString(Inv)
                   + " rank=" + p.Rank.ToString(Inv)
                   + " node=" + (p.Node ?? "-")
                   + " ref_units=" + p.ReferenceShift.ToString(Inv)
                   + " target_shift=" + p.TargetShift.ToString(Inv)
                   + PoliticalText(p)
                   + (ShockEngine.TouchesNatural(p)
                       ? " mine_per_h=" + p.MinePerHour.ToString("0.0", Inv)
                         + " convoys=" + p.Convoys.ToString(Inv)
                         + " food_per_h=" + p.FoodPerHour.ToString("0.0", Inv)
                       : "");
        }

        /// <summary><c> trait= trait_delta=</c> for a trait shift and <c> hold_loss_per_day=</c> for a
        /// hold-decay factor, then the act fields (<see cref="ActText"/>); empty for a projection with
        /// none of them.</summary>
        private static string PoliticalText(ShockProjectionDoc p)
        {
            string s = "";
            if (p.Trait != null) s += " trait=" + p.Trait + " trait_delta=" + p.TraitDelta.ToString("0.000", Inv);
            if (p.HoldLossPerDay != 0) s += " hold_loss_per_day=" + p.HoldLossPerDay.ToString("0.00", Inv);
            return s + ActText(p);
        }

        /// <summary><c>SHOCK_WOULD_END id= kind= reason= hours= breaker=</c>: a dry shock's end.</summary>
        public static string WouldEndLine(ShockHistoryDoc h)
        {
            return "SHOCK_WOULD_END id=" + h.Id.ToString(Inv) + " kind=" + h.Kind + " reason=" + (h.Reason ?? "-")
                   + " hours=" + (h.EndUtc - h.StartUtc).TotalHours.ToString("0.0", Inv)
                   + " breaker=" + (h.Projection != null && h.Projection.Breaker != null ? h.Projection.Breaker : "-");
        }

        /// <summary><c>SHOCK_ENDED id= kind= reason=</c>.</summary>
        public static string EndedLine(ShockHistoryDoc h)
        {
            return "SHOCK_ENDED id=" + h.Id.ToString(Inv) + " kind=" + h.Kind + " reason=" + (h.Reason ?? "-");
        }

        /// <summary><c>SHOCK_BREAKER id= trip=</c>.</summary>
        public static string BreakerLine(ShockActiveDoc a)
        {
            return "SHOCK_BREAKER id=" + a.Id.ToString(Inv) + " trip=" + (a.Projection != null ? a.Projection.Breaker : "-");
        }

        /// <summary><c>SHOCK_HAZARD</c>, one per kind per open beat, for the <c>factions debug shocks</c> trace.</summary>
        public static string HazardTrace(ShockKindEvaluation ke)
        {
            var sb = new StringBuilder("SHOCK_HAZARD kind=").Append(ke.Definition.Kind);
            if (ke.Refusal != null) sb.Append(" refused=").Append(ke.Refusal);
            sb.Append(" candidates=").Append(ke.Candidates.Count.ToString(Inv));
            if (ke.Best != null)
                sb.Append(" target=").Append(ke.Best.Target ?? "world").Append(" leverage=").Append(ke.Best.Leverage.ToString("0.000", Inv));
            sb.Append(" novelty=").Append(ke.Novelty.ToString("0.00", Inv))
              .Append(" hazard=").Append(ke.Hazard.ToString("0.00000", Inv));
            if (ke.Candidates.Count == 0 && !string.IsNullOrEmpty(ke.RefusalDetail))
                sb.Append(" removed=").Append(ke.RefusalDetail.Replace(' ', ';'));
            return sb.ToString();
        }

        // ---- why ----

        /// <summary>
        /// The <c>factions shocks why</c> answer: the global gate and tension, then each defined kind:
        /// eligible with its likeliest target, leverage, hazard per beat and cause, or the reason it is
        /// refused, with the cooldown left.
        /// </summary>
        public static string Why(ShockEngine e, ShockEvaluation ev, FactionTuning t)
        {
            if (e == null || ev == null) return "shocks why: no engine (this server does not simulate).";
            var sb = new StringBuilder("shocks why: mode=").Append(e.Mode).Append(" gate=");
            if (ev.Gate == null) sb.Append("open");
            else
            {
                sb.Append(ev.Gate);
                if (ev.GateHours > 0) sb.Append(" (").Append(ev.GateHours.ToString("0.0", Inv)).Append(" h left)");
                if (ev.Gate == "turbulence" && e.Latest != null && t != null)
                    sb.Append(" (T ").Append(Num(e.Latest.T, "0.00")).Append(" > ").Append(t.ShockTurbulenceLine.ToString("0.00", Inv)).Append(')');
                if (ev.Gate == "max_active" && t != null)
                    sb.Append(" (").Append(e.Active.Count.ToString(Inv)).Append('/').Append(t.ShockMaxActive.ToString(Inv)).Append(')');
            }
            sb.Append(" tension=").Append(ev.Tension.ToString("0.000", Inv))
              .Append(" hazard_per_beat=").Append(ev.TotalHazard.ToString("0.00000", Inv));
            foreach (ShockKindEvaluation ke in ev.Kinds)
            {
                ShockDefinition d = ke.Definition;
                sb.Append("\n  ").Append(d.Kind).Append(" [").Append(d.Domain.ToString().ToLowerInvariant())
                  .Append(' ').Append(d.Axis.ToString().ToLowerInvariant())
                  .Append(' ').Append(d.Role.ToString().ToLowerInvariant())
                  .Append(' ').Append(d.EffectClass.ToString().ToLowerInvariant()).Append("] ");
                if (ke.Refusal == null && ke.Best != null)
                {
                    sb.Append("eligible target=").Append(ke.Best.Target ?? "world")
                      .Append(" leverage=").Append(ke.Best.Leverage.ToString("0.000", Inv))
                      .Append(" fit=").Append(ke.Best.Fit.ToString("0.00", Inv))
                      .Append(" hazard=").Append(ke.Hazard.ToString("0.00000", Inv))
                      .Append(" novelty=").Append(ke.Novelty.ToString("0.00", Inv))
                      .Append(" candidates=").Append(ke.Candidates.Count.ToString(Inv))
                      .Append(" cause=").Append(string.IsNullOrEmpty(ke.Best.Cause) ? "-" : ke.Best.Cause);
                }
                else
                {
                    sb.Append("refused=").Append(ke.Refusal ?? "-");
                    if (ke.CooldownHours > 0) sb.Append(" cooldown_left=").Append(ke.CooldownHours.ToString("0.0", Inv)).Append('h');
                    if (ke.Best != null) sb.Append(" likeliest=").Append(ke.Best.Target ?? "world").Append(" leverage=").Append(ke.Best.Leverage.ToString("0.000", Inv));
                    if (!string.IsNullOrEmpty(ke.RefusalDetail)) sb.Append(" (").Append(ke.RefusalDetail).Append(')');
                }
            }
            return sb.ToString();
        }

        // ---- history ----

        /// <summary>The <c>factions shocks history [n]</c> answer: the last <paramref name="n"/> shocks,
        /// newest first, dry ones marked, each with its projection.</summary>
        public static string History(ShockEngine e, DateTime now, int n)
        {
            if (e == null) return "shocks history: no engine (this server does not simulate).";
            n = Math.Max(1, n);
            IList<ShockHistoryDoc> all = e.History;
            var sb = new StringBuilder("shocks history: ").Append(all.Count.ToString(Inv)).Append(" recorded");
            if (all.Count == 0) return sb.Append(", none yet.").ToString();
            sb.Append(", newest ").Append(Math.Min(n, all.Count).ToString(Inv));
            for (int i = all.Count - 1, shown = 0; i >= 0 && shown < n; i--, shown++)
            {
                ShockHistoryDoc h = all[i];
                ShockProjectionDoc p = h.Projection ?? new ShockProjectionDoc();
                sb.Append("\n  #").Append(h.Id.ToString(Inv)).Append(' ').Append(h.Kind)
                  .Append(' ').Append(Subjects(h.Subjects)).Append(h.Dry ? " dry" : " live")
                  .Append(" began ").Append(NewsReport.Age(now, h.StartUtc)).Append(" ago")
                  .Append(" for ").Append((h.EndUtc - h.StartUtc).TotalHours.ToString("0.0", Inv)).Append('h')
                  .Append(" reason=").Append(h.Reason ?? "-");
                if (p.Breaker != null) sb.Append(" breaker=").Append(p.Breaker);
                sb.Append(" magnitude=").Append(h.Magnitude.ToString("0.00", Inv))
                  .Append("\n     projected: modifiers=").Append(ModifierList(p))
                  .Append(" nodes=").Append(p.Nodes.ToString(Inv))
                  .Append(" ore_per_h=").Append(p.OrePerHour.ToString("0.0", Inv))
                  .Append(" crossings=").Append(p.Crossings.ToString(Inv));
                if (p.Hulls > 0) sb.Append(" hulls=").Append(p.Hulls.ToString(Inv)).Append(" rank=").Append(p.Rank.ToString(Inv)).Append(" node=").Append(p.Node ?? "-");
                if (p.Credits > 0) sb.Append(" credits=").Append(p.Credits.ToString(Inv)).Append(" rank=").Append(p.Rank.ToString(Inv));
                EconomicFields(sb, p);
                sb.Append(PoliticalText(p));
                sb.Append(" cause=").Append(h.Cause ?? "-");
            }
            return sb.ToString();
        }

        // ---- review ----

        /// <summary>
        /// The <c>factions shocks review</c> answer: the observation report the operator reads before
        /// arming (docs/world-shocks.md, Decided: the engine ships in dry-run). It states the recorded
        /// window and its continuity, the stagnation index's spread, would-fire shocks per week by kind
        /// against the intended cadence, who was targeted and whether any harmful shock named a player
        /// faction, the largest projected effect per channel against its clamp, breaker trips, and step
        /// failures and cost. It arms nothing.
        /// </summary>
        public static string Review(ShockEngine e, IList<FactionState> states, DateTime now, FactionTuning t)
        {
            if (e == null || t == null) return "shocks review: no engine (this server does not simulate).";
            var sb = new StringBuilder("shocks review: mode=").Append(e.Mode)
                .Append(" grants=").Append(e.GrantsArmed ? "armed" : "dry")
                .Append(" acts=").Append(e.ActsArmed ? "armed" : "dry");

            // The window.
            sb.Append("\nwindow: recorded for ").Append(e.StartedUtc == DateTime.MinValue ? "not yet" : NewsReport.Age(now, e.StartedUtc));
            IList<ShockSampleDoc> samples = e.Index.Samples;
            if (samples.Count > 0)
            {
                double beatH = StagnationIndex.BeatHours(t);
                double span = (samples[samples.Count - 1].Utc - samples[0].Utc).TotalHours;
                int expected = (int)Math.Floor(span / beatH + 1e-9) + 1;
                double perDay = span > 0 ? (samples.Count - 1) * 24.0 / span : 0;
                sb.Append("; sample ring ").Append(samples.Count.ToString(Inv)).Append('/').Append(expected.ToString(Inv))
                  .Append(" beats over ").Append(span.ToString("0.0", Inv)).Append(" h (")
                  .Append(expected > 0 ? (100.0 * samples.Count / expected).ToString("0", Inv) : "-").Append("% continuous, ")
                  .Append(perDay.ToString("0.0", Inv)).Append("/day against ").Append((24.0 / beatH).ToString("0.0", Inv)).Append(')');
            }
            else sb.Append("; no samples");

            // The index.
            List<double> s = samples.Where(x => x.S.HasValue).Select(x => x.S.Value).OrderBy(x => x).ToList();
            sb.Append("\nindex: ");
            if (s.Count == 0) sb.Append("no readings");
            else
                sb.Append("p10=").Append(Pct(s, 0.1).ToString("0.000", Inv))
                  .Append(" p50=").Append(Pct(s, 0.5).ToString("0.000", Inv))
                  .Append(" p90=").Append(Pct(s, 0.9).ToString("0.000", Inv))
                  .Append(" above_trigger=").Append((s.Count(x => x > t.ShockTriggerIndex) / (double)s.Count).ToString("0.00", Inv))
                  .Append(" (trigger ").Append(t.ShockTriggerIndex.ToString("0.00", Inv)).Append(')');

            // The shocks: everything recorded, plus running ones past onset.
            var rows = new List<ReviewRow>();
            foreach (ShockHistoryDoc h in e.History) rows.Add(new ReviewRow(h.Kind, h.Subjects, h.StartUtc, h.Dry, h.Projection));
            foreach (ShockActiveDoc a in e.Active)
                if (a.Phase != ShockPhase.Brewing) rows.Add(new ReviewRow(a.Kind, a.Subjects, a.OnsetUtc, a.Dry, a.Projection));
            DateTime from = e.StartedUtc;
            if (e.History.Count >= Math.Max(1, t.ShockHistoryCap) && e.History.Count > 0) from = e.History[0].StartUtc;
            double weeks = from == DateTime.MinValue ? 0 : Math.Max(1.0 / 7.0, (now - from).TotalDays / 7.0);
            int dry = rows.Count(r => r.Dry);
            sb.Append("\nshocks: ").Append(rows.Count.ToString(Inv)).Append(" (").Append(dry.ToString(Inv)).Append(" dry)");
            if (weeks > 0)
                sb.Append(", ").Append((rows.Count / weeks).ToString("0.00", Inv)).Append("/week over ").Append((weeks * 7).ToString("0.0", Inv))
                  .Append(" d; intended: 2-4/week while the index is above the trigger, under 1/week otherwise");
            foreach (IGrouping<ShockKind, ReviewRow> g in rows.GroupBy(r => r.Kind).OrderBy(g => (byte)g.Key))
                sb.Append("\n  ").Append(g.Key).Append(": ").Append(g.Count().ToString(Inv))
                  .Append(weeks > 0 ? " (" + (g.Count() / weeks).ToString("0.00", Inv) + "/week)" : "");

            // Targets.
            var players = new HashSet<string>(StringComparer.Ordinal);
            if (states != null) foreach (FactionState st in states) if (st != null && st.IsPlayerFaction && st.Tag != null) players.Add(st.Tag);
            int harmOnPlayer = 0;
            var byTarget = new SortedDictionary<string, int[]>(StringComparer.Ordinal);
            foreach (ReviewRow r in rows)
            {
                if (r.Target == null) continue;
                ShockDefinition d = ShockDefinitions.Get(r.Kind);
                int[] c;
                if (!byTarget.TryGetValue(r.Target, out c)) { c = new int[2]; byTarget[r.Target] = c; }
                if (d != null && d.Axis == ShockAxis.Harm) { c[0]++; if (players.Contains(r.Target)) harmOnPlayer++; }
                else c[1]++;
            }
            sb.Append("\ntargets: harmful_on_player=").Append(harmOnPlayer.ToString(Inv));
            foreach (KeyValuePair<string, int[]> kv in byTarget)
                sb.Append(' ').Append(kv.Key).Append("=hit:").Append(kv.Value[0].ToString(Inv)).Append("/empowered:").Append(kv.Value[1].ToString(Inv));

            // Largest projected effect per channel against its clamp.
            sb.Append("\nlargest projected:");
            bool anyEffect = false;
            for (int c = 0; c < ShockChannels.Count; c++)
            {
                var ch = (ShockChannel)c;
                double id = ShockChannels.Identity(ch), worst = 0, worstPeak = id;
                foreach (ReviewRow r in rows)
                    if (r.Projection != null && r.Projection.Modifiers != null)
                        foreach (ShockProjectedModifierDoc m in r.Projection.Modifiers)
                            if (m != null && m.Channel == ch && Math.Abs(m.Peak - id) > worst) { worst = Math.Abs(m.Peak - id); worstPeak = m.Peak; }
                if (worst <= 0) continue;
                anyEffect = true;
                double lo, hi;
                sb.Append(' ').Append(ch).Append('=').Append(worstPeak.ToString("0.000", Inv));
                if (ShockChannels.TryBand(ch, out lo, out hi))
                    sb.Append(" (band ").Append(lo.ToString("0.##", Inv)).Append("..").Append(hi.ToString("0.##", Inv)).Append(')');
            }
            double ore = rows.Where(r => r.Projection != null).Select(r => Math.Abs(r.Projection.OrePerHour)).DefaultIfEmpty(0).Max();
            int cross = rows.Where(r => r.Projection != null).Select(r => r.Projection.Crossings).DefaultIfEmpty(0).Max();
            int hulls = rows.Where(r => r.Projection != null).Select(r => r.Projection.Hulls).DefaultIfEmpty(0).Max();
            long credits = rows.Where(r => r.Projection != null).Select(r => r.Projection.Credits).DefaultIfEmpty(0).Max();
            if (!anyEffect) sb.Append(" none");
            sb.Append("; ore_per_h=").Append(ore.ToString("0.0", Inv))
              .Append(" crossings=").Append(cross.ToString(Inv))
              .Append(" hulls=").Append(hulls.ToString(Inv)).Append(" (cap ").Append(t.ShockFleetGrantMaxHulls.ToString(Inv)).Append(')')
              .Append(" credits=").Append(credits.ToString(Inv)).Append(" (cap ").Append(t.ShockCashGrantSupplyShare.ToString("0.###", Inv)).Append(" of supply)");

            int breakers = rows.Count(r => r.Projection != null && r.Projection.Breaker != null);
            sb.Append("\nbreakers: ").Append(breakers.ToString(Inv)).Append(" cut short");
            var trips = rows.Where(r => r.Projection != null && r.Projection.Breaker != null)
                            .GroupBy(r => r.Projection.Breaker).OrderBy(g => g.Key, StringComparer.Ordinal);
            foreach (IGrouping<string, ReviewRow> g in trips) sb.Append(' ').Append(g.Key).Append('=').Append(g.Count().ToString(Inv));

            sb.Append("\nsteps since boot: ").Append(e.StepCount.ToString(Inv))
              .Append(" failures=").Append(e.StepFailures.ToString(Inv))
              .Append(" mean_ms=").Append(e.StepMeanMs.ToString("0.000", Inv))
              .Append(" max_ms=").Append(e.StepMaxMs.ToString("0.0", Inv));
            sb.Append("\nNothing in this report arms the engine; factions shocks arm does.");
            return sb.ToString();
        }

        private sealed class ReviewRow
        {
            public readonly ShockKind Kind;
            public readonly string Target;
            public readonly DateTime Start;
            public readonly bool Dry;
            public readonly ShockProjectionDoc Projection;

            public ReviewRow(ShockKind kind, string[] subjects, DateTime start, bool dry, ShockProjectionDoc p)
            {
                Kind = kind;
                Target = subjects != null && subjects.Length > 0 ? subjects[0] : null;
                Start = start;
                Dry = dry;
                Projection = p;
            }
        }

        // ---- force ----

        /// <summary>The <c>factions shocks force</c> answer for a started shock.</summary>
        public static string Forced(ShockActiveDoc a, DateTime now)
        {
            if (a == null) return "shocks force: nothing started.";
            var sb = new StringBuilder("shocks force: #").Append(a.Id.ToString(Inv)).Append(' ').Append(a.Kind)
                .Append(' ').Append(Subjects(a.Subjects)).Append(a.Dry ? " dry" : " live");
            if (a.Phase == ShockPhase.Ended || a.EndUtc <= now)
                sb.Append(" ended at once: breaker=").Append(a.Projection != null && a.Projection.Breaker != null ? a.Projection.Breaker : "-");
            else
                sb.Append(" for ").Append((a.EndUtc - a.OnsetUtc).TotalHours.ToString("0.0", Inv)).Append(" h, magnitude ")
                  .Append(a.Magnitude.ToString("0.00", Inv));
            ShockProjectionDoc p = a.Projection ?? new ShockProjectionDoc();
            sb.Append("\nprojected: modifiers=").Append(ModifierList(p))
              .Append(" nodes=").Append(p.Nodes.ToString(Inv))
              .Append(" ore_per_h=").Append(p.OrePerHour.ToString("0.0", Inv))
              .Append(" crossings=").Append(p.Crossings.ToString(Inv));
            if (p.Hulls > 0) sb.Append(" hulls=").Append(p.Hulls.ToString(Inv)).Append(" rank=").Append(p.Rank.ToString(Inv));
            if (p.Credits > 0) sb.Append(" credits=").Append(p.Credits.ToString(Inv)).Append(" rank=").Append(p.Rank.ToString(Inv));
            EconomicFields(sb, p);
            sb.Append(PoliticalText(p));
            if (a.Dry) sb.Append("\nDry: nothing in the world changes.");
            return sb.ToString();
        }

        // ---- shared ----

        /// <summary>A demand or bank projection's size, when it has one.</summary>
        private static void EconomicFields(StringBuilder sb, ShockProjectionDoc p)
        {
            if (p.ReferenceShift != 0) sb.Append(" ref_units=").Append(p.ReferenceShift.ToString(Inv));
            if (p.TargetShift != 0) sb.Append(" target_shift=").Append(p.TargetShift.ToString(Inv));
            if (p.Resolved != null) sb.Append(" resolved=").Append(p.Resolved);
        }

        private static string Subjects(string[] subjects)
        {
            return subjects == null || subjects.Length == 0 ? "-" : string.Join(",", subjects);
        }

        private static string ScopeText(ShockScopeDoc s) { return s == null ? "world" : s.ToScope().ToString(); }

        private static string ModifierList(ShockProjectionDoc p)
        {
            if (p == null || p.Modifiers == null || p.Modifiers.Count == 0) return "-";
            var parts = new List<string>();
            foreach (ShockProjectedModifierDoc m in p.Modifiers)
                if (m != null) parts.Add(m.Channel + ":" + ScopeText(m.Scope) + "@" + m.Peak.ToString("0.000", Inv));
            return string.Join(",", parts);
        }

        private static double Pct(List<double> sorted, double q)
        {
            if (sorted.Count == 0) return double.NaN;
            int i = (int)Math.Round(q * (sorted.Count - 1));
            return sorted[Math.Max(0, Math.Min(sorted.Count - 1, i))];
        }
    }
}
