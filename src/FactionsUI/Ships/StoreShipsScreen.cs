using System;
using System.Collections.Generic;
using System.Globalization;
using System.Reflection;
using System.Text;
using Factions.Wire;
using FactionsUI.Store;
using HarmonyLib;
using Sandbox.Definitions;
using Sandbox.Game.Entities.Blocks;
using Sandbox.Game.GameSystems;
using Sandbox.Game.Gui;
using Sandbox.Game.Screens.ViewModels;
using Sandbox.Game.World;
using Sandbox.Graphics.GUI;
using VRage.Game;
using VRage.Game.ModAPI.Interfaces;
using VRage.Input;
using VRage.Utils;
using VRageMath;

namespace FactionsUI.Ships;

/// <summary>
/// The store's Ships tab window (FAC-557): every grid offer in one store block, the selected hull
/// turning in 3D, its bill, who designed it, and a Buy button.
///
/// <para><b>How the picture is made.</b> SE has no API for drawing a scene into a GUI control, so
/// the window takes the main view, as the map does. It installs <see cref="ShowroomCamera"/> on a
/// point <see cref="ShowroomOffsetM"/> above the player, builds the selected hull there as a
/// client-only preview (<see cref="ShipShowroom"/>), and draws its panels over the frame the game
/// renders anyway. The middle of the screen is left open for the hull.</para>
///
/// <para><b>Borrowed global state, returned in <see cref="OnRemoved"/>:</b> the camera controller
/// and <c>MyHud.MinimalHud</c>, the pair the map takes. The far planes are left alone, because the
/// hull is never more than a few hundred metres from the camera.</para>
///
/// <para><b>Buying is SE's own purchase.</b> Buy raises <c>MyStoreBlock.CreateBuyRequest</c> with the
/// offer's store item id, as SE's Buy tab does, so the server's checks, the payment, the spawn and
/// the sale record are the same for both. The answer goes to the store screen's own result handler,
/// which shows SE's error box and refreshes the store, and then the list here is asked for again.</para>
/// </summary>
internal sealed class StoreShipsScreen : MyGuiScreenBase
{
    private const double ShowroomOffsetM = 2000.0;
    private const double OrbitRadiansPerPixel = 0.006;

    /// <summary>The server drops some refusals without answering, and a lost answer would otherwise
    /// hold the Buy button down until the window closed.</summary>
    private static readonly TimeSpan BuyTimeout = TimeSpan.FromSeconds(20);

    private static readonly MethodInfo CreateBuyRequestMethod =
        AccessTools.Method(typeof(MyStoreBlock), "CreateBuyRequest");
    private static readonly MethodInfo OnBuyResultMethod =
        AccessTools.Method(typeof(MyStoreBlockViewModel), "OnBuyResult");
    private static readonly FieldInfo EconomyTickField =
        AccessTools.Field(typeof(MyStoreBlockViewModel), "m_lastEconomyTick");

    // Panel geometry, in the screen's centred coordinates.
    private const float Top = -0.46f;
    private const float Bottom = 0.46f;
    private const float PanelWidth = 0.42f;
    private const float LeftX = -0.66f;
    private const float RightX = 0.66f - PanelWidth;
    private const float Pad = 0.015f;
    private const float InnerWidth = PanelWidth - 2f * Pad;

    internal static StoreShipsScreen Instance { get; private set; }

    private readonly MyStoreBlock _block;
    private readonly MyStoreBlockViewModel _viewModel;
    private readonly string _storeName;
    private readonly ShowroomCamera _camera = new ShowroomCamera();

    private ShipShowroom _room;
    private MyObjectBuilder_CubeGrid[] _staged;
    private Vector3D _showroomAt;
    private IMyCameraController _previousCamera;
    private bool _previousMinimalHud;
    private bool _borrowed;

