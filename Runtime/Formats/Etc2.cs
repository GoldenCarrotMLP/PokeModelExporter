using System;

namespace PokeModelExporter.Formats
{
    // ETC2 / EAC texture decoding (mtr1 2026-12-13, Pokemon Masters EX's KTX textures): our own code, written from the public
    // specification (the Khronos Data Format Specification's ETC2 chapter; OpenGL ES 3.0 Annex C). Two formats:
    //   GL_COMPRESSED_RGB8_ETC2 (0x9274; sRGB 0x9275): 8 bytes per 4 x 4 block, colour only.
    //   GL_COMPRESSED_RGBA8_ETC2_EAC (0x9278; sRGB 0x9279): 16 bytes per block, the EAC alpha block first, then the colour block.
    // Blocks are stored a row of blocks at a time from the image's first row; each block is a 64-bit big-endian number.
    // A colour block is one of five modes, told apart by the "diff" bit (33) and whether the differential colours overflow:
    //   individual (diff 0): two 4-bit base colours, a table each, the sub-blocks side by side or stacked (flip bit 32);
    //   differential (diff 1): a 5-bit base colour and a 3-bit signed delta for the second;
    //   T (red overflows), H (green overflows): two 4-bit colours and a distance, four paint colours;
    //   planar (blue overflows): three 6/7/6-bit colours (origin, horizontal, vertical) blended over the block.
    // Pixels in a block are numbered k = x * 4 + y (down the first column first); a colour block's 2-bit index is bit k of
    // its low word (lsb) and bit k + 16 (msb); an alpha block's 3-bit index for k sits at bits 45 - 3k .. 47 - 3k.
    public static class Etc2
    {
        public const int Rgb8 = 0x9274, Srgb8 = 0x9275, Rgba8Eac = 0x9278, Srgb8Alpha8Eac = 0x9279;

        public static bool Supports(int glInternalFormat) =>
            glInternalFormat == Rgb8 || glInternalFormat == Srgb8 || glInternalFormat == Rgba8Eac || glInternalFormat == Srgb8Alpha8Eac;

        public static bool HasAlpha(int glInternalFormat) => glInternalFormat == Rgba8Eac || glInternalFormat == Srgb8Alpha8Eac;

        // Bytes one level takes.
        public static int Size(int glInternalFormat, int width, int height) =>
            ((width + 3) / 4) * ((height + 3) / 4) * (HasAlpha(glInternalFormat) ? 16 : 8);

        // One level as RGBA32, its rows in the order the blocks are stored (KTX "T=d": the first row is the image's top).
        public static byte[] Decode(byte[] data, int offset, int width, int height, int glInternalFormat)
        {
            if (!Supports(glInternalFormat)) throw new NotSupportedException($"not an ETC2 format: 0x{glInternalFormat:X4}");
            bool alpha = HasAlpha(glInternalFormat);
            int blockSize = alpha ? 16 : 8, bw = (width + 3) / 4, bh = (height + 3) / 4;
            if (data.Length - offset < bw * bh * blockSize) throw new ArgumentException("ETC2 data shorter than its size");
            var rgba = new byte[width * height * 4];
            var color = new int[16 * 3];
            var a = new int[16];
            int at = offset;
            for (int by = 0; by < bh; by++)
                for (int bx = 0; bx < bw; bx++)
                {
                    if (alpha) { AlphaBlock(BigEndian(data, at), a); at += 8; }
                    ColorBlock(BigEndian(data, at), color);
                    at += 8;
                    for (int x = 0; x < 4; x++)
                        for (int y = 0; y < 4; y++)
                        {
                            int px = bx * 4 + x, py = by * 4 + y;
                            if (px >= width || py >= height) continue;
                            int k = x * 4 + y, o = (py * width + px) * 4;
                            rgba[o] = (byte)color[k * 3];
                            rgba[o + 1] = (byte)color[k * 3 + 1];
                            rgba[o + 2] = (byte)color[k * 3 + 2];
                            rgba[o + 3] = alpha ? (byte)a[k] : (byte)255;
                        }
                }
            return rgba;
        }

        static ulong BigEndian(byte[] d, int o)
        {
            ulong v = 0;
            for (int i = 0; i < 8; i++) v = (v << 8) | d[o + i];
            return v;
        }

