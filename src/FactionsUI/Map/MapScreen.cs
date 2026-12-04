using System;
using System.Collections.Generic;
using System.Text;
using Factions.Wire;
using FactionsUI.Campaigns;
using FactionsUI.Nodes;
using Sandbox.Game.Gui;
using Sandbox.Game.Screens.Helpers;
using Sandbox.Game.World;
using Sandbox.Graphics;
using Sandbox.Graphics.GUI;
using VRage.Game;
using VRage.Game.ModAPI.Interfaces;
using VRage.Input;
using VRage.Utils;
using VRageMath;

namespace FactionsUI.Map;

/// <summary>
/// The map window.
///
/// It paints no background. The world is still being rendered behind it — SE keeps drawing the
/// gameplay screen whatever has focus — so pointing the game camera at the map's orbit position
/// makes the map show real planets, real atmospheres and real light, and this screen only has to
/// draw markers on top.
///
/// Three things are borrowed on open and MUST be given back on every close path: the camera
/// controller, the camera's far planes, and the HUD. Restoring is done in <see cref="OnRemoved"/>
/// rather than only in the close handler, because that is the one hook every path goes through.
/// </summary>
internal sealed class MapScreen : MyGuiScreenBase
{
    /// <summary>
    /// SE clips the world at 20 km (far) / 1 000 km (far-far) by default, far short of a
    /// system-scale view. This covers the camera at full pull-out plus the world's diameter beyond
    /// it, and no more: see MapCameraController.MaxDistanceM for why the tight value matters.
    /// </summary>
    private const float MapFarPlaneM = 1.0e8f;   // 100 000 km

    private const double OrbitRadiansPerPixel = 0.006;
    private const double PanPixelsPerRadian = 900.0;
    private const double DoubleClickSeconds = 0.35;

    /// <summary>Standoff used when framing a selection, as a multiple of nothing in particular —
    /// it is simply a distance at which a station and its neighbours are both legible.</summary>
    private const double FrameDistanceM = 30_000.0;

    /// <summary>Standoff used when framing a planet, as a multiple of its own radius. A body is
    /// framed by its size, not by the distance that suits a station: SE's vertical field of view is
    /// 70 degrees by default, so a sphere just fits the screen at about 1.7 radii and this leaves
    /// it some sky around it. Earthlike's 60 km becomes a 150 km standoff, a moon's 9 km becomes
    /// 22 km.</summary>
    private const double PlanetFrameRadii = 2.5;

    /// <summary>Total travel below which a press counts as a click rather than a drag, in screen
    /// pixels accumulated over the whole gesture.</summary>
    private const float ClickSlopPixels = 5f;

    /// <summary>Enough for identity, what is happening here, and range. The panel grows UPWARD
    /// from a fixed bottom edge: the button row beneath it already ends at y 0.470 against a screen
    /// that stops at 0.5, so a line added below would draw off the edge.</summary>
    private const int SelectionLineCount = 9;
    private const float SelectionLineHeight = 0.028f;

    /// <summary>Where the selection block ends and the button row begins. Fixed, so adding an event
    /// line moves the text up rather than moving the buttons down.</summary>
    private const float SelectionBottom = 0.434f;

    /// <summary>The GPS button's slot: after Conquer for a node, at the row's start for a planet,
    /// which has none of the node buttons before it.</summary>
    private const float GpsNodeX = -0.17f;
    private const float GpsPlanetX = -0.62f;

    /// <summary>Top of the Expand buttons' row: under the display toggles, left-aligned with the
    /// status line. The top right is the legend's.</summary>
    private const float ExpandButtonsTop = -0.32f;

    /// <summary>How close a fleet's target has to be to a node's position to be counted as a fight
    /// AT that node. Both are the same Core value in km scaled to metres, so the match is exact and
    /// this is slack for the conversion, not a proximity search: no second node is ever within
    /// 100 m of the first.</summary>
    private const double NodeMatchMetresSq = 100.0 * 100.0;

    internal static MapScreen Instance { get; private set; }

    private readonly MapRenderer _renderer = new MapRenderer();
    private readonly MapCameraController _camera = new MapCameraController();

    private IMyCameraController _previousCamera;
    private float _previousFarPlane;
    private float _previousFarFarPlane;
    private bool _previousMinimalHud;
    private bool _borrowed;

    private MyGuiControlLabel _statusLabel;
    /// <summary>MyGuiControlLabel is single-line, so the selection panel is a stack of them rather
    /// than one label with newlines in it.</summary>
    private MyGuiControlLabel[] _selectionLines;
    /// <summary>Opens the selected node in <see cref="NodeDetailScreen"/>. The panel above it stays
    /// identity-only; this is the way through to everything it deliberately does not carry.</summary>
    private MyGuiControlButton _openNode;
    /// <summary>Place a raid or conquest directive on the selected node, or cancel the one already
    /// on it. The map is where a target is, so this is where the order is given; the campaigns
    /// window lists what stands.</summary>
    private MyGuiControlButton _raid;
    private MyGuiControlButton _conquer;
    private MyGuiControlButton _defend;
    /// <summary>Adds the selected node or planet to the player's own GPS list, so the map is somewhere
    /// a route can start from and not only somewhere one is looked at.</summary>
    private MyGuiControlButton _gps;
    /// <summary>The selection a GPS was last added for; the button reads "Added" while it stays
    /// selected. The map runs under a minimal HUD, which is where a notification would have
    /// gone.</summary>
    private string _gpsAddedFor;
    /// <summary>What the GPS button did for <see cref="_gpsAddedFor"/>: added, or found it already
    /// there (MAP-25).</summary>
    private GpsResult _gpsResult;

    /// <summary>The second status line: a link's message, the answer to an order, or a standing
    /// notice about the map itself.</summary>
    private MyGuiControlLabel _noticeLabel;
    /// <summary>How to drive the map, bottom right (MAP-2).</summary>
    private MyGuiControlLabel[] _hintLines;
    /// <summary>The display toggles, on the map rather than only in the plugin settings (MAP-14).</summary>
    private MyGuiControlButton[] _toggles;
    private readonly MapLegendPanel _legend = new MapLegendPanel();

    /// <summary>Where another window asked the map to look (<see cref="MapLinks"/>); applied once
    /// the world snapshot that contains it has arrived.</summary>
    private MapTarget _target;
    private DateTime _targetSinceUtc;
    private string _transientNotice;
    private DateTime _transientUntilUtc;
    /// <summary>When this map last sent a campaign order, so the answer can be shown on the map that
    /// gave it (MAP-3); MinValue for none.</summary>
    private DateTime _commandSentUtc = DateTime.MinValue;

    /// <summary>The view and selection the map was last closed on, for the rest of the session
    /// (MAP-19): reopening used to throw both away and frame the player again.</summary>
    private static bool s_hasView;
    private static Vector3D s_focus;
    private static double s_distanceM;
    private static double s_yaw;
    private static double s_pitch;
    private static string s_selectedId;

    /// <summary>The Expand readout's home on the map: open or hide it, and buy the site it quotes.
    /// Both keys for it are unbound by default and there was no other way in (FAC-569, audit HUD-2).
    /// The map hides the HUD, so the readout's line is repeated under the status.</summary>
    private MyGuiControlButton _expandToggle;
    private MyGuiControlButton _expandCreate;
    private MyGuiControlLabel _expandLine;

    private string _selectedId;
    private Vector2 _dragAnchor;
    private bool _orbiting;
    private bool _panning;
    /// <summary>Distance travelled across the whole press, not since the last frame. Comparing the
    /// last frame's delta made any drag that paused before release read as a click, so moving the
    /// camera and letting go cleared the selection.</summary>
    private float _dragTravelPx;
    private double _lastClickAt;
    /// <summary>Wall clock between frames, for the reframe glide. Draw runs at frame rate, not at
    /// the sim tick, so the step has to be measured rather than assumed.</summary>
    private readonly System.Diagnostics.Stopwatch _frameClock = System.Diagnostics.Stopwatch.StartNew();

