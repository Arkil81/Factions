using System.Collections.Generic;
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
/// <para><b>Chrome.</b> Centred, SE's own screen background drawn opaque, closed by Esc or the
/// close button, background faded. <b>It never hides the screens behind it:</b> the window a
/// dialog was opened from keeps drawing, which is what keeps that window's server subscription
/// asserted, since most windows renew theirs from <c>Draw</c>. The opaque background covers it:
/// at the player's UI background opacity (SE's default 0.8) the parent's text reads through this
/// window's own tables. The player's UI opacity still applies to the controls.</para>
///
/// <para><b>Size and layout.</b> A full window is the terminal's size (<see cref="FullSize"/>), so a
/// window opened from the terminal covers it and two full windows opened over each other match. Its
/// horizontal layout derives from the window's width (<see cref="ContentLeft"/>,
/// <see cref="ContentWidth"/>, <see cref="ContentRight"/>): a side panel keeps its own width and the
/// main table takes the rest. A table's columns are sized from their text by <see cref="ColumnFit"/>,
/// registered through <see cref="FitColumns"/> and refitted from <see cref="Draw"/> whenever the
/// table's rows were rebuilt.</para>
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
    /// <summary>A full window, as a fraction of the screen: the terminal's own size
    /// (<c>MyGuiScreenTerminal</c>'s constructor). A dialog, which takes one decision over a parent
    /// window, is smaller and sized to its content.</summary>
    internal static readonly Vector2 FullSize = new Vector2(1.0157f, 0.9172f);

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

    /// <summary>The background transition every window is built with: fully opaque, whatever the
    /// player's <c>UIBkOpacity</c>. SE's screen background texture has no transparency of its own,
    /// so this alone decides whether the window behind shows through.</summary>
    internal const float OpaqueBackground = 1f;

    private readonly Vector2 _windowSize;
    private readonly List<ColumnFit> _fits = new List<ColumnFit>();

    protected FactionsWindow(Vector2 size)
        : base(new Vector2(0.5f, 0.5f), MyGuiConstants.SCREEN_BACKGROUND_COLOR, size, false, null,
               OpaqueBackground, MySandboxGame.Config.UIOpacity)
    {
        _windowSize = size;
        m_closeOnEsc = true;
        CanBeHidden = true;
        CanHideOthers = false;
        CloseButtonEnabled = true;
        EnabledBackgroundFade = true;
    }

    /// <summary>The x of the content's left edge, relative to the window's centre.</summary>
    protected float ContentLeft => -_windowSize.X * 0.5f + LeftMargin;

    /// <summary>The x of the content's right edge, relative to the window's centre: the left margin
    /// mirrored.</summary>
    protected float ContentRight => _windowSize.X * 0.5f - LeftMargin;

    /// <summary>From the content's left edge to its right edge.</summary>
    protected float ContentWidth => _windowSize.X - 2f * LeftMargin;

    /// <summary>Sizes <paramref name="table"/>'s columns from their text now, and again from
    /// <see cref="Draw"/> each time its rows are rebuilt (UI-23). Returns the fit, so the caller can
    /// pin a marker column. Registering the same table twice returns the first fit.</summary>
    protected ColumnFit FitColumns(MyGuiControlTable table)
    {
        for (int i = 0; i < _fits.Count; i++)
            if (ReferenceEquals(_fits[i].Table, table)) return _fits[i];
        var fit = new ColumnFit(table);
        _fits.Add(fit);
        fit.Refresh();
        return fit;
    }

    public override void RecreateControls(bool constructor)
    {
        _fits.Clear();
        base.RecreateControls(constructor);
    }

    public override bool Draw()
    {
        for (int i = 0; i < _fits.Count; i++) _fits[i].Refresh();
        return base.Draw();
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
