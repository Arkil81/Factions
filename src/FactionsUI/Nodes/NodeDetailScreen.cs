using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Factions.Wire;
using FactionsUI.Demand;
using FactionsUI.Fleet;
using FactionsUI.Map;
using Sandbox;
using Sandbox.Graphics.GUI;
using VRage.Game;
using VRage.Utils;
using VRageMath;

namespace FactionsUI.Nodes;

/// <summary>
/// The per-node window. Opened by node id, from the Assets tab's table and from the map's selection
/// panel, and owned by neither of them.
///
/// It draws over whatever opened it rather than replacing it — <see cref="MyGuiScreenBase.CanHideOthers"/>
/// stays false, so the terminal or the map is still there behind it when it closes. Its data comes
/// from <see cref="NodeDetailComponent"/>, which has its own server subscription: both openers'
/// caches stop refreshing the moment their own screen is no longer in front, so reading either one
/// from here would show whatever happened to be true when the player last looked at it.
///
/// <para><b>Laid out as tables, in the Services terminal's style</b> (<c>Ships.RepairPanel</c>),
/// behind four tabs: Overview (key/value rows beside the installed capabilities and the ground under
/// the node), Stock, Ships and History, each table at the window's full width; every action in one bar along the bottom. Tabs because
/// the stock table, sharing the width with a left column, cut its item names and its numbers. The shipyard's queue is
/// not here — it is <see cref="StationBuildsScreen"/>'s, behind <c>Shipyard</c>, which already
/// carried every build, its components and every queue action, so a summary table here only
/// duplicated it at the cost of half the window.</para>
///
/// <para><b>Stock is the one place a station's inventory is read and changed.</b> Each row is an
/// item held here, or one the faction's Stock orders keep here: what is held, what the orders want,
/// how far short the station is, what is kept back and why, and what is for sale. Under the table,
/// the selected row's open demand; Want more... sets how many to keep; and Take and Put move goods
/// between the station and the player's ship or suit, within
/// <see cref="NodeStockComponent.TransferRangeKm"/>. This replaced a separate Orders window and a
/// separate Transfer window, which showed the same stock three times.</para>
///
/// <para><b>Stock says what is for sale.</b> A station holding plenty of hydrogen that its refuel
/// then refuses read as a bug: the stock list said "12,000 kL" and nothing said the station meant to
/// keep all of it. Each row now carries the store's own offer — the one refuel and rearm draw on —
/// and the reason the rest is kept.</para>
///
/// <para><b>History is what the station actually refined and built</b>, the dashboard node panel's
/// production history for this one node: each recipe's consumption and output over the server's
/// retention window, as real coalesced spans rather than the theoretical rate a slot assignment
/// implies. It answers "is this refinery running, and on what" from inside the game.</para>
///
/// <para><b>Demand is what the station is asking for</b>: the owner's <c>Item:</c> and <c>Ship:</c>
/// demands pinned to this node, most urgent first, each beside what the station holds and how fast
/// it uses the item; and under them, the demands that ended here recently, and whether they were
/// met or simply lapsed. Faction-wide demands are not shown here.</para>
/// </summary>
internal sealed class NodeDetailScreen : FactionsWindow
{
    // The last of each is an empty spacer (EdgeGap): the column before it is right-aligned with
    // no margin, and SE glyphs draw a few pixels past their advance, so without it the scrollbar,
    // drawn after the rows, covers the last letter of the header and the last digit of every amount.
    private const int StockColumns = 8;
    private const int StockRowsVisible = 10;
    /// <summary>The Stock tab's filter row above the table: the box's height plus a gap.</summary>
    private const float StockFilterRow = 0.036f;
    private static readonly Vector2 StripButtonSize = new Vector2(0.1f, 0.034f);
    private const int ShipColumns = 4;
    private const int HistoryColumns = 6;
    private const int DemandColumns = 7;
    private const int EndedColumns = 6;
    // The demand tab stacks two tables in the height the others give one: open demand on top,
    // what ended under it, each with its own header row.
    private const int DemandRowsVisible = 7;
    private const int EndedRowsVisible = 5;
    /// <summary>The spacer column's width, screen-normalised.</summary>
    private const float EdgeGap = 0.017f;
    private const int OverviewRows = 9;
    /// <summary>Lines the installed list is given above the Ground panel. It is one wrapped,
    /// comma-joined paragraph, so three lines hold every capability there is.</summary>
    private const int InstalledRows = 3;
    /// <summary>Ores the Ground panel lists; the note counts any past this.</summary>
    private const int OreRows = 8;

    // Horizontal edges from the window's width; the tab body runs from under the tabs down to the
    // action bar, which keeps its distance from the window's bottom edge.
    private static readonly float Left = -FullSize.X * 0.5f + LeftMargin;
    private static readonly float Right = FullSize.X * 0.5f - LeftMargin;
    private static readonly float Top = -FullSize.Y * 0.5f + ContentTop;
    private static readonly float TabTop = Top + 0.052f;
    private static readonly float BodyTop = Top + 0.098f;
    /// <summary>The Overview and Installed panels split the width either side of the centre.</summary>
    private const float InstalledLeft = 0.03f;
    private static readonly float OverviewWidth = -InstalledLeft - Left;
    private const int TableRowsVisible = 14;
    private const float OverviewValueOffset = 0.105f;
    private const float OverviewRowStep = 0.027f;
    private const float SectionRuleOffset = 0.03f;
    private const float SectionBodyOffset = 0.035f;
    private static readonly float ActionBarTop = FullSize.Y * 0.5f - 0.15f;
    /// <summary>Right edges of the Ground panel's three number columns.</summary>
    private const float OreShareRight = InstalledLeft + 0.22f;
    private const float OrePriceRight = InstalledLeft + 0.31f;
    private static readonly float OreWorthRight = Right - 0.005f;

    private static readonly Vector2 WindowSize = FullSize;
    private static readonly Vector2 ButtonSize = new Vector2(0.2f, 0.038f);
    private static readonly Vector2 TabSize = new Vector2(0.15f, 0.034f);
    private static readonly Vector2 NamingButtonSize = new Vector2(0.13f, 0.032f);

    private enum Tab { Overview, Stock, Demand, Ships, History }

    /// <summary>The tab the player last picked, kept across windows for the session: a player who
    /// reads stock reads it at every station they open.</summary>
    private static Tab _lastTab = Tab.Stock;

    /// <summary>The Services terminal's palette: white labels, a dimmed white for keys, a slate rule
    /// under each section, and its warning red for a row with nothing on offer.</summary>
    private static readonly Vector4 KeyColor = new Vector4(1f, 1f, 1f, 0.6f);
    private static readonly Vector4 RuleColor = Palette.Rule.ToVector4();
    private static readonly Color Warn = Palette.Attention;
    private static readonly Color Muted = Palette.Muted;
    /// <summary>The dashboard's produced/consumed pair, so the two views of one history read alike.</summary>
    private static readonly Color Produced = Palette.Good;
    private static readonly Color Consumed = Palette.UsedUp;

    internal static NodeDetailScreen Instance { get; private set; }

    private readonly string _nodeId;

    private MyGuiControlLabel _heading;
    private MyGuiControlLabel _subtitle;
    private readonly MyGuiControlLabel[] _keys = new MyGuiControlLabel[OverviewRows];
    private readonly MyGuiControlLabel[] _values = new MyGuiControlLabel[OverviewRows];
    private MyGuiControlMultilineText _installed;
    private readonly MyGuiControlLabel[] _oreNames = new MyGuiControlLabel[OreRows];
    private readonly MyGuiControlLabel[] _oreShares = new MyGuiControlLabel[OreRows];
    private readonly MyGuiControlLabel[] _orePrices = new MyGuiControlLabel[OreRows];
    private readonly MyGuiControlLabel[] _oreWorths = new MyGuiControlLabel[OreRows];
    private MyGuiControlLabel _groundNote;
    private MyGuiControlTable _ships;
    private MyGuiControlTable _stock;
    private MyGuiControlLabel _stockNote;
    /// <summary>The selected row's open demand at this station.</summary>
    private MyGuiControlLabel _drill;
    /// <summary>Where Take puts goods and Put takes them from, or why neither is offered.</summary>
    private MyGuiControlLabel _transferTarget;
    private MyGuiControlButton _wantMore;
    private MyGuiControlTextbox _amount;
    private MyGuiControlTextbox _stockFilter;
    /// <summary>What the Stock filter holds; kept by the window, so a rebuilt control and every
    /// snapshot refresh keep it.</summary>
    private string _stockFilterText = "";
    /// <summary>The filter the stock table was last drawn with. A new filter is a new list and starts
    /// at the top; a new snapshot under the same filter keeps the player's place.</summary>
    private string _drawnStockFilter;
    private MyGuiControlButton _take;
    private MyGuiControlButton _takeAll;
    private MyGuiControlButton _put;
    private MyGuiControlButton _putAll;
    /// <summary>Inventory key of the selected stock row, so a rebuild or a re-sort keeps it.</summary>
    private string _selectedStockKey;
    /// <summary>True while this window owns <see cref="NodeStockComponent"/>'s single question: the
    /// Stock tab of an owned node is up and the player is within range.</summary>
    private bool _transferLive;
    private int _drawnTransferRevision = -1;
    /// <summary>The containers Take and Put act on, resolved with the stock rows they were counted
    /// against; null while transfers are not offered.</summary>
    private TransferTarget _resolved;
    private Dictionary<string, long> _held = new Dictionary<string, long>(StringComparer.Ordinal);
    /// <summary>What the transfer in flight is doing, shown while it is busy.</summary>
    private string _pending;
    private MyGuiControlTable _history;
    private MyGuiControlLabel _historyNote;
    private MyGuiControlTable _demand;
    private MyGuiControlLabel _endedCaption;
    private MyGuiControlTable _ended;
    private MyGuiControlLabel _demandNote;
    private MyGuiControlLabel _status;
    private readonly StatusWriter _statusWriter = new StatusWriter();
    /// <summary>Why the window has nothing to show, or null. Kept so the per-frame status refresh
    /// can say it after a reply has expired instead of falling back to the idle line.</summary>
    private string _blocked;
    /// <summary>The idle line's first half, from the last snapshot drawn.</summary>
    private string _idleSummary = "";

    private MyGuiControlButton _overviewTab;
    private MyGuiControlButton _stockTab;
    private MyGuiControlButton _shipsTab;
    private MyGuiControlButton _historyTab;
    private MyGuiControlButton _demandTab;
    private readonly List<MyGuiControlBase> _overviewControls = new List<MyGuiControlBase>();
    private readonly List<MyGuiControlBase> _stockControls = new List<MyGuiControlBase>();
    private readonly List<MyGuiControlBase> _shipsControls = new List<MyGuiControlBase>();
    private readonly List<MyGuiControlBase> _historyControls = new List<MyGuiControlBase>();
    private readonly List<MyGuiControlBase> _demandControls = new List<MyGuiControlBase>();

    private MyGuiControlButton _shipyard;
    private MyGuiControlButton _mineHere;
    private MyGuiControlButton _develop;
    private MyGuiControlButton _refit;
    private MyGuiControlButton _trade;
    /// <summary>On the heading row, beside the name it changes: the action bar's eight slots are
    /// full, and a name is the heading's subject.</summary>
    private MyGuiControlButton _naming;
    private MyGuiControlButton _hold;
    private MyGuiControlButton _recruit;
    private MyGuiControlButton _abandon;

    private int _drawnRevision = -1;
    private int _drawnViewer = -1;
    private string _drawnShips;
    private string _drawnStock;
    private string _drawnHistory;
    private string _drawnDemand;
    private string _drawnEnded;

    private NodeDetailScreen(string nodeId)
        : base(WindowSize)
    {
        _nodeId = nodeId;
        RecreateControls(constructor: true);
    }

    /// <summary>
    /// Opens the window on <paramref name="nodeId"/>, or retargets the one already open. Both
    /// openers call this and neither has to know whether the other left a window up.
    /// </summary>
    internal static void Open(string nodeId)
    {
        if (string.IsNullOrEmpty(nodeId)) return;
        try
        {
            NodeDetailScreen existing = Instance;
            if (existing != null)
            {
                if (string.Equals(existing._nodeId, nodeId, StringComparison.Ordinal)) return;
                // A window on a different node is closed rather than reused: the id it was built
                // with names it.
                existing.CloseScreen();
            }
            MyGuiSandbox.AddScreen(new NodeDetailScreen(nodeId));
        }
        catch (Exception ex)
        {
            Plugin.Log("node detail window open failed: " + ex);
        }
    }

    public override string GetFriendlyName()
    {
        return "FactionsUI.NodeDetailScreen";
    }

    public override void LoadContent()
    {
        base.LoadContent();
        Instance = this;
        NodeDetailComponent component = NodeDetailComponent.Instance;
        if (component != null) component.Watch(_nodeId);
    }

    public override void OnRemoved()
    {
        // The one hook every close path goes through, so the server's watch is always released.
        //
        // Guarded on still being the current window: SE defers both the removal and the add, so a
        // window replaced by one on another node can be removed AFTER its successor has loaded and
        // taken the subscription. An unguarded unwatch here would cancel the new window's watch and
        // leave it waiting on a server that was told to stop.
        if (Instance != this) { base.OnRemoved(); return; }

        NodeDetailComponent component = NodeDetailComponent.Instance;
        if (component != null) component.Watch(null);
        Instance = null;
        base.OnRemoved();
    }

