using System;
using System.IO;
using Factions.Wire;
using System.Text;
using FactionsUI.Nodes;
using Sandbox.Game.World;
using Sandbox.Graphics.GUI;
using VRage.FileSystem;
using VRage.Game;
using VRage.Utils;
using VRageMath;

namespace FactionsUI.Events;

/// <summary>
/// The "Events" page of SE's own terminal (K menu): what has happened to the player's faction,
/// newest first. Where the Assets tab answers "what is mine", this answers "what is being done to
/// it" — which is the question a player has to answer before they can decide where to put a turret.
///
/// One instance per terminal screen — the screen rebuilds its tabs every time it opens, and on a
/// resolution change. <see cref="Active"/> is the one the player is currently looking at.
/// </summary>
internal sealed class EventsPage
{
    /// <summary>Tab page key. SE's own pages are the <c>MyTerminalPageEnum</c> ordinals 0-6, and
    /// the Assets tab takes 7; pages are created lazily by key, so 8 appends after them without
    /// disturbing any of them.</summary>
    internal const int PageKey = 8;

    /// <summary>Seconds between refreshes of the "when" column. Nothing else on this page moves on
    /// its own, but an age that only updated with the snapshot would read as wrong rather than
    /// stale.</summary>
    private const double AgeRefreshSeconds = 1.0;

    private const int FilterAll = -1;
    private const int CategoryAttack = 0;
    private const int CategoryTrade = 1;
    private const int CategoryIndustry = 2;
    private const int CategoryLogistics = 3;
    /// <summary>The news wire's broadcasts. Offered only while the server grants it.</summary>
    private const int CategoryNews = 4;

    internal static EventsPage Active;

    private readonly MyGuiControlTabControl _tabs;
    private readonly MyGuiControlTable _table;
    private readonly ColumnFit _fit;
    private readonly MyGuiControlMultilineText _detail;
    private readonly MyGuiControlLabel _heading;
    private readonly MyGuiControlLabel _status;
    /// <summary>Opens the node an event happened at. The whole point of the tab is to end at a
    /// place worth defending, so the row that names one has to lead there.</summary>
    private readonly MyGuiControlButton _openNode;
    private MyGuiControlButton _showOnMap;
    private MyGuiControlButton _gps;
    /// <summary>The row the GPS button's caption describes; any other selection resets it.</summary>
    private string _gpsCaptionFor;

    /// <summary>Last history revision drawn, so the table is only rebuilt when the feed actually
    /// changed rather than on every frame the tab is up.</summary>
    private int _drawnRevision = -1;
    private int _drawnNewsRevision = -1;

    private int _filter = FilterAll;
    /// <summary>Whether the filter lists News, so a grant arriving with the tab open adds it.</summary>
    private bool _filterHasNews;

    // ---- Money view (FAC-609) ----------------------------------------------------------------

    private const int MoneyBoth = 0;
    private const int MoneyFaction = 1;
    private const int MoneyPersonal = 2;
    /// <summary>The window the detail panel's totals cover.</summary>
    private const int MoneySummaryHours = 24;
    private const int MoneySummaryCauses = 8;

    /// <summary>True while the page shows money rather than events. Survives the terminal being
    /// reopened, so a player checking their books comes back to them.</summary>
    private static bool _moneyMode;
    private static int _moneyFilter = MoneyBoth;
    private MyGuiControlButton _modeButton;
    private MyGuiControlCombobox _filterBox;
    private int _drawnMoneyRevision = -1;

    /// <summary>Identity of the selected row, so a rebuild triggered by a snapshot does not throw
    /// away what the player was reading.</summary>
    private string _selectedKey;

    private double _nextAgeRefreshSeconds;

    /// <summary>Where this world's events were last read up to, persisted across sessions so a
    /// player coming back can see what happened while they were away (<see cref="EventsSeen"/>).
    /// Loaded on first use; written only when the tab is left.</summary>
    private static EventsSeen _seenStore;

    private const string SeenFileName = "FactionsUI.events-seen.txt";

    /// <summary>True while the tab is on screen; leaving it is what counts as having read it.</summary>
    private bool _viewing;

    /// <summary>The store key for this visit, resolved once the snapshot names the faction.</summary>
    private string _seenKey;

    /// <summary>What the last visit read up to, fixed for the whole of this one so the marks do not
    /// vanish while the player is reading them.</summary>
    private DateTime? _seenUpTo;

    private EventsPage(
        MyGuiControlTabControl tabs, MyGuiControlTable table, MyGuiControlMultilineText detail,
        MyGuiControlLabel heading, MyGuiControlLabel status, MyGuiControlButton openNode)
    {
        _tabs = tabs;
        _table = table;
        _fit = new ColumnFit(table);
        _detail = detail;
        _heading = heading;
        _status = status;
        _openNode = openNode;
    }

    /// <summary>True while the terminal actually has this page on screen. Nothing is streamed while
    /// the player is looking at Inventory or Control Panel.</summary>
    private bool IsSelected
    {
        get { return _tabs != null && _tabs.SelectedPage == PageKey; }
    }

    // ---- Construction ---------------------------------------------------------------------

