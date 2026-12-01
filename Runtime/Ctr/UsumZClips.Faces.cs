using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using PokeModelExporter.Model;
using PokeModelExporter.Scarlet;

namespace PokeModelExporter.Ctr
{
    // The exclusive Z clips' faces as expressions on Scarlet/Violet's face bones. Ultra Sun/Moon draws a Pokemon's eyes and
    // mouth as cells of a texture atlas (the eye / mouth material's UV offset per frame: Chain's face rows); each species'
    // atlas is its own, so the cells are named per model by looking at them (FaceCells: Eevee's eye atlas holds open, half
    // shut, shut, squeezed shut, angry, happy ^^ and worried eyes; its mouth atlas closed, open, wide open, a small "o" and a
    // frown). Scarlet/Violet's face is bones moved by two clips, eye01 (open -> half -> shut) and mouth01 (shut -> open),
    // and none of its own clips leaves that one axis (every clip of Eevee's checked: lids and jaw only between the two
    // poses). So an expression is built from the eye01 poses bone by bone: each eyelid chain closed by its own amount (angry
    // = the inner lid down, worried = the outer one; squeezed = shut with the lower lid pushed up), the mouth by mouth01's
    // opening. Wave 23: Docs/usum-research.md.
    public static partial class UsumZClips
    {
        // Bake the cells as expressions (false: the openness reading on the checked species only, the others left to SV's face
        // with blinks off, as before UsumZVersion 6). Set by the host (SwshResearch.UsumFaceExpressions, editor env
        // USUM_FACE_EXPR=0).
        public static bool FaceExpressions = true;

        public enum Look { Open, Half, Shut, Squeeze, Happy, Angry, Sad }
        public enum Lips { Closed, Small, Open, Wide }

        // One model's atlas cells by (U, V) in quarters (U 1 = U 0: the atlas repeats), named by looking at the atlas.
        public sealed class Cells
        {
            public readonly Dictionary<(int U, int V), Look> Eye = new Dictionary<(int, int), Look>();
            public readonly Dictionary<(int U, int V), Lips> Mouth = new Dictionary<(int, int), Lips>();
            public Cells E(int u, int v, Look l) { Eye[(u, v)] = l; return this; }
            public Cells M(int u, int v, Lips l) { Mouth[(u, v)] = l; return this; }
        }

        // By Ultra Sun/Moon model (its root bone's name), cells as drawn in its atlas (a research round's
        // renders of the cells as the model shows them, U 1 = the wrapped first column, U 0.5 the middle two).
        // Most of these atlases share one layout (looked at one by one): eyes U 1 = open / half / shut (a curve) / squeezed
        // (> <), U 0.5 = angry / happy (^ ^) / worried; mouths U 1 = closed / open / wide open / closed, U 0.5 = a small "o" /
        // a frown. Where a model draws a cell otherwise, its entry says so.
        static Cells Alola() => new Cells()
            .E(0, 0, Look.Open).E(0, 1, Look.Half).E(0, 2, Look.Shut).E(0, 3, Look.Squeeze)
            .E(2, 0, Look.Angry).E(2, 1, Look.Happy).E(2, 2, Look.Sad)
            .M(0, 0, Lips.Closed).M(0, 1, Lips.Open).M(0, 2, Lips.Wide).M(0, 3, Lips.Closed)
            .M(2, 0, Lips.Small).M(2, 1, Lips.Closed);

