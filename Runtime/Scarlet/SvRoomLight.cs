using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using PokeModelExporter.Formats;

namespace PokeModelExporter.Scarlet
{
    // A field room's light as Scarlet/Violet lights it (z48, owner 2026-11-23: "fix the lighting/shaders so it matches 1:1"):
    // - the baked lightmaps the room's materials name (LightMap = <room>_lmgNN_lgt.bntx: 256x256 BC6H, the mesh's second UV
    //   set; a_pl11: 13 of them, the court's three materials have none and are lit by the emission map + the live lights);
    // - the light sets the game stacks for the room (env/master/master/master.trlgt, then the field's set, e.g.
    //   env/fel/fel_interior/fel_interior.trlgt, as Violet reads them on entering a_pl11; offsets / special sets on top),
    //   parsed by SvLightSet, and each set's probes (ProbeMain's DiffuseProbe / SpecularProbe: BC6H cube maps).
    // Output: one JSON (the sets, each material's lightmap name) and float files: "f32 " magic, width, height, mips, faces,
    // then per face per mip width x height x 4 floats (linear RGB + 1), rows top first as stored.
    public static class SvRoomLight
    {
        public const int Version = 1;

        // The sets Violet reads for a room (sv-cam-1's file log, a_pl11: master at the save's load, fel_interior and the
        // weather offset weather_inside_cloudy on entering the room, spl_07 later). Rooms other than a_pl11: master + interior.
        public static string[] DefaultSets(string room) => new[]
        {
            "env/master/master/master.trlgt",
            "env/fel/fel_interior/fel_interior.trlgt",
            "env/offset/weather_inside_cloudy/weather_inside_cloudy.trlgt",
            "env/spl/spl_07/spl_07.trlgt",
        };

        public sealed class Result
        {
            public string Json;
            public readonly Dictionary<string, byte[]> Files = new Dictionary<string, byte[]>(); // file name -> f32 texture
        }

        // modelPaths: the room's models (.trmdl archive paths); sets: light set paths (DefaultSets).
        public static Result Export(Func<string, byte[]> readArchive, IEnumerable<string> modelPaths, IEnumerable<string> sets, Action<string> log = null)
        {
            var r = new Result();
            var j = new StringBuilder("{\"version\":" + Version + ",\"materials\":{");
            bool first = true;
            foreach (var modelPath in modelPaths)
            {
                int slash = modelPath.LastIndexOf('/');
                string folder = modelPath.Substring(0, slash + 1), file = modelPath.Substring(slash + 1);
                Func<string, byte[]> read = f => readArchive(folder + f);
                if (read(file) == null) continue;
                var model = TrinityModelReader.Read(file, read);
                foreach (var m in model.Materials)
                {
                    // Every material's own values (the room shader's inputs) and its lightmap / glow map names.
                    string lightmap = null, emission = null;
                    if (m.Textures.TryGetValue("LightMap", out var lm) && !string.IsNullOrEmpty(lm))
                    {
                        string name = Path.GetFileNameWithoutExtension(lm);
                        if (!r.Files.ContainsKey(name + ".f32"))
                        {
                            var bytes = read(lm);
                            byte[] tex = null;
                            try { tex = bytes != null ? Texture2D(bytes) : null; }
                            catch (NotSupportedException e) { log?.Invoke($"lightmap {lm}: {e.Message}"); } // (stages5: Z-A's arenas name non-BC6H maps here)
                            if (tex != null) r.Files[name + ".f32"] = tex; else log?.Invoke($"lightmap {lm}: not read");
                        }
                        if (r.Files.ContainsKey(name + ".f32")) lightmap = name;
                    }
                    // (the glow map: the props' GLB leaves EmissionColorMap out; as stored, RGBA8 PNG, sRGB data)
                    if (m.ShaderOptions.TryGetValue("EnableEmissionColorMap", out var em) && em == "True" && m.Textures.TryGetValue("EmissionColorMap", out var ef) && !string.IsNullOrEmpty(ef))
                    {
                        string name = Path.GetFileNameWithoutExtension(ef);
                        if (!r.Files.ContainsKey(name + ".png"))
                        {
                            var bytes = read(ef);
                            try { if (bytes != null) { var t = Bntx.Read(bytes); r.Files[name + ".png"] = PokeModelExporter.Export.Png.Encode(t.Rgba, t.Width, t.Height); } }
                            catch (Exception e) { log?.Invoke($"emission {ef}: {e.Message}"); }
                        }
                        if (r.Files.ContainsKey(name + ".png")) emission = name;
                    }
                    if (!first) j.Append(',');
                    first = false;
                    j.Append(Str(m.Name)).Append(":{\"shader\":").Append(Str(m.Shader)).Append(",\"alphaType\":").Append(Str(m.AlphaType))
                        .Append(",\"lightmap\":").Append(Str(lightmap)).Append(",\"emission\":").Append(Str(emission)).Append(",\"floats\":{");
                    bool f1 = true;
                    foreach (var kv in m.Floats) { if (!f1) j.Append(','); f1 = false; j.Append(Str(kv.Key)).Append(':').Append(F(kv.Value)); }
                    j.Append("},\"colors\":{");
                    f1 = true;
                    foreach (var kv in m.Colors) { if (!f1) j.Append(','); f1 = false; j.Append(Str(kv.Key)).Append(":[").Append(F(kv.Value.X)).Append(',').Append(F(kv.Value.Y)).Append(',').Append(F(kv.Value.Z)).Append(',').Append(F(kv.Value.W)).Append(']'); }
                    j.Append("},\"options\":{");
                    f1 = true;
                    foreach (var kv in m.ShaderOptions) { if (!f1) j.Append(','); f1 = false; j.Append(Str(kv.Key)).Append(':').Append(Str(kv.Value)); }
                    j.Append("}}");
                }
            }
            j.Append("},\"sets\":[");
            first = true;
            foreach (var setPath in sets)
            {
                var bytes = readArchive(setPath);
                if (bytes == null) { log?.Invoke($"light set {setPath}: missing"); continue; }
                SvLightSet set;
                try { set = SvLightSet.Read(bytes, setPath); }
                catch (Exception e) { log?.Invoke($"light set {setPath}: {e.Message}"); continue; }
                if (!first) j.Append(',');
                first = false;
                j.Append(set.ToJson());
                string folder = setPath.Substring(0, setPath.LastIndexOf('/') + 1);
                var probe = set.Groups.Find(g => g.Type == "Probe");
                if (probe == null) continue;
                foreach (var kv in probe.Strings)
                {
                    if (string.IsNullOrEmpty(kv.Value)) continue;
                    string key = folder.Replace('/', '_').Trim('_') + "_" + Path.GetFileNameWithoutExtension(kv.Value) + ".f32";
                    if (r.Files.ContainsKey(key)) continue;
                    var pb = readArchive(folder + kv.Value);
                    if (pb == null) { log?.Invoke($"probe {folder + kv.Value}: missing"); continue; }
                    try { r.Files[key] = Cube(pb); }
                    catch (Exception e) { log?.Invoke($"probe {folder + kv.Value}: {e.Message}"); }
                }
            }
            j.Append("]}");
            r.Json = j.ToString();
            return r;
        }

