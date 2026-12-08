using System;
using System.Collections.Generic;
using System.Numerics;
using PokeModelExporter.Formats;
using PokeModelExporter.Model;

namespace PokeModelExporter.Sword
{
    // Sword/Shield's model file (.gfbmdl, FlatBuffers) into ModelData, read by field index from the pkZukan/PokeDocs
    // SWSH/Flatbuffers/Model schemas (gfbmdl.fbs, Mesh.fbs, Material.fbs, Rig.fbs):
    //   GFBMDL { version, boundingBox, textureFiles: [string] (2), vertexShaders, geometryShaders, fragmentShaders,
    //            materials: [Material] (6), mesh: [Mesh] (7), shapes: [Shape] (8), skeleton: [Bone] (9), ... }
    //   Mesh   { boneID (the node the mesh hangs on: <model>_BodySkin), shapeID, box, sort_priority }
    //   Shape  { polygons: [Polygon { materialId, tris: [u16] }], attributes: [VertexAttribute { type, format, count }],
    //            vertices: [u8] }: one interleaved buffer, the attributes in list order.
    // Measured on the owner's files (Charizard's G-Max, Eternamax, Pikachu, Snorlax): position float x3, normal half x4,
    // attribute 2 (PokeDocs: "binormal") half x4 = the tangent (xyz + handedness), uv float x2, two colours ubyte x4,
    // joint indices ubyte x4, weights "fixed point" x4 = unsigned bytes / 255 (they sum to 255). Joint indices count the
    // skinning bones in order: the bones whose is_skin (field 10) is 1, which leaves out the transforms (the root, Origin)
    // and the effect points and mesh nodes (SkinPalette; checked by how near each vertex lies to its heaviest bone).
    // Positions in centimetres like the bones: everything is scaled to metres (x 0.01) here.
    public static class SwshModelReader
    {
        public const float Unit = 0.01f;

        // Attribute types (Mesh.fbs, glTF-like names): what each one is in the files.
        const int Position = 0, Normal = 1, Tangent = 2, TexCoord0 = 3, Color0 = 7, Joints = 11, Weights = 12;

        public sealed class Material
        {
            public string Name, Shader;
            public int Blend, Cull = 1, Pass;            // Material.fbs: blend_mode (0 none, 1 alpha, 2 add...), cull_mode (0 none, 1 back, 2 front), sort_priority
            public bool DepthWrite = true;
            public readonly Dictionary<string, (string File, int WrapU, int WrapV)> Textures = new Dictionary<string, (string, int, int)>(); // sampler -> texture
            public readonly Dictionary<string, bool> Flags = new Dictionary<string, bool>();
            public readonly Dictionary<string, float> Values = new Dictionary<string, float>();
            public readonly Dictionary<string, Vector3> Colors = new Dictionary<string, Vector3>();
            public readonly Dictionary<string, float> Static = new Dictionary<string, float>(); // StaticParam's flags (0 / 1) and values

            public bool Flag(string name) => Flags.TryGetValue(name, out var f) && f;
            public float Value(string name, float fallback) => Values.TryGetValue(name, out var v) ? v : fallback;
            public float StaticValue(string name, float fallback) => Static.TryGetValue(name, out var v) ? v : fallback;
            public string Texture(string sampler) => Textures.TryGetValue(sampler, out var t) && t.File != "dummy_col" ? t.File : null;
        }

        public sealed class Result
        {
            public ModelData Model;
            public readonly List<Material> Materials = new List<Material>();
            public Vector3 BoxMin, BoxMax; // metres
        }

