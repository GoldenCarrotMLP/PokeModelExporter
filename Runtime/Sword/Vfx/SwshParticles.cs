using System.Linq;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using PokeModelExporter.Formats;

namespace PokeModelExporter.Sword.Vfx
{
    // Sword/Shield's move particles. A sequence names data:/bin/battle/waza/particle/<set>/<name>.ptcl, but the RomFS
    // keeps each one as archive/battle/effect/<name>.gfpak: a GFLXPACK with a single entry, the .ptcl itself.
    // The .ptcl is NintendoWare VFX "VFXB" at the same binary version as Scarlet/Violet's (22, 0x16), so the
    // existing reader (Formats/Vfxb.cs) parses it: emitter sets, emitters, emitter animations, GRTF textures (BNTX),
    // G3PR primitives and GRSN shaders (compiled Switch programs, one per emitter shader variation).
    public static class SwshParticles
    {
        // The .ptcl inside archive/battle/effect/<name>.gfpak (or a loose VFXB file as is).
        public static byte[] Load(string path, Oodle oodle)
        {
            var data = File.ReadAllBytes(path);
            if (data.Length >= 4 && Encoding.ASCII.GetString(data, 0, 4) == "VFXB") return data;
            var pak = new Gfpak(data, oodle);
            foreach (var e in pak.Entries)
            {
                var d = pak.Read(e);
                if (d.Length >= 4 && Encoding.ASCII.GetString(d, 0, 4) == "VFXB") return d;
            }
            throw new InvalidDataException("no VFXB entry in " + path);
        }

        // The gfpak a sequence's particle path refers to: <romfs bin>/archive/battle/effect/<file name>.gfpak.
        public static string ArchivePath(string romfsBin, string sequencePath)
        {
            string name = Path.GetFileNameWithoutExtension(sequencePath.Replace('\\', '/'));
            return Path.Combine(romfsBin, "archive", "battle", "effect", name + ".gfpak");
        }

        // The top-level sections in file order (magic, size, child count), for the header listing.
        public static List<(string Magic, uint Size, int Children, int Offset)> Sections(byte[] d)
        {
            var list = new List<(string, uint, int, int)>();
            int pos = BitConverter.ToUInt16(d, 0x16);
            for (int guard = 0; guard < 64 && pos + 32 <= d.Length; guard++)
            {
                string magic = Encoding.ASCII.GetString(d, pos, 4);
                uint size = BitConverter.ToUInt32(d, pos + 4), next = BitConverter.ToUInt32(d, pos + 12);
                list.Add((magic, size, BitConverter.ToUInt16(d, pos + 28), pos));
                if (next == uint.MaxValue) break;
                pos += (int)next;
            }
            return list;
        }

        // The GRSN shaders' NV assembly text per variation: (vertex, fragment). Same BNSH layout as Scarlet/Violet's
        // (variation -> program +0x10 -> code record per stage, slot 1 vertex, 5 fragment -> info +0x8), but this
        // older BNSH keeps the text at info + 0x848 instead of + 0x878 (VfxbFile.FragmentProgram looks only there).
        public static List<(string Vertex, string Fragment)> Programs(byte[] d)
        {
            var list = new List<(string, string)>();
            int grsn = Find(d, "GRSN", 0);
            int k = grsn < 0 ? -1 : Find(d, "BNSH", grsn);
            int grsc = k < 0 ? -1 : Find(d, "grsc", k);
            if (grsc < 0) return list;
            int count = BitConverter.ToInt32(d, grsc + 0x1C);
            long array = BitConverter.ToInt64(d, grsc + 0x20);
            for (int v = 0; v < count; v++)
            {
                long program = BitConverter.ToInt64(d, (int)(k + array + 0x40 * v + 0x10));
                list.Add((Text(d, k, program, 1), Text(d, k, program, 5)));
            }
            return list;
        }

