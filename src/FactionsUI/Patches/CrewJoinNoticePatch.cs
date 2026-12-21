using System;
using HarmonyLib;
using Sandbox.Game.World;
using VRage.Game.ModAPI;

namespace FactionsUI.Patches;

/// <summary>
/// Drops Good.Bot's "joined the faction" and "left the faction" chat line when the member is a bot.
/// SE posts it to the faction's founder and leaders on every member change
/// (<c>MySession.OnFactionsStateChanged</c>), and the crew a player's ship carries joins its owner's
/// faction each time it is spawned, so a player working around their own ship read a stranger cycling
/// through their faction (FAC-715, production 2026-12-21). The server cannot tell a client about a new
/// member without raising that line, so it is muted here, where it is shown.
///
/// <para>A bot is an identity whose player has a non-zero serial, or that no player maps to on this
/// client. A human joining is always online, so always mapped with serial 0, and keeps the line.
/// Only the two member-change lines are touched; the line telling the local player they were
/// accepted or kicked runs on. Fails open: anything thrown leaves SE's handler running.</para>
/// </summary>
internal static class CrewJoinNoticePatch
{
    private static bool _disabled;

    [HarmonyPatch(typeof(MySession), "OnFactionsStateChanged")]
    internal static class OnFactionsStateChanged
    {
        private static bool Prefix(MyFactionStateChange change, long playerId)
        {
            if (_disabled) return true;
            try
            {
                return !IsBotMemberChange(change, playerId);
            }
            catch (Exception ex)
            {
                _disabled = true;
                Plugin.Log("crew join notices left to SE: " + ex);
                return true;
            }
        }
    }

    private static bool IsBotMemberChange(MyFactionStateChange change, long playerId)
    {
        if (change != MyFactionStateChange.FactionMemberAcceptJoin && change != MyFactionStateChange.FactionMemberLeave)
            return false;
        if (playerId == 0 || MySession.Static == null || MySession.Static.Players == null) return false;
        if (playerId == MySession.Static.LocalPlayerId) return false;
        MyPlayer.PlayerId id;
        return !MySession.Static.Players.TryGetPlayerId(playerId, out id) || id.SerialId != 0;
    }
}
