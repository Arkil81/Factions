using System;
using System.Globalization;
using System.Text;
using Factions.Wire;
using FactionsUI.Fleet;
using Sandbox;
using Sandbox.Graphics.GUI;
using VRage.Game;
using VRage.Utils;
using VRageMath;

namespace FactionsUI.Store;

/// <summary>
/// The create dialog behind the Store window's "New line..." button: one hull, and how many of it to
/// keep on sale.
///
/// <para>Two fields where the doctrine's dialog has five. A shelf line names no role — the shop files
/// a hull under its own capability class — and no scope node, because the shelf is faction-wide by
/// construction. What is left is the hull and the count.</para>
///
/// <para><b>The hull list is the Fleet window's.</b> <see cref="FleetDoctrineComponent.Prefabs"/> is
/// filled once per doctrine subscribe and is the largest payload in the protocol; asking the server
/// for a second copy to show the same rows would double it. The consequence is stated rather than
/// hidden: with the list not yet delivered this dialog says so and offers to open the Fleet window,
/// which is what fetches it.</para>
///
/// <para>The hull is chosen from the same filterable, sortable table the Build and doctrine dialogs
/// use (<see cref="HullPicker"/>), every hull offered whatever it fits, so the three cannot describe
/// one prefab differently. Every number in it is the server's; the client has no prefab
/// catalogue.</para>
/// </summary>
internal sealed class NewShelfLineScreen : MyGuiScreenBase
{
    /// <summary>Deliberately the doctrine dialog's, which took it from <c>StationBuildScreen</c>:
    /// these interior offsets are the ones confirmed in-game.</summary>
    private static readonly Vector2 WindowSize = new Vector2(0.9f, 0.8f);

    internal static NewShelfLineScreen Instance { get; private set; }

    private HullPicker _hulls;
    private MyGuiControlTextbox _target;
    private MyGuiControlLabel _stats;
    private MyGuiControlLabel _hint;
    private MyGuiControlLabel _status;
    private bool _subscribedFleet;

    private NewShelfLineScreen()
        : base(new Vector2(0.5f, 0.5f), MyGuiConstants.SCREEN_BACKGROUND_COLOR, WindowSize, false, null,
               MySandboxGame.Config.UIBkOpacity, MySandboxGame.Config.UIOpacity)
    {
        m_closeOnEsc = true;
        CanBeHidden = true;
        // The Store window behind this dialog keeps drawing, so the player can see what they already
        // sell — and so its own subscription keeps being re-asserted behind this one.
        CanHideOthers = false;
        CloseButtonEnabled = true;
        EnabledBackgroundFade = true;
        RecreateControls(constructor: true);
    }

    internal static void Open()
    {
        try
        {
            if (Instance != null) return;
            MyGuiSandbox.AddScreen(new NewShelfLineScreen());
        }
        catch (Exception ex)
        {
            Plugin.Log("new shelf line dialog open failed: " + ex);
        }
    }

    public override string GetFriendlyName()
    {
        return "FactionsUI.NewShelfLineScreen";
    }

    public override void LoadContent()
    {
        base.LoadContent();
        Instance = this;
    }

    public override void OnRemoved()
    {
        if (Instance == this) Instance = null;
        // The design list rides on the Fleet window's subscription. Released only if this dialog
        // took it and the Fleet window is not holding it open.
        FleetDoctrineComponent fleet = FleetDoctrineComponent.Instance;
        if (_subscribedFleet && fleet != null && Fleet.FleetDoctrineScreen.Instance == null)
            fleet.SetStreaming(false);
        base.OnRemoved();
    }

    /// <summary>Asks for the design list itself rather than sending the player to the Fleet window
    /// for it, and fills the picker the frame it arrives.</summary>
    public override bool Draw()
    {
        FleetDoctrineComponent fleet = FleetDoctrineComponent.Instance;
        if (fleet != null && _hulls != null)
        {
            if (!fleet.HasOptions && !fleet.Streaming)
            {
                fleet.SetStreaming(true);
                _subscribedFleet = fleet.Streaming;
            }
            if (fleet.HasOptions && _hulls.HullCount == 0 && fleet.Prefabs.Count > 0)
            {
                FillPrefabs();
                RefreshStats();
                if (_status != null) _status.Text = "";
            }
        }
        return base.Draw();
    }

    // ---- Chrome -------------------------------------------------------------------------------

