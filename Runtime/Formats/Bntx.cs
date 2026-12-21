using System;
using System.IO;
using System.Text;

namespace PokeModelExporter.Formats
{
    // Nintendo Switch texture container (BNTX). Reads one texture's top mip level and
    // returns RGBA8. Layout (little endian):
    //   0x00 "BNTX" header; 0x20 "NX  " header with 0x28 = offset of the texture info pointer array
    //   BRTI (texture info): 0x12 tile mode, 0x1C format, 0x24 width, 0x28 height,
    //        0x34 texture layout (low 3 bits = log2 block height in GOBs), 0x70 = offset of the
    //        mip offset array (absolute file offsets)
    // Pixel data is in the Tegra X1 "block linear" layout: 64-byte x 8-row GOBs stacked
    // blockHeight GOBs tall. Format codes: high byte = layout, low byte = type (1 UNORM, 6 SRGB).
    public static class Bntx
    {
        public sealed class Texture
        {
            public int Width, Height;
            public uint Format;
            public byte[] Rgba;
            // Where the shader's R, G, B, A come from (BRTI 0x58): 0 zero, 1 one, 2 red, 3 green, 4 blue, 5 alpha.
            public byte[] Channels;
        }

        // Number of textures (NX header 0x24) and each one's name (BRTI 0x60 -> u16 length + characters).
        public static bool Rgb565RedHigh; // (z86) layout 0x07 read with red in the high bits, as before
        public static int Count(byte[] file) => BitConverter.ToInt32(file, 0x24);

        public static string Name(byte[] file, int index)
        {
            int brti = (int)BitConverter.ToInt64(file, (int)BitConverter.ToInt64(file, 0x28) + 8 * index);
            int name = (int)BitConverter.ToInt64(file, brti + 0x60);
            return Encoding.UTF8.GetString(file, name + 2, BitConverter.ToUInt16(file, name));
        }

        public static Texture Read(byte[] file, bool normalMap = false) => Read(file, 0, normalMap);

        public static Texture Read(byte[] file, int index, bool normalMap = false)
        {
            if (Encoding.ASCII.GetString(file, 0, 4) != "BNTX") throw new InvalidDataException("Not a BNTX file");
            long infoPtrs = BitConverter.ToInt64(file, 0x28);
            int brti = (int)BitConverter.ToInt64(file, (int)infoPtrs + 8 * index);
            if (Encoding.ASCII.GetString(file, brti, 4) != "BRTI") throw new InvalidDataException("Missing BRTI");

            int tileMode = BitConverter.ToUInt16(file, brti + 0x12);
            uint format = BitConverter.ToUInt32(file, brti + 0x1C);
            int width = BitConverter.ToInt32(file, brti + 0x24), height = BitConverter.ToInt32(file, brti + 0x28);
            int blockHeightLog2 = BitConverter.ToInt32(file, brti + 0x34) & 7;
            long mipPtrs = BitConverter.ToInt64(file, brti + 0x70);
            int data = (int)BitConverter.ToInt64(file, (int)mipPtrs);

            int layout = (int)(format >> 8);
            BcDecoder.Format? bc = layout switch
            {
                0x1A => BcDecoder.Format.BC1,
                0x1B => BcDecoder.Format.BC2,
                0x1C => BcDecoder.Format.BC3,
                0x1D => BcDecoder.Format.BC4,
                0x1E => BcDecoder.Format.BC5,
                0x20 => BcDecoder.Format.BC7,
                _ => (BcDecoder.Format?)null,
            };

            int blockW = bc != null ? 4 : 1, bytesPerBlock = bc != null ? BcDecoder.BlockBytes(bc.Value) : BytesPerPixel(layout);
            int wBlocks = (width + blockW - 1) / blockW, hBlocks = (height + blockW - 1) / blockW;
            var linear = tileMode == 1
                ? Slice(file, data, wBlocks * hBlocks * bytesPerBlock) // already linear (pitch)
                : Deswizzle(file, data, wBlocks, hBlocks, bytesPerBlock, 1 << blockHeightLog2);

            byte[] rgba;
            if (bc != null) rgba = BcDecoder.Decode(linear, width, height, bc.Value, normalMap);
            else rgba = Uncompressed(linear, width, height, layout);
            var channels = new[] { file[brti + 0x58], file[brti + 0x59], file[brti + 0x5A], file[brti + 0x5B] };
            return new Texture { Width = width, Height = height, Format = format, Rgba = rgba, Channels = channels };
        }

