using System;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using Factions.Core;
using Factions.Wire;
using NLog;
using Sandbox.Definitions;
using Sandbox.Game.Entities.Blocks;
using Sandbox.Game.World;
using Sandbox.ModAPI;
using VRage.Game;
using VRage.Game.ObjectBuilders.Definitions;

namespace Factions
{
    /// <summary>
    /// The server half of the store's Ships tab (FAC-557): a store block's grid offers, and for the
    /// one a player selects, its bill and its blueprint for the client's live render.
    ///
    /// <para><b>Every grid offer, one shape.</b> A Factions shelf hull and an offer SE generated
    /// itself are both a <c>MyStoreItem</c> of <c>ItemTypes.Grid</c> in the station's
    /// <c>StoreItems</c>, and both are resolved here: the client holds no definition for a capture
    /// at all, and the bill, the design's origin and the seller are the server's to know.</para>
    ///
    /// <para><b>Off the game thread.</b> Authorising the viewer and finding the item touch entities
    /// and run on the game thread. Walking the blocks, serialising the blueprint and compressing it
    /// read only object builders and definitions, and run on a worker; the answer is sent back on the
    /// game thread. A hull's bill and blueprint do not change within a session, so each is built once
    /// per prefab and kept, up to <see cref="MaxCachedBlueprints"/> blueprints.</para>
    ///
    /// <para>Runs on whichever server holds the store block: the authority on a standalone server, the
    /// agent on a Nexus cluster, where the catalogue and captures are the agent's copies.</para>
    /// </summary>
    internal sealed class StoreShipsManager
    {
        private static readonly Logger Log = LogManager.GetLogger(FactionsPlugin.PluginName);

        private const int MaxCachedBlueprints = 32;

        private readonly Func<TerminalWorld> _world;
        private readonly Func<SePrefabCatalogue> _catalogue;
        private readonly Func<CustomPrefabStore> _captured;
        private readonly UplinkManager _uplink;

        /// <summary>What a listing row knows about a prefab that is not the offer's own: built once.</summary>
        private sealed class Design
        {
            public string Label;
            public int Pcu;
            public int Blocks;
            public string GridSize;
            public long CargoLiters;
            public double Dps;
            public string Propulsion;
            public WireDesignOrigin Origin;
            public string OriginName;
            public string DesignerFactionTag;
            public long DesignedUtcTicks;
            public string Family;
            public int Version;
        }

        private sealed class Bill
        {
            public WireShipComponent[] Components;
            public WireBlockCategoryCount[] Categories;
            public byte[] Compressed;
            public string Hash;
            public List<WireBlueprintChunk> Chunks;
        }

        private readonly Dictionary<string, Design> _designs = new Dictionary<string, Design>(StringComparer.OrdinalIgnoreCase);
        private readonly object _billsLock = new object();
        private readonly Dictionary<string, Bill> _bills = new Dictionary<string, Bill>(StringComparer.OrdinalIgnoreCase);
        private readonly LinkedList<string> _billOrder = new LinkedList<string>();

        /// <summary>The offer each player selected last, so a blueprint finished after they moved on
        /// is kept but not sent. Game thread only.</summary>
        private readonly Dictionary<ulong, long> _latest = new Dictionary<ulong, long>();

        public StoreShipsManager(Func<TerminalWorld> world, Func<SePrefabCatalogue> catalogue,
                                 Func<CustomPrefabStore> captured, UplinkManager uplink)
        {
            _world = world;
            _catalogue = catalogue;
            _captured = captured;
            _uplink = uplink;
            if (_uplink == null) return;
            _uplink.RegisterHandler(WireMessageKind.StoreShipsRequest, OnShipsRequest);
            _uplink.RegisterHandler(WireMessageKind.StoreShipDetailRequest, OnDetailRequest);
        }

        // ---- The list ----------------------------------------------------------------------------

        private void OnShipsRequest(ulong steamId, byte[] data)
        {
            long storeBlockId;
            if (!FactionsWire.TryReadStoreShipsRequest(data, out storeBlockId)) return;

            var answer = new WireStoreShips { StoreBlockId = storeBlockId, Ships = new WireStoreShip[0] };
            try
            {
                StoreViewer viewer;
                string refusal;
                if (!TerminalAccess.TryAuthoriseStoreViewer(_world(), steamId, storeBlockId, out viewer, out refusal))
                {
                    answer.Reason = refusal;
                }
                else
                {
                    answer.Ok = true;
                    answer.Ships = ListShips(viewer).ToArray();
                }
            }
            catch (Exception ex)
            {
                Log.Warn(ex, "Store ships listing failed for store " + storeBlockId + ".");
                answer.Ok = false;
                answer.Ships = new WireStoreShip[0];
                answer.Reason = "The server could not list this store's ships.";
            }
            _uplink.Send(steamId, FactionsWire.WriteStoreShips(answer));
        }

