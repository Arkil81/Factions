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
/// The History window (docs/client-plugin.md): what one roster is doing now, its trips of the last
/// hours summed per kind of work, and the trips themselves, newest first.
///
/// <para>Opened from the Fleet window's <b>History...</b> button and drawn over it. The report is asked
/// from the server while the window is up (<see cref="RostersComponent.TryGetReport"/>); the words are
/// <see cref="RosterReportText"/>'s.</para>
/// </summary>
internal sealed class RosterHistoryScreen : FactionsWindow
{
    private const float TableTextScale = 0.65f;
    private const float StatusHeight = 0.13f;
    private const int TotalRows = 4;
    private const int TripRows = 11;
    private const int TripRowsTight = 9;

    private const string WorthTip = "Ore and loot at base price, goods sold at what they earned. Goods bought or hauled count as 0.";
    private const string PaidTip = "Paid for goods bought and as mining fees. Fuel is not priced here.";
    private const string RoundsTip = "Magazines loaded and not brought back.";

    private static readonly Vector2 WindowSize = FullSize;

    internal static RosterHistoryScreen Instance { get; private set; }

    private readonly string _rosterId;
    private MyGuiControlLabel _heading;
    private MyGuiControlMultilineText _now;
    private MyGuiControlTable _totals;
    private MyGuiControlTable _trips;
    private MyGuiControlLabel _status;
    private readonly StatusWriter _statusWriter = new StatusWriter();
    private string _drawnNow, _drawnTotals, _drawnTrips;
    private int _drawnRevision = -1;

    private RosterHistoryScreen(string rosterId)
        : base(WindowSize)
    {
        _rosterId = rosterId;
        RecreateControls(constructor: true);
    }

    internal static void Open(string rosterId)
    {
        try
        {
            if (Instance != null || string.IsNullOrEmpty(rosterId)) return;
            MyGuiSandbox.AddScreen(new RosterHistoryScreen(rosterId));
        }
        catch (Exception ex)
        {
            Plugin.Log("roster history window open failed: " + ex);
        }
    }

    public override string GetFriendlyName()
    {
        return "FactionsUI.RosterHistoryScreen";
    }

    public override void LoadContent()
    {
        base.LoadContent();
        Instance = this;
    }

    public override void OnRemoved()
    {
        if (Instance == this) Instance = null;
        base.OnRemoved();
    }

    public override void RecreateControls(bool constructor)
    {
        base.RecreateControls(constructor);
        AddCaption("Roster history");
        float left = ContentLeft;
        float top = -WindowSize.Y * 0.5f + ContentTop;

        _heading = Label(new Vector2(left, top), "", HeadingScale);
        _now = new MyGuiControlMultilineText(
            new Vector2(left, top + 0.036f), new Vector2(ContentWidth, StatusHeight), null, "White", BodyScale,
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP)
        {
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Name = "RosterNow",
        };
        Controls.Add(_now);

        float y = top + 0.036f + StatusHeight + 0.010f;
        Label(new Vector2(left, y), "Totals", LabelScale);
        _totals = Table(new Vector2(left, y + 0.028f), TotalRows, "RosterTotals",
            "Work", "Trips", "Ships sent", "Goods", "Worth", "Paid", "Fuel used", "Magazines used", "Fights");
        y = _totals.Position.Y + _totals.Size.Y + 0.014f;
        Label(new Vector2(left, y), "Trips", LabelScale);
        _trips = Table(new Vector2(left, y + 0.028f), TripRows, "RosterTrips",
            "When", "Work", "Where", "Result", "Trips", "Ships sent", "Goods", "Worth", "Paid", "Fuel used", "Magazines used", "Fights");
        // VisibleRowsCount, not Size.Y, sets a table's height, so the rows give way to the status line.
        if (_trips.Position.Y + _trips.Size.Y > WindowSize.Y * 0.5f - StatusFromBottom) _trips.VisibleRowsCount = TripRowsTight;
        FitColumns(_totals);
        FitColumns(_trips);

        _status = NewStatusLabel(left);
        Controls.Add(_status);
        _drawnNow = _drawnTotals = _drawnTrips = null;
        _drawnRevision = -1;
    }

    private MyGuiControlLabel Label(Vector2 position, string text, float scale)
    {
        var label = new MyGuiControlLabel(position, null, text, null, scale, LabelFont,
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP);
        Controls.Add(label);
        return label;
    }

    private MyGuiControlTable Table(Vector2 position, int rows, string name, params string[] columns)
    {
        var table = new MyGuiControlTable
        {
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Position = position,
            Size = new Vector2(ContentWidth, 0f),
            Name = name,
            ColumnsCount = columns.Length,
            VisibleRowsCount = rows,
        };
        for (int i = 0; i < columns.Length; i++)
        {
            table.SetColumnName(i, new StringBuilder(columns[i]));
            table.SetColumnComparison(i, HullStatCells.Compare);
        }
        Controls.Add(table);
        TableRows.SetTextScale(table, TableTextScale);
        return table;
    }

    // ---- Frame --------------------------------------------------------------------------------

