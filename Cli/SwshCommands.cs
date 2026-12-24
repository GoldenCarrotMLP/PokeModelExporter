// Sword/Shield research commands (swsh-*): read a Pokemon's .gfpak (skeleton, clips, animation config) and compare
// it with Scarlet/Violet's model of the same species.
//   swsh-inspect <pmNNNN_FF.gfpak> [--tracks]          entries, bones, clips (frames, fps, loop, channel kinds, events)
//   swsh-compare <pmNNNN_FF.gfpak> <dex> [form]        bones vs. the SV skeleton: names, parents, rest poses, scale
//   swsh-glb <pmNNNN_FF.gfpak> <dex> [form] --clips <part,part> [--sv-clips <part,part>] --out <file.glb>
//                                                      the SV model with its clips + the chosen SwSh clips (named swsh_*)
//   swsh-skel <pmNNNN_FF.gfpak> --clips <part,part> --out <file.glb>   the SwSh skeleton alone with its clips (no mesh)
//   swsh-signatures <sword-shield folder> [--out <file.json>]          the signature-move index (SwshSignatures)
//   swsh-import <sword-shield folder> <dex> [form] [--clips a,b] --out <dir>   the SV model as the game converts it, with SwSh's extras
//   swsh-materials <sword-shield folder> <dex> [form] [--gmax] [--like part]   a model's materials as its file has them
//   swsh-mat / swsh-events / swsh-face <pak> [clip parts]              material tracks, events, the face atlases and openness

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using PokeModelExporter.Export;
using PokeModelExporter.Formats;
using PokeModelExporter.Model;
using PokeModelExporter.Scarlet;
using PokeModelExporter.Sword;

static class SwshCommands
{
    public sealed class Pack
    {
        public Gfpak Archive;
        public string Model;               // e.g. pm0815_00
        public List<SwshReaders.Bone> Bones;
        public byte[] ModelFile;
        public List<(string Name, string File)> Resources = new List<(string, string)>();
        public int Configs; // battle, field, camp: one .gfbanmcfg each
        public Dictionary<string, Gfpak.Entry> Clips = new Dictionary<string, Gfpak.Entry>(); // clip name -> entry
    }

    public static Pack Open(string path, Oodle oodle)
    {
        var pak = new Gfpak(File.ReadAllBytes(path), oodle);
        var pack = new Pack { Archive = pak, Model = Path.GetFileNameWithoutExtension(path) };
        foreach (var e in pak.Entries)
        {
            byte[] d;
            try { d = pak.Read(e); } catch (Exception x) { Console.Error.WriteLine($"entry {e.Index}: {x.Message}"); continue; }
            if (TryResources(d, out var res)) { pack.Resources.AddRange(res.Where(r => !pack.Resources.Any(x => x.File == r.Item2))); e.Name = $"(animation config {pack.Configs++}: {res.Count} clips)"; }
            else if (pack.Bones == null && TryBones(d, out var bones)) { pack.Bones = bones; pack.ModelFile = d; }
        }
        pak.Resolve(pack.Resources.Select(r => r.File));
        foreach (var r in pack.Resources)
        {
            var e = pak.Entries.FirstOrDefault(x => x.Name == r.File);
            if (e != null && !pack.Clips.ContainsKey(r.Name)) pack.Clips[r.Name] = e;
        }
        return pack;
    }

    static bool TryResources(byte[] d, out List<(string, string)> res)
    {
        res = null;
        try { res = SwshReaders.ClipResources(d); } catch { return false; }
        return res.Count > 0 && res.All(r => r.Item2 != null && r.Item2.EndsWith(".gfbanm"));
    }

    static bool TryBones(byte[] d, out List<SwshReaders.Bone> bones)
    {
        bones = null;
        try { bones = SwshReaders.ReadBones(d); } catch { return false; }
        var list = bones;
        return list.Count > 3 && list.All(b => !string.IsNullOrEmpty(b.Name) && b.Parent < list.Count);
    }

