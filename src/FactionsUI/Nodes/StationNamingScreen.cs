using System;
using System.Text;
using Factions.Wire;
using Sandbox;
using Sandbox.Graphics.GUI;
using VRage.Game;
using VRage.Utils;
using VRageMath;

namespace FactionsUI.Nodes;

/// <summary>
/// A station's name, and the faction's two naming settings: the theme its station names (and looks)
/// come from, and what happens to a station's name when the faction takes it.
///
/// <para><b>Only ever opened by the player.</b> Under the Ask policy a station that changes hands keeps
/// its name and the theme's suggestion waits here; the server says so in chat and nothing opens on
/// its own, because an acquisition can land mid-fight and a window would take the flight controls.</para>
///
/// <para>It reads <see cref="NodeDetailComponent"/>'s snapshot rather than holding a subscription of
/// its own, and closes itself if the window behind is retargeted onto another node — the reasons
/// <see cref="StationDevelopScreen"/> records.</para>
/// </summary>
internal sealed class StationNamingScreen : FactionsWindow
{
    private static readonly Vector2 WindowSize = new Vector2(0.6f, 0.62f);
    private static readonly Vector2 ButtonSize = new Vector2(0.17f, 0.038f);
    private const float RowStep = 0.05f;

    internal static StationNamingScreen Instance { get; private set; }

    private readonly string _nodeId;

    private MyGuiControlLabel _heading;
    private MyGuiControlLabel _current;
    private MyGuiControlLabel _suggestion;
    private MyGuiControlButton _useSuggested;
    private MyGuiControlButton _keepCurrent;
    private MyGuiControlTextbox _newName;
    private MyGuiControlButton _rename;
    private MyGuiControlCombobox _theme;
    private MyGuiControlCombobox _policy;
    private MyGuiControlLabel _policyNote;
    private MyGuiControlLabel _status;

    private int _drawnRevision = -1;
    /// <summary>The name the textbox was last filled from. The box is refilled only when the
    /// station's name changes, never under a player who is typing.</summary>
    private string _seededName;
    private string _localMessage;
    private DateTime _localMessageUtc;

    private StationNamingScreen(string nodeId)
        : base(WindowSize)
    {
        _nodeId = nodeId;
        RecreateControls(constructor: true);
    }

    internal static void Open(string nodeId)
    {
        if (string.IsNullOrEmpty(nodeId)) return;
        try
        {
            StationNamingScreen existing = Instance;
            if (existing != null)
            {
                if (string.Equals(existing._nodeId, nodeId, StringComparison.Ordinal)) return;
                existing.CloseScreen();
            }
            MyGuiSandbox.AddScreen(new StationNamingScreen(nodeId));
        }
        catch (Exception ex)
        {
            Plugin.Log("naming window open failed: " + ex);
        }
    }

