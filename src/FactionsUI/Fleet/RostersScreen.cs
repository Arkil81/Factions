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

namespace FactionsUI.Fleet;

/// <summary>
/// The Fleet window (docs/fleet-window-design.md; docs/client-plugin.md, Parts 34 and 37), in three
/// tabs. <b>Rosters</b> lists the faction's squadron rosters and, under the list, the selected one in
/// full: its fields, what needs the player's attention, and a row per design, from which
/// <see cref="RosterSwapScreen"/> replaces one design with another. <b>Owned ships</b> lists
/// every design the faction has ships of and the rosters that keep it. <b>Waiting for ships</b> lists
/// the work no roster answers. A roster is edited in <see cref="RosterEditScreen"/>; ships are never
/// picked here.
///
/// <para>Opened from the Assets tab's <b>Fleet</b> button. Rosters come from
/// <see cref="RostersComponent"/>; the owned ships, the waiting work and the refit rows from
/// <see cref="FleetDoctrineComponent"/>. The window streams both on every tab, because the tab captions
/// count from both, and the windows drawn over it ride those subscriptions. Every action is a roster
/// or fleet verb, re-validated by the server.</para>
///
/// <para>What is counted and said is <see cref="FleetFigures"/> and <see cref="RosterText"/>, worked out
/// once per snapshot; this class places it.</para>
/// </summary>
internal sealed class RostersScreen : FactionsWindow
{
    private enum Tab
    {
        Rosters,
        Owned,
        Waiting,
    }

    private const int RosterColumns = 6;
    private const int DesignLeadColumns = 7;
    private const int ColNotes = DesignLeadColumns + 4;
    private const int DesignColumns = ColNotes + 1;
    private const int CensusColumns = 7;
    private const int PressureColumns = 3;

    /// <summary>Below SE's 0.8 table default: twelve columns share the window's width.</summary>
    private const float DesignTextScale = 0.65f;

    private const int RosterRows = 6;
    /// <summary>The roster rows when six leave the last button against the status line.</summary>
    private const int RosterRowsTight = 5;
    private const float StatusClearance = 0.006f;

    private const float TabWidth = 0.21f, TabHeight = 0.034f, TabPitch = 0.218f;
    private const float ButtonPitch = 0.175f;
    private const float FieldRow = 0.026f, FieldKeyWidth = 0.095f, FieldGap = 0.015f;
    private const float NotesHeight = 0.046f;

    private static readonly Vector2 WindowSize = FullSize;
    private static readonly Vector2 ButtonSize = new Vector2(0.16f, 0.04f);

    private const string NewRosterTip =
        "Make a roster: pick its designs and how many of each per squadron, then its task and station. "
        + "Keep for any work keeps ships of a design built and free for every job.";

    internal static RostersScreen Instance { get; private set; }

    // Kept for the session, so the window reopens where it was left.
    private static Tab _lastTab = Tab.Rosters;
    private static string _selectedRoster;
    private static string _rosterFilterText = "";
    private static string _censusFilterText = "";
    private static bool _onlyUnkept;

    private readonly List<MyGuiControlBase> _rosterControls = new List<MyGuiControlBase>();
    private readonly List<MyGuiControlBase> _ownedControls = new List<MyGuiControlBase>();
    private readonly List<MyGuiControlBase> _waitingControls = new List<MyGuiControlBase>();

    private MyGuiControlButton _rosterTab;
    private MyGuiControlButton _ownedTab;
    private MyGuiControlButton _waitingTab;
    private MyGuiControlButton _tactics;
    private MyGuiControlLabel _status;

    private MyGuiControlLabel _heading;
    private MyGuiControlTextbox _rosterFilter;
    private MyGuiControlTable _rosters;
    private MyGuiControlButton _new;
    private readonly List<MyGuiControlButton> _rosterButtons = new List<MyGuiControlButton>();
    private readonly List<FieldLabel> _fields = new List<FieldLabel>();
    private FieldLabel _fieldRoster, _fieldTask, _fieldStation, _fieldSquadrons;
    private FieldLabel _fieldShips, _fieldWhere, _fieldShort;
    private FieldLabel _fieldDamage, _fieldCargo, _fieldAmmunition, _fieldReplacing, _fieldFuel;
    private MyGuiControlMultilineText _notes;
    private MyGuiControlTable _designs;
    private MyGuiControlButton _replace;
    private MyGuiControlButton _history;

    private MyGuiControlLabel _ownedHeading;
    private MyGuiControlTextbox _censusFilter;
    private MyGuiControlCheckbox _unkept;
    private MyGuiControlTable _census;
    private MyGuiControlButton _decommission;
    private MyGuiControlButton _refits;

    private MyGuiControlLabel _waitingHeading;
    private MyGuiControlTable _pressure;
    private MyGuiControlButton _newFromWaiting;

    private readonly StatusLine _line = new StatusLine();
    private readonly StatusWriter _statusWriter = new StatusWriter();

    private int _drawnRevision = -1;
    private int _drawnFleetRevision = -1;
    private string _drawnRosters, _drawnDesigns, _drawnCensus, _drawnPressure, _drawnNotes;
    private FleetFigures _figures = FleetFigures.Compute(default);
    private string _selectedDesign;
    /// <summary>The Owned ships row's design, held across rebuilds.</summary>
    private string _selectedCensusId;
    private int _selectedFromReply;
    /// <summary>New roster... was pressed on the Waiting for ships tab: the roster it makes is shown on
    /// the Rosters tab.</summary>
    private bool _showNewRoster;
    /// <summary>Why the roster half, and the fleet half, has nothing to show; null when it has a
    /// snapshot.</summary>
    private string _unavailable;
    private string _fleetUnavailable;

    private RostersScreen()
        : base(WindowSize)
    {
        // Only a reply that arrives while the window is up moves the selection.
        _selectedFromReply = RostersComponent.Instance != null ? RostersComponent.Instance.CommandSerial : -1;
        RecreateControls(constructor: true);
    }

