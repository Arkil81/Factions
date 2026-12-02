using Sandbox.Game.World;   // MySession

namespace Factions
{
    /// <summary>The world's own distance settings, read from the session so Factions and SE agree
    /// about how far "near" is.</summary>
    internal static class SessionRanges
    {
        private const double DefaultSyncDistanceM = 3000.0;

        /// <summary>SE's <c>SyncDistance</c>, metres; 3,000 when the session cannot be read.</summary>
        internal static double SyncDistanceM()
        {
            try
            {
                double v = MySession.Static.Settings.SyncDistance;
                return v > 0 ? v : DefaultSyncDistanceM;
            }
            catch { return DefaultSyncDistanceM; }
        }
    }
}
