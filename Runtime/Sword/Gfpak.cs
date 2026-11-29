using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using PokeModelExporter.Formats;

namespace PokeModelExporter.Sword
{
    // Sword/Shield's file archive (.gfpak, magic GFLXPACK). Our own reader from public format notes
    // (the header as documented around PokeDocs / community wikis); entries are only compressed, never encrypted.
    //   0x00 "GFLXPACK"  0x08 u32 version (0x1000)  0x0C u32 relocated
    //   0x10 u32 file count  0x14 u32 folder count
    //   0x18 u64 file table  0x20 u64 full-path hash table (u64 per file)  0x28 u64 offset per folder (inline)
    //   folder: u64 path hash, u32 count, u32 pad, then per file { u64 file-name hash, u32 file index, u32 pad }
    //   file:   u16 level, u16 compression (0 none, 1 zlib, 2 LZ4, 3 Oodle), u32 size, u32 packed size, u32 pad, u64 offset
    // Names are only stored as FNV-1a 64 hashes; Hash() lets callers match the names they expect.
    public sealed class Gfpak
    {
        public sealed class Entry
        {
            public int Index;
            public ulong PathHash, NameHash, FolderHash;
            public int Compression;
            public uint Size, PackedSize;
            public long Offset;
            public string Name; // when a caller resolved it (Resolve)
        }

        readonly byte[] _data;
        readonly Oodle _oodle;
        public readonly List<Entry> Entries = new List<Entry>();

        public Gfpak(byte[] data, Oodle oodle = null)
        {
            _data = data;
            _oodle = oodle;
            if (Encoding.ASCII.GetString(data, 0, 8) != "GFLXPACK") throw new InvalidDataException("not a GFLXPACK archive");
            int files = BitConverter.ToInt32(data, 0x10), folders = BitConverter.ToInt32(data, 0x14);
            long fileTable = BitConverter.ToInt64(data, 0x18), hashTable = BitConverter.ToInt64(data, 0x20);
            const int folderTable = 0x28; // the folder offsets follow the header inline
            for (int i = 0; i < files; i++)
            {
                long p = fileTable + 24L * i;
                Entries.Add(new Entry
                {
                    Index = i,
                    PathHash = BitConverter.ToUInt64(data, (int)(hashTable + 8L * i)),
                    Compression = BitConverter.ToUInt16(data, (int)p + 2),
                    Size = BitConverter.ToUInt32(data, (int)p + 4),
                    PackedSize = BitConverter.ToUInt32(data, (int)p + 8),
                    Offset = BitConverter.ToInt64(data, (int)p + 16),
                });
            }
            for (int f = 0; f < folders; f++)
            {
                int p = (int)BitConverter.ToInt64(data, (int)(folderTable + 8L * f));
                ulong folderHash = BitConverter.ToUInt64(data, p);
                int count = BitConverter.ToInt32(data, p + 8);
                for (int k = 0; k < count; k++)
                {
                    int e = p + 16 + 16 * k;
                    int index = BitConverter.ToInt32(data, e + 8);
                    if (index < 0 || index >= Entries.Count) continue;
                    Entries[index].NameHash = BitConverter.ToUInt64(data, e);
                    Entries[index].FolderHash = folderHash;
                }
            }
        }

        public static ulong Hash(string s)
        {
            ulong h = 0xCBF29CE484222645;
            foreach (byte b in Encoding.UTF8.GetBytes(s)) { h ^= b; h *= 0x100000001B3; }
            return h;
        }

        // Names the files whose name hash matches one of these candidates.
        public void Resolve(IEnumerable<string> names)
        {
            var map = new Dictionary<ulong, string>();
            foreach (var n in names) map[Hash(n)] = n;
            foreach (var e in Entries)
                if (e.Name == null && map.TryGetValue(e.NameHash, out var n)) e.Name = n;
        }

        public Entry Find(string name)
        {
            ulong h = Hash(name);
            return Entries.Find(e => e.NameHash == h);
        }

        public byte[] Read(Entry e)
        {
            switch (e.Compression)
            {
                case 0:
                    var raw = new byte[e.Size];
                    Buffer.BlockCopy(_data, (int)e.Offset, raw, 0, (int)e.Size);
                    return raw;
                case 1:
                    using (var z = new DeflateStream(new MemoryStream(_data, (int)e.Offset + 2, (int)e.PackedSize - 2), CompressionMode.Decompress))
                    {
                        var o = new byte[e.Size];
                        int got = 0, n;
                        while (got < o.Length && (n = z.Read(o, got, o.Length - got)) > 0) got += n;
                        return o;
                    }
                case 2:
                    return Lz4Block(_data, (int)e.Offset, (int)e.PackedSize, (int)e.Size);
                case 3:
                    if (_oodle == null) throw new InvalidOperationException("Oodle-compressed entry: pass the player's oo2core DLL");
                    return _oodle.Decompress(_data, (int)e.Offset, (int)e.PackedSize, e.Size);
                default:
                    throw new InvalidDataException($"unknown compression {e.Compression}");
            }
        }

        // An LZ4 block (no frame): sequences of literals + (offset, match), per the public LZ4 block format spec.
        static byte[] Lz4Block(byte[] src, int at, int length, int size)
        {
            var dst = new byte[size];
            int s = at, end = at + length, d = 0;
            while (s < end)
            {
                int token = src[s++];
                int lit = token >> 4;
                if (lit == 15) { int b; do { b = src[s++]; lit += b; } while (b == 255); }
                Buffer.BlockCopy(src, s, dst, d, lit);
                s += lit; d += lit;
                if (s >= end) break;
                int offset = src[s] | (src[s + 1] << 8);
                s += 2;
                int match = token & 15;
                if (match == 15) { int b; do { b = src[s++]; match += b; } while (b == 255); }
                match += 4;
                for (int i = 0; i < match; i++, d++) dst[d] = dst[d - offset];
            }
            return dst;
        }
    }
}
