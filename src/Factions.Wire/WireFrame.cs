using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Factions.Wire
{
    /// <summary>
    /// Length-framed records inside a wire message, so a record can gain fields at its tail without a
    /// protocol bump.
    ///
    /// <para><b>The layout.</b> A framed record is a 7-bit varint byte length followed by that many
    /// bytes of fields, written in order as before. Every element of every list in a message is one
    /// framed record; the message body itself is not framed, because its end is the payload's end.</para>
    ///
    /// <para><b>What that buys, in both directions.</b> A reader built before a field was added stops
    /// at the fields it knows and <see cref="WireReader.Leave"/> skips the rest of the record, so the
    /// next record starts where it should. A reader built after reads the missing field as its default
    /// (<see cref="WireReader"/> answers a read at a record's end, or at the payload's end, with zero,
    /// false or ""). So the one rule for an additive change is: <b>append the field at the end of its
    /// record or at the end of the message</b>, never between two existing fields. A change of an
    /// existing field's meaning is not additive; it moves <see cref="FactionsWire.ProtocolVersion"/>
    /// and is withheld from the older side (<see cref="FactionsWire.WithheldFeatures"/>).</para>
    ///
    /// <para><b>Writing.</b> <c>int row = WireFrame.Begin(w);</c> before a record's first field and
    /// <c>WireFrame.End(w, row);</c> after its last. The writer must sit on a
    /// <see cref="MemoryStream"/>, which every message writer does: the length is reserved as one byte
    /// and widened in place when the record is 128 bytes or longer.</para>
    ///
    /// <para>Provenance: FAC-587.</para>
    /// </summary>
    public static class WireFrame
    {
        /// <summary>Test seam: every <see cref="End"/> on this thread appends these bytes inside the
        /// record before closing it, as a writer one version newer would. Null in production.</summary>
        [ThreadStatic] internal static byte[] SimulatedNewerFields;

        /// <summary>Opens a record. Returns the position of its length byte, which
        /// <see cref="End"/> takes back.</summary>
        public static int Begin(BinaryWriter w)
        {
            w.Flush();
            int start = (int)w.BaseStream.Position;
            w.Write((byte)0);
            return start;
        }

        /// <summary>Closes the record opened at <paramref name="start"/>: writes its byte length in
        /// front of it, widening the reserved byte when the length needs more.</summary>
        public static void End(BinaryWriter w, int start)
        {
            byte[] newer = SimulatedNewerFields;
            if (newer != null) w.Write(newer);
            w.Flush();
            var ms = (MemoryStream)w.BaseStream;
            int bodyStart = start + 1;
            int end = (int)ms.Position;
            int length = end - bodyStart;
            int width = VarintWidth(length);
            if (width > 1)
            {
                for (int i = 1; i < width; i++) ms.WriteByte(0);
                byte[] grown = ms.GetBuffer();
                Buffer.BlockCopy(grown, bodyStart, grown, bodyStart + width - 1, length);
            }
            byte[] buffer = ms.GetBuffer();
            int at = start;
            uint value = (uint)length;
            while (value >= 0x80)
            {
                buffer[at++] = (byte)(value | 0x80);
                value >>= 7;
            }
            buffer[at] = (byte)value;
            ms.Position = end + width - 1;
        }

        internal static int VarintWidth(int value)
        {
            uint v = (uint)value;
            int width = 1;
            while (v >= 0x80) { v >>= 7; width++; }
            return width;
        }
    }

    /// <summary>
    /// The reader every wire message is decoded with. It reads exactly as a
    /// <see cref="BinaryReader"/> until it reaches the end of the current framed record, or of the
    /// payload: there every read answers its default instead of throwing, which is how a field a
    /// newer writer added reads on an older peer's payload. A field that starts inside a record and
    /// runs past its end is corruption and throws, as a short payload always did.
    ///
    /// <para><see cref="Enter"/> before a framed record's first field, <see cref="Leave"/> after the
    /// last field this build knows: it skips whatever a newer writer appended.</para>
    /// </summary>
    public sealed class WireReader : BinaryReader
    {
        private const int MaxDepth = 16;
        private readonly long[] _ends = new long[MaxDepth];
        private int _depth;

        public WireReader(Stream input) : base(input, Encoding.UTF8) { }

        private long CurrentEnd
        {
            get { return _depth > 0 ? _ends[_depth - 1] : BaseStream.Length; }
        }

        /// <summary>True when the current record (or the payload) has no more fields to read.</summary>
        public bool AtEnd
        {
            get { return BaseStream.Position >= CurrentEnd; }
        }

        /// <summary>Opens the framed record at the current position. A record the payload does not
        /// carry at all reads as empty.</summary>
        public void Enter()
        {
            if (_depth == MaxDepth) throw new InvalidDataException("wire records nested too deep");
            long parentEnd = CurrentEnd;
            if (BaseStream.Position >= parentEnd)
            {
                _ends[_depth++] = BaseStream.Position;
                return;
            }
            uint length = 0;
            int shift = 0;
            while (true)
            {
                if (BaseStream.Position >= parentEnd || shift > 28) throw new InvalidDataException("bad wire record length");
                byte b = base.ReadByte();
                length |= (uint)(b & 0x7F) << shift;
                if ((b & 0x80) == 0) break;
                shift += 7;
            }
            long end = BaseStream.Position + length;
            if (end > parentEnd) throw new InvalidDataException("wire record overruns its container");
            _ends[_depth++] = end;
        }

        /// <summary>Closes the current record, skipping any fields this build does not know.</summary>
        public void Leave()
        {
            if (_depth == 0) throw new InvalidOperationException("no wire record open");
            BaseStream.Position = _ends[--_depth];
        }

        private bool Has(int size)
        {
            long end = CurrentEnd;
            long position = BaseStream.Position;
            if (position >= end) return false;
            if (position + size > end) throw new EndOfStreamException("wire field runs past its record");
            return true;
        }

        public override bool ReadBoolean() { return Has(1) && base.ReadBoolean(); }
        public override byte ReadByte() { return Has(1) ? base.ReadByte() : (byte)0; }
        public override sbyte ReadSByte() { return Has(1) ? base.ReadSByte() : (sbyte)0; }
        public override short ReadInt16() { return Has(2) ? base.ReadInt16() : (short)0; }
        public override ushort ReadUInt16() { return Has(2) ? base.ReadUInt16() : (ushort)0; }
        public override int ReadInt32() { return Has(4) ? base.ReadInt32() : 0; }
        public override uint ReadUInt32() { return Has(4) ? base.ReadUInt32() : 0u; }
        public override long ReadInt64() { return Has(8) ? base.ReadInt64() : 0L; }
        public override ulong ReadUInt64() { return Has(8) ? base.ReadUInt64() : 0UL; }
        public override float ReadSingle() { return Has(4) ? base.ReadSingle() : 0f; }
        public override double ReadDouble() { return Has(8) ? base.ReadDouble() : 0.0; }
        public override decimal ReadDecimal() { return Has(16) ? base.ReadDecimal() : 0m; }

        public override string ReadString()
        {
            if (!Has(1)) return "";
            string value = base.ReadString();
            if (BaseStream.Position > CurrentEnd) throw new EndOfStreamException("wire string runs past its record");
            return value;
        }

        public override byte[] ReadBytes(int count)
        {
            if (count == 0 || !Has(1)) return new byte[0];
            if (BaseStream.Position + count > CurrentEnd) throw new EndOfStreamException("wire bytes run past their record");
            return base.ReadBytes(count);
        }
    }
}
