using System;
using System.Globalization;
using System.Text;

namespace Factions.Wire
{
    /// <summary>
    /// One name per thing on the player's screen: the words and number formats every FactionsUI
    /// window, and every server reply a GUI button reaches, draws from (FAC-572).
    ///
    /// <para><b>Why one place.</b> The client UI audit (docs/client-ui-audit.md) found a node called
    /// by eight names, a capability spelled "Refinery II" in a window's subtitle and "RefineryII" two
    /// lines lower, money written as "credits", "cr", "SC" and a bare number, and six styles of
    /// duration. Each was a local copy of a formatter. Copies drift; this is the copy.</para>
    ///
    /// <para><b>Here rather than in the client</b> for the reason <see cref="DiplomacyText"/> is:
    /// Factions.Wire compiles into the Torch host and the client both, so a server reply and the
    /// window that shows it use the same word, and the wire tests reach it where a GUI class cannot
    /// be unit-tested at all. C# 7.3, ASCII only: SE's GUI fonts drop a glyph they lack.</para>
    ///
    /// <para><b>The settled vocabulary</b> (the players' guide's words,
    /// scripts/public-export/overlay/docs/players/):</para>
    /// <list type="bullet">
    /// <item>A place a faction can own is a <b>node</b>; a node with a built station on it is a
    /// <b>station</b>. Not claim, site, ground, territory or location.</item>
    /// <item>A buildable ship type is a <b>design</b>; one built ship is a <b>ship</b> (or hull, when
    /// the count is what matters). Not prefab or ship asset.</item>
    /// <item>A standing raid, conquest or defence is a <b>campaign</b>. Not directive, focus or
    /// order.</item>
    /// <item>Ordering among rows is <b>Priority</b>. Not Prio, Pri or Rank.</item>
    /// <item>Money is <b>cr</b> after the number, invariant thousands separators: "12,000 cr".</item>
    /// <item>The faction's ship shop is the <b>Store</b>, and one thing it keeps on sale is a
    /// <b>store line</b>. Not shop, shelf or shelf line.</item>
    /// </list>
    /// </summary>
    public static class UiText
    {
        private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

        // ---- Numbers -------------------------------------------------------------------------

        /// <summary>The one currency format: "12,000 cr", "-500 cr".</summary>
        public static string Credits(long amount)
        {
            return amount.ToString("N0", Invariant) + " cr";
        }

        /// <summary>A whole number with invariant thousands separators: "12,000".</summary>
        public static string Number(long value)
        {
            return value.ToString("N0", Invariant);
        }

        /// <summary>A 0..1 fraction as a whole percentage: 0.854 -> "85%". Clamped to 0..100 is NOT
        /// applied: a ratio above one is real (a station over its target) and reads as such.</summary>
        public static string Percent(double fraction)
        {
            if (double.IsNaN(fraction) || double.IsInfinity(fraction)) return "-";
            return Math.Round(fraction * 100.0).ToString("0", Invariant) + "%";
        }

        /// <summary>
        /// A distance in metres: "850 m", "12.3 km", "1,234 km".
        ///
        /// <para>Kilometres all the way up. The map once labelled a billion metres "Mm", which is a
        /// gigametre; a megametre is a thousand kilometres, and nobody reads either prefix at a
        /// glance.</para>
        /// </summary>
        public static string Distance(double metres)
        {
            if (double.IsNaN(metres) || metres < 0) metres = 0;
            if (metres < 1000.0) return metres.ToString("0", Invariant) + " m";
            double km = metres / 1000.0;
            if (km < 100.0) return km.ToString("0.#", Invariant) + " km";
            return Math.Round(km).ToString("N0", Invariant) + " km";
        }

        /// <summary>
        /// A span of time, precise to the next unit down: "30 s", "42 min", "1 h 05 min",
        /// "2 d 3 h". The one duration style; zero and below read "0 s".
        /// </summary>
        public static string Duration(long seconds)
        {
            if (seconds < 0) seconds = 0;
            if (seconds < 60) return seconds.ToString(Invariant) + " s";
            if (seconds < 3600) return (seconds / 60).ToString(Invariant) + " min";
            if (seconds < 86400)
                return (seconds / 3600).ToString(Invariant) + " h "
                       + ((seconds % 3600) / 60).ToString("00", Invariant) + " min";
            long hours = (seconds % 86400) / 3600;
            return (seconds / 86400).ToString(Invariant) + " d"
                   + (hours > 0 ? " " + hours.ToString(Invariant) + " h" : "");
        }

