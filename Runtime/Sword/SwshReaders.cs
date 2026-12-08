using System;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using PokeModelExporter.Formats;
using PokeModelExporter.Model;
using PokeModelExporter.Scarlet;

namespace PokeModelExporter.Sword
{
    // Sword/Shield's skeleton (.gfbmdl), clips (.gfbanm) and animation config (.gfbanmcfg): FlatBuffers read by
    // field index from the pkZukan/PokeDocs SWSH/Flatbuffers schemas (gfbmdl.fbs, Rig.fbs, gfbanm.fbs, gfbanmcfg.fbs).
    public static class SwshReaders
    {
        // GFBMDL { version, boundingBox, textureFiles, vertexShaders, geometryShaders, fragmentShaders, materials,
        //          mesh, shapes, skeleton: [Bone] (field 9), ... }
        // Bone { name, type (0 transform, 1 joint, 2 locator, 3 transparency group), parent, effect, segment_scale_compensate,
        //        VecScale, VecRot (Euler radians), VecTranslate, VecScalePivot, VecRotatePivot, is_skin }
        public sealed class Bone
        {
            public string Name;
            public int Type, Parent;
            public bool ScaleCompensate, Skin;
            public Vector3 Scale, Euler, Translation;
        }

        public static List<Bone> ReadBones(byte[] gfbmdl)
        {
            var bones = new List<Bone>();
            var list = FbTable.Root(gfbmdl).Vector(9);
            for (int i = 0; i < list.Length; i++)
            {
                var b = list.Table(i);
                bones.Add(new Bone
                {
                    Name = b.String(0),
                    Type = (int)b.U32(1),
                    Parent = b.I32(2, 0),
                    ScaleCompensate = b.Bool(4),
                    Scale = Vec3(b, 5, Vector3.One),
                    Euler = Vec3(b, 6, Vector3.Zero),
                    Translation = Vec3(b, 7, Vector3.Zero),
                    Skin = b.U8(10, 1) != 0,
                });
            }
            return bones;
        }

        // The bones as engine-independent nodes (Euler applied X, then Y, then Z, as Scarlet/Violet's trskl).
        public static ModelData Skeleton(string name, List<Bone> bones)
        {
            var model = new ModelData { Name = name };
            foreach (var b in bones)
                model.Nodes.Add(new NodeData
                {
                    Name = b.Name,
                    Parent = b.Parent,
                    Translation = b.Translation,
                    Rotation = EulerXyz(b.Euler),
                    Scale = b.Scale,
                    ScaleCompensate = b.ScaleCompensate,
                });
            return model;
        }

        public static Quaternion EulerXyz(Vector3 e) =>
            Quaternion.CreateFromAxisAngle(Vector3.UnitZ, e.Z) *
            Quaternion.CreateFromAxisAngle(Vector3.UnitY, e.Y) *
            Quaternion.CreateFromAxisAngle(Vector3.UnitX, e.X);

        // Animation { info { doesLoop, keyFrames, frameRate }, skeleton { tracks: [BoneTrack], initData }, material,
        //             visibility, eventData { tracks: [CommandTrack { name, frameStart, frameLen, vec: [CommandEntry] }] } }
        // BoneTrack { name, scale: VectorTrack, rotate: RotationTrack, translate: VectorTrack } with the unions
        // Fixed / Dynamic / Framed16 / Framed8 and 48-bit packed quaternions: field for field the layout Scarlet/Violet's
        // .tranm kept (its info table, track table and union numbering are the same), so the Trinity reader decodes it.
        public static AnimationData ReadClip(byte[] gfbanm, string name)
        {
            var root = FbTable.Root(gfbanm);
            var anim = root.Table(1).IsNull // no skeleton part (a material or visibility-only clip)
                ? new AnimationData { Name = name, FrameCount = (int)root.Table(0).U32(1), FramesPerSecond = root.Table(0).U32(2), Loop = root.Table(0).U32(0) != 0 }
                : TrinityAnimationReader.Read(gfbanm, name);
            var commands = FbTable.Root(gfbanm).Table(4);
            if (commands.IsNull) return anim;
            var list = commands.Vector(0);
            for (int i = 0; i < list.Length; i++)
            {
                var c = list.Table(i);
                var ev = new AnimationEvent { Type = c.String(0), StartFrame = (int)c.U32(1), DurationFrames = (int)c.U32(2) };
                var entries = c.Vector(3);
                for (int k = 0; k < entries.Length; k++)
                {
                    var e = entries.Table(k);
                    string key = e.String(0);
                    if (key == null) continue;
                    int type = e.U8(1);
                    var v = e.Table(2);
                    ev.Parameters[key] = v.IsNull ? "" : type switch
                    {
                        1 => v.U32(0).ToString(CultureInfo.InvariantCulture),
                        2 => v.F32(0).ToString("R", CultureInfo.InvariantCulture),
                        3 => v.U8(0).ToString(CultureInfo.InvariantCulture),
                        4 => v.String(0) ?? "",
                        _ => "",
                    };
                }
                anim.Events.Add(ev);
            }
            return anim;
        }

