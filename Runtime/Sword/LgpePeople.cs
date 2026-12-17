using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using PokeModelExporter.Model;

namespace PokeModelExporter.Sword
{
    // Let's Go Pikachu / Eevee's people (lgpe1 2026-12-08, owner: "btw support includes trainer motions"): the 106 archives of
    // archive/chara/data/tr/<id>.gfpak (tr0001_00_hero Chase, tr0002_00_heroine Elaine, tr0003_00_rival Trace, the eight Gym
    // Leaders tr0008-0014 + Giovanni tr0015, the Elite Four tr0018-0021, Red, Blue (tr0023_00_green: his Japanese name),
    // Green (tr0089_00_blue), the Kanto classes), for PokeSim's trainer bodies. Written as Sword/Shield's people are
    // (SwshPeople: ExportBody, ExportSet), with what differs (our own reading of the files):
    //   - one archive per person holds the model, its textures and every clip list (<short>_battle01 / _field01.gfbanmcfg);
    //     54 of them have a battle set: ba0001_wait01_loop (the stance), ba0002_wait02 (an idle), ba0030_ball01 (the throw),
    //     ba0050_order01, ba0060 / 0061 lose01_start / _loop, ba0070_toujou01_loop (the entrance's held pose: no start clip),
    //     and the face clips zz9999_eye01 / mouth01 (PartOf). Chase and Elaine also have sally01 / 02 (sending the partner
    //     out) and two event waits: left out.
    //   - the rig is Sword/Shield's GF rig without the face's bones (no eyelids, brows or cheeks: the jaw and lips only),
    //     its joint numbers counting every bone (palette 2, as Sword/Shield's people);
    //   - the materials are CharaDefaultShader's with their own parameter names (L0ColTex, L0UVTranslateU...: SwshModelReader
    //     reads them under Sword/Shield's; CharaEyeShader's iris layer L1ColTex, at L1ScaleU/V, is baked under the eye atlas's holes
    //     as the Pokemon's iris is, unless it is the unset default chara_d_white / chara_d_alpha: most people draw their own eyes
    //     under the alpha, faceblink), and the face is the eye material's 2 x 4 atlas (eyes, brows and lids drawn together)
    //     slid by the clips (uv:eye@u/@v, cells: U 0 / -0.5, V 0 / 0.25 / 0.5 / 0.75), never a bone: the blink is the
    //     atlas cell the face clip eye01 holds (V 0.75 on everyone read), as a quick clip of its own (eye_blink01: open, shut
    //     three frames, open at 30 fps, as Ultra Sun/Moon's people blink), and the plain face's eye_close is that cell.
    public static class LgpePeople
    {
        // The output's version (PokeSim's LgpeTrainerBodies / TrainerMotions stamps): bump when either export changes.
        // (faces2) The battle set's own version, apart from the body's (PokeSim's LgpeSetStamp has both, the body's stamp only Version):
        // a change to ExportSet alone re-converts the sets, not every body. (1, faces2: the talking clip zz9999_mouth01 as talk01_loop,
        // the eye states from the face clip's timing: the blink half / shut as eye_close 0.5 / 1, "lgpe:determined", "lgpe:dismayed";
        // no quick blink for a face without a blink, Brock's.)
        public const int SetVersion = 1;
        public const int Version = 3; // (3, faceblink: an unset iris layer, chara_d_white / chara_d_alpha, isn't laid under the eye atlas: Erika's irises. 2, padnon1: the eyes' rest cell also as KHR_texture_transform, for plain glTF importers)

        public const string Folder = "archive/chara/data/tr/";

        public static string Short(string id) => SwshPeople.Short(id);

        public static SwshPack Open(LgpeGame game, string id)
        {
            var data = game?.Read(Folder + id + ".gfpak");
            return data == null ? null : SwshPack.Open(data, id, null);
        }

        // Every person's id (the archives' names).
        public static IEnumerable<string> Ids(LgpeGame game) => game.Folder(Folder, "tr*.gfpak").Keys.Select(f => f.Substring(0, f.Length - 6));

        // Whether the person has a battle set of its own (its archive holds <short>_battle01.gfbanmcfg).
        public static bool HasBattleSet(LgpeGame game, string id)
        {
            string path = game?.FindFile(Folder + id + ".gfpak");
            return path != null && SwshPack.NameHashes(path).Contains(Gfpak.Hash(Short(id) + "_battle01.gfbanmcfg"));
        }