        /// <summary>How long ago, to one unit: "just now", "12 min ago", "5 h ago", "3 d ago".
        /// Coarse on purpose: an age is read for "is this fresh", not to the minute.</summary>
        public static string Ago(long seconds)
        {
            if (seconds < 60) return "just now";
            if (seconds < 3600) return (seconds / 60).ToString(Invariant) + " min ago";
            if (seconds < 86400) return (seconds / 3600).ToString(Invariant) + " h ago";
            return (seconds / 86400).ToString(Invariant) + " d ago";
        }

        /// <summary>A time still to come, to one unit: "now", "in 12 min", "in 5 h", "in 3 d".</summary>
        public static string In(long seconds)
        {
            if (seconds <= 0) return "now";
            if (seconds < 60) return "in " + seconds.ToString(Invariant) + " s";
            if (seconds < 3600) return "in " + (seconds / 60).ToString(Invariant) + " min";
            if (seconds < 86400) return "in " + (seconds / 3600).ToString(Invariant) + " h";
            return "in " + (seconds / 86400).ToString(Invariant) + " d";
        }

        // ---- Things --------------------------------------------------------------------------

        /// <summary>The capability enum names the server sends, in the order of
        /// <c>NodeCapabilityKind</c>'s ordinals, and what a player reads for each.</summary>
        private static readonly string[] CapabilityEnum =
        {
            "Refinery", "Manufactory", "Shipyard", "FuelDepot", "ManufactoryII", "RefineryII",
            "SensorArray", "PrototechForge", "PrototechRefinery", "Farm", "FoodProcessor", "Habitat",
        };

        private static readonly string[] CapabilityLabel =
        {
            "Refinery", "Manufactory", "Shipyard", "Fuel depot", "Manufactory II", "Refinery II",
            "Sensor array", "Prototech forge", "Prototech refinery", "Farm", "Food processor", "Habitat",
        };

        /// <summary>
        /// A node capability as a player reads it: "RefineryII" -> "Refinery II", "FuelDepot" ->
        /// "Fuel depot". A name this build has never heard of is spaced rather than dropped: a
        /// capability added server-side should read as itself.
        /// </summary>
        public static string Capability(string enumName)
        {
            if (string.IsNullOrEmpty(enumName)) return "";
            for (int i = 0; i < CapabilityEnum.Length; i++)
                if (string.Equals(CapabilityEnum[i], enumName, StringComparison.OrdinalIgnoreCase))
                    return CapabilityLabel[i];
            return Sentence(enumName);
        }

        /// <summary>
        /// What installing a capability does, for the tooltip on its name, the Develop window and its
        /// install confirm. Empty for one this build does not know. Written from the server's recipe
        /// sets and prerequisites (<c>CapabilityRecipesConfig</c> defaults, <c>CapabilityPrerequisites</c>),
        /// so a change there wants a matching change here.
        /// </summary>
        public static string CapabilityPurpose(string enumName)
        {
            switch ((enumName ?? "").ToLowerInvariant())
            {
                case "refinery":
                    return "Refines ore into the common metals, as a blast furnace does: iron, nickel and cobalt. "
                           + "Needed before a Manufactory or a Refinery II.";
                case "refineryii":
                    return "Refines every ore into ingots, gold, silver, platinum and uranium included. "
                           + "Needs a Refinery in your faction.";
                case "manufactory":
                    return "Assembles the simple components from ingots. Needed before a Manufactory II or "
                           + "a Shipyard. Needs a Refinery in your faction.";
                case "manufactoryii":
                    return "Assembles every component, and blocks, elite tools, weapons and consumables. "
                           + "Needs a Manufactory in your faction.";
                case "shipyard":
                    return "Builds ships here, for your fleet doctrine, your build queue and your Store. "
                           + "Needs a Manufactory in your faction.";
                case "fueldepot": return "Turns ice into hydrogen and oxygen.";
                case "sensorarray": return "Extends how far your faction senses around this station on the map.";
                case "farm": return "Grows crops, and keeps back its own seed.";
                case "foodprocessor": return "Turns crops into meals and seeds. Needs a Farm in your faction.";
                case "habitat": return "Houses workers: each level adds beds for 20 more (the server default).";
                case "prototechforge": return "Prototech assembly. Not something a player faction can develop.";
                case "prototechrefinery": return "Prototech refining. Not something a player faction can develop.";
                default: return "";
            }
        }

