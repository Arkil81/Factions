using System;
using System.Collections.Generic;
using System.Text;
using Factions.Wire;
using Sandbox;
using Sandbox.Graphics.GUI;
using VRage.Game;
using VRage.Utils;
using VRageMath;

namespace FactionsUI.Nodes;

/// <summary>
/// The Build dialog: queue one hull at one shipyard, once — or, with Quantity, that many copies of
/// it.
///
/// <para>Outside the rosters on purpose. Rosters say what the fleet is made of and keep it there;
/// this queues hulls and then it is done. A hand-built hull of a design a roster names counts
/// toward that roster's design, and one no roster names is simply extra stock.</para>
///
/// <para>The hull table (<see cref="HullPicker"/>) is filled from the server's own pick-list
/// (<see cref="StationBuildComponent"/>), resolved server-side against the graph, the prefab
/// catalogue and the recipe registry. The client has none of those, so it must not be left to decide
/// what is eligible. The list is a convenience, not an authorisation: the request is re-validated
/// through the same <c>FactionRuntime</c> entry point the chat verb reaches, and its answer is what
/// the status line shows.</para>
/// </summary>
internal sealed class StationBuildScreen : FactionsWindow
{
    /// <summary>Wide enough for the hull table's nine columns.</summary>
    private static readonly Vector2 WindowSize = FullSize;
    /// <summary>Design rows shown: as many as fit above the hint line and the buttons.</summary>
    private const int VisibleRows = 16;

    internal static StationBuildScreen Instance { get; private set; }

    private readonly string _nodeId;

    private HullPicker _hulls;
    private MyGuiControlLabel _hint;
    private MyGuiControlLabel _status;
    private MyGuiControlButton _queue;
    private MyGuiControlTextbox _quantity;

    private int _drawnRevision = -1;

    /// <summary>When a Queue was sent and its reply has not come back, so Queue stays disabled and a
    /// second click cannot queue a second hull (PRD-6). Null when nothing is outstanding.</summary>
    private DateTime? _awaitingSinceUtc;

    /// <summary>How long Queue waits for a reply before it is offered again. The server answers in
    /// well under a second; this only stops a lost reply from disabling the button for good.</summary>
    private const double AwaitReplySeconds = 15.0;

    private StationBuildScreen(string nodeId)
        : base(WindowSize)
    {
        _nodeId = nodeId;
        RecreateControls(constructor: true);
    }

    /// <summary>Opens the dialog on <paramref name="nodeId"/>, or retargets the one already open.
    /// Both openers — the station window and the queue window — call this and neither has to know
    /// whether the other left one up.</summary>
    internal static void Open(string nodeId)
    {
        if (string.IsNullOrEmpty(nodeId)) return;
        try
        {
            StationBuildScreen existing = Instance;
            if (existing != null)
            {
                if (string.Equals(existing._nodeId, nodeId, StringComparison.Ordinal)) return;
                // A dialog on a different yard is closed rather than reused: what can fly out of one
                // yard is not what can fly out of the other.
                existing.CloseScreen();
            }
            MyGuiSandbox.AddScreen(new StationBuildScreen(nodeId));
        }
        catch (Exception ex)
        {
            Plugin.Log("build dialog open failed: " + ex);
        }
    }

    public override string GetFriendlyName()
    {
        return "FactionsUI.StationBuildScreen";
    }

    public override void LoadContent()
    {
        base.LoadContent();
        Instance = this;
        StationBuildComponent component = StationBuildComponent.Instance;
        if (component != null) component.Query(_nodeId, force: true);
    }

    public override void OnRemoved()
    {
        // Guarded on still being the current dialog for the reason NodeDetailScreen records: SE
        // defers both the removal and the add. Nothing to release — this screen holds no watch.
        if (Instance == this) Instance = null;
        base.OnRemoved();
    }

    // ---- Chrome -------------------------------------------------------------------------------

