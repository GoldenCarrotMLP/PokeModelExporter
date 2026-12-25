using System;
using System.Collections.Generic;
using System.Numerics;
using System.Text;
using PokeModelExporter.Formats;
using PokeModelExporter.Model;

namespace PokeModelExporter.Scarlet
{
    // Reads Trinity skeletal clips (.tranm, schema pkZukan/PokeDocs SV/Flatbuffers/animation/tranm.fbs):
    //   TRANM { info: { does_loop, animation_count (frames), animation_rate (fps) }, track: { tracks: [BoneTrack] } }
    //   BoneTrack { bone_name, scale: VectorTrack, rotate: RotationTrack, translate: VectorTrack }
    // Each track is a union (FlatBuffers: a type byte field followed by the value field) of
    // Fixed (one value), Dynamic (one per frame), Framed16 / Framed8 (keyframes at listed frames).
    // Rotations are 48-bit "smallest three" quaternions; values are local, like the skeleton's.
    public static class TrinityAnimationReader
    {
        public static AnimationData Read(byte[] data, string name)
        {
            var root = FbTable.Root(data);
            var info = root.Table(0);
            var anim = new AnimationData
            {
                Name = name,
                Loop = info.U32(0) != 0,
                FrameCount = (int)info.U32(1),
                FramesPerSecond = info.U32(2) > 0 ? info.U32(2) : 30,
            };
            var tracks = root.Table(1).Vector(0);
            for (int i = 0; i < tracks.Length; i++)
            {
                var t = tracks.Table(i);
                anim.Tracks.Add(new BoneTrackData
                {
                    Bone = t.String(0),
                    Scale = VectorTrack(t, 1),
                    Rotation = RotationTrack(t, 3),
                    Translation = VectorTrack(t, 5),
                });
            }
            return anim;
        }

        // A camera animation (.trcma, PokeDocs SV/Flatbuffers/animation/trcma.fbs: the Terastal cinematic's cuts):
        // TRCMA { info { res, duration, framerate }, anim { name, anim1 { clip start, clip end, fov: float tracks },
        // anim2 { rotation, translation, unk2, unk3: vector tracks, unk4: float track } } }. Times in frames.
        public sealed class CameraClip
        {
            public string Name;
            public int FrameCount;
            public float FramesPerSecond;
            public Keys<Vector3> Translation, Unknown2, Unknown3;
            public Keys<Quaternion> Rotation;
            public Keys<float> ClipStart, ClipEnd, Fov, Unknown4;

            // The same path with only the keys it needs, linear between them (as PokeSim's FxCameraClip.Sample reads it): within half a
            // millimetre, a fiftieth of a degree, and of the lens a hundredth.
            public CameraClip Thinned() => new CameraClip
            {
                Name = Name, FrameCount = FrameCount, FramesPerSecond = FramesPerSecond,
                Translation = Thin(Translation, (a, b, u, v) => Vector3.Distance(Vector3.Lerp(a, b, u), v) < 0.0005f),
                Rotation = Thin(Rotation, (a, b, u, v) => 1 - Math.Abs(Quaternion.Dot(Quaternion.Lerp(a, b, u), Quaternion.Normalize(v))) < 1.5e-8f),
                Fov = Thin(Fov, (a, b, u, v) => Math.Abs(a + (b - a) * u - v) < 0.00017f),
            };

            static Keys<T> Thin<T>(Keys<T> keys, Func<T, T, float, T, bool> near)
            {
                if (keys == null || keys.Values.Length < 3) return keys;
                bool Holds(int a, int b)
                {
                    for (int i = a + 1; i < b; i++)
                        if (!near(keys.Values[a], keys.Values[b], (keys.Times[i] - keys.Times[a]) / (keys.Times[b] - keys.Times[a]), keys.Values[i])) return false;
                    return true;
                }
                var times = new List<float> { keys.Times[0] };
                var values = new List<T> { keys.Values[0] };
                int last = keys.Values.Length - 1;
                for (int at = 0; at < last;)
                {
                    int to = at + 1;
                    while (to < last && Holds(at, to + 1)) to++;
                    times.Add(keys.Times[to]);
                    values.Add(keys.Values[to]);
                    at = to;
                }
                return new Keys<T> { Times = times.ToArray(), Values = values.ToArray() };
            }
        }

