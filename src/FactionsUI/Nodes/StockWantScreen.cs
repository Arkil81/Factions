using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Factions.Wire;
using Sandbox;
using Sandbox.Graphics.GUI;
using VRage.Game;
using VRage.Utils;
using VRageMath;

namespace FactionsUI.Nodes;

/// <summary>
/// Want more...: how many of an item this station keeps, behind the Stock tab of the station window.
/// It sets the faction's Stock order for the item here, or its order for every station.
///
/// <para>Opened on a row, it edits that item. Opened with no row selected it lists every item a Stock
/// order may name, so a player can ask for an ore the station holds none of. The Source column says
/// where an item could come from today; an item with no known source stays orderable, because the
/// order is what makes the want visible to whoever could fill it.</para>
///
/// <para>With an order already in place the dialog edits it: a new Wanted (0 removes the order), its
/// priority, and whether it is paused. With none it creates one. The server re-validates every field
/// through the entry points the chat verbs use, and its reply shows on the station window's status
/// line.</para>
/// </summary>
internal sealed class StockWantScreen : FactionsWindow
{
    private const int ItemColumns = 3;

    private static readonly Vector2 PickSize = new Vector2(0.8f, 0.8f);
    private static readonly Vector2 FixedSize = new Vector2(0.6f, 0.42f);

    internal static StockWantScreen Instance { get; private set; }

    private readonly string _nodeId;
    private readonly string _nodeLabel;
    /// <summary>The item the dialog was opened on, or null to pick one from the list.</summary>
    private readonly string _fixedKey;
    private readonly Vector2 _size;

    private MyGuiControlTextbox _filter;
    private MyGuiControlTable _items;
    private MyGuiControlLabel _selected;
    private MyGuiControlTextbox _quantity;
    private MyGuiControlCheckbox _everyStation;
    private MyGuiControlTextbox _priority;
    private MyGuiControlCheckbox _paused;
    private MyGuiControlLabel _existing;
    private MyGuiControlLabel _status;
    private MyGuiControlButton _set;

    private string _selectedKey;
    private bool _allStations;
    private string _drawnFilter;
    private List<WireStockItem> _drawnItems;
    /// <summary>The (item, scope, order revision) the fields were last filled from, so a snapshot
    /// arriving while the player types does not overwrite what they typed.</summary>
    private string _filledFor;
    private int _drawnRevision = -1;

    private StockWantScreen(string nodeId, string nodeLabel, string itemKey, long wanted, bool everyStation)
        : base(itemKey == null ? PickSize : FixedSize)
    {
        _nodeId = nodeId;
        _nodeLabel = nodeLabel;
        _fixedKey = itemKey;
        _selectedKey = itemKey;
        _allStations = everyStation;
        _size = itemKey == null ? PickSize : FixedSize;
        RecreateControls(constructor: true);
        if (_quantity != null && wanted > 0) _quantity.Text = wanted.ToString(CultureInfo.InvariantCulture);
    }

    /// <summary>Opens on <paramref name="itemKey"/> at <paramref name="nodeId"/>, prefilled with what
    /// the row shows, or with an item list when <paramref name="itemKey"/> is null.</summary>
    internal static void Open(string nodeId, string nodeLabel, string itemKey, long wanted, bool everyStation)
    {
        if (string.IsNullOrEmpty(nodeId)) return;
        try
        {
            Instance?.CloseScreen();
            MyGuiSandbox.AddScreen(new StockWantScreen(nodeId, nodeLabel, itemKey, wanted, everyStation));
        }
        catch (Exception ex)
        {
            Plugin.Log("want more dialog open failed: " + ex);
        }
    }

    public override string GetFriendlyName()
    {
        return "FactionsUI.StockWantScreen";
    }

    public override void LoadContent()
    {
        base.LoadContent();
        Instance = this;
        StockOrdersComponent.Instance?.SetStreaming(true);
    }

    public override void OnRemoved()
    {
        if (Instance == this)
        {
            Instance = null;
            StockOrdersComponent.Instance?.SetStreaming(false);
        }
        base.OnRemoved();
    }

    // ---- Chrome -------------------------------------------------------------------------------

