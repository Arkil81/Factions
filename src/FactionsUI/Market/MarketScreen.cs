using System;
using System.Collections.Generic;
using System.Text;
using Factions.Wire;
using Sandbox;
using Sandbox.Graphics.GUI;
using VRage.Game;
using VRage.Utils;
using VRageMath;

namespace FactionsUI.Market;

/// <summary>
/// Prices across every station the viewer's faction knows, and the trades they imply.
///
/// Two views behind one table rather than a tab control: Prices is every row, Opportunities is the
/// cheapest offer paired against the dearest order per item. The pairing is done here because every
/// row it needs is already on the client — see <see cref="MarketComponent.BuildOpportunities"/> for
/// why that is presentation and not a rule.
///
/// Draws over its opener (<see cref="MyGuiScreenBase.CanHideOthers"/> stays false), and takes its
/// own subscription rather than reading the map's cache, which stops refreshing when the map closes.
///
/// <para>Also opens <see cref="Store.BankSalesScreen"/>: selling goods to the central bank is a trade
/// at a price, and this is the faction-wide window about trading goods.</para>
/// </summary>
internal sealed class MarketScreen : FactionsWindow
{
    private const int Columns = 6;
    private static readonly Vector2 WindowSize = FullSize;

    internal static MarketScreen Instance { get; private set; }

    private MyGuiControlLabel _heading;
    private MyGuiControlLabel _status;
    private MyGuiControlTable _table;
    private ColumnFit _fit;
    private MyGuiControlTextbox _filter;
    private MyGuiControlButton _modeButton;
    private MyGuiControlButton _bankSales;
    private MyGuiControlButton[] _rowButtons;

    private int _drawnRevision = -1;
    private bool _opportunities;
    private string _lastFilter = "";

    private MarketScreen()
        : base(WindowSize)
    {
        RecreateControls(constructor: true);
    }

    internal static void Open()
    {
        try
        {
            if (Instance != null) return;
            MyGuiSandbox.AddScreen(new MarketScreen());
        }
        catch (Exception ex)
        {
            Plugin.Log("market window open failed: " + ex);
        }
    }

    public override string GetFriendlyName()
    {
        return "FactionsUI.MarketScreen";
    }

    public override void LoadContent()
    {
        base.LoadContent();
        Instance = this;
        MarketComponent component = MarketComponent.Instance;
        if (component != null) component.SetStreaming(true);
    }

    public override void OnRemoved()
    {
        // Guarded on still being the current window: SE defers both the removal and the add, so a
        // replaced window can be removed after its successor has already subscribed.
        if (Instance != this) { base.OnRemoved(); return; }

        MarketComponent component = MarketComponent.Instance;
        if (component != null) component.SetStreaming(false);
        Instance = null;
        base.OnRemoved();
    }

    // ---- Chrome -------------------------------------------------------------------------------