        public static readonly Dictionary<string, Cells> FaceCells = new Dictionary<string, Cells>
        {
            ["pm0133_00"] = Alola(),                                   // Eevee
            ["pm0025_00"] = Alola(),                                   // Pikachu (LEye / REye alike)
            ["pm0025_18"] = Alola(),                                   // the cap Pikachus
            ["pm0025_24"] = Alola(),                                   // Partner Pikachu
            ["pm0026_61"] = Alola(),                                   // Alolan Raichu
            ["pm0151_00"] = Alola().M(0, 1, Lips.Small).M(2, 0, Lips.Open), // Mew: U 1 V 0.25 a small "o", U 0.5 V 0 a round open mouth
            ["pm0143_00"] = Alola().M(2, 2, Lips.Open).M(2, 3, Lips.Wide),  // Snorlax: slits for eyes; a flat grimace, a tall roar
            ["pm0849_00"] = Alola().E(0, 3, Look.Shut).E(2, 2, Look.Open).M(2, 0, Lips.Wide), // Primarina: shut with lashes; open looking up; the singing "O"
            ["pm0843_00"] = Alola().E(2, 1, Look.Shut).E(2, 2, Look.Open), // Decidueye: a shut arc; wide open
            ["pm0846_00"] = new Cells().E(0, 0, Look.Open).E(0, 1, Look.Half).E(0, 2, Look.Shut), // Incineroar (the cells its clips use)
            ["pm0818_00"] = Alola().E(2, 2, Look.Half),                // Kommo-o: a flat half-shut eye
            ["pm0883_00"] = Alola().E(2, 2, Look.Angry),               // Marshadow: a lidded glare
            ["pm0829_11"] = Alola().E(2, 2, Look.Open),                // Lycanroc (Midday): open again
            ["pm0829_12"] = Alola().E(2, 2, Look.Open),                // Midnight
            ["pm0829_13"] = Alola().E(2, 2, Look.Open),                // Dusk
            ["pm0874_00"] = Alola(),                                   // Lunala (its clips: eyes open; the mouth closed / open)
            // Necrozma-Dawn-Wings (wave 24): Lunala's beak mouth; U 0.5 V 0 a round roaring mouth, V 0.25 a frown, V 0.5 / 0.75
            // a plain red square (no mouth drawn: its clip sits there 293-388 while the Moonraze ball is shot; held closed)
            ["pm0865_13"] = new Cells().M(0, 0, Lips.Closed).M(0, 1, Lips.Open).M(0, 2, Lips.Wide).M(0, 3, Lips.Closed)
                .M(2, 0, Lips.Open).M(2, 1, Lips.Closed).M(2, 2, Lips.Closed).M(2, 3, Lips.Closed),
            ["pm0873_00"] = new Cells().E(0, 0, Look.Open).E(0, 1, Look.Half).E(0, 2, Look.Shut).E(2, 0, Look.Angry), // Solgaleo
        };

        // Per-species corrections to the closure numbers (fitted by eye on Eevee and Raichu, wave 23), checked against each
        // species' footage at its expression frames (wave 24, Docs/usum-research.md "Wave 24"): Angry scales the angry
        // look's lid closure; CloseMouth holds SV's mouth shut over clips without a mouth track (the model's own mouth stood
        // open where the game's is a closed line).
        public sealed class Tune { public float Angry = 1; public bool CloseMouth; }
        public static readonly Dictionary<string, Tune> FaceTunes = new Dictionary<string, Tune>
        {
            // Marshadow (Legends Z-A's model, 42 lid bones): the game's glare is the yellow eye with its top cut flat (about a
            // third shut, 984 208 / 268); at 1 ours showed a sliver. (Its mouth stands open where the game's is a line, but
            // Legends Z-A's model has no mouth01 layer to hold shut: left.)
            ["pm0883_00"] = new Tune { Angry = 0.4f },
        };
        // (the tune of the model being baked; set by BakeExpressions)
        [ThreadStatic] static Tune _tune;

        static (int U, int V) Cell(float u, float v)
        {
            int Q(float x) { x -= MathF.Floor(x); return (int)MathF.Round(x * 4) % 4; }
            return (Q(u), Q(v));
        }

        // How far each eyelid chain closes for a look (1 = eye01's shut pose; past 1 the same turn carried on). inner: 1 for
        // the chain nearest the nose .. 0 the outermost; lower: a lower lid.
        static float Closure(Look look, float inner, bool lower)
        {
            switch (look)
            {
                case Look.Shut: return 1;
                case Look.Squeeze: return lower ? 1.15f : 1.05f;
                case Look.Happy: return lower ? 1.3f : 0.95f;
                case Look.Angry: return (lower ? 0.2f : 0.1f + 0.8f * inner) * (_tune?.Angry ?? 1);
                case Look.Sad: return lower ? 0f : 0.05f + 0.5f * (1 - inner);
                default: return 0;
            }
        }