        // A clip's material tracks (Animation field 2): MaterialAnimation { tracks: [MaterialTrack { name (the material),
        // flags: [FlagEntry { name, flag: BooleanTrack }], values: [ShaderEntry { name, value: FloatTrack }],
        // vectors: [ColorEntry { name, col: VectorTrack }] }] }. Each union is a type byte then its table (Fixed 1,
        // Dynamic 2 = a value per frame, Framed16 3, Framed8 4: frames + values). Times in frames.
        // SwSh's eyes and mouths are textured: the Eye material's ColorUVTranslate (x, y) slides the eye texture over
        // its atlas (open / half / shut ...), ColorUVScale / ColorUVRotate and the rest come along as well.
        public sealed class MaterialChannel
        {
            public string Material, Name, Kind; // Kind: "flag", "value", "vector"
            public Keys<float> X, Y, Z;         // a flag or value uses X
        }

        public static List<MaterialChannel> ReadMaterialTracks(byte[] gfbanm)
        {
            var result = new List<MaterialChannel>();
            var mat = FbTable.Root(gfbanm).Table(2);
            if (mat.IsNull) return result;
            var tracks = mat.Vector(0);
            for (int i = 0; i < tracks.Length; i++)
            {
                var t = tracks.Table(i);
                string material = t.String(0);
                foreach (var (field, kind) in new[] { (1, "flag"), (2, "value"), (3, "vector") })
                {
                    var list = t.Vector(field);
                    for (int k = 0; k < list.Length; k++)
                    {
                        var e = list.Table(k);
                        int type = e.U8(1);
                        var v = e.Table(2);
                        var ch = new MaterialChannel { Material = material, Name = SwshModelReader.Canonical(e.String(0)), Kind = kind }; // (lgpe1: Let's Go's people's names)
                        if (kind == "vector")
                        {
                            var keys = VectorKeys(type, v);
                            if (keys == null) continue;
                            ch.X = Component(keys, 0); ch.Y = Component(keys, 1); ch.Z = Component(keys, 2);
                        }
                        else ch.X = ScalarKeys(type, v, kind == "flag");
                        if (ch.X != null) result.Add(ch);
                    }
                }
            }
            return result;
        }

        // SkinAnimation (field 3) { tracks: [SkinTrack { name (a mesh), values: ByteTrack }] }: meshes shown (1) or hidden (0).
        public static List<VisibilityTrackData> ReadVisibility(byte[] gfbanm)
        {
            var result = new List<VisibilityTrackData>();
            var vis = FbTable.Root(gfbanm).Table(3);
            if (vis.IsNull) return result;
            var tracks = vis.Vector(0);
            for (int i = 0; i < tracks.Length; i++)
            {
                var t = tracks.Table(i);
                var keys = ScalarKeys(t.U8(1), t.Table(2), true, bits: true);
                if (keys == null) continue;
                var track = new VisibilityTrackData { Mesh = t.String(0) };
                if (keys.Values.Length == 1) track.Fixed = keys.Values[0] != 0;
                else
                {
                    // Steps only where the value changes.
                    var times = new List<float>(); var values = new List<bool>();
                    for (int k = 0; k < keys.Values.Length; k++)
                        if (k == 0 || (keys.Values[k] != 0) != values[values.Count - 1]) { times.Add(keys.Times[k]); values.Add(keys.Values[k] != 0); }
                    track.Keys = new Keys<bool> { Times = times.ToArray(), Values = values.ToArray() };
                }
                result.Add(track);
            }
            return result;
        }

