using System;
using System.Collections.Generic;
using Factions.Core;

namespace Factions
{
    /// <summary>The host side of a player hunt (FAC-617 slice 4b, docs/fleet-doctrine-plan.md "4b
    /// Player ships"): on the plugin's 5 s pilot pass, each live player hunt is handed what SE knows
    /// of its prey and its own hulls (<see cref="PlayerPreySighting"/>), <see cref="PlayerHunts.Step"/>
    /// decides, and the outcome is executed here and by the plugin's callbacks: the hail, the
    /// reputation, the turrets. Every decision is Core's.</summary>
    public sealed partial class FactionRuntime
    {
        /// <summary>Set by the plugin: a fresh reading of the prey ship (grid id, pilot identity), or
        /// null when the grid is gone from every shard this server hears from.</summary>
        internal Func<long, long, PlayerContact?> PreyContact;

        /// <summary>Set by the plugin: speak the toll hail to the pilot (hunter state, hunter).</summary>
        internal Action<FactionState, PendingFleetAction> SendTollHail;

        /// <summary>Set by the plugin: the pilot refused, let the window run out, could not pay or fired
        /// first — charge the reputation (hunter state, hunter, reason).</summary>
        internal Action<FactionState, PendingFleetAction, string> ChargeTollRefusal;

        /// <summary>Whether the restart check (<see cref="PlayerHunts.AfterRestart"/>) has run in this
        /// process: an offer cannot outlive the process that made it.</summary>
        private bool _playerHuntsRestarted;

        private readonly List<string> _playerHuntLog = new List<string>();

        /// <summary>See <see cref="PlayerHunts.Engaged"/>.</summary>
        internal List<KeyValuePair<long, string>> HuntedPilots() { return PlayerHunts.Engaged(_states); }

        /// <summary>One tracking pass over every live player hunt. Call on the 5 s pilot pass; a no-op
        /// with <c>fleet-hunts</c> off.</summary>
        internal void TickPlayerHunts()
        {
            if (!FeatureSwitch.IsOn(FeatureSwitch.FleetHunts) || _world == null) return;
            _playerHuntLog.Clear();
            try
            {
                if (!_playerHuntsRestarted)
                {
                    _playerHuntsRestarted = true;
                    PlayerHunts.AfterRestart(_states, _world, _tuning, _playerHuntLog);
                }

                var vanilla = _spawner as VanillaFleetSpawner;
                DateTime now = _world.UtcNow;
                for (int si = 0; si < _states.Count; si++)
                {
                    FactionState st = _states[si];
                    if (st == null) continue;
                    for (int fi = 0; fi < st.PendingFleets.Count; fi++)
                    {
                        PendingFleetAction h = st.PendingFleets[fi];
                        if (!PlayerHunts.IsPlayerHunt(h) || !HuntPolicy.IsLiveHunt(h)) continue;
                        StepPlayerHunt(si, fi, vanilla, now);
                    }
                }
            }
            finally
            {
                for (int i = 0; i < _playerHuntLog.Count; i++) _log.Write(_playerHuntLog[i]);
            }
        }

        private void StepPlayerHunt(int si, int fi, VanillaFleetSpawner vanilla, DateTime now)
        {
            FactionState st = _states[si];
            PendingFleetAction h = st.PendingFleets[fi];
            long lead = h.MaterialisedEntityId;
            bool materialised = lead > 0 && vanilla != null;

            var sighting = new PlayerPreySighting();
            bool fired = false;
            if (materialised)
            {
                // The fight is counted while it happens: a grid despawned later has nothing to read.
                CollectHullEids(h, lead);
                BankFightDamage(vanilla, ref h, _hullEids);
                for (int k = 0; k < _hullEids.Count && !fired; k++)
                {
                    long attacker;
                    if (vanilla.RecentHostileHit(_hullEids[k], st.Tag, now, out attacker).HasValue
                        && attacker == h.HuntPreyGridId) fired = true;
                }
                st.PendingFleets[fi] = h;
                Vec3? at = vanilla.GetGridPositionKm(lead);
                sighting.HunterPosKm = at.HasValue ? at.Value : h.CurrentPosKm(now, _tuning);
            }
            else sighting.HunterPosKm = h.CurrentPosKm(now, _tuning);
            sighting.HunterMaterialised = materialised;
            sighting.PilotFired = fired;

            PlayerContact? prey = PreyContact != null ? PreyContact(h.HuntPreyGridId, h.HuntPreyIdentityId) : null;
            if (prey.HasValue)
            {
                PlayerContact c = prey.Value;
                c.Hostile = IsEnemies(FounderOf(st), h.HuntPreyIdentityId);
                sighting.Found = true;
                sighting.PosKm = c.PositionKm;
                sighting.Facts = PlayerPreyFacts.Of(c, _world);
            }

            PlayerHuntOutcome outcome = PlayerHunts.Step(_states, si, fi, sighting, _world, _tuning, _playerHuntLog);
            PendingFleetAction after = st.PendingFleets[fi];
            if (outcome == PlayerHuntOutcome.Hailed && SendTollHail != null) SendTollHail(st, after);
            else if (outcome == PlayerHuntOutcome.Refused && ChargeTollRefusal != null)
                ChargeTollRefusal(st, after, after.HuntFireReason ?? PlayerHunts.RefusedTimeout);
            if (materialised) vanilla.HoldTurrets(lead, after.EscortEntityIds, PlayerHunts.HoldsFire(after));
        }

        /// <summary>The open toll offer to <paramref name="pilot"/>, for the chat reader; false when
        /// none.</summary>
        internal bool FindTollOffer(long pilot, out FactionState hunter, out PendingFleetAction fleet)
        {
            hunter = null;
            fleet = default(PendingFleetAction);
            int si, fi;
            if (!FeatureSwitch.IsOn(FeatureSwitch.FleetHunts) || !PlayerHunts.FindOpenOffer(_states, pilot, out si, out fi))
                return false;
            hunter = _states[si];
            fleet = hunter.PendingFleets[fi];
            return true;
        }

        /// <summary>The pilot answered the toll: <paramref name="paid"/> when the plugin debited the
        /// wallet, otherwise <paramref name="refusal"/> (<see cref="PlayerHunts.RefusedNo"/> or
        /// <see cref="PlayerHunts.RefusedNoMoney"/>). False when no offer to them is open any more.</summary>
        internal bool AnswerToll(long pilot, bool paid, string refusal)
        {
            int si, fi;
            if (!PlayerHunts.FindOpenOffer(_states, pilot, out si, out fi)) return false;
            var log = new List<string>();
            bool done = paid
                ? PlayerHunts.Pay(_states, si, fi, _world, _tuning, log)
                : PlayerHunts.Refuse(_states, si, fi, refusal);
            for (int i = 0; i < log.Count; i++) _log.Write(log[i]);
            return done;
        }
    }
}
