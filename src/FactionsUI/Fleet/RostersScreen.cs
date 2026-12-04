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
/// The Rosters window (FAC-593, docs/fleet-doctrine-plan.md → Slice 2 design): the faction's squadron
/// rosters on the left, its named hulls on the right, and the verbs that tie them together. A roster
/// is a named squadron shape with a duty; it keeps the hulls it holds for that duty and builds the
/// ones it is short of.
///
/// <para>Hulls are marked (double-click, or Mark) and then placed in the selected roster, kept in the
/// free pool, or handed back to auto-fill, many at once. Creating and editing rosters goes through the
/// command line at the bottom, which takes the grammar of <c>!factions roster</c>; every action is a
/// roster verb, re-validated by the server.</para>
///
/// <para>Opened from the Fleet window's <b>Rosters...</b> button and drawn over it. Data comes from
/// <see cref="RostersComponent"/>.</para>
/// </summary>
internal sealed class RostersScreen : FactionsWindow
{
    private const int RosterColumns = 5;
    private const int HullColumns = 6;
    private const int ShowAll = 0, ShowRoster = 1, ShowFree = 2;
    /// <summary>Under the wire's per-token cap, so a long selection travels as several tokens.</summary>
    private const int MaxTokenChars = 400;

    private static readonly Vector2 WindowSize = FullSize;

    internal static RostersScreen Instance { get; private set; }

    private MyGuiControlLabel _heading;
    private MyGuiControlLabel _status;
    private MyGuiControlTable _rosters;
    private MyGuiControlTable _hulls;
    private MyGuiControlTextbox _filter;
    private MyGuiControlTextbox _command;
    private MyGuiControlButton _show;
    private readonly List<MyGuiControlButton> _rosterButtons = new List<MyGuiControlButton>();
    private readonly List<MyGuiControlButton> _placeButtons = new List<MyGuiControlButton>();
    private MyGuiControlButton _run;

    private readonly StatusLine _line = new StatusLine();
    private readonly StatusWriter _statusWriter = new StatusWriter();

    private int _drawnRevision = -1;
    private string _selectedRoster;
    private string _selectedHull;
    private readonly HashSet<string> _marked = new HashSet<string>(StringComparer.Ordinal);
    private int _showMode = ShowAll;
    /// <summary>Why the window has nothing to show, or null when it has a snapshot.</summary>
    private string _unavailable;

    private RostersScreen()
        : base(WindowSize)
    {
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
            Plugin.Log("rosters window open failed: " + ex);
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
    }

    public override void OnRemoved()
    {
        if (Instance != this) { base.OnRemoved(); return; }
        RostersComponent.Instance?.SetStreaming(false);
        Instance = null;
        base.OnRemoved();
    }

    // ---- Chrome -------------------------------------------------------------------------------

