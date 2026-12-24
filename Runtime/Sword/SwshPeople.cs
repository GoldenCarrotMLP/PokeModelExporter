using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using PokeModelExporter.Export;
using PokeModelExporter.Formats;
using PokeModelExporter.Model;

namespace PokeModelExporter.Sword
{
    // Sword/Shield's people (owner 2026-11-30: "convert them all the human models and map them here ... remember we got map
    // the eyes / mouth uv animation for expression too"; "ensure they port with their motions"): the 151 trainer and NPC
    // models of archive/chara/data/tr/mdl/<id>.gfpak (Hop tr0002_00_friend, Leon tr0001_00_champion, the classes...) and
    // their battle sets archive/chara/data/tr/anm/<id>_<short>_battle01.gfpak, for PokeSim's trainer bodies.
    //   Every person shares one rig (~170 bones, CamelCase: Origin > Waist (the body) > Hips (the pelvis) > L/RThigh;
    //   Spine1-3, Neck, Head, L/RShoulder > L/RArm > L/RForeArm > L/RHand > L/RFingerA-E 1-3 (A the thumb), L/RLeg,
    //   L/RFoot, L/RToe) plus the face's bones (L/R Upper / Lower / Side Eyelid A-C, Eyebrows A-D, Upper / Lower Lip,
    //   Upper / Lower Jaw, Teeth, Tongue, SideLip), helper bones (L/RArmEX, ForeArmEX, HandEX, ThighEX, LegEX, ShoulderEX:
    //   the twist and volume helpers the skin hangs on), hair, cloth and bag bones and locators (loc_ob_ball...).
    //   Faces: the bones above, moved by every clip (the face clips fa00xx and the body clips alike), plus the eyes' colour
    //   UV slide (Reye / Leye ColorUVTranslate: where the pupils look; ColorBase: another cell of the eye atlas for some
    //   expressions) and decal meshes shown or hidden by the clips (<id>_etcNSkin_vis: blush, sweat, lines; a cape's parts).
    //   The clips also scale bones (the head and the throwing hand up to 1.25: a cartoon's squash and stretch), with Maya's
    //   segment scale compensation (ScaleCompensation).
    // ExportBody: the model as a GLB (meshes, skin, baked textures as the Pokemon's: SwshMaterials; the eye materials kept
    // as atlases with their rest UV transform in the material's extras floats "FaceSTx/y/z/w"), the decal meshes the battle
    // stance hides marked hidden, and the same scale-compensation helper nodes the set's clips need (so a clip sampled on
    // the set's skeleton plays bone for bone on the body). ExportSet: the skeleton alone with the battle set's clips,
    // renamed to Scarlet/Violet's battle clip names (PartOf) so the game's trainer code finds them, plus per clip the
    // non-bone channels (Channels: the eyes' UV offsets and the decal meshes' visibility) sampled at 30 fps.
    public static class SwshPeople
    {
        // The output's version (PokeSim's SwshTrainerBodies / TrainerMotions stamps): bump when either export changes.
        public const int Version = 6; // (6, faces1: the "eye:blank" channel, an eye's blank cell: a shock's white eyes, BlankEyes.) (5, faces1: the face loops face01-10_loop and the talking loops talk01-04_loop in the set; the body's helper nodes follow their scaled bones.) (4, face1: the gaze extremes fa0001-0003 in the set as eye_leftup / eye_center / eye_rightdown.) (3, toon2: the toon values and maps, SwshMaterials.Toon. 2, padnon1: the eyes' rest cell also as KHR_texture_transform, for plain glTF importers)

        // The people's joint indices count every bone (SwshModelReader palette 2): numbered as the Pokemon's (the skinning
        // bones of type 1 only) the arms' twist helpers (L/RArmEX, ForeArmEX, HandEX: type 1 too, but the numbering slips
        // on the face's and the transparency group's bones before them) took other bones' vertices and the arms tore into
        // spikes once posed (hum1's "posing broke the arms"). SkinFit (mean distance of the fully bound vertices to their
        // bone): Hop 0.280 m counted as the Pokemon's, 0.113 m counted this way; Leon 0.241 / 0.128.
        const int Palette = 2;

        public const string ModelFolder = "archive/chara/data/tr/mdl/", MotionFolder = "archive/chara/data/tr/anm/";

        // "tr0002_00_friend" -> "tr0002_00" (the clips' and textures' prefix).
        public static string Short(string id) => id != null && id.Length >= 9 ? id.Substring(0, 9) : id;

        public static SwshPack OpenModel(SwshGame game, string id)
        {
            var data = game?.Read(ModelFolder + id + ".gfpak");
            return data == null ? null : SwshPack.Open(data, id, game.Oodle);
        }

        // The battle set's archive (null: the person never battles, Ball Guy, the shop people).
        public static SwshPack OpenBattle(SwshGame game, string id)
        {
            var data = game?.Read(MotionFolder + id + "_" + Short(id) + "_battle01.gfpak");
            return data == null ? null : SwshPack.Open(data, id, game.Oodle);
        }