    public static int Run(List<string> rest, string gameFolder, string oodlePath)
    {
        if (rest[0] == "swsh-catalog") // swsh-catalog <poke_resource_table.gfbpmcatalog> [species...]: species -> model archive, clips
        {
            var root = FbTable.Root(File.ReadAllBytes(rest[1]));
            var models = root.Vector(1);
            var want = rest.Skip(2).Select(int.Parse).ToHashSet();
            Console.WriteLine($"{models.Length} models");
            for (int i = 0; i < models.Length; i++)
            {
                var m = models.Table(i);
                var meta = m.Table(0);
                int species = meta.U16(0);
                if (want.Count > 0 && !want.Contains(species)) continue;
                var anims = m.Vector(4);
                Console.WriteLine($"#{species} form {meta.U16(1)} gender {meta.U8(2)} shiny {meta.U8(3)}: {m.String(3)}  model {m.String(1)}  {anims.Length} clips");
                if (want.Count > 0)
                    for (int k = 0; k < anims.Length; k++) Console.WriteLine($"    {anims.Table(k).String(0),-28} {anims.Table(k).String(1)}");
            }
            return 0;
        }
        if (rest[0] == "swsh-person") // swsh-person <sword-shield folder> <id, e.g. tr0002_00_friend> --out <dir>: <id>.glb (the body) + <id>_set.glb (skeleton + battle clips) + <id>_channels.txt (SwshPeople)
        {
            using var game = SwshGame.TryOpen(rest[1], oodlePath) ?? throw new InvalidOperationException("no Sword/Shield files in " + rest[1]);
            string id = rest[2], dir = rest[rest.IndexOf("--out") + 1];
            Directory.CreateDirectory(dir);
            var body = SwshPeople.ExportBody(game, id) ?? throw new InvalidOperationException("no model " + id);
            File.WriteAllBytes(Path.Combine(dir, id + ".glb"), body.Glb);
            foreach (var n in body.Notes) Console.WriteLine("body: " + n);
            Console.WriteLine($"body {body.Glb.Length / 1024} KB");
            var set = SwshPeople.ExportSet(game, id);
            if (set == null) { Console.WriteLine("no battle set"); return 0; }
            File.WriteAllBytes(Path.Combine(dir, id + "_set.glb"), set.Glb);
            using var w = new StreamWriter(Path.Combine(dir, id + "_channels.txt"));
            foreach (var kv in set.Channels) w.WriteLine($"{kv.Key}\t{kv.Value.Frames}\t{string.Join(",", kv.Value.Names)}");
            foreach (var n in set.Notes) Console.WriteLine("set: " + n);
            Console.WriteLine($"set {set.Glb.Length / 1024} KB, {set.Channels.Count} clips: {string.Join(", ", set.Channels.Keys)}");
            return 0;
        }
        if (rest[0] == "swsh-signatures") // swsh-signatures <sword-shield folder> [--out <file.json>]: the signature-move index
        {
            using var game = SwshGame.TryOpen(rest[1], oodlePath) ?? throw new InvalidOperationException("no Sword/Shield files in " + rest[1]);
            var entries = SwshSignatures.Build(game, Console.WriteLine);
            Console.WriteLine($"{entries.Count} sequences, {entries.Count(e => e.Owners.Count > 0)} with an owner, {entries.Count(e => e.Clips.Count > 0)} with a clip of the user, " +
                $"{entries.Where(e => e.Clips.Count > 0).SelectMany(e => e.Owners).Distinct().Count()} Pokemon with a clip");
            int o = rest.IndexOf("--out");
            if (o >= 0) File.WriteAllText(rest[o + 1], SwshSignatures.ToJson(entries, game.Stamp));
            return 0;
        }
        if (rest[0] == "swsh-stages") // swsh-stages <sword-shield folder> [--out <file.json>]: the battle areas as a stage list (SwshStages): a line each, then the JSON
        {
            using var source = SwshSource.TryOpen(rest[1], oodlePath) ?? throw new InvalidOperationException("no Sword/Shield files in " + rest[1]);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var stages = SwshStages.Build(source.ReadParticle, Console.WriteLine) ?? throw new InvalidOperationException("no " + SwshStages.Background);
            string F(float v) => v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
            foreach (var s in stages)
                Console.WriteLine($"{s.Id}\t{s.Area}\t{s.Ground}\t{(s.Drawable ? "drawn" : "phase 2")}\tfel_{s.Preset:D3} ({s.PresetFrom}{(s.GamePreset >= 0 && s.GamePreset != s.Preset ? $"; own fel_{s.GamePreset:D3}" : "")})\t{s.Name ?? "-"}\t" +
                    $"centre {s.CentreFrom} ({F(s.Centre.X)}, {F(s.Centre.Y)}, {F(s.Centre.Z)}) turn {F(s.Turn)}\t{string.Join(", ", s.Models)}\t{string.Join("; ", s.Issues.Select(i => i.Kind + (i.Place != null ? " " + i.Place : "") + (i.Metres != 0 ? " " + F(i.Metres) + " m" : "")))}");
            Console.WriteLine($"{stages.Count} areas, {stages.Count(s => s.Drawable)} drawn today, {stages.Count(s => s.Issues.Count == 0)} without issues, {watch.ElapsedMilliseconds} ms");
            int o = rest.IndexOf("--out");
            if (o >= 0) File.WriteAllText(rest[o + 1], SwshStages.ToJson(stages, source.Game.Stamp));
            return 0;
        }
        if (rest[0] == "swsh-stage") // swsh-stage <sword-shield folder> [dex[:form]...]: the battle's default placements and waiting camera (SwshStage), then each species' size class and heights
        {
            using var game = SwshGame.TryOpen(rest[1], oodlePath) ?? throw new InvalidOperationException("no Sword/Shield files in " + rest[1]);
            var stage = SwshStage.TryRead(game) ?? throw new InvalidOperationException("no battle_default_placement_data.bin");
            string F(float v) => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
            foreach (var (layout, slots) in new[] { (0, 2), (1, 4) })
                for (int slot = 0; slot < slots; slot++)
                    Console.WriteLine($"layout {layout} slot {slot}: " + string.Join("  ", Enumerable.Range(0, 6).Select(c => { var p = stage.Pokemon(layout, slot, c); return $"({F(p.X)}, {F(p.Y)}, {F(p.Z)})"; })) + $"  facing {stage.Pokemon(layout, slot, 0).Facing}");
            for (int a = 0; a < 3; a++)
                for (int b = 0; b < 3; b++)
                {
                    var cam = stage.WaitCamera(0, a, b);
                    Console.WriteLine($"single wait camera, player size {a}, foe size {b}: eye ({string.Join(", ", cam.Eye.Select(F))}) look ({string.Join(", ", cam.Look.Select(F))}) fov {F(cam.Fov)}");
                }
            if (rest.Contains("--all")) // every catalog model: species, form, size class, heights, box (tab-separated)
            {
                foreach (var m in game.Models.Where(x => x.Gender == 0 || game.Models.FindIndex(y => y.Species == x.Species && y.Form == x.Form && !y.Shiny) == game.Models.IndexOf(x)).Where(x => !x.Shiny))
                {
                    byte[] c = null;
                    try { c = game.OpenPack(m)?.ReadNamed(m.Name + ".gfbpokecfg"); } catch (Exception) { }
                    if (c == null) continue;
                    var t = FbTable.Root(c);
                    Console.WriteLine($"{m.Species}	{m.Form}	{m.Name}	{t.U8(7)}	" + string.Join("	", Enumerable.Range(8, 15).Select(i => F(t.F32(i)))));
                }
                return 0;
            }
            foreach (var arg in rest.Skip(2).Where(x => x != "--all"))
            {
                var parts = arg.Split(':');
                int dex = int.Parse(parts[0]), form = parts.Length > 1 ? int.Parse(parts[1]) : 0;
                var size = SwshStage.Size(game, dex, form);
                Console.WriteLine(size == null ? $"#{dex} form {form}: no model" : $"#{dex} form {form} ({game.Find(dex, form, 0)?.Name}): size class {size.Value.SizeClass}, model {F(size.Value.Model)} m, battle {F(size.Value.Battle)} m, scale {F(size.Value.Battle / size.Value.Model)}");
                // (the config's other numbers, raw: 10 a third height, 11-16 a box (min x, y, z; max x, y, z; cm of the model),
                // 17-22 a viewer's camera)
                var entry = game.Find(dex, form, 0);
                var cfg = entry != null ? game.OpenPack(entry)?.ReadNamed(entry.Name + ".gfbpokecfg") : null;
                if (cfg != null) { var t = FbTable.Root(cfg); Console.WriteLine("    cfg " + string.Join(" ", Enumerable.Range(8, 15).Select(i => $"{i}:{F(t.F32(i))}"))); }
            }
            return 0;
        }
        if (rest[0] == "swsh-model") // swsh-model <sword-shield folder> <dex> [form] [--gmax] [--shiny] --out <dir>: a Sword/Shield model as its own GLB + actor.json (SwshModelExport)
        {
            using var game = SwshGame.TryOpen(rest[1], oodlePath) ?? throw new InvalidOperationException("no Sword/Shield files in " + rest[1]);
            int dex = int.Parse(rest[2]), form = rest.Count > 3 && int.TryParse(rest[3], out int ff) ? ff : 0;
            var entry = rest.Contains("--gmax") ? game.FindGmax(dex, form, 0) : game.Find(dex, form, 0);
            if (entry == null) { Console.Error.WriteLine("not in the catalog"); return 1; }
            Console.WriteLine($"#{dex} form {form}: {entry.Archive}; stats {string.Join("/", game.Stats(dex, form) ?? new int[0])}");
            var swPack = game.OpenPack(entry);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var result = SwshModelExport.Export(swPack, dex, form, 0, rest.Contains("--shiny"), Console.WriteLine);
            string dir = rest[rest.IndexOf("--out") + 1];
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(Path.Combine(dir, "model.glb"), result.Glb);
            File.WriteAllText(Path.Combine(dir, "actor.json"), result.ActorManifest);
            foreach (var note in result.Notes) Console.WriteLine("  note: " + note);
            Console.WriteLine($"{result.Model.Meshes.Count} meshes, {result.Model.Nodes.Count} nodes, {result.Model.Animations.Count} clips ({string.Join(", ", result.Model.Animations.Select(a => a.Name))}); {result.Glb.Length / 1024} KB in {watch.ElapsedMilliseconds} ms -> {dir}");
            return 0;
        }
        if (rest[0] == "swsh-materials") // swsh-materials <sword-shield folder> <dex> [form] [--gmax] [--like <part of a name>]: a Sword/Shield model's materials as its file has them: shader, textures (sampler, file, wrap), flags, values, colours, static parameters
        {
            using var game = SwshGame.TryOpen(rest[1], oodlePath) ?? throw new InvalidOperationException("no Sword/Shield files in " + rest[1]);
            int dex = int.Parse(rest[2]), form = rest.Count > 3 && int.TryParse(rest[3], out int ff) ? ff : 0;
            var entry = (rest.Contains("--gmax") ? game.FindGmax(dex, form, 0) : game.Find(dex, form, 0)) ?? throw new InvalidOperationException("not in the catalog");
            var raw = game.OpenPack(entry);
            var read = SwshModelReader.Read(raw.ReadNamed(raw.Model + ".gfbmdl") ?? raw.ModelFile, raw.Model);
            string like = rest.Contains("--like") ? rest[rest.IndexOf("--like") + 1] : "";
            string N(float v) => v.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture);
            foreach (var m in read.Materials.Where(m => m.Name.Contains(like)))
            {
                Console.WriteLine($"== {m.Name}: {m.Shader}, blend {m.Blend}, cull {m.Cull}, pass {m.Pass}, depth write {m.DepthWrite}");
                foreach (var t in m.Textures) Console.WriteLine($"   tex {t.Key} = {t.Value.File} (wrap {t.Value.WrapU}, {t.Value.WrapV})");
                Console.WriteLine("   flags " + string.Join(", ", m.Flags.Where(f => f.Value).Select(f => f.Key)) + " | off: " + string.Join(", ", m.Flags.Where(f => !f.Value).Select(f => f.Key)));
                Console.WriteLine("   values " + string.Join(", ", m.Values.Select(v => $"{v.Key} {N(v.Value)}")));
                Console.WriteLine("   colours " + string.Join(", ", m.Colors.Select(c => $"{c.Key} ({N(c.Value.X)}, {N(c.Value.Y)}, {N(c.Value.Z)})")));
                Console.WriteLine("   static " + string.Join(", ", m.Static.Select(v => $"{v.Key} {N(v.Value)}")));
            }
            return 0;
        }
        if (rest[0] == "swsh-import") // swsh-import <sword-shield folder> <dex> [form] --out <dir>: the SV model as the game converts it, with Sword/Shield's extras
        {
            using var source = SwshSource.TryOpen(rest[1], oodlePath) ?? throw new InvalidOperationException("no Sword/Shield files in " + rest[1]);
            int dex = int.Parse(rest[2]), form = rest.Count > 3 && int.TryParse(rest[3], out int ff) ? ff : 0;
            using var exporter = new SvExporter(SvExporter.FindArc(gameFolder), oodlePath);
            var result = exporter.Export(dex, form, 0, new SvExporter.Options { ExtraImages = false, MainClipSetOnly = true, OtherSetsMoving = true, Extend = source.ExtendFor(dex, form, 0, Console.WriteLine, rest.Contains("--clips") ? rest[rest.IndexOf("--clips") + 1].Split(',') : null) });
            string dir = rest[rest.IndexOf("--out") + 1];
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(Path.Combine(dir, "model.glb"), result.Glb);
            File.WriteAllText(Path.Combine(dir, "actor.json"), result.ActorManifest);
            Console.WriteLine($"{result.Glb.Length} bytes -> {dir}");
            return 0;
        }
        using var oodle = oodlePath != null ? new Oodle(oodlePath) : null;
        var pack = Open(rest[1], oodle);
        switch (rest[0])
        {
            case "swsh-inspect":
                Inspect(pack, rest.Contains("--tracks"));
                int dump = rest.IndexOf("--dump"); // --dump <dir>: every entry as <index>_<name or hash>.bin
                if (dump >= 0)
                {
                    Directory.CreateDirectory(rest[dump + 1]);
                    foreach (var e in pack.Archive.Entries)
                        File.WriteAllBytes(Path.Combine(rest[dump + 1], $"{e.Index:00}_{e.Name ?? e.NameHash.ToString("X16")}.bin"), pack.Archive.Read(e));
                }
                return 0;
            case "swsh-gfbmdl": // swsh-gfbmdl <pak>: the model file's meshes (vertex layouts), materials (textures, flags, values, colours)
            {
                for (int pal = 0; pal < 3; pal++)
                {
                    var r = SwshModelReader.Read(pack.ModelFile, pack.Model, pal);
                    Console.WriteLine($"palette {pal}: skin fit {SwshModelReader.SkinFit(r.Model):0.0000} m, max joint {r.Model.Meshes.Where(m => m.Joints != null).SelectMany(m => m.Joints).DefaultIfEmpty(-1).Max()}, skin bones {r.Model.Nodes.Count(n => n.SkinIndex >= 0)}");
                    if (pal == 0)
                        foreach (var mesh in r.Model.Meshes)
                            foreach (var sub in mesh.SubMeshes)
                            {
                                var uv = mesh.TexCoords.Count > 0 ? mesh.TexCoords[0] : null;
                                if (uv == null) continue;
                                var used = sub.Indices.Distinct().Select(i => uv[i]).ToList();
                                Console.WriteLine($"    {mesh.Name} / {sub.Material}: uv {used.Min(u => u.X):0.###}..{used.Max(u => u.X):0.###} x {used.Min(u => 1 - u.Y):0.###}..{used.Max(u => 1 - u.Y):0.###} (game v)");
                            }
                }
                var root = FbTable.Root(pack.ModelFile);
                var files = root.Vector(2);
                int pngAt = rest.IndexOf("--png"); // --png <dir>: every texture the model names, decoded
                if (pngAt >= 0)
                {
                    var sp = SwshPack.Open(File.ReadAllBytes(rest[1]), pack.Model, oodle);
                    Directory.CreateDirectory(rest[pngAt + 1]);
                    for (int i = 0; i < files.Length; i++)
                    {
                        var d = sp.ReadNamed(files.String(i) + ".bntx");
                        if (d == null) { Console.WriteLine($"  (no {files.String(i)}.bntx)"); continue; }
                        try
                        {
                            var t = Bntx.Read(d, files.String(i).EndsWith("_nor"));
                            File.WriteAllBytes(Path.Combine(rest[pngAt + 1], files.String(i) + ".png"), Png.Encode(t.Rgba, t.Width, t.Height));
                            Console.WriteLine($"  {files.String(i)} {t.Width}x{t.Height} format 0x{t.Format:X4}");
                        }
                        catch (Exception x) { Console.WriteLine($"  {files.String(i)}: {x.Message}"); }
                    }
                }
                var shapes = root.Vector(8);
                var meshes = root.Vector(7);
                var mats = root.Vector(6);
                Console.WriteLine($"{meshes.Length} meshes, {shapes.Length} shapes, {mats.Length} materials, {files.Length} textures");
                for (int i = 0; i < meshes.Length; i++)
                {
                    var m = meshes.Table(i);
                    var s = shapes.Table((int)m.U32(1));
                    var attrs = s.Vector(1);
                    var layout = new List<string>();
                    for (int a = 0; a < attrs.Length; a++) { var at = attrs.Table(a); layout.Add($"{at.U8(0)}:{at.U8(1)}x{at.U32(2)}"); }
                    var polys = s.Vector(0);
                    var pl = new List<string>();
                    for (int p = 0; p < polys.Length; p++) pl.Add($"mat {polys.Table(p).U32(0)} {polys.Table(p).Vector(1).Length / 3} tris");
                    Console.WriteLine($"  mesh {i} bone {m.U32(0)} ({pack.Bones[(int)m.U32(0)].Name}) shape {m.U32(1)} sort {m.U32(3)}: [{string.Join(" ", layout)}] {s.Vector(2).Length} bytes; {string.Join(", ", pl)}");
                }
                for (int i = 0; i < mats.Length; i++)
                {
                    var m = mats.Table(i);
                    Console.WriteLine($"  material {i} {m.String(0)} shader {m.String(1)} pass {m.U32(2)} dw {m.U8(3)} dt {m.U8(4)} blend {m.U32(6)} cull {m.U32(7)} alphatest {m.U8(18)}");
                    var tex = m.Vector(11);
                    for (int k = 0; k < tex.Length; k++) { var t = tex.Table(k); var st = t.Table(2); Console.WriteLine($"      tex {t.String(0)} = {files.String((int)t.U32(1))} wrap {(st.IsNull ? "-" : st.U32(1) + "/" + st.U32(2))}"); }
                    var fl = m.Vector(12); var fs = new List<string>();
                    for (int k = 0; k < fl.Length; k++) fs.Add($"{fl.Table(k).String(0)}={(fl.Table(k).Bool(1) ? 1 : 0)}");
                    Console.WriteLine($"      flags {string.Join(" ", fs)}");
                    var va = m.Vector(13); var vs = new List<string>();
                    for (int k = 0; k < va.Length; k++) vs.Add($"{va.Table(k).String(0)}={va.Table(k).F32(1):0.###}");
                    Console.WriteLine($"      values {string.Join(" ", vs)}");
                    var co = m.Vector(14); var cs = new List<string>();
                    for (int k = 0; k < co.Length; k++) { var c = co.Table(k); int p = c.InlineStruct(1); cs.Add(p == 0 ? c.String(0) + "=?" : $"{c.String(0)}=({BitConverter.ToSingle(c.Buffer, p):0.##},{BitConverter.ToSingle(c.Buffer, p + 4):0.##},{BitConverter.ToSingle(c.Buffer, p + 8):0.##})"); }
                    Console.WriteLine($"      colors {string.Join(" ", cs)}");
                    var sp = m.Table(20);
                    if (!sp.IsNull)
                    {
                        var uf = sp.Vector(0); var us = new List<string>();
                        for (int k = 0; k < uf.Length; k++) us.Add($"{uf.Table(k).String(0)}={(uf.Table(k).Bool(1) ? 1 : 0)}");
                        var uv = sp.Vector(1);
                        for (int k = 0; k < uv.Length; k++) us.Add($"{uv.Table(k).String(0)}={uv.Table(k).F32(1):0.###}");
                        Console.WriteLine($"      static {string.Join(" ", us)}");
                    }
                }
                return 0;
            }
            case "swsh-compare": return Compare(pack, rest, gameFolder, oodle);
            case "swsh-glb": return Glb(pack, rest, gameFolder, oodle);
            case "swsh-skel": return Skel(pack, rest);
            case "swsh-tex": // swsh-tex <pak> <texture name> <out.png>: one of the pack's textures as PNG (research)
            {
                var te = pack.Archive.Find(rest[2] + ".bntx") ?? throw new FileNotFoundException(rest[2]); var t = Bntx.Read(pack.Archive.Read(te));
                File.WriteAllBytes(rest[3], Png.Encode(t.Rgba, t.Width, t.Height));
                Console.WriteLine($"{rest[2]}: {t.Width}x{t.Height} format 0x{t.Format:X}");
                return 0;
            }
            case "swsh-events": // swsh-events <pak> [clip parts]: each clip's events with their parameters
                foreach (var kv in pack.Clips)
                {
                    if (rest.Count > 2 && !rest.Skip(2).Any(p => kv.Key.Contains(p))) continue;
                    var clip = SwshReaders.ReadClip(pack.Archive.Read(kv.Value), kv.Key);
                    Console.WriteLine($"{kv.Key}: {clip.FrameCount} frames");
                    foreach (var ev in clip.Events) Console.WriteLine($"    {ev.StartFrame,4} +{ev.DurationFrames} {ev.Type} {string.Join(" ", ev.Parameters.Select(p => p.Key + "=" + p.Value))}");
                }
                return 0;
            case "swsh-face": // swsh-face <pak> [clip parts]: the face atlases' cells (drawn share -> openness) and each clip's eye / mouth openness
            {
                var sp = SwshPack.Open(File.ReadAllBytes(rest[1]), pack.Model, oodle);
                var atlases = SwshFace.Measure(sp, Console.WriteLine);
                foreach (var kv in sp.Clips)
                {
                    if (rest.Count > 2 && !rest.Skip(2).Any(p => kv.Key.Contains(p))) continue;
                    var data = sp.Archive.Read(kv.Value);
                    var clip = SwshReaders.ReadClip(data, kv.Key);
                    foreach (var a in atlases)
                    {
                        var o = SwshFace.Openness(data, a, clip.FrameCount);
                        if (o == null) continue;
                        var steps = new List<string>();
                        for (int f = 0; f < o.Length; f++) if (f == 0 || Math.Abs(o[f] - o[f - 1]) > 1e-3f) steps.Add($"{f}:{o[f]:0.00}");
                        Console.WriteLine($"  {kv.Key,-24} {a.Layer,-5} {string.Join(" ", steps)}");
                    }
                }
                return 0;
            }
            case "swsh-program": // swsh-program <pak> <material, e.g. FireCoreA>: its vertex and fragment programs' NV assembly text and what their inputs, samplers and constants are called, as the .bnsh files keep them (research)
                foreach (var file in new[] { rest[2] + ".bnsh_vsh", rest[2] + ".bnsh_fsh" })
                {
                    var bytes = SwshPack.Open(File.ReadAllBytes(rest[1]), pack.Model, oodle).ReadNamed(file);
                    if (bytes == null) { Console.WriteLine($"no {file}"); continue; }
                    string all = System.Text.Encoding.ASCII.GetString(bytes);
                    for (int at = all.IndexOf("!!NV", StringComparison.Ordinal); at >= 0; at = all.IndexOf("!!NV", at + 4, StringComparison.Ordinal))
                    {
                        int end = all.IndexOf('\0', at);
                        Console.WriteLine($"== {file}\n{all.Substring(at, (end < 0 ? all.Length : end) - at)}");
                    }
                    var names = System.Text.RegularExpressions.Regex.Matches(all, "[A-Za-z_][A-Za-z0-9_\\.\\[\\]]{3,60}(?=\\0)").Cast<System.Text.RegularExpressions.Match>().Select(m => m.Value).Distinct();
                    Console.WriteLine("names: " + string.Join(" ", names));
                }
                return 0;
            case "swsh-mat": // swsh-mat <pak> [clip parts]: each clip's material and visibility tracks, value changes by frame
                foreach (var kv in pack.Clips)
                {
                    if (rest.Count > 2 && !rest.Skip(2).Any(p => kv.Key.Contains(p))) continue;
                    var data = pack.Archive.Read(kv.Value);
                    var mats = SwshReaders.ReadMaterialTracks(data);
                    var vis = SwshReaders.ReadVisibility(data);
                    Console.WriteLine($"{kv.Key}: {mats.Count} material channels, {vis.Count} visibility tracks");
                    foreach (var m in mats)
                        foreach (var (axis, k) in new[] { ("x", m.X), ("y", m.Y), ("z", m.Z) })
                        {
                            if (k == null) continue;
                            var changes = new List<string>();
                            for (int i = 0; i < k.Values.Length; i++)
                                if (i == 0 || Math.Abs(k.Values[i] - k.Values[i - 1]) > 1e-5f) changes.Add($"{k.Times[i]}:{k.Values[i]:0.####}");
                            if (changes.Count == 1 && !rest.Contains("--all")) continue;
                            Console.WriteLine($"    {m.Material,-16} {m.Kind,-6} {m.Name}.{axis} ({k.Values.Length} keys): {string.Join(" ", rest.Contains("--all") ? changes : changes.Take(60))}");
                        }
                    foreach (var v in vis)
                        Console.WriteLine($"    vis {v.Mesh}: {(v.Fixed.HasValue ? v.Fixed.ToString() : string.Join(" ", Enumerable.Range(0, v.Keys.Times.Length).Select(i => v.Keys.Times[i] + ":" + (v.Keys.Values[i] ? 1 : 0))))}");
                }
                return 0;
        }
        Console.Error.WriteLine("unknown swsh command");
        return 1;
    }

    static void Inspect(Pack pack, bool tracks)
    {
        var pak = pack.Archive;
        Console.WriteLine($"{pak.Entries.Count} entries; compression: " + string.Join(", ", pak.Entries.GroupBy(e => e.Compression).Select(g => $"{(new[] { "none", "zlib", "lz4", "oodle" })[Math.Min(g.Key, 3)]} x{g.Count()}")));
        foreach (var e in pak.Entries.Where(e => e.Name == null))
        {
            var d = pak.Read(e);
            string magic = new string(d.Take(8).Select(b => b >= 0x20 && b < 0x7F ? (char)b : '.').ToArray());
            Console.WriteLine($"  unnamed entry {e.Index,3}: {e.Size,8} bytes  [{magic}] {(d == pack.ModelFile ? "<- model (gfbmdl)" : "")}");
        }
        if (pack.Bones != null)
        {
            var root = FbTable.Root(pack.ModelFile);
            int bp = root.InlineStruct(1);
            var bb = pack.ModelFile;
            var tex = root.Vector(2);
            Console.WriteLine("\ntextures: " + string.Join(", ", Enumerable.Range(0, tex.Length).Select(tex.String)));
            if (bp != 0) Console.WriteLine($"\nbounding box: ({BitConverter.ToSingle(bb, bp):0.#}, {BitConverter.ToSingle(bb, bp + 4):0.#}, {BitConverter.ToSingle(bb, bp + 8):0.#}) .. ({BitConverter.ToSingle(bb, bp + 12):0.#}, {BitConverter.ToSingle(bb, bp + 16):0.#}, {BitConverter.ToSingle(bb, bp + 20):0.#})");
            Console.WriteLine($"\nskeleton: {pack.Bones.Count} bones (types: {string.Join(", ", pack.Bones.GroupBy(b => b.Type).Select(g => $"{g.Key} x{g.Count()}"))})");
            for (int i = 0; i < pack.Bones.Count; i++)
            {
                var b = pack.Bones[i];
                Console.WriteLine($"  {i,3} {b.Name,-28} parent {b.Parent,3} type {b.Type} ssc {(b.ScaleCompensate ? 1 : 0)} skin {(b.Skin ? 1 : 0)}  T {F(b.Translation)} R {F(b.Euler)} S {F(b.Scale)}");
            }
        }
        Console.WriteLine($"\nclips: {pack.Resources.Count} in the config, {pack.Clips.Count} found");
        foreach (var r in pack.Resources)
        {
            if (!pack.Clips.TryGetValue(r.Name, out var e)) { Console.WriteLine($"  {r.Name,-24} {r.File}  MISSING"); continue; }
            var clip = SwshReaders.ReadClip(pak.Read(e), r.Name);
            Console.WriteLine($"  {r.Name,-24} {r.File,-36} {clip.FrameCount,4} frames @ {clip.FramesPerSecond} fps = {clip.Duration,6:0.00} s {(clip.Loop ? "loop" : "    ")} {clip.Tracks.Count,3} tracks  {Kinds(clip)}  {UnionKinds(pak.Read(e))}  events: {string.Join(" ", clip.Events.Select(ev => ev.Type + "@" + ev.StartFrame))}");
            if (tracks)
                foreach (var t in clip.Tracks)
                    Console.WriteLine($"      {t.Bone,-28} S {K(t.Scale)} R {K(t.Rotation)} T {K(t.Translation)}");
            // (--keys <bone,bone>: those bones' scale and translation keys, frame:value)
            int ki = Environment.GetCommandLineArgs().ToList().IndexOf("--keys");
            if (ki >= 0)
                foreach (var t in clip.Tracks.Where(t => Environment.GetCommandLineArgs()[ki + 1].Split(',').Contains(t.Bone)))
                {
                    if (t.Scale != null) Console.WriteLine($"      {t.Bone} S " + string.Join(" ", t.Scale.Times.Select((x, i) => $"{x:0}:{t.Scale.Values[i].X:0.##},{t.Scale.Values[i].Y:0.##},{t.Scale.Values[i].Z:0.##}")));
                    if (t.Translation != null) Console.WriteLine($"      {t.Bone} T " + string.Join(" ", t.Translation.Times.Select((x, i) => $"{x:0}:{t.Translation.Values[i].X:0.#},{t.Translation.Values[i].Y:0.#},{t.Translation.Values[i].Z:0.#}")));
                }
        }
    }

    // Per channel S/R/T: fixed/dynamic/framed16/framed8 track counts.
    static string UnionKinds(byte[] data)
    {
        var k = SwshReaders.TrackKinds(data);
        return string.Join(" ", new[] { "S", "R", "T" }.Select((c, i) => $"{c}:{k[i, 1]}/{k[i, 2]}/{k[i, 3]}/{k[i, 4]}"));
    }

    static string Kinds(AnimationData clip)
    {
        int Count(Func<BoneTrackData, object> f) => clip.Tracks.Count(t => f(t) != null);
        int keyed = clip.Tracks.Count(t => t.Rotation != null && t.Rotation.Values.Length > 1);
        return $"rot {Count(t => t.Rotation)} ({keyed} keyed), pos {Count(t => t.Translation)}, scale {Count(t => t.Scale)}";
    }

    static string K<T>(Keys<T> k) => k == null ? "-" : k.Values.Length == 1 ? "fixed" : $"{k.Values.Length} keys";

    static string F(Vector3 v) => $"({v.X:0.####}, {v.Y:0.####}, {v.Z:0.####})";

    static TrinityArchive OpenSv(string gameFolder, Oodle oodle)
    {
        string arc = SvExporter.FindArc(gameFolder);
        return new TrinityArchive(arc, oodle);
    }

    static SvCatalog.Entry Entry(TrinityArchive archive, int dex, int form)
    {
        var catalog = SvCatalog.Open(archive.Read);
        var personal = new SvPersonal(archive.Read(SvPersonal.Path), SvPersonal.FieldShift(catalog?.Game));
        return catalog.Find(personal.CatalogSpecies(dex, form), form, 0) ?? throw new InvalidOperationException($"#{dex} not in the catalog");
    }

    static int Compare(Pack pack, List<string> rest, string gameFolder, Oodle oodle)
    {
        using var archive = OpenSv(gameFolder, oodle);
        int dex = int.Parse(rest[2]), form = rest.Count > 3 && int.TryParse(rest[3], out int f) ? f : 0;
        var entry = Entry(archive, dex, form);
        string folder = entry.DataRoot + entry.Folder;
        var sv = TrinityModelReader.ReadSkeletonOnly(entry.ModelPath.Substring(entry.Folder.Length), n => archive.Read(folder + n));
        var sw = SwshReaders.Skeleton(pack.Model, pack.Bones);
        var svByName = sv.Nodes.Select((n, i) => (n, i)).ToDictionary(x => x.n.Name, x => x.i);
        var swByName = sw.Nodes.Select((n, i) => (n, i)).ToDictionary(x => x.n.Name, x => x.i);
        Console.WriteLine($"SV {folder}: {sv.Nodes.Count} nodes;  SwSh {pack.Model}: {sw.Nodes.Count} bones");
        Console.WriteLine($"common names: {svByName.Keys.Count(swByName.ContainsKey)}");
        // SV's names look like later SwSh rigs' in snake case (RootJaw -> root_jaw, LEar1 -> left_ear_01): count matches that way.
        string Snake(string n)
        {
            var s = System.Text.RegularExpressions.Regex.Replace(n, "(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])|(?<=[A-Za-z])(?=[0-9])", "_").ToLowerInvariant();
            s = System.Text.RegularExpressions.Regex.Replace(s, "^l_", "left_");
            s = System.Text.RegularExpressions.Regex.Replace(s, "^r_", "right_");
            s = System.Text.RegularExpressions.Regex.Replace(s, "_([0-9])$", "_0$1");
            return s;
        }
        var snakeHits = swByName.Keys.Where(k => svByName.ContainsKey(Snake(k))).ToList();
        int jointsSw = pack.Bones.Count(b => b.Type == 1);
        Console.WriteLine($"names matching in snake case: {snakeHits.Count} of {jointsSw} SwSh joints: {string.Join(", ", snakeHits.Select(k => k + "=" + Snake(k)))}");
        // By structure: same parent, same rest translation (cm -> m) and rotation.
        var structural = SwshRetarget.StructuralMap(sv, sw);
        int joints = pack.Bones.Count(b => b.Type == 1);
        int mappedJoints = pack.Bones.Count(b => b.Type == 1 && structural.ContainsKey(b.Name));
        Console.WriteLine($"\nstructural map: {structural.Count} SwSh bones ({mappedJoints} of {joints} joints) have an SV node with the same parent and rest pose; largest rest difference {structural.Values.Select(v => v.DT).DefaultIfEmpty(0).Max() * 1000:0.##} mm, {structural.Values.Select(v => v.DR).DefaultIfEmpty(0).Max():0.##} deg");
        Console.WriteLine("  renamed beyond snake case: " + string.Join(", ", structural.Where(kv => Snake(kv.Key) != kv.Value.Sv).Select(kv => $"{kv.Key}->{kv.Value.Sv}")));
        Console.WriteLine("  SwSh joints without an SV node: " + string.Join(", ", pack.Bones.Where(b => b.Type == 1 && !structural.ContainsKey(b.Name)).Select(b => b.Name)));
        var svMapped = new HashSet<string>(structural.Values.Select(v => v.Sv));
        Console.WriteLine("  SV nodes without a SwSh bone: " + string.Join(", ", sv.Nodes.Where(n => !svMapped.Contains(n.Name) && !n.Name.Contains("mesh") && !n.Name.StartsWith("lod") && !n.Name.StartsWith("sorting")).Select(n => n.Name)));
        Console.WriteLine($"only in SwSh: {string.Join(", ", swByName.Keys.Where(k => !svByName.ContainsKey(k)))}");
        Console.WriteLine($"only in SV:   {string.Join(", ", svByName.Keys.Where(k => !swByName.ContainsKey(k)))}");
        var svWorld = World(sv); var swWorld = World(sw);
        int sameParent = 0, sameIndex = 0; float maxT = 0, maxR = 0, maxS = 0, maxW = 0;
        Console.WriteLine($"\n{"bone",-28} {"parent",-14} {"dT (local)",-12} {"dR deg",-8} {"dS",-8} {"dWorld",-8}  SwSh T / SV T");
        foreach (var kv in swByName.OrderBy(k => k.Value))
        {
            if (!svByName.TryGetValue(kv.Key, out int si) && !svByName.TryGetValue(Snake(kv.Key), out si)) continue;
            var a = sw.Nodes[kv.Value]; var b = sv.Nodes[si];
            string pa = a.Parent >= 0 ? Snake(sw.Nodes[a.Parent].Name) : "-", pb = b.Parent >= 0 ? sv.Nodes[b.Parent].Name : "-";
            if (pa == pb) sameParent++;
            if (kv.Value == si) sameIndex++;
            float dt = Vector3.Distance(a.Translation, b.Translation);
            float dr = Angle(a.Rotation, b.Rotation);
            float ds = Vector3.Distance(a.Scale, b.Scale);
            float dw = Vector3.Distance(swWorld[kv.Value].Translation * 0.01f, svWorld[si].Translation);
            dt = Vector3.Distance(a.Translation * 0.01f, b.Translation);
            maxT = Math.Max(maxT, dt); maxR = Math.Max(maxR, dr); maxS = Math.Max(maxS, ds); maxW = Math.Max(maxW, dw);
            Console.WriteLine($"{kv.Key,-28} {(pa == pb ? "same" : pa + "|" + pb),-14} {dt,-12:0.#####} {dr,-8:0.###} {ds,-8:0.###} {dw,-8:0.####}  {F(a.Translation)} / {F(b.Translation)}");
        }
        Console.WriteLine($"\nsame parent: {sameParent}, same index: {sameIndex}; largest differences: local translation {maxT:0.#####}, rotation {maxR:0.###} deg, scale {maxS:0.####}, world position {maxW:0.####}");
        float Height(ModelData m, Matrix4x4[] w) => w.Select(x => x.Translation.Y).DefaultIfEmpty(0).Max() - w.Select(x => x.Translation.Y).DefaultIfEmpty(0).Min();
        Console.WriteLine($"skeleton height (world Y span): SwSh {Height(sw, swWorld):0.###}, SV {Height(sv, svWorld):0.###}");
        if (rest.Contains("--euler"))
        {
            var clip = SwshReaders.ReadClip(pack.Archive.Read(pack.Clips["ba10_waitA01"]), "wait");
            foreach (var t in clip.Tracks)
            {
                if (!swByName.TryGetValue(t.Bone, out int k) || t.Rotation == null) continue;
                var q0 = t.Rotation.Values[0];
                Console.WriteLine($"  eul {t.Bone,-14} rest-vs-frame0 {Angle(q0, sw.Nodes[k].Rotation),7:0.##} deg  {(t.Rotation.Values.Length == 1 ? "fixed" : "keyed")}  T0 {(t.Translation == null ? "-" : F(t.Translation.Values[0]))} restT {F(sw.Nodes[k].Translation)}");
            }
        }
        if (rest.Contains("--world"))
            for (int k = 0; k < sw.Nodes.Count; k++) Console.WriteLine($"  sw {sw.Nodes[k].Name,-20} {F(swWorld[k].Translation * 0.01f)}");
        if (rest.Contains("--world"))
        {
            var idleW = SwshRetarget.World(sw, SwshRetarget.Pose(sw, SwshReaders.ReadClip(pack.Archive.Read(pack.Clips["ba10_waitA01"]), "idle"), 0));
            for (int k = 0; k < sw.Nodes.Count; k++) Console.WriteLine($"  idle {sw.Nodes[k].Name,-20} {F(idleW[k].P * 0.01f)}");
        }
        // The mapped pairs (SwshRetarget.Cinderace): bone lengths, which local axis points down the bone, the rest rotations.
        var svW = SwshRetarget.World(sv, sv.Nodes.Select(n => (n.Translation, n.Rotation, n.Scale)).ToArray());
        var swW = SwshRetarget.World(sw, sw.Nodes.Select(n => (n.Translation, n.Rotation, n.Scale)).ToArray());
        string Axis(Quaternion worldRot, Vector3 dir)
        {
            dir = Vector3.Normalize(Vector3.Transform(dir, Quaternion.Inverse(worldRot)));
            var a = new[] { ("+X", dir.X), ("-X", -dir.X), ("+Y", dir.Y), ("-Y", -dir.Y), ("+Z", dir.Z), ("-Z", -dir.Z) }.OrderByDescending(x => x.Item2).First();
            return $"{a.Item1} ({Math.Acos(Math.Min(1, a.Item2)) * 180 / Math.PI:0} deg off)";
        }
        Vector3 At((Quaternion R, Vector3 P)[] w, Dictionary<string, int> ix, string spec) =>
            spec.Split('+').Select(s => w[ix[s]].P).Aggregate(Vector3.Zero, (x, y) => x + y) / spec.Split('+').Length;
        Console.WriteLine($"\nmapped pairs (SV <- SwSh): bone length SV m / SwSh m (x0.01), axis down the bone, local rest rotation angle, rest-pose world direction difference");
        foreach (var a in SwshRetarget.Cinderace)
        {
            if (!svByName.ContainsKey(a.Sv) || !swByName.ContainsKey(a.Sw)) { Console.WriteLine($"  {a.Sv} <- {a.Sw}: missing"); continue; }
            int si = svByName[a.Sv], wi = swByName[a.Sw];
            var svDir = At(svW, svByName, a.SvTo) - svW[si].P;
            var swDir = a.SwTo == "+X" ? Vector3.Transform(Vector3.UnitX, swW[wi].R) * 20 : At(swW, swByName, a.SwTo) - swW[wi].P;
            float dirDiff = (float)(Math.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(svDir), Vector3.Normalize(swDir)), -1, 1)) * 180 / Math.PI);
            Console.WriteLine($"  {a.Sv,-15} <- {a.Sw,-10} length {svDir.Length():0.###} / {(a.SwTo == "+X" ? "-" : (swDir.Length() * 0.01f).ToString("0.###")),-6} axis SV {Axis(svW[si].R, svDir),-16} SwSh {Axis(swW[wi].R, swDir),-16} rest local rot SV {Angle(sv.Nodes[si].Rotation, Quaternion.Identity),5:0.#} / SwSh {Angle(sw.Nodes[wi].Rotation, Quaternion.Identity),5:0.#} deg  rest dirs differ {dirDiff,5:0.#} deg");
        }

        // Scarlet/Violet's clips for comparison: length, rate, how channels are stored.
        Console.WriteLine($"\nSV clips ({folder}):");
        var tracr = archive.Read(folder + sv.Name + "_base.tracr");
        foreach (var file in tracr == null ? new List<string>() : TrinityAnimationReader.ClipNamesFromResource(tracr))
        {
            var data = archive.Read(folder + file);
            if (data == null) continue;
            var c = TrinityAnimationReader.Read(data, file);
            Console.WriteLine($"  {Path.GetFileNameWithoutExtension(file).Substring(sv.Name.Length + 1),-34} {c.FrameCount,4} frames @ {c.FramesPerSecond} fps = {c.Duration,5:0.00} s {(c.Loop ? "loop" : "    ")} {c.Tracks.Count,3} tracks  {UnionKinds(data)}");
        }
        return 0;
    }

    static float Angle(Quaternion a, Quaternion b)
    {
        float d = Math.Abs(Quaternion.Dot(Quaternion.Normalize(a), Quaternion.Normalize(b)));
        return (float)(2 * Math.Acos(Math.Min(1, d)) * 180 / Math.PI);
    }

    static Matrix4x4[] World(ModelData m)
    {
        var w = new Matrix4x4[m.Nodes.Count];
        for (int i = 0; i < m.Nodes.Count; i++)
        {
            var n = m.Nodes[i];
            var local = Matrix4x4.CreateScale(n.Scale) * Matrix4x4.CreateFromQuaternion(n.Rotation) * Matrix4x4.CreateTranslation(n.Translation);
            w[i] = n.Parent >= 0 && n.Parent < i ? local * w[n.Parent] : local;
        }
        return w;
    }

    static List<AnimationData> SwshClips(Pack pack, List<string> rest)
    {
        int c = rest.IndexOf("--clips");
        var parts = c >= 0 ? rest[c + 1].Split(',') : new string[0];
        var clips = new List<AnimationData>();
        foreach (var kv in pack.Clips)
            if (parts.Length == 0 || parts.Any(p => kv.Key.Contains(p)))
                clips.Add(SwshReaders.ReadClip(pack.Archive.Read(kv.Value), "swsh_" + kv.Key));
        return clips;
    }

    static int Glb(Pack pack, List<string> rest, string gameFolder, Oodle oodle)
    {
        using var archive = OpenSv(gameFolder, oodle);
        int dex = int.Parse(rest[2]), form = rest.Count > 3 && int.TryParse(rest[3], out int f) ? f : 0;
        var entry = Entry(archive, dex, form);
        string folder = entry.DataRoot + entry.Folder;
        Func<string, byte[]> read = n => archive.Read(folder + n);
        var model = TrinityModelReader.Read(entry.ModelPath.Substring(entry.Folder.Length), read, locatorFiles: entry.LocatorFiles());
        int s = rest.IndexOf("--sv-clips");
        var svParts = s >= 0 ? rest[s + 1].Split(',') : null;
        SvExporter.LoadClips(model, read, svParts == null ? (Func<string, bool>)null : clip => svParts.Any(p => clip.Contains(p)));
        var swsh = SwshClips(pack, rest);
        var names = new HashSet<string>(model.Nodes.Select(n => n.Name));
        foreach (var clip in swsh)
        {
            int matching = clip.Tracks.Count(t => names.Contains(t.Bone));
            Console.WriteLine($"{clip.Name}: {clip.Tracks.Count} tracks, {matching} name an SV bone (played as-is, by name)");
            string bare = clip.Name.Substring("swsh_".Length);
            var swSkel = SwshReaders.Skeleton(pack.Model, pack.Bones);
            var idle = rest.Contains("--aim") ? SwshReaders.ReadClip(pack.Archive.Read(pack.Clips["ba10_waitA01"]), "idle") : null;
            var structural = SwshRetarget.StructuralMap(model, swSkel);
            var renamed = SwshRetarget.Renamed(clip, structural, "swren_" + bare);
            Console.WriteLine($"  swren_{bare}: {renamed.Tracks.Count} of {clip.Tracks.Count} tracks renamed onto SV bones (structural map: {structural.Count} bones)");
            model.Animations.Add(renamed);
            if (rest.Contains("--aim")) // the aimed retarget (made for rigs that differ: SwSh pm0815 Passimian vs SV Cinderace, a mix-up kept as a test)
            {
                model.Animations.Add(SwshRetarget.Naive(model, swSkel, clip, SwshRetarget.Cinderace, "swnaive_" + bare));
                model.Animations.Add(SwshRetarget.Aimed(model, swSkel, clip, idle, SwshRetarget.Cinderace, "swaim_" + bare, Console.WriteLine));
            }
        }
        Console.WriteLine($"SV clips: {string.Join(", ", model.Animations.Where(a => !a.Name.StartsWith("sw")).Select(a => a.Name))}");
        // Numbers to go with the pictures: per clip, over all frames, the lowest toe (feet in the ground?), the head's
        // height range and how far the waist travels.
        foreach (var clip in model.Animations)
        {
            int toeL = model.Nodes.FindIndex(n => n.Name == "left_toe"), toeR = model.Nodes.FindIndex(n => n.Name == "right_toe");
            int head = model.Nodes.FindIndex(n => n.Name == "head"), waist = model.Nodes.FindIndex(n => n.Name == "waist");
            if (toeL < 0 || head < 0) break;
            float lowToe = float.MaxValue, highToe = float.MinValue, headLo = float.MaxValue, headHi = float.MinValue, travel = 0;
            Vector3? w0 = null;
            for (int fr = 0; fr < Math.Max(1, clip.FrameCount); fr++)
            {
                var w = SwshRetarget.World(model, SwshRetarget.Pose(model, clip, fr));
                float toe = Math.Min(w[toeL].P.Y, w[toeR].P.Y);
                lowToe = Math.Min(lowToe, toe); highToe = Math.Max(highToe, toe);
                headLo = Math.Min(headLo, w[head].P.Y); headHi = Math.Max(headHi, w[head].P.Y);
                w0 ??= w[waist].P;
                travel = Math.Max(travel, Vector3.Distance(w0.Value, w[waist].P));
            }
            {
                // The node that travels farthest from where it starts (root motion, a lunge).
                var start = SwshRetarget.World(model, SwshRetarget.Pose(model, clip, 0));
                float far = 0; string who = null; int when = 0; Vector3 at = default;
                for (int fr = 0; fr < Math.Max(1, clip.FrameCount); fr += 2)
                {
                    var w = SwshRetarget.World(model, SwshRetarget.Pose(model, clip, fr));
                    for (int i = 0; i < w.Length; i++)
                        if (!model.Nodes[i].IsLocator && Vector3.Distance(w[i].P, start[i].P) > far) { far = Vector3.Distance(w[i].P, start[i].P); who = model.Nodes[i].Name; when = fr; at = w[i].P - start[i].P; }
                }
                Console.WriteLine($"  {clip.Name,-28} farthest node: {who} {far:0.##} m at frame {when} (moved {at.X:0.##}, {at.Y:0.##}, {at.Z:0.##})");
            }
            Console.WriteLine($"  {clip.Name,-28} {clip.FrameCount,4} frames @ {clip.FramesPerSecond} fps: lower toe y {lowToe:0.###}..{highToe:0.###} m, head y {headLo:0.###}..{headHi:0.###} m, waist travel {travel:0.###} m");
        }
        // Is a SwSh clip one SV already has? Per renamed clip and SV clip: over the frames both have, the mean and largest
        // turn between their local rotations on the bones the SwSh clip keys.
        foreach (var ren in model.Animations.Where(a => a.Name.StartsWith("swren_")).ToList())
        {
            var bones = ren.Tracks.Select(t => model.Nodes.FindIndex(n => n.Name == t.Bone)).Where(i => i >= 0).ToList();
            var scores = new List<(string Clip, float Mean, float Max, int Frames)>();
            foreach (var svClip in model.Animations.Where(a => !a.Name.StartsWith("sw")))
            {
                int frames = Math.Min(ren.FrameCount, svClip.FrameCount);
                double sum = 0; float max = 0; int count = 0;
                for (int fr = 0; fr < frames; fr++)
                {
                    var a = SwshRetarget.Pose(model, ren, fr); var b = SwshRetarget.Pose(model, svClip, fr);
                    foreach (int i in bones)
                    {
                        float d = (float)(2 * Math.Acos(Math.Min(1, Math.Abs(Quaternion.Dot(a[i].R, b[i].R)))) * 180 / Math.PI);
                        sum += d; count++; max = Math.Max(max, d);
                    }
                }
                scores.Add((svClip.Name, (float)(sum / Math.Max(1, count)), max, frames));
            }
            Console.WriteLine($"  {ren.Name} ({ren.FrameCount} frames) vs SV: " + string.Join("; ", scores.OrderBy(s => s.Mean).Select(s => $"{s.Clip} mean {s.Mean:0.##} max {s.Max:0.#} deg over {s.Frames} frames")));
        }
        Console.Error.WriteLine($"scale compensation: {ScaleCompensation.Apply(model)} helper nodes");
        var baked = SvMaterialBaker.Bake(model, read);
        var glb = GlbWriter.Write(model, baked.Textures, m => baked.Mappings[m.Name]);
        string outFile = Path.GetFullPath(rest[rest.IndexOf("--out") + 1]);
        Directory.CreateDirectory(Path.GetDirectoryName(outFile));
        File.WriteAllBytes(outFile, glb);
        Console.WriteLine($"{glb.Length} bytes -> {outFile}");
        return 0;
    }

    static int Skel(Pack pack, List<string> rest)
    {
        var model = SwshReaders.Skeleton(pack.Model, pack.Bones);
        model.Animations.AddRange(SwshClips(pack, rest));
        // Centimetres to metres, as glTF expects (SV's skeletons are in metres already).
        foreach (var n in model.Nodes) n.Translation *= 0.01f;
        foreach (var t in model.Animations.SelectMany(a => a.Tracks).Where(t => t.Translation != null))
            t.Translation.Values = t.Translation.Values.Select(v => v * 0.01f).ToArray();
        var glb = GlbWriter.Write(model, new Dictionary<string, byte[]>());
        string outFile = Path.GetFullPath(rest[rest.IndexOf("--out") + 1]);
        File.WriteAllBytes(outFile, glb);
        Console.WriteLine($"{glb.Length} bytes -> {outFile}");
        return 0;
    }
}
