using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using System.Text;
using PokeModelExporter.Model;

namespace PokeModelExporter.Masters
{
    // PokeSim's own springs for a Masters EX outfit (mtr6 2026-12-13, owner: "lance hair moves too aggresively. Im sure you
    // could find the right tweak values by running the animations and seeing how much the hair moves under what force"): the
    // swinging parts the outfit's .deform leaves out (by bone name: OwnWords), which PokeSim swings only while a borrowed clip
    // plays (MastersSprings in the game), with numbers FITTED to the outfit's own Masters clips. Those clips key the very same
    // bones by hand: where the game has no spring on a chain, its keyed motion is what the game shows. So each chain is
    //   1. played as the clip keys it (forward kinematics of the clip at 60 Hz): the response, each particle's place in the
    //      frame of the bone the chain hangs from, against its rest place;
    //   2. simulated the way the game's MastersSprings does it (the same step, below), driven by the same clip with the chain's
    //      own keys stripped (its target: the chain at rest on the moving body);
    //   3. fitted by an optimizer (a grid, then a pattern search: Fit): pull, damping and whether it collides with the legs
    //      (gravity is real gravity: Gravities), whichever make its statistics match the keyed ones best per clip and particle: the mean offset along gravity
    //      (the sag), the spread about the mean (the swing) and the RMS speed (how fast it swings and settles).
    // Hand-keyed motion isn't physics: the statistics are matched, not the curves. A chain the clips keep still comes out stiff.
    // Written into the body GLB's root extras "mastersOwnSprings" (the numbers come from the player's own files: never in
    // git). Everything is decided by the fit, never by eye: the three numbers and whether the chain collides with the legs.
    public static class MastersOwnSprings
    {
        public const string ExtrasKey = "mastersOwnSprings";
        public const int Format = 1;

        // Bone-name words of the parts that swing (case ignored; a survey of all 442 skeletons' names: Skirt 1,379, Hair
        // 1,189, Sleeve 633, Mantle 241, Cloth 170, Jacket 145, Coat 140, Ribbon 127, Scarf 125, Cloak 110...). Left out:
        // Collar, Hat, Hood, Bag, Belt, Breast, Mayu (the brows), Acce, and the mesh nodes G_*.
        public static readonly string[] OwnWords = { "hair", "skirt", "sleeve", "mantle", "cloth", "jacket", "jaket", "coat", "ribbon", "scarf", "cloak", "cape", "stole", "hem", "dress" };

        // Erika's .deform capsules (ch0008_00 thighs, ch0008_41 legs; bone space, metres): a chain collides with them when that
        // fits its clips better (the fit's choice),
        // the fit as in the game (MastersSprings.LegCapsules).
        public static readonly (string bone, Vector3 a, Vector3 b, float r)[] LegCapsules =
        {
            ("LThigh", new Vector3(0.2f, 0, 0), new Vector3(-0.15f, 0, 0), 0.07f), ("RThigh", new Vector3(0.2f, 0, 0), new Vector3(-0.15f, 0, 0), 0.07f),
            ("LLeg", new Vector3(0.12f, 0, -0.02f), new Vector3(-0.13f, 0, 0), 0.05f), ("RLeg", new Vector3(0.12f, 0, -0.02f), new Vector3(-0.13f, 0, 0), 0.05f),
        };

        public sealed class Chain
        {
            public string[] Bones;
            public bool Legs;                                // collides with the leg capsules (the fit's choice)
            public Quaternion[] Rest;                        // each bone's styled rest: its mean keyed turn over the clips (glTF space)
            public Vector3[] RestT;                          // and its mean keyed place (local, glTF space)
            public float Pull, Damping, Gravity;            // the fit (pull: the first free bone's per 30 fps frame; below it half)
            public bool Fitted;                              // false: no clip to fit against (kept still)
            public float KeyedSwing, SimSwing, KeyedSag, Error; // cm: the keyed and fitted spread, the keyed mean offset, the RMS error of the statistics
            public int Clips;
        }