        public static bool HasBattleSet(SwshGame game, string id) => game?.FindFile(MotionFolder + id + "_" + Short(id) + "_battle01.gfpak") != null;

        // (trainerpose round 2, PokeSim owner 2026-12-15: "my walking/idle/running should be the same as the poke kid girl") The
        // person's field clips (<id>_<short>_field01.gfpak: all 151 people have one) for the set (ExportSet): the stand
        // fi0001_wait01_loop, the walk fi0060_walk01_loop and the run fi0070_run01_loop under Scarlet/Violet's field names
        // (FieldPartOf), so a player wearing the set walks as the person does. Their Origin carries the travel (the Poké Kid
        // girl's walk 0.9 m/s, her run 3 m/s), from which PokeSim reads the pace. null: no field archive.
        public static SwshPack OpenField(SwshGame game, string id)
        {
            var data = game?.Read(MotionFolder + id + "_" + Short(id) + "_field01.gfpak");
            return data == null ? null : SwshPack.Open(data, id, game.Oodle);
        }

        // A field clip -> Scarlet/Violet's part, null = left out (FieldClips' three).
        public static string FieldPartOf(string clip) =>
            clip == "fi0001_wait01_loop" ? "defaultwait01_loop" : clip == "fi0060_walk01_loop" ? "walk01_loop" : clip == "fi0070_run01_loop" ? "run01_loop" : null;

        // "<short>_0<nnnn>_<part>" (the battle clips' "_1<nnnn>_", the face's "_8<nnnn>_").
        public static string FieldClipName(string id, string clip)
        {
            string part = FieldPartOf(clip);
            return part == null ? null : $"{Short(id)}_0{clip.Substring(2, 4)}_{part}";
        }

        // Sword/Shield's battle clip -> Scarlet/Violet's part (TrainerMotions.Part: "battlewait01_loop"), null = left out.
        // The first of the set's variants only (ba000x / ba002x / ba009x; Hop's ba001x and ba0093 are his later outfit's).
        // The Dynamax throw (g_ballthrow01), the speeches and the sword / shield poses have no slot in PokeSim's battle.
        public static string PartOf(string clip)
        {
            var m = System.Text.RegularExpressions.Regex.Match(clip ?? "", @"^(ba|fa)(\d{4})_(.+)$");
            if (!m.Success) return null;
            int n = int.Parse(m.Groups[2].Value);
            string part = m.Groups[3].Value;
            if (m.Groups[1].Value == "fa")
            {
                if (n == 4 && part == "eye_close01") return "eye_close01"; // (the blink)
                // (face1) the iris's gaze extremes and its centre (fa0001_eye_leftup, fa0002_eye_center, fa0003_eye_rightdown):
                // PokeSim's gaze slides the iris between them
                if (n >= 1 && n <= 3 && (part == "eye_leftup" || part == "eye_center" || part == "eye_rightdown")) return part;
                // (faces1, PokeSim owner 2026-12-17: the sets' facial expressions on the avatars that wear them) the ten expressions
                // fa0011-0020 face01-10_loop (held poses of the face's bones and the eyes' cells; every one of the 106 battle sets
                // has all ten) and the four talking loops fa0051-0054 speak01-04_loop (the jaw, lips, teeth and tongue), the latter
                // as talk01-04_loop: "speak01_loop" is a person's body gesture PokeSim asks a set for by name while it talks, which
                // a face-only clip must never answer
                if (n >= 11 && n <= 20 && part == $"face{n - 10:00}_loop") return part;
                if (n >= 51 && n <= 54 && part == $"speak{n - 50:00}_loop") return $"talk{n - 50:00}_loop";
                return null;
            }
            if (n >= 10 && n < 90 || n > 92) return n == 24 || n == 25 || n == 27 ? Map(part) : null;
            return Map(part);
            static string Map(string p)
            {
                switch (p)
                {
                    case "wait01_loop": return "battlewait01_loop";
                    case "wait02": return "battle_idle01";
                    case "order01": return "order01";
                    case "advent01_start": case "advent01_loop": case "advent02_start": case "advent02_loop": return p;
                    case "ballthrow01": case "ballthrow02": return p;
                    case "lose01_start": case "lose01_loop": return p;
                }
                return null;
            }
        }

        // The clip's name in PokeSim: "<short>_1<nnnn>_<part>" (TrainerMotions.Part reads the part after the 5 digits).
        public static string ClipName(string id, string clip)
        {
            string part = PartOf(clip);
            if (part == null) return null;
            return $"{Short(id)}_{(clip.StartsWith("fa", StringComparison.Ordinal) ? "8" : "1")}{clip.Substring(2, 4)}_{part}";
        }

        public sealed class Body
        {
            public byte[] Glb;
            public readonly List<string> Notes = new List<string>();
            // (export-all, allClips only) by clip name (the game's): its face UV offsets and decal visibility (Channels)
            public readonly Dictionary<string, Channels> Channels = new Dictionary<string, Channels>();
            // By face material: its rest _ST (scale u, v, offset u, v; Unity's convention, as the channels' "uv:" offsets)
            public readonly Dictionary<string, float[]> FaceST = new Dictionary<string, float[]>();
        }

