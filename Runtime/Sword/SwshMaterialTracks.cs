using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using PokeModelExporter.Export;
using PokeModelExporter.Formats;
using PokeModelExporter.Model;

namespace PokeModelExporter.Sword
{
    // (zs5 2026-11-28, owner: "I thought we were translating instructions that makes stuff shine directly so moves like moongeist beam
    // would inherit this") A Sword/Shield clip's material tracks, translated for every clip carried onto a model, as material tracks
    // in its actor.json that PokeSim's ModelClipDriver plays for whatever clip plays (before, two clips' layer tracks were typed into
    // MoveFxPlayer by hand: Zacian's sword, Solgaleo's body):
    //   PokeDefaultShader's Layer1OverLerpValue (the material turned into its colour layer, LyCol0Tex) with EmissionMaskVal (that
    //     layer drawn unshaded) -> "SwshLayer" (r = the layer's amount, g = its emission, when keyed);
    //   L1AddColor0Val (the layer's added colour L1AddColor0) -> "SwshAdd" (r);
    //   ConstantAlpha -> "SwshAlpha" (r), and the mesh hidden while it is 0 when the material is its mesh's only one.
    // A Scarlet/Violet (or Legends Z-A) model has its own meshes, materials and UVs, so each Sword/Shield material is found on it by
    // place: every submesh of the model votes with its vertices' nearest Sword/Shield vertices (the rigs share their rest pose; the
    // search kept to the Sword/Shield meshes whose name holds the model mesh's words, so overlapping shells don't mix: Lunala's star
    // dome and its clear dome) and plays a keyed material's tracks when at least half its vertices sit on keyed materials. The layer
    // itself is baked onto the model's own UVs: each texel of the submesh's triangles takes the layer colour (LyCol0Tex at its UV
    // transform) of the nearest Sword/Shield vertex, alpha = the layer's alpha there, 0 where that vertex's material isn't keyed
    // (Solgaleo's blue face mask, FaceBase, keeps its colour), as a PNG in actor.json ("swshLayers": "<mesh>|<material>" -> { map
    // (base64 PNG over the mesh's first UVs, rows as the stored v), emission (the emission mask's mean), add (L1AddColor0) }).
    // Not carried: UV moves of other materials than the marks (another texture: SwshImport.AddMarks carries the marks' own), layers of
    // effect materials (PokeDefaultShaderNone) on another model, and on Sword/Shield's own models the layer (their bake already mixes it
    // in: SwshMaterials.Bake), only alpha and the added colour.
    public static class SwshMaterialTracks
    {
        // Set by the host (PokeSim's SwshResearch.SwshMatTracks; " swshmat<Version>" in the owners' model stamp). Off: as before.
        public static bool Enabled = true;
        // (zs6 2026-11-28, owner: Behemoth Bash's shield "changes to a lower quality and uglier texture"; then "yes, glow from our own
        // textures") On = zs5's painted maps (the layer baked over the model's UVs from the nearest vertex): research only
        // (PokeSim's SwshResearch.SwshLayerPaint). Off (the default): no map; a palette per layer (BakePalette) that turns the
        // model's own colours into the layer's.
        public static bool Paint = false;
        // (2: the layer baked over the model's UVs, not a palette; 3: at the surface point, maps sized by UV area; 4: zs6's palettes)
        public static int Version => Paint ? 3 : 4;
        const int MapSize = 256; // (zs5's start: Bake grows or shrinks it, 128..1024)

        // Png: zs5's painted map (Paint); Palette (zs6): per colour of Sword/Shield's material under it, 8 floats: that colour (linear
        // rgb), what the layer makes of it (linear rgb), its emission mask, the layer's alpha there.
        public sealed class Layer { public byte[] Png; public float[] Palette; public float Emission; public Vector3 Add; public bool HasAdd; }

        public sealed class Context
        {
            internal SwshModelReader.Result Sw;
            internal Func<string, Bntx.Texture> Texture;
            internal ModelData Target;
            internal bool Same; // the Sword/Shield model itself (its own meshes and materials)
            internal string[][] SwMaterial; // per Sword/Shield mesh, per vertex: its material
            internal Dictionary<(int, int, int), List<(int Mesh, int Vertex)>> Grid;
            internal readonly Dictionary<int, List<int>[]> Around = new Dictionary<int, List<int>[]>();
            internal readonly Dictionary<string, HashSet<int>> Allowed = new Dictionary<string, HashSet<int>>(); // target mesh -> Sword/Shield meshes searched
            // per target submesh (mesh, material): its vertices' nearest Sword/Shield vertices, by their material
            internal readonly Dictionary<(string Mesh, string Material), Dictionary<string, List<(int Mesh, int Vertex)>>> Votes =
                new Dictionary<(string, string), Dictionary<string, List<(int, int)>>>();
            internal readonly Dictionary<(string, string), int> Totals = new Dictionary<(string, string), int>();
            public readonly Dictionary<string, Layer> Layers = new Dictionary<string, Layer>(); // "mesh|material"
            public readonly List<string> Notes = new List<string>();
            internal readonly HashSet<string> Used = new HashSet<string>(); // the layers some clip's track plays
            // (zs6) Sword/Shield's triangles on the grid (each in every cell its box touches), for the bake's surface mapping
            internal List<(int Mesh, int A, int B, int C, string Material)> Tris;
            internal Dictionary<(int, int, int), List<int>> TriGrid;
            internal int[] TriSeen; internal int TriStamp;
        }

        const float Cell = 0.05f;
        static (int, int, int) CellOf(Vector3 p) => ((int)Math.Floor(p.X / Cell), (int)Math.Floor(p.Y / Cell), (int)Math.Floor(p.Z / Cell));

