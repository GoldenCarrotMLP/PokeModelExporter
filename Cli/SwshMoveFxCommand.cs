// swsh-movefx --game <Games/sword-shield> --out <movefx dir> [--svshaders <dir>] [move numbers...]
//   Sword/Shield's move sequences (battle/waza/sequence/ew<move>*.bseq) as MoveFx JSON beside Scarlet/Violet's:
//   <out>/swsh<move, 4 digits>.json (SwshMoveFx), the particles' textures and primitives merged into textures.json /
//   primitives.json (Scarlet/Violet's entries win), recorded under "swsh:archive/battle/effect/<name>.gfpak" for the
//   engine's FxGameCache to read from the player's Sword/Shield files (GameModels.ReadGameFile).

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PokeModelExporter.Export;
using PokeModelExporter.Formats;
using PokeModelExporter.Scarlet;
using PokeModelExporter.Sword;
using PokeModelExporter.Sword.Vfx;

static class SwshMoveFxCommand
{
    public const string SourcePrefix = "swsh:";

    public static int Run(List<string> rest, string swshFolder, string oodlePath)
    {
        int o = rest.IndexOf("--out"), svs = rest.IndexOf("--svshaders");
        if (o < 0) { Console.Error.WriteLine("swsh-movefx --game <sword-shield folder> --out <dir> [--svshaders <dir>] [moves...]"); return 1; }
        string outDir = Path.GetFullPath(rest[o + 1]);
        if (svs >= 0) SvShaderGen.OutDir = Path.GetFullPath(rest[svs + 1]);
        if (rest.Contains("--allshaders")) { SvMoveFx.AllShaders = true; rest.Remove("--allshaders"); }
        var skip = new HashSet<int> { o + 1, svs + 1 };
        var only = new HashSet<int>(rest.Select((a, i) => (a, i)).Where(x => x.i > 0 && !skip.Contains(x.i) && int.TryParse(x.a, out _)).Select(x => int.Parse(x.a)));
        using var game = SwshGame.TryOpen(swshFolder, oodlePath);
        if (game == null) { Console.Error.WriteLine($"No Sword/Shield files under {swshFolder}"); return 1; }
        Directory.CreateDirectory(outDir);
        var heights = new Dictionary<(int, int), float>();
        SwshMoveFx.BattleHeightOf = (species, form) => heights.TryGetValue((species, form), out var h) ? h : heights[(species, form)] = game.BattleHeight(species, form);
        var byMove = new SortedDictionary<int, Dictionary<string, PokeModelExporter.Sword.Vfx.SwshSequence>>();
        // Max Moves (eg<move>: 743 Max Guard, 757-774 by type) and the G-Max moves (eg<Max Move>_<species>, e.g. eg757_0006 =
        // Charizard's G-Max Wildfire; _turn = its field's damage each turn, _only = the screen / gravity it sets) beside the
        // ew files; _short (Max Raid only: keys 0 = 6 / 7) is left out. _shock (wave 7, wildfire): the version the game plays when
        // the Max Move's added effect took hold (the weather, the G-Max side fire...: the battle server's effect step 0x8d66300 sets
        // the view command 135's argument 7, which 0x8e7c5d0 turns into "eg%03d_%04d_shock" / "eg%03d_shock"), with the last
        // shockwave on the target and ~100 frames more; written as "<variant>_shock" ("shock" for the plain Max Move).
        // SWSH_SHOCK=0 leaves them out (as before wave 7).
        bool shock = Environment.GetEnvironmentVariable("SWSH_SHOCK") != "0";
        var sequenceFiles = game.Folder("battle/waza/sequence", "ew*.bseq")
            .Concat(game.Folder("battle/waza/sequence", "eg*.bseq").Where(kv =>
                System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileNameWithoutExtension(kv.Key), shock ? @"^eg\d+(?:_\d{4})?(?:_(?:turn|only|shock))?$" : @"^eg\d+(?:_\d{4})?(?:_(?:turn|only))?$")));
        foreach (var kv in sequenceFiles)
        {
            string stem = Path.GetFileNameWithoutExtension(kv.Key);
            var m = System.Text.RegularExpressions.Regex.Match(stem, @"^e[wg](\d+)(?:_.*)?$");
            if (!m.Success) continue;
            int move = int.Parse(m.Groups[1].Value);
            if (only.Count > 0 && !only.Contains(move)) continue;
            try
            {
                var seq = PokeModelExporter.Sword.Vfx.SwshSequence.Read(File.ReadAllBytes(kv.Value));
                if (!byMove.TryGetValue(move, out var d)) byMove[move] = d = new Dictionary<string, PokeModelExporter.Sword.Vfx.SwshSequence>();
                d[stem] = seq;
            }
            catch (Exception e) { Console.WriteLine($"{stem}: {e.Message}"); }
        }
        // An eg number is a Max Move only where the move's ew sequences are the empty stubs (one record): eg777 (a raid's
        // short hit) shares its number with Decorate, a real ew777.
        foreach (var d in byMove.Values)
            if (d.Keys.Any(k => k.StartsWith("eg")) && d.Any(kv => kv.Key.StartsWith("ew") && kv.Value.Records.Count > 1))
                foreach (var k in d.Keys.Where(k => k.StartsWith("eg")).ToList()) d.Remove(k);
        var particles = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        string Path_(string name) => $"archive/battle/effect/{name}.gfpak";
        byte[] Particle(string name)
        {
            if (particles.TryGetValue(name, out var d)) return d;
            string file = game.FindFile(Path_(name));
            try { d = file != null ? SwshParticles.Load(file, game.Oodle) : null; }
            catch (Exception e) { Console.WriteLine($"{name}: {e.Message}"); d = null; }
            return particles[name] = d;
        }
        // "swsh:<archive>.gfpak/<entry name>" -> that entry (the storm's particles, wave 7)
        byte[] StormEntry(string sourcePath)
        {
            string p = sourcePath.StartsWith(SourcePrefix) ? sourcePath.Substring(SourcePrefix.Length) : sourcePath;
            int at = p.IndexOf(".gfpak/", StringComparison.Ordinal);
            try
            {
                var bytes = game.Read(p.Substring(0, at + 6));
                var pak = bytes != null ? new Gfpak(bytes, game.Oodle) : null;
                var e = pak?.Find(p.Substring(at + 7));
                return e != null ? pak.Read(e) : null;
            }
            catch (Exception ex) { Console.WriteLine($"{p}: {ex.Message}"); return null; }
        }
        var textureSources = new SortedDictionary<string, (string path, int cx, int cy)>(StringComparer.Ordinal);
        var primitiveShapes = new SortedDictionary<string, FxPrimitiveShape>(StringComparer.Ordinal);
        int files = 0, emitters = 0;
        long total = 0;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        foreach (var kv in byMove)
        {
            string json = SwshMoveFx.Export(kv.Key, kv.Value, Particle, name => SourcePrefix + Path_(name), out int count,
                (path, name, cx, cy) => { if (!textureSources.ContainsKey(name)) textureSources[name] = (path, cx, cy); },
                (path, name, prim) => { if (!primitiveShapes.ContainsKey(name)) { var shape = FxPrimitiveShape.Analyze(prim); shape.Source = path; primitiveShapes[name] = shape; } });
            File.WriteAllText(Path.Combine(outDir, $"swsh{kv.Key:D4}.json"), json);
            files++; emitters += count; total += json.Length;
            particles.Clear(); // (one move's files at a time)
        }
        Console.WriteLine($"Sword/Shield: {files} moves, {emitters} emitters, {total / 1024} KB -> {outDir} ({watch.ElapsedMilliseconds} ms)");