        // Whether a BC6H texture is the signed variant (type byte 0x05 FLOAT = SF16; 0x0A UFLOAT = unsigned), as ReadCubeFloat reads it.
        public static bool Bc6Signed(byte[] file, int index)
        {
            long infoPtrs = BitConverter.ToInt64(file, 0x28);
            int brti = (int)BitConverter.ToInt64(file, (int)infoPtrs + 8 * index);
            return (BitConverter.ToUInt32(file, brti + 0x1C) & 0xFF) != 0x0A;
        }

        // A BC6H (HDR) texture's first image as linear 16-byte blocks, for tools that decode it (research: lightmaps,
        // light probes; Read doesn't decode BC6H).
        public static byte[] Bc6Blocks(byte[] file, int index, out int width, out int height)
        {
            long infoPtrs = BitConverter.ToInt64(file, 0x28);
            int brti = (int)BitConverter.ToInt64(file, (int)infoPtrs + 8 * index);
            int tileMode = BitConverter.ToUInt16(file, brti + 0x12);
            uint format = BitConverter.ToUInt32(file, brti + 0x1C);
            if ((format >> 8) != 0x1F) throw new NotSupportedException($"BNTX format layout 0x{format >> 8:X2}, not BC6H");
            width = BitConverter.ToInt32(file, brti + 0x24);
            height = BitConverter.ToInt32(file, brti + 0x28);
            int blockHeightLog2 = BitConverter.ToInt32(file, brti + 0x34) & 7;
            int data = (int)BitConverter.ToInt64(file, (int)BitConverter.ToInt64(file, brti + 0x70));
            int wBlocks = (width + 3) / 4, hBlocks = (height + 3) / 4;
            return tileMode == 1 ? Slice(file, data, wBlocks * hBlocks * 16) : Deswizzle(file, data, wBlocks, hBlocks, 16, 1 << blockHeightLog2);
        }

        // A BC6H cube map (Sword/Shield's light probes: texture dimension 3, 6 array layers, a mip chain) as linear float RGB:
        // result[mip][face] = size_mip x size_mip x 3 floats, rows top first as stored, faces in the stored order (+x, -x, +y,
        // -y, +z, -z). Each layer holds its whole mip chain (layer stride = image size / layers); mip offsets from the mip
        // pointer array; a mip's block height shrinks with its height (the Tegra rule: halve while the mip's rows of blocks
        // fit in half a block). The type byte says signed (0x05 FLOAT = SF16, the fields' probes: decoded as unsigned they
        // came out ~100x too dark) or unsigned (0x0A UFLOAT).
        public static float[][][] ReadCubeFloat(byte[] file, int index, out int size)
        {
            long infoPtrs = BitConverter.ToInt64(file, 0x28);
            int brti = (int)BitConverter.ToInt64(file, (int)infoPtrs + 8 * index);
            uint format = BitConverter.ToUInt32(file, brti + 0x1C);
            // (2026-12-21) + layout 0x15, R16G16B16A16 float, 8 bytes a texel and no blocks: a Scarlet/Violet Pokemon material's
            // LocalSpecularProbe (FresnelEffect: pm1120_11_99_body_b_prb, a 128 cube with its mip chain; the alpha is dropped).
            bool half = (format >> 8) == 0x15;
            if ((format >> 8) != 0x1F && !half) throw new NotSupportedException($"BNTX format layout 0x{format >> 8:X2}, not BC6H or RGBA16F");
            bool signed = (format & 0xFF) != 0x0A;
            int tileMode = BitConverter.ToUInt16(file, brti + 0x12);
            int mips = Math.Max(1, (int)BitConverter.ToUInt16(file, brti + 0x16));
            size = BitConverter.ToInt32(file, brti + 0x24);
            int layers = Math.Max(1, BitConverter.ToInt32(file, brti + 0x30));
            int imageSize = BitConverter.ToInt32(file, brti + 0x50);
            int blockHeightLog2 = BitConverter.ToInt32(file, brti + 0x34) & 7;
            long mipPtrs = BitConverter.ToInt64(file, brti + 0x70);
            long base0 = BitConverter.ToInt64(file, (int)mipPtrs);
            int layerStride = imageSize / layers;
            var result = new float[mips][][];
            for (int m = 0; m < mips; m++)
            {
                int s = Math.Max(1, size >> m);
                int blocks = half ? s : (s + 3) / 4, bytes = half ? 8 : 16;
                int bh = blockHeightLog2;
                while (bh > 0 && Pow2Ceil(blocks) <= (1 << bh) * 8 / 2) bh--;
                long mipOff = BitConverter.ToInt64(file, (int)mipPtrs + 8 * m) - base0;
                result[m] = new float[Math.Min(layers, 6)][];
                for (int f = 0; f < result[m].Length; f++)
                {
                    int at = (int)(base0 + (long)f * layerStride + mipOff);
                    var raw = tileMode == 1 ? Slice(file, at, blocks * blocks * bytes) : Deswizzle(file, at, blocks, blocks, bytes, 1 << bh);
                    result[m][f] = half ? HalfRgb(raw, s * s) : Bc6h.Decode(raw, s, s, signed);
                }
            }
            return result;
        }

