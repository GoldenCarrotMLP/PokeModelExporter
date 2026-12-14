using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using PokeModelExporter.Export;
using PokeModelExporter.Formats;
using PokeModelExporter.Model;

namespace PokeModelExporter.Sword
{
    // A Sword/Shield battle field (an area of the field: a Gym stadium's pitch, Wyndon Stadium, the Battle Tower, the battle-only
    // areas a_btlNN_*) as one static GLB the engine draws as the Sword/Shield stage. Our own reader over the layout the files have:
    //   field/model/<area>/<area>_NN.gfbmdl           the area's models (NN 00, 01...: SwshModelReader; metres here)
    //   archive/field/area/texture/<area>.gfpak       their textures, <texture>.bntx by name (Gfpak's FNV-1a 64 name hashes)
    //   archive/field/area/other/<area>.gfpak         <model>.gfbanmcfg + its clips (<clip>.gfbanm): the audience on / off,
    //                                                 the monitors (bone clips kept, visibility-only clips dropped: GlbWriter
    //                                                 writes clips with bone tracks only)
    // Meshes hang on bones; a vertex is in its bone's frame (the stadium's centre pieces sit on a bone at (200, 0, 200) m with
    // vertices round 0, the rest on identity bones in the model's frame), so every vertex is taken through its bone's world
    // matrix and the GLB is static (no skin). The battle's centre: the bone of the ground's logo ("ground_logo*", the
    // pitch's centre mark) when the area has one, else the area tile's centre (200, 0, 200) m; the GLB is moved so that point is its origin,
    // in the game's axes (+z towards the player's side as the default placement table has it: the engine lays it on the
    // field frame, x negated by glTF's import).
    // Materials (FieldDefaultShader): BaseColor0 (+ ScaleU0 / ScaleV0 / TranslateU0 / TranslateV0 baked into the first UV set,
    // per material: each material's triangles get their own vertices), NormalMap0, RoughnessMap (-> glTF's roughness, G),
    // MetallicConstant, alpha test (DiscardValue) / blend (BlendMode, the "_tp" materials), cull mode. Light-effect materials
    // ("lighteffect", "_eo": emission only) draw unlit and additive-like (blended). Those glTF materials are the fallback; the
    // engine draws FieldDefaultShader's materials with its own translation (wave 6, PokeSim/SwshField, read from the
    // fields' compiled programs, archive/field/area/shader/<area>.gfpak, <material>.bnsh_fsh's NV text): every material's
    // game parameters go into its extras (floats = the material's values + "_Blend" / "_Cull" / "_ZWrite", colours,
    // options = the static switches, maps = each game texture slot -> its image: BaseColor0, NormalMap0 (raw), RoughnessMap,
    // EmissionMap, ProjectionMap..., floats "srgb:<slot>" = 1 when the game samples it as sRGB), and the light probes the
    // materials name (DiffuseProbe / SpecularProbe: BC6H cube maps, decoded to float RGB) travel as raw blobs in the root's
    // extras (GlbWriter: {"blobs": {texture: {"view", "size", "mips"}}}; each mip's 6 faces in order, rows top first).
    public static class SwshField
    {
        public const int Version = 14; // bump when the output changes (FxModels' cache stamp for fields; 14 (stage review, 2026-12-14): the areas' _90 / _91 model parts (ModelFiles); 13 (stages3, 2026-12-13): a field with a fitted preset also carries its own placement's ("presets" blob) for the battle stage; 12 (stages2, 2026-12-13): the other shaders' materials for the engine's own translations (SkyDefaultShader's sky and mask cubes as block blobs and its centre from the battle's, WaterShader's UVs left raw); 11 (stages1c round 6, 2026-12-13): the Battle Tower carries its own preset fel_178 in place of the fitted fel_190; 10 (stages1b, 2026-12-13): each material's program alpha ("alphaOut", ProgramAlpha) for the Gym arenas' and the White hall's backdrop; 9 (stages1a, 2026-12-13): every area's own light preset from its placement, the areas whose models are named otherwise (ModelFiles), and z87's time-of-day probes (written since z87, requested then); 8: + the eg_land03 landing camera blob, wave 7 field2; 2: the sky; 3: no metal; 4: unlit glass; 5: glass a quarter; 6: game parameters + probes for PokeSim/SwshField; 7: light presets fel_190 / fel_999 and the landing camera eg_land01 as JSON blobs, wave 7 field)

