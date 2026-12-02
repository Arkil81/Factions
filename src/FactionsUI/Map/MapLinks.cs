using System;
using Sandbox.Game.Gui;
using Sandbox.Game.Screens.Helpers;
using Sandbox.Game.World;
using Sandbox.Graphics.GUI;
using VRageMath;

namespace FactionsUI.Map;

/// <summary>
/// How any other window shows a place on the map, or puts it in the player's GPS list (FAC-570:
/// MAP-16, KM-15, KM-17, KM-2). Every row that names a station, a fleet or a grid can offer
/// "Show on map" and "GPS" through these three calls and nothing else.
///
/// <para><b>The map is opened from gameplay, never on top of the K menu.</b> The map takes the game
/// camera and draws over the live world; stacked on the terminal it would sit behind the terminal's
/// own backdrop, and the terminal hides itself and the screens under it on its own terms. So
/// <see cref="ShowNode"/> closes the terminal and the calling window, remembers the target, and
/// <see cref="Tick"/> opens the map on the first frame gameplay has focus again. A map that is
/// already open is simply retargeted.</para>
///
/// <para><b>The target is a node id where there is one</b>, so the map selects the marker and its
/// panel shows what the map knows; the position is the fallback for a node this viewer's map does
/// not carry, and the only target for a fleet or a grid.</para>
/// </summary>
public static class MapLinks
{
    /// <summary>How long a link waits for gameplay to get focus back before giving up, so a
    /// dialog the player opened meanwhile does not get a map popping up under it minutes later.</summary>
    private const double PendingTimeoutSeconds = 3.0;

    private static MapTarget _pending;
    private static DateTime _pendingSinceUtc;

    /// <summary>Whether the map can be shown at all on this server. A button that calls
    /// <see cref="ShowNode"/> should be hidden or disabled when this is false.</summary>
    public static bool Available
    {
        get { return MapComponent.Available; }
    }

    /// <summary>
    /// Opens the map on a node, selected and framed. <paramref name="positionM"/> is where to look if
    /// the map does not know the node (a node out of this viewer's sight); pass null when the
    /// caller does not have one. <paramref name="from"/> is the calling window, closed with the
    /// K menu; null when the caller is a terminal page.
    /// </summary>
    public static void ShowNode(string nodeId, Vector3D? positionM, string label, MyGuiScreenBase from)
    {
        if (string.IsNullOrEmpty(nodeId) && !positionM.HasValue) return;
        Show(new MapTarget(nodeId, positionM, label), from);
    }

    /// <summary>Opens the map looking at a position: a fleet, a grid, anything with no node id.</summary>
    public static void ShowPosition(Vector3D positionM, string label, MyGuiScreenBase from)
    {
        Show(new MapTarget(null, positionM, label), from);
    }

    /// <summary>
    /// Adds a GPS marker for the player, or reports that one with the same name and position is
    /// already there. Sent through the same request as SE's own GPS panel, so the server stores it
    /// like a hand-made one. Returns what happened, as a short line a button or a notification can
    /// show (MAP-25: the map used to say "Added" whatever the outcome).
    /// </summary>
    public static GpsResult AddGps(string name, string description, Vector3D coords)
    {
        try
        {
            if (MySession.Static == null || MySession.Static.Gpss == null) return GpsResult.Failed;
            long identityId = MySession.Static.LocalPlayerId;
            if (identityId == 0L || string.IsNullOrEmpty(name)) return GpsResult.Failed;

            var gps = new MyGps
            {
                Name = name,
                DisplayName = name,
                Description = description ?? "",
                Coords = coords,
                ShowOnHud = true,
                AlwaysVisible = false,
                DiscardAt = null,
            };
            gps.UpdateHash();
            // SE refuses a second GPS with the same hash (name and coordinates), silently. Asking
            // first is what lets the button say so instead of claiming to have added it.
            if (MySession.Static.Gpss.GetGps(identityId, gps.Hash) != null) return GpsResult.AlreadyThere;
            MySession.Static.Gpss.SendAddGpsRequest(identityId, ref gps);
            return GpsResult.Added;
        }
        catch (Exception ex)
        {
            Plugin.Log("GPS add failed: " + ex);
            return GpsResult.Failed;
        }
    }