        // The person's model as a GLB (null when the game has none by that id).
        public static Body ExportBody(SwshGame game, string id)
        {
            var pack = OpenModel(game, id);
            return pack == null ? null : ExportBody(pack, OpenBattle(game, id), id, ClipName, toon: true);
        }

        // (lgpe1) The body from its model's archive and its battle clips' (the same archive in Let's Go: LgpePeople), the
        // clips named by clipName (id, clip) -> PokeSim's name or null.
        // faceLayers: an eye atlas's colour layer (Let's Go's iris) baked under its holes (SwshMaterials.Bake).
        // allClips (export-all 2026-12-09, for other engines): the body carries every clip of the motion archive under the
        // game's own name (battle and field lists, events, sally, face clips: nothing renamed or left out), loops and events as
        // the files say, the decal meshes' visibility as the clips' visibility tracks; the scale compensation's helpers then
        // follow every clip (so this file's node list may differ from the plain body's), the face atlases are those any clip
        // slides, and Body.Channels holds each clip's face UV offsets and decal visibility (as the set's). The decal meshes
        // start hidden as on the plain body (by the battle stance, clipName's). False: the plain body, as before.
        // toon (toon2): the materials' toon values and maps (SwshMaterials.Toon): Sword/Shield's people, not Let's Go's.
        internal static Body ExportBody(SwshPack pack, SwshPack battle, string id, Func<string, string, string> clipName, bool faceLayers = false, bool allClips = false, bool toon = false)
        {
            var result = new Body();
            var modelFile = pack.ReadNamed(Short(id) + ".gfbmdl") ?? pack.ModelFile;
            if (modelFile == null) throw new InvalidOperationException(id + " has no model file");
            var read = SwshModelReader.Read(modelFile, Short(id), Palette);
            var model = read.Model;
            var clips = battle != null ? ReadClips(battle, id, model, result.Notes, clipName) : new List<(AnimationData, byte[])>();
            var faces = FaceMaterials(read, clips.Select(c => c.Item2));

            // The decal meshes the battle stance hides start hidden (the clips show them: Channels "vis:").
            var stance = clips.FirstOrDefault(c => c.Item1.Name.EndsWith("_battlewait01_loop", StringComparison.Ordinal));
            if (stance.Item2 != null)
                foreach (var v in SwshReaders.ReadVisibility(stance.Item2))
                {
                    bool shown = v.Fixed ?? (v.Keys != null && v.Keys.Values.Length > 0 && v.Keys.Values[0]);
                    var mesh = model.Meshes.FirstOrDefault(m => m.Name == v.Mesh);
                    if (mesh != null && !shown) mesh.Hidden = true;
                }
            else foreach (var mesh in model.Meshes) if (mesh.Name.EndsWith("_vis", StringComparison.Ordinal) && mesh.Name.Contains("_etc")) mesh.Hidden = true;

            if (allClips && battle != null)
            {
                // (export-all) every clip, the game's names; the face materials any of them slides
                var all = ReadClips(battle, id, model, result.Notes, (_, clip) => clip, raw: true);
                faces = FaceMaterials(read, all.Select(c => c.Item2));
                var materials = read.Materials.ToDictionary(m => m.Name);
                var meshes = new HashSet<string>(model.Meshes.Select(m => m.Name));
                foreach (var (clip, data) in all)
                {
                    result.Channels[clip.Name] = Sample(clip, data, faces, materials, meshes);
                    clip.VisibilityTracks.AddRange(SwshReaders.ReadVisibility(data).Where(v => meshes.Contains(v.Mesh)));
                    model.Animations.Add(clip);
                }
                ScaleCompensation.Apply(model);
            }
            else
            {
                // The same helper nodes the set's skeleton gets (ScaleCompensation over the same clips), then no clips.
                model.Animations.AddRange(clips.Select(c => c.Item1));
                ScaleCompensation.Apply(model);
                model.Animations.Clear();
            }

            var baked = SwshMaterials.Bake(read, pack, faces, result.Notes, layerOnBlank: true, faceLayers: faceLayers, toon: toon);
            foreach (var m in read.Materials)
            {
                if (!faces.Contains(m.Name)) continue;
                var data = model.Materials.FirstOrDefault(x => x.Name == m.Name);
                if (data == null) continue;
                var st = RestST(m);
                data.Floats["FaceSTx"] = st.X; data.Floats["FaceSTy"] = st.Y; data.Floats["FaceSTz"] = st.Z; data.Floats["FaceSTw"] = st.W;
                result.FaceST[m.Name] = new[] { st.X, st.Y, st.Z, st.W };
                // (padnon1) also as the textures' KHR_texture_transform: a plain glTF importer (Blender's) shows the rest face
                // (Let's Go's hero showed both drawn eyes on Reye and skin on Leye); PokeSim's SetupSwshFace overwrites the _ST
                // glTFast makes of it with the same value
                if (baked.Mappings.TryGetValue(m.Name, out var mapping)) mapping.TextureTransform = new[] { st.X, st.Y, st.Z, st.W };
            }
            result.Glb = GlbWriter.Write(model, baked.Textures, m => baked.Mappings[m.Name], null);
            return result;
        }