        // Let's Go's battle clip -> Scarlet/Violet's part (TrainerMotions.Part), null = left out.
        public static string PartOf(string clip)
        {
            switch (clip)
            {
                case "ba0001_wait01_loop": return "battlewait01_loop";
                case "ba0002_wait02": return "battle_idle01";
                case "ba0030_ball01": return "ballthrow01";
                case "ba0050_order01": return "order01";
                case "ba0060_lose01_start": return "lose01_start";
                case "ba0061_lose01_loop": return "lose01_loop";
                case "ba0070_toujou01_loop": return "advent01_loop";
                case "zz9999_eye01": return "eye_close01";
            }
            return null;
        }

        // "<short>_1<nnnn>_<part>" (the face clip: "<short>_89999_eye_close01"), as SwshPeople.ClipName.
        public static string ClipName(string id, string clip)
        {
            string part = PartOf(clip);
            if (part == null) return null;
            return $"{Short(id)}_{(clip.StartsWith("zz", StringComparison.Ordinal) ? "8" : "1")}{clip.Substring(2, 4)}_{part}";
        }

        // (faces2) The set's clips: ClipName's and the talking face clip zz9999_mouth01 as talk01_loop (the mouth's bones, its jaw
        // giving the plain face's mouth_a: SwshPeople.AddPlainFace; its eyes' track, the atlas stepped through as zz9999_eye01 does,
        // is left out: Blink). Not the body's.
        public static string SetClipName(string id, string clip) => clip == "zz9999_mouth01" ? $"{Short(id)}_89998_talk01_loop" : ClipName(id, clip);

        public static SwshPeople.Body ExportBody(LgpeGame game, string id)
        {
            var pack = Open(game, id);
            return pack == null ? null : SwshPeople.ExportBody(pack, pack, id, ClipName, faceLayers: true);
        }

        // (export-all 2026-12-09, owner: a user making his own game in Unreal needs every animation) The body with every clip
        // of the person's archive on it, under the game's own names (the battle and field lists, sally01 / 02, the event
        // waits, the face clips zz9999_eye01 / mouth01, the riding and event motions...): one file another engine imports as a
        // skinned mesh with its animations (SwshPeople.ExportBody allClips). Its Channels: each clip's eye-atlas UV offsets
        // and decal visibility, which a glTF animation can't carry. Not PokeSim's input (that is ExportBody + ExportSet).
        public static SwshPeople.Body ExportAll(LgpeGame game, string id)
        {
            var pack = Open(game, id);
            return pack == null ? null : SwshPeople.ExportBody(pack, pack, id, ClipName, faceLayers: true, allClips: true);
        }

        public static SwshPeople.Set ExportSet(LgpeGame game, string id)
        {
            var pack = Open(game, id);
            if (pack == null || !pack.Clips.ContainsKey("ba0001_wait01_loop")) return null;
            // (trainerpose round 2) with the person's field stand, walk and run from its field list (FieldClipName)
            return SwshPeople.ExportSet(pack, pack, id, SetClipName, (set, model, clips) => { Blink(set, model, clips, id); SwshPeople.AddClips(pack, id, model, set, clips, FieldClipName); });
        }

        // (trainerpose round 2, PokeSim owner 2026-12-15: a player's chosen set's own walk) The field list's stand, walk and run
        // (fi0001_wait01_loop, fi0010_walk01_loop, fi0012_run01_loop; in 51 of the 53 people their Origin carries the travel,
        // Blaine's walk 1.3 m/s and run 5.6 m/s, while the Black Belt walks in place and Lance has no walk) under Scarlet/Violet's
        // field names, "<short>_0<nnnn>_<part>"; null = left out. Not in the body's clips.
        public static string FieldClipName(string id, string clip)
        {
            string part = clip == "fi0001_wait01_loop" ? "defaultwait01_loop" : clip == "fi0010_walk01_loop" ? "walk01_loop" : clip == "fi0012_run01_loop" ? "run01_loop" : null;
            return part == null ? null : $"{Short(id)}_0{clip.Substring(2, 4)}_{part}";
        }

