using System;
using System.Text;
using Factions.Wire;
using Sandbox;
using Sandbox.Graphics.GUI;
using VRage.Game;
using VRage.Utils;
using VRageMath;

namespace FactionsUI.Fleet;

/// <summary>
/// The Fleet window: what this faction's fleet is made of, what it is waiting on, and what it
/// actually owns.
///
/// <para>While the doctrine is non-empty it is the only thing that builds FLEET hulls for a player
/// faction, and a role with no line is not built at all (docs/fleet-doctrine-plan.md). That makes
/// the two tables under the doctrine load-bearing rather than decorative: <b>Waiting on hulls</b> is
/// the work no line answers — the silence the ceiling produces, made visible — and <b>Owned hulls</b>
/// is every hull the faction holds, so stock nothing names is visible as stock rather than only as
/// an absence from the list above.</para>
///
/// <para>Opened from a button on the Assets tab rather than taking a K-menu page of its own, for the
/// reason the retired standing-order window recorded: each added terminal page rescales the whole
/// vanilla tab-button row. See docs/client-plugin.md.</para>
///
/// <para>Draws over its opener rather than replacing it: <see cref="MyGuiScreenBase.CanHideOthers"/>
/// stays false, so the terminal is still behind it when it closes. Data comes from
/// <see cref="FleetDoctrineComponent"/> and its own subscription, never from the Assets register —
/// that cache stops refreshing the moment the player leaves the tab this window was opened
/// from.</para>
/// </summary>
internal sealed class FleetDoctrineScreen : FactionsWindow
{
    private const int LineColumns = 10;
    private const int PressureColumns = 3;
    private const int CensusColumns = 4;

    /// <summary>Deliberately the retired standing-order window's, which took it from
    /// <see cref="Nodes.NodeDetailScreen"/>: these interior offsets are the ones confirmed in-game,
    /// and the one window that invented its own put a button outside its own frame.</summary>
    private static readonly Vector2 WindowSize = FullSize;

    internal static FleetDoctrineScreen Instance { get; private set; }

    private MyGuiControlLabel _heading;
    private MyGuiControlLabel _status;
    private readonly StatusLine _line = new StatusLine();
    private readonly StatusWriter _statusWriter = new StatusWriter();
    /// <summary>Why the window cannot show a doctrine, or null; the status line says it in place of
    /// the idle line (FAC-571, audit PRD-1).</summary>
    private string _blocked;
    private MyGuiControlTable _lines;
    private MyGuiControlTable _pressure;
    private MyGuiControlTable _census;
    private MyGuiControlLabel _censusCaption;
    private MyGuiControlButton _newLine;
    private MyGuiControlButton _remove;
    private MyGuiControlButton _priorityUp;
    private MyGuiControlButton _priorityDown;
    private MyGuiControlButton _pause;
    private MyGuiControlButton _targetUp;
    private MyGuiControlButton _targetDown;
    private MyGuiControlButton _tactics;
    private MyGuiControlButton _rosters;
    private MyGuiControlButton _refits;
    private MyGuiControlButton _decommission;
    private MyGuiControlButton _showYard;
    /// <summary>The census row's prefab, held across rebuilds as the line selection is.</summary>
    private string _selectedCensusId;

    private int _drawnRevision = -1;

    /// <summary>Id of the selected row, so a snapshot arriving while the player reads one does not
    /// move the selection out from under the action buttons. This window re-snapshots on a cadence
    /// rather than only on an edit, so that happens every few seconds rather than rarely.</summary>
    private string _selectedLineId;

    private FleetDoctrineScreen()
        : base(WindowSize)
    {
        RecreateControls(constructor: true);
    }

    /// <summary>Opens the window, or does nothing if it is already up. There is no key to retarget
    /// on — a faction has exactly one doctrine.</summary>
    internal static void Open()
    {
        try
        {
            if (Instance != null) return;
            MyGuiSandbox.AddScreen(new FleetDoctrineScreen());
        }
        catch (Exception ex)
        {
            Plugin.Log("fleet window open failed: " + ex);
        }
    }