        public sealed class Info
        {
            public string Area;
            public Vector3 Origin;       // the battle's centre in the area's frame (metres), moved to the GLB's origin
            public int Models, Meshes, Materials, Textures, Clips;
            public readonly List<string> Notes = new List<string>();
        }

        // (wave 7, field) The Dynamax landing's camera clip (eg_land01's command 59), carried with the field; (wave 7, field2)
        // eg_land03's too: the game plays eg_ball01.bseq, whose command 59 at 449 picks eg_land01 / 02 / 03 by condition 9 (123 / 126:
        // 01, 124: 02, 125 / 127: 03), and a trainer battle's Dynamax took eg_land03 [trace: the owner's emulator session, w7].
        public static readonly string[] LandCameras = { "battle/waza/camera/eg_land/eg_land01_cam.gfbcam", "battle/waza/camera/eg_land/eg_land03_cam.gfbcam" };

        public static readonly string[] TimeProbeNames = { "morning", "noon", "evening", "night", "late_night" }; // (the light presets' times 00-04)
        public static string ModelPath(string area, int n) => $"field/model/{area}/{area}_{n:D2}.gfbmdl";

        // (v9, stages1a) The area's model files, (name, bytes) in order: <area>_00, _01... as most areas have them; else <area>.gfbmdl
        // (a_btl09_r0502, a_btl23_t0802, a_btl35_vs01 name theirs so); else the folder's own *_NN files (a_pl0120 and a_wr0201_i0120
        // hold a_pl0110's and a_wr0201_i0110's models beside their own textures) [files]. read("<folder>/") lists a folder's file
        // names, one per line (SwshSource.ReadParticle; null where the reader can't), then _90 ... _99 (v14). Not read: _monitor01
        // (the stadiums' screens).
        public static List<(string Name, byte[] Data)> ModelFiles(Func<string, byte[]> read, string area)
        {
            var files = new List<(string, byte[])>();
            for (int n = 0; n < 10; n++)
            {
                var data = read(ModelPath(area, n));
                if (data == null) { if (n > 0) break; else continue; }
                files.Add(($"{area}_{n:D2}", data));
            }
            // (v14, stage review 2026-12-14) and its _90 / _91 parts: the Isle of Armor towers' paper windows (_90) and their floor
            // beyond the court (_91) are only there; elsewhere street and porch lights, Postwick's windows, a Route 1 building,
            // Stow-on-Side's cliff backdrop [files]. Without them the towers' window frames were open holes onto the sky.
            if (files.Count > 0)
                for (int n = 90; n < 100; n++)
                {
                    var data = read(ModelPath(area, n));
                    if (data != null) files.Add(($"{area}_{n:D2}", data));
                }
            if (files.Count > 0) return files;
            var single = read($"field/model/{area}/{area}.gfbmdl");
            if (single != null) { files.Add((area, single)); return files; }
            string list = null;
            try { var bytes = read($"field/model/{area}/"); list = bytes != null ? System.Text.Encoding.UTF8.GetString(bytes) : null; }
            catch (Exception) { }
            if (list == null) return files;
            foreach (var file in list.Split('\n').Select(x => x.Trim()).OrderBy(x => x, StringComparer.Ordinal))
            {
                if (!file.EndsWith(".gfbmdl", StringComparison.OrdinalIgnoreCase)) continue;
                string name = file.Substring(0, file.Length - 7);
                int us = name.LastIndexOf('_');
                if (us < 0 || name.Length - us != 3 || !char.IsDigit(name[us + 1]) || !char.IsDigit(name[us + 2]) || name[us + 1] != '0') continue;
                var data = read($"field/model/{area}/{file}");
                if (data != null) files.Add((name, data));
            }
            return files;
        }
        public static string TexturePak(string area) => $"archive/field/area/texture/{area}.gfpak";
        public static string ShaderPak(string area) => $"archive/field/area/shader/{area}.gfpak";