        public sealed class Set
        {
            public byte[] Glb;                        // the skeleton (no meshes) and the clips, renamed (ClipName)
            public readonly Dictionary<string, Channels> Channels = new Dictionary<string, Channels>(); // by clip name
            // By clip name: the bones it moves off their rest (after the scale compensation's helpers are in: their scale
            // follows their parent's) and how: "R" turned, "T" moved, "S" scaled (the game samples their local transforms).
            public readonly Dictionary<string, List<(string Bone, string Kinds)>> Moving = new Dictionary<string, List<(string, string)>>();
            public readonly List<string> Notes = new List<string>();
        }

        // A clip's non-bone channels at Fps: Names (the eyes' "uv:<material>@u" / "@v" UV offsets, Unity's _ST offset;
        // "vis:<mesh>" 1 shown / 0 hidden), Values Frames x Names.Length.
        public sealed class Channels
        {
            public const float Fps = 30;
            public int Frames;
            public string[] Names;
            public float[] Values;
        }

        // The person's battle set (null: none in the game), with its field stand, walk and run (OpenField).
        public static Set ExportSet(SwshGame game, string id)
        {
            var battle = OpenBattle(game, id);
            if (battle == null) return null;
            var field = OpenField(game, id);
            return ExportSet(OpenModel(game, id), battle, id, ClipName, field == null ? null : (set, model, clips) => AddClips(field, id, model, set, clips, FieldClipName), shock: true);
        }

        // (trainerpose round 2) More clips of an archive into a set being made (ExportSet's more: the field clips here, Let's Go's
        // from its one archive), named by clipName; their channels are their bones' (PokeSim records them as it samples).
        internal static void AddClips(SwshPack pack, string id, ModelData model, Set set, List<AnimationData> clips, Func<string, string, string> clipName)
        {
            if (pack == null) return;
            foreach (var (clip, _) in ReadClips(pack, id, model, set.Notes, clipName))
                if (!clips.Any(c => c.Name == clip.Name)) clips.Add(clip);
        }

        // (lgpe1) The set from the model's archive and the battle clips' (LgpePeople: one archive), the clips named by
        // clipName; more: what a game adds before the set is written (Let's Go's quick blink and plain eyes from its atlas:
        // it may add clips with their channels).
        // shock (faces1): each clip's "eye:blank" channel where an eye shows a blank cell (BlankEyes): Sword/Shield's people, not Let's Go's.
        internal static Set ExportSet(SwshPack pack, SwshPack battle, string id, Func<string, string, string> clipName, Action<Set, ModelData, List<AnimationData>> more = null, bool shock = false)
        {
            var modelFile = pack?.ReadNamed(Short(id) + ".gfbmdl") ?? pack?.ModelFile;
            if (modelFile == null) return null;
            var result = new Set();
            var read = SwshModelReader.Read(modelFile, Short(id), Palette);
            var model = read.Model;
            var clips = ReadClips(battle, id, model, result.Notes, clipName);
            if (clips.Count == 0) return null;
            var faces = FaceMaterials(read, clips.Select(c => c.Item2));
            var materials = read.Materials.ToDictionary(m => m.Name);
            var meshes = new HashSet<string>(model.Meshes.Select(m => m.Name));
            var blank = shock ? BlankEyes.Of(read, pack, faces, result.Notes) : null;
            foreach (var (clip, data) in clips)
            {
                result.Channels[clip.Name] = Sample(clip, data, faces, materials, meshes, blank);
                // (face1) a face clip with no bone track (the gaze extremes fa0001-0003 key only the irises' UVs) holds the
                // root still, so the set keeps it (a glTF animation needs a channel; PokeSim reads its "uv:" channels)
                if (clip.Tracks.Count == 0 && model.Nodes.Count > 0)
                {
                    var still = model.Nodes[0];
                    int frames = Math.Max(2, clip.FrameCount);
                    clip.FrameCount = frames;
                    clip.Tracks.Add(new BoneTrackData { Bone = still.Name, Rotation = new Keys<Quaternion> { Times = new float[] { 0, frames - 1 }, Values = new[] { still.Rotation, still.Rotation } } });
                }
                model.Animations.Add(clip);
            }
            var added = new List<AnimationData>();
            if (more != null)
            {
                var all = clips.Select(c => c.Item1).ToList();
                int before = all.Count;
                more(result, model, all);
                added.AddRange(all.Skip(before));
                model.Animations.AddRange(added);
            }
            ScaleCompensation.Apply(model);
            var blink = clips.Select(c => c.Item1).FirstOrDefault(c => c.Name.EndsWith("_eye_close01", StringComparison.Ordinal));
            foreach (var (clip, _) in clips)
            {
                result.Moving[clip.Name] = Moving(model, clip);
                AddPlainFace(result.Channels[clip.Name], model, clip, blink);
            }
            foreach (var clip in added) result.Moving[clip.Name] = Moving(model, clip);
            if (blank != null) result.Notes.AddRange(blank.Measured);
            model.Meshes.Clear();
            model.Materials.Clear();
            result.Glb = GlbWriter.Write(model, new Dictionary<string, byte[]>(), null, null);
            return result;
        }

