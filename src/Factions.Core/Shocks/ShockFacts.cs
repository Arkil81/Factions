using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// What the shock engine reads about the roster when it chooses (docs/world-shocks.md, Which shock,
    /// and who): each faction's money and node share, its ore ground, its combat hulls, who it borders
    /// and the claimable ground beside it; the role fits; and the targeting exclusions.
    ///
    /// <para>Built on demand from state, one pass over the nodes and one over the roster, only on a beat
    /// whose gates are open or for an operator verb. A pure reader: it writes nothing.</para>
    /// </summary>
    public sealed partial class ShockFacts
    {
        /// <summary>A faction whose treasury is within this many credits of the insolvency floor (or the
        /// floor's own size, when larger) reads as at the floor.</summary>
        public const long NearFloorMinMargin = 10000;

        public readonly DateTime Now;
        public readonly FactionTuning Tuning;
        public readonly WorldModel World;
        private readonly StagnationIndex _index;

        private readonly Dictionary<string, FactionState> _byTag = new Dictionary<string, FactionState>(StringComparer.Ordinal);
        private readonly List<string> _roster = new List<string>();
        private readonly Dictionary<string, int> _nodes = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _oreNodes = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _hulls = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly Dictionary<string, HashSet<string>> _borders = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        private readonly Dictionary<string, int> _contact = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly Dictionary<string, SpatialNode> _openGround = new Dictionary<string, SpatialNode>(StringComparer.Ordinal);
        private readonly Dictionary<string, SpatialNode> _hullNode = new Dictionary<string, SpatialNode>(StringComparer.Ordinal);
        private Dictionary<string, double> _money;
        private int _totalOwned;
        private double _maxDominance;
        private string _dominant;

        private ShockFacts(DateTime now, FactionTuning t, WorldModel world, StagnationIndex index)
        {
            Now = now;
            Tuning = t;
            World = world;
            _index = index;
        }

        /// <summary>Every faction in the roster but UNKN, ordinal order: players and dormant ones included.</summary>
        public IList<string> Roster { get { return _roster.AsReadOnly(); } }

        /// <summary>The faction with the largest money or node share; null with an empty roster.</summary>
        public string Dominant { get { return _dominant; } }

        public int TotalOwnedNodes { get { return _totalOwned; } }

        public static ShockFacts Build(IList<FactionState> states, WorldModel world, FactionTuning t, StagnationIndex index)
        {
            var f = new ShockFacts(world != null ? world.UtcNow : DateTime.MinValue, t, world, index);
            if (states != null)
                foreach (FactionState st in states)
                {
                    if (st == null || string.IsNullOrEmpty(st.Tag) || st.Tag == NeutralFaction.Tag || f._byTag.ContainsKey(st.Tag)) continue;
                    f._byTag[st.Tag] = st;
                    f._roster.Add(st.Tag);
                    f._nodes[st.Tag] = 0;
                    f._oreNodes[st.Tag] = 0;
                    f._hulls[st.Tag] = 0;
                }
            f._roster.Sort(StringComparer.Ordinal);
            var rosterStates = new List<FactionState>();
            foreach (string tag in f._roster) rosterStates.Add(f._byTag[tag]);
            f._money = HoardStrain.Shares(rosterStates, world);
            if (world == null || world.Graph == null || t == null) return f;

            IPrefabCatalogue cat = world.PrefabCatalogue;
            var ids = new List<string>(world.Graph.Nodes.Keys);
            ids.Sort(StringComparer.Ordinal);
            var hullsAt = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (string id in ids)
            {
                SpatialNode n = world.Graph.Nodes[id];
                string owner = n != null ? n.OwnerFactionTag : null;
                if (owner == null || !f._byTag.ContainsKey(owner)) continue;
                f._nodes[owner]++;
                f._totalOwned++;
                if (IsOreGround(n, t)) f._oreNodes[owner]++;
                int h = 0;
                foreach (KeyValuePair<string, int> kv in n.ShipStock)
                    if (kv.Value > 0 && !string.IsNullOrEmpty(kv.Key) && (cat == null || ShipPool.IsCombatSuitable(cat, kv.Key)))
                        h += kv.Value;
                f._hulls[owner] += h;
                int best;
                if (!hullsAt.TryGetValue(owner, out best) || h > best) { hullsAt[owner] = h; f._hullNode[owner] = n; }

                var touched = new HashSet<string>(StringComparer.Ordinal);
                foreach (string nb in n.Neighbors)
                {
                    SpatialNode m;
                    if (nb == null || !world.Graph.Nodes.TryGetValue(nb, out m) || m == null) continue;
                    string other = m.OwnerFactionTag;
                    if (NeutralFaction.IsClaimable(other))
                    {
                        SpatialNode cur;
                        if (IsOreGround(m, t)
                            && (!f._openGround.TryGetValue(owner, out cur) || m.Richness > cur.Richness
                                || (m.Richness == cur.Richness && string.CompareOrdinal(m.Id, cur.Id) < 0)))
                            f._openGround[owner] = m;
                        continue;
                    }
                    if (other == owner || !f._byTag.ContainsKey(other)) continue;
                    HashSet<string> set;
                    if (!f._borders.TryGetValue(owner, out set)) { set = new HashSet<string>(StringComparer.Ordinal); f._borders[owner] = set; }
                    set.Add(other);
                    if (touched.Add(other))
                    {
                        string key = owner + "|" + other;
                        int c;
                        f._contact.TryGetValue(key, out c);
                        f._contact[key] = c + 1;
                    }
                }
            }

            foreach (string tag in f._roster)
            {
                double d = f.Dominance(tag);
                if (d > f._maxDominance || (d == f._maxDominance && f._dominant == null && d > 0))
                {
                    f._maxDominance = d;
                    f._dominant = tag;
                }
            }
            return f;
        }

        /// <summary>True when ore can come out of <paramref name="n"/>'s ground at full hold.</summary>
        public static bool IsOreGround(SpatialNode n, FactionTuning t)
        {
            return Economy.SourceItemYieldAtHold(n, 1.0, 1.0, t, ItemKind.Ore) > 0
                || Economy.SourceItemYieldAtHold(n, 1.0, 1.0, t, ItemKind.RareOre) > 0;
        }

        /// <summary>Ore and rare-ore units per hour <paramref name="n"/> yields for its owner now.</summary>
        public double OrePerHour(SpatialNode n)
        {
            if (n == null || Tuning == null || Tuning.EconomyIntervalSeconds <= 0) return 0;
            // Open ground is read as a claimant would hold it: full hold, uncontested.
            bool open = NeutralFaction.IsClaimable(n.OwnerFactionTag);
            double hold = open ? 1.0 : n.HoldStrength;
            double control = open || World == null || World.Influence == null ? 1.0 : World.Influence.ControlAt(n.Id, n.OwnerFactionTag);
            long perQuantum = Economy.SourceItemYieldAtHold(n, hold, control, Tuning, ItemKind.Ore)
                            + Economy.SourceItemYieldAtHold(n, hold, control, Tuning, ItemKind.RareOre);
            return perQuantum * 3600.0 / Tuning.EconomyIntervalSeconds;
        }

        // ---- per-faction reads ----

        public FactionState State(string tag)
        {
            FactionState st;
            return tag != null && _byTag.TryGetValue(tag, out st) ? st : null;
        }

        public bool InRoster(string tag) { return tag != null && _byTag.ContainsKey(tag); }

        public int Nodes(string tag) { int n; return tag != null && _nodes.TryGetValue(tag, out n) ? n : 0; }

        public int OreNodes(string tag) { int n; return tag != null && _oreNodes.TryGetValue(tag, out n) ? n : 0; }

        public int Hulls(string tag) { int n; return tag != null && _hulls.TryGetValue(tag, out n) ? n : 0; }

        public double MoneyShare(string tag) { double v; return tag != null && _money != null && _money.TryGetValue(tag, out v) ? v : 0; }

        public double NodeShare(string tag) { return _totalOwned > 0 ? Nodes(tag) / (double)_totalOwned : 0; }

        /// <summary>The larger of the money and node shares.</summary>
        public double Dominance(string tag) { return Math.Max(MoneyShare(tag), NodeShare(tag)); }

        /// <summary>Factions <paramref name="tag"/> shares a graph edge with, ordinal order.</summary>
        public List<string> Borders(string tag)
        {
            var list = new List<string>();
            HashSet<string> set;
            if (tag != null && _borders.TryGetValue(tag, out set)) list.AddRange(set);
            list.Sort(StringComparer.Ordinal);
            return list;
        }

        public bool Borders(string a, string b)
        {
            HashSet<string> set;
            return a != null && b != null && _borders.TryGetValue(a, out set) && set.Contains(b);
        }

        /// <summary>The share of <paramref name="a"/>'s nodes with an edge to a node of <paramref name="b"/>.</summary>
        public double Contact(string a, string b)
        {
            int c, n = Nodes(a);
            return n > 0 && _contact.TryGetValue(a + "|" + b, out c) ? Math.Min(1.0, c / (double)n) : 0;
        }

        /// <summary>The richest claimable ore node beside <paramref name="tag"/>'s ground; null when none.</summary>
        public SpatialNode OpenGround(string tag)
        {
            SpatialNode n;
            return tag != null && _openGround.TryGetValue(tag, out n) ? n : null;
        }

        /// <summary>The node of <paramref name="tag"/> with the most combat hulls (the first by id among
        /// equals); where a fleet grant lands.</summary>
        public SpatialNode HullNode(string tag)
        {
            SpatialNode n;
            return tag != null && _hullNode.TryGetValue(tag, out n) ? n : null;
        }

        public bool IsDormant(string tag)
        {
            FactionState st = State(tag);
            return st == null || FactionLifecycle.IsDormant(st, Now);
        }

        public bool IsPlayer(string tag) { FactionState st = State(tag); return st != null && st.IsPlayerFaction; }

        public bool IsImplacable(string tag) { FactionState st = State(tag); return st != null && Personalities.IsImplacable(st.PersonalityId); }

        /// <summary>True when the faction's treasury is at or near the insolvency floor.</summary>
        public bool AtFloor(string tag)
        {
            if (World == null || Tuning == null) return false;
            long floor = Tuning.InsolvencyFloor;
            long margin = Math.Max(NearFloorMinMargin, Math.Abs(floor));
            return World.GetTreasury(tag) <= floor + margin;
        }

        /// <summary>The standing <paramref name="from"/> holds toward <paramref name="toward"/>; 0 when unset.</summary>
        public double Standing(string from, string toward)
        {
            FactionState st = State(from);
            double v;
            return st != null && toward != null && st.Relations.TryGetValue(toward, out v) ? v : 0.0;
        }

        /// <summary>Awake NPC factions: the population medians and ranks are taken over.</summary>
        public List<string> AwakeNpcs()
        {
            var list = new List<string>();
            foreach (string tag in _roster)
                if (!IsDormant(tag) && !IsPlayer(tag)) list.Add(tag);
            return list;
        }

        /// <summary>The median money share over <see cref="AwakeNpcs"/>.</summary>
        public double MedianMoneyShare()
        {
            var v = new List<double>();
            foreach (string tag in AwakeNpcs()) v.Add(MoneyShare(tag));
            return Median(v);
        }

        /// <summary>The median owned-node count over <see cref="AwakeNpcs"/>.</summary>
        public double MedianNodes()
        {
            var v = new List<double>();
            foreach (string tag in AwakeNpcs()) v.Add(Nodes(tag));
            return Median(v);
        }

        /// <summary>The median combat-hull count over <see cref="AwakeNpcs"/>: the roster's median fleet strength.</summary>
        public double MedianHulls()
        {
            var v = new List<double>();
            foreach (string tag in AwakeNpcs()) v.Add(Hulls(tag));
            return Median(v);
        }

        /// <summary>
        /// The most hulls a fleet grant may give <paramref name="tag"/>: up to
        /// <see cref="FactionTuning.ShockFleetGrantToMedian"/> of the roster's median hull count, never past
        /// it, and at most <see cref="FactionTuning.ShockFleetGrantMaxHulls"/>. 0 when the recipient is
        /// already at or above that line.
        /// </summary>
        public int FleetGrantCeiling(string tag, out int have, out double median)
        {
            have = Hulls(tag);
            median = MedianHulls();
            if (Tuning == null) return 0;
            int line = (int)Math.Floor(median * Math.Max(0.0, Tuning.ShockFleetGrantToMedian) + 1e-9);
            int room = line - have;
            return Math.Max(0, Math.Min(Math.Max(0, Tuning.ShockFleetGrantMaxHulls), room));
        }

        /// <summary>Where a faction holding <paramref name="hulls"/> would rank among the awake NPCs
        /// (1 = most), <paramref name="tag"/> itself counted at that value.</summary>
        public int HullRank(string tag, int hulls)
        {
            int rank = 1;
            foreach (string other in AwakeNpcs())
                if (other != tag && Hulls(other) > hulls) rank++;
            return rank;
        }

        public static double Median(List<double> v)
        {
            if (v == null || v.Count == 0) return 0;
            v.Sort();
            int m = v.Count / 2;
            return v.Count % 2 == 1 ? v[m] : (v[m - 1] + v[m]) / 2.0;
        }

        // ---- roles ----

        /// <summary>How well <paramref name="tag"/> fills <paramref name="role"/>, 0..1 (docs/world-shocks.md,
        /// the role table). 0 means it does not fill it at all.</summary>
        public double Fit(ShockRole role, string tag)
        {
            if (!InRoster(tag)) return 0;
            switch (role)
            {
                case ShockRole.World:
                    return 0;
                case ShockRole.Dominant:
                    return _maxDominance > 0 ? Dominance(tag) / _maxDominance : 0;
                case ShockRole.Weak:
                    return Weakness(tag);
                case ShockRole.Stagnant:
                {
                    double? s = _index != null ? _index.DecisionStillness(tag) : null;
                    return s.HasValue ? Clamp01(s.Value) : 0;
                }
                case ShockRole.Challenger:
                    if (_dominant == null || tag == _dominant || !Borders(tag, _dominant)) return 0;
                    return Weakness(tag) * (0.5 + 0.5 * Contact(tag, _dominant));
                case ShockRole.Fringe:
                {
                    List<string> others = AwakeNpcs();
                    others.Remove(tag);
                    if (others.Count == 0) return 0;
                    int neighbours = 0, cold = 0;
                    foreach (string o in others)
                    {
                        if (Borders(tag, o)) neighbours++;
                        if (Standing(o, tag) < 0) cold++;
                    }
                    double isolation = 1.0 - neighbours / (double)others.Count;
                    double coldness = cold / (double)others.Count;
                    return isolation * (0.25 + 0.75 * coldness);
                }
                case ShockRole.Pirates:
                {
                    FactionState st = State(tag);
                    if (st == null || Tuning == null) return 0;
                    if (!Resurgence.IsResurgent(tag, Tuning) && !Personalities.HuntsFleets(st.PersonalityId)) return 0;
                    return 0.2 + 0.8 * Resurgence.BeatDown(Nodes(tag), Tuning);
                }
                default:
                    return 0;
            }
        }

        /// <summary>The best fit over a definition's role and its alternative roles.</summary>
        public double Fit(ShockDefinition d, string tag)
        {
            if (d == null) return 0;
            double best = Fit(d.Role, tag);
            if (d.AltRoles != null)
                foreach (ShockRole r in d.AltRoles) best = Math.Max(best, Fit(r, tag));
            return best;
        }

        private double Weakness(string tag)
        {
            if (_maxDominance <= 0) return 0;
            return Clamp01(1.0 - Dominance(tag) / _maxDominance);
        }

        // ---- exclusions ----

        /// <summary>
        /// Why <paramref name="tag"/> may not be the target of <paramref name="d"/>, or null when it may
        /// (docs/world-shocks.md, the exclusion lists). Every targeted kind excludes UNKN, a faction
        /// outside the roster, a dormant one, and a player faction unless the kind is an ore windfall
        /// (<see cref="ShockDefinition.IsOreWindfall"/>). A harmful kind also excludes an
        /// implacable faction for anything political, one at the insolvency floor and one holding
        /// <see cref="FactionTuning.ShockMinNodes"/> nodes or fewer. A windfall never empowers an
        /// implacable faction; a grant needs a node to land at.
        /// </summary>
        public string Exclusion(ShockDefinition d, string tag)
        {
            if (d == null) return "undefined";
            if (tag == null || tag == NeutralFaction.Tag || !InRoster(tag)) return "unknown";
            if (IsPlayer(tag) && !d.IsOreWindfall) return "player";
            if (IsDormant(tag)) return "dormant";
            if (d.Axis == ShockAxis.Harm)
            {
                if (d.Domain == ShockDomain.Political && IsImplacable(tag)) return "implacable";
                if (AtFloor(tag)) return "at_floor";
                if (Tuning != null && Nodes(tag) <= Tuning.ShockMinNodes) return "min_nodes";
            }
            else if (d.Axis == ShockAxis.Windfall)
            {
                if (IsImplacable(tag)) return "implacable";
                if (d.EffectClass == ShockEffectClass.Grants && Nodes(tag) == 0) return "no_node";
            }
            return null;
        }

        /// <summary>True when <paramref name="tag"/> may be named as a further party of a political
        /// shock: an awake NPC faction in the roster that is not implacable.</summary>
        public bool IsPartner(string tag)
        {
            return InRoster(tag) && tag != NeutralFaction.Tag && !IsPlayer(tag) && !IsDormant(tag) && !IsImplacable(tag);
        }

        private static double Clamp01(double v) { return v < 0 ? 0 : v > 1 ? 1 : v; }
    }
}
