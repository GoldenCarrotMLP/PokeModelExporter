using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using PokeModelExporter.Export;
using PokeModelExporter.Model;
using PokeModelExporter.Scarlet;

namespace PokeModelExporter.Sword
{
    // Sword/Shield clips onto a Scarlet/Violet model of the same Pokemon (SvExporter.Options.Extend): the rigs are the same
    // (every SwSh joint has an SV node with the same parent and rest pose; SwSh in centimetres, SV in metres; SV added
    // eyelid bones), so a clip plays once its bones are renamed by the structural map and its translations are x0.01.
    // Added per species: its signature clips (SwshSignatures: Cinderace's ba50_wideuse01 for Pyro Ball) as
    // "swsh_<clip>", the SwSh-only effect bones they move (EffWideUse01: the fireball on Cinderace's foot) as locators,
    // their sounds and impact events in SV's terms, and their faces: SwSh's texture-swapped eyes and mouths
    // (SwshFace) baked into the SV face clips' bone poses, frame by frame.
    public static class SwshImport
    {
        public const string Prefix = "swsh_";

        // The clips' one-letter side meshes (pm0843_00_LWingSkin) onto SV's left_ / right_ ones (Visibility's sides), as
        // UsumZClips.SideMeshNames does for the 3DS motions: Decidueye's Spirit Shackle spreads its wings (LWingSkin /
        // RWingSkin shown, the cloak and cap hidden 2-218); before only ArrowSkin matched and the cloak stayed closed. Set by
        // the host (PokeSim's SwshResearch.SwshSideMeshes; part of the owners' stamp there).
        public static bool SideMeshNames = true;

        // (zs7 2026-11-28) The clip-free signatures (Drum Beating's ew778_poke_only, Dragon Energy, Meteor Assault, Dragon
        // Ascent...) start the user's motion by number: command 18 (reaction) id 8-17 -> the model's state-machine parameter
        // 4-13 (main 0xa55cdb0), command 23 by the motion slot; 4-7 = to_ba20_buturi01-04, 8-11 = to_ba21_tokusyu01-04
        // (0x8ed7610). Shield plays the owner's OWN clip of that slot (Rillaboom's ba21_tokusyu02 is its drum solo), which
        // Scarlet/Violet's models don't have (SV Rillaboom: attack01/02, rangeattack01/02). So an owner of a clip-free
        // signature carries its Sword/Shield attack clips as "swsh_ba20_buturi0N" / "swsh_ba21_tokusyu0N" (PokeSim's
        // StagePresenter.SwshAttackClip plays them first). Set by the host (SwshResearch.SwshSigOwnMotion; stamp " swshmotion").
        public static bool MotionClips = true;
        static readonly System.Text.RegularExpressions.Regex AttackClipName = new System.Text.RegularExpressions.Regex(@"^ba2[01]_(buturi|tokusyu)0[1-4]$");

        public sealed class MoveClip
        {
            public SwshSignatures.Entry Entry;
            public string Clip;      // the model's clip name ("swsh_ba50_wideuse01"), null when the model lacks it
            public int ClipFrame;    // the sequence frame the clip starts at
        }

        public sealed class Result
        {
            public readonly List<MoveClip> Moves = new List<MoveClip>();
            public readonly List<string> Clips = new List<string>();
            public readonly List<string> Notes = new List<string>();
            public float ModelHeight, BattleHeight; // metres: the model's own height and the battle's (SwshPack.BattleSize); 0 = unknown
            public SwshMaterialTracks.Context Materials; // (zs5) the clips' material tracks' palettes ("swshLayers")

            // actor.json's "moves": { "<move number>": { game, sequence, clip, clipFrame, frames, fps, effects, sounds, syncs } }.
            public void WriteManifest(JsonWriter w)
            {
                SwshMaterialTracks.WriteManifest(w, Materials); // (zs5)
                if (Moves.Count == 0) return;
                // (the frame its sequences' shots on "home" are measured in: MoveFxPlayer.DisplayScale)
                if (BattleHeight > 0 && ModelHeight > 0)
                    w.Name("swshModelHeight").Raw(ModelHeight.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture))
                        .Name("swshBattleHeight").Raw(BattleHeight.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture));
                WriteMoves(w, Moves);
            }