    internal static void Open()
    {
        try
        {
            if (Instance != null) return;
            MyGuiSandbox.AddScreen(new RostersScreen());
        }
        catch (Exception ex)
        {
            Plugin.Log("fleet window open failed: " + ex);
        }
    }

    public override string GetFriendlyName()
    {
        return "FactionsUI.RostersScreen";
    }

    public override void LoadContent()
    {
        base.LoadContent();
        Instance = this;
        RostersComponent.Instance?.SetStreaming(true);
        FleetDoctrineComponent.Instance?.SetStreaming(true);
    }

    /// <summary>The one hook every close path goes through, so both subscriptions are released.
    /// Guarded on still being the current window: SE defers both the removal and the add, so a
    /// replaced window can be removed after its successor has already subscribed.</summary>
    public override void OnRemoved()
    {
        if (Instance != this) { base.OnRemoved(); return; }
        RostersComponent.Instance?.SetStreaming(false);
        FleetDoctrineComponent.Instance?.SetStreaming(false);
        Instance = null;
        base.OnRemoved();
    }

    // ---- Chrome -------------------------------------------------------------------------------

    public override void RecreateControls(bool constructor)
    {
        base.RecreateControls(constructor);
        AddCaption("Fleet");
        _rosterControls.Clear();
        _ownedControls.Clear();
        _waitingControls.Clear();
        _rosterButtons.Clear();
        _fields.Clear();

        float top = -WindowSize.Y * 0.5f + ContentTop;
        _rosterTab = AddTabButton(0, top, "Rosters", "Your rosters: what each is made of, where it works and how full it is.", Tab.Rosters);
        _ownedTab = AddTabButton(1, top, "Owned ships", "Every design you own ships of, where they are, and which roster keeps them.", Tab.Owned);
        _waitingTab = AddTabButton(2, top, "Waiting for ships", "Work your stations asked a ship for that no roster answers.", Tab.Waiting);
        _tactics = Button(null, new Vector2(ContentRight - ButtonSize.X, top), new Vector2(ButtonSize.X, TabHeight), "Tactics...",
            "What your ships have learned about fighting each opponent: the tactic they lean to, how "
            + "sure they are, and the fights they learned it from.",
            _ => TacticsScreen.Open());

        _status = NewStatusLabel(ContentLeft);
        Controls.Add(_status);

        BuildRosterTab(top);
        BuildOwnedTab(top);
        BuildWaitingTab(top);

        _drawnRevision = -1;
        _drawnFleetRevision = -1;
        _drawnRosters = _drawnDesigns = _drawnCensus = _drawnPressure = _drawnNotes = null;
        ShowTab(_lastTab);
    }

    private void BuildRosterTab(float top)
    {
        float left = ContentLeft;
        float width = ContentWidth;

        _heading = Add(_rosterControls, Label(new Vector2(left, top + 0.050f), "", HeadingScale));
        const float filterWidth = 0.25f;
        Add(_rosterControls, Label(new Vector2(ContentRight - filterWidth - 0.07f, top + 0.052f), "Filter", LabelScale));
        _rosterFilter = Textbox(_rosterControls, new Vector2(ContentRight - filterWidth, top + 0.044f), new Vector2(filterWidth, 0.04f),
            "RosterFilter", _rosterFilterText, "Show only rosters whose name, task, station or designs contain this text.");
        _rosterFilter.TextChanged += box =>
        {
            _rosterFilterText = box.Text ?? "";
            RefreshRosters();
        };

        // Where the last button ends decides the roster rows, so the list is placed before anything
        // under it and the rest is laid from its real height: VisibleRowsCount, not Size.Y, sets a
        // table's height (MyGuiControlTable.RefreshInternals overwrites Size.Y).
        float tableTop = top + 0.090f;
        _rosters = NewTable(_rosterControls, new Vector2(left, tableTop), width, RosterRows, "Rosters",
            "Roster", "Task", "Station", "Squadrons", "Ships", "Priority");
        _designs = NewTable(_rosterControls, new Vector2(left, tableTop), width, 4, "RosterMakeUp",
            "Design", "Per squadron", "Wanted", "Held", "Flying", "In repair", "Short",
            HullStatCells.Titles[HullStatCells.Roles], HullStatCells.Titles[HullStatCells.Size],
            HullStatCells.Titles[HullStatCells.Damage], HullStatCells.Titles[HullStatCells.Cargo], "Notes");
        TableRows.SetTextScale(_designs, DesignTextScale);

        const float underTable = 0.008f, toGrid = 0.008f, toNotes = 0.004f, toDesigns = 0.006f;
        float under = underTable + ButtonSize.Y + toGrid + 4f * FieldRow + toNotes + NotesHeight + toDesigns
                      + _designs.Size.Y + underTable + ButtonSize.Y;
        float statusTop = WindowSize.Y * 0.5f - StatusFromBottom;
        if (tableTop + _rosters.Size.Y + under > statusTop - StatusClearance) _rosters.VisibleRowsCount = RosterRowsTight;

        _rosters.ItemSelected += (t, a) => SelectRoster(t.SelectedRow?.UserData as string);
        // A header click has already sorted, and sorting drops the selection.
        _rosters.ColumnClicked += (t, c) => TableRows.Reselect(_rosters, _selectedRoster);
        _rosters.ItemDoubleClicked += (t, a) =>
        {
            SelectRoster(t.SelectedRow?.UserData as string);
            if (Viewer.CommandBlocked is string blocked) Flash(blocked);
            else OpenEditor(_selectedRoster);
        };
        FitColumns(_rosters);

        float y = _rosters.Position.Y + _rosters.Size.Y + underTable;
        _new = Button(_rosterControls, new Vector2(left, y), ButtonSize, "New roster...", NewRosterTip, _ => OpenEditor(null));
        AddRosterButton(1, y, "Edit...",
            "Change the selected roster's designs, squadrons, name, task or station. Double-click a row does the same.",
            _ => OpenEditor(_selectedRoster));
        AddRosterButton(2, y, "Remove",
            "Delete the selected roster. Its ships stay yours and go back to ordinary work; nothing is scrapped.",
            _ => ConfirmRemove());
        AddRosterButton(3, y, "Priority +1", "Fill and build this roster before lower ones.", _ => StepPriority(+1));
        AddRosterButton(4, y, "Priority -1", "Fill and build it after the others.", _ => StepPriority(-1));

        y += ButtonSize.Y + toGrid;
        _fieldRoster = Field(0, 0, y, "Roster");
        _fieldTask = Field(0, 1, y, "Task");
        _fieldStation = Field(0, 2, y, "Station");
        _fieldSquadrons = Field(0, 3, y, "Squadrons");
        _fieldShips = Field(1, 0, y, "Ships");
        _fieldWhere = Field(1, 1, y, "Where");
        _fieldShort = Field(1, 2, y, "Short");
        _fieldFuel = Field(1, 3, y, "Fuel");
        _fieldDamage = Field(2, 0, y, "Damage/s");
        _fieldCargo = Field(2, 1, y, "Cargo");
        _fieldAmmunition = Field(2, 2, y, "Ammunition");
        _fieldReplacing = Field(2, 3, y, "Replacing");

        y += 4f * FieldRow + toNotes;
        _notes = Add(_rosterControls, new MyGuiControlMultilineText(
            new Vector2(left, y), new Vector2(width, NotesHeight), null, "White", BodyScale,
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP)
        {
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Name = "RosterNotes",
        });

        y += NotesHeight + toDesigns;
        _designs.Position = new Vector2(left, y);
        _designs.ItemSelected += (t, a) => _selectedDesign = t.SelectedRow?.UserData as string;
        _designs.ColumnClicked += (t, c) => TableRows.Reselect(_designs, _selectedDesign);
        _designs.ItemDoubleClicked += (t, a) =>
        {
            _selectedDesign = t.SelectedRow?.UserData as string;
            string why = ReplaceBlocked();
            if (why != null) Flash(why);
            else OpenReplace();
        };
        FitColumns(_designs);
        _replace = Button(_rosterControls, new Vector2(left, y + _designs.Size.Y + underTable), ButtonSize, "Replace design...",
            "Change this roster's ships of the selected design to another design. They are refitted at your "
            + "shipyards a few at a time and the roster keeps working. To change how many of a design the roster "
            + "keeps, use Edit...",
            _ => OpenReplace());
        _history = Button(_rosterControls, new Vector2(left + ButtonPitch, y + _designs.Size.Y + underTable), ButtonSize, "History...",
            "What the selected roster's ships are doing and what they have done: trips, goods brought home, "
            + "money, fuel and magazines used, fights and losses.",
            _ => RosterHistoryScreen.Open(ShownRoster()));
    }

