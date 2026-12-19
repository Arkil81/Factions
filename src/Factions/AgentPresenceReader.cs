using System;
using System.Globalization;
using System.IO;
using Factions.Core;
using Sandbox.Game.World;

namespace Factions
{
    /// <summary>
    /// A Nexus agent's answer to "when was this identity last online anywhere on the cluster", for the
    /// offline-raid monitor (FAC-689). A player connected here is online now; anyone else is read from
    /// the authority's <c>players.json</c> in the shared data directory, which the authority rewrites
    /// every 10 s with its own players and every agent's.
    ///
    /// <para>The file is read on demand, at most every <see cref="ReloadEvery"/> and only when its
    /// write time moved, so a shard with no player-on-player damage never reads it. A missing,
    /// unreadable or stale file answers <see cref="PresenceAnswer.Unknown"/> for every remote player,
    /// and the monitor then judges nobody offline: silence, not a false raid.</para>
    /// </summary>
    internal sealed class AgentPresenceReader
    {
        private static readonly TimeSpan ReloadEvery = TimeSpan.FromSeconds(5);
        /// <summary>Four of the authority's 10 s writes missed.</summary>
        internal static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(45);

        private readonly string _path;
        private SharedPlayerIndex _index;
        private DateTime _fileWriteUtc;
        private DateTime _nextCheckUtc;
        /// <summary>Why remote presence cannot be read now; null when it can.</summary>
        private string _unreadable = "unread";
        private bool _stateLogged;

        public AgentPresenceReader(string dataDir)
        {
            _path = Path.Combine(dataDir, "players.json");
        }

        public PresenceAnswer LastSeen(long identityId, DateTime nowUtc, out DateTime lastSeenUtc)
        {
            lastSeenUtc = default(DateTime);
            if (identityId == 0 || MySession.Static == null || MySession.Static.Players == null) return PresenceAnswer.Unknown;
            MyPlayer here = MySession.Static.Players.TryGetPlayer(identityId);
            if (here != null && !here.IsBot) { lastSeenUtc = nowUtc; return PresenceAnswer.Seen; }

            Refresh(nowUtc);
            SharedPlayerIndex index = _index;
            if (index == null) return PresenceAnswer.Unknown;
            MyPlayer.PlayerId playerId;
            ulong steam = MySession.Static.Players.TryGetPlayerId(identityId, out playerId) ? playerId.SteamId : 0UL;
            return index.LastSeen(steam, nowUtc, MaxAge, out lastSeenUtc);
        }

        /// <summary><c>path= state= age_s= known= online=</c> now, for the boot line.</summary>
        public string Describe(DateTime nowUtc)
        {
            Refresh(nowUtc);
            _stateLogged = true;
            return State(nowUtc);
        }

        private string State(DateTime nowUtc)
        {
            string s = "path=" + _path + " state=" + (_unreadable ?? "fresh");
            if (_index == null) return s;
            return s + " age_s=" + (nowUtc - _index.AtUtc).TotalSeconds.ToString("0", CultureInfo.InvariantCulture)
                   + " known=" + _index.KnownCount + " online=" + _index.OnlineCount;
        }

        private void Refresh(DateTime nowUtc)
        {
            if (nowUtc < _nextCheckUtc) return;
            _nextCheckUtc = nowUtc + ReloadEvery;
            string reason = null;
            try
            {
                if (!File.Exists(_path)) { _index = null; reason = "missing"; }
                else
                {
                    DateTime written = File.GetLastWriteTimeUtc(_path);
                    if (_index == null || written != _fileWriteUtc)
                    {
                        SharedPlayerIndex parsed;
                        if (SharedPlayerIndex.TryParse(ReadShared(_path), out parsed))
                        {
                            _index = parsed;
                            _fileWriteUtc = written;
                        }
                        else { _index = null; reason = "unreadable"; }
                    }
                }
            }
            // The authority replaces the file while it writes: keep the copy already read and retry.
            catch (IOException) { if (_index == null) reason = "unreadable"; }
            catch (UnauthorizedAccessException) { _index = null; reason = "unreadable"; }
            if (reason == null && _index != null && !_index.IsFresh(nowUtc, MaxAge)) reason = "stale";
            Report(reason, nowUtc);
        }

        private void Report(string reason, DateTime nowUtc)
        {
            bool changed = !string.Equals(reason, _unreadable, StringComparison.Ordinal);
            _unreadable = reason;
            if (!changed || !_stateLogged) return;
            if (reason != null) FactionsPlugin.Log.Warn("OFFLINE_RAID_PRESENCE_UNREADABLE " + State(nowUtc));
            else FactionsPlugin.Log.Info("OFFLINE_RAID_PRESENCE_READABLE " + State(nowUtc));
        }

        private static string ReadShared(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var reader = new StreamReader(stream))
                return reader.ReadToEnd();
        }
    }
}
