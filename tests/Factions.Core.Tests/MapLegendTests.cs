using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Factions.Wire;
using FactionsUI;
using FactionsUI.Map;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>
    /// FAC-570: the map legend, the map's own words, and the HUD signature word. The legend is pinned
    /// against the rules that draw the markers, so a marker that changes without the legend fails
    /// here; and every string is checked for ASCII, because SE's fonts drop a glyph they lack.
    /// </summary>
    public class MapLegendTests
    {
        [Fact]
        public void Hull_bands_cover_every_step_of_the_echelon_rule_once()
        {
            // Each band's mark is distinct, and every convoy size maps to the band whose minimum it
            // has reached: the legend's rows are exactly FleetEchelon's steps.
            var marks = MapLegend.HullBands.Select(b => FleetEchelon.For(b.Min))
                .Select(m => m.Glyph + ":" + m.Count).ToList();
            Assert.Equal(marks.Count, marks.Distinct().Count());

            for (int n = 1; n <= 40; n++)
            {
                MapLegend.HullBand band = MapLegend.HullBands.Last(b => b.Min <= n);
                FleetEchelon.Mark expected = FleetEchelon.For(band.Min);
                FleetEchelon.Mark actual = FleetEchelon.For(n);
                Assert.Equal(expected.Glyph, actual.Glyph);
                Assert.Equal(expected.Count, actual.Count);
            }
        }

        [Fact]
        public void Every_mission_glyph_has_one_legend_row()
        {
            var glyphs = Enum.GetValues(typeof(FleetIcons.Glyph)).Cast<FleetIcons.Glyph>().ToList();
            var rows = MapLegend.Missions.Select(m => m.Glyph).ToList();
            Assert.Equal(glyphs.OrderBy(g => g), rows.OrderBy(g => g));
            foreach (FleetIcons.Glyph g in glyphs) Assert.NotNull(FleetIcons.TextureName(g));
        }

        [Fact]
        public void Every_relation_and_stage_has_one_legend_row()
        {
            var relations = Enum.GetValues(typeof(WireRelation)).Cast<WireRelation>().Select(r => (byte)r).ToList();
            Assert.Equal(relations.OrderBy(r => r), MapLegend.Relations.Select(r => r.Value).OrderBy(r => r));

            // None is "no stage known", which draws nothing of its own.
            var stages = Enum.GetValues(typeof(WireNodeStage)).Cast<WireNodeStage>()
                .Where(s => s != WireNodeStage.None).Select(s => (byte)s).ToList();
            Assert.Equal(stages.OrderBy(s => s), MapLegend.Stages.Select(s => s.Value).OrderBy(s => s));
        }

        [Fact]
        public void Site_rows_show_distinct_pictures_from_the_node_texture_rule()
        {
            // The legend asks NodeLabels.Texture exactly as the renderer does; two rows that drew
            // the same picture would explain nothing.
            var textures = MapLegend.Sites.Select(s => s.Texture).ToList();
            Assert.All(textures, t => Assert.False(string.IsNullOrEmpty(t)));
            Assert.Equal(textures.Count, textures.Distinct().Count());
        }

        [Fact]
        public void Defence_pips_are_band_less_one_and_none_when_not_scanned()
        {
            Assert.Equal(0, MapLegend.DefencePips((byte)WireDefenceBand.Unknown));
            Assert.Equal(0, MapLegend.DefencePips((byte)WireDefenceBand.Undefended));
            Assert.Equal(1, MapLegend.DefencePips((byte)WireDefenceBand.Light));
            Assert.Equal(2, MapLegend.DefencePips((byte)WireDefenceBand.Contested));
            Assert.Equal(3, MapLegend.DefencePips((byte)WireDefenceBand.Fortress));
            // The legend's rows are the bands that draw at least one pip.
            Assert.All(MapLegend.Defences, d => Assert.True(MapLegend.DefencePips(d.Band) > 0));
        }

        [Fact]
        public void Every_ring_has_a_word()
        {
            var rings = Enum.GetValues(typeof(MapLegend.Ring)).Cast<MapLegend.Ring>().ToList();
            Assert.Equal(rings.OrderBy(r => r), MapLegend.Rings.OrderBy(r => r));
            Assert.Equal(rings.Count, rings.Select(MapLegend.RingWord).Distinct().Count());
        }

        [Theory]
        [InlineData(0.1, "quiet")]
        [InlineData(0.49, "quiet")]
        [InlineData(0.5, "normal")]
        [InlineData(1.0, "normal")]
        [InlineData(1.5, "loud")]
        [InlineData(3.99, "loud")]
        [InlineData(4.0, "lit up")]
        [InlineData(12.0, "lit up")]
        public void Signature_word_follows_the_colour_bands(double signature, string word)
        {
            Assert.Equal(word, MapLegend.SignatureWord(signature));
        }

        [Fact]
        public void Status_line_counts_what_is_drawn_and_names_what_is_hidden()
        {
            Assert.Equal("No map uplink to this server",
                MapText.StatusLine(false, false, 3, 0, 1, 0, 5000));
            Assert.Equal("Waiting for the world...", MapText.StatusLine(true, true, 3, 0, 1, 0, 5000));
            Assert.Equal("12 places, 1 fleet, 2 ships  (+40 empty hidden)   |   view 30 km",
                MapText.StatusLine(true, false, 12, 40, 1, 2, 30000));
            Assert.Equal("1 place, 0 fleets, 1 ship   |   view 800 m",
                MapText.StatusLine(true, false, 1, 0, 0, 1, 800));
        }

        [Fact]
        public void Notice_line_explains_an_empty_map_before_anything_else()
        {
            Assert.Null(MapText.NoticeLine(false, false, 0, 0));
            Assert.Null(MapText.NoticeLine(true, true, 0, 0));
            Assert.StartsWith("Nothing found yet.", MapText.NoticeLine(true, false, 0, 3));
            Assert.Contains("press J", MapText.NoticeLine(true, false, 5, 2));
            Assert.Null(MapText.NoticeLine(true, false, 5, 0));
        }

        [Fact]
        public void Owner_line_says_unclaimed_once()
        {
            Assert.Equal("Owner: unclaimed", MapText.OwnerLine(null, 0));
            Assert.Equal("Owner: unclaimed", MapText.OwnerLine("", 0));
            Assert.Equal("Owner: ABC  (hostile)", MapText.OwnerLine("ABC", (byte)WireRelation.Enemy));
            Assert.Equal("Owner: ME  (own)", MapText.OwnerLine("ME", (byte)WireRelation.Own));
        }

        [Fact]
        public void Defence_line_tells_undefended_from_not_scanned()
        {
            Assert.Equal("Defence: not scanned yet (fly closer)",
                MapText.DefenceLine((byte)WireDefenceBand.Unknown, hasStation: true));
            Assert.Null(MapText.DefenceLine((byte)WireDefenceBand.Unknown, hasStation: false));
            Assert.StartsWith("Defence: ", MapText.DefenceLine((byte)WireDefenceBand.Undefended, hasStation: true));
            Assert.DoesNotContain("not scanned", MapText.DefenceLine((byte)WireDefenceBand.Fortress, hasStation: true));
        }

        [Fact]
        public void Defence_line_says_how_old_a_remembered_reading_is()
        {
            Assert.Equal("Defence: light (1/3), 3 h ago",
                MapText.DefenceLine((byte)WireDefenceBand.Light, hasStation: true, ageSeconds: 10800));
            Assert.Equal("Defence: light (1/3)",
                MapText.DefenceLine((byte)WireDefenceBand.Light, hasStation: true, ageSeconds: 0));
        }

        [Fact]
        public void Fleet_lines_name_the_mission_and_the_destination()
        {
            Assert.Equal("Unidentified contact", MapText.FleetHeadline(false, FleetEngagement.RaidKind, 4));
            Assert.Equal("Raid  x4", MapText.FleetHeadline(true, FleetEngagement.RaidKind, 4));
            Assert.Equal("Raid  x1", MapText.FleetHeadline(true, FleetEngagement.RaidKind, 0));
            Assert.Null(MapText.DestinationLine(null, false, false));
            Assert.Equal("Heading to: Kessel", MapText.DestinationLine("Kessel", false, false));
            Assert.Equal("Fighting at: Kessel", MapText.DestinationLine("Kessel", true, false));
            Assert.Equal("Holding at: Kessel", MapText.DestinationLine("Kessel", false, true));
        }

        [Theory]
        [InlineData(0.0, "0 m")]
        [InlineData(950.0, "950 m")]
        [InlineData(1500.0, "1.5 km")]
        [InlineData(250000.0, "250 km")]
        [InlineData(2.5e9, "2,500,000 km")]
        public void Distances_stay_in_metres_and_kilometres(double metres, string text)
        {
            // Never "Mm": a megametre reads as a millimetre typo to most players.
            Assert.Equal(text, MapText.FormatDistance(metres));
        }

        [Fact]
        public void Every_string_on_the_map_and_in_the_legend_is_ascii()
        {
            foreach (string s in AllStrings()) Assert.True(IsAscii(s), "non-ASCII text: " + s);
        }

        [Fact]
        public void Legend_pair_words_are_short_enough_for_one_column()
        {
            // A pair is a picture and a word side by side in a quarter-screen column; notes wrap,
            // pairs do not.
            var words = MapLegend.Relations.Select(r => r.Word)
                .Concat(MapLegend.Stages.Select(s => s.Word))
                .Concat(MapLegend.Sites.Select(s => s.Word))
                .Concat(MapLegend.Missions.Select(m => m.Word))
                .Concat(MapLegend.HullBands.Select(h => h.Word))
                .Concat(MapLegend.Defences.Select(d => d.Word))
                .Concat(MapLegend.ScannerKinds.Select(k => k.Word))
                .Concat(MapLegend.Rings.Select(MapLegend.RingWord))
                .Concat(new[] { MapLegend.RememberedNote, MapLegend.OutlineNote, MapLegend.BlipNote, MapLegend.GridWord });
            foreach (string w in words) Assert.True(w.Length <= 32, "too long for a legend pair: " + w);
        }

        private static IEnumerable<string> AllStrings()
        {
            foreach (string s in MapText.ControlsHint) yield return s;
            yield return MapText.RememberedLine;
            yield return MapText.StatusLine(true, false, 2, 3, 4, 5, 6000);
            yield return MapText.NoticeLine(true, false, 0, 0);
            yield return MapText.NoticeLine(true, false, 3, 2);
            yield return MapText.DefenceLine(0, true);
            yield return MapText.OpenButtonText(true);
            yield return MapText.OpenButtonText(false);
            foreach (string s in MapLegend.ScannerNotes) yield return s;
            foreach (MapLegend.Ring r in MapLegend.Rings) yield return MapLegend.RingWord(r);
            foreach (FieldInfo f in typeof(MapLegend).GetFields(BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public))
            {
                if (f.FieldType == typeof(string)) yield return (string)f.GetValue(null);
            }
            foreach (var r in MapLegend.Relations) yield return r.Word;
            foreach (var s in MapLegend.Stages) yield return s.Word;
            foreach (var s in MapLegend.Sites) yield return s.Word;
            foreach (var m in MapLegend.Missions) yield return m.Word;
            foreach (var h in MapLegend.HullBands) yield return h.Word;
            foreach (var d in MapLegend.Defences) yield return d.Word;
            foreach (var k in MapLegend.ScannerKinds) yield return k.Word;
        }

        private static bool IsAscii(string s)
        {
            if (s == null) return true;
            foreach (char c in s)
                if (c > 126 || (c < 32 && c != '\n')) return false;
            return true;
        }
    }
}
