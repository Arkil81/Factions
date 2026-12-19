using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using Factions.Core;
using Factions.Wire;
using Sandbox.Game.World;

namespace Factions
{
    /// <summary>Server side of the Rosters window (FAC-593): the viewing player's own squadron rosters
    /// and named hulls, and the roster verbs that edit them. A linked client subscribes when the window
    /// opens and leaves when it closes, so a player who never opens it costs nothing.
    ///
    /// <para>Sent on the scanner cadence, but only when the snapshot's bytes changed since the last one
    /// that viewer received: hull states move with every dispatch and return, and an unchanged list
    /// is not worth resending. A command forces the next snapshot.</para>
    ///
    /// <para>Only the player's own faction is described, and every edit goes through
    /// <see cref="FactionRuntime.RunRosterVerb"/>, the entry point the chat and bridge verbs use.
    /// Nothing the client sends is trusted.</para></summary>
    internal sealed class PlayerRostersManager
    {
        private readonly FactionRuntime _runtime;
        private readonly UplinkManager _uplink;
        private readonly HashSet<ulong> _streaming = new HashSet<ulong>();
        private readonly Dictionary<ulong, string> _lastSent = new Dictionary<ulong, string>();
        /// <summary>Mine roster fit verdicts by roster, home and composition, each kept for
        /// <see cref="FitCacheSeconds"/>: a route check per design and deposit is too much to redo on
        /// every scanner beat while a window is open, and the catchment changes slowly.</summary>
        private readonly Dictionary<string, KeyValuePair<DateTime, List<RosterSlotFit>>> _fitCache =
            new Dictionary<string, KeyValuePair<DateTime, List<RosterSlotFit>>>(StringComparer.Ordinal);
        private const double FitCacheSeconds = 120;

        public PlayerRostersManager(FactionRuntime runtime, UplinkManager uplink)
        {
            _runtime = runtime;
            _uplink = uplink;
            if (_uplink == null) return;
            _uplink.RegisterHandler(WireMessageKind.RostersRequest, OnRostersRequest);
            _uplink.RegisterHandler(WireMessageKind.RosterCommandRequest, OnCommandRequest);
            _uplink.RegisterHandler(WireMessageKind.RosterFitRequest, OnFitRequest);
        }

        public int SubscriberCount { get { return _streaming.Count; } }

        private void OnRostersRequest(ulong steamId, byte[] data)
        {
            bool subscribe;
            if (!FactionsWire.TryReadRostersRequest(data, out subscribe))
            {
                FactionsPlugin.Log.Warn("Rosters request from " + steamId + " was unreadable.");
                return;
            }
            if (subscribe)
            {
                _streaming.Add(steamId);
                _lastSent.Remove(steamId);
                Tick();
            }
            else
            {
                _streaming.Remove(steamId);
                _lastSent.Remove(steamId);
            }
        }

        /// <summary>Runs on the scanner cadence; nothing while no one has the window open.</summary>
        public void Tick()
        {
            if (_streaming.Count == 0) return;
            if (_runtime == null || _runtime.World == null || MySession.Static == null) return;
            foreach (LinkedViewer player in LinkedViewers.Collect())
            {
                if (!_streaming.Contains(player.SteamId)) continue;
                byte[] bytes = FactionsWire.WriteRosters(Build(ViewerFaction(player.IdentityId)));
                string hash;
                using (var sha = SHA1.Create()) hash = Convert.ToBase64String(sha.ComputeHash(bytes));
                string last;
                if (_lastSent.TryGetValue(player.SteamId, out last) && last == hash) continue;
                _lastSent[player.SteamId] = hash;
                _uplink.Send(player.SteamId, bytes);
            }
        }

