using System;
using System.Collections.Generic;
using Factions.Core;
using Sandbox.Game.World;

namespace Factions
{
    /// <summary>
    /// Attribution (docs/player-base-raids.md §2, slice 2): what a player did to an NPC faction, kept
    /// against the player's owner key on the faction it was done to (<see cref="FightLedger.RecordPlayerAct"/>).
    /// Three acts: a fleet hull destroyed or shot out of action by the player's fire, a hull ground by
    /// them, and an occupation of the faction's station. Nothing decides on the record yet.
    /// </summary>
    public sealed partial class FactionRuntime
    {
        /// <summary>Records <paramref name="kind"/> by <paramref name="identity"/> against
        /// <paramref name="victim"/> and logs <c>PLAYER_ACT</c>. <paramref name="identity"/> must already
        /// be judged a human player. <paramref name="factionId"/> is their SE faction, or -1 to look it
        /// up here. Nothing is recorded against a player faction, nor for a member of a Factions NPC
        /// faction. Answers whether it was recorded.</summary>
        internal bool RecordPlayerAct(FactionState victim, long identity, long factionId, PlayerActKind kind,
                                      string place, string detail)
        {
            if (victim == null || victim.IsPlayerFaction || identity == 0) return false;
            string actorTag = null;
            if (factionId < 0)
            {
                factionId = 0;
                var mine = MySession.Static != null && MySession.Static.Factions != null
                    ? MySession.Static.Factions.TryGetPlayerFaction(identity) : null;
                if (mine != null) { factionId = mine.FactionId; actorTag = mine.Tag; }
            }
            else if (factionId != 0 && MySession.Static != null && MySession.Static.Factions != null)
            {
                var theirs = MySession.Static.Factions.TryGetFactionById(factionId);
                if (theirs != null) actorTag = theirs.Tag;
            }
            if (actorTag != null)
            {
                FactionState actor = FindFaction(actorTag);
                if (actor != null && (!actor.IsPlayerFaction || actor == victim)) return false;
            }

            string key = PlayerSiteBook.OwnerKeyOf(factionId, identity);
            PlayerAct act = FightLedger.RecordPlayerAct(victim, key, identity, kind, place, _world.UtcNow,
                                                        _tuning != null ? _tuning.PlayerActCap : 32);
            if (act.Count == 0) return false;
            _log.Write("PLAYER_ACT " + victim.Tag + " owner=" + key + " identity=" + identity
                       + " kind=" + kind + " place=" + (place ?? "-") + " count=" + act.Count
                       + (string.IsNullOrEmpty(detail) ? "" : " " + detail));
            return true;
        }

        /// <summary>A hull of <paramref name="fleet"/> was destroyed or shot out of action: when the
        /// last hostile hit on it, inside <see cref="DisabledHull.HostileHitWindow"/>, came from a
        /// human player's fire, it is their act. <paramref name="attackerGrid"/> 0 reads the hit
        /// from the spawner. Answers the shooter's identity, 0 when none resolved.</summary>
        private long RecordHullKill(FactionState st, PendingFleetAction fleet, long hullEid, long attackerGrid, DateTime now)
        {
            var vanilla = _spawner as VanillaFleetSpawner;
            if (vanilla == null || hullEid <= 0) return 0;
            if (attackerGrid == 0)
            {
                DateTime? hit = vanilla.LastHostileHit(hullEid, fleet.ActorTag, out attackerGrid);
                if (!hit.HasValue || now - hit.Value > DisabledHull.HostileHitWindow) return 0;
            }
            long identity;
            if (!vanilla.HostileActor(hullEid, attackerGrid, out identity)) return identity;
            RecordPlayerAct(st ?? FindFaction(fleet.ActorTag), identity, -1, PlayerActKind.HullDestroyed,
                            WhereFought(fleet, now), "fleet=" + fleet.LogId + " hull=" + hullEid + " shotBy=" + attackerGrid);
            return identity;
        }

        /// <summary>A hull ground by a player on this server (<see cref="CrewIntruders"/>, which has
        /// judged them human and an outsider): their act when the hull is an NPC faction's.</summary>
        internal void RecordGrind(long identity, long factionId, string victimTag, long hullEid)
        {
            RecordPlayerAct(FindFaction(victimTag), identity, factionId, PlayerActKind.HullGround, null,
                            "hull=" + hullEid);
        }

        /// <summary>Authority: the acts an agent judged, recorded as if done here.</summary>
        internal void RecordAgentActs(List<NexusPlayerAct> acts, byte homeServerId)
        {
            if (acts == null) return;
            for (int i = 0; i < acts.Count; i++)
            {
                NexusPlayerAct a = acts[i];
                PlayerActKind kind;
                if (a == null || a.Identity == 0 || !Enum.TryParse(a.Kind, out kind)
                    || !Enum.IsDefined(typeof(PlayerActKind), kind)) continue;
                RecordPlayerAct(FindFaction(a.Victim), a.Identity, Math.Max(0, a.Faction), kind, a.Place,
                                (a.Hull != 0 ? "hull=" + a.Hull + " " : "") + "server=" + homeServerId);
            }
        }

        /// <summary>Bridge and chat verb <c>factions acts [tag]</c>.</summary>
        internal string DescribePlayerActs(string tag)
        {
            return FightLedger.DescribePlayerActs(_states, tag, _world.UtcNow,
                _tuning != null ? _tuning.WarFatigueActWindowSeconds : FactionTuning.DefaultWarFatigueActWindowSeconds);
        }

        /// <summary>Bridge and chat verb <c>factions threat [tag]</c>: each NPC faction's player threat
        /// and the armed player ships it remembers.</summary>
        internal string DescribePlayerThreat(string tag)
        {
            return PlayerForceBook.Describe(_states, tag, _tuning, FeatureSwitch.IsOn(FeatureSwitch.PlayerThreat), _world.UtcNow);
        }
    }
}