    public override void RecreateControls(bool constructor)
    {
        base.RecreateControls(constructor);
        AddCaption("Want more");

        Vector2 topLeft = -_size * 0.5f;
        float left = topLeft.X + LeftMargin;
        float width = _size.X - 2f * LeftMargin;
        float fieldLeft = left + 0.13f;
        float row = topLeft.Y + 0.09f;

        AddLabel(new Vector2(left, row + 0.008f), "Station", 0.75f);
        AddLabel(new Vector2(fieldLeft, row + 0.008f), UiText.Place(_nodeLabel, _nodeId), 0.75f);

        if (_fixedKey == null)
        {
            row += 0.05f;
            AddLabel(new Vector2(left, row + 0.008f), "Filter", 0.75f);
            _filter = AddTextbox(new Vector2(fieldLeft, row), new Vector2(0.34f, 0.04f), "StockWantFilter", "");

            row += 0.055f;
            _items = new MyGuiControlTable
            {
                OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
                Position = new Vector2(left, row),
                Size = new Vector2(width, 0f),
                Name = "StockWantItems",
                ColumnsCount = ItemColumns,
                VisibleRowsCount = 9,
            };
            _items.SetCustomColumnWidths(new float[ItemColumns] { 0.36f, 0.14f, 0.50f });
            _items.SetColumnName(0, new StringBuilder("Item"));
            _items.SetColumnName(1, new StringBuilder("Type"));
            _items.SetColumnName(2, new StringBuilder("Source"));
            _items.ItemSelected += OnItemSelected;
            Controls.Add(_items);
            // Placed from the table's real height: RefreshInternals overwrites Size.Y.
            row += _items.Size.Y + 0.015f;
        }
        else row += 0.045f;

        _selected = AddLabel(new Vector2(left, row + 0.008f),
            _fixedKey != null ? "Item: " + ItemNames.Describe(_fixedKey) : "Pick an item above.", 0.75f);

        row += 0.05f;
        AddLabel(new Vector2(left, row + 0.008f), "Wanted", 0.75f);
        _quantity = AddTextbox(new Vector2(fieldLeft, row), new Vector2(0.14f, 0.04f), "StockWantQuantity", "100");
        _everyStation = new MyGuiControlCheckbox(
            position: new Vector2(fieldLeft + 0.17f, row),
            originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            toolTip: "Keep this many at every station you own, including ones you found later. "
                     + "A station's own order for the item replaces it at that station.",
            isChecked: _allStations);
        _everyStation.IsCheckedChanged = b => { if (b != null) _allStations = b.IsChecked; };
        Controls.Add(_everyStation);
        AddLabel(new Vector2(fieldLeft + 0.21f, row + 0.008f), "at every station", 0.75f);

        row += 0.05f;
        AddLabel(new Vector2(left, row + 0.008f), "Priority", 0.75f);
        _priority = AddTextbox(new Vector2(fieldLeft, row), new Vector2(0.14f, 0.04f), "StockWantPriority", "0");
        _priority.SetToolTip("At 1 or more the item, and the materials to make it, are kept from ship builds and "
                             + "capability upgrades ranked below it. At 0 builds come first.");
        _paused = new MyGuiControlCheckbox(
            position: new Vector2(fieldLeft + 0.17f, row),
            originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            toolTip: "A paused order neither asks for the item nor holds it back, and keeps its priority.",
            isChecked: false);
        Controls.Add(_paused);
        AddLabel(new Vector2(fieldLeft + 0.21f, row + 0.008f), "paused", 0.75f);

        row += 0.05f;
        _existing = AddLabel(new Vector2(left, row + 0.008f), "", 0.65f);

        var buttonSize = new Vector2(0.16f, 0.04f);
        float buttonTop = -topLeft.Y - 0.10f;
        _set = new MyGuiControlButton(
            position: new Vector2(left, buttonTop),
            visualStyle: MyGuiControlButtonStyleEnum.Rectangular,
            size: buttonSize,
            originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            toolTip: "Keep this many here. 0 removes the order.",
            text: new StringBuilder("Set"),
            textScale: 0.7f,
            onButtonClick: OnSetClicked);
        Controls.Add(_set);

        var cancel = new MyGuiControlButton(
            position: new Vector2(left + 0.18f, buttonTop),
            visualStyle: MyGuiControlButtonStyleEnum.Rectangular,
            size: buttonSize,
            originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            toolTip: null,
            text: new StringBuilder("Cancel"),
            textScale: 0.7f,
            onButtonClick: _ => CloseScreen());
        Controls.Add(cancel);

        _status = AddLabel(new Vector2(left, -topLeft.Y - 0.05f), "", 0.7f);
        _drawnItems = null;
        _drawnFilter = null;
        _filledFor = null;
        _drawnRevision = -1;
    }