    /// <summary>
    /// Adds the page to a terminal's tab control and makes it <see cref="Active"/>. Coordinates
    /// mirror the Assets tab's, which mirror SE's own Factions page, so the three line up when the
    /// player flicks between them.
    /// </summary>
    internal static void Build(MyGuiControlTabControl tabs)
    {
        // Captured before the page exists: the button row has to be re-scaled for the new count,
        // and both terms of that are gone once GetTabSubControl has run.
        int pagesBefore = tabs.PagesCount;
        float scaleBefore = tabs.TabButtonScale;

        MyGuiControlTabPage page = tabs.GetTabSubControl(PageKey);
        page.Name = "PageFactionsEvents";
        page.Text = new StringBuilder("Events");
        page.TextScale = 0.7005405f;   // vanilla tab caption scale

        var separators = new MyGuiControlSeparatorList();
        separators.AddVertical(new Vector2(0.152f, -0.343f), 0.646f, 0.002f);
        page.Controls.Add(separators);

        var heading = new MyGuiControlLabel(
            new Vector2(-0.452f, -0.336f), null, "", null, 0.8f, "Blue",
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP)
        {
            Name = "labelEventsHeading",
        };
        page.Controls.Add(heading);

        var filter = new MyGuiControlCombobox
        {
            Position = new Vector2(-0.106f, -0.343f),
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Size = new Vector2(0.244f, 0.04f),
            Name = "EventsFilter",
        };
        // Its choices are filled by ApplyMode, below, for whichever view the page opens in.
        page.Controls.Add(filter);

        var mode = new MyGuiControlButton(
            position: new Vector2(-0.212f, -0.343f),
            visualStyle: MyGuiControlButtonStyleEnum.Rectangular,
            size: new Vector2(0.1f, 0.032f),
            originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            toolTip: "Switch between what happened to your faction and where its money and yours went.",
            text: new StringBuilder("Money"),
            textScale: 0.7f)
        {
            Name = "EventsMode",
        };
        page.Controls.Add(mode);

        var table = new MyGuiControlTable
        {
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Position = new Vector2(-0.452f, -0.297f),
            Size = new Vector2(0.59f, 0.15f),
            Name = "EventsTable",
            ColumnsCount = 4,
            VisibleRowsCount = 13,   // matches the Assets tab: the page has room for no more
        };
        table.SetColumnName(0, new StringBuilder("When"));
        table.SetColumnName(1, new StringBuilder("Event"));
        table.SetColumnName(2, new StringBuilder("With"));
        table.SetColumnName(3, new StringBuilder("Where"));
        table.SetHeaderColumnMargin(0, new Thickness(0.01f, 0f, 0f, 0f));
        table.SetHeaderColumnMargin(1, new Thickness(0.005f, 0f, 0.005f, 0f));
        table.SetHeaderColumnMargin(2, new Thickness(0.005f, 0f, 0.005f, 0f));
        table.SetHeaderColumnMargin(3, new Thickness(0f));
        page.Controls.Add(table);

        var detail = new MyGuiControlMultilineText(
            position: new Vector2(0.166f, -0.297f),
            size: new Vector2(0.285f, 0.56f),
            backgroundColor: null,
            font: "Blue",
            textScale: 0.75f,
            textAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            contents: null,
            drawScrollbarV: true,
            drawScrollbarH: false,
            textBoxAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            textPadding: new MyGuiBorderThickness(0.006f, 0.004f))
        {
            VisualStyle = MyGuiControlMultilineStyleEnum.BackgroundBordered,
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Name = "EventsDetail",
            CanHaveFocus = true,
        };
        page.Controls.Add(detail);

        var openNode = new MyGuiControlButton(
            position: new Vector2(0.166f, 0.266f),
            visualStyle: MyGuiControlButtonStyleEnum.Rectangular,
            size: new Vector2(0.093f, 0.032f),
            originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            toolTip: "Open the node this happened at: stock, build queue and shipyard controls.",
            text: new StringBuilder("Open node"),
            textScale: 0.7f)
        {
            Name = "EventsOpenNode",
            Enabled = false,
        };
        page.Controls.Add(openNode);

        // Where it happened, on the map and in the GPS list (FAC-570, KM-15/17): the tab names a
        // place, and these are the two ways to go there.
        var showOnMap = new MyGuiControlButton(
            position: new Vector2(0.262f, 0.266f),
            visualStyle: MyGuiControlButtonStyleEnum.Rectangular,
            size: new Vector2(0.093f, 0.032f),
            originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            toolTip: "Close this menu and show where it happened on the map.",
            text: new StringBuilder("Show on map"),
            textScale: 0.7f)
        {
            Name = "EventsShowOnMap",
            Enabled = false,
        };
        page.Controls.Add(showOnMap);
        var gps = new MyGuiControlButton(
            position: new Vector2(0.358f, 0.266f),
            visualStyle: MyGuiControlButtonStyleEnum.Rectangular,
            size: new Vector2(0.093f, 0.032f),
            originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            toolTip: "Add a GPS marker for where it happened. Needs the place to be on your map.",
            text: new StringBuilder("GPS"),
            textScale: 0.7f)
        {
            Name = "EventsGps",
            Enabled = false,
        };
        page.Controls.Add(gps);

        var status = new MyGuiControlLabel(
            new Vector2(-0.452f, 0.302f), null, "", null, 0.7f, "Blue",
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP)
        {
            Name = "labelEventsStatus",
        };
        page.Controls.Add(status);

        var instance = new EventsPage(tabs, table, detail, heading, status, openNode);
        openNode.ButtonClicked += _ => instance.OpenSelectedNode();
        instance._showOnMap = showOnMap;
        instance._gps = gps;
        showOnMap.ButtonClicked += _ => instance.ShowSelectedOnMap();
        gps.ButtonClicked += _ => instance.AddSelectedGps();
        table.ItemSelected += instance.OnRowSelected;
        table.ItemDoubleClicked += instance.OnRowDoubleClicked;
        filter.ItemSelected += () => instance.OnFilterChanged(filter);
        instance._filterBox = filter;
        instance._modeButton = mode;
        mode.ButtonClicked += _ => instance.ToggleMode();
        instance.ApplyMode();

        // A ninth page has to make every button narrower, not only carve room for its own — the same
        // arithmetic the Assets tab does for the eighth, and for the same reason: the row steps by
        // min(Size.X / PagesCount, textureWidth * scale) while MyGuiCompositeTexture.Draw clamps what
        // it paints back UP to textureWidth * scale, so past the crossover every button, vanilla's
        // included, is painted wider than its own step.
        //
        // Expressed as a ratio it composes: whichever of the two tab patches runs first, 7 -> 8 -> 9
        // leaves scale * 7/9. Deliberately NOT re-derived from vanilla's 0.75, which would undo
        // whatever the other patch did.
        int pagesAfter = tabs.PagesCount;
        if (pagesAfter > pagesBefore && pagesBefore > 0)
        {
            tabs.TabButtonScale = scaleBefore * pagesBefore / pagesAfter;
        }

        instance.Rebuild();
        Active = instance;
    }

    // ---- Per-frame -----------------------------------------------------------------------

