using System;
using System.Text;
using Factions.Wire;
using Sandbox;
using Sandbox.Graphics.GUI;
using VRage.Game;
using VRage.Utils;
using VRageMath;

namespace FactionsUI.Store;

/// <summary>
/// The Store window: what this faction's shop sells, and what is actually on sale right now.
///
/// <para>The lower table is the reason this window exists rather than being a second copy of the
/// Fleet one. A faction can hold shelf stock nothing in its list asked for — everything the managers
/// stocked before the player wrote a line, and anything left over after one is removed — and the
/// Fleet window cannot show it: its census counts unlisted stock, which subtracts exactly this out.
/// Before this window, no surface in the game showed a hull that was for sale.</para>
///
/// <para>Opened from a button on the Assets tab rather than taking a K-menu page of its own, for the
/// reason the retired standing-order window recorded: each added terminal page rescales the whole
/// vanilla tab-button row. See docs/client-plugin.md.</para>
///
/// <para>Draws over its opener rather than replacing it: <see cref="MyGuiScreenBase.CanHideOthers"/>
/// stays false. Data comes from <see cref="ShelfComponent"/> and its own subscription, never from
/// the Assets register — that cache stops refreshing the moment the player leaves the tab this
/// window was opened from.</para>
/// </summary>
internal sealed class ShelfScreen : FactionsWindow
{
    private const int LineColumns = 8;
    private const int CensusColumns = 4;

    /// <summary>The Fleet window's, which took it from the node window: these interior offsets are
    /// the ones confirmed in-game.</summary>
    private static readonly Vector2 WindowSize = FullSize;

    internal static ShelfScreen Instance { get; private set; }

    private MyGuiControlLabel _heading;
    private MyGuiControlLabel _status;
    private MyGuiControlLabel _sales;
    private MyGuiControlTable _lines;
    private MyGuiControlTable _census;
    private MyGuiControlButton _newLine;
    private MyGuiControlButton _remove;
    private MyGuiControlButton _pause;
    private MyGuiControlButton _targetUp;
    private MyGuiControlButton _targetDown;
    private MyGuiControlButton _stocking;
    private MyGuiControlButton _bankSales;

    private int _drawnRevision = -1;

    /// <summary>Id of the selected row, so a snapshot arriving while the player reads one does not
    /// move the selection out from under the action buttons. This window re-snapshots on a cadence
    /// rather than only on an edit, so that happens every few seconds rather than rarely.</summary>
    private string _selectedLineId;

    private ShelfScreen()
        : base(WindowSize)
    {
        RecreateControls(constructor: true);
    }

    /// <summary>Opens the window, or does nothing if it is already up. There is no key to retarget
    /// on — a faction has exactly one shelf.</summary>
    internal static void Open()
    {
        try
        {
            if (Instance != null) return;
            MyGuiSandbox.AddScreen(new ShelfScreen());
        }
        catch (Exception ex)
        {
            Plugin.Log("store window open failed: " + ex);
        }
    }

    public override string GetFriendlyName()
    {
        return "FactionsUI.ShelfScreen";
    }

    public override void LoadContent()
    {
        base.LoadContent();
        Instance = this;
        ShelfComponent component = ShelfComponent.Instance;
        if (component != null) component.SetStreaming(true);
    }

    public override void OnRemoved()
    {
        // The one hook every close path goes through, so the server's subscription is always
        // released. Guarded on still being the current window: SE defers both the removal and the
        // add, so a replaced window can be removed after its successor has already subscribed.
        if (Instance != this) { base.OnRemoved(); return; }

        ShelfComponent component = ShelfComponent.Instance;
        if (component != null) component.SetStreaming(false);
        Instance = null;
        base.OnRemoved();
    }

    // ---- Chrome -------------------------------------------------------------------------------

