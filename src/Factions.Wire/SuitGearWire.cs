using System;
using System.IO;
using System.Text;

namespace Factions.Wire
{
    /// <summary>One thing a station sells for a player's suit, in a <see cref="WireSuitGearReply"/>.</summary>
    public struct WireSuitGearRow
    {
        /// <summary>What a request names to buy it; the client never reads it.</summary>
        public string Id;
        public string Name;
        /// <summary>What it does, one sentence.</summary>
        public string Effect;
        /// <summary>What it costs. 0 when it is not for sale; <see cref="Note"/> then says why.</summary>
        public long Credits;
        public string Note;
    }

    /// <summary>The answer to a <see cref="WireMessageKind.SuitGearRequest"/>.</summary>
    public struct WireSuitGearReply
    {
        public long TerminalEntityId;
        public bool Ok;
        /// <summary>What a sale did, or why nothing was listed or sold. Empty for a plain list.</summary>
        public string Message;
        /// <summary>What the player wears and their fitness, for the window's top lines.</summary>
        public string Worn;
        public string Station;
        public long Balance;
        /// <summary>Empty in the answer to a sale and in a refusal.</summary>
        public WireSuitGearRow[] Rows;
    }

    public static partial class FactionsWire
    {
        private const int MaxSuitGearRows = 32;

        /// <param name="id">A row's <see cref="WireSuitGearRow.Id"/> to buy it; empty for the list.</param>
        public static byte[] WriteSuitGearRequest(long terminalEntityId, string id, long maxCredits)
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms, Encoding.UTF8))
            {
                WriteHeader(w, WireMessageKind.SuitGearRequest);
                w.Write(terminalEntityId);
                w.Write(id ?? "");
                w.Write(maxCredits);
                return ms.ToArray();
            }
        }

        public static bool TryReadSuitGearRequest(byte[] data, out long terminalEntityId, out string id, out long maxCredits)
        {
            terminalEntityId = 0;
            id = null;
            maxCredits = 0;
            try
            {
                using (var ms = new MemoryStream(data))
                using (var r = new WireReader(ms))
                {
                    WireMessageKind kind;
                    if (!ReadHeader(r, out kind) || kind != WireMessageKind.SuitGearRequest) return false;
                    long readTerminal = r.ReadInt64();
                    string readId = r.ReadString();
                    long readMax = r.ReadInt64();
                    if (readId.Length > MaxCommandTokenLength) return false;
                    terminalEntityId = readTerminal;
                    id = readId;
                    maxCredits = readMax;
                    return true;
                }
            }
            catch { return false; }
        }

        public static byte[] WriteSuitGearReply(WireSuitGearReply reply)
        {
            using (var ms = new MemoryStream())
            using (var w = new BinaryWriter(ms, Encoding.UTF8))
            {
                WriteHeader(w, WireMessageKind.SuitGearReply);
                w.Write(reply.TerminalEntityId);
                w.Write(reply.Ok);
                w.Write(reply.Message ?? "");
                w.Write(reply.Worn ?? "");
                w.Write(reply.Station ?? "");
                w.Write(reply.Balance);
                int count = reply.Rows == null ? 0 : Math.Min(reply.Rows.Length, MaxSuitGearRows);
                w.Write(count);
                for (int i = 0; i < count; i++)
                {
                    int frame = WireFrame.Begin(w);
                    w.Write(reply.Rows[i].Id ?? "");
                    w.Write(reply.Rows[i].Name ?? "");
                    w.Write(reply.Rows[i].Effect ?? "");
                    w.Write(reply.Rows[i].Credits);
                    w.Write(reply.Rows[i].Note ?? "");
                    WireFrame.End(w, frame);
                }
                return ms.ToArray();
            }
        }

        public static bool TryReadSuitGearReply(byte[] data, out WireSuitGearReply reply)
        {
            reply = default(WireSuitGearReply);
            try
            {
                using (var ms = new MemoryStream(data))
                using (var r = new WireReader(ms))
                {
                    WireMessageKind kind;
                    if (!ReadHeader(r, out kind) || kind != WireMessageKind.SuitGearReply) return false;
                    var read = new WireSuitGearReply
                    {
                        TerminalEntityId = r.ReadInt64(),
                        Ok = r.ReadBoolean(),
                        Message = r.ReadString(),
                        Worn = r.ReadString(),
                        Station = r.ReadString(),
                        Balance = r.ReadInt64(),
                    };
                    int count = r.ReadInt32();
                    if (count < 0 || count > MaxSuitGearRows) return false;
                    read.Rows = new WireSuitGearRow[count];
                    for (int i = 0; i < count; i++)
                    {
                        r.Enter();
                        read.Rows[i].Id = r.ReadString();
                        read.Rows[i].Name = r.ReadString();
                        read.Rows[i].Effect = r.ReadString();
                        read.Rows[i].Credits = r.ReadInt64();
                        read.Rows[i].Note = r.ReadString();
                        r.Leave();
                    }
                    reply = read;
                    return true;
                }
            }
            catch { return false; }
        }
    }
}
