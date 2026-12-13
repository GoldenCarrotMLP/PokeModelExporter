using System;
using System.Collections.Generic;
using System.Numerics;
using PokeModelExporter.Formats;

namespace PokeModelExporter.Masters
{
    // Pokemon Masters EX's LMD (mtr1 2026-12-13; Docs/masters-research.md "LMD"): a FlatBuffers buffer with the file identifier
    // "LMD0" (bytes 4-7), version "0.03" in every file read. Our own reading of the files (no schema is public; Turk645's
    // Blender importer agrees on the mesh layout but has no animation, and nothing of it is copied here). Models and motions
    // are both LMDs:
    //   root: 0 header { 0 version, 1 [string] kinds present }, 1 an empty table, 2 data with one slot per kind, fixed by
    //   kind: 0 bones, 1 materials and textures, 2 meshes, 3 animations (a motion file fills slot 3 only).
    //   bone { 0 name, 1 inline 4x4 float matrix (the LOCAL bind transform, row-major with the translation in floats 12-14:
    //     System.Numerics' layout as it is), 2 parent name ("" at the root), 3 [string] children, 4 kind (0 plain node, 1 mesh
    //     node G_*, 2 joint) }.
    //   material { 0 name, 1 vec3, 2-4 vec3s, 6 uint, 7 [string] texture names }, texture { 0 name, 1 authoring image, 2 UV
    //     set, 3 vec2, 4 vec2, 7 uint }: the textures bound at runtime are the .material file's (MastersActor), not these.
    //   mesh { 0 node name, 1 "<node>`<material>", 2 group or "", 3 [string] its one material, 4 4x4 matrix (identity), 5
    //     [string] joint palette, 6 [4x4] inverse bind matrices, 7 / 8 vec3 bounds, 9 index count, 10 index size (1 or 2),
    //     11 index blob, 12 [{attribute, components, offset, format}] layout, 13 vertex count, 14 stride, 15 vertex blob }.
    //     A blob is a [ubyte] vector whose first 1, 2 or 4 bytes (by the payload's size: up to 255, up to 65,535, more) hold
    //     the payload's byte length; the vector runs a few bytes past it. Triangle lists, counter-clockwise fronts (glTF's).
    //     Attributes: 0 position, 1 normal, 2 colour, 3-6 UV0-3, 15 joints (into the palette), 16 weights, 17-19 colours 1-3.
    //     Formats: 0 float32, 6 uint8, 7 float16, 11 unorm16, 13 unorm8, 14 snorm 10:10:10:2.
    //   animation { 0 duration (s), 1 kind (3: a UV clip), 2 name, 3 fps, 4 [track] }; track { 0 target (a node, "uv0",
    //     "_CameraLocator"), 1 duration, 2 target kind (1 node, 3 UV), 3 channel mask, 4 channels }; channels: four tables
    //     { 0 [float] times, 1 values }: 0 a per-key uint (1, 2, 3, 7; meaning unknown, not used), 1 scale vec3, 2 rotation
    //     quaternion (x, y, z, w), 3 translation vec3. Times are normalised (0 to 1 of the duration); values are local, in the
    //     bind matrices' space.
    public sealed class Lmd
    {
        public string Version;
        public string[] Kinds = Array.Empty<string>();
        public readonly List<Bone> Bones = new List<Bone>();
        public readonly List<Material> Materials = new List<Material>();
        public readonly List<TextureRef> Textures = new List<TextureRef>();
        public readonly List<Mesh> Meshes = new List<Mesh>();
        public readonly List<Clip> Clips = new List<Clip>();
        public readonly List<string> Notes = new List<string>();

        public sealed class Bone
        {
            public string Name, Parent;
            public Matrix4x4 Local;
            public int Kind; // 0 a plain node, 1 a mesh node, 2 a joint
        }

        public sealed class Material
        {
            public string Name;
            public string[] Textures = Array.Empty<string>();
        }

        public sealed class TextureRef
        {
            public string Name, Image, UvSet;
        }

        public sealed class Element
        {
            public int Attribute, Components, Offset, Format;
        }

