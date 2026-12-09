using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// Grants (docs/world-shocks.md, Grants): the fleet windfall places combat hulls in the recipient's
    /// <see cref="SpatialNode.ShipStock"/> through <see cref="HullGrant"/>; the cash windfall credits its
    /// treasury through <see cref="WorldModel.AddTreasury"/> under <see cref="MoneyCause.ShockGrant"/>.
    ///
    /// <para><b>Made once.</b> A grant is made only by a live shock while grants are armed. Its id is
    /// recorded on the shock (<see cref="ShockActiveDoc.Grants"/>) before it is made, and a running shock
    /// whose grant is recorded never makes it again, across restarts included. Nothing granted is ever
    /// replenished or taken back.</para>
    ///
    /// <para><b>Sized against the roster.</b> Hulls lift the recipient to at most
    /// <see cref="FactionTuning.ShockFleetGrantToMedian"/> of the median fleet and at most
    /// <see cref="FactionTuning.ShockFleetGrantMaxHulls"/>; credits lift it to at most the median treasury
    /// and at most <see cref="FactionTuning.ShockCashGrantSupplyShare"/> of the money supply. A recipient
    /// already at the median, or a player faction, is refused.</para>
    ///
    /// <para><b>The windfall breaker.</b> On each beat a running grant's recipient is checked: when a share
    /// (nodes or money) that was at or under the roster median at onset has passed it, the shock ends with
    /// breaker <c>windfall</c> and the recipient is barred from grants for <see cref="WindfallBarDays"/>.</para>
    /// </summary>
    public sealed partial class ShockEngine
    {
        /// <summary>Days a recipient that tripped the windfall breaker is barred from further grants.</summary>
        public const double WindfallBarDays = 28.0;

        /// <summary><see cref="ShockActiveDoc.Watch"/>: the recipient's node count was at or under the median.</summary>
        public const int WatchNodes = 1;
        /// <summary><see cref="ShockActiveDoc.Watch"/>: the recipient's money share was at or under the median.</summary>
        public const int WatchMoney = 2;

        /// <summary>The grant id a fleet windfall records.</summary>
        public const string HullGrantId = "hulls";
        /// <summary>The grant id a cash windfall records.</summary>
        public const string CashGrantId = "credits";

        /// <summary>The combat hulls a faction may field, best first: the host's prefab picker. Null, or a
        /// pool with no combat hull, draws on the combat hulls the recipient already fields.</summary>
        public Func<string, IList<string>> CombatHullPool;

        private static string GrantId(ShockDefinition d) { return d.GrantsHulls ? HullGrantId : CashGrantId; }

        private static bool HasGrant(ShockActiveDoc a, string id) { return a.Grants != null && a.Grants.Contains(id); }

        /// <summary>True when <paramref name="a"/> is a live grant, grants are armed, and its grant is not
        /// yet recorded.</summary>
        private bool GrantOwed(ShockActiveDoc a, ShockDefinition d)
        {
            return d.EffectClass == ShockEffectClass.Grants && !a.Dry && !IsDryFor(ShockEffectClass.Grants)
                   && !HasGrant(a, GrantId(d));
        }

        /// <summary>
        /// A grant shock's onset, dry or live, after its projection: refuses a cash grant with nothing to
        /// pay and a recipient under the windfall bar; makes a live grant that is owed; starts the windfall
        /// watch. Returns the refusal, or null; <paramref name="line"/> is the <c>SHOCK_GRANT</c> line of a
        /// grant made.
        /// </summary>
        private string GrantOnset(ShockActiveDoc a, ShockDefinition d, ShockFacts f, DateTime now, out string line)
        {
            line = null;
            string target = a.Subjects != null && a.Subjects.Length > 0 ? a.Subjects[0] : null;
            if (target == null) return "unknown";
            if (!d.GrantsHulls && a.Projection.Credits <= 0) return "at_median";
            string bar = WindfallBar(target, now);
            if (bar != null) return bar;
            if (GrantOwed(a, d))
            {
                string refused = MakeGrant(a, d, f, out line);
                if (refused != null) return refused;
            }
            a.Watch = (f.Nodes(target) <= f.MedianNodes() ? WatchNodes : 0)
                    | (f.MoneyShare(target) <= f.MedianMoneyShare() ? WatchMoney : 0);
            return null;
        }

        /// <summary>A running live grant whose grant is not recorded: makes it now, or ends the shock with
        /// the refusal as its breaker.</summary>
        private void CatchUpGrant(ShockActiveDoc a, ShockDefinition d, ShockFacts f, DateTime now)
        {
            string line;
            string refused = MakeGrant(a, d, f, out line);
            if (refused == null) _lastLines.Add(line);
            else CutNow(a, refused, now);
        }

        /// <summary>
        /// Makes <paramref name="a"/>'s grant against state now: re-checks the recipient's exclusions and
        /// its room under the median, records the grant id, then places the hulls or pays the credits.
        /// The amount is the projection's, lowered to the room left now. Returns the refusal, or null with
        /// <paramref name="line"/> the <c>SHOCK_GRANT</c> line.
        /// </summary>
        private string MakeGrant(ShockActiveDoc a, ShockDefinition d, ShockFacts f, out string line)
        {
            line = null;
            string target = a.Subjects != null && a.Subjects.Length > 0 ? a.Subjects[0] : null;
            if (target == null || f.World == null) return "unknown";
            string ex = f.Exclusion(d, target);
            if (ex != null) return ex;
            if (a.Projection == null) a.Projection = new ShockProjectionDoc();
            ShockProjectionDoc p = a.Projection;

            if (d.GrantsHulls)
            {
                int have;
                double median;
                int hulls = Math.Min(p.Hulls, f.FleetGrantCeiling(target, out have, out median));
                if (hulls <= 0) return "at_median";
                SpatialNode n = GrantNode(p.Node, target, f);
                if (n == null) return "no_node";
                string hull = HullGrant.FirstCombatHull(CombatHullPool != null ? CombatHullPool(target) : null, f.World.PrefabCatalogue);
                if (hull == null)
                {
                    List<string> own = f.OwnCombatHulls(target);
                    if (own.Count > 0) hull = own[0];
                }
                if (hull == null) return "no_hull";
                Record(a, HullGrantId);
                HullGrant.Place(n, hull, hulls);
                p.Hulls = hulls;
                p.Node = n.Id;
                p.Rank = f.HullRank(target, have + hulls);
                line = ShockReport.GrantLine(a, target, hulls, 0, n.Id, hull);
            }
            else
            {
                long have;
                double median;
                long credits = Math.Min(p.Credits, f.CashGrantCeiling(target, out have, out median));
                if (credits <= 0) return "at_median";
                Record(a, CashGrantId);
                f.World.AddTreasury(target, credits, MoneyCause.ShockGrant);
                p.Credits = credits;
                p.Rank = f.TreasuryRank(target, have + credits);
                line = ShockReport.GrantLine(a, target, 0, credits, null, null);
            }
            _revision++;
            return null;
        }

        private void Record(ShockActiveDoc a, string id)
        {
            if (a.Grants == null) a.Grants = new List<string>();
            a.Grants.Add(id);
            _revision++;
        }

        /// <summary>The projected landing node while the recipient still owns it; otherwise its node with
        /// the most combat hulls now.</summary>
        private static SpatialNode GrantNode(string projected, string target, ShockFacts f)
        {
            SpatialNode n;
            if (projected != null && f.World.Graph != null && f.World.Graph.Nodes.TryGetValue(projected, out n)
                && n != null && string.Equals(n.OwnerFactionTag, target, StringComparison.Ordinal))
                return n;
            return f.HullNode(target);
        }

        /// <summary>A cash grant's first-order projection: the credits it would pay (its ceiling scaled by
        /// magnitude, at least half of it) and where the recipient would then rank by treasury.</summary>
        private static void ProjectCash(ShockActiveDoc a, ShockFacts f)
        {
            ShockProjectionDoc p = a.Projection;
            string target = a.Subjects[0];
            long have;
            double median;
            long room = f.CashGrantCeiling(target, out have, out median);
            long credits = room <= 0 ? 0 : Math.Min(room, Math.Max(1L, (long)Math.Round(room * (0.5 + 0.5 * a.Magnitude))));
            p.Credits = credits;
            p.Rank = credits > 0 ? f.TreasuryRank(target, have + credits) : 0;
            p.Node = null;
        }

        /// <summary>Ends a running shock now with <paramref name="trip"/> as its breaker. A live shock logs
        /// <c>SHOCK_BREAKER</c>; the next step moves it to history.</summary>
        private void CutNow(ShockActiveDoc a, string trip, DateTime now)
        {
            if (a.Projection == null) a.Projection = new ShockProjectionDoc();
            a.Projection.Breaker = trip;
            a.Projection.BreakerUtc = now;
            if (a.OnsetUtc > now) a.OnsetUtc = now;
            if (a.PlateauUtc > now) a.PlateauUtc = now;
            if (a.PlateauUtc < a.OnsetUtc) a.PlateauUtc = a.OnsetUtc;
            a.DecayUtc = now;
            a.EndUtc = now;
            _revision++;
            if (!a.Dry) _lastLines.Add(ShockReport.BreakerLine(a));
        }

        /// <summary>
        /// The windfall breaker, on a beat: each running grant, dry or live, whose recipient's watched share
        /// (nodes, money) has passed the roster median is ended with breaker <c>windfall</c>. Builds the
        /// roster facts only when a grant is being watched.
        /// </summary>
        private void WatchWindfalls(IList<FactionState> states, WorldModel world, FactionTuning t)
        {
            DateTime now = world.UtcNow;
            ShockFacts f = null;
            foreach (ShockActiveDoc a in _active)
            {
                if (a.Watch == 0 || a.Projection == null || a.Projection.Breaker != null) continue;
                if (a.Subjects == null || a.Subjects.Length == 0) continue;
                ShockDefinition d = ShockDefinitions.Get(a.Kind);
                if (d == null || d.EffectClass != ShockEffectClass.Grants) continue;
                ShockPhase phase = PhaseAt(a, now);
                if (phase == ShockPhase.Brewing || phase == ShockPhase.Ended) continue;
                if (f == null) f = ShockFacts.Build(states, world, t, _index);
                string tag = a.Subjects[0];
                bool passed = ((a.Watch & WatchNodes) != 0 && f.Nodes(tag) > f.MedianNodes())
                           || ((a.Watch & WatchMoney) != 0 && f.MoneyShare(tag) > f.MedianMoneyShare());
                if (passed) CutNow(a, "windfall", now);
            }
        }

        /// <summary><c>windfall_bar</c> when <paramref name="tag"/> received a grant that tripped the windfall
        /// breaker inside <see cref="WindfallBarDays"/>; null otherwise.</summary>
        public string WindfallBar(string tag, DateTime now)
        {
            foreach (ShockActiveDoc a in _active)
                if (Tripped(a.Kind, a.Subjects, a.Projection, tag)) return "windfall_bar";
            foreach (ShockHistoryDoc h in _history)
                if (Tripped(h.Kind, h.Subjects, h.Projection, tag) && (now - h.EndUtc).TotalDays < WindfallBarDays)
                    return "windfall_bar";
            return null;
        }

        private static bool Tripped(ShockKind kind, string[] subjects, ShockProjectionDoc p, string tag)
        {
            if (subjects == null || subjects.Length == 0 || subjects[0] != tag) return false;
            if (p == null || p.Breaker != "windfall") return false;
            ShockDefinition d = ShockDefinitions.Get(kind);
            return d != null && d.EffectClass == ShockEffectClass.Grants;
        }
    }
}
