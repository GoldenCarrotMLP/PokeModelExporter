using System;
using System.Collections.Generic;
using System.Text;

namespace PokeModelExporter.Formats
{
    // A FlexBuffers reader (mtr4 2026-12-13): our own code from the public FlexBuffers format description (Google's
    // FlatBuffers documentation, "FlexBuffers"), for Pokemon Masters EX's SFF files (an "SFF\0" header of 8 bytes, then one
    // FlexBuffer: .deform, .animcol, .figure, .model, .material, .animseq). Everything is read into plain values:
    //   null, long (INT), ulong (UINT), double (FLOAT), bool, string (STRING and KEY), byte[] (BLOB),
    //   List<object> (VECTOR and the typed / fixed vectors), Dictionary<string, object> (MAP).
    // The layout: the buffer's last byte is the root's byte width, the one before it the root's packed type, and the root
    // value sits just before those. A packed type is (type << 2) | bit width (0: 8 bits, 1: 16, 2: 32, 3: 64). Scalars sit
    // inline at their parent's width; every other value is an offset, read at the parent's width and counted back from where it
    // is stored, to data whose own width is the packed type's. A vector stores its size just before its first element and,
    // untyped, one packed type byte per element after its last; a map is a vector of values preceded by its keys vector's
    // offset and that vector's width.
    public static class FlexBuffer
    {
        // The buffer's root value (bytes: the whole file; an SFF file's header is never reached, offsets point backwards from
        // the end).
        public static object Read(byte[] data)
        {
            if (data == null || data.Length < 3) throw new InvalidOperationException("too short for a FlexBuffer");
            int width = data[data.Length - 1];
            if (width != 1 && width != 2 && width != 4 && width != 8) throw new InvalidOperationException($"root width {width}");
            byte packed = data[data.Length - 2];
            int at = data.Length - 2 - width;
            if (at < 0) throw new InvalidOperationException("root out of the buffer");
            return Value(data, at, width, packed, 0);
        }

        // Whether bytes start with "SFF\0" (Pokemon Masters EX's serialised files).
        public static bool IsSff(byte[] data) => data != null && data.Length >= 8 && data[0] == (byte)'S' && data[1] == (byte)'F' && data[2] == (byte)'F' && data[3] == 0;

        const int MaxDepth = 64;

        static object Value(byte[] d, int at, int parentWidth, byte packed, int depth)
        {
            if (depth > MaxDepth) throw new InvalidOperationException("nested too deep");
            int type = packed >> 2, width = 1 << (packed & 3);
            switch (type)
            {
                case 0: return null;
                case 1: return Int(d, at, parentWidth);
                case 2: return UInt(d, at, parentWidth);
                case 3: return Float(d, at, parentWidth);
                case 26: return UInt(d, at, parentWidth) != 0;
            }
            long target = at - (long)UInt(d, at, parentWidth);
            if (target < 0 || target >= d.Length) throw new InvalidOperationException($"offset out of the buffer at {at}");
            int t = (int)target;
            switch (type)
            {
                case 4: // KEY: NUL-terminated
                {
                    int end = t;
                    while (end < d.Length && d[end] != 0) end++;
                    return Encoding.UTF8.GetString(d, t, end - t);
                }
                case 5: // STRING: size, bytes, NUL
                {
                    int n = Size(d, t, width);
                    return Encoding.UTF8.GetString(d, t, n);
                }
                case 6: return Int(d, t, width);
                case 7: return UInt(d, t, width);
                case 8: return Float(d, t, width);
                case 9: // MAP
                case 10: // VECTOR
                {
                    int n = Size(d, t, width);
                    int types = t + n * width;
                    if (types + n > d.Length) throw new InvalidOperationException($"vector at {t} runs past the buffer");
                    var list = new List<object>(n);
                    for (int i = 0; i < n; i++) list.Add(Value(d, t + i * width, width, d[types + i], depth + 1));
                    if (type == 10) return list;
                    // keys: an offset to a typed vector of keys, and its width, before the size
                    int keysAt = t - 3 * width, keysWidth = (int)UInt(d, t - 2 * width, width);
                    long keys = keysAt - (long)UInt(d, keysAt, width);
                    var map = new Dictionary<string, object>(StringComparer.Ordinal);
                    for (int i = 0; i < n; i++)
                    {
                        string key = Value(d, (int)keys + i * keysWidth, keysWidth, (4 << 2), depth + 1) as string ?? "";
                        map[key] = list[i];
                    }
                    return map;
                }
                case 25: // BLOB
                {
                    int n = Size(d, t, width);
                    var blob = new byte[n];
                    Buffer.BlockCopy(d, t, blob, 0, n);
                    return blob;
                }
            }
            int element, count;
            if (type >= 11 && type <= 15) { element = type - 10; count = Size(d, t, width); } // VECTOR_INT .. VECTOR_KEY (15: strings, deprecated)
            else if (type == 36) { element = 26; count = Size(d, t, width); } // VECTOR_BOOL
            else if (type >= 16 && type <= 24) { element = 1 + (type - 16) % 3; count = 2 + (type - 16) / 3; } // VECTOR_INT2 .. VECTOR_FLOAT4
            else throw new InvalidOperationException($"FlexBuffer type {type} at {at}");
            var typed = new List<object>(count);
            for (int i = 0; i < count; i++) typed.Add(Value(d, t + i * width, width, (byte)((element << 2) | (packed & 3)), depth + 1));
            return typed;
        }

        static int Size(byte[] d, int at, int width)
        {
            ulong n = UInt(d, at - width, width);
            if (n > int.MaxValue || at + (long)n > d.Length) throw new InvalidOperationException($"size {n} at {at} runs past the buffer");
            return (int)n;
        }

        static ulong UInt(byte[] d, int at, int width)
        {
            if (at < 0 || at + width > d.Length) throw new InvalidOperationException($"read past the buffer at {at}");
            switch (width)
            {
                case 1: return d[at];
                case 2: return BitConverter.ToUInt16(d, at);
                case 4: return BitConverter.ToUInt32(d, at);
                default: return BitConverter.ToUInt64(d, at);
            }
        }

        static long Int(byte[] d, int at, int width)
        {
            if (at < 0 || at + width > d.Length) throw new InvalidOperationException($"read past the buffer at {at}");
            switch (width)
            {
                case 1: return (sbyte)d[at];
                case 2: return BitConverter.ToInt16(d, at);
                case 4: return BitConverter.ToInt32(d, at);
                default: return BitConverter.ToInt64(d, at);
            }
        }

        static double Float(byte[] d, int at, int width)
        {
            if (at < 0 || at + width > d.Length) throw new InvalidOperationException($"read past the buffer at {at}");
            return width == 8 ? BitConverter.ToDouble(d, at) : width == 4 ? BitConverter.ToSingle(d, at) : 0;
        }

        // Helpers for walking a read tree.
        public static List<object> List(object v) => v as List<object>;
        public static object At(object v, int i) => v is List<object> l && i >= 0 && i < l.Count ? l[i] : null;
        public static double Number(object v) => v switch { double f => f, long i => i, ulong u => u, bool b => b ? 1 : 0, _ => 0 };
        public static int Integer(object v) => v switch { long i => (int)i, ulong u => (int)u, double f => (int)f, bool b => b ? 1 : 0, _ => -1 };
        public static bool Flag(object v) => v switch { bool b => b, long i => i != 0, ulong u => u != 0, _ => false };
    }
}
