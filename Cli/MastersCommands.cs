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
//   masters-deform <masters folder> <actor> | --all       (mtr4) the springs a body carries (the .deform read: chains, numbers, shapes)
//   masters-ownfit <masters folder> <actor> | --all       (mtr6) PokeSim's own springs fitted to the actor's clips: a table
//   masters-renewed <masters folder> --out <file>         the bodies MastersBackFaces changes, with the meshes it draws from the front alone
//       (actor, tab, meshes): PokeSim's list of the bodies at MastersPeople.BackFacesVersion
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
            case "masters-deform":
            {
                // (mtr4) an actor's springs as the body carries them (MastersDynamics), or every actor's summary with --all
                var game = Open(plain[1]);
                var actors = rest.Contains("--all") ? game.Actors().ToList() : new List<string> { plain[2] };
                int read = 0, none = 0, failed = 0, chains = 0, bones = 0, shapes = 0;
                foreach (var actor in actors)
                {
                    try
                    {
                        var files = game.Model(actor);
                        var lmdBytes = files.Lmd != null ? game.Read(files.Lmd) : null;
                        var parents = lmdBytes != null
                            ? Lmd.Read(lmdBytes).Bones.GroupBy(b => b.Name).ToDictionary(g => g.Key, g => string.IsNullOrEmpty(g.First().Parent) ? null : g.First().Parent, StringComparer.Ordinal)
                            : null;
                        var d = MastersDynamics.Read(game, actor, parents);
                        if (d == null) { none++; if (actors.Count == 1) Console.WriteLine($"{actor}: no .deform"); continue; }
                        read++;
                        chains += d.Deformers.Sum(x => x.Chains.Count); bones += d.Deformers.Sum(x => x.Particles.Count); shapes += d.Shapes.Count;
                        Console.WriteLine($"{actor}\t{d.Summary()}\t{string.Join(" ", d.Deformers.SelectMany(x => x.Chains).Select(c => string.Join(">", c)))}{(d.Notes.Count > 0 ? "\t" + string.Join("; ", d.Notes) : "")}");
                        if (actors.Count == 1) Console.WriteLine(d.ToJson());
                    }
                    catch (Exception e) { failed++; Console.WriteLine($"{actor}\tFAILED {e.Message}"); }
                }
                if (actors.Count > 1) Console.WriteLine($"{read} read, {none} without a .deform, {failed} failed; {chains} chains, {bones} bones, {shapes} collision shapes");
                return failed > 0 ? 1 : 0;
            }
            case "masters-ownfit":
            {
                // (mtr6) PokeSim's own springs fitted to an actor's clips (MastersOwnSprings), or every actor's with --all: a table
                var game = Open(plain[1]);
                var actors = rest.Contains("--all") ? game.Actors().Where(game.HasModel).ToList() : new List<string> { plain[2] };
                Console.WriteLine("actor	chain	bones	collides	fitted	pull	damping	gravity	keyed swing cm	fitted swing cm	keyed sag cm	error cm	ms");
                foreach (var actor in actors)
                {
                    try
                    {
                        var watch = System.Diagnostics.Stopwatch.StartNew();
                        var files = game.Model(actor);
                        var lmd = Lmd.Read(game.Read(files.Lmd));
                        var model = new PokeModelExporter.Model.ModelData();
                        var idx = new Dictionary<string, int>(StringComparer.Ordinal);
                        foreach (var b in lmd.Bones)
                        {
                            if (idx.ContainsKey(b.Name)) continue;
                            var node = new PokeModelExporter.Model.NodeData { Name = b.Name };
                            if (System.Numerics.Matrix4x4.Decompose(b.Local, out var sc, out var rot, out var tr)) { node.Translation = tr; node.Rotation = System.Numerics.Quaternion.Normalize(rot); node.Scale = sc; }
                            idx[b.Name] = model.Nodes.Count; model.Nodes.Add(node);
                        }
                        foreach (var b in lmd.Bones) if (!string.IsNullOrEmpty(b.Parent) && idx.TryGetValue(b.Parent, out int pi) && idx[b.Name] != pi) model.Nodes[idx[b.Name]].Parent = pi;
                        var parents = lmd.Bones.GroupBy(b => b.Name).ToDictionary(g => g.Key, g => string.IsNullOrEmpty(g.First().Parent) ? null : g.First().Parent, StringComparer.Ordinal);
                        var dyn = MastersDynamics.Read(game, actor, parents);
                        var fit = MastersOwnSprings.Fit(game, actor, model, dyn?.Deformers.SelectMany(d => d.Chains).SelectMany(c => c) ?? Enumerable.Empty<string>());
                        if (fit.LeftOut > 0) Console.WriteLine($"{actor}	(left out: {fit.LeftOut} chains: {string.Join("; ", fit.Notes.Where(n => n.Contains("left out")))})");
                        foreach (var c in fit.Chains)
                            Console.WriteLine($"{actor}	{c.Bones[0]}	{c.Bones.Length}	{(c.Legs ? "legs" : "-")}	{(c.Fitted ? "yes" : "still")}	{c.Pull:0.###}	{c.Damping:0.###}	{c.Gravity:0.##}	{c.KeyedSwing:0.00}	{c.SimSwing:0.00}	{c.KeyedSag:0.00}	{c.Error:0.00}	{watch.ElapsedMilliseconds}");
                    }
                    catch (Exception e) { Console.WriteLine($"{actor}	FAILED {e.Message}"); }
                }
                return 0;
            }
            case "masters-renewed":
            {
                var game = Open(plain[1]);
                string file = Option("--out") ?? throw new ArgumentException("--out <file>");
                var found = new SortedDictionary<string, string>(StringComparer.Ordinal);
                int bodies = 0, failed = 0;
                System.Threading.Tasks.Parallel.ForEach(game.Actors().Where(game.HasModel).ToList(), new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, actor =>
                {
                    try
                    {
                        string note = MastersPeople.ExportBody(game, actor).Notes.FirstOrDefault(n => n.StartsWith(MastersPeople.HidingNote, StringComparison.Ordinal));
                        lock (found) { bodies++; if (note != null) found[actor] = note.Substring(MastersPeople.HidingNote.Length); }
                    }
                    catch (Exception e) { lock (found) failed++; Console.WriteLine($"{actor}\tFAILED {e.Message}"); }
                });
                File.WriteAllLines(file, found.Select(f => f.Key + "\t" + f.Value));
                Console.WriteLine($"{found.Count} of {bodies} bodies ({failed} failed): {file}");
                return failed == 0 ? 0 : 1;
            }
            case "masters-layers":
            {
                // (mtr8) per model: coincident layer pairs (two meshes sharing places within 1 mm with opposite normals: an
                // outer surface and its lining) and cloth meshes with no such partner (one layer: seen from behind, culled)
                var game = Open(plain[1]);
                var actors = rest.Contains("--all") ? game.Actors().Where(game.HasModel).ToList() : new List<string> { plain[2] };
                string[] cloth = { "skirt", "cloak", "cape", "mantle", "coat", "cloth", "dress", "scarf", "stole", "jacket" };
                int withPairs = 0, models = 0, single = 0;
                foreach (var actor in actors)
                {
                    try
                    {
                        var lmd = Lmd.Read(game.Read(game.Model(actor).Lmd));
                        models++;
                        var meshes = lmd.Meshes.Where(m => m.Positions != null && m.Normals != null).ToList();
                        var pairs = new List<string>();
                        var paired = new HashSet<string>();
                        for (int a = 0; a < meshes.Count; a++)
                            for (int b = 0; b < meshes.Count; b++)
                            {
                                if (a != b && meshes[a].Positions.Length > meshes[b].Positions.Length || (meshes[a].Positions.Length == meshes[b].Positions.Length && a > b)) continue;
                                var grid = new Dictionary<(int, int, int), List<int>>();
                                var B = meshes[b];
                                for (int i = 0; i < B.Positions.Length; i++)
                                {
                                    var k = ((int)Math.Floor(B.Positions[i].X * 500), (int)Math.Floor(B.Positions[i].Y * 500), (int)Math.Floor(B.Positions[i].Z * 500));
                                    if (!grid.TryGetValue(k, out var l)) grid[k] = l = new List<int>(); l.Add(i);
                                }
                                var A = meshes[a];
                                int hit = 0;
                                for (int i = 0; i < A.Positions.Length; i++)
                                {
                                    var p = A.Positions[i];
                                    bool found = false;
                                    for (int dx = -1; dx <= 1 && !found; dx++) for (int dy = -1; dy <= 1 && !found; dy++) for (int dz = -1; dz <= 1 && !found; dz++)
                                        if (grid.TryGetValue(((int)Math.Floor(p.X * 500) + dx, (int)Math.Floor(p.Y * 500) + dy, (int)Math.Floor(p.Z * 500) + dz), out var l))
                                            foreach (int j in l)
                                                if ((a != b || j != i) && (B.Positions[j] - p).Length() < 0.001f && System.Numerics.Vector3.Dot(B.Normals[j], A.Normals[i]) < -0.5f) { found = true; break; }
                                    if (found) hit++;
                                }
                                if (hit >= 0.3 * A.Positions.Length && hit >= 8) { pairs.Add(a == b ? $"{A.Node} (both sides in one mesh) {hit}/{A.Positions.Length}" : $"{A.Node}+{B.Node} {hit}/{A.Positions.Length}"); paired.Add(A.Node); paired.Add(B.Node); }
                            }
                        var singles = meshes.Select(m => m.Node).Distinct().Where(n => cloth.Any(w => n.ToLowerInvariant().Contains(w)) && !paired.Contains(n)).ToList();
                        if (pairs.Count > 0) withPairs++;
                        single += singles.Count;
                        if (pairs.Count > 0 || singles.Count > 0) Console.WriteLine($"{actor}	pairs: {string.Join(", ", pairs)}	one-layer cloth: {string.Join(", ", singles)}");
                    }
                    catch (Exception e) { Console.WriteLine($"{actor}	FAILED {e.Message}"); }
                }
                Console.WriteLine($"{models} models: {withPairs} with coincident layer pairs; {single} one-layer cloth meshes");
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
                    {
                        Console.WriteLine($"  {t.Target} kind {t.TargetKind} mask {t.Mask}: S {t.Scale?.Count ?? 0}, R {t.Rotation?.Count ?? 0}, T {t.Translation?.Count ?? 0} keys");
                        // (face1) a face clip's cells: the uv0 offsets it steps through
                        if (t.Target == "uv0" && t.Translation != null)
                            Console.WriteLine("    cells " + string.Join(" ", Enumerable.Range(0, t.Translation.Count).Select(i => $"{t.Translation.Times[i]:0.##}:({t.Translation.Values[i * 3]:0.##}, {t.Translation.Values[i * 3 + 1]:0.##})")));
                    }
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