    /// <summary>
    /// Driven from <see cref="Plugin.Update"/>, which Pulsar calls every frame. Owns the
    /// subscription: entering the tab starts the stream, leaving it or closing the terminal stops it.
    /// </summary>
    internal static void Tick(bool terminalOpen)
    {
        EventsPage page = Active;
        EventsComponent events = EventsComponent.Instance;
        if (events == null) return;

        if (page == null || !terminalOpen)
        {
            if (page != null) page.EndViewing(events);
            Active = null;
            events.SetWant(EventsComponent.WantTab, false);
            StopMoney();
            StopNews();
            return;
        }

        if (!page.IsSelected)
        {
            page.EndViewing(events);
            events.SetWant(EventsComponent.WantTab, false);
            StopMoney();
            StopNews();
            return;
        }

        if (!page._viewing)
        {
            page._viewing = true;
            page._seenKey = null;
            page._seenUpTo = null;
            page._drawnRevision = -1;
            page._drawnNewsRevision = -1;
        }

        // Called every frame on purpose: a tab entered before the uplink was granted starts
        // streaming the moment it is, rather than staying empty until the player leaves and returns.
        events.SetWant(EventsComponent.WantTab, !_moneyMode);
        // The news wire rides the events subscription: same tab, same rows.
        NewsComponent news = NewsComponent.Instance;
        if (news != null) news.SetWant(!_moneyMode);
        MoneyComponent money = MoneyComponent.Instance;
        if (money != null) money.SetStreaming(_moneyMode);
        page.Draw(events);
    }

    private static void StopMoney()
    {
        MoneyComponent money = MoneyComponent.Instance;
        if (money != null) money.SetStreaming(false);
    }

    private static void StopNews()
    {
        NewsComponent news = NewsComponent.Instance;
        if (news != null) news.SetWant(false);
    }

    private void Draw(EventsComponent events)
    {
        DrawContent(events);
        _fit.Refresh();
    }

    private void DrawContent(EventsComponent events)
    {
        if (_moneyMode)
        {
            DrawMoney();
            return;
        }
        if (_filterHasNews != NewsComponent.Available)
        {
            FillEventFilter();
            Rebuild();
            return;
        }
        NewsComponent news = NewsComponent.Instance;
        if (_drawnRevision != events.World.Revision
            || (news != null && _drawnNewsRevision != news.World.Revision))
        {
            Rebuild();
            return;   // Rebuild already wrote fresh ages and status
        }

        double now = NowSeconds();
        if (now < _nextAgeRefreshSeconds) return;
        _nextAgeRefreshSeconds = now + AgeRefreshSeconds;
        RefreshAges();
        RefreshStatus(events);
    }

    // ---- Table ---------------------------------------------------------------------------

    private void Rebuild()
    {
        if (_moneyMode)
        {
            RebuildMoney();
            return;
        }
        EventsComponent events = EventsComponent.Instance;
        if (events == null || _table == null) return;

        EventsWorld world = events.World;
        _drawnRevision = world.Revision;
        NewsWorld news = ShownNews();
        NewsComponent newsComponent = NewsComponent.Instance;
        _drawnNewsRevision = newsComponent != null ? newsComponent.World.Revision : -1;
        ResolveSeen(world, news);

        TableRows.PreservingScroll(_table, () =>
        {
            _table.Clear();
            // Both lists are newest first; merged by time so a broadcast sits among the events it
            // was published between.
            bool showEvents = _filter != CategoryNews;
            bool showNews = news != null && (_filter == FilterAll || _filter == CategoryNews);
            int ei = 0, ni = 0;
            int eventCount = showEvents ? world.Events.Count : 0;
            int newsCount = showNews ? news.Items.Count : 0;
            while (ei < eventCount || ni < newsCount)
            {
                bool takeNews = ni < newsCount
                                && (ei >= eventCount || news.Items[ni].Utc > world.Events[ei].Utc);
                if (takeNews)
                {
                    AddNewsRow(news.Items[ni++]);
                    continue;
                }
                EventsWorld.FactionEventRow row = world.Events[ei++];
                if (_filter != FilterAll && Category(row.Kind) != _filter) continue;
                AddRow(row);
            }
            RestoreSelection();
        });
        RefreshStatus(events);
        _nextAgeRefreshSeconds = NowSeconds() + AgeRefreshSeconds;
    }

    private void AddRow(EventsWorld.FactionEventRow e)
    {
        var row = new MyGuiControlTable.Row(e);
        row.AddCell(new MyGuiControlTable.Cell(EventLabels.Age(e.Utc), null, e.Utc.ToString("u")));
        string headline = EventLabels.Headline(e);
        if (EventsSeen.IsNew(e.Utc, _seenUpTo)) headline = "NEW  " + headline;
        row.AddCell(new MyGuiControlTable.Cell(headline, null, Sentence(e)));
        row.AddCell(new MyGuiControlTable.Cell(e.CounterpartyTag));
        row.AddCell(new MyGuiControlTable.Cell(
            string.IsNullOrEmpty(e.NodeId) ? e.NodeName : UiText.Place(e.NodeName, e.NodeId), null,
            string.IsNullOrEmpty(e.NodeId) ? null : UiText.PlaceTip(e.NodeId)));
        _table.Add(row);
    }

    /// <summary>A broadcast's row: every cell in the news colour, the whole headline, the source in
    /// the column the counterparty takes on an event row, and no place.</summary>
    private void AddNewsRow(NewsWorld.NewsRow n)
    {
        Color colour = Palette.NewsRow;
        string source = NewsLabels.Source(n);
        var row = new MyGuiControlTable.Row(n);
        row.AddCell(new MyGuiControlTable.Cell(EventLabels.Age(n.Utc), null, n.Utc.ToString("u"), colour));
        row.AddCell(new MyGuiControlTable.Cell(NewsLabels.RowText(n, EventsSeen.IsNew(n.Utc, _seenUpTo)), null,
            n.Headline, colour));
        row.AddCell(new MyGuiControlTable.Cell(source, null, NewsLabels.ClaimLine(n) ?? source, colour));
        row.AddCell(new MyGuiControlTable.Cell("", null, null, colour));
        _table.Add(row);
    }

    /// <summary>The news to show beside the events: null when the server does not grant the wire.</summary>
    private static NewsWorld ShownNews()
    {
        NewsComponent news = NewsComponent.Instance;
        if (news == null || !NewsComponent.Available) return null;
        return news.World;
    }

