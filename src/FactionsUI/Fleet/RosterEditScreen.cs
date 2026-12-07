using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Factions.Wire;
using FactionsUI.Settings;
using Sandbox;
using Sandbox.Game.Entities.Character;
using Sandbox.Game.World;
using Sandbox.Graphics.GUI;
using VRage.Game;
using VRage.Game.Entity;
using VRage.Utils;
using VRageMath;

namespace FactionsUI.Fleet;

/// <summary>
/// The roster editor behind <b>New roster...</b> and <b>Edit...</b> (docs/client-plugin.md → Part 34):
/// a list of designs with how many of each are built and in no roster, the number of each this roster
/// takes per squadron, and below it the roster's task and the station it works from.
///
/// <para>Starred designs and the faction's own head the list; the rest are hidden until "Show all" is
/// ticked. Stars are this player's, kept in the client's settings. Save sends one <c>add</c> or
/// <c>set</c>, and the editor stays open with what was entered until the server accepts it.</para>
/// </summary>
internal sealed class RosterEditScreen : FactionsWindow
{
    private static readonly Vector2 WindowSize = new Vector2(0.9f, 0.9f);

    private const int ColStar = 0, ColDesign = 1, ColBuilt = 2, ColPer = 3, ColStats = 4;
    private const int Columns = ColStats + HullStatCells.Count;
    /// <summary>Below SE's 0.8 table default: eleven columns share the window's width.</summary>
    private const float DesignTextScale = 0.65f;
    private const long NoStationKey = -1;

    internal static RosterEditScreen Instance { get; private set; }

    /// <summary>The roster being edited, or null for a new one. Set once, by <see cref="Load"/>, when
    /// the editor was opened from a station's Mine here... and that station already has a Mine roster.</summary>
    private string _rosterId;
    /// <summary>Opened from a station's Mine here...: a new roster mines from this station.</summary>
    private readonly string _mineHome;
    /// <summary>Whether the fields have been filled from a snapshot. Opened from a station window, the
    /// editor can be up before the roster list has arrived.</summary>
    private bool _loaded;
    private MyGuiControlLabel _caption;

    private MyGuiControlTextbox _name;
    private MyGuiControlTextbox _squadrons;
    private MyGuiControlTextbox _filter;
    private MyGuiControlCheckbox _showAll;
    private MyGuiControlTable _designs;
    private MyGuiControlButton _star;
    private MyGuiControlButton _less;
    private MyGuiControlButton _more;
    private MyGuiControlButton _clear;
    private MyGuiControlCombobox _task;
    private MyGuiControlLabel _taskText;
    /// <summary>Mine rosters: how the selected design suits the chosen station's deposits.</summary>
    private MyGuiControlLabel _fitHint;
    private MyGuiControlCombobox _station;
    private MyGuiControlLabel _listHint;
    private MyGuiControlLabel _status;
    private MyGuiControlButton _save;

    /// <summary>Per-squadron count per design, in the order the designs were added.</summary>
    private readonly List<KeyValuePair<string, int>> _slots = new List<KeyValuePair<string, int>>();
    private string _selectedDesign;
    private int _drawnRevision = -1;
    private WireRosterStation[] _stationList = new WireRosterStation[0];

    private int _sentSerial = -1;
    private string _message;

    private RosterEditScreen(string rosterId, string mineHome)
        : base(WindowSize)
    {
        _rosterId = rosterId;
        _mineHome = mineHome;
        RecreateControls(constructor: true);
        Load();
    }

    internal static void Open(string rosterId)
    {
        Open(rosterId, null);
    }

    /// <summary>A station window's Mine here...: edits the Mine roster homed at
    /// <paramref name="nodeId"/>, or starts a new one that mines from it.</summary>
    internal static void OpenMineHere(string nodeId)
    {
        if (string.IsNullOrEmpty(nodeId)) return;
        Open(null, nodeId);
    }

    private static void Open(string rosterId, string mineHome)
    {
        try
        {
            if (Instance != null) return;
            MyGuiSandbox.AddScreen(new RosterEditScreen(rosterId, mineHome));
        }
        catch (Exception ex)
        {
            Plugin.Log("roster editor open failed: " + ex);
        }
    }

    public override string GetFriendlyName()
    {
        return "FactionsUI.RosterEditScreen";
    }

    public override void LoadContent()
    {
        base.LoadContent();
        Instance = this;
        RostersComponent.Instance?.SetStreaming(true);
    }