        public static Result Read(byte[] gfbmdl, string name, int palette = 0)
        {
            var root = FbTable.Root(gfbmdl);
            var result = new Result { Model = new ModelData { Name = name } };
            var model = result.Model;

            // ---- Skeleton (cm -> m), skinning bones numbered in order ----
            var bones = SwshReaders.ReadBones(gfbmdl);
            var skeleton = SwshReaders.Skeleton(name, bones);
            int skinIndex = 0;
            for (int i = 0; i < bones.Count; i++)
            {
                var n = skeleton.Nodes[i];
                n.Translation *= Unit;
                if (palette == 2) n.SkinIndex = i;
                else if (bones[i].Skin && (palette == 1 || bones[i].Type == 1)) n.SkinIndex = skinIndex++;
                // Effect points (EffMouth01, EffWideUse01...): named points the sequences hang particles on.
                if (bones[i].Type == 0 && bones[i].Name.StartsWith("Eff", StringComparison.Ordinal)) { n.IsLocator = true; n.LocatorSet = "swsh"; }
                model.Nodes.Add(n);
            }

            // ---- Box ----
            int box = root.InlineStruct(1);
            if (box != 0)
            {
                var b = root.Buffer;
                result.BoxMin = new Vector3(BitConverter.ToSingle(b, box), BitConverter.ToSingle(b, box + 4), BitConverter.ToSingle(b, box + 8)) * Unit;
                result.BoxMax = new Vector3(BitConverter.ToSingle(b, box + 12), BitConverter.ToSingle(b, box + 16), BitConverter.ToSingle(b, box + 20)) * Unit;
            }

            // ---- Materials ----
            var files = root.Vector(2);
            var mats = root.Vector(6);
            for (int i = 0; i < mats.Length; i++)
            {
                var m = mats.Table(i);
                var mat = new Material
                {
                    Name = m.String(0) ?? ("material" + i),
                    Shader = m.String(1),
                    Pass = (int)m.U32(2),
                    DepthWrite = m.U8(3) != 0,
                    Blend = (int)m.U32(6),
                    Cull = (int)m.U32(7),
                };
                var tex = m.Vector(11);
                for (int k = 0; k < tex.Length; k++)
                {
                    var t = tex.Table(k);
                    int index = (int)t.U32(1);
                    if (index < 0 || index >= files.Length) continue;
                    var st = t.Table(2);
                    mat.Textures[Canonical(t.String(0)) ?? k.ToString()] = (files.String(index), st.IsNull ? 0 : (int)st.U32(1), st.IsNull ? 0 : (int)st.U32(2));
                }
                // (lgpe1) Let's Go's people's CharaEyeShader always draws its iris layer (L1ColTex) under the eye atlas's holes: it
                // has no flag for it (CharaDefaultShader's L1UseColTex); Sword/Shield's eyes name no L1ColTex.
                for (int k = 0; k < tex.Length; k++)
                    if (mat.Shader == "CharaEyeShader" && tex.Table(k).String(0) == "L1ColTex") mat.Flags["Layer1Enable"] = true;
                var flags = m.Vector(12);
                for (int k = 0; k < flags.Length; k++) { var f = flags.Table(k); if (Canonical(f.String(0)) is string fn) mat.Flags[fn] = f.Bool(1); }
                var values = m.Vector(13);
                for (int k = 0; k < values.Length; k++) { var v = values.Table(k); if (Canonical(v.String(0)) is string vn) mat.Values[vn] = v.F32(1); }
                var colors = m.Vector(14);
                for (int k = 0; k < colors.Length; k++)
                {
                    var c = colors.Table(k);
                    int p = c.InlineStruct(1);
                    if (c.String(0) is string cn && p != 0)
                        mat.Colors[cn] = new Vector3(BitConverter.ToSingle(c.Buffer, p), BitConverter.ToSingle(c.Buffer, p + 4), BitConverter.ToSingle(c.Buffer, p + 8));
                }
                var sp = m.Table(20);
                if (!sp.IsNull)
                {
                    var uf = sp.Vector(0);
                    for (int k = 0; k < uf.Length; k++) if (uf.Table(k).String(0) is string un) mat.Static[un] = uf.Table(k).Bool(1) ? 1 : 0;
                    var uv = sp.Vector(1);
                    for (int k = 0; k < uv.Length; k++) if (uv.Table(k).String(0) is string un) mat.Static[un] = uv.Table(k).F32(1);
                }
                result.Materials.Add(mat);
            }

            // ---- Meshes ----
            var meshes = root.Vector(7);
            var shapes = root.Vector(8);
            for (int i = 0; i < meshes.Length; i++)
            {
                var me = meshes.Table(i);
                int shapeId = (int)me.U32(1), boneId = (int)me.U32(0);
                if (shapeId < 0 || shapeId >= shapes.Length) continue;
                string meshName = boneId >= 0 && boneId < bones.Count ? bones[boneId].Name : name + "_mesh" + i;
                var mesh = ReadShape(shapes.Table(shapeId), meshName, result.Materials);
                if (mesh != null) model.Meshes.Add(mesh);
            }

            // ---- Materials as ModelData's (names only; SwshMaterials fills textures and parameters) ----
            foreach (var mat in result.Materials) model.Materials.Add(new MaterialData { Name = mat.Name, Shader = mat.Shader });
            return result;
        }