    private void BuildOwnedTab(float top)
    {
        float left = ContentLeft;
        _ownedHeading = Add(_ownedControls, Label(new Vector2(left, top + 0.050f), "", HeadingScale));

        float row = top + 0.085f;
        Add(_ownedControls, Label(new Vector2(left, row + 0.008f), "Filter", LabelScale));
        _censusFilter = Textbox(_ownedControls, new Vector2(left + 0.08f, row), new Vector2(0.25f, 0.04f), "CensusFilter",
            _censusFilterText, "Show only designs whose name or roster contains this text.");
        _censusFilter.TextChanged += box =>
        {
            _censusFilterText = box.Text ?? "";
            RefreshCensus();
        };
        _unkept = new MyGuiControlCheckbox(
            position: new Vector2(left + 0.36f, row),
            originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            toolTip: "Show only designs no roster keeps.",
            isChecked: _onlyUnkept);
        _unkept.IsCheckedChanged = box =>
        {
            _onlyUnkept = box.IsChecked;
            RefreshCensus();
        };
        Add(_ownedControls, _unkept);
        Add(_ownedControls, Label(new Vector2(left + 0.41f, row + 0.008f), "Only designs in no roster", LabelScale));

        _census = NewTable(_ownedControls, new Vector2(left, top + 0.135f), ContentWidth, 14, "FleetCensus",
            "Design", "Parked", "Flying", "In repair", "In rosters", "Free", "Rosters");
        _census.ItemSelected += (t, a) => _selectedCensusId = t.SelectedRow?.UserData as string;
        _census.ColumnClicked += (t, c) => TableRows.Reselect(_census, _selectedCensusId);
        FitColumns(_census);

        float buttonTop = _census.Position.Y + _census.Size.Y + 0.010f;
        _decommission = Button(_ownedControls, new Vector2(left, buttonTop), ButtonSize, "Decommission...",
            "Dismantle every ship of the selected design, every version: parked, for sale "
            + "in the Store and in repair or refit now, and the ones flying when they come home. Their "
            + "components go to the node that holds each, and the design leaves every roster and Store line "
            + "naming it. Cannot be undone.",
            _ => OnDecommissionClicked());
        _refits = Button(_ownedControls, new Vector2(left + ButtonPitch, buttonTop), ButtonSize, "Refits...",
            "Ships on an older version of their design, and refitting them to the latest a few at a "
            + "time on the repair queue. To change a roster's ships to a different design, use Replace design... "
            + "on the Rosters tab.",
            _ => HullRefitScreen.Open());
    }

