using System;
using System.Collections.Generic;
using Factions.Core;
using Sandbox.Game.Entities;     // MyIDModule
using Sandbox.Game.Multiplayer;  // MyFactionCollection
using Sandbox.Game.World;        // MySession, MyFaction
using VRage.Game;                // MyRelationsBetweenFactions
using VRage.Game.Entity;         // MyRelationsBetweenPlayers, MyEntity
using Sandbox.Game;               // MyVisualScriptLogicProvider

namespace Factions
{
    /// <summary>The host half of raids on player sites (docs/player-base-raids.md §3–§4): SE's relation
    /// and safe-zone answers onto the contacts Core clusters, the player positions the owner-near gate
    /// reads, and the reputation a SPRT or FCTM raid declares. Game thread only.</summary>
    public sealed partial class FactionRuntime
    {
        /// <summary>Where every player stands, for <see cref="WorldModel.PlayersPresent"/>. Set by the
        /// plugin; null leaves nobody present, which keeps every site raid at home.</summary>
        internal Func<List<PlayerPresence>> PlayerPresenceSupplier;

        /// <summary>Rebuilt with the player contacts, once per knowledge sweep.</summary>
        private void RefreshPlayerPresence()
        {
            _world.PlayersPresent.Clear();
            if (PlayerPresenceSupplier == null) return;
            try
            {
                List<PlayerPresence> supplied = PlayerPresenceSupplier();
                if (supplied != null) _world.PlayersPresent.AddRange(supplied);
            }
            catch (Exception ex)
            {
                // Empty reads as nobody present: no site raid leaves, and those flying turn home.
                FactionsPlugin.Log.Warn("Player presence supplier failed: " + ex.Message);
            }
        }

        /// <summary>Marks each contact <paramref name="st"/> senses as hostile or not, by the relation
        /// its hulls fire on: SE's own, from the faction founder (who owns every hull it spawns) to the
        /// grid's owner for a base, and to the ship's pilot for a ship (<see cref="PlayerContact.Pilot"/>,
        /// a player hunt's guardrail 4). A ship's reading only matters with <c>fleet-hunts</c> on.</summary>
        private static void MarkSiteHostility(FactionState st)
        {
            MySession session = MySession.Static;
            if (session == null || session.Factions == null || st.SensedPlayers.Count == 0) return;
            long founder = FounderOf(st);
            bool ships = FeatureSwitch.IsOn(FeatureSwitch.FleetHunts);
            for (int i = 0; i < st.SensedPlayers.Count; i++)
            {
                PlayerContact c = st.SensedPlayers[i];
                if (!c.IsStatic && !ships) continue;
                c.Hostile = IsEnemies(founder, c.IsStatic ? c.IdentityId : c.Pilot);
                st.SensedPlayers[i] = c;
            }
        }

        /// <summary>The founder of <paramref name="st"/>'s SE faction, who owns every hull it spawns; 0
        /// when SE has no such faction.</summary>
        private static long FounderOf(FactionState st)
        {
            MySession session = MySession.Static;
            if (st == null || session == null || session.Factions == null) return 0;
            var faction = session.Factions.TryGetFactionById(st.FactionId);
            return faction != null ? faction.FounderId : 0;
        }

        /// <summary>Whether SE rates <paramref name="identityId"/> Enemies of the hulls
        /// <paramref name="founder"/> owns: the relation their turrets fire on.</summary>
        private static bool IsEnemies(long founder, long identityId)
        {
            return founder != 0 && identityId != 0
                   && MyIDModule.GetRelationPlayerPlayer(founder, identityId) == MyRelationsBetweenPlayers.Enemies;
        }

