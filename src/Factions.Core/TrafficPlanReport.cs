using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Factions.Core
{
    /// <summary>
    /// The authority's traffic plan per server, as one line for the <c>factions nexus</c> verb: each
    /// agent's last reported budget and how old it is, and each neighbourhood's share against what it
    /// uses. An agent's budget, multipliers and report age otherwise reach only that agent's own
    /// Influx, so whether a shard is planned against its budget or as unlimited could not be told off
    /// the box (FAC-547).
    /// </summary>
    public static class TrafficPlanReport
    {
        /// <summary>One agent's last load report as the authority holds it.</summary>
        public struct ServerReport
        {
            public byte Server;
            public double AgeSeconds;
            public double BudgetMs;
            public double KCivilian;
            public double KCombat;
        }

        /// <summary>
        /// <paramref name="plan"/> may be null (no plan yet). A server whose report is older than
        /// <paramref name="maxAgeSeconds"/>, or that has neighbourhoods and no report, is planned as
        /// unlimited and is named so.
        /// </summary>
        public static string Describe(IList<ServerReport> reports, TrafficPresence.Plan plan, double maxAgeSeconds)
        {
            var sb = new StringBuilder("traffic plan: ");
            if (plan == null) sb.Append("none yet");
            else sb.Append("local budget=").Append(Ms(plan.BudgetMs));

            var reported = new HashSet<byte>();
            if (reports != null)
            {
                var sorted = new List<ServerReport>(reports);
                sorted.Sort((a, b) => a.Server.CompareTo(b.Server));
                foreach (ServerReport r in sorted)
                {
                    bool fresh = r.AgeSeconds <= maxAgeSeconds;
                    if (fresh) reported.Add(r.Server);
                    sb.Append("; server").Append(r.Server)
                      .Append(" report age=").Append(Num(r.AgeSeconds, "0")).Append("s")
                      .Append(" budget=").Append(Ms(r.BudgetMs))
                      .Append(" kCiv=").Append(Num(r.KCivilian, "0.00"))
                      .Append(" kCombat=").Append(Num(r.KCombat, "0.00"));
                    if (!fresh) sb.Append(" STALE (unlimited)");
                }
            }
            if (plan == null) return sb.ToString();

            var hoods = new List<TrafficPresence.Neighbourhood>(plan.Neighbourhoods);
            hoods.Sort((a, b) => a.Server != b.Server ? a.Server.CompareTo(b.Server) : b.UsedMs.CompareTo(a.UsedMs));
            var named = new HashSet<byte>();
            foreach (TrafficPresence.Neighbourhood nb in hoods)
            {
                if (nb.Server != 0 && !reported.Contains(nb.Server) && named.Add(nb.Server))
                    sb.Append("; server").Append(nb.Server).Append(" NO REPORT (unlimited)");
            }
            sb.Append(" | neighbourhoods=").Append(hoods.Count);
            foreach (TrafficPresence.Neighbourhood nb in hoods)
            {
                sb.Append("; ").Append(nb.Server == 0 ? "local" : "server" + nb.Server)
                  .Append(' ').Append(nb.Parties.Count).Append('p')
                  .Append(" share=").Append(Ms(nb.ShareMs))
                  .Append(" live=").Append(Ms(nb.UsedMs))
                  .Append(" demand=").Append(Ms(nb.DemandMs))
                  .Append(" admitted=").Append(nb.Admitted)
                  .Append(" refused=").Append(nb.Refused)
                  .Append(" shed=").Append(nb.Shed)
                  .Append(" capped=").Append(nb.RateCapped)
                  .Append(" radius=").Append(Num(nb.EffectiveRadiusKm, "0.0")).Append("km");
            }
            return sb.ToString();
        }

        private static string Ms(double v)
        {
            if (double.IsPositiveInfinity(v)) return "inf";
            return Num(v, "0.00") + "ms";
        }

        private static string Num(double v, string format)
        {
            if (double.IsNaN(v)) return "nan";
            if (double.IsPositiveInfinity(v)) return "inf";
            return v.ToString(format, CultureInfo.InvariantCulture);
        }
    }
}