        // (v10, stages1b) A field material's compiled fragment program (<material>.bnsh_fsh: the BNSH keeps its NV assembly text) and
        // what it writes to the colour's alpha: 0 the constant 0 ("MOV.F result_color0.w, {0, ...}"), 1 anything computed, null
        // when there is no program or no text [code: the Gym arenas' fog00_eo writes its alpha, fog01_eo / effect00_eo and the
        // Battle Tower's light02_eo_tp write 0]. The first program in the file is the colour pass (the second, the depth pass,
        // writes a constant 1 to x).
        public static int? ProgramAlpha(byte[] fsh)
        {
            if (fsh == null) return null;
            string text = System.Text.Encoding.ASCII.GetString(fsh);
            int start = text.IndexOf("!!NVfp5.0", StringComparison.Ordinal);
            if (start < 0) return null;
            int end = text.IndexOf("\nEND\n", start, StringComparison.Ordinal);
            if (end < 0) end = text.Length;
            int? result = null;
            foreach (var raw in text.Substring(start, end - start).Split('\n'))
            {
                string line = raw.Trim();
                if (line.StartsWith("OUTPUT", StringComparison.Ordinal) || !line.Contains("result_color0")) continue;
                int at = line.IndexOf("result_color0", StringComparison.Ordinal);
                string target = line.Substring(at).Split(',')[0].Trim();
                if (target == "result_color0.w" || target == "result_color0") // (the last write to alpha wins)
                    result = target == "result_color0.w" && line.Contains("{0, 0, 0, 0}") && line.StartsWith("MOV", StringComparison.Ordinal) ? 0 : 1;
            }
            return result;
        }
        public static string OtherPak(string area) => $"archive/field/area/other/{area}.gfpak";
        public const string SkyPak = "archive/field/resident/skybox.gfpak";
        // The sky dome's colour: SkyDomeShader colours it from the area's light preset (not read); this blue is fitted to the
        // Battle Tower footage's sky between the clouds (the owner's G-Max reference, about (0.45, 0.62, 1.0) sRGB).
        public static float[] SkyColor = { 0.45f, 0.62f, 1f, 1f };

