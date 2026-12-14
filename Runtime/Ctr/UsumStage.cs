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
        public const int Version = 9;     // bump when the GLB changes (the stage's cache stamp; 9 (stagewater2): the looping clip's steady scrolls as "UVScroll<unit>"; 2 (stages6b): the clock clip at the five times; 3 (usum-fix): each material's render layer / priority; 4 (stages-tree2): the Battle Tree's grounds with their near ring, Stacked; 5-7 (stages-tree2): cut-out masks' clear texels bled, CutOuts / Bleed (5 bled every binary-alpha texture, 6 none: never served); 8 (stages-tree3): the masks 4x larger (Upscale), their materials SoftCut)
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
            var names = Names(garc);
            int at = names.IndexOf(model);
            if (at < 0) return null;
            var textures = new Dictionary<string, byte[]>();
            var md = ConvertEntry(garc[at], model, textures, log);
            // (stages-tree2, 2026-12-14) the near ring stacked on the grounds that have one in Stacked (as the game composes an outdoor
            // ground: G + N; no file read pairs them, the names do)
            if (Stacked.Contains(model) && names.IndexOf(NearOf(model)) is int near && near >= 0)
                Merge(md, ConvertEntry(garc[near], NearOf(model), textures, log), NearSuffix);
            return GlbWriter.Write(md, textures, mat =>
            {
                var map = MaterialMapping.Default(mat);
                map.Unlit = true; map.DoubleSided = true; // the game's combiner and render state come from the extras (CtrGlb's)
                return map;
            });
        }

        // (stages-tree2, owner 2026-12-14: "Battle Tree stage for Red/Blue", the coordinator: "the Tree's missing sky") The grounds drawn with
        // their near ring (btl_N_<same name>): the Battle Tree's three, whose rings hold the far side of the Tree (its branches, trunk and
        // the canopy's backdrop plane). Only these: the indoor rooms that have a ring (the stadiums, Festival Plaza, the jungle...) keep
        // their looks (owner: "Indoor ones only"; their verdicts were given without rings). The game's pairing is in no file read
        // (Docs/usum-research.md "Battle backgrounds"): by name. No Tree ground has a far ring or foreground (btl_F_b_* / btl_B_b_*: none).
        public static readonly string[] Stacked = { "btl_G_b_tw", "btl_G_b_t1", "btl_G_b_t2" };
        public const string NearSuffix = " (near)"; // the ring's materials' names end with it (they share the ground's names otherwise)
        public static string NearOf(string ground) => ground.StartsWith("btl_G_", StringComparison.Ordinal) ? "btl_N_" + ground.Substring(6) : null;

        // One background entry as a model: its looping clip at LoopFrame and its clock at noon baked in, the clock's five times and the
        // game's draw order in its materials; its textures added to `textures` (the first of a name kept: the ring's copies are the ground's).
        static ModelData ConvertEntry(List<byte[]> entry, string model, Dictionary<string, byte[]> textures, Action<string> log)
        {
            var slots = Slots(Lz11.Maybe(entry[0]));
            var pack = GfModelPack.Read(slots[0]);
            var gf = pack.Models[0];
            var loop = Motion(slots, 1);
            var scrolls = Scrolls(gf, loop);
            Bake(gf, loop, LoopFrame(loop));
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
            // (stagewater2, 2026-12-14) the looping clip's steady scrolls: colors "UVScroll<unit>" (translation U, V per second at 30 frames a
            // second, from the baked LoopFrame on), for PokeSim to move them live (the water's waves: btl_G_mz1_nami01's three units)
            foreach (var mat in md.Materials)
                if (scrolls.TryGetValue(mat.Name.StartsWith("hull ", StringComparison.Ordinal) ? mat.Name.Substring(5) : mat.Name, out var perUnit))
                    foreach (var kv in perUnit) mat.Colors[kv.Key] = kv.Value;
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
            var cutouts = CutOuts(md);
            // (only the real masks: some alpha-0 texels, every texel 0 or 255)
            cutouts.IntersectWith(pack.Textures.Where(t => t.Rgba != null && IsBinaryAlpha(t.Rgba, t.Width, t.Height) && HasClear(t.Rgba)).Select(t => System.IO.Path.GetFileNameWithoutExtension(t.Name)));
            // (stages-tree3) the materials that cut out by such a mask draw it softened (PokeSim's PicaTev PICA_SOFTCUT): float "SoftCut" 1
            foreach (var mat in md.Materials)
                foreach (var kv in mat.Textures)
                {
                    int unit = kv.Key == "BaseColorMap" ? 0 : kv.Key == "Texture1" ? 1 : kv.Key == "Texture2" ? 2 : -1;
                    if (unit >= 0 && cutouts.Contains(System.IO.Path.GetFileNameWithoutExtension(kv.Value)) && AlphaFrom(mat, unit)) mat.Floats["SoftCut"] = 1;
                }
            foreach (var t in pack.Textures)
                if (t.Rgba != null && !textures.ContainsKey(t.Name))
                {
                    bool cut = cutouts.Contains(System.IO.Path.GetFileNameWithoutExtension(t.Name));
                    int k = cut ? MaskScaleFor(t.Width, t.Height) : 1;
                    var rgba = cut ? Bleed(t.Rgba, t.Width, t.Height) : t.Rgba;
                    textures[t.Name] = k > 1 ? Png.Encode(Upscale(rgba, t.Width, t.Height, k), t.Width * k, t.Height * k) : Png.Encode(rgba, t.Width, t.Height);
                }
            return md;
        }

        // (stages-tree2) The textures whose clear texels never show but through the filter: every material that samples one gives its
        // alpha as the fragment's (combiner stage 0's alpha is that unit's alpha, replaced or multiplied; the later stages keep the
        // previous alpha, replaced or multiplied) and discards alpha 0 (alpha test Greater, or Greater-or-equal with a reference above
        // 0). The other binary-alpha textures show their clear texels' colour (Festival Plaza's neon panel adds them; the jungle's
        // grass draws them), so they keep their bytes.
        static HashSet<string> CutOuts(ModelData md)
        {
            var ok = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            foreach (var mat in md.Materials)
                foreach (var kv in mat.Textures)
                {
                    int unit = kv.Key == "BaseColorMap" ? 0 : kv.Key == "Texture1" ? 1 : kv.Key == "Texture2" ? 2 : -1;
                    string name = System.IO.Path.GetFileNameWithoutExtension(kv.Value);
                    bool q = unit >= 0 && AlphaFrom(mat, unit);
                    ok[name] = (!ok.TryGetValue(name, out var before) || before) && q;
                }
            return new HashSet<string>(ok.Where(kv => kv.Value).Select(kv => kv.Key), StringComparer.OrdinalIgnoreCase);
        }

        static bool AlphaFrom(MaterialData mat, int unit)
        {
            uint Hex(string key) => mat.ShaderOptions.TryGetValue(key, out var v) && uint.TryParse(v, System.Globalization.NumberStyles.HexNumber, null, out var x) ? x : 0;
            uint test = Hex("pica.alphaTest");
            uint func = test >> 4 & 7, reference = test >> 8 & 255;
            if ((test & 1) == 0 || !(func == 6 || (func == 7 && reference > 0))) return false;
            if (!mat.ShaderOptions.TryGetValue("pica.tev", out var tev)) return false;
            var stages = tev.Split(';');
            for (int st = 0; st < stages.Length; st++)
            {
                var f = stages[st].Split(',');
                if (f.Length < 3) return false;
                uint src = uint.Parse(f[0], System.Globalization.NumberStyles.HexNumber), op = uint.Parse(f[1], System.Globalization.NumberStyles.HexNumber),
                    comb = uint.Parse(f[2], System.Globalization.NumberStyles.HexNumber);
                uint a0 = src >> 16 & 15, a1 = src >> 20 & 15, op0 = op >> 12 & 7, op1 = op >> 16 & 7, alpha = comb >> 16 & 15;
                uint want = st == 0 ? 3u + (uint)unit : 15u; // (stage 0: the unit's texture; then the previous stage)
                bool keeps = alpha == 0 ? a0 == want && op0 == 0 : alpha == 1 && ((a0 == want && op0 == 0) || (a1 == want && op1 == 0));
                if (!keeps) return false;
            }
            return true;
        }

        // (stages-tree2, 2026-12-14: the owner saw white fringes on the Battle Tree's leaves) A cut-out mask's clear texels take their
        // neighbours' colour. The Tree's canopy (btl_G_b_*_grd05, the ring's grd07) adds its mask's colour to the leaves (stage 0: leaves +
        // alp03.rgb, alpha = alp03.a, alpha test > 0); the mask is black where solid and white where clear [data], so our bilinear
        // filtering pulled the white into every leaf edge that passed the test. Only CutOuts' textures whose alpha is all 0 or 255 (what
        // shows of their clear texels is the filter's bleed); the rest (soft alpha, weather, glows) keep their bytes. Returns a copy.
        public static byte[] Bleed(byte[] rgba, int w, int h)
        {
            if (rgba == null || rgba.Length < w * h * 4) return rgba;
            bool any = false;
            for (int i = 0; i < w * h; i++)
            {
                byte a = rgba[i * 4 + 3];
                if (a != 0 && a != 255) return rgba;
                if (a == 0) any = true;
            }
            if (!any) return rgba;
            var o = (byte[])rgba.Clone();
            var known = new bool[w * h];
            for (int i = 0; i < w * h; i++) known[i] = o[i * 4 + 3] != 0;
            for (int pass = 0; pass < 16; pass++)
            {
                var next = (bool[])known.Clone();
                bool changed = false;
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        int i = y * w + x;
                        if (known[i]) continue;
                        int r = 0, g = 0, b = 0, n = 0;
                        for (int dy = -1; dy <= 1; dy++)
                            for (int dx = -1; dx <= 1; dx++)
                            {
                                int xx = (x + dx + w) % w, yy = (y + dy + h) % h, j = yy * w + xx; // (wrapping: the masks repeat)
                                if (!known[j]) continue;
                                r += o[j * 4]; g += o[j * 4 + 1]; b += o[j * 4 + 2]; n++;
                            }
                        if (n == 0) continue;
                        o[i * 4] = (byte)(r / n); o[i * 4 + 1] = (byte)(g / n); o[i * 4 + 2] = (byte)(b / n);
                        next[i] = true; changed = true;
                    }
                known = next;
                if (!changed) break;
            }
            return o;
        }

        // (stages-tree3, owner 2026-12-14: "the leaves have a hard cut on the pixels") The cut-out masks drawn MaskScale times larger,
        // resampled smoothly (Catmull-Rom, wrapping: the masks repeat), so their outline is a rounded shape and PicaTev's soft cut-out
        // (threshold 0.5 on the resampled alpha) follows it instead of the texel squares. The Tree's alp03 64 x 32 -> 256 x 128 (MaskScaleFor).
        public const int MaskScale = 4, MaskMaxSide = 512;
        // (no larger than MaskMaxSide on its longer side: the big masks (the forest's trees, the jungle's backdrop, 512+) stay as they are,
        // a 4x of them would be 4-8 MB each)
        public static int MaskScaleFor(int w, int h) => Math.Max(1, Math.Min(MaskScale, MaskMaxSide / Math.Max(1, Math.Max(w, h))));

        static bool HasClear(byte[] rgba)
        {
            for (int i = 3; i < rgba.Length; i += 4) if (rgba[i] == 0) return true;
            return false;
        }

        static bool IsBinaryAlpha(byte[] rgba, int w, int h)
        {
            if (rgba == null || rgba.Length < w * h * 4) return false;
            for (int i = 0; i < w * h; i++) { byte a = rgba[i * 4 + 3]; if (a != 0 && a != 255) return false; }
            return true;
        }

        public static byte[] Upscale(byte[] rgba, int w, int h, int k)
        {
            int W = w * k, H = h * k;
            var o = new byte[W * H * 4];
            static float Cr(float p0, float p1, float p2, float p3, float t) =>
                0.5f * (2 * p1 + (-p0 + p2) * t + (2 * p0 - 5 * p1 + 4 * p2 - p3) * t * t + (-p0 + 3 * p1 - 3 * p2 + p3) * t * t * t);
            for (int y = 0; y < H; y++)
            {
                float sy = (y + 0.5f) / k - 0.5f; int y0 = (int)Math.Floor(sy); float ty = sy - y0;
                for (int x = 0; x < W; x++)
                {
                    float sx = (x + 0.5f) / k - 0.5f; int x0 = (int)Math.Floor(sx); float tx = sx - x0;
                    for (int c = 0; c < 4; c++)
                    {
                        float Row(int yy)
                        {
                            int ry = ((yy % h) + h) % h;
                            float P(int xx) { int rx = ((xx % w) + w) % w; return rgba[(ry * w + rx) * 4 + c]; }
                            return Cr(P(x0 - 1), P(x0), P(x0 + 1), P(x0 + 2), tx);
                        }
                        float v = Cr(Row(y0 - 1), Row(y0), Row(y0 + 1), Row(y0 + 2), ty);
                        o[(y * W + x) * 4 + c] = (byte)Math.Max(0, Math.Min(255, Math.Round(v)));
                    }
                }
            }
            return o;
        }

        // `add`'s nodes, meshes and materials appended to `into` (its bones after into's, its meshes' joints moved with them, its
        // materials renamed with `suffix` so each keeps its own baked state).
        static void Merge(ModelData into, ModelData add, string suffix)
        {
            int nodes = into.Nodes.Count;
            foreach (var n in add.Nodes)
            {
                if (n.Parent >= 0) n.Parent += nodes;
                if (n.SkinIndex >= 0) n.SkinIndex += nodes;
                into.Nodes.Add(n);
            }
            foreach (var mat in add.Materials) mat.Name += suffix;
            into.Materials.AddRange(add.Materials);
            foreach (var mesh in add.Meshes)
            {
                if (mesh.Joints != null) for (int i = 0; i < mesh.Joints.Length; i++) mesh.Joints[i] += nodes;
                foreach (var sub in mesh.SubMeshes) if (sub.Material != null) sub.Material += suffix;
                mesh.Name = "near_" + mesh.Name;
                into.Meshes.Add(mesh);
            }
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

        // (stagewater2) The looping clip's UV translations that run at one steady rate (every key's slope the same: the seas' and lakes'
        // waves, 2 to 8 texture widths a loop), per material and unit as "UVScroll<unit>" = (U, V per second at 30 frames a second, the loop in seconds, 0).
        // Tracks with eased keys (a wobble, a flash) are left baked at LoopFrame.
        static Dictionary<string, Dictionary<string, Vector4>> Scrolls(GfModelPack.Model gf, GfMotion m)
        {
            var o = new Dictionary<string, Dictionary<string, Vector4>>(StringComparer.Ordinal);
            if (m == null) return o;
            float Rate(GfMotion.Curve c)
            {
                if (c == null || !c.Animated || c.Frames == null || c.Frames.Length < 2) return 0;
                float slope = c.Slopes[0];
                foreach (var s in c.Slopes) if (Math.Abs(s - slope) > 1e-5f) return 0;
                return slope * 30;
            }
            foreach (var u in m.Uvs)
            {
                float ru = Rate(u.Channels[3]), rv = Rate(u.Channels[4]);
                if (ru == 0 && rv == 0) continue;
                if (!o.TryGetValue(u.Material, out var d)) o[u.Material] = d = new Dictionary<string, Vector4>(StringComparer.Ordinal);
                d[$"UVScroll{u.Unit}"] = new Vector4(ru, rv, m.FrameCount / 30f, 0); // (z: the loop in seconds, the scroll wraps with it as the game's clip does)
            }
            return o;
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
