using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Factions.Wire;
using Sandbox.ModAPI;
using VRage.Game;
using VRage.Game.Components;
using VRage.ObjectBuilders;

namespace FactionsUI.Store;

/// <summary>
/// The client end of the store's Ships tab: one store block's grid offers, the bill of the one the
/// player selected, and that hull's blueprint for the preview.
///
/// <para><b>Request and response, one question at a time.</b> The list is asked for when the
/// window opens and again after a purchase. A detail is asked for on each selection. An answer that
/// does not match the current question (another store block, or an offer the player has already
/// moved off) is dropped, so a slow answer can never put one hull's bill under another's name.</para>
///
/// <para><b>Blueprints are cached by hash.</b> A detail request carries the hash this client already
/// holds for that prefab, and the server sends the chunks only when its own hash differs. The hash
/// is of the compressed blueprint, so a new version of a design has a new hash. Chunks are
/// reassembled by <see cref="BlueprintChunkAssembler"/>; inflating and parsing a finished one runs
/// off the game thread and hands the grids back on it.</para>
/// </summary>
[MySessionComponentDescriptor(MyUpdateOrder.NoUpdate)]
public class StoreShipsComponent : MySessionComponentBase
{
    /// <summary>How many parsed blueprints are kept. A large hull's object builders run to tens of
    /// megabytes, and a player browsing one store rarely returns to more than a handful.</summary>
    private const int MaxCachedBlueprints = 8;

    internal static StoreShipsComponent Instance { get; private set; }

    /// <summary>True when the server grants the Ships tab to this client.</summary>
    internal static bool Available
    {
        get
        {
            UplinkComponent uplink = UplinkComponent.Instance;
            return uplink != null && uplink.HasFeature(WireFeatures.StoreShips);
        }
    }

    /// <summary>The store block the current question is about; 0 when none.</summary>
    internal long StoreBlockId { get; private set; }

    internal bool HasList { get; private set; }
    internal WireStoreShips List { get; private set; }

    /// <summary>The offer the detail below answers, or is awaited for; 0 when none.</summary>
    internal long DetailItemId { get; private set; }
    internal bool HasDetail { get; private set; }
    internal WireStoreShipDetail Detail { get; private set; }

    /// <summary>The selected hull's grids once they are here; null while they are not.</summary>
    internal MyObjectBuilder_CubeGrid[] Blueprint { get; private set; }

    /// <summary>What the preview is waiting for, for the window to show in place of the hull;
    /// empty once <see cref="Blueprint"/> is set.</summary>
    internal string BlueprintStatus { get; private set; } = "";

    /// <summary>Bumped on every change, so the window polls rather than holds a callback into
    /// controls it may have rebuilt.</summary>
    internal int Revision { get; private set; }

    private readonly BlueprintChunkAssembler _assembler = new BlueprintChunkAssembler();
    private readonly Dictionary<string, MyObjectBuilder_CubeGrid[]> _blueprints =
        new Dictionary<string, MyObjectBuilder_CubeGrid[]>(StringComparer.Ordinal);
    private readonly LinkedList<string> _blueprintOrder = new LinkedList<string>();
    private readonly Dictionary<string, string> _hashByPrefab = new Dictionary<string, string>(StringComparer.Ordinal);

    private string _detailPrefabId;
    private string _wantedHash;
    private bool _askedWithoutCache;

    public override void LoadData()
    {
        Instance = this;
        UplinkComponent.RegisterHandler(WireMessageKind.StoreShipsSnapshot, OnList);
        UplinkComponent.RegisterHandler(WireMessageKind.StoreShipDetail, OnDetail);
        UplinkComponent.RegisterHandler(WireMessageKind.StoreShipBlueprintChunk, OnChunk);
    }

    protected override void UnloadData()
    {
        Instance = null;
        _blueprints.Clear();
        _blueprintOrder.Clear();
        _hashByPrefab.Clear();
        Blueprint = null;
    }

    // ---- Asking -------------------------------------------------------------------------------

    /// <summary>Asks for <paramref name="storeBlockId"/>'s grid offers. A different block than the
    /// last drops everything held about the old one first.</summary>
    internal void RequestList(long storeBlockId)
    {
        if (storeBlockId != StoreBlockId)
        {
            StoreBlockId = storeBlockId;
            HasList = false;
            List = default(WireStoreShips);
            ClearDetail();
            Revision++;
        }
        if (!Available || storeBlockId == 0) return;
        Send(FactionsWire.WriteStoreShipsRequest(storeBlockId), "store ships request");
    }

