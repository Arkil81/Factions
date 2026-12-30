using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Factions.Core;
using NLog;
using Sandbox.Game;                      // MyInventory
using Sandbox.Game.Entities;             // MyCubeGrid, MyEntities
using Sandbox.Game.Entities.Cube;        // MySlimBlock
using Sandbox.Game.GameSystems;          // MyDamageSystem
using Sandbox.ModAPI;
using VRage;                             // MyFixedPoint
using VRage.Game;
using VRage.Game.ModAPI;                 // MyDamageInformation
using VRage.ObjectBuilders;

namespace Factions
{
    /// <summary>
    /// Machines a mod runs on the stations and ships Factions spawns (docs/mod-compatibility.md,
    /// "Machines run by a mod"): tells the mod when a grid is being built, stands, has its supplies,
    /// is in a fight and goes, and puts the fuel into the blocks the mod names.
    ///
    /// <para>Each step is one mod message on <see cref="MachineSupplies.Channel"/>; a listener writes
    /// its answer into the message's own dictionary before it returns. With no listener
    /// <see cref="Complete"/> records nothing, and everything after it does nothing.</para>
    ///
    /// <para><b>Stations</b> are fed from node stock with their magazines, by the authority or by an
    /// agent on its grant. <b>Ships</b> are filled here and kept filled while they are out: a fleet
    /// pays for its reactor fuel at departure (<see cref="FuelDraw"/>), so what is aboard is not
    /// charged again. Either way a grid holds the load for two top-ups, never what its design was
    /// scanned with.</para>
    ///
    /// <para>Game thread, except <see cref="UnderFire"/> and the damage handler, which only stamp a
    /// time.</para>
    /// </summary>
    internal static class SpawnedMachines
    {
        private static readonly Logger Log = LogManager.GetLogger(FactionsPlugin.PluginName);

        /// <summary>How long after the last hit a fight counts as over.</summary>
        private static readonly TimeSpan AlertHold = TimeSpan.FromSeconds(60);

        private sealed class Standing
        {
            public string Name;
            public bool Station;
            public List<long> Grids;
            public HashSet<long> Blocks;
            public Dictionary<string, long> Load;
            public Func<bool> Fighting;
            public bool Supplied;
            public bool Alert;
            public long LastHitTicks;
            public DateTime ToppedUpUtc;
        }

        private static readonly Dictionary<long, Standing> ByGrid = new Dictionary<long, Standing>();
        private static readonly List<Standing> All = new List<Standing>();
        private static readonly HashSet<long> FuelBlocks = new HashSet<long>();
        private static MyDamageSystem _damage;
        private static DateTime _nextTick;
        private static bool _sendFailed;

        /// <summary>The live tuning, for the top-up interval. Set by whichever side runs here.</summary>
        internal static FactionTuning Tuning;

        private static double TopUpSeconds { get { return Tuning != null ? Math.Max(0, Tuning.StationMunitionTopUpSeconds) : 0; } }

        // ---- the spawn ---------------------------------------------------------------------------

        /// <summary>The first blocks of these grids are about to be added, under these ids.</summary>
        internal static void Building(IList<long> gridIds)
        {
            if (gridIds == null || gridIds.Count == 0) return;
            Send(MachineSupplies.Message(MachineSupplies.StepBuilding, new List<long>(gridIds).ToArray()));
        }

        /// <summary>The last block is in. Records what the grids' machines need and returns true when
        /// a mod answered for them. <paramref name="name"/> is the node id for a station.</summary>
        internal static bool Complete(string name, IList<MyCubeGrid> grids, bool station, Func<bool> fighting = null)
        {
            List<long> ids = IdsOf(grids);
            if (ids.Count == 0) return false;
            Dictionary<string, object> m = MachineSupplies.Message(MachineSupplies.StepComplete, ids.ToArray());
            m["station"] = station;
            if (!Send(m) || (!m.ContainsKey("needs") && !m.ContainsKey("perHour") && !m.ContainsKey("blocks"))) return false;

            Forget(ids);
            var s = new Standing
            {
                Name = name, Station = station, Grids = ids, Fighting = fighting,
                Blocks = new HashSet<long>(MachineSupplies.Ids(m, "blocks")),
                Load = MachineSupplies.Load(MachineSupplies.Quantities(m, "needs"), MachineSupplies.Quantities(m, "perHour"), TopUpSeconds),
            };
            All.Add(s);
            foreach (long id in ids) ByGrid[id] = s;
            FuelBlocks.UnionWith(s.Blocks);
            return true;
        }