    public override void RecreateControls(bool constructor)
    {
        base.RecreateControls(constructor);
        AddCaption("Hull store");

        Vector2 topLeft = -WindowSize * 0.5f;
        float left = topLeft.X + LeftMargin;
        float top = topLeft.Y + ContentTop;

        _heading = new MyGuiControlLabel(
            new Vector2(left, top), null, "", null, 0.9f, "Blue",
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP);
        Controls.Add(_heading);

        // What the shop earned, beside the heading it belongs to (STO-2). Right-aligned so a long
        // faction heading and the sales never share a column.
        _sales = new MyGuiControlLabel(
            new Vector2(left + 0.86f, top + 0.008f), null, "", null, 0.7f, "Blue",
            MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_TOP);
        Controls.Add(_sales);

        // VisibleRowsCount, not Size.Y, decides how tall a table ends up: MyGuiControlTable's
        // RefreshInternals OVERWRITES Size.Y. Everything below a table is placed from its REAL size
        // afterwards, never from a matching constant.
        float linesTop = top + 0.04f;
        _lines = new MyGuiControlTable
        {
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Position = new Vector2(left, linesTop),
            Size = new Vector2(0.86f, 0f),
            Name = "ShelfLines",
            ColumnsCount = LineColumns,
            VisibleRowsCount = 7,
        };
        _lines.SetCustomColumnWidths(new float[LineColumns]
            { 0.07f, 0.25f, 0.10f, 0.12f, 0.08f, 0.09f, 0.10f, 0.19f });
        _lines.SetColumnName(0, new StringBuilder("Id"));
        _lines.SetColumnName(1, new StringBuilder("Design"));
        _lines.SetColumnName(2, new StringBuilder("Listed as"));
        _lines.SetColumnName(3, new StringBuilder("Price"));
        _lines.SetColumnName(4, new StringBuilder("On sale"));
        _lines.SetColumnName(5, new StringBuilder("Building"));
        _lines.SetColumnName(6, new StringBuilder("Keep on sale"));
        _lines.SetColumnName(7, new StringBuilder("State"));
        _lines.ItemSelected += OnLineSelected;
        Controls.Add(_lines);

        // Two rows of three rather than one row of six: a single row of button widths plus gaps has
        // to fit the window's INTERIOR, which is narrower than WindowSize.X.
        var buttonSize = new Vector2(0.16f, 0.04f);
        const float buttonGap = 0.17f;
        float buttonTop = linesTop + _lines.Size.Y + 0.015f;
        _newLine = AddActionButton(new Vector2(left, buttonTop), buttonSize, "New line...",
            "Add a store line: pick a design and say how many ships of it to keep on sale.",
            OnNewClicked);
        _remove = AddActionButton(new Vector2(left + buttonGap, buttonTop), buttonSize, "Remove",
            "Stop selling this design. Ships already on sale are handed back to your fleet over the "
            + "next few minutes rather than destroyed.",
            OnRemoveClicked);
        _pause = AddActionButton(new Vector2(left + buttonGap * 2f, buttonTop), buttonSize, "Pause",
            "Stop restocking this line. It keeps what it already holds on sale - pausing is not the "
            + "same as removing.",
            OnPauseClicked);
        _targetUp = AddActionButton(new Vector2(left, buttonTop + 0.05f), buttonSize, "Target +1",
            "Keep one more ship of this design on sale.",
            OnTargetUpClicked);
        _targetDown = AddActionButton(new Vector2(left + buttonGap, buttonTop + 0.05f), buttonSize,
            "Target -1",
            "Keep one fewer. The extra ship is handed back to your fleet over the next few minutes.",
            OnTargetDownClicked);
        _stocking = AddActionButton(new Vector2(left + buttonGap * 2f, buttonTop + 0.05f), buttonSize,
            "Stop restocking",
            "Stop your shipyards building anything for the Store. What is already on sale stays on sale. "
            + "Store builds already queued are cancelled within a few minutes, and the components "
            + "they had collected go back to the station.",
            OnStockingClicked);
        // A fourth column on the second row only: the row has room for it, and it belongs beside
        // restocking -- both decide what leaves the faction through a sale. Opens its own window
        // because the choice is per item, over a list far longer than this one.
        _bankSales = AddActionButton(new Vector2(left + buttonGap * 3f, buttonTop + 0.05f), buttonSize,
            "Bank sales...",
            "Choose which components, weapons, ammo and consumables the bank may buy from your "
            + "stations. Keep an item to stockpile it; the rest sells as before.",
            OnBankSalesClicked);

        float censusTop = buttonTop + 0.105f;
        AddSideLabel(new Vector2(left, censusTop), "On sale now");
        // Where the rest of what a faction sells is governed (STO-3): this window is hulls only.
        var goods = new MyGuiControlLabel(
            new Vector2(left + 0.86f, censusTop + 0.004f), null,
            "Goods: each station's Stock and Orders, and Bank sales", null, 0.65f, "Blue",
            MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_TOP);
        goods.SetToolTip("This window sells ships only. What a station sells and buys is set in its own "
                         + "window (Stock and Orders); what the central bank may buy from you is Bank sales.");
        Controls.Add(goods);

        _census = new MyGuiControlTable
        {
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Position = new Vector2(left, censusTop + 0.028f),
            Size = new Vector2(0.86f, 0f),
            Name = "ShelfCensus",
            ColumnsCount = CensusColumns,
            VisibleRowsCount = 5,
        };
        _census.SetCustomColumnWidths(new float[CensusColumns] { 0.40f, 0.15f, 0.12f, 0.33f });
        _census.SetColumnName(0, new StringBuilder("Design"));
        _census.SetColumnName(1, new StringBuilder("Price"));
        _census.SetColumnName(2, new StringBuilder("On sale"));
        _census.SetColumnName(3, new StringBuilder(""));
        Controls.Add(_census);

        // One line, with no room under the census for a second: a status longer than the window is
        // cut with an ellipsis and carried whole in the tooltip (SetStatus), rather than running
        // past the frame.
        _status = new MyGuiControlLabel(
            position: new Vector2(left, -topLeft.Y - 0.05f), text: "", textScale: 0.7f, font: "Blue",
            originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            isAutoEllipsisEnabled: true, maxWidth: 0.86f);
        Controls.Add(_status);

        _drawnRevision = -1;
    }

