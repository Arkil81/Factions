using VRage.Input;

namespace FactionsUI.Settings.Tools;

public struct Binding
{
    public MyKeys Key;
    public bool Ctrl;
    public bool Alt;
    public bool Shift;

    public Binding(MyKeys key, bool ctrl = false, bool alt = false, bool shift = false)
    {
        Key = key;
        Ctrl = ctrl;
        Alt = alt;
        Shift = shift;
    }

    public override string ToString()
    {
        if (Key == MyKeys.None)
            return "None";
            
        var ctrl = Ctrl ? "Ctrl+" : "";
        var alt = Alt ? "Alt+" : "";
        var shift = Shift ? "Shift+" : "";
        return $"{ctrl}{alt}{shift}{Key}";
    }

    public bool IsBound => Key != MyKeys.None;

    /// <summary>The binding as the player would press it, or null when unbound, for text that names
    /// the key.</summary>
    public string Display => Key == MyKeys.None ? null : ToString();

    public bool IsPressed(IMyInput input) => Key != MyKeys.None && AreModifiersMatch(input, false) && input.IsKeyPress(Key);
    public bool HasPressed(IMyInput input) => HasPressed(input, false);

    /// <summary><paramref name="lenient"/> lets a bare binding fire with Alt or Shift held; see
    /// <see cref="KeyChord"/>. Callers try every binding exactly first, then leniently.</summary>
    public bool HasPressed(IMyInput input, bool lenient) =>
        Key != MyKeys.None && AreModifiersMatch(input, lenient) && input.IsNewKeyPressed(Key);

    private bool AreModifiersMatch(IMyInput input, bool lenient)
    {
        return KeyChord.ModifiersMatch(Ctrl, Alt, Shift,
            input.IsAnyCtrlKeyPressed(), input.IsAnyAltKeyPressed(), input.IsAnyShiftKeyPressed(), lenient);
    }
}
