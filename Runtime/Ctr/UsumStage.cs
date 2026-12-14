using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using PokeModelExporter.Export;
using PokeModelExporter.Model;
using PokeModelExporter.Sword;

namespace PokeModelExporter.Ctr
{
    // (stages6, 2026-12-13) Ultra Sun / Ultra Moon's battle backgrounds as battle stages (PokeSim's Docs/battle-stages-plan.md "Phase 6
    // results", Docs/usum-research.md "Battle backgrounds"). Our own reader over the layout the files have:
    //   RomFS a/0/8/1   a GARC of 168 entries, each LZ11; entries 0-165 a "BG" container (magic "BG", u16 30, 31 u32 offsets: 30 slots,
    //                   empty ones zero-length), 166 / 167 two "GFBENV" light environments ("outside", "inside": a fog block and five
    //                   light sets of a directional + an ambient light, with a 480-frame light motion).
    //   BG slot 0       a GF model pack (GfModelPack): one model named after the background ("btl_G_4t_1"), its textures and shaders
    //   slot 1          its looping motion (UV scrolls, colours, mesh visibility; 30-1024 frames)
    //   slots 2-4, 8-10, 14-16, 21-23, 27-29   weather clips in three parts (in 80 frames, hold 19 or 14, out 49): the rain layer
    //                   (btl_G_all_rain / _rain0m) faded in 2-4, the snow layer (btl_G_all_snow0m) 14-16, the sea's colour ramp
    //                   shifted (8-10) or its sun sparkle (21-23) [data: their colour / UV tracks]. In clear weather the layers'
    //                   constant 1 has alpha 0 (the clips' first key and the material's own value), so they draw nothing.
    //   slot 17         a 480-frame clip on the backgrounds with lights or water whose look follows the clock: 20 frames an hour [data:
    //                   btl_G_city's street lights (light02's UV offset) on 0-100 and 370-480, off 130-299]. Since Version 2 the GLB carries
    //                   its values at the stage system's five times (TimeFrames) beside the noon one the materials hold.
    // The models are named by kind: btl_G_* (96: the ground and what stands round it; Elite Four rooms btl_G_4t_1-4, the Champion's
    // btl_G_cham, the terrains btl_G_fw_*), btl_N_* (36, "near" scenery), btl_F_* (19, "far": sea and islands), btl_B_* (15, foreground
    // billboards). No table in the files read names which G / N / F / B a place draws together (searched: every GARC, code.bin, the
    // CROs; Docs/usum-research.md). A stage here is one btl_G_* model on its own: centred on its origin (every ground's floor spans
    // round it), +z towards the player (the Elite Four rooms' door and walkway at +z, the member's emblem at -z), centimetres x 0.01.
    // The GLB: the model through GfModelConvert (the combiner, render state and constants in each material's extras, as the Z-Move
    // stages: PokeSim's CtrMaterials draws them), with slot 1 at a quarter of its length (LoopFrame) and slot 17 at noon (frame 240) baked into the materials'
    // UV transforms and constants and the meshes' visibility (and, since Version 2, the clock clip's values at five times: Times). The lighting is baked into the vertex colours (texture x vertex colour x
    // constant 1 on every BATTLE_bg_* material).
    public static class UsumStage
    {
        public const int Version = 3;     // bump when the GLB changes (the stage's cache stamp; 2 (stages6b): the clock clip at the five times; 3 (usum-fix): each material's render layer / priority)
        public const int ListVersion = 1; // bump when the list changes
        public const string Garc = "a/0/8/1";
        public const string AreaPrefix = "usum_"; // the stage's area on the fields' path ("usum_btl_G_4t_1"); its id is "usum:btl_G_4t_1"
        public const float NoonFrame = 240;  // slot 17's frame at 12:00 (20 frames an hour)
        // (stages6b, owner 2026-12-14 "Random time of day") The stage system's five times (0 morning, 1 noon, 2 evening, 3 night, 4 late
        // night) as slot 17's frames: 07:00, 12:00, 17:39, 21:00, 02:00. Chosen on the clips' plateaus [data: btl_G_do_k's sunbeam atlas
        // steps V 0 (night, to frame 99) / -0.25 (from 123) / -0.5 (208-336) / -0.75 (~353) / -1 (from 361, = 0 on a repeating map); the
        // city's lights off 130-299, on from 370; the forest's light shafts likewise]: the evening's band is the short one, at 353.
        public static readonly float[] TimeFrames = { 140, 240, 353, 420, 40 };
        public static readonly string[] TimeHours = { "07:00", "12:00", "17:39", "21:00", "02:00" };