    public override void RecreateControls(bool constructor)
    {
        base.RecreateControls(constructor);
        AddCaption("Squadron rosters");

        Vector2 topLeft = -WindowSize * 0.5f;
        float left = topLeft.X + LeftMargin;
        float top = topLeft.Y + ContentTop;
        const float sideWidth = 0.42f;
        float rightLeft = left + sideWidth + 0.02f;

        _heading = new MyGuiControlLabel(new Vector2(left, top), null, "", null, HeadingScale, "Blue",
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP);
        Controls.Add(_heading);

        float rowTop = top + 0.04f;
        Controls.Add(new MyGuiControlLabel(new Vector2(left, rowTop + 0.008f), null, "Rosters", null, LabelScale, "Blue",
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP));
        _filter = new MyGuiControlTextbox(defaultText: "", maxLength: 40)
        {
            Position = new Vector2(rightLeft, rowTop),
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Size = new Vector2(0.27f, 0.04f),
            Name = "RostersHullFilter",
        };
        _filter.SetToolTip("Show only ships whose id, name, design, node or roster contains this text.");
        _filter.TextChanged += _ => { if (RostersComponent.Instance != null) RebuildHulls(RostersComponent.Instance); };
        Controls.Add(_filter);
        _show = new MyGuiControlButton(
            position: new Vector2(rightLeft + 0.28f, rowTop),
            visualStyle: MyGuiControlButtonStyleEnum.Rectangular,
            size: new Vector2(0.14f, 0.04f),
            originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            toolTip: "Which ships to list: all of them, the selected roster's, or the free pool's.",
            text: new StringBuilder(ShowText()),
            textScale: 0.7f,
            onButtonClick: _ => CycleShow());
        Controls.Add(_show);

        float tableTop = rowTop + 0.05f;
        _rosters = new MyGuiControlTable
        {
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Position = new Vector2(left, tableTop),
            Size = new Vector2(sideWidth, 0f),
            Name = "Rosters",
            ColumnsCount = RosterColumns,
            VisibleRowsCount = 9,
        };
        _rosters.SetCustomColumnWidths(new float[RosterColumns] { 0.34f, 0.17f, 0.11f, 0.24f, 0.14f });
        _rosters.SetColumnName(0, new StringBuilder("Roster"));
        _rosters.SetColumnName(1, new StringBuilder("Duty"));
        _rosters.SetColumnName(2, new StringBuilder("Sq."));
        _rosters.SetColumnName(3, new StringBuilder("Filled"));
        _rosters.SetColumnName(4, new StringBuilder("Priority"));
        _rosters.ItemSelected += OnRosterSelected;
        Controls.Add(_rosters);

        _hulls = new MyGuiControlTable
        {
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Position = new Vector2(rightLeft, tableTop),
            Size = new Vector2(sideWidth, 0f),
            Name = "RosterHulls",
            ColumnsCount = HullColumns,
            VisibleRowsCount = 9,
        };
        _hulls.SetCustomColumnWidths(new float[HullColumns] { 0.05f, 0.25f, 0.22f, 0.13f, 0.18f, 0.17f });
        _hulls.SetColumnName(0, new StringBuilder("*"));
        _hulls.SetColumnName(1, new StringBuilder("Ship"));
        _hulls.SetColumnName(2, new StringBuilder("Design"));
        _hulls.SetColumnName(3, new StringBuilder("State"));
        _hulls.SetColumnName(4, new StringBuilder("Where"));
        _hulls.SetColumnName(5, new StringBuilder("Roster"));
        _hulls.ItemSelected += OnHullSelected;
        _hulls.ItemDoubleClicked += (t, a) => ToggleMark();
        Controls.Add(_hulls);

        var buttonSize = new Vector2(0.135f, 0.04f);
        const float gap = 0.1425f;
        float buttonTop = tableTop + Math.Max(_rosters.Size.Y, _hulls.Size.Y) + 0.015f;

        _rosterButtons.Clear();
        _rosterButtons.Add(Button(new Vector2(left, buttonTop), buttonSize, "Remove",
            "Delete the selected roster. Its ships go back to the free pool; nothing is scrapped.",
            _ => ConfirmRemove()));
        _rosterButtons.Add(Button(new Vector2(left + gap, buttonTop), buttonSize, "Squadrons +1",
            "Keep one more squadron of this shape. The shortfall is built.",
            _ => StepRoster("squadrons", r => r.Squadrons + 1)));
        _rosterButtons.Add(Button(new Vector2(left + gap * 2f, buttonTop), buttonSize, "Squadrons -1",
            "Keep one fewer. Its ships go back to the free pool; nothing is scrapped.",
            _ => StepRoster("squadrons", r => Math.Max(0, r.Squadrons - 1))));
        _rosterButtons.Add(Button(new Vector2(left, buttonTop + 0.05f), buttonSize, "Priority +1",
            "Fill and build this roster before lower ones.",
            _ => StepRoster("priority", r => r.Priority + 1)));
        _rosterButtons.Add(Button(new Vector2(left + gap, buttonTop + 0.05f), buttonSize, "Priority -1",
            "Fill and build it after the others.",
            _ => StepRoster("priority", r => r.Priority - 1)));
        _rosterButtons.Add(Button(new Vector2(left + gap * 2f, buttonTop + 0.05f), buttonSize, "Clear target",
            "Unbind the roster from its target node: a Raid roster then serves any raid.",
            _ => SendForRoster("set", "target=-")));

        _placeButtons.Clear();
        _placeButtons.Add(Button(new Vector2(rightLeft, buttonTop), buttonSize, "Mark",
            "Mark or unmark the selected ship (double-click does the same). The buttons below act on every "
            + "marked ship, or on the selected one when none is marked.",
            _ => ToggleMark()));
        _placeButtons.Add(Button(new Vector2(rightLeft + gap, buttonTop), buttonSize, "Mark shown",
            "Mark every ship the list shows now.",
            _ => MarkShown()));
        _placeButtons.Add(Button(new Vector2(rightLeft + gap * 2f, buttonTop), buttonSize, "Clear marks",
            "Unmark every ship.",
            _ => { _marked.Clear(); if (RostersComponent.Instance != null) RebuildHulls(RostersComponent.Instance); }));
        _placeButtons.Add(Button(new Vector2(rightLeft, buttonTop + 0.05f), buttonSize, "Place in roster",
            "Put the ships in the selected roster and keep them there: auto-fill will not move them. "
            + "A roster takes only designs it has a slot for.",
            _ => Place("assign")));
        _placeButtons.Add(Button(new Vector2(rightLeft + gap, buttonTop + 0.05f), buttonSize, "Keep free",
            "Take the ships out of their rosters and keep them in the free pool, for ordinary work.",
            _ => Place("unassign")));
        _placeButtons.Add(Button(new Vector2(rightLeft + gap * 2f, buttonTop + 0.05f), buttonSize, "Auto",
            "Hand the ships back to auto-fill, which fills rosters in priority order from free ships.",
            _ => Place("auto")));

        float commandTop = buttonTop + 0.105f;
        Controls.Add(new MyGuiControlLabel(new Vector2(left, commandTop + 0.008f), null, "Command", null, LabelScale, "Blue",
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP));
        _command = new MyGuiControlTextbox(defaultText: "", maxLength: 400)
        {
            Position = new Vector2(left + 0.1f, commandTop),
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Size = new Vector2(0.62f, 0.04f),
            Name = "RostersCommand",
        };
        _command.SetToolTip(CommandHelp);
        Controls.Add(_command);
        _run = Button(new Vector2(left + 0.73f, commandTop), new Vector2(0.13f, 0.04f), "Run",
            "Send the command line to the server.", _ => RunCommand());

        _status = NewStatusLabel(left);
        Controls.Add(_status);
        _drawnRevision = -1;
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
        RostersComponent component = RostersComponent.Instance;
        if (component != null)
        {
            component.SetStreaming(true);
            if (_drawnRevision != component.Revision) Rebuild(component);
            RefreshButtons(component);
            RefreshStatus(component);
        }
        return base.Draw();
    }