    public override void RecreateControls(bool constructor)
    {
        base.RecreateControls(constructor);
        AddCaption("Market");

        Vector2 topLeft = -WindowSize * 0.5f;
        float left = topLeft.X + LeftMargin;
        float top = topLeft.Y + ContentTop;

        _heading = new MyGuiControlLabel(
            new Vector2(left, top), null, "", null, 0.9f, "Blue",
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP);
        Controls.Add(_heading);

        // On the heading row, right-aligned to the table's edge: the row under the table is full, and
        // the table already fills the height down to the status line.
        _bankSales = new MyGuiControlButton(
            position: new Vector2(ContentRight, top - 0.004f),
            visualStyle: MyGuiControlButtonStyleEnum.Rectangular,
            size: new Vector2(0.16f, 0.034f),
            originAlign: MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_TOP,
            toolTip: "Choose which components, weapons, ammo and consumables the central bank may buy "
                     + "from your stations' oversupply. Keep an item to stockpile it; the rest sells as before.",
            text: new StringBuilder("Bank sales..."),
            textScale: 0.7f,
            onButtonClick: _ => Store.BankSalesScreen.Open())
        {
            Enabled = false,
        };
        Controls.Add(_bankSales);

        // VisibleRowsCount decides the real height: MyGuiControlTable.RefreshInternals overwrites
        // Size.Y, so everything below is placed from the table's size AFTER construction, never from
        // the value passed in.
        _table = new MyGuiControlTable
        {
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Position = new Vector2(left, top + 0.04f),
            Size = new Vector2(ContentWidth, 0f),
            Name = "Market",
            ColumnsCount = Columns,
            VisibleRowsCount = 16,
        };
        // A header click sorts on the cell's raw value (KM-13): hundreds of price rows in server
        // order are unreadable a page at a time.
        for (int i = 0; i < Columns; i++) _table.SetColumnComparison(i, CompareCells);
        Controls.Add(_table);
        ApplyColumnNames();
        _fit = FitColumns(_table);

        float tableHeight = _table.Size.Y;
        float rowTop = top + 0.04f + tableHeight + 0.015f;

        _filter = new MyGuiControlTextbox(
            position: new Vector2(left, rowTop),
            defaultText: "",
            maxLength: 40)
        {
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Size = new Vector2(0.3f, 0.04f),
            Name = "MarketFilter",
        };
        _filter.SetToolTip("Show only rows whose item or station name contains this text.");
        Controls.Add(_filter);

        _modeButton = new MyGuiControlButton(
            position: new Vector2(left + 0.33f, rowTop),
            visualStyle: MyGuiControlButtonStyleEnum.Rectangular,
            size: new Vector2(0.2f, 0.04f),
            originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            toolTip: "Switch between every price and the trades they imply.",
            text: new StringBuilder("Show opportunities"),
            textScale: 0.7f,
            onButtonClick: OnModeClicked);
        Controls.Add(_modeButton);

        // The selected row's station, opened, on the map, or in the GPS list (FAC-570, KM-15/17).
        // In opportunities mode a row names two stations; these act on the one to buy at.
        string[] captions = { "Open node", "Show on map", "GPS" };
        string[] tips =
        {
            "Open the selected row's station window.",
            "Close this window and show the selected row's station on the map.",
            "Add a GPS marker for the selected row's station.",
        };
        _rowButtons = new MyGuiControlButton[captions.Length];
        for (int i = 0; i < captions.Length; i++)
        {
            int index = i;
            _rowButtons[i] = new MyGuiControlButton(
                position: new Vector2(left + 0.55f + i * 0.098f, rowTop),
                visualStyle: MyGuiControlButtonStyleEnum.Rectangular,
                size: new Vector2(0.095f, 0.04f),
                originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
                toolTip: tips[i],
                text: new StringBuilder(captions[i]),
                textScale: 0.65f,
                onButtonClick: _ => OnRowButton(index));
            Controls.Add(_rowButtons[i]);
        }

        _status = NewStatusLabel(left);
        Controls.Add(_status);

        _drawnRevision = -1;
    }

    private void ApplyColumnNames()
    {
        if (_opportunities)
        {
            _table.SetColumnName(0, new StringBuilder("Item"));
            _table.SetColumnName(1, new StringBuilder("Buy at"));
            _table.SetColumnName(2, new StringBuilder("Price (cr)"));
            _table.SetColumnName(3, new StringBuilder("Sell at"));
            _table.SetColumnName(4, new StringBuilder("Profit/unit (cr)"));
            _table.SetColumnName(5, new StringBuilder("Trip from you"));
        }
        else
        {
            _table.SetColumnName(0, new StringBuilder("Item"));
            _table.SetColumnName(1, new StringBuilder("Station"));
            _table.SetColumnName(2, new StringBuilder("Side"));
            _table.SetColumnName(3, new StringBuilder("Price (cr)"));
            _table.SetColumnName(4, new StringBuilder("Quantity"));
            _table.SetColumnName(5, new StringBuilder("As of"));
        }
    }

    private void OnModeClicked(MyGuiControlButton _)
    {
        _opportunities = !_opportunities;
        _modeButton.Text = _opportunities ? "Show all prices" : "Show opportunities";
        ApplyColumnNames();
        // The columns change meaning, so the widths the other mode's text needed no longer apply.
        _fit?.Reset();
        _drawnRevision = -1;
    }

    // ---- Rendering ----------------------------------------------------------------------------