    private MyGuiControlLabel _listStatus;
    private MyGuiControlTable _shipTable;
    private MyGuiControlMultilineText _details;
    private MyGuiControlTable _componentTable;
    private MyGuiControlTable _categoryTable;
    /// <summary>The three tables' column fits (UI-23), refitted after each poll.</summary>
    private ColumnFit[] _fits = new ColumnFit[0];
    private MyGuiControlLabel _previewStatus;
    private MyGuiControlButton _buyButton;

    private int _seenRevision = -1;
    private string _drawnList;
    private string _drawnBill;
    private long _selectedItemId;
    private string _selectedPrefabId;
    private bool _autoSelected;

    private bool _buyInFlight;
    private DateTime _buySentUtc;
    private string _buyMessage;

    private Vector2 _dragAnchor;
    private bool _orbiting;

    private StoreShipsScreen(MyStoreBlock block, MyStoreBlockViewModel viewModel)
        : base(new Vector2(0.5f, 0.5f), null, null, isTopMostScreen: false)
    {
        _block = block;
        _viewModel = viewModel;
        _storeName = block != null && !string.IsNullOrEmpty(block.CustomName?.ToString())
            ? block.CustomName.ToString() : "Store";
        m_closeOnEsc = true;
        CanBeHidden = true;
        CanHideOthers = true;
        CloseButtonEnabled = false;
        EnabledBackgroundFade = false;
        RecreateControls(constructor: true);
    }

    /// <summary>Opens the window on <paramref name="block"/>. <paramref name="viewModel"/> is the
    /// store screen behind it, whose economy tick a purchase carries and whose result handler shows
    /// the outcome.</summary>
    internal static void Open(MyStoreBlock block, MyStoreBlockViewModel viewModel)
    {
        try
        {
            if (Instance != null || block == null) return;
            MyGuiSandbox.AddScreen(new StoreShipsScreen(block, viewModel));
        }
        catch (Exception ex)
        {
            Plugin.Log("store ships window open failed: " + ex);
        }
    }

    public override string GetFriendlyName()
    {
        return "FactionsUI.StoreShipsScreen";
    }

    public override void LoadContent()
    {
        base.LoadContent();
        Instance = this;
        BorrowCamera();
        StoreShipsComponent component = StoreShipsComponent.Instance;
        if (component != null) component.RequestList(_block.EntityId);
    }

    public override void OnRemoved()
    {
        // The hull first, then the camera: a frame rendered between the two would look at an
        // empty sky rather than leave the player in a detached view.
        DisposeRoom();
        Restore();
        StoreShipsComponent component = StoreShipsComponent.Instance;
        if (component != null) component.Clear();
        Instance = null;
        base.OnRemoved();
    }

    // ---- The camera and the hull --------------------------------------------------------------

    private void BorrowCamera()
    {
        if (_borrowed) return;
        try
        {
            if (MySector.MainCamera == null || MySession.Static == null) return;

            Vector3D eye = MySector.MainCamera.Position;
            Vector3 gravity = MyGravityProviderSystem.CalculateNaturalGravityInPoint(eye);
            Vector3D up = gravity.LengthSquared() > 1e-4f
                ? -Vector3D.Normalize((Vector3D)gravity)
                : Vector3D.Normalize((Vector3D)MySector.MainCamera.UpVector);
            _showroomAt = eye + up * ShowroomOffsetM;

            _camera.Up = up;
            _camera.Forward = SunSideForward(up);
            _camera.Frame(new BoundingSphereD(_showroomAt, 20.0));

            _previousCamera = MySession.Static.CameraController;
            MySession.Static.CameraController = _camera;
            _previousMinimalHud = MyHud.MinimalHud;
            MyHud.MinimalHud = true;
            _borrowed = true;
        }
        catch (Exception ex)
        {
            Plugin.Log("store ships window could not take the camera: " + ex);
            Restore();
        }
    }

