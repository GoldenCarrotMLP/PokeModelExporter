using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using PokeModelExporter.Export;
using PokeModelExporter.Formats;
using PokeModelExporter.Model;
using PokeModelExporter.Sword;

namespace PokeModelExporter.Masters
{
    // Pokemon Masters EX's trainers as GLB (mtr1 2026-12-13, Docs/masters-research.md phase 1): an actor's body (skeleton,
    // skin, meshes, materials with their ETC2 textures decoded to PNG) and, when asked, some of its motions as glTF
    // animations (the idle and the join for the model viewer). Our own code from our own reading of the files (Lmd,
    // MastersGame); no other tool's code.
    //   - One rig for every actor: <actor> > Origin > Hips (the pelvis: the legs and Spine0 hang on it) > Spine0 > Spine1 >
    //     Neck > Head; L/RShoulder > Arm > ForeArm > Hand > Finger A-E 0-2 (A the thumb), L/R EffBall (the ball's locator);
    //     Thigh > Leg > Foot > Toe; the mouth's, hair's and cloth's bones; the mesh nodes G_*. Resting in a T-pose, Y up,
    //     facing +Z, in metres: glTF's axes, nothing converted.
    //   - Bones carry their local bind transform; the meshes' inverse bind matrices are the inverse of the bones' world on
    //     nearly every model (within 0.003), so GlbWriter's own from the nodes' rest are the file's. Where a model was bound
    //     in another pose (Elesa's ch0106_40, ch0067_00, N's ch0089_40), the file's are kept (ModelData.BindWorld).
    //   - Every mesh entry is one (node, material) pair: one MeshData each, its joints moved from its palette to the skin's.
    //   - Materials (the plain lit look until the toon shader, phase 2): the colour texture (u_texture0) as the base colour,
    //     the light mask (u_texture1, "_ao"), the matcap (u_texture2, "_rf") and a rim mask (u_texture3) as extra maps for
    //     that shader; the program family (toon, unlit, blended) as the material's shader name; the shadow tint
    //     (u_constantColor0) and the overall tint (u_constantColor5) as colours, the outline's weight and id and the bloom as
    //     floats, read from the .material's value records; each texture unit's UV scale where one isn't 1 (UvScaleU / V:
    //     a face's light and rim masks are 4 x 4, one atlas cell; faceblink). One-sided where the game culls back faces (mtr8:
    //     every material's render state says so; a lining is its own surface facing inward, Lance's G_cloak_ura).
    //   - Motions: a clip's tracks are local scale / rotation / translation on normalised times (0 to 1 of the duration);
    //     written at the clip's frame rate (frames = time x duration x fps). The camera clips are not written.
    //   - The face (mtr3): the .figure's face material shows one cell of a 4 x 4 atlas; the mesh's UVs cover the first, the
    //     face clips (_uv.lmd, track "uv0") move it in 0.25 steps. The body carries the face material's rest _ST (1, 1, 0, 0)
    //     in its extras ("FaceSTx-w", as Sword/Shield's and Let's Go's people), and the set (ExportSet) each clip's cells as
    //     "uv:<material>@u/@v" channels: Unity's _ST offset (-u, +v) of the file's (u, v) (the game samples at uv - offset with
    //     the image's rows top-down; Unity's v runs up), held key to key: cells switch, never slide.
    public static class MastersPeople
    {
        // The output's version (PokeSim's MastersTrainerBodies / TrainerMotions stamps): bump when either export changes.
        // (faces2) The battle set's own version, apart from the body's (PokeSim's MastersSetStamp has both, the body's stamp only
        // Version): a change to ExportSet alone re-converts the sets, not every body. (1, faces2: the face slots 310_uv_02-10 / 20 as
        // faceNN_loop, the talking clips 320_NN as talkNN_loop, and every clip's "masters:faceNN" flags.)
        public const int SetVersion = 1;
        // (2026-12-24) The bodies MastersBackFaces changed stand this much above Version, and they alone (PokeSim's MastersTrainerTable.
        // Renewed names them, the CLI's masters-renewed lists them): a new Version makes every player fetch every trainer again. When
        // Version next moves, that list may go if Version moves by more than this.
        public const int BackFacesVersion = 1; // (1: no more black noses)
        public const int Version = 8; // (8, face1: the face atlas's glance cells, 310_uv_11-14, with the way each moves the pupils, in the root extras "pokesimGaze".) (7, faceblink: each texture unit's UV scale, UvScaleU / V: a face's light mask is one atlas cell. 6, toon2: the rim family's values. 5, mtr8: the materials' own back-face culling. 2, mtr3: the face material's FaceST extras; ExportSet. 3, mtr4: the springs, "mastersDynamics". 4, mtr6: PokeSim's own springs fitted to the clips, "mastersOwnSprings")

        public sealed class Body
        {
            public byte[] Glb;
            public readonly List<string> Notes = new List<string>();
        }

        // The actor's body as a GLB, with the given motions on it (clip names as MastersGame.FindAnimation takes them: "idle",
        // "join", "start_battle", or an animation id). Throws when the actor has no model.
        public static Body ExportBody(MastersGame game, string actor, IEnumerable<string> clips = null)
        {
            var body = new Body();
            var clock = Stopwatch.StartNew();
            var files = game.Model(actor);
            if (files.Lmd == null) throw new InvalidOperationException($"{actor} has no model (no .lmd, no .model naming one)");
            var lmdBytes = game.Read(files.Lmd) ?? throw new InvalidOperationException($"{actor}: {files.Lmd} is not in the files");
            var lmd = Lmd.Read(lmdBytes);
            body.Notes.AddRange(lmd.Notes);
            if (files.Lmd.IndexOf("/" + actor + "/", StringComparison.Ordinal) < 0) body.Notes.Add($"mesh from {files.Lmd} (the base outfit's)");

            var model = new ModelData { Name = "masters_" + actor };
            var nodeIndex = BuildNodes(lmd, model, body.Notes);
            var materialsUsed = BuildMeshes(lmd, model, nodeIndex, body.Notes);
            var textures = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            var mappings = new Dictionary<string, MaterialMapping>(StringComparer.Ordinal);
            var pixels = new Dictionary<string, (int w, int h, byte[] rgba)>(StringComparer.Ordinal);
            BuildMaterials(game, files, materialsUsed, model, textures, mappings, body.Notes, pixels);
            // (face1) the face atlas's glance cells, for PokeSim's gaze (painted eyes can't slide: they glance by cell)
            try
            {
                string faceMaterial = FaceMaterialOf(files, materialsUsed);
                var faceData = faceMaterial != null ? model.Materials.FirstOrDefault(m => m.Name == faceMaterial) : null;
                if (faceData != null && faceData.Textures.TryGetValue("BaseColorMap", out var faceTexture) && faceTexture != null && pixels.TryGetValue(faceTexture, out var atlas))
                {
                    string gaze = GlanceJson(game, actor, atlas, body.Notes);
                    if (gaze != null) (model.RootExtras ??= new Dictionary<string, string>())[GazeKey] = gaze;
                }
            }
            catch (Exception e) { body.Notes.Add($"glances: not read ({e.Message})"); }
            KeepOneLayersTwoSided(lmd, model, mappings, FaceMaterialOf(files, materialsUsed), body.Notes);

            // (mtr4) the outfit's hair and cloth springs and their collision shapes (.deform: MastersDynamics), for the game's
            // solver, in the root's extras "mastersDynamics" (the cooked body keeps the GLB's JSON, so clients get them too)
            MastersDynamics dynamics = null;
            try
            {
                var parents = lmd.Bones.GroupBy(b => b.Name).ToDictionary(g => g.Key, g => string.IsNullOrEmpty(g.First().Parent) ? null : g.First().Parent, StringComparer.Ordinal);
                dynamics = MastersDynamics.Read(game, actor, parents);
                if (dynamics != null)
                {
                    body.Notes.AddRange(dynamics.Notes.Select(n => "springs: " + n));
                    if (!dynamics.Empty) (model.RootExtras ??= new Dictionary<string, string>())[DynamicsKey] = dynamics.ToJson();
                    body.Notes.Add("springs: " + dynamics.Summary());
                }
            }
            catch (Exception e) { body.Notes.Add($"springs: {game.DeformOf(actor)} not read ({e.Message})"); }
            // (mtr6) PokeSim's own springs for borrowed clips: the parts no .deform chain covers, their numbers fitted to the
            // outfit's own Masters clips (MastersOwnSprings), in the root's extras "mastersOwnSprings"
            try
            {
                var fitWatch = Stopwatch.StartNew();
                var own = MastersOwnSprings.Fit(game, actor, model, dynamics?.Deformers.SelectMany(d => d.Chains).SelectMany(c => c) ?? Enumerable.Empty<string>());
                if (own.Chains.Count > 0) (model.RootExtras ??= new Dictionary<string, string>())[MastersOwnSprings.ExtrasKey] = own.ToJson();
                body.Notes.Add($"own springs: {own.Chains.Count} chains fitted in {fitWatch.ElapsedMilliseconds} ms");
            }
            catch (Exception e) { body.Notes.Add($"own springs: not fitted ({e.Message})"); }

            if (clips != null)
                foreach (var clip in clips)
                {
                    var anim = ReadMotion(game, actor, clip, nodeIndex, body.Notes);
                    if (anim != null) model.Animations.Add(anim);
                }

            body.Glb = GlbWriter.Write(model, textures, m => mappings.TryGetValue(m.Name, out var map) ? map : MaterialMapping.Default(m));
            int tris = model.Meshes.Sum(m => m.SubMeshes.Sum(s => s.Indices.Length / 3)), verts = model.Meshes.Sum(m => m.Positions.Length);
            body.Notes.Insert(0, $"{actor}: {model.Nodes.Count} nodes, {model.Meshes.Count} meshes ({verts} vertices, {tris} triangles), " +
                $"{model.Materials.Count} materials, {textures.Count} textures, {model.Animations.Count} motions; {body.Glb.Length / 1024} KB in {clock.ElapsedMilliseconds} ms");
            return body;
        }