        public static CameraClip ReadCamera(byte[] data)
        {
            var root = FbTable.Root(data);
            var info = root.Table(0);
            var anim = root.Table(1);
            var a1 = anim.Table(1);
            var a2 = anim.Table(2);
            return new CameraClip
            {
                Name = anim.String(0),
                FrameCount = (int)info.U32(1),
                FramesPerSecond = info.U32(2) > 0 ? info.U32(2) : 30,
                ClipStart = a1.IsNull ? null : FloatTrack(a1, 0),
                ClipEnd = a1.IsNull ? null : FloatTrack(a1, 2),
                Fov = a1.IsNull ? null : FloatTrack(a1, 4),
                Rotation = a2.IsNull ? null : RotationTrack(a2, 0),
                Translation = a2.IsNull ? null : VectorTrack(a2, 2),
                Unknown2 = a2.IsNull ? null : VectorTrack(a2, 4),
                Unknown3 = a2.IsNull ? null : VectorTrack(a2, 6),
                Unknown4 = a2.IsNull ? null : FloatTrack(a2, 8),
            };
        }

        static Keys<float> FloatTrack(FbTable track, int typeField)
        {
            int type = track.U8(typeField);
            if (type == 0) return null;
            var t = track.Table(typeField + 1);
            if (t.IsNull) return null;
            if (type == 1) return new Keys<float> { Times = new[] { 0f }, Values = new[] { t.F32(0) } };
            var values = t.Vector(type == 2 ? 0 : 1);
            var result = new Keys<float> { Values = new float[values.Length] };
            for (int i = 0; i < values.Length; i++) result.Values[i] = values.F32(i);
            result.Times = Times(t, type, values.Length);
            return Increasing(result);
        }

        // Union at field typeField (type) / typeField + 1 (value). Types: 1 Fixed, 2 Dynamic, 3 Framed16, 4 Framed8.
        static Keys<Vector3> VectorTrack(FbTable track, int typeField)
        {
            int type = track.U8(typeField);
            if (type == 0) return null;
            var t = track.Table(typeField + 1);
            if (t.IsNull) return null;
            if (type == 1) return Single(Vec3At(t.Buffer, t.InlineStruct(0)));
            var values = t.Vector(type == 2 ? 0 : 1);
            var result = new Keys<Vector3> { Values = new Vector3[values.Length] };
            for (int i = 0; i < values.Length; i++) result.Values[i] = Vec3At(t.Buffer, values.StructAt(i, 12));
            result.Times = Times(t, type, values.Length);
            return Increasing(result);
        }

        static Keys<Quaternion> RotationTrack(FbTable track, int typeField)
        {
            int type = track.U8(typeField);
            if (type == 0) return null;
            var t = track.Table(typeField + 1);
            if (t.IsNull) return null;
            if (type == 1)
            {
                int p = t.InlineStruct(0);
                return new Keys<Quaternion> { Times = new[] { 0f }, Values = new[] { UnpackAt(t.Buffer, p) } };
            }
            var values = t.Vector(type == 2 ? 0 : 1);
            var result = new Keys<Quaternion> { Values = new Quaternion[values.Length] };
            for (int i = 0; i < values.Length; i++) result.Values[i] = UnpackAt(t.Buffer, values.StructAt(i, 6));
            result.Times = Times(t, type, values.Length);
            return Increasing(result);
        }

        static float[] Times(FbTable t, int type, int count)
        {
            var times = new float[count];
            if (type == 2)
            {
                for (int i = 0; i < count; i++) times[i] = i;
                return times;
            }
            var frames = t.Vector(0);
            for (int i = 0; i < count && i < frames.Length; i++)
                times[i] = type == 3 ? frames.U16(i) : frames.U8(i);
            return times;
        }

        // Framed tracks repeat their first and last frame (0,0,...,96,96); glTF needs strictly increasing
        // times, so a key that doesn't move forward in time is dropped (the first one is kept).
        static Keys<T> Increasing<T>(Keys<T> keys)
        {
            int n = 0;
            for (int i = 0; i < keys.Times.Length; i++)
            {
                if (n > 0 && keys.Times[i] <= keys.Times[n - 1]) continue;
                keys.Times[n] = keys.Times[i];
                keys.Values[n] = keys.Values[i];
                n++;
            }
            if (n < keys.Times.Length)
            {
                Array.Resize(ref keys.Times, n);
                Array.Resize(ref keys.Values, n);
            }
            return keys;
        }