        private WireRosters Build(FactionState owner)
        {
            var s = new WireRosters();
            if (owner == null)
            {
                s.Ok = false;
                s.Reason = "Squadron rosters are for player factions registered with Factions.";
                s.Rosters = new WireRoster[0];
                s.Hulls = new WireHull[0];
                s.Designs = new string[0];
                s.Stations = new WireRosterStation[0];
                s.DesignInfo = new WireRosterDesign[0];
                return s;
            }

            s.Ok = true;
            s.Reason = "";
            s.RosterCap = _runtime.Tuning != null ? _runtime.Tuning.PlayerRosterCap : 0;

            List<FleetRoster> ranked = FleetPlanner.ByPriority(owner.Rosters);
            s.Rosters = new WireRoster[ranked.Count];
            for (int i = 0; i < ranked.Count; i++)
            {
                FleetRoster r = ranked[i];
                Dictionary<string, int> m = RosterCommands.HaveByDesign(owner, r);
                List<RosterSlotFit> fits = MineFit(owner, r);
                var slots = new WireRosterSlot[r.Slots.Count];
                for (int j = 0; j < r.Slots.Count; j++)
                {
                    int n = 0;
                    if (m != null) m.TryGetValue(r.Slots[j].PrefabId, out n);
                    RosterSlotFit fit = fits.Find(f => string.Equals(f.PrefabId, r.Slots[j].PrefabId, StringComparison.Ordinal));
                    slots[j] = new WireRosterSlot
                    {
                        PrefabId = r.Slots[j].PrefabId ?? "", Count = r.Slots[j].Count, Have = n,
                        Fit = fit != null ? fit.Codes : "", FitText = fit != null ? fit.Text : "",
                    };
                }
                RosterArmamentReading arm = RosterArmament.Evaluate(owner, r, _runtime.World, _runtime.Tuning);
                s.Rosters[i] = new WireRoster
                {
                    Id = r.Id ?? "", Name = r.Name ?? "", Duty = r.Duty ?? "", Squadrons = r.Squadrons,
                    HomeNodeId = r.HomeNodeId ?? "", HomeLabel = NodeName(r.HomeNodeId),
                    TargetNodeId = r.TargetNodeId ?? "", TargetLabel = NodeName(r.TargetNodeId), Priority = r.Priority,
                    Slots = slots,
                    HasArmament = arm.Applies, ArmShips = arm.Ships, Armable = arm.Armable,
                    ArmShortKey = arm.ShortKey ?? "", ArmNeeded = arm.Needed, ArmHeld = arm.Held,
                };
            }

            s.Hulls = new WireHull[owner.Hulls.Count];
            for (int i = 0; i < owner.Hulls.Count; i++)
            {
                Hull h = owner.Hulls[i];
                s.Hulls[i] = new WireHull
                {
                    Id = h.Id, Name = h.Name ?? "", PrefabId = h.PrefabId ?? "", State = h.State.ToString(),
                    Where = h.Where ?? "", WhereLabel = h.State == HullState.Away ? "" : NodeName(h.Where), RosterId = h.RosterId ?? "", Manual = h.Manual,
                };
            }

            var designs = new List<string>();
            var infos = new List<WireRosterDesign>();
            CustomPrefabStore captured = _runtime.CapturedPrefabs;
            foreach (BuildPrefabOption option in _runtime.DoctrineHullOptions(owner))
            {
                designs.Add(option.PrefabId);
                long identityId;
                string factionTag;
                DateTime capturedUtc;
                bool own = captured != null
                    && captured.TryGetProvenance(option.PrefabId, out identityId, out factionTag, out capturedUtc)
                    && string.Equals(factionTag, owner.Tag, StringComparison.OrdinalIgnoreCase);
                infos.Add(new WireRosterDesign
                {
                    PrefabId = option.PrefabId ?? "",
                    Label = string.IsNullOrEmpty(option.Label) ? option.PrefabId ?? "" : option.Label,
                    Own = own,
                    HasStats = true,
                    Stats = DesignStats(option),
                });
            }
            s.Designs = designs.ToArray();
            s.DesignInfo = infos.ToArray();

            var stations = new List<WireRosterStation>();
            foreach (SpatialNode node in _runtime.World.Graph.OwnedBy(owner.Tag))
            {
                if (node == null) continue;
                stations.Add(new WireRosterStation
                {
                    Id = node.Id ?? "",
                    Label = node.DisplayName ?? "",
                    X = node.Position.X, Y = node.Position.Y, Z = node.Position.Z,
                });
            }
            stations.Sort((a, b) => string.Compare(a.Label, b.Label, StringComparison.OrdinalIgnoreCase));
            s.Stations = stations.ToArray();
            return s;
        }

        /// <summary><see cref="RosterMineFit.Evaluate"/> for <paramref name="r"/>, cached; empty for a
        /// roster that is not a Mine roster.</summary>
        private List<RosterSlotFit> MineFit(FactionState owner, FleetRoster r)
        {
            if (!string.Equals(r.Duty, RosterDuty.Mine, StringComparison.OrdinalIgnoreCase)) return new List<RosterSlotFit>();
            var key = new System.Text.StringBuilder();
            key.Append(owner.Tag).Append('|').Append(r.Id).Append('|').Append(r.HomeNodeId);
            foreach (FleetRosterSlot slot in r.Slots) key.Append('|').Append(slot.PrefabId);
            string k = key.ToString();
            DateTime now = DateTime.UtcNow;
            KeyValuePair<DateTime, List<RosterSlotFit>> cached;
            if (_fitCache.TryGetValue(k, out cached) && (now - cached.Key).TotalSeconds < FitCacheSeconds) return cached.Value;
            if (_fitCache.Count > 512) _fitCache.Clear();
            List<RosterSlotFit> fits = RosterMineFit.Evaluate(owner, r, _runtime.States, _runtime.World, _runtime.Tuning);
            _fitCache[k] = new KeyValuePair<DateTime, List<RosterSlotFit>>(now, fits);
            return fits;
        }