        internal static List<(string, string)> Moving(ModelData model, AnimationData clip) // (internal: UsumPeople too)
        {
            var rest = new Dictionary<string, NodeData>();
            foreach (var n in model.Nodes) if (n.Name != null && !rest.ContainsKey(n.Name)) rest[n.Name] = n;
            var list = new List<(string, string)>();
            foreach (var t in clip.Tracks)
            {
                if (!rest.TryGetValue(t.Bone, out var n)) continue;
                string kinds = "";
                if (t.Rotation != null && t.Rotation.Values.Any(q => 1 - Math.Abs(Quaternion.Dot(Quaternion.Normalize(q), n.Rotation)) > 2e-6f)) kinds += "R";
                if (t.Translation != null && t.Translation.Values.Any(v => (v - n.Translation).Length() > 2e-4f)) kinds += "T";
                if (t.Scale != null && t.Scale.Values.Any(v => (v - n.Scale).Length() > 1e-3f)) kinds += "S";
                if (kinds.Length > 0 && !list.Any(x => x.Item1 == t.Bone)) list.Add((t.Bone, kinds));
            }
            return list;
        }

        // The face as plain channels an avatar's expressions understand (PokeSim's TrainerFace: "eye_l:eye_close",
        // "eye_r:eye_close", "mouth:mouth_a"): each eye's closing, how far its upper lid (L/RUpperEyelidB) has travelled from
        // rest towards where the blink clip (fa0004 eye_close01) shuts it; the mouth's opening, the lower jaw's turn from rest
        // over 15 degrees. A Sword/Shield set worn by a VRM blinks and opens its mouth with the clip.
        static void AddPlainFace(Channels into, ModelData model, AnimationData clip, AnimationData blink)
        {
            NodeData Node(string name) => model.Nodes.FirstOrDefault(n => n.Name == name);
            BoneTrackData Track(AnimationData c, string bone) => c?.Tracks.FirstOrDefault(t => t.Bone == bone);
            float sourceFps = clip.FramesPerSecond > 0 ? clip.FramesPerSecond : 60;
            var names = new List<string>();
            var columns = new List<Func<float, float>>();
            foreach (var (side, bone) in new[] { ("eye_l", "LUpperEyelidB"), ("eye_r", "RUpperEyelidB") })
            {
                var rest = Node(bone);
                var shut = Track(blink, bone)?.Translation;
                var mine = Track(clip, bone)?.Translation;
                if (rest == null || shut == null || mine == null || shut.Values.Length == 0) continue;
                var closed = shut.Values.OrderByDescending(v => (v - rest.Translation).Length()).First() - rest.Translation;
                float reach = closed.LengthSquared();
                if (reach < 1e-8f) continue;
                names.Add(side + ":eye_close");
                columns.Add(f => Math.Max(0, Math.Min(1, Vector3.Dot(LinearV(mine, f) - rest.Translation, closed) / reach)));
            }
            var jaw = Node("LowerJaw");
            var jawTrack = Track(clip, "LowerJaw")?.Rotation;
            if (jaw != null && jawTrack != null)
            {
                names.Add("mouth:mouth_a");
                columns.Add(f =>
                {
                    var q = Quaternion.Normalize(NearestQ(jawTrack, f));
                    float angle = 2 * (float)Math.Acos(Math.Min(1, Math.Abs(Quaternion.Dot(q, jaw.Rotation)))) * 180 / (float)Math.PI;
                    return Math.Max(0, Math.Min(1, (angle - 2) / 15));
                });
            }
            if (names.Count == 0) return;
            int n = into.Names.Length, m = n + names.Count;
            var values = new float[into.Frames * m];
            for (int f = 0; f < into.Frames; f++)
            {
                Array.Copy(into.Values, f * n, values, f * m, n);
                float source = Math.Min(f / Channels.Fps * sourceFps, Math.Max(0, clip.FrameCount - 1));
                for (int c = 0; c < names.Count; c++) values[f * m + n + c] = columns[c](source);
            }
            into.Names = into.Names.Concat(names).ToArray();
            into.Values = values;
        }

        static Vector3 LinearV(Keys<Vector3> k, float f)
        {
            if (k.Values.Length == 0) return Vector3.Zero;
            if (f <= k.Times[0]) return k.Values[0];
            for (int i = 1; i < k.Times.Length; i++)
                if (f <= k.Times[i])
                {
                    float span = k.Times[i] - k.Times[i - 1];
                    return span <= 1e-6f ? k.Values[i] : Vector3.Lerp(k.Values[i - 1], k.Values[i], (f - k.Times[i - 1]) / span);
                }
            return k.Values[k.Values.Length - 1];
        }