    // ---- Chrome -------------------------------------------------------------------------------

    public override void RecreateControls(bool constructor)
    {
        base.RecreateControls(constructor);
        AddCaption("Node");

        _heading = new MyGuiControlLabel(
            new Vector2(Left, Top), null, "", null, 0.9f, "White",
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP);
        Controls.Add(_heading);
        _subtitle = new MyGuiControlLabel(
            new Vector2(Right - NamingButtonSize.X - 0.01f, Top + 0.006f), null, "", null, 0.7f, "Blue",
            MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_TOP);
        Controls.Add(_subtitle);
        _naming = new MyGuiControlButton(
            position: new Vector2(Right - NamingButtonSize.X, Top - 0.002f),
            visualStyle: MyGuiControlButtonStyleEnum.Rectangular,
            size: NamingButtonSize,
            originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            toolTip: NamingTip,
            text: new StringBuilder("Naming..."),
            textScale: 0.65f,
            onButtonClick: b => StationNamingScreen.Open(_nodeId))
        {
            Enabled = false,
        };
        Controls.Add(_naming);

        var rules = new MyGuiControlSeparatorList();
        rules.AddHorizontal(new Vector2(Left, Top + 0.04f), Right - Left, 0f, RuleColor);
        rules.AddHorizontal(new Vector2(Left, ActionBarTop - 0.012f), Right - Left, 0f, RuleColor);

        _overviewControls.Clear();
        _stockControls.Clear();
        _shipsControls.Clear();
        _historyControls.Clear();
        _demandControls.Clear();
        _overviewTab = AddTabButton(0, "Overview", "Owner, hold, safe zone, what is installed here and what the ground holds.", Tab.Overview);
        _stockTab = AddTabButton(1, "Stock", "What this station holds, what its store sells, and why the rest is kept.", Tab.Stock);
        _demandTab = AddTabButton(2, "Demand",
            "What this station is asking for now, and what it asked for recently.", Tab.Demand);
        _shipsTab = AddTabButton(3, "Ships", "Ships waiting at this station.", Tab.Ships);
        _historyTab = AddTabButton(4, "History",
            "What this station actually refined and built recently, and what it used up doing it.", Tab.History);

        // ---- Overview: key/value rows beside the installed capabilities ----
        var overviewRules = new MyGuiControlSeparatorList();
        float y = BodyTop;
        AddSection(overviewRules, _overviewControls, "OVERVIEW", Left, y, OverviewWidth);
        AddSection(overviewRules, _overviewControls, "INSTALLED", InstalledLeft, y, Right - InstalledLeft);
        y += SectionBodyOffset;
        for (int i = 0; i < OverviewRows; i++)
        {
            _keys[i] = Add(_overviewControls, new MyGuiControlLabel(
                new Vector2(Left, y), null, "", KeyColor, 0.7f, "White",
                MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP));
            _values[i] = Add(_overviewControls, new MyGuiControlLabel(
                new Vector2(Left + OverviewValueOffset, y), null, "", null, 0.7f, "Blue",
                MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
                isAutoEllipsisEnabled: true, maxWidth: OverviewWidth - OverviewValueOffset));
            y += OverviewRowStep;
        }

        _installed = Add(_overviewControls, new MyGuiControlMultilineText(
            position: new Vector2(InstalledLeft - 0.004f, BodyTop + SectionBodyOffset - 0.004f),
            size: new Vector2(Right - InstalledLeft + 0.004f, InstalledRows * OverviewRowStep),
            backgroundColor: null,
            font: "Blue",
            textScale: 0.7f,
            textAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            contents: null,
            drawScrollbarV: false,
            drawScrollbarH: false,
            textBoxAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP)
        {
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Name = "NodeDetailInstalled",
        });

        // ---- Ground: the deposit ore by ore, under the installed list ----
        float groundTop = BodyTop + SectionBodyOffset + InstalledRows * OverviewRowStep + 0.012f;
        AddSection(overviewRules, _overviewControls, "GROUND", InstalledLeft, groundTop, Right - InstalledLeft);
        float oreY = groundTop + SectionBodyOffset;
        AddOreHeader("Ore", InstalledLeft, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP, oreY, null);
        AddOreHeader("Share", OreShareRight, MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_TOP, oreY,
            "This ore's part of the deposit. A thick seam of anything is what raises Ore density.");
        AddOreHeader("Price", OrePriceRight, MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_TOP, oreY,
            "What this ore sells for, in multiples of the world's ordinary ore.");
        AddOreHeader("Worth", OreWorthRight, MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_TOP, oreY,
            "How much of this ground's Worth comes from this ore: its share times its price. A thin seam "
            + "of a dear ore can carry most of it.");
        for (int i = 0; i < OreRows; i++)
        {
            oreY += OverviewRowStep;
            _oreNames[i] = AddOreCell(InstalledLeft, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP, oreY);
            _oreShares[i] = AddOreCell(OreShareRight, MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_TOP, oreY);
            _orePrices[i] = AddOreCell(OrePriceRight, MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_TOP, oreY);
            _oreWorths[i] = AddOreCell(OreWorthRight, MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_TOP, oreY);
        }
        _groundNote = Add(_overviewControls, new MyGuiControlLabel(
            new Vector2(InstalledLeft, oreY + OverviewRowStep + 0.004f), null, "", Muted.ToVector4(), 0.62f, "White",
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            isAutoEllipsisEnabled: true, maxWidth: Right - InstalledLeft));
        Add(_overviewControls, overviewRules);

        // ---- Ships: full width ----
        // VisibleRowsCount, not Size.Y, decides how tall a table ends up: RefreshInternals
        // overwrites Size.Y with RowHeight * (VisibleRowsCount + 1) plus its texture minimum.
        _ships = Add(_shipsControls, new MyGuiControlTable
        {
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Position = new Vector2(Left, BodyTop),
            Size = new Vector2(Right - Left, 0f),
            Name = "NodeDetailShips",
            ColumnsCount = ShipColumns,
            VisibleRowsCount = TableRowsVisible,
        });
        _ships.SetColumnName(0, new StringBuilder("Design"));
        _ships.SetColumnName(1, new StringBuilder("Ready"));
        _ships.SetColumnName(2, new StringBuilder("For sale"));
        RightAlign(_ships, 1);
        RightAlign(_ships, 2);
        FitColumns(_ships).Pin(ShipColumns - 1, EdgeGap);

        // ---- Stock: full width, under its filter ----
        Add(_stockControls, new MyGuiControlLabel(
            new Vector2(Left, BodyTop + 0.007f), null, "Filter", KeyColor, 0.7f, "White",
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP));
        _stockFilter = Add(_stockControls, new MyGuiControlTextbox(defaultText: _stockFilterText, maxLength: StockFilter.MaxLength)
        {
            Position = new Vector2(Left + 0.06f, BodyTop),
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Size = new Vector2(0.25f, StockFilterRow - 0.004f),
            Name = "NodeDetailStockFilter",
        });
        _stockFilter.SetToolTip("Show only items whose name contains this text. \"ingot\" or \"ore\" narrows the list to a kind.");
        _stockFilter.TextChanged += OnStockFilterChanged;

        _stock = Add(_stockControls, new MyGuiControlTable
        {
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Position = new Vector2(Left, BodyTop + StockFilterRow),
            Size = new Vector2(Right - Left, 0f),
            Name = "NodeDetailStock",
            ColumnsCount = StockColumns,
            VisibleRowsCount = StockRowsVisible,
        });
        _stock.SetColumnName(StockItem, new StringBuilder("Item"));
        _stock.SetColumnName(StockHave, new StringBuilder("Node has"));
        _stock.SetColumnName(StockWanted, new StringBuilder("Wanted"));
        _stock.SetColumnName(StockShort, new StringBuilder("Short"));
        _stock.SetColumnName(StockKept, new StringBuilder("Kept"));
        _stock.SetColumnName(StockForSale, new StringBuilder("For sale"));
        _stock.SetColumnName(StockToHand, new StringBuilder("You have"));
        for (int c = StockHave; c <= StockToHand; c++) if (c != StockKept) RightAlign(_stock, c);
        for (int c = 0; c < StockColumns - 1; c++) _stock.SetColumnComparison(c, CompareCells);
        _stock.ItemSelected += OnStockSelected;
        FitColumns(_stock).Pin(StockColumns - 1, EdgeGap);

        // Everything under the table is placed off its real height: RefreshInternals has set it.
        float stockBottom = _stock.Position.Y + _stock.Size.Y;
        _stockNote = Add(_stockControls, new MyGuiControlLabel(
            new Vector2(Left, stockBottom + 0.006f), null,
            "", Muted.ToVector4(), 0.62f, "White", MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            isAutoEllipsisEnabled: true, maxWidth: Right - Left));
        _drill = Add(_stockControls, new MyGuiControlLabel(
            new Vector2(Left, stockBottom + 0.030f), null,
            "", null, 0.65f, "Blue", MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            isAutoEllipsisEnabled: true, maxWidth: Right - Left));

        float strip = stockBottom + 0.058f;
        float x = Left;
        _wantMore = Add(_stockControls, StripButton(x, strip, new Vector2(0.15f, StripButtonSize.Y), "Want more...",
            WantTip, OnWantMoreClicked));
        x += 0.15f + 0.03f;
        Add(_stockControls, new MyGuiControlLabel(
            new Vector2(x, strip + 0.008f), null, "Amount", KeyColor, 0.7f, "White",
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP));
        x += 0.075f;
        _amount = Add(_stockControls, new MyGuiControlTextbox(defaultText: "")
        {
            Position = new Vector2(x, strip),
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Size = new Vector2(0.1f, StripButtonSize.Y),
            Name = "NodeDetailTransferAmount",
        });
        x += 0.1f + 0.012f;
        _take = Add(_stockControls, StripButton(x, strip, StripButtonSize, "Take", TakeTip, b => SendTransfer(false, false)));
        x += StripButtonSize.X + 0.008f;
        _takeAll = Add(_stockControls, StripButton(x, strip, StripButtonSize, "Take all", TakeAllTip, b => SendTransfer(false, true)));
        x += StripButtonSize.X + 0.012f;
        _put = Add(_stockControls, StripButton(x, strip, StripButtonSize, "Put", PutTip, b => SendTransfer(true, false)));
        x += StripButtonSize.X + 0.008f;
        _putAll = Add(_stockControls, StripButton(x, strip, StripButtonSize, "Put all", PutAllTip, b => SendTransfer(true, true)));

        _transferTarget = Add(_stockControls, new MyGuiControlLabel(
            new Vector2(Left, strip + StripButtonSize.Y + 0.008f), null,
            "", Muted.ToVector4(), 0.62f, "White", MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            isAutoEllipsisEnabled: true, maxWidth: Right - Left));

        // ---- History: full width, the dashboard's production history columns ----
        _history = Add(_historyControls, new MyGuiControlTable
        {
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Position = new Vector2(Left, BodyTop),
            Size = new Vector2(Right - Left, 0f),
            Name = "NodeDetailHistory",
            ColumnsCount = HistoryColumns,
            VisibleRowsCount = TableRowsVisible,
        });
        _history.SetColumnName(1, new StringBuilder("Item"));
        _history.SetColumnName(2, new StringBuilder("Recipe"));
        _history.SetColumnName(3, new StringBuilder("Quantity"));
        _history.SetColumnName(4, new StringBuilder("Last seen"));
        RightAlign(_history, 3);
        RightAlign(_history, 4);
        FitColumns(_history).Pin(HistoryColumns - 1, EdgeGap);

        _historyNote = Add(_historyControls, new MyGuiControlLabel(
            new Vector2(Left, _history.Position.Y + _history.Size.Y + 0.006f), null,
            "", Muted.ToVector4(), 0.62f, "White", MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP));

        // ---- Demand: open demand, then what ended, both full width ----
        _demand = Add(_demandControls, new MyGuiControlTable
        {
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Position = new Vector2(Left, BodyTop),
            Size = new Vector2(Right - Left, 0f),
            Name = "NodeDetailDemand",
            ColumnsCount = DemandColumns,
            VisibleRowsCount = DemandRowsVisible,
        });
        _demand.SetColumnName(0, new StringBuilder("Wanted here"));
        _demand.SetColumnName(1, new StringBuilder("Quantity"));
        _demand.SetColumnName(2, new StringBuilder("Have"));
        _demand.SetColumnName(3, new StringBuilder("Used /h"));
        _demand.SetColumnName(4, new StringBuilder("For"));
        _demand.SetColumnName(5, new StringBuilder("Open for"));
        RightAlign(_demand, 1);
        RightAlign(_demand, 2);
        RightAlign(_demand, 3);
        RightAlign(_demand, 5);
        FitColumns(_demand).Pin(DemandColumns - 1, EdgeGap);

        // Placed from the first table's real size: RefreshInternals has already set it.
        _endedCaption = Add(_demandControls, new MyGuiControlLabel(
            new Vector2(Left, _demand.Position.Y + _demand.Size.Y + 0.006f), null,
            "", Muted.ToVector4(), 0.62f, "White", MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP));

        _ended = Add(_demandControls, new MyGuiControlTable
        {
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Position = new Vector2(Left, _endedCaption.Position.Y + 0.028f),
            Size = new Vector2(Right - Left, 0f),
            Name = "NodeDetailEndedDemand",
            ColumnsCount = EndedColumns,
            VisibleRowsCount = EndedRowsVisible,
        });
        _ended.SetColumnName(0, new StringBuilder("Wanted then"));
        _ended.SetColumnName(1, new StringBuilder("Peak"));
        _ended.SetColumnName(2, new StringBuilder("For"));
        _ended.SetColumnName(3, new StringBuilder("Was open"));
        _ended.SetColumnName(4, new StringBuilder("Ended"));
        RightAlign(_ended, 1);
        RightAlign(_ended, 3);
        RightAlign(_ended, 4);
        FitColumns(_ended).Pin(EndedColumns - 1, EdgeGap);

        _demandNote = Add(_demandControls, new MyGuiControlLabel(
            new Vector2(Left, _ended.Position.Y + _ended.Size.Y + 0.006f), null,
            "", Muted.ToVector4(), 0.62f, "White", MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP));

        // ---- bottom: every action, one bar ----
        float gap = (Right - Left - ButtonSize.X * 4f) / 3f;
        float row2 = ActionBarTop + ButtonSize.Y + 0.008f;
        // The shipyard window carries the whole queue: every build and repair, the component bill
        // behind each, and pause, cancel, priority and new build. Owned rather than "has a build
        // queued": the pause switch and the reason a yard is empty are both worth reaching when
        // nothing is queued.
        _shipyard = AddActionButton(Slot(0, gap), ActionBarTop, "Shipyard...", ShipyardTip,
            b => StationBuildsScreen.Open(_nodeId));
        // Mining is a Mine roster worked from a home station, so the station is where it is set up.
        _mineHere = AddActionButton(Slot(1, gap), ActionBarTop, "Mine here...", MineHereTip,
            b => RosterEditScreen.OpenMineHere(_nodeId));
        // On a claim that has no station yet the same button offers the step before it -- founding
        // one -- rather than sitting greyed out beside the only thing the player can actually do.
        _develop = AddActionButton(Slot(2, gap), ActionBarTop, "Develop...", DevelopTip, OnDevelopClicked);
        _refit = AddActionButton(Slot(3, gap), ActionBarTop, "Refit...", RefitTip,
            b => StationRefitScreen.Open(_nodeId));
        // Faction-wide despite sitting on a node: this is where the player is standing when they
        // notice a station is short of something.
        _trade = AddActionButton(Slot(0, gap), row2, "Trade...", TradeTip,
            b => StationTradeScreen.Open(_nodeId));
        _hold = AddActionButton(Slot(1, gap), row2, "Hold...", HoldTip,
            b => StationHoldScreen.Open(_nodeId));
        _recruit = AddActionButton(Slot(2, gap), row2, "Recruit...", RecruitTip,
            b => StationRecruitScreen.Open(_nodeId));
        // Last in the bar and on its own: the one action here that changes who holds the node --
        // giving your own away, or, on a node an NPC faction holds, buying it.
        _abandon = AddActionButton(Slot(3, gap), row2, "Abandon...", AbandonTip, OnAbandonClicked);

        Controls.Add(rules);

        _status = new MyGuiControlLabel(
            new Vector2(Left, WindowSize.Y * 0.5f - 0.05f), null, "", null, 0.7f, "Blue",
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP);
        Controls.Add(_status);

        ShowTab(_lastTab, false);
        _drawnRevision = -1;
    }

