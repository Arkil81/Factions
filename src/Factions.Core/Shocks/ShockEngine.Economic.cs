using System;
using System.Collections.Generic;

namespace Factions.Core
{
    public sealed partial class ShockEngine
    {
        /// <summary>The fit a world-wide kind's single candidate carries: it names no target, so its
        /// leverage is the affinity-weighted stillness alone.</summary>
        public const double WorldFit = 1.0;

        // ---- world-wide kinds ----

        /// <summary>A world-wide kind's standing: one candidate with no target when its precondition
        /// holds and its planner has a plan; otherwise refused with <c>precondition</c> (or
        /// <c>no_target</c> when there is no plan) and the cause as the detail.</summary>
        private void EvaluateWorldKind(ShockDefinition d, ShockContext ctx, ShockKindEvaluation ke)
        {
            ShockCandidate c;
            string why = WorldCandidate(d, ctx, true, out c);
            if (c != null)
            {
                ke.Candidates.Add(c);
                ke.Best = c;
                return;
            }
            ke.RefusalDetail = why;
            if (ke.Refusal == null) ke.Refusal = why != null && why.StartsWith("no_plan", StringComparison.Ordinal) ? "no_target" : "precondition";
        }

        /// <summary>
        /// The single candidate of a world-wide kind, or null and the reason there is none. With
        /// <paramref name="enforce"/> false (a forced shock) a failed precondition is named in the cause
        /// instead of refusing; the planner must still produce a plan.
        /// </summary>
        private static string WorldCandidate(ShockDefinition d, ShockContext ctx, bool enforce, out ShockCandidate c)
        {
            c = null;
            string cause = null;
            bool pre = d.Precondition == null || d.Precondition(ctx, null, out cause);
            if (!pre && enforce) return cause ?? "precondition";
            var plan = new ShockPlan();
            if (d.Planner != null && !d.Planner(ctx, null, plan)) return "no_plan" + (cause != null ? "," + cause : "");
            c = new ShockCandidate
            {
                Target = null,
                Fit = WorldFit,
                Leverage = Leverage(d, ctx.Reading, WorldFit),
                Cause = pre ? cause : "precondition_failed" + (cause != null ? "," + cause : ""),
                Plan = plan,
            };
            return null;
        }

        // ---- end condition ----

        /// <summary>
        /// The end condition of a kind with <see cref="ShockDefinition.EndsWhenBankLeaves"/>, on a running
        /// shock no breaker has cut: marks it engaged once the bank reads the named mode, and once engaged
        /// and on the plateau, moves its decay to now when the bank reads another mode. The decay starts
        /// from the envelope's present value, as a breaker's does. Evaluated for dry shocks too.
        /// </summary>
        private void CheckResolution(ShockActiveDoc a, ShockDefinition d, WorldModel world, DateTime now)
        {
            string mode = d.EndsWhenBankLeaves;
            if (mode == null || world == null || a.Projection == null || a.Projection.Breaker != null || a.Projection.Resolved != null) return;
            ShockPhase phase = PhaseAt(a, now);
            if (phase != ShockPhase.Ramp && phase != ShockPhase.Plateau) return;
            string current = world.LastPolicyMode;
            if (string.IsNullOrEmpty(current)) return;
            if (string.Equals(current, mode, StringComparison.Ordinal))
            {
                if (!a.Engaged) { a.Engaged = true; _revision++; }
                return;
            }
            if (!a.Engaged || phase != ShockPhase.Plateau) return;
            double e = EnvelopeAt(a, now);
            double decay = Math.Max(0.0, (a.EndUtc - a.DecayUtc).TotalHours);
            a.EndUtc = now.AddHours(decay * e);
            a.DecayUtc = a.EndUtc.AddHours(-decay);
            if (a.PlateauUtc > a.DecayUtc) a.PlateauUtc = a.DecayUtc;
            if (a.OnsetUtc > a.PlateauUtc) a.PlateauUtc = a.OnsetUtc;
            a.Projection.Resolved = "bank_left_" + mode;
            _revision++;
        }

        // ---- projection ----

        /// <summary>
        /// The first-order projection of a demand or bank-reserve modifier. For a demand factor on an item:
        /// every node that wants the item (a positive reference stock) and the units of reference stock the
        /// factor adds or removes there. For the world bank reserve: the credits the target money supply
        /// moves by at the peak, against the reserve ratio in force now.
        /// </summary>
        private static void ProjectEconomic(ShockProjectedModifierDoc m, ShockFacts f, ShockProjectionDoc p, HashSet<string> counted)
        {
            WorldModel w = f.World;
            if (w == null || w.Graph == null || m.Scope == null) return;
            if (m.Channel == ShockChannel.DemandFactor && m.Scope.Kind == ShockScopeKind.Item && !string.IsNullOrEmpty(m.Scope.A))
            {
                IPriceOracle oracle = w.PriceOracle;
                if (oracle == null) return;
                var ids = new List<string>(w.Graph.Nodes.Keys);
                ids.Sort(StringComparer.Ordinal);
                double shift = 0;
                foreach (string id in ids)
                {
                    long reference;
                    if (!oracle.TryGetReferenceStock(id, m.Scope.A, out reference) || reference <= 0) continue;
                    if (counted.Add(id)) p.Nodes++;
                    shift += reference * (m.Peak - 1.0);
                }
                p.ReferenceShift += (long)Math.Round(shift);
            }
            else if (m.Channel == ShockChannel.BankReserve && m.Scope.Kind == ShockScopeKind.World)
            {
                var states = new List<FactionState>();
                foreach (string tag in f.Roster)
                {
                    FactionState st = f.State(tag);
                    if (st != null) states.Add(st);
                }
                double ratio = w.EffectiveReserveRatio;
                p.TargetShift += w.GetTargetMoneySupplyAtRatio(ratio * m.Peak, states) - w.GetTargetMoneySupplyAtRatio(ratio, states);
            }
        }
    }
}
