using System.Collections.Generic;

namespace Factions.Core
{
    public sealed partial class ShockEngine
    {
        /// <summary>
        /// The first-order projection of a political modifier. For a trait shift: the trait and its offset
        /// at the peak. For a hold-decay factor on a node its target still holds: the node, and the hold
        /// per day the factor removes beyond the ordinary decay at the peak
        /// (<c>(peak - 1) × HoldDecayPerHour × 24</c>), before reinforce grace and traffic.
        /// </summary>
        private static void ProjectPolitical(ShockProjectedModifierDoc m, ShockFacts f, ShockProjectionDoc p, HashSet<string> counted)
        {
            if (m.Channel == ShockChannel.TraitDelta && m.Scope.Kind == ShockScopeKind.Faction && m.Scope.B != null)
            {
                p.Trait = m.Scope.B;
                p.TraitDelta = m.Peak;
                return;
            }
            if (m.Channel != ShockChannel.HoldDecay || m.Scope.Kind != ShockScopeKind.Node || f.World == null || f.World.Graph == null) return;
            SpatialNode n;
            if (m.Scope.A == null || !f.World.Graph.Nodes.TryGetValue(m.Scope.A, out n) || n == null) return;
            if (!string.Equals(n.OwnerFactionTag, m.Scope.B, System.StringComparison.Ordinal)) return;
            if (counted.Add(n.Id)) p.Nodes++;
            double perHour = f.Tuning != null ? System.Math.Max(0.0, f.Tuning.HoldDecayPerHour) : 0.0;
            p.HoldLossPerDay = System.Math.Round(p.HoldLossPerDay + (m.Peak - 1.0) * perHour * 24.0, 3);
        }
    }
}