        static float Opening(Lips lips) => lips == Lips.Wide ? 1f : lips == Lips.Open ? 0.6f : lips == Lips.Small ? 0.35f : 0f;

        // The face rows as expressions on SV's face bones (into `clip`); returns the note and which layers were baked.
        static string BakeExpressions(ModelData sv, SvAnimController controller, AnimationData clip, float[][] rows, bool eyeTrack, bool mouthTrack, Cells cells, out bool eyes, out bool mouth, string model = null)
        {
            eyes = mouth = false;
            _tune = model != null && FaceTunes.TryGetValue(model, out var tune) ? tune : null;
            var notes = new List<string>();
            var unknown = new SortedSet<string>();
            if (eyeTrack)
            {
                var looks = rows.Select(r =>
                {
                    Look Get(float u, float v)
                    {
                        if (cells.Eye.TryGetValue(Cell(u, v), out var l)) return l;
                        unknown.Add(FormattableString.Invariant($"eye {u:0.##},{v:0.##}"));
                        return Look.Open;
                    }
                    return (L: Get(r[4], r[5]), R: Get(r[6], r[7]));
                }).ToArray();
                string n = BakeLayer(sv, controller, clip, "eye01", (bone, f) =>
                {
                    var look = bone.Left ? looks[f].L : looks[f].R;
                    return look == Look.Half ? (float?)null : Closure(look, bone.Inner, bone.Lower);
                }, out eyes);
                // Texture eyelids (Decidueye): the eye01 clip's UV offsets per lid.
                if (TextureLids)
                {
                    string t = BakeTextureLids(sv, controller, clip, (left, lower, f) =>
                    {
                        var look = left ? looks[f].L : looks[f].R;
                        return look == Look.Half ? (float?)null : Closure(look, 0.5f, lower);
                    }, out bool lids);
                    if (lids) { n = eyes ? n + "; " + t : t; eyes = true; }
                }
                notes.Add("eyes " + n + " (" + string.Join(" ", looks.Select(x => x.L == x.R ? x.L.ToString() : x.L + "/" + x.R).Distinct()) + ")");
            }
            else notes.Add("no eye track");
            if (mouthTrack)
            {
                var lips = rows.Select(r =>
                {
                    if (cells.Mouth.TryGetValue(Cell(r[2], r[3]), out var l)) return l;
                    unknown.Add(FormattableString.Invariant($"mouth {r[2]:0.##},{r[3]:0.##}"));
                    return Lips.Closed;
                }).ToArray();
                string n = BakeLayer(sv, controller, clip, "mouth01", (bone, f) => Opening(lips[f]), out mouth);
                notes.Add("mouth " + n + " (" + string.Join(" ", lips.Distinct()) + ")");
            }
            else if (_tune?.CloseMouth == true)
            {
                string n = BakeLayer(sv, controller, clip, "mouth01", (bone, f) => 0f, out mouth);
                notes.Add("no mouth track: held shut, " + n);
            }
            else notes.Add("no mouth track");
            if (unknown.Count > 0) notes.Add("cells not in the table (shown open / closed): " + string.Join(", ", unknown));
            return string.Join("; ", notes);
        }

        sealed class FaceBone { public BoneTrackData Track; public bool Left, Lower; public float Inner = 0.5f; }

