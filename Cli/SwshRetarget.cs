// Research only (not used by the game): Sword/Shield clips moved onto Scarlet/Violet's skeleton of the same species.
// The two rigs share no bone names and their rest poses differ (SV: an upright T-pose; SwSh: joints oriented along the
// bones, another bind posture), so a clip can't be copied channel for channel. Two ways are tried here:
//   Naive: per mapped bone, SwSh's local change from its rest pose put on SV's rest pose (local delta).
//   Aimed: per frame, SwSh's posed skeleton in world space; each mapped SV bone turned so it points where its SwSh
//          counterpart points (to the next mapped joint, or along its axis), keeping SV's bone lengths; the waist and
//          head take a full orientation from two directions (up and left-right); the waist moves with SwSh's waist,
//          scaled to SV's size.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using PokeModelExporter.Model;

static class SwshRetarget
{
    // A mapped SV bone: aimed at a target (another SV node, or the midpoint of several) the way the SwSh bone points at
    // its target (another SwSh bone's joint, or "+X": the bone's own X axis). Side pairs give a full orientation.
    public sealed class Aim
    {
        public string Sv, SvTo, Sw, SwTo;
        public string SvLeft, SvRight, SwLeft, SwRight;
    }

    // Cinderace (SV pm0956_00_00 <- SwSh pm0815_00), matched by place and role.
    public static readonly List<Aim> Cinderace = new List<Aim>
    {
        new Aim { Sv = "waist", SvTo = "neck", Sw = "Waist", SwTo = "Neck", SvLeft = "left_leg_01", SvRight = "right_leg_01", SwLeft = "LThigh", SwRight = "RThigh" },
        new Aim { Sv = "spine_01", SvTo = "spine_02", Sw = "Spine1", SwTo = "Spine2" },
        new Aim { Sv = "spine_02", SvTo = "neck", Sw = "Spine2", SwTo = "Neck" },
        new Aim { Sv = "neck", SvTo = "head", Sw = "Neck", SwTo = "Head" },
        new Aim { Sv = "head", SvTo = "left_ear_01+right_ear_01", Sw = "Head", SwTo = "FeelerO1", SvLeft = "left_ear_01", SvRight = "right_ear_01", SwLeft = "LFeelerO2", SwRight = "RFeelerO2" },
        new Aim { Sv = "left_ear_01", SvTo = "left_ear_05", Sw = "LFeelerO2", SwTo = "+X" },
        new Aim { Sv = "right_ear_01", SvTo = "right_ear_05", Sw = "RFeelerO2", SwTo = "+X" },
        new Aim { Sv = "left_shoulder", SvTo = "left_arm_01", Sw = "LShoulder", SwTo = "LArm" },
        new Aim { Sv = "left_arm_01", SvTo = "left_arm_02", Sw = "LArm", SwTo = "LForeArm" },
        new Aim { Sv = "left_arm_02", SvTo = "left_hand", Sw = "LForeArm", SwTo = "LHand" },
        new Aim { Sv = "left_hand", SvTo = "left_index", Sw = "LHand", SwTo = "LFingerC1" },
        new Aim { Sv = "right_shoulder", SvTo = "right_arm_01", Sw = "RShoulder", SwTo = "RArm" },
        new Aim { Sv = "right_arm_01", SvTo = "right_arm_02", Sw = "RArm", SwTo = "RForeArm" },
        new Aim { Sv = "right_arm_02", SvTo = "right_hand", Sw = "RForeArm", SwTo = "RHand" },
        new Aim { Sv = "right_hand", SvTo = "right_index", Sw = "RHand", SwTo = "RFingerC1" },
        new Aim { Sv = "left_leg_01", SvTo = "left_leg_02", Sw = "LThigh", SwTo = "LLeg" },
        new Aim { Sv = "left_leg_02", SvTo = "left_foot", Sw = "LLeg", SwTo = "LFoot" },
        new Aim { Sv = "left_foot", SvTo = "left_toe", Sw = "LFoot", SwTo = "LToeA+LToeB" },
        new Aim { Sv = "right_leg_01", SvTo = "right_leg_02", Sw = "RThigh", SwTo = "RLeg" },
        new Aim { Sv = "right_leg_02", SvTo = "right_foot", Sw = "RLeg", SwTo = "RFoot" },
        new Aim { Sv = "right_foot", SvTo = "right_toe", Sw = "RFoot", SwTo = "RToeA+RToeB" },
        new Aim { Sv = "tail_a_01", SvTo = "tail_c", Sw = "Tail1", SwTo = "Tail9" },
    };