        static Quaternion NearestQ(Keys<Quaternion> k, float f)
        {
            if (k.Values.Length == 0) return Quaternion.Identity;
            int i = 0;
            while (i + 1 < k.Times.Length && k.Times[i + 1] <= f + 0.5f) i++;
            return k.Values[i];
        }

        // The battle archive's clips PokeSim keeps, renamed, translations in metres, with only the model's bones.
        // raw (export-all): the loop flag and events as the file has them (else: loop by the name's "_loop", no events).
        static List<(AnimationData, byte[])> ReadClips(SwshPack battle, string id, ModelData model, List<string> notes, Func<string, string, string> clipName, bool raw = false)
        {
            var bones = new HashSet<string>(model.Nodes.Select(n => n.Name));
            var list = new List<(AnimationData, byte[])>();
            foreach (var kv in battle.Clips.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                string name = clipName(id, kv.Key);
                if (name == null || list.Any(c => c.Item1.Name == name)) continue;
                byte[] data;
                AnimationData clip;
                try { data = battle.Archive.Read(kv.Value); clip = SwshReaders.ReadClip(data, name); }
                catch (Exception e) { notes.Add($"{kv.Key}: {e.Message}"); continue; }
                clip.Tracks.RemoveAll(t => !bones.Contains(t.Bone));
                foreach (var t in clip.Tracks)
                    if (t.Translation != null)
                        for (int i = 0; i < t.Translation.Values.Length; i++) t.Translation.Values[i] *= SwshModelReader.Unit;
                if (raw) { list.Add((clip, data)); continue; }
                clip.Loop = name.EndsWith("_loop", StringComparison.Ordinal);
                clip.Events.Clear();
                list.Add((clip, data));
            }
            return list;
        }

        // The materials whose colour UVs a clip moves (the eyes): kept as atlases by the bake, slid by the clips.
        static HashSet<string> FaceMaterials(SwshModelReader.Result read, IEnumerable<byte[]> clips)
        {
            var names = new HashSet<string>(read.Materials.Select(m => m.Name));
            var faces = new HashSet<string>();
            foreach (var m in read.Materials)
                if (Math.Abs(m.Value("ColorBaseU", 0)) > 1e-4f || Math.Abs(m.Value("ColorBaseV", 0)) > 1e-4f
                    || Math.Abs(m.Value("ColorUVTranslateU", 0)) > 1e-4f || Math.Abs(m.Value("ColorUVTranslateV", 0)) > 1e-4f) faces.Add(m.Name);
            foreach (var data in clips)
                foreach (var c in SwshReaders.ReadMaterialTracks(data))
                    if (c.Kind == "value" && c.X != null && names.Contains(c.Material) && (c.Name.StartsWith("ColorUVTranslate", StringComparison.Ordinal) || c.Name.StartsWith("ColorBase", StringComparison.Ordinal))
                        && c.X.Values.Any(v => Math.Abs(v) > 1e-4f)) faces.Add(c.Material);
            return faces;
        }

        // A face material's _ST (scale x, y, offset x, y; v up) for its translation and base: the game samples the atlas at
        // (uv - translate) x scale, then steps `base` along: across to the right, and DOWN the sheet (its rows are counted from the
        // top: ColorBaseV 0.25 is the second row). A mirrored axis is baked as two copies (SwshMaterials), so its scale is halved
        // (as SwshModelExport.FaceTracks).
        // (2026-12-24, a player's report: "Oleana has no pupils") The row was stepped up instead, off the top of the sheet and round
        // to its last row, empty on most: Oleana's rage, Leon's defeat, Hop's wince, Opal's fright stood with blank white eyes. Every
        // one of the 65 people read has its second expression drawn in the second row (pinpoint pupils, eyes with no light in them,
        // sparkling ones): of the 42 rows their clips step to, 22 were empty stepping up, none stepping down.
        static Vector4 ST(SwshModelReader.Material m, float tu, float tv, float bu, float bv)
        {
            var (wu, wv) = SwshMaterials.WrapOf(m, "Col0Tex");
            float su = m.Value("ColorUVScaleU", 1), sv = m.Value("ColorUVScaleV", 1);
            float ku = wu == 2 ? 0.5f : 1, kv = wv == 2 ? 0.5f : 1;
            return new Vector4(su * ku, sv * kv, (bu - tu * su) * ku, (-bv - tv * sv) * kv);
        }

        static Vector4 RestST(SwshModelReader.Material m) =>
            ST(m, m.Value("ColorUVTranslateU", 0), m.Value("ColorUVTranslateV", 0), m.Value("ColorBaseU", 0), m.Value("ColorBaseV", 0));

