using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>The grants (docs/world-shocks.md, Grants): real assets placed in the world, never
    /// replenished, sized against the roster.</summary>
    public static partial class ShockDefinitions
    {
        static partial void AddGrantRows(List<ShockDefinition> rows)
        {
            rows.Add(new ShockDefinition
            {
                Kind = ShockKind.FleetWindfall,
                Domain = ShockDomain.Political,
                Role = ShockRole.Challenger,
                AltRoles = new[] { ShockRole.Fringe, ShockRole.Pirates },
                Axis = ShockAxis.Windfall,
                EffectClass = ShockEffectClass.Grants,
                GrantsHulls = true,
                Precondition = FleetCause,
                Affinity = Aff(churn: 0.5, standing: 0.2, entropy: 0.3),
                // One payment; the plateau is the watch period the shock holds its slot for.
                Envelope = new ShockEnvelope(0, 72, 72, 0, 0),
                LeadMinHours = 4, LeadMaxHours = 12,
                CooldownDays = 7, RatePerWeek = 0.8,
            });
            rows.Add(new ShockDefinition
            {
                Kind = ShockKind.CashWindfall,
                Domain = ShockDomain.Economic,
                Role = ShockRole.Weak,
                Axis = ShockAxis.Windfall,
                EffectClass = ShockEffectClass.Grants,
                Precondition = CashCause,
                Affinity = Aff(conc: 0.3, mobility: 0.5, entropy: 0.2),
                // One payment; the plateau is the watch period the shock holds its slot for.
                Envelope = new ShockEnvelope(0, 48, 72, 0, 0),
                LeadMinHours = 2, LeadMaxHours = 8,
                CooldownDays = 7, RatePerWeek = 0.8,
            });
        }

        /// <summary>A recipient with a node to land at, below the roster's median fleet. Never a resurgent
        /// faction: a mass mutiny is what empowers one, with the ammunition its hulls need.</summary>
        private static bool FleetCause(ShockContext ctx, string target, out string cause)
        {
            ShockFacts f = ctx.Facts;
            int have;
            double median;
            int room = f.FleetGrantCeiling(target, out have, out median);
            cause = Cause("hulls=" + have.ToString(Inv), "median=" + median.ToString("0.#", Inv), "room=" + room.ToString(Inv));
            return f.Nodes(target) > 0 && room > 0 && !Resurgence.IsResurgent(target, f.Tuning);
        }

        /// <summary>A recipient below the roster's median treasury, with room for a grant under the
        /// money-supply cap.</summary>
        private static bool CashCause(ShockContext ctx, string target, out string cause)
        {
            ShockFacts f = ctx.Facts;
            long have;
            double median;
            long room = f.CashGrantCeiling(target, out have, out median);
            cause = Cause("treasury=" + have.ToString(Inv), "median=" + median.ToString("0", Inv), "room=" + room.ToString(Inv));
            return f.Nodes(target) > 0 && room > 0;
        }
    }
}
