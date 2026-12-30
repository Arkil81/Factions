using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Factions.Core;
using Factions.Wire;
using Sandbox.Game.World;
using Sandbox.ModAPI;

namespace Factions
{
    /// <summary>
    /// Server side of the blueprint window's Publish to Factions button (FAC-438): takes the upload,
    /// checks it off the game thread, and registers it as a ship or station design through the same
    /// halves a scan ends in.
    ///
    /// <para><b>Order.</b> <c>BlueprintPublishBegin</c> is answered at once when the name, scope or
    /// site would be refused anyway, so nobody uploads a megabyte to be told the name is taken. The
    /// chunks collect in a <see cref="BlueprintUploadInbox"/>. The whole blueprint then goes to a
    /// worker: <see cref="BlueprintCheck"/>, and the workshop author's lookup, which may block on
    /// Steam. Registration and the reply come back to the game thread, where the name rules are
    /// applied once more, because another publish may have taken the name meanwhile.</para>
    ///
    /// <para><b>Authorisation</b> is the chat capture's: the sender's SE faction must be a player
    /// faction registered with Factions. The feature bit is checked on every message, so a server
    /// that withholds it answers nothing.</para>
    /// </summary>
    internal sealed class PlayerBlueprintPublishManager
    {
        private readonly FactionRuntime _runtime;
        private readonly UplinkManager _uplink;
        private readonly BlueprintUploadInbox _inbox = new BlueprintUploadInbox();
        private bool _closed;

        public PlayerBlueprintPublishManager(FactionRuntime runtime, UplinkManager uplink)
        {
            _runtime = runtime;
            _uplink = uplink;
            if (_uplink == null) return;
            _uplink.RegisterHandler(WireMessageKind.BlueprintPublishBegin, OnBegin);
            _uplink.RegisterHandler(WireMessageKind.BlueprintPublishChunk, OnChunk);
        }

        public void Close()
        {
            _closed = true;
        }

        private bool Granted(ulong steamId)
        {
            return _uplink != null && (_uplink.GrantedFeatures(steamId) & WireFeatures.BlueprintPublish) != 0;
        }

        private void OnBegin(ulong steamId, byte[] data)
        {
            WireBlueprintPublish b;
            if (!FactionsWire.TryReadBlueprintPublishBegin(data, out b))
            {
                FactionsPlugin.Log.Warn("Blueprint publish from " + steamId + " was unreadable.");
                return;
            }
            if (!Granted(steamId) || _runtime == null) return;
            ExpireStalled();

            FactionState owner;
            string refusal = ResolveOwner(steamId, out owner)
                             ?? _runtime.PrecheckBlueprintPublish(owner, b)
                             ?? _inbox.Begin(steamId, b, DateTime.UtcNow);
            if (refusal != null) Reply(steamId, b.RequestId, false, refusal, null);
        }

        private void OnChunk(ulong steamId, byte[] data)
        {
            WireBlueprintChunk chunk;
            if (!FactionsWire.TryReadBlueprintPublishChunk(data, out chunk)) return;
            if (!Granted(steamId) || _runtime == null) return;

            WireBlueprintPublish b;
            byte[] compressed;
            string refusal;
            bool complete = _inbox.Add(steamId, chunk, DateTime.UtcNow, out b, out compressed, out refusal);
            if (refusal != null)
            {
                Reply(steamId, b.RequestId, false, refusal, null);
                return;
            }
            if (!complete) return;

            _inbox.MarkChecking(steamId);
            int maxShip = _runtime.CaptureMaxBlocks(false);
            int maxStation = _runtime.CaptureMaxBlocks(true);
            bool keepScripts = BlueprintCheck.MayKeepScripts(steamId);
            ulong claimedAuthor = b.AuthorSteamId;
            Task.Run(() =>
            {
                BlueprintCheckResult result;
                DesignSource source = null;
                try
                {
                    result = BlueprintCheck.Run(compressed, maxShip, maxStation, keepScripts);
                    if (result.Refusal == null && b.WorkshopId != 0)
                        source = LookUpSource(b.WorkshopId, claimedAuthor, steamId);
                }
                catch (Exception ex)
                {
                    FactionsPlugin.Log.Warn(ex, "Blueprint check failed for " + steamId + ".");
                    result = new BlueprintCheckResult { Refusal = "The server could not read the blueprint." };
                }
                MyAPIGateway.Utilities.InvokeOnGameThread(() => Complete(steamId, b, result, source));
            });
        }

