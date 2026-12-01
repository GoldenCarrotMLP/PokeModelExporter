using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using PokeModelExporter.Formats;
using PokeModelExporter.Model;

namespace PokeModelExporter.Scarlet
{
    // Reads a Trinity model (Scarlet/Violet) into ModelData.
    //   .trmdl  root: mesh files, skeleton file, material files
    //   .trmsh  mesh shapes: vertex layout (attribute, type, byte offset, stride), index type,
    //           index ranges per material
    //   .trmbf  vertex/index buffers, one entry per .trmsh shape
    //   .trskl  transform nodes (local scale / Euler XYZ radians / translation, parent, rig index)
    //   .trmtr  materials: shader, texture slots, parameters
    // Field numbers follow the declaration order in pkZukan/PokeDocs SV/Flatbuffers/model/*.fbs.
    // Vertex joint indices are rig indices: the node whose rig_idx matches.
    public static class TrinityModelReader
    {
        // read(path relative to the model folder) -> bytes, or null when missing.
        // locatorFiles: effect-locator skeletons to attach (paths relative to the model folder).
        // lod: which mesh file of the .trmdl (0 = full detail; see LodCount).
        // morphs: read the blend shapes too (people's faces: MeshData.Morphs), and leave a mesh's dense blend-shape streams
        // out of its vertices (without it they are read as more of the same attributes and the last shape wins: a person's
        // eyelashes and teeth stood in their demo_01 pose). Off for Pokemon, whose conversion stays as it was.
        public static ModelData Read(string trmdlName, Func<string, byte[]> read, bool shiny = false, int lod = 0,
            IEnumerable<string> locatorFiles = null, bool morphs = false)
        {
            var model = new ModelData { Name = Path.GetFileNameWithoutExtension(trmdlName) };
            var mdl = FbTable.Root(Require(read, trmdlName));

            // Static props (field_graphic/...) have no skeleton table at all.
            var skeletonRef = mdl.Table(2);
            var skeleton = skeletonRef.IsNull ? null : skeletonRef.String(0);
            if (skeleton != null) ReadSkeleton(FbTable.Root(Require(read, skeleton)), model);
            if (locatorFiles != null)
                foreach (var file in locatorFiles)
                {
                    var data = read(file);
                    if (data != null) ReadLocators(FbTable.Root(data), model, LocatorSetName(file));
                }

            // Materials: the shiny variant is a sibling file named *_rare.trmtr.
            var materialFiles = mdl.Vector(3);
            for (int i = 0; i < materialFiles.Length; i++)
            {
                string file = materialFiles.String(i);
                if (shiny)
                {
                    string rare = Path.GetFileNameWithoutExtension(file) + "_rare.trmtr";
                    if (read(rare) != null) file = rare;
                }
                var data = read(file);
                if (data != null) ReadMaterials(FbTable.Root(data), model);
            }

            // Meshes: the first entry is the full-detail one; the rest are LODs.
            var meshes = mdl.Vector(1);
            if (lod >= 0 && lod < meshes.Length)
            {
                string trmsh = meshes.Table(lod).String(0);
                if (lod > 0) model.Name += "_lod" + lod;
                var msh = FbTable.Root(Require(read, trmsh));
                var mbf = FbTable.Root(Require(read, msh.String(2)));
                ReadMeshes(msh, mbf, model, morphs);
            }
            return model;
        }

        // The skeleton alone (the nodes of the model's .trskl), for comparing rigs without reading meshes.
        public static ModelData ReadSkeletonOnly(string trmdlName, Func<string, byte[]> read)
        {
            var model = new ModelData { Name = Path.GetFileNameWithoutExtension(trmdlName) };
            var data = read(trmdlName);
            if (data == null) return model;
            var skeletonRef = FbTable.Root(data).Table(2);
            var skeleton = skeletonRef.IsNull ? null : skeletonRef.String(0);
            var skl = skeleton != null ? read(skeleton) : null;
            if (skl != null) ReadSkeleton(FbTable.Root(skl), model);
            return model;
        }

        public static int LodCount(byte[] trmdl) => FbTable.Root(trmdl).Vector(1).Length;

        static byte[] Require(Func<string, byte[]> read, string name) =>
            read(name) ?? throw new FileNotFoundException("Missing model file " + name);

