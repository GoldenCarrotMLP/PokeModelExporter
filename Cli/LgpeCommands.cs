using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PokeModelExporter.Sword;

// Let's Go Pikachu / Eevee (lgpe1 2026-12-08): its Pokemon and people as PokeSim converts them (LgpeGame, LgpeModelExport,
// LgpePeople). The archive-level commands (swsh-inspect, swsh-gfbmdl, swsh-tex, swsh-face, swsh-mat <pak>) read its archives
// too (the same GFLXPACK family).
//   lgpe-catalog <lets go folder> [species...]   species, form, gender, shiny -> model archive (the partners' bd models too)
//   lgpe-model <lets go folder> <dex> [form] [--female] [--shiny] [--all-clips] --out <dir>
//       model.glb (mesh, skeleton, baked textures, clips) + actor.json (LgpeModelExport). Without --all-clips: PokeSim's
//       curated clips (battle wait / idle / land / roar / attacks / damage / down, field wait / walk / run, two emotes, the
//       face clips, wideuse moves) renamed to Scarlet/Violet's clip names. --all-clips: every clip of the archive under the
//       game's own names (ba*, fi*, kw*, ri*, ev*, eye01, mouth01...), loops, events and root motion as the files have them,
//       plus face.json (per clip, 30 fps: the eye / mouth atlas's UV offset as KHR_texture_transform offsets; see FaceJson).
//   lgpe-person <lets go folder> <id, e.g. tr0008_00_rock> [--all-clips] --out <dir>
//       <id>.glb (the body, no clips) + <id>_set.glb (skeleton + PokeSim's battle clips, Scarlet/Violet's names) +
//       <id>_channels.txt (their non-bone channels' names). --all-clips adds <id>_all.glb (the body with every clip of the
//       person on it, the game's names: battle and field lists, sally, event waits, riding, face clips) and <id>_face.json
//       (the same format: the eye atlas's UV offsets, the decal meshes' visibility).
//   lgpe-people <lets go folder>   every person's id and whether it has a battle set
//   lgpe-stage <lets go folder> <background, e.g. btl_N_nibi> --out <file.glb>   a battle background as a static GLB (LgpeStage)
//   lgpe-stages <lets go folder> [--out <file.json>] [--boss]   the stage list (LgpeStage.Build; every archive the background table
//       names, --boss the 14 Boss Rush backgrounds), SwshStages' format with game "lgpe"; without Sword/Shield's placement table the floors aren't measured
// <lets go folder>: the game's folder (holding romFS/), or a games folder (Documents/PokeSim/Games: LgpeGame.FindFolder).
static class LgpeCommands
{
    public static bool Handles(string command) => command.StartsWith("lgpe-", StringComparison.Ordinal);

    static LgpeGame Open(string folder) =>
        LgpeGame.TryOpen(folder) ?? LgpeGame.TryOpen(LgpeGame.FindFolder(folder)) ?? throw new InvalidOperationException("no Let's Go files in " + folder);