    public override bool Update(bool hasFocus)
    {
        bool result = base.Update(hasFocus);

        if (_bankSales != null) _bankSales.Enabled = Store.BankSalesComponent.Available;

        MarketComponent component = MarketComponent.Instance;
        if (component == null) return result;

        // Keep asking while the window is up: a window opened before the uplink was granted starts
        // streaming as soon as it is.
        component.SetStreaming(true);

        string filter = _filter != null ? _filter.Text ?? "" : "";
        if (component.Revision == _drawnRevision && filter == _lastFilter) return result;
        bool sameFilter = filter == _lastFilter;
        _drawnRevision = component.Revision;
        _lastFilter = filter;
        // A new snapshot keeps the player's place in the list; a new filter is a new list and
        // starts at its top.
        // The order the player last clicked survives a rebuild; until a header is clicked the
        // server's order (Prices) or the margin ranking (Opportunities) stands.
        Action rebuild = () => { Rebuild(component, filter); _table.Sort(switchSort: false); };
        if (sameFilter) TableRows.PreservingScroll(_table, rebuild);
        else rebuild();
        return result;
    }

    private void Rebuild(MarketComponent component, string filter)
    {
        _table.Clear();

        if (!MarketComponent.Available)
        {
            _heading.Text = "This server does not offer market data.";
            _status.Text = "";
            return;
        }
        if (!component.HasSnapshot)
        {
            _heading.Text = "Waiting for the server...";
            _status.Text = "";
            return;
        }

        int shown = _opportunities
            ? FillOpportunities(component, filter)
            : FillPrices(component, filter);

        int frozen = 0;
        for (int i = 0; i < component.Stations.Count; i++) if (!component.Stations[i].Live) frozen++;

        _heading.Text = component.Stations.Count == 0
            ? "No station you know is trading."
            : component.Stations.Count + " station(s), " + component.Rows.Count + " price(s)";

        _status.Text = shown + " row(s) shown"
            + (frozen > 0 ? "  -  " + frozen + " station(s) out of contact, showing their last known prices"
                            + (_opportunities ? "; * marks a trade using a last known price" : "") : "")
            + "  -  updated " + Ago(DateTime.UtcNow - component.LastSnapshotUtc);
    }

    private int FillPrices(MarketComponent component, string filter)
    {
        int shown = 0;
        for (int i = 0; i < component.Rows.Count; i++)
        {
            WireMarketRow r = component.Rows[i];
            string item = component.Items[r.ItemIndex];
            string label = ItemNames.Describe(item);
            WireMarketStation st = component.Stations[r.StationIndex];
            if (!Matches(filter, label, item, st.DisplayName, st.OwnerTag)) continue;

            var row = new MyGuiControlTable.Row(st);
            row.AddCell(ItemCell(label, item, stale: false));
            row.AddCell(Cell(StationLabel(st)));
            // Named from the station's side and saying so: a bare "Buy" for an Offer read as the
            // station buying, the opposite of what it meant (KM-6).
            row.AddCell(Cell(r.Side == 0 ? "Station sells" : "Station buys"));
            row.AddCell(Cell(UiText.Number(r.UnitPrice), (double)r.UnitPrice));
            // Unknown sorts below every known quantity.
            row.AddCell(Cell(r.Quantity < 0 ? "unknown" : UiText.Number(r.Quantity), (double)r.Quantity));
            long ageSeconds = st.Live ? 0 : (long)Math.Max(0, (DateTime.UtcNow - new DateTime(st.AsOfUtcTicks, DateTimeKind.Utc)).TotalSeconds);
            row.AddCell(Cell(st.Live ? "live" : UiText.Ago(ageSeconds), (double)ageSeconds));
            _table.Add(row);
            shown++;
        }
        return shown;
    }

