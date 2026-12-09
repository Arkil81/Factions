using System;
using System.Collections.Generic;
using System.IO;
using Factions.Core;
using Sandbox.Game;
using Sandbox.Game.World;

namespace Factions
{
    /// <summary>
    /// Major broadcasts to global chat, for players without the client plugin
    /// (docs/news-broadcasts.md, Delivery: Chat). One line per major broadcast, author
    /// <see cref="NewsChat.Author"/>, while <see cref="NewsChatBucket"/> holds a token
    /// (<see cref="FactionTuning.NewsChatPerHourMax"/>). Sent to each online player separately, so a
    /// player who turned it off (<c>!factions news off</c>, <see cref="NewsChatOptOut"/>) and a player
    /// whose client shows the broadcast in its Events tab are left out.
    ///
    /// <para>On an authority, a player on a Nexus agent gets the same line as a notice frame that the
    /// agent shows (<c>AgentSiege</c>), so the player surface is the same on every shard. Lives only
    /// where the runtime does: never on an agent. Game thread only.</para>
    /// </summary>
    internal sealed class NewsChatManager
    {
        private const string Font = "White";

        private readonly Func<string> _dataDir;
        private readonly Func<FactionTuning> _tuning;
        private readonly UplinkManager _uplink;
        private readonly Action<string> _log;
        private readonly NewsChatBucket _bucket = new NewsChatBucket();
        private NewsChatOptOut _optOut;

        /// <summary>Authority: the players on agents. Null on a standalone server.</summary>
        public Func<IList<RemotePlayer>> RemotePlayers { get; set; }

        /// <summary>Authority: queues one chat line for a player on an agent, by Steam id, with its
        /// author. False when no reporting agent holds them.</summary>
        public Func<ulong, string, string, bool> RemoteChat { get; set; }

        public NewsChatManager(Func<string> dataDir, Func<FactionTuning> tuning, UplinkManager uplink, Action<string> log)
        {
            _dataDir = dataDir;
            _tuning = tuning;
            _uplink = uplink;
            _log = log;
        }

        /// <summary>Whether a player's client reads the news wire, by Steam id
        /// (<see cref="PlayerNewsManager.ShowsNews"/>). Null: no client does.</summary>
        public Func<ulong, bool> ShowsNews { get; set; }

        /// <summary>
        /// Whether this player's client holds the News feature, and so shows every broadcast in its
        /// Events tab: such a player is not sent the chat line too. Needs both the granted
        /// <see cref="Factions.Wire.WireFeatures.News"/> and the client's own word that it reads the
        /// wire, because a client built before the wire is granted the bit too. On an authority this
        /// answers for a player on an agent as well: the relayed client is a row in the same uplink.
        /// </summary>
        internal bool ClientHoldsNewsFeature(ulong steamId)
        {
            if (_uplink == null || (_uplink.GrantedFeatures(steamId) & Factions.Wire.WireFeatures.News) == 0) return false;
            Func<ulong, bool> shows = ShowsNews;
            return shows != null && shows(steamId);
        }

        /// <summary>Sends <paramref name="item"/> to chat when it is major and the chat bucket has a
        /// token. Writes one <c>NEWS_CHAT</c> DecisionLog line per major broadcast.</summary>
        public void Deliver(NewsItem item)
        {
            if (!NewsChat.IsChatItem(item)) return;
            FactionTuning t = _tuning();
            if (!_bucket.TryTake(DateTime.UtcNow, t))
            {
                Log("NEWS_CHAT id=" + item.Id + " sent=0 reason=cap");
                return;
            }

            string text = NewsChat.Text(item);
            NewsChatOptOut optOut = OptOut();
            var seen = new HashSet<ulong>();
            int local = 0, remote = 0, off = 0, client = 0;

            if (MySession.Static != null && MySession.Static.Players != null)
            {
                foreach (MyPlayer p in MySession.Static.Players.GetOnlinePlayers())
                {
                    if (p == null || p.IsBot || p.Identity == null) continue;
                    ulong steam = p.Id.SteamId;
                    if (steam == 0UL || !seen.Add(steam)) continue;
                    if (optOut.IsOff(steam)) { off++; continue; }
                    if (ClientHoldsNewsFeature(steam)) { client++; continue; }
                    MyVisualScriptLogicProvider.SendChatMessage(text, NewsChat.Author, p.Identity.IdentityId, Font);
                    local++;
                }
            }

            Func<IList<RemotePlayer>> remotes = RemotePlayers;
            Func<ulong, string, string, bool> queue = RemoteChat;
            if (remotes != null && queue != null)
            {
                IList<RemotePlayer> list = remotes();
                for (int i = 0; list != null && i < list.Count; i++)
                {
                    ulong steam = list[i].SteamId;
                    if (steam == 0UL || !seen.Add(steam)) continue;
                    if (optOut.IsOff(steam)) { off++; continue; }
                    if (ClientHoldsNewsFeature(steam)) { client++; continue; }
                    if (queue(steam, text, NewsChat.Author)) remote++;
                }
            }

            Log("NEWS_CHAT id=" + item.Id + " sent=" + (local + remote) + " local=" + local + " remote=" + remote
                + " off=" + off + " client=" + client);
        }

        /// <summary>Whether <paramref name="steamId"/> turned the news chat line off.</summary>
        internal bool IsOff(ulong steamId) { return OptOut().IsOff(steamId); }

        /// <summary>Turns the line off or on for <paramref name="steamId"/> and saves the choice. False
        /// when it could not be saved; the choice then holds only until the restart.</summary>
        internal bool SetOff(ulong steamId, bool off)
        {
            NewsChatOptOut set = OptOut();
            if (!set.Set(steamId, off)) return true;
            try
            {
                File.WriteAllText(OptOutPath, set.ToJson());
                FactionsPlugin.Log.Info("News chat " + (off ? "off" : "on") + " for " + steamId + ".");
                return true;
            }
            catch (Exception ex)
            {
                FactionsPlugin.Log.Warn(ex, NewsChatOptOut.FileName + " could not be written.");
                return false;
            }
        }

        /// <summary>For the bridge verb: the chat bucket and how many players turned the line off.</summary>
        internal string Describe()
        {
            FactionTuning t = _tuning();
            _bucket.Refill(DateTime.UtcNow, t);
            return "chat: bucket=" + _bucket.Level.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)
                   + "/" + NewsChatBucket.Capacity(t).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)
                   + " refill=" + (t != null ? t.NewsChatPerHourMax : 0.0).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)
                   + "/h off=" + OptOut().Count;
        }

        private string OptOutPath { get { return Path.Combine(_dataDir(), NewsChatOptOut.FileName); } }

        private NewsChatOptOut OptOut()
        {
            if (_optOut != null) return _optOut;
            try
            {
                string path = OptOutPath;
                _optOut = File.Exists(path) ? NewsChatOptOut.FromJson(File.ReadAllText(path)) : new NewsChatOptOut();
            }
            catch (Exception ex)
            {
                FactionsPlugin.Log.Warn(ex, NewsChatOptOut.FileName + " could not be read; news chat is on for everyone.");
                _optOut = new NewsChatOptOut();
            }
            return _optOut;
        }

        private void Log(string line)
        {
            Action<string> log = _log;
            if (log != null) log(line);
        }
    }
}