        // The context for a model: `target` the model the clips go onto (a Scarlet/Violet one, or the Sword/Shield model itself:
        // same), `sw` the Sword/Shield model read from the pack.
        public static Context Prepare(ModelData target, SwshModelReader.Result sw, SwshPack pack, bool same)
        {
            var decoded = new Dictionary<string, Bntx.Texture>();
            var ctx = new Context
            {
                Sw = sw, Target = target, Same = same,
                Texture = file =>
                {
                    if (file == null) return null;
                    if (decoded.TryGetValue(file, out var t)) return t;
                    var bytes = pack.ReadNamed(file + ".bntx");
                    try { return decoded[file] = bytes != null ? Bntx.Read(bytes) : null; }
                    catch { return decoded[file] = null; }
                },
            };
            // Sword/Shield's vertices on a grid (5 cm cells), with each one's material.
            ctx.SwMaterial = new string[sw.Model.Meshes.Count][];
            for (int mi = 0; mi < sw.Model.Meshes.Count; mi++)
            {
                var m = sw.Model.Meshes[mi];
                var mats = new string[m.Positions?.Length ?? 0];
                foreach (var s in m.SubMeshes) foreach (int i in s.Indices) if (i < mats.Length && mats[i] == null) mats[i] = s.Material;
                ctx.SwMaterial[mi] = mats;
            }
            ctx.Grid = new Dictionary<(int, int, int), List<(int Mesh, int Vertex)>>();
            for (int mi = 0; mi < sw.Model.Meshes.Count; mi++)
            {
                var pos = sw.Model.Meshes[mi].Positions;
                if (pos == null) continue;
                for (int v = 0; v < pos.Length; v++)
                {
                    if (ctx.SwMaterial[mi][v] == null) continue;
                    var c = CellOf(pos[v]);
                    if (!ctx.Grid.TryGetValue(c, out var list)) ctx.Grid[c] = list = new List<(int, int)>();
                    list.Add((mi, v));
                }
            }
            var swWords = sw.Model.Meshes.Select(m => Words(m.Name)).ToList();
            foreach (var mesh in target.Meshes)
            {
                if (mesh.Positions == null) continue;
                var allowed = new HashSet<int>();
                if (same) { int i = sw.Model.Meshes.FindIndex(m => m.Name == mesh.Name); if (i >= 0) allowed.Add(i); }
                else
                {
                    // (the Sword/Shield meshes whose name holds all the model mesh's words: "offset stars" -> OffsetA_Stars / _Stars2)
                    var words = Words(mesh.Name);
                    for (int i = 0; i < swWords.Count; i++)
                        if (words.Count > 0 && words.All(w => swWords[i].Any(x => x.StartsWith(w, StringComparison.Ordinal) || w.StartsWith(x, StringComparison.Ordinal)))) allowed.Add(i);
                }
                ctx.Allowed[mesh.Name] = allowed;
                if (same) continue;
                foreach (var sub in mesh.SubMeshes)
                {
                    var key = (mesh.Name, sub.Material);
                    if (ctx.Votes.ContainsKey(key)) continue;
                    var verts = sub.Indices.Distinct().ToList();
                    int stride = Math.Max(1, verts.Count / 1500);
                    var votes = new Dictionary<string, List<(int, int)>>();
                    int total = 0;
                    for (int k = 0; k < verts.Count; k += stride)
                    {
                        var near = Nearest(ctx, mesh.Positions[verts[k]], allowed);
                        if (near.Mesh < 0) continue;
                        string m = ctx.SwMaterial[near.Mesh][near.Vertex];
                        if (!votes.TryGetValue(m, out var l)) votes[m] = l = new List<(int, int)>();
                        l.Add(near);
                        total++;
                    }
                    ctx.Votes[key] = votes;
                    ctx.Totals[key] = total;
                }
            }
            return ctx;
        }

        // "pm0874_00_00_offset_stars_mesh_shape" -> offset, stars; "pm0874_00_OffsetA_Stars2Skin" -> offset, a, stars2
        static List<string> Words(string name)
        {
            var s = name;
            foreach (var end in new[] { "_mesh_shape", "Skin", "Shape" }) if (s.EndsWith(end, StringComparison.Ordinal)) s = s.Substring(0, s.Length - end.Length);
            var parts = new List<string>();
            foreach (var p in s.Split('_'))
            {
                if (p.Length == 0 || p.StartsWith("pm", StringComparison.Ordinal) && p.Length == 6 || p.All(char.IsDigit)) continue;
                int start = 0;
                for (int i = 1; i <= p.Length; i++)
                    if (i == p.Length || char.IsUpper(p[i]) && !char.IsUpper(p[i - 1]))
                    {
                        parts.Add(p.Substring(start, i - start).ToLowerInvariant());
                        start = i;
                    }
            }
            parts.RemoveAll(x => x == "mesh" || x == "shape" || x == "skin");
            return parts;
        }

        // The nearest Sword/Shield vertex to p among the allowed meshes (all when none are), (-1, -1) past 20 cm.
        static (int Mesh, int Vertex) Nearest(Context ctx, Vector3 p, HashSet<int> allowed)
        {
            var (cx, cy, cz) = CellOf(p);
            (int, int) best = (-1, -1);
            float bestD = float.MaxValue;
            bool any = allowed != null && allowed.Count > 0;
            var meshes = ctx.Sw.Model.Meshes;
            for (int r = 0; r <= 4; r++)
            {
                for (int x = cx - r; x <= cx + r; x++)
                    for (int y = cy - r; y <= cy + r; y++)
                        for (int z = cz - r; z <= cz + r; z++)
                        {
                            if (Math.Max(Math.Abs(x - cx), Math.Max(Math.Abs(y - cy), Math.Abs(z - cz))) != r) continue;
                            if (!ctx.Grid.TryGetValue((x, y, z), out var list)) continue;
                            foreach (var (m, v) in list)
                            {
                                if (any && !allowed.Contains(m)) continue;
                                float d = Vector3.DistanceSquared(p, meshes[m].Positions[v]);
                                if (d < bestD) { bestD = d; best = (m, v); }
                            }
                        }
                if (best.Item1 >= 0 && Math.Sqrt(bestD) < r * Cell) break; // (nothing nearer can sit in a farther ring)
            }
            return best;
        }

