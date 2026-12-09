using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Factions.Core
{
    /// <summary>
    /// The text the host writes about the shock engine: DecisionLog lines, the boot line and the
    /// <c>factions shocks</c> bridge answers (docs/world-shocks.md, Logging and Operator controls). Kept in
    /// Core so every format is tested. Further answers (<c>why</c>, <c>history</c>, <c>review</c>) extend
    /// it in further partial files.
    /// </summary>
    public static partial class ShockReport
    {
        private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

        /// <summary><c>STAGNATION index= turbulence= churn= conc= mobility= standing= entropy= bank=</c>,
        /// once per beat. A value that could not be read is <c>-</c>.</summary>
        public static string StagnationLine(StagnationReading r)
        {
            if (r == null) return "STAGNATION index=- turbulence=- churn=- conc=- mobility=- standing=- entropy=- bank=-";
            return "STAGNATION index=" + Num(r.S)
                   + " turbulence=" + Num(r.T)
                   + " churn=" + Num(r.Get(StagnationIndicator.BorderChurn))
                   + " conc=" + Num(r.Get(StagnationIndicator.Concentration))
                   + " mobility=" + Num(r.Get(StagnationIndicator.Mobility))
                   + " standing=" + Num(r.Get(StagnationIndicator.Standing))
                   + " entropy=" + Num(r.Get(StagnationIndicator.Entropy))
                   + " bank=" + Num(r.Get(StagnationIndicator.BankDwell));
        }

        /// <summary><c>SHOCK_INDICATORS</c>: the raw value behind each stillness, for the
        /// <c>factions debug shocks</c> trace.</summary>
        public static string IndicatorTrace(StagnationReading r)
        {
            if (r == null) return "SHOCK_INDICATORS none";
            return "SHOCK_INDICATORS samples=" + r.Samples.ToString(Inv)
                   + " observed_h=" + r.ObservedHours.ToString("0.0", Inv)
                   + " changes=" + (r.Changes.HasValue ? r.Changes.Value.ToString(Inv) : "-")
                   + " window_changes=" + r.ChangesInWindow.ToString(Inv)
                   + " nodes=" + r.Nodes.ToString(Inv)
                   + " churn_per_node_day=" + Num(r.ChurnPerNodeDay, "0.0000")
                   + " herfindahl=" + Num(r.Herfindahl)
                   + " holders=" + r.Holders.ToString(Inv)
                   + " mobility_l1=" + Num(r.MobilityL1)
                   + " mobility_span_h=" + r.MobilitySpanHours.ToString("0.0", Inv)
                   + " standing_per_pair_day=" + Num(r.StandingPerPairDay, "0.0000")
                   + " crossings=" + r.CrossingsInWindow.ToString(Inv)
                   + " crossings_per_faction_day=" + Num(r.CrossingsPerFactionDay)
                   + " entropy_bits=" + Num(r.EntropyBits)
                   + " idle=" + Num(r.IdleShare)
                   + " entropy_factions=" + r.EntropyFactions.ToString(Inv)
                   + " bank_mode=" + (r.BankMode ?? "-")
                   + " bank_dwell_h=" + Num(r.BankDwellHours, "0.0")
                   + " dormancies=" + r.DormanciesInWindow.ToString(Inv)
                   + " turb_churn=" + Num(r.ChurnTurbulence)
                   + " turb_cross=" + Num(r.CrossingTurbulence)
                   + " turb_dormancy=" + Num(r.DormancyTurbulence);
        }

        /// <summary>The boot line: what <c>shocks.json</c> restored.</summary>
        public static string LoadedLine(ShockEngine e, bool fileFound)
        {
            if (e == null) return "Shock engine loaded: none";
            return "Shock engine loaded: mode=" + e.Mode
                   + " grants=" + (e.GrantsArmed ? "armed" : "dry")
                   + " acts=" + (e.ActsArmed ? "armed" : "dry")
                   + " seed=" + e.Seed.ToString(Inv)
                   + " samples=" + e.Index.Samples.Count.ToString(Inv)
                   + " tallied=" + e.Index.TalliedFactions.ToString(Inv)
                   + " active=" + e.Active.Count.ToString(Inv)
                   + " history=" + e.History.Count.ToString(Inv)
                   + " seq=" + e.Seq.ToString(Inv)
                   + " file=" + (fileFound ? "read" : "absent");
        }

        /// <summary>
        /// The <c>factions shocks</c> answer: mode, the indices and each indicator with the raw value behind
        /// it, tension, and the active and brewing shocks.
        /// </summary>
        public static string Describe(ShockEngine e, DateTime now, FactionTuning t)
        {
            if (e == null) return "shocks: no engine (this server does not simulate).";
            var sb = new StringBuilder();
            sb.Append("shocks: mode=").Append(e.Mode)
              .Append(" grants=").Append(e.GrantsArmed ? "armed" : "dry")
              .Append(" acts=").Append(e.ActsArmed ? "armed" : "dry")
              .Append(" seed=").Append(e.Seed.ToString(Inv))
              .Append(" seq=").Append(e.Seq.ToString(Inv));
            if (e.ArmedUtc != DateTime.MinValue) sb.Append(" armed=").Append(NewsReport.Age(now, e.ArmedUtc)).Append(" ago");
            sb.Append(" running=").Append(e.StartedUtc == DateTime.MinValue ? "not yet" : NewsReport.Age(now, e.StartedUtc));

            StagnationReading r = e.Latest;
            int cap = t != null ? StagnationIndex.SampleCap(t) : 0;
            sb.Append("\nindex=").Append(r != null ? Num(r.S) : "-")
              .Append(" turbulence=").Append(r != null ? Num(r.T) : "-");
            if (t != null)
                sb.Append(" trigger=").Append(t.ShockTriggerIndex.ToString("0.00", Inv))
                  .Append(" line=").Append(t.ShockTurbulenceLine.ToString("0.00", Inv));
            sb.Append(" samples=").Append(e.Index.Samples.Count.ToString(Inv));
            if (t != null)
                sb.Append('/').Append(cap.ToString(Inv))
                  .Append(" window=").Append(t.ShockWindowHours.ToString("0.#", Inv)).Append('h')
                  .Append(" beat=").Append(t.ShockBeatMinutes.ToString("0.#", Inv)).Append('m');
            DateTime last = e.Index.LastSampleUtc;
            sb.Append(" last=").Append(last == DateTime.MinValue ? "never" : NewsReport.Age(now, last) + " ago");

            if (r == null) sb.Append("\nno beat sampled since boot");
            else
            {
                Indicator(sb, r, StagnationIndicator.BorderChurn,
                    r.ChurnPerNodeDay.HasValue
                        ? Num(r.ChurnPerNodeDay, "0.0000") + " changes/node/day, " + r.ChangesInWindow.ToString(Inv)
                          + " in window over " + r.Nodes.ToString(Inv) + " nodes"
                        : "no baseline yet");
                Indicator(sb, r, StagnationIndicator.Concentration,
                    r.Herfindahl.HasValue
                        ? "herfindahl " + Num(r.Herfindahl) + " over " + r.Holders.ToString(Inv) + " holders"
                        : "fewer than 2 holders");
                Indicator(sb, r, StagnationIndicator.Mobility,
                    r.MobilityL1.HasValue
                        ? "share L1 " + Num(r.MobilityL1) + " per window, against a mark " + r.MobilitySpanHours.ToString("0.0", Inv) + " h old"
                        : "no share mark " + StagnationIndicators.MobilityMinSpanHours.ToString("0", Inv) + " h old yet");
                Indicator(sb, r, StagnationIndicator.Standing,
                    r.StandingPerPairDay.HasValue
                        ? Num(r.StandingPerPairDay, "0.0000") + " per pair/day, " + r.CrossingsInWindow.ToString(Inv) + " crossings"
                        : "no baseline yet");
                Indicator(sb, r, StagnationIndicator.Entropy,
                    r.EntropyBits.HasValue
                        ? Num(r.EntropyBits, "0.00") + " bits, idle " + Num(r.IdleShare, "0.00") + ", " + r.EntropyFactions.ToString(Inv) + " factions"
                        : "too few decisions reported");
                Indicator(sb, r, StagnationIndicator.BankDwell,
                    r.BankDwellHours.HasValue
                        ? r.BankMode + ", hold " + r.BankDwellHours.Value.ToString("0.0", Inv) + " h"
                        : "no income pass yet");
                Indicator(sb, r, StagnationIndicator.PriceVolatility, "not measured");
                sb.Append("\nturbulence parts: churn=").Append(Num(r.ChurnTurbulence))
                  .Append(" crossings=").Append(Num(r.CrossingTurbulence))
                  .Append(" dormancies=").Append(Num(r.DormancyTurbulence))
                  .Append(" (").Append(r.DormanciesInWindow.ToString(Inv)).Append(" in window)");
            }

            int brewing = 0, running = 0;
            foreach (ShockActiveDoc a in e.Active)
                if (a.Phase == ShockPhase.Brewing) brewing++;
                else running++;
            sb.Append("\ntension=").Append(e.Tension.ToString("0.000", Inv))
              .Append(" active=").Append(running.ToString(Inv))
              .Append(" brewing=").Append(brewing.ToString(Inv))
              .Append(" history=").Append(e.History.Count.ToString(Inv))
              .Append(" defined_kinds=").Append(ShockDefinitions.All().Count.ToString(Inv));
            foreach (ShockActiveDoc a in e.Active)
            {
                sb.Append("\n  #").Append(a.Id.ToString(Inv)).Append(' ').Append(a.Kind)
                  .Append(' ').Append(a.Phase.ToString().ToLowerInvariant());
                if (a.Subjects != null && a.Subjects.Length > 0) sb.Append(' ').Append(string.Join(",", a.Subjects));
                if (a.Dry) sb.Append(" dry");
                if (a.EndUtc > now) sb.Append(" ends in ").Append(NewsReport.Age(a.EndUtc, now));
            }
            sb.Append(SettledText(e));
            return sb.ToString();
        }

        private static void Indicator(StringBuilder sb, StagnationReading r, StagnationIndicator i, string detail)
        {
            sb.Append("\n  ").Append(StagnationIndicators.Key(i)).Append('=').Append(Num(r.Get(i)))
              .Append(" w=").Append(StagnationIndicators.Weight(i).ToString("0.00", Inv))
              .Append(" (").Append(detail).Append(')');
        }

        /// <summary>A value with three decimals; <c>-</c> for null or NaN.</summary>
        public static string Num(double? v, string format = "0.000")
        {
            if (!v.HasValue || double.IsNaN(v.Value) || double.IsInfinity(v.Value)) return "-";
            return v.Value.ToString(format, Inv);
        }
    }
}