    public override void RecreateControls(bool constructor)
    {
        base.RecreateControls(constructor);
        AddCaption("Build a ship");

        Vector2 topLeft = -WindowSize * 0.5f;
        float left = topLeft.X + LeftMargin;

        _hulls = new HullPicker(Controls, new Vector2(left, topLeft.Y + 0.09f), ContentWidth, VisibleRows,
                                "StationBuild");
        _hulls.SelectionChanged += OnSelectionChanged;

        _hint = AddLabel(new Vector2(left, _hulls.Bottom), "", 0.65f);

        var buttonSize = new Vector2(0.16f, 0.04f);
        float buttonTop = -topLeft.Y - 0.10f;
        _queue = new MyGuiControlButton(
            position: new Vector2(left, buttonTop),
            visualStyle: MyGuiControlButtonStyleEnum.Rectangular,
            size: buttonSize,
            originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            toolTip: "Queue this design at this shipyard, Quantity times.",
            text: new StringBuilder("Queue"),
            textScale: 0.7f,
            onButtonClick: OnQueueClicked)
        {
            Enabled = false,
        };
        Controls.Add(_queue);

        var cancel = new MyGuiControlButton(
            position: new Vector2(left + 0.18f, buttonTop),
            visualStyle: MyGuiControlButtonStyleEnum.Rectangular,
            size: buttonSize,
            originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            toolTip: null,
            text: new StringBuilder("Close"),
            textScale: 0.7f,
            onButtonClick: _ => CloseScreen());
        Controls.Add(cancel);

        // Right of the two buttons rather than above them: the rows above are the hull table and
        // its hint.
        AddLabel(new Vector2(left + 0.37f, buttonTop + 0.008f), "Quantity", 0.75f);
        _quantity = new MyGuiControlTextbox(defaultText: "1")
        {
            Position = new Vector2(left + 0.47f, buttonTop),
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Size = new Vector2(0.08f, 0.04f),
            Name = "StationBuildQuantity",
        };
        Controls.Add(_quantity);

        _status = AddLabel(new Vector2(left, -topLeft.Y - 0.05f), "Waiting for the server...", 0.7f);

        _drawnRevision = -1;
    }

    private MyGuiControlLabel AddLabel(Vector2 position, string text, float scale)
    {
        var label = new MyGuiControlLabel(
            position, null, text, null, scale, "Blue",
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP);
        Controls.Add(label);
        return label;
    }

    // ---- Frame --------------------------------------------------------------------------------

    public override bool Draw()
    {
        StationBuildComponent component = StationBuildComponent.Instance;
        if (component != null)
        {
            // Re-asked every frame rather than only on open, matching the node window's watch: a
            // dialog opened before the uplink was granted would otherwise stay blank until it was
            // reopened. The component drops a repeat within its own interval.
            component.Query(_nodeId, force: false);
            if (_awaitingSinceUtc.HasValue
                && (component.LastResultUtc >= _awaitingSinceUtc.Value
                    || (DateTime.UtcNow - _awaitingSinceUtc.Value).TotalSeconds > AwaitReplySeconds))
            {
                _awaitingSinceUtc = null;
                UpdateQueueEnabled();
            }
            if (_drawnRevision != component.Revision) Rebuild(component);
        }
        return base.Draw();
    }

    private void Rebuild(StationBuildComponent component)
    {
        _drawnRevision = component.Revision;

        if (!StationBuildComponent.Available)
        {
            WriteUnavailable("This server does not offer the Build button.");
            return;
        }
        if (!component.HasOptions || !string.Equals(component.NodeId, _nodeId, StringComparison.Ordinal))
        {
            WriteUnavailable("Waiting for the server...");
            return;
        }
        if (component.Prefabs.Count == 0)
        {
            WriteUnavailable("There is nothing here you may queue. This station needs a Shipyard, "
                             + "and the server needs a ship design for one of its roles.");
            return;
        }

        _hulls.SetHulls(component.Prefabs, component.Roles);
        RefreshHint();
        RefreshStatus(component);
    }

    /// <summary>Every state where there is nothing to pick. One path, so no half-filled table can
    /// survive any of them.</summary>
    private void WriteUnavailable(string message)
    {
        if (_hulls != null) _hulls.Clear();
        if (_hint != null) _hint.Text = "";
        if (_queue != null) _queue.Enabled = false;
        if (_status != null) _status.Text = message;
    }

    private void OnSelectionChanged()
    {
        RefreshHint();
        UpdateQueueEnabled();
    }

