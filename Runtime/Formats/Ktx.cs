using System;
using System.Text;

namespace PokeModelExporter.Formats
{
    // A KTX 1.1 texture (mtr1 2026-12-13, Pokemon Masters EX): the 64-byte header (identifier, endianness 0x04030201, the
    // GL type / format / internal format, size, array elements, faces, mip levels, key/value bytes), its key/value pairs
    // (Masters EX: "KTXOrientation" = "S=r,T=d", rows top-down; its EX copies spell it "KTXorientation"), then each mip
    // level as a uint32 size and its data. Read: the header, the pairs and level 0 of a plain 2D texture. Our own code from
    // the Khronos KTX 1.1 specification.
    public sealed class Ktx
    {
        static readonly byte[] Identifier = { 0xAB, 0x4B, 0x54, 0x58, 0x20, 0x31, 0x31, 0xBB, 0x0D, 0x0A, 0x1A, 0x0A };

        public int GlType, GlFormat, GlInternalFormat, GlBaseInternalFormat, Width, Height, Levels;
        public string Orientation; // the KTXOrientation value ("S=r,T=d"), or null
        public byte[] Data;        // the whole file
        public int Level0, Level0Size; // where level 0's data starts, and its size

        public static bool IsKtx(byte[] file)
        {
            if (file == null || file.Length < 64) return false;
            for (int i = 0; i < Identifier.Length; i++) if (file[i] != Identifier[i]) return false;
            return true;
        }

        public static Ktx Read(byte[] file)
        {
            if (!IsKtx(file)) throw new InvalidOperationException("not a KTX 1.1 file");
            if (BitConverter.ToUInt32(file, 12) != 0x04030201) throw new NotSupportedException("big-endian KTX");
            int U(int at) => (int)BitConverter.ToUInt32(file, at);
            var k = new Ktx
            {
                Data = file,
                GlType = U(16), GlFormat = U(24), GlInternalFormat = U(28), GlBaseInternalFormat = U(32),
                Width = U(36), Height = Math.Max(1, U(40)), Levels = Math.Max(1, U(56)),
            };
            if (U(44) > 1 || U(48) > 1 || U(52) > 1) throw new NotSupportedException("only plain 2D KTX textures (no depth, arrays or cube faces)");
            int kv = U(60), at = 64, end = 64 + kv;
            while (at + 4 <= end)
            {
                int size = U(at);
                if (size <= 0 || at + 4 + size > end) break;
                int zero = Array.IndexOf(file, (byte)0, at + 4, size);
                if (zero > 0)
                {
                    string key = Encoding.UTF8.GetString(file, at + 4, zero - at - 4);
                    string value = Encoding.UTF8.GetString(file, zero + 1, Math.Max(0, at + 4 + size - zero - 1)).TrimEnd('\0');
                    if (string.Equals(key, "KTXOrientation", StringComparison.OrdinalIgnoreCase)) k.Orientation = value;
                }
                at += 4 + size;
                at += (4 - at % 4) % 4; // (each pair padded to 4 bytes)
            }
            k.Level0Size = U(64 + kv);
            k.Level0 = 64 + kv + 4;
            if (k.Level0 + k.Level0Size > file.Length) throw new InvalidOperationException("KTX level 0 runs past the file's end");
            return k;
        }

        // Level 0 as RGBA32, rows as stored (with "T=d" the first row is the image's top, which is also glTF's and a PNG's
        // first row). ETC2 / EAC only (Etc2).
        public byte[] DecodeRgba() => Etc2.Decode(Data, Level0, Width, Height, GlInternalFormat);

        public string FormatName => GlInternalFormat switch
        {
            Etc2.Rgb8 => "ETC2 RGB8",
            Etc2.Srgb8 => "ETC2 sRGB8",
            Etc2.Rgba8Eac => "ETC2 RGBA8 (EAC alpha)",
            Etc2.Srgb8Alpha8Eac => "ETC2 sRGB8 A8 (EAC alpha)",
            _ => $"0x{GlInternalFormat:X4}",
        };
    }
}
