using System;
using System.Collections.Generic;
using Factions.Core;
using Factions.Wire;
using Sandbox.Game.World;
using VRage.Game;

namespace Factions
{
    /// <summary>
    /// Tells each linked client who its player is to the server (FAC-575 part 1): in no faction, in
    /// an unregistered one, in an NPC faction, a member, or a leader who may command it
    /// (<see cref="WireViewerRole"/>). The client disables leader-only controls with the reason and
    /// explains a missing feature, instead of the player learning both by clicking.
    ///
    /// <para>Sent on link and whenever the answer changes; nothing is sent while it holds. Read from SE
    /// on the scanner cadence, because promotion, demotion, joining and leaving all happen while a
    /// player is online and SE raises nothing this plugin listens for. The read is one faction lookup
    /// per linked player, which is what <see cref="PlayerAuthority"/> already pays per command.</para>
    ///
    /// <para>Runs where the faction roster is, the authority or a standalone server. A client on a
    /// Nexus agent is reached through <see cref="LinkedViewers"/> and the relay like every other
    /// stream. No feature bit: every client on this protocol understands the message.</para>
    ///
    /// <para>Behind <c>factions debug uplink</c>, one <c>VIEWER_STANDING</c> line per send.</para>
    /// </summary>
    internal sealed class PlayerStandingManager
    {
        private readonly FactionRuntime _runtime;
        private readonly UplinkManager _uplink;
        private readonly Dictionary<ulong, WireViewerStanding> _sent = new Dictionary<ulong, WireViewerStanding>();

        public PlayerStandingManager(FactionRuntime runtime, UplinkManager uplink)
        {
            _runtime = runtime;
            _uplink = uplink;
            if (_uplink != null) _uplink.ClientLinked += OnClientLinked;
        }

        public void Close()
        {
            if (_uplink != null) _uplink.ClientLinked -= OnClientLinked;
            _sent.Clear();
        }

        /// <summary>A fresh link, including a re-link after a sector move, is owed the standing again.</summary>
        private void OnClientLinked(ulong steamId)
        {
            _sent.Remove(steamId);
        }

        public void PruneOffline(ICollection<ulong> online)
        {
            if (_sent.Count == 0) return;
            List<ulong> gone = null;
            foreach (ulong steamId in _sent.Keys)
                if (!online.Contains(steamId)) (gone ?? (gone = new List<ulong>())).Add(steamId);
            if (gone != null) foreach (ulong steamId in gone) _sent.Remove(steamId);
        }

        public void Tick()
        {
            if (_uplink == null || MySession.Static == null || MySession.Static.Factions == null) return;
            foreach (LinkedViewer viewer in LinkedViewers.Collect())
            {
                if (!_uplink.IsLinked(viewer.SteamId)) continue;
                WireViewerStanding now = StandingOf(viewer.IdentityId);
                WireViewerStanding before;
                if (_sent.TryGetValue(viewer.SteamId, out before) && before.Equals(now)) continue;
                if (!_uplink.Send(viewer.SteamId, FactionsWire.WriteViewerStanding(now))) continue;
                _sent[viewer.SteamId] = now;
                if (UplinkManager.DebugTraffic)
                    _uplink.WriteTraffic("VIEWER_STANDING steam=" + viewer.SteamId + " role=" + now.Role
                                         + " faction=" + (string.IsNullOrEmpty(now.FactionTag) ? "-" : now.FactionTag)
                                         + " leads=" + now.Leads);
            }
        }

        /// <summary>The role <paramref name="identityId"/> holds now, by the same reads the command
        /// paths refuse on: <see cref="PlayerDiplomacyAccess.CallerFaction"/>'s registered player
        /// faction and <see cref="PlayerAuthority.MayCommand"/>.</summary>
        private WireViewerStanding StandingOf(long identityId)
        {
            MyFaction se = identityId != 0L ? MySession.Static.Factions.GetPlayerFaction(identityId) : null;
            if (se == null) return new WireViewerStanding { Role = WireViewerRole.NoFaction, FactionTag = "" };
            FactionState registered = _runtime != null ? _runtime.FindFaction(se.Tag) : null;
            bool mayCommand = PlayerAuthority.MayCommand(identityId, se.Tag);
            WireViewerRole role = ViewerText.Role(
                se.Tag,
                registered != null,
                registered != null && registered.IsPlayerFaction,
                se.FactionType == MyFactionTypes.PlayerMade,
                mayCommand);
            return new WireViewerStanding { Role = role, FactionTag = se.Tag ?? "", Leads = mayCommand };
        }
    }
}
