using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using PokeModelExporter.Export;
using PokeModelExporter.Formats;
using PokeModelExporter.Model;

namespace PokeModelExporter.Sword
{
    // Sword/Shield's move scene models (battle/waza/model/<name>/<name>.gfbmdl: Jungle Healing's forest, Drum Beating's
    // roots, Dragon Darts' Dreepy, Max Phantasm's chairs; the sequences' command 120) as a GLB the engine loads like
    // Scarlet/Violet's effect models (FxModels):
    //   meshes, skeleton and materials by SwshModelReader (metres); meshes without skinning hang rigidly on the bone the
    //   file names for them (Mesh.boneID); textures from the model's own folder (<texture>.bntx), baked as SwshMaterials
    //   bakes a Pokemon's (UV scale / translation / mirror wrap, layer, emission mask);
    //   clips: every motion of battle/waza/model/anm/*.gfbanmcfg whose tracks drive this model's bones (or its meshes'
    //   visibility), named by the config's motion name (command 151 picks them by that name; 148's set plays its first),
    //   translations x 0.01.
    // The glTF materials are a stand-in (unlit, the baked colour texture); the engine draws the effect shaders FxDefault01 /
    // FxDefault02 with its own translation of their programs (wave 6, PokeSim/SwshFxModel: each folder's .bnsh_fsh NV text):
    // every material's game parameters in its extras (SwshField.GameParams) and its texture slots as maps (Tex01WRAP,
    // LightTableTex, HighLightTableTex: "srgb:<slot>" = 1 when the game samples it as sRGB). The clips' material tracks are
    // left out (Docs/swsh-vfx-research.md "Wave 5 (scenemodels)", "Wave 6 (shaders)").
    public static class SwshEffectModel
    {
        public const int Version = 2; // bump when the output changes (FxModels' cache stamp for Sword/Shield models; 2: game parameters + maps)
        public const string ClipFolder = "battle/waza/model/anm/";

