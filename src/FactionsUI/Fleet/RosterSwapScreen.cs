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
/// Replace design, behind <b>Replace design...</b> on the Fleet window (docs/client-plugin.md, Part 34;
/// docs/fleet-window-design.md, section 6): changes a roster's ships of one design to another by
/// refitting them a few at a time.
///
/// <para>One window, three views. <b>Choosing</b> lists the designs to pick from, compares the pick with
/// the present design, and writes what the change takes from the server's quote. <b>Running</b> is what it
/// shows while the roster has that replacement: how far it is, with Set, Pause and Stop replacing.
/// <b>Finished</b> is the same once the last ship is done. Which one shows is read from each snapshot, so
/// the window follows a replacement another player starts or stops.</para>
///
/// <para>Every sentence is <see cref="SwapText"/>'s. The server re-validates every command; nothing is sent
/// without <b>Replace design</b> and its question, except the number at once and Pause, which spend nothing
/// and are undone by setting them back.</para>
/// </summary>
internal sealed class RosterSwapScreen : FactionsWindow
{
    private enum View
    {
        Choosing,
        Running,
        Finished,
    }

    private enum Sent
    {
        Nothing,
        Start,
        Change,
        Stop,
    }

    private const int LeadColumns = 3;
    private const int ChoiceColumns = LeadColumns + HullStatCells.Count + 1;
    private const int CompareColumns = 2 + HullStatCells.Count;
    private const float TextScale = 0.65f;

    private const float FieldRow = 0.027f, FieldKeyWidth = 0.14f;
    private const float CostWidth = 0.62f, CostHeight = 0.200f;
    private const float ButtonPitch = 0.175f;

    private static readonly Vector2 WindowSize = FullSize;
    private static readonly Vector2 ButtonSize = new Vector2(0.16f, 0.04f);
    private static readonly Vector2 SmallButton = new Vector2(0.07f, 0.04f);

    private static RosterSwapScreen _instance;

    private readonly string _rosterId;
    private readonly string _from;

    private readonly List<MyGuiControlBase> _choosing = new List<MyGuiControlBase>();
    private readonly List<MyGuiControlBase> _running = new List<MyGuiControlBase>();

    private MyGuiControlLabel _heading;
    private MyGuiControlLabel _status;
    private MyGuiControlTable _compare;
    private MyGuiControlMultilineText _cost;
    private MyGuiControlTextbox _atOnce;
    private MyGuiControlButton _less;
    private MyGuiControlButton _more;

    private MyGuiControlLabel _intro;
    private MyGuiControlTextbox _filter;
    private MyGuiControlCheckbox _showAll;
    private MyGuiControlButton _star;
    private MyGuiControlTable _choices;
    private MyGuiControlLabel _onDuty;
    private MyGuiControlLabel _fit;
    private MyGuiControlButton _replace;

    private FieldLabel _fieldDone, _fieldInYard, _fieldToDo, _fieldEmpty, _fieldWaiting, _fieldNext, _fieldHeld;
    private MyGuiControlButton _set;
    private MyGuiControlButton _pause;
    private MyGuiControlButton _stop;

    private readonly StatusLine _line = new StatusLine();
    private readonly StatusWriter _statusWriter = new StatusWriter();
    private readonly StatusWriter _introWriter = new StatusWriter();
    private readonly StatusWriter _fitWriter = new StatusWriter();

    private View _view = View.Choosing;
    private bool _viewShown;
    private WireRoster _roster;
    private WireRosterSwap _swap;
    /// <summary>Ships per squadron of the new design once the replacement is done: the old slot's and the
    /// new design's own.</summary>
    private int _perAfter;
    private string _pick;
    private int _hidden;

    private int _drawnRevision = -1;
    private string _drawnChoices, _drawnCompare, _drawnCost;
    private int _costRevision = -1;

    private Sent _sent = Sent.Nothing;
    private int _sentSerial;
    private DateTime _sentUtc;
    private DateTime _pickedUtc;
    /// <summary>The refusal of the last command, shown until the player does something else.</summary>
    private string _refused;

    private RosterSwapScreen(string rosterId, string from)
        : base(WindowSize)
    {
        _rosterId = rosterId;
        _from = from;
        RecreateControls(constructor: true);
    }

