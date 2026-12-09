using System;

namespace Factions.Core
{
    /// <summary>
    /// The engine's persisted mode (docs/world-shocks.md, Decided: the engine ships in dry-run). In
    /// <see cref="Dry"/> the engine computes and records everything and changes nothing; in
    /// <see cref="Armed"/> modifier shocks act. Grants and acts are armed separately
    /// (<see cref="ShocksDoc.GrantsArmed"/>, <see cref="ShocksDoc.ActsArmed"/>).
    /// </summary>
    public static class ShockMode
    {
        public const string Dry = "dry";
        public const string Armed = "armed";

        /// <summary><see cref="Armed"/> for exactly <c>armed</c> (any case); <see cref="Dry"/> for
        /// anything else, a missing value included. The engine never arms itself.</summary>
        public static string Parse(string value)
        {
            return string.Equals(value, Armed, StringComparison.OrdinalIgnoreCase) ? Armed : Dry;
        }
    }
}
