using System;
using Factions.Wire;
using Sandbox.Graphics.GUI;

namespace FactionsUI;

/// <summary>
/// Who this player is to the server, as it last said (FAC-575 part 1): the
/// <see cref="WireViewerStanding"/> pushed on link and on every change. Windows ask it before a
/// leader-only button is enabled and before a command is sent, so a member or a factionless player
/// is told why at the button instead of by a refusal after the click.
///
/// <para>Until the first message arrives nothing is blocked: a window must not grey everything out
/// for the second after linking, and the server still refuses whatever it would have refused.</para>
/// </summary>
internal static class Viewer
{
    private static WireViewerStanding _standing;

    /// <summary>Whether the server has said who this player is since the link came up.</summary>
    internal static bool Known { get; private set; }

    internal static WireViewerRole Role => _standing.Role;

    /// <summary>The player's SE faction tag as the server reads it, or empty.</summary>
    internal static string FactionTag => _standing.FactionTag ?? "";

    /// <summary>Bumped on every change, for windows that rebuild on a revision.</summary>
    internal static int Revision { get; private set; }

    /// <summary>Why a surface that needs a registered player faction cannot work, or null.</summary>
    internal static string FactionBlocked => Known ? ViewerText.FactionBlocked(_standing.Role, _standing.FactionTag) : null;

    /// <summary>What a faction window says when the server sent it no faction: the reason by role
    /// once the standing is known (FAC-575, audit KM-10), the old generic sentence until then.</summary>
    internal static string NoFactionText => FactionBlocked ?? "You are not in a player faction that Factions knows yet.";

    /// <summary>Why this player may not spend or command for their faction, or null when they may.</summary>
    internal static string CommandBlocked => Known ? ViewerText.CommandBlocked(_standing.Role, _standing.FactionTag) : null;

    /// <summary>Why this player may not create a node with Expand, or null.</summary>
    internal static string ExpandBlocked => Known ? ViewerText.ExpandBlocked(_standing.Role, _standing.FactionTag, _standing.Leads) : null;

    /// <summary>True unless the server has said this player may not command their faction.</summary>
    internal static bool MayCommand => CommandBlocked == null;

    /// <summary>Why this player may not buy a node from an NPC faction, or null when they may.</summary>
    internal static string BuyNodeBlocked => Known ? ViewerText.BuyNodeBlocked(_standing.Role, _standing.FactionTag, _standing.Leads) : null;

    /// <summary>Greys a button that spends or commands for the faction when the server has said this
    /// player may not, with the reason on its tooltip (FAC-575, audits STN-5, PRD-8, STO-17). Call
    /// after the window has set the button's own enable state; it only ever narrows it, and puts the
    /// built tooltip back once the player may command again.</summary>
    internal static void GateCommand(MyGuiControlButton button)
    {
        if (button == null) return;
        string why = CommandBlocked;
        DisabledReason.Apply(button, button.Enabled && why == null, why);
    }

    /// <summary>Enables a button that spends or commands for the faction, or says on it why not: that this
    /// player may not, else <paramref name="whyNot"/>. For a button with a reason of its own, which
    /// <see cref="GateCommand"/> would put the built tooltip back over.</summary>
    internal static void Gate(MyGuiControlButton button, bool enabled, string whyNot = null)
    {
        string blocked = CommandBlocked;
        DisabledReason.Apply(button, enabled && blocked == null, blocked ?? whyNot);
    }

    internal static void Register()
    {
        UplinkComponent.RegisterHandler(WireMessageKind.ViewerStanding, OnStanding);
    }

    internal static void Clear()
    {
        if (!Known) return;
        Known = false;
        _standing = default;
        Revision++;
    }

    private static void OnStanding(byte[] data)
    {
        if (!FactionsWire.TryReadViewerStanding(data, out WireViewerStanding standing))
        {
            Plugin.Log("VIEWER_STANDING unreadable");
            return;
        }
        if (Known && _standing.Equals(standing)) return;
        _standing = standing;
        Known = true;
        Revision++;
        Plugin.Log("VIEWER_STANDING role=" + standing.Role + " faction=" + (string.IsNullOrEmpty(standing.FactionTag) ? "-" : standing.FactionTag));
    }
}