        // ---- Skeleton ----

        static void ReadSkeleton(FbTable skl, ModelData model)
        {
            var nodes = skl.Vector(1);
            var bones = skl.Vector(2); // per rig index: segment scale compensate (PokeDocs: "inherit_position"), skinning flag, inverse bind matrix
            for (int i = 0; i < nodes.Length; i++)
            {
                var n = nodes.Table(i);
                var t = n.Table(1);
                var scale = Vec3(t, 0, Vector3.One);
                var euler = Vec3(t, 1, Vector3.Zero);
                var translate = Vec3(t, 2, Vector3.Zero);
                int rig = n.I32(5, -1);
                model.Nodes.Add(new NodeData
                {
                    Name = n.String(0),
                    Parent = n.I32(4, -1),
                    SkinIndex = rig,
                    Translation = translate,
                    Rotation = EulerXyz(euler),
                    Scale = scale,
                    ScaleCompensate = rig >= 0 && rig < bones.Length && bones.Table(rig).U8(0) != 0,
                });
            }
        }

        // An effect-locator skeleton (.trskl under locators/): named points like eff_mouth01 whose
        // effect_node field names the main-skeleton bone they ride on; transforms are local to it.
        static void ReadLocators(FbTable skl, ModelData model, string set)
        {
            var nodes = skl.Vector(1);
            int first = model.Nodes.Count;
            for (int i = 0; i < nodes.Length; i++)
            {
                var n = nodes.Table(i);
                var t = n.Table(1);
                int localParent = n.I32(4, -1);
                string bone = n.String(6);
                int parent = localParent >= 0 && localParent < nodes.Length ? first + localParent
                    : bone != null ? model.Nodes.FindIndex(x => x.Name == bone && !x.IsLocator) : -1;
                model.Nodes.Add(new NodeData
                {
                    Name = n.String(0),
                    Parent = parent,
                    Translation = Vec3(t, 2, Vector3.Zero),
                    Rotation = EulerXyz(Vec3(t, 1, Vector3.Zero)),
                    Scale = Vec3(t, 0, Vector3.One),
                    IsLocator = true,
                    LocatorSet = set,
                });
            }
        }

        // "locators/pm0718_00_00_00000_eff.trskl" -> "00000"
        static string LocatorSetName(string file)
        {
            string name = Path.GetFileNameWithoutExtension(file);
            if (name.EndsWith("_eff")) name = name.Substring(0, name.Length - 4);
            int us = name.LastIndexOf('_');
            return us >= 0 ? name.Substring(us + 1) : name;
        }

        // Rotation applied X, then Y, then Z (intrinsic order of the reference Blender importer's Euler 'XYZ').
        static Quaternion EulerXyz(Vector3 e) =>
            Quaternion.CreateFromAxisAngle(Vector3.UnitZ, e.Z) *
            Quaternion.CreateFromAxisAngle(Vector3.UnitY, e.Y) *
            Quaternion.CreateFromAxisAngle(Vector3.UnitX, e.X);

        static Vector3 Vec3(FbTable table, int field, Vector3 fallback)
        {
            int p = table.InlineStruct(field);
            if (p == 0) return fallback;
            var b = table.Buffer;
            return new Vector3(BitConverter.ToSingle(b, p), BitConverter.ToSingle(b, p + 4), BitConverter.ToSingle(b, p + 8));
        }

        // ---- Materials ----

