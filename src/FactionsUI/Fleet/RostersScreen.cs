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
/// The Fleet window (docs/client-plugin.md → Part 34): the faction's squadron rosters, one row each,
/// with what each is made of and where it works; under them the ships the faction owns and the work
/// waiting on ships no roster answers. A roster is edited in <see cref="RosterEditScreen"/>: its
/// designs and their numbers, its task and its station. Rosters fill themselves from built ships of
/// their designs and build the rest; ships are never picked here.
///
/// <para>Opened from the Assets tab's <b>Fleet</b> button. Rosters come from
/// <see cref="RostersComponent"/>; the owned ships, the waiting work and the refit rows from
/// <see cref="FleetDoctrineComponent"/>. The window streams both while it is up, and the Refits and
/// Tactics windows drawn over it ride those subscriptions. Every action is a roster or fleet verb,
/// re-validated by the server.</para>
/// </summary>
internal sealed class RostersScreen : FactionsWindow
{
    private const int Columns = 6;
    private const int ColRoster = 0, ColTask = 1, ColStation = 2, ColSquadrons = 3, ColShips = 4, ColPriority = 5;
    private const int CensusColumns = 4;
    private const int PressureColumns = 3;

    private static readonly Vector2 WindowSize = FullSize;

    internal static RostersScreen Instance { get; private set; }

    private MyGuiControlLabel _heading;
    private MyGuiControlLabel _status;
    private MyGuiControlTable _rosters;
    private MyGuiControlMultilineText _detail;
    private MyGuiControlButton _new;
    private readonly List<MyGuiControlButton> _rosterButtons = new List<MyGuiControlButton>();
    private MyGuiControlTable _census;
    private MyGuiControlLabel _censusCaption;
    private MyGuiControlTable _pressure;
    private MyGuiControlButton _decommission;
    private MyGuiControlButton _refits;
    private MyGuiControlButton _tactics;

    private readonly StatusLine _line = new StatusLine();
    private readonly StatusWriter _statusWriter = new StatusWriter();

    private int _drawnRevision = -1;
    private int _drawnFleetRevision = -1;
    private string _selectedRoster;
    private int _selectedFromReply = -1;
    /// <summary>The Owned ships row's design, held across rebuilds.</summary>
    private string _selectedCensusId;
    /// <summary>Why the roster half has nothing to show, or null when it has a snapshot.</summary>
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

        Vector2 topLeft = -WindowSize * 0.5f;
        float left = topLeft.X + LeftMargin;
        float top = topLeft.Y + ContentTop;
        float width = WindowSize.X - 2f * LeftMargin;

        _heading = new MyGuiControlLabel(new Vector2(left, top), null, "", null, HeadingScale, "Blue",
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP);
        Controls.Add(_heading);

        // VisibleRowsCount, not Size.Y, decides how tall a table ends up: MyGuiControlTable's
        // RefreshInternals overwrites Size.Y. Everything below a table is placed from its real size.
        _rosters = new MyGuiControlTable
        {
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Position = new Vector2(left, top + 0.045f),
            Size = new Vector2(width, 0f),
            Name = "Rosters",
            ColumnsCount = Columns,
            VisibleRowsCount = 7,
        };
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
        FitColumns(_rosters);

        float detailTop = _rosters.Position.Y + _rosters.Size.Y + 0.008f;
        _detail = new MyGuiControlMultilineText(
            new Vector2(left, detailTop), new Vector2(width, 0.045f), null, "White", BodyScale,
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP)
        {
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Name = "RosterDetail",
        };
        Controls.Add(_detail);

