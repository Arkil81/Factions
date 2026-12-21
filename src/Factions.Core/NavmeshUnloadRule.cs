namespace Factions.Core
{
    /// <summary>
    /// When the navmesh unload guard holds a planet navmesh manager instead of letting it unload
    /// (FAC-711).
    ///
    /// <para>SE's <c>MyNavmeshManager.CheckManagerHeartbeat</c> unloads a manager once
    /// <see cref="HeartbeatTicks"/> ticks pass with no path request. <c>UnloadData</c> then calls
    /// <c>Wait()</c>, with no timeout, on the game thread, for the tile build it last started on a
    /// worker. If that build runs long, the game thread waits with it. On production Main that froze the
    /// server until Torch's watchdog killed it, 5 times in 7 days (2026-12-14..20). Through each freeze
    /// one core stayed busy, so the build was running, not deadlocked.</para>
    ///
    /// <para>The guard holds the manager alive while its tile is still building and lets the
    /// unload go ahead once the tile finishes. A path request that arrives in the meantime
    /// resets the heartbeat and ends the hold, as it would for any live manager.</para>
    /// </summary>
    public static class NavmeshUnloadRule
    {
        /// <summary>SE 1.211.017's idle limit in <c>CheckManagerHeartbeat</c>: alive while
        /// <c>ticksAfterLastPathRequest &lt; 5000</c>, counted after the increment. If SE changes it,
        /// the guard holds early (harmless, while a tile is building) or never fires (vanilla).</summary>
        public const int HeartbeatTicks = 5000;

        public enum Verdict
        {
            /// <summary>Not expiring this tick; vanilla runs.</summary>
            Run,
            /// <summary>Expiring and the tile is done: vanilla unloads, and its wait returns at once.</summary>
            Unload,
            /// <summary>Expiring with a tile still building: skip this tick and keep the manager.</summary>
            Hold,
        }

        /// <param name="alive">The manager's <c>m_isManagerAlive</c>.</param>
        /// <param name="ticksIdle">Its <c>m_ticksAfterLastPathRequest</c> before this tick's increment.</param>
        /// <param name="tileComplete">Whether its <c>m_currentGenerationTask</c> has completed (true for a
        /// manager that never started one).</param>
        public static Verdict Decide(bool alive, int ticksIdle, bool tileComplete)
        {
            if (!alive) return Verdict.Run;
            if (ticksIdle + 1 < HeartbeatTicks) return Verdict.Run;
            return tileComplete ? Verdict.Unload : Verdict.Hold;
        }
    }
}
