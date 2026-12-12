using System;

namespace Factions.Core
{
    /// <summary>
    /// The SE faction type a player faction's Factions station generates its contract board as.
    ///
    /// <para>SE posts station contracts only for a faction whose type is neither <c>None</c> nor
    /// <c>PlayerMade</c>, and sizes and mixes the board from that type's <c>MyFactionTypeDefinition</c>
    /// (<c>MaxContractCount</c>, <c>ChancesPerFactionType</c>). A player faction has neither, so for
    /// the duration of one board refill its station is generated as
    /// <see cref="FactionTuning.PlayerNodeContractFactionType"/>. Every player faction uses the same
    /// type.</para>
    /// </summary>
    public static class PlayerNodeContractPolicy
    {
        /// <summary>The vanilla type with the broadest board: deliveries and ObtainAndDeliver.</summary>
        public const string DefaultFactionType = "Trader";

        /// <summary>The type name to generate as, trimmed; null when <paramref name="configured"/> is
        /// empty or names a type SE never generates contracts for (<c>None</c>, <c>PlayerMade</c>),
        /// which leaves player-held boards empty.</summary>
        public static string Resolve(string configured)
        {
            if (configured == null) return null;
            string name = configured.Trim();
            if (name.Length == 0) return null;
            if (string.Equals(name, "None", StringComparison.OrdinalIgnoreCase)) return null;
            if (string.Equals(name, "PlayerMade", StringComparison.OrdinalIgnoreCase)) return null;
            return name;
        }
    }
}