    public override void RecreateControls(bool constructor)
    {
        base.RecreateControls(constructor);
        AddCaption("New store line");

        Vector2 topLeft = -WindowSize * 0.5f;
        float left = topLeft.X + 0.03f;
        float fieldLeft = left + 0.19f;
        var fieldSize = new Vector2(0.16f, 0.04f);
        const float rowStep = 0.05f;

        _hulls = new HullPicker(Controls, new Vector2(left, topLeft.Y + 0.09f), WindowSize.X - 0.06f, 8,
                                "NewShelf");
        _hulls.SelectionChanged += RefreshStats;

        float row = _hulls.Bottom;
        _stats = AddLabel(new Vector2(left, row), "", 0.65f);

        row += rowStep;
        AddLabel(new Vector2(left, row + 0.008f), "Keep on sale", 0.75f);
        _target = new MyGuiControlTextbox(defaultText: "1")
        {
            Position = new Vector2(fieldLeft, row),
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Size = fieldSize,
            Name = "NewShelfTarget",
        };
        Controls.Add(_target);

        row += rowStep;
        _hint = AddLabel(new Vector2(left, row), "", 0.65f);

        var buttonSize = new Vector2(0.16f, 0.04f);
        float buttonTop = -topLeft.Y - 0.10f;
        Controls.Add(new MyGuiControlButton(
            position: new Vector2(left, buttonTop),
            visualStyle: MyGuiControlButtonStyleEnum.Rectangular,
            size: buttonSize,
            originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            toolTip: "Add the store line.",
            text: new StringBuilder("Add"),
            textScale: 0.7f,
            onButtonClick: OnCreateClicked));

        Controls.Add(new MyGuiControlButton(
            position: new Vector2(left + 0.18f, buttonTop),
            visualStyle: MyGuiControlButtonStyleEnum.Rectangular,
            size: buttonSize,
            originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            toolTip: null,
            text: new StringBuilder("Cancel"),
            textScale: 0.7f,
            onButtonClick: _ => CloseScreen()));

        _status = AddLabel(new Vector2(left, -topLeft.Y - 0.05f), "", 0.7f);

        FillPrefabs();
        RefreshStats();
    }

    private MyGuiControlLabel AddLabel(Vector2 position, string text, float scale)
    {
        var label = new MyGuiControlLabel(
            position, null, text, null, scale, "Blue",
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP);
        Controls.Add(label);
        return label;
    }

    // ---- Picker -------------------------------------------------------------------------------

    /// <summary>Every design the server offered the doctrine dialog, unfiltered by role: the Store files
    /// a design under whatever class it belongs to, so a player is not choosing one.</summary>
    private void FillPrefabs()
    {
        FleetDoctrineComponent component = FleetDoctrineComponent.Instance;
        if (component == null || !component.HasOptions || component.Prefabs.Count == 0)
        {
            // Named rather than left as an empty combo: an empty picker and a picker whose list has
            // not arrived look identical, and only one of them is fixed by waiting.
            _status.Text = "Waiting for the server's design list...";
            _hulls.Clear();
            return;
        }

        _hulls.SetHulls(component.Prefabs, null);
    }

    private void RefreshStats()
    {
        WireBuildPrefab prefab;
        if (!TrySelectedPrefab(out prefab))
        {
            _stats.Text = "";
            _hint.Text = "";
            return;
        }

        var sb = new StringBuilder();
        sb.Append("cargo ").Append(Factions.Wire.UiText.Number(prefab.CargoLiters)).Append(" L");
        sb.Append("  -  ").Append(Factions.Wire.UiText.Number((long)Math.Round(prefab.Dps))).Append(" damage/s");
        sb.Append("  -  ").Append((prefab.GridSize ?? "").ToLowerInvariant());
        sb.Append("  -  thrust ").Append(string.IsNullOrEmpty(prefab.Propulsion) ? "none" : prefab.Propulsion);
        if (prefab.DrillYieldScore > 0)
            sb.Append("  -  drill ").Append(prefab.DrillYieldScore.ToString("N1", System.Globalization.CultureInfo.InvariantCulture));
        sb.Append("  -  bill ").Append(Factions.Wire.UiText.Number(prefab.BomUnits)).Append(" units");
        sb.Append("  -  can fly from a shipyard: ").Append(prefab.CanFlyFromHere ? "yes" : "no");
        _stats.Text = sb.ToString();

        _hint.Text = prefab.CanFlyFromHere
            ? "Ships on sale are reserved: your fleet can never send one out."
            : "No shipyard you own can fly this design out. The line would never build anything.";
    }

    private bool TrySelectedPrefab(out WireBuildPrefab prefab)
    {
        prefab = new WireBuildPrefab();
        return _hulls != null && _hulls.TryGetSelected(out prefab);
    }

    // ---- Create -------------------------------------------------------------------------------

    private void OnCreateClicked(MyGuiControlButton button)
    {
        ShelfComponent component = ShelfComponent.Instance;
        if (component == null) return;

        WireBuildPrefab prefab;
        if (!TrySelectedPrefab(out prefab))
        {
            _status.Text = "Pick a design first.";
            return;
        }

        // "2.7" is refused rather than truncated to 2 (STO-25).
        int target;
        if (!ConfirmText.TryParseWholeNumber(_target.Text, out target))
        {
            _status.Text = "Keep on sale must be a positive whole number.";
            return;
        }

        component.SendCreate(prefab.PrefabId, target);

        // The Store window behind this one shows the result, including a refusal, in its status line.
        CloseScreen();
    }
}