    // ---- same rig, other names ----

    // SwSh bone -> SV node by structure: top-down, a SwSh joint maps to the child of its parent's SV node whose rest
    // translation (cm -> m) and rotation match best. Returns the map and, per pair, the rest differences.
    public static Dictionary<string, (string Sv, float DT, float DR)> StructuralMap(ModelData sv, ModelData sw, float unit = 0.01f)
    {
        var map = new Dictionary<string, (string, float, float)>();
        var swToSv = new Dictionary<int, int>();
        var used = new HashSet<int>();
        for (int i = 0; i < sw.Nodes.Count; i++)
        {
            var n = sw.Nodes[i];
            int svParent;
            if (n.Parent < 0) svParent = -1;
            else if (!swToSv.TryGetValue(n.Parent, out svParent)) continue;
            int best = -1; float bestScore = float.MaxValue, bdt = 0, bdr = 0;
            for (int k = 0; k < sv.Nodes.Count; k++)
            {
                var m = sv.Nodes[k];
                if (m.Parent != svParent || used.Contains(k) || m.IsLocator) continue;
                float dt = Vector3.Distance(n.Translation * unit, m.Translation);
                float dr = AngleDeg(n.Rotation, m.Rotation);
                float score = dt * 100 + dr / 10; // a centimetre weighs like ten degrees
                if (score < bestScore) { bestScore = score; best = k; bdt = dt; bdr = dr; }
            }
            if (best < 0 || bdt > 0.005f || bdr > 2f) continue;
            swToSv[i] = best; used.Add(best);
            map[n.Name] = (sv.Nodes[best].Name, bdt, bdr);
        }
        return map;
    }

    static float AngleDeg(Quaternion a, Quaternion b) =>
        (float)(2 * Math.Acos(Math.Min(1, Math.Abs(Quaternion.Dot(Quaternion.Normalize(a), Quaternion.Normalize(b))))) * 180 / Math.PI);

    // The clip as it is, bones renamed by the map and translations converted to metres.
    public static AnimationData Renamed(AnimationData clip, Dictionary<string, (string Sv, float DT, float DR)> map, string name, float unit = 0.01f)
    {
        var outClip = new AnimationData { Name = name, FramesPerSecond = clip.FramesPerSecond, FrameCount = clip.FrameCount, Loop = clip.Loop, Events = clip.Events };
        foreach (var t in clip.Tracks)
        {
            if (!map.TryGetValue(t.Bone, out var to)) continue;
            outClip.Tracks.Add(new BoneTrackData
            {
                Bone = to.Sv,
                Rotation = t.Rotation,
                Scale = t.Scale,
                Translation = t.Translation == null ? null : new Keys<Vector3> { Times = t.Translation.Times, Values = t.Translation.Values.Select(v => v * unit).ToArray() },
            });
        }
        return outClip;
    }

    // ---- sampling ----

    static Vector3 Sample(Keys<Vector3> k, float f, Vector3 fallback)
    {
        if (k == null || k.Values.Length == 0) return fallback;
        int i = Index(k.Times, f, out float u);
        return i + 1 < k.Values.Length ? Vector3.Lerp(k.Values[i], k.Values[i + 1], u) : k.Values[i];
    }

    static Quaternion Sample(Keys<Quaternion> k, float f, Quaternion fallback)
    {
        if (k == null || k.Values.Length == 0) return fallback;
        int i = Index(k.Times, f, out float u);
        return i + 1 < k.Values.Length ? Quaternion.Slerp(k.Values[i], k.Values[i + 1], u) : k.Values[i];
    }

