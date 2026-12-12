using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>
    /// The UI contract's mechanical rules, checked by reading the client's source
    /// (docs/client-plugin.md, "The UI contract"). A GUI class cannot be unit-tested, and each of
    /// these rules was already broken once by a window that copied its neighbour instead of the
    /// rule: one name per thing (UI-1), ASCII only (UI-4), every window on the shared base (UI-18),
    /// table columns sized from their text (UI-23), every colour from the palette (UI-25).
    ///
    /// <para>Only what a pattern can decide is here. Words with a legitimate second meaning
    /// ("site", "order", "contact", "hull") are in the words table and not in this list, and
    /// whether a bad state states its cause (UI-10) is a reading, not a scan.</para>
    /// </summary>
    public class UiContractScanTests
    {
        /// <summary>The <i>Not</i> column of "Words the UI uses", as far as a pattern can tell a
        /// player-visible use from an innocent one.</summary>
        private static readonly (string Pattern, string Use)[] BannedWords =
        {
            (@"(?i)\bprefabs?\b", "design"),
            (@"(?i)\bship assets?\b", "ship, or design for the buildable type"),
            (@"(?i)\bdirectives?\b", "campaign"),
            (@"(?i)\bdefensive focus\b", "campaign"),
            (@"\b(Prio|Pri|Rank)\b", "Priority"),
            (@"\d\s*credits\b", "UiText.Credits, which writes \"cr\""),
            (@"\bSC\b", "cr"),
            (@"(?i)\bshop\b", "Store"),
            (@"(?i)\bshel(f|ves)\b", "Store, store line"),
            (@"Sell a hull", "New store line"),
            (@"Station stock", "Transfer"),
            (@"\bStock\.\.\.", "Transfer..."),
        };

        /// <summary>Literals that carry a banned word and are never shown: the reason is the entry.</summary>
        private static readonly Dictionary<string, string> NotShown = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            { "prefab:", "a wire key prefix, parsed and replaced by the design's name" },
        };

        /// <summary>The windows the contract excepts from the shared base, and the base itself.</summary>
        private static readonly HashSet<string> MayDeriveFromScreenBase = new HashSet<string>(StringComparer.Ordinal)
        {
            "FactionsWindow",
            "MapScreen",        // draws its own full-screen surface
            "SettingsScreen",   // the plugin's settings page
            "KeyCaptureScreen", // its key-capture box
            "StoreShipsScreen", // the hull renders behind it under a borrowed camera, as the map's view does
        };

        // ---- The scan itself, on known input -------------------------------------------------

        [Fact]
        public void A_banned_word_in_a_shown_literal_is_found()
        {
            var found = WordViolations("a.cs", "class A { string T = \"Open the shop\"; }");
            Assert.Single(found);
            Assert.Contains("a.cs:1", found[0]);
        }

        [Fact]
        public void Comments_log_lines_and_unshown_literals_are_not_reported()
        {
            const string source =
                "// the shop is gone\n" +
                "/* shelf */\n" +
                "class A {\n" +
                "  void F() {\n" +
                "    Plugin.Log(\"shelf subscribe (\"\n" +
                "        + \" prefabs=\" + 3);\n" +
                "    if (s.StartsWith(\"prefab:\")) return;\n" +
                "    string ok = \"12,000 cr\";\n" +
                "  }\n" +
                "}\n";
            Assert.Empty(WordViolations("a.cs", source));
        }

        [Fact]
        public void A_literal_after_a_log_statement_is_shown_again()
        {
            const string source = "class A { void F() { Plugin.Log(\"x\"); T = \"your prefab\"; } }";
            Assert.Single(WordViolations("a.cs", source));
        }

        [Fact]
        public void Verbatim_and_escaped_literals_are_read_whole()
        {
            var literals = Scan("string a = @\"one \"\"two\"\" shop\"; string b = \"q\\\"shelf\";").Literals;
            Assert.Equal(2, literals.Count);
            Assert.Equal("one \"two\" shop", literals[0].Text);
            Assert.Contains("shelf", literals[1].Text);
        }

        [Fact]
        public void A_quote_inside_an_interpolation_hole_does_not_end_the_literal()
        {
            var literals = Scan("var a = $\"{name.Replace(\" \", \"\")}Keybind\"; var b = \"shop\";").Literals;
            Assert.Equal(2, literals.Count);
            Assert.EndsWith("Keybind", literals[0].Text);
            Assert.Equal("shop", literals[1].Text);
        }

        [Fact]
        public void A_colour_literal_and_a_bare_window_are_found_in_code_and_not_in_comments()
        {
            const string source =
                "// new Color(1, 2, 3) and class Old : MyGuiScreenBase\n" +
                "class NewScreen : MyGuiScreenBase { Color c = new Color(255, 0, 0); Color d = new Color(c, 0.5f); }\n" +
                "class Qualified : Sandbox.Graphics.GUI.MyGuiScreenBase { }\n";
            string code = Scan(source).Code;
            Assert.Single(ColourLiteral.Matches(code));
            Assert.Equal(new[] { "NewScreen", "Qualified" }, BareWindows(code));
        }

        // ---- The client ------------------------------------------------------------------------

        [Fact]
        public void No_client_string_shows_a_word_the_vocabulary_retired()
        {
            var found = new List<string>();
            foreach (string file in ClientFiles())
                found.AddRange(WordViolations(Relative(file), File.ReadAllText(file)));
            Assert.True(found.Count == 0,
                "UI-1, one name per thing (docs/client-plugin.md, Words the UI uses):\n" + string.Join("\n", found));
        }

        [Fact]
        public void Every_client_string_literal_is_ascii()
        {
            var found = new List<string>();
            foreach (string file in ClientFiles())
                foreach (Literal literal in Scan(File.ReadAllText(file)).Literals)
                    if (literal.Text.Any(c => c > 127))
                        found.Add(Relative(file) + ":" + literal.Line + ": \"" + literal.Text + "\"");
            Assert.True(found.Count == 0,
                "UI-4, ASCII only (SE's fonts drop a glyph they lack):\n" + string.Join("\n", found));
        }

        [Fact]
        public void Every_colour_is_declared_in_the_palette()
        {
            var found = new List<string>();
            foreach (string file in ClientFiles())
            {
                string relative = Relative(file);
                if (relative == "Palette.cs" || relative.StartsWith("Settings/", StringComparison.Ordinal)) continue;
                string code = Scan(File.ReadAllText(file)).Code;
                foreach (Match match in ColourLiteral.Matches(code))
                    found.Add(relative + ":" + LineOf(code, match.Index) + ": " + match.Value + "...");
            }
            Assert.True(found.Count == 0,
                "UI-25, a surface takes a colour from Palette and does not declare one:\n" + string.Join("\n", found));
        }

        [Fact]
        public void Every_window_derives_from_the_shared_base()
        {
            var found = new List<string>();
            int windows = 0;
            foreach (string file in ClientFiles())
            {
                string code = Scan(File.ReadAllText(file)).Code;
                windows += Regex.Matches(code, @":\s*FactionsWindow\b").Count;
                foreach (string name in BareWindows(code))
                    if (!MayDeriveFromScreenBase.Contains(name))
                        found.Add(Relative(file) + ": " + name);
            }
            Assert.True(found.Count == 0,
                "UI-18, a window derives from FactionsWindow, which carries the chrome and the layout grid:\n"
                + string.Join("\n", found));
            // A scan that finds no window at all has stopped reading the client, not passed it.
            Assert.True(windows >= 26, "found only " + windows + " windows on FactionsWindow");
        }

        [Fact]
        public void Every_table_column_is_sized_from_its_text()
        {
            var found = new List<string>();
            int helper = 0;
            foreach (string file in ClientFiles())
            {
                string relative = Relative(file);
                string code = Scan(File.ReadAllText(file)).Code;
                foreach (Match match in Regex.Matches(code, @"\bSetCustomColumnWidths\s*\("))
                {
                    if (relative == "ColumnFit.cs") helper++;
                    else found.Add(relative + ":" + LineOf(code, match.Index));
                }
            }
            Assert.True(found.Count == 0,
                "UI-23, a table's column widths come from ColumnFit (FactionsWindow.FitColumns), not a hand-set list:\n"
                + string.Join("\n", found));
            // The helper itself must still be setting them, or the scan has stopped reading the client.
            Assert.Equal(1, helper);
        }

        // ---- Rules -----------------------------------------------------------------------------

        /// <summary>A colour built from numbers. <c>new Color(existing, alpha)</c> fades a palette
        /// colour and is not one.</summary>
        private static readonly Regex ColourLiteral = new Regex(@"new\s+Color\s*\(\s*\d", RegexOptions.Compiled);

        private static readonly Regex ScreenBaseClass =
            new Regex(@"\bclass\s+(\w+)[^{;]*?:\s*(?:[\w.]+\.)?MyGuiScreenBase\b", RegexOptions.Compiled);

        private static List<string> BareWindows(string code)
        {
            return ScreenBaseClass.Matches(code).Cast<Match>().Select(m => m.Groups[1].Value).ToList();
        }

        private static List<string> WordViolations(string file, string source)
        {
            var found = new List<string>();
            foreach (Literal literal in Scan(source).Literals)
            {
                if (literal.InLogStatement || NotShown.ContainsKey(literal.Text)) continue;
                foreach (var word in BannedWords)
                    if (Regex.IsMatch(literal.Text, word.Pattern))
                        found.Add(file + ":" + literal.Line + ": \"" + literal.Text + "\"  -> " + word.Use);
            }
            return found;
        }

        // ---- Reading C# far enough to tell a literal from a comment ----------------------------

        private sealed class Literal
        {
            public string Text;
            public int Line;
            /// <summary>Inside a <c>Plugin.Log(...)</c> statement: written to the client log, never
            /// drawn.</summary>
            public bool InLogStatement;
        }

        private sealed class Scanned
        {
            public readonly List<Literal> Literals = new List<Literal>();
            /// <summary>The source with comments removed and every literal's content blanked, at the
            /// same offsets and line numbers.</summary>
            public string Code;
        }

        private static Scanned Scan(string source)
        {
            var result = new Scanned();
            var code = new StringBuilder(source);
            int line = 1, statementStart = 0, i = 0, n = source.Length;

            void Blank(int from, int to)
            {
                for (int k = from; k < to && k < n; k++)
                    if (code[k] != '\n' && code[k] != '\r') code[k] = ' ';
            }

            while (i < n)
            {
                char c = source[i];
                if (c == '\n') { line++; i++; continue; }

                if (c == '/' && i + 1 < n && source[i + 1] == '/')
                {
                    int end = source.IndexOf('\n', i);
                    if (end < 0) end = n;
                    Blank(i, end);
                    i = end;
                    continue;
                }
                if (c == '/' && i + 1 < n && source[i + 1] == '*')
                {
                    int end = source.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    end = end < 0 ? n : end + 2;
                    for (int k = i; k < end; k++) if (source[k] == '\n') line++;
                    Blank(i, end);
                    i = end;
                    continue;
                }
                if (c == '\'')
                {
                    int j = i + 1;
                    while (j < n && source[j] != '\'') j += source[j] == '\\' ? 2 : 1;
                    Blank(i + 1, j);
                    i = j + 1;
                    continue;
                }

                int quote = -1;
                bool verbatim = false, interpolated = false;
                if (c == '"') quote = i;
                else if ((c == '@' || c == '$') && i + 1 < n)
                {
                    int j = i;
                    while (j < n && (source[j] == '@' || source[j] == '$'))
                    {
                        verbatim |= source[j] == '@';
                        interpolated |= source[j] == '$';
                        j++;
                    }
                    if (j < n && source[j] == '"') quote = j; else { verbatim = false; interpolated = false; }
                }
                if (quote >= 0)
                {
                    var text = new StringBuilder();
                    int startLine = line, j = quote + 1, holes = 0;
                    while (j < n)
                    {
                        char ch = source[j];
                        if (interpolated)
                        {
                            // A hole is code: a quote inside it opens a string of its own.
                            if (ch == '{' && j + 1 < n && source[j + 1] == '{') { text.Append("{{"); j += 2; continue; }
                            if (ch == '{') holes++;
                            else if (ch == '}' && holes > 0) holes--;
                            else if (ch == '"' && holes > 0)
                            {
                                int close = j + 1;
                                while (close < n && source[close] != '"') close += source[close] == '\\' ? 2 : 1;
                                text.Append(source, j, Math.Min(close + 1, n) - j);
                                j = close + 1;
                                continue;
                            }
                        }
                        if (verbatim)
                        {
                            if (ch == '"')
                            {
                                if (j + 1 < n && source[j + 1] == '"') { text.Append('"'); j += 2; continue; }
                                break;
                            }
                            if (ch == '\n') line++;
                        }
                        else
                        {
                            if (ch == '\\' && j + 1 < n) { text.Append(source[j + 1] == '"' ? "\"" : source.Substring(j, 2)); j += 2; continue; }
                            if (ch == '"') break;
                        }
                        text.Append(ch);
                        j++;
                    }
                    string before = code.ToString(statementStart, i - statementStart);
                    result.Literals.Add(new Literal
                    {
                        Text = text.ToString(),
                        Line = startLine,
                        InLogStatement = before.Contains("Plugin.Log("),
                    });
                    Blank(quote + 1, j);
                    i = j + 1;
                    continue;
                }

                if (c == ';' || c == '{' || c == '}') statementStart = i + 1;
                i++;
            }

            result.Code = code.ToString();
            return result;
        }

        private static int LineOf(string text, int index)
        {
            int line = 1;
            for (int k = 0; k < index && k < text.Length; k++) if (text[k] == '\n') line++;
            return line;
        }

        // ---- Files -----------------------------------------------------------------------------

        private static string ClientRoot()
        {
            return TestSupport.RepoFile("src/FactionsUI");
        }

        private static string Relative(string file)
        {
            return file.Substring(ClientRoot().Length).TrimStart('/', '\\').Replace('\\', '/');
        }

        private static IEnumerable<string> ClientFiles()
        {
            string root = ClientRoot();
            string separator = Path.DirectorySeparatorChar.ToString();
            return Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories)
                .Where(f => !f.Contains(separator + "bin" + separator) && !f.Contains(separator + "obj" + separator))
                .OrderBy(f => f, StringComparer.Ordinal);
        }
    }
}