        /// <summary>
        /// A ship role or mission as a player reads it: "Trade", "Raid", "Patrol", "Mine", and any
        /// other enum name spaced into words: "AttackRun" -> "Attack run".
        /// </summary>
        public static string Role(string role)
        {
            if (string.IsNullOrEmpty(role)) return "";
            return Sentence(role);
        }

        /// <summary>
        /// What to call one inventory key when SE's own item name is not to hand (the host's
        /// replies, and the client before the definitions load): the subtype with its channel,
        /// "Comp:SteelPlate" -> "Steel Plate (component)". The client prefers SE's display name
        /// through <c>ItemNames.Describe</c>, which falls back to this.
        /// </summary>
        public static string Item(string invKey)
        {
            if (string.IsNullOrEmpty(invKey)) return "";
            int colon = invKey.IndexOf(':');
            if (colon <= 0 || colon == invKey.Length - 1) return Spaced(invKey);
            string prefix = invKey.Substring(0, colon);
            string sub = Spaced(invKey.Substring(colon + 1));
            switch (prefix.ToLowerInvariant())
            {
                case "ore": return sub + " (ore)";
                case "ingot": return sub + " (ingot)";
                case "comp": return sub + " (component)";
                // The unit is worth spelling out: a gas row is quantity and price per kilolitre,
                // which is what SE's store settles, while every other row is per unit.
                case "gas": return sub + " (gas, kL)";
                case "seed": return sub + " (seed)";
                case "metal": return sub + " (metal, any form)";
                default: return sub;
            }
        }

        /// <summary>
        /// The name to show for a node: its display name, or "unnamed node" when the server sent
        /// none (or sent only the id back). The id itself belongs in the tooltip; it is never the
        /// primary text.
        /// </summary>
        public static string Place(string name, string nodeId)
        {
            if (string.IsNullOrEmpty(name)) return "unnamed node";
            if (!string.IsNullOrEmpty(nodeId) && string.Equals(name, nodeId, StringComparison.OrdinalIgnoreCase))
                return "unnamed node";
            return name;
        }

        /// <summary>The tooltip that carries a node's id: "Node id N007". Empty for no id.</summary>
        public static string PlaceTip(string nodeId)
        {
            return string.IsNullOrEmpty(nodeId) ? "" : "Node id " + nodeId;
        }

        /// <summary>
        /// A ship design's name: the label when there is one, else the design id made readable
        /// ("AWL_Trader_Mk2" -> "AWL Trader Mk2"). The raw id belongs in the tooltip.
        /// </summary>
        public static string Design(string label, string designId)
        {
            if (!string.IsNullOrEmpty(label) && !string.Equals(label, designId, StringComparison.Ordinal))
                return label;
            if (string.IsNullOrEmpty(designId)) return "";
            return designId.Replace('_', ' ').Trim();
        }

        /// <summary>Where a node sits: "orbit", "surface" or "deep space", the one word for each
        /// on every screen (the respawn rows once said "space" for the class Expand calls
        /// "deep space").</summary>
        public static string SiteClass(string zone)
        {
            switch ((zone ?? "").Trim().ToLowerInvariant())
            {
                case "orbit": case "orbital": return "orbit";
                case "surface": case "planet": case "planetary": return "surface";
                case "": return "";
                default: return "deep space";
            }
        }

        // ---- Text ----------------------------------------------------------------------------