        /// <summary>The workshop item's own author, from Steam; the client's word only when Steam does
        /// not answer. Null when the publisher is the author: the design needs no other credit.
        /// Worker thread.</summary>
        private static DesignSource LookUpSource(ulong workshopId, ulong claimedAuthor, ulong publisher)
        {
            ulong owner;
            string title;
            bool verified = WorkshopAuthorLookup.TryLookup(workshopId, out owner, out title);
            if (!verified) owner = claimedAuthor;
            return new DesignSource
            {
                WorkshopId = workshopId,
                WorkshopTitle = title,
                AuthorSteamId = owner == publisher ? 0UL : owner,
                AuthorVerified = verified,
            };
        }

        private void Complete(ulong steamId, WireBlueprintPublish b, BlueprintCheckResult result, DesignSource source)
        {
            _inbox.Finish(steamId);
            if (_closed || _runtime == null) return;
            try
            {
                if (result.Refusal != null)
                {
                    Reply(steamId, b.RequestId, false, result.Refusal, null);
                    return;
                }
                FactionState owner;
                string refusal = ResolveOwner(steamId, out owner);
                if (refusal != null)
                {
                    Reply(steamId, b.RequestId, false, refusal, null);
                    return;
                }
                if (source != null && source.AuthorSteamId != 0) source.AuthorName = NameOf(source.AuthorSteamId);
                string prefabId;
                string reply = _runtime.RegisterPublishedBlueprint(owner, LinkedViewers.IdentityFor(steamId), b, result,
                    source, out prefabId);
                Reply(steamId, b.RequestId, prefabId != null, reply, prefabId);
            }
            catch (Exception ex)
            {
                FactionsPlugin.Log.Warn(ex, "Blueprint publish failed for " + steamId + ".");
                Reply(steamId, b.RequestId, false, "The server could not register the design.", null);
            }
        }

        private void ExpireStalled()
        {
            foreach (KeyValuePair<ulong, WireBlueprintPublish> gone in _inbox.Expire(DateTime.UtcNow))
                Reply(gone.Key, gone.Value.RequestId, false, "The blueprint stopped arriving. Publish it again.", null);
        }

        private string ResolveOwner(ulong steamId, out FactionState owner)
        {
            owner = null;
            long identityId = LinkedViewers.IdentityFor(steamId);
            if (identityId == 0L || MySession.Static == null || MySession.Static.Factions == null)
                return "Factions does not know who you are yet.";
            var seFaction = MySession.Static.Factions.GetPlayerFaction(identityId);
            if (seFaction == null) return "You are not in a faction.";
            owner = _runtime.FindFaction(seFaction.Tag);
            if (owner == null || !owner.IsPlayerFaction)
            {
                owner = null;
                return "[" + seFaction.Tag + "] is not registered with Factions yet — claim a node first.";
            }
            return null;
        }

        /// <summary>The name this server knows <paramref name="steamId"/> by, when they have played
        /// here; null otherwise. Game thread.</summary>
        private static string NameOf(ulong steamId)
        {
            if (MySession.Static == null || MySession.Static.Players == null) return null;
            long identityId = MySession.Static.Players.TryGetIdentityId(steamId);
            if (identityId == 0L) return null;
            MyIdentity identity = MySession.Static.Players.TryGetIdentity(identityId);
            return identity != null ? identity.DisplayName : null;
        }

        private void Reply(ulong steamId, int requestId, bool ok, string message, string prefabId)
        {
            if (_uplink == null) return;
            _uplink.Send(steamId, FactionsWire.WriteBlueprintPublishResult(new WireBlueprintPublishResult
            {
                RequestId = requestId,
                Ok = ok,
                Message = UiText.GuiReply(message ?? ""),
                PrefabId = prefabId ?? "",
            }));
        }
    }
}