        public sealed class Result
        {
            public readonly List<Chain> Chains = new List<Chain>();
            public readonly List<string> Notes = new List<string>();
            public int LeftOut;
            public string ToJson()
            {
                var sb = new StringBuilder("{\"v\":").Append(Format).Append(",\"chains\":[");
                for (int i = 0; i < Chains.Count; i++)
                {
                    var c = Chains[i];
                    if (i > 0) sb.Append(',');
                    sb.Append("{\"bones\":[").Append(string.Join(",", c.Bones.Select(b => "\"" + b.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\""))).Append("]")
                      .Append(",\"legs\":").Append(c.Legs ? 1 : 0).Append(",\"pull\":").Append(F(c.Pull)).Append(",\"damping\":").Append(F(c.Damping))
                      .Append(",\"gravity\":").Append(F(c.Gravity)).Append(",\"fitted\":").Append(c.Fitted ? 1 : 0)
                      .Append(",\"rest\":[").Append(string.Join(",", (c.Rest ?? Array.Empty<Quaternion>()).Select(q => $"[{F(q.X)},{F(q.Y)},{F(q.Z)},{F(q.W)}]"))).Append("]")
                      .Append(",\"restT\":[").Append(string.Join(",", (c.RestT ?? Array.Empty<Vector3>()).Select(v => $"[{F(v.X)},{F(v.Y)},{F(v.Z)}]"))).Append("]")
                      .Append(",\"error\":").Append(F(c.Error)).Append(",\"swing\":").Append(F(c.KeyedSwing)).Append('}');
                }
                return sb.Append("]}").ToString();
            }
        }

        static string F(float v) => float.IsFinite(v) ? Math.Round(v, 5).ToString("R", CultureInfo.InvariantCulture) : "0";

        // ---- the chains (by bone names; the same rules MastersSprings used at runtime in mtr5) ----

        public static List<string[]> FindChains(IReadOnlyList<(string name, string parent)> bones, IEnumerable<string> covered)
        {
            var parentOf = new Dictionary<string, string>(StringComparer.Ordinal);
            var children = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var (name, parent) in bones)
            {
                if (parentOf.ContainsKey(name)) continue;
                parentOf[name] = parent;
                if (parent != null) { if (!children.TryGetValue(parent, out var l)) children[parent] = l = new List<string>(); l.Add(name); }
            }
            var cov = new HashSet<string>(covered ?? Enumerable.Empty<string>(), StringComparer.Ordinal);
            var above = new HashSet<string>(StringComparer.Ordinal);
            foreach (var t in cov) for (var a = parentOf.TryGetValue(t, out var p) ? p : null; a != null; a = parentOf.TryGetValue(a, out var pp) ? pp : null) above.Add(a);
            bool Candidate(string t) => t != null && !t.StartsWith("G_", StringComparison.Ordinal) && Word(t, OwnWords) && !cov.Contains(t) && !above.Contains(t);
            var chains = new List<string[]>();
            foreach (var (name, parent) in bones)
            {
                if (!Candidate(name) || name.EndsWith("_end", StringComparison.Ordinal)) continue;
                if (Candidate(parent)) continue;
                Walk(name, chains, Candidate, children);
            }
            return chains;
        }

        public static bool Word(string name, string[] words)
        {
            string n = (name ?? "").ToLowerInvariant();
            foreach (var w in words) if (n.Contains(w)) return true;
            return false;
        }

        static void Walk(string start, List<string[]> chains, Func<string, bool> candidate, Dictionary<string, List<string>> children)
        {
            var list = new List<string> { start };
            var at = start;
            while (true)
            {
                var kids = children.TryGetValue(at, out var k) ? k : new List<string>();
                string next = null;
                int best = -1;
                foreach (var c in kids)
                {
                    if (!candidate(c)) continue;
                    int s = Shared(c, at);
                    if (s > best) { best = s; next = c; }
                }
                if (next == null) break;
                foreach (var c in kids)
                    if (c != next && candidate(c) && !c.EndsWith("_end", StringComparison.Ordinal))
                    {
                        var branch = new List<string[]>();
                        Walk(c, branch, candidate, children);
                        foreach (var b in branch) chains.Add(new[] { at }.Concat(b).ToArray());
                        if (branch.Count == 0) chains.Add(new[] { at, c });
                    }
                list.Add(next);
                at = next;
            }
            if (list.Count >= 2) chains.Add(list.ToArray());
        }

        static int Shared(string a, string b)
        {
            int n = 0;
            while (n < a.Length && n < b.Length && a[n] == b[n]) n++;
            return n;
        }

        // ---- the fit ----