        static string Text(byte[] d, int k, long program, int slot)
        {
            long code = BitConverter.ToInt64(d, (int)(k + program + 8 * slot));
            if (code == 0) return null;
            long info = BitConverter.ToInt64(d, (int)(k + code + 8));
            foreach (int at in new[] { 0x848, 0x878 })
            {
                long text = k + info + at;
                if (text < 0 || text + 4 > d.Length || Encoding.ASCII.GetString(d, (int)text, 4) != "!!NV") continue;
                int end = Array.IndexOf(d, (byte)0, (int)text);
                return Encoding.ASCII.GetString(d, (int)text, (end < 0 ? d.Length : end) - (int)text);
            }
            return null;
        }

        static int Find(byte[] d, string magic, int from)
        {
            var m = Encoding.ASCII.GetBytes(magic);
            for (int i = Math.Max(0, from); i + m.Length <= d.Length; i++)
            {
                int j = 0;
                while (j < m.Length && d[i + j] == m[j]) j++;
                if (j == m.Length) return i;
            }
            return -1;
        }

        // A readable listing: header, sections, textures, and per emitter its main parameters.
        public static string Describe(byte[] d)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"VFXB version {BitConverter.ToUInt16(d, 0x0A)} (0x08: {BitConverter.ToUInt16(d, 0x08):x4}), {d.Length} bytes");
            foreach (var s in Sections(d)) sb.AppendLine($"  section {s.Magic} at 0x{s.Offset:x} size {s.Size} children {s.Children}");
            VfxbFile file;
            try { file = VfxbFile.Read(d); }
            catch (Exception x) { sb.AppendLine("  not readable with the Scarlet/Violet layout: " + x.Message); return sb.ToString(); }
            sb.AppendLine($"  {file.TextureNames.Count} textures, {file.Primitives.Count} primitives, BNTX {file.Bntx.Count} bytes");
            foreach (var t in file.TextureNames) sb.AppendLine($"    texture {t.Key:x16} {t.Value}");
            foreach (var set in file.Sets)
            {
                sb.AppendLine($"  set {set.Name}: {set.Emitters.Count} emitters");
                foreach (var e in set.Emitters) Emitter(sb, file, e, "    ");
            }
            return sb.ToString();
        }

        static void Emitter(StringBuilder sb, VfxbFile file, VfxbEmitter e, string indent)
        {
            string fit = e.ParsedSize == e.BinarySize ? "layout fits" : $"layout read {e.ParsedSize} of {e.BinarySize} bytes";
            sb.Append(indent).Append($"emitter {e.Name}: {fit}; emit {e.EmitStart}+{e.EmitDuration} rate {e.Rate:0.##} life {e.Life}");
            sb.Append($" blend {e.BlendType} billboard {e.BillboardType} shader {e.ShaderIndex}");
            if (e.PrimitiveId != ulong.MaxValue && e.PrimitiveId != 0) sb.Append($" primitive {e.PrimitiveId:x}");
            var tex = new List<string>();
            foreach (var s in e.Samplers)
                if (s.Used) tex.Add(file.TextureNames.TryGetValue(s.TextureId, out var n) ? n : s.TextureId.ToString("x"));
            if (tex.Count > 0) sb.Append(" textures ").Append(string.Join(",", tex));
            if (e.Animations.Count > 0) sb.Append(" anims ").Append(string.Join(",", e.Animations.Keys));
            if (e.Attributes.Count > 0) sb.Append(" attrs ").Append(string.Join(",", e.Attributes));
            sb.AppendLine();
            foreach (var kv in e.AttributeData)
                sb.Append(indent).AppendLine($"  {kv.Key}: " + string.Join(" ", kv.Value.Select((v, i) => $"{i}:" + (Math.Abs(v) > 1e-6f && Math.Abs(v) < 1e7f ? F(v) : $"0x{BitConverter.SingleToInt32Bits(v):x}"))));
            sb.Append(indent).AppendLine($"  colour0 {e.Color0Type} ({F(e.Color0[0])},{F(e.Color0[1])},{F(e.Color0[2])}) alpha0 {e.Alpha0Type} {F(e.Alpha0)} scale ({F(e.ParticleScale[0])},{F(e.ParticleScale[1])}) colour scale {F(e.ColorScale)}");
            foreach (var c in e.Children) Emitter(sb, file, c, indent + "  ");
        }

        static string F(float f) => f.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
    }
}