            // actor.json's "moves" alone (Sword/Shield's own models write theirs too: SwshModelExport).
            // (nec1: key "swshBorrowed" for SwshBorrow's)
            public static void WriteMoves(JsonWriter w, IEnumerable<MoveClip> moves, string key = "moves")
            {
                w.Name(key).BeginObject();
                foreach (var g in moves.GroupBy(m => m.Entry.Move))
                {
                    // One sequence per move (Moongeist Beam's ew713_1 / _2 are the same scene for both sides: the first).
                    var m = g.OrderBy(x => x.Clip == null ? 1 : 0).ThenBy(x => x.Entry.Sequence, StringComparer.Ordinal).First();
                    w.Name(m.Entry.Move.ToString(System.Globalization.CultureInfo.InvariantCulture)).BeginObject()
                        .Name("game").Value("sword-shield").Name("sequence").Value(m.Entry.Sequence)
                        .Name("frames").Value(m.Entry.Length).Name("fps").Value(60);
                    if (m.Clip != null) w.Name("clip").Value(m.Clip).Name("clipFrame").Value(m.ClipFrame);
                    SwshSignatures.WriteTimeline(w, m.Entry);
                    w.EndObject();
                }
                w.EndObject();
            }
        }

        // Adds to `sv` (an SV model with its clips loaded, before ScaleCompensation) what Sword/Shield has for it: the
        // signature moves `moves` names for its species, their clips and faces. `controller`: the SV model's (its face
        // layers and clip flags); null = no faces, no flags.
        public static Result Apply(ModelData sv, SvAnimController controller, SwshPack pack, IEnumerable<SwshSignatures.Entry> moves, Action<string> log = null, IEnumerable<string> extraClips = null)
        {
            var result = new Result();
            if (pack?.Bones == null) return result;
            (result.ModelHeight, result.BattleHeight) = pack.BattleSize;
            var sw = SwshReaders.Skeleton(pack.Model, pack.Bones);
            var map = StructuralMap(sv, sw);
            var entries = moves.ToList();
            // (extraClips: more of its clips by name, for checks: a clip with blinks and a talking mouth)
            var wanted = entries.SelectMany(e => e.Clips.Select(c => c.Clip)).Concat(extraClips ?? Enumerable.Empty<string>()).Distinct().ToList();
            // (zs7) the owner's own attack clips for its clip-free signatures (MotionClips)
            if (MotionClips && entries.Any(e => e.Clips.Count == 0))
                wanted.AddRange(pack.Clips.Keys.Where(k => AttackClipName.IsMatch(k) && !wanted.Contains(k)).OrderBy(k => k, StringComparer.Ordinal).ToList());
            // The effect bones the sequences hang their particles on, where SV has no such node: added as locators.
            foreach (var bone in entries.SelectMany(e => e.Effects).Select(f => f.Bone).Where(b => !string.IsNullOrEmpty(b)).Distinct())
                AddEffectBone(sv, sw, map, bone, result);
            // And the points its sequences anchor on by number, which Sword/Shield hangs on moving bones where Scarlet/Violet's
            // locators of the like name sit on the root: the hands (EffHand01 / 02 under the forearms' hand bones: Surging
            // Strikes' jabs) and the point over the head (EffOverHead01 under the head: its kick band). On SV's root-bound
            // eff_attack01 / 02 / eff_overhead01 the jabs' splashes hung in the air where Urshifu's body no longer was.
            if (entries.Count > 0)
                // (and the points the camera's anchors name, by the game's code: Docs/swsh-vfx-research.md "Command 50 read
                // from the game's code")
                foreach (var bone in new[] { "EffHand01", "EffHand02", "EffOverHead01", "EffCenter01", "EffFront01", "EffHeadCenter01", "EffFoot01", "EffFoot02", "EffEye01", "EffMouth01", "EffHorn01", "EffTail01" })
                    if (sw.Nodes.Any(n => n.Name == bone)) AddEffectBone(sv, sw, map, bone, result);
            var atlases = SwshFace.Measure(pack, log);
            var marks = Marks ? AddMarks(sv, pack, map, result) : null; // (zs4)
            // (zs5) every carried clip's material tracks (SwshMaterialTracks), the marks' materials left to MarkTracks
            SwshMaterialTracks.Context mats = null;
            if (SwshMaterialTracks.Enabled && pack.ModelFile != null)
                try { mats = result.Materials = SwshMaterialTracks.Prepare(sv, SwshModelReader.Read(pack.ModelFile, pack.Model), pack, same: false); }
                catch (Exception e) { result.Notes.Add("material tracks left out: " + e.Message); }
            var markMaterials = marks?.Select(m => m.SwMaterial).ToList();
            foreach (var clipName in wanted)
            {
                var data = pack.ReadClip(clipName);
                if (data == null) { result.Notes.Add($"{pack.Model} has no {clipName}"); continue; }
                var clip = SwshReaders.ReadClip(data, clipName);
                var renamed = Renamed(clip, map, Prefix + clipName);
                int onSv = renamed.Tracks.Count;
                renamed.Events = SvEvents(clip.Events);
                renamed.VisibilityTracks.AddRange(Visibility(SwshReaders.ReadVisibility(data), sv, SideMeshNames, inside: SideMeshNames));
                if (marks != null) MarkTracks(data, marks, renamed);
                if (mats != null) SwshMaterialTracks.AddTracks(mats, data, renamed, markMaterials);
                foreach (var a in atlases)
                    if (SwshFace.Openness(data, a, clip.FrameCount) is float[] open)
                        result.Notes.Add($"{renamed.Name}: {a.Layer} {BakeFace(sv, controller, renamed, a.Layer, open)}");
                sv.Animations.Add(renamed);
                result.Clips.Add(renamed.Name);
                // The face is the clip's own: no blinks over it, and (as SV's own attack clips) the look-at rests.
                if (controller != null) controller.ClipFlags[renamed.Name] = new List<string> { "blink_disable", "lookat_disable" };
                log?.Invoke($"{pack.Model}: {renamed.Name} {renamed.FrameCount} frames, {onSv} of {clip.Tracks.Count} tracks on SV bones, {renamed.VisibilityTracks.Count} meshes shown/hidden");
            }
            foreach (var e in entries)
            {
                var first = e.Clips.FirstOrDefault();
                string name = first.Clip != null && result.Clips.Contains(Prefix + first.Clip) ? Prefix + first.Clip : null;
                result.Moves.Add(new MoveClip { Entry = e, Clip = name, ClipFrame = first.Clip != null ? first.Frame : 0 });
            }
            if (mats != null) result.Notes.AddRange(mats.Notes);
            foreach (var n in result.Notes) log?.Invoke(n);
            return result;
        }

        // SwSh joint -> SV node with the same parent and rest pose (translations in cm vs m).
        public static Dictionary<string, string> StructuralMap(ModelData sv, ModelData sw, float unit = 0.01f)
        {
            var map = new Dictionary<string, string>();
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
                    float dr = Angle(n.Rotation, m.Rotation);
                    float score = dt * 100 + dr / 10; // a centimetre weighs like ten degrees
                    if (score < bestScore) { bestScore = score; best = k; bdt = dt; bdr = dr; }
                }
                if (best < 0 || bdt > 0.005f || bdr > 2f) continue;
                swToSv[i] = best; used.Add(best);
                map[n.Name] = sv.Nodes[best].Name;
            }
            return map;
        }

        static float Angle(Quaternion a, Quaternion b) =>
            (float)(2 * Math.Acos(Math.Min(1, Math.Abs(Quaternion.Dot(Quaternion.Normalize(a), Quaternion.Normalize(b))))) * 180 / Math.PI);

        // A SwSh bone SV lacks (an effect bone) under its parent's SV node, at its rest pose in metres; a locator so the
        // game finds it by name (IActorLocators: the effect hangs on it). Locators stay last in the node list.
        internal static void AddEffectBone(ModelData sv, ModelData sw, Dictionary<string, string> map, string bone, Result result)
        {
            if (sv.Nodes.Any(n => n.Name == bone)) return;
            // A joint Scarlet/Violet has under another name (Zacian-Crowned's FeelerI = feeler_a, the sword's grip, where
            // Behemoth Blade's ew781_sword01 / sword_light00 ride): a locator by the Sword/Shield name on that node, so the
            // effect finds it (before, the name was missing on the model and the blade's glow hung elsewhere).
            if (map.TryGetValue(bone, out var joint))
            {
                if (joint == bone) return;
                int jointIndex = sv.Nodes.FindIndex(n => n.Name == joint);
                if (jointIndex < 0) return;
                sv.Nodes.Add(new NodeData { Name = bone, Parent = jointIndex, IsLocator = true, LocatorSet = "swsh" });
                result.Notes.Add($"effect bone {bone} added on {joint}");
                return;
            }
            int i = sw.Nodes.FindIndex(n => n.Name == bone);
            if (i < 0) { result.Notes.Add($"effect bone {bone} not in the SwSh skeleton"); return; }
            var n0 = sw.Nodes[i];
            string parent = n0.Parent >= 0 && map.TryGetValue(sw.Nodes[n0.Parent].Name, out var p) ? p : null;
            int parentIndex = parent != null ? sv.Nodes.FindIndex(n => n.Name == parent) : -1;
            if (parentIndex < 0) { result.Notes.Add($"effect bone {bone}: its parent has no SV node"); return; }
            sv.Nodes.Add(new NodeData { Name = bone, Parent = parentIndex, Translation = n0.Translation * 0.01f, Rotation = n0.Rotation, Scale = n0.Scale, IsLocator = true, LocatorSet = "swsh" });
            map[bone] = bone;
            result.Notes.Add($"effect bone {bone} added under {parent}");
        }

        // (zs4 2026-11-28) Sword/Shield meshes a signature clip fades in that Scarlet/Violet's model doesn't have: Solgaleo's sun
        // mark on its forehead (pm0873_00_OffsetBSkin, material OffsetB: its ConstantAlpha 0 -> 1 over ba50_wideuse01's
        // frames 34-56, Sunsteel Strike's close-up) and Lunala's eye mark (pm0874_00_OffsetC_MarkSkin, material OffsetB: 178-240,
        // Moongeist Beam's). SV's Solgaleo / Lunala have no such mesh, so the mark never showed. The Sword/Shield mesh comes
        // across on the mapped joints (the rigs' rest poses agree within 5 mm), its own texture embedded (ModelData.ExtraFiles),
        // drawn unlit and blended, hidden by default; each clip that keys the material's ConstantAlpha shows it (visibility) and
        // fades it (material track "SwshAlpha"). Set by the host (PokeSim's SwshResearch.SwshMarkMeshes; " swshmarks" in the
        // owners' stamp).
        public static bool Marks = true;
        // Lunala's wing and head glow too (pm0874_00_OffsetE_Head / OffsetF_WingA / OffsetG_WingBSkin, material BodyBInc01: a white
        // blob in a mirrored texture's corner, its UV scale 4 -> 0.4 over 280-314 of ba50_wideuse01: the wings fill with white
        // light as Lunala charges in the sky, Shield's capture 290-350); its texture unfolded 2 x 2 (the mirror; UVScaleOffset
        // track at half), shown from the scale's first change.
        static readonly (string Model, string Mesh)[] MarkMeshes = { ("pm0873_00", "pm0873_00_OffsetBSkin"), ("pm0874_00", "pm0874_00_OffsetC_MarkSkin"),
            ("pm0874_00", "pm0874_00_OffsetE_HeadSkin"), ("pm0874_00", "pm0874_00_OffsetF_WingASkin"), ("pm0874_00", "pm0874_00_OffsetG_WingBSkin") };

        sealed class Mark { public string SwMaterial, SvMesh, SvMaterial; public bool Mirrored; public float ScaleU = 1, ScaleV = 1; }

        static List<Mark> AddMarks(ModelData sv, SwshPack pack, Dictionary<string, string> map, Result result)
        {
            var wanted = MarkMeshes.Where(m => pack.Model != null && pack.Model.StartsWith(m.Model, StringComparison.Ordinal)).ToList();
            if (wanted.Count == 0 || pack.ModelFile == null) return null;
            var read = SwshModelReader.Read(pack.ModelFile, pack.Model);
            var sw = read.Model;
            var bySkin = new Dictionary<int, int>(); // SwSh skin index -> SwSh node
            for (int i = 0; i < sw.Nodes.Count; i++) if (sw.Nodes[i].SkinIndex >= 0) bySkin[sw.Nodes[i].SkinIndex] = i;
            int SvSkin(int swNode) // the SV skin joint of a SwSh node: its mapped node, else its nearest mapped skinned ancestor's
            {
                for (int n = swNode; n >= 0; n = sw.Nodes[n].Parent)
                    if (map.TryGetValue(sw.Nodes[n].Name, out var svName) && sv.Nodes.FirstOrDefault(x => x.Name == svName) is NodeData node && node.SkinIndex >= 0)
                        return node.SkinIndex;
                return -1;
            }
            var marks = new List<Mark>();
            foreach (var (_, meshName) in wanted)
            {
                var mesh = sw.Meshes.FirstOrDefault(m => m.Name == meshName);
                var material = mesh?.SubMeshes.FirstOrDefault()?.Material;
                var swMat = read.Materials.FirstOrDefault(m => m.Name == material);
                string tex = swMat?.Texture("Col0Tex");
                var entry = tex != null ? pack.Archive.Find(tex + ".bntx") : null;
                if (mesh?.Joints == null || entry == null) { result.Notes.Add($"mark {meshName}: no mesh, skin or texture"); continue; }
                var joints = new int[mesh.Joints.Length];
                bool ok = true;
                for (int k = 0; k < joints.Length; k++)
                {
                    if (mesh.Weights[k] <= 0) { joints[k] = 0; continue; }
                    int j = bySkin.TryGetValue(mesh.Joints[k], out var swNode) ? SvSkin(swNode) : -1;
                    if (j < 0) { ok = false; break; }
                    joints[k] = j;
                }
                if (!ok) { result.Notes.Add($"mark {meshName}: a joint has no SV node"); continue; }
                string key = meshName.Substring(pack.Model.Length).Trim('_').Replace("Skin", "").ToLowerInvariant();
                var (wrapU, wrapV) = swMat.Textures.TryGetValue("Col0Tex", out var tw) ? (tw.WrapU, tw.WrapV) : (0, 0);
                var m2 = new Mark { SwMaterial = material, SvMesh = $"{sv.Name}_swsh_{key}_mesh_shape", SvMaterial = "swsh_" + key,
                    Mirrored = wrapU == 2 && wrapV == 2, ScaleU = swMat.Value("ColorUVScaleU", 1), ScaleV = swMat.Value("ColorUVScaleV", 1) };
                string file = "swsh_" + tex + ".bntx";
                sv.ExtraFiles ??= new Dictionary<string, byte[]>();
                sv.ExtraFiles[file] = pack.Archive.Read(entry);
                var md = new MaterialData { Name = m2.SvMaterial, Shader = "Unlit", AlphaType = "Transparent", Textures = { ["BaseColorMap"] = file } };
                // (a mirrored texture as SvMaterialBaker.Unfold draws it: 2 x 2 tiles, mirrored on the odd ones; the UV track at half)
                if (m2.Mirrored) { md.Wraps["BaseColorMap"] = (6u, 6u); md.Colors["UVScaleOffset"] = new Vector4(2, 2, 0, 0); }
                sv.Materials.Add(md);
                var positions = mesh.Positions;
                if (MarkLift > 0 && mesh.Normals != null)
                {
                    var (lifted, moved, deepest) = Lift(sv, mesh.Positions, mesh.Normals, MarkLift);
                    positions = lifted;
                    result.Notes.Add($"mark {meshName}: {moved} of {positions.Length} vertices lifted off Scarlet/Violet's surface (deepest {deepest * 1000:0.0} mm under it)");
                }
                sv.Meshes.Add(new MeshData
                {
                    Name = m2.SvMesh, Hidden = true, Positions = positions, Normals = mesh.Normals, TexCoords = mesh.TexCoords.Take(1).ToList(),
                    Joints = joints, Weights = mesh.Weights,
                    SubMeshes = { new SubMeshData { Material = m2.SvMaterial, Indices = mesh.SubMeshes[0].Indices } },
                });
                marks.Add(m2);
                result.Notes.Add($"mark {meshName} -> {m2.SvMesh} ({mesh.Positions.Length} vertices, {tex})");
            }
            return marks.Count > 0 ? marks : null;
        }

        // (zs6 2026-11-28, owner: Lunala's "grey bubble" is pm0874_00_00_wing_a / wing_b and the swsh_offsetf_winga / wingb marks
        // Z-fighting) A mark lies on the same surface as Scarlet/Violet's own mesh (the wing light over the wing), so the two fought
        // for the depth. Each mark vertex is moved along its normal to sit at least MarkLift (metres) in front of the nearest
        // Scarlet/Violet surface facing the same way (within 5 cm); the rigs skin the two meshes a little differently, hence the
        // margin. 0 = as before (zs4). Set by the host (PokeSim's SwshResearch.SwshMarkLift; part of the " swshmarks" stamp).
        public static float MarkLift = 0.006f;

        static (Vector3[] Positions, int Moved, float Deepest) Lift(ModelData sv, Vector3[] positions, Vector3[] normals, float margin)
        {
            const float Cell = 0.05f;
            (int, int, int) CellOf(Vector3 p) => ((int)Math.Floor(p.X / Cell), (int)Math.Floor(p.Y / Cell), (int)Math.Floor(p.Z / Cell));
            var grid = new Dictionary<(int, int, int), List<(Vector3 A, Vector3 B, Vector3 C, Vector3 N)>>();
            foreach (var m in sv.Meshes)
            {
                if (m.Positions == null || m.Hidden) continue;
                foreach (var sub in m.SubMeshes)
                    for (int t = 0; t + 2 < sub.Indices.Length; t += 3)
                    {
                        Vector3 a = m.Positions[sub.Indices[t]], b = m.Positions[sub.Indices[t + 1]], c = m.Positions[sub.Indices[t + 2]];
                        var n = Vector3.Cross(b - a, c - a);
                        if (m.Normals != null) n = m.Normals[sub.Indices[t]] + m.Normals[sub.Indices[t + 1]] + m.Normals[sub.Indices[t + 2]];
                        if (n.LengthSquared() < 1e-20f) continue;
                        n = Vector3.Normalize(n);
                        var (x0, y0, z0) = CellOf(Vector3.Min(a, Vector3.Min(b, c))); var (x1, y1, z1) = CellOf(Vector3.Max(a, Vector3.Max(b, c)));
                        if ((long)(x1 - x0 + 1) * (y1 - y0 + 1) * (z1 - z0 + 1) > 512) continue;
                        for (int x = x0; x <= x1; x++) for (int y = y0; y <= y1; y++) for (int z = z0; z <= z1; z++)
                        {
                            if (!grid.TryGetValue((x, y, z), out var list)) grid[(x, y, z)] = list = new List<(Vector3, Vector3, Vector3, Vector3)>();
                            list.Add((a, b, c, n));
                        }
                    }
            }
            var result = (Vector3[])positions.Clone();
            int moved = 0; float deepest = 0;
            for (int i = 0; i < positions.Length; i++)
            {
                var p = positions[i];
                var n = normals[i].LengthSquared() > 1e-12f ? Vector3.Normalize(normals[i]) : Vector3.Zero;
                if (n == Vector3.Zero) continue;
                var (cx, cy, cz) = CellOf(p);
                float best = float.MaxValue, height = 0;
                for (int x = cx - 1; x <= cx + 1; x++) for (int y = cy - 1; y <= cy + 1; y++) for (int z = cz - 1; z <= cz + 1; z++)
                {
                    if (!grid.TryGetValue((x, y, z), out var list)) continue;
                    foreach (var (a, b, c, tn) in list)
                    {
                        if (Vector3.Dot(tn, n) < 0.3f) continue; // (the other side of the wing)
                        var w = SwshMaterialTracks.Closest(p, a, b, c);
                        var q = a * w.X + b * w.Y + c * w.Z;
                        float d = Vector3.Distance(p, q);
                        if (d < best) { best = d; height = Vector3.Dot(p - q, n); }
                    }
                }
                if (best > Cell || height >= margin) continue;
                result[i] = p + n * (margin - height);
                moved++;
                deepest = Math.Max(deepest, -height);
            }
            return (result, moved, deepest);
        }

        // A clip's ConstantAlpha keys of each mark's material: shown while above 0 (visibility) and its alpha ("SwshAlpha", r);
        // or its colour UV scale / translation: shown from the key before the first change, as UVScaleOffset (half when unfolded).
        static void MarkTracks(byte[] gfbanm, List<Mark> marks, AnimationData clip)
        {
            var channels = SwshReaders.ReadMaterialTracks(gfbanm);
            foreach (var mark in marks)
            {
                Keys<float> Ch(string name) => channels.FirstOrDefault(c => c.Material == mark.SwMaterial && c.Name == name)?.X;
                var su = Ch("ColorUVScaleU"); var sv2 = Ch("ColorUVScaleV"); var tu = Ch("ColorUVTranslateU"); var tv = Ch("ColorUVTranslateV");
                var uvKeys = new[] { su, sv2, tu, tv }.Where(k => k != null && k.Values.Distinct().Count() > 1).ToList();
                if (uvKeys.Count > 0)
                {
                    float first = uvKeys.Min(k => { for (int i = 1; i < k.Values.Length; i++) if (Math.Abs(k.Values[i] - k.Values[0]) > 1e-3f) return k.Times[i - 1]; return float.MaxValue; });
                    float half = mark.Mirrored ? 0.5f : 1;
                    // (the unfolded texture's game origin sits at v 0.5: SvMaterialBaker.Unfold's rows run top-down, the game's v bottom-up)
                    Keys<float> Scaled(Keys<float> k, float fallback, float add = 0) => k == null ? new Keys<float> { Times = new[] { 0f }, Values = new[] { fallback * half + add } }
                        : new Keys<float> { Times = k.Times, Values = k.Values.Select(v => v * half + add).ToArray() };
                    clip.VisibilityTracks.Add(new VisibilityTrackData { Mesh = mark.SvMesh, Keys = new Keys<bool> { Times = new[] { 0f, first }, Values = new[] { false, true } } });
                    if (SwshMaterialTracks.Enabled)
                    {
                        // (zs5) the game samples at (uv - translation) x scale, so the offset is -translation x scale (zs4 had + translation
                        // unscaled: Lunala's ColorUVTranslateV 0 -> 0.106 put the end's light 0.15 of the texture off its corner, the
                        // wings' upper halves stayed dark at Shield's 310-330)
                        var uvTimes = new[] { su, sv2, tu, tv }.Where(k => k != null).SelectMany(k => k.Times).Distinct().OrderBy(t => t).ToArray();
                        float At(Keys<float> k, float t, float fallback)
                        {
                            if (k == null || k.Times.Length == 0) return fallback;
                            if (t <= k.Times[0]) return k.Values[0];
                            for (int i = 1; i < k.Times.Length; i++)
                                if (t < k.Times[i]) return k.Values[i - 1] + (k.Values[i] - k.Values[i - 1]) * (t - k.Times[i - 1]) / (k.Times[i] - k.Times[i - 1]);
                            return k.Values[k.Values.Length - 1];
                        }
                        Keys<float> Of(Func<float, float> f) => new Keys<float> { Times = uvTimes, Values = uvTimes.Select(f).ToArray() };
                        clip.MaterialTracks.Add(new MaterialTrackData { Mesh = mark.SvMesh, Material = mark.SvMaterial, Parameter = "UVScaleOffset",
                            R = Of(t => At(su, t, mark.ScaleU) * half), G = Of(t => At(sv2, t, mark.ScaleV) * half),
                            B = Of(t => -At(tu, t, 0) * At(su, t, mark.ScaleU) * half),
                            A = Of(t => -At(tv, t, 0) * At(sv2, t, mark.ScaleV) * half + (mark.Mirrored ? 0.5f : 0)) });
                        continue;
                    }
                    clip.MaterialTracks.Add(new MaterialTrackData { Mesh = mark.SvMesh, Material = mark.SvMaterial, Parameter = "UVScaleOffset",
                        R = Scaled(su, mark.ScaleU), G = Scaled(sv2, mark.ScaleV), B = Scaled(tu, 0), A = Scaled(tv, 0, mark.Mirrored ? 0.5f : 0) });
                    continue;
                }
                var a = Ch("ConstantAlpha");
                if (a == null || a.Values.All(v => v <= 0.001f)) continue;
                var times = new List<float>(); var shown = new List<bool>();
                for (int i = 0; i < a.Values.Length; i++)
                {
                    bool on = a.Values[i] > 0.001f;
                    if (shown.Count == 0 || shown[shown.Count - 1] != on)
                    {
                        // (shown from the key before the first non-zero one: the fade starts from there)
                        times.Add(on && i > 0 ? a.Times[i - 1] : a.Times[i]); shown.Add(on);
                    }
                }
                clip.VisibilityTracks.Add(new VisibilityTrackData { Mesh = mark.SvMesh, Keys = new Keys<bool> { Times = times.ToArray(), Values = shown.ToArray() } });
                clip.MaterialTracks.Add(new MaterialTrackData { Mesh = mark.SvMesh, Material = mark.SvMaterial, Parameter = "SwshAlpha", R = a });
            }
        }

        internal static AnimationData Renamed(AnimationData clip, Dictionary<string, string> map, string name)
        {
            var outClip = new AnimationData { Name = name, FramesPerSecond = clip.FramesPerSecond, FrameCount = clip.FrameCount, Loop = clip.Loop };
            foreach (var t in clip.Tracks)
            {
                if (!map.TryGetValue(t.Bone, out var to)) continue;
                outClip.Tracks.Add(new BoneTrackData
                {
                    Bone = to,
                    Rotation = t.Rotation,
                    Scale = t.Scale,
                    Translation = t.Translation == null ? null : new Keys<Vector3> { Times = t.Translation.Times, Values = t.Translation.Values.Select(v => v * 0.01f).ToArray() },
                });
            }
            return outClip;
        }

        // SwSh's events in the terms PokeSim reads SV's: Pokemon/EffectStart -> the Pokemon_EffectStart trigger (where the
        // effect starts, ModelManifest's Impact), the cry (Play_PV_<dex>...) -> Audio/PokeVoiceEvent, the shared whooshes
        // and thuds (Play_PM_Common_*) -> Audio/PostEvent in SV's upper-case names. The species' own steps and landings
        // (Play_815_Step) have no SV event: kept as they are (nothing plays them).
        internal static List<AnimationEvent> SvEvents(List<AnimationEvent> events)
        {
            var list = new List<AnimationEvent>();
            foreach (var e in events)
            {
                if (e.Type == "Pokemon/EffectStart")
                {
                    var ev = new AnimationEvent { Type = "System/SetTriggerParameter", StartFrame = e.StartFrame, DurationFrames = 0 };
                    ev.Parameters["ParameterName"] = "Pokemon_EffectStart";
                    list.Add(ev);
                }
                else if (e.Type == "Sound/Wwise" && e.Parameters.TryGetValue("PostEvent", out var name) && name != null)
                {
                    var ev = new AnimationEvent { StartFrame = e.StartFrame, DurationFrames = 0 };
                    if (name.StartsWith("Play_PV_", StringComparison.OrdinalIgnoreCase))
                    {
                        ev.Type = "Audio/PokeVoiceEvent";
                        ev.Parameters["VoiceType"] = "ATK";
                    }
                    else if (name.StartsWith("Play_PM_Common_", StringComparison.OrdinalIgnoreCase))
                    {
                        ev.Type = "Audio/PostEvent";
                        ev.Parameters["EventName"] = name.ToUpperInvariant();
                    }
                    else { ev.Type = "SwSh/Wwise"; ev.Parameters["EventName"] = name; }
                    list.Add(ev);
                }
                else list.Add(e);
            }
            return list;
        }

        // SwSh mesh names (pm0956_00_00_StoneSkin) to SV's (pm0956_00_00_stone_mesh_shape): compared without case,
        // underscores and the "Skin" / "_mesh_shape" endings.
        // sides: a name the SV model lacks is tried again with a leading one-letter side spelt out (Ultra Sun/Moon's
        // pm0843_00_LWingSkin -> left_wing: UsumZClips.SideMeshNames).
        // inside (with sides): the side letter may also sit inside the name (Zygarde-Complete's WingRBBSkin -> wing_right_bb,
        // Core Enforcer's wings swapped at 110: zs2 2026-11-28); only Sword/Shield's own clips ask for it.
        internal static IEnumerable<VisibilityTrackData> Visibility(List<VisibilityTrackData> tracks, ModelData sv, bool sides = false, bool inside = false)
        {
            string Key(string s)
            {
                s = s.ToLowerInvariant();
                foreach (var end in new[] { "_mesh_shape", "skin", "shape", "mesh" }) if (s.EndsWith(end)) s = s.Substring(0, s.Length - end.Length);

                // (the model prefix: pmNNNN_FF_VV_)
                var parts = s.Split('_').Where(p => !(p.StartsWith("pm") && p.Length == 6) && !(p.Length == 2 && p.All(char.IsDigit))).ToArray();
                return string.Concat(parts);
            }
            var svByKey = new Dictionary<string, string>();
            foreach (var m in sv.Meshes) { var k = Key(m.Name); if (!svByKey.ContainsKey(k)) svByKey[k] = m.Name; }
            foreach (var t in tracks)
            {
                string k = Key(t.Mesh);
                if (!svByKey.TryGetValue(k, out var svName) && sides && k.Length > 1 && (k[0] == 'l' || k[0] == 'r'))
                    svByKey.TryGetValue((k[0] == 'l' ? "left" : "right") + k.Substring(1), out svName);
                if (svName == null && sides && inside)
                    for (int i = 1; i < k.Length && svName == null; i++)
                        if (k[i] == 'l' || k[i] == 'r')
                            svByKey.TryGetValue(k.Substring(0, i) + (k[i] == 'l' ? "left" : "right") + k.Substring(i + 1), out svName);
                if (svName != null) yield return new VisibilityTrackData { Mesh = svName, Fixed = t.Fixed, Keys = t.Keys };
            }
        }

        // The SwSh clip's face (openness per frame, 0 shut .. 1 open) as the SV face clip's bone poses: per frame, the
        // SV face clip (eye01 / mouth01) is sampled at the time its poses give that openness (eye: open 1, halfclose 0.5,
        // close 0; mouth: open 1, close 0; between poses, between their times) and its moving bones are keyed into the
        // clip. Left alone when the clip already moves those bones itself (Cinderace's mouth is a jaw in SwSh too).
        internal static string BakeFace(ModelData sv, SvAnimController controller, AnimationData clip, string layer, float[] open)
        {
            var face = controller?.Faces.FirstOrDefault(f => f.Name == (layer == "eye" ? "eye01" : "mouth01"));
            if (face == null) return "no SV face layer";
            var faceClip = sv.Animations.FirstOrDefault(a => a.Name == face.Clip);
            if (faceClip == null) return $"SV face clip {face.Clip} not loaded";
            // (openness, normalized time) of its poses, by name.
            var points = new List<(float Open, float Time)>();
            foreach (var p in face.Poses)
            {
                string n = p.Name.ToLowerInvariant();
                float? o = n.Contains("half") ? 0.5f : n.Contains("close") ? 0f : n.Contains("open") ? 1f : (float?)null;
                if (o != null) points.Add((o.Value, p.Time));
            }
            if (points.Count < 2) return "the SV face layer has no open / close poses";
            points = points.OrderBy(p => p.Open).ToList();
            float TimeFor(float o)
            {
                if (o <= points[0].Open) return points[0].Time;
                for (int i = 0; i + 1 < points.Count; i++)
                    if (o <= points[i + 1].Open)
                    {
                        float u = (o - points[i].Open) / Math.Max(1e-4f, points[i + 1].Open - points[i].Open);
                        return points[i].Time + (points[i + 1].Time - points[i].Time) * u;
                    }
                return points[points.Count - 1].Time;
            }
            // The face clip's moving bones (it also keys bones it holds still: those stay the body clip's).
            var moving = faceClip.Tracks.Where(t => Moves(t)).ToList();
            if (moving.Count == 0) return $"SV {face.Clip} moves no bone (a texture face): not baked";
            var keyed = new HashSet<string>(clip.Tracks.Where(t => Moves(t)).Select(t => t.Bone));
            if (moving.Any(t => keyed.Contains(t.Bone))) return "the clip moves those bones itself";
            float span = Math.Max(1, faceClip.FrameCount - 1);
            foreach (var t in moving)
            {
                clip.Tracks.RemoveAll(x => x.Bone == t.Bone);
                var times = new float[open.Length];
                var rot = t.Rotation != null ? new Quaternion[open.Length] : null;
                var pos = t.Translation != null ? new Vector3[open.Length] : null;
                var scl = t.Scale != null ? new Vector3[open.Length] : null;
                for (int f = 0; f < open.Length; f++)
                {
                    times[f] = f;
                    float at = TimeFor(open[f]) * span;
                    if (rot != null) rot[f] = Sample(t.Rotation, at);
                    if (pos != null) pos[f] = Sample(t.Translation, at);
                    if (scl != null) scl[f] = Sample(t.Scale, at);
                }
                clip.Tracks.Add(new BoneTrackData
                {
                    Bone = t.Bone,
                    Rotation = rot == null ? null : new Keys<Quaternion> { Times = times, Values = rot },
                    Translation = pos == null ? null : new Keys<Vector3> { Times = times, Values = pos },
                    Scale = scl == null ? null : new Keys<Vector3> { Times = times, Values = scl },
                });
            }
            int shut = open.Count(o => o < 0.25f);
            return $"baked onto {moving.Count} SV bones from {face.Clip} ({shut} of {open.Length} frames shut)";
        }

        static bool Moves(BoneTrackData t)
        {
            bool Varies<T>(Keys<T> k, Func<T, T, bool> differ) => k != null && k.Values.Length > 1 && k.Values.Any(v => differ(v, k.Values[0]));
            return Varies(t.Rotation, (a, b) => Angle(a, b) > 0.05f)
                || Varies(t.Translation, (a, b) => Vector3.Distance(a, b) > 1e-5f)
                || Varies(t.Scale, (a, b) => Vector3.Distance(a, b) > 1e-5f);
        }

        static Quaternion Sample(Keys<Quaternion> k, float f)
        {
            int i = Index(k.Times, f, out float u);
            return i + 1 < k.Values.Length ? Quaternion.Normalize(Quaternion.Slerp(k.Values[i], k.Values[i + 1], u)) : k.Values[i];
        }

        static Vector3 Sample(Keys<Vector3> k, float f)
        {
            int i = Index(k.Times, f, out float u);
            return i + 1 < k.Values.Length ? Vector3.Lerp(k.Values[i], k.Values[i + 1], u) : k.Values[i];
        }

        static int Index(float[] times, float f, out float u)
        {
            u = 0;
            if (times.Length == 1 || f <= times[0]) return 0;
            for (int i = 0; i + 1 < times.Length; i++)
                if (f < times[i + 1]) { u = (f - times[i]) / (times[i + 1] - times[i]); return i; }
            return times.Length - 1;
        }
    }
}

