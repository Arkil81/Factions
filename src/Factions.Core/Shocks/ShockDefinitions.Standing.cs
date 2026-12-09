using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>The <see cref="ShockChannel.StandingBias"/> shocks (docs/world-shocks.md, Political).
    /// Each lays a bias on ordered pairs' standing targets; the peaks are offsets.</summary>
    public static partial class ShockDefinitions
    {
        static partial void AddStandingRows(List<ShockDefinition> rows)
        {
            rows.Add(new ShockDefinition
            {
                Kind = ShockKind.DiplomaticIncident,
                Domain = ShockDomain.Political,
                Role = ShockRole.Stagnant,
                Axis = ShockAxis.Harm,
                EffectClass = ShockEffectClass.Modifiers,
                Precondition = IncidentCause,
                Planner = (ShockContext ctx, string target, ShockPlan plan) => PairPlan(IncidentPartner(ctx, target), target, plan),
                Affinity = Aff(churn: 0.1, standing: 0.6, entropy: 0.3),
                Modifiers = new[] { new ShockModifierSpec(ShockChannel.StandingBias, ShockScopeKind.FactionPair, -0.15, -0.35) },
                Envelope = new ShockEnvelope(6, 36, 96, 18, 0),
                LeadMinHours = 2, LeadMaxHours = 8,
                CooldownDays = 5, RatePerWeek = 1.0,
            });
            rows.Add(new ShockDefinition
            {
                Kind = ShockKind.Rapprochement,
                Domain = ShockDomain.Political,
                Role = ShockRole.Stagnant,
                Axis = ShockAxis.Windfall,
                EffectClass = ShockEffectClass.Modifiers,
                Precondition = RapprochementCause,
                Planner = (ShockContext ctx, string target, ShockPlan plan) => PairPlan(RapprochementPartner(ctx, target), target, plan),
                Affinity = Aff(churn: 0.2, standing: 0.6, entropy: 0.2),
                Modifiers = new[] { new ShockModifierSpec(ShockChannel.StandingBias, ShockScopeKind.FactionPair, 0.15, 0.35) },
                Envelope = new ShockEnvelope(6, 36, 96, 18, 0),
                LeadMinHours = 2, LeadMaxHours = 8,
                CooldownDays = 5, RatePerWeek = 0.8,
            });
            rows.Add(new ShockDefinition
            {
                Kind = ShockKind.IdeologicalMovement,
                Domain = ShockDomain.Political,
                Role = ShockRole.Dominant,
                Axis = ShockAxis.Harm,
                EffectClass = ShockEffectClass.Modifiers,
                Precondition = MovementCause,
                Planner = MovementPlan,
                Affinity = Aff(conc: 0.3, mobility: 0.2, standing: 0.5),
                Modifiers = new[] { new ShockModifierSpec(ShockChannel.StandingBias, ShockScopeKind.FactionPair, -0.15, -0.35) },
                Envelope = new ShockEnvelope(12, 48, 120, 24, 0),
                LeadMinHours = 6, LeadMaxHours = 12,
                CooldownDays = 7, RatePerWeek = 0.8,
            });
            rows.Add(new ShockDefinition
            {
                Kind = ShockKind.AllianceRealignment,
                Domain = ShockDomain.Political,
                Role = ShockRole.Stagnant,
                Axis = ShockAxis.Harm,
                EffectClass = ShockEffectClass.Modifiers,
                Precondition = RealignmentCause,
                Planner = RealignmentPlan,
                Affinity = Aff(churn: 0.2, standing: 0.6, entropy: 0.2),
                Modifiers = new[] { new ShockModifierSpec(ShockChannel.StandingBias, ShockScopeKind.FactionPair, 0.15, 0.35) },
                Envelope = new ShockEnvelope(12, 48, 120, 24, 0),
                LeadMinHours = 6, LeadMaxHours = 12,
                CooldownDays = 7, RatePerWeek = 0.6,
            });
            rows.Add(new ShockDefinition
            {
                Kind = ShockKind.AllianceInTheLap,
                Domain = ShockDomain.Political,
                Role = ShockRole.Fringe,
                Axis = ShockAxis.Windfall,
                EffectClass = ShockEffectClass.Modifiers,
                Precondition = LapCause,
                Planner = (ShockContext ctx, string target, ShockPlan plan) => PairPlan(LapPartner(ctx, target), target, plan),
                Affinity = Aff(churn: 0.3, standing: 0.4, entropy: 0.3),
                Modifiers = new[] { new ShockModifierSpec(ShockChannel.StandingBias, ShockScopeKind.FactionPair, 0.15, 0.35) },
                Envelope = new ShockEnvelope(12, 48, 120, 24, 0),
                LeadMinHours = 6, LeadMaxHours = 12,
                CooldownDays = 7, RatePerWeek = 0.6,
            });
        }

        /// <summary>Both directions of the pair <paramref name="target"/>, <paramref name="partner"/>.</summary>
        private static bool PairPlan(string partner, string target, ShockPlan plan)
        {
            if (partner == null) return false;
            plan.Others.Add(partner);
            plan.Modifiers.Add(new ShockPlannedModifier(0, ShockScope.Pair(target, partner), 1.0));
            plan.Modifiers.Add(new ShockPlannedModifier(0, ShockScope.Pair(partner, target), 1.0));
            plan.Scope = ShockScope.Pair(target, partner);
            return true;
        }

        // ---- incident: a bordering faction not yet hostile; the one nearest the hostile line ----

        private static string IncidentPartner(ShockContext ctx, string target)
        {
            ShockFacts f = ctx.Facts;
            double line = ctx.Tuning.HostileRelationThreshold;
            string best = null;
            double bestStanding = double.MaxValue;
            foreach (string p in BorderPartners(f, target))
            {
                double s = f.Standing(target, p);
                if (s >= line && s < bestStanding) { best = p; bestStanding = s; }
            }
            return best;
        }

        private static bool IncidentCause(ShockContext ctx, string target, out string cause)
        {
            string p = IncidentPartner(ctx, target);
            if (p == null) { cause = "no_unhostile_neighbour"; return false; }
            cause = Cause("partner=" + p, "standing=" + F3(ctx.Facts.Standing(target, p)), "line=" + F3(ctx.Tuning.HostileRelationThreshold));
            return true;
        }

        // ---- rapprochement: a bordering faction it is hostile with; the one nearest the line ----

        private static string RapprochementPartner(ShockContext ctx, string target)
        {
            ShockFacts f = ctx.Facts;
            double line = ctx.Tuning.HostileRelationThreshold;
            string best = null;
            double bestStanding = double.MinValue;
            foreach (string p in BorderPartners(f, target))
            {
                double s = f.Standing(target, p);
                if (s < line && s > bestStanding) { best = p; bestStanding = s; }
            }
            return best;
        }

        private static bool RapprochementCause(ShockContext ctx, string target, out string cause)
        {
            string p = RapprochementPartner(ctx, target);
            if (p == null) { cause = "no_hostile_neighbour"; return false; }
            cause = Cause("partner=" + p, "standing=" + F3(ctx.Facts.Standing(target, p)), "line=" + F3(ctx.Tuning.HostileRelationThreshold));
            return true;
        }

        // ---- ideological movement: every faction of the largest personality bloc against the rich one ----

        private static List<string> MovementMembers(ShockContext ctx, string target, out string personality)
        {
            ShockFacts f = ctx.Facts;
            var groups = new SortedDictionary<string, List<string>>(System.StringComparer.Ordinal);
            foreach (string tag in f.AwakeNpcs())
            {
                if (tag == target || !f.IsPartner(tag)) continue;
                string pid = f.State(tag).PersonalityId ?? "default";
                List<string> g;
                if (!groups.TryGetValue(pid, out g)) { g = new List<string>(); groups[pid] = g; }
                g.Add(tag);
            }
            personality = null;
            List<string> best = null;
            foreach (KeyValuePair<string, List<string>> kv in groups)
                if (best == null || kv.Value.Count > best.Count) { best = kv.Value; personality = kv.Key; }
            return best ?? new List<string>();
        }

        private static bool MovementCause(ShockContext ctx, string target, out string cause)
        {
            double share = ctx.Facts.MoneyShare(target);
            double floor = ctx.Tuning.HoardStrainShareFloor;
            if (share <= floor) { cause = Cause("share=" + F3(share), "floor=" + F3(floor)); return false; }
            string pid;
            List<string> members = MovementMembers(ctx, target, out pid);
            if (members.Count == 0) { cause = "no_movement"; return false; }
            cause = Cause("share=" + F3(share), "floor=" + F3(floor), "movement=" + pid, "members=" + members.Count.ToString(Inv));
            return true;
        }

        private static bool MovementPlan(ShockContext ctx, string target, ShockPlan plan)
        {
            string pid;
            List<string> members = MovementMembers(ctx, target, out pid);
            if (members.Count == 0) return false;
            foreach (string m in members)
            {
                plan.Others.Add(m);
                plan.Modifiers.Add(new ShockPlannedModifier(0, ShockScope.Pair(m, target), 1.0));
            }
            plan.Scope = ShockScope.Faction(target);
            return true;
        }

        // ---- realignment: warms toward the neighbour it likes least, sours on the one it likes most ----

        private static bool RealignmentPair(ShockContext ctx, string target, out string up, out string down)
        {
            ShockFacts f = ctx.Facts;
            up = null;
            down = null;
            double lo = double.MaxValue, hi = double.MinValue;
            List<string> partners = BorderPartners(f, target);
            if (partners.Count < 2) return false;
            foreach (string p in partners)
            {
                double s = f.Standing(target, p);
                if (s < lo) { lo = s; up = p; }
            }
            foreach (string p in partners)
            {
                if (p == up) continue;
                double s = f.Standing(target, p);
                if (s > hi) { hi = s; down = p; }
            }
            return up != null && down != null;
        }

        private static bool RealignmentCause(ShockContext ctx, string target, out string cause)
        {
            string up, down;
            if (!RealignmentPair(ctx, target, out up, out down)) { cause = "fewer_than_two_neighbours"; return false; }
            cause = Cause("up=" + up, "down=" + down, "neighbours=" + BorderPartners(ctx.Facts, target).Count.ToString(Inv));
            return true;
        }

        private static bool RealignmentPlan(ShockContext ctx, string target, ShockPlan plan)
        {
            string up, down;
            if (!RealignmentPair(ctx, target, out up, out down)) return false;
            plan.Others.Add(up);
            plan.Others.Add(down);
            plan.Modifiers.Add(new ShockPlannedModifier(0, ShockScope.Pair(target, up), 1.0));
            plan.Modifiers.Add(new ShockPlannedModifier(0, ShockScope.Pair(up, target), 1.0));
            plan.Modifiers.Add(new ShockPlannedModifier(0, ShockScope.Pair(target, down), -1.0));
            plan.Modifiers.Add(new ShockPlannedModifier(0, ShockScope.Pair(down, target), -1.0));
            plan.Scope = ShockScope.Faction(target);
            return true;
        }

        // ---- alliance in the lap: the strongest faction it does not border, no friend of its neighbours ----

        private static string LapPartner(ShockContext ctx, string target)
        {
            ShockFacts f = ctx.Facts;
            List<string> neighbours = f.Borders(target);
            double ally = ctx.Tuning.AllyRelationThreshold;
            string best = null;
            double bestDom = double.MinValue;
            foreach (string p in f.AwakeNpcs())
            {
                if (p == target || !f.IsPartner(p) || f.Borders(target, p)) continue;
                bool friend = false;
                foreach (string n in neighbours)
                    if (n != p && f.Standing(p, n) >= ally) { friend = true; break; }
                if (friend) continue;
                double d = f.Dominance(p);
                if (d > bestDom) { bestDom = d; best = p; }
            }
            return best;
        }

        private static bool LapCause(ShockContext ctx, string target, out string cause)
        {
            string p = LapPartner(ctx, target);
            if (p == null) { cause = "no_distant_strong_partner"; return false; }
            cause = Cause("partner=" + p, "partner_share=" + F3(ctx.Facts.Dominance(p)), "neighbours=" + ctx.Facts.Borders(target).Count.ToString(Inv));
            return true;
        }
    }
}