        // (lgpe1) Let's Go's people's CharaDefaultShader names its colour map, its layer and its UV transform its own way
        // (L0ColTex, L0UseColTex, L0UVTranslateU, L0UVBaseU...): read under Sword/Shield's names, so the bake and the faces take
        // them as they are. No Sword/Shield file uses these names (its Pokemon and people: Col0Tex, ColorUVTranslateU...).
        public static string Canonical(string name)
        {
            switch (name)
            {
                case "L0ColTex": return "Col0Tex";
                case "L1ColTex": return "LyCol0Tex";
                case "L0UseColTex": return "useColorTex";
                case "L1UseColTex": return "Layer1Enable";
                case "L0UVScaleU": return "ColorUVScaleU";
                case "L0UVScaleV": return "ColorUVScaleV";
                case "L0UVTranslateU": return "ColorUVTranslateU";
                case "L0UVTranslateV": return "ColorUVTranslateV";
                case "L0UVBaseU": return "ColorBaseU";
                case "L0UVBaseV": return "ColorBaseV";
                case "L1ScaleU": return "Layer1UVScaleU";
                case "L1ScaleV": return "Layer1UVScaleV";
                case "L1UVTranslateU": return "Layer1UVTranslateU";
                case "L1UVTranslateV": return "Layer1UVTranslateV";
                case "L1UVBaseU": return "Layer1BaseU";
                case "L1UVBaseV": return "Layer1BaseV";
            }
            return name;
        }

        static MeshData ReadShape(FbTable shape, string name, List<Material> materials)
        {
            var attrs = shape.Vector(1);
            var data = shape.Vector(2);
            if (attrs.IsNull || data.IsNull || attrs.Length == 0) return null;
            var layout = new List<(int Type, int Format, int Count, int Offset)>();
            int stride = 0;
            for (int a = 0; a < attrs.Length; a++)
            {
                var at = attrs.Table(a);
                int type = at.U8(0), format = at.U8(1), count = (int)at.U32(2);
                layout.Add((type, format, count, stride));
                stride += Size(format) * count;
            }
            if (stride == 0) return null;
            var buf = data.Buffer;
            int start = data.Bytes().Offset;
            int vertices = data.Length / stride;
            var mesh = new MeshData { Name = name };
            var colorLayer = 0;
            foreach (var (type, format, count, offset) in layout)
            {
                float Get(int v, int c) => Component(buf, start + v * stride + offset + c * Size(format), format);
                switch (type)
                {
                    case Position:
                        mesh.Positions = new Vector3[vertices];
                        for (int v = 0; v < vertices; v++) mesh.Positions[v] = new Vector3(Get(v, 0), Get(v, 1), Get(v, 2)) * Unit;
                        break;
                    case Normal:
                        mesh.Normals = new Vector3[vertices];
                        for (int v = 0; v < vertices; v++) mesh.Normals[v] = SafeNormalize(new Vector3(Get(v, 0), Get(v, 1), Get(v, 2)));
                        break;
                    case Tangent:
                        mesh.Tangents = new Vector4[vertices];
                        for (int v = 0; v < vertices; v++)
                            mesh.Tangents[v] = new Vector4(SafeNormalize(new Vector3(Get(v, 0), Get(v, 1), Get(v, 2))), count > 3 && Get(v, 3) < 0 ? -1 : 1);
                        break;
                    case int t when t >= TexCoord0 && t < TexCoord0 + 4:
                    {
                        int layer = t - TexCoord0;
                        while (mesh.TexCoords.Count <= layer) mesh.TexCoords.Add(null);
                        var uv = new Vector2[vertices];
                        for (int v = 0; v < vertices; v++) uv[v] = new Vector2(Get(v, 0), 1 - Get(v, 1)); // (as the Trinity reader: v down)
                        mesh.TexCoords[layer] = uv;
                        break;
                    }
                    case int t when t >= Color0 && t < Color0 + 4:
                        if (colorLayer++ > 0) break; // (the second colour has no use here)
                        mesh.Colors = new Vector4[vertices];
                        for (int v = 0; v < vertices; v++) mesh.Colors[v] = new Vector4(Get(v, 0), Get(v, 1), Get(v, 2), count > 3 ? Get(v, 3) : 1);
                        break;
                    case Joints:
                        mesh.Joints = new int[vertices * 4];
                        for (int v = 0; v < vertices; v++)
                            for (int c = 0; c < 4; c++) mesh.Joints[v * 4 + c] = c < count ? (int)Math.Round(Raw(buf, start + v * stride + offset + c * Size(format), format)) : 0;
                        break;
                    case Weights:
                        mesh.Weights = new float[vertices * 4];
                        for (int v = 0; v < vertices; v++)
                        {
                            float sum = 0;
                            for (int c = 0; c < 4 && c < count; c++) sum += mesh.Weights[v * 4 + c] = Get(v, c);
                            if (sum > 1e-6f) for (int c = 0; c < 4; c++) mesh.Weights[v * 4 + c] /= sum;
                            else mesh.Weights[v * 4] = 1;
                        }
                        break;
                }
            }
            if (mesh.Positions == null) return null;
            if (mesh.Joints != null && mesh.Weights == null)
            {
                mesh.Weights = new float[vertices * 4];
                for (int v = 0; v < vertices; v++) mesh.Weights[v * 4] = 1;
            }
            var polys = shape.Vector(0);
            for (int p = 0; p < polys.Length; p++)
            {
                var poly = polys.Table(p);
                var tris = poly.Vector(1);
                int mat = (int)poly.U32(0);
                var indices = new int[tris.Length - tris.Length % 3];
                for (int k = 0; k < indices.Length; k++) indices[k] = tris.U16(k);
                mesh.SubMeshes.Add(new SubMeshData { Material = mat >= 0 && mat < materials.Count ? materials[mat].Name : null, Indices = indices });
            }
            return mesh;
        }

