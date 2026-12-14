using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using PokeModelExporter.Export;
using PokeModelExporter.Formats;
using PokeModelExporter.Model;

namespace PokeModelExporter.Sword
{
    // (stages3, 2026-12-13) Let's Go Pikachu / Eevee's battle backgrounds as battle stages (PokeSim's Docs/battle-stages-plan.md "Phase 3
    // results"). Our own reader over the layout the files have:
    //   archive/background/<name>.gfpak     a GFLXPACK (LZ4) holding <name>.gfbmdl (the background, metres x 100 as Sword/Shield's),
    //                                       its textures <texture>.bntx, each material's compiled programs <material>.bnsh_fsh /
    //                                       .bnsh_vsh and its clip config <name>.gfbanmcfg (not read: the backgrounds stand still)
    //   battle/data_table/beluga_background.prmb   two lists of 45 rows (the battle backgrounds, then the btl_F_* field variants):
    //                                       a name hash, a Japanese label, the archive's and the model's paths, the clip config's;
    //                                       rows share archives (grass x4, cave x2), two rows have none (Rows)
    //   field/draw_env/default/EnvDirLight0-3.gfblt, EnvAmbLight0-3.gfblt   the light sets: a direction (game axes), a colour, an
    //                                       intensity each (a small FlatBuffers table: Light). Let's Go has no time of day.
    // The background is centred on its own origin (every box read is symmetric round it), +z towards the player as Sword/Shield's.
    // The GLB: the model through its bones (static), every texture slot as an image, the game's material parameters in each
    // material's extras (SwshField.GameParams) plus "lightX/Y/Z" (the direction its LightSetNo names, game axes) for the engine's
    // own translation (PokeSim/LgpeField); UVs as stored. Materials named "shadow" (FieldShadowOnlyShader: a shadow caster drawn
    // in no colour pass, its SkipMainRendering flag) are left out.
    public static class LgpeStage
    {
        public const int Version = 4; // bump when the output changes (the stage's cache stamp; 2 (stages3b): + the battle sky btl_sky;
                                      // 3 (lgpefix, 2026-12-14): the sky only on the backgrounds the table marks outdoor, SkyBackgrounds;
                                      // 4 (stages-lgpe3): each material's "alphaSoft")
        public const string Sky = "btl_sky";
        public const string Table = "battle/data_table/beluga_background.prmb";
        public static string Archive(string name) => $"archive/background/{name}.gfpak";

        // The draw environment the battles take their light from (owner 2026-12-13: "draw_env/default's light sets").
        public const string DrawEnv = "field/draw_env/default";

        public sealed class Light { public Vector3 Dir; public Vector3 Color; public float Intensity = 1; }

        // A .gfblt: root table, field 0 a name ("EnvDirLight"), the direction and colour as inline structs [data: EnvDirLight2
        // (0.537, -0.769, -0.348), colour (1, 1, 1), intensity 1]. Read by layout: the three floats after the first 0x28 bytes are
        // the direction, then the colour and the intensity (every file read has this size: 88-96 bytes).
        public static Light ReadLight(byte[] d)
        {
            if (d == null || d.Length < 0x44) return null;
            return new Light
            {
                Dir = new Vector3(BitConverter.ToSingle(d, 0x28), BitConverter.ToSingle(d, 0x2C), BitConverter.ToSingle(d, 0x30)),
                Color = new Vector3(BitConverter.ToSingle(d, 0x34), BitConverter.ToSingle(d, 0x38), BitConverter.ToSingle(d, 0x3C)),
                Intensity = BitConverter.ToSingle(d, 0x40),
            };
        }