    public override string GetFriendlyName()
    {
        return "FactionsUI.StationNamingScreen";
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

    // ---- Chrome -------------------------------------------------------------------------------

    public override void RecreateControls(bool constructor)
    {
        base.RecreateControls(constructor);
        AddCaption("Naming");

        Vector2 topLeft = -WindowSize * 0.5f;
        float left = topLeft.X + LeftMargin;
        float right = -topLeft.X - 0.02f;
        float y = topLeft.Y + 0.09f;

        _heading = AddLabel(left, y, "", 0.9f);
        y += RowStep;

        AddLabel(left, y, "THIS STATION", 0.7f);
        y += RowStep * 0.7f;
        _current = AddLabel(left, y, "", 0.75f);
        y += RowStep * 0.8f;
        _suggestion = AddLabel(left, y, "", 0.75f);
        y += RowStep * 0.7f;
        _useSuggested = AddButton(left, y, "Use suggested",
            "Rename this station to the name your theme suggested.", b => SendSuggestion(true));
        _keepCurrent = AddButton(left + ButtonSize.X + 0.01f, y, "Keep current",
            "Keep this station's name and drop the suggestion.", b => SendSuggestion(false));
        y += RowStep;

        _newName = new MyGuiControlTextbox(defaultText: "", maxLength: 40)
        {
            Position = new Vector2(left, y),
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Size = new Vector2(right - left - ButtonSize.X - 0.01f, 0.04f),
            Name = "StationNamingNewName",
        };
        _newName.SetToolTip("A name of your own for this station, up to 40 characters.");
        Controls.Add(_newName);
        _rename = AddButton(right - ButtonSize.X, y, "Rename",
            "Give this station the name in the box.", b => SendRename());
        y += RowStep * 1.3f;

        AddLabel(left, y, "YOUR FACTION - EVERY STATION", 0.7f);
        y += RowStep * 0.8f;
        float fieldLeft = left + 0.2f;
        float fieldWidth = right - fieldLeft;

        AddLabel(left, y + 0.006f, "Theme", 0.75f);
        _theme = new MyGuiControlCombobox
        {
            Position = new Vector2(fieldLeft, y),
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Size = new Vector2(fieldWidth, 0.04f),
            Name = "StationNamingTheme",
        };
        for (int i = 0; i < Themes.Length; i++) _theme.AddItem(i, Themes[i], null, null, false);
        _theme.SetToolTip("Where your station names come from, and the look of the stations you found: "
                          + "Pirate builds the pirate-cut designs, every other theme the standard ones. "
                          + "Stations already standing keep their names and looks.");
        _theme.ItemSelected += OnThemeSelected;
        Controls.Add(_theme);
        y += RowStep;

        AddLabel(left, y + 0.006f, "Taken stations", 0.75f);
        _policy = new MyGuiControlCombobox
        {
            Position = new Vector2(fieldLeft, y),
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            Size = new Vector2(fieldWidth, 0.04f),
            Name = "StationNamingPolicy",
        };
        _policy.AddItem((long)WireRenamePolicy.Ask, "Keep the name, suggest one", null, null, false);
        _policy.AddItem((long)WireRenamePolicy.Always, "Rename from the theme", null, null, false);
        _policy.AddItem((long)WireRenamePolicy.Keep, "Keep the name", null, null, false);
        _policy.SetToolTip("What happens to a station's name when your faction founds, claims or "
                           + "captures it.");
        _policy.ItemSelected += OnPolicySelected;
        Controls.Add(_policy);
        y += RowStep * 0.9f;
        _policyNote = AddLabel(left, y, "", 0.65f);

        _status = AddLabel(left, -topLeft.Y - 0.05f, "", 0.7f);

        _drawnRevision = -1;
        _seededName = null;
    }

    private static readonly string[] Themes = { "Military", "Miner", "Trader", "Builder", "Pirate" };

    private MyGuiControlLabel AddLabel(float x, float y, string text, float scale)
    {
        var label = new MyGuiControlLabel(
            new Vector2(x, y), null, text, null, scale, "Blue",
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP);
        Controls.Add(label);
        return label;
    }

    private MyGuiControlButton AddButton(float x, float y, string text, string tooltip,
                                         Action<MyGuiControlButton> onClick)
    {
        var button = new MyGuiControlButton(
            position: new Vector2(x, y),
            visualStyle: MyGuiControlButtonStyleEnum.Rectangular,
            size: ButtonSize,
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
        NodeDetailComponent component = NodeDetailComponent.Instance;
        if (component != null)
        {
            if (!string.IsNullOrEmpty(component.WatchedNodeId)
                && !string.Equals(component.WatchedNodeId, _nodeId, StringComparison.Ordinal))
            {
                CloseScreen();
                return base.Draw();
            }
            component.Watch(_nodeId);
            if (_drawnRevision != component.Revision) Rebuild(component);
            RefreshStatus(component);
        }
        return base.Draw();
    }

    private void Rebuild(NodeDetailComponent component)
    {
        _drawnRevision = component.Revision;

        if (!NodeDetailComponent.Available) { WriteUnavailable("Not linked to a Factions server."); return; }
        if (!component.HasSnapshot || !string.Equals(component.Detail.Id, _nodeId, StringComparison.Ordinal))
        {
            WriteUnavailable("Waiting for the server...");
            return;
        }
        WireNodeDetail detail = component.Detail;
        if (!detail.Exists) { WriteUnavailable(NodeDetailComponent.NotOnMapText); return; }
        if (!detail.Owned) { WriteUnavailable("Only your own faction's stations can be named."); return; }

        string name = string.IsNullOrEmpty(detail.DisplayName) ? detail.Id : detail.DisplayName;
        _heading.Text = name + "  -  " + detail.Id;
        _current.Text = detail.HasStation ? "Name: " + name : "Name: " + name + "  (no station yet)";

        bool suggested = !string.IsNullOrEmpty(detail.SuggestedName);
        _suggestion.Text = suggested
            ? "Your theme suggests: " + detail.SuggestedName
            : detail.HasStation ? "No suggestion waiting." : "A station founded here is named when it is founded.";
        _useSuggested.Enabled = suggested;
        _keepCurrent.Enabled = suggested;

        if (!string.Equals(_seededName, name, StringComparison.Ordinal))
        {
            _seededName = name;
            _newName.Text = detail.HasStation ? name : "";
        }
        _newName.Enabled = detail.HasStation;
        _rename.Enabled = detail.HasStation;
        if (!detail.HasStation) _rename.SetToolTip("Found a station here first.");

        int themeKey = Array.IndexOf(Themes, detail.NamingTheme ?? "");
        _theme.SelectItemByKey(themeKey < 0 ? 0 : themeKey, false);
        _policy.SelectItemByKey(detail.RenamePolicy, false);
        _policyNote.Text = PolicyNote((WireRenamePolicy)detail.RenamePolicy);

        bool may = Viewer.MayCommand;
        _theme.Enabled = may;
        _policy.Enabled = may;
        Viewer.GateCommand(_useSuggested);
        Viewer.GateCommand(_keepCurrent);
        Viewer.GateCommand(_rename);
    }

    private static string PolicyNote(WireRenamePolicy policy)
    {
        switch (policy)
        {
            case WireRenamePolicy.Always: return "A station you take is renamed from your theme straight away.";
            case WireRenamePolicy.Keep: return "A station you take keeps its name; no suggestion is made.";
            default: return "A station you take keeps its name; the theme's suggestion waits here.";
        }
    }

    private void WriteUnavailable(string message)
    {
        if (_heading != null) _heading.Text = _nodeId;
        if (_current != null) _current.Text = message;
        if (_suggestion != null) _suggestion.Text = "";
        if (_policyNote != null) _policyNote.Text = "";
        if (_useSuggested != null) _useSuggested.Enabled = false;
        if (_keepCurrent != null) _keepCurrent.Enabled = false;
        if (_rename != null) _rename.Enabled = false;
        if (_newName != null) _newName.Enabled = false;
        if (_theme != null) _theme.Enabled = false;
        if (_policy != null) _policy.Enabled = false;
    }

    private void RefreshStatus(NodeDetailComponent component)
    {
        if (_status == null) return;
        if (!string.IsNullOrEmpty(_localMessage)
            && (DateTime.UtcNow - _localMessageUtc).TotalSeconds < NodeDetailComponent.CommandMessageSeconds)
        {
            _status.Text = _localMessage;
            return;
        }
        if (!string.IsNullOrEmpty(component.LastCommandMessage)
            && (DateTime.UtcNow - component.LastCommandUtc).TotalSeconds < NodeDetailComponent.CommandMessageSeconds)
        {
            _status.Text = PlaceNames.InText(component.LastCommandMessage).Replace('\n', ' ').Replace('\r', ' ');
            return;
        }
        _status.Text = "";
    }

    private void Say(string message)
    {
        _localMessage = message;
        _localMessageUtc = DateTime.UtcNow;
    }

    // ---- Actions ------------------------------------------------------------------------------

    private void OnThemeSelected()
    {
        long key = _theme.GetSelectedKey();
        if (key < 0 || key >= Themes.Length) return;
        Send(WireNodeCommand.NamingTheme, Themes[key], 0);
    }

    private void OnPolicySelected()
    {
        long key = _policy.GetSelectedKey();
        if (key < (long)WireRenamePolicy.Ask || key > (long)WireRenamePolicy.Keep) return;
        Send(WireNodeCommand.RenamePolicy, "", (int)key);
    }

    private void SendSuggestion(bool take)
    {
        Send(WireNodeCommand.NameSuggestion, "", take ? 1 : 0);
    }

    private void SendRename()
    {
        string name = (_newName != null ? _newName.Text ?? "" : "").Trim();
        if (name.Length == 0) { Say("Type a name first."); return; }
        Send(WireNodeCommand.Rename, name, 0);
    }

    private void Send(WireNodeCommand command, string target, int value)
    {
        string blocked = Viewer.CommandBlocked;
        if (blocked != null) { Say(blocked); return; }
        NodeDetailComponent component = NodeDetailComponent.Instance;
        if (component == null) return;
        _localMessage = null;
        component.SendCommand(command, target, value);
    }
}