        /// <summary>
        /// An identifier made into words, first word capitalised and the rest lower case:
        /// "AttackRun" -> "Attack run", "FuelDepot" -> "Fuel depot", "RefineryII" -> "Refinery II",
        /// "RareOreField" -> "Rare ore field". A run of capitals (a numeral, an acronym) is kept.
        /// </summary>
        public static string Sentence(string identifier)
        {
            string spaced = Spaced(identifier);
            if (spaced.Length == 0) return spaced;
            string[] words = spaced.Split(' ');
            var sb = new StringBuilder(spaced.Length);
            for (int i = 0; i < words.Length; i++)
            {
                string w = words[i];
                if (i > 0)
                {
                    sb.Append(' ');
                    if (w.Length > 1 && IsAllUpper(w)) { sb.Append(w); continue; }
                    sb.Append(w.ToLowerInvariant());
                }
                else sb.Append(w);
            }
            return sb.ToString();
        }

        /// <summary>"ManufactoryII" -> "Manufactory II", "Steel_Plate" -> "Steel Plate"; case kept.</summary>
        public static string Spaced(string identifier)
        {
            if (string.IsNullOrEmpty(identifier)) return "";
            var sb = new StringBuilder(identifier.Length + 4);
            for (int i = 0; i < identifier.Length; i++)
            {
                char c = identifier[i];
                if (c == '_' || c == '-') { if (sb.Length > 0 && sb[sb.Length - 1] != ' ') sb.Append(' '); continue; }
                if (i > 0 && sb.Length > 0 && sb[sb.Length - 1] != ' ')
                {
                    char prev = identifier[i - 1];
                    bool lowerToUpper = char.IsUpper(c) && (char.IsLower(prev) || char.IsDigit(prev));
                    bool acronymEnd = char.IsUpper(c) && char.IsUpper(prev) && i + 1 < identifier.Length
                                      && char.IsLower(identifier[i + 1]);
                    if (lowerToUpper || acronymEnd) sb.Append(' ');
                }
                sb.Append(c);
            }
            return sb.ToString().Trim();
        }

        private static bool IsAllUpper(string w)
        {
            for (int i = 0; i < w.Length; i++)
                if (char.IsLetter(w[i]) && !char.IsUpper(w[i])) return false;
            return true;
        }

        /// <summary>
        /// Replaces characters SE's GUI fonts may not carry with ASCII: em and en dashes become " - "
        /// and "-", curly quotes straight ones, an ellipsis three dots. For server text that reaches
        /// a window; a string literal in the client should simply be written in ASCII.
        /// </summary>
        public static string Ascii(string text)
        {
            if (string.IsNullOrEmpty(text)) return text ?? "";
            bool any = false;
            for (int i = 0; i < text.Length; i++) if (text[i] > 126) { any = true; break; }
            if (!any) return text;
            var sb = new StringBuilder(text.Length + 8);
            for (int i = 0; i < text.Length; i++)
            {
                char c = text[i];
                switch (c)
                {
                    case '—': sb.Append('-'); break;           // em dash; spacing is the writer's
                    case '–': sb.Append('-'); break;
                    case '‘': case '’': sb.Append('\''); break;
                    case '“': case '”': sb.Append('"'); break;
                    case '…': sb.Append("..."); break;
                    case '×': sb.Append('x'); break;
                    case '→': sb.Append("->"); break;
                    case '·': sb.Append('-'); break;
                    default: sb.Append(c); break;
                }
            }
            return sb.ToString();
        }
        // ---- Replies a GUI command reaches -------------------------------------------------------

        /// <summary>The reply to every way a player used to set up mining by order: the Mine standing
        /// order verbs, the one-shot mine verb and the old client's new-mine-order dialog. It carries
        /// the whole instruction, because an older client reaches it through a dialog that no longer
        /// leads anywhere.</summary>
        public const string MineOrdersRetired =
            "Mining is set up with a Mine roster now. In the Fleet window press New roster...: "
            + "pick a drill design and the task \"Mine from here\" at a station. By chat: "
            + "!factions roster add mine <design>:1 home=<station>. A Mine roster mines what your stations are short "
            + "of; to ask for an ore, keep a Stock order for it at the station.";