        var buttonSize = new Vector2(0.16f, 0.04f);
        const float gap = 0.175f;
        float buttonTop = detailTop + 0.05f;
        _new = Button(new Vector2(left, buttonTop), buttonSize, "New roster...",
            "Make a roster: pick its designs and how many of each per squadron, then its task and station. "
            + "Keep for any work keeps ships of a design built and free for every job.",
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

        float fleetButtonTop = buttonTop + 0.05f;
        _decommission = Button(new Vector2(left, fleetButtonTop), buttonSize, "Decommission...",
            "Dismantle every ship of the design selected under Owned ships, every version: parked, for sale "
            + "in the Store and in repair or refit now, and the ones flying when they come home. Their "
            + "components go to the node that holds each, and the design leaves every roster and Store line "
            + "naming it. Cannot be undone.",
            _ => OnDecommissionClicked());
        _refits = Button(new Vector2(left + gap, fleetButtonTop), buttonSize, "Refits...",
            "Ships on an older version of their design, and refitting them to the latest a few at a "
            + "time on the repair queue.",
            _ => HullRefitScreen.Open());
        _tactics = Button(new Vector2(left + gap * 2f, fleetButtonTop), buttonSize, "Tactics...",
            "What your ships have learned about fighting each opponent: the tactic they lean to, how "
            + "sure they are, and the fights they learned it from.",
            _ => TacticsScreen.Open());

        float sideTop = fleetButtonTop + 0.055f;
        // The two side tables share the width.
        float sideWidth = (width - 0.02f) * 0.5f;
        float rightLeft = left + sideWidth + 0.02f;
        _censusCaption = AddSideLabel(new Vector2(left, sideTop), "Owned ships");
        AddSideLabel(new Vector2(rightLeft, sideTop), "Waiting for ships (no roster)");

        float sideTableTop = sideTop + 0.028f;
        _census = new MyGuiControlTable
        {
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Position = new Vector2(left, sideTableTop),
            Size = new Vector2(sideWidth, 0f),
            Name = "FleetCensus",
            ColumnsCount = CensusColumns,
            VisibleRowsCount = 5,
        };
        _census.SetColumnName(0, new StringBuilder("Design"));
        _census.SetColumnName(1, new StringBuilder("Parked"));
        _census.SetColumnName(2, new StringBuilder("Flying"));
        _census.SetColumnName(3, new StringBuilder("Repair"));
        _census.ItemSelected += (t, a) =>
        {
            WireFleetCensusRow? c = SelectedCensus();
            _selectedCensusId = c.HasValue ? c.Value.PrefabId : null;
        };
        Controls.Add(_census);
        FitColumns(_census);

        _pressure = new MyGuiControlTable
        {
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Position = new Vector2(rightLeft, sideTableTop),
            Size = new Vector2(sideWidth, 0f),
            Name = "FleetPressure",
            ColumnsCount = PressureColumns,
            VisibleRowsCount = 5,
        };
        _pressure.SetColumnName(0, new StringBuilder("Role"));
        _pressure.SetColumnName(1, new StringBuilder("Station"));
        _pressure.SetColumnName(2, new StringBuilder("Waiting"));
        Controls.Add(_pressure);
        FitColumns(_pressure);

        _status = NewStatusLabel(left);
        Controls.Add(_status);
        _drawnRevision = -1;
        _drawnFleetRevision = -1;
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

    private MyGuiControlLabel AddSideLabel(Vector2 position, string text)
    {
        var label = new MyGuiControlLabel(position, null, text, null, 0.75f, "Blue",
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP);
        Controls.Add(label);
        return label;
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
                // The "no roster" marker in Owned ships reads the rosters.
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

    private void Rebuild(RostersComponent component)
    {
        _drawnRevision = component.Revision;
        if (!RostersComponent.Available) { WriteUnavailable("This server does not offer rosters to the client."); return; }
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
                        + unassigned + " free for any work";

        TableRows.PreservingScroll(_rosters, () => RebuildRosters(s));
        RefreshDetail(s);
    }

    private void WriteUnavailable(string message)
    {
        if (_heading != null) _heading.Text = "Fleet";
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
        bool keep = RosterTasks.IsKeep(r.Duty);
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
        if (keep)
        {
            text.Append(".\n").Append(have).Append(" of ").Append(want).Append(" ships of these designs free for any work");
            if (have < want) text.Append(". ").Append(want - have).Append(" short: your yards build the rest.");
            else text.Append('.');
            _detail.Text = text;
            return;
        }
        text.Append(".\n").Append(have).Append(" of ").Append(want).Append(" ships held");
        if (flying > 0) text.Append(", ").Append(flying).Append(" flying");
        if (have < want)
            text.Append(". ").Append(want - have).Append(" short: ships of these designs in no roster are taken first, then your yards build the rest.");
        else text.Append('.');
        // The server's count of the parked ships the home station can arm now, each at the full load for
        // one fight: a roster names no target, so this is the load an unscouted target takes.
        if (r.HasArmament)
        {
            text.Append("\nAmmunition: ").Append(r.Armable).Append(" of ").Append(r.ArmShips)
                .Append(r.ArmShips == 1 ? " parked ship" : " parked ships").Append(" can be armed at ")
                .Append(UiText.Place(r.HomeLabel, r.HomeNodeId))
                .Append(" now with a full load for one fight, what a raid on an unscouted target takes (a scouted target takes less)");
            if (!string.IsNullOrEmpty(r.ArmShortKey))
                text.Append("; ").Append(r.ArmShortKey).Append(" is short: ").Append(r.ArmHeld).Append(" held, ")
                    .Append(r.ArmNeeded).Append(" needed to arm them all.");
            else text.Append('.');
        }
        // Mine rosters: the server's check of each design against the deposits the roster works.
        foreach (WireRosterSlot slot in r.Slots)
            if (!string.IsNullOrEmpty(slot.FitText))
                text.Append("\nWarning: ").Append(DesignName(s, slot.PrefabId)).Append(' ').Append(slot.FitText).Append('.');
        _detail.Text = text;
    }

    // ---- Owned ships and waiting work ---------------------------------------------------------

    private void RebuildFleet(FleetDoctrineComponent fleet)
    {
        _drawnFleetRevision = fleet.Revision;
        if (!FleetDoctrineComponent.Available || !fleet.HasSnapshot || string.IsNullOrEmpty(fleet.FactionTag))
        {
            _census?.Clear();
            _pressure?.Clear();
            _selectedCensusId = null;
            if (_censusCaption != null) _censusCaption.Text = "Owned ships";
            return;
        }
        TableRows.PreservingScroll(_census, () => RebuildCensus(fleet));
        TableRows.PreservingScroll(_pressure, () => RebuildPressure(fleet));
    }

    private void RebuildCensus(FleetDoctrineComponent fleet)
    {
        _census.Clear();
        int waiting = 0, repairing = 0;
        for (int i = 0; i < fleet.Census.Count; i++)
        {
            WireFleetCensusRow c = fleet.Census[i];
            var row = new MyGuiControlTable.Row(c);
            // A design no roster names is stock nothing replaces; the marker is the only place that shows.
            string design = UiText.Design(null, c.PrefabId ?? "");
            string hull = AnyRosterNames(c.PrefabId) ? design : design + "  <- no roster";
            row.AddCell(new MyGuiControlTable.Cell(hull, null, "Design id " + c.PrefabId));
            row.AddCell(new MyGuiControlTable.Cell(c.Parked.ToString(CultureInfo.InvariantCulture)));
            row.AddCell(new MyGuiControlTable.Cell(c.Flying.ToString(CultureInfo.InvariantCulture)));
            row.AddCell(RepairCell(c.RepairWaiting, c.Repairing));
            _census.Add(row);
            if (_selectedCensusId != null
                && string.Equals(c.PrefabId, _selectedCensusId, StringComparison.OrdinalIgnoreCase))
                _census.SelectedRowIndex = _census.RowsCount - 1;
            waiting += c.RepairWaiting;
            repairing += c.Repairing;
        }
        if (_selectedCensusId != null && !SelectedCensus().HasValue) _selectedCensusId = null;
        if (_censusCaption != null)
            _censusCaption.Text = waiting + repairing == 0
                ? "Owned ships"
                : "Owned ships  -  " + (waiting + repairing) + " in repair, " + waiting + " waiting for parts";
    }

    private void RebuildPressure(FleetDoctrineComponent fleet)
    {
        _pressure.Clear();
        for (int i = 0; i < fleet.Unlined.Count; i++)
        {
            WireDoctrinePressureRow p = fleet.Unlined[i];
            var row = new MyGuiControlTable.Row(p);
            row.AddCell(new MyGuiControlTable.Cell(UiText.Role(p.Role ?? "")));
            row.AddCell(new MyGuiControlTable.Cell(UiText.Place(p.NodeName, p.NodeId), null, UiText.PlaceTip(p.NodeId)));
            row.AddCell(new MyGuiControlTable.Cell(p.Demands.ToString(CultureInfo.InvariantCulture), null,
                "Requests for a ship of this role at this station that no roster answers. A Keep for any work "
                + "roster with a design that fits the role answers them."));
            _pressure.Add(row);
        }
    }

    /// <summary>Ships in the yard: not flying, and not destroyed. The split is in the tooltip because
    /// the column is narrow.</summary>
    private static MyGuiControlTable.Cell RepairCell(int waiting, int repairing)
    {
        int total = waiting + repairing;
        return new MyGuiControlTable.Cell(total == 0 ? "-" : total.ToString(CultureInfo.InvariantCulture), null,
            total == 0
                ? "No ship of this design is in repair."
                : waiting + " waiting for parts, " + repairing + " with parts in and being repaired. "
                  + "Ships in repair still count toward a roster, so their replacements are not built.");
    }

    private static bool AnyRosterNames(string prefabId)
    {
        RostersComponent component = RostersComponent.Instance;
        if (string.IsNullOrEmpty(prefabId) || component == null || !component.HasSnapshot || !component.Snapshot.Ok)
            return true;
        foreach (WireRoster r in component.Snapshot.Rosters)
        {
            if (r.Slots == null) continue;
            foreach (WireRosterSlot slot in r.Slots)
                if (string.Equals(slot.PrefabId, prefabId, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    private WireFleetCensusRow? SelectedCensus()
    {
        MyGuiControlTable.Row row = _census != null ? _census.SelectedRow : null;
        if (row == null || !(row.UserData is WireFleetCensusRow)) return null;
        return (WireFleetCensusRow)row.UserData;
    }

    // ---- Buttons and status -------------------------------------------------------------------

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
        if (ready && _rosters != null) RefreshDetail(component.Snapshot);

        // Tactics needs no selection and no roster: tactics are learned whatever the fleet is made of.
        if (_tactics != null) _tactics.Enabled = TacticsComponent.Available;
        if (_refits != null) _refits.Enabled = FleetDoctrineComponent.Available;
        if (_decommission != null)
        {
            _decommission.Enabled = FleetDoctrineComponent.Available && SelectedCensus().HasValue;
            Viewer.GateCommand(_decommission);
        }
    }

    private void RefreshStatus(RostersComponent component)
    {
        if (_status == null) return;
        string idle = "";
        if (component.HasSnapshot && component.Snapshot.Ok)
        {
            WireRosters s = component.Snapshot;
            if (s.Rosters.Length == 0)
                idle = "No rosters: your faction builds no fleet ships. New roster... picks the designs, the task and "
                       + "the station; work waiting on ships is listed below.";
            else if (s.Rosters.Length >= s.RosterCap) idle = "At the limit of " + s.RosterCap + " rosters; remove one to make another.";
            else if (_selectedRoster == null) idle = "Select a roster to edit, remove or reorder it. Edit, Remove and Priority need one.";
            else idle = "Rosters are the only thing that builds your fleet ships. Store lines are separate.";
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
        string text = _line.Pick(DateTime.UtcNow, message, messageUtc, seconds, _unavailable ?? Viewer.CommandBlocked, idle);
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
    /// home. A Keep roster names none: its ships work anywhere.</summary>
    internal static string StationText(WireRoster r, out string stationId)
    {
        RosterTasks.Task task = RosterTasks.For(r.Duty);
        if (RosterTasks.IsKeep(r.Duty)) { stationId = null; return "any"; }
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
        string ships = RosterTasks.IsKeep(r.Value.Duty)
            ? "Its ships stay yours and keep working."
            : held + " ship(s) it holds stay yours and go back to ordinary work.";
        Confirm.Ask("Remove roster",
            "Remove " + NameOf(r.Value) + "?\n\n"
            + ships + " Nothing is scrapped, and the "
            + "ships it asked your yards for stop being replaced. A removed roster cannot be restored; you can "
            + "make a new one.",
            "Remove roster",
            () => RostersComponent.Instance?.SendCommand("remove", id));
    }

    private void OnDecommissionClicked()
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
                      + (AnyRosterNames(c.PrefabId)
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