        // (z54) The materials' integer parameters (the trmtr's list 9: name + int; an absent value is the schema's 0) into
        // MaterialData.Ints. Effect models' shader (Effect) combines its three colour textures and its BaseColor / layer colour by
        // them (Texture1ColorOp / Texture2ColorOp 0 multiply, 1 add, 2 subtract; ColorProcess 0 BaseColor, 1 x BaseColor, 2 lerp
        // from BaseColorLayer1 to BaseColor, 3 x BaseColor + layer; TextureNColorChannel / AlphaChannel / AlphaOp / AlphaProcess),
        // read from Violet's own program for Withdraw's shell (GPU capture z54).
        // uvIndices (svm2, Pokemon): only the UV-set choices (UVIndexLayer5, UVIndexLayerMask, UVIndexAO...: -999 / absent = the
        // first set, n = TEXCOORD_n), into MaterialData.Floats, so they reach Unity's cooked models too (Floats are cooked, Ints not).
        public static void ReadIntParameters(string trmdlName, Func<string, byte[]> read, ModelData model, bool uvIndices = false)
        {
            var mdl = FbTable.Root(Require(read, trmdlName));
            var materialFiles = mdl.Vector(3);
            for (int i = 0; i < materialFiles.Length; i++)
            {
                var data = read(materialFiles.String(i));
                if (data == null) continue;
                var mats = FbTable.Root(data).Vector(1);
                for (int k = 0; k < mats.Length; k++)
                {
                    var m = mats.Table(k);
                    var mat = model.Materials.Find(x => x.Name == m.String(0));
                    if (mat == null) continue;
                    var ints = m.Vector(9);
                    for (int v = 0; v < ints.Length; v++)
                    {
                        var t = ints.Table(v);
                        string name = t.String(0);
                        if (string.IsNullOrEmpty(name)) continue;
                        if (!uvIndices) mat.Ints[name] = t.I32(1, 0);
                        else if (name.StartsWith("UVIndex", StringComparison.Ordinal)) mat.Floats[name] = t.I32(1, 0);
                    }
                }
            }
        }

        static void ReadMaterials(FbTable mtr, ModelData model)
        {
            var mats = mtr.Vector(1);
            for (int i = 0; i < mats.Length; i++)
            {
                var m = mats.Table(i);
                var mat = new MaterialData { Name = m.String(0), AlphaType = m.String(15) };

                var shaders = m.Vector(1);
                if (shaders.Length > 0)
                {
                    var shader = shaders.Table(0);
                    mat.Shader = shader.String(0);
                    var values = shader.Vector(1);
                    for (int v = 0; v < values.Length; v++)
                        mat.ShaderOptions[values.Table(v).String(0)] = values.Table(v).String(1);
                }
                var textures = m.Vector(2);
                var samplers = m.Vector(3);
                for (int t = 0; t < textures.Length; t++)
                {
                    var tex = textures.Table(t);
                    mat.Textures[tex.String(0)] = tex.String(1);
                    // Each texture names its sampler (texture_slot); SamplerState fields 9/10 are repeat_u / repeat_v.
                    int slot = (int)tex.U32(2);
                    if (slot < samplers.Length) mat.Wraps[tex.String(0)] = (samplers.Table(slot).U32(9), samplers.Table(slot).U32(10));
                }
                var floats = m.Vector(4);
                for (int f = 0; f < floats.Length; f++)
                    mat.Floats[floats.Table(f).String(0)] = floats.Table(f).F32(1);
                var colors = m.Vector(7);
                for (int c = 0; c < colors.Length; c++)
                {
                    var entry = colors.Table(c);
                    int p = entry.InlineStruct(1);
                    var b = entry.Buffer;
                    mat.Colors[entry.String(0)] = p == 0 ? Vector4.Zero : new Vector4(
                        BitConverter.ToSingle(b, p), BitConverter.ToSingle(b, p + 4), BitConverter.ToSingle(b, p + 8), BitConverter.ToSingle(b, p + 12));
                }
                // Later files (shiny) replace same-named materials.
                model.Materials.RemoveAll(x => x.Name == mat.Name);
                model.Materials.Add(mat);
            }
        }

        // ---- Meshes ----

        enum Attr { Position = 1, Normal = 2, Tangent = 3, Binormal = 4, Color = 5, TexCoord = 6, BlendIndices = 7, BlendWeights = 8 }