        // A clip's material tracks onto `clip` (frames as the clip's). skip: Sword/Shield materials handled elsewhere (the marks, faces).
        public static void AddTracks(Context ctx, byte[] gfbanm, AnimationData clip, ICollection<string> skip = null)
        {
            if (!Enabled || ctx == null) return;
            var channels = SwshReaders.ReadMaterialTracks(gfbanm);
            Keys<float> Changing(string material, string name)
            {
                var k = channels.FirstOrDefault(c => c.Material == material && c.Name == name)?.X;
                return k != null && k.Values.Length > 1 && k.Values.Any(v => Math.Abs(v - k.Values[0]) > 1e-4f) ? k : null;
            }
            var mats = ctx.Sw.Materials.ToDictionary(m => m.Name);
            var keyed = new Dictionary<string, (Keys<float> Layer, Keys<float> Emission, Keys<float> Add, Keys<float> Alpha)>();
            foreach (var name in channels.Select(c => c.Material).Distinct())
            {
                if (skip != null && skip.Contains(name) || !mats.ContainsKey(name)) continue;
                var layer = Changing(name, "Layer1OverLerpValue");
                var emi = Changing(name, "EmissionMaskVal");
                var add = Changing(name, "L1AddColor0Val");
                var alpha = Changing(name, "ConstantAlpha");
                // (the layer goes with its emission: a material that only keys EmissionMaskVal keeps its static layer amount)
                if (layer == null && emi != null && mats[name].Flag("Layer1Enable")) layer = Const(mats[name].Value("Layer1OverLerpValue", 0), emi);
                if (ctx.Same) layer = null; // (Sword/Shield's own bake has the layer in it already)
                if (layer != null && mats[name].Texture("LyCol0Tex") == null) layer = null;
                // (an effect material's layer, PokeDefaultShaderNone (Lunala's / Solgaleo's face domes EffA_Face00 / 01: blended streaks
                // under a stars layer): another model draws that effect its own way, an overlay can't swap it)
                if (layer != null && !ctx.Same && (mats[name].Shader ?? "").EndsWith("None", StringComparison.Ordinal)) layer = null;
                if (add != null && mats[name].Texture("LyCol0Tex") == null) add = null;
                if (layer != null || add != null || alpha != null) keyed[name] = (layer, layer != null ? emi : null, add, alpha);
            }
            if (keyed.Count == 0) return;

            // Which target submeshes play which material's tracks.
            var plays = new List<((string Mesh, string Material) Target, string Sw)>();
            if (ctx.Same)
            {
                foreach (var mesh in ctx.Target.Meshes)
                    foreach (var sub in mesh.SubMeshes)
                        if (keyed.ContainsKey(sub.Material)) plays.Add(((mesh.Name, sub.Material), sub.Material));
            }
            else
                foreach (var kv in ctx.Votes)
                {
                    int total = ctx.Totals[kv.Key];
                    if (total == 0) continue;
                    int on = kv.Value.Where(v => keyed.ContainsKey(v.Key)).Sum(v => v.Value.Count);
                    if (on * 2 < total) continue;
                    var top = kv.Value.Where(v => keyed.ContainsKey(v.Key)).OrderByDescending(v => v.Value.Count).First().Key;
                    plays.Add((kv.Key, top));
                }

            var layered = new HashSet<string>(keyed.Where(k => k.Value.Layer != null || k.Value.Add != null).Select(k => k.Key));
            foreach (var (target, sw) in plays)
            {
                var (layerKeys, emiKeys, addKeys, alphaKeys) = keyed[sw];
                string id = target.Mesh + "|" + target.Material;
                if (layerKeys != null || addKeys != null)
                {
                    if (!ctx.Layers.TryGetValue(id, out var info)) ctx.Layers[id] = info = Bake(ctx, target, layered, mats);
                    if (info == null) layerKeys = emiKeys = addKeys = null;
                    else if (addKeys != null)
                    {
                        info.Add = mats[sw].Colors.TryGetValue("L1AddColor0", out var a) ? a : Vector3.One;
                        info.HasAdd = true;
                    }
                }
                if (layerKeys != null || addKeys != null) ctx.Used.Add(id);
                if (layerKeys != null)
                    clip.MaterialTracks.Add(new MaterialTrackData { Mesh = target.Mesh, Material = target.Material, Parameter = "SwshLayer", R = layerKeys, G = emiKeys });
                if (addKeys != null)
                    clip.MaterialTracks.Add(new MaterialTrackData { Mesh = target.Mesh, Material = target.Material, Parameter = "SwshAdd", R = addKeys });
                if (alphaKeys != null)
                {
                    clip.MaterialTracks.Add(new MaterialTrackData { Mesh = target.Mesh, Material = target.Material, Parameter = "SwshAlpha", R = alphaKeys });
                    var mesh = ctx.Target.Meshes.FirstOrDefault(x => x.Name == target.Mesh);
                    if (mesh != null && mesh.SubMeshes.All(s => s.Material == target.Material) && !clip.VisibilityTracks.Any(v => v.Mesh == target.Mesh))
                    {
                        var times = new List<float>(); var shown = new List<bool>();
                        for (int i = 0; i < alphaKeys.Values.Length; i++)
                        {
                            bool v = alphaKeys.Values[i] > 0.001f;
                            if (shown.Count == 0 || shown[shown.Count - 1] != v) { times.Add(v && i > 0 ? alphaKeys.Times[i - 1] : alphaKeys.Times[i]); shown.Add(v); }
                        }
                        clip.VisibilityTracks.Add(new VisibilityTrackData { Mesh = target.Mesh, Keys = new Keys<bool> { Times = times.ToArray(), Values = shown.ToArray() } });
                    }
                }
                if (layerKeys == null && addKeys == null && alphaKeys == null) continue;
                ctx.Notes.Add($"{clip.Name}: {sw} -> {id}{(layerKeys != null ? " layer" : "")}{(emiKeys != null ? "+emission" : "")}{(addKeys != null ? " add" : "")}{(alphaKeys != null ? " alpha" : "")}");
            }
        }

        static Keys<float> Const(float v, Keys<float> like) => new Keys<float> { Times = (float[])like.Times.Clone(), Values = like.Values.Select(_ => v).ToArray() };

        // The Sword/Shield triangles around each vertex of a mesh, made on first use.
        static List<int>[] Around(Context ctx, int mi)
        {
            if (ctx.Around.TryGetValue(mi, out var around)) return around;
            var mesh = ctx.Sw.Model.Meshes[mi];
            around = new List<int>[mesh.Positions.Length];
            foreach (var sub in mesh.SubMeshes)
                for (int t = 0; t + 2 < sub.Indices.Length; t += 3)
                    for (int k = 0; k < 3; k++) (around[sub.Indices[t + k]] ??= new List<int>()).Add(t);
            // (t indexes the first submesh holding it; kept with its submesh's indices)
            ctx.Around[mi] = around;
            return around;
        }