        public static bool IsBackground(string area) => area != null && area.StartsWith(AreaPrefix, StringComparison.Ordinal);
        public static string AreaOf(string model) => AreaPrefix + model;
        public static string ModelOf(string area) => IsBackground(area) ? area.Substring(AreaPrefix.Length) : null;

        // The 168 entries' model names (null for the light environments), by entry.
        public static List<string> Names(List<List<byte[]>> garc)
        {
            var names = new List<string>();
            foreach (var e in garc)
            {
                string name = null;
                try
                {
                    var slots = e.Count > 0 ? Slots(Lz11.Maybe(e[0])) : null;
                    if (slots != null && slots.Count > 0) name = PackName(slots[0]);
                }
                catch (Exception) { }
                names.Add(name);
            }
            return names;
        }

        // A "BG" container's slots (null when it isn't one).
        public static List<byte[]> Slots(byte[] d)
        {
            if (d == null || d.Length < 8 || d[0] != 'B' || d[1] != 'G') return null;
            return CtrTrainer.Container(d);
        }

        // The model pack's first model name, from its header (cheap: no decoding).
        static string PackName(byte[] d)
        {
            if (!GfModelPack.IsPack(d) || BitConverter.ToInt32(d, 4) < 1) return null;
            int entry = BitConverter.ToInt32(d, 24);
            int len = d[entry];
            return System.Text.Encoding.ASCII.GetString(d, entry + 1, len);
        }

        // The background named `model` as GLB; null when the GARC has no such entry.
        public static byte[] Export(byte[] garcFile, string model, Action<string> log = null)
        {
            if (garcFile == null) return null;
            var garc = Garc_(garcFile);
            int at = Names(garc).IndexOf(model);
            if (at < 0) return null;
            var slots = Slots(Lz11.Maybe(garc[at][0]));
            var pack = GfModelPack.Read(slots[0]);
            var gf = pack.Models[0];
            Bake(gf, Motion(slots, 1), LoopFrame(Motion(slots, 1)));
            var clock = Motion(slots, 17);
            var times = Times(gf, clock);
            Bake(gf, clock, NoonFrame);
            var md = GfModelConvert.ToModel(gf, pack, out var warnings);
            foreach (var w in warnings) log?.Invoke($"{model}: {w}");
            // (stages6b) each material the clock clip moves carries its value at each time: colors "UVTransform<unit>_t<time>" (scale U / V,
            // translation U / V, as "UVTransform<unit>") and "Constant<stage>_t<time>" (the stage's constant, as "Constant<stage>")
            foreach (var mat in md.Materials)
                if (times.TryGetValue(mat.Name.StartsWith("hull ", StringComparison.Ordinal) ? mat.Name.Substring(5) : mat.Name, out var perTime))
                    foreach (var kv in perTime) mat.Colors[kv.Key] = kv.Value;
            // (usum-fix, 2026-12-14) each material's place in the game's draw order: floats "RenderLayer" (0 opaque, 1 translucent) and
            // "RenderPriority" (within the layer). The game draws the background before its Pokemon, layer by layer, by priority: the
            // stadiums' crowd flashes and the festival stage's floor lights test no depth, the caves' grounds write none over their black
            // shell (PokeSim's SwshFieldStage.Usum orders its queues by them).
            var order = gf.Materials.Where(x => x.RenderLayer >= 0).GroupBy(x => x.Name).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            foreach (var mat in md.Materials)
                if (order.TryGetValue(mat.Name.StartsWith("hull ", StringComparison.Ordinal) ? mat.Name.Substring(5) : mat.Name, out var g))
                {
                    mat.Floats["RenderLayer"] = g.RenderLayer;
                    mat.Floats["RenderPriority"] = g.RenderPriority;
                }
            var textures = new Dictionary<string, byte[]>();
            foreach (var t in pack.Textures)
                if (t.Rgba != null) textures[t.Name] = Png.Encode(t.Rgba, t.Width, t.Height);
            return GlbWriter.Write(md, textures, mat =>
            {
                var map = MaterialMapping.Default(mat);
                map.Unlit = true; map.DoubleSided = true; // the game's combiner and render state come from the extras (CtrGlb's)
                return map;
            });
        }

        // (stages6b) The looping clip's frame the GLB stands still at: a quarter of its length, not frame 0. Several loops start on a
        // texture's wrap edge [data: the Elite Four rooms' floating crystals are cut out by a mask (unit 2 of *_sto03) the loop turns and
        // slides from 0, 2 pi in Kahili's room, 0 in Acerola's], so at frame 0 a rounding decided whether a room showed its crystals.
        public static float LoopFrame(GfMotion m) => m == null ? 0 : (float)Math.Floor(m.FrameCount / 4.0);

