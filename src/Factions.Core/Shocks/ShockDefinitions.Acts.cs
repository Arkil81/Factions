using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// The acts (docs/world-shocks.md, Acts): one-time permanent changes through paths the simulation already
    /// uses on itself. Secession hands 1 to <see cref="SecessionMaxNodes"/> backwater nodes of the dominant
    /// faction to UNKN by the abandonment path; the defector moves one backwater node, with the hulls parked
    /// at it, to a weaker neighbour through <see cref="WorldModel.CaptureNode"/>. Neither takes a capital or
    /// leaves the faction at or below <see cref="FactionTuning.ShockMinNodes"/>. Both are unannounced, and
    /// stay dry until <c>arm acts</c>.
    /// </summary>
    public static partial class ShockDefinitions
    {
        /// <summary>The most nodes one secession hands to UNKN.</summary>
        public const int SecessionMaxNodes = 3;

        static partial void AddActRows(List<ShockDefinition> rows)
        {
            rows.Add(new ShockDefinition
            {
                Kind = ShockKind.Secession,
                Domain = ShockDomain.Political,
                Role = ShockRole.Dominant,
                Axis = ShockAxis.Harm,
                EffectClass = ShockEffectClass.Acts,
                Precondition = SecessionCause,
                Affinity = Aff(churn: 0.7, conc: 0.2, entropy: 0.1),
                // The act is performed at onset; the plateau is the time the shock holds its slot.
                Envelope = new ShockEnvelope(0, 24, 24, 0, 0),
                LeadMinHours = 0, LeadMaxHours = 0,
                CooldownDays = 14, RatePerWeek = 0.3,
            });
            rows.Add(new ShockDefinition
            {
                Kind = ShockKind.Defector,
                Domain = ShockDomain.Political,
                Role = ShockRole.Dominant,
                Axis = ShockAxis.Harm,
                EffectClass = ShockEffectClass.Acts,
                Precondition = DefectorCause,
                Planner = DefectorPlan,
                Affinity = Aff(churn: 0.6, conc: 0.2, standing: 0.2),
                Envelope = new ShockEnvelope(0, 24, 24, 0, 0),
                LeadMinHours = 0, LeadMaxHours = 0,
                CooldownDays = 14, RatePerWeek = 0.3,
            });
        }

        /// <summary>How many nodes a secession of magnitude <paramref name="magnitude"/> hands over from
        /// <paramref name="tag"/>: 1 at the least magnitude up to <see cref="SecessionMaxNodes"/> at the
        /// most, never more than its act nodes nor than would leave it at or below
        /// <see cref="FactionTuning.ShockMinNodes"/>.</summary>
        public static int SecessionCount(ShockFacts f, string tag, double magnitude)
        {
            int want = 1 + (int)Math.Round(Math.Max(0.0, Math.Min(1.0, magnitude)) * (SecessionMaxNodes - 1));
            return Math.Max(0, Math.Min(want, Math.Min(f.ActNodes(tag).Count, f.NodesAboveFloor(tag))));
        }

        /// <summary>A faction with a backwater node it can lose and still hold more than
        /// <see cref="FactionTuning.ShockMinNodes"/>.</summary>
        private static bool SecessionCause(ShockContext ctx, string target, out string cause)
        {
            ShockFacts f = ctx.Facts;
            int backwater = f.ActNodes(target).Count;
            int room = f.NodesAboveFloor(target);
            cause = Cause("backwater=" + backwater.ToString(Inv), "nodes=" + f.Nodes(target).ToString(Inv),
                          "room=" + room.ToString(Inv));
            return backwater > 0 && room > 0;
        }

        /// <summary>A faction with a backwater node it can lose, and a weaker neighbour to take it.</summary>
        private static bool DefectorCause(ShockContext ctx, string target, out string cause)
        {
            ShockFacts f = ctx.Facts;
            int backwater = f.ActNodes(target).Count;
            int room = f.NodesAboveFloor(target);
            string to = f.DefectorRecipient(target);
            cause = Cause("backwater=" + backwater.ToString(Inv), "room=" + room.ToString(Inv), "to=" + (to ?? "-"));
            return backwater > 0 && room > 0 && to != null;
        }

        /// <summary>Names the weaker neighbour as the second subject.</summary>
        private static bool DefectorPlan(ShockContext ctx, string target, ShockPlan plan)
        {
            string to = ctx.Facts.DefectorRecipient(target);
            if (to == null) return false;
            plan.Others.Add(to);
            plan.Scope = ShockScope.Faction(target);
            return true;
        }
    }
}