        /// <summary>The reply to every way a player used to keep ships by doctrine line: the
        /// <c>!factions fleet</c> line verbs, their bridge twin and the old client's Fleet-window line
        /// controls.</summary>
        public const string FleetLinesRetired =
            "Your fleet is kept by rosters now. In the Fleet window press New roster...: pick the designs and how "
            + "many, and a task. \"Keep for any work\" builds and replaces them and leaves them free for any job. "
            + "By chat: !factions roster add keep <design>:<n>[,<design>:<n>...].";

        /// <summary>Chat verbs a reply may quote, longest first, and the window a GUI player uses for
        /// the same thing. Matched on the words after <c>!factions</c>.</summary>
        private static readonly string[][] ChatVerbWindows =
        {
            new[] { "station queue prefabs", "the Shipyard window's New build... list" },
            new[] { "station queue resume", "Resume in the Shipyard window" },
            new[] { "station queue", "the Shipyard window" },
            new[] { "station orders", "Want more... on the station window's Stock tab" },
            new[] { "station mine", "the Fleet window" },
            new[] { "station refit apply", "Apply in the Refit station window" },
            new[] { "station refit", "the Refit station window" },
            new[] { "station prefabs", "the Refit station window's design list" },
            new[] { "station found", "Found... in the node window" },
            new[] { "station hold", "the Hold window" },
            new[] { "station trade", "the Trade window" },
            new[] { "station banksell", "the Bank sales window" },
            new[] { "station scan", "the Scan station button at a Services Terminal" },
            new[] { "ship capture", "the Scan button at a Services Terminal" },
            new[] { "fleet refit", "the Refits window" },
            new[] { "fleet decommission", "the Refits window" },
            new[] { "fleet", "the Fleet window" },
            new[] { "store", "the Store window" },
            new[] { "diplomacy", "the Diplomacy window" },
        };

        /// <summary>
        /// A server reply written for chat, made fit for a GUI status line: each quoted
        /// <c>!factions ...</c> command becomes the window that does the same thing, a
        /// <c>key=value</c> readback is cut back to the sentence that introduced it, an indented
        /// item list (a build's bill) is joined into one line with item names, and the text is made
        /// ASCII. Applied by the host only where a GUI command is answered, so chat replies keep
        /// their syntax. A "Usage:" line means the window sent an incomplete command.
        /// </summary>
        public static string GuiReply(string reply)
        {
            if (string.IsNullOrEmpty(reply)) return reply ?? "";
            string text = Ascii(reply).Replace("\r", "");
            if (text.StartsWith("Usage:", StringComparison.Ordinal))
                return "The window sent an incomplete command; nothing was changed.";

            string[] lines = text.Split('\n');
            var outLines = new System.Collections.Generic.List<string>();
            var items = new System.Collections.Generic.List<string>();
            foreach (string raw in lines)
            {
                string line = raw;
                string trimmed = line.Trim();
                if (trimmed.Length == 0) continue;
                string itemLine;
                if (line.StartsWith("  ", StringComparison.Ordinal) && TryItemLine(trimmed, out itemLine))
                {
                    items.Add(itemLine);
                    continue;
                }
                if (items.Count > 0) { outLines.Add(string.Join(", ", items.ToArray()) + "."); items.Clear(); }
                line = CutKeyValueDump(line);
                line = ReplaceChatVerbs(line);
                line = ReplaceItemKeys(line);
                // Aiming is how chat picks a grid; a window has already picked one.
                line = line.Replace(" - look directly at the hull.", ".");
                outLines.Add(line.Trim());
            }
            if (items.Count > 0) outLines.Add(string.Join(", ", items.ToArray()) + ".");
            return string.Join("\n", outLines.ToArray());
        }

        private static readonly System.Text.RegularExpressions.Regex ItemKeyToken =
            new System.Text.RegularExpressions.Regex(@"\b(?:Ore|Ingot|Comp|Gas|Seed):[A-Za-z0-9_]+\b");

        /// <summary>An inventory key left in prose ("Comp:SteelPlate") as its item words.</summary>
        private static string ReplaceItemKeys(string line)
        {
            return ItemKeyToken.Replace(line, m => Item(m.Value));
        }