        // The GLB root extras' member that carries the springs (MastersDynamics.ToJson; the game's MastersSprings).
        public const string DynamicsKey = "mastersDynamics";
        // (face1) ...and the face's glance cells (GlanceJson; PokeSim's HumanoidFigure gaze).
        public const string GazeKey = "pokesimGaze";

        // (face1) The face clips that hold a glance: 310_uv_11-14 put the face on the atlas's last column on every actor read
        // (Lyra, Cynthia, Kukui, Maximum: cells (3, 0) to (3, 3)); which way each looks differs per face (Lyra's 12 looks to the
        // picture's left, Cynthia's to its right), so each is measured on the face's own picture: the pupils' move against the
        // plain cell, the centre of the pixels that turned darker less the centre of those that turned lighter, in UV units
        // (du to the picture's right, dv to its top, Unity's UV directions). A cell whose eyes barely move (Lyra's 11 is
        // almost the plain face) is left out. {"glances":[{"clip","u","v","du","dv","moved"}]}: u / v the cell as the face
        // material's _ST offset (as the set's "uv:" channels: -x, +y of the clip's uv0 translation).
        static readonly int[] GlanceClips = { 11, 12, 13, 14 };

        static string GlanceJson(MastersGame game, string actor, (int w, int h, byte[] rgba) atlas, List<string> notes)
        {
            const float Cell = 0.25f;
            int w = atlas.w, h = atlas.h, cw = (int)(w * Cell), ch = (int)(h * Cell);
            if (cw < 8 || ch < 8 || atlas.rgba == null || atlas.rgba.Length < w * h * 4) return null;
            float Lum(int x, int y) { int i = (y * w + x) * 4; return (atlas.rgba[i] * 0.3f + atlas.rgba[i + 1] * 0.59f + atlas.rgba[i + 2] * 0.11f) / 255f; }
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            var found = new List<string>();
            foreach (int n in GlanceClips)
            {
                var cells = FaceCells(game, game.FindAnimation(actor, $"310_uv_{n:00}"));
                if (cells == null || cells.Values.Length == 0) continue;
                var at = cells.Values[cells.Values.Length - 1]; // (the cell it holds: the clip blinks into it)
                int col = (int)Math.Round(-at.X / Cell), row = (int)Math.Round(-at.Y / Cell);
                if (col < 0 || row < 0 || col > 3 || row > 3 || col == 0 && row == 0) continue;
                double toX = 0, toY = 0, fromX = 0, fromY = 0; int to = 0, from = 0;
                for (int y = 0; y < ch; y++)
                    for (int x = 0; x < cw; x++)
                    {
                        if (atlas.rgba[((row * ch + y) * w + col * cw + x) * 4 + 3] < 128 || atlas.rgba[(y * w + x) * 4 + 3] < 128) continue;
                        float d = Lum(col * cw + x, row * ch + y) - Lum(x, y);
                        if (d < -0.25f) { toX += x; toY += y; to++; }
                        else if (d > 0.25f) { fromX += x; fromY += y; from++; }
                    }
                if (to < 8 || from < 8) { notes.Add($"glance 310_uv_{n:00}: cell ({col}, {row}) barely differs from the plain face"); continue; }
                float du = (float)((toX / to - fromX / from) / w), dv = (float)(-(toY / to - fromY / from) / h); // (image rows run down; Unity's v up)
                float moved = (float)Math.Sqrt(du * du + dv * dv);
                if (moved < 0.004f) { notes.Add($"glance 310_uv_{n:00}: cell ({col}, {row}), the eyes barely move ({moved:0.0000})"); continue; }
                found.Add($"{{\"clip\":\"310_uv_{n:00}\",\"u\":{(-at.X).ToString("0.###", inv)},\"v\":{at.Y.ToString("0.###", inv)},\"du\":{du.ToString("0.#####", inv)},\"dv\":{dv.ToString("0.#####", inv)},\"moved\":{(to + from)}}}");
                notes.Add($"glance 310_uv_{n:00}: cell ({col}, {row}), the pupils move ({du:0.0000}, {dv:0.0000}) in UV");
            }
            return found.Count == 0 ? null : $"{{\"glances\":[{string.Join(",", found)}]}}";
        }

        // ---- skeleton ----

        static Dictionary<string, int> BuildNodes(Lmd lmd, ModelData model, List<string> notes)
        {
            var index = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (var b in lmd.Bones)
            {
                if (index.ContainsKey(b.Name)) { notes.Add($"bone {b.Name} twice: the first kept"); continue; }
                var node = new NodeData { Name = b.Name };
                if (Matrix4x4.Decompose(b.Local, out var scale, out var rotation, out var translation))
                {
                    node.Translation = translation;
                    node.Rotation = Quaternion.Normalize(rotation);
                    node.Scale = scale;
                }
                else
                {
                    node.Translation = b.Local.Translation;
                    notes.Add($"bone {b.Name}: its matrix doesn't decompose (translation kept)");
                }
                index[b.Name] = model.Nodes.Count;
                model.Nodes.Add(node);
            }
            for (int i = 0; i < lmd.Bones.Count; i++)
            {
                var b = lmd.Bones[i];
                if (!index.TryGetValue(b.Name, out int me) || me != model.Nodes.FindIndex(n => n.Name == b.Name)) continue;
                if (!string.IsNullOrEmpty(b.Parent))
                {
                    if (index.TryGetValue(b.Parent, out int parent) && parent != me) model.Nodes[me].Parent = parent;
                    else notes.Add($"bone {b.Name}: parent {b.Parent} not in the skeleton");
                }
            }
            return index;
        }

        // ---- meshes ----

        static HashSet<string> BuildMeshes(Lmd lmd, ModelData model, Dictionary<string, int> nodeIndex, List<string> notes)
        {
            var used = new HashSet<string>(StringComparer.Ordinal);
            var world = lmd.BindWorld();
            float worstBind = 0, worstMeshes = 0;
            // The file's bind (the inverse of its inverse bind matrices) per joint node: the first mesh's.
            var fileBind = new Dictionary<int, Matrix4x4>();
            foreach (var m in lmd.Meshes)
            {
                if (m.Positions == null || m.Indices == null) { notes.Add($"mesh {m.Id}: no positions or indices, left out"); continue; }
                int n = m.Positions.Length;
                var mesh = new MeshData
                {
                    Name = (m.Id ?? m.Node).Replace('`', ' '),
                    Positions = m.Positions,
                    Normals = m.Normals,
                };
                foreach (var uv in m.Uvs) mesh.TexCoords.Add(uv);
                // The palette's bones as skin joints (a joint's number is its node's).
                var paletteNode = new int[m.Palette.Length];
                for (int p = 0; p < m.Palette.Length; p++)
                {
                    if (!nodeIndex.TryGetValue(m.Palette[p], out int node)) { notes.Add($"mesh {m.Id}: joint {m.Palette[p]} not in the skeleton"); node = 0; }
                    paletteNode[p] = node;
                    model.Nodes[node].SkinIndex = node;
                    if (p < m.InverseBind.Length && Matrix4x4.Invert(m.InverseBind[p], out var bind))
                    {
                        if (fileBind.TryGetValue(node, out var had)) worstMeshes = Math.Max(worstMeshes, MaxDifference(had, bind));
                        else fileBind[node] = bind;
                        if (world.TryGetValue(m.Palette[p], out var w)) worstBind = Math.Max(worstBind, MaxDifference(m.InverseBind[p] * w, Matrix4x4.Identity));
                    }
                }
                if (m.Joints != null && m.Weights != null && paletteNode.Length > 0)
                {
                    mesh.Joints = new int[n * 4];
                    mesh.Weights = new float[n * 4];
                    for (int v = 0; v < n; v++)
                    {
                        float sum = 0;
                        for (int k = 0; k < 4; k++) sum += Math.Max(0, m.Weights[v * 4 + k]);
                        for (int k = 0; k < 4; k++)
                        {
                            int p = m.Joints[v * 4 + k];
                            float wgt = Math.Max(0, m.Weights[v * 4 + k]);
                            mesh.Joints[v * 4 + k] = paletteNode[p < paletteNode.Length ? p : 0];
                            mesh.Weights[v * 4 + k] = sum > 1e-6f ? wgt / sum : k == 0 ? 1 : 0;
                        }
                    }
                }
                mesh.SubMeshes.Add(new SubMeshData { Material = m.Material, Indices = m.Indices });
                if (m.Material != null) used.Add(m.Material);
                model.Meshes.Add(mesh);
            }
            // Where the meshes were bound in another pose than the skeleton's rest (Elesa's ch0106_40 by up to 1.6, Lear's
            // retainer ch0067_00 0.8, N's ch0089_40 0.07; the rest of the 442 models within 0.003), the GLB takes the file's
            // bind (ModelData.BindWorld: GlbWriter's inverse bind matrices from it), so the clips pose the meshes as the game
            // does; joints no mesh binds keep the skeleton's world.
            if (worstBind > 1e-3f)
            {
                var bindWorld = new Matrix4x4[model.Nodes.Count];
                for (int i = 0; i < bindWorld.Length; i++)
                    bindWorld[i] = fileBind.TryGetValue(i, out var b) ? b : world.TryGetValue(model.Nodes[i].Name, out var w) ? w : Matrix4x4.Identity;
                model.BindWorld = bindWorld;
                notes.Add($"meshes bound off the skeleton's rest by up to {worstBind:0.0000}: the file's inverse bind matrices kept");
            }
            if (worstMeshes > 1e-3f) notes.Add($"meshes disagree on a joint's bind by up to {worstMeshes:0.0000} (the first mesh's kept)");
            return used;
        }

        // (mtr8) The game culls back faces on every material; a surface it shows from both sides carries its other side as
        // geometry: a lining (Lance's G_cloak_ura under G_cloak) or both windings in one mesh. Those meshes are drawn one-sided
        // as the game draws them (double-sided, a surface and its lining fought for the same pixels). A mesh with no other
        // side at all (a one-layer skirt, scarf or jacket: 13 outfits of the owner's) keeps both sides, as before: our camera
        // goes where the game's doesn't, and one-sided it would show holes. Decided by geometry: another vertex within 1 mm
        // with an opposite normal (dot < -0.5) for at least 30 % of the mesh's vertices (and 8). Such a mesh's material, when
        // the game culls it, is given to it as a double-sided copy ("<name>_2s"); the face material is never copied (its
        // cells are found by name). Nor does a mesh keep the other side where that side would hide what the game shows there: the
        // outline shell round a nose, a coat over its lining (MastersBackFaces, found by looking at the body from all round;
        // owner 2026-12-24: "Why does N has black nose?").
        public const float LayerDistance = 0.001f, LayerShare = 0.3f;

        static void KeepOneLayersTwoSided(Lmd lmd, ModelData model, Dictionary<string, MaterialMapping> mappings, string face, List<string> notes)
        {
            var meshes = lmd.Meshes.Where(m => m.Positions != null && m.Indices != null).ToList();
            if (meshes.Count != model.Meshes.Count) return; // (BuildMeshes keeps exactly these, in order)
            var frontOnly = FrontOnly(lmd, meshes, model.Meshes.Select(x => x.SubMeshes.Count == 0 || x.SubMeshes[0].Material == null || !mappings.TryGetValue(x.SubMeshes[0].Material, out var own) || own.DoubleSided).ToList(), face, out var hiding);
            int copies = 0, oneSided = 0;
            for (int i = 0; i < model.Meshes.Count; i++)
                foreach (var sub in model.Meshes[i].SubMeshes)
                {
                    string m = sub.Material;
                    if (m == null || !mappings.TryGetValue(m, out var map) || map.DoubleSided) continue;
                    if (frontOnly[i]) { oneSided++; continue; }
                    string copy = m + "_2s";
                    if (!mappings.ContainsKey(copy))
                    {
                        var src = model.Materials.First(x => x.Name == m);
                        model.Materials.Add(new MaterialData
                        {
                            Name = copy, Shader = src.Shader, AlphaType = src.AlphaType,
                            Textures = new Dictionary<string, string>(src.Textures), Floats = new Dictionary<string, float>(src.Floats),
                            Colors = new Dictionary<string, Vector4>(src.Colors), ShaderOptions = new Dictionary<string, string>(src.ShaderOptions),
                            Wraps = new Dictionary<string, (uint U, uint V)>(src.Wraps), Ints = new Dictionary<string, int>(src.Ints),
                        });
                        var two = new MaterialMapping
                        {
                            BaseColorTexture = map.BaseColorTexture, NormalTexture = map.NormalTexture, EmissiveTexture = map.EmissiveTexture,
                            MetallicRoughnessTexture = map.MetallicRoughnessTexture, OcclusionTexture = map.OcclusionTexture,
                            Roughness = map.Roughness, Metallic = map.Metallic, BaseColorFactor = map.BaseColorFactor,
                            AlphaBlend = map.AlphaBlend, DoubleSided = true, Unlit = map.Unlit, AlphaCutoff = map.AlphaCutoff,
                        };
                        foreach (var kv in map.Maps) two.Maps[kv.Key] = kv.Value;
                        mappings[copy] = two;
                        copies++;
                    }
                    sub.Material = copy;
                }
            notes.Add($"culling: {oneSided} mesh parts one-sided as the game draws them (their other side is geometry), {model.Meshes.Count(x => x.SubMeshes.Any(s => s.Material != null && s.Material.EndsWith("_2s", StringComparison.Ordinal)))} kept double-sided ({copies} material copies)");
            if (hiding.Count > 0) notes.Add(HidingNote + string.Join(", ", hiding.Select(i => meshes[i].Id ?? meshes[i].Node)));
        }

        // (the note of a body MastersBackFaces changes: BackFacesVersion)
        public const string HidingNote = "culling: one-sided because their backs hid what the game shows there: ";

        // Per mesh: whether it is drawn from its front alone, as the game draws it: its other side is geometry (OtherSide), it is the face, or
        // its backs would hide what the game shows there (MastersBackFaces: hiding names those). bothSides: the game doesn't cull it.
        public static bool[] FrontOnly(Lmd lmd, List<Lmd.Mesh> meshes, List<bool> bothSides, string face, out List<int> hiding)
        {
            var frontOnly = OtherSide(meshes);
            for (int i = 0; i < meshes.Count; i++) frontOnly[i] |= meshes[i].Material != null && meshes[i].Material == face;
            var seen = MastersBackFaces.Look(lmd, meshes, Enumerable.Range(0, meshes.Count).Select(i =>
                bothSides[i] ? MastersBackFaces.Side.Both : frontOnly[i] ? MastersBackFaces.Side.Front : MastersBackFaces.Side.Added).ToList());
            hiding = Enumerable.Range(0, meshes.Count).Where(i => !bothSides[i] && !frontOnly[i] && seen[i].FrontOnly).ToList();
            foreach (int i in hiding) frontOnly[i] = true;
            return frontOnly;
        }

        // Per mesh: whether its other side is geometry (another vertex, in it or another mesh, within LayerDistance with an
        // opposite normal, for LayerShare of its vertices).
        public static bool[] OtherSide(List<Lmd.Mesh> meshes)
        {
            float cell = LayerDistance * 2;
            var grid = new Dictionary<(int, int, int), List<(int mesh, int vertex)>>();
            (int, int, int) Key(Vector3 p) => ((int)Math.Floor(p.X / cell), (int)Math.Floor(p.Y / cell), (int)Math.Floor(p.Z / cell));
            for (int m = 0; m < meshes.Count; m++)
                for (int v = 0; v < meshes[m].Positions.Length; v++)
                {
                    var k = Key(meshes[m].Positions[v]);
                    if (!grid.TryGetValue(k, out var l)) grid[k] = l = new List<(int, int)>();
                    l.Add((m, v));
                }
            var result = new bool[meshes.Count];
            for (int m = 0; m < meshes.Count; m++)
            {
                var me = meshes[m];
                if (me.Normals == null) continue;
                int hit = 0;
                for (int v = 0; v < me.Positions.Length; v++)
                {
                    var p = me.Positions[v];
                    var (x, y, z) = Key(p);
                    bool found = false;
                    for (int dx = -1; dx <= 1 && !found; dx++)
                        for (int dy = -1; dy <= 1 && !found; dy++)
                            for (int dz = -1; dz <= 1 && !found; dz++)
                                if (grid.TryGetValue((x + dx, y + dy, z + dz), out var l))
                                    foreach (var (om, ov) in l)
                                    {
                                        if (om == m && ov == v) continue;
                                        var other = meshes[om];
                                        if (other.Normals == null || (other.Positions[ov] - p).Length() >= LayerDistance) continue;
                                        if (Vector3.Dot(other.Normals[ov], me.Normals[v]) < -0.5f) { found = true; break; }
                                    }
                    if (found) hit++;
                }
                result[m] = hit >= 8 && hit >= LayerShare * me.Positions.Length;
            }
            return result;
        }

        static float MaxDifference(Matrix4x4 a, Matrix4x4 b)
        {
            float d = 0;
            for (int r = 0; r < 4; r++)
                for (int c = 0; c < 4; c++)
                    d = Math.Max(d, Math.Abs(Element(a, r, c) - Element(b, r, c)));
            return d;
        }

        static float Element(Matrix4x4 m, int r, int c) => r switch
        {
            0 => c == 0 ? m.M11 : c == 1 ? m.M12 : c == 2 ? m.M13 : m.M14,
            1 => c == 0 ? m.M21 : c == 1 ? m.M22 : c == 2 ? m.M23 : m.M24,
            2 => c == 0 ? m.M31 : c == 1 ? m.M32 : c == 2 ? m.M33 : m.M34,
            _ => c == 0 ? m.M41 : c == 1 ? m.M42 : c == 2 ? m.M43 : m.M44,
        };

        // ---- materials ----

        // The extra maps' names in the GLB's material extras (for the toon shader to come).
        public const string LightMaskMap = "MastersLightMask", MatcapMap = "MastersMatcap", RimMaskMap = "MastersRimMask";

        static void BuildMaterials(MastersGame game, MastersGame.ModelFiles files, HashSet<string> used, ModelData model,
            Dictionary<string, byte[]> textures, Dictionary<string, MaterialMapping> mappings, List<string> notes, Dictionary<string, (int w, int h, byte[] rgba)> pixels = null)
        {
            var decoded = new Dictionary<string, string>(StringComparer.Ordinal); // ktx path -> texture name (each decoded once)
            string Texture(string ktxPath)
            {
                if (ktxPath == null) return null;
                if (decoded.TryGetValue(ktxPath, out var known)) return known;
                string name = Path.GetFileNameWithoutExtension(ktxPath);
                var data = game.Read(ktxPath);
                if (data == null) { notes.Add($"texture {ktxPath} not in the files"); decoded[ktxPath] = null; return null; }
                try
                {
                    var ktx = Ktx.Read(data);
                    var rgba = ktx.DecodeRgba();
                    textures[name] = Png.Encode(rgba, ktx.Width, ktx.Height);
                    if (pixels != null) pixels[name] = (ktx.Width, ktx.Height, rgba);
                    notes.Add($"texture {name}: {ktx.FormatName}, {ktx.Width} x {ktx.Height}");
                }
                catch (Exception e) { notes.Add($"texture {name}: {e.Message}"); name = null; }
                decoded[ktxPath] = name;
                return name;
            }

            // (an EX folder names its own material files after itself while its mesh, the base's or a copy of it, names the
            // base's: the mesh's "M_ch0000_40_red_body" is ch0000_40_red_01's "M_ch0000_40_red_01_body", the copy in
            // ch0021_00_green_02 names "M_ch0021_00_green_body" for its "M_ch0021_00_green_02_body")
            string meshOwner = files.Lmd.Split('/').Skip(1).FirstOrDefault(), actor = files.Materials.Select(p => p.Split('/').Skip(1).FirstOrDefault()).FirstOrDefault();
            string baseId = actor != null ? System.Text.RegularExpressions.Regex.Replace(actor, "_0[0-9]$", "") : null;
            string MaterialPath(string name)
            {
                var candidates = new List<string> { name };
                if (meshOwner != null && actor != null && meshOwner != actor) candidates.Add(name.Replace(meshOwner, actor));
                if (baseId != null && baseId != actor && name.Contains(baseId) && !name.Contains(actor)) candidates.Add(name.Replace(baseId, actor));
                foreach (var c in candidates)
                {
                    string hit = files.Materials.FirstOrDefault(p => Path.GetFileNameWithoutExtension(p) == c);
                    if (hit != null) return hit;
                }
                // (last: the names without their actor ids, when only one file fits: ch0092_81_iris's copy of the _80 mesh
                // names "M_ch0092_80_iris_body" for its "M_ch0092_81_iris_body")
                string key = WithoutActor(name);
                var same = files.Materials.Where(p => WithoutActor(Path.GetFileNameWithoutExtension(p)) == key).ToList();
                return same.Count == 1 ? same[0] : null;
            }

            foreach (string name in used.OrderBy(n => n, StringComparer.Ordinal))
            {
                string path = MaterialPath(name);
                var file = path != null ? game.ReadMaterial(path) : null;
                var data = new MaterialData { Name = name };
                var map = new MaterialMapping { DoubleSided = true }; // (no .material: as before; with one, its own cull below)
                if (file == null)
                {
                    notes.Add($"material {name}: no .material file (drawn white)");
                    model.Materials.Add(data);
                    mappings[name] = map;
                    continue;
                }
                // (mtr8) the game culls back faces (the material's render state: MastersGame.MaterialFile.CullBack): one side
                // only, as the game draws it. Double-sided everywhere, Lance's cloak and its lining (G_cloak / G_cloak_ura, one
                // surface twice with opposite faces) fought for the same pixels in every render.
                map.DoubleSided = file.CullBack != true;
                                bool blends = file.Shader != null && game.ShaderBlends(file.Shader);
                bool unlit = file.Shader != null && game.ShaderUnlit(file.Shader);
                data.Shader = blends ? "MastersBlend" : unlit ? "MastersUnlit" : "MastersToon";
                data.AlphaType = blends ? "Blend" : "Opaque";
                file.Textures.TryGetValue(0, out var colour);
                file.Textures.TryGetValue(1, out var light);
                file.Textures.TryGetValue(2, out var matcap);
                file.Textures.TryGetValue(3, out var rim);
                string co = Texture(colour), ao = Texture(light), rf = Texture(matcap), rm = Texture(rim);
                if (co != null) data.Textures["BaseColorMap"] = co;
                if (ao != null) { data.Textures[LightMaskMap] = ao; map.Maps[LightMaskMap] = ao; }
                if (rf != null) { data.Textures[MatcapMap] = rf; map.Maps[MatcapMap] = rf; }
                if (rm != null) { data.Textures[RimMaskMap] = rm; map.Maps[RimMaskMap] = rm; }
                map.BaseColorTexture = co;
                map.AlphaBlend = blends;
                map.Roughness = 1;
                foreach (var kv in MaterialValues(game.Read(path), notes, name))
                {
                    if (kv.Value.Length == 4) data.Colors[kv.Key] = new Vector4(kv.Value[0], kv.Value[1], kv.Value[2], kv.Value[3]);
                    else if (kv.Value.Length == 1) data.Floats[kv.Key] = kv.Value[0];
                }
                if (FaceMaterialOf(files, new[] { name }) == name)
                {
                    // (mtr3) the face atlas's rest cell: the mesh's UVs as they are; the set's "uv:" channels move it
                    data.ShaderOptions["Face"] = "uv0";
                    data.Floats["FaceSTx"] = 1; data.Floats["FaceSTy"] = 1; data.Floats["FaceSTz"] = 0; data.Floats["FaceSTw"] = 0;
                }
                model.Materials.Add(data);
                mappings[name] = map;
            }
        }

        // A material name without its actor id: "M_ch0092_80_iris_body" -> "M_body", "M_ch0091_00_body" -> "M_body".
        static string WithoutActor(string name) =>
            System.Text.RegularExpressions.Regex.Replace(name ?? "", "ch[0-9]{4}_[0-9]{2}(_[a-z][a-z0-9]*?)?(_0[0-9])?_", "", System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromSeconds(1));

        // A .material's uniform values (DeMaterial; our reading: each value record carries the uniform's index NN into the
        // file's list of uniform names, plus 2): a vec4 "... 03 03 NN 05 08 08 28 00 00 | count 4 | 4 floats" and a float
        // "0e 03 00 NN 08 08 08 2a | count 1 | float". Kept by the names PokeSim's shader will use: ShadowTint
        // (u_constantColor0), Tint (u_constantColor5), Add (u_constantColorAdd), EdgeWeight, EdgeId, BloomIntensity.
        // (faceblink 2026-12-15) UvScaleU / UvScaleV: u_scaleU / u_scaleV, one scale per texture unit (the colour, the light mask,
        // the matcap, the rim mask), which the vertex program puts in each unit's own UV transform (u_uvTransform[2k], [2k + 1]:
        // the face program samples u_texture1 at v_uv0.zw); written only where one isn't 1. Every face's light mask is 4 x 4
        // (1,002 of the owner's 1,010 face materials; its rim mask too, 184): face_ao is one atlas cell's light, the whole face,
        // and the face clips' "uv0" track moves the colour's cell alone. u_scaleV's record is laid out "03 03 NN 07 08 08 28 | count
        // | floats" (read for these two names only).
        static Dictionary<string, float[]> MaterialValues(byte[] sff, List<string> notes, string material)
        {
            var result = new Dictionary<string, float[]>(StringComparer.Ordinal);
            if (sff == null) return result;
            var names = MastersGame.SffStrings(sff).Where(s => s.StartsWith("u_", StringComparison.Ordinal) && !s.StartsWith("u_texture", StringComparison.Ordinal)).ToList();
            if (names.Count == 0) return result;
            var keep = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["u_constantColor0"] = "ShadowTint", ["u_constantColor5"] = "Tint", ["u_constantColorAdd"] = "Add",
                ["u_edgeWeight"] = "EdgeWeight", ["u_edgeID"] = "EdgeId", ["u_bloomIntensity"] = "BloomIntensity",
                // (toon2) the rim family's (its vertex program: pow(1 - N_view.z, RimParam.x + RimPowerAdd) x (RimParam.y + RimScaleAdd);
                // its fragment program: x mix(RimShadowColor, RimColor, N.L)^2 x 32 x RimColor.w x the rim mask)
                ["u_vsRimParam"] = "RimParam", ["u_rimPowerAddVal"] = "RimPowerAdd", ["u_rimScaleAddVal"] = "RimScaleAdd",
                ["u_rimColorAddVal"] = "RimColor", ["u_rimShadowColorAddVal"] = "RimShadowColor",
                ["u_scaleU"] = "UvScaleU", ["u_scaleV"] = "UvScaleV", // (faceblink) per texture unit
            };
            string Name(int nn) => nn - 2 >= 0 && nn - 2 < names.Count && keep.TryGetValue(names[nn - 2], out var k) ? k : null;
            for (int i = 0; i + 12 + 16 <= sff.Length; i++)
            {
                // vec4: 01 15 2a 03 03 NN 05 08 08 28 00 00 | 04 00 00 00 | floats
                if (sff[i] == 0x01 && sff[i + 1] == 0x15 && sff[i + 2] == 0x2a && sff[i + 3] == 0x03 && sff[i + 4] == 0x03
                    && sff[i + 6] == 0x05 && sff[i + 7] == 0x08 && sff[i + 8] == 0x08 && sff[i + 9] == 0x28 && sff[i + 10] == 0 && sff[i + 11] == 0
                    && BitConverter.ToInt32(sff, i + 12) == 4 && Name(sff[i + 5]) is string vec)
                {
                    if (i + 16 + 16 <= sff.Length)
                        result[vec] = new[] { BitConverter.ToSingle(sff, i + 16), BitConverter.ToSingle(sff, i + 20), BitConverter.ToSingle(sff, i + 24), BitConverter.ToSingle(sff, i + 28) };
                    continue;
                }
                // (toon2) the same record with one float (u_rimPowerAddVal: count 1) or with 03 04 before NN (u_vsRimParam): read only
                // where the strict patterns found nothing for that name, so every value read before stays as it was
                if (sff[i + 3] == 0x03 && (sff[i + 4] == 0x03 || sff[i + 4] == 0x04) && sff[i + 6] == 0x05 && sff[i + 7] == 0x08 && sff[i + 8] == 0x08
                    && sff[i + 9] == 0x28 && sff[i + 10] == 0 && sff[i + 11] == 0 && BitConverter.ToInt32(sff, i + 12) is int count && count >= 1 && count <= 4
                    && Name(sff[i + 5]) is string loose && !result.ContainsKey(loose) && i + 16 + 4 * count <= sff.Length)
                {
                    var v = new float[count];
                    for (int k = 0; k < count; k++) v[k] = BitConverter.ToSingle(sff, i + 16 + 4 * k);
                    result[loose] = v;
                    continue;
                }
                // (faceblink) the UV scales' other layout: 03 03 NN 07 08 08 28 | count | floats (u_scaleV)
                if (sff[i + 3] == 0x03 && sff[i + 4] == 0x03 && sff[i + 6] == 0x07 && sff[i + 7] == 0x08 && sff[i + 8] == 0x08 && sff[i + 9] == 0x28
                    && Name(sff[i + 5]) is string scale && scale.StartsWith("UvScale", StringComparison.Ordinal) && !result.ContainsKey(scale)
                    && BitConverter.ToInt32(sff, i + 10) is int units && units >= 1 && units <= 4 && i + 14 + 4 * units <= sff.Length)
                {
                    var v = new float[units];
                    for (int k = 0; k < units; k++) v[k] = BitConverter.ToSingle(sff, i + 14 + 4 * k);
                    result[scale] = v;
                    continue;
                }
                // float: 0e 03 00 NN 08 08 08 2a | 01 00 00 00 | float
                if (sff[i] == 0x0e && sff[i + 1] == 0x03 && sff[i + 2] == 0x00 && sff[i + 4] == 0x08 && sff[i + 5] == 0x08 && sff[i + 6] == 0x08
                    && sff[i + 7] == 0x2a && BitConverter.ToInt32(sff, i + 8) == 1 && Name(sff[i + 3]) is string one)
                    result[one] = new[] { BitConverter.ToSingle(sff, i + 12) };
            }
            if (!result.ContainsKey("ShadowTint")) notes.Add($"material {material}: no shadow tint read");
            // (faceblink) the UV scales only where one isn't 1 (the shader's default)
            foreach (var key in new[] { "UvScaleU", "UvScaleV" })
                if (result.TryGetValue(key, out var scales) && scales.All(s => Math.Abs(s - 1) < 1e-6f)) result.Remove(key);
            return result;
        }

