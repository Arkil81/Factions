using Sandbox.Graphics;
using VRage.Utils;
using VRageMath;

namespace FactionsUI;

/// <summary>
/// Text drawn in full-client-area coordinates, aligned correctly.
///
/// <para><c>MyGuiManager.DrawString</c> measures the text in safe-GUI units (the 4:3 rectangle, 1440
/// px wide on a 1080p screen). With <c>useFullClientArea</c> it then places the text in safe-fullscreen
/// units (1920 px), so its alignment offset comes out short by the ratio of the two widths. Right
/// aligned text lands left of its anchor by a third of its width, and centred text by a sixth. Here
/// the size is converted to full-client units first, the top-left corner is worked out from the
/// requested alignment, and SE draws from that corner with no offset of its own.</para>
/// </summary>
internal static class HudText
{
    private const string Font = "Blue";

    /// <summary>The size of <paramref name="text"/> in full-client normalized units.</summary>
    public static Vector2 Size(string text, float scale)
    {
        Vector2 size = MyGuiManager.MeasureString(Font, text, scale);
        Rectangle gui = MyGuiManager.GetSafeGuiRectangle();
        Rectangle full = MyGuiManager.GetSafeFullscreenRectangle();
        if (full.Width > 0) size.X *= gui.Width / (float)full.Width;
        if (full.Height > 0) size.Y *= gui.Height / (float)full.Height;
        return size;
    }

    /// <summary>One line's height in full-client normalized units.</summary>
    public static float LineHeight(float scale)
    {
        return Size("Xg", scale).Y;
    }

    public static void Draw(string text, Vector2 at, float scale, Color colour, MyGuiDrawAlignEnum align)
    {
        if (string.IsNullOrEmpty(text)) return;
        Vector2 size = Size(text, scale);
        Vector2 topLeft = at;
        switch (align)
        {
            case MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_TOP:
            case MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER:
            case MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_BOTTOM:
                topLeft.X -= size.X * 0.5f;
                break;
            case MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_TOP:
            case MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_CENTER:
            case MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_BOTTOM:
                topLeft.X -= size.X;
                break;
        }
        switch (align)
        {
            case MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_CENTER:
            case MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_CENTER:
            case MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_CENTER:
                topLeft.Y -= size.Y * 0.5f;
                break;
            case MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_BOTTOM:
            case MyGuiDrawAlignEnum.HORISONTAL_CENTER_AND_VERTICAL_BOTTOM:
            case MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_BOTTOM:
                topLeft.Y -= size.Y;
                break;
        }
        MyGuiManager.DrawString(Font, text, topLeft, scale, colour,
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP,
            useFullClientArea: true, maxTextWidth: float.PositiveInfinity, ignoreBounds: true);
    }
}