    public override string GetFriendlyName()
    {
        return "FactionsUI.FleetDoctrineScreen";
    }

    public override void LoadContent()
    {
        base.LoadContent();
        Instance = this;
        FleetDoctrineComponent component = FleetDoctrineComponent.Instance;
        if (component != null) component.SetStreaming(true);
    }

    public override void OnRemoved()
    {
        // The one hook every close path goes through, so the server's subscription is always
        // released. Guarded on still being the current window for the reason the node window
        // records: SE defers both the removal and the add, so a replaced window can be removed after
        // its successor has already subscribed.
        if (Instance != this) { base.OnRemoved(); return; }

        FleetDoctrineComponent component = FleetDoctrineComponent.Instance;
        if (component != null) component.SetStreaming(false);
        Instance = null;
        base.OnRemoved();
    }

    // ---- Chrome -------------------------------------------------------------------------------

    public override void RecreateControls(bool constructor)
    {
        base.RecreateControls(constructor);
        AddCaption("Fleet");

        Vector2 topLeft = -WindowSize * 0.5f;
        float left = topLeft.X + LeftMargin;
        float top = topLeft.Y + ContentTop;

        _heading = new MyGuiControlLabel(
            new Vector2(left, top), null, "", null, 0.9f, "Blue",
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP);
        Controls.Add(_heading);

        // On the heading's row, at its right end: the one place left in this window that moves
        // nothing below it. Opening a map is not a command, so it is not role-gated.
        var yardSize = new Vector2(0.18f, 0.035f);
        _showYard = new MyGuiControlButton(
            position: new Vector2(-topLeft.X - 0.02f - yardSize.X, top - 0.005f),
            visualStyle: MyGuiControlButtonStyleEnum.Rectangular,
            size: yardSize,
            originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            toolTip: "Open the map on the shipyard building the selected line's ships.",
            text: new StringBuilder("Show yard on map"),
            textScale: 0.7f,
            onButtonClick: _ => ShowYardOnMap())
        {
            Enabled = false,
        };
        Controls.Add(_showYard);

        // Beside it, for the same reason: the heading row moves nothing below it.
        var rostersSize = new Vector2(0.14f, 0.035f);
        _rosters = new MyGuiControlButton(
            position: new Vector2(-topLeft.X - 0.03f - yardSize.X - rostersSize.X, top - 0.005f),
            visualStyle: MyGuiControlButtonStyleEnum.Rectangular,
            size: rostersSize,
            originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            toolTip: "Squadron rosters: named squadrons with a duty, a composition and the ships that "
                     + "fill them. A roster keeps its ships for its duty and builds what it is short of.",
            text: new StringBuilder("Rosters..."),
            textScale: 0.7f,
            onButtonClick: _ => RostersScreen.Open())
        {
            Enabled = false,
        };
        Controls.Add(_rosters);

        // VisibleRowsCount, not Size.Y, decides how tall a table ends up: MyGuiControlTable's
        // RefreshInternals OVERWRITES Size.Y with RowHeight * (VisibleRowsCount + 1) plus its
        // texture minimum. Everything below a table is therefore placed from its REAL size
        // afterwards, never from a matching constant.
        float linesTop = top + 0.04f;
        _lines = new MyGuiControlTable
        {
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Position = new Vector2(left, linesTop),
            Size = new Vector2(0.86f, 0f),
            Name = "FleetDoctrineLines",
            ColumnsCount = LineColumns,
            VisibleRowsCount = 6,
        };
        // State carries the blocking reason ("blocked: cannot fly from ...") and was the narrowest
        // text column; Pri holds a one-digit number and Hull a prefab id that also sits in its cell
        // tooltip, so they give it 0.05 (FAC-571, audit PRD-20). The full state is the cell tooltip.
        _lines.SetCustomColumnWidths(new float[LineColumns]
            { 0.07f, 0.10f, 0.20f, 0.07f, 0.08f, 0.09f, 0.08f, 0.08f, 0.09f, 0.14f });
        _lines.SetColumnName(0, new StringBuilder("Priority"));
        _lines.SetColumnName(1, new StringBuilder("Roles"));
        _lines.SetColumnName(2, new StringBuilder("Design"));
        _lines.SetColumnName(3, new StringBuilder("Have"));
        _lines.SetColumnName(4, new StringBuilder("Flying"));
        _lines.SetColumnName(5, new StringBuilder("At once"));
        _lines.SetColumnName(6, new StringBuilder("Repair"));
        _lines.SetColumnName(7, new StringBuilder("Target"));
        _lines.SetColumnName(8, new StringBuilder("Built at"));
        _lines.SetColumnName(9, new StringBuilder("State"));
        _lines.ItemSelected += OnLineSelected;
        Controls.Add(_lines);

        // Two rows of four rather than one row of seven: a single row of button widths plus gaps has
        // to fit the window's INTERIOR, which is narrower than WindowSize.X.
        var buttonSize = new Vector2(0.16f, 0.04f);
        const float buttonGap = 0.17f;
        float buttonTop = linesTop + _lines.Size.Y + 0.015f;
        _newLine = AddActionButton(new Vector2(left, buttonTop), buttonSize, "New line...",
            "Add a line: one design, and how many ships of it your faction should own. For a single "
            + "ship built once, use New build... in a shipyard's node window instead.",
            OnNewClicked);
        _remove = AddActionButton(new Vector2(left + buttonGap, buttonTop), buttonSize, "Remove",
            "Delete this line. With no lines left your faction builds no fleet ships.",
            OnRemoveClicked);
        _priorityUp = AddActionButton(new Vector2(left + buttonGap * 2f, buttonTop), buttonSize, "Priority +1",
            "Raise this line. Higher priority is evaluated first and wins a shipyard two lines both want.",
            OnPriorityUpClicked);
        _priorityDown = AddActionButton(new Vector2(left + buttonGap * 3f, buttonTop), buttonSize, "Priority -1",
            "Lower this line against the others.",
            OnPriorityDownClicked);
        _pause = AddActionButton(new Vector2(left, buttonTop + 0.05f), buttonSize, "Pause",
            "Stop evaluating this line. It keeps its place and priority, and stops answering demand for "
            + "the roles its design fits - the work then shows under Waiting for ships.",
            OnPauseClicked);
        _targetUp = AddActionButton(new Vector2(left + buttonGap, buttonTop + 0.05f), buttonSize, "Target +1",
            "Own one more ship of this design. The target is a ceiling as well as a floor: nothing builds "
            + "past it however much work is waiting.",
            OnTargetUpClicked);
        _targetDown = AddActionButton(new Vector2(left + buttonGap * 2f, buttonTop + 0.05f), buttonSize,
            "Target -1",
            "Own one fewer. Lowering it scraps nothing - it stops replacing losses.",
            OnTargetDownClicked);
        _tactics = AddActionButton(new Vector2(left + buttonGap * 3f, buttonTop + 0.05f), buttonSize,
            "Tactics...",
            "What your ships have learned about fighting each opponent: the tactic they lean to, how "
            + "sure they are, and the fights they learned it from.",
            OnTacticsClicked);
        _refits = AddActionButton(new Vector2(left + buttonGap * 4f, buttonTop), buttonSize, "Refits...",
            "Ships on an older version of their design, and refitting them to the latest a few at a "
            + "time on the repair queue.",
            OnRefitsClicked);
        _decommission = AddActionButton(new Vector2(left + buttonGap * 4f, buttonTop + 0.05f), buttonSize,
            "Decommission...",
            "Dismantle every ship of the design selected under Owned ships, every version: parked, for sale "
            + "in the Store and in repair or refit now, and the ones flying when they come home. Their "
            + "components go to the node that holds each, and any doctrine or Store line naming it is removed. "
            + "Cannot be undone.",
            OnDecommissionClicked);

        float sideTop = buttonTop + 0.105f;
        const float sideWidth = 0.42f;
        float rightLeft = left + sideWidth + 0.02f;

        AddSideLabel(new Vector2(left, sideTop), "Waiting for ships (no line)");
        _censusCaption = AddSideLabel(new Vector2(rightLeft, sideTop), "Owned ships");

        float sideTableTop = sideTop + 0.028f;
        _pressure = new MyGuiControlTable
        {
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Position = new Vector2(left, sideTableTop),
            Size = new Vector2(sideWidth, 0f),
            Name = "FleetDoctrinePressure",
            ColumnsCount = PressureColumns,
            VisibleRowsCount = 4,
        };
        _pressure.SetCustomColumnWidths(new float[PressureColumns] { 0.25f, 0.45f, 0.30f });
        _pressure.SetColumnName(0, new StringBuilder("Role"));
        _pressure.SetColumnName(1, new StringBuilder("Node"));
        _pressure.SetColumnName(2, new StringBuilder("Waiting"));
        Controls.Add(_pressure);

        _census = new MyGuiControlTable
        {
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Position = new Vector2(rightLeft, sideTableTop),
            Size = new Vector2(sideWidth, 0f),
            Name = "FleetDoctrineCensus",
            ColumnsCount = CensusColumns,
            VisibleRowsCount = 4,
        };
        _census.SetCustomColumnWidths(new float[CensusColumns] { 0.43f, 0.19f, 0.19f, 0.19f });
        _census.SetColumnName(0, new StringBuilder("Design"));
        _census.SetColumnName(1, new StringBuilder("Parked"));
        _census.SetColumnName(2, new StringBuilder("Flying"));
        _census.SetColumnName(3, new StringBuilder("Repair"));
        _census.ItemSelected += OnCensusSelected;
        Controls.Add(_census);

        _status = NewStatusLabel(left);
        Controls.Add(_status);

        _drawnRevision = -1;
    }