        public sealed class Mesh
        {
            public string Node, Id, Group, Material;
            public string[] Palette = Array.Empty<string>();
            public Matrix4x4[] InverseBind = Array.Empty<Matrix4x4>();
            public Vector3 Min, Max;
            public int VertexCount, Stride;
            public Element[] Layout = Array.Empty<Element>();
            public int[] Indices;
            public Vector3[] Positions, Normals;
            public readonly List<Vector2[]> Uvs = new List<Vector2[]>();
            public Vector4[] Colors;
            public int[] Joints;    // 4 per vertex, into Palette
            public float[] Weights; // 4 per vertex
        }

        public sealed class Clip
        {
            public string Name;
            public float Duration, Fps;
            public int Kind; // 0 nodes, 3 a UV clip
            public readonly List<Track> Tracks = new List<Track>();
        }

        public sealed class Track
        {
            public string Target;
            public float Duration;
            public int TargetKind, Mask;
            public Channel Scale, Rotation, Translation;
        }

        // Keys: Times normalised (0 to 1 of the clip), Values Width floats per key.
        public sealed class Channel
        {
            public float[] Times = Array.Empty<float>();
            public float[] Values = Array.Empty<float>();
            public int Width;
            public int Count => Times.Length;
        }

        public static bool IsLmd(byte[] data) => data != null && data.Length >= 8 && data[4] == (byte)'L' && data[5] == (byte)'M' && data[6] == (byte)'D' && data[7] == (byte)'0';

        public static Lmd Read(byte[] data)
        {
            if (!IsLmd(data)) throw new InvalidOperationException("not an LMD file (no LMD0 identifier)");
            var lmd = new Lmd();
            var root = FbTable.Root(data);
            var header = root.Table(0);
            if (!header.IsNull)
            {
                lmd.Version = header.String(0);
                var kinds = header.Vector(1);
                if (!kinds.IsNull)
                {
                    lmd.Kinds = new string[kinds.Length];
                    for (int i = 0; i < kinds.Length; i++) lmd.Kinds[i] = kinds.String(i);
                }
            }
            var slots = root.Table(2);
            if (slots.IsNull) return lmd;
            var bones = slots.Table(0);
            if (!bones.IsNull) ReadBones(bones, lmd);
            var materials = slots.Table(1);
            if (!materials.IsNull) ReadMaterials(materials, lmd);
            var meshes = slots.Table(2);
            if (!meshes.IsNull) ReadMeshes(meshes, lmd);
            var clips = slots.Table(3);
            if (!clips.IsNull) ReadClips(clips, lmd);
            return lmd;
        }

        static Matrix4x4 MatrixAt(byte[] d, int at) => new Matrix4x4(
            F(d, at), F(d, at + 4), F(d, at + 8), F(d, at + 12),
            F(d, at + 16), F(d, at + 20), F(d, at + 24), F(d, at + 28),
            F(d, at + 32), F(d, at + 36), F(d, at + 40), F(d, at + 44),
            F(d, at + 48), F(d, at + 52), F(d, at + 56), F(d, at + 60));

        static float F(byte[] d, int at) => BitConverter.ToSingle(d, at);

        static Vector3 Vec3(FbTable t, int field)
        {
            int p = t.InlineStruct(field);
            var d = t.Buffer;
            return p == 0 ? Vector3.Zero : new Vector3(F(d, p), F(d, p + 4), F(d, p + 8));
        }

        static string[] Strings(FbVector v)
        {
            if (v.IsNull) return Array.Empty<string>();
            var s = new string[v.Length];
            for (int i = 0; i < v.Length; i++) s[i] = v.String(i);
            return s;
        }

        static void ReadBones(FbTable set, Lmd lmd)
        {
            var list = set.Vector(0);
            for (int i = 0; !list.IsNull && i < list.Length; i++)
            {
                var b = list.Table(i);
                int m = b.InlineStruct(1);
                lmd.Bones.Add(new Bone
                {
                    Name = b.String(0) ?? "",
                    Local = m != 0 ? MatrixAt(b.Buffer, m) : Matrix4x4.Identity,
                    Parent = b.String(2) ?? "",
                    Kind = (int)b.U32(4),
                });
            }
        }

