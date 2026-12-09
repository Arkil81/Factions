using System;
using System.Collections.Generic;

namespace Factions.Core
{
    /// <summary>
    /// What the desk reads between two steps, collected by the caller from the places that clear it.
    ///
    /// <para><see cref="WorldModel.PendingEvents"/> is drained into the faction rings by
    /// <see cref="FactionEventLog.Drain"/>, which clears it; the host drains every frame while the desk
    /// steps on the global pass. So the caller copies the pending list in with
    /// <see cref="CapturePending"/> immediately before each drain, and passes
    /// <see cref="OnResurgence"/> and <see cref="OnConquered"/> as (or from) the callbacks of
    /// <see cref="FactionLifecycle.Step"/>. <see cref="NewsDesk.Step"/> consumes and clears it.</para>
    ///
    /// <para>Bounded: past <see cref="Cap"/> entries of one list the oldest is dropped, so a desk that
    /// is never stepped cannot grow it without limit.</para>
    /// </summary>
    public sealed class NewsInputs
    {
        public const int Cap = 2048;

        public readonly List<FactionEvent> Events = new List<FactionEvent>();
        public readonly List<ResurgenceEvent> Resurgence = new List<ResurgenceEvent>();
        public readonly List<string> Conquered = new List<string>();

        /// <summary>Copies whatever <paramref name="world"/> has pending. Call before
        /// <see cref="FactionEventLog.Drain"/>; reads only.</summary>
        public void CapturePending(WorldModel world)
        {
            if (world == null) return;
            IList<FactionEvent> pending = world.PendingEvents;
            for (int i = 0; i < pending.Count; i++) AddEvent(pending[i]);
        }

        public void AddEvent(FactionEvent e)
        {
            Events.Add(e);
            if (Events.Count > Cap) Events.RemoveAt(0);
        }

        /// <summary>Usable directly as <see cref="FactionLifecycle.Step"/>'s <c>onResurgence</c>.</summary>
        public void OnResurgence(ResurgenceEvent e)
        {
            if (e == null) return;
            Resurgence.Add(e);
            if (Resurgence.Count > Cap) Resurgence.RemoveAt(0);
        }

        /// <summary>Usable directly as <see cref="FactionLifecycle.Step"/>'s <c>onConquered</c>.</summary>
        public void OnConquered(string tag)
        {
            if (string.IsNullOrEmpty(tag)) return;
            Conquered.Add(tag);
            if (Conquered.Count > Cap) Conquered.RemoveAt(0);
        }

        public bool IsEmpty { get { return Events.Count == 0 && Resurgence.Count == 0 && Conquered.Count == 0; } }

        public void Clear()
        {
            Events.Clear();
            Resurgence.Clear();
            Conquered.Clear();
        }
    }
}
