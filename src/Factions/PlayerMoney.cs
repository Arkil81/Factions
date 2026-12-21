using System;
using System.IO;
using Factions.Core;
using Newtonsoft.Json;

namespace Factions
{
    /// <summary>
    /// The host's personal money book (FAC-609): what this server charged or paid each player's own
    /// account. A static facade because the patches that see those movements are static and run
    /// inside SE's own store and banking code; <see cref="Record"/> is a no-op until a session opens
    /// a book, so a call from a path that runs before load costs nothing.
    ///
    /// <para>Kept in this instance's own directory, never the shared data directory: two servers
    /// writing one file would clobber each other. On a Nexus cluster the authority keeps the book
    /// for every shard and serves the Money tab to every shard's players; an agent opens none, and
    /// what it records goes to the authority through <see cref="Remote"/>. A charge an agent relays as
    /// a store event the authority books with its own entry (a trade, a service, a shelf hull) is
    /// therefore not recorded on the agent: it would be booked twice.
    /// Game thread only, like the banking calls it sits beside.</para>
    /// </summary>
    internal static class PlayerMoney
    {
        private const string FileName = "player_money.json";
        private const double SaveSeconds = 60;

        private static PlayerMoneyBook _book;
        private static string _path;
        private static DateTime _nextSaveUtc;
        private static OffThreadFileIo _io;

        /// <summary>Set by the file I/O thread when a save failed: the book is written again at the next
        /// interval even if nothing changed since.</summary>
        private static volatile bool _saveFailed;

        internal static PlayerMoneyBook Book { get { return _book; } }

        /// <summary>A Nexus agent's route to the authority's book (identity, cause, amount, node, other
        /// tag), used when no book is open here. Set by the plugin on an agent, null elsewhere.</summary>
        internal static Action<long, MoneyCause, long, string, string> Remote;

        public static void Open(string instanceDir, OffThreadFileIo io)
        {
            _io = io;
            _saveFailed = false;
            var book = new PlayerMoneyBook();
            _path = Path.Combine(instanceDir, FileName);
            try
            {
                if (File.Exists(_path))
                    book.Load(JsonConvert.DeserializeObject<PlayerMoneyBookDoc>(File.ReadAllText(_path)), DateTime.UtcNow);
            }
            catch (Exception ex)
            {
                FactionsPlugin.Log.Warn(ex, FileName + " could not be read; personal money books start empty.");
            }
            _book = book;
            _nextSaveUtc = DateTime.UtcNow.AddSeconds(SaveSeconds);
        }

        public static void Record(long identityId, MoneyCause cause, long amount, string nodeId = null, string otherTag = null)
        {
            PlayerMoneyBook book = _book;
            try
            {
                if (book != null) book.Record(identityId, DateTime.UtcNow, cause, amount, nodeId, otherTag);
                else if (Remote != null && identityId != 0 && amount != 0) Remote(identityId, cause, amount, nodeId, otherTag);
            }
            catch (Exception ex)
            {
                FactionsPlugin.Log.Warn(ex, "A personal money entry was not recorded.");
            }
        }

        /// <summary>Writes the book when it has changed and the save interval has passed.</summary>
        public static void Tick(DateTime nowUtc)
        {
            if (_book == null || (!_book.Dirty && !_saveFailed) || nowUtc < _nextSaveUtc) return;
            _nextSaveUtc = nowUtc.AddSeconds(SaveSeconds);
            Save(nowUtc);
        }

        public static void Close()
        {
            if (_book != null && _book.Dirty) Save(DateTime.UtcNow);
            _book = null;
            _path = null;
            _io = null;
        }

        /// <summary>Serialises the book here and hands the write to <see cref="OffThreadFileIo"/>, so a
        /// stalled disk costs this save its timing, not the frame (FAC-716). The caller flushes that
        /// writer before the session ends.</summary>
        private static void Save(DateTime nowUtc)
        {
            if (_book == null || string.IsNullOrEmpty(_path) || _io == null) return;
            try
            {
                string json = JsonConvert.SerializeObject(_book.ToDoc(nowUtc), Formatting.None);
                _book.MarkSaved();
                _saveFailed = false;
                _io.ReplaceAtomically(_path, json, ok => { if (!ok) _saveFailed = true; });
            }
            catch (Exception ex)
            {
                FactionsPlugin.Log.Warn(ex, FileName + " could not be serialised.");
            }
        }
    }
}