    public MapScreen()
        : base(new Vector2(0.5f, 0.5f), null, null, isTopMostScreen: false)
    {
        m_closeOnEsc = true;
        CanBeHidden = true;
        CanHideOthers = true;
        CloseButtonEnabled = false;
        EnabledBackgroundFade = false;
        RecreateControls(constructor: true);
    }

    public override string GetFriendlyName()
    {
        return "FactionsUI.MapScreen";
    }

    public override void LoadContent()
    {
        base.LoadContent();
        Instance = this;
        Borrow();
        MapComponent component = MapComponent.Instance;
        if (component != null)
        {
            component.SetStreaming(true);
            if (s_hasView)
            {
                _camera.Focus = s_focus;
                _camera.DistanceM = s_distanceM;
                _camera.Yaw = s_yaw;
                _camera.Pitch = s_pitch;
                if (_target == null) _selectedId = s_selectedId;
            }
            else
            {
                _camera.FrameOn(MapComponent.LocalPlayerPosition(), FrameDistanceM);
            }
        }
    }

    /// <summary>Looks at <paramref name="target"/>: the marker is selected and the camera glides to
    /// it once the map's world carries it. <see cref="MapLinks"/> is the public way in.</summary>
    internal void ShowTarget(MapTarget target)
    {
        if (target == null) return;
        _target = target;
        _targetSinceUtc = DateTime.UtcNow;
    }

    public override void OnRemoved()
    {
        s_hasView = true;
        s_focus = _camera.Focus;
        s_distanceM = _camera.DistanceM;
        s_yaw = _camera.Yaw;
        s_pitch = _camera.Pitch;
        s_selectedId = _selectedId;
        Restore();
        MapComponent component = MapComponent.Instance;
        if (component != null) component.SetStreaming(false);
        // The exclusion sphere is the map's only reason to hold the status stream; the HUD readout
        // keeps its own, so dropping this one never closes a readout the player still has open.
        ExpandComponent expand = ExpandComponent.Instance;
        if (expand != null) expand.SetWant(ExpandComponent.WantMap, false);
        CampaignsComponent campaigns = CampaignsComponent.Instance;
        if (campaigns != null) campaigns.SetWant(CampaignsComponent.WantMap, false);
        Events.EventsComponent events = Events.EventsComponent.Instance;
        if (events != null) events.SetWant(Events.EventsComponent.WantMap, false);
        Instance = null;
        base.OnRemoved();
    }

    // ---- Borrowed global state ----------------------------------------------------------------

    private void Borrow()
    {
        if (_borrowed) return;
        try
        {
            if (MySession.Static != null)
            {
                _previousCamera = MySession.Static.CameraController;
                MySession.Static.CameraController = _camera;
            }
            if (MySector.MainCamera != null)
            {
                _previousFarPlane = MySector.MainCamera.FarPlaneDistance;
                _previousFarFarPlane = MySector.MainCamera.FarFarPlaneDistance;
                MySector.MainCamera.FarPlaneDistance = MapFarPlaneM;
                MySector.MainCamera.FarFarPlaneDistance = MapFarPlaneM;
            }
            _previousMinimalHud = MyHud.MinimalHud;
            MyHud.MinimalHud = true;
            _borrowed = true;
        }
        catch (Exception ex)
        {
            Plugin.Log("map open failed while taking over the camera: " + ex);
            // Anything already taken must go back, or the player is left in a detached camera.
            Restore();
        }
    }

    private void Restore()
    {
        if (!_borrowed) return;
        _borrowed = false;
        try
        {
            if (MySession.Static != null && MySession.Static.CameraController == _camera)
            {
                MySession.Static.CameraController = _previousCamera;
            }
            if (MySector.MainCamera != null)
            {
                MySector.MainCamera.FarPlaneDistance = _previousFarPlane;
                MySector.MainCamera.FarFarPlaneDistance = _previousFarFarPlane;
            }
            MyHud.MinimalHud = _previousMinimalHud;
        }
        catch (Exception ex)
        {
            Plugin.Log("map close failed while restoring the camera: " + ex);
        }
    }

    // ---- Chrome -------------------------------------------------------------------------------

    public override void RecreateControls(bool constructor)
    {
        base.RecreateControls(constructor);

        _statusLabel = new MyGuiControlLabel(
            position: new Vector2(-0.62f, -0.42f),
            text: "",
            originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP);
        Controls.Add(_statusLabel);

        _noticeLabel = new MyGuiControlLabel(
            position: new Vector2(-0.62f, -0.395f),
            text: "",
            originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP);
        Controls.Add(_noticeLabel);

        _toggles = new MyGuiControlButton[ToggleCount];
        for (int i = 0; i < ToggleCount; i++)
        {
            int index = i;
            _toggles[i] = new MyGuiControlButton(
                position: new Vector2(-0.62f + i * 0.104f, -0.36f),
                visualStyle: MyGuiControlButtonStyleEnum.Rectangular,
                size: new Vector2(0.1f, 0.03f),
                originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
                toolTip: ToggleTip(i),
                text: new StringBuilder(ToggleText(i)),
                textScale: 0.6f,
                onButtonClick: _ => FlipToggle(index));
            Controls.Add(_toggles[i]);
        }

        _hintLines = new MyGuiControlLabel[MapText.ControlsHint.Length];
        for (int i = 0; i < _hintLines.Length; i++)
        {
            _hintLines[i] = new MyGuiControlLabel(
                position: new Vector2(0.62f, 0.395f + i * 0.024f),
                text: MapText.ControlsHint[i],
                textScale: 0.62f,
                originAlign: MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_TOP);
            Controls.Add(_hintLines[i]);
        }

        _selectionLines = new MyGuiControlLabel[SelectionLineCount];
        for (int i = 0; i < _selectionLines.Length; i++)
        {
            _selectionLines[i] = new MyGuiControlLabel(
                position: new Vector2(
                    -0.62f, SelectionBottom - 0.01f - (SelectionLineCount - i) * SelectionLineHeight),
                text: "",
                originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP);
            Controls.Add(_selectionLines[i]);
        }

        _openNode = new MyGuiControlButton(
            position: new Vector2(-0.62f, SelectionBottom),
            visualStyle: MyGuiControlButtonStyleEnum.Rectangular,
            size: new Vector2(0.2f, 0.036f),
            originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            toolTip: "Open this node's own window.",
            text: new StringBuilder("Open node"),
            textScale: 0.7f,
            onButtonClick: _ => OpenSelectedNode())
        {
            Visible = false,
        };
        Controls.Add(_openNode);

        // Same row as Open node, to its right: that row ends at y 0.470 and a row beneath it
        // clips at the screen's bottom edge (0.5), which is where the first version put these.
        float campaignTop = SelectionBottom;
        _raid = new MyGuiControlButton(
            position: new Vector2(-0.41f, campaignTop),
            visualStyle: MyGuiControlButtonStyleEnum.Rectangular,
            size: new Vector2(0.11f, 0.036f),
            originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            toolTip: RaidTip,
            text: new StringBuilder("Raid"),
            textScale: 0.7f,
            onButtonClick: _ => PlaceOrCancel(0))
        {
            Visible = false,
        };
        Controls.Add(_raid);
        _conquer = new MyGuiControlButton(
            position: new Vector2(-0.29f, campaignTop),
            visualStyle: MyGuiControlButtonStyleEnum.Rectangular,
            size: new Vector2(0.11f, 0.036f),
            originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            toolTip: ConquerTip,
            text: new StringBuilder("Conquer"),
            textScale: 0.7f,
            onButtonClick: _ => PlaceOrCancel(1))
        {
            Visible = false,
        };
        Controls.Add(_conquer);
        // The defensive order takes the Raid slot: the two are never offered together, since one
        // needs the node to be somebody else's and the other needs it to be ours.
        _defend = new MyGuiControlButton(
            position: new Vector2(-0.41f, campaignTop),
            visualStyle: MyGuiControlButtonStyleEnum.Rectangular,
            size: new Vector2(0.11f, 0.036f),
            originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            toolTip: DefendTip,
            text: new StringBuilder("Defend"),
            textScale: 0.7f,
            onButtonClick: _ => PlaceOrCancel(2))
        {
            Visible = false,
        };
        Controls.Add(_defend);

        // Under the display toggles, on the left: the status, the notice line and the toggles take
        // the rows above, and the right edge is the legend's.
        _expandLine = new MyGuiControlLabel(
            position: new Vector2(-0.62f, -0.275f),
            text: "",
            originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP)
        {
            Visible = false,
        };
        Controls.Add(_expandLine);

        _expandToggle = new MyGuiControlButton(
            position: new Vector2(-0.62f, ExpandButtonsTop),
            visualStyle: MyGuiControlButtonStyleEnum.Rectangular,
            size: new Vector2(0.16f, 0.036f),
            originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            toolTip: "Whether your faction may create a node where you are, what it costs and where it "
                     + "would settle. The verdict shows here and on your HUD, and the sphere on the map "
                     + "shows what is in the way.",
            text: new StringBuilder("Expand here"),
            textScale: 0.7f,
            onButtonClick: _ => ToggleExpand())
        {
            Visible = false,
        };
        Controls.Add(_expandToggle);

        _expandCreate = new MyGuiControlButton(
            position: new Vector2(-0.455f, ExpandButtonsTop),
            visualStyle: MyGuiControlButtonStyleEnum.Rectangular,
            size: new Vector2(0.16f, 0.036f),
            originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            toolTip: "Create a node for your faction at the site quoted below, paid from the faction "
                     + "account. Asks you to confirm first.",
            text: new StringBuilder("Create node..."),
            textScale: 0.7f,
            onButtonClick: _ => ExpandComponent.Instance?.RequestCommit())
        {
            Visible = false,
        };
        Controls.Add(_expandCreate);

        _gps = new MyGuiControlButton(
            position: new Vector2(GpsNodeX, campaignTop),
            visualStyle: MyGuiControlButtonStyleEnum.Rectangular,
            size: new Vector2(0.08f, 0.036f),
            originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            toolTip: "Add a GPS marker for this place, or this ship where it is now, to your GPS list.",
            text: new StringBuilder("GPS"),
            textScale: 0.7f,
            onButtonClick: _ => AddSelectionGps())
        {
            Visible = false,
        };
        Controls.Add(_gps);
    }