    private const string ShipyardTip =
        "This station's shipyard: every build and repair on its queue, what each is short of, and "
        + "the controls to pause it, queue a ship, cancel or reorder.";

    private const string DevelopTip =
        "Install a capability at this station, and decide whether Factions works toward it on its own.";

    private const string FoundTip =
        "Plant a real station on this claim, paying its cost from the faction treasury. "
        + "Capabilities, a store and contracts all need one.";

    private const string RefitTip =
        "Rebuild this station as another design: a vanilla one, or a station you scanned. The "
        + "components are a bill this station collects, like a ship build.";

    private const string TradeTip =
        "Let Factions buy what your stations are short of and sell what they have spare, set what "
        + "that may spend, what your nodes charge on top of value, and whether your miners use other "
        + "factions' deposits.";

    private const string WantTip =
        "How many of an item this station keeps: it asks for the shortfall and holds the stock back "
        + "from hauls and sales. Pick any item, including an ore or a metal the station holds none of; "
        + "the selected row's item starts picked.";

    private const string TakeTip =
        "Move the amount of the selected item from this station into your ship or suit. The server "
        + "moves what fits and says how much that was.";

    private const string TakeAllTip =
        "Move everything of the selected item this station will release into your ship or suit. "
        + "Stock a build or an install has claimed stays.";

    private const string PutTip =
        "Move the amount of the selected item from your ship or suit into this station. No money "
        + "changes hands: it is already your faction's.";

    private const string PutAllTip =
        "Move everything of the selected item your ship or suit holds into this station.";

    private const string HoldTip =
        "Keep this node's hold up while you are away, and set what upkeep may spend.";

    private const string NamingTip =
        "Rename this station, and set where your faction's station names and looks come from and "
        + "what happens to a station's name when you take it.";

    private const string RecruitTip =
        "Recruit workers into this station's Habitat. Workers are recruited on Tellus. They do "
        + "not yet change what the station produces.";

    private const string AbandonTip =
        "Give this node up. It goes to UNKN as a derelict anyone may claim; its ships fly to your "
        + "nearest node, and its stock, capabilities and queued builds stay on it. You are asked first.";

    private const string AbandonUnsupportedReason = "This server does not offer giving up a node yet.";

    private const string BuyTip =
        "Buy this node from the NPC faction that holds it, paid from your faction account. It arrives "
        + "at full hold with its station, stock and capabilities. You see the itemised price first.";

    private const string BuyNotOfferedReason =
        "Not for sale. Only a node an NPC faction holds can be bought; unclaimed ground is claimed instead.";

    private const string MineHereTip =
        "Mine from this station: edit its Mine roster, or make one. Its drills mine what your "
        + "faction is short of.";

    private static float Slot(int column, float gap)
    {
        return Left + column * (ButtonSize.X + gap);
    }

    /// <summary>Adds <paramref name="control"/> to the screen and to the tab it belongs to.</summary>
    private T Add<T>(List<MyGuiControlBase> group, T control) where T : MyGuiControlBase
    {
        Controls.Add(control);
        group.Add(control);
        return control;
    }

    /// <summary>A tab is a button: the shown one is disabled, which is also what marks it.</summary>
    private MyGuiControlButton AddTabButton(int slot, string text, string tooltip, Tab tab)
    {
        var button = new MyGuiControlButton(
            position: new Vector2(Left + slot * (TabSize.X + 0.008f), TabTop),
            visualStyle: MyGuiControlButtonStyleEnum.Rectangular,
            size: TabSize,
            originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            toolTip: tooltip,
            text: new StringBuilder(text),
            textScale: 0.7f,
            onButtonClick: b => { _lastTab = tab; ShowTab(tab, true); });
        Controls.Add(button);
        return button;
    }

    /// <summary>Shows one tab's controls and hides the rest. Stock, Demand, Ships and History are only offered
    /// on the player's own stations — the server sends none of them for anyone else's — so a window with
    /// nothing to put in them stays on Overview without forgetting the player's choice.
    ///
    /// <para>On someone else's node those four tab buttons are hidden, not greyed: a greyed button
    /// is how the current tab is marked, so greying the unavailable ones as well left a foreign
    /// node's window with five identical grey tabs and no way to tell which was showing.</para></summary>
    private void ShowTab(Tab tab, bool owned)
    {
        if (!owned) tab = Tab.Overview;
        SetVisible(_overviewControls, tab == Tab.Overview);
        SetVisible(_stockControls, tab == Tab.Stock);
        SetVisible(_shipsControls, tab == Tab.Ships);
        SetVisible(_historyControls, tab == Tab.History);
        SetVisible(_demandControls, tab == Tab.Demand);
        foreach (MyGuiControlButton ownerTab in new[] { _stockTab, _shipsTab, _historyTab, _demandTab })
            if (ownerTab != null) ownerTab.Visible = owned;
        if (_overviewTab != null) _overviewTab.Enabled = tab != Tab.Overview;
        if (_stockTab != null) _stockTab.Enabled = owned && tab != Tab.Stock;
        if (_shipsTab != null) _shipsTab.Enabled = owned && tab != Tab.Ships;
        if (_historyTab != null) _historyTab.Enabled = owned && tab != Tab.History;
        if (_demandTab != null) _demandTab.Enabled = owned && tab != Tab.Demand;
    }

    private static void SetVisible(List<MyGuiControlBase> group, bool visible)
    {
        foreach (MyGuiControlBase control in group) control.Visible = visible;
    }

    /// <summary>A Ground column header: the overview's key colour, with what the column means as
    /// its tooltip.</summary>
    private void AddOreHeader(string text, float x, MyGuiDrawAlignEnum align, float y, string tooltip)
    {
        var label = Add(_overviewControls, new MyGuiControlLabel(
            new Vector2(x, y), null, text, KeyColor, 0.7f, "White", align));
        if (tooltip != null) label.SetToolTip(tooltip);
    }

    private MyGuiControlLabel AddOreCell(float x, MyGuiDrawAlignEnum align, float y)
    {
        return Add(_overviewControls, new MyGuiControlLabel(
            new Vector2(x, y), null, "", null, 0.7f, "Blue", align));
    }

    /// <summary>A section caption with the rule under it, the repair panel's table header.</summary>
    private MyGuiControlLabel AddSection(MyGuiControlSeparatorList rules, List<MyGuiControlBase> group,
                                         string caption, float x, float y, float width)
    {
        var label = Add(group, new MyGuiControlLabel(
            new Vector2(x, y), null, caption, null, 0.75f, "White",
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP));
        rules.AddHorizontal(new Vector2(x, y + SectionRuleOffset), width, 0f, RuleColor);
        return label;
    }

    /// <summary>Right-aligns a column, header and rows, with no column margin. SE applies the margin
    /// with opposite signs to the two: a right-aligned row is inset from the cell's right edge by
    /// <c>Margin.Left</c>, the header is pushed past it by the same amount, so at the default 0.01
    /// every header sat 0.02 right of its numbers. At zero both end on the cell edge.</summary>
    private static void RightAlign(MyGuiControlTable table, int column)
    {
        table.SetColumnAlign(column, MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_CENTER);
        table.SetHeaderColumnAlign(column, MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_CENTER);
        table.SetHeaderColumnMargin(column, new Thickness(0f));
    }

    private MyGuiControlButton AddActionButton(
        float x, float y, string text, string tooltip, Action<MyGuiControlButton> onClick)
    {
        var button = new MyGuiControlButton(
            position: new Vector2(x, y),
            visualStyle: MyGuiControlButtonStyleEnum.Rectangular,
            size: ButtonSize,
            originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            toolTip: tooltip,
            text: new StringBuilder(text),
            textScale: 0.7f,
            onButtonClick: onClick)
        {
            Enabled = false,
        };
        Controls.Add(button);
        return button;
    }

    // ---- Frame --------------------------------------------------------------------------------

    public override bool Draw()
    {
        NodeDetailComponent component = NodeDetailComponent.Instance;
        if (component != null)
        {
            // Retried every frame rather than only on open, matching the map: a window opened
            // before the uplink was granted would otherwise stay blank until it was reopened.
            component.Watch(_nodeId);
            // The viewer's standing as well: a promotion or a faction change re-gates the buttons.
            if (_drawnRevision != component.Revision || _drawnViewer != Viewer.Revision) Rebuild(component);
            UpdateTransfer(component);
            // Every frame, not only on a new snapshot: a reply has to leave the line when it expires,
            // and the age has to count.
            WriteStatus(component);
        }
        return base.Draw();
    }

    private void Rebuild(NodeDetailComponent component)
    {
        _drawnRevision = component.Revision;
        _drawnViewer = Viewer.Revision;
        _blocked = null;

        if (!NodeDetailComponent.Available)
        {
            WriteUnavailable("Not linked to a Factions server.");
            return;
        }
        if (!component.HasSnapshot)
        {
            WriteUnavailable("Waiting for the server...");
            return;
        }

        WireNodeDetail detail = component.Detail;
        if (!detail.Exists)
        {
            WriteUnavailable(NodeDetailComponent.NotOnMapText);
            return;
        }

        string siegeFlag = SiegeFlag(detail);
        _heading.Text = siegeFlag.Length == 0 ? HeadingFor(detail) : HeadingFor(detail) + "  -  " + siegeFlag;
        // Below Class the server sends no ore, zone or station at all; the zeros it sends in their
        // place are not "unsurveyed" or "deep space".
        _subtitle.Text = detail.Tier < (byte)WireIntelTier.Class
            ? "Not classified yet - get closer to read what is here"
            : Describe(detail) + " - " + ZoneLabel(detail.Zone);
        WriteOverview(detail);
        WriteInstalled(detail);
        WriteGround(detail);
        WriteShips(detail);
        WriteStock(detail);
        WriteHistory(detail);
        WriteDemand(detail);
        WriteTabLabels(detail);
        ShowTab(_lastTab, detail.Owned);
        RefreshButtons(detail);
        _idleSummary = IdleSummary(detail);
    }

