using Sandbox.Graphics.GUI;
using System;
using System.Collections.Generic;
using System.Text;
using VRage.Utils;
using VRageMath;

namespace FactionsUI.Settings.Elements;

/// <summary>
/// A line of visible text in the settings dialog, read from a string property when the dialog opens.
/// Every other element explains itself only in a hover tooltip (FAC-569, audit HUD-21); this is how
/// the dialog says something without one: the link status, and that the tooltips exist.
///
/// <para>Wrapped, and as many lines high as it declares: the layout does not grow a row to fit its
/// text, and at this width a line holds about 50 characters, so a longer note than that is cut.</para>
/// </summary>
internal class NoteAttribute : Attribute, IElement
{
    private const float LineHeight = 0.022f;
    private const float Width = 0.46f;

    private readonly int _lines;

    public NoteAttribute(int lines = 2)
    {
        _lines = Math.Max(1, lines);
    }

    public List<Control> GetControls(string name, Func<object> propertyGetter, Action<object> propertySetter)
    {
        string text = propertyGetter() as string ?? "";
        var note = new MyGuiControlMultilineText(
            null, new Vector2(Width, LineHeight * _lines + 0.003f), null, "Blue", 0.7f,
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP)
        {
            OriginAlign = MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER,
            Text = new StringBuilder(text),
        };
        return new List<Control>
        {
            new Control(note, fixedWidth: Width),
        };
    }

    public List<Type> SupportedTypes { get; } = new List<Type>
    {
        typeof(string)
    };
}