        // One SV face layer baked bone by bone: amount(bone, frame) = how far from the layer's rest pose ("open" for the eyes,
        // "close" for the mouth) toward its other pose (1 = that pose), or null = the "halfclose" pose as SV made it.
        static string BakeLayer(ModelData sv, SvAnimController controller, AnimationData clip, string layer, Func<FaceBone, int, float?> amount, out bool baked)
        {
            baked = false;
            var face = controller?.Faces.FirstOrDefault(x => x.Name == layer);
            if (face == null) return "no SV face layer";
            var faceClip = sv.Animations.FirstOrDefault(a => a.Name == face.Clip);
            if (faceClip == null) return $"SV face clip {face.Clip} not loaded";
            bool eye = layer == "eye01";
            float? PoseTime(string name) => face.Poses.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Time;
            float? from = eye ? PoseTime("open") : PoseTime("close"), to = eye ? PoseTime("close") : PoseTime("open"), half = PoseTime("halfclose");
            if (from == null || to == null) return "the SV face layer has no open / close poses";
            var moving = faceClip.Tracks.Where(MovesAny).ToList();
            if (moving.Count == 0) return $"SV {face.Clip} moves no bone (a texture face): not baked";
            var keyed = new HashSet<string>(clip.Tracks.Where(MovesAny).Select(t => t.Bone));
            if (moving.Any(t => keyed.Contains(t.Bone))) return "the clip moves those bones itself";
            float span = Math.Max(1, faceClip.FrameCount - 1);

            // Where each bone sits: its side, a lower lid, how near the nose its chain is (chains by name: left_upper_eyelid_c_01
            // / _02 are one chain; its place = its deepest bone at rest).
            var rest = World(sv, Pose(sv, null, 0));
            int IndexOf(string n) => sv.Nodes.FindIndex(x => x.Name == n);
            int Depth(int i) { int d = 0; while (i >= 0 && sv.Nodes[i].Parent >= 0 && d < 256) { i = sv.Nodes[i].Parent; d++; } return d; }
            string ChainOf(string n) => System.Text.RegularExpressions.Regex.Replace(n, @"_\d+$", "");
            var bones = new List<FaceBone>();
            var chainX = new Dictionary<string, float>();
            foreach (var g in moving.GroupBy(t => ChainOf(t.Bone)))
            {
                var tip = g.Select(t => IndexOf(t.Bone)).Where(i => i >= 0).OrderByDescending(Depth).DefaultIfEmpty(-1).First();
                chainX[g.Key] = tip >= 0 ? rest[tip].P.X : 0;
            }
            foreach (var t in moving)
            {
                string n = t.Bone.ToLowerInvariant();
                float x = chainX[ChainOf(t.Bone)];
                bool left = n.StartsWith("left") || n.StartsWith("l_") ? true : n.StartsWith("right") || n.StartsWith("r_") ? false : x >= 0;
                bones.Add(new FaceBone { Track = t, Left = left, Lower = n.Contains("lower") || n.Contains("under") });
            }
            foreach (var side in bones.Where(b => !b.Lower).GroupBy(b => b.Left))
            {
                var xs = side.Select(b => MathF.Abs(chainX[ChainOf(b.Track.Bone)])).ToList();
                float lo = xs.Min(), hi = xs.Max();
                foreach (var b in side) b.Inner = hi - lo > 1e-4f ? (hi - MathF.Abs(chainX[ChainOf(b.Track.Bone)])) / (hi - lo) : 0.5f;
            }

            int frames = clip.FrameCount;
            foreach (var b in bones)
            {
                var t = b.Track;
                clip.Tracks.RemoveAll(x => x.Bone == t.Bone);
                var times = Enumerable.Range(0, frames).Select(i => (float)i).ToArray();
                Quaternion? r0 = t.Rotation != null ? SampleQ(t.Rotation, from.Value * span) : (Quaternion?)null;
                Quaternion? r1 = t.Rotation != null ? SampleQ(t.Rotation, to.Value * span) : (Quaternion?)null;
                Vector3? p0 = t.Translation != null ? SampleV(t.Translation, from.Value * span) : (Vector3?)null;
                Vector3? p1 = t.Translation != null ? SampleV(t.Translation, to.Value * span) : (Vector3?)null;
                Vector3? s0 = t.Scale != null ? SampleV(t.Scale, from.Value * span) : (Vector3?)null;
                Vector3? s1 = t.Scale != null ? SampleV(t.Scale, to.Value * span) : (Vector3?)null;
                var rot = r0 != null ? new Quaternion[frames] : null;
                var pos = p0 != null ? new Vector3[frames] : null;
                var scl = s0 != null ? new Vector3[frames] : null;
                for (int f = 0; f < frames; f++)
                {
                    float? a = amount(b, f);
                    if (a == null)
                    {
                        // the half-shut pose as SV made it (its lids don't close evenly: the middle chain leads)
                        float at = (half ?? (from.Value + to.Value) / 2) * span;
                        if (rot != null) rot[f] = SampleQ(t.Rotation, at);
                        if (pos != null) pos[f] = SampleV(t.Translation, at);
                        if (scl != null) scl[f] = SampleV(t.Scale, at);
                        continue;
                    }
                    if (rot != null) rot[f] = Toward(r0.Value, r1.Value, a.Value);
                    if (pos != null) pos[f] = p0.Value + (p1.Value - p0.Value) * a.Value;
                    if (scl != null) scl[f] = s0.Value + (s1.Value - s0.Value) * a.Value;
                    if (rot != null && f > 0 && Quaternion.Dot(rot[f], rot[f - 1]) < 0) rot[f] = Quaternion.Negate(rot[f]);
                }
                clip.Tracks.Add(new BoneTrackData
                {
                    Bone = t.Bone,
                    Rotation = rot == null ? null : new Keys<Quaternion> { Times = times, Values = rot },
                    Translation = pos == null ? null : new Keys<Vector3> { Times = (float[])times.Clone(), Values = pos },
                    Scale = scl == null ? null : new Keys<Vector3> { Times = (float[])times.Clone(), Values = scl },
                });
            }
            baked = true;
            // The clip poses this layer itself (as SV's own clips say with <layer>_enabled 0): the face layer (and a cry's
            // talking mouth) stays out of it.
            clip.Events.Add(new AnimationEvent { Type = "System/SetBoolParameterRange", StartFrame = 0, DurationFrames = frames, Parameters = { ["ParameterName"] = layer + "_enabled", ["Value"] = "0" } });
            return $"baked onto {bones.Count} SV bones from {face.Clip}";
        }

