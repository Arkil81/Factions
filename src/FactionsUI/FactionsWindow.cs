using Sandbox;
using Sandbox.Graphics.GUI;
using VRage.Utils;
using VRageMath;

namespace FactionsUI;

/// <summary>
/// The base of every FactionsUI window: the chrome and the layout grid the UI contract fixes
/// (docs/client-plugin.md, UI-18 to UI-21), so a new window gets them by deriving and cannot drift
/// from the others by copying a constructor.
///
/// <para><b>Chrome.</b> Centred, SE's own screen background at the player's UI opacity, closed by
/// Esc or the close button, background faded. <b>It never hides the screens behind it:</b> the
/// window a dialog was opened from keeps drawing, which lets the player see what they are adding
/// to, and is also what keeps that window's server subscription asserted, since most windows
/// renew theirs from <c>Draw</c>.</para>
///
/// <para>A window that must differ sets the flag after this constructor has run and says why. The
/// map, the store's Ships window, the settings page and the key-capture box do not derive from this:
/// the map draws its own full-screen surface, the Ships window shows a hull rendered behind it, and the
/// other two are the plugin's settings.
/// <c>UiContractScanTests</c> fails for any other window that derives from
/// <see cref="MyGuiScreenBase"/> directly.</para>
/// </summary>
internal abstract class FactionsWindow : MyGuiScreenBase
{
    /// <summary>A full window, as a fraction of the screen. A dialog, which takes one decision over
    /// a parent window, is smaller and sized to its content.</summary>
    internal static readonly Vector2 FullSize = new Vector2(0.9f, 0.8f);

    /// <summary>From the window's left edge to its content.</summary>
    internal const float LeftMargin = 0.02f;

    /// <summary>From the window's top edge to its first row, below the caption.</summary>
    internal const float ContentTop = 0.09f;

    /// <summary>From the window's bottom edge up to its status line.</summary>
    internal const float StatusFromBottom = 0.05f;

    internal const float HeadingScale = 0.9f;
    internal const float LabelScale = 0.75f;
    internal const float BodyScale = 0.7f;

    /// <summary>SE's label font. A coloured label uses "White" with the colour.</summary>
    internal const string LabelFont = "Blue";

    private readonly Vector2 _windowSize;

    protected FactionsWindow(Vector2 size)
        : base(new Vector2(0.5f, 0.5f), MyGuiConstants.SCREEN_BACKGROUND_COLOR, size, false, null,
               MySandboxGame.Config.UIBkOpacity, MySandboxGame.Config.UIOpacity)
    {
        _windowSize = size;
        m_closeOnEsc = true;
        CanBeHidden = true;
        CanHideOthers = false;
        CloseButtonEnabled = true;
        EnabledBackgroundFade = true;
    }

    /// <summary>The window's one status line, bottom left, where every reply and refusal is shown
    /// (UI-7). The caller adds it to <c>Controls</c> and writes it through <see cref="StatusWriter"/>.</summary>
    protected MyGuiControlLabel NewStatusLabel(float left)
    {
        return new MyGuiControlLabel(
            new Vector2(left, _windowSize.Y * 0.5f - StatusFromBottom), null, "", null, BodyScale, LabelFont,
            MyGuiDrawAlignEnum.HORISONTAL_LEFT_AND_VERTICAL_TOP);
    }
}