    public override void OnRemoved()
    {
        if (Instance == this) Instance = null;
        // The Fleet window re-subscribes every frame it is up; opened from a station window there is
        // no other subscriber.
        if (RostersScreen.Instance == null) RostersComponent.Instance?.SetStreaming(false);
        base.OnRemoved();
    }

    // ---- Chrome -------------------------------------------------------------------------------

    public override void RecreateControls(bool constructor)
    {
        base.RecreateControls(constructor);
        _caption = AddCaption(_rosterId == null ? "New roster" : "Edit roster");

        Vector2 topLeft = -WindowSize * 0.5f;
        float left = topLeft.X + LeftMargin;
        float width = WindowSize.X - 2f * LeftMargin;
        float row = topLeft.Y + ContentTop;

        AddLabel(new Vector2(left, row + 0.008f), "Name");
        _name = AddTextbox(new Vector2(left + 0.09f, row), new Vector2(0.32f, 0.04f), "RosterName", 32,
            "What the roster is called in your lists. Optional.");
        AddLabel(new Vector2(left + 0.45f, row + 0.008f), "Squadrons");
        _squadrons = AddTextbox(new Vector2(left + 0.58f, row), new Vector2(0.08f, 0.04f), "RosterSquadrons", 4,
            "How many squadrons of this make-up the roster keeps. Each squadron takes the numbers below.");

        row += 0.055f;
        AddLabel(new Vector2(left, row + 0.008f), "Designs");
        _filter = AddTextbox(new Vector2(left + 0.09f, row), new Vector2(0.25f, 0.04f), "RosterDesignFilter", 40,
            "Show only designs whose name, role, size or thrust contains this text.");
        _filter.TextChanged += _ => RebuildDesigns();
        _showAll = new MyGuiControlCheckbox(
            position: new Vector2(left + 0.36f, row),
            originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            toolTip: "List every design your yards can build, not only starred designs and your own.",
            isChecked: false);
        _showAll.IsCheckedChanged = b => RebuildDesigns();
        Controls.Add(_showAll);
        AddLabel(new Vector2(left + 0.41f, row + 0.008f), "Show all");
        _star = Button(new Vector2(left + width - 0.16f, row), new Vector2(0.16f, 0.04f), "Star",
            "Star or unstar the selected design. Starred designs head this list; the stars are yours, kept on this computer.",
            _ => ToggleStar());

        row += 0.05f;
        _designs = new MyGuiControlTable
        {
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Position = new Vector2(left, row),
            Size = new Vector2(width, 0f),
            Name = "RosterDesigns",
            ColumnsCount = Columns,
            VisibleRowsCount = 9,
        };
        TableRows.SetTextScale(_designs, DesignTextScale);
        _designs.SetCustomColumnWidths(new float[Columns]
            { 0.03f, 0.22f, 0.09f, 0.09f, 0.14f, 0.05f, 0.10f, 0.08f, 0.07f, 0.05f, 0.08f });
        _designs.SetColumnName(ColStar, new StringBuilder("*"));
        _designs.SetColumnName(ColDesign, new StringBuilder("Design"));
        _designs.SetColumnName(ColBuilt, new StringBuilder("Built (free)"));
        _designs.SetColumnName(ColPer, new StringBuilder("Per (total)"));
        for (int i = 0; i < HullStatCells.Count; i++)
            _designs.SetColumnName(ColStats + i, new StringBuilder(HullStatCells.Titles[i]));
        for (int i = 0; i < Columns; i++) _designs.SetColumnComparison(i, HullStatCells.Compare);
        _designs.ItemSelected += (t, a) => _selectedDesign = t.SelectedRow?.UserData as string;
        // A header click has already sorted, and sorting drops the selection.
        _designs.ColumnClicked += (t, c) => ReselectDesign();
        _designs.ItemDoubleClicked += (t, a) =>
        {
            _selectedDesign = t.SelectedRow?.UserData as string;
            Step(+1);
        };
        Controls.Add(_designs);

        row = _designs.Position.Y + _designs.Size.Y + 0.01f;
        var small = new Vector2(0.10f, 0.04f);
        _less = Button(new Vector2(left, row), small, "-1", "One fewer of the selected design per squadron.", _ => Step(-1));
        _more = Button(new Vector2(left + 0.11f, row), small, "+1",
            "One more of the selected design per squadron. Double-clicking a design does the same.", _ => Step(+1));
        _clear = Button(new Vector2(left + 0.22f, row), new Vector2(0.16f, 0.04f), "Take out",
            "Take the selected design out of this roster.", _ => SetCount(_selectedDesign, 0));
        _listHint = AddLabel(new Vector2(left + 0.40f, row + 0.01f), "", 0.65f);

        row += 0.065f;
        AddLabel(new Vector2(left, row + 0.008f), "Task");
        _task = AddCombo(new Vector2(left + 0.09f, row), new Vector2(0.32f, 0.04f), "RosterTask");
        for (int i = 0; i < RosterTasks.All.Length; i++)
            _task.AddItem(i, RosterTasks.All[i].Label, null, RosterTasks.All[i].Description, false);
        _task.ItemSelected += RefreshTaskText;
        AddLabel(new Vector2(left + 0.45f, row + 0.008f), "Station");
        _station = AddCombo(new Vector2(left + 0.55f, row), new Vector2(width - 0.55f, 0.04f), "RosterStation");

        row += 0.05f;
        _taskText = AddLabel(new Vector2(left, row), "", 0.65f);
        _fitHint = AddLabel(new Vector2(left, row + 0.035f), "", 0.65f);

        float buttonTop = -topLeft.Y - 0.10f;
        _save = Button(new Vector2(left, buttonTop), new Vector2(0.16f, 0.04f), _rosterId == null ? "Make roster" : "Save",
            "Send the roster to the server. This editor closes once the server accepts it.", _ => OnSave());
        Button(new Vector2(left + 0.175f, buttonTop), new Vector2(0.16f, 0.04f), "Cancel",
            "Close without changing anything.", _ => CloseScreen()).Enabled = true;

        _status = AddLabel(new Vector2(left, -topLeft.Y - 0.05f), "", 0.7f);
    }

