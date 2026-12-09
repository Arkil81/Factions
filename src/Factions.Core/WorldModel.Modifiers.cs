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
    }
}
