using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace PokeModelExporter.Sword.Vfx
{
    // A Sword/Shield battle sequence (.bseq, battle/waza/sequence/: moves ewNNN, G-Max egNNN_SPECIES, scenes ee / bk / d...).
    // Our own reader, decoded from the files (docs: Docs/swsh-vfx-research.md). It is the 3DS games' SESD made
    // self-describing; every one of the game's 1551 files reads exactly to its end with this layout:
    //   0x00 "SESD"  0x04 u32 version (4)  0x08 u32 0  0x0C u32 length in frames (30 fps)
    //   0x10 u32 0x20  0x14 u32 command type count (385)
    //   0x18 command types: { u64 name hash, u32 argument size } x count (the game's whole command set, the same in
    //        every file; a record names its command by hash, so the type's index here is a stable id)
    //   records until a u32 0xFFFFFFFF:
    //        u32 start frame, u32 end frame, u32 object slot (a per-file number: one particle, the camera, a sound...),
    //        32 x { u64 condition key hash, u32 required value (0 = any) }  (the same 32 keys in every record),
    //        u64 command hash, the command's arguments (the size its type gives).
    // Condition values are global ids (key 1, the user's side, takes 1 = the player's side, 2 = the foe's...): a record
    // runs when every non-zero value matches the battle.
    public sealed class SwshSequence
    {
        public const int ConditionCount = 32;

        public sealed class CommandType
        {
            public int Index;
            public ulong Hash;
            public int Size;
        }

        public sealed class Record
        {
            public int Start, End, Slot;
            public uint[] Conditions = new uint[ConditionCount];
            public CommandType Type;
            public byte[] Args;
            public int Offset; // in the file (research)

            public int Command => Type.Index;
            public int Int(int byteOffset) => byteOffset + 4 <= Args.Length ? BitConverter.ToInt32(Args, byteOffset) : 0;
            public float Float(int byteOffset) => byteOffset + 4 <= Args.Length ? BitConverter.ToSingle(Args, byteOffset) : 0;
            public string Text(int byteOffset, int max)
            {
                int n = 0;
                while (n < max && byteOffset + n < Args.Length && Args[byteOffset + n] != 0) n++;
                return Encoding.ASCII.GetString(Args, byteOffset, n);
            }

            // "1=2" for every condition the record needs.
            public string ConditionText()
            {
                var sb = new StringBuilder();
                for (int i = 0; i < Conditions.Length; i++)
                    if (Conditions[i] != 0) sb.Append(sb.Length > 0 ? "," : "").Append(i).Append('=').Append(Conditions[i]);
                return sb.ToString();
            }
        }

        public int Version, Length;
        public readonly List<CommandType> Types = new List<CommandType>();
        public readonly ulong[] ConditionKeys = new ulong[ConditionCount];
        public readonly List<Record> Records = new List<Record>();

        public static bool IsSesd4(byte[] d) =>
            d != null && d.Length >= 0x18 && d[0] == 'S' && d[1] == 'E' && d[2] == 'S' && d[3] == 'D' && BitConverter.ToInt32(d, 4) == 4;

        public static SwshSequence Read(byte[] d)
        {
            if (!IsSesd4(d)) throw new InvalidDataException("not a version 4 SESD (Sword/Shield .bseq)");
            var s = new SwshSequence { Version = BitConverter.ToInt32(d, 4), Length = BitConverter.ToInt32(d, 0x0C) };
            int count = BitConverter.ToInt32(d, 0x14);
            var byHash = new Dictionary<ulong, CommandType>();
            int p = 0x18;
            for (int i = 0; i < count; i++, p += 12)
            {
                var t = new CommandType { Index = i, Hash = BitConverter.ToUInt64(d, p), Size = BitConverter.ToInt32(d, p + 8) };
                s.Types.Add(t);
                byHash[t.Hash] = t;
            }
            bool keys = false;
            while (p + 4 <= d.Length && BitConverter.ToUInt32(d, p) != 0xFFFFFFFF)
            {
                var r = new Record { Offset = p, Start = BitConverter.ToInt32(d, p), End = BitConverter.ToInt32(d, p + 4), Slot = BitConverter.ToInt32(d, p + 8) };
                p += 12;
                for (int k = 0; k < ConditionCount; k++, p += 12)
                {
                    if (!keys) s.ConditionKeys[k] = BitConverter.ToUInt64(d, p);
                    r.Conditions[k] = BitConverter.ToUInt32(d, p + 8);
                }
                keys = true;
                ulong hash = BitConverter.ToUInt64(d, p);
                p += 8;
                if (!byHash.TryGetValue(hash, out r.Type)) throw new InvalidDataException($"unknown command hash {hash:x16} at 0x{p - 8:x}");
                if (p + r.Type.Size > d.Length) throw new InvalidDataException($"command {r.Type.Index} at 0x{p - 8:x} runs past the end");
                r.Args = new byte[r.Type.Size];
                Buffer.BlockCopy(d, p, r.Args, 0, r.Type.Size);
                p += r.Type.Size;
                s.Records.Add(r);
            }
            return s;
        }
    }
}