    private void BuildWaitingTab(float top)
    {
        float left = ContentLeft;
        _waitingHeading = Add(_waitingControls, Label(new Vector2(left, top + 0.050f), "", HeadingScale));
        Add(_waitingControls, new MyGuiControlMultilineText(
            new Vector2(left, top + 0.085f), new Vector2(ContentWidth, 0.05f), null, LabelFont, BodyScale,
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP)
        {
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Text = new StringBuilder("Your stations asked for these ships and no roster has a design that does the work. "
                + "A Keep for any work roster with a design that fits the role answers them."),
        });
        _pressure = NewTable(_waitingControls, new Vector2(left, top + 0.140f), ContentWidth, 14, "FleetPressure",
            "Role", "Station", "Waiting");
        FitColumns(_pressure);
        _newFromWaiting = Button(_waitingControls,
            new Vector2(left, _pressure.Position.Y + _pressure.Size.Y + 0.010f), ButtonSize, "New roster...", NewRosterTip,
            _ =>
            {
                _showNewRoster = true;
                OpenEditor(null);
            });
    }

    // ---- Control helpers ----------------------------------------------------------------------

    private T Add<T>(List<MyGuiControlBase> group, T control) where T : MyGuiControlBase
    {
        Controls.Add(control);
        if (group != null) group.Add(control);
        return control;
    }

    private static MyGuiControlLabel Label(Vector2 position, string text, float scale)
    {
        return new MyGuiControlLabel(position, null, text, null, scale, LabelFont,
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP);
    }

    private MyGuiControlTextbox Textbox(List<MyGuiControlBase> group, Vector2 position, Vector2 size, string name,
                                        string text, string tooltip)
    {
        var box = new MyGuiControlTextbox(defaultText: text, maxLength: 40)
        {
            Position = position,
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Size = size,
            Name = name,
        };
        box.SetToolTip(tooltip);
        return Add(group, box);
    }

    /// <summary>A table whose every column sorts on its cells' raw values.</summary>
    private MyGuiControlTable NewTable(List<MyGuiControlBase> group, Vector2 position, float width, int rows, string name,
                                       params string[] columns)
    {
        var table = new MyGuiControlTable
        {
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Position = position,
            Size = new Vector2(width, 0f),
            Name = name,
            ColumnsCount = columns.Length,
            VisibleRowsCount = rows,
        };
        for (int i = 0; i < columns.Length; i++)
        {
            table.SetColumnName(i, new StringBuilder(columns[i]));
            table.SetColumnComparison(i, HullStatCells.Compare);
        }
        return Add(group, table);
    }

    private MyGuiControlButton Button(List<MyGuiControlBase> group, Vector2 position, Vector2 size, string text, string tooltip,
                                      Action<MyGuiControlButton> onClick)
    {
        return Add(group, new MyGuiControlButton(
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
        });
    }

    private void AddRosterButton(int slot, float y, string text, string tooltip, Action<MyGuiControlButton> onClick)
    {
        _rosterButtons.Add(Button(_rosterControls, new Vector2(ContentLeft + slot * ButtonPitch, y), ButtonSize, text, tooltip, onClick));
    }

    private FieldLabel Field(int column, int row, float gridTop, string key)
    {
        float columnWidth = ContentWidth / 3f;
        var field = new FieldLabel(Controls, _rosterControls,
            new Vector2(ContentLeft + column * columnWidth, gridTop + row * FieldRow),
            FieldKeyWidth, columnWidth - FieldKeyWidth - FieldGap, key);
        _fields.Add(field);
        return field;
    }

    // ---- Tabs ---------------------------------------------------------------------------------

    /// <summary>A tab is a button: the shown one is disabled, which is also what marks it.</summary>
    private MyGuiControlButton AddTabButton(int slot, float top, string text, string tooltip, Tab tab)
    {
        MyGuiControlButton button = Button(null, new Vector2(ContentLeft + slot * TabPitch, top), new Vector2(TabWidth, TabHeight),
            text, tooltip, _ => ShowTab(tab));
        button.ShowTooltipWhenDisabled = true;
        return button;
    }

    private void ShowTab(Tab tab)
    {
        _lastTab = tab;
        SetVisible(_rosterControls, tab == Tab.Rosters);
        SetVisible(_ownedControls, tab == Tab.Owned);
        SetVisible(_waitingControls, tab == Tab.Waiting);
        _rosterTab.Enabled = tab != Tab.Rosters;
        _ownedTab.Enabled = tab != Tab.Owned;
        _waitingTab.Enabled = tab != Tab.Waiting;
    }

    private static void SetVisible(List<MyGuiControlBase> group, bool visible)
    {
        foreach (MyGuiControlBase control in group) control.Visible = visible;
    }

    // ---- Frame --------------------------------------------------------------------------------

    public override bool Draw()
    {
        // Both retried every frame rather than only on open: a window opened before the uplink was
        // granted would otherwise stay blank until it was reopened.
        RostersComponent component = RostersComponent.Instance;
        FleetDoctrineComponent fleet = FleetDoctrineComponent.Instance;
        fleet?.SetStreaming(true);
        if (component != null)
        {
            component.SetStreaming(true);
            if (_drawnRevision != component.Revision)
            {
                Rebuild(component);
                // Owned ships counts rosters and the ships in them.
                _drawnFleetRevision = -1;
            }
        }
        if (fleet != null && _drawnFleetRevision != fleet.Revision) RebuildFleet(fleet);
        if (component != null)
        {
            RefreshButtons(component);
            RefreshStatus(component);
        }
        return base.Draw();
    }

    /// <summary>The roster snapshot, or null while there is none the window can show.</summary>
    private static WireRosters? Snapshot()
    {
        RostersComponent component = RostersComponent.Instance;
        if (component == null || !RostersComponent.Available || !component.HasSnapshot || !component.Snapshot.Ok) return null;
        return component.Snapshot;
    }