    /// <summary>
    /// A GPS for a node by id, at the position the map has for it, falling back to
    /// <paramref name="positionM"/> when the caller has one. <see cref="GpsResult.Failed"/> when
    /// neither knows where the node is.
    /// </summary>
    public static GpsResult AddNodeGps(string nodeId, string name, Vector3D? positionM)
    {
        Vector3D at;
        string mapName;
        if (TryFindNode(nodeId, out at, out mapName))
            return AddGps(mapName ?? name ?? nodeId, "Factions node " + nodeId, at);
        if (!positionM.HasValue) return GpsResult.Failed;
        return AddGps(name ?? nodeId, "Factions node " + nodeId, positionM.Value);
    }

    /// <summary>Where the map has a node, and the name it labels it with; false when this viewer's
    /// map does not carry it.</summary>
    public static bool TryFindNode(string nodeId, out Vector3D positionM, out string name)
    {
        positionM = Vector3D.Zero;
        name = null;
        MapComponent component = MapComponent.Instance;
        if (component == null || string.IsNullOrEmpty(nodeId)) return false;
        for (int i = 0; i < component.World.Nodes.Count; i++)
        {
            MapWorld.MapNode node = component.World.Nodes[i];
            if (node.Id != nodeId) continue;
            positionM = node.PositionM;
            name = node.Identified ? node.LabelText ?? node.DisplayName : null;
            return true;
        }
        return false;
    }

    /// <summary>A GPS button's caption after a click: what happened, in a word or two.</summary>
    public static string GpsButtonText(GpsResult result)
    {
        switch (result)
        {
            case GpsResult.Added: return "GPS added";
            case GpsResult.AlreadyThere: return "In GPS";
            default: return "No position";
        }
    }

    /// <summary>Called every frame from the plugin's update. Opens the map for a pending link once
    /// the terminal is gone and gameplay has focus.</summary>
    internal static void Tick()
    {
        if (_pending == null) return;
        if ((DateTime.UtcNow - _pendingSinceUtc).TotalSeconds > PendingTimeoutSeconds)
        {
            _pending = null;
            return;
        }
        if (MySession.Static == null || !MySession.Static.Ready) return;
        if (MyGuiScreenTerminal.IsOpen) return;

        MapScreen open = MapScreen.Instance;
        if (open != null)
        {
            open.ShowTarget(_pending);
            _pending = null;
            return;
        }
        if (!(MyScreenManager.GetScreenWithFocus() is MyGuiScreenGamePlay)) return;

        MapTarget target = _pending;
        _pending = null;
        var map = new MapScreen();
        map.ShowTarget(target);
        MyGuiSandbox.AddScreen(map);
    }

    private static void Show(MapTarget target, MyGuiScreenBase from)
    {
        try
        {
            if (from != null && from.State != MyGuiScreenState.CLOSING && from.State != MyGuiScreenState.CLOSED)
                from.CloseScreen();
            MapScreen open = MapScreen.Instance;
            if (open != null && !MyGuiScreenTerminal.IsOpen)
            {
                // A window opened from the map (the station window) asks the map it sits on.
                open.ShowTarget(target);
                return;
            }
            if (MyGuiScreenTerminal.IsOpen) MyGuiScreenTerminal.Hide();
            _pending = target;
            _pendingSinceUtc = DateTime.UtcNow;
        }
        catch (Exception ex)
        {
            Plugin.Log("show on map failed: " + ex);
        }
    }
}

/// <summary>What <see cref="MapLinks.AddGps"/> did.</summary>
public enum GpsResult : byte
{
    Failed = 0,
    Added = 1,
    AlreadyThere = 2,
}

/// <summary>Where a link asked the map to look.</summary>
internal sealed class MapTarget
{
    public readonly string NodeId;
    public readonly Vector3D? PositionM;
    public readonly string Label;

    public MapTarget(string nodeId, Vector3D? positionM, string label)
    {
        NodeId = string.IsNullOrEmpty(nodeId) ? null : nodeId;
        PositionM = positionM;
        Label = label;
    }
}
