using System;
using System.Globalization;
using System.Xml.Linq;

namespace Factions.Core
{
    /// <summary>
    /// The NPC-shield settings of the NE Shields mod (Workshop 3651874886), read from its world-storage
    /// <c>NE_Shield_Config.xml</c> (FAC-678). The mod owns the file; Factions only reads it, to report it at
    /// session load and to size shields in unwatched fights.
    ///
    /// <para>An element absent from the file takes the mod's default, as its XML serializer does. The
    /// effective getters apply the mod's own rules: chance clamped to 0..1, a multiplier that is not above 0
    /// read as 0.5.</para>
    /// </summary>
    public sealed class NeShieldsConfig
    {
        public const string FileName = "NE_Shield_Config.xml";
        public const ulong WorkshopId = 3651874886UL;

        public bool NpcShieldsEnabled;
        public double NpcShieldChance = 0.75;
        public double NpcShieldHpMultiplier = 0.5;
        public int NpcShieldMinBlocks = 30;
        public string NpcShieldExcludeFactions = "";
        public bool ShellIntercept = true;
        public double OverheatCapacity = 10000;
        public int OverheatScaleStartBlocks = 5000;
        public int OverheatScaleFullBlocks = 15000;
        public double OverheatMaxScale = 2.0;

        /// <summary>The overheat a grid of <paramref name="blockCount"/> blocks holds: the base capacity, scaled
        /// linearly from 1 at the start block count to the maximum scale at the full one. Invalid scaling
        /// settings read as 5000 / 15000 / 2, as the mod reads them.</summary>
        public double OverheatCapacityFor(int blockCount)
        {
            double start = OverheatScaleStartBlocks, full = OverheatScaleFullBlocks, max = OverheatMaxScale;
            if (start < 0 || full <= start || double.IsNaN(max) || max < 1) { start = 5000; full = 15000; max = 2.0; }
            double scale = blockCount <= start ? 1.0
                : blockCount >= full ? max
                : 1.0 + (max - 1.0) * ((blockCount - start) / (full - start));
            return OverheatCapacity * scale;
        }

        public double EffectiveChance
        {
            get
            {
                if (double.IsNaN(NpcShieldChance)) return 0.75;
                return Math.Max(0.0, Math.Min(1.0, NpcShieldChance));
            }
        }

        public double EffectiveHpMultiplier
        {
            get { return double.IsNaN(NpcShieldHpMultiplier) || NpcShieldHpMultiplier <= 0 ? 0.5 : NpcShieldHpMultiplier; }
        }

        /// <summary>The excluded faction tags, trimmed, empty entries dropped.</summary>
        public string[] ExcludedTags
        {
            get
            {
                string[] parts = (NpcShieldExcludeFactions ?? "").Split(',');
                var list = new System.Collections.Generic.List<string>();
                foreach (string p in parts)
                {
                    string t = p.Trim();
                    if (t.Length > 0) list.Add(t);
                }
                return list.ToArray();
            }
        }

        /// <summary>Parses the file's text. Null when it is not a <c>ShieldConfig</c> document or a
        /// present value does not parse, which is also when the mod falls back to its defaults.</summary>
        public static NeShieldsConfig Parse(string xml)
        {
            if (string.IsNullOrEmpty(xml)) return null;
            XElement root;
            try { root = XDocument.Parse(xml).Root; }
            catch (Exception) { return null; }
            if (root == null || root.Name.LocalName != "ShieldConfig") return null;

            var c = new NeShieldsConfig();
            try
            {
                c.NpcShieldsEnabled = Bool(root, "NpcShieldsEnabled", c.NpcShieldsEnabled);
                c.NpcShieldChance = Number(root, "NpcShieldChance", c.NpcShieldChance);
                c.NpcShieldHpMultiplier = Number(root, "NpcShieldHpMultiplier", c.NpcShieldHpMultiplier);
                c.NpcShieldMinBlocks = (int)Number(root, "NpcShieldMinBlocks", c.NpcShieldMinBlocks);
                XElement ex = root.Element("NpcShieldExcludeFactions");
                if (ex != null) c.NpcShieldExcludeFactions = ex.Value;
                c.ShellIntercept = Bool(root, "ShellIntercept", c.ShellIntercept);
                c.OverheatCapacity = Number(root, "OverheatCapacity", c.OverheatCapacity);
                c.OverheatScaleStartBlocks = (int)Number(root, "OverheatScaleStartBlocks", c.OverheatScaleStartBlocks);
                c.OverheatScaleFullBlocks = (int)Number(root, "OverheatScaleFullBlocks", c.OverheatScaleFullBlocks);
                c.OverheatMaxScale = Number(root, "OverheatMaxScale", c.OverheatMaxScale);
            }
            catch (FormatException) { return null; }
            return c;
        }

        /// <summary>One line for the session-load log.</summary>
        public string Describe()
        {
            string[] tags = ExcludedTags;
            return "npcShields=" + (NpcShieldsEnabled ? "on" : "off")
                   + " chance=" + EffectiveChance.ToString("0.##", CultureInfo.InvariantCulture)
                   + " hpMultiplier=" + EffectiveHpMultiplier.ToString("0.##", CultureInfo.InvariantCulture)
                   + " minBlocks=" + NpcShieldMinBlocks
                   + " exclude=" + (tags.Length == 0 ? "-" : string.Join(",", tags))
                   + " shellIntercept=" + (ShellIntercept ? "on" : "off");
        }

        private static bool Bool(XElement root, string name, bool fallback)
        {
            XElement e = root.Element(name);
            if (e == null) return fallback;
            string v = e.Value.Trim();
            if (v == "true" || v == "1") return true;
            if (v == "false" || v == "0") return false;
            throw new FormatException(name);
        }

        private static double Number(XElement root, string name, double fallback)
        {
            XElement e = root.Element(name);
            if (e == null) return fallback;
            double v;
            if (!double.TryParse(e.Value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out v))
                throw new FormatException(name);
            return v;
        }
    }
}