namespace PokeModelExporter.Sword
{
    // Sword/Shield as a source of extras for Scarlet/Violet's models (SvExporter.Options.Extend): the signature index,
    // made once, and per species the hook that adds its clips. Thread-safe (conversions run side by side).
    public sealed class SwshSource : System.IDisposable
    {
        public readonly SwshGame Game;
        readonly object _lock = new object();
        System.Collections.Generic.List<SwshSignatures.Entry> _index;

        public SwshSource(SwshGame game) { Game = game; }

        public static SwshSource TryOpen(string gameFolder, string oodlePath)
        {
            var game = SwshGame.TryOpen(gameFolder, oodlePath);
            return game != null ? new SwshSource(game) : null;
        }

        // A move effect's particles (archive/battle/effect/<name>.gfpak -> its VFXB .ptcl), null when missing: the engine
        // decodes their textures and primitives into its cache (FxGameCache, the "swsh:" sources of textures.json).
        // Any other path (wave 5: the move scene models, SwshEffectModel) reads that file as it is, and a path ending in '/'
        // lists the folder's file names, one per line.
        string _pakPath;
        Gfpak _pak;

        public byte[] ReadParticle(string binPath)
        {
            if (binPath == null) return null;
            if (binPath.EndsWith("/", System.StringComparison.Ordinal))
                lock (_lock) return System.Text.Encoding.UTF8.GetBytes(string.Join("\n", Game.Folder(binPath.TrimEnd('/'), "*").Keys));
            // "<archive>.gfpak/<entry name>": one entry of an archive by its name (the battle fields' textures and clips:
            // SwshField); the last archive opened is kept.
            int pak = binPath.IndexOf(".gfpak/", System.StringComparison.OrdinalIgnoreCase);
            if (pak > 0)
                lock (_lock)
                {
                    string archive = binPath.Substring(0, pak + 6), entry = binPath.Substring(pak + 7);
                    if (_pakPath != archive)
                    {
                        var bytes = Game.Read(archive);
                        _pak = bytes != null ? new Gfpak(bytes, Game.Oodle) : null;
                        _pakPath = archive;
                    }
                    var e = _pak?.Find(entry);
                    return e != null ? _pak.Read(e) : null;
                }
            if (!binPath.EndsWith(".gfpak", System.StringComparison.OrdinalIgnoreCase))
                lock (_lock) return Game.Read(binPath);
            lock (_lock)
            {
                string file = Game.FindFile(binPath);
                return file != null ? Vfx.SwshParticles.Load(file, Game.Oodle) : null;
            }
        }

