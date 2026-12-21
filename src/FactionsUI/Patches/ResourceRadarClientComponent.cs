using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using Factions;
using HarmonyLib;
using Sandbox.ModAPI;
using VRage.Game.Components;
using VRage.ModAPI;

namespace FactionsUI.Patches;

/// <summary>
/// Fixes three client-side defects in Resource Radar (Workshop 3749868699) that made its 360 pings look
/// broken in multiplayer (FAC-717; the server half is the host's ResourceRadarPatch and routing):
///
/// <list type="number">
/// <item><b>Results filed under the wrong cockpit.</b> The client stores every result under
/// <c>UnifiedRadarLocalState.ActiveTerminalBlockId</c>, the last [rr] cockpit opened in the terminal, not
/// under the cockpit the packet names. It is cleared before each packet is read, so the packet's id is
/// used.</item>
/// <item><b>No SCANNING on an MP client.</b> The screens show SCANNING while the ping's id is in the
/// mod's request set, which only the server fills. The id is added when the client sends the request,
/// and taken out again by the mod when the result arrives, or here after
/// <see cref="RadarClientPings.Expiry"/> with an empty result, as the mod's server does on its own timeout.</item>
/// <item><b>A 360 screen only works on the cockpit whose hotbar fired.</b> The four 360 screens read
/// results under their own block's id; every other screen of the mod reads them under the grid's
/// master cockpit. The 360 screens and the ping requests both use the master cockpit here.</item>
/// </list>
///
/// Only on a multiplayer client: on a host or in single player the mod's own paths are left alone. The
/// mod is compiled per session, so the patch binds in <see cref="BeforeStart"/>. Fails open: a member that
/// does not resolve leaves that fix out, and anything thrown at run time switches all three off.
/// </summary>
[MySessionComponentDescriptor(MyUpdateOrder.AfterSimulation)]
public class ResourceRadarClientComponent : MySessionComponentBase
{
    private const string Ns = "ResourceRadar.";
    private static readonly string[] ScreenTypes =
        { "RadarSearchSonar360App", "RadarSearchSonar360SpaceApp", "RadarSearchContainer360App", "RadarSearchGrid360App" };
    private static readonly string[] RequestSets =
        { "RealTimePingRequests", "RealTimeSpacePingRequests", "RealTimeContainerPingRequests", "RealTimeGridPingRequests" };
    private static readonly string[] ResultLogs =
        { "CockpitSonarLogs", "CockpitSpaceSonarLogs", "CockpitContainer360Logs", "CockpitGrid360Logs" };

    private static Harmony _harmony;
    private static Assembly _bound;
    private static volatile bool _disabled;
    private static FieldInfo _activeTerminal;
    private static PropertyInfo _lock;
    private static MethodInfo _resolve;
    private static FieldInfo _master;
    private static readonly HashSet<long>[] _sets = new HashSet<long>[RadarClientPings.Kinds];
    private static readonly IDictionary[] _logs = new IDictionary[RadarClientPings.Kinds];
    private static readonly Type[] _logItem = new Type[RadarClientPings.Kinds];
    private static readonly Dictionary<Type, FieldInfo> _parents = new Dictionary<Type, FieldInfo>();
    private static readonly RadarClientPings _pings = new RadarClientPings();
    private static readonly List<KeyValuePair<int, long>> _expired = new List<KeyValuePair<int, long>>();
    private int _frame;

    public override void BeforeStart()
    {
        try
        {
            if (MyAPIGateway.Session == null || MyAPIGateway.Session.IsServer) return;
            string line = TryPatch();
            if (line != null) Plugin.Log(line);
        }
        catch (Exception ex)
        {
            _disabled = true;
            Plugin.Log("Resource Radar client fixes not applied: " + ex);
        }
    }

    public override void UpdateAfterSimulation()
    {
        if (_bound == null || _disabled || ++_frame % 60 != 0) return;
        try { Expire(DateTime.UtcNow); }
        catch (Exception ex) { Fail(ex); }
    }

    protected override void UnloadData()
    {
        try { _harmony?.UnpatchAll(_harmony.Id); } catch (Exception) { }
        _bound = null;
        _pings.Clear();
        _parents.Clear();
        for (int k = 0; k < RadarClientPings.Kinds; k++) { _sets[k] = null; _logs[k] = null; _logItem[k] = null; }
        _activeTerminal = null; _lock = null; _resolve = null; _master = null;
    }