        // read: a Let's Go file by its path under bin/. Null when the archive or its model is missing.
        public static byte[] Export(Func<string, byte[]> read, string name, Action<string> log = null)
        {
            var pakBytes = read(Archive(name));
            if (pakBytes == null) return null;
            var pak = new Gfpak(pakBytes);
            var modelEntry = pak.Find(name + ".gfbmdl");
            if (modelEntry == null) return null;
            var r = SwshModelReader.Read(pak.Read(modelEntry), name);
            var notes = new List<string>();
            // (v2, stages3b) the battle sky, archive/background/btl_sky.gfpak (a 100 m cloud sphere round the origin, FieldObjectShader): the
            // outdoor backgrounds have no sky of their own (an empty grey above them). (v3, lgpefix) Only the backgrounds the table marks
            // outdoor take it (SkyBackgrounds): the caves, the rooms, the Gyms and Viridian Forest are 0 there; with no table, every one.
            var parts = new List<(SwshModelReader.Result R, Gfpak Pak)> { (r, pak) };
            var outdoor = SkyBackgrounds(read(Table));
            if (name != Sky && (outdoor == null || outdoor.Contains(name)) && read(Archive(Sky)) is byte[] skyBytes)
                try
                {
                    var skyPak = new Gfpak(skyBytes);
                    if (skyPak.Find(Sky + ".gfbmdl") is Gfpak.Entry se) parts.Add((SwshModelReader.Read(skyPak.Read(se), Sky), skyPak));
                }
                catch (Exception x) { notes.Add("sky: " + x.Message); }

            // the light sets (direction in the game's axes)
            var lights = new Light[4];
            for (int k = 0; k < 4; k++) lights[k] = ReadLight(read($"{DrawEnv}/EnvDirLight{k}.gfblt"));

            var combined = new ModelData { Name = name, StandardVertexColors = true };
            var materials = new Dictionary<string, SwshModelReader.Material>();
            foreach (var (pr, pp) in parts)
            foreach (var m in pr.Materials)
            {
                if (materials.ContainsKey(m.Name) || m.Shader == "FieldShadowOnlyShader") continue;
                materials[m.Name] = m;
                var data = SwshField.GameParams(new MaterialData { Name = m.Name, Shader = m.Shader }, m);
                int set = (int)Math.Round(OptionInt(m, "LightSetNo"));
                var l = set >= 0 && set < 4 ? lights[set] : null;
                if (l != null) { data.Floats["lightX"] = l.Dir.X; data.Floats["lightY"] = l.Dir.Y; data.Floats["lightZ"] = l.Dir.Z; }
                combined.Materials.Add(data);
            }
            var none = new Dictionary<string, SwshModelReader.Material>(); // (no UV bake: the engine applies each map's transform)
            foreach (var (pr, _) in parts)
            {
                var world = GlbWriter.WorldMatrices(pr.Model);
                foreach (var mesh in pr.Model.Meshes)
                {
                    var kept = mesh.SubMeshes.Where(s => s.Material != null && materials.ContainsKey(s.Material)).ToList();
                    if (kept.Count == 0) continue;
                    mesh.SubMeshes.Clear();
                    mesh.SubMeshes.AddRange(kept);
                    int at = pr.Model.Nodes.FindIndex(x => x.Name == mesh.Name);
                    var o = SwshField.Split(mesh, at >= 0 ? world[at] : Matrix4x4.Identity, none);
                    if (pr != r) o.Name = "sky/" + mesh.Name;
                    combined.Meshes.Add(o);
                }
            }

            // textures: every slot of every material (DepthBuffer is the scene's)
            var textures = new Dictionary<string, byte[]>();
            var decoded = new Dictionary<string, Bntx.Texture>();
            string Png(string file, bool raw)
            {
                if (file == null || file == "DepthBuffer") return null;
                string key = file + (raw ? "_n" : "");
                if (textures.ContainsKey(key + ".png")) return key + ".png";
                var e = pak.Find(file + ".bntx");
                if (e == null) foreach (var (_, pp) in parts) { if (pp.Find(file + ".bntx") is Gfpak.Entry pe) { e = pe; break; } }
                if (e == null) { notes.Add($"texture {file}: not in the archive"); return null; }
                try
                {
                    var t = Bntx.Read(parts.Select(x => x.Pak).First(pp => pp.Entries.Contains(e)).Read(e), raw);
                    decoded[key] = t;
                    textures[key + ".png"] = PokeModelExporter.Export.Png.Encode(raw ? t.Rgba : Bntx.Mapped(t), t.Width, t.Height);
                    return key + ".png";
                }
                catch (Exception x) { notes.Add($"texture {file}: {x.Message}"); return null; }
            }
            var mappings = new Dictionary<string, MaterialMapping>();
            foreach (var m in materials.Values)
            {
                var map = new MaterialMapping { Roughness = 1, Metallic = 0, Unlit = true };
                var data = combined.Materials.First(x => x.Name == m.Name);
                foreach (var kv in m.Textures)
                {
                    bool raw = kv.Key.IndexOf("Normal", StringComparison.OrdinalIgnoreCase) >= 0;
                    string png = Png(kv.Value.File, raw);
                    if (png == null) continue;
                    map.Maps[kv.Key] = png;
                    string key = kv.Value.File + (raw ? "_n" : "");
                    if (decoded.TryGetValue(key, out var t) && (t.Format & 0xFF) == 0x06) data.Floats["srgb:" + kv.Key] = 1;
                    data.Floats["wrap:" + kv.Key] = kv.Value.WrapU;
                }
                // (stages-lgpe3) how soft the card's alpha is: float "alphaSoft", the share of its Texture01's visible texels (alpha over 8%) whose
                // alpha is under 92%. Cut-out cards (the trees, the hills) are a few % (their edges); soft cards (the forest's light shafts) most
                // of it. PokeSim gives the cut-out ones' half-clear edges no depth (LgpeField's LGPE_EDGEDEPTH).
                if (m.Textures.TryGetValue("Texture01", out var alphaTex) && decoded.TryGetValue(alphaTex.File, out var at01) && at01.Rgba != null)
                    data.Floats["alphaSoft"] = AlphaSoft(Bntx.Mapped(at01));
                // the fallback's picture (glTFast): the first colour map the shader family names
                foreach (var slot in new[] { "Texture01", "Ground00Tex01", "CliffTex01", "Rock_tex", "TextureMap01", "WaterNetTex01" })
                    if (map.Maps.TryGetValue(slot, out var png)) { map.BaseColorTexture = png; break; }
                if (m.Blend != 0) map.AlphaBlend = true;
                else if (m.StaticValue("DiscardEnable", 0) > 0) map.AlphaCutoff = Math.Max(0.01f, m.Value("DiscardValuie", 0.5f));
                map.DoubleSided = m.Cull != 1;
                mappings[m.Name] = map;
            }
            foreach (var n in notes) log?.Invoke($"{name}: {n}");
            return GlbWriter.Write(combined, textures, mat => mappings.TryGetValue(mat.Name, out var mm) ? mm : new MaterialMapping());
        }

