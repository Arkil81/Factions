using System;
using FactionsUI.Events;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>The Events tab's "new since your last visit" mark (FAC-574, audit KM-16).</summary>
    public class EventsSeenTests
    {
        private static readonly DateTime T0 = new DateTime(2026, 12, 1, 22, 0, 0, DateTimeKind.Utc);

        /// <summary>The characteristic failure: nothing told an event that happened while the player
        /// was away from one they had already read.</summary>
        [Fact]
        public void An_event_after_the_last_visit_is_new_and_one_before_is_not()
        {
            var store = new EventsSeen();
            string key = EventsSeen.Key("AWL Main", "ABC");
            Assert.True(store.MarkRead(key, T0));

            DateTime? seen = store.SeenUpTo(key);
            Assert.True(EventsSeen.IsNew(T0.AddMinutes(5), seen));
            Assert.False(EventsSeen.IsNew(T0, seen));
            Assert.False(EventsSeen.IsNew(T0.AddMinutes(-5), seen));
        }

        /// <summary>A first visit has no "since": marking the whole ring new would teach the player
        /// to ignore the mark.</summary>
        [Fact]
        public void Nothing_is_new_without_a_previous_visit()
        {
            var store = new EventsSeen();
            Assert.Null(store.SeenUpTo(EventsSeen.Key("w", "ABC")));
            Assert.False(EventsSeen.IsNew(T0, null));
        }

        [Fact]
        public void The_mark_never_moves_backwards()
        {
            var store = new EventsSeen();
            string key = EventsSeen.Key("w", "ABC");
            store.MarkRead(key, T0);
            Assert.False(store.MarkRead(key, T0.AddHours(-1)));
            Assert.Equal(T0, store.SeenUpTo(key));
            Assert.False(store.MarkRead(key, DateTime.MinValue));
        }

        /// <summary>Persisted across sessions: that is what makes it "while you were away" and not
        /// "since you changed tabs".</summary>
        [Fact]
        public void The_store_round_trips_and_keeps_worlds_and_factions_apart()
        {
            var store = new EventsSeen();
            store.MarkRead(EventsSeen.Key("Main", "ABC"), T0);
            store.MarkRead(EventsSeen.Key("Dawn", "ABC"), T0.AddDays(1));
            store.MarkRead(EventsSeen.Key("Main=x|y", "XYZ\n"), T0.AddDays(2));

            EventsSeen back = EventsSeen.Parse(store.Serialize());
            Assert.Equal(T0, back.SeenUpTo(EventsSeen.Key("Main", "ABC")));
            Assert.Equal(T0.AddDays(1), back.SeenUpTo(EventsSeen.Key("Dawn", "ABC")));
            Assert.Equal(T0.AddDays(2), back.SeenUpTo(EventsSeen.Key("Main=x|y", "XYZ\n")));
            Assert.Null(back.SeenUpTo(EventsSeen.Key("Main", "XYZ")));
        }

        [Fact]
        public void A_damaged_file_reads_as_no_visits()
        {
            EventsSeen store = EventsSeen.Parse("garbage\n=12\nkey=notanumber\nok=-5\n");
            Assert.Null(store.SeenUpTo("garbage"));
            Assert.Null(store.SeenUpTo("key"));
            Assert.Null(store.SeenUpTo("ok"));
        }
    }
}
