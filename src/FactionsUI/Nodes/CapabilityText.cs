using System;

namespace FactionsUI.Nodes;

/// <summary>
/// One sentence per station capability saying what installing it does, for the Develop window and
/// its install confirm (FAC-573, STN-2). The client receives only the capability's name; these are
/// written from the server's recipe sets and prerequisites (<c>CapabilityRecipesConfig</c> defaults,
/// <c>CapabilityPrerequisites</c>), so a change there wants a matching change here.
///
/// <para>SE-free so the unit tests can link it.</para>
/// </summary>
internal static class CapabilityText
{
    /// <summary>What <paramref name="cap"/> does, or null for a name this client does not know
    /// (a newer server): the window then shows nothing rather than a guess.</summary>
    internal static string Describe(string cap)
    {
        // One source for the words: the Develop table's tooltip, this window and the confirm all
        // read UiText (FAC-572).
        string purpose = Factions.Wire.UiText.CapabilityPurpose(cap);
        return purpose.Length == 0 ? null : purpose;
    }
}
