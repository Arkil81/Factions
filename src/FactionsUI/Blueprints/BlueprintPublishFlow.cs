using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using Factions.Wire;
using FactionsUI.Ships;
using Sandbox.Game.GUI;
using Sandbox.Game.Gui;
using Sandbox.ModAPI;
using VRage.Game;
using VRage.ObjectBuilders;
using VRage.ObjectBuilders.Private;

namespace FactionsUI.Blueprints;

/// <summary>What the dialog shows and the publish sends, read from one loaded blueprint.</summary>
internal sealed class LoadedBlueprint
{
    public string Name;
    public bool Station;
    public int Blocks;
    public int Grids;
    public byte[] Compressed;
    public ulong WorkshopId;
    public ulong WorkshopOwner;
    public string WorkshopTitle;
}

/// <summary>
/// From the selected row of the blueprint window to a <see cref="LoadedBlueprint"/>: the path and
/// the workshop entry are read on the game thread, and the load, the serialisation and the
/// compression run on a worker, as SE's own copy-to-clipboard loads off the game thread. The
/// loaders are SE's (<see cref="MyBlueprintUtils"/>), one per blueprint type.
///
/// <para>The kind shown is the root grid's: a blueprint whose largest grid is static is a station.
/// The server reads it the same way and has the last word.</para>
/// </summary>
internal static class BlueprintPublishFlow
{
    /// <summary>True while a blueprint is being loaded for the dialog.</summary>
    internal static bool Loading { get; private set; }

    internal static bool CanPublish(MyBlueprintItemInfo selected)
    {
        if (selected == null || selected.IsDirectory) return false;
        switch (selected.Type)
        {
            case MyBlueprintTypeEnum.LOCAL:
            case MyBlueprintTypeEnum.DEFAULT:
            case MyBlueprintTypeEnum.CLOUD:
                return selected.Data != null || selected.Type == MyBlueprintTypeEnum.CLOUD;
            case MyBlueprintTypeEnum.WORKSHOP:
                return selected.Item != null;
            default:
                return false;
        }
    }

    internal static void Start(MyGuiBlueprintScreen_Reworked screen, MyBlueprintItemInfo selected)
    {
        if (Loading || !CanPublish(selected)) return;

        MyBlueprintTypeEnum type = selected.Type;
        string path = null;
        ulong workshopId = 0, owner = 0;
        string service = null, title = null;
        switch (type)
        {
            case MyBlueprintTypeEnum.LOCAL:
                path = Path.Combine(MyBlueprintUtils.BLUEPRINT_FOLDER_LOCAL, screen.GetCurrentLocalDirectory(), selected.Data.Name, "bp.sbc");
                break;
            case MyBlueprintTypeEnum.DEFAULT:
                path = Path.Combine(MyBlueprintUtils.BLUEPRINT_DEFAULT_DIRECTORY, selected.Data.Name, "bp.sbc");
                break;
            case MyBlueprintTypeEnum.WORKSHOP:
                path = selected.Item.Folder;
                workshopId = selected.Item.Id;
                owner = selected.Item.OwnerId;
                service = selected.Item.ServiceName;
                title = selected.Item.Title;
                break;
        }
        string name = selected.BlueprintName ?? (selected.Data != null ? selected.Data.Name : null) ?? title ?? "";

        Loading = true;
        Task.Run(() =>
        {
            LoadedBlueprint loaded = null;
            string error = null;
            try
            {
                MyObjectBuilder_Definitions defs;
                switch (type)
                {
                    case MyBlueprintTypeEnum.WORKSHOP:
                        defs = MyBlueprintUtils.LoadWorkshopPrefab(path, workshopId, service);
                        break;
                    case MyBlueprintTypeEnum.CLOUD:
                        defs = MyBlueprintUtils.LoadPrefabFromCloud(selected);
                        break;
                    default:
                        defs = path != null && File.Exists(path) ? MyBlueprintUtils.LoadPrefab(path) : null;
                        break;
                }
                loaded = Pack(defs, out error);
                if (loaded != null)
                {
                    loaded.Name = name;
                    loaded.WorkshopId = workshopId;
                    loaded.WorkshopOwner = owner;
                    loaded.WorkshopTitle = title;
                }
                else if (error == null && type == MyBlueprintTypeEnum.WORKSHOP)
                {
                    error = "The workshop blueprint is not downloaded yet. Open it once (or copy it to the clipboard), then publish.";
                }
            }
            catch (Exception ex)
            {
                Plugin.Log("blueprint publish: loading failed: " + ex);
                loaded = null;
                error = "The blueprint could not be loaded.";
            }
            MyAPIGateway.Utilities.InvokeOnGameThread(() =>
            {
                Loading = false;
                Patches.BlueprintScreenPublishPatch.RefreshOpen();
                if (loaded == null)
                {
                    TerminalShipAssetsComponent.ShowMessage("Not published", error ?? "The blueprint could not be loaded.");
                    return;
                }
                BlueprintPublishScreen.Open(loaded);
            });
        });
    }

    /// <summary>The grids of <paramref name="defs"/> as a definitions document, compressed, with
    /// what the dialog shows. Worker thread.</summary>
    private static LoadedBlueprint Pack(MyObjectBuilder_Definitions defs, out string error)
    {
        error = null;
        MyObjectBuilder_CubeGrid[] grids = null;
        if (defs != null && defs.ShipBlueprints != null && defs.ShipBlueprints.Length > 0 && defs.ShipBlueprints[0] != null)
            grids = defs.ShipBlueprints[0].CubeGrids;
        if (grids == null || grids.Length == 0) return null;

        int blocks = 0, largest = -1;
        bool station = false;
        foreach (MyObjectBuilder_CubeGrid g in grids)
        {
            int n = g?.CubeBlocks?.Count ?? 0;
            blocks += n;
            if (n > largest)
            {
                largest = n;
                station = g != null && g.IsStatic;
            }
        }

        var prefab = MyObjectBuilderSerializerKeen.CreateNewObject<MyObjectBuilder_PrefabDefinition>();
        prefab.Id = new SerializableDefinitionId(typeof(MyObjectBuilder_PrefabDefinition), "blueprint");
        prefab.CubeGrids = grids;
        var doc = MyObjectBuilderSerializerKeen.CreateNewObject<MyObjectBuilder_Definitions>();
        doc.Prefabs = new[] { prefab };
        byte[] raw;
        using (var ms = new MemoryStream())
        {
            if (!MyObjectBuilderSerializerKeen.SerializeXML(ms, doc))
            {
                error = "The blueprint could not be prepared for sending.";
                return null;
            }
            raw = ms.ToArray();
        }
        byte[] compressed = FactionsWire.CompressBlueprint(raw);
        if (compressed.Length > FactionsWire.MaxPublishCompressedBytes)
        {
            error = "That blueprint is too large to publish (" + (compressed.Length >> 20) + " MB compressed; the limit is "
                    + (FactionsWire.MaxPublishCompressedBytes >> 20) + " MB).";
            return null;
        }
        return new LoadedBlueprint { Station = station, Blocks = blocks, Grids = grids.Length, Compressed = compressed };
    }

    /// <summary>A default name the server's rule leaves as it is: letters, digits, - and _, spaces as
    /// underscores, at most 60 characters.</summary>
    internal static string DefaultName(string name)
    {
        var sb = new StringBuilder();
        foreach (char c in name ?? "")
        {
            if (char.IsLetterOrDigit(c) || c == '-' || c == '_') sb.Append(c);
            else if (c == ' ') sb.Append('_');
            if (sb.Length >= 60) break;
        }
        return sb.ToString();
    }
}