        // RGBA16F texels as linear float RGB.
        static float[] HalfRgb(byte[] raw, int texels)
        {
            var rgb = new float[texels * 3];
            for (int i = 0; i < texels; i++)
                for (int c = 0; c < 3; c++) rgb[3 * i + c] = HalfToFloat(BitConverter.ToUInt16(raw, 8 * i + 2 * c));
            return rgb;
        }

        static float HalfToFloat(ushort h)
        {
            int sign = (h >> 15) & 1, exp = (h >> 10) & 0x1F, mant = h & 0x3FF;
            double v = exp == 0 ? mant * Math.Pow(2, -24) : exp == 31 ? (mant == 0 ? double.PositiveInfinity : double.NaN) : (1 + mant / 1024.0) * Math.Pow(2, exp - 15);
            return (float)(sign != 0 ? -v : v);
        }

        // (stages2, 2026-12-13) A block-compressed cube map's first mip as linear blocks, one array per face in the stored order (+x, -x,
        // +y, -y, +z, -z; rows of blocks top first), for an engine that uploads the blocks as they are (Sword/Shield's SkyDefaultShader
        // pictures: a 1024 BC6H sky cube and a BC4 mask cube per battle area; decoded to floats the sky alone was 75 MB). format: the
        // BRTI format (layout 0x1A-0x20 BC1-BC7, 0x1F BC6H; type 0x05 signed). Null when it isn't block-compressed or not a cube.
        public static byte[][] CubeBlocks(byte[] file, int index, out int size, out uint format)
        {
            long infoPtrs = BitConverter.ToInt64(file, 0x28);
            int brti = (int)BitConverter.ToInt64(file, (int)infoPtrs + 8 * index);
            format = BitConverter.ToUInt32(file, brti + 0x1C);
            size = BitConverter.ToInt32(file, brti + 0x24);
            int layout = (int)(format >> 8);
            int bytesPerBlock = layout == 0x1A || layout == 0x1D ? 8 : layout >= 0x1B && layout <= 0x20 ? 16 : 0;
            int layers = BitConverter.ToInt32(file, brti + 0x30);
            if (bytesPerBlock == 0 || layers < 6) return null;
            int tileMode = BitConverter.ToUInt16(file, brti + 0x12);
            int imageSize = BitConverter.ToInt32(file, brti + 0x50);
            int blockHeightLog2 = BitConverter.ToInt32(file, brti + 0x34) & 7;
            long mipPtrs = BitConverter.ToInt64(file, brti + 0x70);
            long base0 = BitConverter.ToInt64(file, (int)mipPtrs);
            int layerStride = imageSize / layers;
            int blocks = (size + 3) / 4, bh = blockHeightLog2;
            while (bh > 0 && Pow2Ceil(blocks) <= (1 << bh) * 8 / 2) bh--;
            var faces = new byte[6][];
            for (int f = 0; f < 6; f++)
            {
                int at = (int)(base0 + (long)f * layerStride);
                faces[f] = tileMode == 1 ? Slice(file, at, blocks * blocks * bytesPerBlock) : Deswizzle(file, at, blocks, blocks, bytesPerBlock, 1 << bh);
            }
            return faces;
        }

        static int Pow2Ceil(int v) { int p = 1; while (p < v) p <<= 1; return p; }