    private void Rebuild(RostersComponent component)
    {
        _drawnRevision = component.Revision;
        WireRosters? now = Snapshot();
        if (!now.HasValue)
        {
            WriteUnavailable(!RostersComponent.Available ? "This server does not offer rosters to the client."
                : !component.HasSnapshot ? StatusText.Waiting
                : string.IsNullOrEmpty(component.Snapshot.Reason) ? Viewer.NoFactionText : component.Snapshot.Reason);
            return;
        }

        _unavailable = null;
        WireRosters s = now.Value;
        _figures = FleetFigures.Compute(s);
        // A roster just made or changed is the one the player is looking at next.
        if (component.CommandSerial != _selectedFromReply && component.LastCommandOk
            && !string.IsNullOrEmpty(component.LastRosterId))
        {
            WireRoster? changed = RosterText.FindRoster(s, component.LastRosterId);
            if (changed.HasValue)
            {
                _selectedFromReply = component.CommandSerial;
                _selectedRoster = component.LastRosterId;
                if (!RosterText.Matches(changed.Value, _figures.For(_selectedRoster), _rosterFilterText))
                {
                    _rosterFilterText = "";
                    _rosterFilter.Text = "";
                }
                if (_showNewRoster) ShowTab(Tab.Rosters);
                _showNewRoster = false;
            }
        }
        RefreshRosters();
    }

    private void WriteUnavailable(string message)
    {
        _unavailable = message;
        _figures = FleetFigures.Compute(default);
        _heading.Text = "";
        _rosters.Clear();
        _drawnRosters = null;
        ClearDetail("");
    }

    // ---- Rosters ------------------------------------------------------------------------------

    private void RefreshRosters()
    {
        WireRosters? now = Snapshot();
        if (!now.HasValue) return;
        WireRosters s = now.Value;

        var rows = new List<MyGuiControlTable.Row>();
        foreach (WireRoster r in s.Rosters)
        {
            RosterFigures f = _figures.For(r.Id);
            if (f == null || !RosterText.Matches(r, f, _rosterFilterText)) continue;
            RosterTasks.Task task = RosterTasks.For(r.Duty);
            string station = RosterText.StationText(r, out string stationId);
            string name = RosterText.NameOf(r);

            var row = new MyGuiControlTable.Row(r.Id);
            row.AddCell(HullStatCells.Text(name, name));
            row.AddCell(HullStatCells.Text(task.Label, task.Description));
            row.AddCell(HullStatCells.Text(station, UiText.PlaceTip(stationId)));
            row.AddCell(Whole(r.Squadrons));
            row.AddCell(new MyGuiControlTable.Cell(f.Held + "/" + f.Wanted, (double)(f.Held - f.Wanted),
                (f.Short > 0 ? f.Short + " short" : "Full") + SwapText.ShipsTip(r, id => RosterText.DesignName(s, id)),
                FieldLabel.Colour(f.Short > 0 ? Tone.Attention : f.Wanted == 0 ? Tone.Plain : Tone.Good)));
            row.AddCell(Whole(r.Priority));
            rows.Add(row);
        }
        TableRows.Fill(_rosters, rows, ref _drawnRosters);
        _heading.Text = RosterText.Heading(rows.Count, s.Rosters.Length, s.RosterCap, _figures);

        // The buttons act only on a roster the player can see, and there is always one while the list
        // has rows.
        if (!TableRows.Reselect(_rosters, _selectedRoster))
        {
            _selectedDesign = null;
            // A filter that hides every row forgets nothing: clearing it brings the selection back.
            if (_rosters.RowsCount > 0)
            {
                _rosters.SelectedRowIndex = 0;
                _selectedRoster = _rosters.GetRow(0).UserData as string;
            }
            else if (s.Rosters.Length == 0) _selectedRoster = null;
        }
        RefreshDetail(s);
    }

    private void SelectRoster(string id)
    {
        if (id == null) { TableRows.Reselect(_rosters, _selectedRoster); return; }
        if (string.Equals(id, _selectedRoster, StringComparison.Ordinal)) return;
        _selectedRoster = id;
        _selectedDesign = null;
        WireRosters? now = Snapshot();
        if (now.HasValue) RefreshDetail(now.Value);
    }

    /// <summary>The selected roster's id while its row is in the list, else null.</summary>
    private string ShownRoster()
    {
        return _rosters.SelectedRow?.UserData as string;
    }

    /// <summary>The fields, the notes and the design table of the selected roster.</summary>
    private void RefreshDetail(WireRosters s)
    {
        string id = ShownRoster();
        WireRoster? found = id == null ? null : RosterText.FindRoster(s, id);
        RosterFigures f = _figures.For(id);
        if (!found.HasValue || f == null)
        {
            ClearDetail(s.Rosters.Length == 0
                ? "No rosters: your faction builds no fleet ships. New roster... picks the designs, the task and the station."
                : "No roster matches the filter.");
            return;
        }

        WireRoster r = found.Value;
        RosterTasks.Task task = RosterTasks.For(r.Duty);
        string name = RosterText.NameOf(r);
        string station = RosterText.StationText(r, out string stationId);
        _fieldRoster.Write(new FieldText(name));
        _fieldTask.Write(new FieldText(task.Label, Tone.Plain, task.Description));
        _fieldStation.Write(new FieldText(station, Tone.Plain, UiText.PlaceTip(stationId)));
        _fieldSquadrons.Write(RosterText.Squadrons(f));
        _fieldShips.Write(RosterText.Ships(f));
        _fieldWhere.Write(RosterText.Where(f));
        _fieldShort.Write(RosterText.Shortfall(f));
        _fieldDamage.Write(RosterText.Sum(f, f.DamageNow, f.DamageFull, "", "Every held ship's weapons, added up.", Quantities.Count));
        _fieldCargo.Write(RosterText.Sum(f, f.CargoNow, f.CargoFull, " L", "Every held ship's hold, added up.", Quantities.Count));
        _fieldAmmunition.Write(RosterText.Ammunition(r));
        string Name(string design) { return RosterText.DesignName(s, design); }
        bool offered = RostersComponent.SwapAvailable;
        _fieldReplacing.Key = offered ? "Replacing" : "";
        _fieldReplacing.Write(offered ? SwapText.Replacing(r, Name) : new FieldText(""));
        bool reports = RostersComponent.ReportAvailable;
        WireRosterReport? report = Report(r.Id);
        _fieldFuel.Key = reports ? "Fuel" : "";
        _fieldFuel.Write(reports
            ? RosterReportText.Fuel(report, UiText.Place(r.HomeLabel, r.HomeNodeId), ItemNames.Describe, Quantities.Item)
            : new FieldText(""));
        List<string> notes = RosterReportText.Status(report);
        notes.AddRange(RosterText.Notes(r, f, ItemNames.Describe, Name));
        WriteNotes(string.Join("\n", notes.ToArray()));
        RefreshDesigns(f, Name);
    }