        // The probe file key Unity asks for: "<set folder with _>_<texture>.f32".
        public static string ProbeKey(string setPath, string texture) =>
            setPath.Substring(0, setPath.LastIndexOf('/') + 1).Replace('/', '_').Trim('_') + "_" + Path.GetFileNameWithoutExtension(texture) + ".f32";

        static byte[] Texture2D(byte[] bntx)
        {
            var blocks = Bntx.Bc6Blocks(bntx, 0, out int w, out int h);
            var rgb = Bc6h.Decode(blocks, w, h, Bntx.Bc6Signed(bntx, 0));
            return F32(w, h, new[] { new[] { rgb } });
        }

        static byte[] Cube(byte[] bntx)
        {
            var cube = Bntx.ReadCubeFloat(bntx, 0, out int size); // [mip][face]
            int faces = cube[0].Length;
            var byFace = new float[faces][][];
            for (int f = 0; f < faces; f++)
            {
                byFace[f] = new float[cube.Length][];
                for (int m = 0; m < cube.Length; m++) byFace[f][m] = cube[m][f];
            }
            return F32(size, size, byFace);
        }

        // [face][mip] = rgb floats; mip m is max(1, w >> m) x max(1, h >> m).
        static byte[] F32(int w, int h, float[][][] faces)
        {
            using var ms = new MemoryStream();
            using var bw = new BinaryWriter(ms);
            bw.Write(0x20323366); // "f32 "
            bw.Write(w); bw.Write(h); bw.Write(faces[0].Length); bw.Write(faces.Length);
            foreach (var face in faces)
                foreach (var mip in face)
                    for (int i = 0; i + 2 < mip.Length; i += 3) { bw.Write(mip[i]); bw.Write(mip[i + 1]); bw.Write(mip[i + 2]); bw.Write(1f); }
            bw.Flush();
            return ms.ToArray();
        }

        static string F(float v) => float.IsNaN(v) || float.IsInfinity(v) ? "0" : v.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
        static string Str(string s) => s == null ? "null" : "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
    }
}