        static Vector3 SafeNormalize(Vector3 v) => v.LengthSquared() > 1e-12f ? Vector3.Normalize(v) : Vector3.UnitY;

        // DataType (Mesh.fbs): 0 float, 1 half, 2 byte, 3 ubyte, 4 short, 5 ushort, 6 int, 7 uint, 8 "fixed point" (a byte).
        static int Size(int format) => format switch { 0 => 4, 1 => 2, 2 => 1, 3 => 1, 4 => 2, 5 => 2, 6 => 4, 7 => 4, 8 => 1, _ => 4 };

        // Normalized: bytes and shorts to 0..1 / -1..1 (colours, weights), floats as they are.
        static float Component(byte[] b, int p, int format) => format switch
        {
            0 => BitConverter.ToSingle(b, p),
            1 => HalfToFloat(BitConverter.ToUInt16(b, p)),
            2 => Math.Max(-1, (sbyte)b[p] / 127f),
            3 => b[p] / 255f,
            4 => Math.Max(-1, BitConverter.ToInt16(b, p) / 32767f),
            5 => BitConverter.ToUInt16(b, p) / 65535f,
            6 => BitConverter.ToInt32(b, p),
            7 => BitConverter.ToUInt32(b, p),
            8 => b[p] / 255f,
            _ => 0,
        };

        // Not normalized (indices).
        static float Raw(byte[] b, int p, int format) => format switch
        {
            0 => BitConverter.ToSingle(b, p),
            1 => HalfToFloat(BitConverter.ToUInt16(b, p)),
            2 => (sbyte)b[p],
            4 => BitConverter.ToInt16(b, p),
            5 => BitConverter.ToUInt16(b, p),
            6 => BitConverter.ToInt32(b, p),
            7 => BitConverter.ToUInt32(b, p),
            _ => b[p],
        };

        public static float HalfToFloat(ushort h)
        {
            int sign = h >> 15, exp = (h >> 10) & 0x1F, mant = h & 0x3FF;
            float v = exp == 0 ? mant / 1024f * (1f / 16384f)
                : exp == 31 ? (mant == 0 ? float.PositiveInfinity : float.NaN)
                : (1 + mant / 1024f) * (float)Math.Pow(2, exp - 15);
            return sign != 0 ? -v : v;
        }

        // How well the joint numbering fits: the mean distance (m) from each fully-bound vertex (one weight >= 0.95) to its
        // bone's rest position, numbering the skinning bones as Read does. For checks (swsh-gfbmdl).
        public static float SkinFit(ModelData model)
        {
            var world = Export.GlbWriter.WorldMatrices(model);
            var bySkin = new Dictionary<int, Vector3>();
            for (int i = 0; i < model.Nodes.Count; i++) if (model.Nodes[i].SkinIndex >= 0) bySkin[model.Nodes[i].SkinIndex] = world[i].Translation;
            double sum = 0; int n = 0;
            foreach (var mesh in model.Meshes)
            {
                if (mesh.Joints == null) continue;
                for (int v = 0; v < mesh.Positions.Length; v++)
                {
                    if (mesh.Weights[v * 4] < 0.95f || !bySkin.TryGetValue(mesh.Joints[v * 4], out var p)) continue;
                    sum += Vector3.Distance(p, mesh.Positions[v]); n++;
                }
            }
            return n == 0 ? -1 : (float)(sum / n);
        }
    }
}
