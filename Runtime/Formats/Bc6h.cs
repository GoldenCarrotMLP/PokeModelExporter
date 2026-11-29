using System;

namespace PokeModelExporter.Formats
{
    // BC6H (BPTC float) block decoder, written from the public format description (Direct3D 11's "BC6H Format" page and the
    // OpenGL ARB_texture_compression_bptc spec): 16-byte blocks of 4x4 RGB half floats, 14 modes (one or two regions,
    // transformed / plain endpoints, 6..16 endpoint bits). Output: linear float RGB, 3 floats per pixel. Used for Sword/Shield's
    // light probes (the fields' diffuse / specular cube maps, layout 0x1F).
    public static class Bc6h
    {
        // pixel i of a two-region block is in region (mask >> i) & 1 (the first 32 partitions of BC7's two-subset table)
        static readonly ushort[] Partitions =
        {
            0xCCCC, 0x8888, 0xEEEE, 0xECC8, 0xC880, 0xFEEC, 0xFEC8, 0xEC80, 0xC800, 0xFFEC, 0xFE80, 0xE800, 0xFFE8, 0xFF00, 0xFFF0, 0xF000,
            0xF710, 0x008E, 0x7100, 0x08CE, 0x008C, 0x7310, 0x3100, 0x8CCE, 0x088C, 0x3110, 0x6666, 0x366C, 0x17E8, 0x0FF0, 0x718E, 0x399C,
        };
        static readonly byte[] Anchor2 =
        {
            15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15, 15,
            15, 2, 8, 2, 2, 8, 8, 15, 2, 8, 2, 2, 8, 8, 2, 2,
        };
        static readonly int[] Weights3 = { 0, 9, 18, 27, 37, 46, 55, 64 };
        static readonly int[] Weights4 = { 0, 4, 9, 13, 17, 21, 26, 30, 34, 38, 43, 47, 51, 55, 60, 64 };

        // Whole image of w x h (blocks in rows); signed: the SF16 variant.
        public static float[] Decode(byte[] blocks, int w, int h, bool signed)
        {
            var o = new float[w * h * 3];
            int bw = (w + 3) / 4, bh = (h + 3) / 4;
            var px = new float[48];
            for (int by = 0; by < bh; by++)
                for (int bx = 0; bx < bw; bx++)
                {
                    int at = (by * bw + bx) * 16;
                    if (at + 16 > blocks.Length) continue;
                    Block(blocks, at, signed, px);
                    for (int y = 0; y < 4; y++)
                        for (int x = 0; x < 4; x++)
                        {
                            int X = bx * 4 + x, Y = by * 4 + y;
                            if (X >= w || Y >= h) continue;
                            int d = (Y * w + X) * 3, s = (y * 4 + x) * 3;
                            o[d] = px[s]; o[d + 1] = px[s + 1]; o[d + 2] = px[s + 2];
                        }
                }
            return o;
        }

        sealed class Bits
        {
            readonly ulong _lo, _hi;
            int _p;
            public Bits(byte[] b, int at) { _lo = BitConverter.ToUInt64(b, at); _hi = BitConverter.ToUInt64(b, at + 8); }
            public int Bit() { int p = _p++; return (int)((p < 64 ? _lo >> p : _hi >> (p - 64)) & 1); }
            public int Read(int n) { int v = 0; for (int i = 0; i < n; i++) v |= Bit() << i; return v; }
            public int Pos => _p;
        }