    // ---- Display toggles (MAP-14) ---------------------------------------------------------------

    private const int ToggleCount = 6;

    private static bool ToggleValue(int i)
    {
        Config c = Config.Current;
        switch (i)
        {
            case 0: return c.MapShowLegend;
            case 1: return c.MapShowLabels;
            case 2: return c.MapShowRoutes;
            case 3: return c.MapShowEmptyNodes;
            case 4: return c.MapShowBodies;
            default: return c.MapShowSeparation;
        }
    }

    private static string ToggleText(int i)
    {
        string name;
        switch (i)
        {
            case 0: name = "Legend"; break;
            case 1: name = "Names"; break;
            case 2: name = "Routes"; break;
            case 3: name = "Empty"; break;
            case 4: name = "Planets"; break;
            default: name = "Exclusion"; break;
        }
        return (ToggleValue(i) ? "[x] " : "[ ] ") + name;
    }

    private static string ToggleTip(int i)
    {
        switch (i)
        {
            case 0: return "What the colours, shapes, marks and rings mean (L).";
            case 1: return "Station names. Your own orders ([RAID], [DEFEND]) and planet names stay shown.";
            case 2: return "Each fleet's remaining route.";
            case 3: return "Places with nothing built on them. They outnumber everything else.";
            case 4: return "Ring and name each planet and moon.";
            default: return "The volume that decides your next Expand: anything inside it refuses the site.";
        }
    }

    /// <summary>Flips one display option and saves it, so the map and the plugin settings are one
    /// setting rather than two that disagree.</summary>
    private void FlipToggle(int i)
    {
        Config c = Config.Current;
        bool value = !ToggleValue(i);
        switch (i)
        {
            case 0: c.MapShowLegend = value; break;
            case 1: c.MapShowLabels = value; break;
            case 2: c.MapShowRoutes = value; break;
            case 3: c.MapShowEmptyNodes = value; break;
            case 4: c.MapShowBodies = value; break;
            default: c.MapShowSeparation = value; break;
        }
        try
        {
            Settings.ConfigStorage.Save(c);
        }
        catch (Exception ex)
        {
            Plugin.Log("map display option save failed: " + ex);
        }
        if (_toggles != null) _toggles[i].Text = ToggleText(i);
    }

    /// <summary>The selected node as the map knows it, or null for a fleet, the self marker or
    /// nothing.</summary>
    private MapWorld.MapNode SelectedNode(MapComponent component)
    {
        if (component == null || _selectedId == null || _selectedId == MapRenderer.SelfId) return null;
        for (int i = 0; i < component.World.Nodes.Count; i++)
        {
            if (component.World.Nodes[i].Id == _selectedId) return component.World.Nodes[i];
        }
        return null;
    }

    /// <summary>Places a directive on the selected node after a confirm that names the cost, or
    /// cancels the one already on it. <paramref name="kind"/> is the wire's: 0 raid, 1 conquest,
    /// 2 defend. Everything is re-checked server-side; the confirm exists so a mis-click cannot
    /// start a war.</summary>
    private void PlaceOrCancel(byte kind)
    {
        MapComponent map = MapComponent.Instance;
        CampaignsComponent campaigns = CampaignsComponent.Instance;
        MapWorld.MapNode node = SelectedNode(map);
        if (campaigns == null || node == null) return;

        // The disambiguated label where there is one: station names are shared, and the id is not a name.
        string name = node.LabelText ?? Factions.Wire.UiText.Place(node.DisplayName, node.Id);
        string nodeId = node.Id;

        // Cancel sits in the slot of the button that placed the order, so a second click on the same
        // spot is asked rather than acted on (MAP-6).
        WireCampaign standing;
        if (campaigns.TryGetDirectiveOn(node.Id, out standing))
        {
            string focusId = standing.FocusId;
            Confirm.Ask("Cancel " + ConfirmText.CampaignKindName(standing.Kind),
                ConfirmText.CancelCampaignBody(standing.Kind, name), "Cancel it",
                () => { campaigns.SendCancel(focusId); _commandSentUtc = DateTime.UtcNow; });
            return;
        }

        if (kind == 2)
        {
            Confirm.Ask("Defend " + name, ConfirmText.DefendBody(name, campaigns.Terms), "Defend",
                () => { campaigns.SendPlace(nodeId, 2); _commandSentUtc = DateTime.UtcNow; });
            return;
        }
        bool conquest = kind == 1;
        string what = conquest ? "Conquer" : "Raid";
        long cost = conquest ? campaigns.ConquerCost : campaigns.RaidCost;
        string owner = string.IsNullOrEmpty(node.OwnerTag) ? "nobody" : "[" + node.OwnerTag + "]";
        // Before the first campaigns snapshot both costs read 0, which is not free: the confirm says
        // the price is not known yet instead of offering a war at "0" (MAP-5).
        Confirm.Ask(what + " " + name,
            ConfirmText.StrikeBody(conquest, name, owner, cost, campaigns.HasSnapshot, campaigns.Terms),
            what, () => { campaigns.SendPlace(nodeId, kind); _commandSentUtc = DateTime.UtcNow; });
    }