    /// <summary>Rewrites the one column that moves on its own. Cheaper than a rebuild, and it keeps
    /// the player's selection and scroll position while the ages tick over.</summary>
    private void RefreshAges()
    {
        if (_table == null) return;
        for (int i = 0; i < _table.RowsCount; i++)
        {
            MyGuiControlTable.Row row = _table.GetRow(i);
            DateTime utc;
            var e = row.UserData as EventsWorld.FactionEventRow;
            var n = row.UserData as NewsWorld.NewsRow;
            if (e != null) utc = e.Utc;
            else if (n != null) utc = n.Utc;
            else continue;

            MyGuiControlTable.Cell when = row.GetCell(0);
            if (when != null && when.Text != null) when.Text.Clear().Append(EventLabels.Age(utc));
        }
    }

    private void RestoreSelection()
    {
        if (string.IsNullOrEmpty(_selectedKey)) { WriteDetail(null); RefreshOpenButton(null); return; }
        for (int i = 0; i < _table.RowsCount; i++)
        {
            object data = _table.GetRow(i).UserData;
            var n = data as NewsWorld.NewsRow;
            if (n != null && n.Key == _selectedKey)
            {
                _table.SelectedRowIndex = i;
                WriteNewsDetail(n);
                RefreshOpenButton(null);
                return;
            }
            var e = data as EventsWorld.FactionEventRow;
            if (e == null || e.Key != _selectedKey) continue;
            _table.SelectedRowIndex = i;
            WriteDetail(e);
            RefreshOpenButton(e);
            return;
        }
        // The event has aged out of the ring, or the filter no longer admits it. Drop the selection
        // rather than leaving detail describing a row that is no longer on screen.
        _selectedKey = null;
        WriteDetail(null);
        RefreshOpenButton(null);
    }

    /// <summary>Only an event with a place can be opened, and only while the server offers the node
    /// window at all.</summary>
    private void RefreshOpenButton(EventsWorld.FactionEventRow e)
    {
        RefreshPlaceButtons(e != null ? e.NodeId : null, e != null ? e.Key : null);
    }

    private void RefreshPlaceButtons(string nodeId, string key)
    {
        if (_openNode == null) return;
        bool place = !string.IsNullOrEmpty(nodeId);
        _openNode.Enabled = place && NodeDetailComponent.Available;
        if (_showOnMap != null) _showOnMap.Enabled = place && Map.MapLinks.Available;
        if (_gps != null)
        {
            _gps.Enabled = place;
            if (key != _gpsCaptionFor)
            {
                _gps.Text = "GPS";
                _gpsCaptionFor = null;
            }
        }
    }

    /// <summary>The selected row's place, whichever view it is from. False for a row with none.</summary>
    private bool SelectedPlace(out string nodeId, out string nodeName, out string key)
    {
        nodeId = nodeName = key = null;
        MyGuiControlTable.Row row = _table != null ? _table.SelectedRow : null;
        object data = row != null ? row.UserData : null;
        var e = data as EventsWorld.FactionEventRow;
        if (e != null) { nodeId = e.NodeId; nodeName = e.NodeName; key = e.Key; }
        var m = data as MoneyWorld.MoneyRow;
        if (m != null) { nodeId = m.NodeId; nodeName = m.NodeName; key = m.Key; }
        return !string.IsNullOrEmpty(nodeId);
    }

    private void ShowSelectedOnMap()
    {
        string nodeId, nodeName, key;
        if (!SelectedPlace(out nodeId, out nodeName, out key)) return;
        Map.MapLinks.ShowNode(nodeId, null, nodeName, null);
    }

    private void AddSelectedGps()
    {
        string nodeId, nodeName, key;
        if (!SelectedPlace(out nodeId, out nodeName, out key) || _gps == null) return;
        _gps.Text = Map.MapLinks.GpsButtonText(Map.MapLinks.AddNodeGps(nodeId, nodeName, null));
        _gpsCaptionFor = key;
    }

    private void OnFilterChanged(MyGuiControlCombobox filter)
    {
        if (_moneyMode) _moneyFilter = (int)filter.GetSelectedKey();
        else _filter = (int)filter.GetSelectedKey();
        Rebuild();
    }

    private void OnRowSelected(MyGuiControlTable table, MyGuiControlTable.EventArgs args)
    {
        if (_moneyMode)
        {
            OnMoneyRowSelected();
            return;
        }
        MyGuiControlTable.Row row = table.SelectedRow;
        var n = row != null ? row.UserData as NewsWorld.NewsRow : null;
        if (n != null)
        {
            _selectedKey = n.Key;
            WriteNewsDetail(n);
            RefreshOpenButton(null);
            return;
        }
        var e = row != null ? row.UserData as EventsWorld.FactionEventRow : null;
        _selectedKey = e != null ? e.Key : null;
        WriteDetail(e);
        RefreshOpenButton(e);
    }

    private void OnRowDoubleClicked(MyGuiControlTable table, MyGuiControlTable.EventArgs args)
    {
        OpenSelectedNode();
    }

    /// <summary>Opens the selected event's node. Silently does nothing for an event with no place —
    /// those reach here through the double-click, which cannot be armed per row.</summary>
    private void OpenSelectedNode()
    {
        string nodeId, nodeName, key;
        if (SelectedPlace(out nodeId, out nodeName, out key)) NodeDetailScreen.Open(nodeId);
    }

    // ---- Money view (FAC-609) ----------------------------------------------------------------

    private void ToggleMode()
    {
        _moneyMode = !_moneyMode;
        ApplyMode();
        Rebuild();
    }

    /// <summary>Re-labels the shared controls for the current view. The table keeps its four
    /// columns in both, so only the names, the filter's choices and the fitted widths change.</summary>
    private void ApplyMode()
    {
        _selectedKey = null;
        _drawnRevision = -1;
        _drawnNewsRevision = -1;
        _drawnMoneyRevision = -1;
        if (_modeButton != null) _modeButton.Text = _moneyMode ? "Events" : "Money";
        if (_table != null)
        {
            _table.Clear();
            if (_moneyMode)
            {
                _table.SetColumnName(0, new StringBuilder("Hour"));
                _table.SetColumnName(1, new StringBuilder("What"));
                _table.SetColumnName(2, new StringBuilder("Amount"));
                _table.SetColumnName(3, new StringBuilder("Where / with"));
            }
            else
            {
                _table.SetColumnName(0, new StringBuilder("When"));
                _table.SetColumnName(1, new StringBuilder("Event"));
                _table.SetColumnName(2, new StringBuilder("With"));
                _table.SetColumnName(3, new StringBuilder("Where"));
            }
            // The columns changed meaning: the other view's widths no longer apply.
            _fit?.Reset();
        }
        if (_filterBox != null)
        {
            _filterBox.ClearItems();
            if (_moneyMode)
            {
                _filterBox.AddItem(MoneyBoth, "Faction and personal", null, null, false);
                _filterBox.AddItem(MoneyFaction, "Faction treasury", null, null, false);
                _filterBox.AddItem(MoneyPersonal, "Your wallet", null, null, false);
                _filterBox.SelectItemByKey(_moneyFilter, false);
            }
            else
            {
                FillEventFilter();
            }
        }
        RefreshPlaceButtons(null, null);
    }

