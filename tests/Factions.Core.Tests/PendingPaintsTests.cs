using System.Collections.Generic;
using System.Linq;
using FactionsUI.Build;
using Xunit;

namespace Factions.Core.Tests
{
    public class PendingPaintsTests
    {
        private const long Grid = 100;
        private const long Other = 200;
        private const int Skin = 77;

        private static readonly PaintState Grey = new PaintState(0f, -0.8f, 0.55f, 0);
        private static readonly PaintLook Red = Color(0f, 0.5f, 0.2f);
        private static readonly PaintLook Blue = Color(0.6f, 0.5f, 0.2f);
        private static readonly PaintLook Green = Color(0.3f, 0.5f, 0.2f);
        private static readonly PaintLook Gold = new PaintLook { ApplySkin = true, Skin = Skin };

        private static PaintLook Color(float h, float s, float v) => new PaintLook { ApplyColor = true, H = h, S = s, V = v };
        private static BlockCell C(int x) => new BlockCell(x, 0, 0);

        private readonly List<PendingPaint> _changed = new List<PendingPaint>();
        private readonly List<KeyValuePair<PendingPaint, PaintEnd>> _ended = new List<KeyValuePair<PendingPaint, PaintEnd>>();

        private PendingPaint Paint(PendingPaints l, int x, PaintLook look, double now = 0, PaintState? current = null)
        {
            PendingPaint p;
            Assert.Equal(PaintPredict.Added, l.Predict(Grid, C(x), C(x), current ?? Grey, look, now, out p));
            return p;
        }

        private void Echo(PendingPaints l, PaintLook look, int x) =>
            l.OnServerLook(Grid, false, C(x), C(x), look, _changed, _ended);

        [Fact]
        public void Paint_shows_at_once_and_its_echo_confirms_it()
        {
            var l = new PendingPaints();
            PendingPaint p = Paint(l, 0, Red);
            Assert.Equal(Red.ApplyTo(Grey), p.Display);
            Echo(l, Red, 0);
            Assert.Equal(0, l.Count);
            Assert.Equal(PaintEnd.Confirmed, _ended.Single().Value);
            Assert.Equal(Red.ApplyTo(Grey), _ended.Single().Key.Base);
        }

        [Fact]
        public void Held_key_resends_are_one_request()
        {
            var l = new PendingPaints();
            PendingPaint p = Paint(l, 0, Red);
            PendingPaint again;
            Assert.Equal(PaintPredict.Duplicate, l.Predict(Grid, C(0), C(0), p.Display, Red, 0.016, out again));
            Assert.Single(p.Targets);
            Echo(l, Red, 0);
            Assert.Equal(PaintEnd.Confirmed, _ended.Single().Value);
            _ended.Clear();
            Echo(l, Red, 0);
            Assert.Empty(_ended);
            Assert.Empty(_changed);
        }

        [Fact]
        public void Painting_a_block_its_own_colour_is_not_tracked()
        {
            var l = new PendingPaints();
            PendingPaint p;
            Assert.Equal(PaintPredict.NoChange, l.Predict(Grid, C(0), C(0), Red.ApplyTo(Grey), Red, 0, out p));
            Assert.Equal(0, l.Count);
        }

        [Fact]
        public void Older_echo_keeps_the_newer_colour_showing()
        {
            var l = new PendingPaints();
            PendingPaint p = Paint(l, 0, Red);
            Assert.Equal(PaintPredict.Added, l.Predict(Grid, C(0), C(0), p.Display, Blue, 0.5, out p));
            Echo(l, Red, 0);
            Assert.Empty(_ended);
            Assert.Same(p, _changed.Single());
            Assert.Equal(Blue.ApplyTo(Grey), p.Display);
            Assert.Equal(Red.ApplyTo(Grey), p.Base);
            Echo(l, Blue, 0);
            Assert.Equal(PaintEnd.Confirmed, _ended.Single().Value);
        }

        [Fact]
        public void Another_players_paint_moves_the_base_and_ours_stays_on_top()
        {
            var l = new PendingPaints();
            PendingPaint p = Paint(l, 0, Red);
            Echo(l, Green, 0);
            Assert.Equal(Green.ApplyTo(Grey), p.Base);
            Assert.Equal(Red.ApplyTo(Grey), p.Display);
            l.OnRefused(Grid, _ended);
            Assert.Equal(PaintEnd.Refused, _ended.Single().Value);
            Assert.Equal(Green.ApplyTo(Grey), _ended.Single().Key.Base);
        }

        [Fact]
        public void Echo_matching_a_later_request_drops_the_earlier_ones()
        {
            var l = new PendingPaints();
            PendingPaint p = Paint(l, 0, Red);
            l.Predict(Grid, C(0), C(0), p.Display, Blue, 0.1, out p);
            l.Predict(Grid, C(0), C(0), p.Display, Green, 0.2, out p);
            Echo(l, Blue, 0);
            Assert.Equal(new[] { Green }, p.Targets);
            Assert.Equal(0.1, p.MatchedSent);
        }

