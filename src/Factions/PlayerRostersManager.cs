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
            _uplink.RegisterHandler(WireMessageKind.RosterSwapQuoteRequest, OnSwapQuoteRequest);
            _uplink.RegisterHandler(WireMessageKind.RosterReportRequest, OnReportRequest);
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
                    int n = RosterSwap.Have(owner, r, r.Slots[j], m);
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
                    Swaps = Swaps(owner, r),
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
            foreach (BuildPrefabOption option in _runtime.DoctrineHullOptions(owner))
            {
                designs.Add(option.PrefabId);
                infos.Add(Design(owner, option.PrefabId, option));
            }
            s.Designs = designs.ToArray();
            AddReferencedDesigns(owner, designs, infos);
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

        private WireRosterDesign Design(FactionState owner, string prefabId, BuildPrefabOption option)
        {
            CustomPrefabStore captured = _runtime.CapturedPrefabs;
            long identityId;
            string factionTag;
            DateTime capturedUtc;
            var d = new WireRosterDesign
            {
                PrefabId = prefabId ?? "",
                Label = option == null || string.IsNullOrEmpty(option.Label) ? prefabId ?? "" : option.Label,
                Own = captured != null
                    && captured.TryGetProvenance(prefabId, out identityId, out factionTag, out capturedUtc)
                    && string.Equals(factionTag, owner.Tag, StringComparison.OrdinalIgnoreCase),
                HasStats = option != null,
            };
            if (option != null) d.Stats = DesignStats(option);
            return d;
        }

        /// <summary>The designs <paramref name="owner"/>'s rosters name or are changing to that
        /// <paramref name="offered"/> lacks, marked as reference only.</summary>
        private void AddReferencedDesigns(FactionState owner, List<string> offered, List<WireRosterDesign> infos)
        {
            var seen = new HashSet<string>(offered, StringComparer.Ordinal);
            List<SpatialNode> yards = null;
            foreach (FleetRoster r in owner.Rosters)
                foreach (FleetRosterSlot slot in r.Slots)
                    foreach (string prefabId in new[] { slot.PrefabId, slot.SwapTo })
                    {
                        if (string.IsNullOrEmpty(prefabId) || !seen.Add(prefabId)) continue;
                        if (yards == null) yards = new List<SpatialNode>(_runtime.World.Graph.OwnedBy(owner.Tag));
                        WireRosterDesign d = Design(owner, prefabId,
                            BuildOptionsCatalogue.DescribeDesign(_runtime.World, _runtime.Tuning, yards, prefabId));
                        d.ReferenceOnly = true;
                        infos.Add(d);
                    }
        }

        private WireRosterSwap[] Swaps(FactionState owner, FleetRoster r)
        {
            List<RosterSwapReading> readings = RosterSwap.Evaluate(owner, _runtime.World, _runtime.Tuning, r);
            var rows = new WireRosterSwap[readings.Count];
            for (int i = 0; i < rows.Length; i++)
            {
                RosterSwapReading x = readings[i];
                rows[i] = new WireRosterSwap
                {
                    From = x.From ?? "", To = x.To ?? "", Cap = x.Cap, Wanted = x.Wanted, Converted = x.Converted,
                    WaitingParts = x.WaitingParts, Working = x.Working, InTransit = x.InTransit, Waiting = x.Waiting,
                    WaitingAtYard = x.WaitingAtYard, Busy = x.Busy, Vacant = x.Vacant,
                    HoldCode = x.HoldCode, HoldText = x.HoldText,
                    ShortKey = x.ShortKey, ShortNeeded = x.ShortNeeded, ShortHeld = x.ShortHeld,
                    NextDoneMinutes = x.NextDoneMinutes,
                };
            }
            return rows;
        }

        /// <summary>What replacing one design in a roster with another would take. Read-only: no spend check, only
        /// that the roster is the viewer's faction's.</summary>
        private void OnSwapQuoteRequest(ulong steamId, byte[] data)
        {
            string rosterId, from, to;
            if (!FactionsWire.TryReadRosterSwapQuoteRequest(data, out rosterId, out from, out to))
            {
                FactionsPlugin.Log.Warn("Roster swap quote request from " + steamId + " was unreadable.");
                return;
            }
            if (_runtime == null || _runtime.World == null) return;
            FactionState owner = ViewerFaction(LinkedViewers.IdentityFor(steamId));
            var answer = new WireRosterSwapQuote { RosterId = rosterId, From = from, To = to };
            if (owner == null) answer.Refusal = "Your faction is not registered with Factions yet.";
            else
            {
                RosterSwapQuote q = RosterSwap.Quote(owner, _runtime.World, _runtime.Tuning,
                    RosterCommands.FindRoster(owner, rosterId), from, to);
                answer.Ok = q.Ok;
                answer.Refusal = q.Refusal != null ? UiText.GuiReply(q.Refusal) : "";
                if (q.Ok)
                {
                    answer.ToLatest = q.To;
                    answer.CurrentTo = q.CurrentTo ?? "";
                    answer.CurrentCap = q.CurrentCap;
                    answer.Ships = q.Ships;
                    answer.Parked = q.Parked;
                    answer.AtYard = q.AtYard;
                    answer.Busy = q.Busy;
                    answer.Vacant = q.Vacant;
                    answer.HoursPerShip = q.HoursPerShip;
                    answer.Needed = SwapLines(q.Needed);
                    answer.Returned = SwapLines(q.Returned);
                    answer.OldHasRecipe = q.OldHasRecipe;
                    answer.HoldCode = q.HoldCode;
                    answer.HoldText = q.HoldText;
                    if (q.Yard != null)
                    {
                        answer.YardNodeId = q.Yard.Id;
                        answer.YardLabel = NodeName(q.Yard.Id);
                    }
                    answer.Ferried = q.Ferried;
                }
            }
            _uplink.Send(steamId, FactionsWire.WriteRosterSwapQuote(answer));
        }

        /// <summary>What a roster is doing and has done. Read-only, and only for the viewer's faction's own
        /// rosters.</summary>
        private void OnReportRequest(ulong steamId, byte[] data)
        {
            string rosterId;
            bool withHistory;
            if (!FactionsWire.TryReadRosterReportRequest(data, out rosterId, out withHistory))
            {
                FactionsPlugin.Log.Warn("Roster report request from " + steamId + " was unreadable.");
                return;
            }
            if (_runtime == null || _runtime.World == null || _runtime.Tuning == null) return;
            FactionState owner = ViewerFaction(LinkedViewers.IdentityFor(steamId));
            var answer = new WireRosterReport { RosterId = rosterId, WithHistory = withHistory };
            FleetRoster roster = owner != null ? RosterCommands.FindRoster(owner, rosterId) : null;
            if (roster == null)
                answer.Refusal = owner == null ? "Your faction is not registered with Factions yet." : "That roster is gone.";
            else
            {
                answer.Ok = true;
                RosterStatusReading now = RosterStatus.Evaluate(owner, roster, _runtime.States, _runtime.World, _runtime.Tuning);
                answer.Status = new WireRosterStatusLine[now.Lines.Count];
                for (int i = 0; i < now.Lines.Count; i++)
                    answer.Status[i] = new WireRosterStatusLine { Text = now.Lines[i].Text, Warning = now.Lines[i].Warning };
                answer.Fuel = new WireRosterItem[now.Fuel.Count];
                for (int i = 0; i < now.Fuel.Count; i++)
                    answer.Fuel[i] = new WireRosterItem { Key = now.Fuel[i].Key, Units = now.Fuel[i].Held, Keep = now.Fuel[i].Keep };
                answer.Hours = _runtime.Tuning.RosterHistoryHours;
                List<RosterTrip> rows;
                if (withHistory && owner.RosterLog.TryGetValue(roster.Id, out rows))
                {
                    List<RosterTrip> totals = RosterLog.Totals(rows);
                    answer.Totals = new WireRosterTrip[totals.Count];
                    for (int i = 0; i < totals.Count; i++) answer.Totals[i] = Trip(totals[i], true);
                    answer.Rows = new WireRosterTrip[rows.Count];
                    for (int i = 0; i < rows.Count; i++) answer.Rows[i] = Trip(rows[rows.Count - 1 - i], false);
                }
            }
            _uplink.Send(steamId, FactionsWire.WriteRosterReport(answer));
        }

        private WireRosterTrip Trip(RosterTrip t, bool total)
        {
            var items = new List<WireRosterItem>();
            if (t.Items != null)
                foreach (KeyValuePair<string, long> kv in t.Items) items.Add(new WireRosterItem { Key = kv.Key, Units = kv.Value });
            items.Sort((a, b) => a.Units != b.Units ? b.Units.CompareTo(a.Units) : string.CompareOrdinal(a.Key, b.Key));
            return new WireRosterTrip
            {
                HourUtcTicks = total ? 0 : t.HourUtc.Ticks,
                Work = RosterLogText.Work(t.Work),
                Result = total ? "" : RosterLogText.Result(t),
                Bad = !total && (t.Result != TripResult.Done || t.Lost > 0),
                NodeId = t.NodeId ?? "", Place = NodeName(t.NodeId), OtherTag = t.OtherTag ?? "",
                Trips = t.Trips, Ships = t.Ships, Lost = t.Lost, Items = items.ToArray(),
                Value = t.Value, Cost = t.Cost, GasLitres = t.Gas, ReactorKg = t.ReactorKg, Rounds = t.Rounds,
                Fights = t.Fights, Won = t.Won,
            };
        }

        private static WireRosterSwapLine[] SwapLines(List<RosterSwapLine> lines)
        {
            var rows = new WireRosterSwapLine[lines.Count];
            for (int i = 0; i < rows.Length; i++)
                rows[i] = new WireRosterSwapLine
                {
                    Key = lines[i].Key, PerShip = lines[i].PerShip, Total = lines[i].Total, Held = lines[i].Held,
                };
            return rows;
        }

        /// <summary><see cref="RosterMineFit.Evaluate"/> for <paramref name="r"/>, cached; empty for a
        /// roster that is not a Mine roster.</summary>
        private List<RosterSlotFit> MineFit(FactionState owner, FleetRoster r)
        {
            if (!string.Equals(r.Duty, RosterDuty.Mine, StringComparison.OrdinalIgnoreCase)) return new List<RosterSlotFit>();
            var key = new System.Text.StringBuilder();
            key.Append(owner.Tag).Append('|').Append(r.Id).Append('|').Append(r.HomeNodeId);
            foreach (FleetRosterSlot slot in r.Slots) key.Append('|').Append(slot.PrefabId).Append('>').Append(slot.SwapTo);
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
            else if (RosterCommands.IsMutation(tokens, 0))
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
