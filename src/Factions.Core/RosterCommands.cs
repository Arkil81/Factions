using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace Factions.Core
{
    /// <summary>A player's squadron rosters and named hulls, edited by verb
    /// (docs/fleet-doctrine-plan.md → Slice 2 design). One implementation behind the chat verb
    /// <c>!factions roster</c>, its bridge twin <c>factions roster &lt;tag&gt;</c> and the Rosters window,
    /// so all three apply the same rules. Nothing a caller sends is trusted.</summary>
    public static class RosterCommands
    {
        public const string Usage =
            "roster list | status <rosterId> | hulls [roster=<id>|free] [design=<text>] | add <duty> <design>:<n>[,<design>:<n>...] [opts]"
            + " | set <rosterId> [opts] | remove <rosterId> | assign <rosterId> <hullId>[,...] | unassign <hullId>[,...]"
            + " | auto <hullId>[,...] | name <hullId> <label>"
            + " | swap <rosterId> [<old design> <new design> [cap=<n> confirm]] | swap <rosterId> <old design> cap=<n>|cancel"
            + " (replaces a design by refitting the roster's ships, cap= at a time; without confirm it shows the price)."
            + " Duties: Raid, Defend, Patrol, Standby, Guard, Mine, Keep. opts: squadrons=<n> home=<nodeId> target=<nodeId> name=<label>"
            + " priority=<n> slots=<design>:<n>[,...] concurrent=<n>|<design>:<n>[,...] (home=- or target=- clears;"
            + " concurrent= is how many of a design build at once, 0 for one at each of your shipyards).";

        private const string OptionNames =
            "Options: squadrons=, priority=, duty=, name=, slots=, concurrent=, home=, target= (home=- or target=- clears).";

        /// <summary>The outcome of one verb.</summary>
        public sealed class Result
        {
            public bool Ok;
            /// <summary>True when the faction's state changed and should be saved.</summary>
            public bool Changed;
            public string Text;
            /// <summary>The roster a verb created or edited, or null.</summary>
            public string RosterId;
            /// <summary>Lines for the server log, oldest first; null when there are none.</summary>
            public List<string> Log;

            internal static Result Fail(string text) { return new Result { Ok = false, Text = text }; }
        }

        /// <summary>True when <paramref name="verb"/> changes state, so the caller checks spend authority
        /// first.</summary>
        public static bool IsMutation(string verb)
        {
            if (string.IsNullOrEmpty(verb)) return false;
            switch (verb.ToLowerInvariant())
            {
                case "add": case "set": case "remove": case "assign": case "unassign": case "auto": case "name": case "swap":
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>True when the verb at <paramref name="tokens"/>[<paramref name="start"/>] changes state. As
        /// <see cref="IsMutation(string)"/>, except that <c>swap</c> changes nothing when it only shows a price or
        /// where a swap stands.</summary>
        public static bool IsMutation(IList<string> tokens, int start)
        {
            if (tokens == null || tokens.Count <= start) return false;
            if (!string.Equals(tokens[start], "swap", StringComparison.OrdinalIgnoreCase)) return IsMutation(tokens[start]);
            return SwapArgs.Parse(tokens, start + 1).Changes;
        }

        /// <summary>Runs one roster verb. <paramref name="roster"/>, every faction's state, lets an
        /// added or edited Mine roster be checked against foreign deposits too
        /// (<see cref="RosterMineFit"/>); without it only the owner's own ground is.</summary>
        public static Result Run(FactionState owner, WorldModel world, FactionTuning tuning,
                                 IList<string> tokens, int start, IList<FactionState> roster = null)
        {
            Result result = RunVerb(owner, world, tuning, tokens, start, roster);
            if (result.Ok && result.Changed && result.RosterId != null)
            {
                string warnings = RosterMineFit.Describe(
                    RosterMineFit.Evaluate(owner, FindRoster(owner, result.RosterId), roster, world, tuning));
                if (warnings.Length > 0) result.Text = result.Text + "\n" + warnings;
            }
            return result;
        }

        private static Result RunVerb(FactionState owner, WorldModel world, FactionTuning tuning,
                                      IList<string> tokens, int start, IList<FactionState> states)
        {
            if (owner == null || world == null) return Result.Fail("Factions runtime not ready.");
            if (!owner.IsPlayerFaction) return Result.Fail("Squadron rosters are for player factions.");
            string verb = tokens != null && tokens.Count > start ? tokens[start].ToLowerInvariant() : "list";
            switch (verb)
            {
                case "list": return new Result { Ok = true, Text = List(owner, world) };
                case "status": return Status(owner, world, tuning ?? world.Tuning, tokens, start + 1, states);
                case "hulls": return new Result { Ok = true, Text = Hulls(owner, tokens, start + 1) };
                case "add": return Add(owner, world, tuning, tokens, start + 1);
                case "set": return Set(owner, world, tokens, start + 1);
                case "remove": return Remove(owner, world, tokens, start + 1);
                case "assign": return Assign(owner, world, tokens, start + 1);
                case "unassign": return Release(owner, world, tokens, start + 1, true);
                case "auto": return Release(owner, world, tokens, start + 1, false);
                case "swap": return Swap(owner, world, tuning ?? world.Tuning, tokens, start + 1);
                case "name": return Name(owner, tokens, start + 1);
                default: return Result.Fail("Unknown roster verb '" + verb + "'. " + Usage);
            }
        }

        public static string List(FactionState owner, WorldModel world)
        {
            if (owner.Rosters.Count == 0)
                return "No squadron rosters. " + Usage;
            var sb = new StringBuilder();
            bool anyArmament = false;
            foreach (FleetRoster r in FleetPlanner.ByPriority(owner.Rosters))
            {
                RosterArmamentReading armament = RosterArmament.Evaluate(owner, r, world, world.Tuning);
                anyArmament |= armament.Applies;
                sb.AppendLine(Describe(owner, r, world) + RosterArmament.Describe(armament));
            }
            int free = 0;
            foreach (Hull h in owner.Hulls) if (h.RosterId == null && h.State != HullState.Listed) free++;
            sb.Append(owner.Rosters.Count.ToString(CultureInfo.InvariantCulture)).Append(" roster(s); ")
              .Append(owner.Hulls.Count.ToString(CultureInfo.InvariantCulture)).Append(" named ship(s), ")
              .Append(free.ToString(CultureInfo.InvariantCulture))
              .Append(" in the free pool. A roster keeps its ships for its duty and builds the ones it is short of.");
            if (anyArmament)
                sb.Append(" armable= counts the parked ships its home station can arm now with a full load for one fight, the load an attack on an unscouted target takes (a scouted target takes less); short= names the magazine holding the rest back, held/needed.");
            return sb.ToString();
        }

        /// <summary>Trips the status verb lists before the window's History has to be opened for more.</summary>
        private const int StatusTrips = 12;

        /// <summary>What a roster is doing (<see cref="RosterStatus"/>), its trips summed per kind of work, and the
        /// newest of them (<see cref="RosterLog"/>).</summary>
        private static Result Status(FactionState owner, WorldModel world, FactionTuning tuning, IList<string> tokens, int from,
                                     IList<FactionState> states)
        {
            FleetRoster r = tokens != null && tokens.Count > from ? FindRoster(owner, tokens[from]) : null;
            if (r == null) return Result.Fail(tokens != null && tokens.Count > from ? "No roster '" + tokens[from] + "'." : "Usage: " + Usage);
            var sb = new StringBuilder(Describe(owner, r, world));
            RosterStatusReading now = RosterStatus.Evaluate(owner, r, states, world, tuning);
            foreach (RosterStatusLine line in now.Lines) sb.Append('\n').Append(line.Warning ? "! " : "").Append(line.Text);
            foreach (RosterFuelReading f in now.Fuel)
                sb.Append("\nFuel at home: ").Append(f.Key).Append(' ').Append(Num(f.Held)).Append(" held, ").Append(Num(f.Keep))
                  .Append(" wanted for the next departures.");
            List<RosterTrip> rows;
            if (!owner.RosterLog.TryGetValue(r.Id, out rows) || rows.Count == 0)
                return new Result { Ok = true, Text = sb.Append("\nNo trip has ended in the last ").Append(tuning.RosterHistoryHours).Append(" hours.").ToString() };
            sb.Append("\nLast ").Append(tuning.RosterHistoryHours).Append(" hours:");
            foreach (RosterTrip t in RosterLog.Totals(rows)) sb.Append('\n').Append(RosterLogText.Work(t.Work)).Append(Figures(t));
            sb.Append("\nNewest trips:");
            for (int i = rows.Count - 1; i >= 0 && i >= rows.Count - StatusTrips; i--)
            {
                RosterTrip t = rows[i];
                SpatialNode node = null;
                if (t.NodeId != null) world.Graph.Nodes.TryGetValue(t.NodeId, out node);
                sb.Append('\n').Append(t.HourUtc.ToString("MM-dd HH':00Z'", CultureInfo.InvariantCulture)).Append(' ')
                  .Append(RosterLogText.Work(t.Work));
                if (node != null) sb.Append(" at ").Append(string.IsNullOrEmpty(node.DisplayName) ? node.Id : node.DisplayName);
                if (t.OtherTag != null) sb.Append(" [").Append(t.OtherTag).Append(']');
                sb.Append(Figures(t)).Append(". ").Append(RosterLogText.Result(t)).Append('.');
            }
            return new Result { Ok = true, Text = sb.ToString() };
        }

        private static string Figures(RosterTrip t)
        {
            var sb = new StringBuilder(": trips ").Append(Num(t.Trips)).Append(", ships ").Append(Num(t.Ships));
            if (t.Lost > 0) sb.Append(", lost ").Append(Num(t.Lost));
            if (t.Items != null)
                foreach (KeyValuePair<string, long> i in t.Items) sb.Append(", ").Append(i.Key).Append(' ').Append(Num(i.Value));
            if (t.Value != 0) sb.Append(", worth ").Append(Num(t.Value)).Append(" cr");
            if (t.Cost != 0) sb.Append(", paid ").Append(Num(t.Cost)).Append(" cr");
            if (t.Gas > 0) sb.Append(", gas ").Append(Num(t.Gas)).Append(" L");
            if (t.ReactorKg > 0) sb.Append(", reactor fuel ").Append(Num(t.ReactorKg)).Append(" kg");
            if (t.Rounds > 0) sb.Append(", magazines ").Append(Num(t.Rounds));
            if (t.Fights > 0) sb.Append(", fights won ").Append(Num(t.Won)).Append(" of ").Append(Num(t.Fights));
            return sb.ToString();
        }

        private static string Num(long n) { return n.ToString("#,0", CultureInfo.InvariantCulture); }

        /// <summary>One roster on one line: id, name, duty, squadrons, composition with filled counts,
        /// home, target, priority. With <paramref name="world"/>, a design being replaced also says how many ships
        /// are in the yard for it.</summary>
        public static string Describe(FactionState owner, FleetRoster r, WorldModel world = null)
        {
            Dictionary<string, int> have = HaveByDesign(owner, r);
            var sb = new StringBuilder();
            sb.Append(r.Id);
            if (!string.IsNullOrEmpty(r.Name)) sb.Append(" \"").Append(r.Name).Append('"');
            sb.Append(' ').Append(r.Duty).Append(" x").Append(r.Squadrons.ToString(CultureInfo.InvariantCulture)).Append(':');
            if (r.Slots != null)
                foreach (FleetRosterSlot s in r.Slots)
                {
                    int n = RosterSwap.Have(owner, r, s, have);
                    long want = (long)s.Count * Math.Max(0, r.Squadrons);
                    sb.Append(' ').Append(s.PrefabId).Append(' ').Append(n.ToString(CultureInfo.InvariantCulture))
                      .Append('/').Append(want.ToString(CultureInfo.InvariantCulture));
                    if (RosterSwap.IsSwapping(s))
                    {
                        sb.Append(" -> ").Append(s.SwapTo).Append(' ')
                          .Append(RosterSwap.Converted(owner, r, s).ToString(CultureInfo.InvariantCulture)).Append(" (")
                          .Append(s.SwapCap > 0 ? s.SwapCap.ToString(CultureInfo.InvariantCulture) + " at a time" : "paused");
                        if (world != null)
                            sb.Append(", ").Append(RosterSwap.InYard(owner, world, r, s).ToString(CultureInfo.InvariantCulture)).Append(" in the yard");
                        sb.Append(')');
                    }
                    if (s.Concurrent > 0)
                        sb.Append(" (").Append(s.Concurrent.ToString(CultureInfo.InvariantCulture)).Append(" at once)");
                }
            if (!string.IsNullOrEmpty(r.HomeNodeId)) sb.Append(" home=").Append(r.HomeNodeId);
            if (!string.IsNullOrEmpty(r.TargetNodeId)) sb.Append(" target=").Append(r.TargetNodeId);
            if (r.Priority != 0) sb.Append(" priority=").Append(r.Priority.ToString(CultureInfo.InvariantCulture));
            return sb.ToString();
        }

        /// <summary>The hulls <paramref name="r"/> has, by design: its members, or for a roster that holds
        /// none (<see cref="RosterDuty.HoldsNoHulls"/>) the faction's free hulls of each design, the store's
        /// excepted.</summary>
        public static Dictionary<string, int> HaveByDesign(FactionState owner, FleetRoster r)
        {
            var have = new Dictionary<string, int>(StringComparer.Ordinal);
            if (owner == null || r == null) return have;
            bool free = RosterDuty.HoldsNoHulls(r.Duty);
            foreach (Hull h in owner.Hulls)
            {
                bool counts = free
                    ? h.RosterId == null && h.State != HullState.Listed
                    : string.Equals(h.RosterId, r.Id, StringComparison.Ordinal);
                if (!counts) continue;
                int n; have.TryGetValue(h.PrefabId, out n); have[h.PrefabId] = n + 1;
            }
            return have;
        }

        private static string Hulls(FactionState owner, IList<string> tokens, int from)
        {
            string rosterFilter = null, designFilter = null;
            for (int i = from; tokens != null && i < tokens.Count; i++)
            {
                string k, v;
                if (!SplitOption(tokens[i], out k, out v)) continue;
                if (k == "roster") rosterFilter = v;
                else if (k == "design") designFilter = v;
            }
            var sb = new StringBuilder();
            int shown = 0;
            foreach (Hull h in owner.Hulls)
            {
                if (rosterFilter != null)
                {
                    if (string.Equals(rosterFilter, "free", StringComparison.OrdinalIgnoreCase) ? h.RosterId != null
                        : !string.Equals(h.RosterId, rosterFilter, StringComparison.OrdinalIgnoreCase)) continue;
                }
                if (designFilter != null && h.PrefabId.IndexOf(designFilter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                sb.Append(h.Id);
                if (!string.IsNullOrEmpty(h.Name)) sb.Append(" \"").Append(h.Name).Append('"');
                sb.Append(' ').Append(h.PrefabId).Append(' ').Append(h.State).Append(' ').Append(h.Where)
                  .Append(' ').Append(h.RosterId ?? "free");
                if (h.Manual) sb.Append(" (placed)");
                sb.AppendLine();
                shown++;
            }
            sb.Append(shown.ToString(CultureInfo.InvariantCulture)).Append(" ship(s).");
            return sb.ToString();
        }

        private static Result Add(FactionState owner, WorldModel world, FactionTuning tuning, IList<string> tokens, int from)
        {
            if (tokens == null || tokens.Count < from + 2) return Result.Fail("Usage: " + Usage);
            string duty = RosterDuty.Parse(tokens[from]);
            if (duty == null) return Result.Fail("Unknown duty '" + tokens[from] + "'. Duties: " + string.Join(", ", RosterDuty.All) + ".");
            int cap = tuning != null && tuning.PlayerRosterCap > 0 ? tuning.PlayerRosterCap : 512;
            if (owner.Rosters.Count >= cap)
                return Result.Fail("[" + owner.Tag + "] already keeps " + owner.Rosters.Count + " rosters, the most a faction can.");

            List<FleetRosterSlot> slots;
            string error;
            if (!TryParseSlots(world, tokens[from + 1], out slots, out error)) return Result.Fail(error);

            var r = new FleetRoster { Duty = duty, Squadrons = 1, Slots = slots };
            if (!TryApplyOptions(owner, world, r, tokens, from + 2, out error)) return Result.Fail(error);
            owner.RosterSeq++;
            r.Id = "R-" + owner.RosterSeq.ToString("000", CultureInfo.InvariantCulture);
            owner.Rosters.Add(r);
            return new Result { Ok = true, Changed = true, RosterId = r.Id, Text = "Roster added: " + Describe(owner, r, world) };
        }

        private static Result Set(FactionState owner, WorldModel world, IList<string> tokens, int from)
        {
            if (tokens == null || tokens.Count < from + 2) return Result.Fail("Usage: roster set <rosterId> <opts>. " + Usage);
            FleetRoster r = FindRoster(owner, tokens[from]);
            if (r == null) return Result.Fail("No roster '" + tokens[from] + "'.");
            FleetRoster copy = Copy(r);
            string error;
            if (!TryApplyOptions(owner, world, copy, tokens, from + 1, out error)) return Result.Fail(error);

            var log = new List<string>();
            var ended = new StringBuilder();
            if (RosterSwap.AnySwap(r))
            {
                // A roster about to let go of its ships ends its swaps first, while the converted ones are still
                // its own to give a slot.
                bool emptied = copy.Squadrons <= 0 || RosterDuty.HoldsNoHulls(copy.Duty);
                foreach (FleetRosterSlot slot in new List<FleetRosterSlot>(r.Slots))
                {
                    if (!RosterSwap.IsSwapping(slot) || (!emptied && RosterSwap.FindSlot(copy, slot.PrefabId) != null)) continue;
                    string to = slot.SwapTo;
                    RosterSwap.End(owner, world, r, slot, emptied, log);
                    ended.Append("\nThe change from ").Append(slot.PrefabId).Append(" to ").Append(to).Append(" is ended.");
                }
                if (emptied)
                {
                    copy = Copy(r);
                    if (!TryApplyOptions(owner, world, copy, tokens, from + 1, out error)) return Result.Fail(error);
                }
            }
            r.Name = copy.Name; r.Duty = copy.Duty; r.Squadrons = copy.Squadrons; r.HomeNodeId = copy.HomeNodeId;
            r.TargetNodeId = copy.TargetNodeId; r.Priority = copy.Priority; r.Slots = copy.Slots;
            return new Result
            {
                Ok = true, Changed = true, RosterId = r.Id, Log = log,
                Text = "Roster updated: " + Describe(owner, r, world) + ended,
            };
        }

        private static FleetRoster Copy(FleetRoster r)
        {
            return new FleetRoster
            {
                Id = r.Id, Name = r.Name, Duty = r.Duty, Squadrons = r.Squadrons, HomeNodeId = r.HomeNodeId,
                TargetNodeId = r.TargetNodeId, Priority = r.Priority, Slots = CopySlots(r.Slots),
            };
        }

        /// <summary>What follows <c>swap</c>: the roster, up to two designs, and what to do.</summary>
        private sealed class SwapArgs
        {
            public string RosterId, From, To, Cap, Error;
            public bool Confirm, Cancel;

            /// <summary>Whether the command changes a swap rather than showing one or its price.</summary>
            public bool Changes { get { return Error == null && (Cancel || (To != null ? Confirm : From != null && Cap != null)); } }

            public static SwapArgs Parse(IList<string> tokens, int from)
            {
                var a = new SwapArgs();
                for (int i = from; tokens != null && i < tokens.Count; i++)
                {
                    string t = tokens[i], key, value;
                    if (string.IsNullOrEmpty(t)) continue;
                    if (a.RosterId == null) a.RosterId = t;
                    else if (SplitOption(t, out key, out value) && key == "cap") a.Cap = value;
                    else if (string.Equals(t, "confirm", StringComparison.OrdinalIgnoreCase)) a.Confirm = true;
                    else if (string.Equals(t, "cancel", StringComparison.OrdinalIgnoreCase)) a.Cancel = true;
                    else if (a.From == null) a.From = t;
                    else if (a.To == null) a.To = t;
                    else a.Error = "'" + t + "' is one word too many. " + SwapUsage;
                }
                if (a.Error == null && a.Cancel && (a.To != null || a.Cap != null || a.Confirm)) a.Error = "cancel stands alone. " + SwapUsage;
                return a;
            }
        }

        private const string SwapUsage =
            "Usage: roster swap <rosterId> | swap <rosterId> <old design> <new design> [cap=<n> confirm]"
            + " | swap <rosterId> <old design> cap=<n> | swap <rosterId> <old design> cancel";

        /// <summary>Replaces a design in a roster (<see cref="RosterSwap"/>): shows where its swaps stand, the price of
        /// one, starts one, changes its cap or target, or ends it.</summary>
        private static Result Swap(FactionState owner, WorldModel world, FactionTuning tuning, IList<string> tokens, int from)
        {
            SwapArgs a = SwapArgs.Parse(tokens, from);
            if (a.RosterId == null) return Result.Fail(SwapUsage);
            if (a.Error != null) return Result.Fail(a.Error);
            FleetRoster r = FindRoster(owner, a.RosterId);
            if (r == null) return Result.Fail("No roster '" + a.RosterId + "'.");
            int cap = -1;
            if (a.Cap != null && (!int.TryParse(a.Cap, NumberStyles.Integer, CultureInfo.InvariantCulture, out cap) || cap < 0))
                return Result.Fail("cap= takes a whole number, 0 or more: how many ships to refit at once.");

            var log = new List<string>();
            if (a.To != null)
            {
                if (!a.Confirm)
                {
                    RosterSwapQuote quote = RosterSwap.Quote(owner, world, tuning, r, a.From, a.To);
                    return new Result { Ok = quote.Ok, RosterId = r.Id, Text = RosterSwap.Describe(r, quote) };
                }
                if (a.Cap == null) return Result.Fail("Say how many ships to refit at once with cap=<n>.");
                bool ok;
                string text = RosterSwap.Start(owner, world, tuning, r, a.From, a.To, cap, log, out ok);
                return new Result { Ok = ok, Changed = ok, RosterId = r.Id, Text = text, Log = log };
            }

            if (a.From == null)
            {
                var sb = new StringBuilder();
                foreach (RosterSwapReading x in RosterSwap.Evaluate(owner, world, tuning, r)) sb.AppendLine(RosterSwap.Describe(x));
                return new Result
                {
                    Ok = true, RosterId = r.Id,
                    Text = sb.Length > 0 ? sb.ToString().TrimEnd() : "Roster " + r.Id + " is not changing any design. " + SwapUsage,
                };
            }

            FleetRosterSlot slot = RosterSwap.FindSlot(r, a.From);
            if (slot == null) return Result.Fail("Roster " + r.Id + " has no slot for '" + a.From + "'.");
            if (!RosterSwap.IsSwapping(slot)) return Result.Fail(slot.PrefabId + " is not being replaced in roster " + r.Id + ".");
            if (a.Cancel)
            {
                string old = slot.PrefabId, to = slot.SwapTo;
                string left = RosterSwap.DescribeEnd(RosterSwap.End(owner, world, r, slot, true, log), old, to);
                return new Result
                {
                    Ok = true, Changed = true, RosterId = r.Id, Log = log,
                    Text = "The change from " + old + " to " + to + " is ended: " + left + "\n" + Describe(owner, r, world),
                };
            }
            if (a.Cap != null)
                return new Result { Ok = true, Changed = true, RosterId = r.Id, Text = RosterSwap.SetCap(owner, r, slot, cap, log), Log = log };
            foreach (RosterSwapReading x in RosterSwap.Evaluate(owner, world, tuning, r))
                if (string.Equals(x.From, slot.PrefabId, StringComparison.Ordinal))
                    return new Result { Ok = true, RosterId = r.Id, Text = RosterSwap.Describe(x) };
            return Result.Fail(SwapUsage);
        }

        private static Result Remove(FactionState owner, WorldModel world, IList<string> tokens, int from)
        {
            if (tokens == null || tokens.Count <= from) return Result.Fail("Usage: roster remove <rosterId>");
            FleetRoster r = FindRoster(owner, tokens[from]);
            if (r == null) return Result.Fail("No roster '" + tokens[from] + "'.");
            var log = new List<string>();
            foreach (FleetRosterSlot slot in new List<FleetRosterSlot>(r.Slots))
                if (RosterSwap.IsSwapping(slot)) RosterSwap.End(owner, world, r, slot, false, log);
            owner.Rosters.Remove(r);
            int freed = 0;
            foreach (Hull h in owner.Hulls)
                if (string.Equals(h.RosterId, r.Id, StringComparison.Ordinal)) { h.RosterId = null; h.Manual = false; freed++; }
            return new Result
            {
                Ok = true, Changed = true, RosterId = r.Id, Log = log,
                Text = "Roster " + r.Id + " removed; " + freed + " ship(s) back in the free pool.",
            };
        }

        private static Result Assign(FactionState owner, WorldModel world, IList<string> tokens, int from)
        {
            if (tokens == null || tokens.Count < from + 2) return Result.Fail("Usage: roster assign <rosterId> <hullId>[,<hullId>...]");
            FleetRoster r = FindRoster(owner, tokens[from]);
            if (r == null) return Result.Fail("No roster '" + tokens[from] + "'.");
            if (RosterDuty.HoldsNoHulls(r.Duty))
                return Result.Fail("Roster " + r.Id + " keeps its ships free for any work, so it holds none.");
            List<Hull> hulls;
            string error;
            if (!TryFindHulls(owner, tokens, from + 1, out hulls, out error)) return Result.Fail(error);
            foreach (Hull h in hulls)
            {
                bool fits = false;
                foreach (FleetRosterSlot s in r.Slots)
                    if (string.Equals(s.PrefabId, h.PrefabId, StringComparison.Ordinal)
                        || string.Equals(s.SwapTo, h.PrefabId, StringComparison.Ordinal)) fits = true;
                if (!fits) return Result.Fail(h.Id + " is a " + h.PrefabId + ", which roster " + r.Id + " has no slot for.");
                if (h.State == HullState.Listed) return Result.Fail(h.Id + " is for sale in the Store.");
            }
            foreach (Hull h in hulls) { h.RosterId = r.Id; h.Manual = true; }
            var log = new List<string>();
            RosterSwap.ReturnOrphans(owner, world, log);
            return new Result
            {
                Ok = true, Changed = true, RosterId = r.Id, Log = log,
                Text = hulls.Count + " ship(s) placed in " + r.Id + ": " + Describe(owner, r, world),
            };
        }

        /// <summary><paramref name="toFree"/> true takes the hulls out of their rosters and keeps them out
        /// (<c>unassign</c>); false hands them back to auto-fill (<c>auto</c>).</summary>
        private static Result Release(FactionState owner, WorldModel world, IList<string> tokens, int from, bool toFree)
        {
            List<Hull> hulls;
            string error;
            if (!TryFindHulls(owner, tokens, from, out hulls, out error)) return Result.Fail(error);
            foreach (Hull h in hulls)
            {
                if (toFree) { h.RosterId = null; h.Manual = true; }
                else h.Manual = false;
            }
            var log = new List<string>();
            RosterSwap.ReturnOrphans(owner, world, log);
            return new Result
            {
                Ok = true, Changed = true, Log = log,
                Text = toFree
                    ? hulls.Count + " ship(s) kept in the free pool; auto-fill leaves them there."
                    : hulls.Count + " ship(s) handed back to auto-fill.",
            };
        }

        private static Result Name(FactionState owner, IList<string> tokens, int from)
        {
            if (tokens == null || tokens.Count < from + 1) return Result.Fail("Usage: roster name <hullId> <label>");
            Hull h = HullRegistry.Find(owner, tokens[from]);
            if (h == null) return Result.Fail("No ship '" + tokens[from] + "'.");
            var parts = new List<string>();
            for (int i = from + 1; i < tokens.Count; i++) if (!string.IsNullOrEmpty(tokens[i])) parts.Add(tokens[i]);
            string label = string.Join(" ", parts.ToArray()).Trim();
            if (label.Length > 32) label = label.Substring(0, 32);
            h.Name = label.Length > 0 ? label : null;
            return new Result { Ok = true, Changed = true, Text = h.Id + (h.Name != null ? " is now \"" + h.Name + "\"." : " has no name.") };
        }

        public static FleetRoster FindRoster(FactionState owner, string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            foreach (FleetRoster r in owner.Rosters)
                if (string.Equals(r.Id, id, StringComparison.OrdinalIgnoreCase)) return r;
            return null;
        }

        private static bool TryFindHulls(FactionState owner, IList<string> tokens, int from, out List<Hull> hulls, out string error)
        {
            hulls = new List<Hull>();
            error = null;
            var ids = new List<string>();
            for (int i = from; tokens != null && i < tokens.Count; i++)
                foreach (string id in tokens[i].Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)) ids.Add(id.Trim());
            if (ids.Count == 0) { error = "Name at least one ship id (H12, H40,...): !factions roster hulls lists them."; return false; }
            foreach (string id in ids)
            {
                Hull h = HullRegistry.Find(owner, id);
                if (h == null) { error = "No ship '" + id + "'."; return false; }
                if (!hulls.Contains(h)) hulls.Add(h);
            }
            return true;
        }

        /// <summary>Parses <c>design:n[,design:n...]</c>. A design must be one a player may build, since a
        /// roster builds its vacancies.</summary>
        public static bool TryParseSlots(WorldModel world, string text, out List<FleetRosterSlot> slots, out string error)
        {
            slots = new List<FleetRosterSlot>();
            error = null;
            if (string.IsNullOrEmpty(text)) { error = "Name the composition as <design>:<n>[,<design>:<n>...]."; return false; }
            foreach (string part in text.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int colon = part.LastIndexOf(':');
                int count;
                if (colon <= 0 || !int.TryParse(part.Substring(colon + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out count) || count <= 0)
                {
                    error = "'" + part + "' is not <design>:<count>.";
                    return false;
                }
                string prefab = part.Substring(0, colon).Trim();
                if (!ShipyardManager.FitsAnyPlayerRole(world.PrefabCatalogue, prefab))
                {
                    error = "'" + prefab + "' is not a design your yards can build.";
                    return false;
                }
                if (world.IsPrefabBanned(prefab)) { error = "'" + prefab + "' is banned on this server."; return false; }
                if (!ShipyardManager.HasBuildRecipe(world.Recipes, prefab))
                {
                    error = "No build recipe for '" + prefab + "'.";
                    return false;
                }
                bool merged = false;
                foreach (FleetRosterSlot s in slots)
                    if (string.Equals(s.PrefabId, prefab, StringComparison.Ordinal)) { s.Count += count; merged = true; }
                if (!merged) slots.Add(new FleetRosterSlot { PrefabId = prefab, Count = count });
            }
            if (slots.Count == 0) { error = "Name the composition as <design>:<n>[,<design>:<n>...]."; return false; }
            return true;
        }

        private static bool SplitOption(string token, out string key, out string value)
        {
            key = value = null;
            if (string.IsNullOrEmpty(token)) return false;
            int eq = token.IndexOf('=');
            if (eq <= 0) return false;
            key = token.Substring(0, eq).Trim().ToLowerInvariant();
            value = token.Substring(eq + 1).Trim();
            return true;
        }

        /// <summary>Copies of <paramref name="slots"/>, so an edit that fails part-way leaves the roster's
        /// own slots untouched.</summary>
        private static List<FleetRosterSlot> CopySlots(List<FleetRosterSlot> slots)
        {
            var copy = new List<FleetRosterSlot>();
            if (slots == null) return copy;
            foreach (FleetRosterSlot s in slots)
                if (s != null)
                    copy.Add(new FleetRosterSlot
                    {
                        PrefabId = s.PrefabId, Count = s.Count, Concurrent = s.Concurrent,
                        SwapTo = s.SwapTo, SwapCap = s.SwapCap, SwapHoldLogged = s.SwapHoldLogged,
                    });
            return copy;
        }

        /// <summary>Applies <c>concurrent=</c>: a bare number to every slot, or <c>design:n[,...]</c> to the
        /// slots naming those designs. 0 restores the default, one in progress at each shipyard.</summary>
        private static bool TryApplyConcurrent(FleetRoster r, string value, out string error)
        {
            error = null;
            const int Most = 1000;
            int n;
            if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out n))
            {
                if (n < 0 || n > Most) { error = "concurrent= takes a whole number from 0 to " + Most + "."; return false; }
                foreach (FleetRosterSlot s in r.Slots) s.Concurrent = n;
                return true;
            }
            foreach (string part in value.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int colon = part.LastIndexOf(':');
                if (colon <= 0 || !int.TryParse(part.Substring(colon + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out n)
                    || n < 0 || n > Most)
                {
                    error = "'" + part + "' is not <design>:<n> with n from 0 to " + Most + ".";
                    return false;
                }
                string prefab = part.Substring(0, colon).Trim();
                FleetRosterSlot slot = null;
                foreach (FleetRosterSlot s in r.Slots)
                    if (string.Equals(s.PrefabId, prefab, StringComparison.OrdinalIgnoreCase)) slot = s;
                if (slot == null) { error = "This roster has no slot for '" + prefab + "'."; return false; }
                slot.Concurrent = n;
            }
            return true;
        }

        private static bool TryApplyOptions(FactionState owner, WorldModel world, FleetRoster r,
                                            IList<string> tokens, int from, out string error)
        {
            error = null;
            // Applied after the loop, so it reads the slots a slots= in the same command set.
            string concurrent = null;
            for (int i = from; tokens != null && i < tokens.Count; i++)
            {
                string key, value;
                if (!SplitOption(tokens[i], out key, out value))
                {
                    error = "'" + tokens[i] + "' is not an option. " + OptionNames;
                    return false;
                }
                int n;
                switch (key)
                {
                    case "squadrons":
                        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out n) || n < 0)
                        { error = "squadrons= takes a whole number, 0 or more."; return false; }
                        r.Squadrons = n;
                        break;
                    case "priority":
                        if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out n))
                        { error = "priority= takes a whole number."; return false; }
                        r.Priority = n;
                        break;
                    case "duty":
                        string duty = RosterDuty.Parse(value);
                        if (duty == null) { error = "Unknown duty '" + value + "'."; return false; }
                        r.Duty = duty;
                        break;
                    case "name":
                        // A name may hold spaces: the words after name= that are not options belong to it.
                        string ignoredKey, ignoredValue;
                        while (i + 1 < tokens.Count && !SplitOption(tokens[i + 1], out ignoredKey, out ignoredValue))
                            value = value + " " + tokens[++i].Trim();
                        value = value.Trim();
                        r.Name = value.Length == 0 ? null : (value.Length > 32 ? value.Substring(0, 32) : value);
                        break;
                    case "slots":
                        List<FleetRosterSlot> slots;
                        if (!TryParseSlots(world, value, out slots, out error)) return false;
                        // A design that stays keeps its concurrency and the design it is being changed to: the
                        // Rosters window resends the whole composition on every edit, without either.
                        foreach (FleetRosterSlot s in slots)
                            foreach (FleetRosterSlot old in r.Slots)
                                if (string.Equals(old.PrefabId, s.PrefabId, StringComparison.Ordinal))
                                {
                                    s.Concurrent = old.Concurrent;
                                    s.SwapTo = old.SwapTo;
                                    s.SwapCap = old.SwapCap;
                                    s.SwapHoldLogged = old.SwapHoldLogged;
                                }
                        r.Slots = slots;
                        break;
                    case "concurrent":
                        concurrent = value;
                        break;
                    case "home":
                        if (value == "-" || value.Length == 0) { r.HomeNodeId = null; break; }
                        SpatialNode home;
                        if (!world.Graph.Nodes.TryGetValue(value, out home) && !TryFindNodeIgnoringCase(world, value, out home))
                        { error = "No node '" + value + "'."; return false; }
                        if (!string.Equals(home.OwnerFactionTag, owner.Tag, StringComparison.OrdinalIgnoreCase))
                        { error = home.Id + " is not yours; a roster's home must be."; return false; }
                        r.HomeNodeId = home.Id;
                        break;
                    case "target":
                        if (value == "-" || value.Length == 0) { r.TargetNodeId = null; break; }
                        SpatialNode target;
                        if (!world.Graph.Nodes.TryGetValue(value, out target) && !TryFindNodeIgnoringCase(world, value, out target))
                        { error = "No node '" + value + "'."; return false; }
                        r.TargetNodeId = target.Id;
                        break;
                    default:
                        error = "Unknown option '" + key + "='. " + OptionNames;
                        return false;
                }
            }
            if (concurrent != null && !TryApplyConcurrent(r, concurrent, out error)) return false;
            // A Keep roster's ships are free wherever they are: it has no home or target.
            if (RosterDuty.HoldsNoHulls(r.Duty)) { r.HomeNodeId = null; r.TargetNodeId = null; }
            if (string.Equals(r.Duty, RosterDuty.Defend, StringComparison.Ordinal) && !string.IsNullOrEmpty(r.TargetNodeId))
            {
                SpatialNode t = world.Graph.Nodes[r.TargetNodeId];
                if (!string.Equals(t.OwnerFactionTag, owner.Tag, StringComparison.OrdinalIgnoreCase))
                {
                    error = t.Id + " is not yours; a Defend roster is stationed at a node you own.";
                    return false;
                }
            }
            return true;
        }

        private static bool TryFindNodeIgnoringCase(WorldModel world, string id, out SpatialNode node)
        {
            foreach (KeyValuePair<string, SpatialNode> kv in world.Graph.Nodes)
                if (string.Equals(kv.Key, id, StringComparison.OrdinalIgnoreCase)) { node = kv.Value; return true; }
            node = null;
            return false;
        }
    }
}