    static int Index(float[] times, float f, out float u)
    {
        u = 0;
        if (times.Length == 1 || f <= times[0]) return 0;
        for (int i = 0; i + 1 < times.Length; i++)
            if (f < times[i + 1]) { u = (f - times[i]) / (times[i + 1] - times[i]); return i; }
        return times.Length - 1;
    }

    // Local transforms of a skeleton posed by a clip at frame f (bones without a track keep their rest pose).
    public static (Vector3 T, Quaternion R, Vector3 S)[] Pose(ModelData skel, AnimationData clip, float f)
    {
        var byBone = clip?.Tracks.GroupBy(t => t.Bone).ToDictionary(g => g.Key, g => g.First());
        var pose = new (Vector3, Quaternion, Vector3)[skel.Nodes.Count];
        for (int i = 0; i < skel.Nodes.Count; i++)
        {
            var n = skel.Nodes[i];
            if (byBone != null && byBone.TryGetValue(n.Name, out var t))
                pose[i] = (Sample(t.Translation, f, n.Translation), Quaternion.Normalize(Sample(t.Rotation, f, n.Rotation)), Sample(t.Scale, f, n.Scale));
            else pose[i] = (n.Translation, n.Rotation, n.Scale);
        }
        return pose;
    }

    // World rotation and position per node (scale ignored: both rigs keep 1).
    public static (Quaternion R, Vector3 P)[] World(ModelData skel, (Vector3 T, Quaternion R, Vector3 S)[] pose)
    {
        var w = new (Quaternion, Vector3)[skel.Nodes.Count];
        for (int i = 0; i < skel.Nodes.Count; i++)
        {
            int p = skel.Nodes[i].Parent;
            if (p < 0 || p >= i) { w[i] = (pose[i].R, pose[i].T); continue; }
            w[i] = (Quaternion.Normalize(w[p].Item1 * pose[i].R), w[p].Item2 + Vector3.Transform(pose[i].T, w[p].Item1));
        }
        return w;
    }

    static Vector3 Point(Func<string, Vector3> at, string spec) =>
        spec.Split('+').Select(at).Aggregate(Vector3.Zero, (a, b) => a + b) / spec.Split('+').Length;

