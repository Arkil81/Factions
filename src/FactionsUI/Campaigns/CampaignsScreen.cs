using System;
using System.Text;
using Factions.Wire;
using Sandbox;
using Sandbox.Graphics.GUI;
using VRage.Game;
using VRage.Utils;
using VRageMath;

namespace FactionsUI.Campaigns;

/// <summary>
/// The campaigns window: every offensive objective the player's faction holds — the directives
/// they placed on the map and, for a faction with a brain, the ones it nominated — with Cancel for
/// the player's own. Placing one happens on the map, where the target is; this window is for
/// seeing what stands and calling one off.
///
/// Same chrome contract as <see cref="Fleet.RostersScreen"/>: opened from the Assets tab,
/// draws over its opener, data from <see cref="CampaignsComponent"/>'s own subscription.
/// </summary>
internal sealed class CampaignsScreen : FactionsWindow
{
    private const int Columns = 5;
    private static readonly Vector2 WindowSize = FullSize;
    /// <summary>The detail pane right of the table keeps this width; the table takes the rest.</summary>
    private const float DetailWidth = 0.31f;
    private const float DetailGap = 0.02f;

    internal static CampaignsScreen Instance { get; private set; }

    private MyGuiControlLabel _heading;
    private MyGuiControlLabel _status;
    private MyGuiControlTable _table;
    private MyGuiControlMultilineText _detail;
    private MyGuiControlButton _cancel;
    private MyGuiControlButton _showOnMap;
    private int _drawnRevision = -1;
    private int _drawnViewer = -1;
    private string _selectedFocusId;

    private CampaignsScreen()
        : base(WindowSize)
    {
        RecreateControls(constructor: true);
    }

    internal static void Open()
    {
        try
        {
            if (Instance != null) return;
            MyGuiSandbox.AddScreen(new CampaignsScreen());
        }
        catch (Exception ex)
        {
            Plugin.Log("campaigns window open failed: " + ex);
        }
    }

    public override string GetFriendlyName()
    {
        return "FactionsUI.CampaignsScreen";
    }

    public override void LoadContent()
    {
        base.LoadContent();
        Instance = this;
        CampaignsComponent component = CampaignsComponent.Instance;
        if (component != null) component.SetWant(CampaignsComponent.WantWindow, true);
    }

    public override void OnRemoved()
    {
        if (Instance != this) { base.OnRemoved(); return; }
        CampaignsComponent component = CampaignsComponent.Instance;
        if (component != null) component.SetWant(CampaignsComponent.WantWindow, false);
        Instance = null;
        base.OnRemoved();
    }

    // ---- Chrome -------------------------------------------------------------------------------

