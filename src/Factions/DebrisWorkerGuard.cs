using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using NLog;
using VRage;
using VRage.ModAPI;

namespace Factions
{
    /// <summary>
    /// Clears a debris worker's entity-creation state when SE's debris job throws.
    /// <c>MyDebris.MyCreateDebrisWork.DoWork</c> sets <c>MyEntityIdentifier.InEntityCreationBlock</c>, fills the
    /// worker thread's private entity list, and clears both at its end with no <c>finally</c>. ParallelTasks
    /// catches and logs the exception, so a throw leaves debris in that thread's list. The next forageable job on
    /// the same thread reuses the list, takes the debris with its own entities, and the main-thread callback's
    /// cast to <c>MyForageableEntity</c> kills the process. The throw itself is a race on
    /// <c>MyDebris.m_debrisModelIndex</c> between the main thread and a worker (Main, 2026-12-18, FAC-698).
    /// The finalizer does what the job's own last two lines would have done and rethrows, so the exception is
    /// still logged as before.
    /// </summary>
    internal static class DebrisWorkerGuard
    {
        private static readonly Logger Log = LogManager.GetCurrentClassLogger();
        private static FieldInfo _perThreadData;
        private static FieldInfo _mainData;

        internal static void TryPatch(Harmony harmony)
        {
            if (harmony == null) return;
            try
            {
                Type debris = AccessTools.TypeByName("Sandbox.Game.Entities.Debris.MyDebris");
                Type work = debris == null ? null : AccessTools.Inner(debris, "MyCreateDebrisWork");
                MethodInfo target = work == null ? null : AccessTools.Method(work, "DoWork");
                _perThreadData = AccessTools.Field(typeof(MyEntityIdentifier), "m_perThreadData");
                _mainData = AccessTools.Field(typeof(MyEntityIdentifier), "m_mainData");
                if (target == null || _perThreadData == null || _mainData == null)
                {
                    Log.Error("Debris worker guard: did not resolve (DoWork=" + (target != null) + " perThread=" + (_perThreadData != null)
                              + " main=" + (_mainData != null) + "); a throw in debris creation can still crash a later forageable spawn.");
                    return;
                }
                harmony.Patch(target, finalizer: new HarmonyMethod(typeof(DebrisWorkerGuard).GetMethod("Finalizer",
                    BindingFlags.NonPublic | BindingFlags.Static)));
                Log.Info("Debris worker guard: bound.");
            }
            catch (Exception ex)
            {
                Log.Error("Debris worker guard: could not patch MyCreateDebrisWork.DoWork: " + ex.Message);
            }
        }

        // Runs on a ParallelTasks worker thread.
        private static Exception Finalizer(Exception __exception)
        {
            if (__exception == null) return null;
            try
            {
                // [ThreadStatic]: GetValue reads this worker's own list. A thread with none, or one still pointing at
                // the shared main list, is left alone: clearing the main list would drop every entity id.
                object perThread = _perThreadData.GetValue(null);
                int cleared = -1;
                if (perThread != null && !ReferenceEquals(perThread, _mainData.GetValue(null)))
                {
                    List<IMyEntity> leaked = new List<IMyEntity>();
                    MyEntityIdentifier.GetPerThreadEntities(leaked);
                    cleared = leaked.Count;
                    MyEntityIdentifier.ClearPerThreadEntities();
                }
                MyEntityIdentifier.InEntityCreationBlock = false;
                Log.Warn("Debris worker guard: " + __exception.GetType().Name + " in debris creation; "
                         + (cleared < 0 ? "no worker creation list to clear." : "cleared " + cleared + " entities from the worker's creation list."));
            }
            catch (Exception ex)
            {
                Log.Error("Debris worker guard: cleanup threw: " + ex.Message);
            }
            return __exception;
        }
    }
}
