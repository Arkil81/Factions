using System;
using System.IO;
using System.Text;
using Factions.Wire;
using Xunit;

namespace Factions.Core.Tests
{
    /// <summary>The framed-record primitive behind protocol leeway (FAC-587): a record can grow at its
    /// tail and a reader on either side of the change still reads every record where it is.</summary>
    public class WireFrameTests
    {
        private static byte[] Records(Action<BinaryWriter> body)
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms, Encoding.UTF8))
            {
                body(w);
                return ms.ToArray();
            }
        }

        [Fact]
        public void A_record_carries_its_length_and_reads_back()
        {
            byte[] data = Records(w =>
            {
                int f = WireFrame.Begin(w);
                w.Write(7);
                w.Write("abc");
                WireFrame.End(w, f);
                w.Write(99);
            });
            Assert.Equal(4 + 4, data[0]);   // int + (1-byte length + 3 chars)
            using (var r = new WireReader(new MemoryStream(data)))
            {
                r.Enter();
                Assert.Equal(7, r.ReadInt32());
                Assert.Equal("abc", r.ReadString());
                r.Leave();
                Assert.Equal(99, r.ReadInt32());
            }
        }

        [Fact]
        public void A_record_of_128_bytes_or_more_widens_its_length_in_place()
        {
            string longText = new string('x', 300);
            byte[] data = Records(w =>
            {
                int f = WireFrame.Begin(w);
                w.Write(longText);
                w.Write(5L);
                WireFrame.End(w, f);
                w.Write(-1);
            });
            using (var r = new WireReader(new MemoryStream(data)))
            {
                r.Enter();
                Assert.Equal(longText, r.ReadString());
                Assert.Equal(5L, r.ReadInt64());
                r.Leave();
                Assert.Equal(-1, r.ReadInt32());
                Assert.True(r.AtEnd);
            }
        }

        [Fact]
        public void Nested_records_round_trip_including_a_widened_inner_one()
        {
            string longText = new string('y', 200);
            byte[] data = Records(w =>
            {
                w.Write(2);
                for (int i = 0; i < 2; i++)
                {
                    int outer = WireFrame.Begin(w);
                    w.Write(3);
                    for (int j = 0; j < 3; j++)
                    {
                        int inner = WireFrame.Begin(w);
                        w.Write(j == 1 ? longText : "k" + j);
                        w.Write(i * 10 + j);
                        WireFrame.End(w, inner);
                    }
                    w.Write(1000 + i);
                    WireFrame.End(w, outer);
                }
                w.Write(42);
            });
            using (var r = new WireReader(new MemoryStream(data)))
            {
                Assert.Equal(2, r.ReadInt32());
                for (int i = 0; i < 2; i++)
                {
                    r.Enter();
                    Assert.Equal(3, r.ReadInt32());
                    for (int j = 0; j < 3; j++)
                    {
                        r.Enter();
                        Assert.Equal(j == 1 ? longText : "k" + j, r.ReadString());
                        Assert.Equal(i * 10 + j, r.ReadInt32());
                        r.Leave();
                    }
                    Assert.Equal(1000 + i, r.ReadInt32());
                    r.Leave();
                }
                Assert.Equal(42, r.ReadInt32());
            }
        }

        [Fact]
        public void An_older_reader_skips_fields_a_newer_writer_appended()
        {
            byte[] data = Records(w =>
            {
                for (int i = 0; i < 2; i++)
                {
                    int f = WireFrame.Begin(w);
                    w.Write(i);
                    w.Write("added later");
                    w.Write(3.5);
                    WireFrame.End(w, f);
                }
            });
            using (var r = new WireReader(new MemoryStream(data)))
            {
                for (int i = 0; i < 2; i++)
                {
                    r.Enter();
                    Assert.Equal(i, r.ReadInt32());
                    r.Leave();
                }
                Assert.True(r.AtEnd);
            }
        }

        [Fact]
        public void A_newer_reader_defaults_fields_an_older_writer_never_sent()
        {
            byte[] data = Records(w =>
            {
                int f = WireFrame.Begin(w);
                w.Write(11);
                WireFrame.End(w, f);
                w.Write(12);
            });
            using (var r = new WireReader(new MemoryStream(data)))
            {
                r.Enter();
                Assert.Equal(11, r.ReadInt32());
                Assert.Equal("", r.ReadString());
                Assert.Equal(0L, r.ReadInt64());
                Assert.False(r.ReadBoolean());
                Assert.Equal(0.0, r.ReadDouble());
                r.Leave();
                Assert.Equal(12, r.ReadInt32());
                // And past the payload's own end, the same.
                Assert.Equal(0, r.ReadInt32());
                Assert.Equal("", r.ReadString());
            }
        }

        [Fact]
        public void A_field_that_runs_past_its_record_is_corruption()
        {
            byte[] data = Records(w =>
            {
                int f = WireFrame.Begin(w);
                w.Write((short)1);
                WireFrame.End(w, f);
                w.Write(0);
            });
            using (var r = new WireReader(new MemoryStream(data)))
            {
                r.Enter();
                Assert.Throws<EndOfStreamException>(() => r.ReadInt32());
            }
        }

        [Fact]
        public void A_record_length_past_its_container_is_corruption()
        {
            byte[] data = { 50, 1, 2, 3 };
            using (var r = new WireReader(new MemoryStream(data)))
                Assert.Throws<InvalidDataException>(() => r.Enter());
        }

        [Fact]
        public void The_newer_writer_seam_appends_inside_every_record()
        {
            WireFrame.SimulatedNewerFields = new byte[] { 0xAB, 0xCD };
            byte[] data;
            try
            {
                data = Records(w =>
                {
                    int f = WireFrame.Begin(w);
                    w.Write(1);
                    WireFrame.End(w, f);
                });
            }
            finally { WireFrame.SimulatedNewerFields = null; }
            Assert.Equal(new byte[] { 6, 1, 0, 0, 0, 0xAB, 0xCD }, data);
        }

        // ---- the protocol window -----------------------------------------------------------------

        [Theory]
        [InlineData(66, 66, true)]
        [InlineData(67, 66, true)]
        [InlineData(68, 66, false)]
        [InlineData(65, 66, false)]   // unframed: never, even one below
        [InlineData(66, 67, true)]
        [InlineData(68, 67, true)]
        [InlineData(65, 67, false)]
        [InlineData(69, 67, false)]
        public void Peers_one_protocol_apart_link_and_nothing_unframed_does(int peer, int own, bool links)
        {
            Assert.Equal(links, FactionsWire.IsCompatibleProtocol(peer, own));
        }

        [Fact]
        public void A_feature_whose_meaning_changed_between_two_peers_is_withheld_from_both()
        {
            var changes = new[] { new WireMeaningChange(WireFeatures.Map, 67), new WireMeaningChange(WireFeatures.Scanner, 68) };
            Assert.Equal(WireFeatures.Map, FactionsWire.WithheldFeatures(66, 67, changes));    // older client, newer server
            Assert.Equal(WireFeatures.Map, FactionsWire.WithheldFeatures(67, 66, changes));    // newer client, older server
            Assert.Equal(WireFeatures.None, FactionsWire.WithheldFeatures(67, 67, changes));
            Assert.Equal(WireFeatures.Scanner, FactionsWire.WithheldFeatures(67, 68, changes));
        }

        /// <summary>Protocol 67: a 66 client would save a Keep roster back as Standby, so Rosters is withheld
        /// from it, and from nothing else.</summary>
        [Fact]
        public void A_66_peer_loses_Rosters_alone()
        {
            Assert.Equal(67, FactionsWire.ProtocolVersion);
            Assert.Equal(WireFeatures.Rosters, FactionsWire.WithheldFeatures(66));
            Assert.Equal(WireFeatures.None, FactionsWire.WithheldFeatures(67));
        }
    }
}