        public System.Collections.Generic.List<SwshSignatures.Entry> Index(System.Action<string> log = null)
        {
            lock (_lock) return _index ??= SwshSignatures.Build(Game, log);
        }

        // The signature moves Sword/Shield gives this species and form (SV's form numbers follow the same order).
        public System.Collections.Generic.List<SwshSignatures.Entry> MovesOf(int species, int form) =>
            System.Linq.Enumerable.ToList(System.Linq.Enumerable.Where(Index(), e => e.Owners.Contains((species, form))));

        // (usg2 2026-11-28, owner: "Lets do B, more faithful") Necrozma Dusk Mane / Dawn Wings play Ultra Sun/Moon's own scenes for
        // Sunsteel Strike / Moongeist Beam (scripts 1062 / 1063, Battle.cro 0x39574) with their own clip from Sword/Shield: Shield
        // carries both forms (pm0865_12 / _13) with a ba50_wideuse01 each (841 / 381 frames at 60 fps = the 3DS's slot 9 / 13,
        // 420 / 190 frames at 30), which no Sword/Shield sequence plays. Added as "swsh_ba50_wideuse01" by the structural map (same
        // rig) and registered as actor.json "usumSignatures" (UsumZClips.WriteSignature). Off (UsumSignatures = false): as before.
        public static bool UsumSignatures = true;
        public static readonly System.Collections.Generic.Dictionary<(int Species, int Form), (int Move, string Clip, int Script)> UsumSignatureClips =
            new System.Collections.Generic.Dictionary<(int, int), (int, string, int)>
            {
                [(800, 1)] = (713, "ba50_wideuse01", 1062), // Necrozma-Dusk-Mane: Sunsteel Strike
                [(800, 2)] = (714, "ba50_wideuse01", 1063), // Necrozma-Dawn-Wings: Moongeist Beam
            };