        // The UVs at point p on the Sword/Shield surface near vertex v: p projected onto the triangle round v it falls in (or nearest),
        // its UV sets interpolated there; the vertex's own when no triangle has it.
        static (Vector2 Uv0, Vector2 Uv1) UvAt(Context ctx, int mi, int v, Vector3 p)
        {
            var mesh = ctx.Sw.Model.Meshes[mi];
            var uv0 = mesh.TexCoords[0];
            var uv1 = mesh.TexCoords.Count > 1 && mesh.TexCoords[1] != null ? mesh.TexCoords[1] : uv0;
            var around = Around(ctx, mi)[v];
            if (around == null) return (uv0[v], uv1[v]);
            float best = float.MinValue; (int, int, int) tri = (v, v, v); Vector3 w = new Vector3(1, 0, 0);
            foreach (var sub in mesh.SubMeshes)
                foreach (int t in around)
                {
                    if (t + 2 >= sub.Indices.Length) continue;
                    int a = sub.Indices[t], b = sub.Indices[t + 1], c = sub.Indices[t + 2];
                    if (a != v && b != v && c != v) continue;
                    Vector3 pa = mesh.Positions[a], ab = mesh.Positions[b] - pa, ac = mesh.Positions[c] - pa, ap = p - pa;
                    float d00 = Vector3.Dot(ab, ab), d01 = Vector3.Dot(ab, ac), d11 = Vector3.Dot(ac, ac), d20 = Vector3.Dot(ap, ab), d21 = Vector3.Dot(ap, ac);
                    float den = d00 * d11 - d01 * d01;
                    if (Math.Abs(den) < 1e-14f) continue;
                    float wb = (d11 * d20 - d01 * d21) / den, wc = (d00 * d21 - d01 * d20) / den, wa = 1 - wb - wc;
                    float inside = Math.Min(wa, Math.Min(wb, wc));
                    if (inside > best) { best = inside; tri = (a, b, c); w = new Vector3(wa, wb, wc); }
                }
            w = Vector3.Max(w, Vector3.Zero);
            float sum = w.X + w.Y + w.Z;
            if (sum <= 0) return (uv0[v], uv1[v]);
            w /= sum;
            Vector2 I(Vector2[] uv) => uv[tri.Item1] * w.X + uv[tri.Item2] * w.Y + uv[tri.Item3] * w.Z;
            return (I(uv0), I(uv1));
        }

        // The Sword/Shield layer at point p near vertex v: its colour (LyCol0Tex over the colour by the layer's alpha), that alpha, the
        // emission mask, and how much it differs from the colour under it; null when v's material has no layer in this clip set.
        static (Vector3 Layer, float Alpha, float Emission, float Change, Vector3 Base)? LayerAt(Context ctx, int mi, int v, Vector3 p, ISet<string> layered,
            Dictionary<string, SwshModelReader.Material> mats, float[] rgba)
        {
            string matName = ctx.SwMaterial[mi][v];
            var mesh = ctx.Sw.Model.Meshes[mi];
            if (mesh.TexCoords.Count == 0 || mesh.TexCoords[0] == null) return null;
            var (at0, at1) = UvAt(ctx, mi, v, p);
            return LayerAt(ctx, matName, at0, at1, layered, mats, rgba, false);
        }

        // The layer of Sword/Shield material matName at its UVs at0 / at1 (zs6: bilinear, the colour weighted by alpha; the layer's
        // own alpha, so only where the layer is the model changes, as in the game).
        static (Vector3 Layer, float Alpha, float Emission, float Change, Vector3 Base)? LayerAt(Context ctx, string matName, Vector2 at0, Vector2 at1, ISet<string> layered,
            Dictionary<string, SwshModelReader.Material> mats, float[] rgba, bool surface)
        {
            if (matName == null || !layered.Contains(matName) || !mats.TryGetValue(matName, out var m)) return null;
            var lyTex = ctx.Texture(m.Texture("LyCol0Tex"));
            if (lyTex == null) return null;
            var Sample = surface ? (Action<Bntx.Texture, float, float, int, int, float[]>)SampleBilinear : SampleNearest;
            float u = at0.X, gv = 1 - at0.Y; // (game v: up)
            Vector3 baseCol = m.Colors.TryGetValue("ConstantColor0", out var k0) ? k0 : Vector3.One;
            var (wu, wv) = WrapOf(m, "Col0Tex");
            float cu = (u - m.Value("ColorUVTranslateU", 0)) * m.Value("ColorUVScaleU", 1) + m.Value("ColorBaseU", 0);
            float cv = (gv - m.Value("ColorUVTranslateV", 0)) * m.Value("ColorUVScaleV", 1) + m.Value("ColorBaseV", 0);
            if (!(m.Flags.TryGetValue("useColorTex", out var use) && !use) && ctx.Texture(m.Texture("Col0Tex")) is Bntx.Texture col)
            {
                Sample(col, cu, cv, wu, wv, rgba);
                baseCol = new Vector3(rgba[0], rgba[1], rgba[2]);
            }
            var lat = m.StaticValue("Layer1UvIdx", 0) > 0 ? at1 : at0;
            float lu = lat.X, lv = 1 - lat.Y;
            var (lwu, lwv) = WrapOf(m, "LyCol0Tex");
            Sample(lyTex, (lu - m.Value("Layer1UVTranslateU", 0)) * m.Value("Layer1UVScaleU", 1) + m.Value("Layer1BaseU", 0),
                (lv - m.Value("Layer1UVTranslateV", 0)) * m.Value("Layer1UVScaleV", 1) + m.Value("Layer1BaseV", 0), lwu, lwv, rgba);
            float a = rgba[3];
            var layer = surface ? new Vector3(rgba[0], rgba[1], rgba[2]) : Vector3.Lerp(baseCol, new Vector3(rgba[0], rgba[1], rgba[2]), a);
            float emi = 0;
            if (m.Flag("EmissionMaskUse") && ctx.Texture(m.Texture("EmissionMaskTex")) is Bntx.Texture e)
            {
                var (ewu, ewv) = WrapOf(m, "EmissionMaskTex");
                Sample(e, cu, cv, ewu, ewv, rgba);
                emi = rgba[0];
            }
            var d = (layer - baseCol) * (surface ? a : 1);
            return (layer, ctx.Same || surface ? a : 1, emi, Math.Abs(d.X) + Math.Abs(d.Y) + Math.Abs(d.Z), baseCol);
        }