        [Fact]
        public void Skin_and_colour_fold_in_order()
        {
            var l = new PendingPaints();
            PendingPaint p = Paint(l, 0, Red);
            l.Predict(Grid, C(0), C(0), p.Display, Gold, 0.1, out p);
            Assert.Equal(new PaintState(Red.H, Red.S, Red.V, Skin), p.Display);
            Echo(l, Gold, 0);
            Assert.Equal(new PaintState(Grey.H, Grey.S, Grey.V, Skin), p.Base);
            Assert.Empty(p.Targets);
            Assert.Equal(PaintEnd.Confirmed, _ended.Single().Value);
        }

        [Fact]
        public void A_server_that_strips_the_skin_leaves_the_request_to_time_out_on_server_state()
        {
            var l = new PendingPaints();
            var redGold = new PaintLook { ApplyColor = true, H = Red.H, S = Red.S, V = Red.V, ApplySkin = true, Skin = Skin };
            var redBare = new PaintLook { ApplyColor = true, H = Red.H, S = Red.S, V = Red.V, ApplySkin = true, Skin = 0 };
            PendingPaint p = Paint(l, 0, redGold);
            Echo(l, redBare, 0);
            Assert.Equal(redBare.ApplyTo(Grey), p.Base);
            l.Expire(30, _changed, _ended);
            Assert.Equal(PaintEnd.TimedOut, _ended.Single().Value);
            Assert.Equal(redBare.ApplyTo(Grey), _ended.Single().Key.Base);
        }

        [Fact]
        public void Refusal_drops_every_request_on_that_grid_only()
        {
            var l = new PendingPaints();
            Paint(l, 0, Red);
            Paint(l, 1, Red);
            PendingPaint other;
            l.Predict(Other, C(0), C(0), Grey, Red, 0, out other);
            l.OnRefused(Grid, _ended);
            Assert.Equal(2, _ended.Count);
            Assert.All(_ended, e => Assert.Equal(Grey, e.Key.Base));
            Assert.Equal(1, l.Count);
            Assert.NotNull(l.Get(Other, C(0)));
        }

        [Fact]
        public void Area_echo_reaches_blocks_it_touches()
        {
            var l = new PendingPaints();
            PendingPaint wide;
            l.Predict(Grid, C(0), new BlockCell(2, 0, 0), Grey, Red, 0, out wide);
            Paint(l, 5, Red);
            l.OnServerLook(Grid, false, C(2), C(3), Red, _changed, _ended);
            Assert.Same(wide, _ended.Single().Key);
            Assert.NotNull(l.Get(Grid, C(5)));
        }

        [Fact]
        public void Whole_grid_echo_reaches_every_block()
        {
            var l = new PendingPaints();
            Paint(l, 0, Red);
            Paint(l, 9, Red);
            l.OnServerLook(Grid, true, default(BlockCell), default(BlockCell), Red, _changed, _ended);
            Assert.Equal(2, _ended.Count);
            Assert.Equal(0, l.Count);
        }

        [Fact]
        public void Timeout_drops_only_the_old_requests()
        {
            var l = new PendingPaints();
            PendingPaint p = Paint(l, 0, Red, now: 0);
            l.Predict(Grid, C(0), C(0), p.Display, Blue, 20, out p);
            l.Expire(29.9, _changed, _ended);
            Assert.Empty(_changed);
            l.Expire(30, _changed, _ended);
            Assert.Same(p, _changed.Single());
            Assert.Equal(new[] { Blue }, p.Targets);
            l.Expire(50, _changed, _ended);
            Assert.Equal(PaintEnd.TimedOut, _ended.Single().Value);
            Assert.Equal(0, l.Count);
        }

        [Fact]
        public void Gone_block_and_gone_grid_end_without_a_display()
        {
            var l = new PendingPaints();
            PendingPaint a = Paint(l, 0, Red);
            Paint(l, 1, Red);
            l.OnGone(a, _ended);
            Assert.Equal(PaintEnd.Gone, _ended.Single().Value);
            l.OnGone(a, _ended);
            Assert.Single(_ended);
            l.OnGridGone(Grid, _ended);
            Assert.Equal(2, _ended.Count);
            Assert.Equal(0, l.Count);
            Assert.False(l.HasGrid(Grid));
        }

        [Fact]
        public void Repaint_after_confirmation_starts_from_the_confirmed_state()
        {
            var l = new PendingPaints();
            Paint(l, 0, Red);
            Echo(l, Red, 0);
            PendingPaint p = Paint(l, 0, Blue, 1, Red.ApplyTo(Grey));
            Assert.Equal(Red.ApplyTo(Grey), p.Base);
            Echo(l, Red, 0);
            Assert.Equal(Blue.ApplyTo(Grey), p.Display);
            Assert.Single(p.Targets);
        }

        [Fact]
        public void Full_ledger_tracks_nothing_new()
        {
            var l = new PendingPaints();
            for (int i = 0; i < PendingPaints.Capacity; i++) Paint(l, i, Red);
            PendingPaint p;
            Assert.Equal(PaintPredict.Full, l.Predict(Grid, C(-1), C(-1), Grey, Red, 0, out p));
            Assert.Equal(PendingPaints.Capacity, l.Count);
        }
    }
}
