using System;
using System.Reflection;
using System.Threading.Tasks;
using Factions.Core;
using HarmonyLib;
using NLog;
using Sandbox.Game.World;

namespace Factions
{
    /// <summary>
    /// Makes VoteRewards' <c>!topreward</c> find the player in the voter list it asks for (FAC-560).
    ///
    /// <para>VoteRewards v1.9.15 (CRONOSS, third party, production only) fetches the previous month's
    /// voters from space-engineers.com with <c>rank=steamid</c> in
    /// <c>VoteApiHelper.GetTopVotersBySteamIdAsync</c>, then matches <c>Voter.Nickname</c> against the
    /// player's display name. The list carries the Steam ID, not that name, so the match misses and every
    /// player is told they have 0 votes. Its only caller is <c>TopRewardCommand</c>.</para>
    ///
    /// <para>The postfix wraps the returned task and passes the body through
    /// <see cref="VoterListNames.Rewrite"/>, which swaps each resolvable Steam ID for that identity's
    /// display name, so the plugin's own comparison matches. Faults and cancellations are passed on
    /// unchanged. The continuation runs on whatever thread completed the HTTP request; the two identity
    /// lookups read SE's concurrent dictionaries.</para>
    ///
    /// <para>Bound by name at Init: Torch loads every plugin assembly before any plugin's Init. Without
    /// VoteRewards (the test server) nothing is patched and nothing is logged.</para>
    /// </summary>
    internal static class VoteRewardsTopVoterPatch
    {
        private static readonly Logger Log = LogManager.GetCurrentClassLogger();

        private const string HelperTypeName = "VoteRewards.Utils.VoteApiHelper";
        private const string MethodName = "GetTopVotersBySteamIdAsync";

        internal static bool Bound { get; private set; }

        private static int _rewriteFailures;

        internal static void TryPatch(Harmony harmony)
        {
            if (harmony == null) return;
            try
            {
                Type helper = AccessTools.TypeByName(HelperTypeName);
                if (helper == null) return; // VoteRewards is not installed
                MethodInfo target = AccessTools.Method(helper, MethodName,
                    new[] { typeof(string), typeof(int), typeof(string) });
                if (target == null || target.ReturnType != typeof(Task<string>))
                {
                    Log.Error("VoteRewards: " + HelperTypeName + "." + MethodName
                              + "(string, int, string) did not resolve; !topreward still matches voters by name.");
                    return;
                }
                harmony.Patch(target, postfix: new HarmonyMethod(
                    typeof(VoteRewardsTopVoterPatch).GetMethod("Postfix", BindingFlags.NonPublic | BindingFlags.Static)));
                Bound = true;
                Log.Info("VoteRewards: !topreward voter lookup patched to resolve Steam IDs to display names.");
            }
            catch (Exception ex)
            {
                Bound = false;
                Log.Error(ex, "VoteRewards: !topreward voter lookup not patched.");
            }
        }

        private static void Postfix(ref Task<string> __result)
        {
            Task<string> inner = __result;
            if (inner == null) return;
            var outer = new TaskCompletionSource<string>();
            inner.ContinueWith(t =>
            {
                if (t.IsFaulted) outer.TrySetException(t.Exception.InnerExceptions);
                else if (t.IsCanceled) outer.TrySetCanceled();
                else outer.TrySetResult(Rewrite(t.Result));
            }, TaskContinuationOptions.ExecuteSynchronously);
            __result = outer.Task;
        }

        private static string Rewrite(string body)
        {
            try
            {
                int rewritten;
                return VoterListNames.Rewrite(body, NameOf, out rewritten);
            }
            catch (Exception ex)
            {
                if (System.Threading.Interlocked.Increment(ref _rewriteFailures) == 1)
                    Log.Warn(ex, "VoteRewards: voter list not rewritten; !topreward used the list as sent.");
                return body;
            }
        }

        private static string NameOf(ulong steamId)
        {
            MySession session = MySession.Static;
            if (session == null || session.Players == null) return null;
            long identityId = session.Players.TryGetIdentityId(steamId, 0);
            if (identityId == 0) return null;
            MyIdentity identity = session.Players.TryGetIdentity(identityId);
            return identity == null ? null : identity.DisplayName;
        }
    }
}
