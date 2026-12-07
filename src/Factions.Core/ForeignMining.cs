using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// Rules for mining a deposit another faction owns: who may, and what the owner is paid.
    ///
    /// <para><b>Who may.</b> Any faction the owner does not bar
    /// (<see cref="Diplomacy.TradeBarred"/>: either side hostile, or either side embargoing), while
    /// <see cref="WorldModel.ForeignMiningOn"/> holds. An unowned node, or one whose owner has no
    /// state in the roster, has nobody to pay and stays closed.</para>
    ///
    /// <para><b>What is paid.</b> A fraction of the extracted ore's value to the owner -- its base
    /// value times the owner's scarcity of it at the deposit
    /// (<see cref="ForeignTripPolicy.OwnerScarcity"/>) -- charged at the Mine stop on what was actually
    /// loaded and paid to the owner. The fraction is the owner's rate:
    /// it falls on a straight line from <see cref="FactionTuning.ForeignMineFeeAtHostile"/> at
    /// <see cref="FactionTuning.HostileRelationThreshold"/> to
    /// <see cref="FactionTuning.ForeignMineFeeAtAlly"/> at
    /// <see cref="FactionTuning.AllyRelationThreshold"/>, read from the owner's standing toward the
    /// miner.</para>
    ///
    /// <para><b>The owner comes first.</b> A deposit takes
    /// <see cref="FactionTuning.MineMaxMinersPerDeposit"/> trips at once, whoever sent them. When the
    /// owner wants a slot on a full deposit that holds a foreign trip, that trip is cut short and
    /// leaves with what it has loaded (<see cref="MinePreemption"/>).</para>
    /// </summary>
    public static class ForeignMining
    {
        /// <summary>Whether <paramref name="node"/> belongs to some faction other than
        /// <paramref name="minerTag"/>. An unowned node is not foreign; it is unowned.</summary>
        public static bool IsForeign(SpatialNode node, string minerTag)
        {
            return node != null && node.OwnerFactionTag != null
                && !string.Equals(node.OwnerFactionTag, minerTag, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>Whether <paramref name="miner"/> may mine a deposit <paramref name="owner"/> holds.
        /// A null owner (no state for the node's tag) is closed: there is nobody to pay.</summary>
        public static bool IsOpenTo(FactionState owner, FactionState miner, FactionTuning tuning)
        {
            if (owner == null || miner == null) return false;
            return !Diplomacy.TradeBarred(owner, miner, tuning);
        }

        /// <summary>The owner's fee for <paramref name="minerTag"/>, as a fraction of base value.
        /// See the class summary.</summary>
        public static double FeeRate(FactionState owner, string minerTag, FactionTuning tuning)
        {
            if (owner == null || tuning == null) return 0;
            double atHostile = Math.Max(0, tuning.ForeignMineFeeAtHostile);
            double atAlly = Math.Max(0, tuning.ForeignMineFeeAtAlly);
            double span = tuning.AllyRelationThreshold - tuning.HostileRelationThreshold;
            if (span <= 0) return atHostile;
            double t = MathUtil.Clamp01((owner.RelationTo(minerTag) - tuning.HostileRelationThreshold) / span);
            return atHostile + (atAlly - atHostile) * t;
        }

        /// <summary>The roster entry for <paramref name="tag"/>, or null.</summary>
        public static FactionState StateOf(IList<FactionState> roster, string tag)
        {
            if (roster == null || tag == null) return null;
            for (int i = 0; i < roster.Count; i++)
                if (string.Equals(roster[i].Tag, tag, StringComparison.OrdinalIgnoreCase)) return roster[i];
            return null;
        }

        /// <summary>Why a foreign trip arriving at a deposit extracts nothing, or null when it may
        /// extract: <c>switched_off</c> or <c>closed</c> (no owner state, or barred).</summary>
        public static string ExtractionRefusal(bool foreignMiningOn, FactionState miner, FactionState owner,
            FactionTuning tuning)
        {
            if (!foreignMiningOn) return "switched_off";
            if (!IsOpenTo(owner, miner, tuning)) return "closed";
            return null;
        }

        /// <summary>The <see cref="FactionEventKind.MineRefused"/> amount for a refusal reason as
        /// <see cref="ExtractionRefusal"/> or the fee check names it; 0 for an unknown one.</summary>
        public static long RefusalCode(string refusal)
        {
            switch (refusal)
            {
                case "unaffordable": return FactionEvent.MineRefusedUnaffordable;
                case "closed": return FactionEvent.MineRefusedClosed;
                case "switched_off": return FactionEvent.MineRefusedSwitchedOff;
                default: return 0;
            }
        }

        /// <summary>The fee on <paramref name="value"/> credits of ore at <paramref name="rate"/>.</summary>
        public static long Fee(long value, double rate)
        {
            if (value <= 0 || rate <= 0) return 0;
            return (long)Math.Round(value * rate, MidpointRounding.AwayFromZero);
        }
    }
}
