using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using PokeModelExporter.Export;
using PokeModelExporter.Model;

namespace PokeModelExporter.Ctr
{
    // Ultra Sun/Moon's player in battle (PokeSim puts the trainer's Z-Move dances on players' VRM avatars): the battle
    // body's skeleton (GARC a/1/7/4 entry 0 male p1_base / 1 female p2_base: a "CM" container whose sub-file 0 is the
    // model pack, a skeleton with a dummy mesh; 79 / 80 bones, rest pose an exact T-pose, centimetres) with scripted
    // motions (a/0/8/7 entries that battle scripts play on the trainer with command 161: "PC" containers of 18 motion
    // packs, sub-file 0 the male player's, 1 the female's) as one GLB of the skeleton and its clips, every frame baked.
    // Rotation keys are read per bone by its track's flag bit 31 (GfMotion.BoneTrack.Euler): clear, the three values are
    // an axis times half the angle; set, Euler angles in radians applied X first, then Y, then Z.
    public static class CtrTrainer
    {
        // A "PC" / "CM" / "EM" / "BG" container's sub-files (u16 count at 2, count + 1 u32 offsets from 4), or null. ("EM": a/0/9/7,
        // the battle's render-path resources: edge map, outline, the Z-Power's FullPowerEffect models / shaders / textures; "BG": a/0/8/1, the battle backgrounds: UsumStage.)
        public static List<byte[]> Container(byte[] d)
        {
            if (d == null || d.Length < 8 || !((d[0] == 'P' && d[1] == 'C') || (d[0] == 'C' && d[1] == 'M') || (d[0] == 'E' && d[1] == 'M') || (d[0] == 'B' && d[1] == 'G'))) return null;
            int n = BitConverter.ToUInt16(d, 2);
            var list = new List<byte[]>(n);
            for (int i = 0; i < n; i++)
            {
                int a = BitConverter.ToInt32(d, 4 + 4 * i), b = BitConverter.ToInt32(d, 8 + 4 * i);
                var sub = new byte[Math.Max(0, b - a)];
                Array.Copy(d, a, sub, 0, sub.Length);
                list.Add(Lz11.Maybe(sub));
            }
            return list;
        }

        // The skeleton (body: a/1/7/4's entry) and the motions (name, a/0/8/7 entry's bytes), sub = 0 male, 1 female.
        // Null without a skeleton; motions that aren't there are left out.
        public static byte[] Export(byte[] body, IEnumerable<(string name, byte[] data)> motions, int sub, out List<string> clips)
        {
            clips = new List<string>();
            var parts = Container(body);
            var packData = parts != null && parts.Count > 0 ? parts[0] : body;
            if (!GfModelPack.IsPack(packData)) return null;
            var pack = GfModelPack.Read(packData);
            if (pack.Models.Count == 0) return null;
            var gf = pack.Models[0];
            var model = GfModelConvert.ToModel(gf, pack, out _);
            model.Meshes.Clear(); // the dummy mesh: the skeleton is all we need
            model.Materials.Clear();
            var rest = new Dictionary<string, GfModelPack.Bone>();
            foreach (var b in gf.Bones) rest[b.Name] = b;
            foreach (var (name, data) in motions)
            {
                var subs = Container(data);
                var bytes = subs != null ? (sub < subs.Count ? subs[sub] : null) : data;
                if (bytes == null || !GfMotion.IsMotion(bytes)) continue;
                GfMotion motion;
                try { motion = GfMotion.Read(bytes); }
                catch (Exception) { continue; }
                model.Animations.Add(Bake(name, motion, rest));
                clips.Add(name);
            }
            return GlbWriter.Write(model, new Dictionary<string, byte[]>(), m => null, null);
        }