        static void ReadMaterials(FbTable set, Lmd lmd)
        {
            var materials = set.Vector(0);
            for (int i = 0; !materials.IsNull && i < materials.Length; i++)
            {
                var m = materials.Table(i);
                lmd.Materials.Add(new Material { Name = m.String(0) ?? "", Textures = Strings(m.Vector(7)) });
            }
            var textures = set.Vector(1);
            for (int i = 0; !textures.IsNull && i < textures.Length; i++)
            {
                var t = textures.Table(i);
                lmd.Textures.Add(new TextureRef { Name = t.String(0), Image = t.String(1), UvSet = t.String(2) });
            }
        }

        // A blob's payload: the [ubyte] vector after its length prefix, 1, 2 or 4 bytes by the PAYLOAD's size (up to 255, up
        // to 65,535, more), the vector a few bytes longer than prefix + payload (Jasmine's 252-byte index blob sits in a
        // 256-byte vector behind a 1-byte prefix). The payload's size is known from the mesh's counts: the prefix must say it.
        static ArraySegment<byte> Blob(FbVector v, int expected, string what)
        {
            if (v.IsNull) return default;
            var all = v.Bytes();
            int first = expected <= 0xFF ? 1 : expected <= 0xFFFF ? 2 : 4;
            foreach (int width in new[] { first, 1, 2, 4 })
            {
                if (all.Count < width + expected) continue;
                long length = 0;
                for (int i = width - 1; i >= 0; i--) length = (length << 8) | all.Array[all.Offset + i];
                if (length == expected) return new ArraySegment<byte>(all.Array, all.Offset + width, expected);
            }
            throw new InvalidOperationException($"{what}: no {expected}-byte payload behind a length prefix in its {all.Count}-byte vector");
        }

        static void ReadMeshes(FbTable set, Lmd lmd)
        {
            var list = set.Vector(0);
            for (int i = 0; !list.IsNull && i < list.Length; i++)
            {
                var t = list.Table(i);
                var mesh = new Mesh
                {
                    Node = t.String(0) ?? "",
                    Id = t.String(1),
                    Group = t.String(2),
                    Palette = Strings(t.Vector(5)),
                    Min = Vec3(t, 7),
                    Max = Vec3(t, 8),
                    VertexCount = (int)t.U32(13),
                    Stride = t.U8(14),
                };
                var materials = Strings(t.Vector(3));
                mesh.Material = materials.Length > 0 ? materials[0] : null;
                if (materials.Length > 1) lmd.Notes.Add($"mesh {mesh.Id}: {materials.Length} materials (the first used)");
                var ibm = t.Vector(6);
                if (!ibm.IsNull)
                {
                    mesh.InverseBind = new Matrix4x4[ibm.Length];
                    for (int k = 0; k < ibm.Length; k++) mesh.InverseBind[k] = MatrixAt(t.Buffer, ibm.StructAt(k, 64));
                }
                var layout = t.Vector(12);
                if (!layout.IsNull)
                {
                    mesh.Layout = new Element[layout.Length];
                    for (int k = 0; k < layout.Length; k++)
                    {
                        int at = layout.StructAt(k, 16);
                        mesh.Layout[k] = new Element
                        {
                            Attribute = BitConverter.ToInt32(t.Buffer, at), Components = BitConverter.ToInt32(t.Buffer, at + 4),
                            Offset = BitConverter.ToInt32(t.Buffer, at + 8), Format = BitConverter.ToInt32(t.Buffer, at + 12),
                        };
                    }
                }
                ReadIndices(t, mesh);
                ReadVertices(Blob(t.Vector(15), mesh.VertexCount * mesh.Stride, $"mesh {mesh.Id} vertices"), mesh, lmd.Notes);
                lmd.Meshes.Add(mesh);
            }
        }