        static Channels Sample(AnimationData clip, byte[] data, HashSet<string> faces, Dictionary<string, SwshModelReader.Material> materials, HashSet<string> meshes, BlankEyes blank = null)
        {
            float sourceFps = clip.FramesPerSecond > 0 ? clip.FramesPerSecond : 60;
            float seconds = clip.FrameCount > 1 ? (clip.FrameCount - 1) / sourceFps : 0;
            int frames = Math.Max(2, (int)Math.Ceiling(seconds * Channels.Fps) + 1);
            var names = new List<string>();
            var columns = new List<Func<float, float>>(); // source frame -> value
            var tracks = SwshReaders.ReadMaterialTracks(data).Where(c => c.Kind == "value" && c.X != null).ToList();
            var blankAt = new List<Func<float, bool>>(); // (faces1: each eye's cell blank at a source frame)
            foreach (var mat in faces.OrderBy(x => x, StringComparer.Ordinal))
            {
                if (!materials.TryGetValue(mat, out var m)) continue;
                Keys<float> Of(string channel) => tracks.FirstOrDefault(c => c.Material == mat && c.Name == channel)?.X;
                Keys<float> tu = Of("ColorUVTranslateU"), tv = Of("ColorUVTranslateV"), bu = Of("ColorBaseU"), bv = Of("ColorBaseV");
                float rtu = m.Value("ColorUVTranslateU", 0), rtv = m.Value("ColorUVTranslateV", 0), rbu = m.Value("ColorBaseU", 0), rbv = m.Value("ColorBaseV", 0);
                // (the translation slides (the look): straight between keys; the base picks a cell: held)
                Vector4 At(float f) => ST(m, tu != null ? Linear(tu, f) : rtu, tv != null ? Linear(tv, f) : rtv, bu != null ? Step(bu, f) : rbu, bv != null ? Step(bv, f) : rbv);
                names.Add($"uv:{mat}@u"); columns.Add(f => At(f).Z);
                names.Add($"uv:{mat}@v"); columns.Add(f => At(f).W);
                if (blank != null && blank.Knows(mat) && (bu != null || bv != null))
                    blankAt.Add(f => blank.Blank(mat, bu != null ? Step(bu, f) : rbu, bv != null ? Step(bv, f) : rbv));
            }
            // (faces1) "eye:blank": 1 while an eye shows a blank cell (a shock's white eyes), only in clips that ever do
            if (blankAt.Count > 0)
            {
                bool Any(float f) { foreach (var b in blankAt) if (b(f)) return true; return false; }
                bool ever = false;
                for (int f = 0; f < frames && !ever; f++) ever = Any(Math.Min(f / Channels.Fps * sourceFps, Math.Max(0, clip.FrameCount - 1)));
                if (ever) { names.Add("eye:blank"); columns.Add(f => Any(f) ? 1 : 0); }
            }
            foreach (var v in SwshReaders.ReadVisibility(data))
            {
                if (!meshes.Contains(v.Mesh)) continue;
                var vis = v;
                names.Add("vis:" + v.Mesh);
                columns.Add(f => vis.Fixed.HasValue ? (vis.Fixed.Value ? 1 : 0) : StepBool(vis.Keys, f) ? 1 : 0);
            }
            var result = new Channels { Frames = frames, Names = names.ToArray(), Values = new float[frames * names.Count] };
            for (int f = 0; f < frames; f++)
            {
                float source = Math.Min(f / Channels.Fps * sourceFps, Math.Max(0, clip.FrameCount - 1));
                for (int c = 0; c < names.Count; c++) result.Values[f * names.Count + c] = columns[c](source);
            }
            return result;
        }

        static float Linear(Keys<float> k, float f)
        {
            if (k.Values.Length == 0) return 0;
            if (f <= k.Times[0]) return k.Values[0];
            for (int i = 1; i < k.Times.Length; i++)
                if (f <= k.Times[i])
                {
                    float span = k.Times[i] - k.Times[i - 1];
                    return span <= 1e-6f ? k.Values[i] : k.Values[i - 1] + (k.Values[i] - k.Values[i - 1]) * (f - k.Times[i - 1]) / span;
                }
            return k.Values[k.Values.Length - 1];
        }

        static float Step(Keys<float> k, float f)
        {
            if (k.Values.Length == 0) return 0;
            int i = 0;
            while (i + 1 < k.Times.Length && k.Times[i + 1] <= f + 1e-3f) i++;
            return k.Values[i];
        }

        static bool StepBool(Keys<bool> k, float f)
        {
            if (k == null || k.Values.Length == 0) return false;
            int i = 0;
            while (i + 1 < k.Times.Length && k.Times[i + 1] <= f + 1e-3f) i++;
            return k.Values[i];
        }

        // (faces1, PokeSim owner 2026-12-17: "the blank-white shock eye cells count as surprised") Which cells of each eye atlas show no
        // iris: an eye material's colour atlas sampled as the game samples it (ST: the base's row counted down the sheet), over the
        // middle of the eye's own UVs (its outline left out); its ink, how far each texel is from white (alpha weighed), against the
        // rest cell's. Under Blankness of it the cell is blank. Cells are measured once each. (2026-12-24: with the rows read the right
        // way down none of the 65 people read shows one: Leon's, Bede's, Opal's and the Poke Kid's "white eyes" were the empty rows
        // they never step to.)
        internal sealed class BlankEyes
        {
            const float Blankness = 0.25f, Middle = 0.6f, LeastInk = 0.02f;
            const int Grid = 20;
            readonly Dictionary<string, Func<float, float, bool>> _blank = new Dictionary<string, Func<float, float, bool>>();
            public readonly List<string> Measured = new List<string>(); // (what was found: notes for the set)