        // The texture as a shader samples it: each output channel from its source (Channels). Effect masks rely on
        // it: BC4 masks are (R, R, R, R), two-channel BC5 ones (R, R, R, G) = a fill in red and the shape in green.
        public static byte[] Mapped(Texture t)
        {
            var c = t.Channels;
            if (c == null || (c[0] == 2 && c[1] == 3 && c[2] == 4 && c[3] == 5)) return t.Rgba;
            var src = t.Rgba;
            var dst = new byte[src.Length];
            for (int i = 0; i < src.Length; i += 4)
                for (int k = 0; k < 4; k++)
                    dst[i + k] = c[k] switch { 0 => (byte)0, 1 => (byte)255, 2 => src[i], 3 => src[i + 1], 4 => src[i + 2], 5 => src[i + 3], _ => src[i + k] };
            return dst;
        }

        static int BytesPerPixel(int layout) => layout switch
        {
            0x02 => 1, // R8
            0x07 => 2, // R5G6B5 (Sword/Shield's fxpt_*_u textures)
            0x09 => 2, // R8G8
            0x0B => 4, // R8G8B8A8
            0x0C => 4, // B8G8R8A8
            _ => throw new NotSupportedException($"BNTX format layout 0x{layout:X2}"),
        };

        static byte[] Uncompressed(byte[] src, int w, int h, int layout)
        {
            var dst = new byte[w * h * 4];
            for (int i = 0; i < w * h; i++)
            {
                switch (layout)
                {
                    case 0x02: dst[i * 4] = dst[i * 4 + 1] = dst[i * 4 + 2] = src[i]; dst[i * 4 + 3] = 255; break;
                    case 0x07:
                    {
                        // (z86) Red in the low 5 bits, blue in the high 5 [footage + data]: read the other way G-Max Sandblast's / Max
                        // Quake's rocks (fxpt_3_rock601_u, x their brown colours) drew dark teal-green where Shield's are brown, and
                        // the distortion maps' neutral came out (255, 128, 127) instead of (127, 128, 255) (fxpt_0_blur601_u).
                        // Rgb565RedHigh = true: as before.
                        int v = src[i * 2] | src[i * 2 + 1] << 8;
                        byte hi = (byte)(((v >> 11) & 31) * 255 / 31), lo = (byte)((v & 31) * 255 / 31);
                        dst[i * 4] = Rgb565RedHigh ? hi : lo; dst[i * 4 + 1] = (byte)(((v >> 5) & 63) * 255 / 63); dst[i * 4 + 2] = Rgb565RedHigh ? lo : hi; dst[i * 4 + 3] = 255;
                        break;
                    }
                    case 0x09: dst[i * 4] = src[i * 2]; dst[i * 4 + 1] = src[i * 2 + 1]; dst[i * 4 + 3] = 255; break;
                    case 0x0B: Buffer.BlockCopy(src, i * 4, dst, i * 4, 4); break;
                    case 0x0C: dst[i * 4] = src[i * 4 + 2]; dst[i * 4 + 1] = src[i * 4 + 1]; dst[i * 4 + 2] = src[i * 4]; dst[i * 4 + 3] = src[i * 4 + 3]; break;
                }
            }
            return dst;
        }

        // Tegra X1 block linear -> linear rows of "elements" (pixels, or 4x4 blocks for BCn).
        static byte[] Deswizzle(byte[] src, int offset, int width, int height, int bpp, int blockHeight)
        {
            int widthBytes = width * bpp;
            int gobsWide = (widthBytes + 63) / 64;
            int blockRows = 8 * blockHeight;
            var dst = new byte[width * height * bpp];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < widthBytes; x++)
                {
                    long gob = (long)(y / blockRows) * 512 * blockHeight * gobsWide
                               + (x / 64) * 512L * blockHeight
                               + ((y % blockRows) / 8) * 512L;
                    int gx = x % 64, gy = y % 8;
                    int inGob = (gx / 32) * 256 + (gy / 2) * 64 + ((gx % 32) / 16) * 32 + (gy % 2) * 16 + (gx % 16);
                    long at = offset + gob + inGob;
                    if (at < src.Length) dst[y * widthBytes + x] = src[at];
                }
            }
            return dst;
        }

        static byte[] Slice(byte[] b, int offset, int length)
        {
            var s = new byte[Math.Min(length, b.Length - offset)];
            Buffer.BlockCopy(b, offset, s, 0, s.Length);
            return s;
        }
    }
}
