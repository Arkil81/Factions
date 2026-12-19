using System.Runtime.CompilerServices;
using Sandbox.Graphics;
using Sandbox.Graphics.GUI;

namespace FactionsUI;

/// <summary>
/// Writes a <see cref="StatusLine"/>'s text into a one-line label: the first line of the message,
/// cut to the label's width, and the rest in its tooltip with the window's reply history. FAC-571.
///
/// <para>Called every frame, so it touches the control only when the text, the width or the history
/// changed: <c>SetToolTip</c> allocates a tooltip each time, and the measure is a font walk.</para>
/// </summary>
internal sealed class StatusWriter
{
    private MyGuiControlLabel _label;
    private string _message;
    private float _width;
    private int _historyVersion = -1;

    /// <summary>Writes <paramref name="message"/> into <paramref name="label"/>, no wider than
    /// <paramref name="maxWidth"/> (screen-normalised, as control sizes are). <paramref name="history"/>
    /// may be null.</summary>
    internal void Write(MyGuiControlLabel label, string message, float maxWidth, ReplyLog history)
    {
        if (label == null) return;
        message = message ?? "";
        int version = history == null ? -1 : history.Version;
        if (ReferenceEquals(label, _label) && string.Equals(message, _message) && maxWidth == _width
            && version == _historyVersion)
            return;
        _label = label;
        _message = message;
        _width = maxWidth;
        _historyVersion = version;

        bool more;
        string line = StatusText.FirstLine(message, out more);
        string fitted = Fit(label, line, maxWidth, StatusText.MoreMarker, more);
        bool cut = more || !string.Equals(fitted, line);
        label.Text = cut ? fitted + StatusText.MoreMarker : fitted;

        string tip = StatusText.Tooltip(message, cut, history == null ? null : history.Describe());
        if (tip == null) label.SetToolTip((MyToolTips)null);
        else label.SetToolTip(tip);
    }

    /// <summary>Forgets what was written, so the next <see cref="Write"/> rewrites the label even if
    /// the message is unchanged. For a window that wrote the label by another path.</summary>
    internal void Invalidate()
    {
        _label = null;
    }

    /// <summary>The longest clip of <paramref name="line"/> that still fits the width with
    /// <paramref name="marker"/> after it, which the caller adds when the line was cut or
    /// <paramref name="more"/> is true. Binary search on length; whole line when it fits.</summary>
    internal static string Fit(MyGuiControlLabel label, string line, float maxWidth, string marker, bool more = false)
    {
        if (maxWidth <= 0f || string.IsNullOrEmpty(line)) return line;
        if (Width(label, more ? line + marker : line) <= maxWidth) return line;
        int lo = 4, hi = line.Length - 1;
        string best = StatusText.Clip(line, lo);
        while (lo <= hi)
        {
            int mid = (lo + hi) / 2;
            string candidate = StatusText.Clip(line, mid);
            if (Width(label, candidate + marker) <= maxWidth) { best = candidate; lo = mid + 1; }
            else hi = mid - 1;
        }
        return best;
    }

    private static float Width(MyGuiControlLabel label, string text)
    {
        return MyGuiManager.MeasureString(label.Font, text, label.TextScaleWithLanguage).X;
    }
}

/// <summary>
/// A button's tooltip that says why it is disabled. FAC-571 (audit PRD-20): an entry button greyed
/// out by a missing feature or by ownership kept its normal tooltip, so the player could not tell a
/// refusal from a dead control.
/// </summary>
internal static class DisabledReason
{
    private sealed class State
    {
        /// <summary>The tooltip the button was built with, for the overload that takes none.</summary>
        internal MyToolTips Original;
        /// <summary>What was last applied; null for the original.</summary>
        internal string Applied;
    }

    private static readonly ConditionalWeakTable<MyGuiControlButton, State> States =
        new ConditionalWeakTable<MyGuiControlButton, State>();

    /// <summary>Enables or disables <paramref name="button"/> and sets its tooltip to
    /// <paramref name="tooltip"/> when enabled, or to <paramref name="whyNot"/> when not. The tooltip
    /// is only rebuilt when it changes.</summary>
    internal static void Apply(MyGuiControlButton button, bool enabled, string tooltip, string whyNot)
    {
        if (button == null) return;
        button.Enabled = enabled;
        button.ShowTooltipWhenDisabled = true;
        string tip = (enabled || string.IsNullOrEmpty(whyNot) ? tooltip : whyNot) ?? "";
        State state = States.GetOrCreateValue(button);
        if (string.Equals(state.Applied, tip)) return;
        state.Applied = tip;
        if (tip.Length == 0) button.SetToolTip((MyToolTips)null);
        else button.SetToolTip(tip);
    }

    /// <summary>As the other overload, keeping the tooltip the button was built with while it is
    /// enabled.</summary>
    internal static void Apply(MyGuiControlButton button, bool enabled, string whyNot)
    {
        if (button == null) return;
        button.Enabled = enabled;
        button.ShowTooltipWhenDisabled = true;
        bool showWhy = !enabled && !string.IsNullOrEmpty(whyNot);
        State state;
        if (!States.TryGetValue(button, out state))
        {
            state = new State { Original = button.Tooltips };
            States.Add(button, state);
        }
        string tip = showWhy ? whyNot : null;
        if (string.Equals(state.Applied, tip)) return;
        state.Applied = tip;
        if (tip == null) button.SetToolTip(state.Original);
        else button.SetToolTip(tip);
    }
}
