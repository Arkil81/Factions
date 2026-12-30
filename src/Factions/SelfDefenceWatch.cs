using System;
using System.Collections.Generic;
using Factions.Core;
using Sandbox.Game.Entities;
using Sandbox.Game.Entities.Cube;
using Sandbox.Game.GameSystems;
using Sandbox.Game.World;
using VRage.Game.ModAPI;

namespace Factions
{
    /// <summary>
    /// The host half of <see cref="SelfDefenceFire"/>: notes which NPC faction trades hits with which
    /// hull, and answers whether a player's round absorbed by a station's zone is let off: fired in a
    /// fight, or inside the grace of a first warning. Used by
    /// both captures of absorbed fire, <see cref="PlayerSiegeManager"/> and <see cref="AgentSiege"/>, so
    /// the rule is the same on every server.
    ///
    /// <para>A repeated hit from one attacking entity on one grid is resolved once per
    /// <see cref="ResolveEvery"/>: the window it feeds is a minute long.</para>
    /// </summary>
    internal sealed class SelfDefenceWatch
    {
        private static readonly TimeSpan ResolveEvery = TimeSpan.FromSeconds(1);
        private static readonly TimeSpan HuntsEvery = TimeSpan.FromSeconds(1);
        private static readonly TimeSpan PruneEvery = TimeSpan.FromSeconds(30);
        /// <summary>A pilot who keeps attacking is reported again this often.</summary>
        private static readonly TimeSpan ReportEvery = TimeSpan.FromMinutes(1);

        private struct Pair : IEquatable<Pair>
        {
            public long Attacker, Grid;
            public bool Equals(Pair o) { return Attacker == o.Attacker && Grid == o.Grid; }
            public override bool Equals(object o) { return o is Pair && Equals((Pair)o); }
            public override int GetHashCode() { return Attacker.GetHashCode() * 397 ^ Grid.GetHashCode(); }
        }

        private readonly object _gate = new object();
        private readonly SelfDefenceFire _rule = new SelfDefenceFire();
        private readonly Dictionary<Pair, DateTime> _resolved = new Dictionary<Pair, DateTime>();
        private readonly Func<string, FactionState> _factionByTag;
        private readonly Action<long, string> _tell;
        private readonly Action<string> _note;
        private Dictionary<long, string> _hunters = new Dictionary<long, string>();
        private MyDamageSystem _damageSystem;
        private DateTime _nextHuntsUtc, _nextPruneUtc;
        private bool _closed;

        /// <param name="factionByTag">The faction a tag names, or null: read for its pacts and personality.</param>
        /// <param name="tell">(shooter, text): shows the shooter a notice.</param>
        /// <param name="note">Where the event line goes.</param>
        public SelfDefenceWatch(Func<string, FactionState> factionByTag, Action<long, string> tell,
                                Action<string> note)
        {
            _factionByTag = factionByTag;
            _tell = tell;
            _note = note;
            Current = this;
        }

        /// <summary>This server's watch, for the reputation patch; null once closed.</summary>
        internal static SelfDefenceWatch Current { get; private set; }

        /// <summary>True while Factions charges reputation for fire it has already counted.</summary>
        internal static bool Charging;

        // The last collision seen: SE charges reputation for it right after, as for a weapon.
        private long _collidedAttacker;
        private string _collidedTag;

        /// <summary>The pilots a hunt has hailed or is fighting, by this server's identity, with the
        /// hunter's tag. Null when there are none.</summary>
        public Func<List<KeyValuePair<long, string>>> Hunted { get; set; }

        /// <summary>(pilot, NPC tag): the pilot attacked that faction's station or ship. Raised from
        /// <see cref="Tick"/>, at most once a minute for a pair.</summary>
        public Action<long, string> Attacked { get; set; }

        // Attacks since the last tick, and when each pair was last reported.
        private readonly HashSet<KeyValuePair<long, string>> _attacks = new HashSet<KeyValuePair<long, string>>();
        private readonly Dictionary<KeyValuePair<long, string>, DateTime> _reported = new Dictionary<KeyValuePair<long, string>, DateTime>();

        private void ReportAttacks(DateTime nowUtc)
        {
            List<KeyValuePair<long, string>> due = null;
            lock (_gate)
            {
                if (_attacks.Count == 0) return;
                foreach (KeyValuePair<long, string> pair in _attacks)
                {
                    DateTime last;
                    if (_reported.TryGetValue(pair, out last) && nowUtc - last < ReportEvery) continue;
                    _reported[pair] = nowUtc;
                    if (due == null) due = new List<KeyValuePair<long, string>>();
                    due.Add(pair);
                }
                _attacks.Clear();
            }
            Action<long, string> attacked = Attacked;
            if (due == null || attacked == null) return;
            for (int i = 0; i < due.Count; i++) attacked(due[i].Key, due[i].Value);
        }

        /// <summary>SE keeps no way to remove an after-damage handler; this one is inert once closed.</summary>
        public void Close()
        {
            _closed = true;
            if (ReferenceEquals(Current, this)) Current = null;
        }