        static void ReadMeshes(FbTable msh, FbTable mbf, ModelData model, bool morphs = false)
        {
            var shapes = msh.Vector(1);
            var buffers = mbf.Vector(1);
            for (int s = 0; s < shapes.Length; s++)
            {
                var shape = shapes.Table(s);
                var buffer = buffers.Table(s);
                var mesh = new MeshData { Name = shape.String(0) ?? shape.String(12) ?? $"mesh{s}" };

                // Vertex streams: attributes[k] describes vertex_buffer[k].
                var streams = shape.Vector(3);
                var vertexBuffers = buffer.Vector(1);
                int vertexCount = -1;
                // Dense blend shapes (MeshShape field 11, PokeDocs "vis_shapes": index + name per shape) are streams of their
                // own after the mesh's (position + two half4 limits each, stride 28).
                var dense = shape.Vector(11);
                int baseStreams = morphs && !dense.IsNull && dense.Length > 0 && dense.Length < streams.Length ? streams.Length - dense.Length : streams.Length;
                for (int k = 0; k < baseStreams; k++)
                {
                    var stream = streams.Table(k);
                    var sizes = stream.Vector(1);
                    int stride = (int)sizes.Table(0).U32(0);
                    var bytes = vertexBuffers.Table(k).Vector(0).Bytes();
                    int count = bytes.Count / stride;
                    if (vertexCount < 0) vertexCount = count;
                    var accessors = stream.Vector(0);
                    for (int a = 0; a < accessors.Length; a++)
                        ReadAttribute(mesh, accessors.Table(a), bytes, stride, count);
                }

                // Indices, split into one list per material range.
                var indexBytes = buffer.Vector(0).Table(0).Vector(0).Bytes();
                int indexSize = 1 << (int)shape.U32(2); // 0 uint8, 1 uint16, 2 uint32
                var materials = shape.Vector(4);
                for (int m = 0; m < materials.Length; m++)
                {
                    var info = materials.Table(m);
                    int polyCount = (int)info.U32(0), polyOffset = (int)info.U32(1);
                    var indices = new int[polyCount];
                    for (int i = 0; i < polyCount; i++)
                    {
                        int at = indexBytes.Offset + (polyOffset + i) * indexSize;
                        indices[i] = indexSize == 1 ? indexBytes.Array[at]
                            : indexSize == 2 ? BitConverter.ToUInt16(indexBytes.Array, at)
                            : (int)BitConverter.ToUInt32(indexBytes.Array, at);
                    }
                    mesh.SubMeshes.Add(new SubMeshData { Material = info.String(3), Indices = indices });
                }
                if (morphs && mesh.Positions != null) ReadMorphs(shape, buffer, streams, vertexBuffers, baseStreams, mesh);
                model.Meshes.Add(mesh);
            }
        }

        // ---- Blend shapes (people's faces) ----
        // Two encodings (PokeDocs SV/Flatbuffers/model/trmsh.fbs, trmbf.fbs):
        //   dense: MeshShape.vis_shapes (field 11) names one extra vertex stream each, the shape's ABSOLUTE positions of every
        //          vertex ("eye_close_m2_eyelash_mesh_shape");
        //   sparse: MeshShape.morph_shape (field 14), groups of shapes over some vertices: data[0] the vertex indices (USER_ID,
        //          R_32_INT), data[k] shape k's position OFFSETS (+ two half4 limits), metadata names them by morph_index
        //          ("mouth_a_m1_face_mesh_shape"); their bytes in Buffer.morphs (trmbf field 2), one entry per group, one
        //          buffer per data entry.
        // The _m<n>_ in a name is the face region, as the clips' __blendShape tracks call it: m1 mouth, m2 the left eye (its
        // eyelash mesh sits at +X, the character's left), m3 the right eye, m4 the eyebrows. Kept as "region:shape".
        static readonly System.Text.RegularExpressions.Regex MorphName = new System.Text.RegularExpressions.Regex(@"^(.+)_m(\d+)_");

        public static string MorphRegion(int m) => m == 1 ? "mouth" : m == 2 ? "eye_l" : m == 3 ? "eye_r" : m == 4 ? "eyebrow" : "m" + m;

        static string MorphTargetName(string raw)
        {
            var match = MorphName.Match(raw ?? "");
            return match.Success ? MorphRegion(int.Parse(match.Groups[2].Value)) + ":" + match.Groups[1].Value : raw;
        }