        // The Ultra Sun/Moon signature hook for a species and form (null when none): its own Sword/Shield clip + "usumSignatures".
        System.Func<PokeModelExporter.Model.ModelData, PokeModelExporter.Scarlet.SvAnimController, System.Action<PokeModelExporter.Export.JsonWriter>> UsumSignatureFor(int species, int form, int gender, System.Action<string> log)
        {
            if (!UsumSignatures || !UsumSignatureClips.TryGetValue((species, form), out var sig)) return null;
            return (model, controller) =>
            {
                SwshPack pack;
                lock (_lock)
                {
                    var m = Game.Find(species, form, gender) ?? Game.Find(species, form, 0);
                    pack = m != null ? Game.OpenPack(m) : null;
                }
                if (pack == null) return null;
                var r = SwshImport.Apply(model, controller, pack, new System.Collections.Generic.List<SwshSignatures.Entry>(), log, new[] { sig.Clip });
                string clip = SwshImport.Prefix + sig.Clip;
                var data = System.Linq.Enumerable.FirstOrDefault(model.Animations, a => a.Name == clip);
                if (data == null) { log?.Invoke($"#{species}-{form}: {pack.Model} has no {sig.Clip}: no Ultra Sun/Moon signature"); return null; }
                log?.Invoke($"#{species}-{form}: Ultra Sun/Moon signature {sig.Move} (script {sig.Script}) with {pack.Model}'s own {sig.Clip}, {data.FrameCount} frames");
                return w => { SwshMaterialTracks.WriteManifest(w, r.Materials); PokeModelExporter.Ctr.UsumZClips.WriteSignature(w, sig.Move, sig.Script, clip, 0, data.FrameCount, 60, -1, speedBaked: false); };
            };
        }