    private bool IsNodeSelected(MapComponent component)
    {
        if (_selectedId == null || _selectedId == MapRenderer.SelfId) return false;
        for (int i = 0; i < component.World.Nodes.Count; i++)
        {
            if (component.World.Nodes[i].Id == _selectedId) return true;
        }
        return false;
    }

    /// <summary>A node's GPS sits at the node, a planet's at its centre, as SE's own planet markers
    /// do, and a fleet's or a ship's where it is now. Added through <see cref="MapLinks.AddGps"/>,
    /// which every other window's GPS button shares, so the button can say whether it added one or
    /// found it already there (MAP-25).</summary>
    private void AddSelectionGps()
    {
        string name;
        string description;
        Vector3D coords;
        MapComponent component = MapComponent.Instance;
        MapRenderer.PlanetPick planet;
        MapWorld.MapNode node = SelectedNode(component);
        MapWorld.MapFleet fleet = SelectedFleet(component);
        if (node != null)
        {
            // The disambiguated label where there is one: 166 station names are shared, and two
            // identical entries in a GPS list cannot be told apart.
            name = node.LabelText ?? Factions.Wire.UiText.Place(node.DisplayName, node.Id);
            // The id stays in the description: two unnamed nodes are otherwise one GPS name twice.
            description = "Factions node (id " + node.Id + ")";
            coords = node.PositionM;
        }
        else if (fleet != null)
        {
            name = FleetGpsName(fleet);
            description = "Seen here " + DateTime.Now.ToString("HH:mm") + "; it moves on.";
            coords = fleet.WorldPosition();
        }
        else if (_renderer.TryGetPlanet(_selectedId, out planet))
        {
            name = planet.Name;
            description = "Planet";
            coords = planet.CentreM;
        }
        else
        {
            return;
        }

        _gpsResult = MapLinks.AddGps(name, description, coords);
        _gpsAddedFor = _selectedId;
    }

    private static string FleetGpsName(MapWorld.MapFleet fleet)
    {
        if (fleet.IsGrid) return fleet.Name ?? "Ship sighting";
        if (fleet.Tier < (byte)WireIntelTier.Class) return "Contact sighting";
        string what = FleetIcons.Label(fleet.Kind);
        return string.IsNullOrEmpty(fleet.OwnerTag) ? what + " sighting" : fleet.OwnerTag + " " + what;
    }

    private MapWorld.MapFleet SelectedFleet(MapComponent component)
    {
        if (component == null || _selectedId == null) return null;
        for (int i = 0; i < component.World.Fleets.Count; i++)
        {
            if (component.World.Fleets[i].Key == _selectedId) return component.World.Fleets[i];
        }
        return null;
    }

    /// <summary>Nodes only. The map also selects fleets and the player's own marker, and neither is
    /// a node the server can be asked about.</summary>
    private void OpenSelectedNode()
    {
        MapComponent component = MapComponent.Instance;
        if (component == null || !NodeDetailComponent.Available) return;
        MapWorld.MapNode node = SelectedNode(component);
        if (node == null || !node.Classed) return;
        NodeDetailScreen.Open(_selectedId);
    }

    // ---- Frame --------------------------------------------------------------------------------

    public override bool Draw()
    {
        MapComponent component = MapComponent.Instance;
        if (component != null)
        {
            // Retried every frame rather than only on open: a map opened before the uplink was
            // granted would otherwise stay blank until the player closed and reopened it.
            component.SetStreaming(true);
            // Asked for every frame, like SetStreaming above and for the same reason: the toggle can
            // be flipped while the map is open, and a map opened before the uplink was granted must
            // start streaming as soon as it is.
            ExpandComponent expand = ExpandComponent.Instance;
            if (expand != null)
            {
                expand.SetWant(ExpandComponent.WantMap,
                    Config.Current.MapShowSeparation && ExpandComponent.Available);
            }
            // The campaign list rides with the map for the same reason: the markers and the Raid/
            // Conquer buttons read it, and a map opened before the grant starts streaming once it lands.
            CampaignsComponent campaigns = CampaignsComponent.Instance;
            if (campaigns != null) campaigns.SetWant(CampaignsComponent.WantMap, CampaignsComponent.Available);
            // The selection panel names what recently happened at the selected node, which is the
            // events feed. A want rather than a plain subscribe: the Events tab reads the same feed
            // and closing the map must not cut it off.
            Events.EventsComponent events = Events.EventsComponent.Instance;
            if (events != null) events.SetWant(Events.EventsComponent.WantMap, Events.EventsComponent.Available);
            ResolveTarget(component);
            _camera.Advance(_frameClock.Elapsed.TotalSeconds);
            _frameClock.Restart();
            _renderer.Draw(component.World, _selectedId, _camera.DistanceM);
            if (Config.Current.MapShowLegend) _legend.Draw(GetPosition());
            UpdateStatusText(component);
        }
        // Base last: the chrome labels belong above the markers, and the markers above the world.
        return base.Draw();
    }

    private void UpdateStatusText(MapComponent component)
    {
        if (_statusLabel == null) return;

        _statusLabel.Text = MapText.StatusLine(MapComponent.Available, component.AwaitingFirstWorld,
            _renderer.ShownPlaces, _renderer.HiddenEmpty, _renderer.ShownFleets, _renderer.ShownGrids,
            _camera.DistanceM);
        if (_noticeLabel != null) _noticeLabel.Text = NoticeText(component) ?? "";

        // The hint sits under the legend's right edge, which moves with the display's aspect.
        float right = MapLegendPanel.RightEdge(GetPosition());
        if (_hintLines != null)
            for (int i = 0; i < _hintLines.Length; i++) _hintLines[i].PositionX = right;

        SetSelectionLines(DescribeSelection(component));
        RefreshOpenButton(component);
        RefreshExpand();
    }

    private static void ToggleExpand()
    {
        ExpandComponent expand = ExpandComponent.Instance;
        if (expand == null || !ExpandComponent.Available) return;
        expand.SetWant(ExpandComponent.WantReadout, !expand.IsOpen);
    }

    /// <summary>Offered while the server grants Expand. Create appears only on a CLEAR quote, the one
    /// state in which the commit can act.</summary>
    private void RefreshExpand()
    {
        if (_expandToggle == null || _expandCreate == null || _expandLine == null) return;
        ExpandComponent expand = ExpandComponent.Instance;
        bool offer = expand != null && ExpandComponent.Available;
        _expandToggle.Visible = offer;
        _expandToggle.Text = offer && expand.IsOpen ? "Hide readout" : "Expand here";
        _expandCreate.Visible = offer && expand.CanCommit;
        _expandLine.Visible = offer && expand.IsOpen;
        if (!_expandLine.Visible) return;
        Color colour;
        _expandLine.Text = expand.ReadoutLine(out colour);
        _expandLine.ColorMask = colour.ToVector4();
    }

    /// <summary>The second line: a link's own message first, then the answer to an order this map
    /// gave (MAP-3), then what the map wants the player to know about itself.</summary>
    private string NoticeText(MapComponent component)
    {
        DateTime now = DateTime.UtcNow;
        if (_transientNotice != null && now < _transientUntilUtc) return _transientNotice;
        _transientNotice = null;

        CampaignsComponent campaigns = CampaignsComponent.Instance;
        if (campaigns != null && _commandSentUtc != DateTime.MinValue)
        {
            if (campaigns.LastCommandUtc >= _commandSentUtc)
            {
                if ((now - campaigns.LastCommandUtc).TotalSeconds < CampaignsComponent.CommandMessageSeconds
                    && !string.IsNullOrEmpty(campaigns.LastCommandMessage))
                    return "Order: " + OneLine(campaigns.LastCommandMessage);
                _commandSentUtc = DateTime.MinValue;
            }
            else if ((now - _commandSentUtc).TotalSeconds < CampaignsComponent.CommandMessageSeconds)
            {
                return "Order sent, waiting for the server...";
            }
            else
            {
                _commandSentUtc = DateTime.MinValue;
            }
        }

        return MapText.NoticeLine(MapComponent.Available, component.AwaitingFirstWorld,
            component.World.Nodes.Count, _renderer.Fights);
    }