        // The battle clips the fit plays (MastersPeople.Parts' clips): the stance, the entrance, the throw, the order, the
        // recall, the win. An outfit without them (the NPC-only models) is fitted on any of its other body clips (up to
        // MaxOtherClips: the lobby's walks, greetings, poses); one with no clip at all keeps the chain still, as the game shows
        // a bone nothing animates.
        static readonly string[] FitClips = { "idle", "start_battle", "join", "direct", "switch_out", "222_pose_03_battlefin" };
        const int MaxOtherClips = 8;

        // The optimizer (owner 2026-12-13: "an automated process rather than the agent hand tuning the hair by eye"): a coarse
        // grid over pull (per 30 fps frame of the first free bone; half below) and damping (per 30 fps frame), each with and
        // without the leg capsules (whether the chain collides with the legs is the fit's choice too), then a pattern search
        // from the best grid point (log steps, halved RefineRounds times). The grid only covers the range; the result is the
        // search's. Gravity: 1 g (below).
        static readonly float[] Pulls = { 0.01f, 0.02f, 0.04f, 0.07f, 0.12f, 0.2f, 0.35f, 0.6f, 1f };
        static readonly float[] Dampings = { 0.02f, 0.06f, 0.15f, 0.35f, 0.7f };
        // Gravity is not fitted (mtr6, the method's second fix): the clips are upright, so any sag the animators drew is folded
        // into the styled pose and the fit can't tell gravity from styling. Left free it came out 0 on most chains, and in the
        // borrowed loss a part then kept its pose on the bent body: Lance's cloak stood out from his back. It is real gravity,
        // 1 g; pull, damping and the legs are fitted against it (a stiffer pull where the clips show little sag).
        static readonly float[] Gravities = { 1f };
        const int RefineRounds = 5;

        const float Step = 1f / 60, G = 9.81f;