        /// <summary>"Comp:SteelPlate x120" as "Steel Plate (component) x 120".</summary>
        private static bool TryItemLine(string trimmed, out string itemLine)
        {
            itemLine = null;
            int x = trimmed.LastIndexOf(" x", StringComparison.Ordinal);
            if (x <= 0) return false;
            string key = trimmed.Substring(0, x);
            long n;
            if (key.IndexOf(':') <= 0 || key.IndexOf(' ') >= 0) return false;
            if (!long.TryParse(trimmed.Substring(x + 2), NumberStyles.Integer, CultureInfo.InvariantCulture, out n))
                return false;
            itemLine = Item(key) + " x " + Number(n);
            return true;
        }

        /// <summary>"Line L3 added: L3  rank=0  target=3 ..." as "Line L3 added." The window that
        /// sent the command shows the row itself.</summary>
        private static string CutKeyValueDump(string line)
        {
            int first = -1;
            string[] tokens = line.Split(' ');
            int pos = 0, kv = 0;
            foreach (string t in tokens)
            {
                int eq = t.IndexOf('=');
                if (eq > 0 && eq < t.Length - 1 && t.IndexOf("!", StringComparison.Ordinal) < 0)
                {
                    kv++;
                    if (first < 0) first = pos;
                }
                pos += t.Length + 1;
            }
            if (kv < 2) return line;
            int colon = line.LastIndexOf(": ", first, StringComparison.Ordinal);
            if (colon < 0) return line;
            return line.Substring(0, colon).TrimEnd() + ".";
        }

        private static string ReplaceChatVerbs(string line)
        {
            const string Verb = "!factions";
            int at = line.IndexOf(Verb, StringComparison.Ordinal);
            if (at < 0) return line;
            var sb = new StringBuilder();
            int from = 0;
            while (at >= 0)
            {
                sb.Append(line, from, at - from);
                // The command runs while its words look like command words: lower-case verbs,
                // <placeholders>, [options], ids such as N123 or L3, numbers, a|b alternatives.
                int end = at + Verb.Length;
                var words = new StringBuilder();
                while (end < line.Length && line[end] == ' ')
                {
                    int next = line.IndexOf(' ', end + 1);
                    if (next < 0) next = line.Length;
                    string word = line.Substring(end + 1, next - end - 1);
                    string bare = word.TrimEnd('.', ',', ';', ')');
                    if (bare.Length == 0 || !IsCommandWord(bare) || Array.IndexOf(Prose, bare) >= 0) break;
                    words.Append(words.Length > 0 ? " " : "").Append(bare);
                    end = end + 1 + bare.Length;
                    if (bare.Length != word.Length) break;
                }
                string window = WindowFor(words.ToString());
                string before = sb.ToString().TrimEnd();
                if (before.Length == 0 || before.EndsWith(".", StringComparison.Ordinal))
                    window = char.ToUpperInvariant(window[0]) + window.Substring(1);
                sb.Append(window);
                from = end;
                at = line.IndexOf(Verb, from, StringComparison.Ordinal);
            }
            sb.Append(line, from, line.Length - from);
            return sb.ToString();
        }

        /// <summary>Lower-case words that end a quoted command: the sentence carrying on.</summary>
        private static readonly string[] Prose =
            { "to", "for", "lists", "builds", "stands", "upgrades", "refits", "and", "then", "or", "the", "it", "them", "instead", "with" };

        private static bool IsCommandWord(string w)
        {
            char c = w[0];
            if (c == '<' || c == '[' || c == '`') return true;
            if (char.IsLower(c) || char.IsDigit(c)) return true;
            // An id: one capital and digits (N123, L3, S2).
            if (char.IsUpper(c) && w.Length > 1)
            {
                for (int i = 1; i < w.Length; i++) if (!char.IsDigit(w[i])) return false;
                return true;
            }
            return false;
        }

        private static string WindowFor(string words)
        {
            foreach (string[] pair in ChatVerbWindows)
                if (words.StartsWith(pair[0], StringComparison.Ordinal)
                    && (words.Length == pair[0].Length || words[pair[0].Length] == ' '))
                    return pair[1];
            return "the Factions windows";
        }
    }
}
