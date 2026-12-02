using System;
using System.Collections.Generic;
using FactionsUI.Settings.Tools;
using Sandbox;
using Sandbox.Graphics.GUI;
using VRage.Input;
using VRage.Utils;
using VRageMath;

namespace FactionsUI.Settings.Elements;

/// <summary>
/// "Press a key" for a Factions keybind: records the key and the Ctrl, Alt and Shift held with it,
/// and touches nothing else.
///
/// <para><b>Why not SE's own box.</b> The settings used SE's private assign-key box, which looks the
/// key up among the game's controls; on a clash it offers "already assigned", and Yes takes the key
/// away from the game's control (decompiled <c>MyGuiScreenOptionsMouseKeyboard</c>,
/// <c>MyGuiControlAssignKeyMessageBox.HandleKey</c> and <c>OverwriteAssignment</c>). It also stored
/// only the bare key, so a chord pressed in it lost its modifiers (FAC-569, audit HUD-5). A Factions
/// key never needs a game control freed: the plugin reads input beside the game, so both act.</para>
/// </summary>
internal sealed class KeyCaptureScreen : MyGuiScreenBase
{
    private static readonly Vector2 WindowSize = new Vector2(0.40f, 0.24f);

    private readonly string _controlName;
    private readonly Action<Binding> _done;
    /// <summary>Keys already down when the box opened, such as the Enter that clicked the button. A
    /// key counts only once it has been pressed after the box opened.</summary>
    private readonly List<MyKeys> _heldAtOpen = new List<MyKeys>();
    private readonly List<MyKeys> _pressed = new List<MyKeys>();

    internal KeyCaptureScreen(string controlName, Action<Binding> done)
        : base(new Vector2(0.5f, 0.5f), MyGuiConstants.SCREEN_BACKGROUND_COLOR, WindowSize, true, null,
               MySandboxGame.Config.UIBkOpacity, MySandboxGame.Config.UIOpacity)
    {
        _controlName = controlName ?? "";
        _done = done;
        m_closeOnEsc = false;   // Esc is read below, so it cancels instead of being bound
        CanBeHidden = true;
        CanHideOthers = false;
        CloseButtonEnabled = false;
        EnabledBackgroundFade = true;
        MyInput.Static.GetListOfPressedKeys(_heldAtOpen);
        RecreateControls(constructor: true);
    }

    public override string GetFriendlyName()
    {
        return "FactionsUI.KeyCaptureScreen";
    }

    public override void RecreateControls(bool constructor)
    {
        base.RecreateControls(constructor);
        AddCaption("Press a key");
        AddLine(-0.03f, _controlName, 0.9f);
        AddLine(0.02f, "Hold Ctrl, Alt or Shift with it for a chord.", 0.7f);
        AddLine(0.05f, "Esc cancels. The game's own controls are left as they are.", 0.7f);
    }

    private void AddLine(float y, string text, float scale)
    {
        Controls.Add(new MyGuiControlLabel(new Vector2(0f, y), null, text, null, scale, "Blue",
                                           MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER));
    }

    public override void HandleInput(bool receivedFocusInThisUpdate)
    {
        base.HandleInput(receivedFocusInThisUpdate);
        if (State != MyGuiScreenState.OPENED) return;

        IMyInput input = MyInput.Static;
        if (input.IsNewKeyPressed(MyKeys.Escape))
        {
            CloseScreen();
            return;
        }

        // A key held at open counts again once it has been let go.
        _heldAtOpen.RemoveAll(k => !input.IsKeyPress(k));
        input.GetListOfPressedKeys(_pressed);
        foreach (MyKeys key in _pressed)
        {
            if (IsModifier(key) || _heldAtOpen.Contains(key) || !input.IsKeyValid(key)) continue;
            Binding binding = new Binding(key, input.IsAnyCtrlKeyPressed(), input.IsAnyAltKeyPressed(),
                                          input.IsAnyShiftKeyPressed());
            CloseScreen();
            try { _done?.Invoke(binding); }
            catch (Exception ex) { Plugin.Log("keybind capture failed: " + ex); }
            return;
        }
    }

    private static bool IsModifier(MyKeys key)
    {
        switch (key)
        {
            case MyKeys.Control:
            case MyKeys.LeftControl:
            case MyKeys.RightControl:
            case MyKeys.Shift:
            case MyKeys.LeftShift:
            case MyKeys.RightShift:
            case MyKeys.Alt:
            case MyKeys.LeftAlt:
            case MyKeys.RightAlt:
            case MyKeys.LeftWindows:
            case MyKeys.RightWindows:
                return true;
            default:
                return false;
        }
    }
}