    public override void RecreateControls(bool constructor)
    {
        base.RecreateControls(constructor);
        AddCaption("Campaigns");

        Vector2 topLeft = -WindowSize * 0.5f;
        float left = topLeft.X + LeftMargin;
        float top = topLeft.Y + ContentTop;

        _heading = new MyGuiControlLabel(
            new Vector2(left, top), null, "", null, 0.9f, "Blue",
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP);
        Controls.Add(_heading);

        // VisibleRowsCount decides the real height (see RostersScreen); everything below the
        // table is placed from its measured size.
        _table = new MyGuiControlTable
        {
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Position = new Vector2(left, top + 0.04f),
            Size = new Vector2(ContentWidth - DetailGap - DetailWidth, 0f),
            Name = "Campaigns",
            ColumnsCount = Columns,
            VisibleRowsCount = 14,
        };
        _table.SetColumnName(0, new StringBuilder("Kind"));
        _table.SetColumnName(1, new StringBuilder("Target"));
        // Two clocks, not one: the objective stamps an attempt whether or not anything flew, so
        // "attempted" alone reads a refusal and a landed strike identically.
        _table.SetColumnName(2, new StringBuilder("Attempted"));
        _table.SetColumnName(3, new StringBuilder("Outcome"));
        _table.SetColumnName(4, new StringBuilder("Expires"));
        _table.ItemSelected += OnSelected;
        Controls.Add(_table);
        FitColumns(_table);

        float tableHeight = _table.Size.Y;
        float detailLeft = left + _table.Size.X + DetailGap;

        _detail = new MyGuiControlMultilineText(
            position: new Vector2(detailLeft, top + 0.04f),
            size: new Vector2(DetailWidth, tableHeight),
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
            Name = "CampaignDetail",
            CanHaveFocus = true,
        };
        Controls.Add(_detail);

        var buttonSize = new Vector2(0.16f, 0.04f);
        float buttonTop = top + 0.04f + tableHeight + 0.015f;
        _cancel = new MyGuiControlButton(
            position: new Vector2(left, buttonTop),
            visualStyle: MyGuiControlButtonStyleEnum.Rectangular,
            size: buttonSize,
            originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            toolTip: "Call off this campaign. Only one placed by a player of your faction, and only by its leader.",
            text: new StringBuilder("Cancel campaign"),
            textScale: 0.7f,
            onButtonClick: OnCancelClicked)
        {
            Enabled = false,
        };
        Controls.Add(_cancel);

        // The target, on the map, where a new order is also placed (FAC-570, KM-19 / MAP-16).
        _showOnMap = new MyGuiControlButton(
            position: new Vector2(left + 0.17f, buttonTop),
            visualStyle: MyGuiControlButtonStyleEnum.Rectangular,
            size: buttonSize,
            originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            toolTip: "Close this window and show the selected campaign's target on the map.",
            text: new StringBuilder("Show on map"),
            textScale: 0.7f,
            onButtonClick: _ => ShowSelectedOnMap())
        {
            Enabled = false,
        };
        Controls.Add(_showOnMap);

        _status = NewStatusLabel(left);
        Controls.Add(_status);

        _drawnRevision = -1;
    }

    // ---- Frame --------------------------------------------------------------------------------

    public override bool Draw()
    {
        CampaignsComponent component = CampaignsComponent.Instance;
        if (component != null)
        {
            component.SetWant(CampaignsComponent.WantWindow, true);
            if (_drawnRevision != component.Revision || _drawnViewer != Viewer.Revision) Rebuild(component);
            else RefreshDetail(component);
        }
        return base.Draw();
    }

