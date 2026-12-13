using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PokeModelExporter.Formats;
using PokeModelExporter.Masters;

// Pokemon Masters EX (mtr1 2026-12-13): its trainers as PokeSim converts them (MastersGame, Lmd, MastersPeople). Reads the
// player's own extracted files (Trainers/<actor>/...; nothing decrypted).
//   masters-actors <masters folder>                       every actor: model, motions, outfit folder it plays its motions from
//   masters-person <masters folder> <actor> [--clips idle,join] [--set] --out <dir>
//       <actor>.glb: the body (skeleton, skin, meshes, materials with their ETC2 textures as PNG) with the named motions on it
//       as glTF animations (clip names as the actor's ActorConfig ends them: idle, join, start_battle, direct, switch_out,
//       222_pose_03_battlefin...; or an animation id: 10, 30, 10001). --set: also <actor>_set.glb (the battle set PokeSim
//       converts: the skeleton with the clips under Scarlet/Violet's part names) and <actor>_channels.txt
//   masters-lmd <file.lmd>                                an LMD's contents (bones, materials, meshes and their layouts, clips)
//   masters-ktx <file.ktx> --out <file.png>               a texture decoded (ETC2 / EAC)
// <masters folder>: the game's folder (holding Trainers/: the owner's "Masters EX", the server's "masters-ex"), or a games
// folder holding it (Documents/PokeSim/Games: MastersGame.FindFolder).
static class MastersCommands
{
    public static bool Handles(string command) => command.StartsWith("masters-", StringComparison.Ordinal);

    static MastersGame Open(string folder) => MastersGame.TryOpen(folder) ?? throw new InvalidOperationException("no Masters EX files (Trainers/) in " + folder);

    public static int Run(List<string> rest)
    {
        string Option(string name) => rest.IndexOf(name) is int o && o >= 0 && o + 1 < rest.Count ? rest[o + 1] : null;
        var plain = rest.Where((a, i) => !a.StartsWith("--", StringComparison.Ordinal) && (i == 0 || !rest[i - 1].StartsWith("--", StringComparison.Ordinal))).ToList();
        switch (rest[0])
        {
            case "masters-actors":
            {
                var game = Open(plain[1]);
                int n = 0;
                foreach (var actor in game.Actors())
                {
                    var files = game.Model(actor);
                    var animations = game.Animations(actor);
                    var from = animations.Select(a => a.Path.Split('/').Skip(1).FirstOrDefault()).Where(a => a != null && a != actor).Distinct().ToList();
                    Console.WriteLine($"{actor}\tmodel {(files.Lmd == null ? "-" : Path.GetFileName(files.Lmd))}\t{animations.Count} animations{(from.Count > 0 ? "\tmotions of " + string.Join(", ", from) : "")}");
                    n++;
                }
                Console.WriteLine($"{n} actors in {game.Trainers}");
                return 0;
            }
            case "masters-person":
            {
                var game = Open(plain[1]);
                string actor = plain[2];
                string dir = Option("--out") ?? throw new ArgumentException("--out <dir>");
                var clips = (Option("--clips") ?? "").Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(c => c.Trim()).ToList();
                var body = MastersPeople.ExportBody(game, actor, clips);
                Directory.CreateDirectory(dir);
                string file = Path.Combine(dir, actor + ".glb");
                File.WriteAllBytes(file, body.Glb);
                foreach (var note in body.Notes) Console.WriteLine(note);
                Console.WriteLine($"wrote {file}");
                if (rest.Contains("--set"))
                {
                    // (mtr3) the battle set as PokeSim converts it: the skeleton with the clips under Scarlet/Violet's part
                    // names, and each clip's channels' names
                    var set = MastersPeople.ExportSet(game, actor);
                    if (set == null) { Console.WriteLine($"{actor}: no battle set"); return 0; }
                    foreach (var note in set.Notes) Console.WriteLine("set: " + note);
                    File.WriteAllBytes(Path.Combine(dir, actor + "_set.glb"), set.Glb);
                    File.WriteAllLines(Path.Combine(dir, actor + "_channels.txt"),
                        set.Channels.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key}\t{kv.Value.Frames} frames\t{string.Join(" ", kv.Value.Names)}"));
                    Console.WriteLine($"wrote {Path.Combine(dir, actor + "_set.glb")} and {actor}_channels.txt");
                }
                return 0;
            }
            case "masters-lmd":
            {
                var lmd = Lmd.Read(File.ReadAllBytes(plain[1]));
                Console.WriteLine($"LMD {lmd.Version}: {string.Join(", ", lmd.Kinds)}");
                if (lmd.Bones.Count > 0)
                {
                    Console.WriteLine($"{lmd.Bones.Count} bones");
                    foreach (var b in lmd.Bones) Console.WriteLine($"  {b.Name} <- {(b.Parent.Length == 0 ? "(root)" : b.Parent)} kind {b.Kind} T ({b.Local.M41:0.###}, {b.Local.M42:0.###}, {b.Local.M43:0.###})");
                }
                foreach (var m in lmd.Materials) Console.WriteLine($"material {m.Name}: {string.Join(", ", m.Textures)}");
                foreach (var t in lmd.Textures) Console.WriteLine($"texture {t.Name}: {t.Image} ({t.UvSet})");
                foreach (var m in lmd.Meshes)
                    Console.WriteLine($"mesh {m.Id}: {m.VertexCount} vertices x {m.Stride} bytes, {m.Indices?.Length / 3} triangles, {m.Palette.Length} joints, layout " +
                        string.Join(" ", m.Layout.Select(e => $"{e.Attribute}:{e.Components}@{e.Offset}/{e.Format}")));
                foreach (var c in lmd.Clips)
                {
                    Console.WriteLine($"clip {c.Name}: {c.Duration:0.###} s, {c.Fps:0.#} fps, kind {c.Kind}, {c.Tracks.Count} tracks");
                    foreach (var t in c.Tracks.Take(12))
                        Console.WriteLine($"  {t.Target} kind {t.TargetKind} mask {t.Mask}: S {t.Scale?.Count ?? 0}, R {t.Rotation?.Count ?? 0}, T {t.Translation?.Count ?? 0} keys");
                }
                foreach (var note in lmd.Notes) Console.WriteLine("note: " + note);
                return 0;
            }
            case "masters-ktx":
            {
                var ktx = Ktx.Read(File.ReadAllBytes(plain[1]));
                Console.WriteLine($"{ktx.FormatName}, {ktx.Width} x {ktx.Height}, {ktx.Levels} levels, orientation {ktx.Orientation ?? "-"}");
                string png = Option("--out");
                if (png != null)
                {
                    File.WriteAllBytes(png, PokeModelExporter.Export.Png.Encode(ktx.DecodeRgba(), ktx.Width, ktx.Height));
                    Console.WriteLine("wrote " + png);
                }
                return 0;
            }
        }
        Console.WriteLine("masters-actors <folder> | masters-person <folder> <actor> [--clips idle,join] --out <dir> | masters-lmd <file> | masters-ktx <file> --out <png>");
        return 1;
    }
}
