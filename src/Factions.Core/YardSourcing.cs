using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>Whether a yard can source a hull's components: a build crafts its BOM at the yard with
    /// the yard's own capabilities (<see cref="ProductionManager"/>'s ship-build recipes), so a
    /// component no capability there makes has to arrive as stock the faction already holds.</summary>
    public static class YardSourcing
    {
        /// <summary>True when one of <paramref name="node"/>'s installed capabilities runs a recipe
        /// that outputs <paramref name="itemKey"/>.</summary>
        public static bool CanCraft(SpatialNode node, string itemKey,
            IDictionary<NodeCapabilityKind, List<ConversionRecipe>> capRecipes)
        {
            if (node == null || capRecipes == null || string.IsNullOrEmpty(itemKey)) return false;
            foreach (KeyValuePair<NodeCapabilityKind, int> cap in node.Capabilities)
            {
                if (cap.Value < 1) continue;
                List<ConversionRecipe> recipes;
                if (!capRecipes.TryGetValue(cap.Key, out recipes) || recipes == null) continue;
                foreach (ConversionRecipe recipe in recipes)
                {
                    if (recipe == null || recipe.Outputs == null) continue;
                    foreach (RecipeItem outp in recipe.Outputs)
                        if (outp.Amount > 0 && ProductionManager.InvKey(outp) == itemKey) return true;
                }
            }
            return false;
        }

        /// <summary>The first key of <paramref name="bom"/> the yard can neither craft nor cover from
        /// <paramref name="networkStock"/>, or null when every component is sourceable there.
        /// Keys are walked in ordinal order so the answer is the same on every host.</summary>
        public static string FirstUnsourceable(SpatialNode yard, IDictionary<string, long> bom,
            IDictionary<string, long> networkStock,
            IDictionary<NodeCapabilityKind, List<ConversionRecipe>> capRecipes)
        {
            if (yard == null || bom == null || bom.Count == 0) return null;
            var keys = new List<string>(bom.Keys);
            keys.Sort(System.StringComparer.Ordinal);
            foreach (string key in keys)
            {
                long need = bom[key];
                if (need <= 0) continue;
                if (CanCraft(yard, key, capRecipes)) continue;
                long held;
                if (networkStock != null && networkStock.TryGetValue(key, out held) && held >= need) continue;
                return key;
            }
            return null;
        }

        /// <summary>Every owned node's routable inventory summed by key.</summary>
        public static Dictionary<string, long> NetworkStock(WorldModel world, string factionTag)
        {
            var stock = new Dictionary<string, long>(System.StringComparer.Ordinal);
            if (world == null) return stock;
            foreach (SpatialNode node in world.Graph.OwnedBy(factionTag))
                foreach (KeyValuePair<string, long> kv in node.Inventory)
                {
                    if (kv.Value <= 0) continue;
                    long cur;
                    stock.TryGetValue(kv.Key, out cur);
                    stock[kv.Key] = cur + kv.Value;
                }
            return stock;
        }
    }
}
