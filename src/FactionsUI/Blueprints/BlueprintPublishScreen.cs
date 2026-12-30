using System;
using System.Text;
using Factions.Wire;
using Sandbox.Graphics.GUI;
using Sandbox.ModAPI;
using VRage.Game;
using VRage.Utils;
using VRageMath;

namespace FactionsUI.Blueprints;

/// <summary>
/// The Publish to Factions dialog (FAC-438): a name, who may use the design, and for a station the
/// site it is for. What the blueprint is — ship or station, blocks, grids, and whose workshop item —
/// is read out above the fields, because the player cannot change it here.
///
/// <para>The site is chosen because a blueprint stands nowhere to be measured; a scanned station's
/// site is measured where it stood. A refit never crosses sites, so the choice decides which nodes
/// the design is offered at.</para>
/// </summary>
internal sealed class BlueprintPublishScreen : FactionsWindow
{
    private static readonly Vector2 WindowSize = new Vector2(0.62f, 0.62f);

    private const string NameRule = "The name keeps only letters, digits, - and _, and at most 60 "
                                    + "characters; anything else is dropped.";

    private const int ScopeFaction = 0;
    private const int ScopeAll = 1;
    private const int SiteSpace = 0;
    private const int SiteSurface = 1;

    internal static BlueprintPublishScreen Instance { get; private set; }

    private readonly LoadedBlueprint _blueprint;
    private MyGuiControlTextbox _name;
    private MyGuiControlCombobox _scope;
    private MyGuiControlCombobox _site;

    private BlueprintPublishScreen(LoadedBlueprint blueprint) : base(WindowSize)
    {
        _blueprint = blueprint;
        RecreateControls(constructor: true);
    }

    internal static void Open(LoadedBlueprint blueprint)
    {
        try
        {
            if (Instance != null || blueprint == null) return;
            MyGuiSandbox.AddScreen(new BlueprintPublishScreen(blueprint));
        }
        catch (Exception ex)
        {
            Plugin.Log("blueprint publish dialog open failed: " + ex);
        }
    }

    public override string GetFriendlyName() => "FactionsUI.BlueprintPublishScreen";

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
        AddCaption(_blueprint.Station ? "Publish station design" : "Publish ship design");

        Vector2 topLeft = -WindowSize * 0.5f;
        float left = topLeft.X + LeftMargin;
        float fieldLeft = left + 0.16f;
        var fieldSize = new Vector2(0.36f, 0.04f);
        float row = topLeft.Y + 0.10f;

        AddLabel(new Vector2(left, row + 0.008f), "Name");
        _name = new MyGuiControlTextbox(defaultText: BlueprintPublishFlow.DefaultName(_blueprint.Name))
        {
            Position = new Vector2(fieldLeft, row),
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Size = fieldSize,
            Name = "PublishName",
        };
        _name.SetToolTip(NameRule);
        Controls.Add(_name);

        row += 0.06f;
        AddLabel(new Vector2(left, row + 0.008f), "Usable by");
        _scope = new MyGuiControlCombobox
        {
            Position = new Vector2(fieldLeft, row),
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Size = fieldSize,
            Name = "PublishScope",
        };
        _scope.AddItem(ScopeFaction, "This faction only", null, null, false);
        _scope.AddItem(ScopeAll, "Every faction", null, null, false);
        _scope.SelectItemByKey(ScopeFaction, false);
        _scope.SetToolTip(ConfirmText.ScopeOwnExplained + "\n" + ConfirmText.ScopeAllExplained);
        Controls.Add(_scope);

        if (_blueprint.Station)
        {
            row += 0.06f;
            AddLabel(new Vector2(left, row + 0.008f), "Stands in");
            _site = new MyGuiControlCombobox
            {
                Position = new Vector2(fieldLeft, row),
                OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
                Size = fieldSize,
                Name = "PublishSite",
            };
            _site.AddItem(SiteSpace, "Space", null, null, false);
            _site.AddItem(SiteSurface, "On a planet's surface", null, null, false);
            _site.SelectItemByKey(SiteSpace, false);
            _site.SetToolTip("A station design is offered only at nodes on the same side of the ground/space split.");
            Controls.Add(_site);
        }

