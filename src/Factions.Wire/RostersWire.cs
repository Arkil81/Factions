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
        /// <summary>Label and origin of each entry in <see cref="Designs"/>. Appended at the message end.</summary>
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

                int infos = s.DesignInfo == null ? 0 : Math.Min(s.DesignInfo.Length, MaxWireRosterPicks);
                w.Write(infos);
                for (int i = 0; i < infos; i++)
                {
                    int row = WireFrame.Begin(w);
                    WireRosterDesign d = s.DesignInfo[i];
                    w.Write(RosterCap(d.PrefabId));
                    w.Write(RosterCap(d.Label));
                    w.Write(d.Own);
                    // Appended: the hull's stats, so an older reader stops before them.
                    w.Write(d.HasStats);
                    if (d.HasStats) WriteDesignStats(w, d.Stats);
                    WireFrame.End(w, row);
                }
                return ms.ToArray();
            }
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

                    int infos = r.ReadInt32();
                    if (infos < 0 || infos > MaxWireRosterPicks) return false;
                    x.DesignInfo = new WireRosterDesign[infos];
                    for (int i = 0; i < infos; i++)
                    {
                        r.Enter();
                        var d = new WireRosterDesign { PrefabId = r.ReadString(), Label = r.ReadString(), Own = r.ReadBoolean() };
                        // A record from a server that predates the stats ends here, and reads false.
                        d.HasStats = r.ReadBoolean();
                        if (d.HasStats && !TryReadDesignStats(r, d.PrefabId, d.Label, out d.Stats)) return false;
                        x.DesignInfo[i] = d;
                        r.Leave();
                    }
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