    /// <summary>The server's last word on what the roster is doing; null before the first.</summary>
    private static WireRosterReport? Report(string rosterId)
    {
        RostersComponent component = RostersComponent.Instance;
        return component != null && component.TryGetReport(rosterId, false, out WireRosterReport report) ? report : (WireRosterReport?)null;
    }

    private void ClearDetail(string note)
    {
        foreach (FieldLabel field in _fields) field.Clear();
        WriteNotes(note);
        _designs.Clear();
        _drawnDesigns = null;
        _selectedDesign = null;
    }

    private void WriteNotes(string text)
    {
        if (string.Equals(text, _drawnNotes, StringComparison.Ordinal)) return;
        _drawnNotes = text;
        _notes.Text = new StringBuilder(text);
    }

    private void RefreshDesigns(RosterFigures f, Func<string, string> designName)
    {
        var rows = new List<MyGuiControlTable.Row>();
        foreach (RosterFigures.Design d in f.Designs)
        {
            // An old design on its way out wants nothing: its places are wanted as the new one.
            MyGuiControlTable.Cell Wants(long value) { return d.Retiring ? HullStatCells.Number(0, "-", null) : Whole(value); }
            var row = new MyGuiControlTable.Row(d.PrefabId);
            row.AddCell(DesignChoices.NameCell(d.PrefabId, UiText.Design(d.Label, d.PrefabId), d.Own, d.CannotLaunch));
            row.AddCell(Wants(d.PerSquadron));
            row.AddCell(Wants(d.Wanted));
            row.AddCell(new MyGuiControlTable.Cell(d.Held.ToString(CultureInfo.InvariantCulture), (double)d.Held,
                RosterText.HeldTip(d, f.Keep),
                FieldLabel.Colour(d.Retiring ? Tone.Muted : d.Short > 0 ? Tone.Attention : Tone.Good)));
            row.AddCell(Whole(d.Flying));
            row.AddCell(Whole(d.InRepair));
            row.AddCell(HullStatCells.Number(d.Short, d.Short > 0 ? d.Short.ToString(CultureInfo.InvariantCulture) : "-", null));
            if (d.HasStats)
            {
                HullStatCells.AddOne(row, d.Stats, HullStatCells.Roles);
                HullStatCells.AddOne(row, d.Stats, HullStatCells.Size);
                HullStatCells.AddOne(row, d.Stats, HullStatCells.Damage);
                HullStatCells.AddOne(row, d.Stats, HullStatCells.Cargo);
            }
            else for (int i = 0; i < 4; i++) row.AddCell(HullStatCells.Text("", null));
            FieldText note = RosterText.DesignNote(d, designName);
            row.AddCell(new MyGuiControlTable.Cell(note.Value, note.Value, note.Tip, FieldLabel.Colour(note.Tone)));
            rows.Add(row);
        }
        TableRows.Fill(_designs, rows, ref _drawnDesigns);
        if (TableRows.Reselect(_designs, _selectedDesign)) return;
        MyGuiControlTable.Row first = _designs.RowsCount > 0 ? _designs.GetRow(0) : null;
        _selectedDesign = first?.UserData as string;
        if (first != null) _designs.SelectedRowIndex = 0;
    }

    // ---- Owned ships and waiting work ---------------------------------------------------------

    private void RebuildFleet(FleetDoctrineComponent fleet)
    {
        _drawnFleetRevision = fleet.Revision;
        UplinkComponent uplink = UplinkComponent.Instance;
        _fleetUnavailable = !FleetDoctrineComponent.Available
            ? StatusText.NotOffered(uplink != null && uplink.Linked, "the fleet window")
            : !fleet.HasSnapshot ? StatusText.Waiting
            : string.IsNullOrEmpty(fleet.FactionTag) ? Viewer.NoFactionText
            : null;
        if (_fleetUnavailable != null)
        {
            _census.Clear();
            _pressure.Clear();
            _drawnCensus = _drawnPressure = null;
            _selectedCensusId = null;
            _ownedHeading.Text = "";
            _waitingHeading.Text = "";
            _ownedTab.Text = RosterText.TabCaption("Owned ships", 0);
            _waitingTab.Text = RosterText.TabCaption("Waiting for ships", 0);
            return;
        }
        RefreshCensus();
        RefreshPressure(fleet);
    }