        static float AlphaSoft(byte[] rgba)
        {
            int seen = 0, soft = 0;
            for (int i = 3; i < rgba.Length; i += 4)
            {
                int a = rgba[i];
                if (a <= 20) continue;
                seen++;
                if (a < 235) soft++;
            }
            return seen == 0 ? 0 : (float)Math.Round(soft / (double)seen, 3);
        }

        // A static switch holding an integer (the files keep some as the integer's bits read as a float: LightSetNo 2 = 2.8E-45).
        static float OptionInt(SwshModelReader.Material m, string name)
        {
            float f = m.StaticValue(name, 0);
            return f != 0 && Math.Abs(f) < 1e-30f ? BitConverter.ToInt32(BitConverter.GetBytes(f), 0) : f;
        }

        // ---- The table: each row's archive (null: none) ----
        public static List<(int List, int Row, string Archive)> Rows(byte[] prmb)
        {
            var rows = new List<(int, int, string)>();
            if (prmb == null) return rows;
            var root = FbTable.Root(prmb);
            var nodes = root.Vector(0);
            var values = root.Vector(1);
            int[] Children(int node)
            {
                var c = nodes.Table(node).Vector(1);
                if (c.IsNull) return new int[0];
                var r = new int[c.Length];
                for (int i = 0; i < r.Length; i++) r[i] = (int)c.U32(i);
                return r;
            }
            string Str(int node)
            {
                int v = nodes.Table(node).I32(2, -1);
                if (v < 0 || v >= values.Length) return null;
                var t = values.Table(v);
                return t.U8(0) == 3 && !t.Table(1).IsNull ? t.Table(1).String(0) : null;
            }
            int list = 0;
            foreach (int l in Children(0))
            {
                int row = 0;
                foreach (int e in Children(l))
                {
                    string archive = Children(e).Select(Str).FirstOrDefault(x => x != null && x.EndsWith(".gfpak", StringComparison.Ordinal));
                    if (archive != null) archive = System.IO.Path.GetFileNameWithoutExtension(archive);
                    rows.Add((list, row++, archive));
                }
                list++;
            }
            return rows;
        }

        // (lgpefix, 2026-12-14) The backgrounds drawn under the battle sky. The table's second list (the btl_F_* field variants, row for
        // row beside the first) carries one integer after its paths, 1 or 0 [data: beluga_background.prmb]: 1 on the rows of grass,
        // mountain, stone, jetty, sand, sea, pond, road, deck and bridge (and the outdoor field variants btl_F_grass / mountain / sea /
        // town / city), 0 on every cave (cave, caveH, caveI, pondH, pondI and the field variants btl_F_cave / caveD / caveH / caveI),
        // every room, every Gym, the Elite Four, the Champion and Viridian Forest. Read as "under the open sky": a row's archive (first
        // list) and its field variant (second list) take the sky when any of their rows says 1. Null when the table can't be read.
        public static HashSet<string> SkyBackgrounds(byte[] prmb)
        {
            if (prmb == null) return null;
            try
            {
                var root = FbTable.Root(prmb);
                var nodes = root.Vector(0);
                var values = root.Vector(1);
                int[] Children(int node)
                {
                    var c = nodes.Table(node).Vector(1);
                    if (c.IsNull) return new int[0];
                    var r = new int[c.Length];
                    for (int i = 0; i < r.Length; i++) r[i] = (int)c.U32(i);
                    return r;
                }
                (int Type, FbTable U) Value(int node)
                {
                    int v = nodes.Table(node).I32(2, -1);
                    if (v < 0 || v >= values.Length) return (-1, default);
                    var t = values.Table(v);
                    return (t.U8(0), t.Table(1));
                }
                string Archive(int row)
                {
                    foreach (int k in Children(row))
                    {
                        var (type, u) = Value(k);
                        if (type == 3 && !u.IsNull && u.String(0) is string x && x.EndsWith(".gfpak", StringComparison.Ordinal))
                            return System.IO.Path.GetFileNameWithoutExtension(x);
                    }
                    return null;
                }
                int? Flag(int row)
                {
                    foreach (int k in Children(row)) { var (type, u) = Value(k); if (type == 1) return u.IsNull ? 0 : u.I32(0); }
                    return null;
                }
                var lists = Children(0);
                if (lists.Length < 2) return null;
                var first = Children(lists[0]);
                var second = Children(lists[1]);
                var sky = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < second.Length; i++)
                {
                    if (Flag(second[i]) != 1) continue;
                    if (Archive(second[i]) is string f) sky.Add(f);
                    if (i < first.Length && Archive(first[i]) is string a) sky.Add(a);
                }
                return sky;
            }
            catch (Exception) { return null; }
        }