            public bool Knows(string material) => _blank.ContainsKey(material);
            public bool Blank(string material, float baseU, float baseV) => _blank.TryGetValue(material, out var f) && f(baseU, baseV);

            public static BlankEyes Of(SwshModelReader.Result read, SwshPack pack, IEnumerable<string> faces, List<string> notes)
            {
                var result = new BlankEyes();
                foreach (var name in faces)
                {
                    if (name.IndexOf("eye", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    var m = read.Materials.FirstOrDefault(x => x.Name == name);
                    string file = m?.Texture("Col0Tex");
                    byte[] bytes = file != null ? pack?.ReadNamed(file + ".bntx") : null;
                    if (bytes == null) continue;
                    Bntx.Texture tex;
                    try { tex = Bntx.Read(bytes); }
                    catch (Exception e) { notes.Add($"{name}: its atlas {file}: {e.Message}"); continue; }
                    // The eye's own UVs (the game's, v up: the reader keeps them v down).
                    float u0 = float.MaxValue, v0 = float.MaxValue, u1 = float.MinValue, v1 = float.MinValue;
                    foreach (var mesh in read.Model.Meshes)
                    {
                        if (mesh.TexCoords.Count == 0 || mesh.TexCoords[0] == null) continue;
                        foreach (var sub in mesh.SubMeshes)
                        {
                            if (sub.Material != name) continue;
                            foreach (int i in sub.Indices)
                            {
                                var uv = mesh.TexCoords[0][i];
                                u0 = Math.Min(u0, uv.X); u1 = Math.Max(u1, uv.X);
                                v0 = Math.Min(v0, 1 - uv.Y); v1 = Math.Max(v1, 1 - uv.Y);
                            }
                        }
                    }
                    if (u0 > u1) continue;
                    float cu = (u0 + u1) / 2, cv = (v0 + v1) / 2, hu = (u1 - u0) * Middle / 2, hv = (v1 - v0) * Middle / 2;
                    var (wu, wv) = SwshMaterials.WrapOf(m, "Col0Tex");
                    float su = m.Value("ColorUVScaleU", 1), sv = m.Value("ColorUVScaleV", 1), tu = m.Value("ColorUVTranslateU", 0), tv = m.Value("ColorUVTranslateV", 0);
                    float Ink(float baseU, float baseV)
                    {
                        double ink = 0;
                        for (int y = 0; y < Grid; y++)
                            for (int x = 0; x < Grid; x++)
                            {
                                float u = cu - hu + 2 * hu * (x + 0.5f) / Grid, v = cv - hv + 2 * hv * (y + 0.5f) / Grid;
                                float au = Fold((u - tu) * su + baseU, wu), av = Fold((v - tv) * sv - baseV, wv);
                                int px = Math.Min(tex.Width - 1, Math.Max(0, (int)(au * tex.Width))), py = Math.Min(tex.Height - 1, Math.Max(0, (int)((1 - av) * tex.Height)));
                                int at = (py * tex.Width + px) * 4;
                                int least = Math.Min(tex.Rgba[at], Math.Min(tex.Rgba[at + 1], tex.Rgba[at + 2]));
                                ink += (1 - least / 255.0) * (tex.Rgba[at + 3] / 255.0);
                            }
                        return (float)(ink / (Grid * Grid));
                    }
                    float rbu = m.Value("ColorBaseU", 0), rbv = m.Value("ColorBaseV", 0), rest = Ink(rbu, rbv);
                    if (rest < LeastInk) { result.Measured.Add($"{name}: no iris at rest ({rest:0.000}): no blank cells told"); continue; }
                    var cache = new Dictionary<(int, int), bool>();
                    result._blank[name] = (baseU, baseV) =>
                    {
                        var key = ((int)Math.Round(baseU * 1000), (int)Math.Round(baseV * 1000));
                        lock (cache)
                        {
                            if (cache.TryGetValue(key, out var known)) return known;
                            float ink = Ink(baseU, baseV);
                            bool blank = ink < rest * Blankness;
                            cache[key] = blank;
                            result.Measured.Add($"{name} cell {baseU:0.###},{baseV:0.###}: ink {ink:0.000} against {rest:0.000} at rest{(blank ? ": blank" : "")}");
                            return blank;
                        }
                    };
                }
                return result;
            }

            static float Fold(float c, int mode)
            {
                switch (mode)
                {
                    case 1: case 3: return Math.Max(0, Math.Min(0.99999f, c));
                    case 2:
                    {
                        float m = c - 2 * (float)Math.Floor(c / 2);
                        return m > 1 ? 2 - m : m;
                    }
                    default: return c - (float)Math.Floor(c);
                }
            }
        }
    }
}
