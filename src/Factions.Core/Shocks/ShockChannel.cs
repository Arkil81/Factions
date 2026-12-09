namespace Factions.Core
{
    /// <summary>
    /// A quantity a shock can scale, read through <see cref="WorldModifiers.Factor"/> at exactly one
    /// seam in Core (docs/world-shocks.md, Modifiers). Persisted as its byte value; append-only.
    ///
    /// <para>Multiplicative channels answer 1 at identity and stack by product. Additive channels
    /// (<see cref="StandingBias"/>, <see cref="TraitDelta"/>, <see cref="TemperatureDelta"/>) answer 0
    /// at identity and stack by sum; <see cref="ShockChannels.IsAdditive"/> tells them apart.</para>
    /// </summary>
    public enum ShockChannel : byte
    {
        /// <summary>Ore a node yields at its hold. Scope: node, faction or body.</summary>
        OreYield = 0,
        /// <summary>The reference stock a node wants of one item. Scope: item key.</summary>
        DemandFactor = 1,
        /// <summary>The central bank's reserve ratio. Scope: world.</summary>
        BankReserve = 2,
        /// <summary>A bias on one ordered pair's standing target. Additive. Scope: faction pair.</summary>
        StandingBias = 3,
        /// <summary>The rate a node's hold decays. Scope: node, with its owner's tag as the scope's
        /// second part, so the factor lapses when the node changes hands.</summary>
        HoldDecay = 4,
        /// <summary>A drill's mining rate at a deposit. Scope: the deposit's owner, body or zone.</summary>
        MineRate = 5,
        /// <summary>A farm's crop yield. Scope: the crop's item key, the farm's body, or the world.</summary>
        FarmYield = 6,
        /// <summary>Catch odds and route price for convoys crossing a zone, with or without an owner. Scope: zone.</summary>
        TransitHazard = 7,
        /// <summary>A shift on one personality trait. Additive. Scope: faction, with the trait's key
        /// as the scope's second part (<see cref="EffectivePersonality.TraitScope"/>).</summary>
        TraitDelta = 8,
        /// <summary>A shift on a faction's decision temperature. Additive. Scope: faction.</summary>
        TemperatureDelta = 9,
    }

    /// <summary>Per-channel facts: identity, how factors stack, and the band a stacked value is
    /// clamped to.</summary>
    public static class ShockChannels
    {
        /// <summary>The number of declared channels; every value of <see cref="ShockChannel"/> is below it.</summary>
        public const int Count = 10;

        /// <summary>True for a channel whose factors are offsets that sum, with identity 0.</summary>
        public static bool IsAdditive(ShockChannel channel)
        {
            return channel == ShockChannel.StandingBias
                || channel == ShockChannel.TraitDelta
                || channel == ShockChannel.TemperatureDelta;
        }

        /// <summary>What the channel reads with nothing active: 0 for an additive channel, 1 otherwise.</summary>
        public static double Identity(ShockChannel channel)
        {
            return IsAdditive(channel) ? 0.0 : 1.0;
        }

        /// <summary>
        /// The band a stacked value is clamped to. A channel with no band in this table is not clamped;
        /// the slice that adds a channel's seam adds its band here.
        /// </summary>
        public static bool TryBand(ShockChannel channel, out double min, out double max)
        {
            switch (channel)
            {
                case ShockChannel.OreYield: min = 0.25; max = 3.0; return true;
                case ShockChannel.StandingBias: min = -0.4; max = 0.4; return true;
                case ShockChannel.BankReserve: min = 0.8; max = 1.2; return true;
                case ShockChannel.DemandFactor: min = 0.25; max = 3.0; return true;
                case ShockChannel.HoldDecay: min = 0.5; max = 3.0; return true;
                case ShockChannel.TraitDelta: min = -0.3; max = 0.3; return true;
                case ShockChannel.TemperatureDelta: min = -0.3; max = 0.3; return true;
                case ShockChannel.MineRate: min = 0.25; max = 2.0; return true;
                case ShockChannel.FarmYield: min = 0.25; max = 2.0; return true;
                case ShockChannel.TransitHazard: min = 1.0; max = 3.0; return true;
                default: min = double.NegativeInfinity; max = double.PositiveInfinity; return false;
            }
        }

        /// <summary><paramref name="value"/> clamped to the channel's band; unchanged for a channel
        /// with none.</summary>
        public static double Clamp(ShockChannel channel, double value)
        {
            double min, max;
            if (!TryBand(channel, out min, out max)) return value;
            return value < min ? min : value > max ? max : value;
        }
    }
}