        /// <summary>What the grids' machines are to be loaded with; null when they have none.</summary>
        internal static Dictionary<string, long> LoadOf(IList<MyCubeGrid> grids)
        {
            Standing s = Of(grids);
            return s != null ? s.Load : null;
        }

        /// <summary>Whether a mod fuels this block, so the game's free station refill must not.</summary>
        internal static bool Fuels(MyCubeBlock block)
        {
            return block != null && FuelBlocks.Contains(block.EntityId);
        }

        /// <summary>Removes the fuel the design was scanned with from the machines' blocks.</summary>
        internal static void Strip(IList<MyCubeGrid> grids)
        {
            Standing s = Of(grids);
            if (s == null) return;
            foreach (MyInventory inv in Inventories(s))
            {
                var fuels = new HashSet<MyDefinitionId>();
                foreach (var item in inv.GetItems())
                    if (item.Content != null && item.Content.TypeId == typeof(MyObjectBuilder_Ingot)) fuels.Add(item.Content.GetId());
                foreach (MyDefinitionId fuel in fuels) inv.RemoveItemsOfType(inv.GetItemAmount(fuel), fuel);
            }
        }

        /// <summary>Places the supplies in <paramref name="pool"/> aboard, taking what is placed out of
        /// it, and returns what was placed. Gas is placed whole: the mod fills it in when it is
        /// told.</summary>
        internal static Dictionary<string, long> Fill(IList<MyCubeGrid> grids, Dictionary<string, long> pool)
        {
            var placed = new Dictionary<string, long>(StringComparer.Ordinal);
            Standing s = Of(grids);
            if (s == null || pool == null) return placed;
            foreach (string key in new List<string>(pool.Keys))
            {
                long left = pool[key];
                if (left <= 0 || !MachineSupplies.IsSupply(key)) continue;
                long put = InventoryKeyMapper.IsGasKey(key) ? left : Place(s, key, left);
                if (put <= 0) continue;
                placed[key] = put;
                pool[key] = left - put;
            }
            return placed;
        }

        private static long Place(Standing s, string key, long amount)
        {
            MyDefinitionId fuel = FuelOf(key);
            var takers = new List<MyInventory>();
            foreach (MyInventory inv in Inventories(s)) if (inv.CheckConstraint(fuel)) takers.Add(inv);
            long left = amount;
            for (int i = 0; i < takers.Count && left > 0; i++)
            {
                // An even share each, what one has no room for going to those after it.
                long share = (left + takers.Count - i - 1) / (takers.Count - i);
                long put = Math.Min(share, (long)takers[i].ComputeAmountThatFits(fuel));
                if (put <= 0) continue;
                var item = (MyObjectBuilder_PhysicalObject)MyObjectBuilderSerializer.CreateNewObject(fuel);
                if (takers[i].AddItems((MyFixedPoint)(double)put, item)) left -= put;
            }
            return amount - left;
        }

        /// <summary>The first load is aboard: hands the machines to the mod's crew. Returns the
        /// mod's answer for the log, or null when these grids have none.</summary>
        internal static string Supplied(IList<MyCubeGrid> grids, IDictionary<string, long> placed)
        {
            Standing s = Of(grids);
            if (s == null || s.Supplied) return null;
            Dictionary<string, object> m = MachineSupplies.Message(MachineSupplies.StepSupplied, s.Grids.ToArray());
            m["given"] = MachineSupplies.Given(placed);
            m["alert"] = s.Alert;
            Send(m);
            s.Supplied = true;
            s.ToppedUpUtc = DateTime.UtcNow;

            var text = new StringBuilder("machines=");
            text.Append(MachineSupplies.Text(m, "state") ?? "no-answer").Append(" supplies=");
            if (s.Load.Count == 0) text.Append("none");
            bool first = true;
            foreach (KeyValuePair<string, long> want in s.Load)
            {
                long got = 0;
                if (placed != null) placed.TryGetValue(want.Key, out got);
                if (!first) text.Append(',');
                first = false;
                text.Append(want.Key).Append('=').Append(got.ToString(CultureInfo.InvariantCulture))
                    .Append('/').Append(want.Value.ToString(CultureInfo.InvariantCulture));
            }
            string why = MachineSupplies.Text(m, "why");
            if (!string.IsNullOrEmpty(why)) text.Append(" why=\"").Append(why).Append('"');
            return text.ToString();
        }