        // The face's states and the quick blink from the atlas (before the set is written: SwshPeople.ExportSet's hook). (faces2,
        // PokeSim owner 2026-12-17: one table for every body) The face clip zz9999_eye01 steps through the eye atlas at the same
        // moments on all 53 people with a battle set (60 fps keys 20, 40, 60, 80; 42 of them exactly so): the blink's half and shut,
        // then the determined face order01, the entrance's held pose and the throw show (column 0 row 3) and the dismayed one at the
        // loss's start (column 1 row 0). A moment showing the rest or an earlier state is no state of that person's: Brock, tr0032 and
        // tr0044 have no half or shut, Chase and Elaine (their own Leye / Reye) only half and shut, tr0023 no determined, tr0089 and
        // tr0090 no dismayed. Every clip then gets each eye's closing (half 0.5, shut 1), "lgpe:determined" and "lgpe:dismayed" where
        // it shows them (TrainerFace.LgpeFaces); the talking clip loses the eyes' track. The quick blink: open, shut (or half), open on
        // each eye material; none for a face with neither. (Until faces2 the shut cell was the one the face clip held longest: on
        // Brock, tr0032 and tr0044 the determined face, so an avatar wearing their sets shut its eyes through their order and throw.)
        static readonly (string state, int frame)[] EyeStates = { ("half", 15), ("shut", 25), ("determined", 35), ("dismayed", 40) }; // (30 fps: the middle of each step, the last key)

        // Blaine's cells past the open one are his sunglasses' glints and flames over the same open eyes (his battle clips cycle
        // them: column 1 row 0 through his fidget, three in his entrance's loop): no blink, no face, no states; until faces2 his
        // quick blink flashed a flame.
        static readonly HashSet<string> NoEyeStates = new HashSet<string>(StringComparer.Ordinal) { "tr0014_00_fire" };

        static bool SameCell(float au, float av, float bu, float bv) => Math.Abs(au - bu) < 0.02f && Math.Abs(av - bv) < 0.02f;