    private static string OneLine(string text)
    {
        return text.Replace("\r", " ").Replace("\n", " ").Trim();
    }

    private void ShowNotice(string text, double seconds)
    {
        _transientNotice = text;
        _transientUntilUtc = DateTime.UtcNow.AddSeconds(seconds);
    }

    /// <summary>
    /// Applies a <see cref="MapLinks"/> target. A node is selected and framed as soon as the world
    /// carries it; one this viewer's map does not carry is said so, and the camera goes to where
    /// the caller said it is when the caller knew. A position alone is framed at once, and a fleet
    /// or grid at it is selected so its panel answers what the link was for.
    /// </summary>
    private void ResolveTarget(MapComponent component)
    {
        MapTarget target = _target;
        if (target == null) return;
        if (!MapComponent.Available)
        {
            _target = null;
            return;
        }

        string label = string.IsNullOrEmpty(target.Label) ? target.NodeId : target.Label;
        if (target.NodeId != null)
        {
            for (int i = 0; i < component.World.Nodes.Count; i++)
            {
                MapWorld.MapNode node = component.World.Nodes[i];
                if (node.Id != target.NodeId) continue;
                _target = null;
                _selectedId = node.Id;
                if (node.IsEmpty && !Config.Current.MapShowEmptyNodes)
                    ShowNotice(label + " is an empty place: turn on [x] Empty to see its marker.", 8);
                _camera.GlideTo(node.PositionM, FrameDistanceM);
                return;
            }
            // The first snapshot can still be on its way; give it a moment before saying no.
            if (component.AwaitingFirstWorld && (DateTime.UtcNow - _targetSinceUtc).TotalSeconds < 5.0) return;
            _target = null;
            if (target.PositionM.HasValue)
            {
                _selectedId = null;
                _camera.GlideTo(target.PositionM.Value, FrameDistanceM);
                ShowNotice(label + " is not on your map; this is where it is.", 8);
            }
            else
            {
                ShowNotice(label + " is not on your map yet: your sensors have not found it.", 8);
            }
            return;
        }

        _target = null;
        if (!target.PositionM.HasValue) return;
        Vector3D at = target.PositionM.Value;
        _camera.GlideTo(at, FrameDistanceM);
        _selectedId = null;
        double best = LinkedFleetMetres * LinkedFleetMetres;
        for (int i = 0; i < component.World.Fleets.Count; i++)
        {
            MapWorld.MapFleet fleet = component.World.Fleets[i];
            double d = Vector3D.DistanceSquared(fleet.WorldPosition(), at);
            if (d >= best) continue;
            best = d;
            _selectedId = fleet.Key;
        }
        if (_selectedId == null && !string.IsNullOrEmpty(label)) ShowNotice(label, 6);
    }

    /// <summary>How near a linked position a fleet or grid has to be to be the thing the link
    /// meant. A row's position is the last report, and a ship at cruise covers kilometres between
    /// reports.</summary>
    private const double LinkedFleetMetres = 5000.0;

    /// <summary>Shown for any selected node. Greyed with a reason when the server does not offer
    /// the node window (MAP-20: it used to vanish, which read as "this place has no window"),
    /// captioned "Open node" either way: a node with nothing built opens the same window, where a field is founded.</summary>
    private void RefreshOpenButton(MapComponent component)
    {
        if (_openNode == null) return;
        MapWorld.MapNode node = SelectedNode(component);
        // Not on a bare contact: nothing about it is known, so its window would say nothing either.
        _openNode.Visible = node != null && node.Classed;
        if (node != null)
        {
            bool enabled = NodeDetailComponent.Available;
            if (_openNode.Enabled != enabled)
            {
                _openNode.Enabled = enabled;
                _openNode.SetToolTip(enabled
                    ? "Open this place's own window (Enter)."
                    : "This server does not offer the station window to this client.");
            }
            _openNode.Text = MapText.OpenButtonText(node.HasStation);
        }
        RefreshCampaignButtons(component);
        RefreshGpsButton(component);
    }

    /// <summary>For anything selected but the player's own marker: a node or planet where it is, a
    /// fleet or ship where it is now. In the first slot of the row when no node buttons precede it.</summary>
    private void RefreshGpsButton(MapComponent component)
    {
        if (_gps == null) return;
        MapRenderer.PlanetPick planet;
        bool node = IsNodeSelected(component);
        bool other = !node && (SelectedFleet(component) != null || _renderer.TryGetPlanet(_selectedId, out planet));
        _gps.Visible = node || other;
        if (!_gps.Visible) return;
        _gps.PositionX = node ? GpsNodeX : GpsPlanetX;
        string text = "GPS";
        if (_selectedId == _gpsAddedFor)
        {
            if (_gpsResult == GpsResult.Added) text = "Added";
            else if (_gpsResult == GpsResult.AlreadyThere) text = "In GPS";
        }
        _gps.Text = text;
    }

    /// <summary>Raid and Conquer for a selected node the viewer's faction does not own, Defend for
    /// one it does, while the server offers campaigns. A node already under one of the player's
    /// directives shows Cancel in that kind's slot and hides the others.</summary>
    private void RefreshCampaignButtons(MapComponent component)
    {
        if (_raid == null || _conquer == null || _defend == null) return;
        CampaignsComponent campaigns = CampaignsComponent.Instance;
        MapWorld.MapNode node = SelectedNode(component);
        bool offer = campaigns != null && CampaignsComponent.Available && node != null;
        if (!offer)
        {
            _raid.Visible = false;
            _conquer.Visible = false;
            _defend.Visible = false;
            return;
        }
        bool own = node.Relation == (byte)WireRelation.Own;
        WireCampaign standing;
        if (campaigns.TryGetDirectiveOn(node.Id, out standing))
        {
            bool conquest = standing.Kind == 1;
            bool defend = standing.Kind == 2;
            _raid.Visible = !conquest && !defend;
            _conquer.Visible = conquest;
            _defend.Visible = defend;
            // One word: the button is 0.11 wide, and only one of the three is visible in this state.
            _raid.Text = "Cancel";
            _conquer.Text = "Cancel";
            _defend.Text = "Cancel";
            string cancelWhy = Viewer.CommandBlocked;
            DisabledReason.Apply(_raid, cancelWhy == null, CancelTip, cancelWhy);
            DisabledReason.Apply(_conquer, cancelWhy == null, CancelTip, cancelWhy);
            DisabledReason.Apply(_defend, cancelWhy == null, CancelTip, cancelWhy);
            return;
        }
        _raid.Visible = !own;
        _conquer.Visible = !own;
        _defend.Visible = own;
        _raid.Text = "Raid";
        _conquer.Text = "Conquer";
        _defend.Text = "Defend";
        // Greyed with the reason rather than offered and refused after Send (FAC-575, audit MAP-4).
        string why = Viewer.CommandBlocked;
        DisabledReason.Apply(_raid, why == null, RaidTip, why);
        DisabledReason.Apply(_conquer, why == null, ConquerTip, why);
        DisabledReason.Apply(_defend, why == null, DefendTip, why);
    }

    private const string RaidTip = "Order your faction to raid this station: strikes for loot and to wear its hold down.";
    private const string ConquerTip = "Order your faction to take this station: raids until its hold is low, then a Conquer fleet.";
    private const string DefendTip = "Order your faction to keep a patrol circuit around this station and your stations near it.";
    private const string CancelTip = "Cancel your faction's campaign on this node.";

