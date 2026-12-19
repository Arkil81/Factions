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
            "roster list | hulls [roster=<id>|free] [design=<text>] | add <duty> <design>:<n>[,<design>:<n>...] [opts]"
            + " | set <rosterId> [opts] | remove <rosterId> | assign <rosterId> <hullId>[,...] | unassign <hullId>[,...]"
            + " | auto <hullId>[,...] | name <hullId> <label>."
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

            internal static Result Fail(string text) { return new Result { Ok = false, Text = text }; }
        }

        /// <summary>True when <paramref name="verb"/> changes state, so the caller checks spend authority
        /// first.</summary>
        public static bool IsMutation(string verb)
        {
            if (string.IsNullOrEmpty(verb)) return false;
            switch (verb.ToLowerInvariant())
            {
                case "add": case "set": case "remove": case "assign": case "unassign": case "auto": case "name":
                    return true;
                default:
                    return false;
            }
        }

        /// <summary>Runs the verb at <paramref name="tokens"/>[<paramref name="start"/>] for
        /// <paramref name="owner"/>.</summary>
        /// <summary>Runs one roster verb. <paramref name="roster"/>, every faction's state, lets an
        /// added or edited Mine roster be checked against foreign deposits too
        /// (<see cref="RosterMineFit"/>); without it only the owner's own ground is.</summary>
        public static Result Run(FactionState owner, WorldModel world, FactionTuning tuning,
                                 IList<string> tokens, int start, IList<FactionState> roster = null)
        {
            Result result = RunVerb(owner, world, tuning, tokens, start);
            if (result.Ok && result.Changed && result.RosterId != null)
            {
                string warnings = RosterMineFit.Describe(
                    RosterMineFit.Evaluate(owner, FindRoster(owner, result.RosterId), roster, world, tuning));
                if (warnings.Length > 0) result.Text = result.Text + "\n" + warnings;
            }
            return result;
        }

        private static Result RunVerb(FactionState owner, WorldModel world, FactionTuning tuning,
                                      IList<string> tokens, int start)
        {
            if (owner == null || world == null) return Result.Fail("Factions runtime not ready.");
            if (!owner.IsPlayerFaction) return Result.Fail("Squadron rosters are for player factions.");
            string verb = tokens != null && tokens.Count > start ? tokens[start].ToLowerInvariant() : "list";
            switch (verb)
            {
                case "list": return new Result { Ok = true, Text = List(owner, world) };
                case "hulls": return new Result { Ok = true, Text = Hulls(owner, tokens, start + 1) };
                case "add": return Add(owner, world, tuning, tokens, start + 1);
                case "set": return Set(owner, world, tokens, start + 1);
                case "remove": return Remove(owner, tokens, start + 1);
                case "assign": return Assign(owner, tokens, start + 1);
                case "unassign": return Release(owner, tokens, start + 1, true);
                case "auto": return Release(owner, tokens, start + 1, false);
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
                sb.AppendLine(Describe(owner, r) + RosterArmament.Describe(armament));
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

        /// <summary>One roster on one line: id, name, duty, squadrons, composition with filled counts,
        /// home, target, priority.</summary>
        public static string Describe(FactionState owner, FleetRoster r)
        {
            Dictionary<string, int> have = HaveByDesign(owner, r);
            var sb = new StringBuilder();
            sb.Append(r.Id);
            if (!string.IsNullOrEmpty(r.Name)) sb.Append(" \"").Append(r.Name).Append('"');
            sb.Append(' ').Append(r.Duty).Append(" x").Append(r.Squadrons.ToString(CultureInfo.InvariantCulture)).Append(':');
            if (r.Slots != null)
                foreach (FleetRosterSlot s in r.Slots)
                {
                    int n; have.TryGetValue(s.PrefabId, out n);
                    long want = (long)s.Count * Math.Max(0, r.Squadrons);
                    sb.Append(' ').Append(s.PrefabId).Append(' ').Append(n.ToString(CultureInfo.InvariantCulture))
                      .Append('/').Append(want.ToString(CultureInfo.InvariantCulture));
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
            return new Result { Ok = true, Changed = true, RosterId = r.Id, Text = "Roster added: " + Describe(owner, r) };
        }

        private static Result Set(FactionState owner, WorldModel world, IList<string> tokens, int from)
        {
            if (tokens == null || tokens.Count < from + 2) return Result.Fail("Usage: roster set <rosterId> <opts>. " + Usage);
            FleetRoster r = FindRoster(owner, tokens[from]);
            if (r == null) return Result.Fail("No roster '" + tokens[from] + "'.");
            var copy = new FleetRoster
            {
                Id = r.Id, Name = r.Name, Duty = r.Duty, Squadrons = r.Squadrons, HomeNodeId = r.HomeNodeId,
                TargetNodeId = r.TargetNodeId, Priority = r.Priority, Slots = CopySlots(r.Slots),
            };
            string error;
            if (!TryApplyOptions(owner, world, copy, tokens, from + 1, out error)) return Result.Fail(error);
            r.Name = copy.Name; r.Duty = copy.Duty; r.Squadrons = copy.Squadrons; r.HomeNodeId = copy.HomeNodeId;
            r.TargetNodeId = copy.TargetNodeId; r.Priority = copy.Priority; r.Slots = copy.Slots;
            return new Result { Ok = true, Changed = true, RosterId = r.Id, Text = "Roster updated: " + Describe(owner, r) };
        }

        private static Result Remove(FactionState owner, IList<string> tokens, int from)
        {
            if (tokens == null || tokens.Count <= from) return Result.Fail("Usage: roster remove <rosterId>");
            FleetRoster r = FindRoster(owner, tokens[from]);
            if (r == null) return Result.Fail("No roster '" + tokens[from] + "'.");
            owner.Rosters.Remove(r);
            int freed = 0;
            foreach (Hull h in owner.Hulls)
                if (string.Equals(h.RosterId, r.Id, StringComparison.Ordinal)) { h.RosterId = null; h.Manual = false; freed++; }
            return new Result
            {
                Ok = true, Changed = true, RosterId = r.Id,
                Text = "Roster " + r.Id + " removed; " + freed + " ship(s) back in the free pool.",
            };
        }

        private static Result Assign(FactionState owner, IList<string> tokens, int from)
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
                foreach (FleetRosterSlot s in r.Slots) if (string.Equals(s.PrefabId, h.PrefabId, StringComparison.Ordinal)) fits = true;
                if (!fits) return Result.Fail(h.Id + " is a " + h.PrefabId + ", which roster " + r.Id + " has no slot for.");
                if (h.State == HullState.Listed) return Result.Fail(h.Id + " is for sale in the Store.");
            }
            foreach (Hull h in hulls) { h.RosterId = r.Id; h.Manual = true; }
            return new Result
            {
                Ok = true, Changed = true, RosterId = r.Id,
                Text = hulls.Count + " ship(s) placed in " + r.Id + ": " + Describe(owner, r),
            };
        }

        /// <summary><paramref name="toFree"/> true takes the hulls out of their rosters and keeps them out
        /// (<c>unassign</c>); false hands them back to auto-fill (<c>auto</c>).</summary>
        private static Result Release(FactionState owner, IList<string> tokens, int from, bool toFree)
        {
            List<Hull> hulls;
            string error;
            if (!TryFindHulls(owner, tokens, from, out hulls, out error)) return Result.Fail(error);
            foreach (Hull h in hulls)
            {
                if (toFree) { h.RosterId = null; h.Manual = true; }
                else h.Manual = false;
            }
            return new Result
            {
                Ok = true, Changed = true,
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
                if (s != null) copy.Add(new FleetRosterSlot { PrefabId = s.PrefabId, Count = s.Count, Concurrent = s.Concurrent });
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
                        // A design that stays keeps its concurrency: the Rosters window resends the whole
                        // composition on every edit and has no concurrency field to resend it with.
                        foreach (FleetRosterSlot s in slots)
                            foreach (FleetRosterSlot old in r.Slots)
                                if (string.Equals(old.PrefabId, s.PrefabId, StringComparison.Ordinal)) s.Concurrent = old.Concurrent;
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