        static void ReadIndices(FbTable t, Mesh mesh)
        {
            int count = (int)t.U32(9), size = t.U8(10, 2);
            if (size != 1 && size != 2 && size != 4) throw new InvalidOperationException($"mesh {mesh.Id}: index size {size}");
            var blob = Blob(t.Vector(11), count * size, $"mesh {mesh.Id} indices");
            if (blob.Count < count * size) throw new InvalidOperationException($"mesh {mesh.Id}: {count} indices of {size} bytes in a {blob.Count}-byte blob");
            var idx = new int[count];
            var d = blob.Array;
            int o = blob.Offset;
            for (int i = 0; i < count; i++)
                idx[i] = size == 1 ? d[o + i] : size == 2 ? BitConverter.ToUInt16(d, o + i * 2) : BitConverter.ToInt32(d, o + i * 4);
            mesh.Indices = idx;
        }

        static void ReadVertices(ArraySegment<byte> blob, Mesh mesh, List<string> notes)
        {
            int n = mesh.VertexCount, stride = mesh.Stride;
            if (n == 0) return;
            if (blob.Count < n * stride) throw new InvalidOperationException($"mesh {mesh.Id}: {n} vertices of {stride} bytes in a {blob.Count}-byte blob");
            var d = blob.Array;
            int baseAt = blob.Offset;
            foreach (var e in mesh.Layout)
            {
                int Vtx(int v) => baseAt + v * stride + e.Offset;
                switch (e.Attribute)
                {
                    case 0 when e.Format == 0:
                        mesh.Positions = new Vector3[n];
                        for (int v = 0; v < n; v++) { int a = Vtx(v); mesh.Positions[v] = new Vector3(F(d, a), F(d, a + 4), F(d, a + 8)); }
                        break;
                    case 1 when e.Format == 14:
                        mesh.Normals = new Vector3[n];
                        for (int v = 0; v < n; v++)
                        {
                            uint p = BitConverter.ToUInt32(d, Vtx(v));
                            var nrm = new Vector3(Snorm10(p), Snorm10(p >> 10), Snorm10(p >> 20));
                            float len = nrm.Length();
                            mesh.Normals[v] = len > 1e-6f ? nrm / len : Vector3.UnitY;
                        }
                        break;
                    case 1 when e.Format == 0:
                        mesh.Normals = new Vector3[n];
                        for (int v = 0; v < n; v++) { int a = Vtx(v); mesh.Normals[v] = Vector3.Normalize(new Vector3(F(d, a), F(d, a + 4), F(d, a + 8))); }
                        break;
                    case 2 when e.Format == 13:
                    case 17 when e.Format == 13:
                    case 18 when e.Format == 13:
                    case 19 when e.Format == 13:
                        if (e.Attribute != 2) { notes.Add($"mesh {mesh.Id}: colour set {e.Attribute - 16} not kept"); break; }
                        mesh.Colors = new Vector4[n];
                        for (int v = 0; v < n; v++) { int a = Vtx(v); mesh.Colors[v] = new Vector4(d[a], d[a + 1], d[a + 2], d[a + 3]) / 255f; }
                        break;
                    case 3 when e.Format == 7:
                    case 4 when e.Format == 7:
                    case 5 when e.Format == 7:
                    case 6 when e.Format == 7:
                    {
                        var uv = new Vector2[n];
                        for (int v = 0; v < n; v++) { int a = Vtx(v); uv[v] = new Vector2(Half(d, a), Half(d, a + 2)); }
                        int set = e.Attribute - 3;
                        while (mesh.Uvs.Count <= set) mesh.Uvs.Add(null);
                        mesh.Uvs[set] = uv;
                        break;
                    }
                    case 15 when e.Format == 6:
                        mesh.Joints = new int[n * 4];
                        for (int v = 0; v < n; v++) { int a = Vtx(v); for (int k = 0; k < 4; k++) mesh.Joints[v * 4 + k] = d[a + k]; }
                        break;
                    case 16 when e.Format == 0:
                        mesh.Weights = new float[n * 4];
                        for (int v = 0; v < n; v++) { int a = Vtx(v); for (int k = 0; k < 4; k++) mesh.Weights[v * 4 + k] = F(d, a + k * 4); }
                        break;
                    case 16 when e.Format == 11:
                        mesh.Weights = new float[n * 4];
                        for (int v = 0; v < n; v++) { int a = Vtx(v); for (int k = 0; k < 4; k++) mesh.Weights[v * 4 + k] = BitConverter.ToUInt16(d, a + k * 2) / 65535f; }
                        break;
                    default:
                        notes.Add($"mesh {mesh.Id}: attribute {e.Attribute} in format {e.Format} not read");
                        break;
                }
            }
        }