    private int FillOpportunities(MarketComponent component, string filter)
    {
        VRageMath.Vector3D me = Map.MapComponent.LocalPlayerPosition();
        List<MarketComponent.Opportunity> ops = component.BuildOpportunities(me.X / 1000.0, me.Y / 1000.0, me.Z / 1000.0);
        int shown = 0;
        for (int i = 0; i < ops.Count; i++)
        {
            MarketComponent.Opportunity o = ops[i];
            string label = ItemNames.Describe(o.Item);
            WireMarketStation a = component.Stations[o.BuyStation];
            WireMarketStation b = component.Stations[o.SellStation];
            if (!Matches(filter, label, o.Item, a.DisplayName, b.DisplayName)) continue;

            var row = new MyGuiControlTable.Row(a);
            row.AddCell(ItemCell(label, o.Item, o.Stale));
            row.AddCell(Cell(StationLabel(a)));
            row.AddCell(Cell(UiText.Number(o.BuyPrice), (double)o.BuyPrice));
            row.AddCell(Cell(StationLabel(b) + "  at " + UiText.Credits(o.SellPrice)));
            row.AddCell(Cell(UiText.Number(o.MarginPerUnit)
                             + (o.Units >= 0 ? "  x " + UiText.Number(o.Units) + " units" : ""), (double)o.MarginPerUnit));
            // The whole trip, from where the player is; the tooltip splits it into its two legs.
            string trip = UiText.Distance(o.TripKm * 1000.0);
            row.AddCell(new MyGuiControlTable.Cell(trip, o.TripKm,
                trip + ": " + UiText.Distance(o.ToBuyKm * 1000.0) + " from you to " + StationLabel(a)
                + ", then " + UiText.Distance(o.DistanceKm * 1000.0) + " to " + StationLabel(b)));
            _table.Add(row);
            shown++;
        }
        return shown;
    }

    /// <summary>Open node, Show on map, GPS, for the selected row's station.</summary>
    private void OnRowButton(int index)
    {
        MyGuiControlTable.Row row = _table != null ? _table.SelectedRow : null;
        if (row == null || !(row.UserData is WireMarketStation))
        {
            _status.Text = "Select a row first.";
            return;
        }
        var st = (WireMarketStation)row.UserData;
        var position = new VRageMath.Vector3D(st.XKm * 1000.0, st.YKm * 1000.0, st.ZKm * 1000.0);
        string name = string.IsNullOrEmpty(st.DisplayName) ? st.NodeId : st.DisplayName;
        switch (index)
        {
            case 0:
                if (!Nodes.NodeDetailComponent.Available)
                {
                    _status.Text = "This server does not offer the station window.";
                    return;
                }
                Nodes.NodeDetailScreen.Open(st.NodeId);
                return;
            case 1:
                Map.MapLinks.ShowNode(st.NodeId, position, name, this);
                return;
            default:
                _status.Text = name + ": " + Map.MapLinks.GpsButtonText(Map.MapLinks.AddGps(name,
                    "Factions node " + st.NodeId, position));
                return;
        }
    }

    /// <summary>Text plus the same text as its tooltip: a station name or an item can be wider than
    /// its column, and the table clips rather than wraps.</summary>
    private static MyGuiControlTable.Cell Cell(string text)
    {
        return new MyGuiControlTable.Cell(text, text, text);
    }

    /// <summary>A number's cell: the formatted text shown, the raw value sorted on.</summary>
    private static MyGuiControlTable.Cell Cell(string text, double sortKey)
    {
        return new MyGuiControlTable.Cell(text, sortKey, text);
    }

    /// <summary>Numbers by value, text by text: each cell's user data is its sort key.</summary>
    private static int CompareCells(MyGuiControlTable.Cell a, MyGuiControlTable.Cell b)
    {
        object x = a != null ? a.UserData : null;
        object y = b != null ? b.UserData : null;
        if (x is double && y is double) return ((double)x).CompareTo((double)y);
        return string.Compare(x as string ?? "", y as string ?? "", StringComparison.OrdinalIgnoreCase);
    }

    private static bool Matches(string filter, params string[] fields)
    {
        if (string.IsNullOrWhiteSpace(filter)) return true;
        for (int i = 0; i < fields.Length; i++)
            if (!string.IsNullOrEmpty(fields[i])
                && fields[i].IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0) return true;
        return false;
    }

    /// <summary>The item column: its name on screen, its inventory key in the tooltip. The key is
    /// what the server and every other window call it, and the column fits one of the two.</summary>
    private static MyGuiControlTable.Cell ItemCell(string label, string invKey, bool stale)
    {
        string tip = label;
        if (stale) tip += "  -  one side of this trade is a last known price, not a live one";
        return new MyGuiControlTable.Cell(stale ? label + " *" : label, label, tip);
    }

    private static string StationLabel(WireMarketStation st)
    {
        string name = UiText.Place(st.DisplayName, st.NodeId);
        return string.IsNullOrEmpty(st.OwnerTag) ? name : name + " (" + st.OwnerTag + ")";
    }

    private static string Ago(TimeSpan span)
    {
        return UiText.Ago((long)Math.Max(0, span.TotalSeconds));
    }
}