    public static int Run(List<string> rest)
    {
        string Out() => rest.IndexOf("--out") is int o && o >= 0 ? rest[o + 1] : throw new ArgumentException("--out <dir>");
        var plain = rest.Where((a, i) => !a.StartsWith("--", StringComparison.Ordinal) && (i == 0 || rest[i - 1] != "--out")).ToList();
        switch (rest[0])
        {
            case "lgpe-stage":
            {
                var game = Open(plain[1]);
                var glb = LgpeStage.Export(game.Read, plain[2], Console.WriteLine) ?? throw new InvalidOperationException("no background " + plain[2]);
                File.WriteAllBytes(Out(), glb);
                Console.WriteLine($"{plain[2]}: {glb.Length / 1024} KB");
                return 0;
            }
            case "lgpe-stages":
            {
                var game = Open(plain[1]);
                var names = rest.Contains("--boss") ? (IEnumerable<string>)LgpeStage.Backgrounds : LgpeStage.TableBackgrounds(game.Read(LgpeStage.Table));
                var stages = LgpeStage.Build(game.Read, names, null, Console.WriteLine);
                foreach (var st in stages) Console.WriteLine($"lgpe:{st.Area}	{(st.Drawable ? "drawn" : "not drawn")}	{string.Join(", ", st.Shaders)}");
                foreach (var (list, row, archive) in LgpeStage.Rows(game.Read(LgpeStage.Table))) Console.WriteLine($"row {list}.{row}	{archive ?? "-"}");
                Console.WriteLine("sky: " + string.Join(", ", (IEnumerable<string>)LgpeStage.SkyBackgrounds(game.Read(LgpeStage.Table)) ?? new[] { "(no table)" }));
                int o = rest.IndexOf("--out");
                if (o >= 0) File.WriteAllText(rest[o + 1], SwshStages.ToJson(stages, game.Stamp, "lgpe", LgpeStage.ListVersion));
                return 0;
            }
            case "lgpe-catalog":
            {
                var game = Open(plain[1]);
                var want = plain.Skip(2).Select(int.Parse).ToHashSet();
                Console.WriteLine($"{game.Models.Count} catalog entries; stamp {game.Stamp}");
                foreach (var m in game.Models.Where(m => want.Count == 0 || want.Contains(m.Species)))
                    Console.WriteLine($"#{m.Species} form {m.Form} gender {m.Gender} shiny {(m.Shiny ? 1 : 0)}: {m.Archive} ({m.ModelName})");
                foreach (var (s, f, a) in LgpeGame.Partners)
                    if (want.Count == 0 || want.Contains(s)) Console.WriteLine($"#{s} form {f} partner: {a} {(game.FindFile(a) != null ? "" : "(missing)")}");
                return 0;
            }
            case "lgpe-model":
            {
                var game = Open(plain[1]);
                int dex = int.Parse(plain[2]), form = plain.Count > 3 ? int.Parse(plain[3]) : 0, gender = rest.Contains("--female") ? 1 : 0;
                bool shiny = rest.Contains("--shiny");
                var model = game.Find(dex, form, gender, shiny) ?? game.Find(dex, form, gender) ?? throw new InvalidOperationException($"#{dex} form {form} not in the catalog");
                var stats = game.Stats(dex, form);
                Console.WriteLine($"#{dex} form {form}: {model.Archive} ({model.ModelName}); stats {(stats == null ? "-" : string.Join("/", stats))}, types {string.Join("/", game.Types(dex, form) ?? new string[0])}");
                var result = LgpeModelExport.Export(game, model, dex, form, gender, shiny, Console.WriteLine, rest.Contains("--all-clips"));
                string dir = Out();
                Directory.CreateDirectory(dir);
                File.WriteAllBytes(Path.Combine(dir, "model.glb"), result.Glb);
                File.WriteAllText(Path.Combine(dir, "actor.json"), result.ActorManifest);
                if (rest.Contains("--all-clips")) File.WriteAllText(Path.Combine(dir, "face.json"), FaceJson(result.Model));
                Console.WriteLine($"{result.Model.Animations.Count} clips: {string.Join(", ", result.Model.Animations.Select(a => a.Name))}");
                Console.WriteLine($"model.glb {result.Glb.Length / 1024} KB -> {dir}");
                return 0;
            }
            case "lgpe-person":
            {
                var game = Open(plain[1]);
                string id = plain[2], dir = Out();
                Directory.CreateDirectory(dir);
                var body = LgpePeople.ExportBody(game, id) ?? throw new InvalidOperationException("no person " + id);
                File.WriteAllBytes(Path.Combine(dir, id + ".glb"), body.Glb);
                foreach (var n in body.Notes) Console.WriteLine("body: " + n);
                Console.WriteLine($"body {body.Glb.Length / 1024} KB");
                if (rest.Contains("--all-clips"))
                {
                    var all = LgpePeople.ExportAll(game, id);
                    File.WriteAllBytes(Path.Combine(dir, id + "_all.glb"), all.Glb);
                    File.WriteAllText(Path.Combine(dir, id + "_face.json"), FaceJson(all));
                    Console.WriteLine($"all {all.Glb.Length / 1024} KB, {all.Channels.Count} clips: {string.Join(", ", all.Channels.Keys)}");
                }
                var set = LgpePeople.ExportSet(game, id);
                if (set == null) { Console.WriteLine("no battle set"); return 0; }
                File.WriteAllBytes(Path.Combine(dir, id + "_set.glb"), set.Glb);
                using (var w = new StreamWriter(Path.Combine(dir, id + "_channels.txt")))
                    foreach (var kv in set.Channels) w.WriteLine($"{kv.Key}\t{kv.Value.Frames}\t{string.Join(",", kv.Value.Names)}");
                foreach (var n in set.Notes) Console.WriteLine("set: " + n);
                Console.WriteLine($"set {set.Glb.Length / 1024} KB, {set.Channels.Count} clips: {string.Join(", ", set.Channels.Keys)}");
                return 0;
            }
            case "lgpe-people":
            {
                var game = Open(plain[1]);
                foreach (var id in LgpePeople.Ids(game)) Console.WriteLine($"{id}\t{(LgpePeople.HasBattleSet(game, id) ? "battle" : "-")}");
                return 0;
            }
        }
        Console.Error.WriteLine(string.Join(Environment.NewLine,
            "lgpe commands:",
            "  lgpe-catalog <lets go folder> [species...]",
            "  lgpe-model <lets go folder> <dex> [form] [--female] [--shiny] [--all-clips] --out <dir>   model.glb + actor.json; --all-clips: every clip, the game's names, + face.json",
            "  lgpe-person <lets go folder> <id> [--all-clips] --out <dir>   body + battle set; --all-clips: + <id>_all.glb (body with every clip) + <id>_face.json",
            "  lgpe-people <lets go folder>"));
        return 1;
    }

