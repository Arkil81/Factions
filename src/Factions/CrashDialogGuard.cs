using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Text;
using HarmonyLib;
using NLog;

namespace Factions
{
    /// <summary>
    /// Removes the modal dialog from Torch's fatal-exception handler. With <c>RestartOnCrash</c> false,
    /// <c>Torch.Server.Initializer.HandleException</c> logs, writes the minidump, then calls
    /// <c>MessageBox.Show</c> before <c>Process.Kill()</c>. A server run by a host panel such as AMP has nobody to
    /// dismiss it, so the crashed process stays alive and is not restarted until the panel's next scheduled
    /// restart (Main, 2026-12-18: 00:31Z to 08:26Z, FAC-698). Without the dialog the process exits after the
    /// dump and the host's crash handling sees it.
    /// The call is replaced by popping its arguments and pushing <c>MessageBoxResult.OK</c>; nothing else in the
    /// handler changes.
    /// </summary>
    internal static class CrashDialogGuard
    {
        private static readonly Logger Log = LogManager.GetCurrentClassLogger();
        private static int _matched;
        private static string _calls;

        internal static void TryPatch(Harmony harmony)
        {
            if (harmony == null) return;
            try
            {
                Type initializer = AccessTools.TypeByName("Torch.Server.Initializer");
                MethodInfo target = initializer == null ? null : AccessTools.Method(initializer, "HandleException");
                if (target == null)
                {
                    Log.Error("Crash dialog guard: Torch.Server.Initializer.HandleException did not resolve; a fatal crash still waits on a dialog.");
                    return;
                }
                _matched = 0;
                _calls = null;
                harmony.Patch(target, transpiler: new HarmonyMethod(typeof(CrashDialogGuard).GetMethod("Transpiler",
                    BindingFlags.NonPublic | BindingFlags.Static)));
                if (_matched == 1)
                    Log.Info("Crash dialog guard: bound.");
                else
                    Log.Error("Crash dialog guard: matched " + _matched + " MessageBox.Show calls (expected 1); handler left unchanged, a fatal crash still waits on a dialog. Calls: " + _calls);
            }
            catch (Exception ex)
            {
                Log.Error("Crash dialog guard: could not patch Initializer.HandleException: " + ex.Message);
            }
        }

        private static bool IsMessageBoxShow(CodeInstruction ci, out MethodInfo method)
        {
            method = ci.operand as MethodInfo;
            return (ci.opcode == OpCodes.Call || ci.opcode == OpCodes.Callvirt)
                   && method != null && method.IsStatic && method.Name == "Show"
                   && method.DeclaringType != null && method.DeclaringType.FullName == "System.Windows.MessageBox";
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            List<CodeInstruction> original = new List<CodeInstruction>(instructions);
            List<CodeInstruction> patched = new List<CodeInstruction>(original.Count + 8);
            StringBuilder calls = new StringBuilder();
            int matched = 0;
            foreach (CodeInstruction ci in original)
            {
                MethodInfo show;
                if (IsMessageBoxShow(ci, out show))
                {
                    matched++;
                    int args = show.GetParameters().Length;
                    for (int i = 0; i < args; i++)
                    {
                        CodeInstruction pop = new CodeInstruction(OpCodes.Pop);
                        if (i == 0) { pop.labels.AddRange(ci.labels); pop.blocks.AddRange(ci.blocks); }
                        patched.Add(pop);
                    }
                    if (show.ReturnType != typeof(void)) patched.Add(new CodeInstruction(OpCodes.Ldc_I4_1));
                    continue;
                }
                MethodBase called = ci.operand as MethodBase;
                if (called != null && (ci.opcode == OpCodes.Call || ci.opcode == OpCodes.Callvirt))
                    calls.Append(called.DeclaringType != null ? called.DeclaringType.Name : "?").Append('.').Append(called.Name).Append(' ');
                patched.Add(ci);
            }
            _matched = matched;
            _calls = calls.ToString().TrimEnd();
            return matched == 1 ? patched : original;
        }
    }
}