        // Bake texture eyelids too (false: as before wave 24, only the lid bones). Set by the host (SwshResearch.SvTextureEyelids).
        public static bool TextureLids = true;

        // Scarlet/Violet's texture eyelids (EyeClearCoat, EyelidType Upper / All): eye01 slides the upper lid's picture and its
        // shadow mask by UVScaleOffset2 / 3 and the lower lid's by UVScaleOffset4 (Decidueye: upper V offset 0.09 open -> 0
        // shut, lower -0.35 -> 0: an owl's lower lid rises). Each lid's offset per frame between eye01's open and close poses
        // by closure(left, lower, frame) (null = SV's halfclose pose), as UV tracks on the clip.
        static string BakeTextureLids(ModelData sv, SvAnimController controller, AnimationData clip, Func<bool, bool, int, float?> closure, out bool baked)
        {
            baked = false;
            var face = controller?.Faces.FirstOrDefault(x => x.Name == "eye01");
            var faceClip = face == null ? null : sv.Animations.FirstOrDefault(a => a.Name == face.Clip);
            if (faceClip == null) return "no SV eye layer";
            float? PoseTime(string name) => face.Poses.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))?.Time;
            float? open = PoseTime("open"), shut = PoseTime("close"), half = PoseTime("halfclose");
            if (open == null || shut == null) return "texture lids: no open / close poses";
            float span = Math.Max(1, faceClip.FrameCount - 1);
            var lids = faceClip.MaterialTracks.Where(t => t.Parameter == "UVScaleOffset2" || t.Parameter == "UVScaleOffset3" || t.Parameter == "UVScaleOffset4").ToList();
            if (lids.Count == 0) return "no texture lids";
            float At(Keys<float> k, float f) => k == null || k.Values.Length == 0 ? 0 : SampleF(k, f);
            int frames = clip.FrameCount;
            var times = Enumerable.Range(0, frames).Select(i => (float)i).ToArray();
            foreach (var t in lids)
            {
                string m = t.Material.ToLowerInvariant();
                bool left = m.StartsWith("l_") || m.EndsWith("_l") || m.Contains("left");
                bool lower = t.Parameter == "UVScaleOffset4";
                Keys<float> Channel(Keys<float> k)
                {
                    if (k == null) return null;
                    float a = At(k, open.Value * span), b = At(k, shut.Value * span), h = At(k, (half ?? (open.Value + shut.Value) / 2) * span);
                    var v = new float[frames];
                    for (int f = 0; f < frames; f++)
                    {
                        float? c = closure(left, lower, f);
                        v[f] = c == null ? h : a + (b - a) * Math.Min(1f, Math.Max(0f, c.Value));
                    }
                    return new Keys<float> { Times = (float[])times.Clone(), Values = v };
                }
                clip.MaterialTracks.RemoveAll(x => x.Material == t.Material && x.Parameter == t.Parameter);
                clip.MaterialTracks.Add(new MaterialTrackData { Mesh = t.Mesh, Material = t.Material, Parameter = t.Parameter, R = Channel(t.R), G = Channel(t.G), B = Channel(t.B), A = Channel(t.A) });
            }
            baked = true;
            if (!clip.Events.Any(e => e.Parameters.TryGetValue("ParameterName", out var p) && p == "eye01_enabled"))
                clip.Events.Add(new AnimationEvent { Type = "System/SetBoolParameterRange", StartFrame = 0, DurationFrames = frames, Parameters = { ["ParameterName"] = "eye01_enabled", ["Value"] = "0" } });
            return $"texture lids baked from {face.Clip} ({string.Join(", ", lids.Select(x => x.Material + " " + x.Parameter.Replace("UVScaleOffset", "ST")))})";
        }

        static float SampleF(Keys<float> k, float f)
        {
            int i = KeyIndex(k.Times, f, out float u);
            return i + 1 < k.Values.Length ? k.Values[i] + (k.Values[i + 1] - k.Values[i]) * u : k.Values[i];
        }

        // a x (a^-1 b)^k: the turn from a to b carried k of the way (past 1: further the same way).
        static Quaternion Toward(Quaternion a, Quaternion b, float k)
        {
            var d = Quaternion.Normalize(Quaternion.Inverse(a) * b);
            if (d.W < 0) d = Quaternion.Negate(d);
            float angle = 2 * MathF.Acos(Math.Min(1f, d.W));
            float s = MathF.Sqrt(Math.Max(1e-12f, 1 - d.W * d.W));
            if (angle < 1e-6f) return a;
            var axis = new Vector3(d.X, d.Y, d.Z) / s;
            return Quaternion.Normalize(a * Quaternion.CreateFromAxisAngle(axis, angle * k));
        }

        static bool MovesAny(BoneTrackData t)
        {
            bool Varies<T>(Keys<T> k, Func<T, T, bool> differ) => k != null && k.Values.Length > 1 && k.Values.Any(v => differ(v, k.Values[0]));
            return Varies(t.Rotation, (a, b) => MathF.Abs(Quaternion.Dot(Quaternion.Normalize(a), Quaternion.Normalize(b))) < 0.9999996f)
                || Varies(t.Translation, (a, b) => Vector3.Distance(a, b) > 1e-5f)
                || Varies(t.Scale, (a, b) => Vector3.Distance(a, b) > 1e-5f);
        }

        static Quaternion SampleQ(Keys<Quaternion> k, float f)
        {
            int i = KeyIndex(k.Times, f, out float u);
            return i + 1 < k.Values.Length ? Quaternion.Normalize(Quaternion.Slerp(k.Values[i], k.Values[i + 1], u)) : k.Values[i];
        }

        static Vector3 SampleV(Keys<Vector3> k, float f)
        {
            int i = KeyIndex(k.Times, f, out float u);
            return i + 1 < k.Values.Length ? Vector3.Lerp(k.Values[i], k.Values[i + 1], u) : k.Values[i];
        }

        static int KeyIndex(float[] times, float f, out float u)
        {
            u = 0;
            if (times.Length == 1 || f <= times[0]) return 0;
            for (int i = 0; i + 1 < times.Length; i++)
                if (f < times[i + 1]) { u = (f - times[i]) / (times[i + 1] - times[i]); return i; }
            return times.Length - 1;
        }
    }
}