    /// <summary>Binds and patches the loaded mod. Null when the mod is not loaded.</summary>
    private static string TryPatch()
    {
        Assembly asm = null;
        Type state = null;
        foreach (Assembly a in AppDomain.CurrentDomain.GetAssemblies())
        {
            Type t;
            try { t = a.GetType(Ns + "UnifiedRadarLocalState", false); }
            catch (Exception) { continue; }
            if (t == null) continue;
            asm = a; state = t;
        }
        if (asm == null) return null;
        if (asm == _bound) return null;

        _disabled = false;
        _harmony ??= new Harmony("FactionsUI.ResourceRadar");
        var missing = new List<string>();
        int fixes = 0;
        Type net = asm.GetType(Ns + "UnifiedRadarNetworkManager", false);
        Type engine = asm.GetType(Ns + "UnifiedScanningEngine", false);
        Type appBase = asm.GetType(Ns + "UnifiedAppScriptBase", false);
        const BindingFlags S = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
        const BindingFlags I = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;

        _activeTerminal = state.GetField("ActiveTerminalBlockId", S);
        _lock = state.GetProperty("GlobalThreadLock", S);
        for (int k = 0; k < RadarClientPings.Kinds; k++)
        {
            _sets[k] = state.GetField(RequestSets[k], S)?.GetValue(null) as HashSet<long>;
            _logs[k] = state.GetField(ResultLogs[k], S)?.GetValue(null) as IDictionary;
            Type dt = _logs[k]?.GetType();
            _logItem[k] = dt != null && dt.IsGenericType ? dt.GetGenericArguments()[1] : null;
            if (_sets[k] == null) missing.Add(RequestSets[k]);
            if (_logs[k] == null || _logItem[k] == null) missing.Add(ResultLogs[k]);
        }
        if (_lock == null) missing.Add("GlobalThreadLock");

        // 1. The packet's own cockpit.
        MethodInfo receive = net?.GetMethod("ReceiveNetworkPacket", S);
        if (receive != null && _activeTerminal != null)
        {
            _harmony.Patch(receive, prefix: new HarmonyMethod(typeof(ResourceRadarClientComponent), nameof(ReceivePrefix)));
            fixes++;
        }
        else missing.Add("ReceiveNetworkPacket/ActiveTerminalBlockId");

        // 2 and 3, the request half: keyed on the master cockpit, and recorded as in flight.
        _resolve = engine?.GetMethod("ResolveGridCockpit", S);
        MethodInfo send = net?.GetMethod("TransmitHeartbeatToServer", S);
        bool sendOk = send != null && _resolve != null && _lock != null && Array.TrueForAll(_sets, s => s != null)
                      && Array.TrueForAll(_logs, l => l != null);
        if (sendOk)
        {
            _harmony.Patch(send, prefix: new HarmonyMethod(typeof(ResourceRadarClientComponent), nameof(SendPrefix)));
            fixes++;
        }
        else missing.Add("TransmitHeartbeatToServer/ResolveGridCockpit");

        // 3, the screen half.
        _master = appBase?.GetField("_cachedMasterCockpitId", I);
        int screens = 0;
        if (_master != null)
        {
            var transpiler = new HarmonyMethod(typeof(ResourceRadarClientComponent), nameof(ScreenTranspiler));
            foreach (string name in ScreenTypes)
            {
                Type app = asm.GetType(Ns + name, false);
                FieldInfo parent = app?.GetField("_parentBlock", I);
                if (parent == null) { missing.Add(name); continue; }
                _parents[app] = parent;
                foreach (MethodInfo m in app.GetMethods(I | BindingFlags.DeclaredOnly))
                    if (!m.IsAbstract && Uses(m, parent)) _harmony.Patch(m, transpiler: transpiler);
                screens++;
            }
            if (screens == ScreenTypes.Length) fixes++;
        }
        else missing.Add("_cachedMasterCockpitId");

        _bound = asm;
        return "Resource Radar client fixes: " + fixes + " of 3 bound, " + screens + " of 4 ping screens"
               + (missing.Count > 0 ? " (missing: " + string.Join(", ", missing) + ")" : "") + ".";
    }