    // <name>_face.json (--all-clips): what the clips do to the face that a glTF animation can't carry. The eyes and mouths
    // are cells of a texture atlas picked by the material's UV offset (no bones, no blend shapes); people also show / hide
    // decal meshes. Per clip, sampled at 30 fps from frame 0 to the clip's end, the offset in KHR_texture_transform's terms
    // (applied to the material's baseColorTexture with the material's "scale": uv' = uv x scale + offset, glTF's v down):
    // { "fps": 30, "materials": { mat: { "scale": [u, v], "offset": [u, v] (rest) } },
    //   "clips": { clip: { "frames": n, "uv": { mat: [[u, v], ...] }, "visible": { mesh: [0|1, ...] } } } }
    // Clips that don't touch a material leave it out (it stays at rest).
    sealed class FaceClip
    {
        public string Name;
        public int Frames;
        public readonly Dictionary<string, (float[] U, float[] V)> Uv = new Dictionary<string, (float[], float[])>(); // Unity _ST offsets
        public readonly Dictionary<string, int[]> Visible = new Dictionary<string, int[]>();
    }

    // st: by material, Unity's _ST (scale u, v, offset u, v; v up) at rest.
    static string FaceJson(IDictionary<string, float[]> st, IEnumerable<FaceClip> clips)
    {
        string F(float x) => x.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
        string S(string x) => "\"" + x.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        // Unity's _ST offset (v up) -> glTF's (v down): 1 - scale v - offset v
        string Off(float[] m, float u, float v) => $"[{F(u)},{F(1 - m[1] - v)}]";
        var sb = new System.Text.StringBuilder();
        sb.Append("{\"fps\":").Append(F(SwshPeople.Channels.Fps)).Append(",\"materials\":{");
        sb.Append(string.Join(",", st.Select(kv => $"{S(kv.Key)}:{{\"scale\":[{F(kv.Value[0])},{F(kv.Value[1])}],\"offset\":{Off(kv.Value, kv.Value[2], kv.Value[3])}}}")));
        sb.Append("},\"clips\":{");
        sb.Append(string.Join(",", clips.Select(c =>
        {
            var uv = c.Uv.Where(kv => st.ContainsKey(kv.Key)).Select(kv =>
                $"{S(kv.Key)}:[{string.Join(",", Enumerable.Range(0, c.Frames).Select(f => Off(st[kv.Key], kv.Value.U[f], kv.Value.V[f])))}]");
            var vis = c.Visible.Select(kv => $"{S(kv.Key)}:[{string.Join(",", kv.Value)}]");
            return $"{S(c.Name)}:{{\"frames\":{c.Frames},\"uv\":{{{string.Join(",", uv)}}},\"visible\":{{{string.Join(",", vis)}}}}}";
        })));
        sb.Append("}}");
        return sb.ToString();
    }