    private void RefreshCensus()
    {
        FleetDoctrineComponent fleet = FleetDoctrineComponent.Instance;
        if (fleet == null || _fleetUnavailable != null) return;
        WireRosters? rosters = Snapshot();

        long ships = 0;
        int waiting = 0, repairing = 0;
        var designs = new List<WireFleetCensusRow>(fleet.Census);
        designs.Sort((a, b) => string.Compare(UiText.Design(null, a.PrefabId), UiText.Design(null, b.PrefabId),
            StringComparison.OrdinalIgnoreCase));
        string filter = _censusFilterText.Trim();
        var rows = new List<MyGuiControlTable.Row>();
        foreach (WireFleetCensusRow c in designs)
        {
            ships += c.Parked + c.Flying + c.RepairWaiting + c.Repairing;
            waiting += c.RepairWaiting;
            repairing += c.Repairing;

            string name = UiText.Design(null, c.PrefabId ?? "");
            // Which rosters keep a design is not known until the rosters arrive, and is not "none".
            List<string> keepers = rosters.HasValue ? RosterText.RostersNaming(rosters.Value, c.PrefabId) : null;
            bool unkept = keepers != null && keepers.Count == 0;
            string names = keepers == null ? "" : unkept ? "none" : string.Join(", ", keepers.ToArray());
            if (_onlyUnkept && !unkept) continue;
            if (filter.Length > 0 && !RosterText.Contains(name, filter) && !(!unkept && RosterText.Contains(names, filter))) continue;

            var row = new MyGuiControlTable.Row(c.PrefabId ?? "");
            row.AddCell(HullStatCells.Text(name, "Design id " + c.PrefabId));
            row.AddCell(Whole(c.Parked));
            row.AddCell(Whole(c.Flying));
            row.AddCell(RepairCell(c.RepairWaiting, c.Repairing));
            row.AddCell(keepers == null ? HullStatCells.Text("", null) : Whole(_figures.InRosters(c.PrefabId)));
            row.AddCell(keepers == null ? HullStatCells.Text("", null) : Whole(_figures.Free(c.PrefabId)));
            row.AddCell(new MyGuiControlTable.Cell(names, names,
                unkept ? "No roster names this design. Ships of it that are lost are not replaced." : names,
                unkept ? Palette.Attention : (Color?)null));
            rows.Add(row);
        }
        TableRows.Fill(_census, rows, ref _drawnCensus);
        if (!TableRows.Reselect(_census, _selectedCensusId)) _selectedCensusId = null;
        _ownedHeading.Text = RosterText.OwnedHeading(fleet.Census.Count, ships, waiting + repairing, waiting);
        _ownedTab.Text = RosterText.TabCaption("Owned ships", ships);
    }

    private void RefreshPressure(FleetDoctrineComponent fleet)
    {
        int requests = 0;
        var work = new List<WireDoctrinePressureRow>(fleet.Unlined);
        work.Sort((a, b) => b.Demands != a.Demands
            ? b.Demands.CompareTo(a.Demands)
            : string.Compare(a.Role, b.Role, StringComparison.OrdinalIgnoreCase));
        var rows = new List<MyGuiControlTable.Row>();
        foreach (WireDoctrinePressureRow p in work)
        {
            requests += p.Demands;
            string role = UiText.Role(p.Role ?? "");
            var row = new MyGuiControlTable.Row((p.Role ?? "") + "|" + p.NodeId);
            row.AddCell(HullStatCells.Text(role, null));
            row.AddCell(HullStatCells.Text(UiText.Place(p.NodeName, p.NodeId), UiText.PlaceTip(p.NodeId)));
            row.AddCell(HullStatCells.Number(p.Demands, p.Demands.ToString(CultureInfo.InvariantCulture),
                "Requests for a ship of this role at this station that no roster answers. A Keep for any work "
                + "roster with a design that fits the role answers them."));
            rows.Add(row);
        }
        TableRows.Fill(_pressure, rows, ref _drawnPressure);
        _waitingHeading.Text = RosterText.WaitingHeading(requests);
        _waitingTab.Text = RosterText.TabCaption("Waiting for ships", requests);
    }

    /// <summary>Ships in the yard: not flying, and not destroyed. The split is in the tooltip because
    /// the column is narrow.</summary>
    private static MyGuiControlTable.Cell RepairCell(int waiting, int repairing)
    {
        int total = waiting + repairing;
        return HullStatCells.Number(total, total == 0 ? "-" : total.ToString(CultureInfo.InvariantCulture),
            total == 0
                ? "No ship of this design is in repair."
                : waiting + " waiting for parts, " + repairing + " with parts in and being repaired. "
                  + "Ships in repair still count toward a roster, so their replacements are not built.");
    }

    // ---- Tables -------------------------------------------------------------------------------

    private static MyGuiControlTable.Cell Whole(long value)
    {
        return HullStatCells.Number(value, value.ToString(CultureInfo.InvariantCulture), null);
    }

    // ---- Buttons and status -------------------------------------------------------------------

    private void RefreshButtons(RostersComponent component)
    {
        WireRosters? now = Snapshot();
        bool atLimit = now.HasValue && now.Value.Rosters.Length >= Math.Max(1, now.Value.RosterCap);
        string limit = atLimit ? "At the limit of " + now.Value.RosterCap + " rosters; remove one to make another." : null;
        Viewer.Gate(_new, now.HasValue && !atLimit, limit);
        Viewer.Gate(_newFromWaiting, now.HasValue && !atLimit, limit);
        bool roster = now.HasValue && ShownRoster() != null;
        foreach (MyGuiControlButton b in _rosterButtons) Viewer.Gate(b, roster);
        string noReplace = ReplaceBlocked();
        Viewer.Gate(_replace, noReplace == null, noReplace);
        // Asked again as the last answer ages, while the roster is the one shown.
        if (_lastTab == Tab.Rosters && roster) Report(ShownRoster());
        _history.Enabled = roster && RostersComponent.ReportAvailable;

        // Tactics needs no selection and no roster: tactics are learned whatever the fleet is made of.
        _tactics.Enabled = TacticsComponent.Available;
        _refits.Enabled = FleetDoctrineComponent.Available;
        Viewer.Gate(_decommission, FleetDoctrineComponent.Available && SelectedCensus().HasValue);
    }