    public override bool Draw()
    {
        RostersComponent component = RostersComponent.Instance;
        if (component != null)
        {
            WireRosterReport? report = component.TryGetReport(_rosterId, true, out WireRosterReport got) ? got : (WireRosterReport?)null;
            if (_drawnRevision != component.Revision)
            {
                _drawnRevision = component.Revision;
                Rebuild(component, report);
            }
            string blocked = RostersComponent.ReportAvailable
                ? null
                : StatusText.NotOffered(UplinkComponent.Instance != null && UplinkComponent.Instance.Linked, "roster history");
            _statusWriter.Write(_status, blocked ?? RosterReportText.Idle(report), ContentWidth, null);
        }
        return base.Draw();
    }

    private void Rebuild(RostersComponent component, WireRosterReport? report)
    {
        WireRoster? roster = component.HasSnapshot ? RosterText.FindRoster(component.Snapshot, _rosterId) : null;
        string name = roster.HasValue ? RosterText.NameOf(roster.Value) : _rosterId;
        _heading.Text = report.HasValue && report.Value.Ok ? RosterReportText.Heading(name, report.Value.Hours) : name;

        List<string> lines = RosterReportText.Status(report);
        if (roster.HasValue && report.HasValue && report.Value.Ok)
        {
            string home = UiText.Place(roster.Value.HomeLabel, roster.Value.HomeNodeId);
            if (roster.Value.HasArmament) lines.Add("Ammunition: " + RosterText.Ammunition(roster.Value).Value + ".");
            if (report.Value.Fuel != null && report.Value.Fuel.Length > 0)
                lines.Add("Fuel at " + home + ": "
                          + RosterReportText.Fuel(report, home, ItemNames.Describe, Quantities.Item).Value + ".");
        }
        string now = string.Join("\n", lines.ToArray());
        if (TableRows.Changed(ref _drawnNow, now)) _now.Text = new StringBuilder(now);

        WireRosterReport r = report ?? default;
        var totals = new List<MyGuiControlTable.Row>();
        foreach (WireRosterTrip t in r.Totals ?? new WireRosterTrip[0])
        {
            var row = new MyGuiControlTable.Row(t.Work);
            row.AddCell(HullStatCells.Text(t.Work, null));
            AddFigures(row, t);
            totals.Add(row);
        }
        TableRows.Fill(_totals, totals, ref _drawnTotals);

        var trips = new List<MyGuiControlTable.Row>();
        foreach (WireRosterTrip t in r.Rows ?? new WireRosterTrip[0])
        {
            DateTime local = new DateTime(t.HourUtcTicks, DateTimeKind.Utc).ToLocalTime();
            string where = RosterReportText.Where(t);
            var row = new MyGuiControlTable.Row(t.HourUtcTicks.ToString(CultureInfo.InvariantCulture) + "|" + t.Work + "|" + t.Result + "|" + where);
            row.AddCell(HullStatCells.Number(t.HourUtcTicks, RosterReportText.When(local, DateTime.Now),
                local.ToString("g") + " - " + local.AddHours(1).ToString("t")));
            row.AddCell(HullStatCells.Text(t.Work, null));
            row.AddCell(HullStatCells.Text(where, string.IsNullOrEmpty(t.NodeId) ? null : UiText.PlaceTip(t.NodeId)));
            row.AddCell(new MyGuiControlTable.Cell(t.Result, t.Result, t.Result, FieldLabel.Colour(t.Bad ? Tone.Attention : Tone.Good)));
            AddFigures(row, t);
            trips.Add(row);
        }
        TableRows.Fill(_trips, trips, ref _drawnTrips);
    }

    /// <summary>The cells both tables end with, Trips to Fights.</summary>
    private static void AddFigures(MyGuiControlTable.Row row, WireRosterTrip t)
    {
        row.AddCell(HullStatCells.Number(t.Trips, t.Trips.ToString("N0", CultureInfo.InvariantCulture), null));
        row.AddCell(Cell(RosterReportText.Ships(t), t.Ships));
        long units = 0;
        foreach (WireRosterItem i in t.Items ?? new WireRosterItem[0]) units += i.Units;
        row.AddCell(Cell(RosterReportText.Goods(t, ItemNames.Describe, Quantities.Item), units));
        row.AddCell(Cell(RosterReportText.Money(t.Value, WorthTip), t.Value));
        row.AddCell(Cell(RosterReportText.Money(t.Cost, PaidTip), t.Cost));
        row.AddCell(Cell(RosterReportText.FuelUsed(t, Quantities.Item), t.GasLitres));
        row.AddCell(HullStatCells.Number(t.Rounds, t.Rounds == 0 ? "-" : Quantities.Count(t.Rounds), RoundsTip));
        row.AddCell(Cell(RosterReportText.Fights(t), t.Fights));
    }

    private static MyGuiControlTable.Cell Cell(FieldText text, double value)
    {
        return new MyGuiControlTable.Cell(text.Value, value, text.Tip, FieldLabel.Colour(text.Tone));
    }
}