        /// <summary>Applies the queued <see cref="WarDeclaration"/>s: every identity the owner key names
        /// (the identity, or each member of the SE faction) is set to SE's hostile midpoint with the
        /// raiding faction, unless already at or below it. Written through
        /// <see cref="SePersonalReputationField"/>, the path that replicates to clients. A registered
        /// player faction never arrives here: Core declares on its standing instead.</summary>
        private void ApplyWarDeclarations()
        {
            if (_world.PendingWarDeclarations.Count == 0) return;
            var pending = new List<WarDeclaration>(_world.PendingWarDeclarations);
            _world.PendingWarDeclarations.Clear();
            MySession session = MySession.Static;
            if (session == null || session.Factions == null) return;
            MyFactionCollection factions = session.Factions;
            int hostile = factions.ClampReputation(factions.TranslateRelationToReputation(MyRelationsBetweenFactions.Enemies));
            var field = new SePersonalReputationField();
            foreach (WarDeclaration d in pending)
            {
                FactionState st = FindState(d.FactionTag);
                if (st == null) continue;
                var npc = factions.TryGetFactionById(st.FactionId);
                if (npc == null) continue;
                List<long> identities = OwnerIdentities(factions, d.OwnerKey);
                int changed = 0, failed = 0;
                foreach (long identity in identities)
                {
                    int now;
                    if (field.TryRead(identity, npc.Tag, out now) && now <= hostile) continue;
                    if (field.Write(identity, npc.Tag, hostile)) changed++;
                    else failed++;
                }
                _log.Write("RAID_WAR_DECLARED " + d.FactionTag + " owner=" + d.OwnerKey + " identities=" + identities.Count
                           + " changed=" + changed + " failed=" + failed + " reputation=" + hostile);
            }
        }

        /// <summary>Every SE identity an owner key names: the identity itself, or each member of the
        /// SE faction.</summary>
        private static List<long> OwnerIdentities(MyFactionCollection factions, string ownerKey)
        {
            var identities = new List<long>();
            long id;
            if (factions == null || ownerKey == null || ownerKey.Length < 2
                || !long.TryParse(ownerKey.Substring(1), out id) || id == 0) return identities;
            if (ownerKey[0] == 'i') identities.Add(id);
            else if (ownerKey[0] == 'f')
            {
                var owner = factions.TryGetFactionById(id);
                if (owner != null) foreach (long member in owner.Members.Keys) identities.Add(member);
            }
            return identities;
        }

        private const int RaidNoticeShowMs = 10000;

        /// <summary>Tells each site raid's owners what is coming, or that it turned back
        /// (docs/player-base-raids.md slice 5): chat and the HUD for an owner on this server, the
        /// <c>NexusNotice</c> relay for one on an agent. An offline owner is told nothing.</summary>
        private void DeliverSiteRaidNotices()
        {
            if (_world.PendingSiteRaidNotices.Count == 0) return;
            var pending = new List<SiteRaidNotice>(_world.PendingSiteRaidNotices);
            _world.PendingSiteRaidNotices.Clear();
            MySession session = MySession.Static;
            if (session == null || session.Factions == null || session.Players == null) return;
            IList<RemotePlayer> remote = null;
            if (_remoteSiegePlayers != null)
            {
                try { remote = _remoteSiegePlayers(); }
                catch (Exception ex) { FactionsPlugin.Log.Warn("Remote players for raid notices: " + ex.Message); }
            }
            DateTime now = _world.UtcNow;
            foreach (SiteRaidNotice n in pending)
            {
                string text = SiteRaids.NoticeText(n, BaseName(n.GridEntityId), now);
                string font = n.Kind == SiteRaidNoticeKind.BrokeOff ? "White" : "Red";
                int local = 0, relayed = 0;
                foreach (long identity in OwnerIdentities(session.Factions, n.OwnerKey))
                {
                    if (session.Players.TryGetPlayer(identity) != null)
                    {
                        try
                        {
                            MyVisualScriptLogicProvider.ShowNotification(text, RaidNoticeShowMs, font, identity);
                            MyVisualScriptLogicProvider.SendChatMessage(text, FleetWhisperAuthor, identity, font);
                            local++;
                        }
                        catch (Exception ex) { FactionsPlugin.Log.Warn(ex, "Raid notice to " + identity + " failed."); }
                    }
                    else if (_remoteSiegeNotice != null && IsReportedRemote(remote, identity))
                    {
                        _remoteSiegeNotice(identity, text, font, RaidNoticeShowMs, true);
                        relayed++;
                    }
                }
                _log.Write("RAID_NOTICE " + n.FactionTag + " target=" + SiteRaids.TargetPrefix + n.SiteId
                           + " kind=" + (n.Kind == SiteRaidNoticeKind.Launched ? "launched" : n.Kind == SiteRaidNoticeKind.Mustering ? "mustering" : "broke_off")
                           + " owner=" + n.OwnerKey + " told=" + (local + relayed) + " relayed=" + relayed);
            }
        }