        static void Blink(SwshPeople.Set set, ModelData model, List<AnimationData> clips, string id)
        {
            var eye = clips.FirstOrDefault(c => c.Name.EndsWith("_eye_close01", StringComparison.Ordinal));
            if (eye == null || !set.Channels.TryGetValue(eye.Name, out var ch) || ch.Frames < 2) return;
            // (the face clip's own names and values as read: the loop below gives every clip, this one too, new arrays)
            string[] eyeNames = ch.Names;
            float[] eyeValues = ch.Values;
            int n0 = eyeNames.Length, eyeFrames = ch.Frames;
            var mats = eyeNames.Where(x => x.StartsWith("uv:", StringComparison.Ordinal) && x.EndsWith("@u", StringComparison.Ordinal)).Select(x => x.Substring(3, x.Length - 5))
                .Where(m => Array.IndexOf(eyeNames, $"uv:{m}@v") >= 0).ToList();
            if (mats.Count == 0) return;
            (float u, float v) At(string m, int f)
            {
                f = Math.Min(f, eyeFrames - 1);
                return (eyeValues[f * n0 + Array.IndexOf(eyeNames, $"uv:{m}@u")], eyeValues[f * n0 + Array.IndexOf(eyeNames, $"uv:{m}@v")]);
            }
            // The person's states, read on the first eye material (both eyes switch together).
            string first = mats[0];
            var rest = At(first, 0);
            var states = new Dictionary<string, int>();
            bool none = NoEyeStates.Contains(id);
            if (none) set.Notes.Add("no eye states (its cells are glints over the same eyes)");
            else foreach (var (state, frame) in EyeStates)
            {
                var c = At(first, frame);
                if (SameCell(c.u, c.v, rest.u, rest.v) || states.Values.Any(f => SameCell(At(first, f).u, At(first, f).v, c.u, c.v))) continue;
                states[state] = frame;
            }
            set.Notes.Add($"eye states on {first}: rest ({rest.u:0.###}, {rest.v:0.###}){string.Concat(states.Select(kv => $", {kv.Key} ({At(first, kv.Value).u:0.###}, {At(first, kv.Value).v:0.###})"))}");
            // Every clip: each eye's closing and the two faces; the talking clip without the eyes' track.
            foreach (var kv in set.Channels.ToList())
            {
                var c = kv.Value;
                int n = c.Names.Length;
                if (kv.Key.EndsWith("_talk01_loop", StringComparison.Ordinal))
                {
                    // (its eyes step through the atlas as the face clip's do: no blink or face while it talks)
                    var keep = Enumerable.Range(0, n).Where(i => !mats.Any(m => c.Names[i] == $"uv:{m}@u" || c.Names[i] == $"uv:{m}@v")).ToArray();
                    var kept = new float[c.Frames * keep.Length];
                    for (int f = 0; f < c.Frames; f++) for (int k = 0; k < keep.Length; k++) kept[f * keep.Length + k] = c.Values[f * n + keep[k]];
                    c.Names = keep.Select(i => c.Names[i]).ToArray();
                    c.Values = kept;
                    continue;
                }
                int u = Array.IndexOf(c.Names, $"uv:{first}@u"), v = Array.IndexOf(c.Names, $"uv:{first}@v");
                if (u < 0 || v < 0 || c.Names.Contains("eye_l:eye_close")) continue;
                bool Shows(int f, string state) => states.TryGetValue(state, out int at) && SameCell(c.Values[f * n + u], c.Values[f * n + v], At(first, at).u, At(first, at).v);
                var closing = new float[c.Frames];
                var faces = new[] { ("lgpe:determined", new float[c.Frames]), ("lgpe:dismayed", new float[c.Frames]) };
                for (int f = 0; f < c.Frames; f++)
                {
                    closing[f] = Shows(f, "shut") ? 1 : Shows(f, "half") ? 0.5f : 0;
                    faces[0].Item2[f] = Shows(f, "determined") ? 1 : 0;
                    faces[1].Item2[f] = Shows(f, "dismayed") ? 1 : 0;
                }
                var added = new List<(string, float[])> { ("eye_l:eye_close", closing), ("eye_r:eye_close", closing) };
                added.AddRange(faces.Where(x => x.Item2.Any(w => w > 0)));
                int m = n + added.Count;
                var values = new float[c.Frames * m];
                for (int f = 0; f < c.Frames; f++)
                {
                    Array.Copy(c.Values, f * n, values, f * m, n);
                    for (int k = 0; k < added.Count; k++) values[f * m + n + k] = added[k].Item2[f];
                }
                c.Names = c.Names.Concat(added.Select(x => x.Item1)).ToArray();
                c.Values = values;
            }
            // The quick blink: open, shut for three frames, open (30 fps, ~0.13 s), each eye material on its own shut (or half) cell.
            int blinkAt = states.TryGetValue("shut", out int sf) ? sf : states.TryGetValue("half", out int hf) ? hf : -1;
            if (blinkAt < 0) { set.Notes.Add("no quick blink: the face has no half or shut cell"); return; }
            var waist = model.Nodes.FirstOrDefault(x => x.Name == "Waist") ?? model.Nodes[0];
            var quick = new AnimationData { Name = $"{Short(eye.Name)}_80005_eye_blink01", FramesPerSecond = 30, FrameCount = 5 };
            var times = Enumerable.Range(0, quick.FrameCount).Select(f => (float)f).ToArray();
            quick.Tracks.Add(new BoneTrackData
            {
                Bone = waist.Name,
                Translation = new Keys<Vector3> { Times = times, Values = times.Select(_ => waist.Translation).ToArray() },
                Rotation = new Keys<Quaternion> { Times = (float[])times.Clone(), Values = times.Select(_ => waist.Rotation).ToArray() },
                Scale = new Keys<Vector3> { Times = (float[])times.Clone(), Values = times.Select(_ => waist.Scale).ToArray() },
            });
            var names = new List<string>();
            var columns = new List<float[]>();
            foreach (var mat in mats)
            {
                var (ru, rv) = At(mat, 0);
                var (su, sv) = At(mat, blinkAt);
                names.Add($"uv:{mat}@u"); columns.Add(new[] { ru, su, su, su, ru });
                names.Add($"uv:{mat}@v"); columns.Add(new[] { rv, sv, sv, sv, rv });
            }
            float most = states.ContainsKey("shut") ? 1 : 0.5f;
            var shutness = new[] { 0f, most, most, most, 0 };
            names.Add("eye_l:eye_close"); columns.Add(shutness);
            names.Add("eye_r:eye_close"); columns.Add(shutness);
            var quickCh = new SwshPeople.Channels { Frames = 5, Names = names.ToArray(), Values = new float[5 * names.Count] };
            for (int f = 0; f < 5; f++) for (int c = 0; c < names.Count; c++) quickCh.Values[f * names.Count + c] = columns[c][f];
            set.Channels[quick.Name] = quickCh;
            clips.Add(quick);
        }
    }
}
