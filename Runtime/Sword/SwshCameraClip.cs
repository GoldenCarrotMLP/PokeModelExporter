using System;
using System.Globalization;
using System.Text;
using PokeModelExporter.Formats;
using PokeModelExporter.Scarlet;

namespace PokeModelExporter.Sword
{
    // Sword/Shield's camera clips (battle/waza/camera/<group>/<name>.gfbcam + .gfbcama; sequence commands 59 / 60 / 61 / 85 name
    // them). Our own reader over the layout the files have (FlatBuffers; read from eg_land01's, Docs/swsh-vfx-research.md
    // "Wave 7 (field)"):
    //   .gfbcam   the camera at rest: { 0 name ("EnvCamera2"), 1 kind, 2 near (cm), 3 far (cm), 4 vertical field of view (rad),
    //             5 aspect, 6 rotation (Euler, rad), 7 position (cm), 8 (0, 0, 0), 9 a second point (cm, ~5 cm from 7), 10 { depth
    //             of field: 0 distance?, 1 f-stop 5.6, 2 1 }, 11 a float (-0.0785), 12 a hash }
    //   .gfbcama  its animation: { 0 info { 1 frames, 2 fps }, 1 camera { 0 name, 1 lens { 0/1 near, 2/3 far, 4/5 field of view },
    //             2 transform { 0/1 rotation (48-bit packed quaternions, as the skeletal clips), 2/3 position (vec3, cm),
    //             4/5 (vec3, (0, 0, 0)), 6/7 the second point (vec3, cm), 12/13 the float }, 3 depth of field } }
    //   Each channel is a type byte and its table, the skeletal clips' unions: 1 fixed, 2 one value per frame, 3 / 4 keyed
    //   (u16 / u8 frames + values). The camera looks along its -z (eg_land01: from 38.5 m out along -z, up 21 degrees, at the
    //   giant staged 25 m out on the foe's side; the sequence's c1=1 record turns it to the player's side [data: its last word]).
    // Written as JSON for the engine (every channel sampled per frame, metres): {"name", "frames", "fps", "fov": [rad...],
    // "pos": [x, y, z, ...], "rot": [x, y, z, w, ...], "near", "far"}.
    public static class SwshCameraClip
    {
        public static string ReadJson(Func<string, byte[]> read, string path, string name = null)
        {
            var anim = read(path + "a");
            if (anim == null) return null;
            var root = FbTable.Root(anim);
            var info = root.Table(0);
            int frames = Math.Max(1, (int)info.U32(1));
            int fps = (int)info.U32(2, 60);
            var cam = root.Table(1);
            if (cam.IsNull) return null;
            var lens = cam.Table(1);
            var xf = cam.Table(2);
            var sb = new StringBuilder();
            sb.Append("{\"name\":\"").Append(name ?? System.IO.Path.GetFileNameWithoutExtension(path)).Append("\",\"frames\":").Append(frames)
              .Append(",\"fps\":").Append(fps);
            sb.Append(",\"near\":").Append(F(Scalar(lens, 0, 0, 10) * 0.01f)).Append(",\"far\":").Append(F(Scalar(lens, 2, 0, 200000) * 0.01f));
            sb.Append(",\"fov\":[");
            for (int f = 0; f < frames; f++) { if (f > 0) sb.Append(','); sb.Append(F(Scalar(lens, 4, f, 0.5f))); }
            sb.Append("],\"pos\":[");
            for (int f = 0; f < frames; f++)
            {
                var p = Vector(xf, 2, f);
                if (f > 0) sb.Append(',');
                sb.Append(F(p.X * 0.01f)).Append(',').Append(F(p.Y * 0.01f)).Append(',').Append(F(p.Z * 0.01f));
            }
            sb.Append("],\"rot\":[");
            for (int f = 0; f < frames; f++)
            {
                var q = Rotation(xf, 0, f);
                if (f > 0) sb.Append(',');
                sb.Append(F(q.X)).Append(',').Append(F(q.Y)).Append(',').Append(F(q.Z)).Append(',').Append(F(q.W));
            }
            sb.Append("]}");
            return sb.ToString();
        }

        static string F(float v) => float.IsNaN(v) || float.IsInfinity(v) ? "0" : v.ToString("0.#####", CultureInfo.InvariantCulture);

        // The index of the value a channel holds at a frame: fixed 0, per frame f, keyed the last key at or before f.
        static int At(FbTable t, int type, int frame, int count)
        {
            if (type == 1 || count == 0) return 0;
            if (type == 2) return Math.Min(frame, count - 1);
            var keys = t.Vector(0);
            int k = 0;
            for (int i = 0; i < keys.Length && i < count; i++)
            {
                int at = type == 3 ? keys.U16(i) : keys.U8(i);
                if (at <= frame) k = i; else break;
            }
            return k;
        }

        static float Scalar(FbTable parent, int typeField, int frame, float fallback)
        {
            if (parent.IsNull) return fallback;
            int type = parent.U8(typeField);
            var t = parent.Table(typeField + 1);
            if (t.IsNull || type == 0) return fallback;
            if (type == 1) return t.F32(0, fallback);
            var v = t.Vector(type == 2 ? 0 : 1);
            if (v.IsNull || v.Length == 0) return fallback;
            return v.F32(At(t, type, frame, v.Length));
        }

        static System.Numerics.Vector3 Vector(FbTable parent, int typeField, int frame)
        {
            if (parent.IsNull) return default;
            int type = parent.U8(typeField);
            var t = parent.Table(typeField + 1);
            if (t.IsNull || type == 0) return default;
            var b = t.Buffer;
            if (type == 1)
            {
                int p = t.InlineStruct(0);
                return p == 0 ? default : new System.Numerics.Vector3(BitConverter.ToSingle(b, p), BitConverter.ToSingle(b, p + 4), BitConverter.ToSingle(b, p + 8));
            }
            var v = t.Vector(type == 2 ? 0 : 1);
            if (v.IsNull || v.Length == 0) return default;
            int s = v.StructAt(At(t, type, frame, v.Length), 12);
            return new System.Numerics.Vector3(BitConverter.ToSingle(b, s), BitConverter.ToSingle(b, s + 4), BitConverter.ToSingle(b, s + 8));
        }

        static System.Numerics.Quaternion Rotation(FbTable parent, int typeField, int frame)
        {
            if (parent.IsNull) return System.Numerics.Quaternion.Identity;
            int type = parent.U8(typeField);
            var t = parent.Table(typeField + 1);
            if (t.IsNull || type == 0) return System.Numerics.Quaternion.Identity;
            var b = t.Buffer;
            int p;
            if (type == 1) p = t.InlineStruct(0);
            else
            {
                var v = t.Vector(type == 2 ? 0 : 1);
                if (v.IsNull || v.Length == 0) return System.Numerics.Quaternion.Identity;
                p = v.StructAt(At(t, type, frame, v.Length), 6);
            }
            return p == 0 ? System.Numerics.Quaternion.Identity : TrinityAnimationReader.Unpack(BitConverter.ToUInt16(b, p), BitConverter.ToUInt16(b, p + 2), BitConverter.ToUInt16(b, p + 4));
        }
    }
}
