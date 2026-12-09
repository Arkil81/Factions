using System;
using System.Collections.Generic;
using System.Globalization;
using Newtonsoft.Json;

namespace Factions.Core
{
    /// <summary>
    /// The global-chat delivery rules for a broadcast (docs/news-broadcasts.md, Delivery: Chat). Only a
    /// major broadcast goes to chat, under the author <see cref="Author"/>, and only while
    /// <see cref="NewsChatBucket"/> holds a token. The host decides who receives it: every online
    /// player except those who turned it off (<see cref="NewsChatOptOut"/>) and those whose client
    /// already shows the broadcast in its Events tab.
    /// </summary>
    public static class NewsChat
    {
        /// <summary>The chat line's author.</summary>
        public const string Author = "News";

        /// <summary>Whether <paramref name="item"/> is a chat broadcast at all: major, with text.</summary>
        public static bool IsChatItem(NewsItem item)
        {
            return item != null && item.Major && !string.IsNullOrEmpty(item.Headline);
        }

        /// <summary>The chat line: the headline, prefixed with the outlet's name when a faction speaks
        /// rather than the wire.</summary>
        public static string Text(NewsItem item)
        {
            if (item == null || string.IsNullOrEmpty(item.Headline)) return null;
            return string.IsNullOrEmpty(item.SourceName) ? item.Headline : item.SourceName + ": " + item.Headline;
        }
    }

    /// <summary>
    /// The chat line's own token bucket: refills <see cref="FactionTuning.NewsChatPerHourMax"/> an hour,
    /// holds at most that many (at least one), and starts full. A rate of zero or less sends nothing.
    /// Not persisted: after a restart it starts full, and the desk's own persisted budget still bounds
    /// what is published to send.
    /// </summary>
    public sealed class NewsChatBucket
    {
        public double Level;
        public DateTime RefillUtc;

        public static double Capacity(FactionTuning t)
        {
            if (t == null || t.NewsChatPerHourMax <= 0) return 0.0;
            return Math.Max(1.0, t.NewsChatPerHourMax);
        }

        /// <summary>Adds what accrued since the last refill. The first call fills the bucket; a clock
        /// that went backwards adds nothing and re-anchors.</summary>
        public void Refill(DateTime now, FactionTuning t)
        {
            double cap = Capacity(t);
            if (RefillUtc == DateTime.MinValue) { Level = cap; RefillUtc = now; return; }
            if (now < RefillUtc) { RefillUtc = now; return; }
            double hours = (now - RefillUtc).TotalHours;
            Level = Math.Min(cap, Level + hours * Math.Max(0.0, t != null ? t.NewsChatPerHourMax : 0.0));
            RefillUtc = now;
        }

        /// <summary>Refills, then takes one token if there is one.</summary>
        public bool TryTake(DateTime now, FactionTuning t)
        {
            Refill(now, t);
            if (Level < 1.0 - 1e-9) return false;
            Level -= 1.0;
            return true;
        }
    }

    /// <summary>
    /// The players who turned the news chat line off with <c>!factions news off</c>, by Steam id, which
    /// every shard of a cluster shares. Holds only those who turned it off.
    ///
    /// <para>Persisted as <see cref="FileName"/> in the shared data directory on the server that
    /// simulates: a player on a Nexus agent types the command there, the agent forwards it to the
    /// authority, and the authority is the one that sends the line.</para>
    /// </summary>
    public sealed class NewsChatOptOut
    {
        public const string FileName = "news_chat_off.json";

        private readonly HashSet<ulong> _off = new HashSet<ulong>();

        public int Count { get { return _off.Count; } }

        public bool IsOff(ulong steam) { return steam != 0UL && _off.Contains(steam); }

        /// <summary>True when this changed what is stored.</summary>
        public bool Set(ulong steam, bool off)
        {
            if (steam == 0UL) return false;
            return off ? _off.Add(steam) : _off.Remove(steam);
        }

        private sealed class Doc
        {
            public List<string> Off { get; set; }
        }

        public string ToJson()
        {
            var ids = new List<ulong>(_off);
            ids.Sort();
            var doc = new Doc { Off = new List<string>(ids.Count) };
            foreach (ulong id in ids) doc.Off.Add(id.ToString(CultureInfo.InvariantCulture));
            return JsonConvert.SerializeObject(doc, Formatting.Indented);
        }

        /// <summary>Reads what <see cref="ToJson"/> wrote. Empty, null or a document without the list
        /// reads as nobody opted out; a malformed document throws, for the host to report.</summary>
        public static NewsChatOptOut FromJson(string json)
        {
            var v = new NewsChatOptOut();
            Doc doc = string.IsNullOrEmpty(json) ? null : JsonConvert.DeserializeObject<Doc>(json);
            if (doc == null || doc.Off == null) return v;
            foreach (string s in doc.Off)
            {
                ulong steam;
                if (ulong.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out steam)) v.Set(steam, true);
            }
            return v;
        }
    }
}
