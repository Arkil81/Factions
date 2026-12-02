namespace FactionsUI.Settings.Tools;

/// <summary>
/// When a binding's modifiers count as matched, without SE's input types.
///
/// <para>An exact match always counts. A bare binding (no modifier of its own) also fires with Alt or
/// Shift held, in a second pass that runs only when no binding matched exactly: Alt is the scanner's
/// detail gesture, so a bare M used to do nothing while the player held it (FAC-569, audit HUD-26).
/// Ctrl is never tolerated, because Ctrl chords are where vanilla and other plugins put their own
/// actions.</para>
/// </summary>
internal static class KeyChord
{
    public static bool ModifiersMatch(bool needCtrl, bool needAlt, bool needShift,
                                      bool ctrl, bool alt, bool shift, bool lenient)
    {
        if (ctrl == needCtrl && alt == needAlt && shift == needShift) return true;
        if (!lenient || needCtrl || needAlt || needShift) return false;
        return !ctrl;
    }
}
