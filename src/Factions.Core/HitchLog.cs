using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Factions.Core
{
    /// <summary>
    /// The most recent slow frames with where each went, kept so a bridge verb
    /// (<c>factions serverperf hitches</c>) can print them.
    ///
    /// <para>The per-frame <c>hitch</c> series is written only to InfluxDB. On a host whose InfluxDB is
    /// reachable only from the box itself, the record that names what a slow frame was spent on had no
    /// other reader. This holds the rows the window already built for those points; nothing new is
    /// measured. Bounded: the oldest entry is overwritten once <see cref="Capacity"/> is reached.</para>
    /// </summary>
    public sealed class HitchLog
    {
        public sealed class Entry
        {
            public DateTime Utc;
            public double FrameMs;
            /// <summary>What the governor's stall tail charges the frame to.</summary>
            public string Cause;
            /// <summary>Main-thread time per section, in the order of the log's section names. Sections
            /// nest, so they are read side by side, never summed.</summary>
            public double[] SectionMs;
            public double ComponentsMs;
            public string TopComponent;
            public double TopComponentMs;
            public double PluginsMs;
            public string TopPlugin;
            public double TopPluginMs;
            /// <summary>The Factions update section that held the frame longest in one span
            /// (<see cref="StallWatch.TakeFrameTop"/>); empty when Factions ran none.</summary>
            public string FactionsSection;
            public double FactionsSectionMs;
            public double EntityMs;
            public string TopEntity;
            public string TopEntityGrid;
            public double TopEntityMs;
            public double ParallelWallMs;
            public double ScriptMs;
            public string TopScriptBlock;
            public double TopScriptMs;
            public int Gc0;
            public int Gc1;
            public int Gc2;
        }

        private readonly Entry[] _ring;
        private readonly string[] _sectionNames;
        private int _next;
        private int _count;
        private long _total;

        public HitchLog(int capacity, string[] sectionNames)
        {
            _ring = new Entry[capacity < 1 ? 1 : capacity];
            _sectionNames = sectionNames ?? new string[0];
        }

        public int Capacity { get { return _ring.Length; } }
        public int Count { get { return _count; } }
        /// <summary>Every entry ever added, including those overwritten.</summary>
        public long Total { get { return _total; } }

        public void Add(Entry e)
        {
            if (e == null) return;
            _ring[_next] = e;
            _next = (_next + 1) % _ring.Length;
            if (_count < _ring.Length) _count++;
            _total++;
        }

        /// <summary>Held entries of at least <paramref name="minMs"/>, newest first, at most
        /// <paramref name="n"/>.</summary>
        public List<Entry> Newest(int n, double minMs)
        {
            var list = new List<Entry>();
            for (int i = 1; i <= _count && list.Count < n; i++)
            {
                Entry e = _ring[((_next - i) % _ring.Length + _ring.Length) % _ring.Length];
                if (e.FrameMs >= minMs) list.Add(e);
            }
            return list;
        }

        /// <summary>The reply to <c>factions serverperf hitches [n] [minMs]</c>: one line per frame,
        /// newest first.</summary>
        public string Format(int n, double minMs, double thresholdMs)
        {
            if (n <= 0) n = 10;
            if (minMs < 0 || double.IsNaN(minMs)) minMs = 0;
            int matching = 0;
            for (int i = 0; i < _count; i++) if (_ring[i].FrameMs >= minMs) matching++;

            var sb = new StringBuilder();
            sb.Append("serverperf hitches: ").Append(_total).Append(" frames of ").Append(F0(thresholdMs))
              .Append(" ms or more since boot, ").Append(_count).Append(" held");
            if (minMs > 0) sb.Append(", ").Append(matching).Append(" of them ").Append(F0(minMs)).Append(" ms or more");
            List<Entry> rows = Newest(n, minMs);
            if (rows.Count == 0) { sb.Append("; none to show."); return sb.ToString(); }
            sb.Append("; newest ").Append(rows.Count).Append(':');

            foreach (Entry e in rows)
            {
                sb.Append('\n').Append(e.Utc.ToString("HH:mm:ss.f", CultureInfo.InvariantCulture)).Append("Z ")
                  .Append(F0(e.FrameMs)).Append(" ms, charged to ").Append(Name(e.Cause))
                  .Append(" | component ").Append(Name(e.TopComponent)).Append(' ').Append(F0(e.TopComponentMs))
                  .Append(" of ").Append(F0(e.ComponentsMs))
                  .Append(" | plugin ").Append(Name(e.TopPlugin)).Append(' ').Append(F0(e.TopPluginMs))
                  .Append(" of ").Append(F0(e.PluginsMs));
                if (!string.IsNullOrEmpty(e.FactionsSection) && e.FactionsSectionMs >= 0.5)
                    sb.Append(" | factions ").Append(e.FactionsSection).Append(' ').Append(F0(e.FactionsSectionMs));
                sb
                  .Append(" | entity ").Append(Name(e.TopEntity)).Append(' ').Append(F0(e.TopEntityMs))
                  .Append(" of ").Append(F0(e.EntityMs));
                if (!string.IsNullOrEmpty(e.TopEntityGrid)) sb.Append(" on ").Append(e.TopEntityGrid);
                sb.Append(" | parallel wait ").Append(F0(e.ParallelWallMs));
                if (e.ScriptMs >= 0.5)
                {
                    sb.Append(" | scripts ").Append(F0(e.ScriptMs));
                    if (!string.IsNullOrEmpty(e.TopScriptBlock))
                        sb.Append(", top ").Append(e.TopScriptBlock).Append(' ').Append(F0(e.TopScriptMs));
                }
                sb.Append(" | gc ").Append(e.Gc0).Append('/').Append(e.Gc1).Append('/').Append(e.Gc2);
                if (e.SectionMs != null && e.SectionMs.Length > 0)
                {
                    sb.Append(" | sections");
                    for (int i = 0; i < e.SectionMs.Length; i++)
                    {
                        if (e.SectionMs[i] < 0.5) continue;
                        sb.Append(' ').Append(i < _sectionNames.Length ? _sectionNames[i] : "s" + i)
                          .Append(' ').Append(F0(e.SectionMs[i]));
                    }
                }
            }
            return sb.ToString();
        }

        private static string Name(string s) { return string.IsNullOrEmpty(s) ? "none" : s; }
        private static string F0(double v) { return v.ToString("F0", CultureInfo.InvariantCulture); }
    }
}
