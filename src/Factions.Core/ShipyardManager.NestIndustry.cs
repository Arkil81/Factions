using System;
using System.Collections.Generic;
using System.Globalization;

namespace Factions.Core
{
    public sealed partial class ShipyardManager
    {
        /// <summary>Urgency of a nest's industry request: the same structural tier as a capability gap
        /// (<c>ProductionManager.CapabilityGapInvestmentUrgency</c>), since a nest that cannot make its
        /// own hulls' parts cannot build them at all.</summary>
        internal const double NestIndustryUrgency = 0.9;

        /// <summary>A planner-run NPC equips every nest it holds a yard in to build its own planned hulls
        /// (FAC-629 slice 4, operator 2026-12-09): the nest's yard gets each capability that crafts a
        /// component of a planned hull it cannot craft yet (the <c>PrototechForge</c> for prototech
        /// parts), and the nest gets each capability that refines an ingot those crafting recipes eat
        /// when no node in the nest refines it (<c>RefineryII</c> for platinum, gold, silver, uranium).
        ///
        /// <para>The faction-wide capability-gap pass asks only when the capability is missing from the
        /// whole network, so a second nest never asked for a forge the first already had: production
        /// 2026-12-08/09, five of FCTM's seven yards sat in nests with no forge and their gunship builds
        /// expired waiting on parts. Requests are scoped to the nest (<see cref="InvestmentRequest.TargetFeature"/>),
        /// and a crafting capability is pinned to the yard (<see cref="InvestmentRequest.TargetNodeId"/>),
        /// because a build crafts its components at its own yard.</para>
        ///
        /// <para>Re-posted each pass while the gap stands; the register's TTL retires a request once the
        /// install lands.</para></summary>
        private void PostNestIndustryRequests(FactionState st, WorldModel world, FactionTuning tuning, List<string> log)
        {
            if (!FleetPlanner.RunsCombat(st) || CapabilityRecipes == null || world.Recipes == null) return;

            Dictionary<string, List<SpatialNode>> nests = HeldNests(st, world);
            if (nests.Count == 0) return;

            var boms = new List<Dictionary<string, long>>();
            var seenHulls = new HashSet<string>(StringComparer.Ordinal);
            foreach (DoctrineLine line in st.PlannedDoctrine)
            {
                if (line == null || string.IsNullOrEmpty(line.PrefabId) || line.TargetCount <= 0) continue;
                string buildId = PrefabVersions.LatestFor(world.PrefabCatalogue, line.PrefabId, st.Tag);
                if (!seenHulls.Add(buildId)) continue;
                bool hasRecipe;
                Dictionary<string, long> bom = ProductionManager.GetPrefabBom(world.Recipes, buildId, out hasRecipe);
                if (hasRecipe && bom.Count > 0) boms.Add(bom);
            }
            if (boms.Count == 0) return;

            var nestKeys = new List<string>(nests.Keys);
            nestKeys.Sort(StringComparer.Ordinal);
            foreach (string featureKey in nestKeys)
            {
                List<SpatialNode> nodes = nests[featureKey];
                SpatialNode yard = NestYard(nodes);
                if (yard == null) continue;

                foreach (NestNeed need in NestNeeds(yard, nodes, boms))
                {
                    if (!FactionLifecycle.CanPostInvestmentFor(st, need.Cap)) continue;
                    var req = new InvestmentRequest
                    {
                        FactionTag   = st.Tag,
                        Cap          = need.Cap,
                        Urgency      = NestIndustryUrgency,
                        ExpiresUtc   = world.UtcNow.Add(world.Cadence.Lifetime(tuning, ManagerCadence.SharedInvestmentParties, 120.0)),
                        TargetNodeId = need.AtYard ? yard.Id : null,
                    };
                    bool isNew = world.Investments.Post(NodeRegion.Feature(featureKey).Scope(req));
                    if (isNew)
                        log.Add(st.Tag + " INVEST_REQUEST " + need.Cap
                                + " feature=" + featureKey
                                + (need.AtYard ? " node=" + yard.Id : "")
                                + " urgency=" + NestIndustryUrgency.ToString("F2", CultureInfo.InvariantCulture)
                                + " for=" + need.ItemKey);
                }
            }
        }

        private struct NestNeed
        {
            public NodeCapabilityKind Cap;
            public bool AtYard;
            public string ItemKey;
        }

