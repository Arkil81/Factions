namespace FactionsUI.Respawn;

/// <summary>
/// The respawn screen's per-row tooltip, by the row's block code (the same codes as
/// <c>NodeSpawnWire.NodeSpawnBlockText</c>). Every row used to carry one sentence whatever its state,
/// so a grey row never said why, the cooldown shared across stations was never stated, and nothing
/// said why a node was missing (FAC-569, audit HUD-20). SE-free so the tests read every line.
///
/// <para>The five minutes are <c>NodeSpawn.CooldownSeconds</c> in Factions.Core, a constant rather
/// than a tuning value; the client cannot reference Core, so the figure is restated here.</para>
/// </summary>
internal static class RespawnRowText
{
    private const string Shared =
        "One station respawn every 5 minutes, shared by all your stations.";

    private const string WhoIsListed =
        "Only your faction's nodes with a founded station are listed.";

    public static string Tooltip(byte block)
    {
        switch (block)
        {
            case 0:
                return "Arrive in a suit beside your faction's station.\n" + Shared + "\n" + WhoIsListed;
            case 1:
                return "This node has no founded station yet.\nFound one from its station window to respawn here.";
            case 2:
                return "This station is no longer your faction's.";
            case 3:
                return "This station's safe zone is down.\nThe row unlocks when the safe zone is back.";
            case 4:
                return "You respawned at a station less than 5 minutes ago.\n" + Shared
                       + "\nThe row unlocks by itself when the count reaches zero.";
            default:
                return "The server cannot place a respawn here right now.";
        }
    }
}