    private void Rebuild(RostersComponent component)
    {
        _drawnRevision = component.Revision;
        if (!RostersComponent.Available) { WriteUnavailable("This server does not offer the Rosters window to the client."); return; }
        if (!component.HasSnapshot) { WriteUnavailable("Waiting for the server..."); return; }
        WireRosters s = component.Snapshot;
        if (!s.Ok) { WriteUnavailable(string.IsNullOrEmpty(s.Reason) ? Viewer.NoFactionText : s.Reason); return; }

        _unavailable = null;
        if (!string.IsNullOrEmpty(component.LastRosterId) && FindRoster(s, component.LastRosterId).HasValue
            && _selectedRoster == null)
            _selectedRoster = component.LastRosterId;

        int free = 0;
        foreach (WireHull h in s.Hulls) if (string.IsNullOrEmpty(h.RosterId)) free++;
        _heading.Text = s.Rosters.Length + "/" + s.RosterCap + " rosters  -  " + s.Hulls.Length + " ships, "
                        + free + " in the free pool";

        var live = new HashSet<string>(StringComparer.Ordinal);
        foreach (WireHull h in s.Hulls) live.Add(h.Id);
        _marked.IntersectWith(live);

        TableRows.PreservingScroll(_rosters, () => RebuildRosters(s));
        RebuildHulls(component);
        RefreshCommandTip(s);
    }

    private string _designsTip;

    /// <summary>The command line's tooltip: the grammar, and the designs a roster may name.</summary>
    private void RefreshCommandTip(WireRosters s)
    {
        string designs = s.Designs == null || s.Designs.Length == 0 ? "" : string.Join(", ", s.Designs);
        if (designs == _designsTip || _command == null) return;
        _designsTip = designs;
        _command.SetToolTip(CommandHelp + (designs.Length == 0 ? "" : "\nDesigns your yards can build: " + designs));
    }

