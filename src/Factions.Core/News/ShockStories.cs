using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Factions.Core
{
    /// <summary>Whose side a shock's headline is told from, for the voice: a windfall is told by its
    /// recipient, a harm by the faction it hits. A world-wide or many-sided shock stays on the wire.</summary>
    public enum ShockStorySide : byte
    {
        World = 0,
        Harm = 1,
        Windfall = 2,
        /// <summary>Several factions affected in different ways (a realignment, a defection), or a kind
        /// that is neither (a succession).</summary>
        Mixed = 3,
    }

    /// <summary>
    /// Turns a <see cref="ShockNotice"/> into the <see cref="NewsCandidate"/> the news desk takes through
    /// <see cref="NewsDesk.Submit"/> (docs/world-shocks.md, Reporting through the news desk). The caller of
    /// the shock engine, host or Sim, does the routing: the engine never sees the desk, and the desk never
    /// sees the engine, only the candidate.
    ///
    /// <list type="bullet">
    /// <item>Brewing: <see cref="NewsArchetype.ShockWarning"/>, an event, not major. A kind told without
    /// warning (<see cref="IsAnnounced"/> false) makes none.</item>
    /// <item>Onset: <see cref="NewsArchetype.ShockBegins"/>, an event, major.</item>
    /// <item>Ended after its onset: <see cref="NewsArchetype.ShockEnds"/>, resolved, whatever ended it; the
    /// wording holds for an expiry, a breaker and a cancel alike.</item>
    /// <item>Ended without beginning: <see cref="NewsArchetype.ShockWarning"/> as a contradiction, the
    /// warning called off, for an announced kind only.</item>
    /// </list>
    ///
    /// <para>The stage is the kind's byte value. Subjects are the notice's first
    /// <see cref="Arity"/> factions; slots are words only (a commodity's name), never a figure, a node id
    /// or a place. The shock's id, kind, phase and reason go in the operator-only
    /// <see cref="NewsCandidate.Fact"/>.</para>
    /// </summary>
    public static class ShockStories
    {
        /// <summary>The <see cref="NewsCandidate.Origin"/> of every shock candidate.</summary>
        public const string Origin = "shock";

        /// <summary>The commodity slot of a commodity shock's rows.</summary>
        public const string CommoditySlot = "commodity";

        private struct Spec
        {
            public int Arity;
            public ShockStorySide Side;
            public bool Announced;
            public bool NamesCommodity;

            public Spec(int arity, ShockStorySide side, bool announced, bool namesCommodity)
            {
                Arity = arity;
                Side = side;
                Announced = announced;
                NamesCommodity = namesCommodity;
            }
        }

        private static readonly Dictionary<ShockKind, Spec> Specs = BuildSpecs();

        private static Dictionary<ShockKind, Spec> BuildSpecs()
        {
            const ShockStorySide W = ShockStorySide.World, H = ShockStorySide.Harm,
                                 G = ShockStorySide.Windfall, M = ShockStorySide.Mixed;
            return new Dictionary<ShockKind, Spec>
            {
                { ShockKind.OreStrike, new Spec(1, G, true, false) },
                { ShockKind.OreBust, new Spec(1, H, true, false) },
                { ShockKind.CommodityBoom, new Spec(0, W, true, true) },
                { ShockKind.CommodityGlut, new Spec(0, W, true, true) },
                { ShockKind.CreditCrunch, new Spec(0, W, true, false) },
                { ShockKind.EasyMoney, new Spec(0, W, true, false) },
                { ShockKind.TradeRouteDisruption, new Spec(0, W, true, false) },
                { ShockKind.TechBreakthrough, new Spec(1, G, true, false) },
                { ShockKind.CashWindfall, new Spec(1, G, true, false) },

                { ShockKind.DiplomaticIncident, new Spec(2, H, true, false) },
                { ShockKind.Rapprochement, new Spec(2, G, true, false) },
                // The target only: the bloc behind the movement may be most of the roster.
                { ShockKind.IdeologicalMovement, new Spec(1, H, true, false) },
                // The target, the neighbour it warms to, the one it sours on.
                { ShockKind.AllianceRealignment, new Spec(3, M, true, false) },
                // Political upheavals that come without warning (open question 4).
                { ShockKind.Succession, new Spec(1, M, false, false) },
                { ShockKind.Unrest, new Spec(1, H, true, false) },
                { ShockKind.Secession, new Spec(1, H, false, false) },
                { ShockKind.FleetWindfall, new Spec(1, G, true, false) },
                // The faction losing the ground, the one gaining it.
                { ShockKind.Defector, new Spec(2, M, false, false) },
                { ShockKind.AllianceInTheLap, new Spec(2, G, true, false) },
                { ShockKind.MassMutiny, new Spec(1, H, true, false) },

                { ShockKind.SolarStorm, new Spec(0, W, true, false) },
                { ShockKind.Blight, new Spec(0, W, true, false) },
                { ShockKind.MeteorShower, new Spec(0, W, true, false) },
                // The challenger the anomaly lies near; the node itself is never named.
                { ShockKind.Anomaly, new Spec(1, G, true, false) },
            };
        }

        /// <summary>True when the kind has a news row: every named kind but <see cref="ShockKind.None"/>.</summary>
        public static bool IsReported(ShockKind kind) { return Specs.ContainsKey(kind); }

        /// <summary>The kinds with a news row, in kind order.</summary>
        public static List<ShockKind> ReportedKinds()
        {
            var list = new List<ShockKind>(Specs.Keys);
            list.Sort((a, b) => ((byte)a).CompareTo((byte)b));
            return list;
        }

        /// <summary>How many subject tags the kind's headlines name; 0 for a world-wide kind and for one
        /// with no news row.</summary>
        public static int Arity(ShockKind kind)
        {
            Spec s;
            return Specs.TryGetValue(kind, out s) ? s.Arity : 0;
        }

        /// <summary>Whose side the kind's onset is told from.</summary>
        public static ShockStorySide SideOf(ShockKind kind)
        {
            Spec s;
            return Specs.TryGetValue(kind, out s) ? s.Side : ShockStorySide.World;
        }

        /// <summary>The side of the kind whose byte value is <paramref name="stage"/>; world for a stage
        /// outside the byte range.</summary>
        public static ShockStorySide SideOf(int stage)
        {
            return stage < 0 || stage > byte.MaxValue ? ShockStorySide.World : SideOf((ShockKind)(byte)stage);
        }

        /// <summary>True when the kind is foreshadowed in the news: its brewing notice publishes a lead.
        /// False for the political upheavals that come without warning, whatever lead the engine gives
        /// them.</summary>
        public static bool IsAnnounced(ShockKind kind)
        {
            Spec s;
            return Specs.TryGetValue(kind, out s) && s.Announced;
        }

        /// <summary>True when the kind's headlines name a commodity (<see cref="CommoditySlot"/>).</summary>
        public static bool NamesCommodity(ShockKind kind)
        {
            Spec s;
            return Specs.TryGetValue(kind, out s) && s.NamesCommodity;
        }

        /// <summary>The story key segment for a shock kind: <c>ore-strike</c>, <c>credit-crunch</c>; the
        /// stage number for a value that names no kind.</summary>
        public static string KindKey(int stage)
        {
            if (stage < 0 || stage > byte.MaxValue || !Enum.IsDefined(typeof(ShockKind), (byte)stage))
                return stage.ToString(CultureInfo.InvariantCulture);
            string name = ((ShockKind)(byte)stage).ToString();
            var sb = new StringBuilder(name.Length + 4);
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                if (char.IsUpper(c) && i > 0) sb.Append('-');
                sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }

        /// <summary>
        /// The candidate for <paramref name="notice"/>, or null when the notice is not news: a brewing
        /// notice of an unannounced kind, the end of an unannounced kind that never began, a kind with no
        /// news row, fewer subjects than the kind's headlines name, or a commodity shock whose commodity
        /// has no word. <paramref name="states"/> marks a player faction among the subjects; null for none.
        /// </summary>
        public static NewsCandidate FromNotice(ShockNotice notice, IList<FactionState> states)
        {
            if (notice == null) return null;
            Spec spec;
            if (!Specs.TryGetValue(notice.Kind, out spec)) return null;
            string[] given = notice.Subjects ?? new string[0];
            if (given.Length < spec.Arity) return null;
            var subjects = new string[spec.Arity];
            for (int i = 0; i < spec.Arity; i++)
            {
                if (string.IsNullOrEmpty(given[i])) return null;
                subjects[i] = given[i];
            }

            var c = new NewsCandidate
            {
                Stage = (byte)notice.Kind,
                Subjects = subjects,
                Origin = Origin,
                Fact = "shock=" + notice.ShockId.ToString(CultureInfo.InvariantCulture)
                       + " kind=" + notice.Kind
                       + " phase=" + notice.Phase
                       + (notice.Reason != null ? " reason=" + notice.Reason : "")
                       + (given.Length > 0 ? " subjects=" + string.Join(",", given) : ""),
            };
            switch (notice.Phase)
            {
                case ShockPhase.Brewing:
                    if (!spec.Announced) return null;
                    c.Archetype = NewsArchetype.ShockWarning;
                    c.Kind = NewsCandidateKind.Event;
                    c.Magnitude = 0.8;
                    break;
                case ShockPhase.Ramp:
                    c.Archetype = NewsArchetype.ShockBegins;
                    c.Kind = NewsCandidateKind.Event;
                    c.Magnitude = 1.0;
                    c.Major = true;
                    break;
                case ShockPhase.Ended:
                    if (notice.Began)
                    {
                        c.Archetype = NewsArchetype.ShockEnds;
                        c.Kind = NewsCandidateKind.Resolved;
                    }
                    else
                    {
                        if (!spec.Announced) return null;   // nothing was told, so nothing is called off
                        c.Archetype = NewsArchetype.ShockWarning;
                        c.Kind = NewsCandidateKind.Contradiction;
                    }
                    c.Magnitude = 0.8;
                    break;
                default:
                    return null;
            }

            if (spec.NamesCommodity)
            {
                string word = notice.Scope.Kind == ShockScopeKind.Item ? CommodityWord(notice.Scope.A) : null;
                if (word == null) return null;
                c.WithSlot(CommoditySlot, word);
            }

            if (states != null)
                for (int i = 0; i < states.Count; i++)
                {
                    FactionState s = states[i];
                    if (s == null || !s.IsPlayerFaction) continue;
                    for (int j = 0; j < subjects.Length; j++)
                        if (string.Equals(s.Tag, subjects[j], StringComparison.OrdinalIgnoreCase)) c.NamesPlayerFaction = true;
                }
            return c;
        }

        /// <summary>Submits the candidate of every notice that is news to <paramref name="desk"/>. Returns
        /// how many it submitted.</summary>
        public static int Submit(NewsDesk desk, IEnumerable<ShockNotice> notices, IList<FactionState> states)
        {
            if (desk == null || notices == null) return 0;
            int n = 0;
            foreach (ShockNotice notice in notices)
            {
                NewsCandidate c = FromNotice(notice, states);
                if (c == null) continue;
                desk.Submit(c);
                n++;
            }
            return n;
        }

        /// <summary>
        /// A commodity's name in words from its item key: <c>Ore/Iron</c> is <c>iron ore</c>,
        /// <c>Ingot/Iron</c> <c>iron ingots</c>, <c>Component/SteelPlate</c> <c>steel plate</c>. Null for a
        /// key with no letters, or one whose name carries a digit (a headline never does).
        /// </summary>
        public static string CommodityWord(string itemKey)
        {
            if (string.IsNullOrEmpty(itemKey)) return null;
            int slash = itemKey.LastIndexOf('/');
            string type = slash > 0 ? itemKey.Substring(0, slash) : "";
            string sub = slash >= 0 ? itemKey.Substring(slash + 1) : itemKey;
            int typeSlash = type.LastIndexOf('/');
            if (typeSlash >= 0) type = type.Substring(typeSlash + 1);
            if (type.StartsWith("MyObjectBuilder_", StringComparison.Ordinal)) type = type.Substring("MyObjectBuilder_".Length);

            var sb = new StringBuilder(sub.Length + 8);
            for (int i = 0; i < sub.Length; i++)
            {
                char ch = sub[i];
                if (char.IsDigit(ch)) return null;
                if (ch == '_' || ch == '-' || ch == ' ')
                {
                    if (sb.Length > 0 && sb[sb.Length - 1] != ' ') sb.Append(' ');
                    continue;
                }
                if (!char.IsLetter(ch)) continue;
                if (char.IsUpper(ch) && i > 0 && char.IsLower(sub[i - 1]) && sb.Length > 0 && sb[sb.Length - 1] != ' ')
                    sb.Append(' ');
                sb.Append(char.ToLowerInvariant(ch));
            }
            string word = sb.ToString().Trim();
            if (word.Length == 0) return null;
            if (string.Equals(type, "Ore", StringComparison.OrdinalIgnoreCase) && !word.EndsWith("ice", StringComparison.Ordinal)
                && !word.EndsWith("stone", StringComparison.Ordinal) && !word.EndsWith("scrap", StringComparison.Ordinal))
                return word + " ore";
            if (string.Equals(type, "Ingot", StringComparison.OrdinalIgnoreCase)) return word + " ingots";
            return word;
        }
    }
}