        // The layer of a target submesh baked over its own first UVs (128..1024 square by its UV area, rows as the stored v, which runs down): each texel of
        // its triangles takes the layer at the Sword/Shield surface there (the nearest vertex's triangle, its UVs interpolated) (alpha 0 where that vertex has none), then grown 2 texels past
        // the islands' edges for filtering. Null (left out) when nothing has a layer there, when the layer is black all over (an additive
        // effect's: adds nothing) or the same as the colour under it everywhere (Decidueye's eyes, a clear layer where they sample it).
        static Layer Bake(Context ctx, (string Mesh, string Material) target, ISet<string> layered, Dictionary<string, SwshModelReader.Material> mats)
        {
            if (!Paint) return BakePalette(ctx, target, layered, mats);
            var mesh = ctx.Target.Meshes.FirstOrDefault(m => m.Name == target.Mesh);
            var sub = mesh?.SubMeshes.FirstOrDefault(s => s.Material == target.Material);
            var uv = mesh != null && mesh.TexCoords.Count > 0 ? mesh.TexCoords[0] : null;
            if (sub == null || uv == null || mesh.Positions == null) return null;
            var allowed = ctx.Allowed.TryGetValue(mesh.Name, out var al) ? al : null;
            var rgba = new float[4];
            // (sized so the submesh's UV islands get about 60 000 texels: Zacian's sword blades sit in a sliver of their texture)
            double uvArea = 0;
            for (int t = 0; t + 2 < sub.Indices.Length; t += 3)
            {
                Vector2 a = uv[sub.Indices[t]], b = uv[sub.Indices[t + 1]], c = uv[sub.Indices[t + 2]];
                uvArea += Math.Abs((b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y)) / 2;
            }
            int N = MapSize;
            while (N < 1024 && uvArea * N * N < 60000) N *= 2;
            while (N > 128 && uvArea * N * N > 240000) N /= 2;
            var map = new byte[N * N * 4];
            var filled = new bool[N * N];
            float emiSum = 0, changeMax = 0, brightMax = 0; int count = 0;
            for (int t = 0; t + 2 < sub.Indices.Length; t += 3)
            {
                int i0 = sub.Indices[t], i1 = sub.Indices[t + 1], i2 = sub.Indices[t + 2];
                Vector2 a = uv[i0], b = uv[i1], c = uv[i2];
                // (a triangle past 0..1 is moved back by its corner's whole tile)
                var shift = new Vector2((float)Math.Floor(Math.Min(a.X, Math.Min(b.X, c.X))), (float)Math.Floor(Math.Min(a.Y, Math.Min(b.Y, c.Y))));
                a -= shift; b -= shift; c -= shift;
                float area = (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y);
                if (Math.Abs(area) < 1e-12f) continue;
                int x0 = Math.Max(0, (int)Math.Floor(Math.Min(a.X, Math.Min(b.X, c.X)) * N - 1)), x1 = Math.Min(N - 1, (int)Math.Ceiling(Math.Max(a.X, Math.Max(b.X, c.X)) * N + 1));
                int y0 = Math.Max(0, (int)Math.Floor(Math.Min(a.Y, Math.Min(b.Y, c.Y)) * N - 1)), y1 = Math.Min(N - 1, (int)Math.Ceiling(Math.Max(a.Y, Math.Max(b.Y, c.Y)) * N + 1));
                for (int y = y0; y <= y1; y++)
                    for (int x = x0; x <= x1; x++)
                    {
                        if (filled[y * N + x]) continue;
                        var p = new Vector2((x + 0.5f) / N, (y + 0.5f) / N);
                        float w1 = ((p.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (p.Y - a.Y)) / area;
                        float w2 = ((b.X - a.X) * (p.Y - a.Y) - (p.X - a.X) * (b.Y - a.Y)) / area;
                        float w0 = 1 - w1 - w2;
                        const float eps = -0.02f;
                        if (w0 < eps || w1 < eps || w2 < eps) continue;
                        var pos = mesh.Positions[i0] * w0 + mesh.Positions[i1] * w1 + mesh.Positions[i2] * w2;
                        var near = Nearest(ctx, pos, allowed);
                        if (near.Mesh < 0) continue;
                        var l = LayerAt(ctx, near.Mesh, near.Vertex, pos, layered, mats, rgba);
                        int o = (y * N + x) * 4;
                        filled[y * N + x] = true;
                        if (l.HasValue)
                        {
                            var (col, alpha, emi, change, _) = l.Value;
                            map[o] = Byte(col.X); map[o + 1] = Byte(col.Y); map[o + 2] = Byte(col.Z); map[o + 3] = Byte(alpha);
                            emiSum += emi; count++;
                            changeMax = Math.Max(changeMax, change);
                            brightMax = Math.Max(brightMax, Math.Max(col.X, Math.Max(col.Y, col.Z)));
                        }
                    }
            }
            if (count == 0) { ctx.Notes.Add($"layer {target.Mesh}|{target.Material}: no layer under it, left out"); return null; }
            if (brightMax < 0.06f) { ctx.Notes.Add($"layer {target.Mesh}|{target.Material}: black (an additive effect's), left out"); return null; }
            if (!ctx.Same && changeMax < 0.06f) { ctx.Notes.Add($"layer {target.Mesh}|{target.Material}: the same as the colour under it, left out"); return null; }
            // (grown past the islands' edges: bilinear filtering and mip levels read the texels around)
            for (int pass = 0; pass < 2; pass++)
            {
                var grow = (bool[])filled.Clone();
                for (int y = 0; y < N; y++)
                    for (int x = 0; x < N; x++)
                    {
                        if (filled[y * N + x]) continue;
                        for (int k = 0; k < 4; k++)
                        {
                            int nx = x + (k == 0 ? 1 : k == 1 ? -1 : 0), ny = y + (k == 2 ? 1 : k == 3 ? -1 : 0);
                            if (nx < 0 || ny < 0 || nx >= N || ny >= N || !filled[ny * N + nx]) continue;
                            Buffer.BlockCopy(map, (ny * N + nx) * 4, map, (y * N + x) * 4, 4);
                            grow[y * N + x] = true;
                            break;
                        }
                    }
                filled = grow;
            }
            return new Layer { Png = Png.Encode(map, N, N), Emission = emiSum / count };
        }

        // (zs6) What the layer does to a target submesh, as a palette, no map (owner 2026-11-28: "yes, glow from our own
        // textures"): the submesh's surface is sampled (a 256 grid over its own UVs; each point's nearest point on Sword/Shield's
        // surface: the closest point on its triangles within 25 cm, a triangle facing away counted 5 cm farther, that triangle's
        // material and UVs there, its textures read bilinear), and the samples grouped by Sword/Shield's own colour there (up to
        // six groups, k-means): per group that colour, the layer's colour over it (LyCol0Tex over the colour by its alpha), its
        // emission mask and that alpha. PokeSim's overlay matches our own model's colour (its final colour after its own layer
        // mix) against the groups' colours and moves it by the layer's change, so the pattern and the detail are our texture's.
        static Layer BakePalette(Context ctx, (string Mesh, string Material) target, ISet<string> layered, Dictionary<string, SwshModelReader.Material> mats)
        {
            var mesh = ctx.Target.Meshes.FirstOrDefault(m => m.Name == target.Mesh);
            var sub = mesh?.SubMeshes.FirstOrDefault(s => s.Material == target.Material);
            var uv = mesh != null && mesh.TexCoords.Count > 0 ? mesh.TexCoords[0] : null;
            if (sub == null || uv == null || mesh.Positions == null) return null;
            var allowed = ctx.Allowed.TryGetValue(mesh.Name, out var al) && al.Count > 0 ? al : null;
            Triangles(ctx);
            var rgba = new float[4];
            const int N = 256;
            var filled = new bool[N * N];
            var samples = new List<(Vector3 Base, Vector3 Layer, float Alpha, float Emission)>();
            float brightMax = 0;
            var normals = mesh.Normals;
            for (int t = 0; t + 2 < sub.Indices.Length; t += 3)
            {
                int i0 = sub.Indices[t], i1 = sub.Indices[t + 1], i2 = sub.Indices[t + 2];
                Vector2 a = uv[i0], b = uv[i1], c = uv[i2];
                var shift = new Vector2((float)Math.Floor(Math.Min(a.X, Math.Min(b.X, c.X))), (float)Math.Floor(Math.Min(a.Y, Math.Min(b.Y, c.Y))));
                a -= shift; b -= shift; c -= shift;
                float area = (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y);
                if (Math.Abs(area) < 1e-12f) continue;
                var face = Vector3.Cross(mesh.Positions[i1] - mesh.Positions[i0], mesh.Positions[i2] - mesh.Positions[i0]);
                // (each triangle gets one sample at least: its centre, when no grid point falls inside)
                bool any = false;
                int x0 = Math.Max(0, (int)Math.Floor(Math.Min(a.X, Math.Min(b.X, c.X)) * N)), x1 = Math.Min(N - 1, (int)Math.Ceiling(Math.Max(a.X, Math.Max(b.X, c.X)) * N));
                int y0 = Math.Max(0, (int)Math.Floor(Math.Min(a.Y, Math.Min(b.Y, c.Y)) * N)), y1 = Math.Min(N - 1, (int)Math.Ceiling(Math.Max(a.Y, Math.Max(b.Y, c.Y)) * N));
                for (int y = y0; y <= y1 + 1; y++)
                    for (int x = x0; x <= x1 + 1; x++)
                    {
                        float w0, w1, w2;
                        if (y > y1 || x > x1)
                        {
                            if (any || y <= y1 || x <= x1) continue;
                            w0 = w1 = w2 = 1f / 3;
                        }
                        else
                        {
                            if (filled[y * N + x]) continue;
                            var p = new Vector2((x + 0.5f) / N, (y + 0.5f) / N);
                            w1 = ((p.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (p.Y - a.Y)) / area;
                            w2 = ((b.X - a.X) * (p.Y - a.Y) - (p.X - a.X) * (b.Y - a.Y)) / area;
                            w0 = 1 - w1 - w2;
                            if (w0 < 0 || w1 < 0 || w2 < 0) continue;
                            filled[y * N + x] = true;
                        }
                        any = true;
                        var pos = mesh.Positions[i0] * w0 + mesh.Positions[i1] * w1 + mesh.Positions[i2] * w2;
                        var nrm = normals != null ? normals[i0] * w0 + normals[i1] * w1 + normals[i2] * w2 : face;
                        nrm = nrm.LengthSquared() > 1e-12f ? Vector3.Normalize(nrm) : Vector3.Zero;
                        var (ti, bw) = SurfaceAt(ctx, pos, nrm, allowed);
                        if (ti < 0) continue;
                        var tri = ctx.Tris[ti];
                        var sm = ctx.Sw.Model.Meshes[tri.Mesh];
                        if (sm.TexCoords.Count == 0 || sm.TexCoords[0] == null) continue;
                        var t0 = sm.TexCoords[0];
                        var t1 = sm.TexCoords.Count > 1 && sm.TexCoords[1] != null ? sm.TexCoords[1] : t0;
                        var l = LayerAt(ctx, tri.Material, t0[tri.A] * bw.X + t0[tri.B] * bw.Y + t0[tri.C] * bw.Z,
                            t1[tri.A] * bw.X + t1[tri.B] * bw.Y + t1[tri.C] * bw.Z, layered, mats, rgba, true);
                        if (!l.HasValue) continue; // (a material the clip set doesn't layer: our model stays as it is there)
                        var (ly, alpha, emi, _, bas) = l.Value;
                        samples.Add((bas, Vector3.Lerp(bas, ly, alpha), alpha, emi));
                        if (alpha > 0.1f) brightMax = Math.Max(brightMax, Math.Max(ly.X, Math.Max(ly.Y, ly.Z)));
                    }
            }
            if (samples.Count == 0) { ctx.Notes.Add($"layer {target.Mesh}|{target.Material}: no layer under it, left out"); return null; }
            if (brightMax < 0.06f) { ctx.Notes.Add($"layer {target.Mesh}|{target.Material}: black (an additive effect's), left out"); return null; }
            // k-means on Sword/Shield's colour (sRGB), seeded by farthest points
            int K = Math.Min(6, samples.Count);
            var centres = new List<Vector3> { samples[0].Base };
            while (centres.Count < K)
            {
                int far = -1; float farD = 0;
                for (int i = 0; i < samples.Count; i++)
                {
                    float d = centres.Min(c => Vector3.DistanceSquared(c, samples[i].Base));
                    if (d > farD) { farD = d; far = i; }
                }
                if (far < 0 || farD < 0.03f * 0.03f) break;
                centres.Add(samples[far].Base);
            }
            var group = new int[samples.Count];
            for (int it = 0; it < 12; it++)
            {
                for (int i = 0; i < samples.Count; i++)
                {
                    int best = 0; float bd = float.MaxValue;
                    for (int k = 0; k < centres.Count; k++) { float d = Vector3.DistanceSquared(centres[k], samples[i].Base); if (d < bd) { bd = d; best = k; } }
                    group[i] = best;
                }
                for (int k = 0; k < centres.Count; k++)
                {
                    var sum = Vector3.Zero; int n = 0;
                    for (int i = 0; i < samples.Count; i++) if (group[i] == k) { sum += samples[i].Base; n++; }
                    if (n > 0) centres[k] = sum / n;
                }
            }
            var palette = new List<float>();
            float changeMax = 0, emiSum = 0, emiWeight = 0;
            for (int k = 0; k < centres.Count; k++)
            {
                Vector3 bSum = Vector3.Zero, lSum = Vector3.Zero; float aSum = 0, eSum = 0; int n = 0;
                for (int i = 0; i < samples.Count; i++)
                {
                    if (group[i] != k) continue;
                    bSum += samples[i].Base; lSum += samples[i].Layer; aSum += samples[i].Alpha; eSum += samples[i].Emission * samples[i].Alpha; n++;
                }
                if (n == 0 || n * 200 < samples.Count) continue; // (under half a percent of the surface)
                Vector3 bas = bSum / n, lay = lSum / n;
                var d = lay - bas;
                changeMax = Math.Max(changeMax, Math.Abs(d.X) + Math.Abs(d.Y) + Math.Abs(d.Z));
                float e = aSum > 0 ? eSum / aSum : 0;
                emiSum += eSum; emiWeight += aSum;
                palette.AddRange(new[] { Linear(bas.X), Linear(bas.Y), Linear(bas.Z), Linear(lay.X), Linear(lay.Y), Linear(lay.Z), e, aSum / n });
            }
            if (!ctx.Same && changeMax < 0.06f) { ctx.Notes.Add($"layer {target.Mesh}|{target.Material}: the same as the colour under it, left out"); return null; }
            ctx.Notes.Add($"layer {target.Mesh}|{target.Material}: palette of {palette.Count / 8} from {samples.Count} points");
            return new Layer { Palette = palette.ToArray(), Emission = emiWeight > 0 ? emiSum / emiWeight : 0 };
        }

        static float Linear(float c) => c <= 0.04045f ? c / 12.92f : (float)Math.Pow((c + 0.055f) / 1.055f, 2.4f);

        // Sword/Shield's triangles (with their material) on the 5 cm grid, made on first use.
        static void Triangles(Context ctx)
        {
            if (ctx.Tris != null) return;
            ctx.Tris = new List<(int, int, int, int, string)>();
            ctx.TriGrid = new Dictionary<(int, int, int), List<int>>();
            for (int mi = 0; mi < ctx.Sw.Model.Meshes.Count; mi++)
            {
                var m = ctx.Sw.Model.Meshes[mi];
                if (m.Positions == null) continue;
                foreach (var s in m.SubMeshes)
                    for (int t = 0; t + 2 < s.Indices.Length; t += 3)
                    {
                        int a = s.Indices[t], b = s.Indices[t + 1], c = s.Indices[t + 2];
                        if (a >= m.Positions.Length || b >= m.Positions.Length || c >= m.Positions.Length) continue;
                        int id = ctx.Tris.Count;
                        ctx.Tris.Add((mi, a, b, c, s.Material));
                        var lo = Vector3.Min(m.Positions[a], Vector3.Min(m.Positions[b], m.Positions[c]));
                        var hi = Vector3.Max(m.Positions[a], Vector3.Max(m.Positions[b], m.Positions[c]));
                        var (x0, y0, z0) = CellOf(lo); var (x1, y1, z1) = CellOf(hi);
                        if ((long)(x1 - x0 + 1) * (y1 - y0 + 1) * (z1 - z0 + 1) > 4096) continue; // (a huge stray triangle)
                        for (int x = x0; x <= x1; x++)
                            for (int y = y0; y <= y1; y++)
                                for (int z = z0; z <= z1; z++)
                                {
                                    if (!ctx.TriGrid.TryGetValue((x, y, z), out var list)) ctx.TriGrid[(x, y, z)] = list = new List<int>();
                                    list.Add(id);
                                }
                    }
            }
            ctx.TriSeen = new int[ctx.Tris.Count];
        }

        // The nearest point to p on Sword/Shield's surface (the allowed meshes; all when none), as (triangle, barycentric weights);
        // a triangle facing away from normal n counts 5 cm farther. (-1) past 25 cm.
        static (int Tri, Vector3 W) SurfaceAt(Context ctx, Vector3 p, Vector3 n, HashSet<int> allowed)
        {
            var (cx, cy, cz) = CellOf(p);
            int best = -1; float bestS = float.MaxValue; Vector3 bestW = default;
            var meshes = ctx.Sw.Model.Meshes;
            int stamp = ++ctx.TriStamp;
            for (int r = 0; r <= 4; r++)
            {
                for (int x = cx - r; x <= cx + r; x++)
                    for (int y = cy - r; y <= cy + r; y++)
                        for (int z = cz - r; z <= cz + r; z++)
                        {
                            if (Math.Max(Math.Abs(x - cx), Math.Max(Math.Abs(y - cy), Math.Abs(z - cz))) != r) continue;
                            if (!ctx.TriGrid.TryGetValue((x, y, z), out var list)) continue;
                            foreach (int ti in list)
                            {
                                if (ctx.TriSeen[ti] == stamp) continue;
                                ctx.TriSeen[ti] = stamp;
                                var tri = ctx.Tris[ti];
                                if (allowed != null && !allowed.Contains(tri.Mesh)) continue;
                                var m = meshes[tri.Mesh];
                                Vector3 a = m.Positions[tri.A], b = m.Positions[tri.B], c = m.Positions[tri.C];
                                var w = Closest(p, a, b, c);
                                var q = a * w.X + b * w.Y + c * w.Z;
                                float s = Vector3.Distance(p, q);
                                if (s >= bestS) continue;
                                if (n != Vector3.Zero)
                                {
                                    var ns = m.Normals != null ? m.Normals[tri.A] * w.X + m.Normals[tri.B] * w.Y + m.Normals[tri.C] * w.Z : Vector3.Cross(b - a, c - a);
                                    float len = ns.Length();
                                    float dot = len > 1e-12f ? Vector3.Dot(n, ns) / len : 1;
                                    s += dot < 0 ? 0.05f : 0.004f * (1 - dot);
                                }
                                if (s < bestS) { bestS = s; best = ti; bestW = w; }
                            }
                        }
                if (best >= 0 && bestS < r * Cell) break; // (nothing nearer can sit in a farther ring)
            }
            if (best >= 0 && bestS > 0.25f) best = -1;
            return (best, bestW);
        }

        // The barycentric weights of the point of triangle abc nearest p (Ericson, Real-Time Collision Detection 5.1.5).
        internal static Vector3 Closest(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
        {
            Vector3 ab = b - a, ac = c - a, ap = p - a;
            float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
            if (d1 <= 0 && d2 <= 0) return new Vector3(1, 0, 0);
            Vector3 bp = p - b;
            float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
            if (d3 >= 0 && d4 <= d3) return new Vector3(0, 1, 0);
            float vc = d1 * d4 - d3 * d2;
            if (vc <= 0 && d1 >= 0 && d3 <= 0) { float v = d1 / (d1 - d3); return new Vector3(1 - v, v, 0); }
            Vector3 cp = p - c;
            float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
            if (d6 >= 0 && d5 <= d6) return new Vector3(0, 0, 1);
            float vb = d5 * d2 - d1 * d6;
            if (vb <= 0 && d2 >= 0 && d6 <= 0) { float w = d2 / (d2 - d6); return new Vector3(1 - w, 0, w); }
            float va = d3 * d6 - d5 * d4;
            if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0) { float w = (d4 - d3) / (d4 - d3 + d5 - d6); return new Vector3(0, 1 - w, w); }
            float den = 1 / (va + vb + vc);
            float vv = vb * den, ww = vc * den;
            return new Vector3(1 - vv - ww, vv, ww);
        }

        // (zs6) Bilinear at (u, v) (the game's UVs, v up), wrapped per axis; the colour weighted by alpha (no dark fringe where the
        // layer fades out), alpha averaged.
        static void SampleBilinear(Bntx.Texture t, float u0, float v0, int wrapU, int wrapV, float[] dst)
        {
            float fx = u0 * t.Width - 0.5f, fy = (1 - v0) * t.Height - 0.5f;
            int x0 = (int)Math.Floor(fx), y0 = (int)Math.Floor(fy);
            float ax = fx - x0, ay = fy - y0;
            float r = 0, g = 0, b = 0, a = 0, wsum = 0;
            for (int k = 0; k < 4; k++)
            {
                int x = x0 + (k & 1), y = y0 + (k >> 1);
                float w = ((k & 1) != 0 ? ax : 1 - ax) * ((k >> 1) != 0 ? ay : 1 - ay);
                int px = Texel(x, t.Width, wrapU), py = Texel(y, t.Height, wrapV);
                int o = (py * t.Width + px) * 4;
                float ta = t.Rgba[o + 3] / 255f;
                float wa = w * Math.Max(ta, 1e-3f);
                r += t.Rgba[o] / 255f * wa; g += t.Rgba[o + 1] / 255f * wa; b += t.Rgba[o + 2] / 255f * wa; wsum += wa;
                a += ta * w;
            }
            dst[0] = r / wsum; dst[1] = g / wsum; dst[2] = b / wsum; dst[3] = a;
        }

        // A texel index wrapped (0 repeat, 1 / 3 clamp, 2 mirror) into 0..size-1.
        static int Texel(int i, int size, int mode)
        {
            switch (mode)
            {
                case 1: case 3: return Math.Max(0, Math.Min(size - 1, i));
                case 2:
                {
                    int m = ((i % (2 * size)) + 2 * size) % (2 * size);
                    return m < size ? m : 2 * size - 1 - m;
                }
                default: return ((i % size) + size) % size;
            }
        }

        static byte Byte(float v) => (byte)Math.Round(Math.Max(0, Math.Min(1, v)) * 255);

        static (int U, int V) WrapOf(SwshModelReader.Material m, string sampler) => m.Textures.TryGetValue(sampler, out var t) ? (t.WrapU, t.WrapV) : (0, 0);

        // Nearest texel at (u, v) (the game's UVs, v up: image row 1 - v), wrapped per axis (0 repeat, 1 / 3 clamp, 2 mirror); 0..1.
        static void SampleNearest(Bntx.Texture t, float u0, float v0, int wrapU, int wrapV, float[] dst)
        {
            float u = Fold(u0, wrapU), v = Fold(v0, wrapV);
            int px = Math.Min(t.Width - 1, Math.Max(0, (int)(u * t.Width))), py = Math.Min(t.Height - 1, Math.Max(0, (int)((1 - v) * t.Height)));
            int o = (py * t.Width + px) * 4;
            for (int c = 0; c < 4; c++) dst[c] = t.Rgba[o + c] / 255f;
        }

        static float Fold(float c, int mode)
        {
            switch (mode)
            {
                case 1: case 3: return Math.Max(0, Math.Min(0.99999f, c));
                case 2:
                {
                    float m = c - 2 * (float)Math.Floor(c / 2);
                    return m > 1 ? 2 - m : m;
                }
                default: return c - (float)Math.Floor(c);
            }
        }

        // actor.json "swshLayers": { "<mesh>|<material>": { "map": "<base64 PNG>", "emission": e, "add": [r, g, b] } }
        public static void WriteManifest(JsonWriter w, Context ctx)
        {
            if (ctx == null || ctx.Used.Count == 0) return;
            string F(float x) => x.ToString("0.####", CultureInfo.InvariantCulture);
            w.Name("swshLayers").BeginObject();
            foreach (var kv in ctx.Layers.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                if (kv.Value == null || !ctx.Used.Contains(kv.Key)) continue;
                w.Name(kv.Key).BeginObject();
                if (kv.Value.Png != null) w.Name("map").Value(Convert.ToBase64String(kv.Value.Png));
                if (kv.Value.Palette != null) w.Name("palette").Raw("[" + string.Join(",", kv.Value.Palette.Select(F)) + "]");
                w.Name("emission").Raw(F(kv.Value.Emission));
                if (kv.Value.HasAdd) w.Name("add").Raw($"[{F(kv.Value.Add.X)},{F(kv.Value.Add.Y)},{F(kv.Value.Add.Z)}]");
                w.EndObject();
            }
            w.EndObject();
        }
    }
}