    private void Rebuild(CampaignsComponent component)
    {
        _drawnRevision = component.Revision;
        _drawnViewer = Viewer.Revision;
        if (!CampaignsComponent.Available)
        {
            WriteUnavailable("This server does not offer campaigns to the client.");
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

        int mine = 0;
        for (int i = 0; i < component.Campaigns.Count; i++)
            if (component.Campaigns[i].PlayerIssued) mine++;
        _heading.Text = "[" + component.FactionTag + "]  " + component.Campaigns.Count + " campaign(s), "
                        + mine + " of " + component.Cap + " player-placed slots in use";
        RebuildRows(component);
        RefreshButtons();
        RefreshDetail(component);
    }

    private void WriteUnavailable(string message)
    {
        if (_heading != null) _heading.Text = "Campaigns";
        if (_table != null) _table.Clear();
        if (_detail != null) { _detail.Clear(); _detail.AppendText(message); }
        _selectedFocusId = null;
        if (_cancel != null) _cancel.Enabled = false;
        if (_status != null) _status.Text = message;
    }

    /// <summary>Every snapshot rebuilds the rows; the scroll offset is put back
    /// (<see cref="TableRows"/>) so a campaign below the fold stays in view.</summary>
    private void RebuildRows(CampaignsComponent component)
    {
        TableRows.PreservingScroll(_table, () =>
        {
            _table.Clear();
            for (int i = 0; i < component.Campaigns.Count; i++)
            {
                WireCampaign c = component.Campaigns[i];
                var row = new MyGuiControlTable.Row(c);
                row.AddCell(new MyGuiControlTable.Cell(KindColumn(c)));
                row.AddCell(new MyGuiControlTable.Cell(TargetColumn(c), null, TargetColumn(c)));
                row.AddCell(new MyGuiControlTable.Cell(LastStrikeColumn(c)));
                row.AddCell(new MyGuiControlTable.Cell(OutcomeColumn(c), null, OutcomeDetail(c)));
                row.AddCell(new MyGuiControlTable.Cell(ExpiresColumn(c)));
                _table.Add(row);
            }
            RestoreSelection();
        });
    }

    private void RestoreSelection()
    {
        if (string.IsNullOrEmpty(_selectedFocusId)) return;
        for (int i = 0; i < _table.RowsCount; i++)
        {
            if (!(_table.GetRow(i).UserData is WireCampaign)) continue;
            var c = (WireCampaign)_table.GetRow(i).UserData;
            if (!string.Equals(c.FocusId, _selectedFocusId, StringComparison.Ordinal)) continue;
            _table.SelectedRowIndex = i;
            return;
        }
        _selectedFocusId = null;
    }

    internal static string KindColumn(WireCampaign c)
    {
        string kind = c.Kind == 1 ? "Conquer" : c.Kind == 2 ? "Defend" : "Raid";
        return c.PlayerIssued ? kind + " *" : kind;
    }

    private static string TargetColumn(WireCampaign c)
    {
        if (!string.IsNullOrEmpty(c.TargetNodeId))
            return string.IsNullOrEmpty(c.TargetNodeName) ? PlaceNames.Of(c.TargetNodeId)
                                                          : UiText.Place(c.TargetNodeName, c.TargetNodeId);
        // A region-wide campaign has a region key, not a place a player can name; say what it is.
        return string.IsNullOrEmpty(c.RegionKey) ? "-" : "a region of space";
    }

    /// <summary>When it last acted; before the first time, why it has not (the server's hold
    /// reason), so "not yet" never stands alone when the server knows the cause.</summary>
    private static string LastStrikeColumn(WireCampaign c)
    {
        if (c.LastDispatchUtcTicks <= 0)
        {
            if (c.Hold == 1) return "no target";
            if (c.Hold != 0) return "held: " + CampaignText.HoldShort(c.Hold);
            return c.CandidateCount == 0 ? "no target" : "not yet";
        }
        return Ago(c.LastDispatchUtcTicks);
    }

    /// <summary>The price the hold sentence names: a circuit's, or a raid's. A conquest's strike
    /// may be either price, so it names none.</summary>
    private static long HoldPrice(WireCampaign c, CampaignsComponent component)
    {
        if (c.Kind == 2) return component.Terms.Sent ? component.Terms.DefendCostPerCircuit : 0L;
        return c.Kind == 0 ? component.RaidCost : 0L;
    }

    private static string Ago(long utcTicks)
    {
        double seconds = (DateTime.UtcNow - new DateTime(utcTicks, DateTimeKind.Utc)).TotalSeconds;
        return UiText.Ago((long)Math.Max(0, seconds));
    }

    /// <summary>The verb for <see cref="WireCampaign.LastOutcome"/>. A defensive focus never
    /// attacks and so never carries one.</summary>
    private static string OutcomeVerb(byte outcome)
    {
        switch (outcome)
        {
            case 1: return "not sent";
            case 2: return "beaten off";
            case 3: return "landed";
            default: return null;
        }
    }

    private static string OutcomeColumn(WireCampaign c)
    {
        string verb = OutcomeVerb(c.LastOutcome);
        if (verb == null) return "-";
        return c.LastOutcomeUtcTicks > 0 ? verb + " " + Ago(c.LastOutcomeUtcTicks) : verb;
    }

    /// <summary>The tooltip behind the outcome cell: the arithmetic that decided it, in the terms
    /// a player can act on. The range is the point, not the totals -- a squadron out-ranged at the
    /// opening bracket loses before anything it carries can fire, and building more of the same
    /// hull changes nothing.</summary>
    private static string OutcomeDetail(WireCampaign c)
    {
        string verb = OutcomeVerb(c.LastOutcome);
        if (verb == null) return "Nothing has come back under this campaign yet.";
        var sb = new StringBuilder();
        sb.Append(c.LastOutcome == 3 ? "The strike landed."
                  : c.LastOutcome == 1 ? "Outgunned on paper, so no fleet was sent."
                  : "The fleet was outgunned and beaten off.");
        if (c.LastOutcomeOpposedDps > 0)
            sb.Append("\nAt ").Append(UiText.Distance(c.LastOutcomeRangeM)).Append(": our damage per second ")
              .Append(c.LastOutcomeOwnDps).Append(" against their ").Append(c.LastOutcomeOpposedDps).Append('.');
        if (c.LastOutcomeHullsTotal > 0)
            sb.Append("\nCommitted ").Append(c.LastOutcomeHullsTotal)
              .Append(c.LastOutcomeHullsTotal == 1 ? " ship, lost " : " ships, lost ")
              .Append(c.LastOutcomeHullsLost).Append('.');
        return sb.ToString();
    }

    private static string ExpiresColumn(WireCampaign c)
    {
        if (c.ExpiresUtcTicks <= 0) return "-";
        double seconds = (new DateTime(c.ExpiresUtcTicks, DateTimeKind.Utc) - DateTime.UtcNow).TotalSeconds;
        if (seconds <= 0) return "due";
        return UiText.In((long)seconds);
    }

    private WireCampaign? Selected()
    {
        MyGuiControlTable.Row row = _table != null ? _table.SelectedRow : null;
        if (row == null || !(row.UserData is WireCampaign)) return null;
        return (WireCampaign)row.UserData;
    }

    private void OnSelected(MyGuiControlTable table, MyGuiControlTable.EventArgs args)
    {
        MyGuiControlTable.Row row = table.SelectedRow;
        _selectedFocusId = row != null && row.UserData is WireCampaign
            ? ((WireCampaign)row.UserData).FocusId
            : null;
        RefreshButtons();
    }

    private void RefreshButtons()
    {
        WireCampaign? selected = Selected();
        if (_cancel != null)
        {
            // A campaign the AI placed is not the player's to call off; one a leader placed is not a
            // member's (FAC-575, audit KM-11). Each says so on the greyed button.
            string why = !selected.HasValue ? null
                : !selected.Value.PlayerIssued ? "Placed by your faction's own planning, not by a player; it cannot be cancelled here."
                : Viewer.CommandBlocked;
            DisabledReason.Apply(_cancel, selected.HasValue && selected.Value.PlayerIssued && why == null, why);
        }
        if (_showOnMap != null)
            _showOnMap.Enabled = selected.HasValue && !string.IsNullOrEmpty(selected.Value.TargetNodeId)
                                 && Map.MapLinks.Available;
    }

    private void ShowSelectedOnMap()
    {
        WireCampaign? selected = Selected();
        if (!selected.HasValue || string.IsNullOrEmpty(selected.Value.TargetNodeId)) return;
        Map.MapLinks.ShowNode(selected.Value.TargetNodeId, null, selected.Value.TargetNodeName, this);
    }

    private void OnCancelClicked(MyGuiControlButton button)
    {
        WireCampaign? selected = Selected();
        CampaignsComponent component = CampaignsComponent.Instance;
        if (component == null || !selected.HasValue || !selected.Value.PlayerIssued) return;
        WireCampaign c = selected.Value;
        string focusId = c.FocusId;
        Confirm.Ask("Cancel " + ConfirmText.CampaignKindName(c.Kind),
            ConfirmText.CancelCampaignBody(c.Kind, TargetColumn(c)), "Cancel it", delegate
            {
                CampaignsComponent current = CampaignsComponent.Instance;
                if (current != null) current.SendCancel(focusId);
            });
    }

    private void RefreshDetail(CampaignsComponent component)
    {
        if (_detail == null || _status == null) return;
        WireCampaign? selected = Selected();
        _detail.Clear();
        if (!selected.HasValue)
        {
            _detail.AppendText(component.Campaigns.Count == 0
                ? "No campaigns.\n\nOpen the map (M) and select a node. On one your faction does "
                  + "not own, choose Raid or Conquer: your faction's combat ships will be sent against "
                  + "it whenever it can afford a strike. On one of your own, choose Defend: your "
                  + "faction keeps a patrol circuit over it and your nodes near it."
                : Viewer.MayCommand
                    ? "Select a campaign. Rows marked * were placed by a player of your faction; a leader can cancel them."
                    : "Select a campaign. Rows marked * were placed by a player of your faction. " + Viewer.CommandBlocked);
        }
        else
        {
            WriteDetail(selected.Value, component);
        }
        if (!string.IsNullOrEmpty(component.LastCommandMessage)
            && (DateTime.UtcNow - component.LastCommandUtc).TotalSeconds < CampaignsComponent.CommandMessageSeconds)
        {
            _status.Text = OneLine(PlaceNames.InText(component.LastCommandMessage));
            return;
        }
        int age = (int)Math.Max(0, (DateTime.UtcNow - component.LastSnapshotUtc).TotalSeconds);
        _status.Text = "Each strike costs: raid " + UiText.Credits(component.RaidCost) + ", conquer "
                       + UiText.Credits(component.ConquerCost)
                       + (component.Terms.Sent
                              ? ", circuit " + UiText.Credits(component.Terms.DefendCostPerCircuit)
                                + "   -   treasury " + UiText.Credits(component.Terms.Treasury)
                              : "")
                       + "   -   updated " + UiText.Ago(age);
    }

    private void WriteDetail(WireCampaign c, CampaignsComponent component)
    {
        AppendLine(KindColumn(c) + " campaign");
        AppendLine("");
        AppendLine("Target: " + TargetColumn(c));
        if (!string.IsNullOrEmpty(c.StagingNodeId))
            AppendLine("Ships gather at: " + PlaceNames.Of(c.StagingNodeId));
        AppendLine("Why: " + CauseName(c.Cause));
        AppendLine((c.Kind == 2 ? "Nodes on the patrol circuit: " : "Possible targets: ") + c.CandidateCount);
        AppendLine((c.Kind == 2 ? "Last patrol: " : "Last attempt: ") + LastStrikeColumn(c));
        string hold = CampaignText.HoldLine(c.Hold, c.Kind == 2, HoldPrice(c, component));
        if (hold.Length > 0) AppendLine(hold);
        if (OutcomeVerb(c.LastOutcome) != null)
        {
            AppendLine("Outcome: " + OutcomeColumn(c));
            if (c.LastOutcomeOpposedDps > 0)
                AppendLine("  Decided at " + UiText.Distance(c.LastOutcomeRangeM) + ": our damage per second "
                           + c.LastOutcomeOwnDps + " against their " + c.LastOutcomeOpposedDps
                           + (c.LastOutcome == 1
                                  ? ", so no fleet was sent."
                                  : ", the range at which they out-gunned us."));
            if (c.LastOutcomeHullsTotal > 0)
                AppendLine("  Sent " + c.LastOutcomeHullsTotal + " ships, lost " + c.LastOutcomeHullsLost + ".");
        }
        AppendLine("Expires: " + ExpiresColumn(c));
        AppendLine("");
        if (c.Kind == 2)
            AppendLine("A defend campaign keeps a patrol circuit over the node at its centre and "
                       + "your nodes near it. A patrol that finds a node under threat stays to "
                       + "defend it. Each circuit costs "
                       + (component.Terms.Sent
                              ? UiText.Credits(component.Terms.DefendCostPerCircuit)
                              : "the faction's patrol cost")
                       + ".");
        else if (c.Kind == 1)
            AppendLine("A conquer campaign raids the target while its owner still holds it firmly, and sends a "
                       + "conquer fleet once the owner's hold is low enough. It ends when the node is taken. Each "
                       + "strike costs " + UiText.Credits(component.ConquerCost) + " (conquer) or "
                       + UiText.Credits(component.RaidCost) + " (raid).");
        else
            AppendLine("A raid campaign keeps striking the target for loot, and to wear down its owner's hold. "
                       + "Each strike costs " + UiText.Credits(component.RaidCost) + ".");
        if (!c.PlayerIssued)
            AppendLine("\nStarted by your faction itself, not by a player, so it cannot be cancelled here.");
    }

    private static string CauseName(byte cause)
    {
        switch (cause)
        {
            case 0: return "a weak, valuable neighbour";
            case 1: return "its owner broke a treaty";
            case 2: return "its owner attacked us";
            case 3: return "a campaign of terror";
            case 4: return "started by a player";
            default: return "unknown";
        }
    }

    private void AppendLine(string text)
    {
        _detail.AppendText(text);
        _detail.AppendLine();
    }

    private static string OneLine(string text)
    {
        return text.Replace("\r", " ").Replace("\n", " ").Trim();
    }
}