    /// <summary>Puts <paramref name="blueprint"/> in the showroom in place of whatever was there.
    /// The hull stands upright in the camera's own basis, nose to the opening view. The camera keeps
    /// its angle and is reframed on the new hull's size.</summary>
    private void Stage(MyObjectBuilder_CubeGrid[] blueprint, string title)
    {
        _staged = blueprint;
        DisposeRoom();
        if (blueprint == null || !_borrowed) return;
        try
        {
            string error;
            _room = ShipShowroom.Build(blueprint,
                MatrixD.CreateWorld(_showroomAt, _camera.Forward, _camera.Up), out error);
            if (_room == null)
            {
                SetPreviewStatus("Could not build the preview: " + error);
                Plugin.Log("store ship preview build failed prefab=" + title + " reason=" + error);
                return;
            }
            _camera.Frame(_room.Bounds);
        }
        catch (Exception ex)
        {
            Plugin.Log("store ship preview failed while staging: " + ex);
            SetPreviewStatus("The preview failed; see the FactionsUI log.");
            DisposeRoom();
        }
    }

    private void DisposeRoom()
    {
        if (_room == null) return;
        _room.Dispose();
        _room = null;
    }

    private static Vector3D SunSideForward(Vector3D up)
    {
        Vector3D sun = MySector.DirectionToSunNormalized;
        Vector3D flat = sun - up * Vector3D.Dot(sun, up);
        if (flat.LengthSquared() > 1e-4) return Vector3D.Normalize(flat);
        Vector3D any = Math.Abs(up.X) < 0.9 ? Vector3D.UnitX : Vector3D.UnitY;
        return Vector3D.Normalize(Vector3D.Cross(up, any));
    }

    private void Restore()
    {
        if (!_borrowed) return;
        _borrowed = false;
        try
        {
            if (MySession.Static != null && MySession.Static.CameraController == _camera)
                MySession.Static.CameraController = _previousCamera;
            MyHud.MinimalHud = _previousMinimalHud;
        }
        catch (Exception ex)
        {
            Plugin.Log("store ships window close failed while restoring the camera: " + ex);
        }
    }

    // ---- Controls -----------------------------------------------------------------------------