    /// <summary>The events view's filter choices. Keys are the category constants, plus -1 for
    /// "everything", so the selected key IS the filter. News is listed only while the server grants
    /// the wire; "All events" includes it.</summary>
    private void FillEventFilter()
    {
        bool news = NewsComponent.Available;
        _filterHasNews = news;
        if (!news && _filter == CategoryNews) _filter = FilterAll;
        if (_filterBox == null) return;
        _filterBox.ClearItems();
        _filterBox.AddItem(FilterAll, "All events", null, null, false);
        _filterBox.AddItem(CategoryAttack, "Attacks & losses", null, null, false);
        _filterBox.AddItem(CategoryTrade, "Trade & convoys", null, null, false);
        _filterBox.AddItem(CategoryIndustry, "Industry", null, null, false);
        _filterBox.AddItem(CategoryLogistics, "Logistics", null, null, false);
        if (news) _filterBox.AddItem(CategoryNews, "News", null, null, false);
        _filterBox.SelectItemByKey(_filter, false);
    }

    private void DrawMoney()
    {
        MoneyComponent money = MoneyComponent.Instance;
        if (money == null) return;
        if (_drawnMoneyRevision != money.World.Revision)
        {
            RebuildMoney();
            return;
        }
        double now = NowSeconds();
        if (now < _nextAgeRefreshSeconds) return;
        _nextAgeRefreshSeconds = now + AgeRefreshSeconds;
        RefreshMoneyStatus(money);
    }

    private void RebuildMoney()
    {
        MoneyComponent money = MoneyComponent.Instance;
        if (money == null || _table == null) return;
        MoneyWorld world = money.World;
        _drawnMoneyRevision = world.Revision;

        MoneyWorld.MoneyRow selected = null;
        TableRows.PreservingScroll(_table, () =>
        {
            _table.Clear();
            foreach (MoneyWorld.MoneyRow r in world.Rows)
            {
                if (_moneyFilter == MoneyFaction && r.Personal) continue;
                if (_moneyFilter == MoneyPersonal && !r.Personal) continue;
                AddMoneyRow(r);
                if (r.Key == _selectedKey)
                {
                    _table.SelectedRowIndex = _table.RowsCount - 1;
                    selected = r;
                }
            }
        });
        if (selected == null) _selectedKey = null;
        WriteMoneyDetail(world, selected);
        RefreshPlaceButtons(selected != null ? selected.NodeId : null, selected != null ? selected.Key : null);
        RefreshMoneyStatus(money);
        _nextAgeRefreshSeconds = NowSeconds() + AgeRefreshSeconds;
    }

    private void AddMoneyRow(MoneyWorld.MoneyRow r)
    {
        var row = new MyGuiControlTable.Row(r);
        DateTime local = r.HourUtc.ToLocalTime();
        string hour = local.ToString(local.Date == DateTime.Now.Date ? "HH:00" : "ddd HH:00");
        row.AddCell(new MyGuiControlTable.Cell(hour, null, local.ToString("g") + " - " + local.AddHours(1).ToString("t")));
        string what = (r.Personal ? "You: " : "") + MoneyText.Name(r.Cause) + (r.Count > 1 ? " x" + r.Count : "");
        row.AddCell(new MyGuiControlTable.Cell(what, null, MoneyText.Explain(r.Cause, r.Personal)));
        row.AddCell(new MyGuiControlTable.Cell(Signed(r.Amount), null, null, r.Amount > 0 ? Color.LightGreen : Color.Salmon));
        row.AddCell(new MyGuiControlTable.Cell(MoneyWhere(r), null,
            string.IsNullOrEmpty(r.NodeId) ? null : UiText.PlaceTip(r.NodeId)));
        _table.Add(row);
    }

    private static string MoneyWhere(MoneyWorld.MoneyRow r)
    {
        string place = string.IsNullOrEmpty(r.NodeId) ? "" : UiText.Place(r.NodeName, r.NodeId);
        if (string.IsNullOrEmpty(r.OtherTag)) return place;
        return place.Length == 0 ? "[" + r.OtherTag + "]" : place + "  [" + r.OtherTag + "]";
    }

    private static string Signed(long amount)
    {
        return (amount > 0 ? "+" : "") + UiText.Credits(amount);
    }

    private void OnMoneyRowSelected()
    {
        MyGuiControlTable.Row row = _table != null ? _table.SelectedRow : null;
        var r = row != null ? row.UserData as MoneyWorld.MoneyRow : null;
        _selectedKey = r != null ? r.Key : null;
        MoneyComponent money = MoneyComponent.Instance;
        if (money != null) WriteMoneyDetail(money.World, r);
        RefreshPlaceButtons(r != null ? r.NodeId : null, r != null ? r.Key : null);
    }

