using System;
using System.Collections.Generic;
using FactionsUI.Fleet;
using Sandbox.Graphics.GUI;
using VRage.Utils;
using VRageMath;

namespace FactionsUI;

/// <summary>
/// A key and its value on one line of a window (UI-21): the key muted, the value beside it, cut with
/// "..." where it would run into the next column and whole in its tooltip.
/// </summary>
internal sealed class FieldLabel
{
    private readonly MyGuiControlLabel _key;
    private readonly MyGuiControlLabel _value;
    private readonly float _width;
    private string _text;
    private string _tip;
    private Tone _tone;

    /// <summary>Adds the two labels to <paramref name="controls"/> and, so they show and hide together
    /// with a tab, to <paramref name="group"/>.</summary>
    internal FieldLabel(MyGuiControls controls, List<MyGuiControlBase> group, Vector2 position, float keyWidth,
                        float valueWidth, string key)
    {
        _width = valueWidth;
        _key = new MyGuiControlLabel(position, null, key, Palette.Muted.ToVector4(), FactionsWindow.BodyScale, "White",
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP);
        _value = new MyGuiControlLabel(position + new Vector2(keyWidth, 0f), null, "", null, FactionsWindow.BodyScale,
            FactionsWindow.LabelFont, MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP);
        controls.Add(_key);
        controls.Add(_value);
        group.Add(_key);
        group.Add(_value);
    }

    /// <summary>The key; empty hides the field's name while what it names is not offered.</summary>
    internal string Key
    {
        set { if (!string.Equals(_key.Text, value)) _key.Text = value; }
    }

    /// <summary>Writes the value. Touches the controls only when something changed.</summary>
    internal void Write(FieldText field)
    {
        string text = field.Value ?? "";
        if (string.Equals(text, _text) && string.Equals(field.Tip, _tip) && field.Tone == _tone) return;
        _text = text;
        _tip = field.Tip;
        _tone = field.Tone;

        Color? colour = Colour(field.Tone);
        _value.Font = colour.HasValue ? "White" : FactionsWindow.LabelFont;
        _value.ColorMask = colour.HasValue ? colour.Value.ToVector4() : Vector4.One;
        string shown = StatusWriter.Fit(_value, text, _width, "");
        _value.Text = shown;

        bool cut = !string.Equals(shown, text);
        string tip = !cut ? field.Tip : string.IsNullOrEmpty(field.Tip) ? text : text + "\n" + field.Tip;
        if (string.IsNullOrEmpty(tip)) _value.SetToolTip((MyToolTips)null);
        else _value.SetToolTip(StatusText.Wrap(tip, StatusText.TooltipColumns));
    }

    internal void Clear()
    {
        Write(new FieldText(""));
    }

    /// <summary>The window colour a tone stands for, or null for the plain label font.</summary>
    internal static Color? Colour(Tone tone)
    {
        switch (tone)
        {
            case Tone.Good: return Palette.Good;
            case Tone.Attention: return Palette.Attention;
            case Tone.Muted: return Palette.Muted;
            default: return null;
        }
    }
}