    private const string CommandHelp = "A roster command. Examples:\n"
        + "add raid Warship:1,Gunship:4 squadrons=2 name=Strike\n"
        + "add defend Gunship:6 target=<node id>\n"
        + "set R-001 home=<node id> priority=3\n"
        + "name H12 Iron Vigil\n"
        + "Duties: Raid, Defend, Patrol, Standby.";

    private void WriteUnavailable(string message)
    {
        if (_heading != null) _heading.Text = "Squadron rosters";
        _rosters?.Clear();
        _hulls?.Clear();
        _unavailable = message;
    }

    private void RebuildRosters(WireRosters s)
    {
        _rosters.Clear();
        int selectedIndex = -1;
        for (int i = 0; i < s.Rosters.Length; i++)
        {
            WireRoster r = s.Rosters[i];
            long have = 0, want = 0;
            var comp = new StringBuilder();
            foreach (WireRosterSlot slot in r.Slots)
            {
                have += slot.Have;
                want += (long)slot.Count * Math.Max(0, r.Squadrons);
                comp.Append('\n').Append(slot.Count).Append(" x ").Append(slot.PrefabId).Append(" per squadron: ")
                    .Append(slot.Have).Append(" held");
            }
            string detail = r.Id + (string.IsNullOrEmpty(r.Name) ? "" : " \"" + r.Name + "\"") + ", " + r.Duty
                            + (string.IsNullOrEmpty(r.HomeNodeId) ? "" : ", home " + Named(r.HomeLabel, r.HomeNodeId))
                            + (string.IsNullOrEmpty(r.TargetNodeId) ? "" : ", target " + Named(r.TargetLabel, r.TargetNodeId))
                            + comp;
            var row = new MyGuiControlTable.Row(r.Id);
            row.AddCell(new MyGuiControlTable.Cell(string.IsNullOrEmpty(r.Name) ? r.Id : r.Id + " " + r.Name, null, detail));
            row.AddCell(new MyGuiControlTable.Cell(r.Duty + (string.IsNullOrEmpty(r.TargetNodeId) ? "" : " @"), null,
                string.IsNullOrEmpty(r.TargetNodeId) ? DutyText(r.Duty) : DutyText(r.Duty) + " Bound to " + Named(r.TargetLabel, r.TargetNodeId) + "."));
            row.AddCell(new MyGuiControlTable.Cell(r.Squadrons.ToString(CultureInfo.InvariantCulture)));
            row.AddCell(new MyGuiControlTable.Cell(have + "/" + want, null,
                have < want ? (want - have) + " ship(s) short: auto-fill takes free ships first, then the yards build the rest."
                            : "Full."));
            row.AddCell(new MyGuiControlTable.Cell(r.Priority.ToString(CultureInfo.InvariantCulture)));
            _rosters.Add(row);
            if (string.Equals(r.Id, _selectedRoster, StringComparison.Ordinal)) selectedIndex = i;
        }
        if (selectedIndex >= 0) _rosters.SelectedRowIndex = selectedIndex;
        else _selectedRoster = null;
    }

    private void RebuildHulls(RostersComponent component)
    {
        if (_hulls == null || !component.HasSnapshot || !component.Snapshot.Ok) return;
        WireRosters s = component.Snapshot;
        TableRows.PreservingScroll(_hulls, () =>
        {
            _hulls.Clear();
            int selectedIndex = -1, index = 0;
            foreach (WireHull h in Shown(s))
            {
                var row = new MyGuiControlTable.Row(h.Id);
                row.AddCell(new MyGuiControlTable.Cell(_marked.Contains(h.Id) ? "*" : ""));
                row.AddCell(new MyGuiControlTable.Cell(string.IsNullOrEmpty(h.Name) ? h.Id : h.Id + " " + h.Name));
                row.AddCell(new MyGuiControlTable.Cell(h.PrefabId, null, h.PrefabId));
                row.AddCell(new MyGuiControlTable.Cell(h.State));
                row.AddCell(h.State == "Away"
                    ? new MyGuiControlTable.Cell("flying", null, "Flying with fleet " + h.Where + ".")
                    : new MyGuiControlTable.Cell(UiText.Place(h.WhereLabel, h.Where), null, UiText.PlaceTip(h.Where)));
                row.AddCell(new MyGuiControlTable.Cell(
                    string.IsNullOrEmpty(h.RosterId) ? (h.Manual ? "free (kept)" : "free") : h.RosterId + (h.Manual ? " (placed)" : ""),
                    null,
                    h.Manual ? "Placed by hand: auto-fill leaves it where it is. Auto hands it back." : "Placed by auto-fill."));
                _hulls.Add(row);
                if (string.Equals(h.Id, _selectedHull, StringComparison.Ordinal)) selectedIndex = index;
                index++;
            }
            if (selectedIndex >= 0) _hulls.SelectedRowIndex = selectedIndex;
            else _selectedHull = null;
        });
    }