    // A person's (SwshPeople's channels, already at 30 fps).
    static string FaceJson(SwshPeople.Body body) => FaceJson(body.FaceST, body.Channels.Select(kv =>
    {
        var ch = kv.Value;
        int n = ch.Names.Length;
        float[] Column(int c) => Enumerable.Range(0, ch.Frames).Select(f => ch.Values[f * n + c]).ToArray();
        var clip = new FaceClip { Name = kv.Key, Frames = ch.Frames };
        foreach (var mat in body.FaceST.Keys)
        {
            int u = Array.IndexOf(ch.Names, $"uv:{mat}@u"), v = Array.IndexOf(ch.Names, $"uv:{mat}@v");
            if (u >= 0 && v >= 0) clip.Uv[mat] = (Column(u), Column(v));
        }
        for (int c = 0; c < n; c++)
            if (ch.Names[c].StartsWith("vis:", StringComparison.Ordinal)) clip.Visible[ch.Names[c].Substring(4)] = Column(c).Select(x => x > 0.5f ? 1 : 0).ToArray();
        return clip;
    }));

    // A Pokemon's (its clips' "UVScaleOffset" material tracks, Unity's _ST, held between keys; times in the clip's frames),
    // the rest taken from the eye clip's first frame (else the first clip that has the material).
    static string FaceJson(PokeModelExporter.Model.ModelData model)
    {
        float Step(PokeModelExporter.Model.Keys<float> k, float f)
        {
            if (k == null || k.Values.Length == 0) return 0;
            int i = 0;
            while (i + 1 < k.Times.Length && k.Times[i + 1] <= f + 1e-3f) i++;
            return k.Values[i];
        }
        var st = new Dictionary<string, float[]>();
        var clips = new List<FaceClip>();
        foreach (var a in model.Animations.OrderBy(a => a.Name == "eye01" ? 0 : 1))
        {
            float fps = a.FramesPerSecond > 0 ? a.FramesPerSecond : 30;
            int frames = Math.Max(2, (int)Math.Ceiling(Math.Max(0, a.FrameCount - 1) / fps * SwshPeople.Channels.Fps) + 1);
            float Source(int f) => Math.Min(f / SwshPeople.Channels.Fps * fps, Math.Max(0, a.FrameCount - 1));
            var clip = new FaceClip { Name = a.Name, Frames = frames };
            foreach (var t in a.MaterialTracks.Where(t => t.Parameter == "UVScaleOffset" && t.Material != null))
            {
                if (!st.ContainsKey(t.Material)) st[t.Material] = new[] { Step(t.R, 0), Step(t.G, 0), Step(t.B, 0), Step(t.A, 0) };
                clip.Uv[t.Material] = (Enumerable.Range(0, frames).Select(f => Step(t.B, Source(f))).ToArray(), Enumerable.Range(0, frames).Select(f => Step(t.A, Source(f))).ToArray());
            }
            foreach (var v in a.VisibilityTracks)
                clip.Visible[v.Mesh] = Enumerable.Range(0, frames).Select(f =>
                {
                    if (v.Fixed.HasValue) return v.Fixed.Value ? 1 : 0;
                    int i = 0;
                    while (i + 1 < v.Keys.Times.Length && v.Keys.Times[i + 1] <= Source(f) + 1e-3f) i++;
                    return v.Keys.Values.Length > 0 && v.Keys.Values[i] ? 1 : 0;
                }).ToArray();
            clips.Add(clip);
        }
        return FaceJson(st, clips.OrderBy(c => c.Name, StringComparer.Ordinal));
    }
}
