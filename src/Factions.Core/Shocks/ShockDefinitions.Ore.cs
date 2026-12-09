using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>The <see cref="ShockChannel.OreYield"/> shocks (docs/world-shocks.md, Economic and
    /// Natural): a factor on the ore a faction's nodes, or one open node, yield at their hold.</summary>
    public static partial class ShockDefinitions
    {
        static partial void AddOreRows(List<ShockDefinition> rows)
        {
            rows.Add(new ShockDefinition
            {
                Kind = ShockKind.OreStrike,
                Domain = ShockDomain.Economic,
                Role = ShockRole.Weak,
                Axis = ShockAxis.Windfall,
                EffectClass = ShockEffectClass.Modifiers,
                Precondition = StrikeCause,
                Planner = FactionOrePlan,
                Affinity = Aff(churn: 0.1, conc: 0.3, mobility: 0.4, entropy: 0.2),
                Modifiers = new[] { new ShockModifierSpec(ShockChannel.OreYield, ShockScopeKind.Faction, 1.5, 3.0) },
                Envelope = new ShockEnvelope(6, 48, 120, 36, 0),
                LeadMinHours = 4, LeadMaxHours = 12,
                CooldownDays = 5, RatePerWeek = 1.0,
            });
            rows.Add(new ShockDefinition
            {
                Kind = ShockKind.OreBust,
                Domain = ShockDomain.Economic,
                Role = ShockRole.Dominant,
                Axis = ShockAxis.Harm,
                EffectClass = ShockEffectClass.Modifiers,
                Precondition = BustCause,
                Planner = FactionOrePlan,
                Affinity = Aff(churn: 0.2, conc: 0.4, mobility: 0.4),
                Modifiers = new[] { new ShockModifierSpec(ShockChannel.OreYield, ShockScopeKind.Faction, 0.6, 0.3) },
                Envelope = new ShockEnvelope(6, 30, 84, 24, 0),
                LeadMinHours = 4, LeadMaxHours = 12,
                CooldownDays = 5, RatePerWeek = 0.8,
            });
            rows.Add(new ShockDefinition
            {
                Kind = ShockKind.TechBreakthrough,
                Domain = ShockDomain.Economic,
                Role = ShockRole.Weak,
                Axis = ShockAxis.Windfall,
                EffectClass = ShockEffectClass.Modifiers,
                Precondition = BreakthroughCause,
                Planner = FactionOrePlan,
                Affinity = Aff(conc: 0.3, mobility: 0.4, entropy: 0.3),
                Modifiers = new[] { new ShockModifierSpec(ShockChannel.OreYield, ShockScopeKind.Faction, 1.2, 1.5) },
                Envelope = new ShockEnvelope(12, 48, 120, 36, 0),
                LeadMinHours = 2, LeadMaxHours = 6,
                CooldownDays = 7, RatePerWeek = 0.5,
            });
            rows.Add(new ShockDefinition
            {
                Kind = ShockKind.Anomaly,
                Domain = ShockDomain.Natural,
                Role = ShockRole.Challenger,
                AltRoles = new[] { ShockRole.Weak },
                Axis = ShockAxis.Windfall,
                EffectClass = ShockEffectClass.Modifiers,
                Precondition = AnomalyCause,
                Planner = AnomalyPlan,
                Affinity = Aff(churn: 0.5, mobility: 0.2, entropy: 0.3),
                Modifiers = new[] { new ShockModifierSpec(ShockChannel.OreYield, ShockScopeKind.Node, 1.5, 3.0) },
                Envelope = new ShockEnvelope(3, 54, 96, 12, 0),
                LeadMinHours = 2, LeadMaxHours = 6,
                CooldownDays = 5, RatePerWeek = 0.6,
            });
        }

        private static bool FactionOrePlan(ShockContext ctx, string target, ShockPlan plan)
        {
            plan.Modifiers.Add(new ShockPlannedModifier(0, ShockScope.Faction(target), 1.0));
            plan.Scope = ShockScope.Faction(target);
            return true;
        }

        /// <summary>A faction in the bottom half by wealth, with ore ground.</summary>
        private static bool StrikeCause(ShockContext ctx, string target, out string cause)
        {
            ShockFacts f = ctx.Facts;
            int ore = f.OreNodes(target);
            double share = f.MoneyShare(target), median = f.MedianMoneyShare();
            cause = Cause("share=" + F3(share), "median=" + F3(median), "ore_nodes=" + ore.ToString(Inv));
            return ore > 0 && share <= median;
        }

        /// <summary>A faction holding at least twice an even share of the money or the ground among the
        /// awake NPC factions, and past the hoard floor, with ore ground.</summary>
        private static bool BustCause(ShockContext ctx, string target, out string cause)
        {
            ShockFacts f = ctx.Facts;
            int ore = f.OreNodes(target);
            int awake = Math.Max(1, f.AwakeNpcs().Count);
            double dom = f.Dominance(target);
            double line = Math.Max(ctx.Tuning.HoardStrainShareFloor, 2.0 / awake);
            cause = Cause("share=" + F3(dom), "line=" + F3(line), "ore_nodes=" + ore.ToString(Inv));
            return ore > 0 && dom >= line;
        }

        /// <summary>A faction in the bottom half by ground, with at least two ore nodes to work.</summary>
        private static bool BreakthroughCause(ShockContext ctx, string target, out string cause)
        {
            ShockFacts f = ctx.Facts;
            int ore = f.OreNodes(target), nodes = f.Nodes(target);
            double median = f.MedianNodes();
            cause = Cause("nodes=" + nodes.ToString(Inv), "median=" + median.ToString("0.#", Inv), "ore_nodes=" + ore.ToString(Inv));
            return ore >= 2 && nodes <= median;
        }

        /// <summary>Claimable ore ground beside the faction's own.</summary>
        private static bool AnomalyCause(ShockContext ctx, string target, out string cause)
        {
            SpatialNode n = ctx.Facts.OpenGround(target);
            if (n == null) { cause = "no_open_ore_ground_beside"; return false; }
            cause = Cause("node=" + n.Id, "richness=" + F3(n.Richness));
            return true;
        }

        private static bool AnomalyPlan(ShockContext ctx, string target, ShockPlan plan)
        {
            SpatialNode n = ctx.Facts.OpenGround(target);
            if (n == null) return false;
            plan.Modifiers.Add(new ShockPlannedModifier(0, ShockScope.Node(n.Id), 1.0));
            plan.Scope = ShockScope.Node(n.Id);
            return true;
        }
    }
}
