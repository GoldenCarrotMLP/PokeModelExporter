using System;
using System.Text;

namespace PokeModelExporter.Ctr
{
    // A loose GF texture (3DS): a blob of its own, not inside a model pack. Ultra Sun/Moon's battle resources (GARC a/0/8/7,
    // LZ11 like the rest) hold the Z-Moves' title-card names this way (entries 28-58 ez_2_<move>_name*.tga, 59-76
    // ez_cmn_name_01..18.tga, one per type), which the scripts' command 91 puts into a texture unit of a banner model's
    // material. Layout (the same section a pack's textures use): u32 version (0x15041213), u32 section count (1), the
    // "texture" section (8-byte name, u32 length, u32 padding), u32 data size, 12 bytes, 64-byte name, u16 width,
    // height, PICA format, mip count, 16 bytes, then the PICA data (PicaTexture).
    public static class GfTexture
    {
        public const uint Version = 0x15041213;

        // A loose texture blob (already decompressed).
        public static bool IsTexture(byte[] d) =>
            d != null && d.Length > 0x80 && Encoding.ASCII.GetString(d, 8, 7) == "texture";

        // The texture's name, size and RGBA8 pixels (rows from the top); Rgba null for a format PicaTexture can't read.
        public static GfModelPack.Texture Read(byte[] d)
        {
            if (!IsTexture(d)) throw new System.IO.InvalidDataException("not a GF texture");
            int o = 8 + 0x10; // past the section header
            string name = CString(d, o + 0x10, 0x40);
            int p = o + 0x50;
            var t = new GfModelPack.Texture
            {
                Name = name,
                Width = BitConverter.ToUInt16(d, p), Height = BitConverter.ToUInt16(d, p + 2),
                Format = BitConverter.ToUInt16(d, p + 4), Mips = BitConverter.ToUInt16(d, p + 6),
            };
            try { t.Rgba = PicaTexture.Decode(d, p + 0x18, t.Width, t.Height, t.Format); }
            catch (NotSupportedException) { t.Rgba = null; }
            return t;
        }

        static string CString(byte[] d, int o, int max)
        {
            int n = 0;
            while (n < max && o + n < d.Length && d[o + n] != 0) n++;
            return Encoding.ASCII.GetString(d, o, n);
        }
    }
}