        /// <summary>From <see cref="HitReputationPatch"/>, before SE charges <paramref name="attacker"/> for damage to
        /// a block of <paramref name="attackedIdentity"/>: whether the charge is dropped, because the hit is
        /// inside its grace. SE charges an explosion before any damage handler has seen it, so the hit is
        /// judged here as well.</summary>
        internal bool Waives(long attacker, long attackedIdentity)
        {
            if (_closed || Charging || attacker == 0 || attackedIdentity == 0) return false;
            if (!IsPilot(attacker) || FactionsPlugin.IsHumanIdentity(attackedIdentity)) return false;
            MyFaction foe = MySession.Static.Factions.GetPlayerFaction(attackedIdentity);
            if (foe == null) return false;
            bool collision = _collidedAttacker == attacker && _collidedTag == foe.Tag;
            _collidedAttacker = 0;
            _collidedTag = null;
            return !collision && Hit(attacker, foe, null);
        }

        /// <summary>Judges a player's hit on an NPC faction's grid (<see cref="SelfDefenceFire.JudgeHit"/>): the first
        /// warns the shooter, one past the grace is an attack. True inside the grace. Not judged: pirates and
        /// a player faction's grids. A shooter who is already the faction's enemy gets no warning: a hit on its
        /// station is an attack at once, one on its ship is part of their war and is not reported.</summary>
        private bool Hit(long attacker, MyFaction foe, MyCubeGrid grid)
        {
            if (foe.FactionType == VRage.Game.MyFactionTypes.PlayerMade || foe.IsMember(attacker) || IsPirate(foe)) return false;
            DateTime now = DateTime.UtcNow;
            ZoneFireVerdict verdict;
            lock (_gate)
            {
                if (!_rule.IsAttacking(attacker, foe.Tag, now))
                {
                    Tuple<VRage.Game.MyRelationsBetweenFactions, int> rel =
                        MySession.Static.Factions.GetRelationBetweenPlayerAndFaction(attacker, foe.FactionId);
                    if (rel != null && rel.Item1 == VRage.Game.MyRelationsBetweenFactions.Enemies)
                    {
                        if (grid != null && WingWorld.HullOf(grid).IsStatic) _attacks.Add(new KeyValuePair<long, string>(attacker, foe.Tag));
                        return false;
                    }
                }
                verdict = _rule.JudgeHit(attacker, foe.Tag, now);
                if (verdict == ZoneFireVerdict.Attack) _attacks.Add(new KeyValuePair<long, string>(attacker, foe.Tag));
            }
            if (verdict == ZoneFireVerdict.Attack) return false;
            if (verdict == ZoneFireVerdict.WarnedFirst)
            {
                if (_note != null)
                    _note("HIT_WARNED npc=" + foe.Tag + " identity=" + attacker + (grid != null ? " grid=" + grid.EntityId : ""));
                if (_tell != null) _tell(attacker, PlayerSiegeNotice.HitWarned(foe.Tag, grid == null ? null : grid.IsStatic ? "station" : "ship"));
            }
            return true;
        }

        /// <summary>Per tick: binds to the session's damage system, refreshes the hunts and prunes.</summary>
        public void Tick(DateTime nowUtc)
        {
            if (_closed) return;
            MyDamageSystem system = MyDamageSystem.Static;
            if (system != null && !ReferenceEquals(system, _damageSystem))
            {
                ShieldAbsorption.Ensure();
                system.RegisterAfterDamageHandler(1000, OnAfterDamage);
                _damageSystem = system;
            }
            ReportAttacks(nowUtc);
            if (nowUtc >= _nextHuntsUtc)
            {
                _nextHuntsUtc = nowUtc + HuntsEvery;
                Func<List<KeyValuePair<long, string>>> source = Hunted;
                List<KeyValuePair<long, string>> list = source != null ? source() : null;
                var hunters = new Dictionary<long, string>();
                if (list != null)
                    for (int i = 0; i < list.Count; i++)
                        if (list[i].Key != 0) hunters[list[i].Key] = list[i].Value;
                _hunters = hunters;
            }
            if (nowUtc < _nextPruneUtc) return;
            _nextPruneUtc = nowUtc + PruneEvery;
            lock (_gate)
            {
                _rule.Prune(nowUtc);
                _resolved.Clear();
                var old = new List<KeyValuePair<long, string>>();
                foreach (KeyValuePair<KeyValuePair<long, string>, DateTime> kv in _reported)
                    if (nowUtc - kv.Value >= ReportEvery) old.Add(kv.Key);
                for (int i = 0; i < old.Count; i++) _reported.Remove(old[i]);
            }
        }

