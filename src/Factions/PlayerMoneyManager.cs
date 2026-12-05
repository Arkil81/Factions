using System.Collections.Generic;
using Factions.Core;
using Factions.Wire;
using Sandbox.Game.World;

namespace Factions
{
    /// <summary>
    /// Server side of the Events tab's Money view (FAC-609): the viewer's faction ledger and their
    /// personal book. Sends on the two books' revisions, as <see cref="PlayerEventsManager"/> sends on
    /// the event ring's, so a quiet faction sends nothing and nothing runs while no one is looking.
    /// </summary>
    internal sealed class PlayerMoneyManager
    {
        private readonly FactionRuntime _runtime;
        private readonly UplinkManager _uplink;
        private readonly HashSet<ulong> _streaming = new HashSet<ulong>();

        /// <summary>Last (faction revision, personal revision, treasury, debt) sent per subscriber.
        /// A subscriber with no entry is owed a snapshot now.</summary>
        private readonly Dictionary<ulong, Sent> _sent = new Dictionary<ulong, Sent>();

        private struct Sent
        {
            public string Tag;
            public int Faction;
            public int Personal;
            public long Treasury;
            public long Debt;
        }

        public PlayerMoneyManager(FactionRuntime runtime, UplinkManager uplink)
        {
            _runtime = runtime;
            _uplink = uplink;
            if (_uplink != null) _uplink.RegisterHandler(WireMessageKind.MoneyRequest, OnMoneyRequest);
        }

        private void OnMoneyRequest(ulong steamId, byte[] data)
        {
            bool stream;
            if (!FactionsWire.TryReadMoneyRequest(data, out stream))
            {
                FactionsPlugin.Log.Warn("Money request from " + steamId + " was unreadable.");
                return;
            }
            _sent.Remove(steamId);
            if (stream) _streaming.Add(steamId);
            else _streaming.Remove(steamId);
            if (UplinkManager.DebugTraffic)
                _uplink.WriteTraffic((stream ? "MONEY_SUBSCRIBE" : "MONEY_UNSUBSCRIBE") + " steam=" + steamId);
        }

        /// <summary>Runs on the scanner cadence.</summary>
        public void Tick()
        {
            if (_streaming.Count == 0) return;
            if (_runtime == null || _runtime.World == null || MySession.Static == null) return;
            WorldModel world = _runtime.World;
            PlayerMoneyBook book = PlayerMoney.Book;

            foreach (LinkedViewer player in LinkedViewers.Collect())
            {
                ulong steamId = player.SteamId;
                if (!_streaming.Contains(steamId)) continue;

                MyFaction seFaction = MySession.Static.Factions.GetPlayerFaction(player.IdentityId);
                FactionState owner = seFaction != null ? _runtime.FindFaction(seFaction.Tag) : null;

                var now = new Sent
                {
                    Tag = owner != null ? owner.Tag : "",
                    Faction = owner != null ? owner.MoneyRevision : 0,
                    Personal = book != null ? book.Revision(player.IdentityId) : 0,
                    Treasury = owner != null ? world.GetTreasury(owner.Tag) : 0,
                    Debt = owner != null ? world.GetDebt(owner.Tag) : 0,
                };
                Sent last;
                if (_sent.TryGetValue(steamId, out last) && last.Tag == now.Tag && last.Faction == now.Faction
                    && last.Personal == now.Personal && last.Treasury == now.Treasury && last.Debt == now.Debt)
                    continue;
                _sent[steamId] = now;

                var header = new WireMoneyHeader { FactionTag = now.Tag, Treasury = now.Treasury, Debt = now.Debt };
                List<WireMoneyEntry> faction = Describe(owner != null ? owner.MoneyLedger : null);
                List<WireMoneyEntry> personal = Describe(book != null ? book.Entries(player.IdentityId) : null);
                _uplink.Send(steamId, FactionsWire.WriteMoneySnapshot(header, faction, personal));
                if (UplinkManager.DebugTraffic)
                    _uplink.WriteTraffic("MONEY_SNAPSHOT steam=" + steamId + " faction=" + faction.Count
                                         + " personal=" + personal.Count);
            }
        }

        /// <summary>Newest first: the view reads from the top, and a truncated message can afford to
        /// lose the oldest.</summary>
        private List<WireMoneyEntry> Describe(IList<MoneyEntry> rows)
        {
            var wire = new List<WireMoneyEntry>(rows == null ? 0 : rows.Count);
            if (rows == null) return wire;
            for (int i = rows.Count - 1; i >= 0; i--)
            {
                MoneyEntry e = rows[i];
                wire.Add(new WireMoneyEntry
                {
                    HourTicks = e.HourUtc.Ticks,
                    Cause = (byte)e.Cause,
                    Amount = e.Amount,
                    Count = e.Count,
                    NodeId = e.NodeId ?? "",
                    NodeName = NodeDisplayName(e.NodeId),
                    OtherTag = e.OtherTag ?? "",
                });
            }
            return wire;
        }

        private string NodeDisplayName(string nodeId)
        {
            if (string.IsNullOrEmpty(nodeId) || _runtime.World == null) return "";
            SpatialNode node;
            if (!_runtime.World.Graph.Nodes.TryGetValue(nodeId, out node) || node == null) return "";
            return node.DisplayName ?? "";
        }

        public void PruneOffline(ICollection<ulong> onlineSteamIds)
        {
            if (_streaming.Count == 0) return;
            List<ulong> stale = null;
            foreach (ulong steamId in _streaming)
            {
                if (onlineSteamIds.Contains(steamId)) continue;
                if (stale == null) stale = new List<ulong>();
                stale.Add(steamId);
            }
            if (stale == null) return;
            foreach (ulong steamId in stale)
            {
                _streaming.Remove(steamId);
                _sent.Remove(steamId);
            }
        }

        public void Close()
        {
            _streaming.Clear();
            _sent.Clear();
        }
    }
}