        // A signed 10-bit value (two's complement) over 511.
        static float Snorm10(uint bits)
        {
            int v = (int)(bits & 1023);
            if (v >= 512) v -= 1024;
            return Math.Max(-1f, v / 511f);
        }

        static float Half(byte[] d, int at) => HalfToSingle(BitConverter.ToUInt16(d, at));

        // IEEE 754 binary16 to float (netstandard2.1 has no System.Half).
        static float HalfToSingle(ushort h)
        {
            int sign = (h >> 15) & 1, exponent = (h >> 10) & 31, mantissa = h & 1023;
            float value;
            if (exponent == 0) value = mantissa / 1024f * (1f / 16384f);
            else if (exponent == 31) value = mantissa == 0 ? float.PositiveInfinity : float.NaN;
            else value = (1 + mantissa / 1024f) * (float)Math.Pow(2, exponent - 15);
            return sign != 0 ? -value : value;
        }

        static void ReadClips(FbTable set, Lmd lmd)
        {
            var list = set.Vector(0);
            for (int i = 0; !list.IsNull && i < list.Length; i++)
            {
                var a = list.Table(i);
                var clip = new Clip { Duration = a.F32(0), Kind = (int)a.U32(1), Name = a.String(2), Fps = a.F32(3) };
                var tracks = a.Vector(4);
                for (int k = 0; !tracks.IsNull && k < tracks.Length; k++)
                {
                    var t = tracks.Table(k);
                    var track = new Track { Target = t.String(0), Duration = t.F32(1), TargetKind = (int)t.U32(2), Mask = (int)t.U32(3) };
                    var ch = t.Table(4);
                    if (!ch.IsNull)
                    {
                        track.Scale = ReadChannel(ch.Table(1), 3);
                        track.Rotation = ReadChannel(ch.Table(2), 4);
                        track.Translation = ReadChannel(ch.Table(3), 3);
                    }
                    clip.Tracks.Add(track);
                }
                lmd.Clips.Add(clip);
            }
        }

        static Channel ReadChannel(FbTable t, int width)
        {
            if (t.IsNull) return null;
            var times = t.Vector(0);
            var values = t.Vector(1);
            if (times.IsNull || values.IsNull || times.Length == 0) return null;
            int keys = times.Length;
            if (values.Length < keys * width) throw new InvalidOperationException($"LMD channel: {values.Length} values for {keys} keys of {width}");
            var c = new Channel { Width = width, Times = new float[keys], Values = new float[keys * width] };
            for (int i = 0; i < keys; i++) c.Times[i] = times.F32(i);
            for (int i = 0; i < keys * width; i++) c.Values[i] = values.F32(i);
            return c;
        }

        // The world (bind) transform of every bone, by name (System.Numerics: world = local x parent's world).
        public Dictionary<string, Matrix4x4> BindWorld()
        {
            var byName = new Dictionary<string, Bone>(StringComparer.Ordinal);
            foreach (var b in Bones) if (!byName.ContainsKey(b.Name)) byName[b.Name] = b;
            var world = new Dictionary<string, Matrix4x4>(StringComparer.Ordinal);
            Matrix4x4 Of(Bone b, int depth)
            {
                if (world.TryGetValue(b.Name, out var w)) return w;
                w = b.Local;
                if (depth < 256 && !string.IsNullOrEmpty(b.Parent) && byName.TryGetValue(b.Parent, out var p) && p != b) w = b.Local * Of(p, depth + 1);
                world[b.Name] = w;
                return w;
            }
            foreach (var b in Bones) Of(b, 0);
            return world;
        }
    }
}