        private void OnAfterDamage(object target, MyDamageInformation info)
        {
            if (_closed || info.AttackerId == 0) return;
            try
            {
                var block = target as MySlimBlock;
                if (block == null || block.CubeGrid == null) return;
                if (info.Amount <= 0 && ShieldAbsorption.Of(target, info) <= 0) return;
                if (info.Type == VRage.Game.MyDamageType.Deformation) NoteCollision(info, block.CubeGrid);
                DateTime now = DateTime.UtcNow;
                var pair = new Pair { Attacker = info.AttackerId, Grid = block.CubeGrid.EntityId };
                lock (_gate)
                {
                    DateTime last;
                    if (_resolved.TryGetValue(pair, out last) && now - last < ResolveEvery) return;
                    _resolved[pair] = now;
                }
                long attacker = VanillaFleetSpawner.AttackerIdentityOf(info);
                if (attacker == 0) return;
                long hull;
                MyFaction foe;
                if (!IsPilot(attacker))
                {
                    foe = MySession.Static.Factions.GetPlayerFaction(attacker);
                    hull = WingWorld.HullOf(block.CubeGrid).EntityId;
                }
                else
                {
                    // A player's own hit is a fight when it is on pirates; on any other NPC's grid it is
                    // judged as an attack.
                    List<long> owners = block.CubeGrid.BigOwners;
                    if (owners == null || owners.Count == 0 || FactionsPlugin.IsHumanIdentity(owners[0])) return;
                    foe = MySession.Static.Factions.GetPlayerFaction(owners[0]);
                    if (foe == null) return;
                    hull = WingWorld.AttackerGridOf(info.AttackerId);
                    if (!IsPirate(foe))
                    {
                        // Taking a wreck apart and a collision are conduct, not an attack.
                        if (info.Type != VRage.Game.MyDamageType.Grind && info.Type != VRage.Game.MyDamageType.Deformation)
                            Hit(attacker, foe, block.CubeGrid);
                        return;
                    }
                }
                if (foe == null) return;
                lock (_gate) _rule.Fight(hull, foe.Tag, now);
            }
            catch { /* a throwing handler must not break SE's damage pipeline */ }
        }

        /// <summary>A human player, or a bench phantom standing in for one.</summary>
        private static bool IsPilot(long identityId)
        {
            return FactionsPlugin.IsHumanIdentity(identityId) || BenchPhantoms.IsPhantomIdentity(identityId);
        }

        private void NoteCollision(MyDamageInformation info, MyCubeGrid grid)
        {
            List<long> owners = grid.BigOwners;
            MyFaction struck = owners != null && owners.Count > 0 ? MySession.Static.Factions.GetPlayerFaction(owners[0]) : null;
            _collidedAttacker = struck != null ? VanillaFleetSpawner.AttackerIdentityOf(info) : 0;
            _collidedTag = struck != null ? struck.Tag : null;
        }

        /// <summary>A faction hostile to every player from the start (<see cref="TrespassLadder.StartsHostile"/>).</summary>
        private bool IsPirate(MyFaction faction)
        {
            FactionState state = _factionByTag != null ? _factionByTag(faction.Tag) : null;
            return TrespassLadder.StartsHostile(state != null ? Personalities.Get(state.PersonalityId) : null,
                                                faction.FactionType.ToString());
        }

        /// <summary>Whether a player's round into <paramref name="node"/>'s zone is let off and not
        /// counted. The first of a fight, and the first with no fight, write a line and tell the shooter.</summary>
        /// <param name="firingEntity">The launching block, or the grid it is on.</param>
        public bool Excuses(long shooter, string shooterTag, long firingEntity, SpatialNode node, string ammo)
        {
            if (_closed || node == null || shooter == 0 || PlayerSiege.IsOwnersFire(node, shooterTag)) return false;
            long hull = WingWorld.AttackerGridOf(firingEntity);
            string hunter, by;
            _hunters.TryGetValue(shooter, out hunter);
            ZoneFireVerdict verdict;
            lock (_gate)
            {
                verdict = _rule.Judge(shooter, hull, node.Id, node.OwnerFactionTag, hunter, Allied, DateTime.UtcNow, out by);
                if (verdict == ZoneFireVerdict.Attack && node.OwnerFactionTag != null)
                {
                    _rule.Attacked(shooter, node.OwnerFactionTag, DateTime.UtcNow);
                    _attacks.Add(new KeyValuePair<long, string>(shooter, node.OwnerFactionTag));
                }
            }
            if (verdict == ZoneFireVerdict.Attack) return false;
            if (verdict == ZoneFireVerdict.ExcusedFirst || verdict == ZoneFireVerdict.WarnedFirst)
            {
                bool excused = verdict == ZoneFireVerdict.ExcusedFirst;
                if (_note != null)
                    _note((excused ? "SIEGE_EXCUSED" : "SIEGE_WARNED") + " node=" + node.Id
                          + " owner=" + (node.OwnerFactionTag ?? "?") + " identity=" + shooter
                          + (excused ? " foe=" + by : "") + " hull=" + hull + " ammo=" + (ammo ?? "?"));
                if (_tell != null)
                    _tell(shooter, excused ? PlayerSiegeNotice.FireExcused(node, by) : PlayerSiegeNotice.FireWarned(node));
            }
            return true;
        }

        private bool Allied(string attackerTag, string ownerTag)
        {
            FactionState owner = _factionByTag != null ? _factionByTag(ownerTag) : null;
            return owner != null && Diplomacy.InPactWith(owner, attackerTag);
        }
    }
}
