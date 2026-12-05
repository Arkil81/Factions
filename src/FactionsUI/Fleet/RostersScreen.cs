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
/// The Rosters window (docs/client-plugin.md → Part 34): the faction's squadron rosters, one row each,
/// with what each is made of and where it works. A roster is edited in <see cref="RosterEditScreen"/>:
/// its designs and their numbers, its task and its station. Rosters fill themselves from built ships
/// of their designs and build the rest; ships are never picked here.
///
/// <para>Opened from the Fleet window's <b>Rosters...</b> button and drawn over it. Data comes from
/// <see cref="RostersComponent"/>; every action is a roster verb, re-validated by the server.</para>
/// </summary>
internal sealed class RostersScreen : FactionsWindow
{
    private const int Columns = 6;
    private const int ColRoster = 0, ColTask = 1, ColStation = 2, ColSquadrons = 3, ColShips = 4, ColPriority = 5;

    private static readonly Vector2 WindowSize = FullSize;

    internal static RostersScreen Instance { get; private set; }

    private MyGuiControlLabel _heading;
    private MyGuiControlLabel _status;
    private MyGuiControlTable _rosters;
    private MyGuiControlMultilineText _detail;
    private MyGuiControlButton _new;
    private readonly List<MyGuiControlButton> _rosterButtons = new List<MyGuiControlButton>();

    private readonly StatusLine _line = new StatusLine();
    private readonly StatusWriter _statusWriter = new StatusWriter();

    private int _drawnRevision = -1;
    private string _selectedRoster;
    private int _selectedFromReply = -1;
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
        AddCaption("Rosters");

        Vector2 topLeft = -WindowSize * 0.5f;
        float left = topLeft.X + LeftMargin;
        float top = topLeft.Y + ContentTop;
        float width = WindowSize.X - 2f * LeftMargin;

        _heading = new MyGuiControlLabel(new Vector2(left, top), null, "", null, HeadingScale, "Blue",
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP);
        Controls.Add(_heading);

        _rosters = new MyGuiControlTable
        {
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Position = new Vector2(left, top + 0.045f),
            Size = new Vector2(width, 0f),
            Name = "Rosters",
            ColumnsCount = Columns,
            VisibleRowsCount = 11,
        };
        _rosters.SetCustomColumnWidths(new float[Columns] { 0.24f, 0.22f, 0.22f, 0.10f, 0.10f, 0.12f });
        _rosters.SetColumnName(ColRoster, new StringBuilder("Roster"));
        _rosters.SetColumnName(ColTask, new StringBuilder("Task"));
        _rosters.SetColumnName(ColStation, new StringBuilder("Station"));
        _rosters.SetColumnName(ColSquadrons, new StringBuilder("Squadrons"));
        _rosters.SetColumnName(ColShips, new StringBuilder("Ships"));
        _rosters.SetColumnName(ColPriority, new StringBuilder("Priority"));
        for (int i = 0; i < Columns; i++) _rosters.SetColumnComparison(i, CompareCells);
        _rosters.ItemSelected += (t, a) => _selectedRoster = t.SelectedRow?.UserData as string;
        _rosters.ItemDoubleClicked += (t, a) =>
        {
            _selectedRoster = t.SelectedRow?.UserData as string;
            OpenEditor(_selectedRoster);
        };
        Controls.Add(_rosters);

        float detailTop = _rosters.Position.Y + _rosters.Size.Y + 0.01f;
        _detail = new MyGuiControlMultilineText(
            new Vector2(left, detailTop), new Vector2(width, 0.06f), null, "White", BodyScale,
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP)
        {
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Name = "RosterDetail",
        };
        Controls.Add(_detail);

        var buttonSize = new Vector2(0.16f, 0.04f);
        const float gap = 0.175f;
        float buttonTop = detailTop + 0.07f;
        _new = Button(new Vector2(left, buttonTop), buttonSize, "New roster...",
            "Make a roster: pick its designs and how many of each per squadron, then its task and station.",
            _ => OpenEditor(null));
        _rosterButtons.Clear();
        _rosterButtons.Add(Button(new Vector2(left + gap, buttonTop), buttonSize, "Edit...",
            "Change the selected roster's designs, squadrons, name, task or station. Double-click a row does the same.",
            _ => OpenEditor(_selectedRoster)));
        _rosterButtons.Add(Button(new Vector2(left + gap * 2f, buttonTop), buttonSize, "Remove",
            "Delete the selected roster. Its ships stay yours and go back to ordinary work; nothing is scrapped.",
            _ => ConfirmRemove()));
        _rosterButtons.Add(Button(new Vector2(left + gap * 3f, buttonTop), buttonSize, "Priority +1",
            "Fill and build this roster before lower ones.",
            _ => StepPriority(+1)));
        _rosterButtons.Add(Button(new Vector2(left + gap * 4f, buttonTop), buttonSize, "Priority -1",
            "Fill and build it after the others.",
            _ => StepPriority(-1)));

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
        // A roster just made or changed is the one the player is looking at next.
        if (component.CommandSerial != _selectedFromReply && component.LastCommandOk
            && !string.IsNullOrEmpty(component.LastRosterId) && FindRoster(s, component.LastRosterId).HasValue)
        {
            _selectedRoster = component.LastRosterId;
            _selectedFromReply = component.CommandSerial;
        }