        // A Bool/Byte/Float union: Fixed { v } / Dynamic { [v] } / Framed16 { frames, [v] } / Framed8 { frames, [v] }.
        // bits: a bool track's values are packed 8 to a byte, the first key in the lowest bit (the visibility tracks: Zacian-
        // Crowned's Behemoth Blade clip keys SwordB..E at frames 0 / 49 / 74 with the byte 0b010, hidden / shown / hidden;
        // read one value per byte, every keyed track came out as one constant "shown").
        static Keys<float> ScalarKeys(int type, FbTable v, bool bytes, bool bits = false)
        {
            if (v.IsNull || type < 1 || type > 4) return null;
            if (bits && type != 1)
            {
                var packed = v.Vector(type == 2 ? 0 : 1);
                var at = type == 2 ? default : v.Vector(0);
                if (packed.IsNull) return null;
                int count = type == 2 ? packed.Length * 8 : at.Length;
                var bitKeys = new Keys<float> { Times = new float[count], Values = new float[count] };
                for (int i = 0; i < count; i++)
                {
                    bitKeys.Values[i] = (packed.U8(i >> 3) >> (i & 7)) & 1;
                    bitKeys.Times[i] = type == 2 ? i : type == 3 ? at.U16(i) : at.U8(i);
                }
                return bitKeys;
            }
            float At(FbVector vec, int i) => bytes ? vec.U8(i) : vec.F32(i);
            if (type == 1) return new Keys<float> { Times = new[] { 0f }, Values = new[] { bytes ? v.U8(0) : v.F32(0) } };
            var values = v.Vector(type == 2 ? 0 : 1);
            var frames = type == 2 ? default : v.Vector(0);
            if (values.IsNull) return null;
            var keys = new Keys<float> { Times = new float[values.Length], Values = new float[values.Length] };
            for (int i = 0; i < values.Length; i++)
            {
                keys.Values[i] = At(values, i);
                keys.Times[i] = type == 2 ? i : type == 3 ? frames.U16(i) : frames.U8(i);
            }
            return keys;
        }

        static Keys<Vector3> VectorKeys(int type, FbTable v)
        {
            if (v.IsNull || type < 1 || type > 4) return null;
            var b = v.Buffer;
            if (type == 1)
            {
                int p = v.InlineStruct(0);
                var val = p == 0 ? Vector3.Zero : new Vector3(BitConverter.ToSingle(b, p), BitConverter.ToSingle(b, p + 4), BitConverter.ToSingle(b, p + 8));
                return new Keys<Vector3> { Times = new[] { 0f }, Values = new[] { val } };
            }
            var values = v.Vector(type == 2 ? 0 : 1);
            var frames = type == 2 ? default : v.Vector(0);
            if (values.IsNull) return null;
            var keys = new Keys<Vector3> { Times = new float[values.Length], Values = new Vector3[values.Length] };
            for (int i = 0; i < values.Length; i++)
            {
                int p = values.StructAt(i, 12);
                keys.Values[i] = new Vector3(BitConverter.ToSingle(b, p), BitConverter.ToSingle(b, p + 4), BitConverter.ToSingle(b, p + 8));
                keys.Times[i] = type == 2 ? i : type == 3 ? frames.U16(i) : frames.U8(i);
            }
            return keys;
        }

        static Keys<float> Component(Keys<Vector3> k, int c) => new Keys<float>
        {
            Times = k.Times,
            Values = Array.ConvertAll(k.Values, v => c == 0 ? v.X : c == 1 ? v.Y : v.Z),
        };

        // How a clip stores its channels: per channel (scale, rotation, translation), how many tracks use each union kind
        // (0 none, 1 fixed, 2 dynamic = a value per frame, 3 framed16, 4 framed8). Works on SV .tranm too (same layout).
        public static int[,] TrackKinds(byte[] clip)
        {
            var kinds = new int[3, 5];
            var skeleton = FbTable.Root(clip).Table(1);
            if (skeleton.IsNull) return kinds;
            var tracks = skeleton.Vector(0);
            for (int i = 0; i < tracks.Length; i++)
            {
                var t = tracks.Table(i);
                for (int c = 0; c < 3; c++) kinds[c, Math.Min(4, (int)t.U8(1 + 2 * c))]++;
            }
            return kinds;
        }

        // gfbanmcfg { layerConfig, lookAtConfig, springConfig, iKConfig, stateConfig, parameterConfig,
        //             resourceConfig { entries: [ResourceNode { name, fileName }] } }: the clips by name.
        public static List<(string Name, string File)> ClipResources(byte[] gfbanmcfg)
        {
            var result = new List<(string, string)>();
            var res = FbTable.Root(gfbanmcfg).Table(6);
            if (res.IsNull) return result;
            var entries = res.Vector(0);
            for (int i = 0; i < entries.Length; i++)
            {
                var e = entries.Table(i);
                result.Add((e.String(0), e.String(1)));
            }
            return result;
        }

        static Vector3 Vec3(FbTable t, int field, Vector3 fallback)
        {
            int p = t.InlineStruct(field);
            if (p == 0) return fallback;
            var b = t.Buffer;
            return new Vector3(BitConverter.ToSingle(b, p), BitConverter.ToSingle(b, p + 4), BitConverter.ToSingle(b, p + 8));
        }
    }
}