    /// <summary>Writes the block bottom-up, so it grows away from the buttons and an identity-only
    /// selection sits exactly where it always has. A selection with more lines than slots loses its
    /// first ones, which are the identity — never the event or the range beneath it.</summary>
    private void SetSelectionLines(string[] lines)
    {
        if (_selectionLines == null) return;
        int count = lines == null ? 0 : lines.Length;
        int offset = _selectionLines.Length - count;
        for (int i = 0; i < _selectionLines.Length; i++)
        {
            int index = i - offset;
            _selectionLines[i].Text = index >= 0 && index < count ? lines[index] : "";
        }
    }

    /// <summary>Identity only, by design: name, kind, owner, standing and range. Stock, prices and
    /// build queues are deliberately absent until it is decided what a player may see.</summary>
    private string[] DescribeSelection(MapComponent component)
    {
        if (_selectedId == null) return null;
        if (_selectedId == MapRenderer.SelfId) return new[] { "You" };

        MapRenderer.PlanetPick planet;
        if (_renderer.TryGetPlanet(_selectedId, out planet))
        {
            return new[]
            {
                planet.Name,
                "Radius: " + MapText.FormatDistance(planet.RadiusM),
                // To the surface, not to the centre: a range that counts 60 km of rock is not a
                // range anyone flies.
                "Range: " + MapText.FormatDistance(Math.Max(0.0,
                    Vector3D.Distance(planet.CentreM, MapComponent.LocalPlayerPosition())
                    - planet.RadiusM)),
            };
        }

        for (int i = 0; i < component.World.Nodes.Count; i++)
        {
            MapWorld.MapNode node = component.World.Nodes[i];
            if (node.Id != _selectedId) continue;
            var lines = new List<string>(SelectionLineCount);
            if (!node.Classed)
            {
                lines.Add("Unidentified contact");
            }
            else if (!node.Identified)
            {
                // No name and no capabilities below Identity: the stage and the ground are all a
                // sensor has resolved.
                string stage = NodeLabels.StageWord(node.Stage) ?? "Site";
                lines.Add(stage + "  [" + NodeLabels.Describe(node.DominantOre, node.Surveyed, 0, node.HasStation) + "]");
                lines.Add("Owner: not identified");
            }
            else
            {
                lines.Add(Factions.Wire.UiText.Place(node.DisplayName, node.Id) + "  [" + NodeLabels.Describe(
                    node.DominantOre, node.Surveyed, node.CapabilityMask, node.HasStation) + "]");
                lines.Add(MapText.OwnerLine(node.OwnerTag, node.Relation));
                // Whether it trades, beside the owner it is a fact about (MAP-13). What it sells is
                // the station window's and the Market's.
                string store = node.HasStation ? NodeLabels.StoreShort(node.Store) : null;
                if (store != null) lines.Add("Store: " + store);
            }
            if (node.Classed && !node.Detected) lines.Add(MapText.RememberedLine);
            string defence = MapText.DefenceLine(node.Defence, node.HasStation && node.Classed, node.DefenceAgeSeconds);
            if (defence != null) lines.Add(defence);
            AppendEventLines(component, node, lines);
            lines.Add("Range: " + MapText.FormatDistance(
                Vector3D.Distance(node.PositionM, MapComponent.LocalPlayerPosition())));
            return lines.ToArray();
        }

        for (int i = 0; i < component.World.Fleets.Count; i++)
        {
            MapWorld.MapFleet fleet = component.World.Fleets[i];
            if (fleet.Key != _selectedId) continue;
            return DescribeFleet(component, fleet);
        }

        // The selection outlived the snapshot it came from.
        _selectedId = null;
        return null;
    }

    // ---- Input --------------------------------------------------------------------------------

    public override void HandleInput(bool receivedFocusInThisUpdate)
    {
        // Base first: GUI widgets get first refusal, so a click on the chrome is not also a
        // click on the map behind it.
        base.HandleInput(receivedFocusInThisUpdate);
        if (!IsOpened) return;

        if (Config.Current.MapKey.HasPressed(MyInput.Static, lenient: true))
        {
            CloseScreen();
            return;
        }
        if (HandleKeys()) return;

        _camera.Zoom(Math.Sign(MyInput.Static.DeltaMouseScrollWheelValue()));

        // Screen pixels throughout: drag deltas, click hit-testing and the marker positions the
        // renderer records all live in one space, so none of them can drift apart.
        Vector2 cursor = MyInput.Static.GetMousePosition();
        bool overControl = IsMouseOverAnyControl();

        if (MyInput.Static.IsNewLeftMousePressed() && !overControl)
        {
            _dragAnchor = cursor;
            _orbiting = true;
            _dragTravelPx = 0f;
        }
        if (MyInput.Static.IsNewRightMousePressed() && !overControl)
        {
            _dragAnchor = cursor;
            _panning = true;
        }

        Vector2 pixels = cursor - _dragAnchor;
        if (_orbiting && MyInput.Static.IsLeftMousePressed())
        {
            _dragTravelPx += pixels.Length();
            _camera.Orbit(pixels.X * OrbitRadiansPerPixel, -pixels.Y * OrbitRadiansPerPixel);
            _dragAnchor = cursor;
        }
        else if (_orbiting)
        {
            _orbiting = false;
            // Only a press that never went anywhere is a click. Accumulated travel, not the last
            // frame's delta: a drag that comes to rest before the button is released has a delta of
            // zero, which is exactly the gesture that was silently clearing the selection.
            if (_dragTravelPx < ClickSlopPixels) HandleClick(cursor);
        }

        if (_panning && MyInput.Static.IsRightMousePressed())
        {
            _camera.Pan(pixels.X, pixels.Y, PanPixelsPerRadian);
            _dragAnchor = cursor;
        }
        else if (_panning)
        {
            _panning = false;
        }
    }

    /// <summary>
    /// Nearest marker under the cursor wins, in screen pixels. A second click inside the
    /// double-click window reframes the camera on it.
    ///
    /// Ties are broken by cursor proximity rather than by depth, so a near marker does not
    /// automatically win over a far one the cursor is actually pointing at -- which is what makes
    /// picking usable where markers are stacked.
    /// </summary>
    private void HandleClick(Vector2 cursorPx)
    {
        string hit = null;
        float bestDistance = float.MaxValue;
        for (int i = 0; i < _renderer.PickTargets.Count; i++)
        {
            MapRenderer.PickTarget target = _renderer.PickTargets[i];
            float distance = Vector2.Distance(target.ScreenPx, cursorPx);
            if (distance > target.RadiusPx || distance >= bestDistance) continue;
            bestDistance = distance;
            hit = target.Id;
        }

        // A click that found no marker is tested against the bodies themselves. Markers occluded by
        // a planet are already culled before they reach PickTargets, so anything the cursor did hit
        // is in front of the body behind it and keeps the click.
        if (hit == null) hit = PickPlanet(cursorPx);

        double now = DateTime.UtcNow.Ticks / (double)TimeSpan.TicksPerSecond;
        bool doubleClick = hit != null && hit == _selectedId && (now - _lastClickAt) < DoubleClickSeconds;
        _lastClickAt = now;
        _selectedId = hit;

        if (doubleClick) FrameOnSelection();
    }

    /// <summary>The body under the cursor, as a selection id, or null.</summary>
    private string PickPlanet(Vector2 cursorPx)
    {
        Vector3D from;
        Vector3D direction;
        if (!Projection.TryCursorRay(cursorPx, out from, out direction)) return null;
        MapRenderer.PlanetPick planet;
        return _renderer.TryPickPlanet(from, direction, out planet) ? planet.Id : null;
    }