    private MyGuiControlLabel AddLabel(Vector2 position, string text, float scale)
    {
        var label = new MyGuiControlLabel(
            position, null, text, null, scale, "Blue",
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP);
        Controls.Add(label);
        return label;
    }

    private MyGuiControlTextbox AddTextbox(Vector2 position, Vector2 size, string name, string defaultText)
    {
        var box = new MyGuiControlTextbox(defaultText: defaultText)
        {
            Position = position,
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Size = size,
            Name = name,
        };
        Controls.Add(box);
        return box;
    }

    // ---- Frame --------------------------------------------------------------------------------

    /// <summary>Rebuilds the item list when a new list arrives or the filter changes, and refills the
    /// fields from the order they would change whenever the item, the scope or the order list moves.</summary>
    public override bool Draw()
    {
        StockOrdersComponent component = StockOrdersComponent.Instance;
        if (component != null)
        {
            component.SetStreaming(true);
            if (_items != null)
            {
                string filter = _filter != null ? (_filter.Text ?? "").Trim() : "";
                bool newItems = !ReferenceEquals(_drawnItems, component.StockItems);
                bool newFilter = !string.Equals(filter, _drawnFilter, StringComparison.Ordinal);
                if (newItems || newFilter)
                {
                    _drawnItems = component.StockItems;
                    _drawnFilter = filter;
                    if (newFilter) RebuildItems(component.StockItems, filter);
                    else TableRows.PreservingScroll(_items, () => RebuildItems(component.StockItems, filter));
                }
            }
            if (_drawnRevision != component.Revision || _filledFor != FillKey(component))
            {
                _drawnRevision = component.Revision;
                FillFromOrder(component);
            }
            if (_set != null)
            {
                _set.Enabled = StockOrdersComponent.Available && component.HasSnapshot && _selectedKey != null;
                Viewer.GateCommand(_set);
            }
            if (_status != null) _status.Text = StatusText.AfterWait(_status.Text, component.HasSnapshot);
            if (_status != null && _items != null && component.HasStockItems && string.IsNullOrEmpty(_status.Text))
                _status.Text = _items.RowsCount + " of " + component.StockItems.Count + " items";
        }
        return base.Draw();
    }

    private string FillKey(StockOrdersComponent component)
    {
        WireStandingOrder? order = _selectedKey == null ? null : component.FindStock(_nodeId, _selectedKey, _allStations);
        return (_selectedKey ?? "") + "|" + (_allStations ? "all" : "here") + "|" + (order.HasValue ? order.Value.Id : "-");
    }

    /// <summary>Fills Priority, Paused and the order line from the order this dialog would change; the
    /// Wanted box only when the item or scope changed, so it never overwrites a number being typed.</summary>
    private void FillFromOrder(StockOrdersComponent component)
    {
        string key = FillKey(component);
        bool moved = !string.Equals(key, _filledFor, StringComparison.Ordinal);
        _filledFor = key;
        WireStandingOrder? order = _selectedKey == null ? null : component.FindStock(_nodeId, _selectedKey, _allStations);
        if (_existing == null) return;
        if (order.HasValue)
        {
            WireStandingOrder o = order.Value;
            if (moved)
            {
                _quantity.Text = o.TargetQuantity.ToString(CultureInfo.InvariantCulture);
                _priority.Text = o.Priority.ToString(CultureInfo.InvariantCulture);
                _paused.IsChecked = o.Paused;
            }
            _priority.Enabled = true;
            _paused.Enabled = true;
            _existing.Text = "Changes " + o.Id + (_allStations ? ", the order for every station." : ", this station's order.")
                             + "  Wanted 0 removes it.";
        }
        else
        {
            if (moved) { _priority.Text = "0"; _paused.IsChecked = false; }
            _priority.Enabled = false;
            _paused.Enabled = false;
            _existing.Text = _selectedKey == null ? ""
                : "Makes a new order" + (_allStations ? " for every station." : " for this station.")
                  + "  Priority can be set once it exists.";
        }
    }