    internal static void Open(string rosterId, string from)
    {
        try
        {
            if (_instance != null || string.IsNullOrEmpty(rosterId) || string.IsNullOrEmpty(from)) return;
            MyGuiSandbox.AddScreen(new RosterSwapScreen(rosterId, from));
        }
        catch (Exception ex)
        {
            Plugin.Log("replace design window open failed: " + ex);
        }
    }

    public override string GetFriendlyName()
    {
        return "FactionsUI.RosterSwapScreen";
    }

    public override void LoadContent()
    {
        base.LoadContent();
        _instance = this;
    }

    public override void OnRemoved()
    {
        if (_instance == this) _instance = null;
        // The Fleet window under this one holds the subscription; without it nobody does.
        if (RostersScreen.Instance == null) RostersComponent.Instance?.SetStreaming(false);
        base.OnRemoved();
    }

    // ---- Chrome -------------------------------------------------------------------------------

    public override void RecreateControls(bool constructor)
    {
        base.RecreateControls(constructor);
        AddCaption("Replace design");
        _choosing.Clear();
        _running.Clear();

        float left = ContentLeft;
        float top = -WindowSize.Y * 0.5f + ContentTop;
        _heading = Label(null, new Vector2(left, top), HeadingScale);

        // Choosing: the intro, the filter row and the candidates.
        _intro = Label(_choosing, new Vector2(left, top + 0.035f), BodyScale);
        float row = top + 0.068f;
        Label(_choosing, new Vector2(left, row + 0.008f), LabelScale, "Designs");
        _filter = Textbox(_choosing, new Vector2(left + 0.09f, row), 0.25f, "SwapFilter", 40,
            "Show only designs whose name, role, size or thrust contains this text.");
        _filter.TextChanged += _ => RefreshChoices();
        _showAll = Add(_choosing, new MyGuiControlCheckbox(
            position: new Vector2(left + 0.36f, row),
            originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            toolTip: "List every design your yards can build, not only starred designs and your own.",
            isChecked: false));
        _showAll.IsCheckedChanged = _ => RefreshChoices();
        Label(_choosing, new Vector2(left + 0.41f, row + 0.008f), LabelScale, "Show all");
        _star = Button(_choosing, new Vector2(ContentRight - ButtonSize.X, row), ButtonSize, "Star",
            "Star or unstar the selected design. Starred designs head this list; the stars are yours, kept on this computer.",
            _ =>
            {
                DesignChoices.ToggleStar(_pick);
                RefreshChoices();
            });

        _choices = Table(_choosing, new Vector2(left, top + 0.118f), 6, "SwapDesigns", ChoiceColumns);
        for (int i = 0; i < LeadColumns; i++) _choices.SetColumnName(i, new StringBuilder(DesignChoices.LeadTitles[i]));
        for (int i = 0; i < HullStatCells.Count; i++)
            _choices.SetColumnName(LeadColumns + i, new StringBuilder(HullStatCells.Titles[i]));
        _choices.SetColumnName(ChoiceColumns - 1, new StringBuilder("Can fly"));
        for (int i = 0; i < ChoiceColumns; i++) _choices.SetColumnComparison(i, HullStatCells.Compare);
        _choices.ItemSelected += (t, a) => Pick(t.SelectedRow?.UserData as string);
        // A header click has already sorted, and sorting drops the selection.
        _choices.ColumnClicked += (t, c) => TableRows.Reselect(_choices, _pick);
        FitColumns(_choices);

        // Running: the progress fields, in the candidates' place.
        float y = top + 0.040f;
        _fieldDone = Field(ref y, "Refitted");
        _fieldInYard = Field(ref y, "In the yard");
        _fieldToDo = Field(ref y, "Still to do");
        _fieldEmpty = Field(ref y, "Empty places");
        _fieldWaiting = Field(ref y, "Waiting for");
        _fieldNext = Field(ref y, "Next ship done");
        _fieldHeld = Field(ref y, "Held up");

        // Both: the comparison, the price and the number at once.
        _compare = Table(null, new Vector2(left, _choices.Position.Y + _choices.Size.Y + 0.008f), 3, "SwapCompare", CompareColumns);
        _compare.SetColumnName(0, new StringBuilder("Compared"));
        _compare.SetColumnName(1, new StringBuilder("Design"));
        for (int i = 0; i < HullStatCells.Count; i++)
            _compare.SetColumnName(2 + i, new StringBuilder(HullStatCells.Titles[i]));
        FitColumns(_compare);

        y = _compare.Position.Y + _compare.Size.Y + 0.008f;
        _cost = Add(null, new MyGuiControlMultilineText(
            new Vector2(left, y), new Vector2(CostWidth, CostHeight), null, "White", BodyScale,
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP)
        {
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Name = "SwapCost",
        });

        float side = left + 0.66f;
        Label(null, new Vector2(side, y), LabelScale, "Ships in refit at once");
        float box = y + 0.032f;
        _atOnce = Textbox(null, new Vector2(side, box), 0.08f, "SwapAtOnce", 4,
            "How many of these ships may be away from duty at the same time: in the yard, or on the way to it. "
            + "The others stay on duty. More at once finishes sooner and leaves fewer ships to work.");
        _less = Button(null, new Vector2(side + 0.088f, box), SmallButton, "-1", "One fewer at once.", _ => StepAtOnce(-1));
        _more = Button(null, new Vector2(side + 0.166f, box), SmallButton, "+1", "One more at once.", _ => StepAtOnce(+1));
        _set = Button(_running, new Vector2(side + 0.244f, box), SmallButton, "Set",
            "Change how many may be away from duty at once. Lowering it does not pull ships out of the yard.",
            _ => SendCap(false));
        _onDuty = Label(_choosing, new Vector2(side, box + 0.048f), BodyScale);
        _fit = Label(_choosing, new Vector2(side, box + 0.075f), BodyScale);

        float buttons = y + CostHeight + 0.010f;
        _replace = Button(_choosing, new Vector2(left, buttons), ButtonSize, "Replace design", "Start replacing. Asks first.",
            _ => AskStart());
        Button(_choosing, new Vector2(left + ButtonPitch, buttons), ButtonSize, "Cancel", "Close without changing anything.",
            _ => CloseScreen()).Enabled = true;
        _pause = Button(_running, new Vector2(left, buttons), ButtonSize, "Pause", "", _ => SendCap(true));
        _stop = Button(_running, new Vector2(left + ButtonPitch, buttons), ButtonSize, "Stop replacing",
            "End the replacement. Ships in the yard come out unchanged with their parts returned; ships already "
            + "refitted stay as they are.",
            _ => AskStop());
        Button(_running, new Vector2(left + 2f * ButtonPitch, buttons), ButtonSize, "Close",
            "Close this window. The replacement goes on.", _ => CloseScreen()).Enabled = true;

        _status = NewStatusLabel(left);
        Controls.Add(_status);

        _drawnRevision = -1;
        _drawnChoices = _drawnCompare = _drawnCost = null;
        _costRevision = -1;
        _viewShown = false;
        _introWriter.Invalidate();
        _fitWriter.Invalidate();
        _statusWriter.Invalidate();
        SetVisible(_running, false);
    }