    private static bool Uses(MethodInfo m, FieldInfo parent)
    {
        try
        {
            foreach (KeyValuePair<OpCode, object> ins in PatchProcessor.ReadMethodBody(m))
                if (ins.Key == OpCodes.Ldfld && SameField(ins.Value as FieldInfo, parent)) return true;
        }
        catch (Exception) { }
        return false;
    }

    private static bool SameField(FieldInfo a, FieldInfo b)
        => a != null && b != null && a.MetadataToken == b.MetadataToken && a.Module == b.Module;

    private static void ReceivePrefix()
    {
        if (_disabled) return;
        try
        {
            if (MyAPIGateway.Session != null && !MyAPIGateway.Session.IsServer) _activeTerminal.SetValue(null, 0L);
        }
        catch (Exception ex) { Fail(ex); }
    }

    private static void SendPrefix(ref long blockId, string prefix)
    {
        if (_disabled) return;
        try
        {
            int kind = RadarClientPings.KindOf(prefix);
            if (kind < 0 || MyAPIGateway.Session == null || MyAPIGateway.Session.IsServer) return;
            var block = MyAPIGateway.Entities?.GetEntityById(blockId) as IMyTerminalBlock;
            if (block != null && _resolve.Invoke(null, new object[] { block }) is IMyEntity master && master.EntityId != 0)
                blockId = master.EntityId;
            lock (_lock.GetValue(null))
            {
                _sets[kind].Add(blockId);
                _pings.Sent(kind, blockId, DateTime.UtcNow);
            }
        }
        catch (Exception ex) { Fail(ex); }
    }

    /// <summary>Replaces each <c>_parentBlock.EntityId</c> in a 360 screen's methods with <see cref="ScreenId"/>.</summary>
    private static IEnumerable<CodeInstruction> ScreenTranspiler(IEnumerable<CodeInstruction> body, MethodBase original)
    {
        var code = new List<CodeInstruction>(body);
        FieldInfo parent;
        if (!_parents.TryGetValue(original.DeclaringType, out parent)) return code;
        MethodInfo screenId = AccessTools.Method(typeof(ResourceRadarClientComponent), nameof(ScreenId));
        for (int i = 0; i + 1 < code.Count; i++)
        {
            if (code[i].opcode != OpCodes.Ldfld || !SameField(code[i].operand as FieldInfo, parent)) continue;
            var next = code[i + 1];
            if ((next.opcode != OpCodes.Callvirt && next.opcode != OpCodes.Call)
                || !(next.operand is MethodInfo getter) || getter.Name != "get_EntityId") continue;
            code[i] = new CodeInstruction(OpCodes.Call, screenId) { labels = code[i].labels, blocks = code[i].blocks };
            code[i + 1] = new CodeInstruction(OpCodes.Nop) { labels = next.labels, blocks = next.blocks };
        }
        return code;
    }

    /// <summary>The id a 360 screen files and reads its ping under: the grid's master cockpit on an MP
    /// client, its own block anywhere else.</summary>
    private static long ScreenId(object app)
    {
        FieldInfo parent;
        long own = 0;
        if (_parents.TryGetValue(app.GetType(), out parent) && parent.GetValue(app) is IMyEntity e) own = e.EntityId;
        if (_disabled || MyAPIGateway.Session == null || MyAPIGateway.Session.IsServer) return own;
        try
        {
            long master = (long)_master.GetValue(app);
            return master != 0 ? master : own;
        }
        catch (Exception ex) { Fail(ex); return own; }
    }

    private static void Expire(DateTime utc)
    {
        object gate = _lock.GetValue(null);
        lock (gate)
        {
            if (_pings.Count == 0) return;
            _expired.Clear();
            _pings.TakeExpired(utc, _expired);
            foreach (KeyValuePair<int, long> p in _expired)
            {
                if (!_sets[p.Key].Remove(p.Value)) continue;
                _logs[p.Key][p.Value] = Activator.CreateInstance(_logItem[p.Key]);
                Plugin.Log("Resource Radar: no answer to a 360 ping for " + p.Value + " in "
                           + RadarClientPings.Expiry.TotalSeconds + " s; the screen shows it as empty.");
            }
        }
    }

    private static void Fail(Exception ex)
    {
        if (_disabled) return;
        _disabled = true;
        Plugin.Log("Resource Radar client fixes switched off for this session: " + ex);
    }
}
