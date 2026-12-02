using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace Factions.Core
{
    /// <summary>
    /// <c>factions log grep &lt;text&gt; [n]</c>: the last lines of the DecisionLog that contain a
    /// text, so an operator can read it through the bridge on a host whose file system they cannot
    /// reach. Reads only the tail of today's and yesterday's <c>Factions-YYYY-MM-DD.log</c>, newest
    /// first, and stops once it has <c>n</c>; opened shared, so the writer thread is never blocked.
    /// </summary>
    public static class DecisionLogGrep
    {
        public const int DefaultCount = 20;
        public const int MaxCount = 200;
        /// <summary>How much of each file is read, from its end.</summary>
        public const long TailBytes = 8L * 1024 * 1024;
        /// <summary>A longer line is cut here, so one line cannot flood the outbox.</summary>
        public const int MaxLineChars = 400;

        /// <summary>Splits the verb's arguments: the text, and the count when the last token is a
        /// positive integer and something comes before it. Null text when there is none.</summary>
        public static void ParseArgs(IList<string> tokens, out string text, out int count)
        {
            text = null;
            count = DefaultCount;
            if (tokens == null || tokens.Count == 0) return;
            int end = tokens.Count;
            int n;
            if (tokens.Count >= 2 && int.TryParse(tokens[tokens.Count - 1], NumberStyles.None, CultureInfo.InvariantCulture, out n) && n > 0)
            {
                count = Math.Min(n, MaxCount);
                end--;
            }
            var sb = new StringBuilder();
            for (int i = 0; i < end; i++)
            {
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(tokens[i]);
            }
            text = sb.Length > 0 ? sb.ToString() : null;
        }

        /// <summary>The last <paramref name="count"/> lines containing <paramref name="text"/>
        /// (case-insensitive), oldest first, each prefixed with its file's date. <paramref name="localNow"/>
        /// is the host's local clock, which names the files.</summary>
        public static List<string> Search(string dir, DateTime localNow, string text, int count)
        {
            var newestFirst = new List<string>();
            if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(text) || count <= 0) return newestFirst;
            for (int back = 0; back <= 1 && newestFirst.Count < count; back++)
            {
                string day = localNow.Date.AddDays(-back).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                string path = Path.Combine(dir, "Factions-" + day + ".log");
                List<string> lines = TailLines(path);
                for (int i = lines.Count - 1; i >= 0 && newestFirst.Count < count; i--)
                {
                    if (lines[i].IndexOf(text, StringComparison.OrdinalIgnoreCase) < 0) continue;
                    string l = lines[i].Length > MaxLineChars ? lines[i].Substring(0, MaxLineChars) + "..." : lines[i];
                    newestFirst.Add(day + " " + l);
                }
            }
            newestFirst.Reverse();
            return newestFirst;
        }

        private static List<string> TailLines(string path)
        {
            var lines = new List<string>();
            try
            {
                if (!File.Exists(path)) return lines;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    long start = Math.Max(0, fs.Length - TailBytes);
                    fs.Seek(start, SeekOrigin.Begin);
                    using (var reader = new StreamReader(fs, Encoding.UTF8))
                    {
                        if (start > 0) reader.ReadLine();   // a partial first line
                        string line;
                        while ((line = reader.ReadLine()) != null) if (line.Length > 0) lines.Add(line);
                    }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return lines;
        }
    }
}