    /// <summary>Every state where there is nothing to show: no link, no snapshot yet, or a node the
    /// server no longer has. One path, so no half-populated table can survive any of them.</summary>
    private void WriteUnavailable(string message)
    {
        if (_heading != null) _heading.Text = PlaceNames.Of(_nodeId);
        if (_subtitle != null) _subtitle.Text = "";
        for (int i = 0; i < OverviewRows; i++) SetRow(i, "", "", null);
        if (_installed != null) _installed.Clear();
        ClearOreRows(0);
        if (_groundNote != null) _groundNote.Text = "";
        if (_ships != null) _ships.Clear();
        if (_stock != null) _stock.Clear();
        if (_history != null) _history.Clear();
        if (_demand != null) _demand.Clear();
        if (_ended != null) _ended.Clear();
        _drawnShips = null;
        _drawnStock = null;
        _drawnHistory = null;
        _drawnDemand = null;
        _drawnEnded = null;
        if (_stockNote != null) _stockNote.Text = "";
        if (_drill != null) _drill.Text = "";
        if (_transferTarget != null) _transferTarget.Text = "";
        if (_endedCaption != null) _endedCaption.Text = "";
        if (_demandNote != null) _demandNote.Text = "";
        if (_historyNote != null) _historyNote.Text = "";
        if (_stockTab != null) _stockTab.Text = "Stock";
        if (_shipsTab != null) _shipsTab.Text = "Ships";
        if (_historyTab != null) _historyTab.Text = "History";
        if (_demandTab != null) _demandTab.Text = "Demand";
        if (_overviewTab != null) _overviewTab.Text = "Overview";
        if (_historyNote != null) _historyNote.SetToolTip((string)null);
        ShowTab(_lastTab, false);
        foreach (MyGuiControlButton button in Buttons())
            if (button != null) button.Enabled = false;
        _blocked = message;
    }

    private MyGuiControlButton[] Buttons()
    {
        return new[] { _shipyard, _mineHere, _develop, _refit, _trade, _hold, _recruit, _abandon, _naming,
                       _wantMore, _take, _takeAll, _put, _putAll };
    }

    private static string HeadingFor(WireNodeDetail detail)
    {
        // The server sends no name below Identity and nothing about the site below Class, so the
        // heading says what is known rather than reading an absent station as a bare claim.
        // The node id is not a name; it lives in the Overview tooltip, not in the heading.
        if (detail.Tier < (byte)WireIntelTier.Class) return "Unidentified contact";
        if (detail.Tier < (byte)WireIntelTier.Identity)
            return detail.HasStation ? "Unidentified station" : "Unidentified node";
        string name = UiText.Place(detail.DisplayName, detail.Id);
        return detail.HasStation ? name : name + "  (claimed, no station yet)";
    }

    /// <summary>The subtitle phrase. The owner's window reads the named list; a foreign station's
    /// reads the bitmask the server sends above the ownership seam, the same one its map marker is
    /// drawn from, so the window cannot say less than the marker (STN-9).</summary>
    private static string Describe(WireNodeDetail detail)
    {
        return detail.Owned
            ? NodeLabels.Describe(detail.DominantOre, detail.Surveyed, CapabilityNames(detail), detail.HasStation)
            : NodeLabels.Describe(detail.DominantOre, detail.Surveyed, detail.CapabilityMask, detail.HasStation);
    }

    /// <summary>Capability names for the shared label helper, from the owner's named list.</summary>
    private static string[] CapabilityNames(WireNodeDetail detail)
    {
        WireAssetCapability[] caps = detail.Capabilities;
        if (caps == null || caps.Length == 0) return null;
        var names = new string[caps.Length];
        for (int i = 0; i < caps.Length; i++) names[i] = caps[i].Cap;
        return names;
    }

    // ---- Overview -----------------------------------------------------------------------------

    private void SetRow(int row, string key, string value, string tooltip)
    {
        if (_keys[row] == null) return;
        _keys[row].Text = key;
        _values[row].Text = value;
        _values[row].SetToolTip(tooltip);
    }

    private void WriteOverview(WireNodeDetail detail)
    {
        bool identified = detail.Tier >= (byte)WireIntelTier.Identity;
        // Above the owner (STN-1): the first thing a player flying up to a foreign station wants to
        // know is whether it will trade with them.
        SetRow(0, "Store", DescribeStore(detail, identified), StoreTip);
        SetRow(1, "Owner", !identified ? "not identified"
                           : string.IsNullOrEmpty(detail.OwnerTag) ? "unclaimed"
                           : detail.OwnerTag + " (" + RelationLabel(detail.Relation) + ")", UiText.PlaceTip(detail.Id));
        SetRow(2, "Hold", identified ? Percent(detail.HoldStrength) : "unknown", Assets.AssetsPage.HoldTip);
        string zoneTip;
        SetRow(3, "Safe zone", DescribeZone(detail, out zoneTip), zoneTip);

        if (!detail.Owned)
        {
            // A scan's reading, with its age: what a raid on this node would be sized against as of
            // then. Read only at close range (Armament), so most foreign nodes say so.
            SetRow(4, "Defence", NodeLabels.Defence(detail.Defence, detail.DefenceAgeSeconds) ?? "not scanned",
                   "Read by a close scan and remembered. A raid meets what is there now.");
            for (int i = 5; i < OverviewRows; i++) SetRow(i, "", "", null);
            return;
        }

        SetRow(4, "Survey", DescribeSurvey(detail),
               "How much of the ground has been surveyed. Worth, Ore density and the ore mix firm up as it rises.");
        bool surveying = HasOre(detail) && detail.SurveyConfidence < 1.0;
        SetRow(5, "Worth", Percent(detail.ResourceValue) + Heading(detail.ResourceValue, detail.ResourceValueTarget, surveying),
               "What this ground is worth to mine: ore density times ore price, against the world's best "
               + "ground at 100%. NPC factions claim and raid valuable ground first.");
        SetRow(6, "Ore density", Percent(detail.Richness) + Heading(detail.Richness, detail.RichnessTarget, surveying),
               "How much ore is under this ground, whatever its price, against the world's richest ground "
               + "at 100%. Mining here scales with it.");
        if (!detail.HasStation)
            SetRow(7, "Founding", UiText.Credits(detail.FoundCost) + " (have " + UiText.Credits(detail.FoundHave) + ")",
                   "What founding a station on this claim costs, against the faction treasury.");
        else
            SetRow(7, "Shipyard", ShipyardSummary(detail), null);
        if (detail.WorkerBeds > 0)
            SetRow(8, "Workers", detail.Workers + " of " + detail.WorkerBeds + " beds, " + DescribeWorkerSupply(detail),
                   "People living in this station's Habitat. They eat from its stock, and breathe from it unless "
                   + "the planet's air is breathable here; the ones it cannot keep leave. Workers do not yet "
                   + "change what the station produces.");
        else
            SetRow(8, "", "", null);
    }

    private const string StoreTip =
        "Whether this station's owner trades with players, and how much it lists. Prices are in the "
        + "Market window; the counts need a sensor on the station, and an enemy shows none.";

    /// <summary>The Store row: the server's disclosure, worded by the same helper as the map's.</summary>
    private static string DescribeStore(WireNodeDetail detail, bool identified)
    {
        if (!detail.HasStation) return "no station";
        if (!identified) return "not identified";
        return NodeLabels.StoreSummary(detail.Store, detail.Relation,
                                       detail.StoreOffers, detail.StoreOrders, detail.StoreHulls) ?? "unknown";
    }

    private static bool HasOre(WireNodeDetail detail)
    {
        return detail.Ores != null && detail.Ores.Length > 0;
    }

    private static string DescribeSurvey(WireNodeDetail detail)
    {
        if (!detail.Surveyed) return "not sampled yet";
        if (!HasOre(detail)) return "done, no ore here";
        if (detail.SurveyConfidence >= 1.0) return "complete";
        return Percent(detail.SurveyConfidence);
    }

    /// <summary>Where a reading is going while the survey runs: ", rising to 63%". Empty once the
    /// survey is done or the two already agree, so a settled number reads as settled.</summary>
    private static string Heading(double now, double target, bool surveying)
    {
        if (!surveying || Math.Abs(target - now) < 0.005) return "";
        return (target > now ? ", rising to " : ", falling to ") + Percent(target);
    }

    // ---- Ground -------------------------------------------------------------------------------

    /// <summary>The deposit ore by ore. Owner-only, like the two readings it explains: what a survey
    /// found belongs to the faction that ran it.</summary>
    private void WriteGround(WireNodeDetail detail)
    {
        if (_groundNote == null) return;
        if (!detail.Owned)
        {
            ClearOreRows(0);
            _groundNote.Text = "Only the owner knows what its survey found.";
            return;
        }

        WireNodeOre[] ores = detail.Ores ?? new WireNodeOre[0];
        bool priced = false;
        foreach (WireNodeOre ore in ores) if (ore.PriceRatio > 0) { priced = true; break; }

        int shown = Math.Min(ores.Length, OreRows);
        bool unresolved = false;
        for (int i = 0; i < shown; i++)
        {
            _oreNames[i].Text = UiText.Spaced(ores[i].SubTypeId);
            _oreShares[i].Text = (ores[i].Resolved ? "" : "~") + Percent(ores[i].Share);
            _orePrices[i].Text = priced && ores[i].PriceRatio > 0
                ? ores[i].PriceRatio.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + "x"
                : "-";
            _oreWorths[i].Text = priced ? Percent(ores[i].WorthShare) : "-";
            if (!ores[i].Resolved) unresolved = true;
        }
        ClearOreRows(shown);

        string more = ores.Length > shown ? "+" + (ores.Length - shown) + " more. " : "";
        if (!detail.Surveyed)
            _groundNote.Text = "Nobody has sampled this ground yet.";
        else if (ores.Length == 0)
            _groundNote.Text = "The survey found no ore here.";
        else if (unresolved)
            _groundNote.Text = more + "~ not yet certain: so far the survey can resolve shares above "
                               + FinePercent(detail.ResolvedShareFloor) + ".";
        else if (detail.SurveyConfidence < 1.0)
            _groundNote.Text = more + "Every share is firm; Worth and Ore density are still settling.";
        else
            _groundNote.Text = more + "Survey complete.";
    }

    private void ClearOreRows(int from)
    {
        for (int i = from; i < OreRows; i++)
        {
            if (_oreNames[i] == null) continue;
            _oreNames[i].Text = "";
            _oreShares[i].Text = "";
            _orePrices[i].Text = "";
            _oreWorths[i].Text = "";
        }
    }

    /// <summary>A percentage that keeps a decimal below 10%, where the survey's noise floor lives
    /// for most of its run.</summary>
    private static string FinePercent(double fraction)
    {
        double pct = fraction * 100.0;
        return pct.ToString(pct < 10 ? "0.0" : "0", System.Globalization.CultureInfo.InvariantCulture) + "%";
    }

    /// <summary>How long the node's food and oxygen keep its workers, for the overview row and the
    /// recruit window: whichever runs out names itself, and air the workers breathe off the planet
    /// is never the shortage. FAC-493.</summary>
    internal static string DescribeWorkerSupply(WireNodeDetail detail)
    {
        if (detail.Workers <= 0) return "nobody to feed";
        bool needFood = detail.WorkerFoodHours >= 0, needAir = detail.WorkerAirHours >= 0;
        bool noFood = needFood && detail.WorkerFoodHours <= 0, noAir = needAir && detail.WorkerAirHours <= 0;
        if (noFood && noAir) return "no food or air";
        if (noFood) return "no food";
        if (noAir) return "no air";
        if (!needFood && !needAir) return "nothing owed";
        double hours = !needAir ? detail.WorkerFoodHours
            : !needFood ? detail.WorkerAirHours
            : Math.Min(detail.WorkerFoodHours, detail.WorkerAirHours);
        string what = !needAir ? "food" : !needFood ? "air"
            : detail.WorkerFoodHours <= detail.WorkerAirHours ? "food" : "air";
        return what + " for " + DescribeHours(hours);
    }