    private IEnumerable<WireHull> Shown(WireRosters s)
    {
        string filter = _filter == null ? "" : (_filter.Text ?? "").Trim();
        foreach (WireHull h in s.Hulls)
        {
            if (_showMode == ShowFree && !string.IsNullOrEmpty(h.RosterId)) continue;
            if (_showMode == ShowRoster && !string.Equals(h.RosterId, _selectedRoster, StringComparison.Ordinal)) continue;
            if (filter.Length > 0 && !Contains(h.Id, filter) && !Contains(h.Name, filter) && !Contains(h.PrefabId, filter)
                && !Contains(h.Where, filter) && !Contains(h.WhereLabel, filter) && !Contains(h.RosterId, filter)) continue;
            yield return h;
        }
    }

    private static bool Contains(string text, string part)
    {
        return !string.IsNullOrEmpty(text) && text.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private void RefreshButtons(RostersComponent component)
    {
        bool ready = RostersComponent.Available && component.HasSnapshot && component.Snapshot.Ok;
        bool roster = ready && _selectedRoster != null;
        foreach (MyGuiControlButton b in _rosterButtons) { b.Enabled = roster; Viewer.GateCommand(b); }
        bool hulls = ready && (_marked.Count > 0 || _selectedHull != null);
        for (int i = 0; i < _placeButtons.Count; i++)
        {
            MyGuiControlButton b = _placeButtons[i];
            if (i < 3) b.Enabled = ready;   // marking is local
            else
            {
                b.Enabled = hulls && (i != 3 || roster);
                Viewer.GateCommand(b);
            }
        }
        if (_run != null) { _run.Enabled = ready; Viewer.GateCommand(_run); }
        if (_show != null) _show.Enabled = ready;
    }

    private void RefreshStatus(RostersComponent component)
    {
        if (_status == null) return;
        DateTime now = DateTime.UtcNow;
        string idle = "";
        if (component.HasSnapshot && component.Snapshot.Ok)
            idle = (component.Snapshot.Rosters.Length == 0
                       ? "No rosters yet. Type one on the command line, e.g. add raid Gunship:4 squadrons=2"
                       : "A roster keeps its ships for its duty and builds what it is short of")
                   + (_marked.Count > 0 ? "   -   " + _marked.Count + " marked" : "");
        string text = _line.Pick(now, component.LastCommandMessage, component.LastCommandUtc,
            RostersComponent.CommandMessageSeconds, _unavailable ?? Viewer.CommandBlocked, idle);
        _statusWriter.Write(_status, text, WindowSize.X - 0.04f, null);
    }

    // ---- Selection ----------------------------------------------------------------------------

    private void OnRosterSelected(MyGuiControlTable table, MyGuiControlTable.EventArgs args)
    {
        _selectedRoster = table.SelectedRow?.UserData as string;
        if (_showMode == ShowRoster && RostersComponent.Instance != null) RebuildHulls(RostersComponent.Instance);
    }

    private void OnHullSelected(MyGuiControlTable table, MyGuiControlTable.EventArgs args)
    {
        _selectedHull = table.SelectedRow?.UserData as string;
    }

    private void ToggleMark()
    {
        if (_selectedHull == null) return;
        if (!_marked.Remove(_selectedHull)) _marked.Add(_selectedHull);
        if (RostersComponent.Instance != null) RebuildHulls(RostersComponent.Instance);
    }

    private void MarkShown()
    {
        RostersComponent component = RostersComponent.Instance;
        if (component == null || !component.HasSnapshot) return;
        foreach (WireHull h in Shown(component.Snapshot)) _marked.Add(h.Id);
        RebuildHulls(component);
    }

    private void CycleShow()
    {
        _showMode = (_showMode + 1) % 3;
        _show.Text = ShowText();
        if (RostersComponent.Instance != null) RebuildHulls(RostersComponent.Instance);
    }

    private string ShowText()
    {
        return _showMode == ShowRoster ? "Show: roster" : _showMode == ShowFree ? "Show: free" : "Show: all";
    }

    private static WireRoster? FindRoster(WireRosters s, string id)
    {
        foreach (WireRoster r in s.Rosters) if (string.Equals(r.Id, id, StringComparison.Ordinal)) return r;
        return null;
    }

    // ---- Actions ------------------------------------------------------------------------------

    private void SendForRoster(string verb, params string[] options)
    {
        if (_selectedRoster == null) return;
        var tokens = new List<string> { verb, _selectedRoster };
        tokens.AddRange(options);
        RostersComponent.Instance?.SendCommand(tokens.ToArray());
    }

    private void StepRoster(string option, Func<WireRoster, int> next)
    {
        RostersComponent component = RostersComponent.Instance;
        if (component == null || _selectedRoster == null) return;
        WireRoster? r = FindRoster(component.Snapshot, _selectedRoster);
        if (!r.HasValue) return;
        SendForRoster("set", option + "=" + next(r.Value).ToString(CultureInfo.InvariantCulture));
    }

    private void Place(string verb)
    {
        var ids = new List<string>(_marked);
        if (ids.Count == 0 && _selectedHull != null) ids.Add(_selectedHull);
        if (ids.Count == 0) return;
        ids.Sort(StringComparer.Ordinal);
        var tokens = new List<string> { verb };
        if (verb == "assign")
        {
            if (_selectedRoster == null) return;
            tokens.Add(_selectedRoster);
        }
        var chunk = new StringBuilder();
        foreach (string id in ids)
        {
            if (chunk.Length + id.Length + 1 > MaxTokenChars) { tokens.Add(chunk.ToString()); chunk.Clear(); }
            if (chunk.Length > 0) chunk.Append(',');
            chunk.Append(id);
        }
        if (chunk.Length > 0) tokens.Add(chunk.ToString());
        RostersComponent.Instance?.SendCommand(tokens.ToArray());
        _marked.Clear();
    }

    private void RunCommand()
    {
        string line = (_command.Text ?? "").Trim();
        if (line.StartsWith("!factions roster", StringComparison.OrdinalIgnoreCase)) line = line.Substring(16).Trim();
        else if (line.StartsWith("roster ", StringComparison.OrdinalIgnoreCase)) line = line.Substring(7).Trim();
        if (line.Length == 0) return;
        RostersComponent.Instance?.SendCommand(line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries));
        _command.Text = "";
    }

