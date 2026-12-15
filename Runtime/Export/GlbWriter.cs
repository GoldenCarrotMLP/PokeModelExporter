using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Text;
using PokeModelExporter.Model;

namespace PokeModelExporter.Export
{
    // Writes ModelData as a binary glTF 2.0 file (.glb), dependency-free so it also runs in Unity.
    // Layout: one scene; a root node holding the skeleton nodes and one node per mesh, all meshes
    // skinned to a single skin whose joint k is the node with SkinIndex k (so vertex joint values
    // are used as-is). Textures are embedded PNGs supplied by the caller.
    public sealed class GlbWriter
    {
        readonly StringBuilder _json = new StringBuilder();
        readonly MemoryStream _bin = new MemoryStream();
        readonly List<string> _bufferViews = new List<string>();
        readonly List<string> _accessors = new List<string>();

        static string F(float v) => float.IsFinite(v) ? v.ToString("R", CultureInfo.InvariantCulture) : "0";

        // textures: texture file name (as referenced by materials) -> PNG bytes; may be empty.
        // mapMaterial: how each material uses the textures (default: base color + normal map by name).
        // extraImages: PNGs with no glTF role (e.g. subsurface masks, icons), kept as images with extras.role.
        // blobs: raw data with no glTF role (Sword/Shield's fields: the light probes as half floats), each its own buffer view,
        // listed in the root's extras: {"blobs": {name: {"view": n, ...meta}}} (blobMeta: name -> extra JSON members).
        public static byte[] Write(ModelData model, IReadOnlyDictionary<string, byte[]> textures, Func<MaterialData, MaterialMapping> mapMaterial = null,
            IReadOnlyDictionary<string, byte[]> extraImages = null, IReadOnlyDictionary<string, byte[]> blobs = null, IReadOnlyDictionary<string, string> blobMeta = null)
        {
            var w = new GlbWriter();
            w._blobs = blobs;
            w._blobMeta = blobMeta;
            return w.Build(model, textures, mapMaterial ?? MaterialMapping.Default, extraImages);
        }

        IReadOnlyDictionary<string, byte[]> _blobs;
        IReadOnlyDictionary<string, string> _blobMeta;