        // e[region*2 + end][channel] as raw endpoint bits
        static void Block(byte[] b, int at, bool signed, float[] px)
        {
            var s = new Bits(b, at);
            int mode = s.Read(2);
            if ((mode & 2) != 0) mode |= s.Read(3) << 2;
            var e = new int[4, 3];
            int epb, d0, d1, d2; bool transformed = true, two = true;
            // Set bit "bit" of endpoint value (end, channel) from the next stream bit.
            void B(int end, int ch, int bit) { e[end, ch] |= s.Bit() << bit; }
            void R(int end, int ch, int from, int to) { for (int i = from; i <= to; i++) B(end, ch, i); } // low to high
            const int r = 0, g = 1, bl = 2;
            switch (mode)
            {
                case 0x00: // mode 1: 10.555
                    epb = 10; d0 = d1 = d2 = 5;
                    B(2, g, 4); B(2, bl, 4); B(3, bl, 4); R(0, r, 0, 9); R(0, g, 0, 9); R(0, bl, 0, 9);
                    R(1, r, 0, 4); B(3, g, 4); R(2, g, 0, 3); R(1, g, 0, 4); B(3, bl, 0); R(3, g, 0, 3); R(1, bl, 0, 4); B(3, bl, 1);
                    R(2, bl, 0, 3); R(2, r, 0, 4); B(3, bl, 2); R(3, r, 0, 4); B(3, bl, 3);
                    break;
                case 0x01: // mode 2: 7.666
                    epb = 7; d0 = d1 = d2 = 6;
                    B(2, g, 5); B(3, g, 4); B(3, g, 5); R(0, r, 0, 6); B(3, bl, 0); B(3, bl, 1); B(2, bl, 4); R(0, g, 0, 6); B(2, bl, 5);
                    B(3, bl, 2); B(2, g, 4); R(0, bl, 0, 6); B(3, bl, 3); B(3, bl, 5); B(3, bl, 4); R(1, r, 0, 5); R(2, g, 0, 3);
                    R(1, g, 0, 5); R(3, g, 0, 3); R(1, bl, 0, 5); R(2, bl, 0, 3); R(2, r, 0, 5); R(3, r, 0, 5);
                    break;
                case 0x02: // mode 3: 11.544
                    epb = 11; d0 = 5; d1 = d2 = 4;
                    R(0, r, 0, 9); R(0, g, 0, 9); R(0, bl, 0, 9); R(1, r, 0, 4); B(0, r, 10); R(2, g, 0, 3); R(1, g, 0, 3); B(0, g, 10);
                    B(3, bl, 0); R(3, g, 0, 3); R(1, bl, 0, 3); B(0, bl, 10); B(3, bl, 1); R(2, bl, 0, 3); R(2, r, 0, 4); B(3, bl, 2);
                    R(3, r, 0, 4); B(3, bl, 3);
                    break;
                case 0x06: // mode 4: 11.454
                    epb = 11; d1 = 5; d0 = d2 = 4;
                    R(0, r, 0, 9); R(0, g, 0, 9); R(0, bl, 0, 9); R(1, r, 0, 3); B(0, r, 10); B(3, g, 4); R(2, g, 0, 3); R(1, g, 0, 4);
                    B(0, g, 10); R(3, g, 0, 3); R(1, bl, 0, 3); B(0, bl, 10); B(3, bl, 1); R(2, bl, 0, 3); R(2, r, 0, 3); B(3, bl, 0);
                    B(3, bl, 2); R(3, r, 0, 3); B(2, g, 4); B(3, bl, 3);
                    break;
                case 0x0A: // mode 5: 11.445
                    epb = 11; d2 = 5; d0 = d1 = 4;
                    R(0, r, 0, 9); R(0, g, 0, 9); R(0, bl, 0, 9); R(1, r, 0, 3); B(0, r, 10); B(2, bl, 4); R(2, g, 0, 3); R(1, g, 0, 3);
                    B(0, g, 10); B(3, bl, 0); R(3, g, 0, 3); R(1, bl, 0, 4); B(0, bl, 10); R(2, bl, 0, 3); R(2, r, 0, 3); B(3, bl, 1);
                    B(3, bl, 2); R(3, r, 0, 3); B(3, bl, 4); B(3, bl, 3);
                    break;
                case 0x0E: // mode 6: 9.555
                    epb = 9; d0 = d1 = d2 = 5;
                    R(0, r, 0, 8); B(2, bl, 4); R(0, g, 0, 8); B(2, g, 4); R(0, bl, 0, 8); B(3, bl, 4); R(1, r, 0, 4); B(3, g, 4);
                    R(2, g, 0, 3); R(1, g, 0, 4); B(3, bl, 0); R(3, g, 0, 3); R(1, bl, 0, 4); B(3, bl, 1); R(2, bl, 0, 3); R(2, r, 0, 4);
                    B(3, bl, 2); R(3, r, 0, 4); B(3, bl, 3);
                    break;
                case 0x12: // mode 7: 8.655
                    epb = 8; d0 = 6; d1 = d2 = 5;
                    R(0, r, 0, 7); B(3, g, 4); B(2, bl, 4); R(0, g, 0, 7); B(3, bl, 2); B(2, g, 4); R(0, bl, 0, 7); B(3, bl, 3);
                    B(3, bl, 4); R(1, r, 0, 5); R(2, g, 0, 3); R(1, g, 0, 4); B(3, bl, 0); R(3, g, 0, 3); R(1, bl, 0, 4); B(3, bl, 1);
                    R(2, bl, 0, 3); R(2, r, 0, 5); R(3, r, 0, 5);
                    break;
                case 0x16: // mode 8: 8.565
                    epb = 8; d1 = 6; d0 = d2 = 5;
                    R(0, r, 0, 7); B(3, bl, 0); B(2, bl, 4); R(0, g, 0, 7); B(2, g, 5); B(2, g, 4); R(0, bl, 0, 7); B(3, g, 5);
                    B(3, bl, 4); R(1, r, 0, 4); B(3, g, 4); R(2, g, 0, 3); R(1, g, 0, 5); R(3, g, 0, 3); R(1, bl, 0, 4); B(3, bl, 1);
                    R(2, bl, 0, 3); R(2, r, 0, 4); B(3, bl, 2); R(3, r, 0, 4); B(3, bl, 3);
                    break;
                case 0x1A: // mode 9: 8.556
                    epb = 8; d2 = 6; d0 = d1 = 5;
                    R(0, r, 0, 7); B(3, bl, 1); B(2, bl, 4); R(0, g, 0, 7); B(2, bl, 5); B(2, g, 4); R(0, bl, 0, 7); B(3, bl, 5);
                    B(3, bl, 4); R(1, r, 0, 4); B(3, g, 4); R(2, g, 0, 3); R(1, g, 0, 4); B(3, bl, 0); R(3, g, 0, 3); R(1, bl, 0, 5);
                    R(2, bl, 0, 3); R(2, r, 0, 4); B(3, bl, 2); R(3, r, 0, 4); B(3, bl, 3);
                    break;
                case 0x1E: // mode 10: 6.666, not transformed
                    epb = 6; d0 = d1 = d2 = 6; transformed = false;
                    R(0, r, 0, 5); B(3, g, 4); B(3, bl, 0); B(3, bl, 1); B(2, bl, 4); R(0, g, 0, 5); B(2, g, 5); B(2, bl, 5); B(3, bl, 2);
                    B(2, g, 4); R(0, bl, 0, 5); B(3, g, 5); B(3, bl, 3); B(3, bl, 5); B(3, bl, 4); R(1, r, 0, 5); R(2, g, 0, 3);
                    R(1, g, 0, 5); R(3, g, 0, 3); R(1, bl, 0, 5); R(2, bl, 0, 3); R(2, r, 0, 5); R(3, r, 0, 5);
                    break;
                case 0x03: // mode 11: 10.10, one region, not transformed
                    epb = 10; d0 = d1 = d2 = 10; transformed = false; two = false;
                    R(0, r, 0, 9); R(0, g, 0, 9); R(0, bl, 0, 9); R(1, r, 0, 9); R(1, g, 0, 9); R(1, bl, 0, 9);
                    break;
                case 0x07: // mode 12: 11.9
                    epb = 11; d0 = d1 = d2 = 9; two = false;
                    R(0, r, 0, 9); R(0, g, 0, 9); R(0, bl, 0, 9); R(1, r, 0, 8); B(0, r, 10); R(1, g, 0, 8); B(0, g, 10); R(1, bl, 0, 8); B(0, bl, 10);
                    break;
                case 0x0B: // mode 13: 12.8 (r0[10:11] reversed: the first bit is bit 11)
                    epb = 12; d0 = d1 = d2 = 8; two = false;
                    R(0, r, 0, 9); R(0, g, 0, 9); R(0, bl, 0, 9);
                    R(1, r, 0, 7); B(0, r, 11); B(0, r, 10); R(1, g, 0, 7); B(0, g, 11); B(0, g, 10); R(1, bl, 0, 7); B(0, bl, 11); B(0, bl, 10);
                    break;
                case 0x0F: // mode 14: 16.4 (r0[15:10] reversed)
                    epb = 16; d0 = d1 = d2 = 4; two = false;
                    R(0, r, 0, 9); R(0, g, 0, 9); R(0, bl, 0, 9);
                    for (int c = 0; c < 3; c++) { R(1, c, 0, 3); for (int i = 15; i >= 10; i--) B(0, c, i); }
                    break;
                default: // reserved: black
                    Array.Clear(px, 0, 48);
                    return;
            }
            int shape = two ? s.Read(5) : 0;
            int ends = two ? 4 : 2;
            var deltaBits = new[] { d0, d1, d2 };

            // Sign extension and the transform.
            for (int c = 0; c < 3; c++)
            {
                if (signed) e[0, c] = Extend(e[0, c], epb);
                for (int k = 1; k < ends; k++)
                {
                    if (transformed)
                    {
                        int d = Extend(e[k, c], deltaBits[c]);
                        int v = (e[0, c] + d) & ((1 << epb) - 1);
                        e[k, c] = signed ? Extend(v, epb) : v;
                    }
                    else if (signed) e[k, c] = Extend(e[k, c], epb);
                }
            }
            for (int k = 0; k < ends; k++) for (int c = 0; c < 3; c++) e[k, c] = Unquantize(e[k, c], epb, signed);

            // Indices.
            ushort mask = two ? Partitions[shape] : (ushort)0;
            int anchor = two ? Anchor2[shape] : -1;
            for (int i = 0; i < 16; i++)
            {
                int region = (mask >> i) & 1;
                int bits = two ? 3 : 4;
                if (i == 0 || i == anchor) bits--;
                int index = s.Read(bits);
                int w = two ? Weights3[index] : Weights4[index];
                for (int c = 0; c < 3; c++)
                {
                    int a = e[region * 2, c], z = e[region * 2 + 1, c];
                    int v = ((64 - w) * a + w * z + 32) >> 6;
                    px[i * 3 + c] = Finish(v, signed);
                }
            }
        }

