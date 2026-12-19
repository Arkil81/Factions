using System;
using System.Collections.Generic;
using System.Globalization;

namespace Factions.Core
{
    /// <summary>How well one design in a Mine roster suits the roster's catchment.</summary>
    public sealed class RosterSlotFit
    {
        public string PrefabId;
        /// <summary>Catchment deposits, and how many of them the design can fly to and back from.</summary>
        public int Deposits;
        public int Reachable;
        /// <summary>Median share of the hold the design can lift home, over the reachable deposits, on
        /// each deposit's natural mix. 1 when nothing limits it, or when nothing is reachable.</summary>
        public double MedianLoad = 1.0;
        /// <summary>Comma-joined warnings: <c>cannot_reach</c>, <c>partial_reach</c>,
        /// <c>partial_load</c>. Empty when the design fits.</summary>
        public string Codes = "";
        /// <summary>The warnings as a player reads them. Empty when the design fits.</summary>
        public string Text = "";

        public bool Fits { get { return Codes.Length == 0; } }
    }

    /// <summary>
    /// Warns when a Mine roster names a design that cannot fly its catchment, or will bring home only
    /// part of a hold.
    ///
    /// <para><b>Reach.</b> A deposit counts when the design clears the dispatch route check
    /// (<see cref="ShipPool.IsRouteFeasible"/>) from the roster's home to the deposit and back, the
    /// legs a roster trip flies. None reachable is <c>cannot_reach</c>; some is <c>partial_reach</c>.</para>
    ///
    /// <para><b>Load.</b> Over the reachable deposits, the litres of the deposit's natural mix the
    /// design can lift home (<see cref="OperationsManager.LiftLimitedLiters(string, SpatialNode, SpatialNode, Dictionary{string, double}, WorldModel, FactionTuning, IItemMassCatalogue, IItemVolumeCatalogue)"/>,
    /// the cut a dispatch makes) over its hold. A median below
    /// <see cref="FactionTuning.RosterMineFitMinLoad"/> is <c>partial_load</c>. The natural mix is
    /// what most of a roster's trips carry once the gap budget is spent.</para>
    ///
    /// <para>An unscanned design (no dry mass, no thrust) passes both checks, as it does at dispatch.
    /// A roster with no catchment gets no verdict: there is nothing to fly to.</para>
    /// </summary>
    public static class RosterMineFit
    {
        /// <summary>One verdict per distinct design in <paramref name="r"/>, in slot order. Empty for a
        /// roster that is not a Mine roster, has no home the owner holds, or has no catchment.</summary>
        public static List<RosterSlotFit> Evaluate(FactionState owner, FleetRoster r, IList<FactionState> roster,
            WorldModel world, FactionTuning tuning)
        {
            var result = new List<RosterSlotFit>();
            if (owner == null || r == null || world == null || tuning == null || r.Slots == null) return result;
            if (!string.Equals(r.Duty, RosterDuty.Mine, StringComparison.OrdinalIgnoreCase)) return result;
            var designs = new List<string>();
            foreach (FleetRosterSlot slot in r.Slots)
                if (slot != null)
                {
                    designs.Add(slot.PrefabId);
                    if (RosterSwap.IsSwapping(slot) && !designs.Contains(slot.SwapTo)) designs.Add(slot.SwapTo);
                }
            return EvaluateDesigns(owner, r.HomeNodeId, designs, roster, world, tuning);
        }

        /// <summary>One verdict per distinct design in <paramref name="prefabIds"/>, against the
        /// catchment of a Mine roster homed at <paramref name="homeNodeId"/>: what the roster editor
        /// shows for a design before it is saved. Empty when the owner does not hold that station or
        /// it has no catchment.</summary>
        public static List<RosterSlotFit> EvaluateDesigns(FactionState owner, string homeNodeId, IList<string> prefabIds,
            IList<FactionState> roster, WorldModel world, FactionTuning tuning)
        {
            var result = new List<RosterSlotFit>();
            if (owner == null || world == null || tuning == null || prefabIds == null) return result;
            SpatialNode home;
            if (string.IsNullOrEmpty(homeNodeId) || !world.Graph.Nodes.TryGetValue(homeNodeId, out home)
                || !string.Equals(home.OwnerFactionTag, owner.Tag, StringComparison.OrdinalIgnoreCase))
                return result;

            var owned = new List<SpatialNode>(world.Graph.OwnedBy(owner.Tag));
            List<SpatialNode> foreign = OperationsManager.ForeignMineableNodes(roster, owner, world, tuning);
            List<SpatialNode> catchment = OperationsManager.MineCatchment(home, owned, tuning, world.Registry, foreign);
            if (catchment.Count == 0) return result;

            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (string prefabId in prefabIds)
            {
                if (string.IsNullOrEmpty(prefabId) || !seen.Add(prefabId)) continue;
                result.Add(EvaluateDesign(prefabId, home, catchment, world, tuning));
            }
            return result;
        }