        /// <summary>Tells a player station's owners about a raid on its shield (FAC-563): chat and the
        /// HUD for a member on this server, the <c>NexusNotice</c> relay for one on an agent. Only a
        /// player faction is told; Core queues for any owner with a station.</summary>
        private void DeliverShieldNotices()
        {
            if (_world.PendingShieldNotices.Count == 0) return;
            var pending = new List<ShieldNotice>(_world.PendingShieldNotices);
            _world.PendingShieldNotices.Clear();
            MySession session = MySession.Static;
            if (session == null || session.Factions == null || session.Players == null) return;
            IList<RemotePlayer> remote = null;
            if (_remoteSiegePlayers != null)
            {
                try { remote = _remoteSiegePlayers(); }
                catch (Exception ex) { FactionsPlugin.Log.Warn("Remote players for shield notices: " + ex.Message); }
            }
            foreach (ShieldNotice n in pending)
            {
                FactionState owner = FindState(n.OwnerTag);
                if (owner == null || !owner.IsPlayerFaction) continue;
                var faction = session.Factions.TryGetFactionByTag(n.OwnerTag);
                if (faction == null) continue;
                string text = StationShield.NoticeText(n);
                string font = n.Kind == ShieldNoticeKind.Ended ? "White" : "Red";
                int local = 0, relayed = 0;
                foreach (long identity in faction.Members.Keys)
                {
                    if (session.Players.TryGetPlayer(identity) != null)
                    {
                        try
                        {
                            MyVisualScriptLogicProvider.ShowNotification(text, RaidNoticeShowMs, font, identity);
                            MyVisualScriptLogicProvider.SendChatMessage(text, FleetWhisperAuthor, identity, font);
                            local++;
                        }
                        catch (Exception ex) { FactionsPlugin.Log.Warn(ex, "Shield notice to " + identity + " failed."); }
                    }
                    else if (_remoteSiegeNotice != null && IsReportedRemote(remote, identity))
                    {
                        _remoteSiegeNotice(identity, text, font, RaidNoticeShowMs, true);
                        relayed++;
                    }
                }
                _log.Write("SHIELD_NOTICE " + n.OwnerTag + " node=" + n.NodeId + " raid=" + n.AttackerTag
                           + " kind=" + (n.Kind == ShieldNoticeKind.Engaged ? "engaged" : n.Kind == ShieldNoticeKind.Broken ? "broken" : "ended")
                           + " told=" + (local + relayed) + " relayed=" + relayed);
            }
        }

        private static bool IsReportedRemote(IList<RemotePlayer> remote, long identity)
        {
            if (remote == null) return false;
            for (int i = 0; i < remote.Count; i++)
                if (remote[i].IdentityId == identity) return true;
            return false;
        }

        /// <summary>The name of the grid a notice calls the base, when it stands on this server.</summary>
        private static string BaseName(long gridEntityId)
        {
            if (gridEntityId == 0) return null;
            MyEntity e;
            if (!MyEntities.TryGetEntityById(gridEntityId, out e)) return null;
            var grid = e as MyCubeGrid;
            return grid != null && !string.IsNullOrWhiteSpace(grid.DisplayName) ? grid.DisplayName : null;
        }
    }
}