        static void ReadMorphs(FbTable shape, FbTable buffer, FbVector streams, FbVector vertexBuffers, int baseStreams, MeshData mesh)
        {
            int count = mesh.Positions.Length;
            var targets = new List<MorphTargetData>();
            var dense = shape.Vector(11);
            for (int k = 0; !dense.IsNull && k < dense.Length && baseStreams + k < streams.Length; k++)
            {
                var stream = streams.Table(baseStreams + k);
                int stride = (int)stream.Vector(1).Table(0).U32(0);
                var bytes = vertexBuffers.Table(baseStreams + k).Vector(0).Bytes();
                if (stride <= 0 || bytes.Count / stride != count) continue;
                int offset = PositionOffset(stream.Vector(0), out uint type);
                if (offset < 0) continue;
                var indices = new List<int>();
                var deltas = new List<Vector3>();
                for (int v = 0; v < count; v++)
                {
                    var p = Decode(bytes.Array, bytes.Offset + v * stride + offset, type);
                    var d = new Vector3(p.X, p.Y, p.Z) - mesh.Positions[v];
                    if (d.LengthSquared() > 1e-14f) { indices.Add(v); deltas.Add(d); }
                }
                targets.Add(new MorphTargetData { Name = MorphTargetName(dense.Table(k).String(1)), Indices = indices.ToArray(), Deltas = deltas.ToArray() });
            }
            var groups = shape.Vector(14);
            var groupBuffers = buffer.Vector(2);
            for (int g = 0; !groups.IsNull && g < groups.Length && !groupBuffers.IsNull && g < groupBuffers.Length; g++)
            {
                var group = groups.Table(g);
                var data = group.Vector(0);
                var meta = group.Vector(1);
                var bufs = groupBuffers.Table(g).Vector(0);
                if (data.IsNull || data.Length < 2 || bufs.IsNull || bufs.Length < data.Length) continue;
                var ib = bufs.Table(0).Vector(0).Bytes();
                int n = ib.Count / 4;
                var idx = new int[n];
                bool inside = n > 0;
                for (int i = 0; i < n; i++)
                {
                    idx[i] = BitConverter.ToInt32(ib.Array, ib.Offset + 4 * i);
                    if (idx[i] >= count) inside = false; // (-1: an unused slot, left out when written)
                }
                if (!inside) continue;
                for (int m = 0; !meta.IsNull && m < meta.Length; m++)
                {
                    var entry = meta.Table(m);
                    int at = (int)entry.U32(0);
                    if (at <= 0 || at >= data.Length) continue;
                    var accessors = data.Table(at);
                    int stride = (int)accessors.Vector(1).Table(0).U32(0);
                    var bytes = bufs.Table(at).Vector(0).Bytes();
                    int offset = PositionOffset(accessors.Vector(0), out uint type);
                    if (offset < 0 || stride <= 0 || bytes.Count / stride != n) continue;
                    var deltas = new Vector3[n];
                    for (int i = 0; i < n; i++)
                    {
                        var p = Decode(bytes.Array, bytes.Offset + i * stride + offset, type);
                        deltas[i] = new Vector3(p.X, p.Y, p.Z);
                    }
                    targets.Add(new MorphTargetData { Name = MorphTargetName(entry.String(1)), Indices = (int[])idx.Clone(), Deltas = deltas });
                }
            }
            if (targets.Count > 0) mesh.Morphs = targets;
        }

        // The POSITION accessor among a stream's (VertexAccessor / MorphAccessor: attribute 1 in field 1; type field 3; offset field 4).
        static int PositionOffset(FbVector accessors, out uint type)
        {
            type = 0;
            for (int a = 0; !accessors.IsNull && a < accessors.Length; a++)
            {
                var acc = accessors.Table(a);
                if (acc.U32(1) != 1) continue;
                type = acc.U32(3);
                return (int)acc.U32(4);
            }
            return -1;
        }

