using Sandbox.Graphics;
using VRage.Utils;
using VRageMath;

namespace FactionsUI;

/// <summary>
/// The top-right corner where Factions' fixed one-line readouts stack: SIG first, then the scanner's
/// status line. The top margin matches the compass strip and the Expand readout (0.020), and the
/// first line starts below SE's frame counter in the corner. Positions are normalized to the full
/// client area, as every Factions HUD element is drawn with <c>useFullClientArea: true</c>.
/// </summary>
internal static class HudCorner
{
    private const float Right = 0.985f;
    private const float Top = 0.022f;

    public const MyGuiDrawAlignEnum Align = MyGuiDrawAlignEnum.HORISONTAL_RIGHT_AND_VERTICAL_TOP;

    /// <summary>Where line <paramref name="row"/> (0 = SIG) goes, each line one text height of
    /// <paramref name="scale"/> below the previous.</summary>
    public static Vector2 Line(int row, float scale)
    {
        float height = MyGuiManager.MeasureString("Blue", "Xg", scale).Y;
        return new Vector2(Right, Top + row * height);
    }
}