    private void UpdateQueueEnabled()
    {
        if (_queue != null) _queue.Enabled = _hulls != null && _hulls.HasSelection && !_awaitingSinceUtc.HasValue;
    }

    /// <summary>The one number in the table a player cannot act on after the fact. A hull that
    /// cannot leave the yard it was built at is a stranded grid and a wasted BOM, and the server will
    /// still build it if asked — this is the only warning there is.</summary>
    private void RefreshHint()
    {
        WireBuildPrefab prefab;
        if (!_hulls.TryGetSelected(out prefab))
        {
            _hint.Text = _hulls.HullCount == 0 ? "" : "Pick a design. Click a column header to sort.";
            return;
        }
        string bill = Factions.Wire.CostText.BillSummary(prefab.Bill);
        _hint.Text = prefab.CanFlyFromHere
            ? (bill.Length > 0 ? bill + ". " : "")
              + "Each is built once; Quantity queues several. To keep a design built, add a line to your doctrine: K menu > Assets > Fleet."
            : "This design cannot fly out of this shipyard. It would be built and then stranded here.";
    }

    private void RefreshStatus(StationBuildComponent component)
    {
        if (!string.IsNullOrEmpty(component.LastResultMessage)
            && (DateTime.UtcNow - component.LastResultUtc).TotalSeconds
               < StationBuildComponent.ResultMessageSeconds)
        {
            _status.Text = OneLine(component.LastResultMessage);
            return;
        }
        _status.Text = component.Prefabs.Count + " design(s) this shipyard can build.";
    }

    // ---- Queue --------------------------------------------------------------------------------

    private void OnQueueClicked(MyGuiControlButton button)
    {
        StationBuildComponent component = StationBuildComponent.Instance;
        if (component == null) return;

        WireBuildPrefab prefab;
        if (!_hulls.TryGetSelected(out prefab))
        {
            _status.Text = "Pick a design first.";
            return;
        }

        int count;
        if (!ConfirmText.TryParseWholeNumber(_quantity != null ? _quantity.Text : "1", out count))
        {
            _status.Text = "Quantity must be a positive whole number.";
            return;
        }
        // Clamped here only when the server has said its cap; otherwise the server clamps and its
        // reply says so.
        int max = component.MaxPerRequest;
        if (max > 0 && count > max)
        {
            count = max;
            if (_quantity != null) _quantity.Text = count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        string prefabId = prefab.PrefabId;
        Confirm.Ask(count > 1 ? "Build ships" : "Build a ship",
            ConfirmText.QueueBody(prefabId, StationLabel(), prefab.BomUnits, prefab.CanFlyFromHere,
                prefab.Bill, ItemNames.Describe, count),
            "Queue", () => Commit(prefabId, count));
    }

    private void Commit(string prefabId, int count)
    {
        StationBuildComponent component = StationBuildComponent.Instance;
        if (component == null) return;
        // Stamped before the send, so a failure the component answers synchronously still counts
        // as the reply.
        _awaitingSinceUtc = DateTime.UtcNow;
        component.SendBuild(_nodeId, prefabId, count);
        UpdateQueueEnabled();
        if (_status != null)
            _status.Text = "Asked the server to queue " + (count > 1 ? count + " x " : "")
                           + UiText.Design(null, prefabId) + "...";
        // The dialog stays open: the server's answer is the only place a refusal is ever shown, and
        // it is shown here.
        component.Query(_nodeId, force: true);
    }

    /// <summary>The station's name when the node window behind has it, else its id.</summary>
    private string StationLabel()
    {
        NodeDetailComponent detail = NodeDetailComponent.Instance;
        if (detail != null && detail.HasSnapshot
            && string.Equals(detail.Detail.Id, _nodeId, StringComparison.Ordinal)
            && !string.IsNullOrEmpty(detail.Detail.DisplayName))
            return detail.Detail.DisplayName + " (" + _nodeId + ")";
        return _nodeId;
    }

    /// <summary>The runtime's replies are written for chat and can carry newlines; the status line
    /// is a single <see cref="MyGuiControlLabel"/>.</summary>
    private static string OneLine(string text)
    {
        return text.Replace("\r", " ").Replace("\n", " ").Trim();
    }
}
