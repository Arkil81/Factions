namespace Factions.Core
{
    /// <summary>
    /// Fire an energy shield took before any block did. The host reads each hit twice: once ahead of
    /// every mod's damage handler (the raw amount) and once after the handlers at SE's default
    /// priority, where shield mods such as NE Shields zero what their shield absorbs (the settled
    /// amount). The difference is the absorbed fire. It counts as having fired (attribution, a fight
    /// that was not unanswered) and never as damage: a hull, a siege's block damage and a loss stamp
    /// only see what reached a block.
    /// </summary>
    public static class AbsorbedFire
    {
        /// <summary>What was taken off a hit between its raw and settled reads, counted only for a
        /// hostile act (<see cref="CrewIntrusion.IsHostileAct"/>) with an attacker behind it: other mods
        /// at the same priorities zero collisions and their own welds, and neither is fire.</summary>
        public static double Of(double raw, double settled, long attackerId, string damageType)
        {
            if (attackerId == 0 || !CrewIntrusion.IsHostileAct(damageType)) return 0;
            double absorbed = raw - settled;
            return absorbed > 0 ? absorbed : 0;
        }
    }
}
