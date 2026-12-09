namespace Factions.Core
{
    /// <summary>The family a shock belongs to. At most one shock of a domain is active at once.</summary>
    public enum ShockDomain : byte
    {
        Economic = 0,
        Political = 1,
        Natural = 2,
    }

    /// <summary>
    /// What a shock does to the faction it names (docs/world-shocks.md, Shock taxonomy, first axis).
    /// Decides eligibility only: a harmful shock and a windfall have different exclusion lists.
    /// </summary>
    public enum ShockAxis : byte
    {
        /// <summary>World-wide, no target.</summary>
        None = 0,
        Harm = 1,
        Windfall = 2,
    }

    /// <summary>
    /// The role a shock's target fills (docs/world-shocks.md, Which shock, and who). The fit of a
    /// candidate target to its role is one factor of the shock's leverage.
    /// </summary>
    public enum ShockRole : byte
    {
        /// <summary>No target: bank shocks, storms, commodity shocks.</summary>
        World = 0,
        /// <summary>The largest share of money or nodes. Hit.</summary>
        Dominant = 1,
        /// <summary>Low decision entropy, high Idle share. Hit or empowered.</summary>
        Stagnant = 2,
        /// <summary>Low wealth and node share, still awake. Empowered.</summary>
        Weak = 3,
        /// <summary>A weak faction bordering the dominant one. Empowered.</summary>
        Challenger = 4,
        /// <summary>Few neighbours, low standing with most of the roster. Empowered.</summary>
        Fringe = 5,
        /// <summary>A resurgent or fleet-hunting faction, scaled by how beaten down it is. Empowered.</summary>
        Pirates = 6,
    }

    /// <summary>
    /// How a shock acts on the world (docs/world-shocks.md, Effect model). Each class is armed
    /// separately; a shock of an unarmed class stays dry while armed classes run for real.
    /// </summary>
    public enum ShockEffectClass : byte
    {
        /// <summary>Temporary factors read through <see cref="WorldModifiers"/>. Armed by <c>arm</c>.</summary>
        Modifiers = 0,
        /// <summary>Real hulls or credits, never replenished. Armed by <c>arm grants</c>.</summary>
        Grants = 1,
        /// <summary>One-time permanent changes through existing Core paths. Armed by <c>arm acts</c>.</summary>
        Acts = 2,
    }

    /// <summary>Where a shock is in its life. Persisted as its byte value; append-only.</summary>
    public enum ShockPhase : byte
    {
        /// <summary>Chosen, waiting out its lead time; no effect yet.</summary>
        Brewing = 0,
        /// <summary>Factors rising from identity toward the peak.</summary>
        Ramp = 1,
        /// <summary>Factors at the peak.</summary>
        Plateau = 2,
        /// <summary>Factors falling back toward identity.</summary>
        Decay = 3,
        /// <summary>Over; kept only in history.</summary>
        Ended = 4,
    }
}