        static Keys<Vector3> Single(Vector3 v) => new Keys<Vector3> { Times = new[] { 0f }, Values = new[] { v } };

        static Vector3 Vec3At(byte[] b, int p) =>
            p == 0 ? Vector3.Zero : new Vector3(BitConverter.ToSingle(b, p), BitConverter.ToSingle(b, p + 4), BitConverter.ToSingle(b, p + 8));

        static Quaternion UnpackAt(byte[] b, int p) =>
            p == 0 ? Quaternion.Identity : Unpack(BitConverter.ToUInt16(b, p), BitConverter.ToUInt16(b, p + 2), BitConverter.ToUInt16(b, p + 4));

        // 48 bits: [1:0] index of the omitted (largest) component, [2] negate, then three 15-bit
        // components at bits 3, 18 and 33, each mapping 0..0x7FFF to -pi/4..pi/4. The omitted
        // component is rebuilt from unit length. Component order x, y, z, w.
        public static Quaternion Unpack(ushort x, ushort y, ushort z)
        {
            ulong pack = ((ulong)z << 32) | ((ulong)y << 16) | x;
            float Expand(ulong v) => v * ((float)Math.PI / 2f / 0x7FFF) - (float)Math.PI / 4f;
            float a = Expand((pack >> 3) & 0x7FFF), b = Expand((pack >> 18) & 0x7FFF), c = Expand((pack >> 33) & 0x7FFF);
            float largest = (float)Math.Sqrt(Math.Max(0, 1 - (a * a + b * b + c * c)));
            var v = new List<float> { a, b, c };
            v.Insert((int)(pack & 3), largest);
            var q = new Quaternion(v[0], v[1], v[2], v[3]);
            return (pack & 4) != 0 ? Quaternion.Negate(q) : q;
        }

        // Animation notifies (.traef, schema PokeDocs SV/Flatbuffers/animation/traef.fbs):
        //   TRAEF { effects: [AnimationEffect { res_0, path (event type), start, duration (frames),
        //           effects: [Effect { name, value: union Int | Float | Byte | String }] }] }
        public static List<AnimationEvent> ReadEvents(byte[] data)
        {
            var events = new List<AnimationEvent>();
            var list = FbTable.Root(data).Vector(0);
            for (int i = 0; i < list.Length; i++)
            {
                var e = list.Table(i);
                var ev = new AnimationEvent { Type = e.String(1), StartFrame = (int)e.U32(2), DurationFrames = (int)e.U32(3) };
                var parameters = e.Vector(4);
                for (int k = 0; k < parameters.Length; k++)
                {
                    var p = parameters.Table(k);
                    string name = p.String(0);
                    if (name == null) continue;
                    int type = p.U8(1);
                    var v = p.Table(2);
                    ev.Parameters[name] = v.IsNull ? "" : type switch
                    {
                        1 => v.U32(0).ToString(System.Globalization.CultureInfo.InvariantCulture),
                        2 => v.F32(0).ToString("R", System.Globalization.CultureInfo.InvariantCulture),
                        3 => v.U8(0).ToString(System.Globalization.CultureInfo.InvariantCulture),
                        4 => v.String(0) ?? "",
                        _ => "",
                    };
                }
                events.Add(ev);
            }
            return events;
        }

        // Clip file names listed in an animation resource file (.tracr). It has no published schema;
        // the names are stored as plain strings, so collect every "*.tranm".
        public static List<string> ClipNamesFromResource(byte[] tracr)
        {
            var names = new List<string>();
            int start = -1;
            for (int i = 0; i <= tracr.Length; i++)
            {
                bool printable = i < tracr.Length && tracr[i] >= 0x20 && tracr[i] < 0x7F;
                if (printable) { if (start < 0) start = i; continue; }
                if (start >= 0 && i - start > 6)
                {
                    string s = Encoding.ASCII.GetString(tracr, start, i - start);
                    if (s.EndsWith(".tranm", StringComparison.Ordinal) && !names.Contains(s)) names.Add(s);
                }
                start = -1;
            }
            names.Sort(StringComparer.Ordinal);
            return names;
        }
    }
}