        // restXFirst: the bind pose's Euler angles applied X first (Pokemon models, a/0/9/4: checked against Scarlet/Violet's
        // identical Pikachu skeleton; the trainers' T-pose reads the same either way).
        public static AnimationData Bake(string name, GfMotion motion, Dictionary<string, GfModelPack.Bone> rest, bool restXFirst = false)
        {
            int frames = Math.Max(1, motion.FrameCount + 1);
            var anim = new AnimationData { Name = name, FramesPerSecond = 30, FrameCount = frames, Loop = motion.Loop };
            foreach (var track in motion.Bones)
            {
                if (!rest.TryGetValue(track.Bone, out var bone)) continue;
                var times = new float[frames];
                var t = new Vector3[frames];
                var r = new Quaternion[frames];
                var s = new Vector3[frames];
                var restQ = restXFirst ? EulerXFirst(bone.Rotation) : EulerZFirst(bone.Rotation);
                var restHalf = HalfAxis(restQ);
                bool rotates = track.Channels[3]?.Animated == true || track.Channels[4]?.Animated == true || track.Channels[5]?.Animated == true;
                for (int f = 0; f < frames; f++)
                {
                    times[f] = f;
                    s[f] = new Vector3(Eval(track.Channels[0], f, bone.Scale.X), Eval(track.Channels[1], f, bone.Scale.Y), Eval(track.Channels[2], f, bone.Scale.Z));
                    t[f] = new Vector3(Eval(track.Channels[6], f, bone.Translation.X), Eval(track.Channels[7], f, bone.Translation.Y), Eval(track.Channels[8], f, bone.Translation.Z)) * GfModelConvert.Scale;
                    if (!rotates) { r[f] = restQ; continue; }
                    if (track.Euler)
                        r[f] = EulerXFirst(new Vector3(Eval(track.Channels[3], f, bone.Rotation.X), Eval(track.Channels[4], f, bone.Rotation.Y), Eval(track.Channels[5], f, bone.Rotation.Z)));
                    else
                        r[f] = FromHalfAxis(new Vector3(Eval(track.Channels[3], f, restHalf.X), Eval(track.Channels[4], f, restHalf.Y), Eval(track.Channels[5], f, restHalf.Z)));
                    if (f > 0 && Quaternion.Dot(r[f], r[f - 1]) < 0) r[f] = -r[f]; // one hemisphere: no flips between frames
                }
                anim.Tracks.Add(new BoneTrackData
                {
                    Bone = track.Bone,
                    Translation = new Keys<Vector3> { Times = times, Values = t },
                    Rotation = new Keys<Quaternion> { Times = (float[])times.Clone(), Values = r },
                    Scale = new Keys<Vector3> { Times = (float[])times.Clone(), Values = s },
                });
            }
            return anim;
        }

        // How shut the eyes are over a trainer motion (PokeSim: the Z dances' faces). The player's face is a texture
        // atlas of eye states (p1_face01_on.tga, from the bottom: open, half shut, shut), picked by the face material's
        // V offset in steps of 0.25: the blink (a/1/7/4's sub-file 4) goes 0 -> 0.25 -> 0.5. The motion entry's sub-file
        // with a UV track on <prefix>_face01 ("p1" the male player: sub-file 13, "p2" the female: 14) carries it. Per frame
        // (30 fps, 0 .. the motion's frame count), 0 open .. 1 shut; null when the motion moves no eyes. (The game's
        // trainer doesn't show it: the eyes stay open where it says 0.5, every dance's first 17 frames among them. The
        // face's expression is the mouth bones': MouthPoints.)
        public static float[] EyesShut(byte[] entry, string prefix)
        {
            var subs = Container(entry) ?? new List<byte[]> { entry };
            foreach (var bytes in subs)
            {
                if (!GfMotion.IsMotion(bytes)) continue;
                GfMotion motion;
                try { motion = GfMotion.Read(bytes); }
                catch (Exception) { continue; }
                var track = motion.Uvs.Find(u => u.Material == prefix + "_face01");
                var v = track?.Channels[4];
                if (v == null || !v.Animated) continue;
                var shut = new float[Math.Max(1, motion.FrameCount + 1)];
                for (int f = 0; f < shut.Length; f++) shut[f] = Math.Clamp(Eval(v, f, 0) / 0.5f, 0, 1);
                return shut;
            }
            return null;
        }

        // The mouth's bones on the player's battle skeleton (a/1/7/4 p1_base / p2_base): the face model's mouth mesh
        // (a/1/7/6 p1_face01mouth) is skinned to them, and the motions key them for every smile and grin.
        public static readonly string[] MouthBones =
        {
            "UpperJaw", "UpperLip", "LUpperLipA", "RUpperLipA", "UpperTeeth",
            "LowerJaw", "LowerLip", "LLowerLipA", "RLowerLipA", "LowerTeeth", "LSideLip", "RSideLip",
        };