    public override void RecreateControls(bool constructor)
    {
        base.RecreateControls(constructor);

        // Backdrops first, so every other control draws over them and the hull shows between them.
        Vector4 backdrop = Palette.ShowroomBackdrop.ToVector4();
        Controls.Add(new MyGuiControlPanel(new Vector2(LeftX, Top), new Vector2(PanelWidth, Bottom - Top),
            backdrop, MyGuiConstants.BLANK_TEXTURE, null, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP));
        Controls.Add(new MyGuiControlPanel(new Vector2(RightX, Top), new Vector2(PanelWidth, Bottom - Top),
            backdrop, MyGuiConstants.BLANK_TEXTURE, null, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP));

        // Left: the offers, then the selected one's details.
        float left = LeftX + Pad;
        float y = Top + Pad;
        AddLabel(new Vector2(left, y), "Ships - " + _storeName, 0.95f);
        y += 0.04f;
        _listStatus = AddLabel(new Vector2(left, y), "Asking the store...", 0.68f);
        y += 0.035f;

        // VisibleRowsCount, not Size.Y, sets a table's height; what follows is placed off the
        // table's real size afterwards.
        _shipTable = new MyGuiControlTable
        {
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Position = new Vector2(left, y),
            Size = new Vector2(InnerWidth, 0f),
            Name = "StoreShipsList",
            ColumnsCount = 3,
            VisibleRowsCount = 9,
        };
        _shipTable.SetColumnName(0, new StringBuilder("Ship"));
        _shipTable.SetColumnName(1, new StringBuilder("Price"));
        _shipTable.SetColumnName(2, new StringBuilder("For sale"));
        _shipTable.ItemSelected += (table, args) => OnShipSelected();
        Controls.Add(_shipTable);
        y += _shipTable.Size.Y + 0.015f;

        _details = new MyGuiControlMultilineText(
            position: new Vector2(left, y),
            size: new Vector2(InnerWidth, Bottom - Pad - y),
            backgroundColor: null,
            font: "Blue",
            textScale: 0.7f,
            textAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            contents: null,
            drawScrollbarV: true,
            drawScrollbarH: false,
            textBoxAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            textPadding: new MyGuiBorderThickness(0.004f, 0.004f))
        {
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Name = "StoreShipsDetails",
        };
        Controls.Add(_details);

        // Right: the bill, the preview's state, and the buttons.
        float right = RightX + Pad;
        y = Top + Pad;
        AddLabel(new Vector2(right, y), "Components", 0.8f);
        y += 0.035f;
        _componentTable = new MyGuiControlTable
        {
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Position = new Vector2(right, y),
            Size = new Vector2(InnerWidth, 0f),
            Name = "StoreShipsComponents",
            ColumnsCount = 2,
            VisibleRowsCount = 9,
        };
        _componentTable.SetColumnName(0, new StringBuilder("Component"));
        _componentTable.SetColumnName(1, new StringBuilder("Count"));
        Controls.Add(_componentTable);
        y += _componentTable.Size.Y + 0.015f;

        AddLabel(new Vector2(right, y), "Blocks", 0.8f);
        y += 0.035f;
        _categoryTable = new MyGuiControlTable
        {
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Position = new Vector2(right, y),
            Size = new Vector2(InnerWidth, 0f),
            Name = "StoreShipsCategories",
            ColumnsCount = 2,
            VisibleRowsCount = 6,
        };
        _categoryTable.SetColumnName(0, new StringBuilder("Kind"));
        _categoryTable.SetColumnName(1, new StringBuilder("Blocks"));
        Controls.Add(_categoryTable);
        y += _categoryTable.Size.Y + 0.012f;
        _fits = new[] { new ColumnFit(_shipTable), new ColumnFit(_componentTable), new ColumnFit(_categoryTable) };
        foreach (ColumnFit fit in _fits) fit.Refresh();

        _previewStatus = AddLabel(new Vector2(right, y), "", 0.62f);

        _buyButton = new MyGuiControlButton(
            position: new Vector2(RightX + PanelWidth - Pad, Bottom - Pad),
            visualStyle: MyGuiControlButtonStyleEnum.Rectangular,
            size: new Vector2(0.22f, 0.04f),
            originAlign: MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_BOTTOM,
            text: new StringBuilder("Buy"),
            textScale: 0.7f,
            onButtonClick: OnBuy);
        _buyButton.Enabled = false;
        Controls.Add(_buyButton);

        Controls.Add(new MyGuiControlButton(
            position: new Vector2(right, Bottom - Pad),
            visualStyle: MyGuiControlButtonStyleEnum.Rectangular,
            size: new Vector2(0.12f, 0.04f),
            originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_BOTTOM,
            text: new StringBuilder("Close"),
            textScale: 0.7f,
            onButtonClick: _ => CloseScreen()));

        Controls.Add(new MyGuiControlLabel(
            position: new Vector2(0f, Bottom - Pad),
            text: "Drag to turn, scroll to zoom, Esc to close",
            textScale: 0.62f,
            originAlign: MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_BOTTOM));

        _seenRevision = -1;
        _drawnList = null;
        _drawnBill = null;
    }

    private MyGuiControlLabel AddLabel(Vector2 position, string text, float scale)
    {
        var label = new MyGuiControlLabel(
            position: position,
            text: text,
            textScale: scale,
            originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP);
        Controls.Add(label);
        return label;
    }

    private void SetPreviewStatus(string text)
    {
        if (_previewStatus != null) _previewStatus.Text = text ?? "";
    }

    // ---- Frame --------------------------------------------------------------------------------

    public override bool Update(bool hasFocus)
    {
        try
        {
            Poll();
            foreach (ColumnFit fit in _fits) fit.Refresh();
        }
        catch (Exception ex)
        {
            Plugin.Log("store ships window refresh failed: " + ex);
        }
        return base.Update(hasFocus);
    }