    /// <summary>
    /// Take the camera to whatever is selected. The travel is a glide rather than a cut -- see
    /// MapCameraController.GlideTo -- and a body is framed by its own radius while everything else
    /// gets the station standoff.
    /// </summary>
    private void FrameOnSelection()
    {
        MapComponent component = MapComponent.Instance;
        if (component == null || _selectedId == null) return;

        // Never further out than the camera already is: a double-click from close in used to pull
        // the view back out to the station standoff (MAP-18).
        double standoff = Math.Min(_camera.DistanceM, FrameDistanceM);
        if (_selectedId == MapRenderer.SelfId)
        {
            _camera.GlideTo(MapComponent.LocalPlayerPosition(), standoff);
            return;
        }
        MapRenderer.PlanetPick planet;
        if (_renderer.TryGetPlanet(_selectedId, out planet))
        {
            _camera.GlideTo(planet.CentreM, planet.RadiusM * PlanetFrameRadii);
            return;
        }
        for (int i = 0; i < component.World.Nodes.Count; i++)
        {
            if (component.World.Nodes[i].Id != _selectedId) continue;
            _camera.GlideTo(component.World.Nodes[i].PositionM, standoff);
            return;
        }
        for (int i = 0; i < component.World.Fleets.Count; i++)
        {
            if (component.World.Fleets[i].Key != _selectedId) continue;
            _camera.GlideTo(component.World.Fleets[i].WorldPosition(), standoff);
            return;
        }
    }

    // ---- Keys (MAP-2, MAP-15) -------------------------------------------------------------------

    /// <summary>The map's own keys. The map has the GUI focus while open, so none of these reach
    /// the game's controls underneath. True when a key was used.</summary>
    private bool HandleKeys()
    {
        IMyInput input = MyInput.Static;
        if (input.IsNewKeyPressed(MyKeys.L))
        {
            FlipToggle(0);
            return true;
        }
        MapComponent component = MapComponent.Instance;
        if (component == null) return false;
        if (input.IsNewKeyPressed(MyKeys.H))
        {
            _selectedId = MapRenderer.SelfId;
            _camera.GlideTo(MapComponent.LocalPlayerPosition(), FrameDistanceM);
            return true;
        }
        if (input.IsNewKeyPressed(MyKeys.F))
        {
            FitAll(component);
            return true;
        }
        if (input.IsNewKeyPressed(MyKeys.N))
        {
            NextStation(component);
            return true;
        }
        if (input.IsNewKeyPressed(MyKeys.J))
        {
            NextFight(component);
            return true;
        }
        // A focused button takes Enter itself; leave it the key rather than doing two things.
        if (input.IsNewKeyPressed(MyKeys.Enter) && !(FocusedControl is MyGuiControlButton))
        {
            OpenSelectedNode();
            return true;
        }
        return false;
    }

    /// <summary>Everything drawn, in one view: the bounding box of the places and fleets on the
    /// map, from far enough to hold it.</summary>
    private void FitAll(MapComponent component)
    {
        bool showEmpty = Config.Current.MapShowEmptyNodes;
        var box = BoundingBoxD.CreateInvalid();
        for (int i = 0; i < component.World.Nodes.Count; i++)
        {
            MapWorld.MapNode node = component.World.Nodes[i];
            if (node.IsEmpty && !showEmpty) continue;
            box.Include(node.PositionM);
        }
        for (int i = 0; i < component.World.Fleets.Count; i++) box.Include(component.World.Fleets[i].WorldPosition());
        Vector3D self = MapComponent.LocalPlayerPosition();
        if (self != Vector3D.Zero) box.Include(self);
        if (!box.Valid) return;
        double radius = box.HalfExtents.Length();
        double distance = Math.Max(FrameDistanceM, Math.Min(radius * 2.0, MapCameraController.MaxDistanceM));
        _camera.GlideTo(box.Center, distance);
    }

    /// <summary>The next station by distance from the player: the first press picks the nearest,
    /// each press after it the next one out.</summary>
    private void NextStation(MapComponent component)
    {
        Vector3D self = MapComponent.LocalPlayerPosition();
        var stations = new List<MapWorld.MapNode>();
        for (int i = 0; i < component.World.Nodes.Count; i++)
            if (component.World.Nodes[i].HasStation) stations.Add(component.World.Nodes[i]);
        if (stations.Count == 0)
        {
            ShowNotice("No stations on your map yet.", 5);
            return;
        }
        stations.Sort((a, b) => Vector3D.DistanceSquared(a.PositionM, self)
            .CompareTo(Vector3D.DistanceSquared(b.PositionM, self)));
        int next = 0;
        for (int i = 0; i < stations.Count; i++)
        {
            if (stations[i].Id != _selectedId) continue;
            next = (i + 1) % stations.Count;
            break;
        }
        _selectedId = stations[next].Id;
        _camera.GlideTo(stations[next].PositionM, FrameDistanceM);
    }

    /// <summary>The next fight: a station under siege or breached, or a fleet engaging, in a fixed
    /// order so repeated presses visit each once (MAP-15: a fight off screen had no way to be found).</summary>
    private void NextFight(MapComponent component)
    {
        var ids = new List<string>();
        var positions = new List<Vector3D>();
        for (int i = 0; i < component.World.Nodes.Count; i++)
        {
            MapWorld.MapNode node = component.World.Nodes[i];
            MapWorld.MapAlarm alarm = component.World.AlarmFor(node.Id);
            if (alarm == null || !alarm.IsAttack) continue;
            ids.Add(node.Id);
            positions.Add(node.PositionM);
        }
        for (int i = 0; i < component.World.Fleets.Count; i++)
        {
            MapWorld.MapFleet fleet = component.World.Fleets[i];
            if (!fleet.IsEngaging) continue;
            ids.Add(fleet.Key);
            positions.Add(fleet.WorldPosition());
        }
        if (ids.Count == 0)
        {
            ShowNotice("No fights on your map right now.", 5);
            return;
        }
        int next = (ids.IndexOf(_selectedId) + 1) % ids.Count;
        _selectedId = ids[next];
        _camera.GlideTo(positions[next], FrameDistanceM);
    }

    // ---- Formatting ---------------------------------------------------------------------------

    /// <summary>
    /// What is happening at this node right now, and what happened here recently — the lines the
    /// pulsing ring on the map is an invitation to read.
    ///
    /// <para>Three sources, in the order a defender needs them: the siege on the station itself,
    /// the fleets fighting or standing at it, and then the history. Each is at most one line: the
    /// panel is four lines of room, not a report.</para>
    /// </summary>
    private void AppendEventLines(
        MapComponent component, MapWorld.MapNode node, List<string> lines)
    {
        MapWorld.MapAlarm alarm = component.World.AlarmFor(node.Id);
        if (alarm != null) lines.Add(DescribeAlarm(alarm));

        int attackers = 0, attackerHulls = 0, defenders = 0, defenderHulls = 0;
        string attackerTag = null, defenderTag = null;
        DateTime attackEnd = DateTime.MaxValue, defenceEnd = DateTime.MaxValue;
        for (int i = 0; i < component.World.Fleets.Count; i++)
        {
            MapWorld.MapFleet fleet = component.World.Fleets[i];
            if (!fleet.IsEngaging && !fleet.IsHoldingDefence) continue;
            // A dwell holds at its target, so its position is the node it is at whether or not
            // the destination was offered.
            Vector3D at = fleet.HasFlightPlan ? fleet.TargetM : fleet.WorldPosition();
            if (Vector3D.DistanceSquared(at, node.PositionM) > NodeMatchMetresSq) continue;

            if (fleet.IsEngaging)
            {
                attackers++;
                attackerHulls += fleet.ConvoySize;
                if (attackerTag == null) attackerTag = fleet.OwnerTag;
                if (fleet.HasFlightPlan && fleet.EtaUtc < attackEnd) attackEnd = fleet.EtaUtc;
            }
            else
            {
                defenders++;
                defenderHulls += fleet.ConvoySize;
                if (defenderTag == null) defenderTag = fleet.OwnerTag;
                if (fleet.HasFlightPlan && fleet.EtaUtc < defenceEnd) defenceEnd = fleet.EtaUtc;
            }
        }

        if (attackers > 0)
        {
            lines.Add("! Under attack: " + Attribution(attackerTag, attackers) + " x" + attackerHulls
                      + (attackEnd != DateTime.MaxValue
                          ? ", resolves in " + FormatRemaining(attackEnd - DateTime.UtcNow) : ""));
        }
        if (defenders > 0)
        {
            lines.Add("Defended: " + Attribution(defenderTag, defenders) + " x" + defenderHulls
                      + (defenceEnd != DateTime.MaxValue
                          ? ", relieves in " + FormatRemaining(defenceEnd - DateTime.UtcNow) : ""));
        }

        string recent = RecentEventAt(node.Id);
        if (recent != null) lines.Add(recent);
    }