        private List<WireStoreShip> ListShips(StoreViewer viewer)
        {
            var rows = new List<WireStoreShip>();
            MyFactionStation station = viewer.Station;
            if (station == null || station.StoreItems == null) return rows;

            double discount = DockSupplyManager.OffersMultiplier(viewer.IdentityId, station);
            string ownerTag, ownerName;
            FactionNames(MySession.Static.Factions.TryGetFactionById(station.FactionId), out ownerTag, out ownerName);

            foreach (MyStoreItem item in station.StoreItems)
            {
                if (!IsGridOffer(item)) continue;
                if (rows.Count >= FactionsWire.MaxStoreShips) break;

                Design d = DesignOf(item.PrefabName);
                string sellerTag = ownerTag, sellerName = ownerName, shelfTag;
                if (StationStoreManager.TryGetShipListing(item, out shelfTag) && !string.IsNullOrEmpty(shelfTag))
                    FactionNames(MySession.Static.Factions.TryGetFactionByTag(shelfTag), out sellerTag, out sellerName);

                rows.Add(new WireStoreShip
                {
                    StoreItemId = item.Id,
                    PrefabId = item.PrefabName,
                    Label = d.Label,
                    Price = (long)Math.Round(item.PricePerUnit * discount),
                    Count = item.Amount,
                    SellerTag = sellerTag ?? "",
                    SellerName = sellerName ?? "",
                    Pcu = d.Pcu > 0 ? d.Pcu : item.PrefabTotalPcu,
                    Blocks = d.Blocks,
                    GridSize = d.GridSize,
                    CargoLiters = d.CargoLiters,
                    Dps = d.Dps,
                    Propulsion = d.Propulsion,
                    Origin = (byte)d.Origin,
                    OriginName = d.OriginName,
                    DesignerFactionTag = d.DesignerFactionTag,
                    DesignedUtcTicks = d.DesignedUtcTicks,
                    Family = d.Family,
                    Version = d.Version,
                });
            }
            return rows;
        }

        private static bool IsGridOffer(MyStoreItem item)
        {
            return item != null && item.ItemType == ItemTypes.Grid && item.StoreItemType == StoreItemTypes.Offer
                   && item.IsActive && item.Amount > 0 && !string.IsNullOrEmpty(item.PrefabName);
        }

        private static void FactionNames(VRage.Game.ModAPI.IMyFaction faction, out string tag, out string name)
        {
            tag = faction != null ? faction.Tag : "";
            name = faction != null ? faction.Name : "";
        }