    private MyGuiControlLabel AddLabel(Vector2 position, string text, float scale = LabelScale)
    {
        var label = new MyGuiControlLabel(position, null, text, null, scale, "Blue",
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP);
        Controls.Add(label);
        return label;
    }

    private MyGuiControlTextbox AddTextbox(Vector2 position, Vector2 size, string name, int maxLength, string tooltip)
    {
        var box = new MyGuiControlTextbox(defaultText: "", maxLength: maxLength)
        {
            Position = position,
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Size = size,
            Name = name,
        };
        box.SetToolTip(tooltip);
        Controls.Add(box);
        return box;
    }

    private MyGuiControlCombobox AddCombo(Vector2 position, Vector2 size, string name)
    {
        var combo = new MyGuiControlCombobox
        {
            Position = position,
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Size = size,
            Name = name,
        };
        Controls.Add(combo);
        return combo;
    }

    private MyGuiControlButton Button(Vector2 position, Vector2 size, string text, string tooltip,
                                      Action<MyGuiControlButton> onClick)
    {
        var button = new MyGuiControlButton(
            position: position,
            visualStyle: MyGuiControlButtonStyleEnum.Rectangular,
            size: size,
            originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            toolTip: tooltip,
            text: new StringBuilder(text),
            textScale: 0.7f,
            onButtonClick: onClick);
        Controls.Add(button);
        return button;
    }

    // ---- Load ---------------------------------------------------------------------------------