        int unassigned = 0;
        foreach (WireHull h in s.Hulls)
            if (string.IsNullOrEmpty(h.RosterId) && h.State != "Listed") unassigned++;
        _heading.Text = s.Rosters.Length + " of " + s.RosterCap + " rosters  -  " + s.Hulls.Length + " ships, "
                        + unassigned + " in no roster";

        TableRows.PreservingScroll(_rosters, () => RebuildRosters(s));
        RefreshDetail(s);
    }

    private void WriteUnavailable(string message)
    {
        if (_heading != null) _heading.Text = "Rosters";
        _rosters?.Clear();
        if (_detail != null) _detail.Text = new StringBuilder();
        _unavailable = message;
    }

    private void RebuildRosters(WireRosters s)
    {
        _rosters.Clear();
        int selectedIndex = -1;
        for (int i = 0; i < s.Rosters.Length; i++)
        {
            WireRoster r = s.Rosters[i];
            RosterTasks.Task task = RosterTasks.For(r.Duty);
            Count(r, out long have, out long want);
            string station = StationText(r, out string stationId);

            var row = new MyGuiControlTable.Row(r.Id);
            string name = NameOf(r);
            row.AddCell(new MyGuiControlTable.Cell(name, name, "Roster " + r.Id));
            row.AddCell(new MyGuiControlTable.Cell(task.Label, task.Label, task.Description));
            row.AddCell(new MyGuiControlTable.Cell(station, station, UiText.PlaceTip(stationId)));
            row.AddCell(new MyGuiControlTable.Cell(r.Squadrons.ToString(CultureInfo.InvariantCulture), (double)r.Squadrons));
            Color? fill = want == 0 ? (Color?)null : have >= want ? Palette.Good : Palette.Attention;
            row.AddCell(new MyGuiControlTable.Cell(have + "/" + want, (double)(have - want),
                have < want ? (want - have) + " short" : "Full", fill));
            row.AddCell(new MyGuiControlTable.Cell(r.Priority.ToString(CultureInfo.InvariantCulture), (double)r.Priority));
            _rosters.Add(row);
            if (string.Equals(r.Id, _selectedRoster, StringComparison.Ordinal)) selectedIndex = i;
        }
        if (selectedIndex >= 0) _rosters.SelectedRowIndex = selectedIndex;
        else _selectedRoster = null;
    }

    /// <summary>The line under the table: the selected roster in one sentence or two.</summary>
    private void RefreshDetail(WireRosters s)
    {
        if (_detail == null) return;
        WireRoster? found = _selectedRoster == null ? null : FindRoster(s, _selectedRoster);
        if (!found.HasValue)
        {
            _detail.Text = new StringBuilder(s.Rosters.Length == 0 ? "" : "Select a roster to read what it is made of.");
            return;
        }
        WireRoster r = found.Value;
        RosterTasks.Task task = RosterTasks.For(r.Duty);
        Count(r, out long have, out long want);
        int flying = 0;
        foreach (WireHull h in s.Hulls)
            if (string.Equals(h.RosterId, r.Id, StringComparison.Ordinal) && h.State == "Away") flying++;

        var text = new StringBuilder();
        text.Append(NameOf(r)).Append(": ").Append(task.Label);
        string station = StationText(r, out string stationId);
        if (!string.IsNullOrEmpty(stationId)) text.Append(" (").Append(station).Append(')');
        text.Append(". ").Append(r.Squadrons).Append(r.Squadrons == 1 ? " squadron of " : " squadrons of ");
        if (r.Slots.Length == 0) text.Append("nothing yet");
        for (int i = 0; i < r.Slots.Length; i++)
        {
            if (i > 0) text.Append(" + ");
            text.Append(r.Slots[i].Count).Append(" x ").Append(DesignName(s, r.Slots[i].PrefabId));
        }
        text.Append(".\n").Append(have).Append(" of ").Append(want).Append(" ships held");
        if (flying > 0) text.Append(", ").Append(flying).Append(" flying");
        if (have < want)
            text.Append(". ").Append(want - have).Append(" short: ships of these designs in no roster are taken first, then your yards build the rest.");
        else text.Append('.');
        _detail.Text = text;
    }

    private void RefreshButtons(RostersComponent component)
    {
        bool ready = RostersComponent.Available && component.HasSnapshot && component.Snapshot.Ok;
        bool roster = ready && _selectedRoster != null;
        if (_new != null)
        {
            _new.Enabled = ready && component.Snapshot.Rosters.Length < Math.Max(1, component.Snapshot.RosterCap);
            Viewer.GateCommand(_new);
        }
        foreach (MyGuiControlButton b in _rosterButtons) { b.Enabled = roster; Viewer.GateCommand(b); }
        if (ready && _rosters != null && RostersComponent.Instance != null) RefreshDetail(component.Snapshot);
    }

    private void RefreshStatus(RostersComponent component)
    {
        if (_status == null) return;
        string idle = "";
        if (component.HasSnapshot && component.Snapshot.Ok)
        {
            WireRosters s = component.Snapshot;
            if (s.Rosters.Length == 0) idle = "No rosters yet. New roster... picks the designs, the task and the station.";
            else if (s.Rosters.Length >= s.RosterCap) idle = "At the limit of " + s.RosterCap + " rosters; remove one to make another.";
            else if (_selectedRoster == null) idle = "Select a roster to edit, remove or reorder it. Edit, Remove and Priority need one.";
            else idle = "A roster keeps its ships for its task and builds what it is short of.";
        }
        string text = _line.Pick(DateTime.UtcNow, component.LastCommandMessage, component.LastCommandUtc,
            RostersComponent.CommandMessageSeconds, _unavailable ?? Viewer.CommandBlocked, idle);
        _statusWriter.Write(_status, text, WindowSize.X - 0.04f, null);
    }

    // ---- Helpers ------------------------------------------------------------------------------

    private static void Count(WireRoster r, out long have, out long want)
    {
        have = 0;
        want = 0;
        foreach (WireRosterSlot slot in r.Slots)
        {
            have += slot.Have;
            want += (long)slot.Count * Math.Max(0, r.Squadrons);
        }
    }

    internal static string NameOf(WireRoster r)
    {
        return string.IsNullOrEmpty(r.Name) ? "Roster " + r.Id : r.Name;
    }

    /// <summary>The station the roster's task names: its target for the tasks bound there, else its
    /// home.</summary>
    internal static string StationText(WireRoster r, out string stationId)
    {
        RosterTasks.Task task = RosterTasks.For(r.Duty);
        bool target = task.UsesTarget && !string.IsNullOrEmpty(r.TargetNodeId);
        stationId = target ? r.TargetNodeId : r.HomeNodeId;
        if (string.IsNullOrEmpty(stationId)) return task.Duty == "Raid" ? "any" : "none";
        return UiText.Place(target ? r.TargetLabel : r.HomeLabel, stationId);
    }

    internal static string DesignName(WireRosters s, string prefabId)
    {
        if (s.DesignInfo != null)
            foreach (WireRosterDesign d in s.DesignInfo)
                if (string.Equals(d.PrefabId, prefabId, StringComparison.Ordinal)) return UiText.Design(d.Label, prefabId);
        return UiText.Design(null, prefabId);
    }

    private static int CompareCells(MyGuiControlTable.Cell a, MyGuiControlTable.Cell b)
    {
        object x = a != null ? a.UserData : null;
        object y = b != null ? b.UserData : null;
        if (x is double && y is double) return ((double)x).CompareTo((double)y);
        return string.Compare(x as string ?? "", y as string ?? "", StringComparison.OrdinalIgnoreCase);
    }

    internal static WireRoster? FindRoster(WireRosters s, string id)
    {
        foreach (WireRoster r in s.Rosters) if (string.Equals(r.Id, id, StringComparison.Ordinal)) return r;
        return null;
    }

    // ---- Actions ------------------------------------------------------------------------------

    private void OpenEditor(string rosterId)
    {
        RostersComponent component = RostersComponent.Instance;
        if (component == null || !component.HasSnapshot || !component.Snapshot.Ok) return;
        RosterEditScreen.Open(rosterId);
    }

    private void StepPriority(int step)
    {
        RostersComponent component = RostersComponent.Instance;
        if (component == null || _selectedRoster == null) return;
        WireRoster? r = FindRoster(component.Snapshot, _selectedRoster);
        if (!r.HasValue) return;
        component.SendCommand("set", _selectedRoster,
            "priority=" + (r.Value.Priority + step).ToString(CultureInfo.InvariantCulture));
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
            "Remove " + NameOf(r.Value) + "?\n\n"
            + held + " ship(s) it holds stay yours and go back to ordinary work. Nothing is scrapped, and the "
            + "ships it asked your yards for stop being replaced. A removed roster cannot be restored; you can "
            + "make a new one.",
            "Remove roster",
            () => RostersComponent.Instance?.SendCommand("remove", id));
    }
}