        private Design DesignOf(string prefabId)
        {
            Design d;
            if (_designs.TryGetValue(prefabId, out d)) return d;

            d = new Design
            {
                Label = prefabId, GridSize = "", Propulsion = "", OriginName = "", DesignerFactionTag = "", Family = "",
            };
            SePrefabCatalogue catalogue = _catalogue();
            CustomPrefabStore captured = _captured();

            MyObjectBuilder_CubeGrid[] grids;
            MyPrefabDefinition def;
            ResolveGrids(prefabId, captured, out grids, out def);

            if (def != null && !string.IsNullOrEmpty(def.DisplayNameText)) d.Label = def.DisplayNameText;
            else if (grids != null && grids.Length > 0 && !string.IsNullOrEmpty(grids[0].DisplayName)) d.Label = grids[0].DisplayName;

            if (grids != null)
            {
                try
                {
                    var limits = new Dictionary<string, int>();
                    int pcu, totalBlocks;
                    bool overLimits;
                    MyBlockLimits.GetBlockLimits(grids, limits, out pcu, out totalBlocks, out overLimits);
                    d.Pcu = pcu;
                    d.Blocks = totalBlocks;
                }
                catch (Exception ex)
                {
                    Log.Warn(ex, "Could not measure prefab '" + prefabId + "' for the store's Ships tab.");
                }
            }

            if (catalogue != null && catalogue.Contains(prefabId))
            {
                d.GridSize = catalogue.GridSize(prefabId) ?? "";
                d.CargoLiters = catalogue.CargoLiters(prefabId);
                IReadOnlyList<WeaponBand> bands = catalogue.WeaponBands(prefabId);
                if (bands != null)
                    for (int i = 0; i < bands.Count; i++) d.Dps += bands[i].Dps;
                d.Propulsion = BuildOptionsCatalogue.DescribePropulsion(catalogue, prefabId) ?? "";
                d.Family = catalogue.FamilyOf(prefabId) ?? "";
                d.Version = catalogue.VersionOf(prefabId);
            }

            long identityId;
            string factionTag;
            DateTime capturedUtc;
            if (captured != null && captured.TryGetProvenance(prefabId, out identityId, out factionTag, out capturedUtc))
            {
                d.Origin = WireDesignOrigin.PlayerDesign;
                MyIdentity identity = identityId != 0 ? MySession.Static.Players.TryGetIdentity(identityId) : null;
                d.OriginName = identity != null ? identity.DisplayName ?? "" : "";
                // A design published from someone else's workshop blueprint names its author (FAC-438).
                DesignSource source = captured.SourceOf(prefabId);
                if (source != null && source.AuthorSteamId != 0)
                    d.OriginName = (string.IsNullOrEmpty(source.AuthorName) ? "Steam user " + source.AuthorSteamId : source.AuthorName)
                                   + " (workshop)";
                d.DesignerFactionTag = factionTag ?? "";
                d.DesignedUtcTicks = capturedUtc.Ticks;
            }
            else if (def != null && def.Context != null)
            {
                d.Origin = def.Context.IsBaseGame ? WireDesignOrigin.BaseGame : WireDesignOrigin.Mod;
                if (!def.Context.IsBaseGame) d.OriginName = def.Context.ModName ?? "";
            }

            _designs[prefabId] = d;
            return d;
        }

        /// <summary>A prefab's grids, captures first, then SE's definitions: the order
        /// <c>VanillaFleetSpawner.DoSpawn</c> uses, because a capture is never an SE definition.</summary>
        private static bool ResolveGrids(string prefabId, CustomPrefabStore captured,
                                         out MyObjectBuilder_CubeGrid[] grids, out MyPrefabDefinition def)
        {
            def = null;
            grids = null;
            if (string.IsNullOrEmpty(prefabId)) return false;
            if (captured != null && captured.TryGetGrids(prefabId, out grids) && grids != null && grids.Length > 0)
                return true;
            grids = null;
            if (MyDefinitionManager.Static == null) return false;
            try { def = MyDefinitionManager.Static.GetPrefabDefinition(prefabId); }
            catch { def = null; }
            if (def == null || def.CubeGrids == null || def.CubeGrids.Length == 0) return false;
            grids = def.CubeGrids;
            return true;
        }

        // ---- One offer ---------------------------------------------------------------------------

        private void OnDetailRequest(ulong steamId, byte[] data)
        {
            long storeBlockId, storeItemId;
            string have;
            if (!FactionsWire.TryReadStoreShipDetailRequest(data, out storeBlockId, out storeItemId, out have)) return;
            _latest[steamId] = storeItemId;

            var answer = new WireStoreShipDetail
            {
                StoreBlockId = storeBlockId, StoreItemId = storeItemId,
                Components = new WireShipComponent[0], Categories = new WireBlockCategoryCount[0],
            };

            MyObjectBuilder_CubeGrid[] grids = null;
            try
            {
                StoreViewer viewer;
                string refusal;
                MyStoreItem item = null;
                if (!TerminalAccess.TryAuthoriseStoreViewer(_world(), steamId, storeBlockId, out viewer, out refusal))
                    answer.Reason = refusal;
                else if ((item = FindOffer(viewer, storeItemId)) == null)
                    answer.Reason = "That ship is no longer on sale here.";
                else
                {
                    answer.PrefabId = item.PrefabName;
                    MyPrefabDefinition def;
                    if (!ResolveGrids(item.PrefabName, _captured(), out grids, out def))
                        answer.Reason = "The server has no blueprint for this ship.";
                }
            }
            catch (Exception ex)
            {
                Log.Warn(ex, "Store ship detail failed for store " + storeBlockId + " item " + storeItemId + ".");
                answer.Reason = "The server could not read this ship.";
                grids = null;
            }

            if (grids == null)
            {
                _uplink.Send(steamId, FactionsWire.WriteStoreShipDetail(answer));
                return;
            }

            string prefabId = answer.PrefabId;
            Bill cached;
            lock (_billsLock) _bills.TryGetValue(prefabId, out cached);
            if (cached != null)
            {
                SendDetail(steamId, answer, cached, have);
                return;
            }

            MyObjectBuilder_CubeGrid[] source = grids;
            Task.Run(() =>
            {
                Bill bill = null;
                Exception error = null;
                try { bill = BuildBill(source); }
                catch (Exception ex) { error = ex; }
                MyAPIGateway.Utilities.InvokeOnGameThread(() =>
                {
                    if (error != null || bill == null)
                    {
                        if (error != null) Log.Warn(error, "Could not build the bill for prefab '" + prefabId + "'.");
                        answer.Reason = "The server could not read this ship.";
                        _uplink.Send(steamId, FactionsWire.WriteStoreShipDetail(answer));
                        return;
                    }
                    Remember(prefabId, bill);
                    SendDetail(steamId, answer, bill, have);
                });
            });
        }