        static void ReadAttribute(MeshData mesh, FbTable accessor, ArraySegment<byte> data, int stride, int count)
        {
            var attr = (Attr)accessor.U32(1);
            int layer = (int)accessor.U32(2);
            uint type = accessor.U32(3);
            int offset = (int)accessor.U32(4);
            var values = new Vector4[count];
            for (int v = 0; v < count; v++)
                values[v] = Decode(data.Array, data.Offset + v * stride + offset, type);

            switch (attr)
            {
                case Attr.Position: mesh.Positions = Map(values, x => new Vector3(x.X, x.Y, x.Z)); break;
                case Attr.Normal: mesh.Normals = Map(values, x => Vector3.Normalize(new Vector3(x.X, x.Y, x.Z))); break;
                case Attr.Tangent: mesh.Tangents = Map(values, x => new Vector4(Vector3.Normalize(new Vector3(x.X, x.Y, x.Z)), x.W >= 0 ? 1 : -1)); break;
                case Attr.Color: if (layer == 0) mesh.Colors = values; break;
                case Attr.TexCoord:
                    while (mesh.TexCoords.Count <= layer) mesh.TexCoords.Add(null);
                    // Trinity UVs have V pointing up (origin bottom-left); glTF's origin is top-left.
                    mesh.TexCoords[layer] = Map(values, x => new Vector2(x.X, 1 - x.Y));
                    break;
                case Attr.BlendIndices:
                    if (layer != 0) break;
                    mesh.Joints = new int[count * 4];
                    for (int v = 0; v < count; v++)
                    {
                        mesh.Joints[v * 4] = (int)values[v].X; mesh.Joints[v * 4 + 1] = (int)values[v].Y;
                        mesh.Joints[v * 4 + 2] = (int)values[v].Z; mesh.Joints[v * 4 + 3] = (int)values[v].W;
                    }
                    break;
                case Attr.BlendWeights:
                    if (layer != 0) break;
                    mesh.Weights = new float[count * 4];
                    for (int v = 0; v < count; v++)
                    {
                        var w = values[v];
                        float sum = w.X + w.Y + w.Z + w.W;
                        if (sum > 0) w /= sum;
                        mesh.Weights[v * 4] = w.X; mesh.Weights[v * 4 + 1] = w.Y;
                        mesh.Weights[v * 4 + 2] = w.Z; mesh.Weights[v * 4 + 3] = w.W;
                    }
                    break;
            }
        }

        static T[] Map<T>(Vector4[] values, Func<Vector4, T> f)
        {
            var result = new T[values.Length];
            for (int i = 0; i < values.Length; i++) result[i] = f(values[i]);
            return result;
        }

        // Type values from trmsh.fbs.
        static Vector4 Decode(byte[] b, int p, uint type)
        {
            switch (type)
            {
                case 20: return new Vector4(b[p], b[p + 1], b[p + 2], b[p + 3]) / 255f;          // RGBA_8_UNORM
                case 22: return new Vector4(b[p], b[p + 1], b[p + 2], b[p + 3]);                 // RGBA_8_UNSIGNED
                case 36: return new Vector4(BitConverter.ToUInt32(b, p), 0, 0, 0);               // R_32_UINT
                case 37: return new Vector4(BitConverter.ToInt32(b, p), 0, 0, 0);                // R_32_INT
                case 39: return new Vector4(BitConverter.ToUInt16(b, p), BitConverter.ToUInt16(b, p + 2),
                    BitConverter.ToUInt16(b, p + 4), BitConverter.ToUInt16(b, p + 6)) / 65535f;  // RGBA_16_UNORM
                case 43: return new Vector4(Half(b, p), Half(b, p + 2), Half(b, p + 4), Half(b, p + 6)); // RGBA_16_FLOAT
                case 48: return new Vector4(BitConverter.ToSingle(b, p), BitConverter.ToSingle(b, p + 4), 0, 0); // RG_32_FLOAT
                case 51: return new Vector4(BitConverter.ToSingle(b, p), BitConverter.ToSingle(b, p + 4),
                    BitConverter.ToSingle(b, p + 8), 0);                                         // RGB_32_FLOAT
                case 54: return new Vector4(BitConverter.ToSingle(b, p), BitConverter.ToSingle(b, p + 4),
                    BitConverter.ToSingle(b, p + 8), BitConverter.ToSingle(b, p + 12));          // RGBA_32_FLOAT
                default: throw new NotSupportedException($"Vertex type {type}");
            }
        }

        // IEEE 754 half -> float (System.Half isn't in .NET Standard 2.1).
        static float Half(byte[] b, int p)
        {
            int h = BitConverter.ToUInt16(b, p);
            int sign = (h >> 15) & 1, exp = (h >> 10) & 0x1F, mant = h & 0x3FF;
            float v = exp == 0 ? mant / 1024f * (float)Math.Pow(2, -14)
                : exp == 31 ? (mant == 0 ? float.PositiveInfinity : float.NaN)
                : (1 + mant / 1024f) * (float)Math.Pow(2, exp - 15);
            return sign == 1 ? -v : v;
        }
    }
}
