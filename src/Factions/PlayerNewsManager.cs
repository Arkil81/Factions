using System;
using System.Collections.Generic;
using Factions.Wire;

namespace Factions
{
    /// <summary>
    /// Server side of the news wire in the K-menu Events tab (docs/news-broadcasts.md, Delivery:
    /// Wire). A linked client subscribes on entering the tab and unsubscribes on leaving it; each
    /// subscriber is sent the whole of the desk's ring whenever its revision differs from the one
    /// that subscriber last got. The payload is written once per revision and the same bytes go to
    /// everyone, faction or not.
    ///
    /// <para>Lives where the runtime does (Standalone or Authority). A client on a Nexus agent is
    /// reached through the uplink relay: the agent forwards its request, and <see cref="UplinkManager.Send"/>
    /// routes the snapshot back through its home server.</para>
    /// </summary>
    internal sealed class PlayerNewsManager
    {
        private readonly FactionRuntime _runtime;
        private readonly UplinkManager _uplink;
        private readonly NewsWireFeed _feed = new NewsWireFeed();

        public PlayerNewsManager(FactionRuntime runtime, UplinkManager uplink)
        {
            _runtime = runtime;
            _uplink = uplink;
            if (_uplink != null)
            {
                _uplink.RegisterHandler(WireMessageKind.NewsRequest, OnNewsRequest);
                _uplink.ClientLinked += OnClientLinked;
            }
        }

        public int SubscriberCount { get { return _feed.SubscriberCount; } }

        /// <summary>True when <paramref name="steamId"/>'s client was granted the news wire and has
        /// said it reads it (<see cref="NewsWireFeed"/>): such a player sees every broadcast in the
        /// Events tab.</summary>
        public bool ShowsNews(ulong steamId)
        {
            if (_uplink == null || (_uplink.GrantedFeatures(steamId) & WireFeatures.News) == 0) return false;
            return _feed.IsReader(steamId);
        }

        private void OnClientLinked(ulong steamId)
        {
            _feed.OnLinked(steamId);
        }

        private void OnNewsRequest(ulong steamId, byte[] data)
        {
            bool stream;
            if (!FactionsWire.TryReadNewsRequest(data, out stream))
            {
                FactionsPlugin.Log.Warn("News request from " + steamId + " was unreadable.");
                return;
            }
            _feed.OnRequest(steamId, stream);
            if (UplinkManager.DebugTraffic)
                _uplink.WriteTraffic((stream ? "NEWS_SUBSCRIBE" : "NEWS_UNSUBSCRIBE") + " steam=" + steamId);
        }

        /// <summary>Runs on the scanner cadence, and does nothing at all while no one has the tab open.</summary>
        public void Tick()
        {
            if (_feed.SubscriberCount == 0 || _uplink == null || _runtime == null) return;

            long revision = NewsWireFeed.RevisionOf(_runtime.News);
            List<ulong> due = _feed.Due(revision);
            if (due.Count == 0) return;

            byte[] payload = _feed.Payload(_runtime.News);
            foreach (ulong steamId in due)
            {
                if ((_uplink.GrantedFeatures(steamId) & WireFeatures.News) == 0) continue;
                if (!_uplink.Send(steamId, payload)) continue;
                _feed.MarkSent(steamId, revision);
                if (UplinkManager.DebugTraffic)
                    _uplink.WriteTraffic("NEWS_SNAPSHOT steam=" + steamId + " items=" + _feed.PayloadItems
                                         + " bytes=" + payload.Length + " revision=" + revision);
            }
        }

        public void PruneOffline(ICollection<ulong> onlineSteamIds)
        {
            _feed.Prune(onlineSteamIds);
        }

        public void Close()
        {
            if (_uplink != null) _uplink.ClientLinked -= OnClientLinked;
            _feed.Clear();
        }
    }
}