        // ---- motions ----

        static AnimationData ReadMotion(MastersGame game, string actor, string clip, Dictionary<string, int> nodeIndex, List<string> notes)
        {
            string seqPath = game.FindAnimation(actor, clip);
            if (seqPath == null) { notes.Add($"motion {clip}: not in {actor}'s ActorConfig"); return null; }
            var seq = game.ReadSequence(seqPath);
            var data = seq.Body != null ? game.Read(seq.Body) : null;
            if (data == null) { notes.Add($"motion {clip}: {seqPath} names no clip in the files ({seq.Body ?? "none"})"); return null; }
            if (!Lmd.IsLmd(data)) { notes.Add($"motion {clip}: {seq.Body} is damaged"); return null; }
            var lmd = Lmd.Read(data);
            var source = lmd.Clips.FirstOrDefault();
            if (source == null || source.Duration <= 0) { notes.Add($"motion {clip}: {seq.Body} holds no clip"); return null; }
            float fps = source.Fps > 0 ? source.Fps : 30;
            var anim = new AnimationData
            {
                Name = clip,
                FramesPerSecond = fps,
                FrameCount = (int)Math.Round(source.Duration * fps) + 1,
                Loop = clip == "idle" || clip.EndsWith("_idle", StringComparison.Ordinal) || clip.StartsWith("land", StringComparison.Ordinal) || clip.StartsWith("walk", StringComparison.Ordinal) || clip.StartsWith("run", StringComparison.Ordinal),
            };
            float toFrames = source.Duration * fps;
            int kept = 0, skipped = 0;
            foreach (var t in source.Tracks)
            {
                if (t.TargetKind != 1 || t.Target == null || !nodeIndex.ContainsKey(t.Target)) { skipped++; continue; }
                var track = new BoneTrackData { Bone = t.Target };
                if (t.Translation != null) track.Translation = new Keys<Vector3> { Times = Frames(t.Translation, toFrames), Values = Vec3s(t.Translation) };
                if (t.Scale != null) track.Scale = new Keys<Vector3> { Times = Frames(t.Scale, toFrames), Values = Vec3s(t.Scale) };
                if (t.Rotation != null) track.Rotation = new Keys<Quaternion> { Times = Frames(t.Rotation, toFrames), Values = Quats(t.Rotation) };
                anim.Tracks.Add(track);
                kept++;
            }
            string attached = seq.Attached.Count > 0 ? "; attaches " + string.Join(", ", seq.Attached) : "";
            notes.Add($"motion {clip}: {Path.GetFileName(seq.Body)} {source.Duration:0.###} s at {fps:0} fps, {kept} tracks ({skipped} not on this skeleton){attached}");
            return anim;
        }

