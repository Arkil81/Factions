using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Factions.Wire
{
    /// <summary>One design in a roster: how many per squadron, and how many hulls the roster holds (for a Keep
    /// roster, the faction's free hulls of the design).</summary>
    public struct WireRosterSlot
    {
        public string PrefabId;
        public int Count;
        public int Have;
        /// <summary>Mine rosters: comma-joined fit warnings for this design against the roster's
        /// catchment (<c>cannot_reach</c>, <c>partial_reach</c>, <c>partial_load</c>); empty when it
        /// fits or the roster is not a Mine roster. Appended at the roster record's end.</summary>
        public string Fit;
        /// <summary>The same warnings as the player reads them.</summary>
        public string FitText;
    }

    /// <summary>One squadron roster.</summary>
    public struct WireRoster
    {
        public string Id;
        public string Name;
        /// <summary>Raid, Defend, Patrol, Standby, Guard, Mine or Keep.</summary>
        public string Duty;
        public int Squadrons;
        public string HomeNodeId;
        /// <summary>The home node's name, resolved server-side; empty when unnamed.</summary>
        public string HomeLabel;
        public string TargetNodeId;
        public string TargetLabel;
        public int Priority;
        public WireRosterSlot[] Slots;
        /// <summary>Whether the armament fields below were sent and apply: a roster with a home
        /// station it owns and parked ships whose guns load from magazines. False from a server that
        /// predates them. Appended at the roster record's end.</summary>
        public bool HasArmament;
        /// <summary>Parked ships, and how many of them the home station's stock arms for one fight now.</summary>
        public int ArmShips;
        public int Armable;
        /// <summary>The magazine furthest short of arming every parked ship; empty when none is.</summary>
        public string ArmShortKey;
        /// <summary>Magazines of <see cref="ArmShortKey"/> arming every parked ship takes, and how many
        /// the home station holds.</summary>
        public long ArmNeeded;
        public long ArmHeld;
        /// <summary>The designs being replaced in this roster, one per swapping slot; empty when none is or
        /// the server predates it. The slot still names the old design. Appended at the roster record's
        /// end.</summary>
        public WireRosterSwap[] Swaps;
    }

    /// <summary>One design being replaced in a roster (docs/roster-design-swap.md). The counts
    /// <see cref="Converted"/>, <see cref="WaitingParts"/>, <see cref="Working"/>, <see cref="InTransit"/>,
    /// <see cref="Waiting"/>, <see cref="Busy"/> and <see cref="Vacant"/> add up to <see cref="Wanted"/>.</summary>
    public struct WireRosterSwap
    {
        public string From;
        public string To;
        /// <summary>How many ships may be out of service for it at once; 0 is paused.</summary>
        public int Cap;
        public int Wanted;
        /// <summary>Ships of the new design standing in this slot's place.</summary>
        public int Converted;
        /// <summary>In the yard, short of parts.</summary>
        public int WaitingParts;
        /// <summary>In the yard with their parts in.</summary>
        public int Working;
        /// <summary>Being flown to a yard.</summary>
        public int InTransit;
        /// <summary>Parked, waiting their turn; <see cref="WaitingAtYard"/> of them at a yard that can do
        /// the work.</summary>
        public int Waiting;
        public int WaitingAtYard;
        /// <summary>Flying, or in repair.</summary>
        public int Busy;
        /// <summary>Places with no ship, to be filled with the new design.</summary>
        public int Vacant;
        /// <summary>Why no further ship goes in, as a code and as the player reads it; empty when ships are
        /// going in or the cap is full.</summary>
        public string HoldCode;
        public string HoldText;
        /// <summary>The component the ships in the yard lack most of: units still to collect, and units the
        /// faction holds that no build has reserved. Empty when nothing is lacking.</summary>
        public string ShortKey;
        public long ShortNeeded;
        public long ShortHeld;
        /// <summary>Whole minutes until the next ship is done, rounded up; -1 when none is being worked.</summary>
        public int NextDoneMinutes;
    }

    /// <summary>One line of a roster's status, in the server's words.</summary>
    public struct WireRosterStatusLine
    {
        public string Text;
        /// <summary>It keeps the roster from its work.</summary>
        public bool Warning;
    }

    /// <summary>An amount of one inventory key. In a roster's fuel, <see cref="Units"/> is what the home
    /// station holds and <see cref="Keep"/> what it keeps back for its own departures; elsewhere
    /// <see cref="Keep"/> is 0.</summary>
    public struct WireRosterItem
    {
        public string Key;
        public long Units;
        public long Keep;
    }

    /// <summary>Trips of one roster: in the history, those of one hour with the same work, result and
    /// place; in the totals, all of one kind of work.</summary>
    public struct WireRosterTrip
    {
        /// <summary>UTC ticks of the start of the hour the trips ended in; 0 in the totals.</summary>
        public long HourUtcTicks;
        public string Work;
        /// <summary>How the trips ended; empty in the totals. <see cref="Bad"/> when a ship was lost or
        /// the trip brought nothing.</summary>
        public string Result;
        public bool Bad;
        /// <summary>Where, and whose place or fleet; empty when the trips are summed over several.</summary>
        public string NodeId;
        public string Place;
        public string OtherTag;
        public int Trips;
        /// <summary>Ships sent, and how many of them did not come home.</summary>
        public int Ships;
        public int Lost;
        /// <summary>Goods brought home, delivered or sold, largest amount first.</summary>
        public WireRosterItem[] Items;
        /// <summary>Credits: the base value of ore and loot, the income of a sale.</summary>
        public long Value;
        /// <summary>Credits paid for goods and mining fees.</summary>
        public long Cost;
        public long GasLitres;
        public long ReactorKg;
        /// <summary>Magazines used.</summary>
        public long Rounds;
        public int Fights;
        public int Won;
    }

    /// <summary>What a roster is doing now, and what its ships have done.</summary>
    public struct WireRosterReport
    {
        /// <summary>The question, echoed as it was asked.</summary>
        public string RosterId;
        public bool WithHistory;
        public bool Ok;
        public string Refusal;
        /// <summary>What it is doing, the most pressing first.</summary>
        public WireRosterStatusLine[] Status;
        public WireRosterItem[] Fuel;
        /// <summary>How many hours back the history goes.</summary>
        public int Hours;
        public WireRosterTrip[] Totals;
        /// <summary>Newest hour first.</summary>
        public WireRosterTrip[] Rows;
    }

    /// <summary>One component of a <see cref="WireRosterSwapQuote"/>.</summary>
    public struct WireRosterSwapLine
    {
        public string Key;
        public long PerShip;
        /// <summary><see cref="PerShip"/> times the quote's ships.</summary>
        public long Total;
        /// <summary>Units the faction holds across its stations that no build has reserved.</summary>
        public long Held;
    }

    /// <summary>What replacing <see cref="From"/> with <see cref="To"/> in a roster takes.</summary>
    public struct WireRosterSwapQuote
    {
        /// <summary>The question, echoed as it was asked.</summary>
        public string RosterId;
        public string From;
        public string To;
        public bool Ok;
        /// <summary>Why the swap would be refused; empty when <see cref="Ok"/>. Nothing below is set then.</summary>
        public string Refusal;
        /// <summary>The version of <see cref="To"/> that will be fitted.</summary>
        public string ToLatest;
        /// <summary>The swap already running on this slot; empty and 0 when none.</summary>
        public string CurrentTo;
        public int CurrentCap;
        /// <summary>Ships still of the old design, those in the yard included.</summary>
        public int Ships;
        /// <summary>Of those, parked (or in the yard for the swap that runs now), and of these the ones at a
        /// yard that can do the work.</summary>
        public int Parked;
        public int AtYard;
        /// <summary>Of those, flying or in repair.</summary>
        public int Busy;
        /// <summary>Empty places, to be built as the new design.</summary>
        public int Vacant;
        /// <summary>Yard time per ship once its parts are in.</summary>
        public double HoursPerShip;
        public WireRosterSwapLine[] Needed;
        public WireRosterSwapLine[] Returned;
        /// <summary>False when the old design has no recipe: the full bill is charged and nothing credited.</summary>
        public bool OldHasRecipe;
        /// <summary>What keeps the first ship from going in; empty when nothing does.</summary>
        public string HoldCode;
        public string HoldText;
        /// <summary>The yard the first ship goes to; empty when none.</summary>
        public string YardNodeId;
        public string YardLabel;
        /// <summary>Ships are flown to that yard and back, because the roster's station cannot do the work.</summary>
        public bool Ferried;
    }

    /// <summary>One named hull.</summary>
    public struct WireHull
    {
        /// <summary>The hull id, e.g. <c>H12</c>.</summary>
        public string Id;
        public string Name;
        public string PrefabId;
        /// <summary>Parked, Listed, Repair or Away.</summary>
        public string State;
        /// <summary>A node id, or the fleet id while away.</summary>
        public string Where;
        /// <summary>The node's name when <see cref="Where"/> is a node; empty otherwise or when unnamed.</summary>
        public string WhereLabel;
        /// <summary>The roster holding it; empty for the free pool.</summary>
        public string RosterId;
        /// <summary>True when the player placed it, so auto-fill leaves it where it is.</summary>
        public bool Manual;
    }

    /// <summary>A station the faction owns, as a roster's "here" may name it.</summary>
    public struct WireRosterStation
    {
        public string Id;
        public string Label;
        /// <summary>World position in kilometres, for "nearest to me".</summary>
        public double X, Y, Z;
    }

    /// <summary>A design a roster may name, with what the window shows for it.</summary>
    public struct WireRosterDesign
    {
        public string PrefabId;
        public string Label;
        /// <summary>A design captured from a member of this faction.</summary>
        public bool Own;
        /// <summary>Whether <see cref="Stats"/> was sent. False from a server that predates it.
        /// Appended at the record's end.</summary>
        public bool HasStats;
        /// <summary>The hull's numbers as the Build dialog shows them, read off the same
        /// <c>BuildPrefabOption</c>. <see cref="WireBuildPrefab.Bill"/> is not sent;
        /// <see cref="WireBuildPrefab.CanFlyFromHere"/> means at least one of the faction's yards.</summary>
        public WireBuildPrefab Stats;
        /// <summary>True for a design a roster names, or is changing to, that the faction's yards cannot build
        /// now: it is sent for its label and stats only and belongs in no list to pick from. Not on the
        /// wire as a field: the reader sets it from the list the record came in.</summary>
        public bool ReferenceOnly;
    }

    /// <summary>The faction's rosters and hulls, and the designs a roster may name.</summary>
    public struct WireRosters
    {
        public bool Ok;
        public string Reason;
        public WireRoster[] Rosters;
        public WireHull[] Hulls;
        /// <summary>Designs the faction's yards can build: what a roster slot may name.</summary>
        public string[] Designs;
        public int RosterCap;
        /// <summary>The faction's own stations, by name. Appended at the message end.</summary>
        public WireRosterStation[] Stations;
        /// <summary>Label and origin of each entry in <see cref="Designs"/>, then of the designs the rosters
        /// name or are changing to that are not in it (<see cref="WireRosterDesign.ReferenceOnly"/>).
        /// The second part travels as a list of its own, so a client that predates it never offers them.
        /// Appended at the message end.</summary>
        public WireRosterDesign[] DesignInfo;
    }

    /// <summary>How one design suits a Mine roster's catchment (FAC-614).</summary>
    public struct WireRosterFit
    {
        public string PrefabId;
        /// <summary>Catchment deposits, and how many the design can fly to and back from.</summary>
        public int Deposits;
        public int Reachable;
        /// <summary>Median share of its hold the design lifts home, in percent (0-100).</summary>
        public int MedianLoadPercent;
        /// <summary>Comma-joined warning codes; empty when the design fits.</summary>
        public string Fit;
        /// <summary>The warnings as the player reads them; empty when the design fits.</summary>
        public string FitText;
    }

    public struct WireRosterCommandResult
    {
        public bool Ok;
        public string Text;
        public string RosterId;
    }

    public static partial class FactionsWire
    {
        /// <summary>Bound on rosters in one snapshot; the server's own cap is lower.</summary>
        public const int MaxWireRosters = 1024;
        /// <summary>Bound on one roster's designs.</summary>
        public const int MaxWireRosterSlots = 64;
        /// <summary>Bound on named hulls in one snapshot.</summary>
        public const int MaxWireHulls = 8192;
        /// <summary>Bound on the design pick list.</summary>
        public const int MaxWireRosterPicks = 4096;
        /// <summary>Bound on one command's tokens.</summary>
        public const int MaxRosterCommandTokens = 64;
        private const int MaxRosterText = 512;

        private static string RosterCap(string s)
        {
            if (s == null) return "";
            return s.Length > MaxRosterText ? s.Substring(0, MaxRosterText) : s;
        }

        public static byte[] WriteRostersRequest(bool subscribe)
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms, Encoding.UTF8))
            {
                WriteHeader(w, WireMessageKind.RostersRequest);
                w.Write(subscribe);
                return ms.ToArray();
            }
        }

        public static bool TryReadRostersRequest(byte[] data, out bool subscribe)
        {
            subscribe = false;
            try
            {
                using (var ms = new MemoryStream(data))
                using (var r = new WireReader(ms))
                {
                    WireMessageKind kind;
                    if (!ReadHeader(r, out kind) || kind != WireMessageKind.RostersRequest) return false;
                    subscribe = r.ReadBoolean();
                    return true;
                }
            }
            catch { return false; }
        }

        public static byte[] WriteRosters(WireRosters s)
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms, Encoding.UTF8))
            {
                WriteHeader(w, WireMessageKind.RostersSnapshot);
                w.Write(s.Ok);
                w.Write(RosterCap(s.Reason));
                w.Write(s.RosterCap);

                int rosters = s.Rosters == null ? 0 : Math.Min(s.Rosters.Length, MaxWireRosters);
                w.Write(rosters);
                for (int i = 0; i < rosters; i++)
                {
                    int row = WireFrame.Begin(w);
                    WireRoster x = s.Rosters[i];
                    w.Write(RosterCap(x.Id));
                    w.Write(RosterCap(x.Name));
                    w.Write(RosterCap(x.Duty));
                    w.Write(x.Squadrons);
                    w.Write(RosterCap(x.HomeNodeId));
                    w.Write(RosterCap(x.HomeLabel));
                    w.Write(RosterCap(x.TargetNodeId));
                    w.Write(RosterCap(x.TargetLabel));
                    w.Write(x.Priority);
                    int slots = x.Slots == null ? 0 : Math.Min(x.Slots.Length, MaxWireRosterSlots);
                    w.Write(slots);
                    for (int j = 0; j < slots; j++)
                    {
                        w.Write(RosterCap(x.Slots[j].PrefabId));
                        w.Write(x.Slots[j].Count);
                        w.Write(x.Slots[j].Have);
                    }
                    // Appended: one fit pair per slot, after the slots, so an older reader stops before it.
                    w.Write(slots);
                    for (int j = 0; j < slots; j++)
                    {
                        w.Write(RosterCap(x.Slots[j].Fit));
                        w.Write(RosterCap(x.Slots[j].FitText));
                    }
                    // Appended: the launchable loadout, after the fits, so an older reader stops before it.
                    w.Write(x.HasArmament);
                    if (x.HasArmament)
                    {
                        w.Write(x.ArmShips);
                        w.Write(x.Armable);
                        w.Write(RosterCap(x.ArmShortKey));
                        w.Write(x.ArmNeeded);
                        w.Write(x.ArmHeld);
                    }
                    // Appended: the running swaps, after the loadout, so an older reader stops before them.
                    int swaps = x.Swaps == null ? 0 : Math.Min(x.Swaps.Length, MaxWireRosterSlots);
                    w.Write(swaps);
                    for (int j = 0; j < swaps; j++) WriteRosterSwap(w, x.Swaps[j]);
                    WireFrame.End(w, row);
                }

                int hulls = s.Hulls == null ? 0 : Math.Min(s.Hulls.Length, MaxWireHulls);
                w.Write(hulls);
                for (int i = 0; i < hulls; i++)
                {
                    int row = WireFrame.Begin(w);
                    WireHull h = s.Hulls[i];
                    w.Write(RosterCap(h.Id));
                    w.Write(RosterCap(h.Name));
                    w.Write(RosterCap(h.PrefabId));
                    w.Write(RosterCap(h.State));
                    w.Write(RosterCap(h.Where));
                    w.Write(RosterCap(h.WhereLabel));
                    w.Write(RosterCap(h.RosterId));
                    w.Write(h.Manual);
                    WireFrame.End(w, row);
                }

                WritePicks(w, s.Designs);

                int stations = s.Stations == null ? 0 : Math.Min(s.Stations.Length, MaxWireRosterPicks);
                w.Write(stations);
                for (int i = 0; i < stations; i++)
                {
                    int row = WireFrame.Begin(w);
                    WireRosterStation st = s.Stations[i];
                    w.Write(RosterCap(st.Id));
                    w.Write(RosterCap(st.Label));
                    w.Write(st.X);
                    w.Write(st.Y);
                    w.Write(st.Z);
                    WireFrame.End(w, row);
                }

                WriteDesignInfo(w, s.DesignInfo, false);
                // Appended: what the rosters name and the yards cannot build, so an older reader stops before it.
                WriteDesignInfo(w, s.DesignInfo, true);
                return ms.ToArray();
            }
        }

        private static void WriteDesignInfo(BinaryWriter w, WireRosterDesign[] designs, bool referenceOnly)
        {
            var infos = new List<WireRosterDesign>();
            if (designs != null)
                foreach (WireRosterDesign d in designs)
                    if (d.ReferenceOnly == referenceOnly && infos.Count < MaxWireRosterPicks) infos.Add(d);
            w.Write(infos.Count);
            foreach (WireRosterDesign d in infos)
            {
                int row = WireFrame.Begin(w);
                w.Write(RosterCap(d.PrefabId));
                w.Write(RosterCap(d.Label));
                w.Write(d.Own);
                // Appended: the hull's stats, so an older reader stops before them.
                w.Write(d.HasStats);
                if (d.HasStats) WriteDesignStats(w, d.Stats);
                WireFrame.End(w, row);
            }
        }

        private static bool TryReadDesignInfo(WireReader r, List<WireRosterDesign> into, bool referenceOnly)
        {
            int infos = r.ReadInt32();
            if (infos < 0 || infos > MaxWireRosterPicks) return false;
            for (int i = 0; i < infos; i++)
            {
                r.Enter();
                var d = new WireRosterDesign
                {
                    PrefabId = r.ReadString(), Label = r.ReadString(), Own = r.ReadBoolean(), ReferenceOnly = referenceOnly,
                };
                // A record from a server that predates the stats ends here, and reads false.
                d.HasStats = r.ReadBoolean();
                if (d.HasStats && !TryReadDesignStats(r, d.PrefabId, d.Label, out d.Stats)) return false;
                into.Add(d);
                r.Leave();
            }
            return true;
        }

        private static void WriteRosterSwap(BinaryWriter w, WireRosterSwap x)
        {
            int row = WireFrame.Begin(w);
            w.Write(RosterCap(x.From));
            w.Write(RosterCap(x.To));
            w.Write(x.Cap);
            w.Write(x.Wanted);
            w.Write(x.Converted);
            w.Write(x.WaitingParts);
            w.Write(x.Working);
            w.Write(x.InTransit);
            w.Write(x.Waiting);
            w.Write(x.WaitingAtYard);
            w.Write(x.Busy);
            w.Write(x.Vacant);
            w.Write(RosterCap(x.HoldCode));
            w.Write(RosterCap(x.HoldText));
            w.Write(RosterCap(x.ShortKey));
            w.Write(x.ShortNeeded);
            w.Write(x.ShortHeld);
            w.Write(x.NextDoneMinutes);
            WireFrame.End(w, row);
        }

        private static WireRosterSwap ReadRosterSwap(WireReader r)
        {
            r.Enter();
            var x = new WireRosterSwap();
            x.From = r.ReadString();
            x.To = r.ReadString();
            x.Cap = r.ReadInt32();
            x.Wanted = r.ReadInt32();
            x.Converted = r.ReadInt32();
            x.WaitingParts = r.ReadInt32();
            x.Working = r.ReadInt32();
            x.InTransit = r.ReadInt32();
            x.Waiting = r.ReadInt32();
            x.WaitingAtYard = r.ReadInt32();
            x.Busy = r.ReadInt32();
            x.Vacant = r.ReadInt32();
            x.HoldCode = r.ReadString();
            x.HoldText = r.ReadString();
            x.ShortKey = r.ReadString();
            x.ShortNeeded = r.ReadInt64();
            x.ShortHeld = r.ReadInt64();
            x.NextDoneMinutes = r.ReadInt32();
            r.Leave();
            return x;
        }

        public static byte[] WriteRosterSwapQuoteRequest(string rosterId, string from, string to)
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms, Encoding.UTF8))
            {
                WriteHeader(w, WireMessageKind.RosterSwapQuoteRequest);
                w.Write(RosterCap(rosterId));
                w.Write(RosterCap(from));
                w.Write(RosterCap(to));
                return ms.ToArray();
            }
        }

        public static bool TryReadRosterSwapQuoteRequest(byte[] data, out string rosterId, out string from, out string to)
        {
            rosterId = from = to = null;
            try
            {
                using (var ms = new MemoryStream(data))
                using (var r = new WireReader(ms))
                {
                    WireMessageKind kind;
                    if (!ReadHeader(r, out kind) || kind != WireMessageKind.RosterSwapQuoteRequest) return false;
                    string id = r.ReadString(), a = r.ReadString(), b = r.ReadString();
                    rosterId = id; from = a; to = b;
                    return true;
                }
            }
            catch { return false; }
        }

        public static byte[] WriteRosterSwapQuote(WireRosterSwapQuote q)
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms, Encoding.UTF8))
            {
                WriteHeader(w, WireMessageKind.RosterSwapQuoteResult);
                w.Write(RosterCap(q.RosterId));
                w.Write(RosterCap(q.From));
                w.Write(RosterCap(q.To));
                w.Write(q.Ok);
                w.Write(RosterCap(q.Refusal));
                w.Write(RosterCap(q.ToLatest));
                w.Write(RosterCap(q.CurrentTo));
                w.Write(q.CurrentCap);
                w.Write(q.Ships);
                w.Write(q.Parked);
                w.Write(q.AtYard);
                w.Write(q.Busy);
                w.Write(q.Vacant);
                w.Write(q.HoursPerShip);
                WriteSwapLines(w, q.Needed);
                WriteSwapLines(w, q.Returned);
                w.Write(q.OldHasRecipe);
                w.Write(RosterCap(q.HoldCode));
                w.Write(RosterCap(q.HoldText));
                w.Write(RosterCap(q.YardNodeId));
                w.Write(RosterCap(q.YardLabel));
                w.Write(q.Ferried);
                return ms.ToArray();
            }
        }

        public static bool TryReadRosterSwapQuote(byte[] data, out WireRosterSwapQuote q)
        {
            q = new WireRosterSwapQuote();
            try
            {
                using (var ms = new MemoryStream(data))
                using (var r = new WireReader(ms))
                {
                    WireMessageKind kind;
                    if (!ReadHeader(r, out kind) || kind != WireMessageKind.RosterSwapQuoteResult) return false;
                    var x = new WireRosterSwapQuote();
                    x.RosterId = r.ReadString();
                    x.From = r.ReadString();
                    x.To = r.ReadString();
                    x.Ok = r.ReadBoolean();
                    x.Refusal = r.ReadString();
                    x.ToLatest = r.ReadString();
                    x.CurrentTo = r.ReadString();
                    x.CurrentCap = r.ReadInt32();
                    x.Ships = r.ReadInt32();
                    x.Parked = r.ReadInt32();
                    x.AtYard = r.ReadInt32();
                    x.Busy = r.ReadInt32();
                    x.Vacant = r.ReadInt32();
                    x.HoursPerShip = r.ReadDouble();
                    x.Needed = ReadSwapLines(r);
                    x.Returned = ReadSwapLines(r);
                    x.OldHasRecipe = r.ReadBoolean();
                    x.HoldCode = r.ReadString();
                    x.HoldText = r.ReadString();
                    x.YardNodeId = r.ReadString();
                    x.YardLabel = r.ReadString();
                    x.Ferried = r.ReadBoolean();
                    q = x;
                    return true;
                }
            }
            catch { return false; }
        }

        public static byte[] WriteRosterReportRequest(string rosterId, bool withHistory)
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms, Encoding.UTF8))
            {
                WriteHeader(w, WireMessageKind.RosterReportRequest);
                w.Write(RosterCap(rosterId));
                w.Write(withHistory);
                return ms.ToArray();
            }
        }

        public static bool TryReadRosterReportRequest(byte[] data, out string rosterId, out bool withHistory)
        {
            rosterId = null;
            withHistory = false;
            try
            {
                using (var ms = new MemoryStream(data))
                using (var r = new WireReader(ms))
                {
                    WireMessageKind kind;
                    if (!ReadHeader(r, out kind) || kind != WireMessageKind.RosterReportRequest) return false;
                    string id = r.ReadString();
                    withHistory = r.ReadBoolean();
                    rosterId = id;
                    return true;
                }
            }
            catch { return false; }
        }

        /// <summary>Bounds on one report's status lines, trips and goods per trip.</summary>
        public const int MaxRosterStatusLines = 32, MaxRosterTrips = 1024, MaxRosterTripItems = 64;

        public static byte[] WriteRosterReport(WireRosterReport q)
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms, Encoding.UTF8))
            {
                WriteHeader(w, WireMessageKind.RosterReportResult);
                w.Write(RosterCap(q.RosterId));
                w.Write(q.WithHistory);
                w.Write(q.Ok);
                w.Write(RosterCap(q.Refusal));
                int n = q.Status == null ? 0 : Math.Min(q.Status.Length, MaxRosterStatusLines);
                w.Write(n);
                for (int i = 0; i < n; i++)
                {
                    int row = WireFrame.Begin(w);
                    w.Write(RosterCap(q.Status[i].Text));
                    w.Write(q.Status[i].Warning);
                    WireFrame.End(w, row);
                }
                WriteRosterItems(w, q.Fuel);
                w.Write(q.Hours);
                WriteRosterTrips(w, q.Totals);
                WriteRosterTrips(w, q.Rows);
                return ms.ToArray();
            }
        }

        public static bool TryReadRosterReport(byte[] data, out WireRosterReport q)
        {
            q = new WireRosterReport();
            try
            {
                using (var ms = new MemoryStream(data))
                using (var r = new WireReader(ms))
                {
                    WireMessageKind kind;
                    if (!ReadHeader(r, out kind) || kind != WireMessageKind.RosterReportResult) return false;
                    var x = new WireRosterReport();
                    x.RosterId = r.ReadString();
                    x.WithHistory = r.ReadBoolean();
                    x.Ok = r.ReadBoolean();
                    x.Refusal = r.ReadString();
                    x.Status = new WireRosterStatusLine[RowCount(r, MaxRosterStatusLines)];
                    for (int i = 0; i < x.Status.Length; i++)
                    {
                        r.Enter();
                        x.Status[i].Text = r.ReadString();
                        x.Status[i].Warning = r.ReadBoolean();
                        r.Leave();
                    }
                    x.Fuel = ReadRosterItems(r);
                    x.Hours = r.ReadInt32();
                    x.Totals = ReadRosterTrips(r);
                    x.Rows = ReadRosterTrips(r);
                    q = x;
                    return true;
                }
            }
            catch { return false; }
        }

        private static int RowCount(WireReader r, int max)
        {
            int n = r.ReadInt32();
            if (n < 0 || n > max) throw new InvalidDataException("row count");
            return n;
        }

        private static void WriteRosterItems(BinaryWriter w, WireRosterItem[] items)
        {
            int n = items == null ? 0 : Math.Min(items.Length, MaxRosterTripItems);
            w.Write(n);
            for (int i = 0; i < n; i++)
            {
                int row = WireFrame.Begin(w);
                w.Write(RosterCap(items[i].Key));
                w.Write(items[i].Units);
                w.Write(items[i].Keep);
                WireFrame.End(w, row);
            }
        }

        private static WireRosterItem[] ReadRosterItems(WireReader r)
        {
            var items = new WireRosterItem[RowCount(r, MaxRosterTripItems)];
            for (int i = 0; i < items.Length; i++)
            {
                r.Enter();
                items[i].Key = r.ReadString();
                items[i].Units = r.ReadInt64();
                items[i].Keep = r.ReadInt64();
                r.Leave();
            }
            return items;
        }

        private static void WriteRosterTrips(BinaryWriter w, WireRosterTrip[] trips)
        {
            int n = trips == null ? 0 : Math.Min(trips.Length, MaxRosterTrips);
            w.Write(n);
            for (int i = 0; i < n; i++)
            {
                WireRosterTrip t = trips[i];
                int row = WireFrame.Begin(w);
                w.Write(t.HourUtcTicks);
                w.Write(RosterCap(t.Work));
                w.Write(RosterCap(t.Result));
                w.Write(t.Bad);
                w.Write(RosterCap(t.NodeId));
                w.Write(RosterCap(t.Place));
                w.Write(RosterCap(t.OtherTag));
                w.Write(t.Trips);
                w.Write(t.Ships);
                w.Write(t.Lost);
                WriteRosterItems(w, t.Items);
                w.Write(t.Value);
                w.Write(t.Cost);
                w.Write(t.GasLitres);
                w.Write(t.ReactorKg);
                w.Write(t.Rounds);
                w.Write(t.Fights);
                w.Write(t.Won);
                WireFrame.End(w, row);
            }
        }

        private static WireRosterTrip[] ReadRosterTrips(WireReader r)
        {
            var trips = new WireRosterTrip[RowCount(r, MaxRosterTrips)];
            for (int i = 0; i < trips.Length; i++)
            {
                r.Enter();
                var t = new WireRosterTrip();
                t.HourUtcTicks = r.ReadInt64();
                t.Work = r.ReadString();
                t.Result = r.ReadString();
                t.Bad = r.ReadBoolean();
                t.NodeId = r.ReadString();
                t.Place = r.ReadString();
                t.OtherTag = r.ReadString();
                t.Trips = r.ReadInt32();
                t.Ships = r.ReadInt32();
                t.Lost = r.ReadInt32();
                t.Items = ReadRosterItems(r);
                t.Value = r.ReadInt64();
                t.Cost = r.ReadInt64();
                t.GasLitres = r.ReadInt64();
                t.ReactorKg = r.ReadInt64();
                t.Rounds = r.ReadInt64();
                t.Fights = r.ReadInt32();
                t.Won = r.ReadInt32();
                r.Leave();
                trips[i] = t;
            }
            return trips;
        }

        /// <summary>Bound on one quote's component lines, per side.</summary>
        public const int MaxRosterSwapLines = 256;

        private static void WriteSwapLines(BinaryWriter w, WireRosterSwapLine[] lines)
        {
            int n = lines == null ? 0 : Math.Min(lines.Length, MaxRosterSwapLines);
            w.Write(n);
            for (int i = 0; i < n; i++)
            {
                int row = WireFrame.Begin(w);
                w.Write(RosterCap(lines[i].Key));
                w.Write(lines[i].PerShip);
                w.Write(lines[i].Total);
                w.Write(lines[i].Held);
                WireFrame.End(w, row);
            }
        }

        private static WireRosterSwapLine[] ReadSwapLines(WireReader r)
        {
            int n = r.ReadInt32();
            if (n < 0 || n > MaxRosterSwapLines) throw new InvalidDataException("swap lines");
            var lines = new WireRosterSwapLine[n];
            for (int i = 0; i < n; i++)
            {
                r.Enter();
                lines[i] = new WireRosterSwapLine
                {
                    Key = r.ReadString(), PerShip = r.ReadInt64(), Total = r.ReadInt64(), Held = r.ReadInt64(),
                };
                r.Leave();
            }
            return lines;
        }

        private static void WriteDesignStats(BinaryWriter w, WireBuildPrefab p)
        {
            int roles = p.Roles == null ? 0 : Math.Min(p.Roles.Length, MaxRolesPerBuildPrefab);
            w.Write(roles);
            for (int i = 0; i < roles; i++) w.Write(RosterCap(p.Roles[i]));
            w.Write(RosterCap(p.GridSize));
            w.Write(RosterCap(p.Propulsion));
            w.Write(p.CargoLiters);
            w.Write(p.Dps);
            w.Write(p.DrillYieldScore);
            w.Write(p.BomUnits);
            w.Write(p.CanFlyFromHere);
        }

        private static bool TryReadDesignStats(WireReader r, string prefabId, string label, out WireBuildPrefab p)
        {
            p = new WireBuildPrefab { PrefabId = prefabId, Label = label };
            int roles = r.ReadInt32();
            if (roles < 0 || roles > MaxRolesPerBuildPrefab) return false;
            p.Roles = new string[roles];
            for (int i = 0; i < roles; i++) p.Roles[i] = r.ReadString();
            p.GridSize = r.ReadString();
            p.Propulsion = r.ReadString();
            p.CargoLiters = r.ReadInt64();
            p.Dps = r.ReadDouble();
            p.DrillYieldScore = r.ReadDouble();
            p.BomUnits = r.ReadInt64();
            p.CanFlyFromHere = r.ReadBoolean();
            return true;
        }

        private static void WritePicks(BinaryWriter w, string[] picks)
        {
            int n = picks == null ? 0 : Math.Min(picks.Length, MaxWireRosterPicks);
            w.Write(n);
            for (int i = 0; i < n; i++) w.Write(RosterCap(picks[i]));
        }

        private static string[] ReadPicks(WireReader r)
        {
            int n = r.ReadInt32();
            if (n < 0 || n > MaxWireRosterPicks) throw new InvalidDataException("pick list");
            var picks = new string[n];
            for (int i = 0; i < n; i++) picks[i] = r.ReadString();
            return picks;
        }

        public static bool TryReadRosters(byte[] data, out WireRosters s)
        {
            s = new WireRosters();
            try
            {
                using (var ms = new MemoryStream(data))
                using (var r = new WireReader(ms))
                {
                    WireMessageKind kind;
                    if (!ReadHeader(r, out kind) || kind != WireMessageKind.RostersSnapshot) return false;
                    var x = new WireRosters();
                    x.Ok = r.ReadBoolean();
                    x.Reason = r.ReadString();
                    x.RosterCap = r.ReadInt32();

                    int rosters = r.ReadInt32();
                    if (rosters < 0 || rosters > MaxWireRosters) return false;
                    x.Rosters = new WireRoster[rosters];
                    for (int i = 0; i < rosters; i++)
                    {
                        r.Enter();
                        var e = new WireRoster();
                        e.Id = r.ReadString();
                        e.Name = r.ReadString();
                        e.Duty = r.ReadString();
                        e.Squadrons = r.ReadInt32();
                        e.HomeNodeId = r.ReadString();
                        e.HomeLabel = r.ReadString();
                        e.TargetNodeId = r.ReadString();
                        e.TargetLabel = r.ReadString();
                        e.Priority = r.ReadInt32();
                        int slots = r.ReadInt32();
                        if (slots < 0 || slots > MaxWireRosterSlots) return false;
                        e.Slots = new WireRosterSlot[slots];
                        for (int j = 0; j < slots; j++)
                            e.Slots[j] = new WireRosterSlot { PrefabId = r.ReadString(), Count = r.ReadInt32(), Have = r.ReadInt32() };
                        // Zero from a server that predates the fit fields: the record ends there.
                        int fits = r.ReadInt32();
                        if (fits == slots)
                            for (int j = 0; j < slots; j++)
                            {
                                e.Slots[j].Fit = r.ReadString();
                                e.Slots[j].FitText = r.ReadString();
                            }
                        // Absent from a server that predates the launchable loadout.
                        if (!r.AtEnd)
                        {
                            e.HasArmament = r.ReadBoolean();
                            if (e.HasArmament)
                            {
                                e.ArmShips = r.ReadInt32();
                                e.Armable = r.ReadInt32();
                                e.ArmShortKey = r.ReadString();
                                e.ArmNeeded = r.ReadInt64();
                                e.ArmHeld = r.ReadInt64();
                            }
                        }
                        // Zero from a server that predates the swaps.
                        int swaps = r.ReadInt32();
                        if (swaps < 0 || swaps > MaxWireRosterSlots) return false;
                        e.Swaps = new WireRosterSwap[swaps];
                        for (int j = 0; j < swaps; j++) e.Swaps[j] = ReadRosterSwap(r);
                        r.Leave();
                        x.Rosters[i] = e;
                    }

                    int hulls = r.ReadInt32();
                    if (hulls < 0 || hulls > MaxWireHulls) return false;
                    x.Hulls = new WireHull[hulls];
                    for (int i = 0; i < hulls; i++)
                    {
                        r.Enter();
                        var h = new WireHull();
                        h.Id = r.ReadString();
                        h.Name = r.ReadString();
                        h.PrefabId = r.ReadString();
                        h.State = r.ReadString();
                        h.Where = r.ReadString();
                        h.WhereLabel = r.ReadString();
                        h.RosterId = r.ReadString();
                        h.Manual = r.ReadBoolean();
                        r.Leave();
                        x.Hulls[i] = h;
                    }

                    x.Designs = ReadPicks(r);

                    int stations = r.ReadInt32();
                    if (stations < 0 || stations > MaxWireRosterPicks) return false;
                    x.Stations = new WireRosterStation[stations];
                    for (int i = 0; i < stations; i++)
                    {
                        r.Enter();
                        x.Stations[i] = new WireRosterStation
                        {
                            Id = r.ReadString(), Label = r.ReadString(),
                            X = r.ReadDouble(), Y = r.ReadDouble(), Z = r.ReadDouble(),
                        };
                        r.Leave();
                    }

                    var infos = new List<WireRosterDesign>();
                    if (!TryReadDesignInfo(r, infos, false)) return false;
                    // Empty from a server that predates it.
                    if (!TryReadDesignInfo(r, infos, true)) return false;
                    x.DesignInfo = infos.ToArray();
                    s = x;
                    return true;
                }
            }
            catch { return false; }
        }

        public static byte[] WriteRosterCommandRequest(IList<string> tokens)
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms, Encoding.UTF8))
            {
                WriteHeader(w, WireMessageKind.RosterCommandRequest);
                int n = tokens == null ? 0 : Math.Min(tokens.Count, MaxRosterCommandTokens);
                w.Write(n);
                for (int i = 0; i < n; i++) w.Write(RosterCap(tokens[i]));
                return ms.ToArray();
            }
        }

        public static bool TryReadRosterCommandRequest(byte[] data, out string[] tokens)
        {
            tokens = null;
            try
            {
                using (var ms = new MemoryStream(data))
                using (var r = new WireReader(ms))
                {
                    WireMessageKind kind;
                    if (!ReadHeader(r, out kind) || kind != WireMessageKind.RosterCommandRequest) return false;
                    int n = r.ReadInt32();
                    if (n < 0 || n > MaxRosterCommandTokens) return false;
                    var t = new string[n];
                    for (int i = 0; i < n; i++) t[i] = r.ReadString();
                    tokens = t;
                    return true;
                }
            }
            catch { return false; }
        }

        public static byte[] WriteRosterCommandResult(WireRosterCommandResult res)
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms, Encoding.UTF8))
            {
                WriteHeader(w, WireMessageKind.RosterCommandResult);
                w.Write(res.Ok);
                w.Write(RosterCap(res.Text));
                w.Write(RosterCap(res.RosterId));
                return ms.ToArray();
            }
        }

        public static bool TryReadRosterCommandResult(byte[] data, out WireRosterCommandResult res)
        {
            res = new WireRosterCommandResult();
            try
            {
                using (var ms = new MemoryStream(data))
                using (var r = new WireReader(ms))
                {
                    WireMessageKind kind;
                    if (!ReadHeader(r, out kind) || kind != WireMessageKind.RosterCommandResult) return false;
                    res.Ok = r.ReadBoolean();
                    res.Text = r.ReadString();
                    res.RosterId = r.ReadString();
                    return true;
                }
            }
            catch { return false; }
        }

        /// <summary>Bound on designs in one fit request or result.</summary>
        public const int MaxRosterFitDesigns = 16;

        public static byte[] WriteRosterFitRequest(string homeNodeId, IList<string> prefabIds)
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms, Encoding.UTF8))
            {
                WriteHeader(w, WireMessageKind.RosterFitRequest);
                w.Write(RosterCap(homeNodeId));
                int n = prefabIds == null ? 0 : Math.Min(prefabIds.Count, MaxRosterFitDesigns);
                w.Write(n);
                for (int i = 0; i < n; i++) w.Write(RosterCap(prefabIds[i]));
                return ms.ToArray();
            }
        }

        public static bool TryReadRosterFitRequest(byte[] data, out string homeNodeId, out string[] prefabIds)
        {
            homeNodeId = null;
            prefabIds = null;
            try
            {
                using (var ms = new MemoryStream(data))
                using (var r = new WireReader(ms))
                {
                    WireMessageKind kind;
                    if (!ReadHeader(r, out kind) || kind != WireMessageKind.RosterFitRequest) return false;
                    string home = r.ReadString();
                    int n = r.ReadInt32();
                    if (n < 0 || n > MaxRosterFitDesigns) return false;
                    var ids = new string[n];
                    for (int i = 0; i < n; i++) ids[i] = r.ReadString();
                    homeNodeId = home;
                    prefabIds = ids;
                    return true;
                }
            }
            catch { return false; }
        }

        public static byte[] WriteRosterFitResult(string homeNodeId, IList<WireRosterFit> fits)
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms, Encoding.UTF8))
            {
                WriteHeader(w, WireMessageKind.RosterFitResult);
                w.Write(RosterCap(homeNodeId));
                int n = fits == null ? 0 : Math.Min(fits.Count, MaxRosterFitDesigns);
                w.Write(n);
                for (int i = 0; i < n; i++)
                {
                    int row = WireFrame.Begin(w);
                    WireRosterFit f = fits[i];
                    w.Write(RosterCap(f.PrefabId));
                    w.Write(f.Deposits);
                    w.Write(f.Reachable);
                    w.Write(f.MedianLoadPercent);
                    w.Write(RosterCap(f.Fit));
                    w.Write(RosterCap(f.FitText));
                    WireFrame.End(w, row);
                }
                return ms.ToArray();
            }
        }

        public static bool TryReadRosterFitResult(byte[] data, out string homeNodeId, out WireRosterFit[] fits)
        {
            homeNodeId = null;
            fits = null;
            try
            {
                using (var ms = new MemoryStream(data))
                using (var r = new WireReader(ms))
                {
                    WireMessageKind kind;
                    if (!ReadHeader(r, out kind) || kind != WireMessageKind.RosterFitResult) return false;
                    string home = r.ReadString();
                    int n = r.ReadInt32();
                    if (n < 0 || n > MaxRosterFitDesigns) return false;
                    var list = new WireRosterFit[n];
                    for (int i = 0; i < n; i++)
                    {
                        r.Enter();
                        list[i] = new WireRosterFit
                        {
                            PrefabId = r.ReadString(), Deposits = r.ReadInt32(), Reachable = r.ReadInt32(),
                            MedianLoadPercent = r.ReadInt32(), Fit = r.ReadString(), FitText = r.ReadString(),
                        };
                        r.Leave();
                    }
                    homeNodeId = home;
                    fits = list;
                    return true;
                }
            }
            catch { return false; }
        }
    }
}