        // read: a file by its path under bin/; "<pak>.gfpak/<entry name>" reads one entry of an archive by its name
        // (SwshSource.ReadParticle). Null when the area has no model.
        public static byte[] Export(Func<string, byte[]> read, string area, out Info info, Action<string> log = null)
        {
            var inf = new Info { Area = area };
            info = inf;
            // (COLOR_0: FieldDefaultShader multiplies its result by the vertex colour [code, wave 6]; glTFast and PokeSim/SwshField read it)
            var combined = new ModelData { Name = area, StandardVertexColors = true };
            var parts = new List<(SwshModelReader.Result R, string Name)>();
            foreach (var (name, data) in ModelFiles(read, area))
            {
                try { parts.Add((SwshModelReader.Read(data, name), name)); }
                catch (Exception e) { inf.Notes.Add($"{name}: {e.Message}"); }
            }
            if (parts.Count == 0) return null;
            inf.Models = parts.Count;

            // ---- The battle's centre ----
            var origin = Centre(parts.Select(p => p.R).ToList(), out _);
            inf.Origin = origin;

            // ---- Meshes: through their bone, one vertex range per material (its own UV transform) ----
            var materials = new Dictionary<string, SwshModelReader.Material>();
            foreach (var (r, name) in parts)
            {
                var world = GlbWriter.WorldMatrices(r.Model);
                foreach (var m in r.Materials) if (!materials.ContainsKey(m.Name)) { materials[m.Name] = m; combined.Materials.Add(GameMaterial(m)); }
                foreach (var mesh in r.Model.Meshes)
                {
                    int at = r.Model.Nodes.FindIndex(x => x.Name == mesh.Name);
                    var bind = at >= 0 ? world[at] : Matrix4x4.Identity;
                    bind.Translation -= origin;
                    var outMesh = Split(mesh, bind, materials);
                    if (parts.Count > 1) outMesh.Name = name + "/" + mesh.Name;
                    combined.Meshes.Add(outMesh);
                }
            }
            // ---- The sky: the resident skybox_01 (clouds + dome, 550 m) round the battle centre; the stadium's glass and
            // the Battle Tower's cloud sea show it (the footage's blue sky). Its dome's own shader is not read (SkyColor). ----
            var skyData = read(SkyPak + "/skybox_01.gfbmdl");
            var skyMaterials = new HashSet<string>();
            if (skyData != null)
                try
                {
                    var sky = SwshModelReader.Read(skyData, "skybox_01");
                    var world = GlbWriter.WorldMatrices(sky.Model);
                    foreach (var m in sky.Materials) if (!materials.ContainsKey(m.Name)) { materials[m.Name] = m; skyMaterials.Add(m.Name); combined.Materials.Add(GameMaterial(m)); }
                    foreach (var mesh in sky.Model.Meshes)
                    {
                        int at = sky.Model.Nodes.FindIndex(x => x.Name == mesh.Name);
                        var o = Split(mesh, at >= 0 ? world[at] : Matrix4x4.Identity, materials);
                        o.Name = "sky/" + mesh.Name;
                        combined.Meshes.Add(o);
                    }
                }
                catch (Exception e) { inf.Notes.Add("sky: " + e.Message); }
            inf.Meshes = combined.Meshes.Count;
            inf.Materials = combined.Materials.Count;

            // ---- Textures ----
            var textures = new Dictionary<string, byte[]>();
            var decoded = new Dictionary<string, Bntx.Texture>();
            Bntx.Texture Load(string file, bool normal)
            {
                if (file == null || file == "dummy_col" || file == "DepthBuffer") return null;
                string key = file + (normal ? "#n" : "");
                if (decoded.TryGetValue(key, out var t)) return t;
                var bytes = read(TexturePak(area) + "/" + file + ".bntx") ?? read(SkyPak + "/" + file + ".bntx");
                if (bytes == null) { inf.Notes.Add($"texture {file}: not in {TexturePak(area)}"); return decoded[key] = null; }
                try { return decoded[key] = Bntx.Read(bytes, normal); }
                catch (Exception e) { inf.Notes.Add($"texture {file}: {e.Message}"); return decoded[key] = null; }
            }
            string Png(string file, bool normal, Func<Bntx.Texture, byte[]> pixels = null, string suffix = "")
            {
                var t = Load(file, normal);
                if (t == null) return null;
                string name = file + suffix + ".png";
                if (!textures.ContainsKey(name)) textures[name] = PokeModelExporter.Export.Png.Encode(pixels != null ? pixels(t) : Bntx.Mapped(t), t.Width, t.Height);
                return name;
            }

            // The light probes (BC6H cubes) as float RGB blobs: each mip's 6 faces, rows top first.
            var blobs = new Dictionary<string, byte[]>();
            var blobMeta = new Dictionary<string, string>();
            void Probe(string file)
            {
                if (blobs.ContainsKey(file)) return;
                var bytes = read(TexturePak(area) + "/" + file + ".bntx") ?? read(SkyPak + "/" + file + ".bntx");
                if (bytes == null) { inf.Notes.Add($"probe {file}: not found"); return; }
                try
                {
                    var cube = Bntx.ReadCubeFloat(bytes, 0, out int size);
                    if (cube.Length == 0 || cube[0].Length < 6) { inf.Notes.Add($"probe {file}: not a cube"); return; }
                    using var ms = new System.IO.MemoryStream();
                    foreach (var mip in cube) foreach (var face in mip) { var b = new byte[face.Length * 4]; Buffer.BlockCopy(face, 0, b, 0, b.Length); ms.Write(b, 0, b.Length); }
                    blobs[file] = ms.ToArray();
                    blobMeta[file] = $"\"size\":{size},\"mips\":{cube.Length},\"kind\":\"cube-rgb-f32\"";
                }
                catch (Exception e) { inf.Notes.Add($"probe {file}: {e.Message}"); }
            }

            // (v12, stages2) SkyDefaultShader's pictures (SkyMap: the area's backdrop, BC6H; MaskMap: where it is drawn, BC4) as the
            // cube's first mip in its own blocks ("cube-bc": "format" the BRTI format, "size"; each face's blocks in order): the engine
            // uploads them as they are where the GPU takes them, else decodes them.
            void CubeBlob(string file)
            {
                if (blobs.ContainsKey(file)) return;
                var bytes = read(TexturePak(area) + "/" + file + ".bntx");
                if (bytes == null) { inf.Notes.Add($"sky cube {file}: not found"); return; }
                try
                {
                    var faces = Bntx.CubeBlocks(bytes, 0, out int size, out uint format);
                    if (faces == null) { inf.Notes.Add($"sky cube {file}: not a block-compressed cube"); return; }
                    using var ms = new System.IO.MemoryStream();
                    foreach (var f in faces) ms.Write(f, 0, f.Length);
                    blobs[file] = ms.ToArray();
                    blobMeta[file] = $"\"size\":{size},\"format\":{format},\"kind\":\"cube-bc\"";
                }
                catch (Exception e) { inf.Notes.Add($"sky cube {file}: {e.Message}"); }
            }

            var mappings = new Dictionary<string, MaterialMapping>();
            foreach (var m in materials.Values)
            {
                // (Metallic 0: the game's metal takes its colour from the area's specular probe, which isn't translated; as metal under
                // Unity's own reflections the Battle Tower's glass dome (MetallicConstant 1) drew black over the sky)
                var map = new MaterialMapping { Roughness = m.Value("RoughnessConstant", 0.8f), Metallic = 0 };
                bool baseOn = m.StaticValue("BaseColorMap0Enable", 1) > 0;
                map.BaseColorTexture = baseOn ? Png(m.Texture("BaseColor0"), false) : null;
                if (map.BaseColorTexture == null && m.Colors.TryGetValue("BaseColor0Constant", out var bc)) map.BaseColorFactor = new[] { bc.X, bc.Y, bc.Z, 1f };
                if (m.StaticValue("NormalMap0Enable", 0) > 0) map.NormalTexture = Png(m.Texture("NormalMap0"), true, t => t.Rgba, "_n");
                if (m.StaticValue("RoughnessMapEnable", 0) > 0)
                {
                    bool invert = m.StaticValue("InvertRoughness", 0) > 0;
                    map.MetallicRoughnessTexture = Png(m.Texture("RoughnessMap"), false, t =>
                    {
                        var px = Bntx.Mapped(t);
                        var o = new byte[px.Length];
                        for (int i = 0; i < px.Length; i += 4) { byte g = px[i]; o[i] = 255; o[i + 1] = invert ? (byte)(255 - g) : g; o[i + 2] = 255; o[i + 3] = 255; }
                        return o;
                    }, "_mr");
                    if (map.MetallicRoughnessTexture != null) map.Roughness = 1;
                }
                string lower = m.Name.ToLowerInvariant();
                bool light = lower.Contains("lighteffect") || lower.EndsWith("_eo") || lower.Contains("_eo1") || m.StaticValue("EmissionEnable", 0) > 0;
                bool blend = m.Blend != 0 || m.StaticValue("BlendMode", 0) > 0 || lower.EndsWith("_tp") || lower.Contains("_tp");
                bool test = m.StaticValue("TextureAlphaTestEnable", 0) > 0;
                if (blend) map.AlphaBlend = true;
                else if (test) map.AlphaCutoff = Math.Max(0.01f, m.Value("DiscardValue", 0.5f));
                if (light) { map.Unlit = true; map.AlphaBlend = true; }
                // (blend 5, the glass: the game lights it by its probes and rim only; lit here it came out a dark blue sheet over the
                // sky, the footage shows the sky through it: drawn unlit, its own colour and alpha)
                // (its texture's alpha is near 1 over the whole dome, so the game's blend 5 is not a plain alpha blend; the footage
                // shows the grid faint over the sky: a quarter alpha, fitted)
                if (m.Blend == 5) { map.Unlit = true; map.AlphaBlend = true; map.BaseColorFactor = new[] { 1f, 1f, 1f, 0.25f }; }
                map.DoubleSided = m.Cull != 1;
                if (skyMaterials.Contains(m.Name))
                {
                    map.Unlit = true; map.DoubleSided = true;
                    if (m.Shader == "SkyDomeShader") { map.BaseColorTexture = null; map.BaseColorFactor = SkyColor; map.AlphaBlend = false; }
                }
                // The game's own texture slots for PokeSim/SwshField (probes as blobs below; DepthBuffer is the scene's)
                var data = combined.Materials.First(x => x.Name == m.Name);
                foreach (var kv in m.Textures)
                {
                    string slot = kv.Key, file = kv.Value.File;
                    if (file == null || file == "dummy_col" || file == "DepthBuffer" || slot == "DepthBuffer") continue;
                    if (slot.EndsWith("Probe", StringComparison.Ordinal)) { Probe(file); continue; }
                    if (m.Shader == "SkyDefaultShader" && (slot == "SkyMap" || slot == "MaskMap")) { CubeBlob(file); continue; } // (v12)
                    bool normal = slot.StartsWith("NormalMap", StringComparison.Ordinal);
                    var tex = Load(file, normal);
                    if (tex == null) continue;
                    string png = normal ? Png(file, true, t => t.Rgba, "_n") : Png(file, false);
                    if (png == null) continue;
                    map.Maps[slot] = png;
                    if ((tex.Format & 0xFF) == 0x06) data.Floats["srgb:" + slot] = 1;
                    data.Floats["wrap:" + slot] = kv.Value.WrapU;
                }
                // (v10, stages1b) what the material's own fragment program writes to alpha (ShaderPak: the NV text the BNSH keeps):
                // "alphaOut" 0 = the constant 0 (a premultiplied blend 5 then adds: the "_eo" glows, the fog shells' layered glow),
                // 1 = a computed alpha (blend 5 covers what's behind: the Gym arenas' backdrop sphere, their floor's fading rim)
                // (v12) SkyDefaultShader looks its cubes up from CenterPosition (the area's cm); the GLB's origin is the battle's centre
                if (m.Shader == "SkyDefaultShader")
                {
                    data.Floats["centreLocalX"] = m.Value("CenterPositionX", 0) - origin.X * 100;
                    data.Floats["centreLocalY"] = m.Value("CenterPositionY", 0) - origin.Y * 100;
                    data.Floats["centreLocalZ"] = m.Value("CenterPositionZ", 0) - origin.Z * 100;
                }
                if (!skyMaterials.Contains(m.Name) && ProgramAlpha(read(ShaderPak(area) + "/" + m.Name + ".bnsh_fsh")) is int alphaOut) data.Floats["alphaOut"] = alphaOut;
                mappings[m.Name] = map;
            }
            inf.Textures = textures.Count;
            // (v9, z87) The area's time-of-day probes (<area>_envtime01_<morning|noon|evening|night|late_night>_<diffuse|specular>_prb in
            // its texture pack, beside the env01 pair the materials name) as blobs too: the engine takes the clock's pair
            // (SwshFieldStage: Shield's night capture's floor is the night probe's dark blue-violet, env01's is near white).
            foreach (var time in TimeProbeNames)
                foreach (var kind in new[] { "diffuse", "specular" })
                {
                    string file = $"{area}_envtime01_{time}_{kind}_prb";
                    if (read(TexturePak(area) + "/" + file + ".bntx") != null) Probe(file);
                }

            // ---- (wave 7, field) The light presets the stage takes (SwshLightPreset: the area's own at its five times of day and
            // the Dynamax battle's fel_999) and the Dynamax landing's camera clip (SwshCameraClip: eg_land01), as JSON blobs
            // ("light:fel_NNN_TT" kind "light-json", "camera:<name>" kind "camera-json"): the engine's field and stage read them,
            // and they travel to clients with the field. ----
            void Json(string key, string kind, string json)
            {
                if (json == null) return;
                blobs[key] = System.Text.Encoding.UTF8.GetBytes(json);
                blobMeta[key] = $"\"kind\":\"{kind}\"";
            }
            // (v9, stages1a) the area's own preset (its placement) where no fitted one is chosen: every battle area has one
            try
            {
                if (SwshLightPreset.AreaPreset(read, area) is int preset)
                {
                    for (int time = 0; time < 5; time++) Json($"light:fel_{preset:D3}_{time:D2}", "light-json", SwshLightPreset.ReadJson(read, preset, time));
                    // (v13, stages3) an area whose field keeps a fitted preset (SwshLightPreset.AreaPresets: the signature-move fields) carries
                    // its own placement's too, for the battle stage (owner 2026-12-13: the island meadow a_btl53_wr02 on its own fel_308,
                    // Surging Strikes keeps fel_150); "presets": {"field": the fitted one, "own": the placement's}
                    int? own = SwshLightPreset.Placement(read, area)?.Own;
                    if (own is int o && o != preset)
                    {
                        for (int time = 0; time < 5; time++) Json($"light:fel_{o:D3}_{time:D2}", "light-json", SwshLightPreset.ReadJson(read, o, time));
                        Json("presets", "presets-json", $"{{\"field\":{preset},\"own\":{o}}}");
                    }
                }
                Json($"light:fel_{SwshLightPreset.Dynamax:D3}_00", "light-json", SwshLightPreset.ReadJson(read, SwshLightPreset.Dynamax, 0));
            }
            catch (Exception e) { inf.Notes.Add("light presets: " + e.Message); }
            foreach (var cam in LandCameras)
                try { Json("camera:" + System.IO.Path.GetFileNameWithoutExtension(cam), "camera-json", SwshCameraClip.ReadJson(read, cam)); }
                catch (Exception e) { inf.Notes.Add($"camera {cam}: {e.Message}"); }

            // ---- Clips with bone tracks (the field's own: <model>.gfbanmcfg in the area's other archive) ----
            foreach (var (r, name) in parts)
            {
                var cfg = read(OtherPak(area) + "/" + name + ".gfbanmcfg");
                if (cfg == null) continue;
                List<(string Name, string File)> clips;
                try { clips = SwshReaders.ClipResources(cfg); } catch (Exception) { continue; }
                foreach (var (clipName, file) in clips)
                {
                    if (clipName == null || file == null) continue;
                    var data = read(OtherPak(area) + "/" + file);
                    if (data == null) continue;
                    try
                    {
                        var clip = SwshReaders.ReadClip(data, clipName);
                        clip.Tracks.RemoveAll(t => true); // (bones of a static field: dropped; kept by name for the list)
                        try { clip.VisibilityTracks.AddRange(SwshReaders.ReadVisibility(data)); } catch (Exception) { }
                        clip.Events.Clear();
                        combined.Animations.Add(clip);
                        inf.Clips++;
                    }
                    catch (Exception e) { inf.Notes.Add($"clip {clipName}: {e.Message}"); }
                }
            }
            foreach (var n in inf.Notes) log?.Invoke($"{area}: {n}");
            return GlbWriter.Write(combined, textures, mat => mappings.TryGetValue(mat.Name, out var map) ? map : new MaterialMapping(), null, blobs, blobMeta);
        }