        /// <summary>Fills the grids' machines without a node behind them and hands them over: a ship,
        /// whose fleet paid at departure, or a station whose guns are not fed from stock.</summary>
        internal static string SupplyFree(IList<MyCubeGrid> grids)
        {
            Standing s = Of(grids);
            if (s == null) return null;
            try
            {
                Strip(grids);
                return Supplied(grids, Fill(grids, new Dictionary<string, long>(s.Load, StringComparer.Ordinal)));
            }
            catch (Exception ex)
            {
                Log.Warn(ex, "Spawned machines: supplying " + s.Name + " failed");
                return null;
            }
        }

        // ---- while it stands ---------------------------------------------------------------------

        /// <summary>Adds what the machines still hold to <paramref name="into"/>: the fuel in their
        /// blocks and, once they run, the gas aboard as plasma.</summary>
        internal static void Read(IList<MyCubeGrid> grids, Dictionary<string, long> into)
        {
            Standing s = Of(grids);
            if (s == null || into == null) return;
            foreach (string key in s.Load.Keys)
            {
                if (!InventoryKeyMapper.IsGasKey(key)) into[key] = Held(s, key);
            }
            if (!s.Supplied) return;
            Dictionary<string, object> m = MachineSupplies.Message(MachineSupplies.StepReading, s.Grids.ToArray());
            if (!Send(m)) return;
            foreach (KeyValuePair<string, double> kv in MachineSupplies.Quantities(m, "left"))
                if (InventoryKeyMapper.IsGasKey(kv.Key)) into[kv.Key] = (long)Math.Floor(kv.Value);
        }

        /// <summary>A station's grid was replaced by others under new ids.</summary>
        internal static void Moved(long oldGridId, IList<MyCubeGrid> now)
        {
            Standing s;
            if (!ByGrid.TryGetValue(oldGridId, out s)) return;
            foreach (long id in s.Grids) ByGrid.Remove(id);
            s.Grids = IdsOf(now);
            foreach (long id in s.Grids) ByGrid[id] = s;
        }

        /// <summary>The grids are being removed.</summary>
        internal static void Leaving(IList<MyCubeGrid> grids)
        {
            Standing s = Of(grids);
            if (s == null) return;
            Send(MachineSupplies.Message(MachineSupplies.StepLeaving, s.Grids.ToArray()));
            Drop(s);
        }

        /// <summary>Fire absorbed by a station's safe zone.</summary>
        internal static void UnderFire(string nodeId)
        {
            if (nodeId == null || All.Count == 0) return;
            for (int i = 0; i < All.Count; i++)
                if (All[i].Station && All[i].Name == nodeId) All[i].LastHitTicks = DateTime.UtcNow.Ticks;
        }

        /// <summary>Once per frame; works once a second. Tells the mod when a fight starts or ends,
        /// keeps ships fuelled, and forgets grids that are gone.</summary>
        internal static void Tick()
        {
            if (All.Count == 0) return;
            DateTime now = DateTime.UtcNow;
            if (now < _nextTick) return;
            _nextTick = now.AddSeconds(1);
            WatchDamage();
            for (int i = All.Count - 1; i >= 0; i--)
            {
                Standing s = All[i];
                try { Tend(s, now); }
                catch (Exception ex)
                {
                    Log.Warn(ex, "Spawned machines: tending " + s.Name + " failed; left to the mod");
                    Drop(s);
                }
            }
        }