        // Where the mouth's bones are over a trainer motion, in the Head bone's space (metres; the GF bone axes: X along
        // the head, up), per frame (30 fps, 0 .. the motion's frame count), plus their rest (the skeleton's bind pose).
        // body = a/1/7/4's entry, entry = the a/0/8/7 motion, sub = which of its sub-files (0 the male player, 1 the
        // female). Null without a skeleton, a motion, or a keyed mouth bone.
        public static Dictionary<string, Vector3[]> MouthPoints(byte[] body, byte[] entry, int sub, out Dictionary<string, Vector3> restPoints)
        {
            restPoints = null;
            var parts = Container(body);
            var packData = parts != null && parts.Count > 0 ? parts[0] : body;
            if (!GfModelPack.IsPack(packData)) return null;
            var pack = GfModelPack.Read(packData);
            if (pack.Models.Count == 0) return null;
            var rest = new Dictionary<string, GfModelPack.Bone>();
            foreach (var b in pack.Models[0].Bones) rest[b.Name] = b;
            var subs = Container(entry);
            var bytes = subs != null ? (sub < subs.Count ? subs[sub] : null) : entry;
            if (bytes == null || !GfMotion.IsMotion(bytes)) return null;
            GfMotion motion;
            try { motion = GfMotion.Read(bytes); }
            catch (Exception) { return null; }
            var anim = Bake("mouth", motion, rest);
            var tracks = new Dictionary<string, BoneTrackData>();
            foreach (var t in anim.Tracks) tracks[t.Bone] = t;
            if (!Array.Exists(MouthBones, b => tracks.ContainsKey(b))) return null;
            int frames = anim.FrameCount;
            Matrix4x4 Local(string bone, int f)
            {
                var b = rest[bone];
                if (f >= 0 && tracks.TryGetValue(bone, out var t))
                    return Matrix4x4.CreateScale(t.Scale.Values[f]) * Matrix4x4.CreateFromQuaternion(t.Rotation.Values[f]) * Matrix4x4.CreateTranslation(t.Translation.Values[f]);
                return Matrix4x4.CreateScale(b.Scale) * Matrix4x4.CreateFromQuaternion(EulerZFirst(b.Rotation)) * Matrix4x4.CreateTranslation(b.Translation * GfModelConvert.Scale);
            }
            Matrix4x4 InHead(string bone, int f) // f < 0: the rest
            {
                var m = Matrix4x4.Identity;
                for (string at = bone; at != null && at != "Head" && rest.ContainsKey(at); at = rest[at].Parent) m *= Local(at, f);
                return m;
            }
            var points = new Dictionary<string, Vector3[]>();
            restPoints = new Dictionary<string, Vector3>();
            foreach (var bone in MouthBones)
            {
                if (!rest.ContainsKey(bone)) continue;
                restPoints[bone] = InHead(bone, -1).Translation;
                var p = new Vector3[frames];
                for (int f = 0; f < frames; f++) p[f] = InHead(bone, f).Translation;
                points[bone] = p;
            }
            return points;
        }

        // The mouth's moves against its rest, per frame (metres, head space: X up, Y the left side's negative): the
        // corners up (LSideLip / RSideLip's X), out (wider apart), the lips' gap (UpperLip over LowerLip, opening) and
        // the lower lip's drop (the jaw opening).
        public static (float[] up, float[] outward, float[] gap, float[] drop) MouthMeasures(Dictionary<string, Vector3[]> points, Dictionary<string, Vector3> rest)
        {
            int frames = points.Values.First().Length;
            var up = new float[frames]; var outward = new float[frames]; var gap = new float[frames]; var drop = new float[frames];
            Vector3 D(string bone, int f) => points.TryGetValue(bone, out var p) ? p[f] - rest[bone] : Vector3.Zero;
            for (int f = 0; f < frames; f++)
            {
                Vector3 l = D("LSideLip", f), r = D("RSideLip", f), ul = D("UpperLip", f), ll = D("LowerLip", f);
                up[f] = (l.X + r.X) / 2;
                outward[f] = (r.Y - l.Y) / 2;
                gap[f] = ul.X - ll.X;
                drop[f] = -ll.X;
            }
            return (up, outward, gap, drop);
        }

        // The motions' resting mouth: the measures' most common value over many clips (to half a millimetre). It isn't
        // the bind pose: the male player's motions all rest 0.7 mm lower / 1.5 mm narrower at the corners than his
        // skeleton's (his closed default smile), the female's on it. Every clip starts there and comes back between moves.
        public static (float up, float outward, float gap, float drop) MouthRest(IEnumerable<(float[] up, float[] outward, float[] gap, float[] drop)> clips)
        {
            var count = new Dictionary<(int, int, int, int), int>();
            var sum = new Dictionary<(int, int, int, int), (double, double, double, double)>();
            foreach (var (up, outward, gap, drop) in clips)
                for (int f = 0; f < up.Length; f++)
                {
                    var key = ((int)MathF.Round(up[f] * 2000), (int)MathF.Round(outward[f] * 2000), (int)MathF.Round(gap[f] * 2000), (int)MathF.Round(drop[f] * 2000));
                    count[key] = count.TryGetValue(key, out var c) ? c + 1 : 1;
                    var s = sum.TryGetValue(key, out var v) ? v : default;
                    sum[key] = (s.Item1 + up[f], s.Item2 + outward[f], s.Item3 + gap[f], s.Item4 + drop[f]);
                }
            if (count.Count == 0) return default;
            var best = count.OrderByDescending(kv => kv.Value).First();
            var t = sum[best.Key];
            return ((float)(t.Item1 / best.Value), (float)(t.Item2 / best.Value), (float)(t.Item3 / best.Value), (float)(t.Item4 / best.Value));
        }