        // The battle's centre in the area's frame (metres, y 0): the bone of the ground's logo ("ground_logo*", the pitch's centre
        // mark) when the area has one, else the area tile's centre (200, 0, 200) m when a part's box holds it (every battle area and
        // stadium checked has its middle there: their boxes centre there, 400 m tiles), else the origin. from: "logo", "tile", "none".
        public static Vector3 Centre(IReadOnlyList<SwshModelReader.Result> parts, out string from)
        {
            var origin = Vector3.Zero;
            from = "none";
            foreach (var r in parts)
            {
                var world = GlbWriter.WorldMatrices(r.Model);
                int at = r.Model.Nodes.FindIndex(x => x.Name != null && x.Name.StartsWith("ground_logo", StringComparison.Ordinal));
                if (at >= 0) { origin = world[at].Translation; origin.Y = 0; from = "logo"; break; }
                if (r.BoxMin.X < 200 && r.BoxMax.X > 200 && r.BoxMin.Z < 200 && r.BoxMax.Z > 200) { origin = new Vector3(200, 0, 200); from = "tile"; }
            }
            return origin;
        }

        // A material with its game parameters (the GLB's material extras; PokeSim/SwshField reads them).
        static MaterialData GameMaterial(SwshModelReader.Material m) => GameParams(new MaterialData { Name = m.Name, Shader = m.Shader }, m);