        // The Dynamax storm (swsh_gstorm.json, SwshMoveFx.ExportStorm; wave 7): g_effect's particles by entry name; their textures and
        // primitives recorded under "swsh:archive/g_effect/g_effect.gfpak/<name>.ptcl" (the engine reads archive entries by name).
        // SWSH_GSTORM=0 leaves it out (as before wave 7); only on a whole run.
        if ((only.Count == 0 || only.Contains(0)) && Environment.GetEnvironmentVariable("SWSH_GSTORM") != "0") // ("0" alone: the storm only)
        {
            Gfpak stormPak = null;
            try { var bytes = game.Read(SwshMoveFx.StormArchive); stormPak = bytes != null ? new Gfpak(bytes, game.Oodle) : null; }
            catch (Exception e) { Console.WriteLine($"{SwshMoveFx.StormArchive}: {e.Message}"); }
            if (stormPak != null)
            {
                byte[] StormParticle(string name) { var e = stormPak.Find(name + ".ptcl"); return e != null ? stormPak.Read(e) : null; }
                foreach (var n in SwshMoveFx.StormEffects) particles[n] = StormParticle(n);
                string json = SwshMoveFx.ExportStorm(n => particles.TryGetValue(n, out var d) ? d : null, n => SourcePrefix + SwshMoveFx.StormPath(n), out int count,
                    (path, name, cx, cy) => { if (!textureSources.ContainsKey(name)) textureSources[name] = (path, cx, cy); },
                    (path, name, prim) => { if (!primitiveShapes.ContainsKey(name)) { var shape = FxPrimitiveShape.Analyze(prim); shape.Source = path; primitiveShapes[name] = shape; } });
                File.WriteAllText(Path.Combine(outDir, "swsh_gstorm.json"), json);
                Console.WriteLine($"Sword/Shield: Dynamax storm, {count} emitters -> swsh_gstorm.json");
                particles.Clear();
            }
        }

