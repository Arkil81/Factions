using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Sandbox.Engine.Networking;
using VRage.Game;
using VRage.GameServices;

namespace Factions
{
    /// <summary>
    /// Who published a workshop item, asked of Steam by the server itself, so a blueprint's author is
    /// the workshop entry's word rather than the uploading client's (FAC-438).
    ///
    /// <para><b>Worker thread only.</b> <see cref="MyWorkshop.GetItemsBlockingUGC"/> waits, without a
    /// timeout, on a Steam callback that the game update pumps; called on the game thread it would
    /// never return. It is run here on its own task and waited for up to a bound, and only one runs at
    /// a time: a query Steam never answers keeps its thread, and a second would keep another.</para>
    ///
    /// <para>A private or friends-only item is not returned to the server, so it reads as not
    /// found.</para>
    /// </summary>
    internal static class WorkshopAuthorLookup
    {
        public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

        private static readonly object Gate = new object();
        private static Task _inFlight;

        /// <summary>True with the item's owner and title when Steam answered for it. False when it did
        /// not answer in time, a previous query is still waiting, or the item is not visible to the
        /// server.</summary>
        public static bool TryLookup(ulong workshopId, out ulong ownerSteamId, out string title)
        {
            ownerSteamId = 0;
            title = null;
            if (workshopId == 0) return false;

            var results = new List<MyWorkshopItem>();
            Task query;
            lock (Gate)
            {
                if (_inFlight != null && !_inFlight.IsCompleted) return false;
                query = Task.Run(() =>
                {
                    string service = MyGameService.GetDefaultUGC().ServiceName;
                    MyWorkshop.GetItemsBlockingUGC(new List<WorkshopId> { new WorkshopId(workshopId, service) }, results);
                });
                _inFlight = query;
            }

            try
            {
                if (!query.Wait(Timeout)) return false;
            }
            catch (AggregateException ex)
            {
                FactionsPlugin.Log.Warn(ex.InnerException ?? ex, "Workshop lookup of " + workshopId + " failed.");
                return false;
            }

            foreach (MyWorkshopItem item in results)
            {
                if (item == null || item.Id != workshopId) continue;
                ownerSteamId = item.OwnerId;
                title = item.Title;
                return ownerSteamId != 0;
            }
            return false;
        }
    }
}
