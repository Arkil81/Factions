using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// A kind's precondition, read off state: true when <paramref name="target"/> (null for a
    /// world-wide kind) may be hit or empowered now, with <paramref name="cause"/> the in-world reason
    /// in <c>key=value</c> form. A kind without a true cause is not eligible.
    /// </summary>
    public delegate bool ShockPrecondition(ShockContext ctx, string target, out string cause);

    /// <summary>What a precondition and a role's fit read. The engine builds one per beat.</summary>
    public sealed class ShockContext
    {
        public IList<FactionState> States;
        public WorldModel World;
        public FactionTuning Tuning;
        public DateTime Now;
        /// <summary>The beat's index reading.</summary>
        public StagnationReading Reading;
        /// <summary>The roster facts the roles and preconditions read: shares, nodes, hulls, borders.</summary>
        public ShockFacts Facts;
    }

    /// <summary>
    /// Fills <paramref name="plan"/> with what a kind does to <paramref name="target"/>: the factions it
    /// names after the target and the modifiers it lays. False when no plan exists (a partner the
    /// precondition named is gone). Deterministic: the same context gives the same plan.
    /// </summary>
    public delegate bool ShockPlanner(ShockContext ctx, string target, ShockPlan plan);

    /// <summary>One modifier a plan lays: which of the definition's <see cref="ShockDefinition.Modifiers"/>
    /// it instantiates, where, and the sign its peak's distance from identity takes.</summary>
    public struct ShockPlannedModifier
    {
        public int Spec;
        public ShockScope Scope;
        /// <summary>+1 keeps the spec's direction, -1 reverses it (a realignment's souring half).</summary>
        public double Sign;

        public ShockPlannedModifier(int spec, ShockScope scope, double sign)
        {
            Spec = spec;
            Scope = scope;
            Sign = sign;
        }
    }

    /// <summary>What a <see cref="ShockPlanner"/> produces for one target.</summary>
    public sealed class ShockPlan
    {
        /// <summary>The factions named after the target, in order.</summary>
        public readonly List<string> Others = new List<string>();
        public readonly List<ShockPlannedModifier> Modifiers = new List<ShockPlannedModifier>();
        /// <summary>The scope the shock is reported under; the target's faction scope when unset.</summary>
        public ShockScope? Scope;
    }

    /// <summary>One modifier a kind lays: its channel, the shape of its scope and its peak range
    /// before <see cref="FactionTuning.ShockMagnitudeScale"/>.</summary>
    public struct ShockModifierSpec
    {
        public ShockChannel Channel;
        public ShockScopeKind ScopeKind;
        /// <summary>The peak factor (or offset, additive channels) at the low end of the magnitude range.</summary>
        public double PeakMin;
        /// <summary>The peak at the high end.</summary>
        public double PeakMax;

        public ShockModifierSpec(ShockChannel channel, ShockScopeKind scopeKind, double peakMin, double peakMax)
        {
            Channel = channel;
            ScopeKind = scopeKind;
            PeakMin = peakMin;
            PeakMax = peakMax;
        }
    }

    /// <summary>A kind's time shape: ramp in, plateau, decay out, and a hard maximum. Hours.</summary>
    public struct ShockEnvelope
    {
        public double RampHours;
        public double PlateauMinHours;
        public double PlateauMaxHours;
        public double DecayHours;
        /// <summary>The longest the shock may last from onset, whatever ends it; 0 = ramp + plateau + decay.</summary>
        public double MaxHours;

        public ShockEnvelope(double rampHours, double plateauMinHours, double plateauMaxHours, double decayHours, double maxHours)
        {
            RampHours = rampHours;
            PlateauMinHours = plateauMinHours;
            PlateauMaxHours = plateauMaxHours;
            DecayHours = decayHours;
            MaxHours = maxHours;
        }
    }

    /// <summary>
    /// One row of the definition table (docs/world-shocks.md, Architecture): everything the engine
    /// knows about a kind. Editorial values (rates, affinities, envelopes, channel peaks) live here,
    /// not in tuning.
    /// </summary>
    public sealed class ShockDefinition
    {
        public ShockKind Kind;
        public ShockDomain Domain;
        public ShockRole Role;
        public ShockAxis Axis;
        public ShockEffectClass EffectClass;

        /// <summary>Further roles the target may fill; its fit is the best over <see cref="Role"/> and
        /// these. Empty for most kinds.</summary>
        public ShockRole[] AltRoles = new ShockRole[0];

        /// <summary>Null for a kind that is always eligible.</summary>
        public ShockPrecondition Precondition;

        /// <summary>Builds the kind's modifiers and further subjects for a target. Null lays nothing
        /// beyond the target itself (a grant).</summary>
        public ShockPlanner Planner;

        /// <summary>True for the fleet windfall: its effect is hulls placed in the recipient's
        /// <see cref="SpatialNode.ShipStock"/>, sized against the roster median.</summary>
        public bool GrantsHulls;

        /// <summary>The central bank policy mode (<c>contract</c>, <c>expand</c>) whose end resolves the
        /// shock: once the bank has read that mode since onset and reads another on the plateau, the shock
        /// enters its decay and ends with <c>reason=resolved</c>. Null for a kind that runs its envelope.</summary>
        public string EndsWhenBankLeaves;

        /// <summary>How strongly the kind moves each indicator, indexed by <see cref="StagnationIndicator"/>.
        /// Missing entries read 0.</summary>
        public double[] Affinity = new double[StagnationIndicators.Count];

        /// <summary>The modifiers the kind lays. Empty for a pure grant or act.</summary>
        public ShockModifierSpec[] Modifiers = new ShockModifierSpec[0];

        public ShockEnvelope Envelope;

        /// <summary>Lead time range from brewing to onset, hours. Both 0 for a shock that is not
        /// foreshadowed.</summary>
        public double LeadMinHours;
        public double LeadMaxHours;

        /// <summary>Days before the same kind may brew again.</summary>
        public double CooldownDays;

        /// <summary>Base hazard, onsets per week, before tension, leverage and novelty.</summary>
        public double RatePerWeek;

        /// <summary>The kind's affinity for <paramref name="indicator"/>; 0 when unset.</summary>
        public double AffinityFor(StagnationIndicator indicator)
        {
            int i = (int)indicator;
            return Affinity != null && i >= 0 && i < Affinity.Length ? Affinity[i] : 0.0;
        }

        /// <summary>
        /// True for an ore windfall: a modifier-class windfall whose every modifier is an
        /// <see cref="ShockChannel.OreYield"/> factor on the target faction (the ore strike, the tech
        /// breakthrough). The one targeted kind a player faction may receive (docs/world-shocks.md, open
        /// question 11): it scales what the faction's own ground yields and touches no grid, inventory or
        /// wallet.
        /// </summary>
        public bool IsOreWindfall
        {
            get
            {
                if (Axis != ShockAxis.Windfall || EffectClass != ShockEffectClass.Modifiers || GrantsHulls) return false;
                if (Modifiers == null || Modifiers.Length == 0) return false;
                foreach (ShockModifierSpec m in Modifiers)
                    if (m.Channel != ShockChannel.OreYield || m.ScopeKind != ShockScopeKind.Faction) return false;
                return true;
            }
        }

        /// <summary>True when the kind is told in advance (a non-zero lead).</summary>
        public bool Foreshadowed { get { return LeadMaxHours > 0; } }
    }
}