        static float[] Frames(Lmd.Channel c, float toFrames)
        {
            var f = new float[c.Count];
            for (int i = 0; i < f.Length; i++) f[i] = c.Times[i] * toFrames;
            return f;
        }

        static Vector3[] Vec3s(Lmd.Channel c)
        {
            var v = new Vector3[c.Count];
            for (int i = 0; i < v.Length; i++) v[i] = new Vector3(c.Values[i * 3], c.Values[i * 3 + 1], c.Values[i * 3 + 2]);
            return v;
        }

        static Quaternion[] Quats(Lmd.Channel c)
        {
            var q = new Quaternion[c.Count];
            for (int i = 0; i < q.Length; i++) q[i] = Quaternion.Normalize(new Quaternion(c.Values[i * 4], c.Values[i * 4 + 1], c.Values[i * 4 + 2], c.Values[i * 4 + 3]));
            return q;
        }

        // ---- the face material ----

        // Which of the mesh's material names is the .figure's face (the one its "uv0" clips move): by name, else by the name
        // without its actor id (an EX folder's figure names its own "M_ch0000_40_red_01_face" for the mesh's
        // "M_ch0000_40_red_face"). Null: none.
        static string FaceMaterialOf(MastersGame.ModelFiles files, IEnumerable<string> meshMaterials)
        {
            if (files.FaceMaterial == null) return null;
            var names = meshMaterials.ToList();
            if (names.Contains(files.FaceMaterial)) return files.FaceMaterial;
            string key = WithoutActor(files.FaceMaterial);
            var same = names.Where(n => WithoutActor(n) == key).ToList();
            return same.Count == 1 ? same[0] : null;
        }