        /// <summary>The roster editor asks how the designs it has selected suit a Mine roster homed at
        /// one station. Answered from the same per-design verdicts, cached per faction, station and
        /// design. Read-only: no spend check, only that the viewer's faction holds the station, which
        /// <see cref="RosterMineFit.EvaluateDesigns"/> checks.</summary>
        private void OnFitRequest(ulong steamId, byte[] data)
        {
            string home;
            string[] prefabs;
            if (!FactionsWire.TryReadRosterFitRequest(data, out home, out prefabs))
            {
                FactionsPlugin.Log.Warn("Roster fit request from " + steamId + " was unreadable.");
                return;
            }
            if (_runtime == null || _runtime.World == null) return;
            FactionState owner = ViewerFaction(LinkedViewers.IdentityFor(steamId));
            var fits = new List<WireRosterFit>();
            if (owner != null)
            {
                DateTime now = DateTime.UtcNow;
                if (_fitCache.Count > 512) _fitCache.Clear();
                foreach (string prefab in prefabs)
                {
                    if (string.IsNullOrEmpty(prefab)) continue;
                    string k = owner.Tag + "|@" + home + "|" + prefab;
                    KeyValuePair<DateTime, List<RosterSlotFit>> cached;
                    List<RosterSlotFit> one;
                    if (_fitCache.TryGetValue(k, out cached) && (now - cached.Key).TotalSeconds < FitCacheSeconds) one = cached.Value;
                    else
                    {
                        one = RosterMineFit.EvaluateDesigns(owner, home, new[] { prefab }, _runtime.States,
                            _runtime.World, _runtime.Tuning);
                        _fitCache[k] = new KeyValuePair<DateTime, List<RosterSlotFit>>(now, one);
                    }
                    foreach (RosterSlotFit f in one)
                        fits.Add(new WireRosterFit
                        {
                            PrefabId = f.PrefabId ?? "", Deposits = f.Deposits, Reachable = f.Reachable,
                            MedianLoadPercent = (int)Math.Floor(Math.Max(0, Math.Min(1, f.MedianLoad)) * 100),
                            Fit = f.Codes ?? "", FitText = f.Text ?? "",
                        });
                }
            }
            _uplink.Send(steamId, FactionsWire.WriteRosterFitResult(home ?? "", fits));
        }

        private string NodeName(string nodeId)
        {
            if (string.IsNullOrEmpty(nodeId)) return "";
            SpatialNode node;
            if (!_runtime.World.Graph.Nodes.TryGetValue(nodeId, out node) || node == null) return "";
            return node.DisplayName ?? "";
        }

        private void OnCommandRequest(ulong steamId, byte[] data)
        {
            string[] tokens;
            if (!FactionsWire.TryReadRosterCommandRequest(data, out tokens))
            {
                FactionsPlugin.Log.Warn("Roster command from " + steamId + " was unreadable.");
                return;
            }

            var result = new WireRosterCommandResult();
            long identityId = LinkedViewers.IdentityFor(steamId);
            FactionState owner = ViewerFaction(identityId);
            string refusal = null;
            if (_runtime == null || _runtime.World == null) refusal = "Factions runtime not ready.";
            else if (identityId == 0L) refusal = "Could not identify you on this server.";
            else if (owner == null) refusal = "Your faction is not registered with Factions yet.";
            else if (tokens.Length > 0 && RosterCommands.IsMutation(tokens[0]))
                refusal = PlayerAuthority.SpendRefusal(identityId, owner.Tag);

            if (refusal != null)
            {
                result.Ok = false;
                result.Text = UiText.GuiReply(refusal);
                result.RosterId = "";
            }
            else
            {
                RosterCommands.Result r = _runtime.RunRosterVerb(owner, tokens, 0);
                result.Ok = r.Ok;
                result.Text = UiText.GuiReply(r.Text);
                result.RosterId = r.RosterId ?? "";
            }
            _uplink.Send(steamId, FactionsWire.WriteRosterCommandResult(result));
            _lastSent.Remove(steamId);
            Tick();
        }

        /// <summary>The Factions faction behind a player identity, or null unless it is a registered
        /// player faction: an NPC tag must not be reachable from a client.</summary>
        private FactionState ViewerFaction(long identityId)
        {
            if (identityId == 0L || MySession.Static == null || MySession.Static.Factions == null) return null;
            MyFaction seFaction = MySession.Static.Factions.GetPlayerFaction(identityId);
            if (seFaction == null) return null;
            FactionState owner = _runtime.FindFaction(seFaction.Tag);
            return owner != null && owner.IsPlayerFaction ? owner : null;
        }

        public void PruneOffline(ICollection<ulong> onlineSteamIds)
        {
            if (_streaming.Count == 0) return;
            var stale = new List<ulong>();
            foreach (ulong steamId in _streaming) if (!onlineSteamIds.Contains(steamId)) stale.Add(steamId);
            foreach (ulong steamId in stale) { _streaming.Remove(steamId); _lastSent.Remove(steamId); }
        }

        public void Close()
        {
            _streaming.Clear();
            _lastSent.Clear();
        }

        /// <summary>The Build dialog's row for <paramref name="option"/> without its bill, which the
        /// roster editor does not show and which would repeat every component per design.</summary>
        private static WireBuildPrefab DesignStats(BuildPrefabOption option)
        {
            WireBuildPrefab stats = PlayerFleetDoctrineManager.Describe(option);
            stats.Bill = null;
            return stats;
        }
    }
}
