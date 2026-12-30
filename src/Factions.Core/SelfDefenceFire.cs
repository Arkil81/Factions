using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>How a player's fire absorbed by a station's safe zone is judged.</summary>
    public enum ZoneFireVerdict
    {
        /// <summary>An attack on the station: charged, and it opens or feeds a siege.</summary>
        Attack = 0,
        /// <summary>Fired while the shooter was in a fight with somebody else: not counted.</summary>
        Excused = 1,
        /// <summary><see cref="Excused"/>, and the first such round of this fight at this station: the
        /// shooter is told.</summary>
        ExcusedFirst = 2,
        /// <summary>Inside <see cref="SelfDefenceFire.WarningGrace"/> of the warning: not counted.</summary>
        Warned = 3,
        /// <summary>The first stray round at this station, with no fight to explain it: not counted, and
        /// the shooter is warned.</summary>
        WarnedFirst = 4
    }

    /// <summary>
    /// Whether a player's fire into a station's safe zone is an attack on the station or a miss in a
    /// fight with somebody else. A round is excused while the hull that fired it is in a fight -- a hit
    /// inside <see cref="FightWindow"/>, by an NPC faction on the hull or by the hull on pirates -- with a
    /// faction that is neither the station's owner nor its pact partner, or while such a faction's hunt holds its hail or its fight open against the shooter. The
    /// owner's own guns and its partners' Guards never excuse fire at it: they are what answers an attack.
    ///
    /// <para>Outside a fight the first round brings a warning, and nothing counts for
    /// <see cref="WarningGrace"/>: a volley already in the air when its first round lands is one mistake,
    /// however many rounds it holds. One grace per shooter and station in <see cref="AttackMemory"/>.</para>
    ///
    /// <para>A shooter whose fire at a station was counted keeps being counted there for
    /// <see cref="AttackMemory"/>, whoever joins in: a siege does not pause because pirates turn up.</para>
    ///
    /// <para>SE-free; the host reports the hits and supplies the pacts. Not thread-safe: the host locks.</para>
    ///
    /// <para>Provenance: FAC-746. Design: docs/economy-territory.md, "Fire in self-defence".</para>
    /// </summary>
    public sealed class SelfDefenceFire
    {
        /// <summary>How long after the last hit the hull still counts as in the fight: long enough to
        /// bridge a pass between two bursts, short enough that a beaten attacker stops excusing fire
        /// about a minute later.</summary>
        public static readonly TimeSpan FightWindow = TimeSpan.FromSeconds(60);

        /// <summary>How long a counted round keeps the shooter's later fire at that station counted, and
        /// how long after a warning before another is owed.</summary>
        public static readonly TimeSpan AttackMemory = TimeSpan.FromMinutes(10);

        /// <summary>How long after a warning fire at the station is still not counted: long enough for the
        /// rest of a volley to land and for the shooter to let go of the trigger.</summary>
        public static readonly TimeSpan WarningGrace = TimeSpan.FromSeconds(10);

        private readonly Dictionary<long, Dictionary<string, DateTime>> _hits =
            new Dictionary<long, Dictionary<string, DateTime>>();
        // shooter|node -> the last excused round, so one fight is announced once.
        private readonly Dictionary<string, DateTime> _excused = new Dictionary<string, DateTime>(StringComparer.Ordinal);

        // shooter|node -> the last counted round.
        private readonly Dictionary<string, DateTime> _attacks = new Dictionary<string, DateTime>(StringComparer.Ordinal);

        // shooter|node -> when the shooter was warned.
        private readonly Dictionary<string, DateTime> _warned = new Dictionary<string, DateTime>(StringComparer.Ordinal);

        /// <summary><paramref name="hullId"/> and an NPC faction traded a hit: the faction's weapon hit the
        /// hull, or the hull's hit pirates. The host decides which hits qualify.</summary>
        public void Fight(long hullId, string foeTag, DateTime nowUtc)
        {
            if (hullId == 0 || string.IsNullOrEmpty(foeTag)) return;
            Dictionary<string, DateTime> by;
            if (!_hits.TryGetValue(hullId, out by))
            {
                by = new Dictionary<string, DateTime>(StringComparer.Ordinal);
                _hits[hullId] = by;
            }
            by[foeTag] = nowUtc;
        }

        /// <param name="hunterTag">The faction whose hunt has hailed or is fighting the shooter, or null.</param>
        /// <param name="allied">(foe, owner): whether the two hold a pact.</param>
        /// <param name="foeTag">Who the shooter was fighting, when excused; otherwise null.</param>
        public ZoneFireVerdict Judge(long shooterIdentity, long firingHull, string nodeId, string ownerTag,
                                     string hunterTag, Func<string, string, bool> allied, DateTime nowUtc,
                                     out string foeTag)
        {
            string key = shooterIdentity.ToString(System.Globalization.CultureInfo.InvariantCulture) + "|" + nodeId;
            DateTime last;
            foeTag = null;
            if (_attacks.TryGetValue(key, out last) && nowUtc - last <= AttackMemory)
            {
                _attacks[key] = nowUtc;
                return ZoneFireVerdict.Attack;
            }
            foeTag = Excuses(hunterTag, ownerTag, allied) ? hunterTag : LiveFoe(firingHull, ownerTag, allied, nowUtc);
            if (foeTag == null)
            {
                if (!_warned.TryGetValue(key, out last) || nowUtc - last > AttackMemory)
                {
                    _warned[key] = nowUtc;
                    return ZoneFireVerdict.WarnedFirst;
                }
                if (nowUtc - last <= WarningGrace) return ZoneFireVerdict.Warned;
                _attacks[key] = nowUtc;
                return ZoneFireVerdict.Attack;
            }

            bool first = !_excused.TryGetValue(key, out last) || nowUtc - last > FightWindow;
            _excused[key] = nowUtc;
            return first ? ZoneFireVerdict.ExcusedFirst : ZoneFireVerdict.Excused;
        }

        /// <summary>A hit on an NPC faction's own ship or station blocks: warned first and not counted for
        /// <see cref="WarningGrace"/>, then an attack, whoever else the shooter is fighting. One grace per
        /// shooter and faction in <see cref="AttackMemory"/>.</summary>
        public ZoneFireVerdict JudgeHit(long shooterIdentity, string ownerTag, DateTime nowUtc)
        {
            string ignored;
            return Judge(shooterIdentity, 0, HitKey(ownerTag), ownerTag, null, null, nowUtc, out ignored);
        }

        /// <summary>The shooter's fire at one of the faction's stations was counted, so their hits on it
        /// count too, without a grace.</summary>
        public void Attacked(long shooterIdentity, string ownerTag, DateTime nowUtc)
        {
            _attacks[shooterIdentity.ToString(System.Globalization.CultureInfo.InvariantCulture) + "|" + HitKey(ownerTag)] = nowUtc;
        }

        /// <summary>Whether a hit by the shooter on the faction was counted inside <see cref="AttackMemory"/>.</summary>
        public bool IsAttacking(long shooterIdentity, string ownerTag, DateTime nowUtc)
        {
            DateTime last;
            return _attacks.TryGetValue(shooterIdentity.ToString(System.Globalization.CultureInfo.InvariantCulture) + "|" + HitKey(ownerTag), out last)
                && nowUtc - last <= AttackMemory;
        }

        // A colon is never in a node id.
        private static string HitKey(string ownerTag) { return "hit:" + ownerTag; }

        private string LiveFoe(long hull, string ownerTag, Func<string, string, bool> allied, DateTime nowUtc)
        {
            Dictionary<string, DateTime> by;
            if (hull == 0 || !_hits.TryGetValue(hull, out by)) return null;
            string best = null;
            DateTime bestUtc = DateTime.MinValue;
            foreach (KeyValuePair<string, DateTime> kv in by)
            {
                if (nowUtc - kv.Value > FightWindow || kv.Value <= bestUtc) continue;
                if (!Excuses(kv.Key, ownerTag, allied)) continue;
                best = kv.Key;
                bestUtc = kv.Value;
            }
            return best;
        }

        private static bool Excuses(string foeTag, string ownerTag, Func<string, string, bool> allied)
        {
            if (string.IsNullOrEmpty(foeTag)) return false;
            if (string.Equals(foeTag, ownerTag, StringComparison.OrdinalIgnoreCase)) return false;
            return allied == null || ownerTag == null || !allied(foeTag, ownerTag);
        }

        /// <summary>Drops what no longer decides anything.</summary>
        public void Prune(DateTime nowUtc)
        {
            if (_hits.Count > 0)
            {
                var stale = new List<long>();
                foreach (KeyValuePair<long, Dictionary<string, DateTime>> hull in _hits)
                {
                    bool live = false;
                    foreach (DateTime at in hull.Value.Values)
                        if (nowUtc - at <= FightWindow) { live = true; break; }
                    if (!live) stale.Add(hull.Key);
                }
                for (int i = 0; i < stale.Count; i++) _hits.Remove(stale[i]);
            }
            DropOlder(_excused, nowUtc, FightWindow);
            DropOlder(_attacks, nowUtc, AttackMemory);
            DropOlder(_warned, nowUtc, AttackMemory);
        }

        private static void DropOlder(Dictionary<string, DateTime> stamps, DateTime nowUtc, TimeSpan age)
        {
            if (stamps.Count == 0) return;
            var stale = new List<string>();
            foreach (KeyValuePair<string, DateTime> kv in stamps)
                if (nowUtc - kv.Value > age) stale.Add(kv.Key);
            for (int i = 0; i < stale.Count; i++) stamps.Remove(stale[i]);
        }

        /// <summary>Everything held: hulls in a fight, fights announced, warnings and attacks remembered.</summary>
        public int Count { get { return _hits.Count + _excused.Count + _attacks.Count + _warned.Count; } }
    }
}
