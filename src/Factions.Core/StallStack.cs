using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text;

namespace Factions.Core
{
    /// <summary>
    /// The text of a <c>FACTIONS_STALL_STACK</c> entry: the game thread's managed stack, read by the stall
    /// watchdog once a stall has run long enough that something outside the Factions update is the likely
    /// holder.
    ///
    /// <para><b>Why.</b> Production Main froze twice for 41-42 s on 2026-12-16/17 with
    /// <c>FACTIONS_STALL ... section=outside</c>, each freeze ending in the same 0.2 s as the only
    /// player's disconnect (FAC-688). <c>section=outside</c> says only that the game thread was not in
    /// Factions code; nothing named the frame it was in.</para>
    ///
    /// <para>One multi-line entry: a header of <c>key=value</c> fields, then one <c>  at</c> line per
    /// frame, innermost first, at most <see cref="MaxFrames"/>.</para>
    /// </summary>
    public static class StallStack
    {
        public const int MaxFrames = 120;

        /// <param name="managed">The managed <c>Thread.ThreadState</c> read before suspending.</param>
        /// <param name="native">Windows' state and wait reason for the thread, read before suspending
        /// (<c>Wait/UserRequest</c>, <c>Running</c>, ...), or <c>-</c>.</param>
        /// <param name="result"><c>ok</c>; <c>moved</c> when the game thread had left the stall by the
        /// time it was suspended; <c>noThread</c>; or <c>failed:&lt;exception type&gt;</c>.</param>
        /// <param name="frames">Already formatted frames, innermost first; null when none were read.</param>
        public static string Format(string section, double elapsedMs, int shot, int shots, string managed,
                                    string native, double suspendMs, string result, IList<string> frames)
        {
            int n = frames == null ? 0 : frames.Count;
            var sb = new StringBuilder(96 + 64 * Math.Min(n, MaxFrames));
            sb.Append("FACTIONS_STALL_STACK section=").Append(section)
              .Append(" elapsedMs=").Append(elapsedMs.ToString("F0", CultureInfo.InvariantCulture))
              .Append(" shot=").Append(shot).Append('/').Append(shots)
              .Append(" managed=").Append(managed)
              .Append(" native=").Append(native)
              .Append(" suspendMs=").Append(suspendMs.ToString("F1", CultureInfo.InvariantCulture))
              .Append(" frames=").Append(n)
              .Append(" result=").Append(result);
            int shown = Math.Min(n, MaxFrames);
            for (int i = 0; i < shown; i++) sb.Append("\n  at ").Append(frames[i]);
            if (n > shown) sb.Append("\n  ... ").Append(n - shown).Append(" more");
            return sb.ToString();
        }

        /// <summary>One frame as <c>Namespace.Type.Method(ParamType, ...) [IL_xxxx]</c>. Never throws.</summary>
        public static string Frame(StackFrame frame)
        {
            if (frame == null) return "<null>";
            try
            {
                MethodBase m = frame.GetMethod();
                if (m == null) return "<unknown>";
                var sb = new StringBuilder(80);
                Type d = m.DeclaringType;
                sb.Append(d != null ? d.FullName : "<dynamic>").Append('.').Append(m.Name).Append('(');
                try
                {
                    ParameterInfo[] ps = m.GetParameters();
                    for (int i = 0; i < ps.Length; i++)
                    {
                        if (i > 0) sb.Append(", ");
                        sb.Append(ps[i].ParameterType != null ? ps[i].ParameterType.Name : "?");
                    }
                }
                catch (Exception)
                {
                    sb.Append('?');
                }
                sb.Append(')');
                int il = frame.GetILOffset();
                if (il >= 0) sb.Append(" [IL_").Append(il.ToString("X4", CultureInfo.InvariantCulture)).Append(']');
                return sb.ToString();
            }
            catch (Exception ex)
            {
                return "<unreadable: " + ex.GetType().Name + ">";
            }
        }

        /// <summary>Every frame of <paramref name="trace"/>, formatted; an empty list for null.</summary>
        public static List<string> Frames(StackTrace trace)
        {
            var list = new List<string>();
            if (trace == null) return list;
            int n = trace.FrameCount;
            for (int i = 0; i < n; i++) list.Add(Frame(trace.GetFrame(i)));
            return list;
        }
    }
}