        // (nec1 2026-11-28) The borrowed Sword/Shield signature hook (SwshBorrow.Fallbacks), null when none.
        System.Func<PokeModelExporter.Model.ModelData, PokeModelExporter.Scarlet.SvAnimController, System.Action<PokeModelExporter.Export.JsonWriter>> BorrowFor(int species, int form, int gender, System.Action<string> log)
        {
            if (!SwshBorrow.Has(species, form)) return null;
            var (move, donorSpecies, donorForm) = SwshBorrow.Fallbacks[(species, form)];
            var entries = System.Linq.Enumerable.ToList(System.Linq.Enumerable.Where(MovesOf(donorSpecies, donorForm), e => e.Move == move && e.Clips.Count > 0));
            if (entries.Count == 0) { log?.Invoke($"#{species}-{form}: no Sword/Shield signature {move} on #{donorSpecies} to borrow"); return null; }
            return (model, controller) =>
            {
                SwshPack own, donor;
                lock (_lock)
                {
                    var m = Game.Find(species, form, gender) ?? Game.Find(species, form, 0);
                    var d = Game.Find(donorSpecies, donorForm, 0);
                    own = m != null ? Game.OpenPack(m) : null;
                    donor = d != null ? Game.OpenPack(d) : null;
                }
                return SwshBorrow.Apply(model, controller, own, donor, entries, log);
            };
        }