        /// <summary>The verdict for one design over a catchment already found.</summary>
        public static RosterSlotFit EvaluateDesign(string prefabId, SpatialNode home, IList<SpatialNode> catchment,
            WorldModel world, FactionTuning tuning)
        {
            var fit = new RosterSlotFit { PrefabId = prefabId, Deposits = catchment.Count };
            IPrefabCatalogue cat = world.PrefabCatalogue;
            long hold = cat != null ? cat.CargoLiters(prefabId) : 0;
            var loads = new List<double>();
            foreach (SpatialNode deposit in catchment)
            {
                if (!Reaches(cat, prefabId, home, deposit, world, tuning)) continue;
                fit.Reachable++;
                if (hold <= 0) continue;
                Dictionary<string, double> natural = MineTargeting.ComputeTargetWeights(deposit, tuning, null, world.Registry);
                double lift = OperationsManager.LiftLimitedLiters(prefabId, deposit, home, natural, world, tuning,
                    world.ItemMasses, world.ItemVolumes);
                loads.Add(Math.Max(0, Math.Min(1, lift / hold)));
            }
            if (loads.Count > 0) fit.MedianLoad = Median(loads);

            var codes = new List<string>();
            var text = new List<string>();
            if (fit.Reachable == 0)
            {
                codes.Add("cannot_reach");
                text.Add("cannot fly to any of its " + Count(fit.Deposits, "deposit"));
            }
            else
            {
                if (fit.Reachable < fit.Deposits)
                {
                    codes.Add("partial_reach");
                    text.Add("reaches " + fit.Reachable.ToString(CultureInfo.InvariantCulture) + " of "
                             + Count(fit.Deposits, "deposit"));
                }
                if (fit.MedianLoad < tuning.RosterMineFitMinLoad)
                {
                    codes.Add("partial_load");
                    text.Add("lifts home about " + Math.Floor(fit.MedianLoad * 100).ToString("0", CultureInfo.InvariantCulture)
                             + "% of its hold");
                }
            }
            fit.Codes = string.Join(",", codes.ToArray());
            fit.Text = string.Join("; ", text.ToArray());
            return fit;
        }

        /// <summary>The fit warnings of <paramref name="fits"/> as one line each, for a command reply;
        /// empty when every design fits.</summary>
        public static string Describe(IList<RosterSlotFit> fits)
        {
            if (fits == null) return "";
            var lines = new List<string>();
            foreach (RosterSlotFit f in fits)
                if (!f.Fits) lines.Add("Warning: " + f.PrefabId + " " + f.Text + ".");
            return string.Join("\n", lines.ToArray());
        }

        private static bool Reaches(IPrefabCatalogue cat, string prefabId, SpatialNode home, SpatialNode deposit,
            WorldModel world, FactionTuning tuning)
        {
            if (cat == null || world.Planets == null) return true;
            ShipPool.RouteEnvironment outbound = ShipPool.RouteEnvironment.From(world.Planets, home.Position,
                deposit.Position, tuning.MinDryTwr, tuning.OrbitGravityMin);
            if (!ShipPool.IsRouteFeasible(cat, prefabId, outbound)) return false;
            ShipPool.RouteEnvironment back = ShipPool.RouteEnvironment.From(world.Planets, deposit.Position,
                home.Position, tuning.MinDryTwr, tuning.OrbitGravityMin);
            return ShipPool.IsRouteFeasible(cat, prefabId, back);
        }

        private static double Median(List<double> values)
        {
            values.Sort();
            int n = values.Count;
            return n % 2 == 1 ? values[n / 2] : (values[n / 2 - 1] + values[n / 2]) / 2.0;
        }

        private static string Count(int n, string noun)
        {
            return n.ToString(CultureInfo.InvariantCulture) + " " + noun + (n == 1 ? "" : "s");
        }
    }
}