        // The mouth's expression per frame from its moves off the rest (0 .. 1 each; exactly 0 at rest: each has a dead
        // zone): smile = the corners up and out (Snuggle Forever's grin: ~1 cm each on the male player, 0.6 / 0.35 on the
        // female); open = the lower lip down (the jaw: the dances' shouts, up to 2.7 cm); teeth = the upper lip lifted off
        // the lower without the jaw (the grin bares the upper teeth: 1.3 cm).
        public static (float[] smile, float[] open, float[] teeth) MouthFace((float[] up, float[] outward, float[] gap, float[] drop) m, (float up, float outward, float gap, float drop) rest)
        {
            int n = m.up.Length;
            var smile = new float[n]; var open = new float[n]; var teeth = new float[n];
            static float Ramp(float v, float from, float span) => Math.Clamp((v - from) / span, 0, 1);
            for (int f = 0; f < n; f++)
            {
                float up = m.up[f] - rest.up, outward = m.outward[f] - rest.outward, gap = m.gap[f] - rest.gap, drop = m.drop[f] - rest.drop;
                smile[f] = Ramp((up + outward) / 2, 0.0015f, 0.0045f);
                open[f] = Ramp(drop, 0.0015f, 0.015f);
                teeth[f] = Ramp(gap - Math.Max(0, drop), 0.0015f, 0.01f);
            }
            return (smile, open, teeth);
        }

        public static float Eval(GfMotion.Curve c, float frame, float fallback)
        {
            if (c == null || !c.Animated) return fallback;
            if (c.Frames == null) return c.Constant;
            var f = c.Frames; var v = c.Values; var sl = c.Slopes;
            int n = f.Length;
            if (n == 1 || frame <= f[0]) return v[0];
            if (frame >= f[n - 1]) return v[n - 1];
            int i = 0;
            while (i < n - 2 && frame > f[i + 1]) i++;
            float d = f[i + 1] - f[i], u = d > 0 ? (frame - f[i]) / d : 0, u2 = u * u, u3 = u2 * u;
            return (2 * u3 - 3 * u2 + 1) * v[i] + (u3 - 2 * u2 + u) * d * sl[i] + (-2 * u3 + 3 * u2) * v[i + 1] + (u3 - u2) * d * sl[i + 1];
        }

        // The bind pose's Euler angles (Z applied first, as GfModelConvert).
        static Quaternion EulerZFirst(Vector3 e) =>
            Quaternion.CreateFromAxisAngle(Vector3.UnitX, e.X) * Quaternion.CreateFromAxisAngle(Vector3.UnitY, e.Y) * Quaternion.CreateFromAxisAngle(Vector3.UnitZ, e.Z);

        // A flagged track's Euler angles: X applied first, then Y, then Z.
        static Quaternion EulerXFirst(Vector3 e) =>
            Quaternion.CreateFromAxisAngle(Vector3.UnitZ, e.Z) * Quaternion.CreateFromAxisAngle(Vector3.UnitY, e.Y) * Quaternion.CreateFromAxisAngle(Vector3.UnitX, e.X);

        // axis x half the angle <-> quaternion (whose vector part is axis x sin(half)).
        static Quaternion FromHalfAxis(Vector3 v)
        {
            float h = v.Length();
            if (h < 1e-7f) return Quaternion.Identity;
            var axis = v / h;
            return new Quaternion(axis * MathF.Sin(h), MathF.Cos(h));
        }

        static Vector3 HalfAxis(Quaternion q)
        {
            if (q.W < 0) q = -q;
            var v = new Vector3(q.X, q.Y, q.Z);
            float s = v.Length();
            if (s < 1e-7f) return Vector3.Zero;
            float half = MathF.Atan2(s, q.W);
            return v / s * half;
        }
    }
}