    /// <summary>The selected row, when there is one, then the balance and the last day's totals by
    /// cause: the answer to "where did it go" is the totals, and a row is only one line of it.</summary>
    private void WriteMoneyDetail(MoneyWorld world, MoneyWorld.MoneyRow r)
    {
        if (_detail == null) return;
        _detail.Clear();
        if (!world.HasSnapshot)
        {
            _detail.AppendText(MoneyComponent.Available ? "Waiting for the server..." : "Not linked to a Factions server.");
            return;
        }

        if (r != null)
        {
            _detail.AppendText((r.Personal ? "Your wallet: " : "Faction treasury: ") + MoneyText.Name(r.Cause));
            _detail.AppendLine();
            _detail.AppendText(MoneyText.Explain(r.Cause, r.Personal));
            _detail.AppendLine();
            DateTime local = r.HourUtc.ToLocalTime();
            _detail.AppendText("Between " + local.ToString("g") + " and " + local.AddHours(1).ToString("t"));
            _detail.AppendLine();
            _detail.AppendText(Signed(r.Amount) + (r.Count > 1 ? " over " + r.Count + " movements" : ""));
            _detail.AppendLine();
            string where = MoneyWhere(r);
            if (where.Length > 0)
            {
                _detail.AppendText("Where / with: " + where);
                _detail.AppendLine();
            }
            _detail.AppendLine();
        }

        if (!string.IsNullOrEmpty(world.FactionTag))
        {
            _detail.AppendText("[" + world.FactionTag + "] treasury: " + UiText.Credits(world.Treasury));
            _detail.AppendLine();
            if (world.Debt > 0)
            {
                _detail.AppendText("Debt: " + UiText.Credits(world.Debt)
                                   + ". While the faction owes money its in-game balance reads 0, and income above the floor repays the debt first.");
                _detail.AppendLine();
            }
            WriteTotals(world.Sum(false, MoneySummaryHours, DateTime.UtcNow), "Faction, last " + MoneySummaryHours + " h");
        }
        else
        {
            _detail.AppendText("You are in no registered faction, so there is no faction treasury to show.");
            _detail.AppendLine();
        }
        _detail.AppendLine();
        WriteTotals(world.Sum(true, MoneySummaryHours, DateTime.UtcNow), "Your wallet, last " + MoneySummaryHours + " h");
    }

    private void WriteTotals(MoneyWorld.Totals t, string title)
    {
        _detail.AppendText(title + ": in " + Signed(t.In) + ", out " + UiText.Credits(-t.Out) + ", net " + Signed(t.Net));
        _detail.AppendLine();
        if (t.ByCause.Count == 0)
        {
            _detail.AppendText("  Nothing recorded.");
            _detail.AppendLine();
            return;
        }
        for (int i = 0; i < t.ByCause.Count && i < MoneySummaryCauses; i++)
        {
            _detail.AppendText("  " + MoneyText.Name(t.ByCause[i].Key) + ": " + Signed(t.ByCause[i].Value));
            _detail.AppendLine();
        }
        if (t.ByCause.Count > MoneySummaryCauses)
        {
            _detail.AppendText("  and " + (t.ByCause.Count - MoneySummaryCauses) + " more");
            _detail.AppendLine();
        }
    }

    private void RefreshMoneyStatus(MoneyComponent money)
    {
        MoneyWorld world = money.World;
        if (_heading != null)
            _heading.Text = string.IsNullOrEmpty(world.FactionTag) ? "Money" : "[" + world.FactionTag + "] money";
        if (_status == null) return;
        if (!MoneyComponent.Available)
        {
            _status.Text = "This server does not offer the money ledger.";
            return;
        }
        if (!world.HasSnapshot)
        {
            _status.Text = "Waiting for the server...";
            return;
        }
        int age = (int)Math.Max(0, (DateTime.UtcNow - world.LastSnapshotUtc).TotalSeconds);
        _status.Text = world.Rows.Count == 0
            ? "No money has moved yet."
            : world.Rows.Count + " hourly row(s)   -   updated " + UiText.Ago(age);
    }

    // ---- Detail panel ---------------------------------------------------------------------

    private void WriteDetail(EventsWorld.FactionEventRow e)
    {
        if (_detail == null) return;
        _detail.Clear();
        if (e == null)
        {
            _detail.AppendText("Select an event to see its detail.");
            return;
        }

        _detail.AppendText(EventLabels.Headline(e));
        _detail.AppendLine();
        _detail.AppendLine();
        _detail.AppendText(Sentence(e));
        _detail.AppendLine();
        _detail.AppendLine();

        _detail.AppendText("When: " + e.Utc.ToLocalTime().ToString("g") + " (" + EventLabels.Age(e.Utc) + ")");
        _detail.AppendLine();

        if (!string.IsNullOrEmpty(e.NodeId))
        {
            _detail.AppendText("Where: " + UiText.Place(e.NodeName, e.NodeId));
            _detail.AppendLine();
        }

        if (!string.IsNullOrEmpty(e.CounterpartyTag))
        {
            _detail.AppendText((e.ViewerIsActor ? "Against: " : "By: ") + e.CounterpartyTag);
            _detail.AppendLine();
        }

        string amount = AmountLabel(e);
        if (amount != null)
        {
            _detail.AppendText(amount);
            _detail.AppendLine();
        }

        string ratio = RatioLabel(e);
        if (ratio != null)
        {
            _detail.AppendText(ratio);
            _detail.AppendLine();
        }
    }

    private void WriteNewsDetail(NewsWorld.NewsRow n)
    {
        if (_detail == null) return;
        _detail.Clear();
        string when = n.Utc.ToLocalTime().ToString("g") + " (" + EventLabels.Age(n.Utc) + ")";
        foreach (string line in NewsLabels.DetailLines(n, when))
        {
            if (line.Length > 0) _detail.AppendText(line);
            _detail.AppendLine();
        }
    }

    // ---- Heading and status ----------------------------------------------------------------

    private void RefreshHeading(EventsWorld world)
    {
        if (_heading == null) return;
        _heading.Text = string.IsNullOrEmpty(world.FactionTag)
            ? "Events"
            : "[" + world.FactionTag + "] events";
    }