    private MyGuiControlLabel AddSideLabel(Vector2 position, string text)
    {
        var label = new MyGuiControlLabel(
            position, null, text, null, 0.75f, "Blue",
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP);
        Controls.Add(label);
        return label;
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
        FleetDoctrineComponent component = FleetDoctrineComponent.Instance;
        if (component != null)
        {
            // Retried every frame rather than only on open: a window opened before the uplink was
            // granted would otherwise stay blank until it was reopened.
            component.SetStreaming(true);
            if (_drawnRevision != component.Revision) Rebuild(component);
            RefreshStatus(component);
        }
        return base.Draw();
    }

    private void Rebuild(FleetDoctrineComponent component)
    {
        _drawnRevision = component.Revision;
        _blocked = null;

        if (!FleetDoctrineComponent.Available)
        {
            WriteUnavailable("This server does not offer the fleet doctrine to the client.");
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
                        + "/" + component.Cap + " doctrine lines";
        // Every snapshot rebuilds all three tables; none may throw the player back to row 0.
        TableRows.PreservingScroll(_lines, () => RebuildLines(component));
        TableRows.PreservingScroll(_pressure, () => RebuildPressure(component));
        TableRows.PreservingScroll(_census, () => RebuildCensus(component));
        RefreshButtons();
    }

    /// <summary>Every state where there is nothing to show. One path, so no half-populated table can
    /// survive any of them.</summary>
    private void WriteUnavailable(string message)
    {
        if (_heading != null) _heading.Text = "Fleet";
        if (_lines != null) _lines.Clear();
        if (_pressure != null) _pressure.Clear();
        if (_census != null) _census.Clear();
        _selectedLineId = null;
        SetButtonsEnabled(false);
        if (_showYard != null) _showYard.Enabled = false;
        _blocked = message;
    }

    private void RebuildLines(FleetDoctrineComponent component)
    {
        _lines.Clear();
        for (int i = 0; i < component.Lines.Count; i++)
        {
            WireDoctrineLine l = component.Lines[i];
            var row = new MyGuiControlTable.Row(l);
            row.AddCell(new MyGuiControlTable.Cell(l.Priority.ToString()));
            string fits = RoleWords(l.Fits);
            row.AddCell(new MyGuiControlTable.Cell(fits, null,
                string.IsNullOrEmpty(fits) ? "Its design fits no build role." : "Answers demand for " + fits + "."));
            row.AddCell(new MyGuiControlTable.Cell(UiText.Design(null, l.PrefabId ?? ""), null, "Design id " + l.PrefabId));
            row.AddCell(new MyGuiControlTable.Cell(l.Have.ToString()));
            row.AddCell(new MyGuiControlTable.Cell(l.Flying.ToString()));
            // "1/2": queued against the at-once limit set when the line was added, which is shown
            // nowhere else (PRD-12).
            row.AddCell(new MyGuiControlTable.Cell(l.Building + "/" + Math.Max(1, l.MaxConcurrent), null,
                l.Building + " of this design queued in scope, by anyone. This line places at most "
                + Math.Max(1, l.MaxConcurrent) + " at once (set when the line was added)."));
            row.AddCell(RepairCell(l.RepairWaiting, l.Repairing));
            row.AddCell(new MyGuiControlTable.Cell(l.TargetCount.ToString()));
            row.AddCell(new MyGuiControlTable.Cell(ScopeColumn(l)));
            string state = StateColumn(l);
            row.AddCell(new MyGuiControlTable.Cell(state, null, state));
            _lines.Add(row);
        }
        RestoreSelection();
    }

    private void RebuildPressure(FleetDoctrineComponent component)
    {
        _pressure.Clear();
        for (int i = 0; i < component.Unlined.Count; i++)
        {
            WireDoctrinePressureRow p = component.Unlined[i];
            var row = new MyGuiControlTable.Row(p);
            row.AddCell(new MyGuiControlTable.Cell(UiText.Role(p.Role ?? "")));
            row.AddCell(new MyGuiControlTable.Cell(NodeLabel(p.NodeId, p.NodeName), null, UiText.PlaceTip(p.NodeId)));
            row.AddCell(new MyGuiControlTable.Cell(p.Demands.ToString(), null,
                "Requests for a ship of this role at this node that no line answers."));
            _pressure.Add(row);
        }
    }

    private void RebuildCensus(FleetDoctrineComponent component)
    {
        _census.Clear();
        int waiting = 0, repairing = 0;
        for (int i = 0; i < component.Census.Count; i++)
        {
            WireFleetCensusRow c = component.Census[i];
            bool lined = AnyLineNames(component, c.PrefabId);
            var row = new MyGuiControlTable.Row(c);
            // The marker is the point of this table: a hull nothing names is stock the doctrine did
            // not ask for, and is invisible in the list above by definition.
            string design = UiText.Design(null, c.PrefabId ?? "");
            string hull = lined ? design : design + "  <- no line";
            row.AddCell(new MyGuiControlTable.Cell(hull, null, "Design id " + c.PrefabId));
            row.AddCell(new MyGuiControlTable.Cell(c.Parked.ToString()));
            row.AddCell(new MyGuiControlTable.Cell(c.Flying.ToString()));
            row.AddCell(RepairCell(c.RepairWaiting, c.Repairing));
            _census.Add(row);
            if (_selectedCensusId != null
                && string.Equals(c.PrefabId, _selectedCensusId, StringComparison.OrdinalIgnoreCase))
                _census.SelectedRowIndex = _census.RowsCount - 1;
            waiting += c.RepairWaiting;
            repairing += c.Repairing;
        }
        if (_selectedCensusId != null && !SelectedCensus().HasValue) _selectedCensusId = null;
        RefreshButtons();
        if (_censusCaption != null)
            _censusCaption.Text = waiting + repairing == 0
                ? "Owned ships"
                : "Owned ships  -  " + (waiting + repairing) + " in repair, " + waiting + " waiting for parts";
    }

    /// <summary>Hulls in the yard: counted in a line's Have, not flying, and not destroyed. The split
    /// is in the tooltip because the column is narrow.</summary>
    private static MyGuiControlTable.Cell RepairCell(int waiting, int repairing)
    {
        int total = waiting + repairing;
        return new MyGuiControlTable.Cell(total == 0 ? "-" : total.ToString(), null,
            total == 0
                ? "No ship of this design is in repair."
                : waiting + " waiting for parts, " + repairing + " with parts in and being repaired. "
                  + "Ships in repair count toward a line's Have, so it does not build their replacements.");
    }

    /// <summary>"Raid/AttackRun" as "Raid/Attack run".</summary>
    private static string RoleWords(string fits)
    {
        if (string.IsNullOrEmpty(fits)) return "";
        string[] parts = fits.Split('/');
        for (int i = 0; i < parts.Length; i++) parts[i] = UiText.Role(parts[i]);
        return string.Join("/", parts);
    }

    private static bool AnyLineNames(FleetDoctrineComponent component, string prefabId)
    {
        if (string.IsNullOrEmpty(prefabId)) return false;
        for (int i = 0; i < component.Lines.Count; i++)
            if (string.Equals(component.Lines[i].PrefabId, prefabId, StringComparison.OrdinalIgnoreCase))
                return true;
        return false;
    }

    private static string NodeLabel(string nodeId, string nodeName)
    {
        return UiText.Place(nodeName, nodeId);
    }

    private static string ScopeColumn(WireDoctrineLine l)
    {
        if (string.IsNullOrEmpty(l.ScopeNodeId)) return "any shipyard";
        return UiText.Place(l.ScopeNodeName, l.ScopeNodeId);
    }

    /// <summary>Derived here from the counts the snapshot carries rather than sent as a rendered
    /// string: the server already sends every number it is made of, and a sentence on the wire would
    /// be a second place the rule lives.</summary>
    private static string StateColumn(WireDoctrineLine l)
    {
        string state;
        if (l.Paused) state = "paused";
        else if (l.Banned) state = "blocked: banned on this server";
        else if (l.OverCeiling) state = "blocked: over this server's performance limit";
        else if (l.RouteBlocked)
            state = "blocked: cannot fly from "
                    + (string.IsNullOrEmpty(l.ScopeNodeId) ? "any shipyard" : ScopeColumn(l));
        else if (l.Building > 0) state = CampaignText.BuildingAt(l.Building, l.BuildNodeName, l.BuildNodeId, l.BuildYards);
        else if (l.Have >= l.TargetCount) state = "at target";
        else state = "short " + (l.TargetCount - l.Have);

        // Pressure rides on every state, including "at target": a line at its target with work
        // waiting is exactly the ceiling this design chose, and the only place a player sees it.
        if (l.Pressure > 0) state += "  -  " + l.Pressure + " waiting";
        return state;
    }

    private void RefreshButtons()
    {
        bool selected = _selectedLineId != null;
        SetButtonsEnabled(selected);
        if (_pause == null) return;
        WireDoctrineLine? line = SelectedLine();
        _pause.Text = line.HasValue && line.Value.Paused ? "Resume" : "Pause";
        if (_showYard != null)
            _showYard.Enabled = line.HasValue && !string.IsNullOrEmpty(line.Value.BuildNodeId) && Map.MapLinks.Available;
    }

    private void ShowYardOnMap()
    {
        WireDoctrineLine? line = SelectedLine();
        if (!line.HasValue || string.IsNullOrEmpty(line.Value.BuildNodeId)) return;
        Map.MapLinks.ShowNode(line.Value.BuildNodeId, null, line.Value.BuildNodeName, this);
    }

    /// <summary><paramref name="enabled"/> gates the six actions that act on the selected row.
    /// "New line..." is deliberately outside it — creating one needs no selection — and is gated on
    /// the feature being granted, NOT on the pick-lists having arrived: gating it on the lists would
    /// make a missing options message indistinguishable from a dead button.</summary>
    private void SetButtonsEnabled(bool enabled)
    {
        if (_pause != null) _pause.Enabled = enabled;
        if (_remove != null) _remove.Enabled = enabled;
        if (_priorityUp != null) _priorityUp.Enabled = enabled;
        if (_priorityDown != null) _priorityDown.Enabled = enabled;
        if (_targetUp != null) _targetUp.Enabled = enabled;
        if (_targetDown != null) _targetDown.Enabled = enabled;
        if (_newLine != null) _newLine.Enabled = FleetDoctrineComponent.Available;
        // Needs no selection and no doctrine: tactics are learned whatever the fleet is made of.
        if (_tactics != null) _tactics.Enabled = TacticsComponent.Available;
        if (_rosters != null) _rosters.Enabled = RostersComponent.Available;
        if (_refits != null) _refits.Enabled = FleetDoctrineComponent.Available;
        if (_decommission != null)
            _decommission.Enabled = FleetDoctrineComponent.Available && SelectedCensus().HasValue;
        Viewer.GateCommand(_pause);
        Viewer.GateCommand(_remove);
        Viewer.GateCommand(_priorityUp);
        Viewer.GateCommand(_priorityDown);
        Viewer.GateCommand(_targetUp);
        Viewer.GateCommand(_targetDown);
        Viewer.GateCommand(_newLine);
        Viewer.GateCommand(_decommission);
    }

    /// <summary>The newest of the server's reply and this window's own message while fresh, else why
    /// the window is empty, else what the doctrine does. The unavailable reasons and "waiting for
    /// lists" used to be overwritten here on the next frame (FAC-571, audit PRD-1).</summary>
    private void RefreshStatus(FleetDoctrineComponent component)
    {
        if (_status == null) return;
        DateTime now = DateTime.UtcNow;
        string idle = "";
        if (_blocked == null && component.HasSnapshot)
        {
            int age = (int)Math.Max(0, (now - component.LastSnapshotUtc).TotalSeconds);
            idle = component.Lines.Count == 0
                ? "No lines: your faction builds no fleet ships. Add a line for each design you want; work "
                  + "waiting on ships is listed below   -   updated " + UiText.Ago(age)
                : "Your doctrine is the only thing that builds fleet ships; a role with no line is not "
                  + "built. Store lines are separate   -   updated " + UiText.Ago(age);
        }
        string text = _line.Pick(now, component.LastCommandMessage, component.LastCommandUtc,
            FleetDoctrineComponent.CommandMessageSeconds, _blocked, idle);
        _statusWriter.Write(_status, text, WindowSize.X - 0.04f, null);
    }

    // ---- Actions ------------------------------------------------------------------------------

    private WireDoctrineLine? SelectedLine()
    {
        MyGuiControlTable.Row row = _lines != null ? _lines.SelectedRow : null;
        if (row == null || !(row.UserData is WireDoctrineLine)) return null;
        return (WireDoctrineLine)row.UserData;
    }

    private void RestoreSelection()
    {
        if (string.IsNullOrEmpty(_selectedLineId)) return;
        for (int i = 0; i < _lines.RowsCount; i++)
        {
            if (!(_lines.GetRow(i).UserData is WireDoctrineLine)) continue;
            var line = (WireDoctrineLine)_lines.GetRow(i).UserData;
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
        _selectedLineId = row != null && row.UserData is WireDoctrineLine
            ? ((WireDoctrineLine)row.UserData).Id
            : null;
        RefreshButtons();
    }

    private void OnNewClicked(MyGuiControlButton button)
    {
        FleetDoctrineComponent component = FleetDoctrineComponent.Instance;
        if (component != null && _blocked != null)
        {
            // Not in a registered faction, or no snapshot yet: the dialog could only be refused.
            _line.Flash(_blocked, DateTime.UtcNow);
            return;
        }
        if (component == null || !component.HasOptions)
        {
            // The pick-lists arrive once per subscribe. Without them the dialog would open onto
            // empty pickers, so say so in the one place the player is already reading.
            _line.Flash("Waiting for the server's role and design lists - try again in a moment.", DateTime.UtcNow);
            Plugin.Log("new doctrine line: options not received yet (hasOptions=false)");
            return;
        }
        NewDoctrineLineScreen.Open();
    }

    private WireFleetCensusRow? SelectedCensus()
    {
        MyGuiControlTable.Row row = _census != null ? _census.SelectedRow : null;
        if (row == null || !(row.UserData is WireFleetCensusRow)) return null;
        return (WireFleetCensusRow)row.UserData;
    }

    private void OnCensusSelected(MyGuiControlTable table, MyGuiControlTable.EventArgs args)
    {
        WireFleetCensusRow? c = SelectedCensus();
        _selectedCensusId = c.HasValue ? c.Value.PrefabId : null;
        RefreshButtons();
    }

    private void OnDecommissionClicked(MyGuiControlButton button)
    {
        WireFleetCensusRow? selected = SelectedCensus();
        if (!selected.HasValue || string.IsNullOrEmpty(selected.Value.PrefabId)) return;
        WireFleetCensusRow c = selected.Value;
        string body = "Dismantle every parked ship of " + UiText.Design(null, c.PrefabId) + " (all versions of the "
                      + "design, Store stock included) for its components? " + c.Parked + " parked now."
                      + (c.RepairWaiting + c.Repairing > 0
                          ? " Ships in repair are dismantled too, for what they hold."
                          : "")
                      + (c.Flying > 0
                          ? " The " + c.Flying + " flying are dismantled when they come home."
                          : "")
                      + (FleetDoctrineComponent.Instance != null && AnyLineNames(FleetDoctrineComponent.Instance, c.PrefabId)
                          ? " Its doctrine line is removed too, so it is not rebuilt."
                          : "")
                      + " This cannot be undone.";
        string prefabId = c.PrefabId;
        FactionsUI.Ships.TerminalShipAssetsComponent.ConfirmYesNo("Decommission", body, delegate
        {
            FleetDoctrineComponent component = FleetDoctrineComponent.Instance;
            if (component != null) component.SendCommand(WireDoctrineCommand.Decommission, prefabId, 0);
        }, "Decommission");
    }

    private void OnTacticsClicked(MyGuiControlButton button)
    {
        TacticsScreen.Open();
    }

    private void OnRefitsClicked(MyGuiControlButton button)
    {
        HullRefitScreen.Open();
    }

    private void OnPauseClicked(MyGuiControlButton button)
    {
        WireDoctrineLine? line = SelectedLine();
        if (!line.HasValue) return;
        Send(line.Value.Paused ? WireDoctrineCommand.Resume : WireDoctrineCommand.Pause, 0);
    }

    /// <summary>Removing a line stops a hull being replaced, and removing the last one hands hull
    /// choice back to Factions, so it is asked first with both consequences.</summary>
    private void OnRemoveClicked(MyGuiControlButton button)
    {
        WireDoctrineLine? selected = SelectedLine();
        FleetDoctrineComponent component = FleetDoctrineComponent.Instance;
        if (!selected.HasValue || component == null) return;
        WireDoctrineLine line = selected.Value;
        string lineId = line.Id;
        Confirm.Ask("Remove doctrine line",
            ConfirmText.RemoveLineBody(line.PrefabId ?? lineId, line.Building, line.Have, component.Lines.Count <= 1),
            "Remove", delegate
            {
                FleetDoctrineComponent c = FleetDoctrineComponent.Instance;
                if (c != null) c.SendCommand(WireDoctrineCommand.Remove, lineId, 0);
            });
    }

    /// <summary>Relative on purpose: the server steps the line's own rank, so a click against a row
    /// the cadence has since re-sent cannot write back a rank the player never saw.</summary>
    private void OnPriorityUpClicked(MyGuiControlButton button)
    {
        Send(WireDoctrineCommand.PriorityUp, 0);
    }

    private void OnPriorityDownClicked(MyGuiControlButton button)
    {
        Send(WireDoctrineCommand.PriorityDown, 0);
    }

    /// <summary>Target is set absolutely server-side, so a relative button reads the current target
    /// off the row it is acting on. A target below 1 is refused there — removing the line is how a
    /// player stops wanting a hull.</summary>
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
        WireDoctrineLine? line = SelectedLine();
        if (!line.HasValue) return;
        Send(WireDoctrineCommand.SetTarget, line.Value.TargetCount + delta);
    }

    private void Send(WireDoctrineCommand command, int value)
    {
        FleetDoctrineComponent component = FleetDoctrineComponent.Instance;
        if (component == null || string.IsNullOrEmpty(_selectedLineId)) return;
        component.SendCommand(command, _selectedLineId, value);
    }
}
