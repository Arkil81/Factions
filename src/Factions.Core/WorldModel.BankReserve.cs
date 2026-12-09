using System.Collections.Generic;

namespace Factions.Core
{
    public sealed partial class WorldModel
    {
        /// <summary>
        /// The reserve ratio the central bank sets its target at:
        /// <see cref="FactionTuning.CentralBankReserveRatio"/> times the world
        /// <see cref="ShockChannel.BankReserve"/> factor (docs/world-shocks.md, credit crunch and easy
        /// money). Exactly the tuning value while <see cref="Modifiers"/> is identity. The bank reaches a
        /// moved target in its own bounded steps.
        /// </summary>
        public double EffectiveReserveRatio
        {
            get
            {
                double ratio = Tuning.CentralBankReserveRatio;
                WorldModifiers m = _modifiers;
                return m.IsIdentity ? ratio : ratio * m.Factor(ShockChannel.BankReserve, ShockScope.World);
            }
        }

        /// <summary>The target money supply the anchored world collateral would give at
        /// <paramref name="ratio"/>; 0 for a ratio at or below zero. Read-only.</summary>
        public long GetTargetMoneySupplyAtRatio(double ratio, IList<FactionState> states = null)
        {
            return TargetAtRatio(AnchoredCollateral(GetWorldCollateralValue(states)), ratio);
        }

        private static long TargetAtRatio(long anchoredCollateral, double ratio)
        {
            if (ratio <= 0) return 0;
            return (long)(anchoredCollateral * ratio);
        }
    }
}