    /// <summary>Fills the fields from the roster being edited, or with a new roster's defaults: one
    /// squadron, holding at the station nearest the player.</summary>
    private void Load()
    {
        RostersComponent component = RostersComponent.Instance;
        if (component == null || !component.HasSnapshot || !component.Snapshot.Ok) return;
        _loaded = true;
        WireRosters s = component.Snapshot;
        _stationList = s.Stations ?? new WireRosterStation[0];

        if (_rosterId == null && _mineHome != null)
        {
            foreach (WireRoster r in s.Rosters)
                if (string.Equals(r.Duty, "Mine", StringComparison.Ordinal)
                    && string.Equals(r.HomeNodeId, _mineHome, StringComparison.Ordinal)) { _rosterId = r.Id; break; }
            if (_rosterId != null)
            {
                if (_caption != null) _caption.Text = "Edit roster";
                if (_save != null) _save.Text = "Save";
            }
        }

        WireRoster? found = _rosterId == null ? null : RostersScreen.FindRoster(s, _rosterId);
        string stationId;
        int taskIndex;
        if (found.HasValue)
        {
            WireRoster r = found.Value;
            _name.Text = r.Name ?? "";
            _squadrons.Text = r.Squadrons.ToString(CultureInfo.InvariantCulture);
            foreach (WireRosterSlot slot in r.Slots) _slots.Add(new KeyValuePair<string, int>(slot.PrefabId, slot.Count));
            taskIndex = RosterTasks.IndexOf(r.Duty);
            RostersScreen.StationText(r, out stationId);
        }
        else if (_mineHome != null)
        {
            _squadrons.Text = "1";
            _name.Text = "Miners";
            taskIndex = RosterTasks.IndexOf("Mine");
            stationId = _mineHome;
        }
        else
        {
            _squadrons.Text = "1";
            taskIndex = RosterTasks.IndexOf("Standby");
            stationId = NearestStation();
        }

        _station.ClearItems();
        _station.AddItem(NoStationKey, "No station", null, "The roster is not tied to a station. A Raid roster then serves any raid.", false);
        for (int i = 0; i < _stationList.Length; i++)
            _station.AddItem(i, UiText.Place(_stationList[i].Label, _stationList[i].Id), null, UiText.PlaceTip(_stationList[i].Id), false);
        long stationKey = NoStationKey;
        for (int i = 0; i < _stationList.Length; i++)
            if (string.Equals(_stationList[i].Id, stationId, StringComparison.Ordinal)) stationKey = i;
        _station.SelectItemByKey(stationKey, false);
        _task.SelectItemByKey(taskIndex, false);
        RefreshTaskText();
        RebuildDesigns();
    }

    /// <summary>The id of the faction's station nearest the player's ship or character, or null.</summary>
    private string NearestStation()
    {
        try
        {
            if (MySession.Static == null || _stationList.Length == 0) return null;
            MyEntity anchor = MySession.Static.TopMostControlledEntity;
            Vector3D here;
            if (anchor != null && anchor.PositionComp != null) here = anchor.PositionComp.GetPosition();
            else
            {
                MyCharacter character = MySession.Static.LocalCharacter;
                if (character == null || character.PositionComp == null) return null;
                here = character.PositionComp.GetPosition();
            }
            string best = null;
            double bestDistance = double.MaxValue;
            foreach (WireRosterStation st in _stationList)
            {
                double dx = here.X - st.X * 1000.0, dy = here.Y - st.Y * 1000.0, dz = here.Z - st.Z * 1000.0;
                double d = dx * dx + dy * dy + dz * dz;
                if (d < bestDistance) { bestDistance = d; best = st.Id; }
            }
            return best;
        }
        catch
        {
            return null;
        }
    }

    // ---- Frame --------------------------------------------------------------------------------

    public override bool Draw()
    {
        RostersComponent component = RostersComponent.Instance;
        if (component != null)
        {
            component.SetStreaming(true);
            if (!_loaded) Load();
            if (_drawnRevision != component.Revision)
            {
                _drawnRevision = component.Revision;
                RebuildDesigns();
            }
            if (_sentSerial >= 0 && component.CommandSerial != _sentSerial)
            {
                _sentSerial = -1;
                if (component.LastCommandOk) { CloseScreen(); return base.Draw(); }
                _message = component.LastCommandMessage;
            }
            RefreshButtons(component);
            RefreshFit(component);
        }
        if (_status != null) _status.Text = _message ?? (Viewer.CommandBlocked ?? "");
        return base.Draw();
    }

    private void RefreshButtons(RostersComponent component)
    {
        bool ready = RostersComponent.Available && component.HasSnapshot && component.Snapshot.Ok;
        bool design = ready && _selectedDesign != null;
        if (_star != null)
        {
            _star.Enabled = design;
            _star.Text = design && IsStarred(_selectedDesign) ? "Unstar" : "Star";
        }
        if (_less != null) _less.Enabled = design && CountOf(_selectedDesign) > 0;
        if (_more != null) _more.Enabled = design;
        if (_clear != null) _clear.Enabled = design && CountOf(_selectedDesign) > 0;
        if (_save != null)
        {
            _save.Enabled = ready && _sentSerial < 0;
            Viewer.GateCommand(_save);
        }
    }