    // Rotation turning a onto b (shortest arc).
    static Quaternion FromTo(Vector3 a, Vector3 b)
    {
        a = Vector3.Normalize(a); b = Vector3.Normalize(b);
        float d = Vector3.Dot(a, b);
        if (d > 0.999999f) return Quaternion.Identity;
        if (d < -0.999999f)
        {
            var axis = Vector3.Cross(Vector3.UnitX, a);
            if (axis.LengthSquared() < 1e-6f) axis = Vector3.Cross(Vector3.UnitY, a);
            return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), (float)Math.PI);
        }
        var c = Vector3.Cross(a, b);
        return Quaternion.Normalize(new Quaternion(c, 1 + d));
    }

    // A frame from a primary direction and a side direction (orthonormalised), as a rotation.
    static Quaternion Frame(Vector3 up, Vector3 side)
    {
        var y = Vector3.Normalize(up);
        var x = Vector3.Normalize(side - y * Vector3.Dot(side, y));
        var z = Vector3.Cross(x, y);
        var m = new Matrix4x4(x.X, x.Y, x.Z, 0, y.X, y.Y, y.Z, 0, z.X, z.Y, z.Z, 0, 0, 0, 0, 1); // rows = the axes (row-vector convention)
        return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(m));
    }

    // ---- the two retargets ----

    public static AnimationData Naive(ModelData sv, ModelData sw, AnimationData clip, List<Aim> map, string name)
    {
        var svIndex = Index(sv); var swIndex = Index(sw);
        var byBone = clip.Tracks.GroupBy(t => t.Bone).ToDictionary(g => g.Key, g => g.First());
        var outClip = new AnimationData { Name = name, FramesPerSecond = clip.FramesPerSecond, FrameCount = clip.FrameCount, Loop = clip.Loop };
        foreach (var a in map)
        {
            if (!svIndex.TryGetValue(a.Sv, out int si) || !swIndex.TryGetValue(a.Sw, out int wi) || !byBone.TryGetValue(a.Sw, out var t) || t.Rotation == null) continue;
            var svRest = sv.Nodes[si].Rotation; var swRest = sw.Nodes[wi].Rotation;
            var keys = new Keys<Quaternion> { Times = (float[])t.Rotation.Times.Clone(), Values = t.Rotation.Values.Select(q => Quaternion.Normalize(svRest * Quaternion.Inverse(swRest) * q)).ToArray() };
            outClip.Tracks.Add(new BoneTrackData { Bone = a.Sv, Rotation = keys });
        }
        return outClip;
    }

    public static AnimationData Aimed(ModelData sv, ModelData sw, AnimationData clip, AnimationData reference, List<Aim> map, string name, Action<string> log = null)
    {
        var svIndex = Index(sv); var swIndex = Index(sw);
        var svRestPose = sv.Nodes.Select(n => (n.Translation, n.Rotation, n.Scale)).ToArray();
        var svRest = World(sv, svRestPose);
        Vector3 SvRestAt(string n) => svRest[svIndex[n]].P;
        var aims = map.Where(a => svIndex.ContainsKey(a.Sv) && swIndex.ContainsKey(a.Sw)).ToDictionary(a => svIndex[a.Sv]);

        // Where each aimed SV bone's target sits in the bone's own rest frame, and the rest frame of the two-direction bones.
        var localTarget = new Dictionary<int, Vector3>();
        var restFrame = new Dictionary<int, Quaternion>();
        foreach (var kv in aims)
        {
            var (r, p) = svRest[kv.Key];
            localTarget[kv.Key] = Vector3.Transform(Point(SvRestAt, kv.Value.SvTo) - p, Quaternion.Inverse(r));
            if (kv.Value.SvLeft != null)
                restFrame[kv.Key] = Quaternion.Inverse(Frame(Point(SvRestAt, kv.Value.SvTo) - p, SvRestAt(kv.Value.SvLeft) - SvRestAt(kv.Value.SvRight))) * r;
        }

        // Size: SV's waist height over SwSh's in the reference pose (the battle idle's first frame), and where the waist starts.
        int svWaist = svIndex["waist"], swWaist = swIndex["Waist"];
        var refWorld = World(sw, Pose(sw, reference, 0));
        // Leg length decides the height: the waist sits as high over the ground as SwSh's, scaled by SV's leg over SwSh's leg.
        var restSw = World(sw, sw.Nodes.Select(n => (n.Translation, n.Rotation, n.Scale)).ToArray());
        float Chain((Quaternion R, Vector3 P)[] w, Dictionary<string, int> ix, params string[] joints) =>
            Enumerable.Range(0, joints.Length - 1).Sum(k => Vector3.Distance(w[ix[joints[k]]].P, w[ix[joints[k + 1]]].P));
        float svLeg = Chain(svRest, svIndex, "left_leg_01", "left_leg_02", "left_foot", "left_toe");
        float swLeg = Chain(restSw, swIndex, "LThigh", "LLeg", "LFoot", "LToeA");
        float scale = svLeg / swLeg;
        var swWaistRef = refWorld[swWaist].P;
        float svToeRest = Math.Min(svRest[svIndex["left_toe"]].P.Y, svRest[svIndex["right_toe"]].P.Y);
        float swToeRef = Math.Min(refWorld[swIndex["LToeA"]].P.Y, refWorld[swIndex["RToeA"]].P.Y);
        log?.Invoke($"{name}: scale SwSh->SV {scale:0.#####} (leg: SV {svLeg:0.###} m, SwSh {swLeg:0.#} cm; waist height: SV rest {svRest[svWaist].P.Y:0.###} m, SwSh idle {refWorld[swWaist].P.Y:0.#} cm)");

        var tracks = aims.Keys.ToDictionary(i => i, i => new List<Quaternion>());
        var waistT = new List<Vector3>();
        int frames = Math.Max(1, clip.FrameCount);
        float worst = 0;
        for (int f = 0; f < frames; f++)
        {
            var swW = World(sw, Pose(sw, clip, f));
            Vector3 SwAt(string n) => swW[swIndex[n]].P;
            var local = (((Vector3 T, Quaternion R, Vector3 S)[])svRestPose.Clone());
            var world = new (Quaternion R, Vector3 P)[sv.Nodes.Count];
            for (int i = 0; i < sv.Nodes.Count; i++)
            {
                int p = sv.Nodes[i].Parent;
                if (i == svWaist)
                {
                    var d = (swW[swWaist].P - swWaistRef) * scale;
                    local[i].T = new Vector3(sv.Nodes[i].Translation.X + d.X, swW[swWaist].P.Y * scale, sv.Nodes[i].Translation.Z + d.Z);
                }
                var parentR = p >= 0 && p < i ? world[p].R : Quaternion.Identity;
                var parentP = p >= 0 && p < i ? world[p].P : Vector3.Zero;
                var pos = parentP + Vector3.Transform(local[i].T, parentR);
                var rot = Quaternion.Normalize(parentR * local[i].R);
                if (aims.TryGetValue(i, out var a))
                {
                    int wi = swIndex[a.Sw];
                    var want = a.SwTo == "+X" ? Vector3.Transform(Vector3.UnitX, swW[wi].R) : Point(SwAt, a.SwTo) - swW[wi].P;
                    if (a.SvLeft != null)
                        rot = Quaternion.Normalize(Frame(want, SwAt(a.SwLeft) - SwAt(a.SwRight)) * restFrame[i]);
                    else
                        rot = Quaternion.Normalize(FromTo(Vector3.Transform(localTarget[i], rot), want) * rot);
                    var got = Vector3.Transform(localTarget[i], rot);
                    float miss = (float)(Math.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(got), Vector3.Normalize(want)), -1, 1)) * 180 / Math.PI);
                    worst = Math.Max(worst, miss);
                    local[i].R = Quaternion.Normalize(Quaternion.Inverse(parentR) * rot);
                    tracks[i].Add(local[i].R);
                }
                world[i] = (rot, pos);
            }
            // Feet: the lower toe as high over the ground as SwSh's lower toe (relative to the idle's first frame), so a body
            // with other proportions still stands on the floor.
            float svToe = Math.Min(world[svIndex["left_toe"]].P.Y, world[svIndex["right_toe"]].P.Y);
            float swToe = Math.Min(swW[swIndex["LToeA"]].P.Y, swW[swIndex["RToeA"]].P.Y);
            float target = svToeRest + (swToe - swToeRef) * scale;
            local[svWaist].T.Y += target - svToe;
            waistT.Add(local[svWaist].T);
        }
        log?.Invoke($"{name}: {frames} frames, {aims.Count} bones aimed, largest aim miss {worst:0.##} deg");

        var times = Enumerable.Range(0, frames).Select(i => (float)i).ToArray();
        var outClip = new AnimationData { Name = name, FramesPerSecond = clip.FramesPerSecond, FrameCount = clip.FrameCount, Loop = clip.Loop };
        foreach (var kv in tracks)
        {
            var t = new BoneTrackData { Bone = sv.Nodes[kv.Key].Name, Rotation = new Keys<Quaternion> { Times = times, Values = Continuous(kv.Value) } };
            if (kv.Key == svWaist) t.Translation = new Keys<Vector3> { Times = times, Values = waistT.ToArray() };
            outClip.Tracks.Add(t);
        }
        return outClip;
    }

    static Quaternion[] Continuous(List<Quaternion> q)
    {
        var a = q.ToArray();
        for (int i = 1; i < a.Length; i++) if (Quaternion.Dot(a[i - 1], a[i]) < 0) a[i] = Quaternion.Negate(a[i]);
        return a;
    }

    static Dictionary<string, int> Index(ModelData m)
    {
        var d = new Dictionary<string, int>();
        for (int i = 0; i < m.Nodes.Count; i++) if (m.Nodes[i].Name != null && !d.ContainsKey(m.Nodes[i].Name)) d[m.Nodes[i].Name] = i;
        return d;
    }
}