        // The Dynamax landing (swsh_dmaxland.json, SwshMoveFx.ExportLand; wave 7, dmaxland): eg_ball01.bseq per land (condition 9)
        // and eg_land01.bseq, through the moves' writer. SWSH_DMAXLAND=0 leaves it out; only on a whole run (or "0").
        if ((only.Count == 0 || only.Contains(0)) && Environment.GetEnvironmentVariable("SWSH_DMAXLAND") != "0")
        {
            PokeModelExporter.Sword.Vfx.SwshSequence Seq(string stem)
            {
                string file = game.FindFile($"battle/waza/sequence/{stem}.bseq");
                try { return file != null ? PokeModelExporter.Sword.Vfx.SwshSequence.Read(File.ReadAllBytes(file)) : null; }
                catch (Exception e) { Console.WriteLine($"{stem}: {e.Message}"); return null; }
            }
            var ball = Seq(SwshMoveFx.LandSequence);
            if (ball != null)
            {
                string json = SwshMoveFx.ExportLand(ball, Seq(SwshMoveFx.LandOldSequence), Particle, name => SourcePrefix + Path_(name), out int count,
                    (path, name, cx, cy) => { if (!textureSources.ContainsKey(name)) textureSources[name] = (path, cx, cy); },
                    (path, name, prim) => { if (!primitiveShapes.ContainsKey(name)) { var shape = FxPrimitiveShape.Analyze(prim); shape.Source = path; primitiveShapes[name] = shape; } });
                File.WriteAllText(Path.Combine(outDir, "swsh_dmaxland.json"), json);
                Console.WriteLine($"Sword/Shield: Dynamax landing, {count} emitters -> swsh_dmaxland.json");
                particles.Clear();
            }
        }

        var pw = new JsonWriter(indent: false);
        pw.BeginObject();
        foreach (var kv in primitiveShapes) { pw.Name(kv.Key); kv.Value.Write(pw); }
        pw.EndObject();
        File.WriteAllText(Path.Combine(outDir, "primitives.json"), Merge(Path.Combine(outDir, "primitives.json"), pw.ToString()));

        var tw = new JsonWriter(indent: false);
        tw.BeginObject();
        int analysed = 0;
        foreach (var group in textureSources.GroupBy(t => t.Value.path))
        {
            string effect = Path.GetFileNameWithoutExtension(group.Key);
            // (the storm's: an entry of g_effect's archive, wave 7)
            var data = group.Key.Contains(".gfpak/") ? StormEntry(group.Key) : Particle(effect);
            particles.Clear();
            if (data == null) continue;
            var ptcl = VfxbFile.Read(data);
            if (ptcl.Bntx.Count == 0) continue;
            var bntx = ptcl.Bntx.ToArray();
            var index = new Dictionary<string, int>();
            for (int i = 0; i < Bntx.Count(bntx); i++) index[Bntx.Name(bntx, i)] = i;
            foreach (var t in group)
            {
                if (!index.TryGetValue(t.Key, out int at)) continue;
                try
                {
                    var tex = Bntx.Read(bntx, at);
                    var shape = FxTextureShape.Analyze(FxTextureShape.Mask(Bntx.Mapped(tex), tex.Width, tex.Height, tex.Format), tex.Width, tex.Height, t.Value.cx, t.Value.cy);
                    shape.Source = t.Value.path;
                    tw.Name(t.Key);
                    shape.Write(tw);
                    analysed++;
                }
                catch (Exception e) { Console.WriteLine($"{t.Key}: {e.Message}"); }
            }
        }
        tw.EndObject();
        File.WriteAllText(Path.Combine(outDir, "textures.json"), Merge(Path.Combine(outDir, "textures.json"), tw.ToString()));
        Console.WriteLine($"Sword/Shield: {analysed}/{textureSources.Count} textures, {primitiveShapes.Count} primitives merged ({watch.ElapsedMilliseconds} ms)");
        return 0;
    }

    // Scarlet/Violet's entries stay; Sword/Shield's add what's missing.
    static string Merge(string existingFile, string added)
    {
        if (!File.Exists(existingFile)) return added;
        var into = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(existingFile)).AsObject();
        var more = System.Text.Json.Nodes.JsonNode.Parse(added).AsObject();
        foreach (var kv in more.ToList())
            if (!into.ContainsKey(kv.Key)) { more.Remove(kv.Key); into[kv.Key] = kv.Value; }
        return into.ToJsonString();
    }
}