        // The hook for SvExporter.Options.Extend; null when Sword/Shield has nothing for it.
        public System.Func<PokeModelExporter.Model.ModelData, PokeModelExporter.Scarlet.SvAnimController, System.Action<PokeModelExporter.Export.JsonWriter>> ExtendFor(int species, int form, int gender, System.Action<string> log = null, System.Collections.Generic.IEnumerable<string> extraClips = null)
        {
            var moves = MovesOf(species, form);
            // (usg2) a form with an Ultra Sun/Moon signature and no Sword/Shield one (Necrozma Dusk Mane / Dawn Wings)
            // (nec1) and Solgaleo's / Lunala's signature borrowed for when that scene can't play (SwshBorrow)
            if (moves.Count == 0 && extraClips == null) return PokeModelExporter.Ctr.UsumZClips.Both(UsumSignatureFor(species, form, gender, log), BorrowFor(species, form, gender, log));
            if (moves.Count == 0 && extraClips == null) return null;
            return (model, controller) =>
            {
                SwshPack pack;
                lock (_lock)
                {
                    var m = Game.Find(species, form, gender);
                    pack = m != null ? Game.OpenPack(m) : null;
                }
                // (a species Sword/Shield doesn't have, given a clip-free signature by SwshSignatures' own table: Greninja's Water
                // Shuriken) its "moves" alone
                if (pack == null) return System.Linq.Enumerable.All(moves, e => e.Clips.Count == 0) ? ClipFreeWriter(moves) : null;
                var result = SwshImport.Apply(model, controller, pack, moves, log, extraClips);
                return result.WriteManifest;
            };
        }

        // The clip-free signature moves of a species and form as actor.json "moves" (models from games without the clips' rig:
        // Ultra Sun/Moon's Greninja-Ash), null when it has none.
        public System.Func<PokeModelExporter.Model.ModelData, PokeModelExporter.Scarlet.SvAnimController, System.Action<PokeModelExporter.Export.JsonWriter>> ClipFreeFor(int species, int form)
        {
            var moves = System.Linq.Enumerable.ToList(System.Linq.Enumerable.Where(MovesOf(species, form), e => e.Clips.Count == 0));
            return moves.Count == 0 ? null : (m, c) => ClipFreeWriter(moves);
        }

        static System.Action<PokeModelExporter.Export.JsonWriter> ClipFreeWriter(System.Collections.Generic.IEnumerable<SwshSignatures.Entry> moves) =>
            w => SwshImport.Result.WriteMoves(w, System.Linq.Enumerable.ToList(System.Linq.Enumerable.Select(moves, e => new SwshImport.MoveClip { Entry = e })));

        public void Dispose() => Game.Dispose();
    }
}

