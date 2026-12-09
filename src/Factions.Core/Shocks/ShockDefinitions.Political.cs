using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// The <see cref="ShockChannel.TraitDelta"/>, <see cref="ShockChannel.TemperatureDelta"/> and
    /// <see cref="ShockChannel.HoldDecay"/> shocks (docs/world-shocks.md, Political). Succession is the
    /// interregnum only: a temporary shift in one trait and a hotter temperature, read through
    /// <see cref="EffectivePersonality"/>. Unrest speeds the hold decay of a faction's backwater nodes.
    /// </summary>
    public static partial class ShockDefinitions
    {
        /// <summary>The decision stillness (<see cref="StagnationIndex.DecisionStillness"/>) a faction must
        /// read at or above for a succession's cause. The tallies behind it decay with a time constant of a
        /// third of the window, so the reading weights the whole window.</summary>
        public const double SuccessionStillnessLine = 0.7;

        /// <summary>The most backwater nodes one unrest lays a factor on: the lowest-held first.</summary>
        public const int UnrestMaxNodes = 8;

        static partial void AddPoliticalRows(List<ShockDefinition> rows)
        {
            rows.Add(new ShockDefinition
            {
                Kind = ShockKind.Succession,
                Domain = ShockDomain.Political,
                Role = ShockRole.Stagnant,
                Axis = ShockAxis.Harm,
                EffectClass = ShockEffectClass.Modifiers,
                Precondition = SuccessionCause,
                Planner = SuccessionPlan,
                Affinity = Aff(churn: 0.2, standing: 0.2, entropy: 0.6),
                Modifiers = new[]
                {
                    new ShockModifierSpec(ShockChannel.TraitDelta, ShockScopeKind.Faction, 0.1, 0.3),
                    new ShockModifierSpec(ShockChannel.TemperatureDelta, ShockScopeKind.Faction, 0.1, 0.25),
                },
                // The interregnum: 1 to 2 days from onset. Not foreshadowed.
                Envelope = new ShockEnvelope(4, 12, 36, 8, 48),
                LeadMinHours = 0, LeadMaxHours = 0,
                CooldownDays = 10, RatePerWeek = 0.5,
            });
            rows.Add(new ShockDefinition
            {
                Kind = ShockKind.Unrest,
                Domain = ShockDomain.Political,
                Role = ShockRole.Dominant,
                Axis = ShockAxis.Harm,
                EffectClass = ShockEffectClass.Modifiers,
                Precondition = UnrestCause,
                Planner = UnrestPlan,
                Affinity = Aff(churn: 0.6, conc: 0.2, entropy: 0.2),
                Modifiers = new[] { new ShockModifierSpec(ShockChannel.HoldDecay, ShockScopeKind.Node, 1.5, 2.5) },
                // 1 to 3 days from onset.
                Envelope = new ShockEnvelope(6, 12, 60, 6, 72),
                LeadMinHours = 2, LeadMaxHours = 8,
                CooldownDays = 7, RatePerWeek = 0.6,
            });
        }

        // ---- succession ----

        /// <summary>
        /// The trait a succession shifts and the direction: the base trait furthest from the middle (0.5),
        /// moved toward it, so the successor leans less hard than the ruler it replaces. Ties go to the
        /// first in <see cref="EffectivePersonality.Traits"/> order; a trait at exactly 0.5 moves up.
        /// </summary>
        public static PersonalityTrait SuccessionTrait(Personality basis, out double sign)
        {
            PersonalityTrait best = PersonalityTrait.Xenophobia;
            double bestDist = -1;
            foreach (PersonalityTrait t in EffectivePersonality.Traits)
            {
                double d = Math.Abs(EffectivePersonality.TraitOf(basis, t) - 0.5);
                if (d > bestDist) { bestDist = d; best = t; }
            }
            sign = EffectivePersonality.TraitOf(basis, best) > 0.5 ? -1.0 : 1.0;
            return best;
        }

        private static Personality BasisOf(ShockContext ctx, string target)
        {
            FactionState st = ctx.Facts.State(target);
            return Personalities.Get(st != null ? st.PersonalityId : null);
        }

        /// <summary>A faction whose decisions have been still: its decision stillness at or above
        /// <see cref="SuccessionStillnessLine"/>.</summary>
        private static bool SuccessionCause(ShockContext ctx, string target, out string cause)
        {
            StagnationIndex index = ctx.Facts.Index;
            double? s = index != null ? index.DecisionStillness(target) : null;
            if (!s.HasValue) { cause = "decisions=unread"; return false; }
            double sign;
            PersonalityTrait trait = SuccessionTrait(BasisOf(ctx, target), out sign);
            cause = Cause("stillness=" + F3(s.Value), "line=" + F3(SuccessionStillnessLine),
                          "trait=" + EffectivePersonality.TraitKey(trait), "dir=" + (sign > 0 ? "up" : "down"));
            return s.Value >= SuccessionStillnessLine;
        }

        private static bool SuccessionPlan(ShockContext ctx, string target, ShockPlan plan)
        {
            double sign;
            PersonalityTrait trait = SuccessionTrait(BasisOf(ctx, target), out sign);
            plan.Modifiers.Add(new ShockPlannedModifier(0, EffectivePersonality.TraitScope(target, trait), sign));
            plan.Modifiers.Add(new ShockPlannedModifier(1, ShockScope.Faction(target), 1.0));
            plan.Scope = ShockScope.Faction(target);
            return true;
        }

        // ---- unrest ----

        /// <summary>The backwater nodes an unrest lays its factor on: at most <see cref="UnrestMaxNodes"/>,
        /// the lowest hold first, then by id.</summary>
        private static List<SpatialNode> UnrestNodes(ShockContext ctx, string target)
        {
            var list = new List<SpatialNode>(ctx.Facts.Backwater(target));
            list.Sort((a, b) =>
            {
                int c = a.HoldStrength.CompareTo(b.HoldStrength);
                return c != 0 ? c : string.CompareOrdinal(a.Id, b.Id);
            });
            if (list.Count > UnrestMaxNodes) list.RemoveRange(UnrestMaxNodes, list.Count - UnrestMaxNodes);
            return list;
        }

        /// <summary>A faction with at least one backwater node.</summary>
        private static bool UnrestCause(ShockContext ctx, string target, out string cause)
        {
            int backwater = ctx.Facts.Backwater(target).Count;
            cause = Cause("backwater=" + backwater.ToString(Inv), "nodes=" + ctx.Facts.Nodes(target).ToString(Inv));
            return backwater > 0;
        }

        private static bool UnrestPlan(ShockContext ctx, string target, ShockPlan plan)
        {
            List<SpatialNode> nodes = UnrestNodes(ctx, target);
            if (nodes.Count == 0) return false;
            foreach (SpatialNode n in nodes)
                plan.Modifiers.Add(new ShockPlannedModifier(0, ShockScope.OwnedNode(n.Id, target), 1.0));
            plan.Scope = ShockScope.Faction(target);
            return true;
        }
    }
}