        /// <summary>The capabilities a nest lacks to build <paramref name="boms"/> at
        /// <paramref name="yard"/>: first those that craft a component the yard cannot, then those that
        /// refine an ingot input of the crafting recipe that no node in the nest refines. One entry per
        /// capability, in the order first found; keys walked in ordinal order.</summary>
        private List<NestNeed> NestNeeds(SpatialNode yard, List<SpatialNode> nodes, List<Dictionary<string, long>> boms)
        {
            var needs = new List<NestNeed>();
            var wanted = new HashSet<NodeCapabilityKind>();
            var ingots = new List<KeyValuePair<string, NodeCapabilityKind>>();
            var seenIngots = new HashSet<string>(StringComparer.Ordinal);

            foreach (Dictionary<string, long> bom in boms)
            {
                var keys = new List<string>(bom.Keys);
                keys.Sort(StringComparer.Ordinal);
                foreach (string key in keys)
                {
                    if (bom[key] <= 0) continue;
                    NodeCapabilityKind crafter;
                    bool atYard = YardCrafter(yard, key, out crafter);
                    if (!atYard)
                    {
                        NodeCapabilityKind? lowest = LowestCrafter(key);
                        if (!lowest.HasValue) continue;
                        crafter = lowest.Value;
                        if (wanted.Add(crafter))
                            needs.Add(new NestNeed { Cap = crafter, AtYard = true, ItemKey = key });
                    }
                    ConversionRecipe recipe = RecipeFor(crafter, key);
                    if (recipe == null || recipe.Inputs == null) continue;
                    foreach (RecipeItem inp in recipe.Inputs)
                    {
                        if (inp.Amount <= 0) continue;
                        string inKey = ProductionManager.InvKey(inp);
                        if (!inKey.StartsWith("Ingot:", StringComparison.Ordinal) || !seenIngots.Add(inKey)) continue;
                        ingots.Add(new KeyValuePair<string, NodeCapabilityKind>(inKey, crafter));
                    }
                }
            }

            foreach (KeyValuePair<string, NodeCapabilityKind> ingot in ingots)
            {
                bool refinedHere = false;
                foreach (SpatialNode n in nodes)
                    if (YardSourcing.CanCraft(n, ingot.Key, CapabilityRecipes)) { refinedHere = true; break; }
                if (refinedHere) continue;
                NodeCapabilityKind? refiner = LowestCrafter(ingot.Key);
                if (!refiner.HasValue || wanted.Contains(refiner.Value)) continue;
                wanted.Add(refiner.Value);
                needs.Add(new NestNeed { Cap = refiner.Value, AtYard = false, ItemKey = ingot.Key });
            }
            return needs;
        }

        /// <summary>True when one of <paramref name="yard"/>'s installed capabilities crafts
        /// <paramref name="itemKey"/>, naming the lowest such.</summary>
        private bool YardCrafter(SpatialNode yard, string itemKey, out NodeCapabilityKind crafter)
        {
            crafter = default(NodeCapabilityKind);
            bool found = false;
            foreach (KeyValuePair<NodeCapabilityKind, int> cap in yard.Capabilities)
            {
                if (cap.Value < 1 || RecipeFor(cap.Key, itemKey) == null) continue;
                if (!found || cap.Key < crafter) { crafter = cap.Key; found = true; }
            }
            return found;
        }

        /// <summary>The lowest-ordinal capability with a recipe outputting <paramref name="itemKey"/>,
        /// or null when none makes it. The same "simplest machine first" order the capability-gap pass
        /// asks in.</summary>
        private NodeCapabilityKind? LowestCrafter(string itemKey)
        {
            NodeCapabilityKind? best = null;
            foreach (KeyValuePair<NodeCapabilityKind, List<ConversionRecipe>> kv in CapabilityRecipes)
            {
                if (best.HasValue && kv.Key >= best.Value) continue;
                if (RecipeFor(kv.Key, itemKey) != null) best = kv.Key;
            }
            return best;
        }

        private ConversionRecipe RecipeFor(NodeCapabilityKind cap, string itemKey)
        {
            List<ConversionRecipe> recipes;
            if (!CapabilityRecipes.TryGetValue(cap, out recipes) || recipes == null) return null;
            foreach (ConversionRecipe recipe in recipes)
            {
                if (recipe == null || recipe.Outputs == null) continue;
                foreach (RecipeItem outp in recipe.Outputs)
                    if (outp.Amount > 0 && ProductionManager.InvKey(outp) == itemKey) return recipe;
            }
            return null;
        }

        /// <summary>The faction's owned nodes in each domain it holds, keyed by feature.</summary>
        private static Dictionary<string, List<SpatialNode>> HeldNests(FactionState st, WorldModel world)
        {
            var nests = new Dictionary<string, List<SpatialNode>>(StringComparer.Ordinal);
            foreach (SpatialNode n in world.Graph.OwnedBy(st.Tag))
            {
                if (n.FeatureKey == null) continue;
                List<SpatialNode> list;
                if (!nests.TryGetValue(n.FeatureKey, out list))
                {
                    if (!string.Equals(world.DomainHolderOf(n.FeatureKey), st.Tag, StringComparison.Ordinal)) continue;
                    nests[n.FeatureKey] = list = new List<SpatialNode>();
                }
                list.Add(n);
            }
            return nests;
        }

        /// <summary>The nest's yard: the unpaused founded node with the highest Shipyard level, ties to
        /// the lowest node id. Null when the nest has none.</summary>
        internal static SpatialNode NestYard(List<SpatialNode> nodes)
        {
            SpatialNode best = null;
            int bestLevel = 0;
            foreach (SpatialNode n in nodes)
            {
                int level;
                if (n.ShipyardPaused || n.StableStationId == 0
                    || !n.Capabilities.TryGetValue(NodeCapabilityKind.Shipyard, out level) || level < 1) continue;
                if (best == null || level > bestLevel
                    || (level == bestLevel && string.CompareOrdinal(n.Id, best.Id) < 0))
                { best = n; bestLevel = level; }
            }
            return best;
        }
    }
}