    /// <summary>For a Mine roster, the server's verdict on the selected design against the chosen
    /// station's deposits, so a design that cannot fly them, or brings home part of a hold, is seen
    /// before the roster is saved. Blank for any other task, or on a server that does not answer.</summary>
    private void RefreshFit(RostersComponent component)
    {
        if (_fitHint == null) return;
        string text = "";
        long taskKey = _task == null ? -1 : _task.GetSelectedKey();
        long stationKey = _station == null ? NoStationKey : _station.GetSelectedKey();
        bool mine = taskKey >= 0 && taskKey < RosterTasks.All.Length
                    && string.Equals(RosterTasks.All[taskKey].Duty, "Mine", StringComparison.Ordinal);
        if (mine && _selectedDesign != null && stationKey >= 0 && stationKey < _stationList.Length
            && RostersComponent.FitAvailable && component.HasSnapshot)
        {
            string design = RostersScreen.DesignName(component.Snapshot, _selectedDesign);
            if (!component.TryGetFit(_stationList[stationKey].Id, _selectedDesign, out WireRosterFit? fit))
                text = "Checking " + design + " against this station's deposits...";
            else if (!fit.HasValue)
                text = "This station has no deposits in reach to mine.";
            else if (string.IsNullOrEmpty(fit.Value.Fit))
                text = design + " can fly to all " + fit.Value.Deposits + (fit.Value.Deposits == 1 ? " deposit" : " deposits")
                       + " in reach and lifts home "
                       + (fit.Value.MedianLoadPercent >= 100 ? "a full hold." : "about " + fit.Value.MedianLoadPercent + "% of its hold.");
            else
                text = "Warning: " + design + " " + fit.Value.FitText + ".";
        }
        _fitHint.Text = text;
    }

    private void RefreshTaskText()
    {
        if (_taskText == null || _task == null) return;
        long key = _task.GetSelectedKey();
        bool known = key >= 0 && key < RosterTasks.All.Length;
        _taskText.Text = known ? RosterTasks.All[key].Description : "";
        // Keep's ships are free for any job wherever they are, so the roster names no station.
        bool keep = known && RosterTasks.IsKeep(RosterTasks.All[key].Duty);
        if (_station != null)
        {
            if (keep && _station.GetSelectedKey() != NoStationKey) _station.SelectItemByKey(NoStationKey, false);
            _station.Enabled = !keep;
        }
    }

    // ---- Designs ------------------------------------------------------------------------------

    private struct DesignRow
    {
        internal string PrefabId;
        internal string Name;
        internal bool Own;
        internal bool Starred;
        internal int Built;
        internal int Free;
        internal int Per;
        internal bool HasStats;
        internal WireBuildPrefab Stats;
    }

    private void RebuildDesigns()
    {
        if (_designs == null) return;
        RostersComponent component = RostersComponent.Instance;
        if (component == null || !component.HasSnapshot || !component.Snapshot.Ok) return;
        WireRosters s = component.Snapshot;

        var built = new Dictionary<string, int>(StringComparer.Ordinal);
        var free = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (WireHull h in s.Hulls)
        {
            if (h.State == "Listed") continue;
            Bump(built, h.PrefabId);
            if (string.IsNullOrEmpty(h.RosterId)) Bump(free, h.PrefabId);
        }

        var rows = new List<DesignRow>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (s.DesignInfo != null && s.DesignInfo.Length > 0)
            foreach (WireRosterDesign d in s.DesignInfo) AddRow(rows, seen, d, built, free);
        else if (s.Designs != null)
            foreach (string id in s.Designs) AddRow(rows, seen, new WireRosterDesign { PrefabId = id }, built, free);
        foreach (KeyValuePair<string, int> slot in _slots)
            AddRow(rows, seen, new WireRosterDesign { PrefabId = slot.Key }, built, free);

        bool anyShort = false;
        foreach (DesignRow r in rows) if (r.Starred || r.Own || r.Per > 0) { anyShort = true; break; }
        bool showAll = (_showAll != null && _showAll.IsChecked) || !anyShort;
        string filter = _filter == null ? "" : (_filter.Text ?? "").Trim();

        rows.Sort((a, b) =>
        {
            int rank = Rank(a).CompareTo(Rank(b));
            return rank != 0 ? rank : string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase);
        });