    /// <summary>A node for a tooltip: its name, with the id the command line takes.</summary>
    private static string Named(string label, string nodeId)
    {
        return UiText.Place(label, nodeId) + " (" + nodeId + ")";
    }

    private void ConfirmRemove()
    {
        RostersComponent component = RostersComponent.Instance;
        if (component == null || _selectedRoster == null) return;
        WireRoster? r = FindRoster(component.Snapshot, _selectedRoster);
        if (!r.HasValue) return;
        int held = 0;
        foreach (WireRosterSlot slot in r.Value.Slots) held += slot.Have;
        string id = r.Value.Id;
        Confirm.Ask("Remove roster",
            "Remove roster " + id + (string.IsNullOrEmpty(r.Value.Name) ? "" : " \"" + r.Value.Name + "\"") + "?\n\n"
            + held + " ship(s) it holds go back to the free pool. Nothing is scrapped, and builds it asked for stop "
            + "being replaced. The roster cannot be restored; you can add a new one.",
            "Remove roster",
            () => RostersComponent.Instance?.SendCommand("remove", id));
    }

    private static string DutyText(string duty)
    {
        switch (duty)
        {
            case "Raid": return "Flies your raids: a raid on its target, or any raid when it has none.";
            case "Defend": return "Stationed at its node, where it counts toward that node's defence.";
            case "Patrol": return "Flies the patrols that guard its target node.";
            default: return "Held in reserve at home.";
        }
    }
}