namespace PokeModelExporter.Sword
{
    // (nec1 2026-11-28, owner: "sure") Necrozma Dusk Mane / Dawn Wings borrow Solgaleo's / Lunala's Sword/Shield signature
    // (Sunsteel Strike ew713 / Moongeist Beam ew714 with the donor's ba50_wideuse01) as the version PokeSim plays when Ultra
    // Sun/Moon's own scene (1062 / 1063, "usumSignatures") can't: no Ultra Sun/Moon files, or its switch off. Written as
    // actor.json "swshBorrowed" (not "moves": that would rank above the Ultra Sun/Moon scene), the clip as "swshb_<clip>".
    // The bones: donor joint -> the form's own Shield joint of the same name (Shield's Solgaleo / Dusk Mane share 71 of 83
    // joints, Lunala / Dawn Wings all 70) -> Scarlet/Violet's node by SwshImport.StructuralMap on the form's own Shield rig
    // (the map Necrozma's own clip uses); else the donor's rig mapped by structure. Necrozma's armour joints (no donor
    // track) stay at their rest under the moving body. Left out: the donor's faces, marks (Solgaleo's forehead sun, Lunala's
    // eye mark: meshes Necrozma lacks), material tracks (the gold body glow is keyed on Solgaleo's / Lunala's materials) and
    // mesh visibility (the donors' mark / highlight meshes). Effect bones from the form's own Shield rig where it has them.
    public static class SwshBorrow
    {
        public const string Prefix = "swshb_";
        public const int Version = 1; // GameModels' stamp part " swshborrow <n>"
        public static bool Enabled = true;
        public static readonly Dictionary<(int Species, int Form), (int Move, int Species, int Form)> Fallbacks =
            new Dictionary<(int, int), (int, int, int)>
            {
                [(800, 1)] = (713, 791, 0), // Necrozma-Dusk-Mane: Solgaleo's Sunsteel Strike
                [(800, 2)] = (714, 792, 0), // Necrozma-Dawn-Wings: Lunala's Moongeist Beam
            };

        public static bool Has(int species, int form) => Enabled && Fallbacks.ContainsKey((species, form));

        // Adds the donor's signature clips to `sv` (own: the form's own Shield pack, donor: the signature owner's) and returns
        // the manifest writer, null when nothing was added.
        public static Action<JsonWriter> Apply(ModelData sv, SvAnimController controller, SwshPack own, SwshPack donor, List<SwshSignatures.Entry> entries, Action<string> log)
        {
            if (own?.Bones == null || donor?.Bones == null || entries.Count == 0) return null;
            var ownSkel = SwshReaders.Skeleton(own.Model, own.Bones);
            var donorSkel = SwshReaders.Skeleton(donor.Model, donor.Bones);
            var ownMap = SwshImport.StructuralMap(sv, ownSkel);
            var direct = SwshImport.StructuralMap(sv, donorSkel);
            var ownNames = new HashSet<string>(ownSkel.Nodes.Select(n => n.Name));
            var map = new Dictionary<string, string>();
            int byName = 0, byStructure = 0;
            var donorJoints = new HashSet<string>(donor.Bones.Where(bn => bn.Type == 1).Select(bn => bn.Name));
            foreach (var n in donorSkel.Nodes)
            {
                // (the model's root node: the form's own root; the mesh group nodes are left alone)
                if (n.Parent < 0 && ownSkel.Nodes.FirstOrDefault(o => o.Parent < 0) is NodeData root && ownMap.TryGetValue(root.Name, out var rootTo)) { map[n.Name] = rootTo; continue; }
                if (!donorJoints.Contains(n.Name)) continue;
                if (ownNames.Contains(n.Name) && ownMap.TryGetValue(n.Name, out var to)) { map[n.Name] = to; byName++; }
                else if (direct.TryGetValue(n.Name, out to) && !map.ContainsValue(to)) { map[n.Name] = to; byStructure++; log?.Invoke($"{donor.Model} -> {own.Model}: {n.Name} -> {to} by structure"); }
            }
            var result = new SwshImport.Result();
            (result.ModelHeight, result.BattleHeight) = own.BattleSize; // (the form's own battle size frames the shots)
            // effect bones: the form's own where its Shield rig has them (Necrozma's EffWideUse01 sits on its own head), else the donor's
            var bones = entries.SelectMany(e => e.Effects).Select(f => f.Bone).Where(b => !string.IsNullOrEmpty(b))
                .Concat(new[] { "EffHand01", "EffHand02", "EffOverHead01", "EffCenter01", "EffFront01", "EffHeadCenter01", "EffFoot01", "EffFoot02", "EffEye01", "EffMouth01", "EffHorn01", "EffTail01" }).Distinct();
            foreach (var bone in bones)
            {
                if (ownSkel.Nodes.Any(n => n.Name == bone)) SwshImport.AddEffectBone(sv, ownSkel, ownMap, bone, result);
                else if (donorSkel.Nodes.Any(n => n.Name == bone)) SwshImport.AddEffectBone(sv, donorSkel, map, bone, result);
            }
            var wanted = entries.SelectMany(e => e.Clips.Select(c => c.Clip)).Distinct().ToList();
            var clips = new List<string>();
            foreach (var clipName in wanted)
            {
                var data = donor.ReadClip(clipName);
                if (data == null) { log?.Invoke($"{donor.Model} has no {clipName}"); continue; }
                var clip = SwshReaders.ReadClip(data, clipName);
                var renamed = SwshImport.Renamed(clip, map, Prefix + clipName);
                renamed.Events = SwshImport.SvEvents(clip.Events);
                var lost = clip.Tracks.Where(t => donorJoints.Contains(t.Bone) && !map.ContainsKey(t.Bone)).Select(t => t.Bone).ToList();
                var vis = SwshReaders.ReadVisibility(data);
                var mats = SwshReaders.ReadMaterialTracks(data);
                sv.Animations.Add(renamed);
                clips.Add(renamed.Name);
                if (controller != null) controller.ClipFlags[renamed.Name] = new List<string> { "blink_disable", "lookat_disable" };
                log?.Invoke($"{donor.Model} -> {own.Model}: {renamed.Name} {renamed.FrameCount} frames, {renamed.Tracks.Count} of {clip.Tracks.Count} tracks on SV bones ({byName} joints by name through {own.Model}, {byStructure} by structure); "
                    + $"not carried: {(lost.Count > 0 ? string.Join(" ", lost) : "no bone")}; {vis.Count} visibility tracks ({string.Join(" ", vis.Select(v => v.Mesh).Distinct())}), {mats.Count} material channels left out");
            }
            if (clips.Count == 0) return null;
            foreach (var e in entries)
            {
                var first = e.Clips.FirstOrDefault();
                string name = first.Clip != null && clips.Contains(Prefix + first.Clip) ? Prefix + first.Clip : null;
                result.Moves.Add(new SwshImport.MoveClip { Entry = e, Clip = name, ClipFrame = first.Clip != null ? first.Frame : 0 });
            }
            foreach (var n in result.Notes) log?.Invoke(n);
            return w =>
            {
                var inv = System.Globalization.CultureInfo.InvariantCulture;
                if (result.BattleHeight > 0 && result.ModelHeight > 0)
                    w.Name("swshModelHeight").Raw(result.ModelHeight.ToString("0.###", inv)).Name("swshBattleHeight").Raw(result.BattleHeight.ToString("0.###", inv));
                // "swshBorrowed": the same entries as "moves" (SwshImport.Result.WriteMoves), under their own key
                SwshImport.Result.WriteMoves(w, result.Moves, "swshBorrowed");
            };
        }
    }
}
