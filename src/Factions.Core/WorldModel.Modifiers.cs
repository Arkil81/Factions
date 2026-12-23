namespace Factions.Core
{
    public sealed partial class WorldModel
    {
        private WorldModifiers _modifiers = WorldModifiers.Identity;

        /// <summary>
        /// The temporary factors world shocks lay on the simulation (docs/world-shocks.md, Modifiers).
        /// <see cref="WorldModifiers.Identity"/> until a <see cref="ShockEngine"/> attaches its own with
        /// <see cref="ShockEngine.Attach"/>; setting null restores identity. Never persisted: a modifier is
        /// evaluated from the engine's state every time it is read.
        /// </summary>
        public WorldModifiers Modifiers
        {
            get { return _modifiers; }
            set { _modifiers = value ?? WorldModifiers.Identity; }
        }

        private readonly StandingBoard _standings = new StandingBoard();

        /// <summary>What each faction thinks of each other, as <see cref="Diplomacy.Drift"/> last posted it.
        /// Never persisted: it refills on the first pass.</summary>
        public StandingBoard Standings { get { return _standings; } }
    }
}
