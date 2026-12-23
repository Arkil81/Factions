using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Factions.Core
{
    /// <summary>
    /// The text the host writes about the news desk: the <c>NEWS_PUBLISHED</c> DecisionLog line and the
    /// <c>factions news</c> bridge answer (docs/news-broadcasts.md, Delivery: Log). Kept in Core so both
    /// formats are tested.
    /// </summary>
    public static class NewsReport
    {
        /// <summary>Headlines the bridge answer lists, newest first.</summary>
        public const int HeadlineCount = 10;

        /// <summary><c>NEWS_PUBLISHED id=&lt;n&gt; key=&lt;story key&gt; stage=&lt;n&gt; score=&lt;x&gt;
        /// source=&lt;tag|wire&gt;</c>, plus <c>major</c> for a major broadcast.</summary>
        public static string PublishedLine(NewsItem item)
        {
            if (item == null) return null;
            return "NEWS_PUBLISHED id=" + item.Id.ToString(CultureInfo.InvariantCulture)
                   + " key=" + (item.StoryKey ?? "?")
                   + " stage=" + item.Stage.ToString(CultureInfo.InvariantCulture)
                   + " score=" + item.Score.ToString("0.000", CultureInfo.InvariantCulture)
                   + " source=" + (string.IsNullOrEmpty(item.SourceTag) ? "wire" : item.SourceTag)
                   + (item.Major ? " major" : "");
        }

        /// <summary><c>NEWS_DIGEST slot=&lt;utc&gt; items=&lt;n&gt; lines=&lt;n&gt;</c>.</summary>
        public static string DigestLine(NewsDigest d)
        {
            return "NEWS_DIGEST slot=" + d.SlotUtc.ToString("yyyy-MM-ddTHH:mm", CultureInfo.InvariantCulture) + "Z"
                   + " items=" + d.Items.ToString(CultureInfo.InvariantCulture)
                   + " lines=" + d.Lines.Count.ToString(CultureInfo.InvariantCulture);
        }

        /// <summary>The <c>factions news digest</c> answer: when the next digest goes out, and how it would
        /// read now.</summary>
        public static string DescribeDigest(NewsDesk desk, DateTime now)
        {
            if (desk == null) return "news: no desk (this server does not simulate).";
            NewsDigest d = desk.PreviewDigest(now);
            return "news digest: next " + d.SlotUtc.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) + "Z ("
                   + TimeZoneInfo.ConvertTimeFromUtc(d.SlotUtc, NewsDigestSchedule.Zone).ToString("HH:mm", CultureInfo.InvariantCulture)
                   + " German time), " + d.Items.ToString(CultureInfo.InvariantCulture) + " broadcast(s) so far\n"
                   + (DiscordMessage.Digest(d) ?? "(nothing to tell yet)");
        }

        /// <summary>The bridge answer: the bucket, the queue, the open stories and the last
        /// <see cref="HeadlineCount"/> headlines, newest first. Ages are relative to
        /// <paramref name="now"/>.</summary>
        public static string Describe(NewsDesk desk, DateTime now, FactionTuning t)
        {
            if (desk == null) return "news: no desk (this server does not simulate).";
            var sb = new StringBuilder();
            sb.Append("news: seq=").Append(desk.Seq.ToString(CultureInfo.InvariantCulture))
              .Append(" ring=").Append(desk.Ring.Count.ToString(CultureInfo.InvariantCulture));
            if (t != null) sb.Append('/').Append(t.NewsRingCap.ToString(CultureInfo.InvariantCulture));
            sb.Append(" queue=").Append(desk.QueueCount.ToString(CultureInfo.InvariantCulture));

            NewsBudget b = desk.Budget;
            sb.Append(" bucket=");
            if (b == null) sb.Append("full (not stepped yet)");
            else
            {
                sb.Append(b.Level.ToString("0.00", CultureInfo.InvariantCulture));
                if (t != null) sb.Append('/').Append(NewsBudget.Capacity(t).ToString("0.##", CultureInfo.InvariantCulture));
            }
            if (t != null)
                sb.Append(" refill=").Append(t.NewsPerHourMax.ToString("0.##", CultureInfo.InvariantCulture)).Append("/h");
            DateTime last = desk.LastPublishedUtc;
            sb.Append(" last=").Append(last == DateTime.MinValue ? "never" : Age(now, last) + " ago");
            sb.Append(" baselined=").Append(desk.Stats.Baselined.ToString(CultureInfo.InvariantCulture));

            var open = new List<NewsStoryDoc>();
            foreach (NewsStoryDoc s in desk.Stories.All) if (s != null && s.IsOpen) open.Add(s);
            open.Sort((x, y) => string.CompareOrdinal(x.Key, y.Key));
            sb.Append("\nopen stories: ").Append(open.Count.ToString(CultureInfo.InvariantCulture))
              .Append(" (remembered ").Append(desk.Stories.Count.ToString(CultureInfo.InvariantCulture)).Append(')');
            foreach (NewsStoryDoc s in open)
            {
                sb.Append("\n  ").Append(s.Key)
                  .Append(" stage=").Append(s.Stage.ToString(CultureInfo.InvariantCulture));
                if (s.OpenedUtc != DateTime.MinValue) sb.Append(" opened=").Append(Age(now, s.OpenedUtc)).Append(" ago");
                if (s.LastPublishedUtc != DateTime.MinValue) sb.Append(" last=").Append(Age(now, s.LastPublishedUtc)).Append(" ago");
            }

            List<NewsItem> items = desk.NewestFirst();
            int n = Math.Min(HeadlineCount, items.Count);
            sb.Append("\nlast ").Append(n.ToString(CultureInfo.InvariantCulture)).Append(" headline(s):");
            for (int i = 0; i < n; i++)
            {
                NewsItem it = items[i];
                sb.Append("\n  #").Append(it.Id.ToString(CultureInfo.InvariantCulture))
                  .Append(' ').Append(Age(now, it.Utc)).Append(" ago")
                  .Append(it.Major ? " MAJOR" : "")
                  .Append(" [").Append(string.IsNullOrEmpty(it.SourceName) ? "Wire" : it.SourceName).Append("] ")
                  .Append(it.Headline)
                  .Append("  (key=").Append(it.StoryKey ?? "?")
                  .Append(" score=").Append(it.Score.ToString("0.000", CultureInfo.InvariantCulture)).Append(')');
            }
            return sb.ToString();
        }

        /// <summary>A compact age: <c>45s</c>, <c>12m</c>, <c>3h05m</c>, <c>2d04h</c>. A time in the
        /// future reads as <c>0s</c>.</summary>
        public static string Age(DateTime now, DateTime then)
        {
            TimeSpan d = now - then;
            if (d < TimeSpan.Zero) d = TimeSpan.Zero;
            if (d.TotalMinutes < 1) return ((int)d.TotalSeconds).ToString(CultureInfo.InvariantCulture) + "s";
            if (d.TotalHours < 1) return ((int)d.TotalMinutes).ToString(CultureInfo.InvariantCulture) + "m";
            if (d.TotalDays < 1)
                return ((int)d.TotalHours).ToString(CultureInfo.InvariantCulture) + "h"
                       + d.Minutes.ToString("00", CultureInfo.InvariantCulture) + "m";
            return ((int)d.TotalDays).ToString(CultureInfo.InvariantCulture) + "d"
                   + d.Hours.ToString("00", CultureInfo.InvariantCulture) + "h";
        }
    }
}