        int squadrons = ParseSquadrons();
        int hidden = 0;
        TableRows.PreservingScroll(_designs, () =>
        {
            _designs.Clear();
            int selectedIndex = -1;
            foreach (DesignRow r in rows)
            {
                if (!showAll && !r.Starred && !r.Own && r.Per == 0) { hidden++; continue; }
                if (!MatchesFilter(r, filter)) continue;
                var row = new MyGuiControlTable.Row(r.PrefabId);
                row.AddCell(new MyGuiControlTable.Cell(r.Starred ? "*" : "", r.Starred ? "*" : "", r.Starred ? "Starred" : null));
                bool stranded = r.HasStats && !r.Stats.CanFlyFromHere;
                row.AddCell(new MyGuiControlTable.Cell(r.Name, r.Name,
                    (r.Own ? "Your faction's design. " : "")
                    + (stranded ? "None of your shipyards can launch this design. " : "")
                    + "Design id " + r.PrefabId,
                    stranded ? Palette.HullCannotLeave : (Color?)null));
                row.AddCell(new MyGuiControlTable.Cell(
                    r.Built.ToString(CultureInfo.InvariantCulture) + " (" + r.Free.ToString(CultureInfo.InvariantCulture) + ")",
                    (double)r.Built,
                    r.Built + " of this design built and yours; " + r.Free
                    + " of them in no roster, which a roster that needs this design takes first."));
                Color? chosen = r.Per > 0 ? Palette.Good : (Color?)null;
                row.AddCell(new MyGuiControlTable.Cell(
                    r.Per > 0 ? r.Per.ToString(CultureInfo.InvariantCulture) + " (" + (r.Per * squadrons).ToString(CultureInfo.InvariantCulture) + ")" : "-",
                    (double)r.Per,
                    "How many of this design each squadron takes, and in brackets how many the roster keeps: "
                    + "per squadron times squadrons.", chosen));
                if (r.HasStats) HullStatCells.Add(row, r.Stats, null);
                else HullStatCells.AddBlank(row);
                _designs.Add(row);
            }
            // The column the player last clicked survives a rebuild; until one is clicked the
            // order is starred, own, in this roster, then the rest.
            _designs.Sort(switchSort: false);
            for (int i = 0; i < _designs.RowsCount; i++)
                if (string.Equals(_designs.GetRow(i).UserData as string, _selectedDesign, StringComparison.Ordinal))
                    selectedIndex = i;
            if (selectedIndex >= 0) _designs.SelectedRowIndex = selectedIndex;
            else _selectedDesign = null;
        });

