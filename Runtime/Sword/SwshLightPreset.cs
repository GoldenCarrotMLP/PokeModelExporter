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
    // NNN = the preset (each area's own placement names its own, Placement; 999 = the Dynamax battle's, asked for by the battle's
    // code by the name "fel_999" [code: 0x8e65188, the hash 0xb3cfe474c704281a = FNV-1a 64 of "fel_999"]); TT = the time of day
    // (00 morning, 01 noon, 02 evening, 03 night, 04 late night: the order of the areas' envtime probe lists; fel_999's five are
    // the same). The names of the entries were found by their hashes (Docs/swsh-vfx-research.md "Wave 7 (field)").
    // Written as JSON (one object per preset and time) for the engine: {"name", "dir": [{"dir","color","intensity"} x3],
    // "amb": [{"dir","color","intensity"} x3], "fog": {"on","far","density","color","k"}, "materials": {material: {param: value}}}.
    public static class SwshLightPreset
    {
        public const string Pak = "archive/field/resident/lightpreset.gfpak";

        // The preset an area's battles take, where it was chosen before the areas' own placements were read (stages1a, 2026-12-13):
        // kept so the fields these looks were fitted on don't change [fit]. The Battle Tower's fel_190 is the one the placement
        // holding the tower's doors names (a_bt0101 / a_c0301_i0201's zone); a_bt0110's own placement names fel_178 (+ its twin
        // fel_478): another light set (a blue key light 0.09 / 0.30 / 0.73 x 3.5 where fel_190's is a warm 0.86 / 0.41 / 0.33 x 7),
        // the same bloom threshold at noon (0.789832, the measured one). Since stages1c round 6 the Tower takes its own fel_178 (owner "Build
        // it": measured against the owner's footage, its floor's deep blue).
        public static readonly Dictionary<string, int> AreaPresets = new Dictionary<string, int>
        {
            // (stages1c round 6, owner 2026-12-13 "Build it": the Battle Tower takes its own placement's fel_178, as every other area;
            // fel_190, fitted in wave 7 before the placements were read, is no longer any battle area's)
            // (wave 7, sigfield: the signature-move footage's areas, by the overworld zone each battle area belongs to [data: the zone's
            // placement names it]: Galar Mine a_d0201 fel_009, the Isle of Armor a_wr0201 fel_150; their own placements name fel_309 /
            // fel_308)
            ["a_btl05_d0201"] = 9, ["a_btl53_wr02"] = 150,
        };
        public const int Dynamax = 999;

        // (stages1a) Every area's own placement, archive/field/resident/placement.gfpak/<area>.bin (FlatBuffers; read by layout): root
        // field 1 the area's name hash (FNV-1a 64), field 2 its light preset ("fel_NNN"), field 3 a second one or "" (the Gym
        // pitches, Wyndon Stadium and the Battle Tower name 400 + their own: fel_160 / fel_460 ...; what ReadJson takes of the two is
        // alike at noon in all 11 pairs, at every time in 9 [data]). All 71 battle areas of battle/data_table/background.prmb have one.
        public const string PlacementPak = "archive/field/resident/placement.gfpak";

        // The area's own presets (Own, Twin; Twin -1 when none), null when the area has no placement.
        public static (int Own, int Twin)? Placement(Func<string, byte[]> read, string area)
        {
            var d = read($"{PlacementPak}/{area}.bin");
            if (d == null || d.Length < 16) return null;
            try
            {
                var t = FbTable.Root(d);
                if (t.U64(1) != Gfpak.Hash(area)) return null;
                int own = Number(t.String(2));
                return own < 0 ? null : ((int, int)?)(own, Number(t.String(3)));
            }
            catch (Exception) { return null; }
        }

        // The preset a field carries: the fitted choice where there is one, else the area's own (null: none known).
        public static int? AreaPreset(Func<string, byte[]> read, string area) =>
            AreaPresets.TryGetValue(area, out int chosen) ? chosen : Placement(read, area)?.Own;

        // "fel_NNN" -> NNN (-1 for anything else).
        static int Number(string name) =>
            name != null && name.Length == 7 && name.StartsWith("fel_", StringComparison.Ordinal) && int.TryParse(name.Substring(4), NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : -1;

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