        row += 0.07f;
        var info = new MyGuiControlMultilineText(
            new Vector2(left, row), new Vector2(WindowSize.X - 0.04f, 0.22f), null, "Blue", 0.75f,
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP)
        {
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
        };
        info.Text = new StringBuilder(InfoText());
        info.Size = new Vector2(WindowSize.X - 0.04f, 0.22f);
        Controls.Add(info);

        Controls.Add(new MyGuiControlButton(
            position: new Vector2(left, -topLeft.Y - 0.09f),
            visualStyle: MyGuiControlButtonStyleEnum.Rectangular,
            size: new Vector2(0.16f, 0.04f),
            originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            toolTip: "Send this blueprint to the server as a new design.",
            text: new StringBuilder("Publish"),
            textScale: 0.7f,
            onButtonClick: OnPublishClicked));

        Controls.Add(new MyGuiControlButton(
            position: new Vector2(left + 0.18f, -topLeft.Y - 0.09f),
            visualStyle: MyGuiControlButtonStyleEnum.Rectangular,
            size: new Vector2(0.16f, 0.04f),
            originAlign: MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            toolTip: "Close without publishing.",
            text: new StringBuilder("Cancel"),
            textScale: 0.7f,
            onButtonClick: b => CloseScreen()));
    }

    private string InfoText()
    {
        var sb = new StringBuilder();
        sb.Append(_blueprint.Station ? "A station design" : "A ship design")
          .Append(": ").Append(UiText.Number(_blueprint.Blocks)).Append(" blocks in ")
          .Append(_blueprint.Grids).Append(_blueprint.Grids == 1 ? " grid. " : " grids. ");
        sb.Append(_blueprint.Station
            ? "Its main grid is static, so it becomes a design your founded nodes can be refitted to. It needs a "
              + "Store block, a Contract block and a Services Terminal on its main grid, and every grid static."
            : "Its main grid is not static, so it becomes a hull your stations can build.");
        if (_blueprint.WorkshopId != 0)
        {
            bool mine = _blueprint.WorkshopOwner != 0 && MyAPIGateway.Multiplayer != null
                        && _blueprint.WorkshopOwner == MyAPIGateway.Multiplayer.MyId;
            sb.Append("\n\nWorkshop item")
              .Append(string.IsNullOrEmpty(_blueprint.WorkshopTitle) ? "" : " '" + _blueprint.WorkshopTitle + "'")
              .Append(mine ? ", yours." : ", by another author: the design is credited to them. Your faction can still use it.");
        }
        sb.Append("\n\nScripts in programmable blocks stay in the design if you have the Scripter role or higher on this server, and are left out otherwise. ").Append(NameRule);
        return sb.ToString();
    }

    private MyGuiControlLabel AddLabel(Vector2 position, string text)
    {
        var label = new MyGuiControlLabel(
            position, null, text, null, 0.75f, "Blue",
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP);
        Controls.Add(label);
        return label;
    }

    private void OnPublishClicked(MyGuiControlButton button)
    {
        try
        {
            bool scopeAll = _scope != null && _scope.GetSelectedKey() == ScopeAll;
            var meta = new WireBlueprintPublish
            {
                Name = _name == null ? "" : _name.Text,
                ScopeAll = scopeAll,
                Station = _blueprint.Station,
                Site = !_blueprint.Station ? ""
                    : _site != null && _site.GetSelectedKey() == SiteSurface ? FactionsWire.SiteSurface : FactionsWire.SiteSpace,
                WorkshopId = _blueprint.WorkshopId,
                AuthorSteamId = _blueprint.WorkshopOwner,
                AuthorName = "",
                BlueprintName = _blueprint.Name ?? "",
            };
            byte[] compressed = _blueprint.Compressed;

            Action send = () =>
            {
                BlueprintPublishComponent component = BlueprintPublishComponent.Instance;
                if (component == null || !component.Publish(meta, compressed))
                    Ships.TerminalShipAssetsComponent.ShowMessage("Not published",
                        "The blueprint could not be sent. Is another one still being published?");
                CloseScreen();
            };
            if (!scopeAll)
            {
                send();
                return;
            }
            Confirm.Ask(_blueprint.Station ? "Publish station design" : "Publish ship design",
                ConfirmText.ScopeAllExplained + "\n\nThe choice is fixed for the design's life.", "Publish", send);
        }
        catch (Exception ex)
        {
            Plugin.Log("blueprint publish request failed: " + ex);
            CloseScreen();
        }
    }
}
