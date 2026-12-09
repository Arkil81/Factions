using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// The natural shocks (docs/world-shocks.md, Natural). All three are world-wide: they name no faction
    /// and fall on a place. A solar storm and meteor showers lay a <see cref="ShockChannel.TransitHazard"/>
    /// and a <see cref="ShockChannel.MineRate"/> factor on one zone, open space or the space near one body;
    /// a blight lays a <see cref="ShockChannel.FarmYield"/> factor on one crop or one body's farms. Nothing
    /// here touches a grid or SE's own meteor setting.
    /// </summary>
    public static partial class ShockDefinitions
    {
        /// <summary>Owned nodes the busiest zone must hold for a storm or a meteor shower's cause.</summary>
        public const int StormMinOwnedNodes = 3;

        /// <summary>Farm nodes a scope must hold for a blight's cause.</summary>
        public const int BlightMinFarms = 2;

        static partial void AddNaturalRows(List<ShockDefinition> rows)
        {
            rows.Add(StormRow(ShockKind.SolarStorm, 0.8));
            rows.Add(StormRow(ShockKind.MeteorShower, 0.6));
            rows.Add(new ShockDefinition
            {
                Kind = ShockKind.Blight,
                Domain = ShockDomain.Natural,
                Role = ShockRole.World,
                Axis = ShockAxis.None,
                EffectClass = ShockEffectClass.Modifiers,
                Precondition = BlightCause,
                Planner = BlightPlan,
                Affinity = Aff(conc: 0.2, mobility: 0.4, entropy: 0.2, price: 0.2),
                // Spec 0 falls on one crop, spec 1 on one body's farms; the planner lays one of them.
                Modifiers = new[]
                {
                    new ShockModifierSpec(ShockChannel.FarmYield, ShockScopeKind.Item, 0.6, 0.3),
                    new ShockModifierSpec(ShockChannel.FarmYield, ShockScopeKind.Body, 0.6, 0.3),
                },
                // 2 to 4 days from onset.
                Envelope = new ShockEnvelope(12, 24, 60, 12, 96),
                LeadMinHours = 6, LeadMaxHours = 12,
                CooldownDays = 7, RatePerWeek = 0.5,
            });
        }

        /// <summary>A solar storm or meteor showers: the same levers and the same cause, told differently.
        /// 6 to 36 hours from onset.</summary>
        private static ShockDefinition StormRow(ShockKind kind, double ratePerWeek)
        {
            return new ShockDefinition
            {
                Kind = kind,
                Domain = ShockDomain.Natural,
                Role = ShockRole.World,
                Axis = ShockAxis.None,
                EffectClass = ShockEffectClass.Modifiers,
                Precondition = StormCause,
                Planner = StormPlan,
                Affinity = Aff(churn: 0.2, mobility: 0.3, entropy: 0.5),
                Modifiers = new[]
                {
                    new ShockModifierSpec(ShockChannel.TransitHazard, ShockScopeKind.Zone, 1.5, 2.5),
                    new ShockModifierSpec(ShockChannel.MineRate, ShockScopeKind.Zone, 0.7, 0.4),
                },
                Envelope = new ShockEnvelope(2, 2, 30, 2, 36),
                LeadMinHours = 2, LeadMaxHours = 6,
                CooldownDays = 4, RatePerWeek = ratePerWeek,
            };
        }

        // ---- storms ----

        /// <summary>The busiest zone holding at least <see cref="StormMinOwnedNodes"/> owned nodes: where a
        /// storm would meet traffic and drills.</summary>
        private static bool StormCause(ShockContext ctx, string target, out string cause)
        {
            ShockFacts.ZoneActivity z = ctx.Facts != null ? ctx.Facts.BusiestZone() : null;
            if (z == null) { cause = "no_zone"; return false; }
            cause = Cause("zone=" + z.Zone, "owned=" + z.Owned.ToString(Inv), "ore_nodes=" + z.OreNodes.ToString(Inv),
                          "convoys=" + z.Convoys.ToString(Inv), "mine_trips=" + z.MineTrips.ToString(Inv));
            return z.Owned >= StormMinOwnedNodes;
        }

        private static bool StormPlan(ShockContext ctx, string target, ShockPlan plan)
        {
            ShockFacts.ZoneActivity z = ctx.Facts != null ? ctx.Facts.BusiestZone() : null;
            if (z == null) return false;
            ShockScope zone = ShockScope.Zone(z.Zone);
            plan.Modifiers.Add(new ShockPlannedModifier(0, zone, 1.0));
            plan.Modifiers.Add(new ShockPlannedModifier(1, zone, 1.0));
            plan.Scope = zone;
            return true;
        }

        // ---- blight ----

        /// <summary>The largest farm scope (<see cref="ShockFacts.FarmScopes"/>) holding at least
        /// <see cref="BlightMinFarms"/> farms.</summary>
        private static bool BlightCause(ShockContext ctx, string target, out string cause)
        {
            ShockFacts.FarmScope s = BlightScope(ctx);
            if (s == null) { cause = "no_farms"; return false; }
            cause = Cause((s.IsBody ? "body=" : "crop=") + s.Key, "farms=" + s.Farms.ToString(Inv), "weight=" + F3(s.Weight));
            return s.Farms >= BlightMinFarms;
        }

        private static bool BlightPlan(ShockContext ctx, string target, ShockPlan plan)
        {
            ShockFacts.FarmScope s = BlightScope(ctx);
            if (s == null) return false;
            plan.Modifiers.Add(new ShockPlannedModifier(s.IsBody ? 1 : 0, s.Scope, 1.0));
            plan.Scope = s.Scope;
            return true;
        }

        private static ShockFacts.FarmScope BlightScope(ShockContext ctx)
        {
            if (ctx.Facts == null) return null;
            List<ShockFacts.FarmScope> scopes = ctx.Facts.FarmScopes();
            return scopes.Count > 0 ? scopes[0] : null;
        }
    }
}
