using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PokeModelExporter.Sword;

// Let's Go Pikachu / Eevee (lgpe1 2026-12-08): its Pokemon and people as PokeSim converts them (LgpeGame, LgpeModelExport,
// LgpePeople). The archive-level commands (swsh-inspect, swsh-gfbmdl, swsh-tex, swsh-face, swsh-mat <pak>) read its archives
// too (the same GFLXPACK family).
//   lgpe-catalog <lets go folder> [species...]   species, form, gender, shiny -> model archive (the partners' bd models too)
//   lgpe-model <lets go folder> <dex> [form] [--female] [--shiny] --out <dir>   model.glb + actor.json (LgpeModelExport)
//   lgpe-person <lets go folder> <id, e.g. tr0008_00_rock> --out <dir>   <id>.glb (the body) + <id>_set.glb + <id>_channels.txt
//   lgpe-people <lets go folder>   every person's id and whether it has a battle set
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
                var result = LgpeModelExport.Export(game, model, dex, form, gender, shiny, Console.WriteLine);
                string dir = Out();
                Directory.CreateDirectory(dir);
                File.WriteAllBytes(Path.Combine(dir, "model.glb"), result.Glb);
                File.WriteAllText(Path.Combine(dir, "actor.json"), result.ActorManifest);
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
        Console.Error.WriteLine("lgpe commands: lgpe-catalog | lgpe-model | lgpe-person | lgpe-people");
        return 1;
    }
}