    private void RefreshStatus(EventsComponent events)
    {
        RefreshHeading(events.World);
        if (_status == null) return;

        if (!EventsComponent.Available)
        {
            _status.Text = "Not linked to a Factions server.";
            return;
        }
        if (!events.World.HasSnapshot)
        {
            _status.Text = "Waiting for the server...";
            return;
        }

        EventsWorld world = events.World;
        NewsWorld news = ShownNews();
        int broadcasts = news != null ? news.Count : 0;
        string newsPart = broadcasts > 0 ? "   -   " + broadcasts + " broadcast(s)" : "";
        // The no-faction and nothing-yet lines speak for the faction history only: news reaches
        // every player, faction or not.
        if (string.IsNullOrEmpty(world.FactionTag))
        {
            _status.Text = (broadcasts > 0 ? "No faction history: you are in no faction." : "You are in no faction, so nothing is recorded for you yet.")
                           + newsPart;
            return;
        }
        if (world.Count == 0)
        {
            _status.Text = "Nothing has happened to " + world.FactionTag + " yet." + newsPart;
            return;
        }

        int age = (int)Math.Max(0, (DateTime.UtcNow - world.LastSnapshotUtc).TotalSeconds);
        int fresh = 0;
        foreach (EventsWorld.FactionEventRow e in world.Events)
            if (EventsSeen.IsNew(e.Utc, _seenUpTo)) fresh++;
        if (news != null)
            foreach (NewsWorld.NewsRow n in news.Items)
                if (EventsSeen.IsNew(n.Utc, _seenUpTo)) fresh++;
        _status.Text = world.Count + " event(s)"
                       + (broadcasts > 0 ? ", " + broadcasts + " broadcast(s)" : "")
                       + (fresh > 0 ? ", " + fresh + " new since your last visit" : "")
                       + "   -   updated " + UiText.Ago(age);
    }

    // ---- Since your last visit ------------------------------------------------------------

    private static EventsSeen SeenStore
    {
        get
        {
            if (_seenStore != null) return _seenStore;
            string text = null;
            try
            {
                string path = SeenPath();
                if (path != null && File.Exists(path)) text = File.ReadAllText(path);
            }
            catch (Exception ex)
            {
                Plugin.Log("events seen-mark read failed: " + ex.Message);
            }
            _seenStore = EventsSeen.Parse(text);
            return _seenStore;
        }
    }

    private static string SeenPath()
    {
        return string.IsNullOrEmpty(MyFileSystem.UserDataPath)
            ? null
            : Path.Combine(MyFileSystem.UserDataPath, "Storage", SeenFileName);
    }

    private static string WorldName()
    {
        return MySession.Static != null ? MySession.Static.Name ?? "" : "";
    }

    /// <summary>Fixes what this visit counts as new, once the snapshot has named the faction. A
    /// player in no faction has a record too once the news wire has spoken, under an empty tag.</summary>
    private void ResolveSeen(EventsWorld world, NewsWorld news)
    {
        if (_seenKey != null || !world.HasSnapshot) return;
        if (string.IsNullOrEmpty(world.FactionTag) && (news == null || !news.HasSnapshot)) return;
        _seenKey = EventsSeen.Key(WorldName(), world.FactionTag);
        _seenUpTo = SeenStore.SeenUpTo(_seenKey);
    }

