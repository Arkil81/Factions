using System.Collections.Generic;
using System.Text;

namespace Factions.Wire
{
    /// <summary>What abandoning one node would take away and leave behind, as numbers. The host fills
    /// it from the model for <c>!factions station abandon</c>; the client fills it from the station
    /// window's snapshot for its confirm box. Both then word it with <see cref="NodeAbandonText"/>.</summary>
    public struct NodeAbandonFacts
    {
        public string NodeId;
        /// <summary>The station's or node's name; empty for one with none.</summary>
        public string Name;
        /// <summary>Whole hulls standing at the node.</summary>
        public int Hulls;
        /// <summary>Damaged hulls waiting for repair at the node.</summary>
        public int DamagedHulls;
        /// <summary>Other nodes the faction holds; below zero when not known.</summary>
        public int OtherNodes;
        /// <summary>Stock units on the node, earmarked ones included.</summary>
        public long StockUnits;
        /// <summary>Stock lines, inventory key and units: at least the largest
        /// <see cref="NodeAbandonText.TopStockShown"/> + 1, in any order.</summary>
        public KeyValuePair<string, long>[] TopStock;
        /// <summary>Installed capabilities, enum name and level, in any order.</summary>
        public KeyValuePair<string, int>[] Capabilities;
        /// <summary>Ship builds on the node's queue.</summary>
        public int Builds;
    }

    /// <summary>
    /// The words of an abandon preview, shared by the chat verb and the station window's confirm so
    /// the two say the same thing. SE-free, C# 7.3, ASCII only.
    /// </summary>
    public static class NodeAbandonText
    {
        /// <summary>How many stock lines the preview names.</summary>
        public const int TopStockShown = 3;

        /// <summary>The facts the station window has for its own node: everything the snapshot
        /// carries, with "where the ships go" unknown when the server sent no node count.</summary>
        public static NodeAbandonFacts FromDetail(WireNodeDetail d)
        {
            var f = new NodeAbandonFacts
            {
                NodeId = d.Id,
                Name = d.HasStation ? d.DisplayName : null,
                DamagedHulls = d.RepairHulls,
                OtherNodes = d.OwnedNodes > 0 ? d.OwnedNodes - 1 : -1,
                Builds = d.Builds == null ? 0 : d.Builds.Length,
            };
            if (d.Ships != null)
                foreach (WireNodeShip ship in d.Ships)
                    if (ship.Ready > 0) f.Hulls += ship.Ready;
            var stock = new List<KeyValuePair<string, long>>();
            if (d.Stock != null)
                foreach (WireNodeStockItem row in d.Stock)
                {
                    long units = row.Quantity + row.Reserved;
                    if (units <= 0) continue;
                    f.StockUnits += units;
                    stock.Add(new KeyValuePair<string, long>(row.Key, units));
                }
            f.TopStock = stock.ToArray();
            var caps = new List<KeyValuePair<string, int>>();
            if (d.Capabilities != null)
                foreach (WireAssetCapability c in d.Capabilities)
                    if (c.Level > 0) caps.Add(new KeyValuePair<string, int>(c.Cap, c.Level));
            f.Capabilities = caps.ToArray();
            return f;
        }

        /// <summary>"Abandon Ironhold (N035)?"</summary>
        public static string Question(NodeAbandonFacts f)
        {
            string id = f.NodeId ?? "";
            if (string.IsNullOrEmpty(f.Name) || string.Equals(f.Name, id, System.StringComparison.OrdinalIgnoreCase))
                return "Abandon " + id + "?";
            return "Abandon " + f.Name + " (" + id + ")?";
        }

        /// <summary>One sentence per consequence: where the node goes, what leaves, what stays, how to
        /// keep the stock, and that nothing comes back.</summary>
        public static List<string> Consequences(NodeAbandonFacts f)
        {
            var lines = new List<string>();
            lines.Add("It goes to UNKN as a derelict anyone may claim, and its station is renamed.");
            lines.Add(HullsLine(f));
            lines.Add(LeftBehindLine(f));
            if (f.StockUnits > 0)
                lines.Add("To keep the stock, take it first: Take in the station window, within 5 km.");
            lines.Add("Nothing is paid back. To get it back you would have to claim it again, like anyone else.");
            return lines;
        }

        /// <summary>The question and every consequence, one per line.</summary>
        public static string Preview(NodeAbandonFacts f)
        {
            var sb = new StringBuilder(Question(f));
            foreach (string line in Consequences(f)) sb.Append('\n').Append(line);
            return sb.ToString();
        }

        internal static string HullsLine(NodeAbandonFacts f)
        {
            int total = f.Hulls + f.DamagedHulls;
            if (total <= 0) return "No ships are parked here, so none leave.";
            string ships = Plural(total, "ship", "ships");
            if (f.OtherNodes == 0)
                return ships + " parked here cannot leave: your faction holds no other node, so they stay with it.";
            string line = ships + " parked here fly to your nearest node they can reach";
            if (f.DamagedHulls > 0)
                line += " (" + (f.DamagedHulls == 1 ? "the damaged one" : "the " + f.DamagedHulls + " damaged ones")
                        + " to a shipyard)";
            return line + ". One that can reach none of your nodes stays with it.";
        }

        internal static string LeftBehindLine(NodeAbandonFacts f)
        {
            var parts = new List<string>();
            if (f.StockUnits > 0)
            {
                string stock = UiText.Number(f.StockUnits) + " stock units";
                if (f.TopStock != null && f.TopStock.Length > 0)
                {
                    var lines = new List<KeyValuePair<string, long>>(f.TopStock);
                    lines.Sort((a, b) =>
                    {
                        int byUnits = b.Value.CompareTo(a.Value);
                        return byUnits != 0 ? byUnits : string.CompareOrdinal(a.Key, b.Key);
                    });
                    var named = new List<string>();
                    for (int i = 0; i < lines.Count && i < TopStockShown; i++)
                        named.Add(UiText.Item(lines[i].Key) + " " + UiText.Number(lines[i].Value));
                    stock += " (" + string.Join(", ", named.ToArray())
                             + (lines.Count > TopStockShown ? ", ..." : "") + ")";
                }
                parts.Add(stock);
            }
            if (f.Capabilities != null && f.Capabilities.Length > 0)
            {
                var sorted = new List<KeyValuePair<string, int>>(f.Capabilities);
                sorted.Sort((a, b) => string.CompareOrdinal(a.Key, b.Key));
                var caps = new List<string>();
                foreach (KeyValuePair<string, int> c in sorted)
                    caps.Add(UiText.Capability(c.Key) + (c.Value > 1 ? " " + c.Value : ""));
                parts.Add("its " + (caps.Count == 1 ? "capability " : "capabilities ") + string.Join(", ", caps.ToArray()));
            }
            if (f.Builds > 0) parts.Add(Plural(f.Builds, "queued build", "queued builds"));
            if (parts.Count == 0) return "Nothing else is left on it.";
            return "Left for the next owner: " + string.Join("; ", parts.ToArray()) + ".";
        }

        private static string Plural(int n, string one, string many)
        {
            return n == 1 ? "1 " + one : UiText.Number(n) + " " + many;
        }
    }
}