        if (_listHint != null)
            _listHint.Text = !anyShort
                ? "Star the designs you use to keep this list short."
                : hidden > 0 ? hidden + " design(s) hidden: tick Show all to see them." : "";
    }

    private static int Rank(DesignRow r)
    {
        return r.Starred ? 0 : r.Own ? 1 : r.Per > 0 ? 2 : 3;
    }

    private void AddRow(List<DesignRow> rows, HashSet<string> seen, WireRosterDesign design,
                        Dictionary<string, int> built, Dictionary<string, int> free)
    {
        string prefabId = design.PrefabId;
        if (string.IsNullOrEmpty(prefabId) || !seen.Add(prefabId)) return;
        built.TryGetValue(prefabId, out int b);
        free.TryGetValue(prefabId, out int f);
        rows.Add(new DesignRow
        {
            PrefabId = prefabId,
            Name = UiText.Design(design.Label, prefabId),
            Own = design.Own,
            Starred = IsStarred(prefabId),
            Built = b,
            Free = f,
            Per = CountOf(prefabId),
            HasStats = design.HasStats,
            Stats = design.Stats,
        });
    }

    /// <summary>The filter matches a design's name or id, and its roles, size or thrust once the
    /// server has sent them.</summary>
    private static bool MatchesFilter(DesignRow r, string filter)
    {
        if (filter.Length == 0) return true;
        if (Contains(r.Name, filter) || Contains(r.PrefabId, filter)) return true;
        if (!r.HasStats) return false;
        if (Contains(r.Stats.GridSize, filter) || Contains(HullStatCells.Thrust(r.Stats), filter)) return true;
        if (r.Stats.Roles != null)
            foreach (string role in r.Stats.Roles)
                if (Contains(role, filter) || Contains(UiText.Role(role), filter)) return true;
        return false;
    }

    private static bool Contains(string text, string filter)
    {
        return !string.IsNullOrEmpty(text) && text.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0;
    }

    /// <summary>Puts the table's selection back on <see cref="_selectedDesign"/> after a header-click sort.</summary>
    private void ReselectDesign()
    {
        if (_designs == null) return;
        for (int i = 0; i < _designs.RowsCount; i++)
            if (string.Equals(_designs.GetRow(i).UserData as string, _selectedDesign, StringComparison.Ordinal))
            {
                _designs.SelectedRowIndex = i;
                return;
            }
        _designs.SelectedRowIndex = null;
    }

    private static void Bump(Dictionary<string, int> counts, string key)
    {
        if (string.IsNullOrEmpty(key)) return;
        counts.TryGetValue(key, out int n);
        counts[key] = n + 1;
    }

    private int CountOf(string prefabId)
    {
        if (prefabId == null) return 0;
        foreach (KeyValuePair<string, int> slot in _slots)
            if (string.Equals(slot.Key, prefabId, StringComparison.Ordinal)) return slot.Value;
        return 0;
    }

    private void Step(int step)
    {
        if (_selectedDesign == null) return;
        SetCount(_selectedDesign, Math.Max(0, CountOf(_selectedDesign) + step));
    }

    private void SetCount(string prefabId, int count)
    {
        if (prefabId == null) return;
        for (int i = 0; i < _slots.Count; i++)
        {
            if (!string.Equals(_slots[i].Key, prefabId, StringComparison.Ordinal)) continue;
            if (count <= 0) _slots.RemoveAt(i);
            else _slots[i] = new KeyValuePair<string, int>(prefabId, count);
            RebuildDesigns();
            return;
        }
        if (count > 0) _slots.Add(new KeyValuePair<string, int>(prefabId, count));
        RebuildDesigns();
    }

    private static bool IsStarred(string prefabId)
    {
        return prefabId != null && Config.Current.FavouriteDesigns.Contains(prefabId);
    }

    private void ToggleStar()
    {
        if (_selectedDesign == null) return;
        List<string> stars = Config.Current.FavouriteDesigns;
        if (!stars.Remove(_selectedDesign)) stars.Add(_selectedDesign);
        try { ConfigStorage.Save(Config.Current); }
        catch (Exception ex) { Plugin.Log("favourite designs save failed: " + ex.Message); }
        RebuildDesigns();
    }

    private int ParseSquadrons()
    {
        int n;
        return int.TryParse((_squadrons?.Text ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out n) && n >= 0 ? n : 1;
    }

    // ---- Save ---------------------------------------------------------------------------------

    private void OnSave()
    {
        RostersComponent component = RostersComponent.Instance;
        if (component == null) return;
        if (_slots.Count == 0) { _message = "Pick at least one design: select it and press +1, or double-click it."; return; }
        int squadrons;
        if (!int.TryParse((_squadrons.Text ?? "").Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out squadrons)
            || squadrons < 0)
        {
            _message = "Squadrons takes a whole number, 0 or more.";
            return;
        }

        long taskKey = _task.GetSelectedKey();
        RosterTasks.Task task = RosterTasks.All[taskKey >= 0 && taskKey < RosterTasks.All.Length ? taskKey : RosterTasks.All.Length - 1];
        long stationKey = _station.GetSelectedKey();
        string stationId = stationKey >= 0 && stationKey < _stationList.Length ? _stationList[stationKey].Id : "-";

        var slots = new StringBuilder();
        foreach (KeyValuePair<string, int> slot in _slots)
        {
            if (slots.Length > 0) slots.Append(',');
            slots.Append(slot.Key).Append(':').Append(slot.Value.ToString(CultureInfo.InvariantCulture));
        }

        var tokens = new List<string>();
        if (_rosterId == null)
        {
            tokens.Add("add");
            tokens.Add(task.Duty);
            tokens.Add(slots.ToString());
        }
        else
        {
            tokens.Add("set");
            tokens.Add(_rosterId);
            tokens.Add("duty=" + task.Duty);
            tokens.Add("slots=" + slots);
        }
        tokens.Add("squadrons=" + squadrons.ToString(CultureInfo.InvariantCulture));
        if (!RosterTasks.IsKeep(task.Duty)) tokens.Add((task.UsesTarget ? "target=" : "home=") + stationId);
        string name = (_name.Text ?? "").Trim();
        if (name.Length > 0 || _rosterId != null) tokens.Add("name=" + name);

        _message = "Sending...";
        _sentSerial = component.CommandSerial;
        component.SendCommand(tokens.ToArray());
    }
}