        // ---- The stage list (SwshStages' format, game "lgpe") ----
        public const int ListVersion = 2; // bump when the list's content changes (2, stages3b: every archive of the table)
        public static List<SwshStages.Stage> Build(Func<string, byte[]> read, IEnumerable<string> names, SwshStage table, Action<string> log = null)
        {
            var stages = new List<SwshStages.Stage>();
            int id = 0;
            foreach (var name in names)
            {
                var s = new SwshStages.Stage { Id = id++, Area = name, PresetFrom = "draw_env" };
                stages.Add(s);
                try
                {
                    var pakBytes = read(Archive(name));
                    var pak = pakBytes != null ? new Gfpak(pakBytes) : null;
                    var e = pak?.Find(name + ".gfbmdl");
                    if (e == null) { s.Issues.Add(("models", null, 0)); continue; }
                    var r = SwshModelReader.Read(pak.Read(e), name);
                    s.Models.Add(name);
                    foreach (var m in r.Materials) s.Shaders.Add(m.Shader ?? "?");
                    s.Drawable = s.Shaders.All(x => Array.IndexOf(DrawnShaders, x) >= 0);
                    s.CentreFrom = "origin";
                    SwshStages.Measure(s, new List<SwshModelReader.Result> { r }, table);
                }
                catch (Exception x) { s.Issues.Add(("unreadable", null, 0)); log?.Invoke($"{name}: {x.Message}"); }
            }
            return stages;
        }

        // The shader families PokeSim's LgpeField draws (stages3: the families the Boss Rush's 14 backgrounds use).
        public static readonly string[] DrawnShaders =
        {
            "FieldObjectShader", "FieldObjectShader_room", "FieldObjectShader_Emission", "FieldDefaultShader", "FieldBattleShader01",
            "FieldCliffShader01", "FieldRockShader", "FieldGrassShader01", "FieldGrassShader02", "FieldGrassShader05", "FieldTreeShader01",
            "FieldTreeShader04", "FieldWaterShader01", "FieldWaterShader02", "FieldShadowOnlyShader",
            // (stages3b) the other 35 backgrounds' families
            "FieldCliffShader02", "FieldRockShader02", "FieldGrassShader04", "FieldTreeShader02", "FieldWindowShader", "FieldGroundShader01",
        };

        // (stages3b, owner 2026-12-13: all of them) Every archive the background table names, once (rows that share one share its stage;
        // 48 archives, every one in archive/background but btl_sky, which no row names).
        public static List<string> TableBackgrounds(byte[] prmb) =>
            Rows(prmb).Where(r => r.Archive != null).Select(r => r.Archive).Distinct().OrderBy(x => x, StringComparer.Ordinal).ToList();

        // The Boss Rush's 14 (stages3: the Gyms, the Elite Four, the Champion and Silph Co.), the first converted.
        public static readonly string[] Backgrounds =
        {
            "btl_N_nibi", "btl_N_hanada", "btl_N_kuchiba", "btl_N_tamamushi", "btl_N_yamabuki", "btl_N_sekichiku", "btl_N_guren", "btl_N_tokiwa",
            "btl_N_kanna", "btl_N_shiba", "btl_N_kikuko", "btl_N_wataru", "btl_N_champion", "btl_N_company",
        };

        // A Let's Go stage's area name: the background's own ("btl_N_nibi"); Sword/Shield's all start "a_".
        public static bool IsBackground(string area) => area != null && area.StartsWith("btl_", StringComparison.Ordinal);
    }
}
