using System;
using System.Collections.Generic;
using System.Text;

namespace PokeModelExporter.Formats
{
    // A Lua 5.4 binary chunk (luac output: "\x1bLua" 0x54), read from the public format of Lua 5.4's lundump.c (MIT): each
    // function's instructions, constants and nested functions. The Trinity games (Scarlet/Violet, Legends Z-A) keep their
    // event scripts as such chunks (script/lua/bin/release/<name>/<name>.blua: Haxe compiled to Lua); EventScenes reads
    // which message labels an event shows before its battle. Debug information is read past, not kept.
    public sealed class LuaChunk
    {
        public sealed class Function
        {
            public uint[] Code = Array.Empty<uint>();
            public object[] Constants = Array.Empty<object>(); // null, bool, long, double or string
            public readonly List<Function> Protos = new List<Function>();
            public int LineDefined;
        }

        public Function Main;

        // Every function of the chunk, depth first (the main function first).
        public IEnumerable<Function> All()
        {
            var stack = new Stack<Function>();
            if (Main != null) stack.Push(Main);
            while (stack.Count > 0)
            {
                var f = stack.Pop();
                yield return f;
                for (int i = f.Protos.Count - 1; i >= 0; i--) stack.Push(f.Protos[i]);
            }
        }

        byte[] _b;
        int _p;

        public static LuaChunk Read(byte[] data)
        {
            if (data == null || data.Length < 32 || data[0] != 0x1B || data[1] != (byte)'L' || data[2] != (byte)'u' || data[3] != (byte)'a' || data[4] != 0x54)
                throw new InvalidOperationException("not a Lua 5.4 chunk");
            var chunk = new LuaChunk { _b = data };
            // signature 4, version 1, format 1, LUAC_DATA 6, sizes of Instruction / lua_Integer / lua_Number 3, LUAC_INT 8,
            // LUAC_NUM 8, then the main function's upvalue count.
            if (data[12] != 4 || data[13] != 8 || data[14] != 8) throw new InvalidOperationException("unexpected Lua 5.4 type sizes");
            chunk._p = 4 + 1 + 1 + 6 + 3 + 8 + 8 + 1;
            chunk.Main = chunk.ReadFunction();
            chunk._b = null;
            return chunk;
        }

        byte Byte() => _b[_p++];

        // lundump's loadUnsigned: 7 bits per byte, most significant first, the last byte has its high bit set.
        long Unsigned()
        {
            long x = 0;
            while (true)
            {
                byte b = Byte();
                x = (x << 7) | (long)(b & 0x7F);
                if ((b & 0x80) != 0) return x;
            }
        }

        string Str()
        {
            long n = Unsigned();
            if (n == 0) return null;
            n--;
            string s = Encoding.UTF8.GetString(_b, _p, (int)n);
            _p += (int)n;
            return s;
        }

        Function ReadFunction()
        {
            var f = new Function();
            Str(); // source
            f.LineDefined = (int)Unsigned();
            Unsigned(); // lastlinedefined
            _p += 3;   // numparams, is_vararg, maxstacksize
            int n = (int)Unsigned();
            f.Code = new uint[n];
            for (int i = 0; i < n; i++) { f.Code[i] = BitConverter.ToUInt32(_b, _p); _p += 4; }
            n = (int)Unsigned();
            f.Constants = new object[n];
            for (int i = 0; i < n; i++)
            {
                byte t = Byte();
                switch (t)
                {
                    case 0x00: f.Constants[i] = null; break;                           // nil
                    case 0x01: f.Constants[i] = false; break;                          // false
                    case 0x11: f.Constants[i] = true; break;                           // true
                    case 0x03: f.Constants[i] = BitConverter.ToInt64(_b, _p); _p += 8; break;  // integer
                    case 0x13: f.Constants[i] = BitConverter.ToDouble(_b, _p); _p += 8; break; // float
                    case 0x04: case 0x14: f.Constants[i] = Str(); break;               // short / long string
                    default: throw new InvalidOperationException($"Lua constant type 0x{t:X2} at {_p - 1}");
                }
            }
            n = (int)Unsigned();
            _p += 3 * n; // upvalues: instack, idx, kind
            n = (int)Unsigned();
            for (int i = 0; i < n; i++) f.Protos.Add(ReadFunction());
            // debug: lineinfo, abslineinfo, locvars, upvalue names
            n = (int)Unsigned(); _p += n;
            n = (int)Unsigned(); for (int i = 0; i < n; i++) { Unsigned(); Unsigned(); }
            n = (int)Unsigned(); for (int i = 0; i < n; i++) { Str(); Unsigned(); Unsigned(); }
            n = (int)Unsigned(); for (int i = 0; i < n; i++) Str();
            return f;
        }

        // Lua 5.4's opcodes (lopcodes.h), by number.
        public enum Op
        {
            MOVE, LOADI, LOADF, LOADK, LOADKX, LOADFALSE, LFALSESKIP, LOADTRUE, LOADNIL, GETUPVAL, SETUPVAL, GETTABUP, GETTABLE,
            GETI, GETFIELD, SETTABUP, SETTABLE, SETI, SETFIELD, NEWTABLE, SELF, ADDI, ADDK, SUBK, MULK, MODK, POWK, DIVK, IDIVK,
            BANDK, BORK, BXORK, SHRI, SHLI, ADD, SUB, MUL, MOD, POW, DIV, IDIV, BAND, BOR, BXOR, SHL, SHR, MMBIN, MMBINI, MMBINK,
            UNM, BNOT, NOT, LEN, CONCAT, CLOSE, TBC, JMP, EQ, LT, LE, EQK, EQI, LTI, LEI, GTI, GEI, TEST, TESTSET, CALL, TAILCALL,
            RETURN, RETURN0, RETURN1, FORLOOP, FORPREP, TFORPREP, TFORCALL, TFORLOOP, SETLIST, CLOSURE, VARARG, VARARGPREP, EXTRAARG,
        }

        // An instruction's fields (iABC: op 7, A 8, k 1, B 8, C 8; iABx: Bx 17; isJ: sJ 25).
        public static Op OpOf(uint i) => (Op)(i & 0x7F);
        public static int A(uint i) => (int)((i >> 7) & 0xFF);
        public static bool K(uint i) => ((i >> 15) & 1) != 0;
        public static int B(uint i) => (int)((i >> 16) & 0xFF);
        public static int C(uint i) => (int)((i >> 24) & 0xFF);
        public static int Bx(uint i) => (int)(i >> 15);
        public static int SJ(uint i) => (int)((i >> 7) & 0x1FFFFFF) - 0xFFFFFF;
    }
}