    private void Poll()
    {
        if (_buyInFlight && DateTime.UtcNow - _buySentUtc > BuyTimeout)
        {
            _buyInFlight = false;
            _buyMessage = "The store did not answer the purchase. Check your balance before trying again.";
            _seenRevision = -1;
        }

        StoreShipsComponent component = StoreShipsComponent.Instance;
        if (component == null)
        {
            _listStatus.Text = "The Ships tab is not available.";
            return;
        }
        if (component.Revision == _seenRevision) return;
        _seenRevision = component.Revision;

        RefreshList(component);
        WireStoreShip ship;
        bool selected = TrySelected(component, out ship);
        if (selected && component.DetailItemId != ship.StoreItemId)
            component.RequestDetail(ship.StoreItemId, ship.PrefabId);

        RefreshDetails(component, selected, ship);
        RefreshBill(component, selected, ship);

        bool current = selected && component.DetailItemId == ship.StoreItemId;
        MyObjectBuilder_CubeGrid[] blueprint = current ? component.Blueprint : null;
        if (!ReferenceEquals(blueprint, _staged)) Stage(blueprint, ship.PrefabId);
        if (_room == null || !ReferenceEquals(blueprint, _staged))
            SetPreviewStatus(current ? component.BlueprintStatus : "");
        else
            SetPreviewStatus(_room.Grids.Count + (_room.Grids.Count == 1 ? " grid, " : " grids, ")
                             + Quantities.Exact(_room.BlockCount) + " blocks in the preview.");

        RefreshBuy(selected, ship);
    }

    private void RefreshList(StoreShipsComponent component)
    {
        if (!component.HasList)
        {
            _listStatus.Text = StoreShipsComponent.Available ? "Asking the store..." : "The Ships tab is not available.";
            if (TableRows.Changed(ref _drawnList, "")) _shipTable.Clear();
            return;
        }

        WireStoreShips list = component.List;
        WireStoreShip[] ships = list.Ships ?? new WireStoreShip[0];
        if (!list.Ok)
            _listStatus.Text = string.IsNullOrEmpty(list.Reason) ? "The store refused the list." : list.Reason;
        else if (ships.Length == 0)
            _listStatus.Text = "This store has no ships for sale.";
        else
            _listStatus.Text = ships.Length + (ships.Length == 1 ? " ship for sale." : " ships for sale.");

        var signature = new StringBuilder();
        foreach (WireStoreShip s in ships)
            signature.Append(s.StoreItemId).Append('|').Append(s.Price).Append('|').Append(s.Count).Append(';');
        if (!TableRows.Changed(ref _drawnList, signature.ToString())) return;

        TableRows.PreservingScroll(_shipTable, () =>
        {
            _shipTable.Clear();
            foreach (WireStoreShip s in ships)
            {
                var row = new MyGuiControlTable.Row(s);
                row.AddCell(new MyGuiControlTable.Cell(Label(s), toolTip: s.PrefabId));
                row.AddCell(new MyGuiControlTable.Cell(Quantities.Count(s.Price),
                    toolTip: Factions.Wire.UiText.Credits(s.Price)));
                row.AddCell(new MyGuiControlTable.Cell(s.Count.ToString(CultureInfo.InvariantCulture)));
                _shipTable.Add(row);
            }
        });

        // Keep the player's selection across a refresh. A store refresh gives every offer a new id,
        // so the same prefab is the next best match.
        int index = IndexOf(ships, _selectedItemId, null);
        if (index < 0) index = IndexOf(ships, 0, _selectedPrefabId);
        if (index < 0 && !_autoSelected && ships.Length > 0)
        {
            index = 0;
            _autoSelected = true;
        }
        if (index >= 0)
        {
            _shipTable.SelectedRowIndex = index;
            _selectedItemId = ships[index].StoreItemId;
            _selectedPrefabId = ships[index].PrefabId;
        }
        else
        {
            _shipTable.SelectedRowIndex = null;
            _selectedItemId = 0;
            _selectedPrefabId = null;
        }
    }