        // ---- the battle set (mtr3) ----

        // The actor's motion -> PokeSim's battle part (TrainerMotions.Part; read from each clip on Cynthia, Grimsley, Steven:
        // Docs/masters-research.md "How our pipeline would take it"):
        //   110_idle (2 s loop) the stance; 110_start_battle (3.3 s, no ball) the entrance's pose; 110_join (1.1 s: the ball rides
        //   REffBall out of the hand at ~0.7 s, 2.5 m away by the end) the throw, also the entrance's end (the send-out);
        //   110_direct the order; 110_switch_out (the ball raised, kept in the hand) the recall; 222_pose_03_battlefin the win.
        //   110_shot_battle is a one-frame still (0.02-0.04 s), not a throw: left out. No actor has a loss: PokeSim borrows
        //   Scarlet/Violet's (TrainerMotions.Masters). The quick blink is the face clip 310_uv_01 (0.2 s: half, shut, open).
        //   (trainerpose round 3, PokeSim owner 2026-12-16: "If they walk in place then we move them ourselves") The lobby's
        //   stand 220_land_1, walk 220_walk_1 and run 221_run_1 as Scarlet/Violet's field parts, for a player who chose the set:
        //   like every Masters clip they play in place, so PokeSim reads their pace off the feet (TrainerMotions.FeetPace). Of the
        //   1042 actors with a battle idle all have the stand and the walk, 617 the run.
        static readonly (string clip, string part, int number)[] Parts =
        {
            ("idle", "battlewait01_loop", 10010),
            ("start_battle", "advent01_start", 11001),
            ("join", "advent01_end", 10031),
            ("join", "ballthrow01", 10030),
            ("direct", "order01", 11000),
            ("switch_out", "ballreturn01_start", 11002),
            ("222_pose_03_battlefin", "win01_start", 11022),
            ("220_land_1", "defaultwait01_loop", 0),
            ("220_walk_1", "walk01_loop", 30),
            ("221_run_1", "run01_loop", 70),
        };

