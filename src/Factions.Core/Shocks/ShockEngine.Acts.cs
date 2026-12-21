using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>One act the last step performed, for the host to mirror on the SE side (a station's
    /// registration and name follow its node).</summary>
    public sealed class ShockActRecord
    {
        public long ShockId;
        /// <summary><see cref="ShockEngine.SecedeAct"/>, <see cref="ShockEngine.DefectAct"/>,
        /// <see cref="ShockEngine.MutinyAct"/> or <see cref="ShockEngine.SettleAct"/>.</summary>
        public string Act;
        /// <summary>The node handed over; null for a settled trait.</summary>
        public string NodeId;
        public string From;
        public string To;
    }

    /// <summary>
    /// Acts (docs/world-shocks.md, Acts): one-time permanent changes, each through a path the simulation
    /// already uses on itself. A secession hands its nodes to UNKN through
    /// <see cref="WorldModel.Withdraw(FactionState, string)"/>, the abandonment path, so the node lands in
    /// <see cref="WorldModel.RecentAbandonments"/> and <see cref="Resurgence"/> may turn it pirate. A
    /// defector moves one node through <see cref="WorldModel.CaptureNode"/>, the hulls parked at it with
    /// it. A mass mutiny turns a share of a large faction's stations over to the resurgent faction through
    /// <see cref="WorldModel.TurnNodeOverWithGarrison"/>. A succession whose interregnum reaches its decay settles its trait shift as a permanent offset
    /// (<see cref="WorldModifiers.Settled"/>), which <see cref="EffectivePersonality"/> applies from then on.
    ///
    /// <para><b>Only when armed, exactly once.</b> An act is performed only by a live shock while acts are
    /// armed (<see cref="IsDryFor"/>). Its id is recorded on the shock (<see cref="ShockActiveDoc.Acts"/>)
    /// before it is performed, in the same step, and a shock that holds a recorded act never performs that
    /// act again, across restarts included. Nothing an act did is undone by a disarm or a cancel.</para>
    ///
    /// <para><b>Bounds.</b> Never a player faction, on either side. Never a capital. Never below
    /// <see cref="FactionTuning.ShockMinNodes"/> nodes. At most <see cref="ShockDefinitions.SecessionMaxNodes"/>
    /// nodes per secession, one per defector, and <see cref="ShockDefinitions.MutinyMaxShare"/> of the
    /// faction's stations per mutiny.</para>
    /// </summary>
    public sealed partial class ShockEngine
    {
        /// <summary>The act a secession records, per node: <c>secede:&lt;node&gt;</c>.</summary>
        public const string SecedeAct = "secede";
        /// <summary>The act a defector records: <c>defect:&lt;node&gt;</c>.</summary>
        public const string DefectAct = "defect";
        /// <summary>The act a mass mutiny records, per node: <c>mutiny:&lt;node&gt;</c>.</summary>
        public const string MutinyAct = "mutiny";
        /// <summary>The act a succession records when its trait settles: <c>settle:&lt;trait&gt;</c>.</summary>
        public const string SettleAct = "settle";

        private readonly List<ShockActRecord> _lastActs = new List<ShockActRecord>();

        /// <summary>Acts the last <see cref="Step"/> (or <see cref="Force"/>) performed, in order.</summary>
        public IList<ShockActRecord> LastActs { get { return _lastActs.AsReadOnly(); } }

        /// <summary>The settled offset on <paramref name="trait"/> of <paramref name="tag"/>; 0 when none.</summary>
        public double SettledOffset(string tag, PersonalityTrait trait) { return _modifiers.Settled(tag, trait); }

        private static string ActOf(ShockDefinition d)
        {
            return d.Kind == ShockKind.Defector ? DefectAct : d.Kind == ShockKind.MassMutiny ? MutinyAct : SecedeAct;
        }

        /// <summary>True when <paramref name="a"/> holds a recorded act of <paramref name="act"/>.</summary>
        private static bool HasAct(ShockActiveDoc a, string act)
        {
            if (a == null || a.Acts == null) return false;
            string prefix = act + ":";
            foreach (string id in a.Acts) if (id != null && id.StartsWith(prefix, StringComparison.Ordinal)) return true;
            return false;
        }

        private void RecordAct(ShockActiveDoc a, string id)
        {
            if (a.Acts == null) a.Acts = new List<string>();
            a.Acts.Add(id);
            _revision++;
        }

        private static string Target(ShockActiveDoc a)
        {
            return a.Subjects != null && a.Subjects.Length > 0 ? a.Subjects[0] : null;
        }

        /// <summary>True when <paramref name="a"/> is a live node act, acts are armed, and it holds no
        /// recorded act yet.</summary>
        private bool ActOwed(ShockActiveDoc a, ShockDefinition d)
        {
            return d.EffectClass == ShockEffectClass.Acts && !a.Dry && !IsDryFor(ShockEffectClass.Acts)
                   && !HasAct(a, ActOf(d));
        }

        // ---- projection ----

        /// <summary>
        /// An act's first-order projection, read off state at onset: the nodes a secession, a defector or a
        /// mutiny would hand over and to whom, the garrison a mutiny takes along, and, for a succession, the value its trait would settle at.
        /// </summary>
        private void ProjectActs(ShockActiveDoc a, ShockDefinition d, ShockFacts f)
        {
            ShockProjectionDoc p = a.Projection;
            p.ActNodes = null;
            p.ActTo = null;
            p.SettleValue = null;
            p.ActHulls = 0;
            p.ActDps = 0;
            p.ActMagazines = 0;
            string target = Target(a);
            if (target == null) return;
            if (d.Kind == ShockKind.Secession)
            {
                p.Seceding = 0;
                int k = ShockDefinitions.SecessionCount(f, target, a.Magnitude);
                List<SpatialNode> nodes = f.ActNodes(target);
                var ids = new List<string>();
                for (int i = 0; i < k && i < nodes.Count; i++) ids.Add(nodes[i].Id);
                p.ActNodes = ids.Count > 0 ? ids : null;
                p.ActTo = NeutralFaction.Tag;
                p.Seceding = ids.Count;
                p.Nodes = ids.Count;
            }
            else if (d.Kind == ShockKind.Defector)
            {
                string to = a.Subjects.Length > 1 ? a.Subjects[1] : null;
                SpatialNode n = to != null && f.NodesAboveFloor(target) > 0 ? f.DefectorNode(target, to) : null;
                p.ActTo = to;
                if (n != null)
                {
                    p.ActNodes = new List<string> { n.Id };
                    p.Nodes = 1;
                }
            }
            else if (d.Kind == ShockKind.MassMutiny)
            {
                int k = ShockDefinitions.MutinyCount(f, target, a.Magnitude);
                List<SpatialNode> nodes = f.MutinyNodes(target);
                p.ActTo = a.Subjects.Length > 1 ? a.Subjects[1] : null;
                SetMutiny(p, f, k < nodes.Count ? nodes.GetRange(0, k) : nodes);
            }
            else if (d.Kind == ShockKind.Succession && p.Trait != null)
            {
                PersonalityTrait trait;
                FactionState st = f.State(target);
                if (st != null && EffectivePersonality.TryParseTrait(p.Trait, out trait))
                {
                    double basis = EffectivePersonality.TraitOf(Personalities.Get(st.PersonalityId), trait);
                    double offset = ShockChannels.Clamp(ShockChannel.TraitDelta, _modifiers.Settled(target, trait) + p.TraitDelta);
                    p.SettleValue = Math.Round(Clamp01(basis + offset), 4);
                }
            }
        }

        /// <summary>The stations a mutiny takes and what stands on them, read before they turn.</summary>
        private static void SetMutiny(ShockProjectionDoc p, ShockFacts f, List<SpatialNode> nodes)
        {
            var ids = new List<string>();
            foreach (SpatialNode n in nodes) ids.Add(n.Id);
            ShockGarrison g = f.Garrison(nodes);
            p.ActNodes = ids.Count > 0 ? ids : null;
            p.Nodes = ids.Count;
            p.ActHulls = g.Hulls;
            p.ActDps = Math.Round(g.Dps);
            p.ActMagazines = g.Magazines;
        }

        // ---- the node acts ----

        /// <summary>Why <paramref name="to"/> may not receive <paramref name="d"/>'s nodes from
        /// <paramref name="from"/>, or null. A secession always may: its nodes go to UNKN.</summary>
        private static string TakerRefusal(ShockDefinition d, ShockFacts f, string from, string to)
        {
            if (d.Kind == ShockKind.Defector) return RecipientRefusal(f, from, to);
            if (d.Kind != ShockKind.MassMutiny) return null;
            if (to != null && f.IsPlayer(to)) return "player";
            return to != null && to == f.MutinyClaimant() ? null : "no_recipient";
        }

        /// <summary>Why <paramref name="to"/> may not take a defection from <paramref name="from"/>, or null:
        /// it must be an awake NPC partner (never a player), border <paramref name="from"/>, and be weaker.</summary>
        private static string RecipientRefusal(ShockFacts f, string from, string to)
        {
            if (to == null || !f.InRoster(to)) return "no_recipient";
            if (f.IsPlayer(to)) return "player";
            if (!f.IsPartner(to)) return "recipient";
            if (!f.Borders(from, to)) return "not_neighbour";
            if (f.Dominance(to) >= f.Dominance(from)) return "not_weaker";
            return null;
        }

        /// <summary>
        /// A node act's onset, dry or live, after its projection: refuses one with no node to hand over or a
        /// recipient that no longer qualifies, and performs a live act that is owed. Returns the refusal, or
        /// null; <paramref name="lines"/> holds the <c>SHOCK_ACT</c> lines of acts performed.
        /// </summary>
        private string ActOnset(ShockActiveDoc a, ShockDefinition d, ShockFacts f, DateTime now, out List<string> lines)
        {
            lines = null;
            ShockProjectionDoc p = a.Projection;
            if (p.ActNodes == null || p.ActNodes.Count == 0) return "no_node";
            string taker = TakerRefusal(d, f, Target(a), p.ActTo);
            if (taker != null) return taker;
            if (!ActOwed(a, d)) return null;
            lines = new List<string>();
            return PerformActs(a, d, f, lines);
        }

        /// <summary>A running live node act with no recorded act: performs it now, or ends the shock with the
        /// refusal as its breaker.</summary>
        private void CatchUpActs(ShockActiveDoc a, ShockDefinition d, ShockFacts f, DateTime now)
        {
            var lines = new List<string>();
            string refused = PerformActs(a, d, f, lines);
            if (refused == null) _lastLines.AddRange(lines);
            else CutNow(a, refused, now);
        }

        /// <summary>
        /// Performs <paramref name="a"/>'s node act against state now: re-checks the target's exclusions (a
        /// player faction is refused), the recipient, and for each projected node that its owner still holds
        /// it, that it still qualifies (backwater, or for a mutiny <see cref="ShockFacts.MutinyNodes"/>; never a
        /// capital), and that the owner keeps more than
        /// <see cref="FactionTuning.ShockMinNodes"/>. Records each act id, then hands the node over. Returns the
        /// refusal when nothing was handed over, or null.
        /// </summary>
        private string PerformActs(ShockActiveDoc a, ShockDefinition d, ShockFacts f, List<string> lines)
        {
            string target = Target(a);
            if (target == null || f.World == null || f.World.Graph == null) return "unknown";
            ShockProjectionDoc p = a.Projection ?? (a.Projection = new ShockProjectionDoc());
            string ex = f.Exclusion(d, target);
            if (ex != null) return ex;
            if (f.IsPlayer(target)) return "player";
            string act = ActOf(d);
            string to = d.Kind == ShockKind.Secession ? NeutralFaction.Tag : p.ActTo;
            string taker = TakerRefusal(d, f, target, to);
            if (taker != null) return taker;
            if (p.ActNodes == null || p.ActNodes.Count == 0) return "no_node";

            var eligible = new HashSet<string>(StringComparer.Ordinal);
            bool mutiny = d.Kind == ShockKind.MassMutiny;
            foreach (SpatialNode n in mutiny ? f.MutinyNodes(target) : f.ActNodes(target)) eligible.Add(n.Id);
            int room = Math.Min(f.NodesAboveFloor(target),
                d.Kind == ShockKind.Defector ? 1 : mutiny ? p.ActNodes.Count : ShockDefinitions.SecessionMaxNodes);
            FactionState from = f.State(target);
            var done = new List<string>();
            var turned = new List<SpatialNode>();
            foreach (string id in p.ActNodes)
            {
                if (done.Count >= room) break;
                SpatialNode n;
                if (id == null || !eligible.Contains(id) || !f.World.Graph.Nodes.TryGetValue(id, out n) || n == null) continue;
                if (!string.Equals(n.OwnerFactionTag, target, StringComparison.Ordinal)) continue;
                RecordAct(a, act + ":" + id);
                if (d.Kind == ShockKind.Defector) f.World.CaptureNode(to, id, false);   // a defection, not a capture
                else if (mutiny) f.World.TurnNodeOverWithGarrison(to, id);
                else f.World.Withdraw(from, id);
                if (string.Equals(n.OwnerFactionTag, target, StringComparison.Ordinal)) continue;
                done.Add(id);
                turned.Add(n);
                lines.Add(ShockReport.ActLine(a, act, id, target, n.OwnerFactionTag));
                _lastActs.Add(new ShockActRecord { ShockId = a.Id, Act = act, NodeId = id, From = target, To = n.OwnerFactionTag });
            }
            if (done.Count == 0) return "no_node";
            p.ActNodes = done;
            if (d.Kind == ShockKind.Secession) p.Seceding = done.Count;
            p.Nodes = done.Count;
            if (mutiny) SetMutiny(p, f, turned);
            _revision++;
            return null;
        }

        // ---- the settled trait ----

        /// <summary>The trait shift a succession lays: its faction, trait and peak offset. False for any other
        /// shock.</summary>
        private static bool SettleSpec(ShockActiveDoc a, out string tag, out PersonalityTrait trait, out double peak)
        {
            tag = null;
            trait = PersonalityTrait.Xenophobia;
            peak = 0;
            if (a.Kind != ShockKind.Succession || a.Projection == null || a.Projection.Modifiers == null) return false;
            foreach (ShockProjectedModifierDoc m in a.Projection.Modifiers)
            {
                if (m == null || m.Channel != ShockChannel.TraitDelta || m.Scope == null
                    || m.Scope.Kind != ShockScopeKind.Faction || m.Scope.A == null) continue;
                if (!EffectivePersonality.TryParseTrait(m.Scope.B, out trait)) continue;
                tag = m.Scope.A;
                peak = m.Peak;
                return true;
            }
            return false;
        }

        /// <summary>True when a live succession has run its interregnum into the decay, uncut by a breaker
        /// or a cancel, with acts armed, and has not settled yet.</summary>
        private bool SettleOwed(ShockActiveDoc a, DateTime now)
        {
            if (a.Kind != ShockKind.Succession || a.Dry || IsDryFor(ShockEffectClass.Acts)) return false;
            if (a.Projection == null || a.Projection.Breaker != null || a.EndReason != null) return false;
            if (now < a.OnsetUtc || now < a.DecayUtc) return false;
            return !HasAct(a, SettleAct);
        }

        /// <summary>
        /// Settles a succession's trait shift: records the act, then adds its peak to the faction's settled
        /// offset on that trait (clamped to the <see cref="ShockChannel.TraitDelta"/> band). From this step on
        /// the shock lays no trait factor of its own; the settled offset carries it, so the trait does not
        /// move at the hand-over. A player faction is never settled.
        /// </summary>
        private void Settle(ShockActiveDoc a, IList<FactionState> states)
        {
            string tag;
            PersonalityTrait trait;
            double peak;
            if (!SettleSpec(a, out tag, out trait, out peak)) return;
            FactionState st = null;
            if (states != null)
                foreach (FactionState s in states) if (s != null && s.Tag == tag) { st = s; break; }
            if (st == null || st.IsPlayerFaction) return;
            string key = EffectivePersonality.TraitKey(trait);
            RecordAct(a, SettleAct + ":" + key);
            double offset = ShockChannels.Clamp(ShockChannel.TraitDelta, _modifiers.Settled(tag, trait) + peak);
            _modifiers.SetSettled(tag, trait, offset);
            double value = Clamp01(EffectivePersonality.TraitOf(Personalities.Get(st.PersonalityId), trait) + offset);
            if (a.Projection != null) a.Projection.SettleValue = Math.Round(value, 4);
            _lastLines.Add(ShockReport.SettleLine(a, tag, key, offset, value));
            _lastActs.Add(new ShockActRecord { ShockId = a.Id, Act = SettleAct, From = tag, To = tag });
            _revision++;
        }

        // ---- persistence ----

        /// <summary>The settled offsets as <c>shocks.json</c> holds them; null when none.</summary>
        private Dictionary<string, Dictionary<string, double>> SettledToDoc()
        {
            if (!_modifiers.HasSettled) return null;
            var doc = new Dictionary<string, Dictionary<string, double>>(StringComparer.Ordinal);
            foreach (KeyValuePair<string, double[]> kv in _modifiers.SettledSnapshot())
            {
                var traits = new Dictionary<string, double>(StringComparer.Ordinal);
                foreach (PersonalityTrait t in EffectivePersonality.Traits)
                {
                    double v = kv.Value[(int)t];
                    if (v != 0) traits[EffectivePersonality.TraitKey(t)] = v;
                }
                if (traits.Count > 0) doc[kv.Key] = traits;
            }
            return doc.Count == 0 ? null : doc;
        }

        /// <summary>Restores the settled offsets from <paramref name="doc"/>; an unknown trait key is dropped.</summary>
        private void LoadSettled(ShocksDoc doc)
        {
            _modifiers.ClearSettled();
            _lastActs.Clear();
            if (doc == null || doc.Settled == null) return;
            foreach (KeyValuePair<string, Dictionary<string, double>> kv in doc.Settled)
            {
                if (string.IsNullOrEmpty(kv.Key) || kv.Value == null) continue;
                foreach (KeyValuePair<string, double> tv in kv.Value)
                {
                    PersonalityTrait trait;
                    if (EffectivePersonality.TryParseTrait(tv.Key, out trait)) _modifiers.SetSettled(kv.Key, trait, tv.Value);
                }
            }
        }
    }
}