    private static string DescribeHours(double hours)
    {
        if (hours >= 48) return (int)(hours / 24) + " days";
        if (hours >= 1) return hours.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) + " h";
        return (int)Math.Max(1, hours * 60) + " min";
    }

    /// <summary>
    /// What this station's protection is doing, short enough for the overview's value column, with
    /// the full sentence as its tooltip.
    ///
    /// <para>Shown for any viewer, not only the owner: the bubble is visible from outside it, so
    /// this states what someone standing there can already see, and it is what a defender reading
    /// their own window mid-raid most needs.</para>
    /// </summary>
    private static string DescribeZone(WireNodeDetail detail, out string tooltip)
    {
        tooltip = null;
        DateTime until = detail.ZoneUntilUtcTicks > 0
            ? new DateTime(detail.ZoneUntilUtcTicks, DateTimeKind.Utc)
            : DateTime.MinValue;
        TimeSpan remaining = until - DateTime.UtcNow;

        switch ((WireZoneState)detail.ZoneState)
        {
            case WireZoneState.Besieged:
                // The dwell is only half the breach condition -- the shield must also be empty at
                // that moment -- so this is the earliest it can drop, not a promise that it will.
                if (remaining.TotalSeconds > 0)
                    tooltip = "The shield can break in " + Duration(remaining) + " at the earliest.";
                return "UNDER SIEGE, shield " + Percent(detail.ZoneIntegrity);
            case WireZoneState.Breached:
                return "BREACHED, raid " + Percent(detail.ZoneRaidProgress);
            case WireZoneState.Raided:
                return "BREACHED, raided";
            case WireZoneState.Down:
                return remaining.TotalSeconds > 0 ? "DOWN, back in " + Duration(remaining) : "DOWN";
            default:
                // Below Class, HasStation is unsent rather than false.
                if (detail.Tier < (byte)WireIntelTier.Class) return "unknown";
                return detail.HasStation ? "intact" : "none";
        }
    }

    private static string ShipyardSummary(WireNodeDetail detail)
    {
        if (!HasShipyard(detail)) return "none";
        int queued = (detail.Builds == null ? 0 : detail.Builds.Length)
                     + (detail.Repairs == null ? 0 : detail.Repairs.Length);
        if (detail.ShipyardPaused) return "paused, " + queued + " queued";
        return queued == 0 ? "idle" : queued + " queued";
    }

    /// <summary>Whether this node carries a Shipyard, read off the named capability list. Level 0
    /// does not count: an entry at zero is a capability the node does not have.</summary>
    internal static bool HasShipyard(WireNodeDetail detail)
    {
        WireAssetCapability[] caps = detail.Capabilities;
        if (caps == null) return false;
        for (int i = 0; i < caps.Length; i++)
        {
            if (caps[i].Level >= 1
                && string.Equals(caps[i].Cap, "Shipyard", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private void WriteInstalled(WireNodeDetail detail)
    {
        _installed.Clear();
        if (!detail.Owned)
        {
            // What the map marker already shows, said in full (STN-9): names only, never levels,
            // which stay the owner's.
            if (detail.Tier < (byte)WireIntelTier.Identity)
                _installed.AppendText("Not identified - get closer to read what is installed.");
            else
                _installed.AppendText(NodeLabels.CapabilityList(detail.CapabilityMask)
                                      ?? (detail.HasStation ? "Nothing installed that can be seen." : "No station."));
            return;
        }
        WireAssetCapability[] caps = detail.Capabilities ?? new WireAssetCapability[0];
        string installing = Factions.Wire.InstallText.Line(detail.InstallCap, detail.InstallLevel,
            detail.InstallUntilUtcTicks, DateTime.UtcNow.Ticks);
        if (caps.Length == 0)
        {
            _installed.AppendText(installing.Length > 0 ? "Installing " + installing + "."
                                  : detail.HasStation ? "Nothing installed." : "Found a station to install anything.");
            return;
        }
        var text = new StringBuilder();
        for (int i = 0; i < caps.Length; i++)
        {
            if (i > 0) text.Append(", ");
            text.Append(UiText.Capability(caps[i].Cap));
            if (caps[i].Level > 1) text.Append(" level ").Append(caps[i].Level);
        }
        if (installing.Length > 0) text.Append(". Installing ").Append(installing).Append('.');
        _installed.AppendText(text.ToString());
    }

    /// <summary>Every snapshot bumps the revision, so the rows are rebuilt only when what they show
    /// changed, and then without moving the scroll (<see cref="TableRows"/>).</summary>
    private void WriteShips(WireNodeDetail detail)
    {
        WireNodeShip[] ships = detail.Ships ?? new WireNodeShip[0];
        var signature = new StringBuilder();
        for (int i = 0; i < ships.Length; i++)
            signature.Append(ships[i].PrefabId).Append('\u001f').Append(ships[i].Ready).Append('\u001f')
                     .Append(ships[i].ListedForSale).Append('\u001e');
        if (!TableRows.Changed(ref _drawnShips, signature.ToString())) return;

        TableRows.PreservingScroll(_ships, () =>
        {
            _ships.Clear();
            for (int i = 0; i < ships.Length; i++)
            {
                var row = new MyGuiControlTable.Row(ships[i]);
                row.AddCell(new MyGuiControlTable.Cell(UiText.Design(null, ships[i].PrefabId), null,
                    "Design id " + ships[i].PrefabId));
                row.AddCell(new MyGuiControlTable.Cell(ships[i].Ready.ToString()));
                row.AddCell(new MyGuiControlTable.Cell(ships[i].ListedForSale > 0 ? ships[i].ListedForSale.ToString() : ""));
                row.AddCell(new MyGuiControlTable.Cell(""));
                _ships.Add(row);
            }
        });
    }

    /// <summary>Row counts on the tabs, so a player on Overview can see whether the others hold
    /// anything without opening them.</summary>
    private void WriteTabLabels(WireNodeDetail detail)
    {
        int stock = detail.Owned && detail.Stock != null ? detail.Stock.Length : 0;
        int ships = detail.Owned && detail.Ships != null ? detail.Ships.Length : 0;
        int history = detail.Owned && detail.Production != null ? detail.Production.Length : 0;
        int demand = detail.Owned && detail.Demand != null ? detail.Demand.Length : 0;
        _stockTab.Text = detail.Owned ? "Stock (" + stock + ")" : "Stock";
        _shipsTab.Text = detail.Owned ? "Ships (" + ships + ")" : "Ships";
        _historyTab.Text = detail.Owned ? "History (" + history + ")" : "History";
        _demandTab.Text = detail.Owned ? "Demand (" + demand + ")" : "Demand";
        if (_overviewTab != null) _overviewTab.Text = SiegeFlag(detail).Length == 0 ? "Overview" : "Overview (!)";
    }

    // ---- Demand -------------------------------------------------------------------------------

    /// <summary>Both tables rebuilt only when a shown value changed, keeping each one's scroll. The
    /// ages are part of the signatures, as on History, so the rows keep ageing between changes.</summary>
    private void WriteDemand(WireNodeDetail detail)
    {
        if (!detail.Owned)
        {
            _demand.Clear();
            _ended.Clear();
            _drawnDemand = null;
            _drawnEnded = null;
            _endedCaption.Text = "";
            _demandNote.Text = "Demand is only shown for your own faction's stations.";
            return;
        }

        WireNodeDemand[] open = detail.Demand ?? new WireNodeDemand[0];
        WireNodeEndedDemand[] ended = detail.EndedDemand ?? new WireNodeEndedDemand[0];
        string window = WindowLabel(detail.DemandWindowSeconds);
        _endedCaption.Text = ended.Length == 0
            ? "Nothing asked for here ended in the " + window + "."
            : "Ended in the " + window + ", most recent first:";
        _demandNote.Text = open.Length == 0
            ? "Nothing is wanted here now."
            : "Most urgent first. Used /h is what this station has consumed of it per hour, smoothed.";

        var openAges = new string[open.Length];
        var signature = new StringBuilder();
        for (int i = 0; i < open.Length; i++)
        {
            openAges[i] = Since(open[i].FirstPostedUtcTicks);
            signature.Append(open[i].Kind).Append('\u001f').Append(open[i].DestNodeId).Append('\u001f')
                     .Append(open[i].Quantity).Append('\u001f').Append(open[i].Have).Append('\u001f')
                     .Append(DemandText.Rate(open[i])).Append('\u001f').Append(open[i].Class).Append('\u001f')
                     .Append(open[i].DestinedForSale ? 'S' : '-').Append('\u001f').Append(openAges[i]).Append('\u001e');
        }
        if (TableRows.Changed(ref _drawnDemand, signature.ToString()))
            TableRows.PreservingScroll(_demand, () => AddDemandRows(open, openAges));

        var endedAges = new string[ended.Length];
        signature.Clear();
        for (int i = 0; i < ended.Length; i++)
        {
            endedAges[i] = Ago(ended[i].EndedUtcTicks);
            signature.Append(ended[i].Kind).Append('\u001f').Append(ended[i].DestNodeId).Append('\u001f')
                     .Append(ended[i].PeakQuantity).Append('\u001f').Append(ended[i].Class).Append('\u001f')
                     .Append(ended[i].Consumed ? 'M' : 'L').Append('\u001f').Append(ended[i].FirstPostedUtcTicks)
                     .Append('\u001f').Append(endedAges[i]).Append('\u001e');
        }
        if (TableRows.Changed(ref _drawnEnded, signature.ToString()))
            TableRows.PreservingScroll(_ended, () => AddEndedRows(ended, endedAges));
    }

    private void AddDemandRows(WireNodeDemand[] open, string[] ages)
    {
        _demand.Clear();
        for (int i = 0; i < open.Length; i++)
        {
            WireNodeDemand d = open[i];
            string key = DemandText.ItemKey(d.Kind);
            var why = (WireDemandClass)d.Class;
            var row = new MyGuiControlTable.Row(d);
            row.AddCell(new MyGuiControlTable.Cell(DemandText.Label(d.Kind, d.DestNodeId), null,
                DemandText.Tooltip(d.Kind, d.DestinedForSale)));
            row.AddCell(new MyGuiControlTable.Cell(d.Quantity > 0 && key != null ? Amount(key, d.Quantity) : "-", null,
                d.Quantity > 0 && key != null ? "Wanted: " + Exact(key, d.Quantity) : null));
            row.AddCell(new MyGuiControlTable.Cell(d.HasHave ? Amount(key, d.Have) : "", null, null,
                d.HasHave && d.Quantity > 0 && d.Have < d.Quantity ? Warn : (Color?)null));
            row.AddCell(new MyGuiControlTable.Cell(DemandText.Rate(d)));
            row.AddCell(new MyGuiControlTable.Cell(DemandText.ClassLabel(why, d.Kind), null, DemandText.ClassTooltip(why, d.Kind)));
            row.AddCell(new MyGuiControlTable.Cell(ages[i], null,
                d.FirstPostedUtcTicks > 0 ? "First asked for " + ages[i] + " ago." : null));
            row.AddCell(new MyGuiControlTable.Cell(""));
            _demand.Add(row);
        }
    }

    private void AddEndedRows(WireNodeEndedDemand[] ended, string[] ages)
    {
        _ended.Clear();
        for (int i = 0; i < ended.Length; i++)
        {
            WireNodeEndedDemand e = ended[i];
            string key = DemandText.ItemKey(e.Kind);
            var why = (WireDemandClass)e.Class;
            string open = e.FirstPostedUtcTicks > 0 && e.EndedUtcTicks > e.FirstPostedUtcTicks
                ? Duration(new TimeSpan(e.EndedUtcTicks - e.FirstPostedUtcTicks)) : "";
            var row = new MyGuiControlTable.Row(e);
            row.AddCell(new MyGuiControlTable.Cell(DemandText.Label(e.Kind, e.DestNodeId), null,
                DemandText.Tooltip(e.Kind, e.DestinedForSale)));
            row.AddCell(new MyGuiControlTable.Cell(e.PeakQuantity > 0 && key != null ? Amount(key, e.PeakQuantity) : "-", null,
                e.PeakQuantity > 0 && key != null ? "Largest amount asked for: " + Exact(key, e.PeakQuantity) : null));
            row.AddCell(new MyGuiControlTable.Cell(DemandText.ClassLabel(why, e.Kind), null, DemandText.ClassTooltip(why, e.Kind)));
            row.AddCell(new MyGuiControlTable.Cell(open));
            row.AddCell(new MyGuiControlTable.Cell((e.Consumed ? "met " : "expired ") + ages[i], null,
                DemandText.EndedTooltip(e.Consumed),
                e.Consumed ? Produced : (Color?)null));
            row.AddCell(new MyGuiControlTable.Cell(""));
            _ended.Add(row);
        }
    }

    private static string Since(long utcTicks)
    {
        if (utcTicks <= 0) return "";
        TimeSpan age = DateTime.UtcNow - new DateTime(utcTicks, DateTimeKind.Utc);
        return age.TotalSeconds < 1 ? "just now" : UiText.Duration((long)age.TotalSeconds);
    }

    // ---- History ------------------------------------------------------------------------------

    /// <summary>Rebuilt only when a shown value changed, keeping the scroll, as
    /// <see cref="WriteShips"/>. The age column is part of the signature, so an idle station's rows
    /// still age on each snapshot instead of freezing at the last batch.</summary>
    private void WriteHistory(WireNodeDetail detail)
    {
        if (!detail.Owned)
        {
            _history.Clear();
            _drawnHistory = null;
            _historyNote.Text = "Production history is only shown for your own faction's stations.";
            return;
        }

        WireNodeProductionSpan[] spans = detail.Production ?? new WireNodeProductionSpan[0];
        string window = WindowLabel(detail.ProductionWindowSeconds);
        string historyLine = spans.Length == 0
            ? "Nothing refined or built here in the " + window + "."
            : "Refined and built here in the " + window + ", most recent first: + produced, - used up.";
        string idleTip;
        string idle = IdleBanksNote(detail, out idleTip);
        _historyNote.Text = idle.Length == 0 ? historyLine : idle + "   " + historyLine;
        _historyNote.SetToolTip(idleTip);

        var ages = new string[spans.Length];
        var signature = new StringBuilder();
        for (int i = 0; i < spans.Length; i++)
        {
            ages[i] = Ago(spans[i].EndUtcTicks);
            signature.Append(spans[i].RecipeId).Append('\u001f').Append(spans[i].Key).Append('\u001f')
                     .Append(spans[i].IsOutput ? '+' : '-').Append('\u001f').Append(spans[i].Quantity)
                     .Append('\u001f').Append(ages[i]).Append('\u001e');
        }
        if (!TableRows.Changed(ref _drawnHistory, signature.ToString())) return;

        TableRows.PreservingScroll(_history, () =>
        {
            _history.Clear();
            for (int i = 0; i < spans.Length; i++)
            {
                WireNodeProductionSpan span = spans[i];
                Color tone = span.IsOutput ? Produced : Consumed;
                string sign = span.IsOutput ? "+" : "-";
                var row = new MyGuiControlTable.Row(span);
                row.AddCell(new MyGuiControlTable.Cell(sign, null, span.IsOutput ? "Produced" : "Used up", tone));
                row.AddCell(new MyGuiControlTable.Cell(ItemNames.Describe(span.Key), null,
                    (span.IsOutput ? "Produced: " : "Used up: ") + Exact(span.Key, span.Quantity)));
                row.AddCell(new MyGuiControlTable.Cell(UiText.Spaced(span.RecipeId), null, "Recipe id " + span.RecipeId));
                row.AddCell(new MyGuiControlTable.Cell(sign + Amount(span.Key, span.Quantity), null, null, tone));
                row.AddCell(new MyGuiControlTable.Cell(ages[i], null, SpanTooltip(span)));
                row.AddCell(new MyGuiControlTable.Cell(""));
                _history.Add(row);
            }
        });
    }

    /// <summary>"last 5 minutes", from the retention the server sent.</summary>
    private static string WindowLabel(int seconds)
    {
        if (seconds <= 0) return "recent past";
        return "last " + UiText.Duration(seconds);
    }

    private static string SpanTooltip(WireNodeProductionSpan span)
    {
        if (span.StartUtcTicks <= 0 || span.EndUtcTicks <= span.StartUtcTicks)
            return "One batch, " + Ago(span.EndUtcTicks) + ".";
        return "Running for " + UiText.Duration((long)new TimeSpan(span.EndUtcTicks - span.StartUtcTicks).TotalSeconds)
               + ", last batch " + Ago(span.EndUtcTicks) + ".";
    }

    private static string Ago(long utcTicks)
    {
        if (utcTicks <= 0) return "";
        TimeSpan age = DateTime.UtcNow - new DateTime(utcTicks, DateTimeKind.Utc);
        return UiText.Ago((long)age.TotalSeconds);
    }

    // ---- Stock --------------------------------------------------------------------------------

    private const int StockItem = 0, StockHave = 1, StockWanted = 2, StockShort = 3, StockKept = 4,
                      StockForSale = 5, StockToHand = 6;

    /// <summary>The window that owns <see cref="NodeStockComponent"/>'s question right now, if any. The
    /// store block's tabs stand aside while it does.</summary>
    internal static bool AsksNodeStock
    {
        get
        {
            NodeDetailScreen window = Instance;
            return window != null && window._transferLive;
        }
    }

    /// <summary>Opens the window on <paramref name="nodeId"/> at its Stock tab: the store block's way in.</summary>
    internal static void OpenStock(string nodeId)
    {
        _lastTab = Tab.Stock;
        NodeDetailScreen existing = Instance;
        if (existing != null && string.Equals(existing._nodeId, nodeId, StringComparison.Ordinal))
        {
            existing.ShowTab(Tab.Stock, true);
            existing._drawnRevision = -1;
            return;
        }
        Open(nodeId);
    }

    /// <summary>Numbers sort as numbers: each cell carries its value as a double, the Item cell its name.</summary>
    private static int CompareCells(MyGuiControlTable.Cell a, MyGuiControlTable.Cell b)
    {
        object x = a != null ? a.UserData : null;
        object y = b != null ? b.UserData : null;
        if (x is double && y is double) return ((double)x).CompareTo((double)y);
        return string.Compare(x as string ?? "", y as string ?? "", StringComparison.OrdinalIgnoreCase);
    }

    private MyGuiControlButton StripButton(float x, float y, Vector2 size, string text, string tooltip,
                                           Action<MyGuiControlButton> onClick)
    {
        return new MyGuiControlButton(
            position: new Vector2(x, y),
            visualStyle: MyGuiControlButtonStyleEnum.Rectangular,
            size: size,
            originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            toolTip: tooltip,
            text: new StringBuilder(text),
            textScale: 0.65f,
            onButtonClick: onClick)
        {
            Enabled = false,
        };
    }

    private static bool IsMetal(string key)
    {
        return key != null && key.StartsWith("Metal:", StringComparison.Ordinal);
    }

    /// <summary>Rebuilt only when a shown value changed, keeping the scroll, the player's sort and the
    /// selection.
    ///
    /// <para>Rows are the server's — every item held here and every item a Stock order keeps here —
    /// and, while Take and Put are offered, whatever the player's ship or suit holds that the station
    /// does not: a station short of something holds none of it, and Put has to have a row to act on.</para></summary>
    private void WriteStock(WireNodeDetail detail)
    {
        if (!detail.Owned)
        {
            _stock.Clear();
            _drawnStock = null;
            _stockNote.Text = "Stock and ships are only shown for your own faction's stations.";
            _drill.Text = "";
            return;
        }

        var rows = new List<StockRow>();
        var listed = new HashSet<string>(StringComparer.Ordinal);
        WireNodeStockItem[] stock = detail.Stock ?? new WireNodeStockItem[0];
        Dictionary<string, long> available = TransferAvailable();
        for (int i = 0; i < stock.Length; i++)
        {
            WireNodeStockItem item = stock[i];
            if (string.IsNullOrEmpty(item.Key)) continue;
            listed.Add(item.Key);
            rows.Add(new StockRow(item, Lookup(available, item.Key), _resolved != null ? Lookup(_held, item.Key) : 0));
        }
        if (_resolved != null)
            foreach (KeyValuePair<string, long> held in _held)
                if (held.Value > 0 && !listed.Contains(held.Key))
                    rows.Add(new StockRow(new WireNodeStockItem { Key = held.Key }, Lookup(available, held.Key), held.Value));

        string filter = StockFilter.Normal(_stockFilterText);
        var shown = new List<StockRow>(rows.Count);
        foreach (StockRow r in rows)
            if (StockFilter.Keeps(filter, ItemNames.Describe(r.Item.Key), r.Item.Key)) shown.Add(r);

        _stockNote.Text = rows.Count > 0 && filter.Length > 0
            ? StockFilter.Note(filter, shown.Count, rows.Count)
            : rows.Count == 0
            ? "Nothing held here, and no Stock order keeps anything here. Want more... asks for an item."
            : detail.HasStore
                ? "For sale is what this station's store, refuel and rearm will sell you now. Want more... asks for any item. Click a header to sort."
                : "This station has no store, so nothing here is for sale. Want more... asks for any item. Click a header to sort.";

        var signature = new StringBuilder(detail.HasStore ? "S" : "-").Append(_resolved != null ? 'T' : '-')
            .Append(filter).Append('\u001d');
        foreach (StockRow r in shown)
        {
            WireNodeStockItem it = r.Item;
            signature.Append(it.Key).Append('\u001f').Append(it.Quantity).Append('\u001f')
                     .Append(it.ForSale).Append('\u001f').Append(it.KeptFor).Append('\u001f')
                     .Append(it.Target).Append('\u001f').Append(it.Reserved).Append('\u001f')
                     .Append(it.Wanted).Append('\u001f').Append(it.WantedScope).Append('\u001f')
                     .Append(it.Short).Append('\u001f').Append(r.Available).Append('\u001f')
                     .Append(r.ToHand).Append('\u001e');
        }
        if (TableRows.Changed(ref _drawnStock, signature.ToString()))
        {
            bool sameFilter = string.Equals(_drawnStockFilter, filter, StringComparison.Ordinal);
            _drawnStockFilter = filter;
            Action rebuild = () =>
            {
                AddStockRows(detail, shown);
                // Clear and Add do not re-sort; this keeps the column the player clicked.
                _stock.Sort(false);
                RestoreStockSelection();
            };
            if (sameFilter) TableRows.PreservingScroll(_stock, rebuild);
            else rebuild();
        }
        WriteDrill(detail);
    }

    private void OnStockFilterChanged(MyGuiControlTextbox box)
    {
        string text = box.Text ?? "";
        if (string.Equals(text, _stockFilterText, StringComparison.Ordinal)) return;
        _stockFilterText = text;
        NodeDetailComponent component = NodeDetailComponent.Instance;
        if (component != null && component.HasSnapshot && component.Detail.Exists) WriteStock(component.Detail);
    }

    private static long Lookup(Dictionary<string, long> map, string key)
    {
        long value;
        return map != null && map.TryGetValue(key, out value) ? value : 0;
    }

    /// <summary>What the server will release per item, from the transfer listing; null while transfers
    /// are not offered.</summary>
    private Dictionary<string, long> TransferAvailable()
    {
        if (_resolved == null) return null;
        NodeStockComponent component = NodeStockComponent.Instance;
        if (component == null || component.Rows == null) return null;
        var result = new Dictionary<string, long>(StringComparer.Ordinal);
        foreach (WireNodeTransferRow row in component.Rows)
            if (!string.IsNullOrEmpty(row.Key)) result[row.Key] = row.Available;
        return result;
    }

    private void AddStockRows(WireNodeDetail detail, List<StockRow> rows)
    {
        _stock.Clear();
        foreach (StockRow r in rows)
        {
            WireNodeStockItem item = r.Item;
            bool metal = IsMetal(item.Key);
            long kept = Math.Max(0, item.Quantity - item.ForSale);
            bool noneOffered = detail.HasStore && !metal && item.Quantity > 0 && item.ForSale == 0;
            var why = (WireStockKeptFor)item.KeptFor;
            bool everyStation = item.WantedScope == (byte)WireWantedScope.EveryStation;
            string name = ItemNames.Describe(item.Key);
            string reserved = item.Reserved > 0
                ? "\nAlso moved aside for a capability install: " + Exact(item.Key, item.Reserved) + ". Not part of Node has, and never sold."
                : "";

            var row = new MyGuiControlTable.Row(r);
            row.AddCell(new MyGuiControlTable.Cell(name, name,
                metal ? name + ": a metal in any form. Node has counts the ingot and every ore here that refines to it, in ingot units."
                      : name + (item.Target > 0 ? "\nKept back for this station's own needs: up to " + Exact(item.Key, item.Target) + "." : "")));
            row.AddCell(new MyGuiControlTable.Cell(Amount(item.Key, item.Quantity), (double)item.Quantity,
                "Held: " + Exact(item.Key, item.Quantity) + reserved));
            row.AddCell(new MyGuiControlTable.Cell(
                item.Wanted > 0 ? Amount(item.Key, item.Wanted) + (everyStation ? " all" : "") : "",
                (double)item.Wanted,
                item.Wanted <= 0 ? null
                    : everyStation
                        ? "Your order for every station keeps " + Exact(item.Key, item.Wanted) + " here. Want more... changes it, or sets this station apart."
                        : "This station's order keeps " + Exact(item.Key, item.Wanted) + " here.",
                everyStation ? Muted : (Color?)null));
            row.AddCell(new MyGuiControlTable.Cell(item.Short > 0 ? Amount(item.Key, item.Short) : "", (double)item.Short,
                item.Short > 0 ? "Asked for beyond what is held: " + Exact(item.Key, item.Short) + ". The rows under the table say who is asking." : null,
                item.Short > 0 ? Warn : (Color?)null));
            string keptText = KeptForLabel(why);
            if (kept > 0 && why != WireStockKeptFor.None) keptText = Amount(item.Key, kept) + " " + keptText;
            string keptTip = KeptForTooltip(why, item);
            if (reserved.Length > 0) keptTip = (keptTip ?? "").TrimEnd() + reserved;
            row.AddCell(new MyGuiControlTable.Cell(keptText, (double)(why != WireStockKeptFor.None ? kept : 0), keptTip));
            row.AddCell(new MyGuiControlTable.Cell(
                detail.HasStore && !metal ? Amount(item.Key, item.ForSale) : "-", (double)(metal ? -1 : item.ForSale), null,
                noneOffered ? Warn : (Color?)null));
            row.AddCell(new MyGuiControlTable.Cell(
                _resolved == null ? "" : r.ToHand > 0 ? Amount(item.Key, r.ToHand) : "-", (double)r.ToHand,
                r.ToHand > 0 ? "In your ship or suit: " + Exact(item.Key, r.ToHand) : null));
            row.AddCell(new MyGuiControlTable.Cell(""));
            _stock.Add(row);
        }
    }

    private void RestoreStockSelection()
    {
        if (string.IsNullOrEmpty(_selectedStockKey)) return;
        for (int i = 0; i < _stock.RowsCount; i++)
        {
            var data = _stock.GetRow(i).UserData as StockRow;
            if (data == null || !string.Equals(data.Item.Key, _selectedStockKey, StringComparison.Ordinal)) continue;
            _stock.SelectedRowIndex = i;
            return;
        }
        _selectedStockKey = null;
    }

    private StockRow SelectedStock
    {
        get
        {
            MyGuiControlTable.Row row = _stock != null ? _stock.SelectedRow : null;
            return row != null ? row.UserData as StockRow : null;
        }
    }

    private void OnStockSelected(MyGuiControlTable table, MyGuiControlTable.EventArgs args)
    {
        StockRow data = SelectedStock;
        _selectedStockKey = data != null ? data.Item.Key : null;
        NodeDetailComponent component = NodeDetailComponent.Instance;
        if (component != null && component.HasSnapshot && component.Detail.Exists)
        {
            WriteDrill(component.Detail);
            RefreshStockActions(component.Detail);
        }
    }

    /// <summary>The selected row's open demand here, one clause per row of the Demand tab that names
    /// it: how much, for what, and how fast it is used.</summary>
    private void WriteDrill(WireNodeDetail detail)
    {
        if (_drill == null) return;
        string key = _selectedStockKey;
        if (string.IsNullOrEmpty(key) || !detail.Owned)
        {
            _drill.Text = detail.Owned ? "Select a row to see who is asking for it." : "";
            _drill.SetToolTip((string)null);
            return;
        }
        string name = ItemNames.Describe(key);
        if (IsMetal(key))
        {
            _drill.Text = name + ": the order is met by the ingot or any ore that refines to it; the station asks for whichever it can get.";
            _drill.SetToolTip((string)null);
            return;
        }
        var parts = new List<string>();
        foreach (WireNodeDemand d in detail.Demand ?? new WireNodeDemand[0])
        {
            if (!string.Equals(DemandText.ItemKey(d.Kind), key, StringComparison.Ordinal)) continue;
            string part = (d.Quantity > 0 ? Amount(key, d.Quantity) : "some") + " for "
                          + DemandText.ClassLabel((WireDemandClass)d.Class, d.Kind);
            string rate = DemandText.Rate(d);
            if (rate.Length > 0) part += ", using " + rate + "/h";
            if (d.FirstPostedUtcTicks > 0) part += ", open " + Ago(d.FirstPostedUtcTicks);
            parts.Add(part);
        }
        string text = parts.Count == 0
            ? name + ": nothing here is asking for it."
            : name + " asked for here: " + string.Join("; ", parts) + ".";
        _drill.Text = text;
        _drill.SetToolTip(parts.Count > 1 ? name + " asked for here:\n" + string.Join("\n", parts) : null);
    }

    // ---- Stock actions ------------------------------------------------------------------------

    /// <summary>Takes <see cref="NodeStockComponent"/>'s question while the Stock tab of an owned node
    /// is up and the player is within range, and re-counts what is to hand whenever it answers.</summary>
    private void UpdateTransfer(NodeDetailComponent component)
    {
        NodeStockComponent stock = NodeStockComponent.Instance;
        bool live = false;
        if (stock != null && NodeStockComponent.Available && component.HasSnapshot)
        {
            WireNodeDetail d = component.Detail;
            live = d.Exists && d.Owned && _lastTab == Tab.Stock
                   && NodeStockComponent.InRangeOf(d.XKm, d.YKm, d.ZKm);
        }
        _transferLive = live;
        if (live) stock.Query(0, _nodeId, force: false);

        int revision = live ? stock.Revision : int.MinValue;
        if (revision != _drawnTransferRevision)
        {
            _drawnTransferRevision = revision;
            _resolved = live && stock.HasSnapshot && stock.MayTransfer && stock.IsQueryFor(0, _nodeId)
                ? TransferTarget.Resolve() : null;
            _held = _resolved != null ? _resolved.Held() : new Dictionary<string, long>(StringComparer.Ordinal);
            if (component.HasSnapshot && component.Detail.Exists) WriteStock(component.Detail);
        }
        if (component.HasSnapshot && component.Detail.Exists) RefreshStockActions(component.Detail);
    }

    /// <summary>Every frame: cheap, and the busy state, the selection and the range all move it.</summary>
    private void RefreshStockActions(WireNodeDetail detail)
    {
        if (_wantMore == null) return;
        bool linked = UplinkComponent.Instance != null && UplinkComponent.Instance.Linked;
        string foreign = detail.Owned ? null : NotOwnedReason();
        DisabledReason.Apply(_wantMore, detail.Owned && StockOrdersComponent.Available, WantTip,
            foreign ?? StatusText.NotOffered(linked, "stock orders"));
        if (_wantMore.Enabled) Viewer.GateCommand(_wantMore);

        StockRow selected = SelectedStock;
        NodeStockComponent stock = NodeStockComponent.Instance;
        string whyNot = TransferBlocked(detail, stock, selected, linked);
        bool busy = stock != null && stock.IsBusy;
        bool canTake = whyNot == null && !busy && selected.Available > 0 && _resolved.CanWithdraw;
        bool canPut = whyNot == null && !busy && selected.ToHand > 0 && _resolved.CanDeposit;
        string takeWhy = whyNot ?? (busy ? "A transfer is under way." : selected.Available <= 0
            ? "The station will not release any of this right now." : "Nothing to take it into: fly a ship here or select an inventory.");
        string putWhy = whyNot ?? (busy ? "A transfer is under way." : selected.ToHand <= 0
            ? "Your ship or suit holds none of this." : "Nothing to put it from.");
        DisabledReason.Apply(_take, canTake, TakeTip, takeWhy);
        DisabledReason.Apply(_takeAll, canTake, TakeAllTip, takeWhy);
        DisabledReason.Apply(_put, canPut, PutTip, putWhy);
        DisabledReason.Apply(_putAll, canPut, PutAllTip, putWhy);

        if (_transferTarget != null) _transferTarget.Text = TargetLine(detail, stock);
    }

    /// <summary>Why neither Take nor Put can act on the selected row, or null when the row decides.</summary>
    private string TransferBlocked(WireNodeDetail detail, NodeStockComponent stock, StockRow selected, bool linked)
    {
        if (!detail.Owned) return NotOwnedReason();
        if (!NodeStockComponent.Available) return StatusText.NotOffered(linked, "node stock transfers");
        if (!_transferLive) return OutOfRange;
        if (stock == null || !stock.HasSnapshot || !stock.IsQueryFor(0, _nodeId)) return "Waiting for the server...";
        if (!stock.MayTransfer) return string.IsNullOrEmpty(stock.Message) ? "Nothing here is yours to move." : stock.Message;
        if (selected == null) return "Select a row first.";
        if (IsMetal(selected.Item.Key)) return "A metal is not an item: select the ingot or an ore.";
        if (_resolved == null) return "Waiting for the server...";
        return null;
    }

    private static string OutOfRange
    {
        get
        {
            return "You have to be within " + NodeStockComponent.TransferRangeKm.ToString("0", CultureInfo.InvariantCulture)
                   + " km of the station to take or put goods.";
        }
    }

    /// <summary>The inventory the You have column counts and Take and Put act on, and where that is
    /// chosen: this window reads it and cannot change it.</summary>
    private string TargetLine(WireNodeDetail detail, NodeStockComponent stock)
    {
        if (!detail.Owned) return "";
        if (!_transferLive) return "\"You have\", Take and Put work only within "
            + NodeStockComponent.TransferRangeKm.ToString("0", CultureInfo.InvariantCulture) + " km of the station.";
        if (_resolved == null) return stock != null && stock.HasSnapshot && !stock.MayTransfer && !string.IsNullOrEmpty(stock.Message)
            ? "Take and Put: " + stock.Message : "";
        bool none = string.IsNullOrEmpty(_resolved.Label);
        string where = none ? "none - fly a ship here or select an inventory" : _resolved.Label;
        return "\"You have\", Take and Put use: " + where + (string.IsNullOrEmpty(_resolved.Hint) ? "" : "   (" + _resolved.Hint + ")");
    }

    /// <summary>Sends one transfer and reports what could not even be attempted. The amount is clamped
    /// to what this side can see as a courtesy; the server clamps it again and says what moved.</summary>
    private void SendTransfer(bool deposit, bool all)
    {
        NodeStockComponent component = NodeStockComponent.Instance;
        StockRow selected = SelectedStock;
        if (component == null || selected == null || _resolved == null) return;

        long ceiling = deposit ? selected.ToHand : selected.Available;
        long amount = ceiling;
        if (!all)
        {
            if (!long.TryParse((_amount.Text ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out amount)
                || amount <= 0)
            {
                _line.Flash("Type how many to move first, or use " + (deposit ? "Put all." : "Take all."), DateTime.UtcNow);
                return;
            }
            if (amount > ceiling) amount = ceiling;
        }
        if (amount <= 0) return;

        List<long> targets = deposit ? _resolved.DepositFrom : _resolved.WithdrawInto;
        if (!component.BeginTransfer(deposit, selected.Item.Key, amount, new List<long>(targets)))
        {
            _line.Flash("Could not send that.", DateTime.UtcNow);
            return;
        }
        _line.ClearFlash();
        _pending = (deposit ? "Putting " : "Taking ") + Exact(selected.Item.Key, amount) + " "
                   + ItemNames.Describe(selected.Item.Key) + "...";
    }

    private void OnWantMoreClicked(MyGuiControlButton button)
    {
        NodeDetailComponent component = NodeDetailComponent.Instance;
        string name = component != null && component.Detail.Exists ? component.Detail.DisplayName : null;
        StockRow selected = SelectedStock;
        if (selected == null)
        {
            StockWantScreen.Open(_nodeId, name, null, 0, false);
            return;
        }
        WireNodeStockItem item = selected.Item;
        StockWantScreen.Open(_nodeId, name, item.Key, item.Wanted,
            item.WantedScope == (byte)WireWantedScope.EveryStation);
    }

    /// <summary>One stock row, carried on the table row so a click reads the numbers it was drawn from.</summary>
    private sealed class StockRow
    {
        internal readonly WireNodeStockItem Item;
        /// <summary>What the station will release now, from the transfer listing.</summary>
        internal readonly long Available;
        /// <summary>What the player's ship or suit holds.</summary>
        internal readonly long ToHand;

        internal StockRow(WireNodeStockItem item, long available, long toHand)
        {
            Item = item;
            Available = available;
            ToHand = toHand;
        }
    }

    private static string KeptForLabel(WireStockKeptFor why)
    {
        switch (why)
        {
            case WireStockKeptFor.Owed: return "owed bills";
            case WireStockKeptFor.Use: return "own use";
            case WireStockKeptFor.Sales: return "steady sales";
            case WireStockKeptFor.GasFloor: return "gas reserve";
            case WireStockKeptFor.Floor: return "minimum";
            case WireStockKeptFor.ListingCap: return "store limit";
            case WireStockKeptFor.NotTraded: return "not traded";
            case WireStockKeptFor.NoStore: return "no store";
            default: return "";
        }
    }

    private static string KeptForTooltip(WireStockKeptFor why, WireNodeStockItem item)
    {
        string target = Amount(item.Key, item.Target);
        switch (why)
        {
            case WireStockKeptFor.Owed:
                return "Kept for the ship and install bills owed at this station: up to " + target + ".";
            case WireStockKeptFor.Use:
                return "Kept for what this station uses itself: its production, and fuel for the ships "
                       + "that depart from it: up to " + target + ".";
            case WireStockKeptFor.Sales:
                return "Kept so players buying here keep finding it in the store: it aims to hold " + target + ".";
            case WireStockKeptFor.GasFloor:
                return "Every station holding gas keeps at least " + target + " in reserve.";
            case WireStockKeptFor.Floor:
                return "Something here wants this, so the station keeps at least " + target + ".";
            case WireStockKeptFor.ListingCap:
                return "More than one Store line may offer at once. The rest is offered as the line sells down.";
            case WireStockKeptFor.NotTraded:
                return "This station's store does not trade this item.";
            case WireStockKeptFor.NoStore:
                return "This station has no store, so nothing here is for sale.";
            default:
                return null;
        }
    }

    /// <summary>See <see cref="Quantities.Item"/>.</summary>
    private static string Amount(string key, long units)
    {
        return Quantities.Item(key, units);
    }

    private static string Exact(string key, long units)
    {
        return Quantities.ItemExact(key, units);
    }

    private static string Credits(long value)
    {
        return value.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);
    }

    // ---- Buttons and status -------------------------------------------------------------------

    private void RefreshButtons(WireNodeDetail detail)
    {
        // Every greyed button says why on its tooltip (FAC-571, audit PRD-20; FAC-575, STN-14). A
        // foreign node first says who the player is, when that is the real obstacle (STN-27).
        string foreign = detail.Owned ? null : NotOwnedReason();
        // The purchases are leader-only on the server; a member is told so at the button rather than
        // by a refusal after the confirm (FAC-575, STN-5). Windows that also show state stay open,
        // and their sends are refused locally with the same sentence.
        string leader = detail.Owned ? Viewer.CommandBlocked : null;
        if (_shipyard != null)
        {
            DisabledReason.Apply(_shipyard, detail.Owned, ShipyardTip, foreign);
            int queued = (detail.Builds == null ? 0 : detail.Builds.Length)
                         + (detail.Repairs == null ? 0 : detail.Repairs.Length);
            _shipyard.Text = detail.ShipyardPaused ? "Shipyard (paused)"
                : queued > 0 ? "Shipyard (" + queued + " queued)" : "Shipyard...";
        }
        // One button, two jobs, decided by whether there is a station to install into. A bare claim
        // cannot take a capability, so the develop menu behind it would be nine rows of that one
        // refusal; what it can take is a station, and that is the purchase offered instead.
        if (_develop != null)
        {
            bool founded = detail.HasStation;
            _develop.Text = founded ? "Develop..." : "Found...";
            DisabledReason.Apply(_develop, detail.Owned && leader == null,
                founded ? DevelopTip : FoundTip, foreign ?? leader);
        }
        // The standing settings behind these two carry their state on the button, as the shipyard's
        // pause does: whether a node is held or trading is otherwise visible only inside them.
        if (_hold != null)
        {
            DisabledReason.Apply(_hold, detail.Owned, HoldTip, foreign);
            _hold.Text = !detail.Owned ? "Hold..." : detail.HoldOptIn ? "Hold (on)" : "Hold (off)";
        }
        // A pending suggestion shows on the button and nowhere louder: it waits for the player, and
        // nothing opens on its own.
        if (_naming != null)
        {
            _naming.Text = detail.Owned && !string.IsNullOrEmpty(detail.SuggestedName) ? "Naming (1)" : "Naming...";
            DisabledReason.Apply(_naming, detail.Owned, NamingTip, foreign);
        }
        if (_trade != null)
        {
            _trade.Text = !detail.Owned ? "Trade..." : TradeButtonText(detail.TradeBuyOptIn, detail.TradeSellOptIn);
            DisabledReason.Apply(_trade, detail.Owned, TradeTip, foreign);
        }
        // Open on any owned station, priced or not: the Recruit window is where "no Habitat yet"
        // and "nobody to recruit here" are explained, and its own buttons stay greyed until the
        // server quotes a price. Greying this one hid both explanations exactly when they apply.
        if (_recruit != null)
            DisabledReason.Apply(_recruit, detail.Owned && detail.HasStation, RecruitTip,
                foreign ?? (detail.HasStation ? null : NoStationReason));
        // A founded station as well as ownership: there is nothing to rebuild on a bare claim.
        // Feature-gated too, because a server may withhold the surface that rebuilds a live grid
        // while still granting the window it opens from.
        UplinkComponent uplink = UplinkComponent.Instance;
        bool linked = uplink != null && uplink.Linked;
        if (_refit != null)
            DisabledReason.Apply(_refit, detail.Owned && detail.HasStation && StationRefitComponent.Available,
                RefitTip,
                foreign ?? (!detail.HasStation ? NoStationReason : StatusText.NotOffered(linked, "station refits")));
        if (_mineHere != null)
            DisabledReason.Apply(_mineHere, detail.Owned && detail.HasStation && RostersComponent.Available, MineHereTip,
                foreign ?? (!detail.HasStation ? NoStationReason : StatusText.NotOffered(linked, "rosters")));
        // Leader-only like the purchases, and greyed against a server that sends no node count,
        // which is one too old to know the command.
        if (_abandon != null)
        {
            if (detail.Owned)
            {
                _abandon.Text = "Abandon...";
                DisabledReason.Apply(_abandon, leader == null && detail.OwnedNodes > 0, AbandonTip,
                    leader ?? (detail.OwnedNodes > 0 ? null : AbandonUnsupportedReason));
            }
            else
            {
                // On a node somebody else holds the same slot buys it. The server has already
                // priced it, or said why not, in the snapshot.
                _abandon.Text = "Buy...";
                string buyBlocked = detail.PurchaseState == (byte)WirePurchaseState.ForSale ? Viewer.BuyNodeBlocked
                    : detail.PurchaseState == (byte)WirePurchaseState.Refused ? detail.PurchaseRefusal
                    : Viewer.FactionBlocked ?? BuyNotOfferedReason;
                DisabledReason.Apply(_abandon, buyBlocked == null, BuyTip, buyBlocked);
            }
        }
        RefreshStockActions(detail);
    }

    /// <summary>Asks first, in the words the chat preview uses, from what this window already holds;
    /// the server re-checks ownership and authority on the confirm and its reply lands on the status
    /// line.</summary>
    private void OnAbandonClicked(MyGuiControlButton button)
    {
        NodeDetailComponent component = NodeDetailComponent.Instance;
        if (component == null || !component.HasSnapshot) return;
        if (!component.Detail.Owned)
        {
            OnBuyClicked(component.Detail);
            return;
        }
        WireNodeDetail detail = component.Detail;
        NodeAbandonFacts facts = NodeAbandonText.FromDetail(detail);
        string nodeId = detail.Id;
        Confirm.Ask("Abandon " + nodeId, ConfirmText.AbandonBody(facts), "Abandon", () =>
        {
            NodeDetailComponent now = NodeDetailComponent.Instance;
            // The window may have moved to another node while the box was up.
            if (now == null || !string.Equals(now.WatchedNodeId, nodeId, StringComparison.Ordinal)) return;
            now.SendCommand(WireNodeCommand.Abandon, "confirm", 0);
        });
    }

    /// <summary>Asks first, with the itemised price the snapshot carries, in the words the chat quote
    /// uses. The confirm sends that price: the server buys at it or below and otherwise answers with
    /// the new one, so the player is never charged more than this box showed.</summary>
    private void OnBuyClicked(WireNodeDetail detail)
    {
        if (detail.PurchaseState != (byte)WirePurchaseState.ForSale) return;
        NodePurchaseFacts facts = NodePurchaseText.FromDetail(detail);
        string nodeId = detail.Id;
        string price = NodePurchaseText.PriceTarget(detail.PurchasePrice);
        Confirm.Ask("Buy " + NodePurchaseText.Place(facts), NodePurchaseText.ConfirmBody(facts, Viewer.FactionTag),
            "Buy", () =>
        {
            NodeDetailComponent now = NodeDetailComponent.Instance;
            // The window may have moved to another node while the box was up.
            if (now == null || !string.Equals(now.WatchedNodeId, nodeId, StringComparison.Ordinal)) return;
            now.SendCommand(WireNodeCommand.Buy, price, 0);
        });
    }

    private const string NoStationReason = "There is no station on this claim yet. Found one first.";

    /// <summary>Why a foreign node's buttons are dead: who the player is when that is the obstacle,
    /// else that the node is somebody else's.</summary>
    private static string NotOwnedReason()
    {
        return Viewer.FactionBlocked ?? "Not your faction's node. Only its owner can act on it.";
    }

    internal static string TradeButtonText(bool buy, bool sell)
    {
        if (buy && sell) return "Trade (buy, sell)";
        if (buy) return "Trade (buy)";
        if (sell) return "Trade (sell)";
        return "Trade (off)";
    }

    /// <summary>The status line: a fresh reply, else why the window is empty, else the stock summary
    /// and the snapshot's age. Its tooltip carries the whole reply and the replies before it
    /// (FAC-571, audit STN-24): the line is one label and shows each reply for 12 s.</summary>
    private void WriteStatus(NodeDetailComponent component)
    {
        if (_status == null) return;
        DateTime now = DateTime.UtcNow;
        int age = (int)Math.Max(0, (now - component.LastSnapshotUtc).TotalSeconds);
        NodeStockComponent stock = NodeStockComponent.Instance;
        if (stock != null && stock.IsBusy && !string.IsNullOrEmpty(_pending))
        {
            _statusWriter.Write(_status, _pending, Right - Left, component.Replies);
            return;
        }
        // The newest reply of the three this window sends through: its own, Want more's and Take/Put's.
        string reply = component.LastCommandMessage;
        DateTime replyUtc = component.LastCommandUtc;
        StockOrdersComponent orders = StockOrdersComponent.Instance;
        if (orders != null && orders.LastCommandUtc > replyUtc)
        {
            reply = orders.LastCommandMessage;
            replyUtc = orders.LastCommandUtc;
        }
        if (stock != null && stock.LastResultUtc > replyUtc)
        {
            reply = stock.LastResultMessage;
            replyUtc = stock.LastResultUtc;
        }
        string text = _line.Pick(now, reply, replyUtc,
            NodeDetailComponent.CommandMessageSeconds, _blocked,
            _idleSummary + "   -   updated " + UiText.Ago(age));
        _statusWriter.Write(_status, text, Right - Left, component.Replies);
    }

    private readonly StatusLine _line = new StatusLine();

    /// <summary>"Not producing: Refinery (no input), Assembler (not wanted) - hover for why", with
    /// every bank's whole sentence in <paramref name="tooltip"/>. Empty when every installed bank ran
    /// something on its last pass.</summary>
    internal static string IdleBanksNote(WireNodeDetail detail, out string tooltip)
    {
        tooltip = null;
        WireNodeIdleBank[] banks = detail.IdleBanks;
        if (!detail.Owned || banks == null || banks.Length == 0) return "";
        var heads = new List<string>(banks.Length);
        var lines = new List<string>(banks.Length);
        foreach (WireNodeIdleBank bank in banks)
        {
            string label = UiText.Capability(bank.Cap);
            heads.Add(label + " (" + IdleShort(bank.Reason) + ")");
            lines.Add(CostText.IdleLine(bank, label, string.IsNullOrEmpty(bank.Key) ? null : ItemNames.Describe(bank.Key)));
        }
        tooltip = string.Join("\n", lines);
        return "Not producing: " + string.Join(", ", heads) + " - hover for why.";
    }

    private static string IdleShort(byte reason)
    {
        switch ((WireIdleReason)reason)
        {
            case WireIdleReason.Oversupplied: return "stocked up";
            case WireIdleReason.NoInput: return "no input";
            default: return "not wanted";
        }
    }

    /// <summary>"UNDER SIEGE", "BREACHED", "SAFE ZONE DOWN", or empty: the safe-zone state in the
    /// words the heading, the Overview tab and the status line carry, so a siege is seen from any
    /// tab and not only on the Overview's Safe zone row.</summary>
    internal static string SiegeFlag(WireNodeDetail detail)
    {
        switch ((WireZoneState)detail.ZoneState)
        {
            case WireZoneState.Besieged: return "UNDER SIEGE";
            case WireZoneState.Breached:
            case WireZoneState.Raided: return "BREACHED";
            case WireZoneState.Down: return "SAFE ZONE DOWN";
            default: return "";
        }
    }

    private static string IdleSummary(WireNodeDetail detail)
    {
        string siege = SiegeFlag(detail);
        string summary = StockSummary(detail);
        return siege.Length == 0 ? summary : siege + "   -   " + summary;
    }

    private static string StockSummary(WireNodeDetail detail)
    {
        if (!detail.Owned)
            return Viewer.FactionBlocked ?? "Not your faction's node; its stock, ships and history are not shown";
        // A member reads the window but may not change it: said once, where the status rests
        // (FAC-575, audit STN-5).
        string member = Viewer.Known && Viewer.Role == WireViewerRole.Member
            ? ViewerText.ActingAs(Viewer.Role, Viewer.FactionTag) + ".  " : "";
        WireNodeStockItem[] stock = detail.Stock ?? new WireNodeStockItem[0];
        int held = 0, offered = 0;
        for (int i = 0; i < stock.Length; i++)
        {
            if (stock[i].Quantity <= 0) continue;
            held++;
            if (stock[i].ForSale > 0) offered++;
        }
        return member + (detail.HasStore ? offered + " of " + held + " item(s) for sale" : held + " item(s), no store");
    }

    // ---- Actions ------------------------------------------------------------------------------

    /// <summary>Reads the live snapshot rather than the button's own label: the two windows behind
    /// this verb are different purchases, and a snapshot that arrived between the draw and the click
    /// must not open the wrong one.</summary>
    private void OnDevelopClicked(MyGuiControlButton button)
    {
        NodeDetailComponent component = NodeDetailComponent.Instance;
        if (component == null || !component.HasSnapshot) return;
        if (component.Detail.HasStation) StationDevelopScreen.Open(_nodeId);
        else StationFoundScreen.Open(_nodeId);
    }


    // ---- Formatting ---------------------------------------------------------------------------

    private static string Duration(TimeSpan span)
    {
        return UiText.Duration((long)Math.Max(0, span.TotalSeconds));
    }

    private static string Percent(double fraction)
    {
        return (fraction * 100.0).ToString("0") + "%";
    }

    private static string RelationLabel(byte relation)
    {
        switch (relation)
        {
            case 1: return "yours";
            case 2: return "neutral";
            case 3: return "hostile";
            case 4: return "friendly";
            default: return "unclaimed";
        }
    }

    private static string ZoneLabel(byte zone)
    {
        switch (zone)
        {
            case 1: return "orbit";
            case 2: return "surface";
            default: return "deep space";
        }
    }
}