    private void RefreshStatus(RostersComponent component)
    {
        string blocked, idle;
        switch (_lastTab)
        {
            case Tab.Owned:
                blocked = _fleetUnavailable;
                idle = _census.RowsCount > 0
                    ? "Select a design to decommission its ships. Refits... updates ships to their design's latest version."
                    : FleetDoctrineComponent.Instance != null && FleetDoctrineComponent.Instance.Census.Count > 0
                        ? "No design matches the filter."
                        : "Your faction owns no ships. A roster builds them: Rosters tab, New roster...";
                break;
            case Tab.Waiting:
                blocked = _fleetUnavailable;
                idle = _pressure.RowsCount > 0 ? "New roster... makes a roster that answers a request." : "";
                break;
            default:
                blocked = _unavailable;
                idle = "Rosters are the only thing that builds your fleet ships. Store lines are separate.";
                break;
        }

        // The newest reply wins, whichever half of the window it answers.
        FleetDoctrineComponent fleet = FleetDoctrineComponent.Instance;
        string message = component.LastCommandMessage;
        DateTime messageUtc = component.LastCommandUtc;
        double seconds = RostersComponent.CommandMessageSeconds;
        if (fleet != null && fleet.LastCommandMessage != null && fleet.LastCommandUtc > messageUtc)
        {
            message = fleet.LastCommandMessage;
            messageUtc = fleet.LastCommandUtc;
            seconds = FleetDoctrineComponent.CommandMessageSeconds;
        }
        string text = _line.Pick(DateTime.UtcNow, message, messageUtc, seconds, blocked ?? Viewer.CommandBlocked, idle);
        _statusWriter.Write(_status, text, ContentWidth, null);
    }

    /// <summary>Shows a message of the window's own in the status line, or of a window that has just closed
    /// onto this one.</summary>
    internal void Flash(string text)
    {
        _line.Flash(text, DateTime.UtcNow);
    }

    // ---- Actions ------------------------------------------------------------------------------

    /// <summary>Why the selected design cannot be replaced from here, or null when it can.</summary>
    private string ReplaceBlocked()
    {
        if (Viewer.CommandBlocked is string blocked) return blocked;
        WireRoster? r = Selected();
        if (r.HasValue && !RostersComponent.SwapAvailable) return "This server does not offer replacing a design yet.";
        if (r.HasValue && RosterTasks.IsKeep(r.Value.Duty))
            return "A Keep for any work roster holds no ships of its own. Change its designs with Edit...";
        return r.HasValue && _designs.SelectedRow?.UserData is string
            ? null
            : "Select a design in the table above first.";
    }

    /// <summary>Opens Replace design on the selected row. The row of the design another is being replaced
    /// with opens that replacement.</summary>
    private void OpenReplace()
    {
        RosterFigures f = _figures.For(ShownRoster());
        string design = _designs.SelectedRow?.UserData as string;
        if (f == null || design == null || ReplaceBlocked() != null) return;
        foreach (RosterFigures.Design d in f.Designs)
            if (string.Equals(d.PrefabId, design, StringComparison.Ordinal) && d.Swaps.Count > 0) design = d.Swaps[0].From;
        RosterSwapScreen.Open(ShownRoster(), design);
    }

    private static void OpenEditor(string rosterId)
    {
        if (Snapshot().HasValue) RosterEditScreen.Open(rosterId);
    }

    private WireRoster? Selected()
    {
        WireRosters? now = Snapshot();
        string id = ShownRoster();
        return now.HasValue && id != null ? RosterText.FindRoster(now.Value, id) : null;
    }

    private void StepPriority(int step)
    {
        WireRoster? r = Selected();
        if (!r.HasValue) return;
        RostersComponent.Instance?.SendCommand("set", r.Value.Id,
            "priority=" + (r.Value.Priority + step).ToString(CultureInfo.InvariantCulture));
    }

    private void ConfirmRemove()
    {
        WireRoster? r = Selected();
        if (!r.HasValue) return;
        RosterFigures f = _figures.For(r.Value.Id);
        string id = r.Value.Id;
        string ships = f == null || f.Keep
            ? "Its ships stay yours and keep working."
            : f.Held + " ship(s) it holds stay yours and go back to ordinary work.";
        Confirm.Ask("Remove roster",
            "Remove " + RosterText.NameOf(r.Value) + "?\n\n"
            + ships + " Nothing is scrapped, and the "
            + "ships it asked your yards for stop being replaced."
            + SwapText.RemoveLines(r.Value, design => RosterText.DesignName(Snapshot() ?? default, design))
            + " A removed roster cannot be restored; you can make a new one.",
            "Remove roster",
            () => RostersComponent.Instance?.SendCommand("remove", id));
    }

    private WireFleetCensusRow? SelectedCensus()
    {
        FleetDoctrineComponent fleet = FleetDoctrineComponent.Instance;
        string id = _census.SelectedRow?.UserData as string;
        if (fleet == null || string.IsNullOrEmpty(id)) return null;
        foreach (WireFleetCensusRow c in fleet.Census)
            if (string.Equals(c.PrefabId, id, StringComparison.Ordinal)) return c;
        return null;
    }

    private void OnDecommissionClicked()
    {
        WireFleetCensusRow? selected = SelectedCensus();
        if (!selected.HasValue) return;
        WireFleetCensusRow c = selected.Value;
        WireRosters? rosters = Snapshot();
        bool kept = !rosters.HasValue || RosterText.RostersNaming(rosters.Value, c.PrefabId).Count > 0;
        string body = "Dismantle every parked ship of " + UiText.Design(null, c.PrefabId) + " (all versions of the "
                      + "design, Store stock included) for its components? " + c.Parked + " parked now."
                      + (c.RepairWaiting + c.Repairing > 0
                          ? " Ships in repair are dismantled too, for what they hold."
                          : "")
                      + (c.Flying > 0
                          ? " The " + c.Flying + " flying are dismantled when they come home."
                          : "")
                      + (kept
                          ? " The design leaves every roster naming it, so it is not rebuilt."
                          : "")
                      + " This cannot be undone.";
        string prefabId = c.PrefabId;
        FactionsUI.Ships.TerminalShipAssetsComponent.ConfirmYesNo("Decommission", body, delegate
        {
            FleetDoctrineComponent component = FleetDoctrineComponent.Instance;
            if (component != null) component.SendCommand(WireDoctrineCommand.Decommission, prefabId, 0);
        }, "Decommission");
    }
}