        static List<List<byte[]>> Garc_(byte[] d) => Ctr.Garc.Read(d);

        static GfMotion Motion(List<byte[]> slots, int slot)
        {
            if (slot >= slots.Count || !GfMotion.IsMotion(slots[slot])) return null;
            try { return GfMotion.Read(slots[slot]); } catch (Exception) { return null; }
        }

        // (stages6b) The clock clip's values per material at the five times (TimeFrames), as material colours: "UVTransform<unit>_t<k>" for
        // its UV tracks, "Constant<stage>_t<k>" for its colour tracks (every combiner stage whose assignment names the track's constant).
        // Only the clip's UV and colour tracks vary with the hour [data: every slot 17 read keeps all its meshes shown at every frame].
        static Dictionary<string, Dictionary<string, Vector4>> Times(GfModelPack.Model gf, GfMotion m)
        {
            var o = new Dictionary<string, Dictionary<string, Vector4>>(StringComparer.Ordinal);
            if (m == null) return o;
            Dictionary<string, Vector4> For(string material) => o.TryGetValue(material, out var d) ? d : o[material] = new Dictionary<string, Vector4>(StringComparer.Ordinal);
            foreach (var u in m.Uvs)
                foreach (var mat in gf.Materials.Where(x => x.Name == u.Material))
                    foreach (var tc in mat.TexCoords.Where(t => t.Unit == u.Unit))
                        for (int k = 0; k < TimeFrames.Length; k++)
                        {
                            float f = TimeFrames[k];
                            For(mat.Name)[$"UVTransform{u.Unit}_t{k}"] = new Vector4(CtrTrainer.Eval(u.Channels[0], f, tc.Scale.X), CtrTrainer.Eval(u.Channels[1], f, tc.Scale.Y),
                                CtrTrainer.Eval(u.Channels[3], f, tc.Translation.X), CtrTrainer.Eval(u.Channels[4], f, tc.Translation.Y));
                        }
            foreach (var c in m.Colors)
                foreach (var mat in gf.Materials.Where(x => x.Name == c.Material))
                    if (c.Index >= 0 && c.Index < 6)
                        for (int k = 0; k < TimeFrames.Length; k++)
                        {
                            var a = new float[4];
                            for (int ch = 0; ch < 4; ch++)
                                a[ch] = Math.Max(0, Math.Min(1, CtrTrainer.Eval(c.Channels[ch], TimeFrames[k], mat.Constants[c.Index * 4 + ch] / 255f)));
                            var v = new Vector4(a[0], a[1], a[2], a[3]);
                            for (int st = 0; st < 6; st++)
                                if (mat.ConstantAssignment[st] == c.Index) For(mat.Name)[$"Constant{st}_t{k}"] = v;
                        }
            return o;
        }

        // A motion's state at `frame` written into the model: its UV tracks into the texture coordinates (scale U / V, rotation,
        // translation U / V), its colour tracks into the material's constants (the track's index = the material's constant), and
        // meshes it hides at that frame left out.
        static void Bake(GfModelPack.Model gf, GfMotion m, float frame)
        {
            if (m == null) return;
            foreach (var u in m.Uvs)
                foreach (var mat in gf.Materials.Where(x => x.Name == u.Material))
                    foreach (var tc in mat.TexCoords.Where(t => t.Unit == u.Unit))
                    {
                        tc.Scale = new Vector2(CtrTrainer.Eval(u.Channels[0], frame, tc.Scale.X), CtrTrainer.Eval(u.Channels[1], frame, tc.Scale.Y));
                        tc.Rotation = CtrTrainer.Eval(u.Channels[2], frame, tc.Rotation);
                        tc.Translation = new Vector2(CtrTrainer.Eval(u.Channels[3], frame, tc.Translation.X), CtrTrainer.Eval(u.Channels[4], frame, tc.Translation.Y));
                    }
            foreach (var c in m.Colors)
                foreach (var mat in gf.Materials.Where(x => x.Name == c.Material))
                    if (c.Index >= 0 && c.Index < 6)
                        for (int k = 0; k < 4; k++)
                        {
                            float v = CtrTrainer.Eval(c.Channels[k], frame, mat.Constants[c.Index * 4 + k] / 255f);
                            mat.Constants[c.Index * 4 + k] = (byte)Math.Round(Math.Max(0, Math.Min(1, v)) * 255);
                        }
            foreach (var (mesh, shown) in m.Visibility)
            {
                int f = Math.Max(0, Math.Min(shown.Length - 1, (int)Math.Round(frame)));
                if (shown.Length > 0 && !shown[f]) gf.Meshes.RemoveAll(x => x.Name == mesh);
            }
        }