    /// <summary>Leaving the tab reads it: everything it showed is no longer new next time.</summary>
    private void EndViewing(EventsComponent events)
    {
        if (!_viewing) return;
        _viewing = false;
        string key = _seenKey;
        _seenKey = null;
        _seenUpTo = null;
        if (key == null || events == null) return;

        DateTime newest = DateTime.MinValue;
        foreach (EventsWorld.FactionEventRow e in events.World.Events)
            if (e.Utc > newest) newest = e.Utc;
        NewsWorld news = ShownNews();
        if (news != null)
            foreach (NewsWorld.NewsRow n in news.Items)
                if (n.Utc > newest) newest = n.Utc;
        if (!SeenStore.MarkRead(key, newest)) return;
        try
        {
            string path = SeenPath();
            if (path == null) return;
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, SeenStore.Serialize());
        }
        catch (Exception ex)
        {
            Plugin.Log("events seen-mark write failed: " + ex.Message);
        }
    }

    // ---- Formatting ------------------------------------------------------------------------

    /// <summary>Which filter bucket a kind belongs to. Anything unrecognised falls in with attacks:
    /// a newer server's event is more likely to matter than not, and burying it is worse than
    /// showing it in the wrong list.</summary>
    private static int Category(EventsWorld.EventKind kind)
    {
        switch (kind)
        {
            case EventsWorld.EventKind.TradeResolved:
            case EventsWorld.EventKind.GiftResolved:
            case EventsWorld.EventKind.ConvoyEscaped:
            case EventsWorld.EventKind.MineResolved:
            case EventsWorld.EventKind.MineRefused:
            case EventsWorld.EventKind.MinePreempted:
                return CategoryTrade;
            case EventsWorld.EventKind.ShipBuilt:
            case EventsWorld.EventKind.BuildQueued:
            case EventsWorld.EventKind.BuildExpired:
            case EventsWorld.EventKind.BuildCancelled:
            case EventsWorld.EventKind.BuildOverridden:
            case EventsWorld.EventKind.StationRefitReady:
                return CategoryIndustry;
            case EventsWorld.EventKind.HaulResolved:
            case EventsWorld.EventKind.ConvoyDispatched:
                return CategoryLogistics;
            default:
                return CategoryAttack;
        }
    }

    /// <summary>The long form, for the tooltip and the detail panel.</summary>
    private static string Sentence(EventsWorld.FactionEventRow e)
    {
        string other = string.IsNullOrEmpty(e.CounterpartyTag) ? "someone" : e.CounterpartyTag;
        string place = string.IsNullOrEmpty(e.NodeName) && string.IsNullOrEmpty(e.NodeId)
            ? "in open space" : "at " + UiText.Place(e.NodeName, e.NodeId);

        switch (e.Kind)
        {
            case EventsWorld.EventKind.RaidEngaged:
            {
                // Amount is the dwell length in seconds -- the only event that reports a window
                // still open, so the sentence says how long there is rather than what happened.
                string window = UiText.Duration(e.Amount);
                return e.ViewerIsActor
                    ? "Our raid has engaged " + other + " " + place + "."
                    : other + " is attacking " + place.Replace("at ", "") + " right now - about "
                      + window + " to answer it.";
            }
            case EventsWorld.EventKind.RaidResolved:
                return e.ViewerIsActor
                    ? "Our raid struck " + other + " " + place + "."
                    : other + " raided us " + place + ".";
            case EventsWorld.EventKind.RaidRepelled:
            {
                if (EventLabels.RaidDestroyed(e))
                    return e.ViewerIsActor
                        ? "Our raid was destroyed by " + other + " " + place + "."
                        : "We destroyed a raid by " + other + " " + place + ".";
                string hulls = e.Amount == 1 ? "1 ship" : e.Amount + " ships";
                return e.ViewerIsActor
                    ? "Our raid was repelled by " + other + " " + place
                      + (e.Amount > 0 ? "; we lost " + hulls + "." : ".")
                    : "We repelled a raid by " + other + " " + place
                      + (e.Amount > 0 ? ", destroying " + hulls + "." : ".");
            }
            case EventsWorld.EventKind.NodeConquered:
                return e.ViewerIsActor
                    ? "We took " + place.Replace("at ", "") + " from " + other + "."
                    : other + " took " + place.Replace("at ", "") + " from us.";
            case EventsWorld.EventKind.NodeLost:
                if (EventsWorld.LostToAttack(e))
                {
                    string attacker = string.IsNullOrEmpty(e.OtherTag) ? "A player raid" : e.OtherTag;
                    return e.ViewerIsActor
                        ? attacker + " broke our hold " + place + " by attacking it. The station is derelict now, "
                          + "and anyone can claim it once the attack is over."
                        : "Our attacks broke " + e.ActorTag + "'s hold " + place + ". The station is derelict now.";
                }
                return "Hold decayed to nothing " + place + ". Nobody attacked it; it was simply "
                       + "not maintained.";
            case EventsWorld.EventKind.ConvoyLooted:
                return e.ViewerIsActor
                    ? "We intercepted a convoy of " + other + " " + place + "."
                    : other + " intercepted one of our convoys " + place + ".";
            case EventsWorld.EventKind.ConvoyEscaped:
                return e.ViewerIsActor
                    ? "A convoy of " + other + " evaded our raider " + place + "."
                    : "One of our convoys evaded " + other + " " + place + ".";
            case EventsWorld.EventKind.TruceBreach:
                return e.ViewerIsActor
                    ? "We attacked " + other + " while under truce."
                    : other + " attacked us while under truce.";
            case EventsWorld.EventKind.ShipLost:
                return "A convoy was destroyed in transit " + place + ".";
            case EventsWorld.EventKind.TradeResolved:
                return e.ViewerIsActor
                    ? "Our trade convoy settled with " + other + " " + place + "."
                    : other + " delivered a trade to us " + place + ".";
            case EventsWorld.EventKind.GiftResolved:
                return e.ViewerIsActor
                    ? "We sent a gift to " + other + "."
                    : other + " sent us a gift.";
            case EventsWorld.EventKind.ShipBuilt:
                return "A shipyard finished a ship " + place + ".";
            case EventsWorld.EventKind.MineResolved:
                return "A mining run delivered its load " + place + ".";
            case EventsWorld.EventKind.MineRefused:
            {
                string why = EventsWorld.MineRefusalReason(e);
                return "A mining run was turned away " + place + " and brought nothing home"
                       + (why == null ? "." : ": " + why + ".");
            }
            case EventsWorld.EventKind.MinePreempted:
                return e.ViewerIsActor
                    ? other + " needed its deposit " + place + ", so our mining run left early with what it had loaded."
                    : "We took back a mining slot " + place + " from " + other + "; their run left early with what it had loaded.";
            case EventsWorld.EventKind.FleetDispatched:
                return e.ViewerIsActor
                    ? "We sent an attack towards " + other + " " + place + "."
                    : other + " has sent an attack towards " + place.Replace("at ", "") + ".";
            case EventsWorld.EventKind.HaulResolved:
                return "A haul unloaded " + place + ".";
            case EventsWorld.EventKind.ConvoyDispatched:
                return "A convoy left for " + place.Replace("at ", "")
                       + (string.IsNullOrEmpty(e.CounterpartyTag) ? "." : ", bound for " + other + ".");
            case EventsWorld.EventKind.BuildQueued:
                return "A ship was put on the shipyard queue " + place + ".";
            case EventsWorld.EventKind.BuildExpired:
                return "A queued build was abandoned " + place + " without finishing.";
            case EventsWorld.EventKind.BuildCancelled:
                return "A queued build was cancelled " + place + " and its components refunded.";
            case EventsWorld.EventKind.BuildOverridden:
                return "A queued build " + place + " was replaced by another for the same role; "
                       + "the old one was refunded.";
            case EventsWorld.EventKind.PlayerAggression:
                return "A player opened fire on our station " + place + ".";
            case EventsWorld.EventKind.StationRefitReady:
                return "A station refit has all its components " + place + "; the station will be rebuilt to the new design.";
            default:
                return "This build does not recognise this event. The server is newer than the "
                       + "client.";
        }
    }

    /// <summary>Null when the kind carries no quantity worth a line of its own.</summary>
    private static string AmountLabel(EventsWorld.FactionEventRow e)
    {
        if (e.Amount == 0) return null;
        switch (e.Kind)
        {
            case EventsWorld.EventKind.RaidResolved:
            case EventsWorld.EventKind.ConvoyLooted:
                return "Cargo taken: " + UiText.Number(e.Amount) + " units";
            case EventsWorld.EventKind.TradeResolved:
                return "Settled: " + UiText.Credits(e.Amount);
            case EventsWorld.EventKind.GiftResolved:
                return "Gift: " + UiText.Credits(e.Amount);
            case EventsWorld.EventKind.ShipLost:
                return "Ships: " + e.Amount;
            case EventsWorld.EventKind.MineResolved:
            case EventsWorld.EventKind.HaulResolved:
                return "Delivered: " + UiText.Number(e.Amount) + " units";
            default:
                return null;
        }
    }

    /// <summary>
    /// What an event's ratio measured, named per kind. One "Strength: n%" line used to stand for
    /// three different things: how much of a raid ran, the share of a repelled raid's ships lost,
    /// and how much of a trade settled. Null for a kind whose ratio means nothing to show.
    /// </summary>
    private static string RatioLabel(EventsWorld.FactionEventRow e)
    {
        if (e.Ratio <= 0) return null;
        switch (e.Kind)
        {
            case EventsWorld.EventKind.RaidResolved:
            case EventsWorld.EventKind.NodeConquered:
                return "Raid completed: " + UiText.Percent(e.Ratio);
            case EventsWorld.EventKind.RaidRepelled:
                return "Attacking ships lost: " + UiText.Percent(e.Ratio);
            case EventsWorld.EventKind.TradeResolved:
                return "Trade completed: " + UiText.Percent(e.Ratio);
            default:
                return null;
        }
    }

    private static double NowSeconds()
    {
        return DateTime.UtcNow.Ticks / (double)TimeSpan.TicksPerSecond;
    }
}