    private static int IndexOf(WireStoreShip[] ships, long itemId, string prefabId)
    {
        for (int i = 0; i < ships.Length; i++)
        {
            if (itemId != 0 && ships[i].StoreItemId == itemId) return i;
            if (itemId == 0 && prefabId != null && string.Equals(ships[i].PrefabId, prefabId, StringComparison.Ordinal)) return i;
        }
        return -1;
    }

    private bool TrySelected(StoreShipsComponent component, out WireStoreShip ship)
    {
        ship = default(WireStoreShip);
        if (_selectedItemId == 0 || !component.HasList || component.List.Ships == null) return false;
        int index = IndexOf(component.List.Ships, _selectedItemId, null);
        if (index < 0) return false;
        ship = component.List.Ships[index];
        return true;
    }

    private void OnShipSelected()
    {
        MyGuiControlTable.Row row = _shipTable.SelectedRow;
        if (!(row?.UserData is WireStoreShip ship)) return;
        if (ship.StoreItemId == _selectedItemId) return;
        _selectedItemId = ship.StoreItemId;
        _selectedPrefabId = ship.PrefabId;
        _buyMessage = null;
        StoreShipsComponent component = StoreShipsComponent.Instance;
        if (component != null) component.RequestDetail(ship.StoreItemId, ship.PrefabId);
        _seenRevision = -1;
    }

    private void RefreshDetails(StoreShipsComponent component, bool selected, WireStoreShip ship)
    {
        _details.Clear();
        if (!selected)
        {
            _details.AppendText(component.HasList ? "Select a ship to see it." : "");
            return;
        }
        _details.AppendText(StoreShipText.Details(ship));
        if (!string.IsNullOrEmpty(_buyMessage))
        {
            _details.AppendLine();
            _details.AppendLine();
            _details.AppendText(_buyMessage);
        }
    }

    private void RefreshBill(StoreShipsComponent component, bool selected, WireStoreShip ship)
    {
        bool have = selected && component.HasDetail && component.DetailItemId == ship.StoreItemId && component.Detail.Ok;
        string signature = have ? ship.StoreItemId.ToString(CultureInfo.InvariantCulture) : "";
        if (!TableRows.Changed(ref _drawnBill, signature)) return;

        _componentTable.Clear();
        _categoryTable.Clear();
        if (!have) return;

        WireStoreShipDetail detail = component.Detail;
        if (detail.Components != null)
        {
            foreach (WireShipComponent c in detail.Components)
            {
                var row = new MyGuiControlTable.Row(c);
                row.AddCell(new MyGuiControlTable.Cell(ComponentName(c)));
                row.AddCell(new MyGuiControlTable.Cell(Quantities.Count(c.Count), toolTip: Quantities.Exact(c.Count)));
                _componentTable.Add(row);
            }
        }
        if (detail.Categories != null)
        {
            foreach (WireBlockCategoryCount c in detail.Categories)
            {
                var row = new MyGuiControlTable.Row(c);
                row.AddCell(new MyGuiControlTable.Cell(StoreShipText.CategoryName(c.Category)));
                row.AddCell(new MyGuiControlTable.Cell(Quantities.Count(c.Count), toolTip: Quantities.Exact(c.Count)));
                _categoryTable.Add(row);
            }
        }
    }

    /// <summary>The client's own name for the component, which is the player's language; the
    /// server's label when this client has no definition for it.</summary>
    private static string ComponentName(WireShipComponent c)
    {
        if (string.IsNullOrEmpty(c.Subtype)) return c.Label ?? "";
        try
        {
            MyPhysicalItemDefinition def;
            var id = new MyDefinitionId(typeof(MyObjectBuilder_Component), c.Subtype);
            if (MyDefinitionManager.Static != null
                && MyDefinitionManager.Static.TryGetPhysicalItemDefinition(id, out def)
                && def != null && !string.IsNullOrEmpty(def.DisplayNameText))
                return def.DisplayNameText;
        }
        catch
        {
        }
        return !string.IsNullOrEmpty(c.Label) ? c.Label : c.Subtype;
    }

