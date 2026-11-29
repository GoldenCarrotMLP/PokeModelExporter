using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using PokeModelExporter.Formats;

namespace PokeModelExporter.Sword
{
    // Sword/Shield's light presets (archive/field/resident/lightpreset.gfpak): what an area's scene light, ambient, fog and sky are at
    // each time of day. Our own reader over the layout the files have (FlatBuffers; entries named by Gfpak's FNV-1a 64 hash):
    //   fel_NNN_TT_dirKK.gfblt     a directional light, KK = the light set (materials' LightSetNo: 0 the field, 1 / 2 the
    //                              Pokemon / characters): { 1 name, 3 intensity, 5 colour (vec3), 6 direction of travel (vec3) }
    //   fel_NNN_TT_ambKK.gfblt     an ambient light: { 1 name, 2 kind, 3 intensity, 5 colour, 6 direction }
    //   fel_NNN_TT.gfbfog          the fog: { 0 on, 3 far (cm), 4 density?, 5 colour, 6 ? }
    //   fel_NNN_TT_skydome.gfbmad, _cloud_dense / _cloud_thin / _cloud_g.gfbmad, _chara(_g).gfbmad, _bg.gfbmad
    //                              material overrides: { 0 [ { 0 material, 1 parameter, 3 type (1 colour, 2 float),
    //                              4 { 0 value (vec3 or float) } } ] }
    //   fel_NNN_TT.gfbpfx          the post effects (not read here)
    // NNN = the preset (the placements' camera areas name theirs: "fel_%03d"; 999 = the Dynamax battle's, asked for by the battle's
    // code by the name "fel_999" [code: 0x8e65188, the hash 0xb3cfe474c704281a = FNV-1a 64 of "fel_999"]); TT = the time of day
    // (00 morning, 01 noon, 02 evening, 03 night, 04 late night: the order of the areas' envtime probe lists; fel_999's five are
    // the same). The names of the entries were found by their hashes (Docs/swsh-vfx-research.md "Wave 7 (field)").
    // Written as JSON (one object per preset and time) for the engine: {"name", "dir": [{"dir","color","intensity"} x3],
    // "amb": [{"dir","color","intensity"} x3], "fog": {"on","far","density","color","k"}, "materials": {material: {param: value}}}.
    public static class SwshLightPreset
    {
        public const string Pak = "archive/field/resident/lightpreset.gfpak";

        // The preset an area's battles take [data: the placement holding the area's door names it; only the Battle Tower read].
        public static readonly Dictionary<string, int> AreaPresets = new Dictionary<string, int>
        {
            ["a_bt0110"] = 190, ["a_c0301_i0210"] = 190, ["a_bt0101"] = 190,
            // (wave 7, sigfield: the signature-move footage's areas, by the overworld zone each battle area belongs to [data: the zone's
            // placement names it; the battle area's own not traced]: Galar Mine a_d0201 fel_009, the Isle of Armor a_wr0201 fel_150)
            ["a_btl05_d0201"] = 9, ["a_btl53_wr02"] = 150,
        };
        public const int Dynamax = 999;

        static readonly string[] MaterialFiles = { "_skydome", "_cloud_dense", "_cloud_thin", "_cloud_g" };

        // One preset at one time of day as JSON, null when the archive has none of its files.
        public static string ReadJson(Func<string, byte[]> read, int preset, int time)
        {
            string name = $"fel_{preset:D3}_{time:D2}";
            byte[] Get(string suffix) => read($"{Pak}/{name}{suffix}");
            var sb = new StringBuilder();
            int found = 0;
            sb.Append("{\"name\":\"").Append(name).Append('"');
            foreach (var kind in new[] { "dir", "amb" })
            {
                sb.Append(",\"").Append(kind).Append("\":[");
                for (int k = 0; k < 3; k++)
                {
                    if (k > 0) sb.Append(',');
                    var d = Get($"_{kind}{k:D2}.gfblt");
                    if (d == null) { sb.Append("null"); continue; }
                    found++;
                    var t = FbTable.Root(d);
                    sb.Append("{\"intensity\":").Append(F(t.F32(3))).Append(",\"color\":").Append(V3(t, 5)).Append(",\"dir\":").Append(V3(t, 6)).Append('}');
                }
                sb.Append(']');
            }
            var fog = Get(".gfbfog");
            if (fog != null)
            {
                found++;
                var t = FbTable.Root(fog);
                sb.Append(",\"fog\":{\"on\":").Append(t.U8(0)).Append(",\"far\":").Append(F(t.F32(3))).Append(",\"density\":").Append(F(t.F32(4)))
                  .Append(",\"color\":").Append(V3(t, 5)).Append(",\"k\":").Append(F(t.F32(6))).Append('}');
            }
            sb.Append(",\"materials\":{");
            var mats = new Dictionary<string, List<string>>();
            foreach (var file in MaterialFiles)
            {
                var d = Get(file + ".gfbmad");
                if (d == null) continue;
                found++;
                var list = FbTable.Root(d).Vector(0);
                for (int i = 0; i < list.Length; i++)
                {
                    var p = list.Table(i);
                    string material = p.String(0), param = p.String(1);
                    if (material == null || param == null) continue;
                    int type = p.U8(3);
                    var v = p.Table(4);
                    string value = type == 1 ? V3(v, 0) : F(v.IsNull ? 0 : v.F32(0));
                    if (!mats.TryGetValue(material, out var entries)) mats[material] = entries = new List<string>();
                    entries.Add($"\"{param}\":{value}");
                }
            }
            bool first = true;
            foreach (var kv in mats)
            {
                if (!first) sb.Append(',');
                first = false;
                sb.Append('"').Append(kv.Key).Append("\":{").Append(string.Join(",", kv.Value)).Append('}');
            }
            sb.Append("}}");
            return found > 0 ? sb.ToString() : null;
        }

        static string F(float v) => float.IsNaN(v) || float.IsInfinity(v) ? "0" : v.ToString("R", CultureInfo.InvariantCulture);

        static string V3(FbTable t, int field)
        {
            if (t.IsNull) return "[0,0,0]";
            int p = t.InlineStruct(field);
            if (p == 0) return "[0,0,0]";
            var b = t.Buffer;
            return $"[{F(BitConverter.ToSingle(b, p))},{F(BitConverter.ToSingle(b, p + 4))},{F(BitConverter.ToSingle(b, p + 8))}]";
        }
    }
}
