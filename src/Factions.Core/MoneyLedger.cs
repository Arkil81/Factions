using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// Why a balance moved. Byte values go on the wire and names are persisted: append only, never
    /// renumber. A cause a reader does not know decodes as <see cref="Unattributed"/>.
    /// </summary>
    public enum MoneyCause : byte
    {
        /// <summary>A treasury write no call site named. Kept as a cause of its own so a gap in the
        /// attribution is visible as a row rather than hidden inside another one.</summary>
        Unattributed = 0,

        Upkeep = 1,
        DebtInterest = 2,
        DebtRepayment = 3,
        BankLevy = 4,
        BankGrant = 5,
        BankLoan = 6,
        /// <summary>The central bank bought a station's surplus stock.</summary>
        BankPurchase = 7,
        /// <summary>The treasury was lifted back to the insolvency floor.</summary>
        InsolvencyFloor = 8,

        /// <summary>A customer bought from a station's store: income to the station's owner, a cost
        /// to the customer.</summary>
        StoreSale = 9,
        /// <summary>A station's store bought from a customer: a cost to the owner, income to the
        /// customer.</summary>
        StorePurchase = 10,
        Salvage = 11,
        Repair = 12,
        Expedite = 13,
        Refuel = 14,
        Rearm = 15,
        ShipSale = 16,
        DesignFee = 17,
        Restoration = 18,

        NodePurchase = 19,
        NodeSale = 20,
        Expansion = 21,
        StationFounded = 22,
        WorkersRecruited = 23,
        CapabilityDeveloped = 24,

        Gift = 25,
        TradeSettlement = 26,
        TradeDispatch = 27,
        /// <summary>Cargo bought from another faction at loading.</summary>
        Procurement = 28,
        MiningFee = 29,
        RaidLoot = 30,

        Reinforce = 31,
        Patrol = 32,
        Guard = 33,
        /// <summary>The cost of launching a raid or conquest.</summary>
        Offensive = 34,
        Fuel = 35,
        Contract = 36,
        Bounty = 37,

        MemberDeposit = 38,
        MemberWithdrawal = 39,
        /// <summary>An operator set the balance directly.</summary>
        Adjustment = 40,
        /// <summary>A charge returned because what it paid for did not happen.</summary>
        Refund = 41,
        /// <summary>The cost of an action an NPC brain enacted.</summary>
        FactionAction = 42,
        /// <summary>Passage bought from a hunting raider: a cost to the carrier's owner, income to the
        /// hunter (FAC-617).</summary>
        Toll = 43,
        /// <summary>A beaten resurgent faction re-equipped as it takes its first node back
        /// (<see cref="Resurgence"/>, FAC-632).</summary>
        Resurgence = 44,
        /// <summary>The holding cost on treasury above the faction's own reserve. The money leaves
        /// circulation (docs/economy-territory.md, Hoarding).</summary>
        HoldingCost = 45,
        /// <summary>A world shock's cash windfall: a one-time credit to a weak faction, sized against
        /// the money supply (<see cref="ShockEngine"/>, docs/world-shocks.md, Grants).</summary>
        ShockGrant = 46,
        /// <summary>Plating or a personal shield fitted or repaired at a station.</summary>
        Gear = 47,
        /// <summary>Fitness training. The money leaves circulation, so a faction cannot train its own
        /// members for free.</summary>
        Training = 48,
    }

    /// <summary>
    /// One bucket of a money ledger: every movement of one cause, at one place, with one
    /// counterparty, inside one UTC hour. Bucketing is what keeps upkeep and store traffic from
    /// evicting a node purchase: a busy hour is a handful of rows, not hundreds.
    /// </summary>
    public struct MoneyEntry
    {
        /// <summary>Start of the UTC hour the movements fell in.</summary>
        public DateTime HourUtc;
        public MoneyCause Cause;
        /// <summary>Signed: positive is money in.</summary>
        public long Amount;
        /// <summary>How many movements were folded into <see cref="Amount"/>.</summary>
        public int Count;
        /// <summary>Where, when the movement had a place. Null otherwise.</summary>
        public string NodeId;
        /// <summary>The other faction, when there was one. Null otherwise.</summary>
        public string OtherTag;
    }

    /// <summary>
    /// The per-faction money ledger: how a treasury movement reaches the faction it belongs to, and
    /// how the ledger stays bounded. Lives in Core so the host and the offline sim keep identical
    /// books, and so the per-player book on the host folds rows by the same rule.
    /// </summary>
    public static class MoneyLedger
    {
        public static DateTime HourOf(DateTime utc)
        {
            return new DateTime(utc.Year, utc.Month, utc.Day, utc.Hour, 0, 0, DateTimeKind.Utc);
        }

        /// <summary>
        /// Folds one movement into <paramref name="ledger"/>, then trims it (see <see cref="Trim"/>).
        /// The list stays in hour order because a new bucket is always
        /// for the current hour, so the search walks back from the end and stops at an older hour.
        /// </summary>
        public static void Add(List<MoneyEntry> ledger, MoneyEntry e, int cap, int hours, DateTime nowUtc)
        {
            if (ledger == null || e.Amount == 0) return;
            e.HourUtc = HourOf(e.HourUtc);
            if (e.Count <= 0) e.Count = 1;

            bool merged = false;
            for (int i = ledger.Count - 1; i >= 0; i--)
            {
                MoneyEntry x = ledger[i];
                if (x.HourUtc < e.HourUtc) break;
                if (x.HourUtc != e.HourUtc || !SameBucket(x, e)) continue;
                x.Amount += e.Amount;
                x.Count += e.Count;
                ledger[i] = x;
                merged = true;
                break;
            }
            if (!merged) Insert(ledger, e);
            Trim(ledger, cap, hours, nowUtc);
        }

        /// <summary>Hour order: only a clock that stepped back lands a row anywhere but the end.</summary>
        private static void Insert(List<MoneyEntry> ledger, MoneyEntry e)
        {
            int at = ledger.Count;
            while (at > 0 && ledger[at - 1].HourUtc > e.HourUtc) at--;
            ledger.Insert(at, e);
        }

        internal static bool SameBucket(MoneyEntry a, MoneyEntry b)
        {
            return a.Cause == b.Cause
                   && string.Equals(a.NodeId ?? "", b.NodeId ?? "", StringComparison.Ordinal)
                   && string.Equals(a.OtherTag ?? "", b.OtherTag ?? "", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Bounds <paramref name="ledger"/>: rows older than <paramref name="hours"/> go first. Then,
        /// while it holds more than <paramref name="cap"/> rows, the oldest closed hour that still
        /// has per-place rows is compacted to one row per cause and direction. Only once every
        /// closed hour is compact do the oldest rows go. Compaction keeps every amount, so totals
        /// over any span of whole hours survive it; only the place and counterparty are lost.
        /// </summary>
        public static void Trim(List<MoneyEntry> ledger, int cap, int hours, DateTime nowUtc)
        {
            if (ledger == null) return;
            if (hours > 0)
            {
                DateTime oldest = HourOf(nowUtc).AddHours(-hours);
                int drop = 0;
                while (drop < ledger.Count && ledger[drop].HourUtc < oldest) drop++;
                if (drop > 0) ledger.RemoveRange(0, drop);
            }
            if (cap < 0 || ledger.Count <= cap) return;

            DateTime current = HourOf(nowUtc);
            int start = 0;
            while (ledger.Count > cap && start < ledger.Count && ledger[start].HourUtc < current)
            {
                int end = start;
                bool detailed = false;
                while (end < ledger.Count && ledger[end].HourUtc == ledger[start].HourUtc)
                {
                    if (ledger[end].NodeId != null || ledger[end].OtherTag != null) detailed = true;
                    end++;
                }
                start = detailed ? start + CompactHour(ledger, start, end) : end;
            }
            if (ledger.Count > cap) ledger.RemoveRange(0, ledger.Count - cap);
        }

        /// <summary>Replaces rows [start, end) — one hour — with one row per cause and sign, in the
        /// order each first appeared. Returns how many rows the hour now has.</summary>
        private static int CompactHour(List<MoneyEntry> ledger, int start, int end)
        {
            var merged = new List<MoneyEntry>();
            for (int i = start; i < end; i++)
            {
                MoneyEntry e = ledger[i];
                int at = -1;
                for (int j = 0; j < merged.Count; j++)
                    if (merged[j].Cause == e.Cause && (merged[j].Amount > 0) == (e.Amount > 0)) { at = j; break; }
                if (at < 0)
                {
                    merged.Add(new MoneyEntry { HourUtc = e.HourUtc, Cause = e.Cause, Amount = e.Amount, Count = e.Count });
                    continue;
                }
                MoneyEntry m = merged[at];
                m.Amount += e.Amount;
                m.Count += e.Count;
                merged[at] = m;
            }
            ledger.RemoveRange(start, end - start);
            ledger.InsertRange(start, merged);
            return merged.Count;
        }

        /// <summary>
        /// Moves everything <see cref="WorldModel.PendingMoney"/> collected into the ledgers of the
        /// factions it belongs to, and clears it. A movement for a faction that is not registered —
        /// UNKN, or one the world has forgotten — is dropped, as an event for one is.
        /// </summary>
        public static int Drain(IList<FactionState> states, WorldModel world, int cap, int hours)
        {
            if (states == null || world == null) return 0;
            IList<PendingMoney> pending = world.PendingMoney;
            if (pending.Count == 0) return 0;

            int filed = 0;
            for (int i = 0; i < pending.Count; i++)
                if (File(states, pending[i], cap, hours, world.UtcNow)) filed++;
            world.ClearPendingMoney();
            return filed;
        }

        public static bool File(IList<FactionState> states, PendingMoney p, int cap, int hours, DateTime nowUtc)
        {
            FactionState state = Find(states, p.Tag);
            if (state == null) return false;
            Add(state.MoneyLedger, p.Entry, cap, hours, nowUtc);
            state.MoneyRevision++;
            return true;
        }

        private static FactionState Find(IList<FactionState> states, string tag)
        {
            if (string.IsNullOrEmpty(tag)) return null;
            for (int i = 0; i < states.Count; i++)
                if (states[i] != null && string.Equals(states[i].Tag, tag, StringComparison.OrdinalIgnoreCase))
                    return states[i];
            return null;
        }
    }

    /// <summary>A movement recorded by <see cref="WorldModel"/> and not yet filed into a ledger.</summary>
    public struct PendingMoney
    {
        public string Tag;
        public MoneyEntry Entry;
    }

    /// <summary>
    /// Each player's personal money book: what the plugin charged or paid their own account, as
    /// opposed to their faction's. Keyed by SE identity id. The host owns the file it is kept in;
    /// this owns the rule, so it can be tested without SE.
    /// </summary>
    public sealed class PlayerMoneyBook
    {
        private readonly Dictionary<long, List<MoneyEntry>> _byIdentity = new Dictionary<long, List<MoneyEntry>>();
        private readonly Dictionary<long, int> _revision = new Dictionary<long, int>();

        public int Cap = 120;
        public int Hours = 72;

        /// <summary>True once anything changed since <see cref="MarkSaved"/>.</summary>
        public bool Dirty { get; private set; }

        public int PlayerCount { get { return _byIdentity.Count; } }

        public void Record(long identityId, DateTime nowUtc, MoneyCause cause, long amount,
                           string nodeId = null, string otherTag = null)
        {
            if (identityId == 0 || amount == 0) return;
            List<MoneyEntry> book;
            if (!_byIdentity.TryGetValue(identityId, out book))
            {
                book = new List<MoneyEntry>();
                _byIdentity[identityId] = book;
            }
            MoneyLedger.Add(book, new MoneyEntry
            {
                HourUtc = nowUtc, Cause = cause, Amount = amount, Count = 1,
                NodeId = string.IsNullOrEmpty(nodeId) ? null : nodeId,
                OtherTag = string.IsNullOrEmpty(otherTag) ? null : otherTag,
            }, Cap, Hours, nowUtc);
            int r;
            _revision.TryGetValue(identityId, out r);
            _revision[identityId] = r + 1;
            Dirty = true;
        }

        /// <summary>Oldest first. Empty for a player the book has never charged.</summary>
        public IList<MoneyEntry> Entries(long identityId)
        {
            List<MoneyEntry> book;
            return _byIdentity.TryGetValue(identityId, out book) ? (IList<MoneyEntry>)book : new MoneyEntry[0];
        }

        /// <summary>Derived, never persisted: tells a subscriber whether anything moved.</summary>
        public int Revision(long identityId)
        {
            int r;
            return _revision.TryGetValue(identityId, out r) ? r : 0;
        }

        public void MarkSaved() { Dirty = false; }

        public PlayerMoneyBookDoc ToDoc(DateTime nowUtc)
        {
            var doc = new PlayerMoneyBookDoc { Players = new List<PlayerMoneyDoc>() };
            foreach (KeyValuePair<long, List<MoneyEntry>> kv in _byIdentity)
            {
                MoneyLedger.Trim(kv.Value, Cap, Hours, nowUtc);
                if (kv.Value.Count == 0) continue;
                doc.Players.Add(new PlayerMoneyDoc { Identity = kv.Key, Rows = MoneyEntryDoc.From(kv.Value) });
            }
            return doc;
        }

        public void Load(PlayerMoneyBookDoc doc, DateTime nowUtc)
        {
            _byIdentity.Clear();
            _revision.Clear();
            if (doc == null || doc.Players == null) return;
            foreach (PlayerMoneyDoc p in doc.Players)
            {
                if (p == null || p.Identity == 0) continue;
                List<MoneyEntry> rows = MoneyEntryDoc.To(p.Rows);
                rows.Sort((a, b) => a.HourUtc.CompareTo(b.HourUtc));
                MoneyLedger.Trim(rows, Cap, Hours, nowUtc);
                if (rows.Count > 0) _byIdentity[p.Identity] = rows;
            }
            Dirty = false;
        }
    }

    /// <summary>Persisted form of one <see cref="MoneyEntry"/>. Short names and omitted defaults:
    /// a faction's brain file carries up to <see cref="FactionTuning.MoneyLedgerCap"/> of these.</summary>
    public sealed class MoneyEntryDoc
    {
        public DateTime H { get; set; }
        /// <summary><see cref="MoneyCause"/> name, so a renumbered enum cannot reinterpret a file.</summary>
        public string C { get; set; }
        public long A { get; set; }
        [Newtonsoft.Json.JsonProperty(DefaultValueHandling = Newtonsoft.Json.DefaultValueHandling.Ignore)]
        public int N { get; set; }
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public string Node { get; set; }
        [Newtonsoft.Json.JsonProperty(NullValueHandling = Newtonsoft.Json.NullValueHandling.Ignore)]
        public string Other { get; set; }

        public static List<MoneyEntryDoc> From(IList<MoneyEntry> rows)
        {
            if (rows == null || rows.Count == 0) return null;
            var docs = new List<MoneyEntryDoc>(rows.Count);
            foreach (MoneyEntry e in rows)
                docs.Add(new MoneyEntryDoc
                {
                    H = e.HourUtc, C = e.Cause.ToString(), A = e.Amount,
                    N = e.Count > 1 ? e.Count : 0, Node = e.NodeId, Other = e.OtherTag,
                });
            return docs;
        }

        public static List<MoneyEntry> To(IList<MoneyEntryDoc> docs)
        {
            var rows = new List<MoneyEntry>(docs == null ? 0 : docs.Count);
            if (docs == null) return rows;
            foreach (MoneyEntryDoc d in docs)
            {
                if (d == null || d.A == 0) continue;
                MoneyCause cause;
                if (!Enum.TryParse(d.C, false, out cause) || !Enum.IsDefined(typeof(MoneyCause), cause))
                    cause = MoneyCause.Unattributed;
                rows.Add(new MoneyEntry
                {
                    HourUtc = DateTime.SpecifyKind(d.H, DateTimeKind.Utc), Cause = cause, Amount = d.A,
                    Count = d.N > 0 ? d.N : 1, NodeId = d.Node, OtherTag = d.Other,
                });
            }
            return rows;
        }
    }

    public sealed class PlayerMoneyBookDoc
    {
        public List<PlayerMoneyDoc> Players { get; set; }
    }

    public sealed class PlayerMoneyDoc
    {
        public long Identity { get; set; }
        public List<MoneyEntryDoc> Rows { get; set; }
    }
}