        // The game's values, colours, static switches (as invariant strings) and texture slots into a GLB material's extras
        // (also SwshEffectModel's: PokeSim/SwshFxModel reads them).
        internal static MaterialData GameParams(MaterialData d, SwshModelReader.Material m)
        {
            foreach (var kv in m.Values) d.Floats[kv.Key] = kv.Value;
            foreach (var kv in m.Colors) d.Colors[kv.Key] = new Vector4(kv.Value, 1);
            foreach (var kv in m.Static) d.ShaderOptions[kv.Key] = kv.Value.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
            foreach (var kv in m.Textures) if (kv.Value.File != null) d.Textures[kv.Key] = kv.Value.File;
            d.Floats["_Blend"] = m.Blend;
            d.Floats["_Cull"] = m.Cull;
            d.Floats["_ZWrite"] = m.DepthWrite ? 1 : 0;
            return d;
        }

        // The mesh through its bone (positions, normals, tangents), each submesh its own vertices with its material's UV
        // transform on the first UV set (ScaleU0 / ScaleV0 / TranslateU0 / TranslateV0 / RotateUV0, about the UV origin).
        internal static MeshData Split(MeshData mesh, Matrix4x4 bind, Dictionary<string, SwshModelReader.Material> materials)
        {
            var o = new MeshData { Name = mesh.Name };
            var pos = new List<Vector3>();
            var nrm = mesh.Normals != null ? new List<Vector3>() : null;
            var tan = mesh.Tangents != null ? new List<Vector4>() : null;
            var col = mesh.Colors != null ? new List<Vector4>() : null;
            var uvs = mesh.TexCoords.Select(t => t != null ? new List<Vector2>() : null).ToList();
            foreach (var sub in mesh.SubMeshes)
            {
                materials.TryGetValue(sub.Material ?? "", out var m);
                if (m != null && RawUv(m)) m = null; // (v12: the engine's water program does its own two transforms on the raw UVs)
                float su = m?.Value("ScaleU0", 1) ?? 1, sv = m?.Value("ScaleV0", 1) ?? 1, tu = m?.Value("TranslateU0", 0) ?? 0, tv = m?.Value("TranslateV0", 0) ?? 0;
                // (RotateUV0 is in degrees, about the UV centre: FieldDefaultShader's programs [code, wave 6] rotate (u - 0.5, v - 0.5)
                // by RotateUV0 x pi / 180, subtract the translation, add 0.5 and scale: s = ((u-.5)cos - (v-.5)sin - Tu + .5) Su,
                // t = 1 - ((u-.5)sin + (v-.5)cos - Tv + .5) Sv on the stored (u, v); wave 5 read it as radians about the origin)
                float rot = (m?.Value("RotateUV0", 0) ?? 0) * (float)(Math.PI / 180);
                float cr = (float)Math.Cos(rot), sr = (float)Math.Sin(rot);
                var remap = new Dictionary<int, int>();
                var idx = new int[sub.Indices.Length];
                for (int k = 0; k < idx.Length; k++)
                {
                    int v = sub.Indices[k];
                    if (!remap.TryGetValue(v, out int nv))
                    {
                        remap[v] = nv = pos.Count;
                        pos.Add(Vector3.Transform(mesh.Positions[v], bind));
                        if (nrm != null) nrm.Add(SafeNormal(Vector3.TransformNormal(mesh.Normals[v], bind)));
                        if (tan != null) { var t = mesh.Tangents[v]; var tt = SafeNormal(Vector3.TransformNormal(new Vector3(t.X, t.Y, t.Z), bind)); tan.Add(new Vector4(tt, t.W)); }
                        if (col != null) col.Add(mesh.Colors[v]);
                        for (int l = 0; l < uvs.Count; l++)
                        {
                            if (uvs[l] == null) continue;
                            var uv = mesh.TexCoords[l][v];
                            if (l == 0)
                            {
                                // (the reader's UVs are v-down: the stored (u, 1 - v); the transform is the program's, on the stored)
                                float gu = uv.X - 0.5f, gv = 1 - uv.Y - 0.5f;
                                float ru = gu * cr - gv * sr, rv = gu * sr + gv * cr;
                                uv = new Vector2((ru - tu + 0.5f) * su, 1 - (rv - tv + 0.5f) * sv);
                            }
                            uvs[l].Add(uv);
                        }
                    }
                    idx[k] = nv;
                }
                o.SubMeshes.Add(new SubMeshData { Material = sub.Material, Indices = idx });
            }
            o.Positions = pos.ToArray();
            o.Normals = nrm?.ToArray();
            o.Tangents = tan?.ToArray();
            o.Colors = col?.ToArray();
            foreach (var l in uvs) o.TexCoords.Add(l?.ToArray());
            return o;
        }

        // (v12, stages2) The materials whose first UV set stays as stored: WaterShader's programs transform it twice (NormalMap0 /
        // SpecularColor0 by the 0 transform, NormalMap1 by the 1 transform) [code: a_btl29_r0202_water_lake01_bld].
        static bool RawUv(SwshModelReader.Material m) => m.Shader == "WaterShader";

        // (v12, stages2) The shaders the engine draws with its own translation (PokeSim/SwshField, PokeSim/SwshFieldExtra,
        // PokeSim/SwshLocalLight): a field made only of these is drawn as the game draws it.
        public static readonly string[] DrawnShaders = { "FieldDefaultShader", "SkyDefaultShader", "WaterShader", "LocalLightShader", "GrassBillboardShader" };

        static Vector3 SafeNormal(Vector3 v) => v.LengthSquared() > 1e-12f ? Vector3.Normalize(v) : Vector3.UnitY;
    }
}