        public static Result Fit(MastersGame game, string actor, ModelData model, IEnumerable<string> covered)
        {
            var result = new Result();
            var bones = model.Nodes.Select(n => (n.Name, n.Parent >= 0 ? model.Nodes[n.Parent].Name : null)).ToList();
            var chains = FindChains(bones, covered);
            if (chains.Count == 0) return result;
            var index = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < model.Nodes.Count; i++) if (!index.ContainsKey(model.Nodes[i].Name)) index[model.Nodes[i].Name] = i;
            var clips = Clips(game, actor, index, result.Notes);
            var legs = LegCapsules.Where(c => index.ContainsKey(c.bone)).ToArray();
            foreach (var names in chains)
            {
                var ids = names.Select(n => index[n]).ToArray();
                // (a bone of zero length at rest, Mina's LFCloth_end: the clips open it by translation, which no spring can
                // do; at rest there is nothing to swing: left out)
                if (ids.Skip(1).Any(i => model.Nodes[i].Translation.Length() < 0.002f)) { result.Notes.Add($"own springs: {names[0]} left out (a bone of zero length at rest)"); result.LeftOut++; continue; }
                // (a chain its clips scale, Iris ch0092_40's hair: no spring can do that; left out. Translation is taken into the
                // styled rest below: its mean, and its change counts as swing)
                if (MovedOtherwise(model, clips, ids) is string how) { result.Notes.Add($"own springs: {names[0]} left out ({how})"); result.LeftOut++; continue; }
                var chain = new Chain { Bones = names, Clips = clips.Count };
                if (clips.Count == 0)
                {
                    chain.Pull = 1; chain.Damping = 1; chain.Gravity = 0; // (no clip to fit: kept still)
                    result.Chains.Add(chain);
                    continue;
                }
                // (the method's fix for styled parts: the clips hold some parts well away from their bind pose, Mina's flaps
                // 25-31 cm along gravity; aimed at the bind pose the fit went stiff. The spring's target is each bone's
                // styled rest: its mean keyed turn over the clips)
                (chain.Rest, chain.RestT) = StyledRest(model, clips, ids, index);
                var tracks = clips.Select(c => Record(model, c, ids, legs, index, chain.Rest, chain.RestT)).ToList();
                var keyed = tracks.Select(t => Stats(t.Keyed, t)).ToList();
                float best = float.MaxValue;
                (float p, float d, float g, bool l) at = (Pulls[0], Dampings[0], 0, false);
                foreach (bool l in new[] { false, true })
                {
                    if (l && legs.Length == 0) continue;
                    foreach (var p in Pulls)
                        foreach (var d in Dampings)
                            foreach (var g in Gravities)
                            {
                                float e = Evaluate(tracks, keyed, p, d, g, l, best);
                                if (e < best) { best = e; at = (p, d, g, l); }
                            }
                }
                // the pattern search
                float sp = 1.6f, sd = 1.6f;
                for (int round = 0; round < RefineRounds; round++)
                {
                    bool moved = true;
                    for (int guard = 0; moved && guard < 8; guard++)
                    {
                        moved = false;
                        foreach (var (p, d, g) in new[] { (at.p * sp, at.d, at.g), (at.p / sp, at.d, at.g), (at.p, at.d * sd, at.g), (at.p, at.d / sd, at.g) })
                        {
                            float cp = Math.Clamp(p, 0.003f, 1), cd = Math.Clamp(d, 0.005f, 1), cg = g;
                            float e = Evaluate(tracks, keyed, cp, cd, cg, at.l, best);
                            if (e < best - 1e-9f) { best = e; at = (cp, cd, cg, at.l); moved = true; }
                        }
                    }
                    sp = (float)Math.Sqrt(sp); sd = (float)Math.Sqrt(sd);
                }
                (chain.Pull, chain.Damping, chain.Gravity, chain.Legs) = (at.p, at.d, at.g, at.l);
                chain.Fitted = true;
                var fitted = tracks.Select(t => Stats(Simulate(t, chain.Pull, chain.Damping, chain.Gravity, chain.Legs), t)).ToList();
                int n = 0;
                double err = 0, ks = 0, ss = 0, sag = 0;
                for (int c = 0; c < tracks.Count; c++)
                    for (int k = 1; k < ids.Length; k++)
                    {
                        var a = keyed[c][k]; var b = fitted[c][k];
                        err += (a.sag - b.sag) * (a.sag - b.sag) + (a.spread - b.spread) * (a.spread - b.spread) + (a.speed - b.speed) * (a.speed - b.speed) * VelocityWeight * VelocityWeight;
                        ks += a.spread; ss += b.spread; sag += a.sag;
                        n++;
                    }
                chain.Error = (float)Math.Sqrt(err / Math.Max(1, n)) * 100;
                chain.KeyedSwing = (float)(ks / Math.Max(1, n)) * 100;
                chain.SimSwing = (float)(ss / Math.Max(1, n)) * 100;
                chain.KeyedSag = (float)(sag / Math.Max(1, n)) * 100;
                result.Chains.Add(chain);
            }
            return result;
        }

        // Whether the clips scale a chain bone (below its root) by over 5 %: what, or null.
        static string MovedOtherwise(ModelData model, List<AnimationData> clips, int[] chain)
        {
            for (int k = 1; k < chain.Length; k++)
            {
                var node = model.Nodes[chain[k]];
                foreach (var clip in clips)
                {
                    var t = clip.Tracks.FirstOrDefault(x => x.Bone == node.Name);
                    if (t == null) continue;
                    if (t.Scale != null && t.Scale.Values.Any(v => Math.Abs(v.X - node.Scale.X) > 0.05f * Math.Max(1e-3f, Math.Abs(node.Scale.X)) || Math.Abs(v.Y - node.Scale.Y) > 0.05f * Math.Max(1e-3f, Math.Abs(node.Scale.Y)) || Math.Abs(v.Z - node.Scale.Z) > 0.05f * Math.Max(1e-3f, Math.Abs(node.Scale.Z)))) return $"its clips scale {node.Name}";
                }
            }
            return null;
        }

        static float Evaluate(List<Track> tracks, List<(float sag, float spread, float speed)[]> keyed, float p, float d, float g, bool legs, float stopAt)
        {
            float e = 0;
            for (int c = 0; c < tracks.Count && e < stopAt; c++) e += Distance(Stats(Simulate(tracks[c], p, d, g, legs), tracks[c]), keyed[c]);
            return e;
        }

        // The outfit's battle clips, else up to MaxOtherClips of its other body clips (no face clips), as AnimationData.
        static List<AnimationData> Clips(MastersGame game, string actor, Dictionary<string, int> index, List<string> notes)
        {
            var clips = new List<AnimationData>();
            foreach (var name in FitClips)
            {
                string seq = game.FindAnimation(actor, name);
                if (seq == null) continue;
                var anim = MastersPeople.ReadClip(game, game.ReadSequence(seq).Body, name, index, notes);
                if (anim != null && anim.FrameCount > 2) clips.Add(anim);
            }
            if (clips.Count > 0) return clips;
            foreach (var (id, path) in game.Animations(actor))
            {
                if (clips.Count >= MaxOtherClips) break;
                var body = game.ReadSequence(path).Body;
                if (body == null || body.Contains("_uv") || body.Contains("_cam")) continue;
                var anim = MastersPeople.ReadClip(game, body, id.ToString(CultureInfo.InvariantCulture), index, notes);
                if (anim != null && anim.FrameCount > 2) clips.Add(anim);
            }
            if (clips.Count > 0) notes.Add($"own springs: no battle clips, fitted on {clips.Count} other clips");
            return clips;
        }

        // A clip played on the skeleton at 60 Hz: per frame the anchor's (the chain root's parent) world matrix, the chain's
        // keyed world places, its rest places (the chain at rest on the moving body: the target), and the leg capsules' ends.
        sealed class Track
        {
            public Matrix4x4[] Anchor; // the anchor's world matrix inverted (world -> its frame)
            public Vector3[][] Keyed, Rest;
            public (Vector3 a, Vector3 b, float r)[][] Legs;
        }

        // Each chain bone's mean local turn (hemisphere-aligned, normalised) and place over every frame of the clips (60 Hz;
        // what no clip keys keeps its bind).
        static (Quaternion[], Vector3[]) StyledRest(ModelData model, List<AnimationData> clips, int[] chain, Dictionary<string, int> index)
        {
            var rest = new Quaternion[chain.Length];
            var restT = new Vector3[chain.Length];
            for (int k = 0; k < chain.Length; k++)
            {
                var bind = model.Nodes[chain[k]].Rotation;
                string name = model.Nodes[chain[k]].Name;
                var sum = new Quaternion(0, 0, 0, 0);
                var sumT = Vector3.Zero;
                int n = 0;
                foreach (var clip in clips)
                {
                    var bt = clip.Tracks.FirstOrDefault(t => t.Bone == name);
                    var track = bt?.Rotation;
                    float seconds = (clip.FrameCount - 1) / clip.FramesPerSecond;
                    for (float time = 0; time <= seconds + 1e-4f; time += Step)
                    {
                        var q = track != null ? Quaternion.Normalize(MastersPeople.SampleQ(track, Math.Min(time * clip.FramesPerSecond, clip.FrameCount - 1))) : bind;
                        if (Quaternion.Dot(q, bind) < 0) q = new Quaternion(-q.X, -q.Y, -q.Z, -q.W);
                        sum = new Quaternion(sum.X + q.X, sum.Y + q.Y, sum.Z + q.Z, sum.W + q.W);
                        sumT += bt?.Translation != null ? MastersPeople.SampleV(bt.Translation, Math.Min(time * clip.FramesPerSecond, clip.FrameCount - 1)) : model.Nodes[chain[k]].Translation;
                        n++;
                    }
                }
                rest[k] = n > 0 && sum.Length() > 1e-6f ? Quaternion.Normalize(sum) : bind;
                restT[k] = n > 0 ? sumT / n : model.Nodes[chain[k]].Translation;
            }
            return (rest, restT);
        }

        static Track Record(ModelData model, AnimationData clip, int[] chain, (string bone, Vector3 a, Vector3 b, float r)[] legs, Dictionary<string, int> index, Quaternion[] styled, Vector3[] styledT)
        {
            int nodes = model.Nodes.Count;
            float seconds = (clip.FrameCount - 1) / clip.FramesPerSecond;
            int frames = Math.Max(2, (int)(seconds / Step) + 1);
            var track = new Track { Anchor = new Matrix4x4[frames], Keyed = new Vector3[frames][], Rest = new Vector3[frames][], Legs = new (Vector3, Vector3, float)[frames][] };
            var byBone = new Dictionary<int, BoneTrackData>();
            foreach (var t in clip.Tracks) if (index.TryGetValue(t.Bone, out int i)) byBone[i] = t;
            var inChain = new HashSet<int>(chain); // (the chain's target: its bones at their styled rest turns)
            int anchor = model.Nodes[chain[0]].Parent;
            var local = new Matrix4x4[nodes];
            var world = new Matrix4x4[nodes];
            var restWorld = new Matrix4x4[nodes];
            var depth = new int[nodes];
            for (int i = 0; i < nodes; i++) for (int p = model.Nodes[i].Parent, guard = 0; p >= 0 && guard < 256; p = model.Nodes[p].Parent, guard++) depth[i]++;
            var order = Enumerable.Range(0, nodes).OrderBy(i => depth[i]).ToArray();
            for (int f = 0; f < frames; f++)
            {
                float frame = Math.Min(f * Step * clip.FramesPerSecond, clip.FrameCount - 1);
                for (int i = 0; i < nodes; i++)
                {
                    var n = model.Nodes[i];
                    Vector3 t = n.Translation, s = n.Scale;
                    Quaternion r = n.Rotation;
                    if (byBone.TryGetValue(i, out var k))
                    {
                        if (k.Translation != null) t = MastersPeople.SampleV(k.Translation, frame);
                        if (k.Scale != null) s = MastersPeople.SampleV(k.Scale, frame);
                        if (k.Rotation != null) r = MastersPeople.SampleQ(k.Rotation, frame);
                    }
                    local[i] = Matrix4x4.CreateScale(s) * Matrix4x4.CreateFromQuaternion(Quaternion.Normalize(r)) * Matrix4x4.CreateTranslation(t);
                }
                foreach (int i in order) // (parents first)
                {
                    int p = model.Nodes[i].Parent;
                    world[i] = p >= 0 ? local[i] * world[p] : local[i];
                    if (inChain.Contains(i))
                    {
                        // (the chain at rest on the moving body: its bones' rest turns under the anchor's keyed pose)
                        var n = model.Nodes[i];
                        var rest = Matrix4x4.CreateScale(n.Scale) * Matrix4x4.CreateFromQuaternion(styled[Array.IndexOf(chain, i)]) * Matrix4x4.CreateTranslation(styledT[Array.IndexOf(chain, i)]);
                        restWorld[i] = p >= 0 ? rest * (inChain.Contains(p) ? restWorld[p] : world[p]) : rest;
                    }
                }
                Matrix4x4.Invert(anchor >= 0 ? world[anchor] : Matrix4x4.Identity, out var inverse);
                track.Anchor[f] = inverse;
                track.Keyed[f] = chain.Select(i => world[i].Translation).ToArray();
                track.Rest[f] = chain.Select(i => restWorld[i].Translation).ToArray();
                track.Legs[f] = legs == null ? Array.Empty<(Vector3, Vector3, float)>() : legs.Select(c => (Vector3.Transform(c.a, world[index[c.bone]]), Vector3.Transform(c.b, world[index[c.bone]]), c.r)).ToArray();
            }
            return track;
        }

        // MastersSprings' step (the game's, kept the same: Assets/Scripts/Battle/Unity/World/MastersSprings.cs Simulate) on one
        // chain: the root pinned to its place, the others Verlet with damping and gravity, pulled to their rest places (pull on
        // the first free bone, half below), a 10 % length band along the chain and 0.02 on the two-apart links, two iterations,
        // the leg capsules (+1 cm), never farther than 1 m. Each particle's place per frame.
        static Vector3[][] Simulate(Track t, float pull, float damping, float gravity, bool legs)
        {
            int frames = t.Rest.Length, n = t.Rest[0].Length;
            var x = (Vector3[])t.Rest[0].Clone();
            var prev = (Vector3[])x.Clone();
            var outp = new Vector3[frames][];
            float per = Step * 30, keep = (float)Math.Pow(Math.Max(0, 1 - damping), per);
            var fall = new Vector3(0, -gravity * G * Step * Step, 0);
            float p1 = 1 - (float)Math.Pow(1 - Math.Min(1, pull), per), p2 = 1 - (float)Math.Pow(1 - Math.Min(1, pull * 0.5f), per), bend = 1 - (float)Math.Pow(1 - 0.02, per);
            for (int f = 0; f < frames; f++)
            {
                var a = t.Rest[f];
                if (f > 0)
                {
                    for (int i = 0; i < n; i++)
                    {
                        if (i == 0) { x[0] = prev[0] = a[0]; continue; }
                        var v = (x[i] - prev[i]) * keep;
                        prev[i] = x[i];
                        x[i] += v + fall;
                        x[i] += (a[i] - x[i]) * (i == 1 ? p1 : p2);
                    }
                    for (int it = 0; it < 2; it++)
                    {
                        for (int i = 0; i + 1 < n; i++) Link(x, a, i, i + 1, true, 0);
                        for (int i = 0; i + 2 < n; i++) Link(x, a, i, i + 2, false, bend);
                        if (legs) foreach (var (ca, cb, r) in t.Legs[f])
                        {
                            var ab = cb - ca;
                            float len2 = Math.Max(1e-8f, ab.LengthSquared()), rr = r + 0.01f;
                            for (int i = 1; i < n; i++)
                            {
                                float s = Math.Clamp(Vector3.Dot(x[i] - ca, ab) / len2, 0, 1);
                                var near = ca + ab * s;
                                var off = x[i] - near;
                                float d2 = off.LengthSquared();
                                if (d2 < rr * rr && d2 > 1e-10f) x[i] = near + off * (rr / (float)Math.Sqrt(d2));
                            }
                        }
                    }
                    for (int i = 1; i < n; i++)
                    {
                        var off = x[i] - a[i];
                        if (off.LengthSquared() > 1) x[i] = a[i] + Vector3.Normalize(off);
                    }
                }
                outp[f] = (Vector3[])x.Clone();
            }
            return outp;
        }

        static void Link(Vector3[] x, Vector3[] a, int i, int j, bool stretch, float pull)
        {
            float rest = (a[i] - a[j]).Length();
            var d = x[j] - x[i];
            float length = d.Length();
            if (length < 1e-6f) return;
            float want;
            if (stretch)
            {
                if (length < rest * 0.9f) want = rest * 0.9f;
                else if (length > rest * 1.1f) want = rest * 1.1f;
                else return;
            }
            else want = length + (rest - length) * pull;
            var fix = d * ((length - want) / length);
            if (i == 0) x[j] -= fix;
            else { x[i] += fix * 0.5f; x[j] -= fix * 0.5f; }
        }

        // Per particle, its offset from its rest place in the anchor's frame: the mean offset along gravity (the sag, metres; the
        // rest of the mean offset is the animators' styling of the pose, not physics, and isn't matched), the spread about the
        // mean offset (the swing, metres) and the RMS speed of the offset (m/s). The first sixth of a second is left out.
        static (float sag, float spread, float speed)[] Stats(Vector3[][] places, Track t)
        {
            int frames = places.Length, n = places[0].Length, skip = Math.Min(10, frames / 4), count = frames - skip;
            var result = new (float, float, float)[n];
            var off = new Vector3[frames];
            var down = new Vector3[frames];
            for (int f = 0; f < frames; f++) down[f] = Vector3.Normalize(Vector3.TransformNormal(new Vector3(0, -1, 0), t.Anchor[f]));
            for (int k = 0; k < n; k++)
            {
                for (int f = 0; f < frames; f++)
                {
                    off[f] = Vector3.Transform(places[f][k], t.Anchor[f]) - Vector3.Transform(t.Rest[f][k], t.Anchor[f]);
                }
                var mean = Vector3.Zero;
                for (int f = skip; f < frames; f++) mean += off[f];
                mean /= Math.Max(1, count);
                double spread = 0, speed = 0;
                for (int f = skip; f < frames; f++)
                {
                    spread += (off[f] - mean).LengthSquared();
                    if (f > skip) speed += ((off[f] - off[f - 1]) / Step).LengthSquared();
                }
                double sag = 0;
                for (int f = skip; f < frames; f++) sag += Vector3.Dot(off[f], down[f]);
                result[k] = ((float)(sag / Math.Max(1, count)), (float)Math.Sqrt(spread / Math.Max(1, count)), (float)Math.Sqrt(speed / Math.Max(1, count - 1)));
            }
            return result;
        }

        const float VelocityWeight = 1f / 30; // (a speed's error counts as the distance it covers in a 30 fps frame)

        static float Distance((float sag, float spread, float speed)[] a, (float sag, float spread, float speed)[] b)
        {
            float e = 0;
            for (int k = 1; k < a.Length; k++)
                e += (a[k].sag - b[k].sag) * (a[k].sag - b[k].sag) + (a[k].spread - b[k].spread) * (a[k].spread - b[k].spread) + (a[k].speed - b[k].speed) * (a[k].speed - b[k].speed) * VelocityWeight * VelocityWeight;
            return e;
        }
    }
}