        static int Extend(int v, int bits) => (v & (1 << (bits - 1))) != 0 ? v - (1 << bits) : v;

        static int Unquantize(int x, int bits, bool signed)
        {
            if (!signed)
            {
                if (bits >= 15) return x;
                if (x == 0) return 0;
                if (x == (1 << bits) - 1) return 0xFFFF;
                return ((x << 16) + 0x8000) >> bits;
            }
            if (bits >= 16) return x;
            bool neg = x < 0;
            if (neg) x = -x;
            int u;
            if (x == 0) u = 0;
            else if (x >= (1 << (bits - 1)) - 1) u = 0x7FFF;
            else u = ((x << 15) + 0x4000) >> (bits - 1);
            return neg ? -u : u;
        }

        static float Finish(int v, bool signed)
        {
            ushort h;
            if (!signed) h = (ushort)((v * 31) >> 6);
            else h = v < 0 ? (ushort)(0x8000 | (((-v) * 31) >> 5)) : (ushort)((v * 31) >> 5);
            return Half(h);
        }

        static float Half(ushort h)
        {
            int sign = h >> 15, exp = (h >> 10) & 31, man = h & 1023;
            float f;
            if (exp == 0) f = man / 1024f * (1f / 16384f);
            else if (exp == 31) f = man == 0 ? float.PositiveInfinity : float.NaN;
            else f = (1 + man / 1024f) * (float)Math.Pow(2, exp - 15);
            return sign != 0 ? -f : f;
        }
    }
}