        // read: a Sword/Shield file by its path under bin/ (null when missing); a path ending in '/' lists that folder's
        // files, one name per line (SwshSource.ReadParticle). modelPath: e.g. battle/waza/model/ew778_root/ew778_root.gfbmdl.
        public static byte[] Export(Func<string, byte[]> read, string modelPath, Action<string> log = null)
        {
            var data = read(modelPath);
            if (data == null) return null;
            int slash = modelPath.LastIndexOf('/');
            string folder = modelPath.Substring(0, slash + 1);
            string name = System.IO.Path.GetFileNameWithoutExtension(modelPath);
            var read0 = SwshModelReader.Read(data, name);
            var model = read0.Model;
            var notes = new List<string>();
            BindRigid(model, SwshReaders.ReadBones(data));

            // ---- Clips: the motions that drive this model ----
            var bones = new HashSet<string>(model.Nodes.Select(n => n.Name));
            var meshes = new HashSet<string>(model.Meshes.Select(m => m.Name));
            // (the transforms every model has, top / Origin: a motion that drives only those belongs to another model)
            var roots = new HashSet<string>(model.Nodes.Where(n => n.Parent < 0 || n.Name.StartsWith("Origin", StringComparison.Ordinal) || n.Name == name).Select(n => n.Name));
            // (the move's own motions when it has any: ew778_root takes ew778_root / ew778_root_at, not the Origin-only
            // motions of other moves' models)
            // (a model inside an archive, "<archive>.gfpak/<name>.gfbmdl": its clips are that archive's own entries by the
            // <name>.gfbanmcfg it holds: the Dynamax storm's red cloud, g_effect.gfpak; wave 7)
            bool packed = folder.EndsWith(".gfpak/", StringComparison.OrdinalIgnoreCase);
            var motions = packed ? PackedMotions(read, folder, name) : Motions(read);
            var own = motions.Where(m => m.Motion.StartsWith(Prefix(name), StringComparison.Ordinal)).ToList();
            motions = own; // (none: the model has no motions of its own; others' that share its bone names don't drive it)
            foreach (var (motion, file) in motions)
            {
                var clipData = read((packed ? folder : ClipFolder) + file);
                if (clipData == null) continue;
                var tracks = TrackBones(clipData);
                List<VisibilityTrackData> vis;
                try { vis = SwshReaders.ReadVisibility(clipData).Where(v => meshes.Contains(v.Mesh)).ToList(); }
                catch (Exception) { vis = new List<VisibilityTrackData>(); }
                int hit = tracks.Count(bones.Contains);
                // (a motion of another model shares a name or two at most, Origin; this one's drives most of its tracks)
                bool onlyShared = tracks.Where(bones.Contains).All(roots.Contains);
                if (vis.Count == 0 && (hit == 0 || 2 * hit < tracks.Count || onlyShared && own.Count == 0)) continue;
                AnimationData clip;
                try { clip = SwshReaders.ReadClip(clipData, motion); }
                catch (Exception e) { notes.Add($"{motion}: {e.Message}"); continue; }
                clip.Tracks.RemoveAll(t => !bones.Contains(t.Bone));
                foreach (var t in clip.Tracks)
                    if (t.Translation != null)
                        for (int i = 0; i < t.Translation.Values.Length; i++) t.Translation.Values[i] *= SwshModelReader.Unit;
                clip.VisibilityTracks.AddRange(vis);
                clip.Events.Clear();
                model.Animations.Add(clip);
            }

            ScaleCompensation.Apply(model);

            // ---- Materials: baked colour textures, drawn unlit (the stand-in for the models' own programs) ----
            var baked = SwshMaterials.Bake(read0, f => read(folder + f + ".bntx"), new HashSet<string>(), notes);
            string Texture(string file)
            {
                string key = file + ".png";
                if (baked.Textures.ContainsKey(key)) return key;
                var bytes = read(folder + file + ".bntx");
                if (bytes == null) return null;
                try { var t = Bntx.Read(bytes); baked.Textures[key] = Png.Encode(t.Rgba, t.Width, t.Height); return key; }
                catch (Exception e) { notes.Add($"texture {file}: {e.Message}"); return null; }
            }
            foreach (var mat in read0.Materials)
            {
                if (!baked.Mappings.TryGetValue(mat.Name, out var map)) continue;
                var gameMat = model.Materials.FirstOrDefault(x => x.Name == mat.Name);
                if (gameMat != null)
                {
                    SwshField.GameParams(gameMat, mat);
                    foreach (var kv in mat.Textures)
                    {
                        if (kv.Value.File == null || kv.Value.File == "dummy_col" || kv.Value.File == "DepthBuffer") continue;
                        var bytes = read(folder + kv.Value.File + ".bntx");
                        if (bytes == null) continue;
                        try
                        {
                            var t = Bntx.Read(bytes);
                            string key = kv.Value.File + ".png";
                            if (!baked.Textures.ContainsKey(key)) baked.Textures[key] = Png.Encode(Bntx.Mapped(t), t.Width, t.Height);
                            map.Maps[kv.Key] = key;
                            if ((t.Format & 0xFF) == 0x06) gameMat.Floats["srgb:" + kv.Key] = 1;
                        }
                        catch (Exception e) { notes.Add($"texture {kv.Value.File}: {e.Message}"); }
                    }
                }
                map.Unlit = true;
                // (no colour texture: the effect shaders' constant colour, FxDefault01's ConstantColor01)
                if (map.BaseColorTexture == null && (mat.Colors.TryGetValue("ConstantColor01", out var cc) || mat.Colors.TryGetValue("ConstantColor0", out cc)))
                    map.BaseColorFactor = new[] { cc.X, cc.Y, cc.Z, 1f };
                // (the effect shaders' FxDefault01 / 02 colour texture, Tex01WRAP (repeating) x Tex01_Multiply_Color)
                if (map.BaseColorTexture == null && mat.Texture("Tex01WRAP") is string tex01 && Texture(tex01) is string png)
                {
                    map.BaseColorTexture = png;
                    var k = mat.Colors.TryGetValue("Tex01_Multiply_Color", out var mc) ? mc : Vector3.One;
                    map.BaseColorFactor = new[] { Math.Min(1, k.X), Math.Min(1, k.Y), Math.Min(1, k.Z), 1f };
                }
            }
            foreach (var n in notes) log?.Invoke($"{name}: {n}");
            return GlbWriter.Write(model, baked.Textures, m => baked.Mappings[m.Name], null);
        }

        // "ew778_root" -> "ew778", "fxm_ew816_tree" -> "fxm_ew816": the move's part of a model's name.
        static string Prefix(string name)
        {
            var parts = name.Split('_');
            return parts.Length >= 2 && parts[0] == "fxm" ? parts[0] + "_" + parts[1] : parts[0];
        }

        // Every (motion, clip file) the clip folder's configs name.
        static List<(string Motion, string File)> Motions(Func<string, byte[]> read)
        {
            var list = new List<(string, string)>();
            var index = read(ClipFolder);
            if (index == null) return list;
            foreach (var f in System.Text.Encoding.UTF8.GetString(index).Split('\n').Select(s => s.Trim()).Where(s => s.EndsWith(".gfbanmcfg", StringComparison.Ordinal)))
            {
                var cfg = read(ClipFolder + f);
                if (cfg == null) continue;
                try { list.AddRange(SwshReaders.ClipResources(cfg).Where(r => r.Name != null && r.File != null)); }
                catch (Exception) { }
            }
            return list;
        }

        // A packed model's (motion, clip file) from the archive's <name>.gfbanmcfg (entries are found by name, not listed).
        static List<(string Motion, string File)> PackedMotions(Func<string, byte[]> read, string folder, string name)
        {
            var list = new List<(string, string)>();
            var cfg = read(folder + name + ".gfbanmcfg");
            if (cfg == null) return list;
            try { list.AddRange(SwshReaders.ClipResources(cfg).Where(r => r.Name != null && r.File != null)); }
            catch (Exception) { }
            return list;
        }