    private T Add<T>(List<MyGuiControlBase> group, T control) where T : MyGuiControlBase
    {
        Controls.Add(control);
        if (group != null) group.Add(control);
        return control;
    }

    private MyGuiControlLabel Label(List<MyGuiControlBase> group, Vector2 position, float scale, string text = "")
    {
        return Add(group, new MyGuiControlLabel(position, null, text, null, scale, LabelFont,
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP));
    }

    private MyGuiControlTextbox Textbox(List<MyGuiControlBase> group, Vector2 position, float width, string name, int maxLength,
                                        string tooltip)
    {
        var box = new MyGuiControlTextbox(defaultText: "", maxLength: maxLength)
        {
            Position = position,
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Size = new Vector2(width, 0.04f),
            Name = name,
        };
        box.SetToolTip(tooltip);
        return Add(group, box);
    }

    private MyGuiControlTable Table(List<MyGuiControlBase> group, Vector2 position, int rows, string name, int columns)
    {
        var table = new MyGuiControlTable
        {
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Position = position,
            Size = new Vector2(ContentWidth, 0f),
            Name = name,
            ColumnsCount = columns,
            VisibleRowsCount = rows,
        };
        TableRows.SetTextScale(table, TextScale);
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

    private FieldLabel Field(ref float y, string key)
    {
        var field = new FieldLabel(Controls, _running, new Vector2(ContentLeft, y), FieldKeyWidth,
            ContentWidth - FieldKeyWidth, key);
        y += FieldRow;
        return field;
    }

    private static void SetVisible(List<MyGuiControlBase> group, bool visible)
    {
        foreach (MyGuiControlBase control in group) control.Visible = visible;
    }

    // ---- Frame --------------------------------------------------------------------------------

    public override bool Draw()
    {
        RostersComponent component = RostersComponent.Instance;
        if (component != null)
        {
            component.SetStreaming(true);
            if (TakeReply(component)) return base.Draw();
            if (_drawnRevision != component.Revision && !Rebuild(component)) return base.Draw();
            RefreshCost(component);
            RefreshButtons(component);
        }
        RefreshStatus(component);
        return base.Draw();
    }

    /// <summary>Acts on the server's answer to the last command. True when the window closed on it.</summary>
    private bool TakeReply(RostersComponent component)
    {
        if (_sent == Sent.Nothing) return false;
        if (component.CommandSerial == _sentSerial)
        {
            if (DateTime.UtcNow - _sentUtc < PendingReplies.Timeout) return false;
            _refused = "The server did not answer. Try again.";
            _sent = Sent.Nothing;
            return false;
        }
        Sent was = _sent;
        _sent = Sent.Nothing;
        if (!component.LastCommandOk)
        {
            _refused = component.LastCommandMessage;
            return false;
        }
        if (was != Sent.Stop) return false;
        CloseScreen();
        return true;
    }

    private static WireRosters? Snapshot()
    {
        RostersComponent component = RostersComponent.Instance;
        return component != null && component.HasSnapshot && component.Snapshot.Ok ? component.Snapshot : (WireRosters?)null;
    }

    private string DesignName(string id)
    {
        return RosterText.DesignName(Snapshot() ?? default, id);
    }

    /// <summary>Reads the roster again and decides which view shows. False when the window closed because
    /// there is nothing left for it to show.</summary>
    private bool Rebuild(RostersComponent component)
    {
        WireRosters? now = Snapshot();
        if (!now.HasValue) return true;
        _drawnRevision = component.Revision;
        WireRoster? roster = RosterText.FindRoster(now.Value, _rosterId);
        WireRosterSwap? swap = roster.HasValue ? SwapText.Of(roster.Value, _from) : null;

        if (swap.HasValue)
        {
            int capWas = _viewShown && _view == View.Running ? _swap.Cap : -1;
            _roster = roster.Value;
            _swap = swap.Value;
            _perAfter = Per(_from) + Per(_swap.To);
            Show(View.Running);
            // Another player changed the number, or Resume did: follow it unless this one is typing.
            if (capWas >= 0 && capWas != _swap.Cap && _swap.Cap > 0 && BoxReads(capWas)) WriteAtOnce(_swap.Cap);
        }
        else if (_view == View.Running && roster.HasValue && SwapText.Finished(roster.Value, _swap, _perAfter))
        {
            _roster = roster.Value;
            _swap = new WireRosterSwap
            {
                From = _swap.From, To = _swap.To, Cap = Math.Max(1, _swap.Cap), Wanted = _swap.Wanted,
                Converted = _swap.Wanted, NextDoneMinutes = -1,
            };
            Show(View.Finished);
        }
        else if (_view == View.Running || !roster.HasValue || (_view == View.Choosing && !SwapText.Slot(roster.Value, _from).HasValue))
        {
            // With a command on its way, or just answered, the reply says what happened.
            bool answered = StatusText.Fresh(component.LastCommandMessage, component.LastCommandUtc, 2.0, DateTime.UtcNow);
            if (_sent == Sent.Nothing && !answered)
                RostersScreen.Instance?.Flash(_view == View.Running
                    ? "Replacing " + DesignName(_from) + " with " + DesignName(_swap.To) + " has ended."
                    : "That roster no longer keeps " + DesignName(_from) + ".");
            CloseScreen();
            return false;
        }
        else if (_view == View.Choosing)
        {
            _roster = roster.Value;
            Show(View.Choosing);
        }

        RefreshChoices();
        RefreshFields();
        RefreshCompare();
        return true;
    }

    private int Per(string design)
    {
        WireRosterSlot? slot = SwapText.Slot(_roster, design);
        return slot.HasValue ? Math.Max(0, slot.Value.Count) : 0;
    }

    private int Holds()
    {
        WireRosterSlot? slot = SwapText.Slot(_roster, _from);
        return slot.HasValue ? Math.Max(0, slot.Value.Have) : 0;
    }

    /// <summary>The largest number at once that means anything: every ship there is to refit. A running
    /// replacement takes any up to its whole slot, or its own number would read as wrong near the end.</summary>
    private int MostAtOnce()
    {
        return Math.Max(1, _view == View.Choosing ? Holds() : _swap.Wanted);
    }

    private void Show(View view)
    {
        if (_viewShown && _view == view) return;
        _view = view;
        _viewShown = true;
        SetVisible(_choosing, view == View.Choosing);
        SetVisible(_running, view != View.Choosing);
        _atOnce.Enabled = view != View.Finished;
        WriteAtOnce(view != View.Choosing && _swap.Cap > 0 ? _swap.Cap
            : SwapText.StartAtOnce(view == View.Choosing ? Holds() : _swap.InTransit + _swap.Waiting + _swap.Busy));
        _refused = null;
    }

    // ---- Choosing -----------------------------------------------------------------------------

    private void RefreshChoices()
    {
        WireRosters? now = Snapshot();
        if (!now.HasValue || _view != View.Choosing || !_viewShown) return;

        string design = DesignName(_from);
        _heading.Text = RosterText.NameOf(_roster) + ": replace " + design;
        string intro = SwapText.Intro((long)Per(_from) * Math.Max(0, _roster.Squadrons), Holds(), design);
        if (_pick != null && Per(_pick) > 0) intro += SwapText.AlreadyKeeps(Per(_pick), DesignName(_pick));
        _introWriter.Write(_intro, intro, ContentWidth, null);

        var inRoster = new List<KeyValuePair<string, int>>();
        foreach (WireRosterSlot slot in _roster.Slots ?? new WireRosterSlot[0])
            inRoster.Add(new KeyValuePair<string, int>(slot.PrefabId, slot.Count));
        List<DesignChoices.Choice> choices = DesignChoices.Collect(now.Value, inRoster);
        choices.RemoveAll(c => string.Equals(c.PrefabId, _from, StringComparison.OrdinalIgnoreCase));
        bool anyShort = choices.Exists(c => c.Short);
        string filter = (_filter.Text ?? "").Trim();
        _hidden = 0;
        var rows = new List<MyGuiControlTable.Row>();
        foreach (DesignChoices.Choice c in choices)
        {
            if ((!_showAll.IsChecked && anyShort && !c.Short) || !DesignChoices.Matches(c, filter)) { _hidden++; continue; }
            var row = new MyGuiControlTable.Row(c.PrefabId);
            DesignChoices.AddLead(row, c);
            if (c.HasStats)
            {
                HullStatCells.Add(row, c.Stats, null);
                bool flies = c.Stats.CanFlyFromHere;
                row.AddCell(new MyGuiControlTable.Cell(flies ? "yes" : "no", flies ? 1.0 : 0.0, null,
                    flies ? (Color?)null : Palette.HullCannotLeave));
            }
            else
            {
                HullStatCells.AddBlank(row);
                row.AddCell(HullStatCells.Text("", null));
            }
            rows.Add(row);
        }
        TableRows.Fill(_choices, rows, ref _drawnChoices);
        // The pick is what the comparison and the price are about, so it goes with its row.
        if (!TableRows.Reselect(_choices, _pick) && _pick != null) Pick(null);
    }

    private void Pick(string design)
    {
        if (string.Equals(design, _pick, StringComparison.Ordinal)) return;
        _pick = design;
        _pickedUtc = DateTime.UtcNow;
        _refused = null;
        RefreshChoices();
        RefreshCompare();
    }

    /// <summary>Mine rosters: how the picked design suits the deposits at the roster's station.</summary>
    private string FitLine(RostersComponent component)
    {
        if (_view != View.Choosing || _pick == null || !RostersComponent.FitAvailable
            || !string.Equals(_roster.Duty, "Mine", StringComparison.Ordinal)) return "";
        RosterText.StationText(_roster, out string station);
        if (string.IsNullOrEmpty(station)) return "";
        bool answered = component.TryGetFit(station, _pick, out WireRosterFit? fit);
        return RosterText.MiningFit(DesignName(_pick), answered, fit);
    }

    // ---- The number at once -------------------------------------------------------------------

    private void WriteAtOnce(int value)
    {
        _atOnce.Text = value.ToString(CultureInfo.InvariantCulture);
    }

    private bool BoxReads(int value)
    {
        return int.TryParse((_atOnce.Text ?? "").Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int typed) && typed == value;
    }

    private void StepAtOnce(int step)
    {
        int.TryParse((_atOnce.Text ?? "").Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out int value);
        WriteAtOnce(Math.Max(1, Math.Min(MostAtOnce(), value + step)));
    }

    // ---- Comparing ----------------------------------------------------------------------------

    private void RefreshCompare()
    {
        WireRosters? now = Snapshot();
        if (!now.HasValue || !_viewShown) return;
        string to = _view == View.Choosing ? _pick : _swap.To;
        WireRosterDesign? old = Info(now.Value, _from), next = to == null ? null : Info(now.Value, to);

        var rows = new List<MyGuiControlTable.Row> { Compared("Now", _from, old) };
        if (to != null)
        {
            rows.Add(Compared("Replacement", to, next));
            rows.Add(Difference(old, next));
        }
        else
        {
            rows.Add(Compared("Replacement", null, null));
            rows.Add(Compared("Difference", null, null));
        }
        TableRows.Fill(_compare, rows, ref _drawnCompare);
        _compare.SelectedRowIndex = null;
    }

    private static WireRosterDesign? Info(WireRosters s, string design)
    {
        foreach (WireRosterDesign d in s.DesignInfo ?? new WireRosterDesign[0])
            if (string.Equals(d.PrefabId, design, StringComparison.OrdinalIgnoreCase)) return d;
        return null;
    }

    private MyGuiControlTable.Row Compared(string label, string design, WireRosterDesign? info)
    {
        var row = new MyGuiControlTable.Row(label);
        row.AddCell(HullStatCells.Text(label, null));
        bool stats = info.HasValue && info.Value.HasStats;
        row.AddCell(design == null
            ? HullStatCells.Text("", null)
            : DesignChoices.NameCell(design, DesignName(design), info.HasValue && info.Value.Own,
                stats && !info.Value.Stats.CanFlyFromHere));
        if (stats) HullStatCells.Add(row, info.Value.Stats, null);
        else HullStatCells.AddBlank(row);
        return row;
    }

    private MyGuiControlTable.Row Difference(WireRosterDesign? old, WireRosterDesign? next)
    {
        if (!old.HasValue || !next.HasValue || !old.Value.HasStats || !next.Value.HasStats)
            return Compared("Difference", null, null);
        WireBuildPrefab a = old.Value.Stats, b = next.Value.Stats;
        var cells = new FieldText[HullStatCells.Count];
        cells[HullStatCells.Roles] = SwapText.RoleChange(a.Roles, b.Roles);
        cells[HullStatCells.Size] = SwapText.Changed(HullStatCells.SizeLetter(a.GridSize), HullStatCells.SizeLetter(b.GridSize));
        cells[HullStatCells.Propulsion] = SwapText.Changed(HullStatCells.Thrust(a), HullStatCells.Thrust(b));
        cells[HullStatCells.Cargo] = SwapText.MoreIsBetter(a.CargoLiters, b.CargoLiters, v => Quantities.Count((long)Math.Round(v)));
        cells[HullStatCells.Damage] = SwapText.MoreIsBetter(a.Dps, b.Dps, v => Quantities.Count((long)Math.Round(v)));
        cells[HullStatCells.Drill] = SwapText.MoreIsBetter(a.DrillYieldScore, b.DrillYieldScore,
            v => v.ToString("N1", CultureInfo.InvariantCulture));
        cells[HullStatCells.Bill] = SwapText.Signed(a.BomUnits, b.BomUnits, Quantities.Count);

        var row = new MyGuiControlTable.Row("Difference");
        row.AddCell(HullStatCells.Text("Difference", null));
        row.AddCell(HullStatCells.Text("", null));
        foreach (FieldText cell in cells)
            row.AddCell(new MyGuiControlTable.Cell(cell.Value, cell.Value, cell.Tip, FieldLabel.Colour(cell.Tone)));
        return row;
    }

    // ---- The price ----------------------------------------------------------------------------

    /// <summary>The quote for what the window shows: the pick, or the running replacement.</summary>
    private bool TryQuote(RostersComponent component, out WireRosterSwapQuote quote)
    {
        quote = default;
        if (!_viewShown || _view == View.Finished) return false;
        return component.TryGetSwapQuote(_rosterId, _from, _view == View.Running ? _swap.To : _pick, out quote);
    }

    private void RefreshCost(RostersComponent component)
    {
        if (!_viewShown) return;
        // Called every frame: it is what asks the server, and asks again as the answer ages.
        bool quoted = TryQuote(component, out WireRosterSwapQuote q);
        bool late = !quoted && DateTime.UtcNow - _pickedUtc >= PendingReplies.Timeout;
        _fitWriter.Write(_fit, FitLine(component), ContentWidth - 0.66f, null);
        string duty = _view == View.Choosing && SwapText.TryParseAtOnce(_atOnce.Text, MostAtOnce(), out int n)
            ? SwapText.OnDuty(Holds(), n) : "";
        if (!string.Equals(_onDuty.Text, duty)) _onDuty.Text = duty;

        // The revision moves with every answer; the other three move between answers.
        string state = _view + "|" + _pick + "|" + (quoted ? "quoted" : late ? "late" : "asked") + "|" + _choices.RowsCount;
        if (_costRevision == component.Revision && string.Equals(state, _drawnCost, StringComparison.Ordinal)) return;
        _costRevision = component.Revision;
        _drawnCost = state;

        string text;
        if (_view == View.Finished) text = "";
        else if (_view == View.Running)
            text = quoted && q.Ok ? string.Join("\n", SwapText.RunningCostLines(q, ItemNames.Describe, DesignName).ToArray()) : "";
        else if (_choices.RowsCount == 0 && _hidden == 0)
            text = "Your shipyards can build no other design. A design is made by scanning a ship at a Services Terminal.";
        else if (_pick == null) text = "";
        else if (!quoted)
            text = !late
                ? "Working out what the change takes..."
                : "The server has not answered yet. It is asked again every "
                  + RostersComponent.SwapQuoteSeconds.ToString("0", CultureInfo.InvariantCulture) + " seconds.";
        else if (!q.Ok) text = Refusal(q);
        else text = string.Join("\n", SwapText.CostLines(q, ItemNames.Describe, DesignName).ToArray());
        // Rewriting the box scrolls it back to the top, so only a changed text is written.
        if (!string.Equals(_cost.Text.ToString(), text, StringComparison.Ordinal)) _cost.Text = new StringBuilder(text);
    }

    private string Refusal(WireRosterSwapQuote q)
    {
        return string.IsNullOrEmpty(q.Refusal)
            ? "The server refuses this replacement."
            : SwapText.Reason(UiText.GuiReply(q.Refusal), q.From, q.To, DesignName);
    }

    // ---- Progress -----------------------------------------------------------------------------

    private void RefreshFields()
    {
        if (!_viewShown || _view == View.Choosing) return;
        string from = DesignName(_from), to = DesignName(_swap.To);
        _heading.Text = RosterText.NameOf(_roster) + ": "
            + (_view == View.Finished ? from + " replaced with " + to : "replacing " + from + " with " + to);
        _fieldDone.Write(SwapText.Refitted(_swap));
        _fieldInYard.Write(SwapText.InYard(_swap));
        _fieldToDo.Write(SwapText.StillToDo(_swap));
        _fieldEmpty.Write(SwapText.Empty(_swap, DesignName));
        _fieldWaiting.Write(SwapText.WaitingFor(_swap, ItemNames.Describe));
        _fieldNext.Write(SwapText.NextDone(_swap));
        _fieldHeld.Write(SwapText.HeldUpField(_swap, DesignName));
    }

    // ---- Buttons and status -------------------------------------------------------------------

    private void RefreshButtons(RostersComponent component)
    {
        bool waiting = _sent != Sent.Nothing;
        bool editable = _viewShown && _view != View.Finished && !waiting;
        bool valid = SwapText.TryParseAtOnce(_atOnce.Text, MostAtOnce(), out int atOnce);
        _less.Enabled = editable && (!valid || atOnce > 1);
        _more.Enabled = editable && (!valid || atOnce < MostAtOnce());
        string range = valid ? null : SwapText.AtOnceRange(MostAtOnce());

        if (_view == View.Choosing)
        {
            _star.Enabled = _pick != null;
            _star.Text = _pick != null && DesignChoices.IsStarred(_pick) ? "Unstar" : "Star";
            bool quoted = TryQuote(component, out WireRosterSwapQuote q);
            string why = waiting ? "Waiting for the server's answer."
                : _pick == null ? "Pick a design first."
                : !quoted ? "The server has not worked out what it takes yet."
                : !q.Ok ? Refusal(q)
                : range;
            Viewer.Gate(_replace, why == null, why);
            return;
        }

        string over = _view == View.Finished ? "The replacement is finished." : waiting ? "Waiting for the server's answer." : null;
        bool paused = SwapText.Paused(_swap);
        string noSet = over ?? (paused ? "Paused. Resume starts again with this number."
            : range ?? (atOnce == _swap.Cap ? "This is the number it runs with now." : null));
        Viewer.Gate(_set, noSet == null, noSet);
        _pause.Text = paused ? "Resume" : "Pause";
        string noPause = over ?? (paused ? range : null) ?? Viewer.CommandBlocked;
        DisabledReason.Apply(_pause, noPause == null, paused
            ? "Take ships into the yard again, as many at once as the number above."
            : "Take no more ships into the yard for now. Those in it finish, and empty places are still filled.", noPause);
        Viewer.Gate(_stop, over == null, over);
    }

    private void RefreshStatus(RostersComponent component)
    {
        string text;
        if (component == null || !_viewShown) text = StatusText.Waiting;
        else if (_sent != Sent.Nothing) text = "Sending...";
        else
        {
            string idle = _view == View.Finished ? "All " + UiText.Number(_swap.Wanted) + " ships are " + DesignName(_swap.To) + "."
                : _view == View.Running ? SwapText.Running(_swap, DesignName)
                : _pick != null ? ""
                : _choices.RowsCount == 0 && _hidden > 0 ? "No design matches. Clear the filter or tick Show all."
                : "Pick a design to see what the change takes.";
            string blocked = _refused ?? Viewer.CommandBlocked;
            if (blocked == null && _view == View.Choosing && _pick != null && TryQuote(component, out WireRosterSwapQuote q) && !q.Ok)
                blocked = Refusal(q);
            string named = blocked != null && StatusLine.NameReplies != null ? StatusLine.NameReplies(blocked) : blocked;
            text = _line.Pick(DateTime.UtcNow, null, default, 0, named, idle);
        }
        _statusWriter.Write(_status, text, ContentWidth, null);
    }

    // ---- Actions ------------------------------------------------------------------------------

    private void Begin(RostersComponent component, Sent what)
    {
        _refused = null;
        _sent = what;
        _sentSerial = component.CommandSerial;
        _sentUtc = DateTime.UtcNow;
    }

    private void AskStart()
    {
        RostersComponent component = RostersComponent.Instance;
        if (component == null || _view != View.Choosing || _pick == null || _sent != Sent.Nothing) return;
        if (!TryQuote(component, out WireRosterSwapQuote q) || !q.Ok) return;
        if (!SwapText.TryParseAtOnce(_atOnce.Text, MostAtOnce(), out int atOnce)) return;
        string to = _pick, fitted = string.IsNullOrEmpty(q.ToLatest) ? to : q.ToLatest;
        Confirm.Ask("Replace design",
            ConfirmText.Body(SwapText.StartQuestion(DesignName(_from), DesignName(fitted), RosterText.NameOf(_roster)), null,
                SwapText.StartLines(q, atOnce, DesignName), irreversible: false),
            "Replace design",
            () =>
            {
                // The window may have moved on while the question stood.
                if (_instance != this || _view != View.Choosing || _sent != Sent.Nothing) return;
                Begin(component, Sent.Start);
                component.SendSwap(_rosterId, _from, to, atOnce);
            });
    }

    /// <summary>Set sends the number in the box; Pause sends 0, and Resume the number again.</summary>
    private void SendCap(bool pauseOrResume)
    {
        RostersComponent component = RostersComponent.Instance;
        if (component == null || _view != View.Running || _sent != Sent.Nothing) return;
        int cap = 0;
        bool pausing = pauseOrResume && !SwapText.Paused(_swap);
        if (!pausing && !SwapText.TryParseAtOnce(_atOnce.Text, MostAtOnce(), out cap)) return;
        Begin(component, Sent.Change);
        component.SendSwapCap(_rosterId, _from, cap);
    }

    private void AskStop()
    {
        RostersComponent component = RostersComponent.Instance;
        if (component == null || _view != View.Running || _sent != Sent.Nothing) return;
        Confirm.Ask("Stop replacing",
            ConfirmText.Body(SwapText.StopQuestion(DesignName(_from), DesignName(_swap.To), RosterText.NameOf(_roster)), null,
                SwapText.StopLines(_swap, _roster.Squadrons, Per(_from), Per(_swap.To), DesignName), irreversible: false),
            "Stop replacing",
            () =>
            {
                if (_instance != this || _view != View.Running || _sent != Sent.Nothing) return;
                Begin(component, Sent.Stop);
                component.SendSwapCancel(_rosterId, _from);
            });
    }
}