        // ---- The stage list (SwshStages' format, game "usum") ----

        // Every btl_G_* background, measured at Sword/Shield's battle places when its files are here (table; null: not measured).
        public static List<SwshStages.Stage> Build(byte[] garcFile, SwshStage table, Action<string> log = null)
        {
            var stages = new List<SwshStages.Stage>();
            if (garcFile == null) return stages;
            var garc = Garc_(garcFile);
            var names = Names(garc);
            for (int i = 0; i < names.Count; i++)
            {
                string name = names[i];
                if (name == null || !name.StartsWith("btl_G_", StringComparison.Ordinal)) continue;
                var s = new SwshStages.Stage { Id = i, Area = AreaOf(name), PresetFrom = "baked", CentreFrom = "origin" };
                stages.Add(s);
                try
                {
                    var slots = Slots(Lz11.Maybe(garc[i][0]));
                    var pack = GfModelPack.Read(slots[0]);
                    var gf = pack.Models[0];
                    Bake(gf, Motion(slots, 1), LoopFrame(Motion(slots, 1)));
                    Bake(gf, Motion(slots, 17), NoonFrame);
                    s.Models.Add(name);
                    foreach (var m in gf.Materials) s.Shaders.Add(m.FragmentShader ?? "?");
                    s.Drawable = true; // (every material is a combiner setup CtrMaterials rebuilds)
                    Measure(s, gf, pack, table);
                }
                catch (Exception x) { s.Issues.Add(("unreadable", null, 0)); log?.Invoke($"{name}: {x.Message}"); }
            }
            return stages;
        }

        // What a Pokemon could stand on: every material but a weather layer ("btl_G_all_*", "*_rain0m", "*_snow0m"): the grounds are
        // alpha-blended layers that write no depth (btl_G_kusa_jime01: blend SrcAlpha / OneMinusSrcAlpha, depth write off; every
        // material has the colour op's blending bit, the opaque ones blend One / Zero) [data]. Walls (what hides the places from the
        // camera): the ones that write depth.
        static bool Weather(GfModelPack.Material m)
        {
            string n = (m.Name ?? "").ToLowerInvariant();
            return n.Contains("_all_") || n.Contains("rain0m") || n.Contains("snow0m");
        }

        static bool WritesDepth(GfModelPack.Material m, ModelData md)
        {
            var mat = md.Materials.FirstOrDefault(x => x.Name == m.Name);
            return mat != null && mat.ShaderOptions.TryGetValue("pica.depth", out var depth) && (Convert.ToUInt32(depth, 16) >> 12 & 1) != 0;
        }

        static void Measure(SwshStages.Stage s, GfModelPack.Model gf, GfModelPack pack, SwshStage table)
        {
            var md = GfModelConvert.ToModel(gf, pack, out _);
            var floor = new HashSet<string>(gf.Materials.Where(m => !Weather(m)).Select(m => m.Name), StringComparer.Ordinal);
            var wall = new HashSet<string>(gf.Materials.Where(m => !Weather(m) && WritesDepth(m, md)).Select(m => m.Name), StringComparer.Ordinal);
            var tris = new List<Vector3>();
            var walls = new List<Vector3>();
            var min = new Vector3(float.MaxValue);
            var max = new Vector3(float.MinValue);
            foreach (var mesh in md.Meshes)
            {
                foreach (var v in mesh.Positions) { min = Vector3.Min(min, v); max = Vector3.Max(max, v); }
                foreach (var sub in mesh.SubMeshes)
                    if (sub.Material != null && floor.Contains(sub.Material))
                        for (int i = 0; i + 2 < sub.Indices.Length; i += 3)
                        {
                            var a = mesh.Positions[sub.Indices[i]]; var b = mesh.Positions[sub.Indices[i + 1]]; var c = mesh.Positions[sub.Indices[i + 2]];
                            tris.Add(a); tris.Add(b); tris.Add(c);
                            if (wall.Contains(sub.Material)) { walls.Add(a); walls.Add(b); walls.Add(c); }
                        }
            }
            s.BoxMin = min;
            s.BoxMax = max;
            s.Triangles = tris.Count / 3;
            SwshStages.MeasurePlaces(s, tris, walls, table);
        }

        // The list as SwshStages' JSON with game "usum": ids "usum:<model>" (the area keeps its "usum_" prefix on the fields' path).
        public static string ToJson(List<SwshStages.Stage> stages, string stamp) => SwshStages.ToJson(stages, stamp, "usum", ListVersion, IdOf);
        public static string IdOf(SwshStages.Stage s) => "usum:" + (ModelOf(s.Area) ?? s.Area);
    }
}