    private void RebuildItems(List<WireStockItem> items, string filter)
    {
        _items.Clear();
        int restore = -1;
        for (int i = 0; i < items.Count; i++)
        {
            WireStockItem item = items[i];
            if (!Matches(item, filter)) continue;
            var row = new MyGuiControlTable.Row(item);
            row.AddCell(new MyGuiControlTable.Cell(item.Name, null, item.Key));
            row.AddCell(new MyGuiControlTable.Cell(item.Category));
            row.AddCell(new MyGuiControlTable.Cell(item.Source, null, item.Source));
            _items.Add(row);
            if (string.Equals(item.Key, _selectedKey, StringComparison.Ordinal)) restore = _items.RowsCount - 1;
        }
        if (restore >= 0) _items.SelectedRowIndex = restore;
        if (_status != null)
            _status.Text = items.Count == 0 ? "Waiting for the server's item list..." : _items.RowsCount + " of " + items.Count + " items";
    }

    /// <summary>Every whitespace-separated word must appear in the name, key or category.</summary>
    private static bool Matches(WireStockItem item, string filter)
    {
        if (string.IsNullOrEmpty(filter)) return true;
        foreach (string word in filter.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (Contains(item.Name, word) || Contains(item.Key, word) || Contains(item.Category, word)) continue;
            return false;
        }
        return true;
    }

    private static bool Contains(string haystack, string needle)
    {
        return haystack != null && haystack.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private void OnItemSelected(MyGuiControlTable table, MyGuiControlTable.EventArgs args)
    {
        MyGuiControlTable.Row row = table.SelectedRow;
        if (row == null || !(row.UserData is WireStockItem))
        {
            _selectedKey = null;
            _selected.Text = "Pick an item above.";
            return;
        }
        var item = (WireStockItem)row.UserData;
        _selectedKey = item.Key;
        _selected.Text = (string.IsNullOrEmpty(item.Name) ? ItemNames.Describe(item.Key) : item.Name) + "  -  " + item.Source;
    }

    // ---- Set ----------------------------------------------------------------------------------

    private void OnSetClicked(MyGuiControlButton button)
    {
        StockOrdersComponent component = StockOrdersComponent.Instance;
        if (component == null) return;
        if (string.IsNullOrEmpty(_selectedKey)) { _status.Text = "Pick an item first."; return; }

        long quantity;
        if (!long.TryParse((_quantity.Text ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out quantity)
            || quantity < 0 || quantity > int.MaxValue)
        {
            _status.Text = "Wanted takes a whole number, 0 or more.";
            return;
        }

        WireStandingOrder? order = component.FindStock(_nodeId, _selectedKey, _allStations);
        if (!order.HasValue)
        {
            if (quantity == 0) { _status.Text = "Nothing to remove: no order keeps this item here."; return; }
            // "all" is the node argument the server reads as every station, the same as the chat verb's.
            component.SendCreateStock(_allStations ? "all" : _nodeId, _selectedKey, quantity);
            CloseScreen();
            return;
        }

        WireStandingOrder o = order.Value;
        if (quantity == 0)
        {
            component.SendCommand(WireStandingOrderCommand.Remove, o.Id, 0);
            CloseScreen();
            return;
        }
        int priority;
        if (!int.TryParse((_priority.Text ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out priority))
        {
            _status.Text = "Priority takes a whole number.";
            return;
        }
        if (quantity != o.TargetQuantity) component.SendCommand(WireStandingOrderCommand.Target, o.Id, (int)quantity);
        if (priority != o.Priority) component.SendCommand(WireStandingOrderCommand.Priority, o.Id, priority);
        if (_paused.IsChecked != o.Paused)
            component.SendCommand(_paused.IsChecked ? WireStandingOrderCommand.Pause : WireStandingOrderCommand.Resume, o.Id, 0);
        CloseScreen();
    }
}