        // The individual / differential modes' intensity tables (small, large), by table codeword.
        static readonly int[] Intensity = { 2, 8, 5, 17, 9, 29, 13, 42, 18, 60, 24, 80, 33, 106, 47, 183 };
        // The T / H modes' distances.
        static readonly int[] Distance = { 3, 6, 11, 16, 23, 32, 41, 64 };
        // EAC's modifier tables (16 tables of 8).
        static readonly int[] AlphaModifiers =
        {
            -3, -6, -9, -15, 2, 5, 8, 14,
            -3, -7, -10, -13, 2, 6, 9, 12,
            -2, -5, -8, -13, 1, 4, 7, 12,
            -2, -4, -6, -13, 1, 3, 5, 12,
            -3, -6, -8, -12, 2, 5, 7, 11,
            -3, -7, -9, -11, 2, 6, 8, 10,
            -4, -7, -8, -11, 3, 6, 7, 10,
            -3, -5, -8, -11, 2, 4, 7, 10,
            -2, -6, -8, -10, 1, 5, 7, 9,
            -2, -5, -8, -10, 1, 4, 7, 9,
            -2, -4, -8, -10, 1, 3, 7, 9,
            -2, -5, -7, -10, 1, 4, 6, 9,
            -3, -4, -7, -10, 2, 3, 6, 9,
            -1, -2, -3, -10, 0, 1, 2, 9,
            -4, -6, -8, -9, 3, 5, 7, 8,
            -3, -5, -7, -9, 2, 4, 6, 8,
        };

        static int Clamp(int v) => v < 0 ? 0 : v > 255 ? 255 : v;
        static int Bits(ulong b, int shift, int count) => (int)((b >> shift) & ((1UL << count) - 1));
        static int Extend4(int v) => (v << 4) | v;
        static int Extend5(int v) => (v << 3) | (v >> 2);
        static int Extend6(int v) => (v << 2) | (v >> 4);
        static int Extend7(int v) => (v << 1) | (v >> 6);
        static int Signed3(int v) => v >= 4 ? v - 8 : v;

        // The 16 pixels' RGB (k = x * 4 + y; out: k * 3 + channel).
        static void ColorBlock(ulong b, int[] o)
        {
            uint indices = (uint)(b & 0xFFFFFFFFUL);
            if (((b >> 33) & 1) == 0)
            {
                // individual: 4-bit colours R1 R2 G1 G2 B1 B2 from bit 63 down
                SubBlocks(b, indices, o,
                    Extend4(Bits(b, 60, 4)), Extend4(Bits(b, 52, 4)), Extend4(Bits(b, 44, 4)),
                    Extend4(Bits(b, 56, 4)), Extend4(Bits(b, 48, 4)), Extend4(Bits(b, 40, 4)));
                return;
            }
            int r = Bits(b, 59, 5), dr = Signed3(Bits(b, 56, 3));
            int g = Bits(b, 51, 5), dg = Signed3(Bits(b, 48, 3));
            int bl = Bits(b, 43, 5), db = Signed3(Bits(b, 40, 3));
            if (r + dr < 0 || r + dr > 31) { TMode(b, indices, o); return; }
            if (g + dg < 0 || g + dg > 31) { HMode(b, indices, o); return; }
            if (bl + db < 0 || bl + db > 31) { Planar(b, o); return; }
            SubBlocks(b, indices, o, Extend5(r), Extend5(g), Extend5(bl), Extend5(r + dr), Extend5(g + dg), Extend5(bl + db));
        }

        // The individual and differential modes: two sub-blocks (left / right, or top / bottom when flipped), each a base
        // colour moved by its table's modifier (index 0 +small, 1 +large, 2 -small, 3 -large).
        static void SubBlocks(ulong b, uint indices, int[] o, int r1, int g1, int b1, int r2, int g2, int b2)
        {
            int table1 = Bits(b, 37, 3), table2 = Bits(b, 34, 3);
            bool flip = ((b >> 32) & 1) != 0;
            for (int x = 0; x < 4; x++)
                for (int y = 0; y < 4; y++)
                {
                    int k = x * 4 + y;
                    bool second = flip ? y >= 2 : x >= 2;
                    int table = second ? table2 : table1;
                    int lsb = (int)((indices >> k) & 1), msb = (int)((indices >> (k + 16)) & 1);
                    int m = Intensity[table * 2 + lsb];
                    if (msb != 0) m = -m;
                    o[k * 3] = Clamp((second ? r2 : r1) + m);
                    o[k * 3 + 1] = Clamp((second ? g2 : g1) + m);
                    o[k * 3 + 2] = Clamp((second ? b2 : b1) + m);
                }
        }

