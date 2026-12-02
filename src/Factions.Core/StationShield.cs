using System;
using System.Globalization;

namespace Factions.Core
{
    /// <summary>What a player station's owners are told about a raid on their shield.</summary>
    public enum ShieldNoticeKind
    {
        /// <summary>A raid has started its dwell at the node.</summary>
        Engaged,
        /// <summary>Raid fire emptied the shield and the zone is down.</summary>
        Broken,
        /// <summary>The raid has left.</summary>
        Ended,
    }

    /// <summary>One notice for the online members of <see cref="OwnerTag"/>, drained by the host.</summary>
    public struct ShieldNotice
    {
        public ShieldNoticeKind Kind;
        public string NodeId;
        public string OwnerTag;
        public string AttackerTag;
        /// <summary>The shield left, 0..1, when the notice was raised.</summary>
        public double Fraction;
        /// <summary>For <see cref="ShieldNoticeKind.Ended"/>: whether the raid broke the shield.</summary>
        public bool WasBroken;
    }

    /// <summary>
    /// A player faction's station shield against NPC raid fire (FAC-563).
    ///
    /// <para><b>Why.</b> A Factions station zone forbids Shooting to everyone inside it, the owner
    /// included, and SE has no per-faction action permission. Before this, a raid fired into a player
    /// station's zone while the owner inside could not answer, and the raid's first resolution then
    /// knocked the zone down onto the owner. Now raid fire can only damage the shield: the zone stays up, and
    /// the raid takes nothing, until that fire has emptied a pool sized to a real raid
    /// (<see cref="FactionTuning.RaidZonePlayerShieldPool"/>).</para>
    ///
    /// <para><b>One pool, two ways of filling it.</b> A station in the world is charged by the host
    /// with the fire its zone absorbs (<see cref="PlayerSiege.AbsorbZoneDamage(SpatialNode, FactionTuning, DateTime, double, string)"/>).
    /// A station nobody is near is not spawned and has no zone to shoot, so its dwell is charged
    /// at resolution from the raid's nominal DPS (<see cref="ChargeUnwatched"/>). Either way the pool
    /// is the node's ordinary siege pool, switched onto the shield's size and regeneration
    /// (<see cref="SpatialNode.ZoneShieldPool"/>), so the breach, the colour and the dashboard read it
    /// unchanged.</para>
    /// </summary>
    public static class StationShield
    {
        /// <summary>Whether a raid on <paramref name="n"/> meets a shield: the node carries a station
        /// and is held by <paramref name="owner"/>, a player faction, and the shield is not tuned off.</summary>
        public static bool Applies(SpatialNode n, FactionState owner, FactionTuning t)
        {
            return t != null && t.RaidZonePlayerShieldPool > 0
                && n != null && owner != null && owner.IsPlayerFaction
                && string.Equals(owner.Tag, n.OwnerFactionTag, StringComparison.Ordinal)
                && Economy.HasPhysicalStation(n);
        }

        /// <summary>Switches the node's pool onto the shield. Only a node with no siege running: a
        /// siege keeps the pool it began on, so a player's siege already under way is not swapped
        /// mid-fight. Returns true when the pool is the shield after the call.</summary>
        public static bool Arm(SpatialNode n, FactionTuning t)
        {
            if (n == null || t == null || t.RaidZonePlayerShieldPool <= 0) return false;
            if (n.ZoneShieldPool > 0) return true;
            if (n.SiegeStartedUtc != default(DateTime) || n.ZoneBreachedUtc != default(DateTime)) return false;
            n.ZoneShieldPool = t.RaidZonePlayerShieldPool;
            n.ZoneIntegrity = -1;                       // full
            n.ZoneIntegrityAtUtc = default(DateTime);
            return true;
        }

        /// <summary>True while the shield stands: the node is on the shield pool and its zone is up.
        /// A raid resolving now takes nothing.</summary>
        public static bool Holds(SpatialNode n, DateTime now)
        {
            return n != null && n.ZoneShieldPool > 0
                && n.ZoneBreachedUtc == default(DateTime)
                && PlayerSiege.ZoneShouldBeEnabled(n, now);
        }

        /// <summary>Charges the dwell of a raid on a station that is not in the world:
        /// <paramref name="raidDps"/> for <paramref name="dwellSeconds"/>, times
        /// <see cref="FactionTuning.RaidZoneAbstractHitShare"/>. A siege that starts here is dated
        /// back to the start of the dwell, because the raid has been on station for all of it; the
        /// breach then needs the same dwell and empty pool a watched station's does.</summary>
        public static PlayerSiege.SiegeStep ChargeUnwatched(SpatialNode n, FactionTuning t, DateTime now,
                                                            double raidDps, double dwellSeconds)
        {
            var none = new PlayerSiege.SiegeStep { Integrity = PlayerSiege.IntegrityOf(n, t, now) };
            if (n == null || t == null || n.ZoneShieldPool <= 0 || raidDps <= 0 || dwellSeconds <= 0
                || t.RaidZoneAbstractHitShare <= 0) return none;
            double damage = raidDps * dwellSeconds * t.RaidZoneAbstractHitShare;
            bool fresh = n.SiegeStartedUtc == default(DateTime);
            PlayerSiege.SiegeStep step;
            if (fresh)
            {
                n.SiegeStartedUtc = now.AddSeconds(-dwellSeconds);
                step = PlayerSiege.AbsorbZoneDamage(n, t, now, damage);
                step.SiegeStarted = true;
            }
            else step = PlayerSiege.AbsorbZoneDamage(n, t, now, damage);
            return step;
        }

        /// <summary>The shield left, as a whole percentage for a notice.</summary>
        public static int Percent(SpatialNode n, FactionTuning t, DateTime now)
        {
            if (n == null || n.ZoneShieldPool <= 0) return 100;
            if (n.ZoneBreachedUtc != default(DateTime)) return 0;
            return (int)Math.Round(PlayerSiege.IntegrityFraction(n, t, now) * 100.0);
        }

        /// <summary>The line the owner reads. A command response, not a log line, so it explains.</summary>
        public static string NoticeText(ShieldNotice n)
        {
            string pct = ((int)Math.Round(n.Fraction * 100.0)).ToString(CultureInfo.InvariantCulture) + "%";
            switch (n.Kind)
            {
                case ShieldNoticeKind.Engaged:
                    return n.AttackerTag + " raid at " + n.NodeId + ": your station's shield is holding (" + pct
                         + "). Their fire wears it down; no weapon can fire inside the zone until it breaks,"
                         + " so meet them from outside it.";
                case ShieldNoticeKind.Broken:
                    return n.NodeId + ": your station's shield is down. The zone is off while "
                         + n.AttackerTag + "'s raid stays.";
                default:
                    return n.AttackerTag + "'s raid on " + n.NodeId + " has left"
                         + (n.WasBroken ? "." : "; your shield held at " + pct + ".");
            }
        }
    }
}