        // The bone names a clip's skeleton tracks name (empty: no skeleton part).
        static List<string> TrackBones(byte[] gfbanm)
        {
            var names = new List<string>();
            try
            {
                var skeleton = FbTable.Root(gfbanm).Table(1);
                if (skeleton.IsNull) return names;
                var tracks = skeleton.Vector(0);
                for (int i = 0; i < tracks.Length; i++) if (tracks.Table(i).String(0) is string s) names.Add(s);
            }
            catch (Exception) { }
            return names;
        }

        // Meshes without skinning ride the bone they are named after (SwshModelReader names a mesh by its Mesh.boneID),
        // weighted fully to it; their vertices are in the model's space at the bind pose unless the bone is scaled far from
        // 1 or the mesh lies much nearer the bone read as bone-relative (the rule SvExporter.BindRigidMeshes measured on
        // Scarlet/Violet's effect models).
        static void BindRigid(ModelData model, List<SwshReaders.Bone> bones)
        {
            if (model.Nodes.Count == 0 || model.Meshes.TrueForAll(m => m.Joints != null)) return;
            int next = 0;
            foreach (var n in model.Nodes) next = Math.Max(next, n.SkinIndex + 1);
            var world = GlbWriter.WorldMatrices(model);
            foreach (var mesh in model.Meshes)
            {
                if (mesh.Joints != null || mesh.Positions == null) continue;
                int at = model.Nodes.FindIndex(n => n.Name == mesh.Name);
                if (at < 0) at = 0;
                var node = model.Nodes[at];
                var bind = world[at];
                var min = new Vector3(float.MaxValue); var max = new Vector3(float.MinValue);
                foreach (var p in mesh.Positions) { min = Vector3.Min(min, p); max = Vector3.Max(max, p); }
                var centre = (min + max) * 0.5f;
                float scale = Vector3.TransformNormal(Vector3.UnitX, bind).Length();
                float asModel = Vector3.Distance(centre, bind.Translation);
                float asJoint = Vector3.Distance(Vector3.Transform(centre, bind), bind.Translation);
                if (scale < 0.5f || scale > 2f || bind.Translation.Length() > 0.05f && asJoint < 0.5f * asModel)
                {
                    for (int i = 0; i < mesh.Positions.Length; i++) mesh.Positions[i] = Vector3.Transform(mesh.Positions[i], bind);
                    if (mesh.Normals != null)
                        for (int i = 0; i < mesh.Normals.Length; i++) mesh.Normals[i] = SafeNormal(Vector3.TransformNormal(mesh.Normals[i], bind));
                }
                if (node.SkinIndex < 0) node.SkinIndex = next++;
                int count = mesh.Positions.Length;
                mesh.Joints = new int[count * 4];
                mesh.Weights = new float[count * 4];
                for (int i = 0; i < count; i++) { mesh.Joints[i * 4] = node.SkinIndex; mesh.Weights[i * 4] = 1; }
            }
        }

        static Vector3 SafeNormal(Vector3 v) => v.LengthSquared() > 1e-12f ? Vector3.Normalize(v) : Vector3.UnitY;

        // What a model holds, for checks (swsh-fxmodel): bones, meshes (skinned or on which bone, centre), materials.
        public static IEnumerable<string> Describe(Func<string, byte[]> read, string modelPath)
        {
            var data = read(modelPath);
            if (data == null) { yield return "missing " + modelPath; yield break; }
            var bones = SwshReaders.ReadBones(data);
            var r = SwshModelReader.Read(data, System.IO.Path.GetFileNameWithoutExtension(modelPath));
            var world = GlbWriter.WorldMatrices(r.Model);
            for (int i = 0; i < bones.Count; i++)
                yield return $"bone {i} {bones[i].Name} type {bones[i].Type} parent {bones[i].Parent} skin {bones[i].Skin} skinIndex {r.Model.Nodes[i].SkinIndex} world {world[i].Translation}";
            foreach (var m in r.Model.Meshes)
            {
                var min = new Vector3(float.MaxValue); var max = new Vector3(float.MinValue);
                foreach (var p in m.Positions) { min = Vector3.Min(min, p); max = Vector3.Max(max, p); }
                yield return $"mesh {m.Name} verts {m.Positions.Length} joints {(m.Joints != null)} box {min} .. {max} materials {string.Join(",", m.SubMeshes.Select(s => s.Material))}";
            }
            foreach (var m in r.Materials)
                yield return $"material {m.Name} shader {m.Shader} blend {m.Blend} cull {m.Cull} textures {string.Join(",", m.Textures.Select(t => t.Key + "=" + t.Value.File))} colors {string.Join(",", m.Colors.Select(c => c.Key + "=" + c.Value))}";
        }
    }
}