    /// <summary>Asks for one offer's bill, and its blueprint unless this client already holds the
    /// one the server has.</summary>
    internal void RequestDetail(long storeItemId, string prefabId)
    {
        ClearDetail();
        DetailItemId = storeItemId;
        _detailPrefabId = prefabId ?? "";
        _askedWithoutCache = false;
        BlueprintStatus = "Asking the store for this hull...";
        Revision++;
        SendDetailRequest(HeldHash(_detailPrefabId));
    }

    /// <summary>Forgets the store block, for a window that is closing.</summary>
    internal void Clear()
    {
        StoreBlockId = 0;
        HasList = false;
        List = default(WireStoreShips);
        ClearDetail();
        Revision++;
    }

    private void ClearDetail()
    {
        DetailItemId = 0;
        _detailPrefabId = null;
        _wantedHash = null;
        HasDetail = false;
        Detail = default(WireStoreShipDetail);
        Blueprint = null;
        BlueprintStatus = "";
    }

    private void SendDetailRequest(string haveHash)
    {
        if (!Available || StoreBlockId == 0 || DetailItemId == 0) return;
        Send(FactionsWire.WriteStoreShipDetailRequest(StoreBlockId, DetailItemId, haveHash ?? ""), "store ship detail request");
    }

    private string HeldHash(string prefabId)
    {
        string hash;
        if (prefabId != null && _hashByPrefab.TryGetValue(prefabId, out hash) && _blueprints.ContainsKey(hash)) return hash;
        return "";
    }

    private static void Send(byte[] message, string what)
    {
        try
        {
            MyAPIGateway.Multiplayer.SendMessageToServer(FactionsWire.ChannelId, message, true);
        }
        catch (Exception ex)
        {
            Plugin.Log(what + " failed: " + ex);
        }
    }

    // ---- Answers ------------------------------------------------------------------------------

    private void OnList(byte[] data)
    {
        WireStoreShips s;
        if (!FactionsWire.TryReadStoreShips(data, out s))
        {
            Plugin.Log("STORE_SHIPS unreadable");
            return;
        }
        if (s.StoreBlockId != StoreBlockId) return;
        List = s;
        HasList = true;
        Revision++;
    }

    private void OnDetail(byte[] data)
    {
        WireStoreShipDetail d;
        if (!FactionsWire.TryReadStoreShipDetail(data, out d))
        {
            Plugin.Log("STORE_SHIP_DETAIL unreadable");
            return;
        }
        if (d.StoreBlockId != StoreBlockId || d.StoreItemId != DetailItemId || DetailItemId == 0) return;

        Detail = d;
        HasDetail = true;
        Revision++;

        if (!d.Ok)
        {
            BlueprintStatus = string.IsNullOrEmpty(d.Reason) ? "The store did not answer for this hull." : d.Reason;
            // The list this selection came from may be out of date: the offer sold, or the store
            // rewrote its offers. Ask again, so the rows on screen are the store's current ones.
            BlueprintStatus += " Refreshing the list.";
            RequestList(StoreBlockId);
            return;
        }
        if (string.IsNullOrEmpty(d.BlueprintHash))
        {
            BlueprintStatus = "The store could not send this hull's blueprint, so there is no preview.";
            return;
        }

        _hashByPrefab[d.PrefabId ?? _detailPrefabId ?? ""] = d.BlueprintHash;
        MyObjectBuilder_CubeGrid[] held;
        if (_blueprints.TryGetValue(d.BlueprintHash, out held))
        {
            Touch(d.BlueprintHash);
            Blueprint = held;
            BlueprintStatus = "";
            return;
        }

        _wantedHash = d.BlueprintHash;
        if (d.BlueprintChunks == 0)
        {
            // The server believed this client held the blueprint, but it has since been evicted
            // here. Asked once more with nothing claimed; a second miss is shown, not retried.
            if (_askedWithoutCache)
            {
                BlueprintStatus = "The store sent no blueprint for this hull.";
                return;
            }
            _askedWithoutCache = true;
            BlueprintStatus = "Asking the store for this hull's blueprint...";
            SendDetailRequest("");
            return;
        }
        BlueprintStatus = Progress(d.BlueprintHash, d.BlueprintChunks, d.BlueprintBytes);
    }