    private void AddSideLabel(Vector2 position, string text)
    {
        Controls.Add(new MyGuiControlLabel(
            position, null, text, null, 0.75f, "Blue",
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP));
    }

    private MyGuiControlButton AddActionButton(
        Vector2 position, Vector2 size, string text, string tooltip, Action<MyGuiControlButton> onClick)
    {
        var button = new MyGuiControlButton(
            position: position,
            visualStyle: MyGuiControlButtonStyleEnum.Rectangular,
            size: size,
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
        ShelfComponent component = ShelfComponent.Instance;
        if (component != null)
        {
            // Retried every frame rather than only on open: a window opened before the uplink was
            // granted would otherwise stay blank until it was reopened.
            component.SetStreaming(true);
            if (_drawnRevision != component.Revision) Rebuild(component);
            else RefreshStatus(component);
        }
        return base.Draw();
    }

    private void Rebuild(ShelfComponent component)
    {
        _drawnRevision = component.Revision;

        if (!ShelfComponent.Available)
        {
            WriteUnavailable("This server does not offer the Store window to the client.");
            return;
        }
        if (!component.HasSnapshot)
        {
            WriteUnavailable("Waiting for the server...");
            return;
        }
        if (string.IsNullOrEmpty(component.FactionTag))
        {
            WriteUnavailable(Viewer.NoFactionText);
            return;
        }

        _heading.Text = "[" + component.FactionTag + "]  " + component.Lines.Count
                        + "/" + component.Cap + " store lines"
                        + (component.StockingOff ? "   -   RESTOCKING OFF" : "");
        // Every snapshot rebuilds both tables; neither may throw the player back to row 0.
        TableRows.PreservingScroll(_lines, () => RebuildLines(component));
        TableRows.PreservingScroll(_census, () => RebuildCensus(component));
        WriteSales(component);
        RefreshButtons();
        RefreshStatus(component);
    }

    /// <summary>Every state where there is nothing to show. One path, so no half-populated table can
    /// survive any of them.</summary>
    private void WriteUnavailable(string message)
    {
        if (_heading != null) _heading.Text = "Store";
        if (_lines != null) _lines.Clear();
        if (_census != null) _census.Clear();
        if (_sales != null) { _sales.Text = ""; _sales.SetToolTip((string)null); }
        _selectedLineId = null;
        SetButtonsEnabled(false);
        SetStatus(message);
    }

    private void RebuildLines(ShelfComponent component)
    {
        _lines.Clear();
        for (int i = 0; i < component.Lines.Count; i++)
        {
            WireShelfLine l = component.Lines[i];
            var row = new MyGuiControlTable.Row(l);
            row.AddCell(new MyGuiControlTable.Cell(l.Id ?? ""));
            row.AddCell(new MyGuiControlTable.Cell(Factions.Wire.UiText.Design(null, l.PrefabId ?? ""), null, "Design id " + l.PrefabId));
            row.AddCell(new MyGuiControlTable.Cell(string.IsNullOrEmpty(l.Role) ? "?" : Factions.Wire.UiText.Role(l.Role), null,
                "The kind of ship players see it listed as in the store."));
            row.AddCell(PriceCell(l.UnitPrice));
            row.AddCell(new MyGuiControlTable.Cell(l.OnSale.ToString()));
            row.AddCell(new MyGuiControlTable.Cell(l.Building.ToString()));
            row.AddCell(new MyGuiControlTable.Cell(l.TargetCount.ToString()));
            string state = StateColumn(l);
            row.AddCell(new MyGuiControlTable.Cell(state, null, state));
            _lines.Add(row);
        }
        RestoreSelection();
    }

    private void RebuildCensus(ShelfComponent component)
    {
        _census.Clear();
        for (int i = 0; i < component.Census.Count; i++)
        {
            WireShelfCensusRow c = component.Census[i];
            var row = new MyGuiControlTable.Row(c);
            row.AddCell(new MyGuiControlTable.Cell(Factions.Wire.UiText.Design(null, c.PrefabId ?? ""), null, "Design id " + c.PrefabId));
            row.AddCell(PriceCell(c.UnitPrice));
            row.AddCell(new MyGuiControlTable.Cell(c.OnSale.ToString()));
            // The marker is the point of this table: stock nothing named is what the shop is holding
            // that the player never asked for, and it is invisible everywhere else.
            row.AddCell(new MyGuiControlTable.Cell(
                c.Unlined ? "no store line" : "", null,
                c.Unlined ? "No store line asks for this design. It is handed back to your fleet over the next few minutes." : null));
            _census.Add(row);
        }
    }

    private const string PriceTip =
        "The list price the store row asks. SE takes off the reputation discount it gives a buyer "
        + "on good terms with your faction, so a friend pays less.";

    /// <summary>The list price, or a dash from a server that predates it (zero on the wire).</summary>
    private static MyGuiControlTable.Cell PriceCell(long price)
    {
        return new MyGuiControlTable.Cell(price > 0 ? Factions.Wire.UiText.Credits(price) : "-", null, PriceTip);
    }

    /// <summary>The sales line: what the shop and the bank paid into the treasury, today and over
    /// the last week, with the split by channel in the tooltip. Counted against the server's day.</summary>
    private void WriteSales(ShelfComponent component)
    {
        if (_sales == null) return;
        long today = component.SalesTotal(SalesIn, 1);
        long week = component.SalesTotal(SalesIn, 7);
        _sales.Text = "Paid in: today " + Factions.Wire.UiText.Credits(today)
                      + ", 7 days " + Factions.Wire.UiText.Credits(week);
        _sales.SetToolTip("Last 7 days, paid into the treasury: hulls "
            + Factions.Wire.UiText.Credits(component.SalesTotal(d => d.Hulls, 7))
            + ", goods " + Factions.Wire.UiText.Credits(component.SalesTotal(d => d.Goods, 7))
            + ", bank " + Factions.Wire.UiText.Credits(component.SalesTotal(d => d.Bank, 7))
            + ". Paid out for goods players sold to your stations: "
            + Factions.Wire.UiText.Credits(component.SalesTotal(d => d.GoodsBought, 7))
            + ". Days are UTC.");
    }

    private static long SalesIn(WireSalesDay d)
    {
        return d.Hulls + d.Goods + d.Bank;
    }

    /// <summary>Derived here from the counts the snapshot carries rather than sent as a rendered
    /// string: the server already sends every number it is made of, and a sentence on the wire would
    /// be a second place the rule lives.</summary>
    private static string StateColumn(WireShelfLine l)
    {
        if (l.Paused) return "paused";
        if (!string.IsNullOrEmpty(l.BlockedReason)) return "blocked: " + BlockedText(l.BlockedReason);
        if (l.Building > 0) return "building " + l.Building;
        if (l.OnSale >= l.TargetCount) return "at target";
        return "short " + (l.TargetCount - l.OnSale);
    }

    /// <summary>The manager's reason tokens, in words. Each wants a different fix, which is why they
    /// are not collapsed into one "blocked".</summary>
    private static string BlockedText(string reason)
    {
        switch (reason)
        {
            case "unclassed":  return "no cargo, guns or drills - nothing can class it";
            case "route":      return "no shipyard it can fly out of";
            case "unsellable": return "no station of yours could offer it";
            default:           return reason;
        }
    }

    private void RefreshButtons()
    {
        bool selected = _selectedLineId != null;
        SetButtonsEnabled(selected);

        if (_pause != null)
        {
            WireShelfLine? line = SelectedLine();
            _pause.Text = line.HasValue && line.Value.Paused ? "Resume" : "Pause";
        }
        ShelfComponent component = ShelfComponent.Instance;
        if (_stocking != null && component != null)
            _stocking.Text = component.StockingOff ? "Resume restocking" : "Stop restocking";
    }

    /// <summary><paramref name="enabled"/> gates the four actions that act on the selected row.
    /// "New line...", the stocking switch and "Bank sales..." are deliberately outside it — none needs a selection
    /// — and are gated on the feature being granted.</summary>
    private void SetButtonsEnabled(bool enabled)
    {
        if (_pause != null) _pause.Enabled = enabled;
        if (_remove != null) _remove.Enabled = enabled;
        if (_targetUp != null) _targetUp.Enabled = enabled;
        if (_targetDown != null) _targetDown.Enabled = enabled;
        if (_newLine != null) _newLine.Enabled = ShelfComponent.Available;
        if (_stocking != null) _stocking.Enabled = ShelfComponent.Available;
        if (_bankSales != null) _bankSales.Enabled = ShelfComponent.Available;
        Viewer.GateCommand(_pause);
        Viewer.GateCommand(_remove);
        Viewer.GateCommand(_targetUp);
        Viewer.GateCommand(_targetDown);
        Viewer.GateCommand(_newLine);
        Viewer.GateCommand(_stocking);
    }

    private void RefreshStatus(ShelfComponent component)
    {
        if (_status == null) return;

        // A command's reply outranks the age line while it is fresh: it is the only place a refusal
        // is ever shown.
        if (!string.IsNullOrEmpty(component.LastCommandMessage)
            && (DateTime.UtcNow - component.LastCommandUtc).TotalSeconds
               < ShelfComponent.CommandMessageSeconds)
        {
            SetStatus(OneLine(PlaceNames.InText(component.LastCommandMessage)));
            return;
        }

        int age = (int)Math.Max(0, (DateTime.UtcNow - component.LastSnapshotUtc).TotalSeconds);
        if (component.StockingOff)
        {
            SetStatus("Restocking is off: nothing is built for the Store   -   updated " + Factions.Wire.UiText.Ago(age),
                      "Restocking is off: nothing is built for the Store. What is listed stays listed.");
            return;
        }
        if (component.Lines.Count == 0)
            SetStatus("No store lines: Factions picks what your Store sells   -   updated " + Factions.Wire.UiText.Ago(age),
                      "No store lines: Factions picks what your Store sells. Add one and it becomes the "
                      + "only thing that does.");
        else
            SetStatus("Your store lines alone stock the Store   -   updated " + Factions.Wire.UiText.Ago(age),
                      "Your store lines are the only thing that stocks the Store. A ship your fleet uses is never "
                      + "on sale.");
    }

    /// <summary>The status line and its tooltip. The tooltip carries the whole text, or the longer
    /// explanation the line is short for, because the line itself ellipses at the window's width.</summary>
    private void SetStatus(string text, string tooltip = null)
    {
        if (_status == null) return;
        _status.Text = text ?? "";
        _status.SetToolTip(string.IsNullOrEmpty(tooltip) ? (string.IsNullOrEmpty(text) ? null : text) : tooltip);
    }

    // ---- Actions ------------------------------------------------------------------------------

    private WireShelfLine? SelectedLine()
    {
        MyGuiControlTable.Row row = _lines != null ? _lines.SelectedRow : null;
        if (row == null || !(row.UserData is WireShelfLine)) return null;
        return (WireShelfLine)row.UserData;
    }

    private void RestoreSelection()
    {
        if (string.IsNullOrEmpty(_selectedLineId)) return;
        for (int i = 0; i < _lines.RowsCount; i++)
        {
            if (!(_lines.GetRow(i).UserData is WireShelfLine)) continue;
            var line = (WireShelfLine)_lines.GetRow(i).UserData;
            if (!string.Equals(line.Id, _selectedLineId, StringComparison.Ordinal)) continue;
            _lines.SelectedRowIndex = i;
            return;
        }
        // Removed while it was selected.
        _selectedLineId = null;
    }

    private void OnLineSelected(MyGuiControlTable table, MyGuiControlTable.EventArgs args)
    {
        MyGuiControlTable.Row row = table.SelectedRow;
        _selectedLineId = row != null && row.UserData is WireShelfLine
            ? ((WireShelfLine)row.UserData).Id
            : null;
        RefreshButtons();
    }

    private void OnNewClicked(MyGuiControlButton button)
    {
        // The hull pick-list is the Fleet window's, which arrives once per doctrine subscribe. The
        // dialog says so itself when it is not there yet; this button does not gate on it, because
        // gating would make a missing list indistinguishable from a dead button.
        NewShelfLineScreen.Open();
    }

    private void OnPauseClicked(MyGuiControlButton button)
    {
        WireShelfLine? line = SelectedLine();
        if (!line.HasValue) return;
        Send(line.Value.Paused ? WireShelfCommand.Resume : WireShelfCommand.Pause, 0);
    }

    private void OnRemoveClicked(MyGuiControlButton button)
    {
        Send(WireShelfCommand.Remove, 0);
    }

    /// <summary>Target is set absolutely server-side, so a relative button reads the current target
    /// off the row it is acting on. A negative target is refused there.</summary>
    private void OnTargetUpClicked(MyGuiControlButton button)
    {
        SendTargetDelta(1);
    }

    private void OnTargetDownClicked(MyGuiControlButton button)
    {
        SendTargetDelta(-1);
    }

    private void SendTargetDelta(int delta)
    {
        WireShelfLine? line = SelectedLine();
        if (!line.HasValue) return;
        Send(WireShelfCommand.SetTarget, line.Value.TargetCount + delta);
    }

    /// <summary>Shop-wide, so it carries no line id and works with nothing selected.</summary>
    private void OnStockingClicked(MyGuiControlButton button)
    {
        ShelfComponent component = ShelfComponent.Instance;
        if (component == null) return;
        component.SendCommand(
            component.StockingOff ? WireShelfCommand.StockingOn : WireShelfCommand.StockingOff, "", 0);
    }

    private void OnBankSalesClicked(MyGuiControlButton button)
    {
        BankSalesScreen.Open();
    }

    private void Send(WireShelfCommand command, int value)
    {
        ShelfComponent component = ShelfComponent.Instance;
        if (component == null || string.IsNullOrEmpty(_selectedLineId)) return;
        component.SendCommand(command, _selectedLineId, value);
    }

    /// <summary>The runtime's replies are written for chat and can carry newlines; the status line is
    /// a single <see cref="MyGuiControlLabel"/>.</summary>
    private static string OneLine(string text)
    {
        return text.Replace("\r", " ").Replace("\n", " ").Trim();
    }
}