    private static string Label(WireStoreShip s)
    {
        return !string.IsNullOrEmpty(s.Label) ? s.Label : s.PrefabId ?? "";
    }

    // ---- Buying -------------------------------------------------------------------------------

    private void RefreshBuy(bool selected, WireStoreShip ship)
    {
        bool can = selected && ship.Count > 0 && !_buyInFlight && CreateBuyRequestMethod != null
                   && EconomyTickField != null && _viewModel != null;
        _buyButton.Enabled = can;
        string text = _buyInFlight ? "Buying..."
            : selected ? "Buy for " + Factions.Wire.UiText.Credits(ship.Price) : "Buy";
        _buyButton.Text = text;
    }

    private void OnBuy(MyGuiControlButton button)
    {
        try
        {
            StoreShipsComponent component = StoreShipsComponent.Instance;
            WireStoreShip ship;
            if (_buyInFlight || component == null || !TrySelected(component, out ship)) return;

            // SE's station purchase looks up an inventory on the entity it is given before it
            // looks at the item type, so a grid purchase still names one. The player's own
            // character is the one SE's Buy tab offers first.
            long target = MySession.Static != null && MySession.Static.LocalCharacter != null
                ? MySession.Static.LocalCharacter.EntityId : 0;
            if (target == 0)
            {
                _buyMessage = "You need to be in your suit to buy a ship.";
                _seenRevision = -1;
                return;
            }

            double economyTick = (double)EconomyTickField.GetValue(_viewModel);
            Action<MyStoreBuyItemResult> callback = OnBuyResult;
            CreateBuyRequestMethod.Invoke(_block, new object[] { ship.StoreItemId, 1, target, economyTick, callback });
            _buyInFlight = true;
            _buySentUtc = DateTime.UtcNow;
            _buyMessage = null;
            _seenRevision = -1;
        }
        catch (Exception ex)
        {
            _buyInFlight = false;
            _buyMessage = "The purchase could not be sent; see the FactionsUI log.";
            _seenRevision = -1;
            Plugin.Log("store ship buy failed: " + ex);
        }
    }

    private void OnBuyResult(MyStoreBuyItemResult result)
    {
        _buyInFlight = false;
        _seenRevision = -1;
        bool success = result != null && result.Result == MyStoreBuyItemResults.Success;
        _buyMessage = success
            ? "Bought. The ship is spawning near the store."
            : "Not bought: " + (result != null ? result.Result.ToString() : "no answer") + ".";
        try
        {
            // SE's own handler shows its error box, refreshes the store and updates the balance.
            if (OnBuyResultMethod != null && _viewModel != null) OnBuyResultMethod.Invoke(_viewModel, new object[] { result });
        }
        catch (Exception ex)
        {
            Plugin.Log("store screen could not take the purchase result: " + ex);
        }
        StoreShipsComponent component = StoreShipsComponent.Instance;
        if (component != null && Instance == this) component.RequestList(_block.EntityId);
    }

    // ---- Input --------------------------------------------------------------------------------

    public override void HandleInput(bool receivedFocusInThisUpdate)
    {
        base.HandleInput(receivedFocusInThisUpdate);
        if (!IsOpened || !_borrowed) return;

        Vector2 cursor = MyInput.Static.GetMousePosition();
        if (!IsMouseOverAnyControl())
            _camera.Zoom(Math.Sign(MyInput.Static.DeltaMouseScrollWheelValue()));

        if (MyInput.Static.IsNewLeftMousePressed() && !IsMouseOverAnyControl())
        {
            _dragAnchor = cursor;
            _orbiting = true;
        }
        if (_orbiting && MyInput.Static.IsLeftMousePressed())
        {
            Vector2 pixels = cursor - _dragAnchor;
            // The camera orbits opposite to the drag, so the hull turns the way the mouse moves.
            _camera.Orbit(pixels.X * OrbitRadiansPerPixel, pixels.Y * OrbitRadiansPerPixel);
            _dragAnchor = cursor;
        }
        else
        {
            _orbiting = false;
        }
    }
}