    private void OnChunk(byte[] data)
    {
        WireBlueprintChunk chunk;
        if (!FactionsWire.TryReadBlueprintChunk(data, out chunk))
        {
            Plugin.Log("STORE_SHIP_BLUEPRINT unreadable");
            return;
        }

        byte[] compressed;
        if (!_assembler.Add(chunk, out compressed))
        {
            if (string.Equals(chunk.Hash, _wantedHash, StringComparison.Ordinal))
            {
                BlueprintStatus = Progress(chunk.Hash, chunk.Count, HasDetail ? Detail.BlueprintBytes : 0);
                Revision++;
            }
            return;
        }

        string hash = chunk.Hash;
        if (string.Equals(hash, _wantedHash, StringComparison.Ordinal))
        {
            BlueprintStatus = "Reading the blueprint...";
            Revision++;
        }
        Task.Run(() =>
        {
            string error;
            MyObjectBuilder_CubeGrid[] grids = Decode(compressed, out error);
            MyAPIGateway.Utilities.InvokeOnGameThread(() => OnDecoded(hash, grids, error));
        });
    }

    /// <summary>Game thread. A blueprint nobody is waiting for any more is still cached: the player
    /// may well click back to it.</summary>
    private void OnDecoded(string hash, MyObjectBuilder_CubeGrid[] grids, string error)
    {
        if (Instance != this) return;
        bool wanted = string.Equals(hash, _wantedHash, StringComparison.Ordinal);
        if (grids == null)
        {
            Plugin.Log("store ship blueprint unreadable hash=" + hash + " reason=" + error);
            if (wanted)
            {
                BlueprintStatus = "The blueprint arrived but could not be read: " + error;
                Revision++;
            }
            return;
        }

        Remember(hash, grids);
        if (!wanted) return;
        Blueprint = grids;
        BlueprintStatus = "";
        Revision++;
    }

    /// <summary>Worker thread. Inflates within the wire's bound and parses the definitions document
    /// the server wrote.</summary>
    private static MyObjectBuilder_CubeGrid[] Decode(byte[] compressed, out string error)
    {
        error = null;
        try
        {
            byte[] raw;
            if (!FactionsWire.TryInflateBlueprint(compressed, FactionsWire.MaxBlueprintInflatedBytes, out raw))
            {
                error = "it is not valid compressed data, or it is larger than " + (FactionsWire.MaxBlueprintInflatedBytes >> 20) + " MB";
                return null;
            }
            MyObjectBuilder_Definitions defs;
            ulong size;
            if (!MyObjectBuilderSerializer.DeserializeXML(raw, out defs, out size) || defs == null
                || defs.Prefabs == null || defs.Prefabs.Length == 0 || defs.Prefabs[0] == null)
            {
                error = "it holds no design";
                return null;
            }
            MyObjectBuilder_CubeGrid[] grids = defs.Prefabs[0].CubeGrids;
            if (grids == null || grids.Length == 0)
            {
                error = "its design holds no grids";
                return null;
            }
            return grids;
        }
        catch (Exception ex)
        {
            error = ex.GetType().Name + ": " + ex.Message;
            return null;
        }
    }

    private void Remember(string hash, MyObjectBuilder_CubeGrid[] grids)
    {
        if (_blueprints.ContainsKey(hash))
        {
            _blueprints[hash] = grids;
            Touch(hash);
            return;
        }
        _blueprints[hash] = grids;
        _blueprintOrder.AddLast(hash);
        while (_blueprintOrder.Count > MaxCachedBlueprints)
        {
            _blueprints.Remove(_blueprintOrder.First.Value);
            _blueprintOrder.RemoveFirst();
        }
    }

    private void Touch(string hash)
    {
        if (_blueprintOrder.Remove(hash)) _blueprintOrder.AddLast(hash);
    }

    private string Progress(string hash, int count, int bytes)
    {
        int received, total;
        if (!_assembler.TryProgress(hash, out received, out total))
        {
            received = 0;
            total = count;
        }
        string size = bytes > 0 ? " (" + Math.Max(1, bytes / 1024) + " KB)" : "";
        return "Receiving the blueprint" + size + ": " + received + " of " + total + " parts.";
    }
}
