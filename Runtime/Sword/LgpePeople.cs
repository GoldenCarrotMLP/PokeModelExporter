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
            return SwshPeople.ExportSet(pack, pack, id, ClipName, (set, model, clips) => { Blink(set, model, clips); SwshPeople.AddClips(pack, id, model, set, clips, FieldClipName); });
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

        // The quick blink and the plain face's eyes from the atlas (before the set is written: SwshPeople.ExportSet's hook).
        static void Blink(SwshPeople.Set set, ModelData model, List<AnimationData> clips)
        {
            var eye = clips.FirstOrDefault(c => c.Name.EndsWith("_eye_close01", StringComparison.Ordinal));
            if (eye == null || !set.Channels.TryGetValue(eye.Name, out var ch)) return;
            var shut = new Dictionary<string, (float ru, float rv, float su, float sv)>();
            foreach (var name in ch.Names.Where(n => n.StartsWith("uv:", StringComparison.Ordinal) && n.EndsWith("@u", StringComparison.Ordinal)))
            {
                string mat = name.Substring(3, name.Length - 5);
                int u = Array.IndexOf(ch.Names, name), v = Array.IndexOf(ch.Names, $"uv:{mat}@v");
                if (v < 0 || ch.Frames < 2) continue;
                int n = ch.Names.Length;
                float ru = ch.Values[u], rv = ch.Values[v]; // (frame 0: the rest cell)
                // The cell the clip holds longest away from rest (snapped to the frame values as they are).
                var held = Enumerable.Range(0, ch.Frames).Select(f => (ch.Values[f * n + u], ch.Values[f * n + v]))
                    .Where(c => Math.Abs(c.Item1 - ru) > 1e-3f || Math.Abs(c.Item2 - rv) > 1e-3f)
                    .GroupBy(c => (Math.Round(c.Item1, 3), Math.Round(c.Item2, 3))).OrderByDescending(g => g.Count()).FirstOrDefault();
                if (held == null || held.Count() < 3) continue;
                shut[mat] = (ru, rv, (float)held.Key.Item1, (float)held.Key.Item2);
                set.Notes.Add($"blink {mat}: rest ({ru:0.###}, {rv:0.###}), shut ({held.Key.Item1:0.###}, {held.Key.Item2:0.###}) {held.Count()} frames");
            }
            if (shut.Count == 0) return;
            // The plain face: an eye at the shut cell is closed (every clip).
            foreach (var kv in set.Channels.ToList())
            {
                var c = kv.Value;
                if (c.Names.Contains("eye_l:eye_close")) continue;
                var cols = new List<float[]>();
                foreach (var (mat, cell) in shut)
                {
                    int u = Array.IndexOf(c.Names, $"uv:{mat}@u"), v = Array.IndexOf(c.Names, $"uv:{mat}@v");
                    if (u < 0 || v < 0) continue;
                    var col = new float[c.Frames];
                    for (int f = 0; f < c.Frames; f++)
                        col[f] = Math.Abs(c.Values[f * c.Names.Length + u] - cell.su) < 0.02f && Math.Abs(c.Values[f * c.Names.Length + v] - cell.sv) < 0.02f ? 1 : 0;
                    cols.Add(col);
                    break;
                }
                if (cols.Count == 0) continue;
                int n = c.Names.Length, m = n + 2;
                var values = new float[c.Frames * m];
                for (int f = 0; f < c.Frames; f++)
                {
                    Array.Copy(c.Values, f * n, values, f * m, n);
                    values[f * m + n] = values[f * m + n + 1] = cols[0][f];
                }
                c.Names = c.Names.Concat(new[] { "eye_l:eye_close", "eye_r:eye_close" }).ToArray();
                c.Values = values;
            }
            // The quick blink: open, shut for three frames, open (30 fps, ~0.13 s).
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
            foreach (var (mat, cell) in shut)
            {
                names.Add($"uv:{mat}@u"); columns.Add(new[] { cell.ru, cell.su, cell.su, cell.su, cell.ru });
                names.Add($"uv:{mat}@v"); columns.Add(new[] { cell.rv, cell.sv, cell.sv, cell.sv, cell.rv });
            }
            var shutness = new[] { 0f, 1, 1, 1, 0 };
            names.Add("eye_l:eye_close"); columns.Add(shutness);
            names.Add("eye_r:eye_close"); columns.Add(shutness);
            var quickCh = new SwshPeople.Channels { Frames = 5, Names = names.ToArray(), Values = new float[5 * names.Count] };
            for (int f = 0; f < 5; f++) for (int c = 0; c < names.Count; c++) quickCh.Values[f * names.Count + c] = columns[c][f];
            set.Channels[quick.Name] = quickCh;
            clips.Add(quick);
        }
    }
}