        private static MyStoreItem FindOffer(StoreViewer viewer, long storeItemId)
        {
            if (viewer.Station == null || viewer.Station.StoreItems == null) return null;
            foreach (MyStoreItem item in viewer.Station.StoreItems)
                if (item != null && item.Id == storeItemId) return IsGridOffer(item) ? item : null;
            return null;
        }

        private void SendDetail(ulong steamId, WireStoreShipDetail answer, Bill bill, string have)
        {
            long latest;
            bool current = !_latest.TryGetValue(steamId, out latest) || latest == answer.StoreItemId;

            answer.Ok = true;
            answer.Reason = "";
            answer.Components = bill.Components;
            answer.Categories = bill.Categories;
            answer.BlueprintHash = bill.Hash ?? "";
            answer.BlueprintBytes = bill.Compressed != null ? bill.Compressed.Length : 0;
            bool sendBlueprint = current && bill.Chunks != null
                                 && !string.Equals(have, bill.Hash, StringComparison.Ordinal);
            answer.BlueprintChunks = sendBlueprint ? bill.Chunks.Count : 0;
            _uplink.Send(steamId, FactionsWire.WriteStoreShipDetail(answer));
            if (!sendBlueprint) return;
            for (int i = 0; i < bill.Chunks.Count; i++)
                _uplink.Send(steamId, FactionsWire.WriteBlueprintChunk(bill.Chunks[i]));
        }

        private void Remember(string prefabId, Bill bill)
        {
            lock (_billsLock)
            {
                if (_bills.ContainsKey(prefabId)) return;
                _bills[prefabId] = bill;
                _billOrder.AddLast(prefabId);
                while (_billOrder.Count > MaxCachedBlueprints)
                {
                    _bills.Remove(_billOrder.First.Value);
                    _billOrder.RemoveFirst();
                }
            }
        }

        /// <summary>Worker thread. Reads definitions and the grids' object builders, writes nothing
        /// shared.</summary>
        private static Bill BuildBill(MyObjectBuilder_CubeGrid[] grids)
        {
            var builder = new ShipBillBuilder();
            foreach (MyObjectBuilder_CubeGrid grid in grids)
            {
                if (grid == null || grid.CubeBlocks == null) continue;
                foreach (MyObjectBuilder_CubeBlock block in grid.CubeBlocks)
                {
                    if (block == null) continue;
                    MyCubeBlockDefinition def;
                    if (!MyDefinitionManager.Static.TryGetCubeBlockDefinition(block.GetId(), out def) || def == null)
                    {
                        builder.AddBlock(WireBlockCategory.Other);
                        continue;
                    }
                    builder.AddBlock(BlockCategories.Of(def));
                    if (def.Components == null) continue;
                    foreach (MyCubeBlockDefinition.Component c in def.Components)
                    {
                        if (c == null || c.Definition == null) continue;
                        builder.AddComponent(c.Definition.Id.SubtypeName, c.Definition.DisplayNameText, c.Count);
                    }
                }
            }

            var bill = new Bill { Components = builder.Components(), Categories = builder.Categories() };
            string xml = CustomPrefabStore.GridsToXml(grids);
            if (!string.IsNullOrEmpty(xml))
            {
                bill.Compressed = FactionsWire.CompressBlueprint(Encoding.UTF8.GetBytes(xml));
                bill.Hash = FactionsWire.BlueprintHash(bill.Compressed);
                bill.Chunks = FactionsWire.SplitBlueprint(bill.Compressed, bill.Hash);
                if (bill.Chunks == null) { bill.Hash = ""; bill.Compressed = null; }
            }
            return bill;
        }
    }
}