        private static void Tend(Standing s, DateTime now)
        {
            if (!AnyLive(s)) { Drop(s); return; }
            if (!s.Supplied) return;

            bool alert = now.Ticks - s.LastHitTicks < AlertHold.Ticks || (s.Fighting != null && s.Fighting());
            if (alert != s.Alert)
            {
                s.Alert = alert;
                Dictionary<string, object> m = MachineSupplies.Message(MachineSupplies.StepAlert, s.Grids.ToArray());
                m["alert"] = alert;
                Send(m);
                if (DebugTraces.Munitions) Log.Info("MACHINES_ALERT name=" + s.Name + " on=" + alert);
            }
            if (s.Station || TopUpSeconds <= 0 || (now - s.ToppedUpUtc).TotalSeconds < TopUpSeconds) return;
            s.ToppedUpUtc = now;
            foreach (KeyValuePair<string, long> want in s.Load)
            {
                if (InventoryKeyMapper.IsGasKey(want.Key)) continue;
                long gap = want.Value - Held(s, want.Key);
                if (gap > 0) Place(s, want.Key, gap);
            }
        }

        private static long Held(Standing s, string key)
        {
            MyDefinitionId fuel = FuelOf(key);
            double held = 0;
            foreach (MyInventory inv in Inventories(s)) held += (double)inv.GetItemAmount(fuel);
            return (long)Math.Floor(held);
        }

        // ---- plumbing ----------------------------------------------------------------------------

        private static bool Send(Dictionary<string, object> message)
        {
            if (MyAPIGateway.Utilities == null) return false;
            try
            {
                MyAPIGateway.Utilities.SendModMessage(MachineSupplies.Channel, message);
                return true;
            }
            catch (Exception ex)
            {
                if (!_sendFailed) Log.Warn(ex, "Spawned machines: the mod threw on step " + message["step"]);
                _sendFailed = true;
                return false;
            }
        }

        private static void WatchDamage()
        {
            MyDamageSystem system = MyDamageSystem.Static;
            if (system == null || ReferenceEquals(system, _damage)) return;
            system.RegisterAfterDamageHandler(1000, OnAfterDamage);
            _damage = system;
        }

        private static void OnAfterDamage(object target, MyDamageInformation info)
        {
            if (All.Count == 0 || info.AttackerId == 0) return;
            var block = target as MySlimBlock;
            Standing s;
            if (block == null || block.CubeGrid == null || !ByGrid.TryGetValue(block.CubeGrid.EntityId, out s)) return;
            s.LastHitTicks = DateTime.UtcNow.Ticks;
        }

        private static Standing Of(IList<MyCubeGrid> grids)
        {
            if (grids == null || ByGrid.Count == 0) return null;
            Standing s;
            for (int i = 0; i < grids.Count; i++)
                if (grids[i] != null && ByGrid.TryGetValue(grids[i].EntityId, out s)) return s;
            return null;
        }

        private static IEnumerable<MyInventory> Inventories(Standing s)
        {
            foreach (long id in s.Blocks)
            {
                MyCubeBlock block;
                if (!MyEntities.TryGetEntityById(id, out block, false) || block == null || block.MarkedForClose || !block.HasInventory) continue;
                for (int i = 0; i < block.InventoryCount; i++)
                {
                    MyInventory inv = block.GetInventory(i);
                    if (inv != null) yield return inv;
                }
            }
        }

        private static MyDefinitionId FuelOf(string stockKey)
        {
            return new MyDefinitionId(typeof(MyObjectBuilder_Ingot), stockKey.Substring(stockKey.IndexOf(':') + 1));
        }

        private static List<long> IdsOf(IList<MyCubeGrid> grids)
        {
            var ids = new List<long>();
            if (grids != null)
                foreach (MyCubeGrid g in grids) if (g != null && !g.MarkedForClose) ids.Add(g.EntityId);
            return ids;
        }

        private static bool AnyLive(Standing s)
        {
            foreach (long id in s.Grids)
            {
                MyCubeGrid g;
                if (MyEntities.TryGetEntityById(id, out g, false) && g != null && !g.MarkedForClose) return true;
            }
            return false;
        }

        private static void Forget(List<long> ids)
        {
            foreach (long id in ids)
            {
                Standing s;
                if (ByGrid.TryGetValue(id, out s)) Drop(s);
            }
        }

        private static void Drop(Standing s)
        {
            All.Remove(s);
            foreach (long id in s.Grids) ByGrid.Remove(id);
            FuelBlocks.ExceptWith(s.Blocks);
        }
    }
}