        byte[] Build(ModelData model, IReadOnlyDictionary<string, byte[]> textures, Func<MaterialData, MaterialMapping> mapMaterial,
            IReadOnlyDictionary<string, byte[]> extraImages)
        {
            // ---- Images and textures ----
            var imageIndex = new Dictionary<string, int>();
            var images = new List<string>();
            foreach (var kv in textures)
            {
                int view = AddView(kv.Value, target: 0);
                imageIndex[kv.Key] = images.Count;
                string imageName = System.IO.Path.GetFileNameWithoutExtension(kv.Key); // "pm0718_00_00_body_a_ao", not "...ao.bntx"
                images.Add($"{{\"bufferView\":{view},\"mimeType\":\"image/png\",\"name\":{Str(imageName)}}}");
            }

            int referencedImages = images.Count;
            if (extraImages != null)
                foreach (var kv in extraImages)
                {
                    if (imageIndex.ContainsKey(kv.Key)) continue;
                    int view = AddView(kv.Value, target: 0);
                    images.Add($"{{\"bufferView\":{view},\"mimeType\":\"image/png\",\"name\":{Str(System.IO.Path.GetFileNameWithoutExtension(kv.Key))},\"extras\":{{\"role\":\"unreferenced\",\"file\":{Str(kv.Key)}}}}}");
                }

            // ---- Materials ----
            var materialIndex = new Dictionary<string, int>();
            bool usesUnlit = false, usesVisibility = false, usesTransform = false;
            var materials = new List<string>();
            foreach (var mat in model.Materials)
            {
                var map = mapMaterial(mat);
                // (padnon1) the colour and emission textures' UV transform (Unity's _ST) as KHR_texture_transform (glTF's v runs
                // down: offset v = 1 - scale v - the _ST's)
                string transform = "";
                if (map.TextureTransform is float[] st && st.Length == 4)
                {
                    transform = $",\"extensions\":{{\"KHR_texture_transform\":{{\"offset\":[{F(st[2])},{F(1 - st[1] - st[3])}],\"scale\":[{F(st[0])},{F(st[1])}]}}}}";
                    usesTransform = true;
                }
                var pbr = new List<string> { $"\"metallicFactor\":{F(map.Metallic)}", $"\"roughnessFactor\":{F(map.Roughness)}" };
                if (map.BaseColorFactor != null)
                    pbr.Add($"\"baseColorFactor\":[{string.Join(",", Array.ConvertAll(map.BaseColorFactor, F))}]");
                if (map.BaseColorTexture != null && imageIndex.TryGetValue(map.BaseColorTexture, out int bc))
                    pbr.Add($"\"baseColorTexture\":{{\"index\":{bc}{transform}}}");
                if (map.MetallicRoughnessTexture != null && imageIndex.TryGetValue(map.MetallicRoughnessTexture, out int mr))
                    pbr.Add($"\"metallicRoughnessTexture\":{{\"index\":{mr}}}");
                var parts = new List<string> { $"\"name\":{Str(mat.Name)}", $"\"pbrMetallicRoughness\":{{{string.Join(",", pbr)}}}" };
                if (map.NormalTexture != null && imageIndex.TryGetValue(map.NormalTexture, out int nt))
                    parts.Add($"\"normalTexture\":{{\"index\":{nt}}}");
                if (map.OcclusionTexture != null && imageIndex.TryGetValue(map.OcclusionTexture, out int ot))
                    parts.Add($"\"occlusionTexture\":{{\"index\":{ot}}}");
                if (map.EmissiveTexture != null && imageIndex.TryGetValue(map.EmissiveTexture, out int et))
                {
                    parts.Add($"\"emissiveTexture\":{{\"index\":{et}{transform}}}");
                    parts.Add("\"emissiveFactor\":[1,1,1]");
                }
                if (map.AlphaBlend) parts.Add("\"alphaMode\":\"BLEND\"");
                else if (map.AlphaCutoff > 0) { parts.Add("\"alphaMode\":\"MASK\""); parts.Add($"\"alphaCutoff\":{F(map.AlphaCutoff)}"); }
                if (map.Unlit) { parts.Add("\"extensions\":{\"KHR_materials_unlit\":{}}"); usesUnlit = true; }
                if (map.DoubleSided) parts.Add("\"doubleSided\":true");
                parts.Add($"\"extras\":{MaterialExtras(mat, map.Maps, imageIndex)}");
                materialIndex[mat.Name] = materials.Count;
                materials.Add("{" + string.Join(",", parts) + "}");
            }

            // ---- Nodes: 0 = root, 1..N = skeleton, then mesh nodes ----
            var nodes = new List<string>();
            var rootChildren = new List<int>();
            var childLists = new List<int>[model.Nodes.Count];
            for (int i = 0; i < model.Nodes.Count; i++) childLists[i] = new List<int>();
            for (int i = 0; i < model.Nodes.Count; i++)
            {
                int parent = model.Nodes[i].Parent;
                if (parent >= 0 && parent < model.Nodes.Count && parent != i) childLists[parent].Add(i);
                else rootChildren.Add(1 + i);
            }
            nodes.Add(null); // root, filled in at the end
            for (int i = 0; i < model.Nodes.Count; i++)
            {
                var n = model.Nodes[i];
                var parts = new List<string> { $"\"name\":{Str(n.Name)}" };
                if (n.Translation != Vector3.Zero) parts.Add($"\"translation\":[{F(n.Translation.X)},{F(n.Translation.Y)},{F(n.Translation.Z)}]");
                if (n.Rotation != Quaternion.Identity)
                {
                    var q = Quaternion.Normalize(n.Rotation);
                    parts.Add($"\"rotation\":[{F(q.X)},{F(q.Y)},{F(q.Z)},{F(q.W)}]");
                }
                if (n.Scale != Vector3.One) parts.Add($"\"scale\":[{F(n.Scale.X)},{F(n.Scale.Y)},{F(n.Scale.Z)}]");
                if (childLists[i].Count > 0) parts.Add($"\"children\":[{string.Join(",", childLists[i].ConvertAll(c => (1 + c).ToString()))}]");
                if (n.IsLocator) parts.Add($"\"extras\":{{\"locator\":true,\"set\":{Str(n.LocatorSet)}}}");
                else if (n.GfFlags >= 0) parts.Add($"\"extras\":{{\"gfFlags\":{n.GfFlags}}}");
                nodes.Add("{" + string.Join(",", parts) + "}");
            }

            // ---- Skin ----
            string skin = null;
            int maxJoint = -1;
            foreach (var n in model.Nodes) maxJoint = Math.Max(maxJoint, n.SkinIndex);
            if (maxJoint >= 0)
            {
                var world = model.BindWorld != null && model.BindWorld.Length == model.Nodes.Count ? model.BindWorld : WorldMatrices(model); // (BindWorld: Legends Z-A's people, bound in another pose than their rest)
                var jointNodes = new int[maxJoint + 1];
                for (int k = 0; k <= maxJoint; k++) jointNodes[k] = 0; // unused slots point at node 0
                for (int i = 0; i < model.Nodes.Count; i++)
                    if (model.Nodes[i].SkinIndex >= 0) jointNodes[model.Nodes[i].SkinIndex] = i;
                var ibm = new float[(maxJoint + 1) * 16];
                for (int k = 0; k <= maxJoint; k++)
                {
                    Matrix4x4.Invert(world[jointNodes[k]], out var inv);
                    WriteMatrix(ibm, k * 16, inv);
                }
                int ibmAccessor = AddAccessor(Floats(ibm), "MAT4", 5126, maxJoint + 1);
                var joints = new List<string>();
                foreach (int jn in jointNodes) joints.Add((1 + jn).ToString());
                skin = $"{{\"joints\":[{string.Join(",", joints)}],\"inverseBindMatrices\":{ibmAccessor},\"skeleton\":1}}";
            }

            // ---- Meshes ----
            // Inverted-hull outlines (a slightly bigger shell with every triangle facing inwards: Rotom's blue
            // firemask) must be single-sided, so only the far side shows round the silhouette; their material may be
            // double-sided for other meshes (Unlit sheets), so they get a single-sided copy of it.
            var singleSided = new Dictionary<int, int>();
            int SingleSided(int index)
            {
                if (!materials[index].Contains("\"doubleSided\":true")) return index;
                if (!singleSided.TryGetValue(index, out int copy))
                {
                    singleSided[index] = copy = materials.Count;
                    materials.Add(materials[index].Replace(",\"doubleSided\":true", "").Replace("\"name\":\"", "\"name\":\"hull "));
                }
                return copy;
            }
            var meshes = new List<string>();
            foreach (var mesh in model.Meshes)
            {
                if (mesh.Positions == null) continue;
                bool hull = IsInvertedHull(mesh, model);
                int count = mesh.Positions.Length;
                var attrs = new List<string> { $"\"POSITION\":{AddVec3(mesh.Positions, minMax: true)}" };
                if (mesh.Normals != null) attrs.Add($"\"NORMAL\":{AddVec3(mesh.Normals)}");
                if (mesh.Tangents != null) attrs.Add($"\"TANGENT\":{AddVec4(mesh.Tangents)}");
                for (int t = 0; t < mesh.TexCoords.Count; t++)
                    if (mesh.TexCoords[t] != null) attrs.Add($"\"TEXCOORD_{t}\":{AddVec2(mesh.TexCoords[t])}");
                // Trinity vertex colors drive shader effects (e.g. Braixen's flame), not tint; glTF would
                // multiply COLOR_0 into the base color, so keep them under an application-specific name.
                if (mesh.Colors != null) attrs.Add($"\"{(model.StandardVertexColors ? "COLOR_0" : "_TRINITY_COLOR")}\":{AddVec4(mesh.Colors)}");
                if (skin != null && mesh.Joints != null && mesh.Weights != null)
                {
                    var joints = new byte[count * 8];
                    for (int i = 0; i < count * 4; i++)
                        BitConverter.GetBytes((ushort)Math.Max(0, Math.Min(maxJoint, mesh.Joints[i]))).CopyTo(joints, i * 2);
                    attrs.Add($"\"JOINTS_0\":{AddAccessor(joints, "VEC4", 5123, count, target: 34962)}");
                    attrs.Add($"\"WEIGHTS_0\":{AddAccessor(Floats(mesh.Weights), "VEC4", 5126, count, target: 34962)}");
                }
                string attributes = "{" + string.Join(",", attrs) + "}";
                // Blend shapes (people's faces): one sparse POSITION accessor per shape, shared by every primitive of the mesh,
                // named in the mesh's extras (targetNames, which glTFast gives the Unity mesh's blend shapes).
                string targets = "", meshMorphs = "";
                if (mesh.Morphs != null && mesh.Morphs.Count > 0)
                {
                    var morphAccessors = new List<string>();
                    var names = new List<string>();
                    var zeros = new List<string>();
                    foreach (var morph in mesh.Morphs)
                    {
                        morphAccessors.Add($"{{\"POSITION\":{AddSparseVec3(morph, count)}}}");
                        names.Add(Str(morph.Name));
                        zeros.Add("0");
                    }
                    targets = $",\"targets\":[{string.Join(",", morphAccessors)}]";
                    meshMorphs = $",\"weights\":[{string.Join(",", zeros)}],\"extras\":{{\"targetNames\":[{string.Join(",", names)}]}}";
                }
                var prims = new List<string>();
                foreach (var sub in mesh.SubMeshes)
                {
                    var idx = new byte[sub.Indices.Length * 4];
                    for (int i = 0; i < sub.Indices.Length; i++) BitConverter.GetBytes((uint)sub.Indices[i]).CopyTo(idx, i * 4);
                    int ia = AddAccessor(idx, "SCALAR", 5125, sub.Indices.Length, target: 34963);
                    string material = materialIndex.TryGetValue(sub.Material ?? "", out int mi) ? $",\"material\":{(hull ? SingleSided(mi) : mi)}" : "";
                    prims.Add($"{{\"attributes\":{attributes},\"indices\":{ia}{material}{targets}}}");
                }
                int meshIndex = meshes.Count;
                meshes.Add($"{{\"name\":{Str(mesh.Name)},\"primitives\":[{string.Join(",", prims)}]{meshMorphs}}}");
                rootChildren.Add(nodes.Count);
                string hidden = "";
                if (mesh.Hidden) { hidden = ",\"extensions\":{\"KHR_node_visibility\":{\"visible\":false}},\"extras\":{\"hidden\":true}"; usesVisibility = true; }
                nodes.Add($"{{\"name\":{Str(mesh.Name)},\"mesh\":{meshIndex}{(skin != null && mesh.Joints != null ? ",\"skin\":0" : "")}{hidden}}}");
            }
            nodes[0] = $"{{\"name\":{Str(model.Name)},\"children\":[{string.Join(",", rootChildren)}]}}";

            // ---- Animations ----
            var nodeByName = new Dictionary<string, int>();
            for (int i = 0; i < model.Nodes.Count; i++)
                if (model.Nodes[i].Name != null && !nodeByName.ContainsKey(model.Nodes[i].Name)) nodeByName[model.Nodes[i].Name] = 1 + i;
            var animations = new List<string>();
            foreach (var anim in model.Animations)
            {
                var samplers = new List<string>();
                var channels = new List<string>();
                float fps = anim.FramesPerSecond > 0 ? anim.FramesPerSecond : 30;
                foreach (var track in anim.Tracks)
                {
                    if (track.Bone == null || !nodeByName.TryGetValue(track.Bone, out int node)) continue;
                    if (track.Translation != null)
                        AddChannel(samplers, channels, node, "translation", track.Translation.Times, fps, AddVec3Raw(track.Translation.Values));
                    if (track.Rotation != null)
                        AddChannel(samplers, channels, node, "rotation", track.Rotation.Times, fps, AddRotations(track.Rotation.Values));
                    if (track.Scale != null)
                        AddChannel(samplers, channels, node, "scale", track.Scale.Times, fps, AddVec3Raw(track.Scale.Values));
                }
                if (channels.Count > 0)
                    animations.Add($"{{\"name\":{Str(anim.Name)},\"samplers\":[{string.Join(",", samplers)}],\"channels\":[{string.Join(",", channels)}]{AnimationExtras(anim, fps)}}}");
            }

            // ---- JSON ----
            var j = new StringBuilder();
            j.Append("{\"asset\":{\"version\":\"2.0\",\"generator\":\"PokeModelExporter\"},\"scene\":0,\"scenes\":[{\"nodes\":[0]}]");
            var used = new List<string>();
            if (usesUnlit) used.Add("\"KHR_materials_unlit\"");
            if (usesVisibility) used.Add("\"KHR_node_visibility\"");
            if (usesTransform) used.Add("\"KHR_texture_transform\"");
            if (used.Count > 0) j.Append($",\"extensionsUsed\":[{string.Join(",", used)}]");
            j.Append($",\"nodes\":[{string.Join(",", nodes)}]");
            if (meshes.Count > 0) j.Append($",\"meshes\":[{string.Join(",", meshes)}]");
            if (skin != null) j.Append($",\"skins\":[{skin}]");
            if (animations.Count > 0) j.Append($",\"animations\":[{string.Join(",", animations)}]");
            if (materials.Count > 0) j.Append($",\"materials\":[{string.Join(",", materials)}]");
            if (images.Count > 0) j.Append($",\"images\":[{string.Join(",", images)}]");
            if (referencedImages > 0)
            {
                var tex = new List<string>();
                for (int i = 0; i < referencedImages; i++) tex.Add($"{{\"source\":{i},\"sampler\":0}}");
                j.Append($",\"textures\":[{string.Join(",", tex)}]");
                j.Append(",\"samplers\":[{\"magFilter\":9729,\"minFilter\":9987,\"wrapS\":10497,\"wrapT\":10497}]");
            }
            var rootExtras = new List<string>();
            if (_blobs != null && _blobs.Count > 0)
            {
                var list = new List<string>();
                foreach (var kv in _blobs)
                {
                    int view = AddView(kv.Value, 0);
                    string meta = _blobMeta != null && _blobMeta.TryGetValue(kv.Key, out var m) && !string.IsNullOrEmpty(m) ? "," + m : "";
                    list.Add($"{Str(kv.Key)}:{{\"view\":{view}{meta}}}");
                }
                rootExtras.Add($"\"blobs\":{{{string.Join(",", list)}}}");
            }
            // (mtr4) a model's own root extras (ModelData.RootExtras: Masters EX's springs), JSON values as given
            if (model.RootExtras != null)
                foreach (var kv in model.RootExtras)
                    if (!string.IsNullOrEmpty(kv.Value)) rootExtras.Add($"{Str(kv.Key)}:{kv.Value}");
            if (rootExtras.Count > 0) j.Append($",\"extras\":{{{string.Join(",", rootExtras)}}}");
            j.Append($",\"accessors\":[{string.Join(",", _accessors)}]");
            j.Append($",\"bufferViews\":[{string.Join(",", _bufferViews)}]");
            j.Append($",\"buffers\":[{{\"byteLength\":{_bin.Length}}}]}}");
            return Pack(j.ToString(), _bin.ToArray());
        }

        // ---- Buffers ----

        int AddView(byte[] data, int target)
        {
            while (_bin.Length % 4 != 0) _bin.WriteByte(0);
            long offset = _bin.Length;
            _bin.Write(data, 0, data.Length);
            _bufferViews.Add($"{{\"buffer\":0,\"byteOffset\":{offset},\"byteLength\":{data.Length}{(target != 0 ? $",\"target\":{target}" : "")}}}");
            return _bufferViews.Count - 1;
        }

        int AddAccessor(byte[] data, string type, int componentType, int count, int target = 0, string minMax = null)
        {
            int view = AddView(data, target);
            _accessors.Add($"{{\"bufferView\":{view},\"componentType\":{componentType},\"count\":{count},\"type\":\"{type}\"{minMax ?? ""}}}");
            return _accessors.Count - 1;
        }

        // A blend shape as a sparse accessor over count vertices (zero but at its indices; glTF wants the indices increasing).
        int AddSparseVec3(MorphTargetData morph, int count)
        {
            var pairs = new SortedDictionary<int, Vector3>();
            for (int i = 0; i < morph.Deltas.Length; i++)
            {
                int v = morph.Indices != null ? morph.Indices[i] : i;
                if (v < 0 || v >= count) continue;
                pairs[v] = pairs.TryGetValue(v, out var had) ? had + morph.Deltas[i] : morph.Deltas[i];
            }
            if (pairs.Count == 0) pairs[0] = Vector3.Zero; // (a sparse accessor needs at least one)
            var idx = new byte[pairs.Count * 4];
            var f = new float[pairs.Count * 3];
            Vector3 min = Vector3.Zero, max = Vector3.Zero; // (the vertices it doesn't name are zero)
            int k = 0;
            foreach (var kv in pairs)
            {
                BitConverter.GetBytes((uint)kv.Key).CopyTo(idx, k * 4);
                f[k * 3] = kv.Value.X; f[k * 3 + 1] = kv.Value.Y; f[k * 3 + 2] = kv.Value.Z;
                min = Vector3.Min(min, kv.Value);
                max = Vector3.Max(max, kv.Value);
                k++;
            }
            int indexView = AddView(idx, 0), valueView = AddView(Floats(f), 0);
            _accessors.Add($"{{\"componentType\":5126,\"count\":{count},\"type\":\"VEC3\",\"min\":[{F(min.X)},{F(min.Y)},{F(min.Z)}],\"max\":[{F(max.X)},{F(max.Y)},{F(max.Z)}]" +
                $",\"sparse\":{{\"count\":{pairs.Count},\"indices\":{{\"bufferView\":{indexView},\"componentType\":5125}},\"values\":{{\"bufferView\":{valueView}}}}}}}");
            return _accessors.Count - 1;
        }

        int AddVec2(Vector2[] v)
        {
            var f = new float[v.Length * 2];
            for (int i = 0; i < v.Length; i++) { f[i * 2] = v[i].X; f[i * 2 + 1] = v[i].Y; }
            return AddAccessor(Floats(f), "VEC2", 5126, v.Length, target: 34962);
        }

        int AddVec3(Vector3[] v, bool minMax = false)
        {
            var f = new float[v.Length * 3];
            Vector3 min = new Vector3(float.MaxValue), max = new Vector3(float.MinValue);
            for (int i = 0; i < v.Length; i++)
            {
                f[i * 3] = v[i].X; f[i * 3 + 1] = v[i].Y; f[i * 3 + 2] = v[i].Z;
                min = Vector3.Min(min, v[i]);
                max = Vector3.Max(max, v[i]);
            }
            string mm = minMax ? $",\"min\":[{F(min.X)},{F(min.Y)},{F(min.Z)}],\"max\":[{F(max.X)},{F(max.Y)},{F(max.Z)}]" : null;
            return AddAccessor(Floats(f), "VEC3", 5126, v.Length, target: 34962, minMax: mm);
        }

        int AddVec4(Vector4[] v)
        {
            var f = new float[v.Length * 4];
            for (int i = 0; i < v.Length; i++) { f[i * 4] = v[i].X; f[i * 4 + 1] = v[i].Y; f[i * 4 + 2] = v[i].Z; f[i * 4 + 3] = v[i].W; }
            return AddAccessor(Floats(f), "VEC4", 5126, v.Length, target: 34962);
        }

        void AddChannel(List<string> samplers, List<string> channels, int node, string path, float[] frames, float fps, int output)
        {
            var times = new float[frames.Length];
            for (int i = 0; i < frames.Length; i++) times[i] = frames[i] / fps;
            string minMax = $",\"min\":[{F(times[0])}],\"max\":[{F(times[times.Length - 1])}]";
            int input = AddAccessor(Floats(times), "SCALAR", 5126, times.Length, minMax: minMax);
            channels.Add($"{{\"sampler\":{samplers.Count},\"target\":{{\"node\":{node},\"path\":\"{path}\"}}}}");
            samplers.Add($"{{\"input\":{input},\"output\":{output},\"interpolation\":\"LINEAR\"}}");
        }

        int AddVec3Raw(Vector3[] v)
        {
            var f = new float[v.Length * 3];
            for (int i = 0; i < v.Length; i++) { f[i * 3] = v[i].X; f[i * 3 + 1] = v[i].Y; f[i * 3 + 2] = v[i].Z; }
            return AddAccessor(Floats(f), "VEC3", 5126, v.Length);
        }

        // Unit quaternions, each flipped to the same hemisphere as the previous so LINEAR (slerp) takes the short path.
        int AddRotations(Quaternion[] q)
        {
            var f = new float[q.Length * 4];
            var prev = Quaternion.Identity;
            for (int i = 0; i < q.Length; i++)
            {
                var r = Quaternion.Normalize(q[i]);
                if (i > 0 && Quaternion.Dot(prev, r) < 0) r = Quaternion.Negate(r);
                prev = r;
                f[i * 4] = r.X; f[i * 4 + 1] = r.Y; f[i * 4 + 2] = r.Z; f[i * 4 + 3] = r.W;
            }
            return AddAccessor(Floats(f), "VEC4", 5126, q.Length);
        }

        static byte[] Floats(float[] f)
        {
            var b = new byte[f.Length * 4];
            Buffer.BlockCopy(f, 0, b, 0, b.Length);
            return b;
        }

        // glTF matrices are column-major; System.Numerics is row-vector (M41..M43 = translation).
        static void WriteMatrix(float[] dst, int at, Matrix4x4 m)
        {
            float[] v = { m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24, m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44 };
            Array.Copy(v, 0, dst, at, 16);
        }

        // A closed shell whose triangles (nearly) all face its middle: an inverted-hull outline. Over 336 cached
        // models, ordinary meshes reach at most 0.79 inward; hulls 0.94 (Rotom-Wash's aura, not convex) to 1.
        // (2026-12-15) Or, in a Pokemon's model (ModelData.WrapHulls), a closed shell wound inwards round the rest of the
        // model (WoundInwards, WrapsTheRest): Rotom-Mow's firemask follows the mower's corners, so only 0.725 of its
        // triangles face its middle, and drawn double-sided it hid the whole Pokemon in flat green. Over the 2223 Pokemon
        // models cached from five games it is the only output this changes; a flame tuft wound inwards (Fuecoco's head: it
        // wraps 0.3% of the rest) stays as it was. Not in scenes: there an environment shell wraps the rest too.
        static bool IsInvertedHull(MeshData mesh, ModelData model)
        {
            if (FacesItsMiddle(mesh, out var middle)) return true;
            return model.WrapHulls && middle.HasValue && WoundInwards(mesh, middle.Value) && WrapsTheRest(mesh, model);
        }

        // (middle: null under 20 triangles, none of the tests then)
        static bool FacesItsMiddle(MeshData mesh, out Vector3? middle)
        {
            middle = null;
            var c = Vector3.Zero;
            foreach (var p in mesh.Positions) c += p;
            c /= mesh.Positions.Length;
            int inward = 0, total = 0;
            foreach (var sub in mesh.SubMeshes)
                for (int t = 0; t + 2 < sub.Indices.Length; t += 3)
                {
                    Vector3 a = mesh.Positions[sub.Indices[t]], b = mesh.Positions[sub.Indices[t + 1]], d = mesh.Positions[sub.Indices[t + 2]];
                    var normal = Vector3.Cross(b - a, d - a);
                    if (Vector3.Dot(normal, (a + b + d) / 3 - c) < 0) inward++;
                    total++;
                }
            if (total < 20) return false;
            middle = c;
            return inward >= total * 0.9f;
        }

        // Closed (90% of its welded edges between exactly two triangles) and wound inwards: its signed volume about its
        // middle at most -0.5 of the sum of the absolute ones (Rotom-Mow's firemask -0.62; the hulls the first test finds
        // -0.95 to -1). Only a double-sided material changes (SingleSided): Legends Z-A's Mega Malamar's body01 passes
        // (-0.55, wrapping 77%) but its material is single-sided already; its double-sided body02 stays out (-0.28).
        static bool WoundInwards(MeshData mesh, Vector3 middle)
        {
            var weld = new Dictionary<(int, int, int), int>();
            var id = new int[mesh.Positions.Length];
            for (int i = 0; i < id.Length; i++)
            {
                var p = mesh.Positions[i];
                var k = ((int)MathF.Round(p.X * 2000), (int)MathF.Round(p.Y * 2000), (int)MathF.Round(p.Z * 2000));
                if (!weld.TryGetValue(k, out int w)) weld[k] = w = weld.Count;
                id[i] = w;
            }
            double signed = 0, all = 0;
            var edges = new Dictionary<long, int>();
            void Edge(int x, int y)
            {
                if (x == y) return;
                long k = x < y ? ((long)x << 32) | (uint)y : ((long)y << 32) | (uint)x;
                edges[k] = edges.TryGetValue(k, out int n) ? n + 1 : 1;
            }
            foreach (var sub in mesh.SubMeshes)
                for (int t = 0; t + 2 < sub.Indices.Length; t += 3)
                {
                    int i0 = sub.Indices[t], i1 = sub.Indices[t + 1], i2 = sub.Indices[t + 2];
                    Vector3 a = mesh.Positions[i0] - middle, b = mesh.Positions[i1] - middle, d = mesh.Positions[i2] - middle;
                    double v = Vector3.Dot(a, Vector3.Cross(b, d));
                    signed += v;
                    all += Math.Abs(v);
                    Edge(id[i0], id[i1]); Edge(id[i1], id[i2]); Edge(id[i2], id[i0]);
                }
            if (all <= 0 || signed > -0.5 * all) return false;
            int shared = 0;
            foreach (int n in edges.Values) if (n == 2) shared++;
            return shared >= edges.Count * 0.9;
        }

        // Round the rest of the model: at least half of the other meshes' vertices inside its box (Rotom's auras and
        // firemasks 0.89-0.98; Fuecoco's head flame 0.003).
        static bool WrapsTheRest(MeshData mesh, ModelData model)
        {
            Vector3 lo = mesh.Positions[0], hi = lo;
            foreach (var p in mesh.Positions) { lo = Vector3.Min(lo, p); hi = Vector3.Max(hi, p); }
            int inside = 0, total = 0;
            foreach (var other in model.Meshes)
            {
                if (other == mesh || other.Positions == null) continue;
                foreach (var p in other.Positions)
                {
                    total++;
                    if (p.X >= lo.X && p.Y >= lo.Y && p.Z >= lo.Z && p.X <= hi.X && p.Y <= hi.Y && p.Z <= hi.Z) inside++;
                }
            }
            return total > 0 && inside >= total * 0.5;
        }

        internal static Matrix4x4[] WorldMatrices(ModelData model)
        {
            var world = new Matrix4x4[model.Nodes.Count];
            var done = new bool[model.Nodes.Count];
            Matrix4x4 Get(int i, int depth)
            {
                if (done[i]) return world[i];
                var n = model.Nodes[i];
                var local = Matrix4x4.CreateScale(n.Scale) * Matrix4x4.CreateFromQuaternion(n.Rotation) * Matrix4x4.CreateTranslation(n.Translation);
                world[i] = n.Parent >= 0 && n.Parent < model.Nodes.Count && n.Parent != i && depth < 512 ? local * Get(n.Parent, depth + 1) : local;
                done[i] = true;
                return world[i];
            }
            for (int i = 0; i < model.Nodes.Count; i++) Get(i, 0);
            return world;
        }

        // Notifies as animation extras: {"loop":bool,"events":[{"type","time","duration","params":{...}}]} (seconds).
        static string AnimationExtras(AnimationData anim, float fps)
        {
            var events = new List<string>();
            foreach (var e in anim.Events)
            {
                var ps = new List<string>();
                foreach (var kv in e.Parameters) ps.Add($"{Str(kv.Key)}:{Str(kv.Value)}");
                events.Add($"{{\"type\":{Str(e.Type)},\"time\":{F(e.StartFrame / fps)},\"duration\":{F(e.DurationFrames / fps)},\"params\":{{{string.Join(",", ps)}}}}}");
            }
            var materials = new List<string>();
            foreach (var t in anim.MaterialTracks)
            {
                var ch = new List<string>();
                foreach (var (name, keys) in new[] { ("r", t.R), ("g", t.G), ("b", t.B), ("a", t.A) })
                    if (keys != null) ch.Add($"\"{name}\":{KeysJson(keys.Times, keys.Values, fps)}");
                materials.Add($"{{\"mesh\":{Str(t.Mesh)},\"material\":{Str(t.Material)},\"parameter\":{Str(t.Parameter)},{string.Join(",", ch)}}}");
            }
            var visibility = new List<string>();
            foreach (var v in anim.VisibilityTracks)
            {
                if (v.Fixed.HasValue) { visibility.Add($"{{\"mesh\":{Str(v.Mesh)},\"visible\":{(v.Fixed.Value ? "true" : "false")}}}"); continue; }
                var keys = new List<string>();
                for (int k = 0; k < v.Keys.Times.Length; k++) keys.Add($"[{F(v.Keys.Times[k] / fps)},{(v.Keys.Values[k] ? "true" : "false")}]");
                visibility.Add($"{{\"mesh\":{Str(v.Mesh)},\"keys\":[{string.Join(",", keys)}]}}");
            }
            var morphs = new List<string>();
            foreach (var m in anim.MorphTracks)
                morphs.Add($"{{\"mesh\":{Str(m.Mesh)},\"shape\":{Str(m.Shape)},\"weight\":{KeysJson(m.Weight.Times, m.Weight.Values, fps)}}}");
            return $",\"extras\":{{\"loop\":{(anim.Loop ? "true" : "false")},\"events\":[{string.Join(",", events)}]" +
                   $",\"materialTracks\":[{string.Join(",", materials)}],\"visibilityTracks\":[{string.Join(",", visibility)}]" +
                   $",\"morphTracks\":[{string.Join(",", morphs)}]}}";
        }

        // [[seconds, value], ...]
        static string KeysJson(float[] frames, float[] values, float fps)
        {
            var parts = new List<string>();
            for (int i = 0; i < frames.Length && i < values.Length; i++) parts.Add($"[{F(frames[i] / fps)},{F(values[i])}]");
            return "[" + string.Join(",", parts) + "]";
        }

        // maps: game texture slots shipped for engine shaders (SSS mask, layer mask...) -> their glTF texture index.
        static string MaterialExtras(MaterialData m, Dictionary<string, string> maps, Dictionary<string, int> imageIndex)
        {
            var parts = new List<string>();
            var mapParts = new List<string>();
            foreach (var kv in maps)
                if (imageIndex.TryGetValue(kv.Value, out int index)) mapParts.Add($"{Str(kv.Key)}:{index}");
            if (mapParts.Count > 0) parts.Add($"\"maps\":{{{string.Join(",", mapParts)}}}");
            if (m.Shader != null) parts.Add($"\"shader\":{Str(m.Shader)}");
            if (m.AlphaType != null) parts.Add($"\"alphaType\":{Str(m.AlphaType)}");
            var tex = new List<string>();
            foreach (var kv in m.Textures) tex.Add($"{Str(kv.Key)}:{Str(kv.Value)}");
            parts.Add($"\"textures\":{{{string.Join(",", tex)}}}");
            var floats = new List<string>();
            foreach (var kv in m.Floats) floats.Add($"{Str(kv.Key)}:{F(kv.Value)}");
            parts.Add($"\"floats\":{{{string.Join(",", floats)}}}");
            var colors = new List<string>();
            foreach (var kv in m.Colors) colors.Add($"{Str(kv.Key)}:[{F(kv.Value.X)},{F(kv.Value.Y)},{F(kv.Value.Z)},{F(kv.Value.W)}]");
            parts.Add($"\"colors\":{{{string.Join(",", colors)}}}");
            var options = new List<string>();
            foreach (var kv in m.ShaderOptions) options.Add($"{Str(kv.Key)}:{Str(kv.Value)}");
            parts.Add($"\"options\":{{{string.Join(",", options)}}}");
            if (m.Ints.Count > 0)
            {
                var ints = new List<string>();
                foreach (var kv in m.Ints) ints.Add($"{Str(kv.Key)}:{kv.Value}");
                parts.Add($"\"ints\":{{{string.Join(",", ints)}}}");
            }
            return "{" + string.Join(",", parts) + "}";
        }

        static string Str(string s)
        {
            if (s == null) return "null";
            var sb = new StringBuilder("\"");
            foreach (char c in s)
            {
                if (c == '"' || c == '\\') sb.Append('\\').Append(c);
                else if (c < 0x20) sb.Append($"\\u{(int)c:x4}");
                else sb.Append(c);
            }
            return sb.Append('"').ToString();
        }

        // GLB container: header, JSON chunk (space-padded), BIN chunk (zero-padded).
        static byte[] Pack(string json, byte[] bin)
        {
            var jsonBytes = Encoding.UTF8.GetBytes(json);
            int jsonPad = (4 - jsonBytes.Length % 4) % 4, binPad = (4 - bin.Length % 4) % 4;
            using var o = new MemoryStream();
            using var w = new BinaryWriter(o);
            int total = 12 + 8 + jsonBytes.Length + jsonPad + 8 + bin.Length + binPad;
            w.Write(0x46546C67); w.Write(2); w.Write(total);
            w.Write(jsonBytes.Length + jsonPad); w.Write(0x4E4F534A); w.Write(jsonBytes);
            for (int i = 0; i < jsonPad; i++) w.Write((byte)0x20);
            w.Write(bin.Length + binPad); w.Write(0x004E4942); w.Write(bin);
            for (int i = 0; i < binPad; i++) w.Write((byte)0);
            return o.ToArray();
        }
    }

    // Which game textures fill the standard glTF material slots (game-specific values stay in extras).
    public sealed class MaterialMapping
    {
        public string BaseColorTexture, NormalTexture, EmissiveTexture;
        // glTF packing: occlusion in R (OcclusionTexture), roughness in G, metallic in B (MetallicRoughnessTexture).
        public string MetallicRoughnessTexture, OcclusionTexture;
        public float Roughness = 0.8f, Metallic;
        public float[] BaseColorFactor; // rgba; null = white (the texture alone)
        public bool AlphaBlend, DoubleSided, Unlit;
        public float AlphaCutoff; // > 0: cut out below it (glTF MASK)
        // Game texture slots without a glTF role that engine shaders use (SSSMaskMap, LayerMaskMap, raw BaseColorMap,
        // DisplacementMap, NormalMap1) -> texture name; written as plain (linear) textures, listed in extras.maps.
        public readonly Dictionary<string, string> Maps = new Dictionary<string, string>();
        // (padnon1) Unity's _ST (scale u, v, offset u, v) of the colour and emission textures, written as KHR_texture_transform
        // (extensionsUsed only: a reader without it shows the raw UVs); null = none. The people's eyes: their rest cell of
        // the face atlas, so a plain glTF importer (Blender's) shows the rest face; PokeSim sets the same _ST itself.
        public float[] TextureTransform;

        public static MaterialMapping Default(MaterialData m)
        {
            m.Textures.TryGetValue("BaseColorMap", out var bc);
            m.Textures.TryGetValue("NormalMap", out var nm);
            return new MaterialMapping
            {
                BaseColorTexture = bc,
                NormalTexture = nm,
                // (the game's Transparent shader too: shells over eyes and bodies, Lurantis's eye highlight and cover, Glimmet's
                // crystal; its alpha types are Blend / BlendPreMultiAlpha / Add, never "Transparent", so 58 such materials on
                // 48 species were drawn solid, white lids over Lurantis's eyes, a grey dome over Glimmet's face)
                AlphaBlend = m.AlphaType != null && m.AlphaType.IndexOf("Transparent", StringComparison.OrdinalIgnoreCase) >= 0 || m.Shader == "Transparent",
                DoubleSided = m.Shader == "Unlit",
            };
        }
    }
}