        // The parts held after a one-shot clip (its last frame, two frames long): the entrance's pose (its loop), the recall's
        // (one clip in the game: its loop and its end, so none of another set's recall is worn after it), the win's pose.
        static readonly (string from, string held, int number)[] HeldParts =
        {
            ("advent01_start", "advent01_loop", 11101),
            ("ballreturn01_start", "ballreturn01_loop", 11102),
            ("ballreturn01_start", "ballreturn01_end", 11103),
            ("win01_start", "win01_loop", 11122),
        };

        // The clip name PokeSim keys a part by: "<actor>_<5 digits>_<part>".
        public static string ClipName(string actor, int number, string part) => $"{actor}_{number:D5}_{part}";

        // The person's battle set: the skeleton with the clips above renamed to Scarlet/Violet's parts, the held parts
        // (HeldParts), the quick blink (eye_blink01: a still body, the face's cells), and per clip the bones it moves and its
        // non-bone channels at 30 fps (the face's cells "uv:", the plain face's eye_close when the face shows the blink's
        // shut cell, the mouth's vowels from the lips; faces2: the face slots' "masters:faceNN"), and (faces2) the face slots and the
        // talking clips as face-only loops. No loss: PokeSim adds Scarlet/Violet's (TrainerMotions.Masters). Null: no model, or no
        // battle clip.
        public static SwshPeople.Set ExportSet(MastersGame game, string actor)
        {
            var files = game.Model(actor);
            if (files.Lmd == null) return null;
            var data = game.Read(files.Lmd);
            if (data == null) return null;
            var lmd = Lmd.Read(data);
            var result = new SwshPeople.Set();
            var model = new ModelData { Name = "masters_" + actor };
            var nodeIndex = BuildNodes(lmd, model, result.Notes);
            string face = FaceMaterialOf(files, lmd.Meshes.Select(m => m.Material).Where(m => m != null).Distinct());
            var blink = FaceCells(game, game.FindAnimation(actor, "310_uv_01"));
            Vector2? shut = blink != null && blink.Values.Length > 0 ? ShutCell(blink) : (Vector2?)null;
            // (faces2) a blink that never leaves the open face's cell (27 of the 1,006 battle sets' 310_uv_01: Iono's) shuts nothing:
            // until faces2 every frame on the open face counted as eyes shut
            if (shut is Vector2 none && none.LengthSquared() < 1e-4f) { shut = null; result.Notes.Add("the blink stays on the open face's cell: no shut eyes"); }
            var slots = face != null ? FaceSlotCells(game, actor, result.Notes) : new List<(string, Vector2)>();
            var clips = new List<AnimationData>();
            foreach (var (clip, part, number) in Parts)
            {
                string seqPath = game.FindAnimation(actor, clip);
                if (seqPath == null) { result.Notes.Add($"no {clip} ({part})"); continue; }
                var seq = game.ReadSequence(seqPath);
                var anim = ReadClip(game, seq.Body, ClipName(actor, number, part), nodeIndex, result.Notes);
                if (anim == null) continue;
                anim.Loop = part.EndsWith("_loop", StringComparison.Ordinal);
                clips.Add(anim);
                result.Channels[anim.Name] = Channels(anim, face, FaceCells(game, seqPath, seq), shut, model, result.Notes, slots);
                foreach (var (from, heldPart, heldNumber) in HeldParts)
                {
                    if (from != part) continue;
                    var held = Held(anim, ClipName(actor, heldNumber, heldPart));
                    clips.Add(held);
                    result.Channels[held.Name] = LastFrame(result.Channels[anim.Name], held);
                }
            }
            if (clips.Count == 0) return null;
            if (blink != null && face != null)
            {
                var quick = Held(null, ClipName(actor, 82001, "eye_blink01"), model, blink.Duration);
                clips.Add(quick);
                result.Channels[quick.Name] = Channels(quick, face, blink, shut, model, result.Notes);
            }
            else result.Notes.Add("no face blink (no 310_uv_01 or no face material)");
            // (faces2) The face slots, each its cell held on a still body (faceNN_loop: the slot's flag on), and the talking clips
            // 320_NN (talkNN_loop: the mouth's twelve bones, the face at rest). Face-only clips: no body pose of their own.
            foreach (var (id, cell) in slots)
            {
                var still = Held(null, ClipName(actor, 81000 + int.Parse(id), $"face{id}_loop"), model, 0.2f);
                still.Loop = true;
                clips.Add(still);
                var held = new Cells { Duration = 0.2f, Times = new[] { 0f }, Values = new[] { cell } };
                result.Channels[still.Name] = Channels(still, face, held, shut, model, result.Notes, slots, heldFace: true);
            }
            var talking = new List<string>();
            foreach (var (number, mouthPath) in game.Animations(actor).Select(a => (a.Id, a.Path)).Where(a => MouthClip.IsMatch(a.Path)).OrderBy(a => a.Path, StringComparer.Ordinal))
            {
                string id = MouthClip.Match(mouthPath).Groups[1].Value;
                if (talking.Contains(id)) continue;
                var mouthSeq = game.ReadSequence(mouthPath);
                var talk = ReadClip(game, mouthSeq.Body, ClipName(actor, 83000 + int.Parse(id), $"talk{id}_loop"), nodeIndex, result.Notes);
                if (talk == null) continue;
                talk.Loop = true;
                clips.Add(talk);
                result.Channels[talk.Name] = Channels(talk, face, null, shut, model, result.Notes);
                talking.Add(id);
            }
            if (slots.Count > 0 || talking.Count > 0)
                result.Notes.Add($"face slots {string.Join(" ", slots.Select(s => $"{s.Item1}@{(int)Math.Round(Math.Abs(s.Item2.X) / 0.25f)},{(int)Math.Round(Math.Abs(s.Item2.Y) / 0.25f)}"))}; talking {string.Join(" ", talking)}");
            foreach (var clip in clips)
            {
                model.Animations.Add(clip);
                result.Moving[clip.Name] = SwshPeople.Moving(model, clip);
            }
            result.Notes.Add($"{clips.Count} clips: {string.Join(", ", clips.Select(c => c.Name.Substring(actor.Length + 7)))}; face {face ?? "none"}{(shut is Vector2 s ? $", shut cell ({s.X:0.##}, {s.Y:0.##})" : "")}");
            result.Glb = GlbWriter.Write(model, new Dictionary<string, byte[]>(), null, null);
            return result;
        }

        // A body clip (an .lmd path as the files write it) as PokeSim's AnimationData, only this skeleton's bones; null: none.
        internal static AnimationData ReadClip(MastersGame game, string lmdPath, string name, Dictionary<string, int> nodeIndex, List<string> notes)
        {
            var bytes = lmdPath != null ? game.Read(lmdPath) : null;
            if (bytes == null) { notes.Add($"{name}: {lmdPath ?? "no clip"} not in the files"); return null; }
            if (!Lmd.IsLmd(bytes)) { notes.Add($"{name}: {lmdPath} is damaged"); return null; } // (one of 33,091 in the owner's dump: it cost the whole set)
            var source = Lmd.Read(bytes).Clips.FirstOrDefault();
            if (source == null || source.Duration <= 0) { notes.Add($"{name}: {lmdPath} holds no clip"); return null; }
            float fps = source.Fps > 0 ? source.Fps : 30, toFrames = source.Duration * fps;
            var anim = new AnimationData { Name = name, FramesPerSecond = fps, FrameCount = Math.Max(2, (int)Math.Round(toFrames) + 1) };
            foreach (var t in source.Tracks)
            {
                if (t.TargetKind != 1 || t.Target == null || !nodeIndex.ContainsKey(t.Target)) continue;
                var track = new BoneTrackData { Bone = t.Target };
                if (t.Translation != null) track.Translation = new Keys<Vector3> { Times = Frames(t.Translation, toFrames), Values = Vec3s(t.Translation) };
                if (t.Scale != null) track.Scale = new Keys<Vector3> { Times = Frames(t.Scale, toFrames), Values = Vec3s(t.Scale) };
                if (t.Rotation != null) track.Rotation = new Keys<Quaternion> { Times = Frames(t.Rotation, toFrames), Values = Quats(t.Rotation) };
                anim.Tracks.Add(track);
            }
            return anim;
        }

        // A clip's last frame held (two frames, 1/fps apart), or with no clip the skeleton's rest held for a while (the blink's
        // still body).
        static AnimationData Held(AnimationData from, string name, ModelData rest = null, float seconds = 0)
        {
            float fps = from?.FramesPerSecond > 0 ? from.FramesPerSecond : 30;
            int frames = from != null ? 2 : Math.Max(2, (int)Math.Round(seconds * fps) + 1);
            var times = Enumerable.Range(0, frames).Select(f => (float)f).ToArray();
            var held = new AnimationData { Name = name, FramesPerSecond = fps, FrameCount = frames, Loop = from != null };
            if (from != null)
            {
                float end = Math.Max(0, from.FrameCount - 1);
                foreach (var t in from.Tracks)
                    held.Tracks.Add(new BoneTrackData
                    {
                        Bone = t.Bone,
                        Translation = t.Translation != null ? new Keys<Vector3> { Times = (float[])times.Clone(), Values = times.Select(_ => SampleV(t.Translation, end)).ToArray() } : null,
                        Scale = t.Scale != null ? new Keys<Vector3> { Times = (float[])times.Clone(), Values = times.Select(_ => SampleV(t.Scale, end)).ToArray() } : null,
                        Rotation = t.Rotation != null ? new Keys<Quaternion> { Times = (float[])times.Clone(), Values = times.Select(_ => SampleQ(t.Rotation, end)).ToArray() } : null,
                    });
            }
            else if (rest != null)
            {
                var hips = rest.Nodes.FirstOrDefault(n => n.Name == "Hips") ?? rest.Nodes[0];
                held.Tracks.Add(new BoneTrackData
                {
                    Bone = hips.Name,
                    Translation = new Keys<Vector3> { Times = (float[])times.Clone(), Values = times.Select(_ => hips.Translation).ToArray() },
                    Rotation = new Keys<Quaternion> { Times = (float[])times.Clone(), Values = times.Select(_ => hips.Rotation).ToArray() },
                    Scale = new Keys<Vector3> { Times = (float[])times.Clone(), Values = times.Select(_ => hips.Scale).ToArray() },
                });
            }
            return held;
        }

        internal static Vector3 SampleV(Keys<Vector3> k, float frame)
        {
            if (k.Values.Length == 0) return Vector3.Zero;
            if (frame <= k.Times[0]) return k.Values[0];
            for (int i = 1; i < k.Times.Length; i++)
                if (frame <= k.Times[i])
                {
                    float span = k.Times[i] - k.Times[i - 1];
                    return span <= 1e-6f ? k.Values[i] : Vector3.Lerp(k.Values[i - 1], k.Values[i], (frame - k.Times[i - 1]) / span);
                }
            return k.Values[k.Values.Length - 1];
        }

        internal static Quaternion SampleQ(Keys<Quaternion> k, float frame)
        {
            if (k.Values.Length == 0) return Quaternion.Identity;
            if (frame <= k.Times[0]) return k.Values[0];
            for (int i = 1; i < k.Times.Length; i++)
                if (frame <= k.Times[i])
                {
                    float span = k.Times[i] - k.Times[i - 1];
                    return span <= 1e-6f ? k.Values[i] : Quaternion.Slerp(k.Values[i - 1], k.Values[i], (frame - k.Times[i - 1]) / span);
                }
            return k.Values[k.Values.Length - 1];
        }

        // A face clip's cells: normalised key times and the file's (u, v) per key, and the clip's length in seconds.
        sealed class Cells
        {
            public float Duration;
            public float[] Times = Array.Empty<float>();
            public Vector2[] Values = Array.Empty<Vector2>();
        }

        // The face clip an .animseq plays beside its body clip (or the face-only clip's own .lmd: 310_uv_NN), or null.
        static Cells FaceCells(MastersGame game, string animseqPath, MastersGame.Sequence seq = null)
        {
            if (animseqPath == null) return null;
            seq ??= game.ReadSequence(animseqPath);
            string path = seq.Face ?? (seq.Body != null && seq.Body.Contains("_310_uv_") ? seq.Body : null);
            var bytes = path != null ? game.Read(path) : null;
            if (bytes == null || !Lmd.IsLmd(bytes)) return null;
            var clip = Lmd.Read(bytes).Clips.FirstOrDefault();
            var track = clip?.Tracks.FirstOrDefault(t => t.Target == "uv0");
            if (track?.Translation == null || clip.Duration <= 0) return null;
            var c = track.Translation;
            var cells = new Cells { Duration = clip.Duration, Times = (float[])c.Times.Clone(), Values = new Vector2[c.Count] };
            for (int i = 0; i < c.Count; i++) cells.Values[i] = new Vector2(c.Values[i * 3], c.Values[i * 3 + 1]);
            return cells;
        }

        // (faces2, PokeSim owner 2026-12-17: one named slot -> expression table for every body) The face slots PokeSim names
        // (TrainerFace.MastersFaces): 02-10 and 20, each the cell its 310_uv_NN clip ends on (the clip is a 0.2 s blink into it);
        // 01 is the blink, 11-14 the glances (the gaze's). A slot on the open face's cell (0, 0) is a spare: left out (no face).
        // The person's own cells, so a body whose slots sit elsewhere (Hala's 07 / 08) still names them right.
        static readonly string[] FaceSlots = { "02", "03", "04", "05", "06", "07", "08", "09", "10", "20" };
        static readonly System.Text.RegularExpressions.Regex MouthClip = new System.Text.RegularExpressions.Regex(@"_320_(\d+)\.animseq$");

        static List<(string, Vector2)> FaceSlotCells(MastersGame game, string actor, List<string> notes)
        {
            var slots = new List<(string, Vector2)>();
            foreach (var id in FaceSlots)
            {
                var c = FaceCells(game, game.FindAnimation(actor, "310_uv_" + id));
                if (c == null || c.Values.Length == 0) continue;
                var cell = c.Values[c.Values.Length - 1];
                if (cell.LengthSquared() < 1e-4f) { notes.Add($"face slot {id}: the open face's cell, left out"); continue; }
                slots.Add((id, cell));
            }
            return slots;
        }

        // The blink's shut cell: the one farthest from the open (first) cell.
        static Vector2 ShutCell(Cells blink)
        {
            var open = blink.Values[0];
            return blink.Values.OrderByDescending(v => (v - open).LengthSquared()).First();
        }

        // The cell held at a time (seconds; key to key, never between).
        static Vector2 CellAt(Cells cells, float seconds)
        {
            if (cells.Values.Length == 0) return Vector2.Zero;
            float u = cells.Duration > 0 ? seconds / cells.Duration : 0;
            int i = 0;
            while (i + 1 < cells.Times.Length && cells.Times[i + 1] <= u + 1e-4f) i++;
            return cells.Values[i];
        }

        // A clip's channels at 30 fps (SwshPeople.Channels.Fps): the face's cells as Unity's _ST offset (-u, +v), the plain face's
        // eyes shut on the blink's shut cell, the mouth's "aa" / "ih" / "oh" from the lips (MouthShape; faces2) or, on a body without
        // them, "aa" from the lower jaw's turn (over 2 degrees, full at 17). slots (faces2): "masters:faceNN" 1 while the face shows that slot's cell (only the slots it shows); a slot on the blink's
        // shut cell (20, eyes shut) only once the eyes have stayed shut HeldShut frames (a blink is no face), or on a held face
        // (heldFace: a faceNN_loop).
        const int HeldShut = 12; // (0.4 s at 30 fps; a blink shuts for ~0.1 s)

        static SwshPeople.Channels Channels(AnimationData clip, string face, Cells cells, Vector2? shut, ModelData model, List<string> notes,
            List<(string, Vector2)> slots = null, bool heldFace = false)
        {
            var result = PlainChannels(clip, face, cells, shut, model);
            if (slots == null || slots.Count == 0 || face == null || cells == null) return result;
            float fps = clip.FramesPerSecond > 0 ? clip.FramesPerSecond : 30, seconds = clip.FrameCount > 1 ? (clip.FrameCount - 1) / fps : 0;
            int frames = result.Frames;
            var at = new Vector2[frames];
            for (int f = 0; f < frames; f++) at[f] = CellAt(cells, Math.Min(f / SwshPeople.Channels.Fps, seconds));
            // (each frame inside a run of the shut cell at least HeldShut long)
            var keptShut = new bool[frames];
            if (shut is Vector2 s)
                for (int f = 0; f < frames;)
                {
                    if ((at[f] - s).LengthSquared() >= 1e-4f) { f++; continue; }
                    int end = f;
                    while (end < frames && (at[end] - s).LengthSquared() < 1e-4f) end++;
                    for (int k = f; k < end; k++) keptShut[k] = heldFace || end - f >= HeldShut;
                    f = end;
                }
            var added = new List<(string, float[])>();
            foreach (var (id, cell) in slots)
            {
                bool onShut = shut is Vector2 sh && (cell - sh).LengthSquared() < 1e-4f;
                var column = new float[frames];
                bool any = false;
                for (int f = 0; f < frames; f++)
                    if ((at[f] - cell).LengthSquared() < 1e-4f && (!onShut || keptShut[f])) { column[f] = 1; any = true; }
                if (any) added.Add(($"masters:face{id}", column));
            }
            if (added.Count == 0) return result;
            int n = result.Names.Length, m = n + added.Count;
            var values = new float[frames * m];
            for (int f = 0; f < frames; f++)
            {
                Array.Copy(result.Values, f * n, values, f * m, n);
                for (int c = 0; c < added.Count; c++) values[f * m + n + c] = added[c].Item2[f];
            }
            result.Names = result.Names.Concat(added.Select(a => a.Item1)).ToArray();
            result.Values = values;
            return result;
        }

        static SwshPeople.Channels PlainChannels(AnimationData clip, string face, Cells cells, Vector2? shut, ModelData model)
        {
            float fps = clip.FramesPerSecond > 0 ? clip.FramesPerSecond : 30, seconds = clip.FrameCount > 1 ? (clip.FrameCount - 1) / fps : 0;
            int frames = Math.Max(2, (int)Math.Ceiling(seconds * SwshPeople.Channels.Fps) + 1);
            var names = new List<string>();
            var columns = new List<Func<float, float>>(); // seconds -> value
            if (face != null && cells != null)
            {
                names.Add($"uv:{face}@u"); columns.Add(t => -CellAt(cells, t).X);
                names.Add($"uv:{face}@v"); columns.Add(t => CellAt(cells, t).Y);
                if (shut is Vector2 s)
                {
                    Func<float, float> closed = t => (CellAt(cells, t) - s).LengthSquared() < 1e-4f ? 1 : 0;
                    names.Add("eye_l:eye_close"); columns.Add(closed);
                    names.Add("eye_r:eye_close"); columns.Add(closed);
                }
            }
            var jaw = model.Nodes.FirstOrDefault(n => n.Name == "LowerJaw");
            var jawTrack = clip.Tracks.FirstOrDefault(t => t.Bone == "LowerJaw")?.Rotation;
            var mouth = MouthShape.Of(model);
            if (mouth != null && mouth.Moves(clip))
            {
                // (faces2) the lips' opening and the corners' gap, as Sword/Shield's (MouthShape)
                var shapes = new Dictionary<float, (float a, float i, float o)>();
                (float a, float i, float o) At(float t) => shapes.TryGetValue(t, out var s) ? s : shapes[t] = mouth.At(clip, t * fps);
                names.Add("mouth:mouth_a"); columns.Add(t => At(t).a);
                names.Add("mouth:mouth_i"); columns.Add(t => At(t).i);
                names.Add("mouth:mouth_o"); columns.Add(t => At(t).o);
            }
            else if (jaw != null && jawTrack != null)
            {
                names.Add("mouth:mouth_a");
                columns.Add(t =>
                {
                    var q = Quaternion.Normalize(SampleQ(jawTrack, t * fps));
                    float angle = 2 * (float)Math.Acos(Math.Min(1, Math.Abs(Quaternion.Dot(q, jaw.Rotation)))) * 180 / (float)Math.PI;
                    return Math.Max(0, Math.Min(1, (angle - 2) / 15));
                });
            }
            var result = new SwshPeople.Channels { Frames = frames, Names = names.ToArray(), Values = new float[frames * names.Count] };
            for (int f = 0; f < frames; f++)
            {
                float t = Math.Min(f / SwshPeople.Channels.Fps, seconds);
                for (int c = 0; c < names.Count; c++) result.Values[f * names.Count + c] = columns[c](t);
            }
            return result;
        }

        // (faces2, PokeSim owner 2026-12-17: "320_NN talking -> aa, plus ih / oh where the lips allow, as Sword/Shield") The mouth
        // measured as PokeSim's TrainerMotions.SwshFaceMap measures Sword/Shield's (the same lip bones: Upper / Lower Lip, L/R
        // Upper / LowerLipA, L/R SideLip): each lip bone's point a centimetre off it, turned with it, in the head's space (a lip
        // that only turns moves it); "aa" the upper and lower lips' points' gap over the rest's (the bind pose: the mouth shut)
        // against the face's size, full at MouthFull of it; "ih" / "oh" that opening spread / narrowed by the corners' gap
        // (WidthFull of the size: all spread; Sword/Shield's 2 : 1). Masters EX's eyes are painted, so no eye gap sizes the face: the
        // corners' rest gap does (Sword/Shield's eye gap is 1.0-2.8 of it, median 1.67 over 64 bodies: too loose to convert by).
        // An opening as wide as the mouth is a full "aa": the talking clips' widest is 0.41 / 0.60 / 0.86 of it (10% / median / 90%
        // over 7,438 clips of 1,006 sets; Sword/Shield's talking loops' widest "aa" has a median of 0.45). Null: no head or lips,
        // or the corners on one spot.
        internal sealed class MouthShape
        {
            public const float MouthFull = 1f, WidthFull = 0.5f;
            static readonly Vector3 Tip = new Vector3(0.01f, 0.01f, 0.01f);
            static readonly string[] UpperLips = { "UpperLip", "LUpperLipA", "RUpperLipA" }, LowerLips = { "LowerLip", "LLowerLipA", "RLowerLipA" };
            readonly ModelData _model;
            readonly int[][] _upper, _lower; // each lip bone's chain: itself, its parent... up to the head's child
            readonly int[] _left, _right;
            readonly HashSet<string> _bones = new HashSet<string>(StringComparer.Ordinal);
            public readonly float Opening0, Width0;

            MouthShape(ModelData model, int[][] upper, int[][] lower, int[] left, int[] right)
            {
                _model = model; _upper = upper; _lower = lower; _left = left; _right = right;
                foreach (var chain in upper.Concat(lower).Append(left).Append(right))
                    foreach (int i in chain) _bones.Add(model.Nodes[i].Name);
                (Opening0, Width0) = Measure(null, 0);
            }

            public static MouthShape Of(ModelData model)
            {
                int head = model.Nodes.FindIndex(n => n.Name == "Head");
                if (head < 0) return null;
                int[] Chain(string name)
                {
                    int i = model.Nodes.FindIndex(n => n.Name == name);
                    var chain = new List<int>();
                    while (i >= 0 && i != head) { chain.Add(i); i = model.Nodes[i].Parent; }
                    return i == head && chain.Count > 0 ? chain.ToArray() : null;
                }
                var upper = UpperLips.Select(Chain).Where(c => c != null).ToArray();
                var lower = LowerLips.Select(Chain).Where(c => c != null).ToArray();
                int[] left = Chain("LSideLip"), right = Chain("RSideLip");
                if (upper.Length == 0 || lower.Length == 0 || left == null || right == null) return null;
                var shape = new MouthShape(model, upper, lower, left, right);
                return shape.Width0 > 1e-4f ? shape : null;
            }

            // Whether the clip moves any bone the mouth is measured by.
            public bool Moves(AnimationData clip) => clip.Tracks.Any(t => _bones.Contains(t.Bone));

            public (float a, float i, float o) At(AnimationData clip, float frame)
            {
                var (opening, width) = Measure(clip, frame);
                float a = Math.Max(0, Math.Min(1, (opening - Opening0) / (Width0 * MouthFull)));
                float spread = (width - Width0) / (Width0 * WidthFull);
                return (a, a * Math.Max(0, Math.Min(1, spread)), a * Math.Max(0, Math.Min(1, -spread)));
            }

            (float opening, float width) Measure(AnimationData clip, float frame)
            {
                Vector3 Point(int[] chain)
                {
                    var m = Matrix4x4.Identity;
                    foreach (int i in chain) // (the bone first: a row vector's child-to-parent order)
                    {
                        var n = _model.Nodes[i];
                        var track = clip?.Tracks.FirstOrDefault(t => t.Bone == n.Name);
                        var s = track?.Scale != null && track.Scale.Values.Length > 0 ? SampleV(track.Scale, frame) : n.Scale;
                        var r = track?.Rotation != null && track.Rotation.Values.Length > 0 ? Quaternion.Normalize(SampleQ(track.Rotation, frame)) : n.Rotation;
                        var p = track?.Translation != null && track.Translation.Values.Length > 0 ? SampleV(track.Translation, frame) : n.Translation;
                        m *= Matrix4x4.CreateScale(s) * Matrix4x4.CreateFromQuaternion(r) * Matrix4x4.CreateTranslation(p);
                    }
                    return Vector3.Transform(Tip, m);
                }
                Vector3 Mean(int[][] chains) { var sum = Vector3.Zero; foreach (var c in chains) sum += Point(c); return sum / chains.Length; }
                return ((Mean(_upper) - Mean(_lower)).Length(), (Point(_left) - Point(_right)).Length());
            }
        }

        // A held loop's channels: its source's last frame, as long as the loop.
        static SwshPeople.Channels LastFrame(SwshPeople.Channels from, AnimationData held)
        {
            int frames = Math.Max(2, (int)Math.Ceiling((held.FrameCount - 1) / held.FramesPerSecond * SwshPeople.Channels.Fps) + 1);
            int n = from.Names.Length;
            var result = new SwshPeople.Channels { Frames = frames, Names = (string[])from.Names.Clone(), Values = new float[frames * n] };
            if (n > 0 && from.Frames > 0)
                for (int f = 0; f < frames; f++) Array.Copy(from.Values, (from.Frames - 1) * n, result.Values, f * n, n);
            return result;
        }
    }
}
