using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// The <see cref="ShockChannel.DemandFactor"/> and <see cref="ShockChannel.BankReserve"/> shocks
    /// (docs/world-shocks.md, Economic). All four are world-wide: they name no faction. A commodity shock
    /// scales the reference stock every node wants of one item key; a bank shock scales the reserve ratio
    /// the central bank sets its target at.
    /// </summary>
    public static partial class ShockDefinitions
    {
        /// <summary>Owned nodes that must consume an item for a commodity shock to name it.</summary>
        public const int CommodityMinConsumers = 2;

        /// <summary>The share of an item's stock one faction must hold for a commodity shock's cause.</summary>
        public const double CommodityHolderShare = 0.5;

        /// <summary>Hours the bank must have read <c>hold</c> for easy money's cause.</summary>
        public const double EasyMoneyHoldHours = 24.0;

        static partial void AddEconomicRows(List<ShockDefinition> rows)
        {
            rows.Add(new ShockDefinition
            {
                Kind = ShockKind.CommodityBoom,
                Domain = ShockDomain.Economic,
                Role = ShockRole.World,
                Axis = ShockAxis.None,
                EffectClass = ShockEffectClass.Modifiers,
                Precondition = BoomCause,
                Planner = (ShockContext ctx, string target, ShockPlan plan) => CommodityPlan(PickCommodity(ctx, BoomHolder), plan),
                Affinity = Aff(conc: 0.3, mobility: 0.4, price: 0.3),
                Modifiers = new[] { new ShockModifierSpec(ShockChannel.DemandFactor, ShockScopeKind.Item, 1.5, 2.5) },
                Envelope = new ShockEnvelope(6, 30, 72, 12, 96),
                LeadMinHours = 4, LeadMaxHours = 12,
                CooldownDays = 5, RatePerWeek = 0.8,
            });
            rows.Add(new ShockDefinition
            {
                Kind = ShockKind.CommodityGlut,
                Domain = ShockDomain.Economic,
                Role = ShockRole.World,
                Axis = ShockAxis.None,
                EffectClass = ShockEffectClass.Modifiers,
                Precondition = GlutCause,
                Planner = (ShockContext ctx, string target, ShockPlan plan) => CommodityPlan(PickCommodity(ctx, GlutHolder), plan),
                Affinity = Aff(conc: 0.4, mobility: 0.4, price: 0.2),
                Modifiers = new[] { new ShockModifierSpec(ShockChannel.DemandFactor, ShockScopeKind.Item, 0.7, 0.4) },
                Envelope = new ShockEnvelope(6, 30, 72, 12, 96),
                LeadMinHours = 4, LeadMaxHours = 12,
                CooldownDays = 5, RatePerWeek = 0.6,
            });
            rows.Add(new ShockDefinition
            {
                Kind = ShockKind.CreditCrunch,
                Domain = ShockDomain.Economic,
                Role = ShockRole.World,
                Axis = ShockAxis.None,
                EffectClass = ShockEffectClass.Modifiers,
                Precondition = CrunchCause,
                Planner = BankPlan,
                EndsWhenBankLeaves = "contract",
                Affinity = Aff(conc: 0.3, mobility: 0.3, bank: 0.4),
                Modifiers = new[] { new ShockModifierSpec(ShockChannel.BankReserve, ShockScopeKind.World, 0.95, 0.85) },
                // At most 3 days from onset; the bank leaving contract ends it sooner.
                Envelope = new ShockEnvelope(6, 60, 60, 6, 72),
                LeadMinHours = 2, LeadMaxHours = 6,
                CooldownDays = 7, RatePerWeek = 0.5,
            });
            rows.Add(new ShockDefinition
            {
                Kind = ShockKind.EasyMoney,
                Domain = ShockDomain.Economic,
                Role = ShockRole.World,
                Axis = ShockAxis.None,
                EffectClass = ShockEffectClass.Modifiers,
                Precondition = EasyMoneyCause,
                Planner = BankPlan,
                EndsWhenBankLeaves = "expand",
                Affinity = Aff(mobility: 0.4, bank: 0.6),
                Modifiers = new[] { new ShockModifierSpec(ShockChannel.BankReserve, ShockScopeKind.World, 1.05, 1.15) },
                Envelope = new ShockEnvelope(6, 60, 60, 6, 72),
                LeadMinHours = 2, LeadMaxHours = 6,
                CooldownDays = 7, RatePerWeek = 1.0,
            });
        }

        // ---- commodities ----

        /// <summary>The item a commodity shock names: the key one faction holds the largest share of.</summary>
        private sealed class CommodityPick
        {
            public string Key;
            public string Holder;
            /// <summary>The holder's share of the stock held at owned nodes, 0..1.</summary>
            public double Share;
            /// <summary>Owned nodes that consume the key.</summary>
            public int Consumers;

            public string Cause()
            {
                return ShockDefinitions.Cause("item=" + Key, "holder=" + Holder, "share=" + F3(Share), "consumers=" + Consumers.ToString(Inv));
            }
        }

        /// <summary>
        /// The item key a commodity shock would name: among keys consumed at
        /// <see cref="CommodityMinConsumers"/> or more owned nodes and held in stock, whose largest holder
        /// passes <paramref name="holderOk"/>, the one with the largest holder share (then more consumers,
        /// then the key's ordinal order). Null when no key qualifies. One pass over the owned nodes.
        /// </summary>
        private static CommodityPick PickCommodity(ShockContext ctx, Func<ShockContext, string, bool> holderOk)
        {
            WorldModel w = ctx.World;
            ShockFacts f = ctx.Facts;
            if (w == null || w.Graph == null || f == null) return null;
            var consumers = new Dictionary<string, int>(StringComparer.Ordinal);
            var stock = new Dictionary<string, Dictionary<string, long>>(StringComparer.Ordinal);
            var ids = new List<string>(w.Graph.Nodes.Keys);
            ids.Sort(StringComparer.Ordinal);
            foreach (string id in ids)
            {
                SpatialNode n = w.Graph.Nodes[id];
                string owner = n != null ? n.OwnerFactionTag : null;
                if (owner == null || !f.InRoster(owner)) continue;
                foreach (KeyValuePair<string, double> kv in n.DemandHistory)
                {
                    if (kv.Value <= 0 || string.IsNullOrEmpty(kv.Key)) continue;
                    int c;
                    consumers.TryGetValue(kv.Key, out c);
                    consumers[kv.Key] = c + 1;
                }
                foreach (KeyValuePair<string, long> kv in n.Inventory)
                {
                    if (kv.Value <= 0 || string.IsNullOrEmpty(kv.Key)) continue;
                    Dictionary<string, long> by;
                    if (!stock.TryGetValue(kv.Key, out by)) { by = new Dictionary<string, long>(StringComparer.Ordinal); stock[kv.Key] = by; }
                    long have;
                    by.TryGetValue(owner, out have);
                    by[owner] = have + kv.Value;
                }
            }

            var keys = new List<string>(consumers.Keys);
            keys.Sort(StringComparer.Ordinal);
            CommodityPick best = null;
            foreach (string key in keys)
            {
                int c = consumers[key];
                Dictionary<string, long> by;
                if (c < CommodityMinConsumers || !stock.TryGetValue(key, out by)) continue;
                ItemKind kind;
                if (!w.TryGetInventoryItemKind(key, out kind)) continue;
                long total = 0, top = 0;
                string holder = null;
                var owners = new List<string>(by.Keys);
                owners.Sort(StringComparer.Ordinal);
                foreach (string o in owners)
                {
                    total += by[o];
                    if (by[o] > top) { top = by[o]; holder = o; }
                }
                if (total <= 0 || holder == null || !holderOk(ctx, holder)) continue;
                double share = top / (double)total;
                if (best == null || share > best.Share || (share == best.Share && c > best.Consumers))
                    best = new CommodityPick { Key = key, Holder = holder, Share = share, Consumers = c };
            }
            return best;
        }

        /// <summary>A boom favours a holder that is not the dominant faction: an awake NPC that may be
        /// empowered.</summary>
        private static bool BoomHolder(ShockContext ctx, string tag)
        {
            ShockFacts f = ctx.Facts;
            return f.IsPartner(tag) && tag != f.Dominant;
        }

        /// <summary>A glut falls on the dominant faction's stock, and only where the dominant could be
        /// the target of a harmful shock.</summary>
        private static bool GlutHolder(ShockContext ctx, string tag)
        {
            ShockFacts f = ctx.Facts;
            return tag == f.Dominant && !f.IsPlayer(tag) && !f.IsDormant(tag) && !f.AtFloor(tag)
                && (ctx.Tuning == null || f.Nodes(tag) > ctx.Tuning.ShockMinNodes);
        }

        /// <summary>An item consumed across the world that a faction other than the dominant holds most of.</summary>
        private static bool BoomCause(ShockContext ctx, string target, out string cause)
        {
            return CommodityCause(PickCommodity(ctx, BoomHolder), out cause);
        }

        /// <summary>An item consumed across the world that the dominant faction holds most of.</summary>
        private static bool GlutCause(ShockContext ctx, string target, out string cause)
        {
            return CommodityCause(PickCommodity(ctx, GlutHolder), out cause);
        }

        private static bool CommodityCause(CommodityPick pick, out string cause)
        {
            if (pick == null) { cause = "no_held_commodity"; return false; }
            cause = pick.Cause();
            return pick.Share >= CommodityHolderShare;
        }

        private static bool CommodityPlan(CommodityPick pick, ShockPlan plan)
        {
            if (pick == null) return false;
            plan.Modifiers.Add(new ShockPlannedModifier(0, ShockScope.Item(pick.Key), 1.0));
            plan.Scope = ShockScope.Item(pick.Key);
            return true;
        }

        // ---- the central bank ----

        private static bool BankPlan(ShockContext ctx, string target, ShockPlan plan)
        {
            plan.Modifiers.Add(new ShockPlannedModifier(0, ShockScope.World, 1.0));
            plan.Scope = ShockScope.World;
            return true;
        }

        /// <summary>The money supply above the bank's target.</summary>
        private static bool CrunchCause(ShockContext ctx, string target, out string cause)
        {
            WorldModel w = ctx.World;
            if (w == null) { cause = "no_world"; return false; }
            long supply = w.GetCurrentMoneySupply();
            long goal = w.GetTargetMoneySupply(ctx.States);
            cause = Cause("supply=" + supply.ToString(Inv), "target=" + goal.ToString(Inv));
            return goal > 0 && supply > goal;
        }

        /// <summary>The bank holding, neither buying nor levying, for <see cref="EasyMoneyHoldHours"/> or
        /// more, as the stagnation index's bank-dwell indicator read it on the last beat.</summary>
        private static bool EasyMoneyCause(ShockContext ctx, string target, out string cause)
        {
            StagnationReading r = ctx.Reading;
            if (r == null || !r.BankDwellHours.HasValue) { cause = "bank=unread"; return false; }
            double hours = r.BankDwellHours.Value;
            cause = Cause("bank=" + (r.BankMode ?? "-"), "hold_h=" + hours.ToString("0.0", Inv), "line_h=" + EasyMoneyHoldHours.ToString("0", Inv));
            return string.Equals(r.BankMode, "hold", StringComparison.Ordinal) && hours >= EasyMoneyHoldHours;
        }
    }
}