    /// <summary>The siege on this station, in the phase's own words: a shield being worn down can
    /// still be denied, a breached one is a fight for the station itself, and a zone merely off is a
    /// window rather than an attack.</summary>
    private static string DescribeAlarm(MapWorld.MapAlarm alarm)
    {
        switch (alarm.State)
        {
            case WireZoneState.Besieged:
            {
                string line = "! Under siege: shield " + Percent(alarm.ZoneIntegrity);
                TimeSpan toBreach = alarm.UntilUtc - DateTime.UtcNow;
                // Only half the breach condition -- the pool has to be empty at that moment too --
                // so this is the earliest it can go, not a promise that it will.
                if (alarm.UntilUtc != DateTime.MinValue && toBreach.TotalSeconds > 0)
                    line += ", breach in " + FormatDuration(toBreach);
                return line;
            }
            case WireZoneState.Breached:
                return "! Safe zone breached: raid " + Percent(alarm.RaidProgress);
            case WireZoneState.Raided:
                return "! Raid succeeded here";
            default:
            {
                TimeSpan back = alarm.UntilUtc - DateTime.UtcNow;
                return alarm.UntilUtc != DateTime.MinValue && back.TotalSeconds > 0
                    ? "Safe zone down, back in " + FormatDuration(back)
                    : "Safe zone down";
            }
        }
    }

    /// <summary>The newest thing the viewer's faction has on record at this node. The feed is
    /// faction-scoped server-side, so this is silent about a fight between two other factions —
    /// which the alarm and fleet lines above still report, because those are what a sensor sees
    /// rather than what our own books remember.</summary>
    private static string RecentEventAt(string nodeId)
    {
        Events.EventsComponent events = Events.EventsComponent.Instance;
        if (events == null || !Events.EventsComponent.Available) return null;
        List<Events.EventsWorld.FactionEventRow> rows = events.World.Events;
        for (int i = 0; i < rows.Count; i++)
        {
            // Newest first, as the server sends it, so the first match is the latest.
            if (!string.Equals(rows[i].NodeId, nodeId, StringComparison.Ordinal)) continue;
            return Events.EventLabels.Headline(rows[i]) + "  (" + Events.EventLabels.Age(rows[i].Utc) + " ago)";
        }
        return null;
    }

    /// <summary>Who is doing it, when several factions are at one node.</summary>
    /// <summary>
    /// A fleet's panel, saying only what the viewer has learned (docs/fog-of-war.md → Intelligence
    /// grades). The server has already zeroed what lies above the tier, so each line is gated on the
    /// tier rather than on a zero, which would read a legacy one-hull convoy as unknown.
    /// </summary>
    private static string[] DescribeFleet(MapComponent component, MapWorld.MapFleet fleet)
    {
        if (fleet.IsGrid) return DescribeGrid(fleet);
        var lines = new List<string>(5);
        bool classed = fleet.Tier >= (byte)WireIntelTier.Class;
        bool identified = fleet.Tier >= (byte)WireIntelTier.Identity;

        lines.Add(MapText.FleetHeadline(classed, fleet.Kind, fleet.ConvoySize));
        lines.Add(identified
            ? "Owner: " + (fleet.OwnerTag ?? "unknown") + "  (" + MapText.RelationName(fleet.Relation) + ")"
            : "Owner: not identified");

        // Where it is going, by name: the route line ends at a marker, but which one is the
        // question a player asks of a fleet (MAP-9).
        if (fleet.HasFlightPlan)
        {
            string destination = MapText.DestinationLine(NodeNameAt(component, fleet.TargetM),
                fleet.IsEngaging, fleet.IsHoldingDefence);
            if (destination != null) lines.Add(destination);
        }

        // A dwelling fleet's ETA is the moment its strike RESOLVES, not an arrival: it is
        // already there. Labelling it "arrives in" describes a commute and hides the one window
        // in which the fight can still be answered.
        TimeSpan remaining = fleet.EtaUtc - DateTime.UtcNow;
        if (fleet.IsEngaging)
            lines.Add(fleet.HasFlightPlan ? "Fighting here: resolves in " + FormatRemaining(remaining) : "Fighting here");
        else if (fleet.IsHoldingDefence)
            lines.Add(fleet.HasFlightPlan ? "Holding station: relieves in " + FormatRemaining(remaining) : "Holding station");
        else if (fleet.HasFlightPlan)
            lines.Add("Arrives in: " + FormatRemaining(remaining));
        lines.Add("Range: " + MapText.FormatDistance(
            Vector3D.Distance(fleet.WorldPosition(), MapComponent.LocalPlayerPosition())));
        return lines.ToArray();
    }

    /// <summary>The name of the node a fleet's leg ends at, as far as the viewer knows it, or null
    /// when it ends somewhere that is not a node on this map.</summary>
    private static string NodeNameAt(MapComponent component, Vector3D positionM)
    {
        for (int i = 0; i < component.World.Nodes.Count; i++)
        {
            MapWorld.MapNode node = component.World.Nodes[i];
            if (Vector3D.DistanceSquared(node.PositionM, positionM) > NodeMatchMetresSq) continue;
            if (!node.Identified) return "an unidentified " + (NodeLabels.StageWord(node.Stage) ?? "site").ToLowerInvariant();
            return node.LabelText ?? node.DisplayName ?? node.Id;
        }
        return null;
    }

    /// <summary>A grid's panel: the server's label for the viewer's tier, the grid's name once
    /// identified, and its range.</summary>
    private static string[] DescribeGrid(MapWorld.MapFleet fleet)
    {
        var lines = new List<string>(3);
        lines.Add(fleet.Name ?? (fleet.Tier >= (byte)WireIntelTier.Class ? "Grid" : "Unidentified contact"));
        if (!string.IsNullOrEmpty(fleet.Label)) lines.Add(fleet.Label);
        lines.Add("Range: " + MapText.FormatDistance(
            Vector3D.Distance(fleet.WorldPosition(), MapComponent.LocalPlayerPosition())));
        return lines.ToArray();
    }

    private static string Attribution(string tag, int fleets)
    {
        string who = string.IsNullOrEmpty(tag) ? "unknown" : tag;
        return fleets > 1 ? who + " +" + (fleets - 1) : who;
    }

    private static string Percent(double fraction)
    {
        return (fraction * 100.0).ToString("0") + "%";
    }

    private static string FormatRemaining(TimeSpan span)
    {
        return span.TotalSeconds <= 0 ? "now" : FormatDuration(span);
    }

    private static string FormatDuration(TimeSpan span)
    {
        return Factions.Wire.UiText.Duration((long)Math.Max(0, span.TotalSeconds));
    }
}
