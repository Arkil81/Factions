using System;
using System.Reflection;
using System.Text;
using FactionsUI.Blueprints;
using HarmonyLib;
using Sandbox.Game.GUI;
using Sandbox.Game.Gui;
using Sandbox.Graphics.GUI;
using VRageMath;

namespace FactionsUI.Patches;

/// <summary>
/// The blueprint window's <b>Publish to Factions</b> button (FAC-438): column 0 of the second button
/// row, which vanilla leaves empty beside Take Screenshot and Publish, in the same style. It opens
/// <see cref="BlueprintPublishFlow"/> for the selected blueprint.
///
/// <para>Shown only when the server grants the publish feature, and only on the blueprint list, not
/// the script list the same screen serves. Enabled for a selected local, workshop, cloud or default
/// blueprint, not a folder, and not while a publish is still waiting for its answer. Every hook
/// fails open: a field that does not resolve, or anything thrown, leaves the screen as SE built it.</para>
/// </summary>
internal static class BlueprintScreenPublishPatch
{
    private const string Label = "Publish to Factions";
    private const string Tip = "Publish this blueprint as a Factions design your faction's stations can build. "
                               + "A station blueprint becomes a design your nodes can be refitted to.";

    private static readonly Vector2 Slot = new Vector2(-0.104f, 0.235f) + new Vector2(0f, 0.055f);
    private const float Width = 0.188f;

    private static bool _resolved;
    private static bool _ok;
    private static FieldInfo _selected;
    private static FieldInfo _content;

    private static MyGuiControlButton _button;
    private static MyGuiBlueprintScreen_Reworked _screen;

    private static bool Resolve()
    {
        if (_resolved) return _ok;
        _resolved = true;
        try
        {
            Type t = typeof(MyGuiBlueprintScreen_Reworked);
            _selected = AccessTools.Field(t, "m_selectedBlueprint");
            _content = AccessTools.Field(t, "m_content");
            _ok = _selected != null && _content != null
                  && AccessTools.Method(t, "CreateButtons") != null
                  && AccessTools.Method(t, "UpdateDetailKeyEnable") != null;
        }
        catch (Exception ex)
        {
            Plugin.Log("blueprint publish: resolving the blueprint screen threw: " + ex);
            _ok = false;
        }
        Plugin.Log(_ok
            ? "blueprint publish: blueprint screen hooks bound"
            : "blueprint publish: blueprint screen hooks did not resolve -- the blueprint screen stays vanilla");
        return _ok;
    }

    internal static MyBlueprintItemInfo Selected(MyGuiBlueprintScreen_Reworked screen)
    {
        return screen == null || _selected == null ? null : _selected.GetValue(screen) as MyBlueprintItemInfo;
    }

    private static bool IsBlueprintList(MyGuiBlueprintScreen_Reworked screen)
    {
        object content = _content.GetValue(screen);
        return content is Content c && c == Content.Blueprint;
    }

    [HarmonyPatch(typeof(MyGuiBlueprintScreen_Reworked), "CreateButtons")]
    private static class CreateButtonsPatch
    {
        private static bool Prepare() => Resolve();

        // Runs before RecreateControls shifts every control up by 0.03, which then moves this
        // button with the vanilla ones: the slot is given in their unshifted coordinates.
        private static void Postfix(MyGuiBlueprintScreen_Reworked __instance)
        {
            try
            {
                _screen = __instance;
                _button = MyBlueprintUtils.CreateButton(__instance, Width, new StringBuilder(Label), OnClick,
                    enabled: false, tooltip: null, textScale: 0.8f);
                _button.Position = Slot;
                _button.Size = new Vector2(_button.Size.X, _button.Size.Y * 1.3f);
                _button.ShowTooltipWhenDisabled = true;
                _button.IsAutoScaleEnabled = true;
                _button.IsAutoEllipsisEnabled = true;
                _button.SetToolTip(Tip);
                _button.Visible = false;
            }
            catch (Exception ex)
            {
                Plugin.Log("blueprint publish: adding the button failed: " + ex);
                _button = null;
            }
        }
    }

    [HarmonyPatch(typeof(MyGuiBlueprintScreen_Reworked), "UpdateDetailKeyEnable")]
    private static class UpdateDetailKeyEnablePatch
    {
        private static bool Prepare() => Resolve();

        private static void Postfix(MyGuiBlueprintScreen_Reworked __instance) => Refresh(__instance);
    }

    /// <summary>Visibility and enabled state from the feature grant, the list shown, the selection
    /// and whether a publish is still waiting.</summary>
    internal static void Refresh(MyGuiBlueprintScreen_Reworked screen)
    {
        try
        {
            if (_button == null || screen != _screen) return;
            bool shown = BlueprintPublishComponent.Available && IsBlueprintList(screen);
            _button.Visible = shown;
            if (!shown) return;
            MyBlueprintItemInfo selected = Selected(screen);
            BlueprintPublishComponent component = BlueprintPublishComponent.Instance;
            bool busy = (component != null && component.Busy) || BlueprintPublishFlow.Loading;
            _button.Enabled = !busy && BlueprintPublishFlow.CanPublish(selected);
            _button.SetToolTip(busy ? "A blueprint is still being published"
                                      + (component != null && component.Busy ? " (" + component.Progress + ")" : "") + "."
                                    : Tip);
        }
        catch (Exception ex)
        {
            Plugin.Log("blueprint publish: refreshing the button failed: " + ex);
        }
    }

    /// <summary>Re-reads the open screen's button, for when a publish ends without a selection change.</summary>
    internal static void RefreshOpen()
    {
        if (_screen != null) Refresh(_screen);
    }

    private static void OnClick(MyGuiControlButton button)
    {
        try
        {
            MyGuiBlueprintScreen_Reworked screen = _screen;
            if (screen == null) return;
            BlueprintPublishFlow.Start(screen, Selected(screen));
            Refresh(screen);
        }
        catch (Exception ex)
        {
            Plugin.Log("blueprint publish: the button failed: " + ex);
        }
    }
}