        static void TMode(ulong b, uint indices, int[] o)
        {
            int r1 = Extend4((Bits(b, 59, 2) << 2) | Bits(b, 56, 2)), g1 = Extend4(Bits(b, 52, 4)), b1 = Extend4(Bits(b, 48, 4));
            int r2 = Extend4(Bits(b, 44, 4)), g2 = Extend4(Bits(b, 40, 4)), b2 = Extend4(Bits(b, 36, 4));
            int d = Distance[(Bits(b, 34, 2) << 1) | Bits(b, 32, 1)];
            var paint = new[]
            {
                r1, g1, b1,
                Clamp(r2 + d), Clamp(g2 + d), Clamp(b2 + d),
                r2, g2, b2,
                Clamp(r2 - d), Clamp(g2 - d), Clamp(b2 - d),
            };
            Paint(indices, paint, o);
        }

        static void HMode(ulong b, uint indices, int[] o)
        {
            int r1 = Extend4(Bits(b, 59, 4)), g1 = Extend4((Bits(b, 56, 3) << 1) | Bits(b, 52, 1)), b1 = Extend4((Bits(b, 51, 1) << 3) | Bits(b, 47, 3));
            int r2 = Extend4(Bits(b, 43, 4)), g2 = Extend4(Bits(b, 39, 4)), b2 = Extend4(Bits(b, 35, 4));
            int order = ((r1 << 16) | (g1 << 8) | b1) >= ((r2 << 16) | (g2 << 8) | b2) ? 1 : 0;
            int d = Distance[(Bits(b, 34, 1) << 2) | (Bits(b, 32, 1) << 1) | order];
            var paint = new[]
            {
                Clamp(r1 + d), Clamp(g1 + d), Clamp(b1 + d),
                Clamp(r1 - d), Clamp(g1 - d), Clamp(b1 - d),
                Clamp(r2 + d), Clamp(g2 + d), Clamp(b2 + d),
                Clamp(r2 - d), Clamp(g2 - d), Clamp(b2 - d),
            };
            Paint(indices, paint, o);
        }

        static void Paint(uint indices, int[] paint, int[] o)
        {
            for (int k = 0; k < 16; k++)
            {
                int i = (int)((((indices >> (k + 16)) & 1) << 1) | ((indices >> k) & 1));
                o[k * 3] = paint[i * 3];
                o[k * 3 + 1] = paint[i * 3 + 1];
                o[k * 3 + 2] = paint[i * 3 + 2];
            }
        }

        static void Planar(ulong b, int[] o)
        {
            int ro = Extend6(Bits(b, 57, 6));
            int go = Extend7((Bits(b, 56, 1) << 6) | Bits(b, 49, 6));
            int bo = Extend6((Bits(b, 48, 1) << 5) | (Bits(b, 43, 2) << 3) | Bits(b, 39, 3));
            int rh = Extend6((Bits(b, 34, 5) << 1) | Bits(b, 32, 1));
            int gh = Extend7(Bits(b, 25, 7));
            int bh = Extend6(Bits(b, 19, 6));
            int rv = Extend6(Bits(b, 13, 6));
            int gv = Extend7(Bits(b, 6, 7));
            int bv = Extend6(Bits(b, 0, 6));
            for (int x = 0; x < 4; x++)
                for (int y = 0; y < 4; y++)
                {
                    int k = x * 4 + y;
                    o[k * 3] = Clamp((x * (rh - ro) + y * (rv - ro) + 4 * ro + 2) >> 2);
                    o[k * 3 + 1] = Clamp((x * (gh - go) + y * (gv - go) + 4 * go + 2) >> 2);
                    o[k * 3 + 2] = Clamp((x * (bh - bo) + y * (bv - bo) + 4 * bo + 2) >> 2);
                }
        }

        // EAC alpha: a base, a multiplier and a modifier table; each pixel's 3-bit index picks the modifier.
        static void AlphaBlock(ulong a, int[] o)
        {
            int baseValue = Bits(a, 56, 8), multiplier = Bits(a, 52, 4), table = Bits(a, 48, 4);
            for (int k = 0; k < 16; k++)
                o[k] = Clamp(baseValue + AlphaModifiers[table * 8 + Bits(a, 45 - 3 * k, 3)] * multiplier);
        }
    }
}
