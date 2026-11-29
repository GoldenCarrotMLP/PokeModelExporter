// Research only (not used by the game): Ultra Sun/Moon Pokemon motions (the exclusive Z-Moves' own motions, a/0/8/7)
// moved onto Scarlet/Violet's skeleton of the same species.
//   ctrraw <GARC> <index> [--sub n] --out <file>: an entry (or a container's sub-file) unpacked
//   ctr-zbones <romfs> <model entry> --dex <n> [--form f]: both skeletons (USUM a/0/9/4 entry, SV catalog) side by side
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using PokeModelExporter.Ctr;
using PokeModelExporter.Formats;
using PokeModelExporter.Export;
using PokeModelExporter.Model;
using PokeModelExporter.Scarlet;

static class CtrZRetarget
{
    public static bool Handles(string cmd) => cmd == "ctrraw" || cmd == "ctr-pokemon" || cmd.StartsWith("ctr-z");

    public static int Run(List<string> a, string gameFolder, string oodlePath)
    {
        if (a[0] == "ctrraw")
        {
            var garc = Garc.Read(a[1]);
            var data = Garc.File0(garc, int.Parse(a[2]));
            int si = a.IndexOf("--sub");
            if (si >= 0) data = CtrTrainer.Container(data)[int.Parse(a[si + 1])];
            File.WriteAllBytes(a[a.IndexOf("--out") + 1], data);
            Console.WriteLine($"{data.Length} bytes: " + string.Join(" ", data.Take(64).Select(b => b.ToString("X2"))));
            return 0;
        }
        if (a[0] == "ctr-zbones")
        {
            var (pack, _) = UsumPokemon(a[1], int.Parse(a[2]));
            var gf = pack.Models[0];
            var us = GfModelConvert.ToModel(gf, pack, out _);
            var sv = SvModel(gameFolder, oodlePath, Opt(a, "--dex", 25), Opt(a, "--form", 0), skeletonOnly: true);
            if (a.Contains("--summary"))
            {
                for (int i = 0; i < gf.Bones.Count; i++) us.Nodes[i].Rotation = XFirst(gf.Bones[i].Rotation);
                var map = SwshRetarget.StructuralMap(sv, us, unit: 1f);
                var mapped = new HashSet<string>(map.Values.Select(v => v.Sv));
                Console.WriteLine($"{gf.Name}: USUM {us.Nodes.Count} nodes, SV {sv.Nodes.Count(n => !n.IsLocator)} (+{sv.Nodes.Count(n => n.IsLocator)} locators); {map.Count} pairs, worst rest difference {map.Values.Select(v => v.DT).DefaultIfEmpty().Max() * 1000:0.#} mm / {map.Values.Select(v => v.DR).DefaultIfEmpty().Max():0.##} deg");
                Console.WriteLine("  pairs: " + string.Join(", ", map.Select(kv => kv.Key + "->" + kv.Value.Sv)));
                Console.WriteLine("  USUM only: " + string.Join(", ", us.Nodes.Select(n => n.Name).Where(n => !map.ContainsKey(n))));
                Console.WriteLine("  SV only: " + string.Join(", ", sv.Nodes.Where(n => !n.IsLocator && !mapped.Contains(n.Name)).Select(n => n.Name)));
                // By name (USUM CamelCase -> SV snake case, the renamed roles as Sword/Shield's): rest world positions and
                // local rest rotations compared, the bone lengths' ratio.
                var uw = SwshRetarget.World(us, us.Nodes.Select(n => (n.Translation, n.Rotation, n.Scale)).ToArray());
                var vw = SwshRetarget.World(sv, sv.Nodes.Select(n => (n.Translation, n.Rotation, n.Scale)).ToArray());
                var svIx = new Dictionary<string, int>();
                for (int i = 0; i < sv.Nodes.Count; i++) if (!svIx.ContainsKey(sv.Nodes[i].Name)) svIx[sv.Nodes[i].Name] = i;
                Console.WriteLine("  by name: usum -> sv: world distance mm, local rest turn deg, length ratio sv/usum");
                for (int i = 0; i < us.Nodes.Count; i++)
                {
                    string sn = SnakeName(us.Nodes[i].Name);
                    if (sn == null || !svIx.TryGetValue(sn, out int k)) continue;
                    int up = us.Nodes[i].Parent, vp = sv.Nodes[k].Parent;
                    float lu = us.Nodes[i].Translation.Length(), lv = sv.Nodes[k].Translation.Length();
                    float dr = (float)(2 * Math.Acos(Math.Min(1, Math.Abs(Quaternion.Dot(us.Nodes[i].Rotation, sv.Nodes[k].Rotation)))) * 180 / Math.PI);
                    Console.WriteLine($"    {us.Nodes[i].Name,-12} -> {sn,-18} {Vector3.Distance(uw[i].P, vw[k].P) * 1000,7:0.#} mm {dr,6:0.#} deg  len {(lu > 1e-4f ? lv / lu : 0),5:0.##}  parent {(up >= 0 ? us.Nodes[up].Name : "-")} / {(vp >= 0 ? sv.Nodes[vp].Name : "-")}");
                }
                return 0;
            }
            Dump("USUM " + gf.Name, us);
            Dump("SV", sv);
            // The rest Euler order: X applied first instead (as the motions' flagged tracks), compared with SV's world.
            for (int i = 0; i < gf.Bones.Count; i++) us.Nodes[i].Rotation = XFirst(gf.Bones[i].Rotation);
            Dump("USUM, rest Euler X first", us);
            int tx = a.IndexOf("--textures");
            if (tx >= 0)
            {
                Directory.CreateDirectory(a[tx + 1]);
                foreach (var t in pack.Textures.Where(t => t.Rgba != null))
                    File.WriteAllBytes(Path.Combine(a[tx + 1], t.Name + ".png"), Png.Encode(t.Rgba, t.Width, t.Height));
                foreach (var m in gf.Materials)
                    Console.WriteLine($"material {m.Name}: " + string.Join(", ", m.TexCoords.Select(t => $"unit {t.Unit} {t.Texture} map {t.Mapping} scale {t.Scale} off {t.Translation}")));
            }
            return 0;
        }
        if (a[0] == "ctr-zflags") // ctr-zflags <romfs> <a/0/9/4 entry>: every bone's name, parent, flags byte and rest scale
        {
            GfModelPack pack;
            if (a.Contains("--scene")) // (a/0/8/7's scene model resources: ctr-zflags <romfs> <id> --scene; every model of the pack)
            {
                var data = Garc.File0(Garc.Read(Path.Combine(a[1], "a", "0", "8", "7")), int.Parse(a[2]));
                if (!GfModelPack.IsPack(data)) { Console.WriteLine("not a model pack"); return 1; }
                pack = GfModelPack.Read(data);
            }
            else pack = UsumPokemon(a[1], int.Parse(a[2])).Pack;
            foreach (var m in pack.Models)
            foreach (var b in m.Bones)
                Console.WriteLine(FormattableString.Invariant($"{b.Name} <- {b.Parent} flags 0x{b.Flags:X2} scale {b.Scale.X:0.###} {b.Scale.Y:0.###} {b.Scale.Z:0.###}"));
            return 0;
        }
        if (a[0] == "ctr-zretarget") return Retarget(a, gameFolder, oodlePath);
        // ctr-zclips <romfs> <Showdown species> --dex <n> [--form f] [--out <dir>]: the SV model as the game converts it with
        // its exclusive Z clips (Runtime/Ctr/UsumZClips, the game's own code path); --out writes model.glb + actor.json.
        if (a[0] == "ctr-zclips")
        {
            using var source = UsumZClips.Source.TryOpen(a[1]) ?? throw new InvalidOperationException("no Ultra Sun/Moon RomFS at " + a[1]);
            int dex = Opt(a, "--dex", 25), form = Opt(a, "--form", 0);
            UsumZClips.AimAllForTest = a.Contains("--aim");
            UsumZClips.BaseRayquaza = a.Contains("--base-rayquaza"); // (zs7 test)
            UsumZClips.TraceBone = a.Contains("--trace") ? a[a.IndexOf("--trace") + 1] : null;
            using var exporter = new SvExporter(SvExporter.FindArc(gameFolder), oodlePath);
            UsumZClips.Built built = null;
            var result = exporter.Export(dex, form, 0, new SvExporter.Options
            {
                ExtraImages = false, MainClipSetOnly = true, OtherSetsMoving = true,
                Extend = source.ExtendFor(a[2], Console.WriteLine, b => built = b),
            });
            if (built == null) { Console.WriteLine($"{a[2]}: nothing built"); return 1; }
            Console.WriteLine($"RESULT {a[2]} | {built.Entry.MoveName} | scripts {built.Entry.PowerScript}/{built.Entry.AttackScript} | {built.Path} | {built.Mapped}/{built.Keyed} by structure, {built.Aimed} aimed | worst {built.WorstMm:0.#} mm ({built.WorstBone}) | power {built.PowerFrames} f, attack {built.AttackFrames} f, impact {built.Impact} | travel {built.PowerTravel:0.0} / {built.AttackTravel:0.0} m (at {built.AttackTravelFrame}) | {built.Face}");
            int o = a.IndexOf("--out");
            if (o >= 0)
            {
                Directory.CreateDirectory(a[o + 1]);
                File.WriteAllBytes(Path.Combine(a[o + 1], "model.glb"), result.Glb);
                File.WriteAllText(Path.Combine(a[o + 1], "actor.json"), result.ActorManifest);
            }
            return 0;
        }
        if (a[0] == "ctr-zface") // ctr-zface <romfs> <Showdown species>: the face cells (eye U, V, mouth U, V) the clips pick, as runs of frames
        {
            using var source = UsumZClips.Source.TryOpen(a[1]) ?? throw new InvalidOperationException("no Ultra Sun/Moon RomFS at " + a[1]);
            var e = UsumZClips.For(a[2]) ?? throw new InvalidOperationException("no exclusive Z-Move for " + a[2]);
            foreach (int script in new[] { e.PowerScript, e.AttackScript })
            {
                var seq = Sesd.Read(source.Script(script));
                foreach (int id in seq.Records.Where(r => r.Command == 15 && r.Int(0) == 0 && (r.Variant == 0 || r.Variant == 20)).Select(r => r.Int(1)).Distinct())
                {
                    var d = source.Motion(id);
                    var subs = GfMotion.IsMotion(d) ? null : CtrTrainer.Container(d);
                    var m = GfMotion.Read(subs != null && subs.Count > 0 ? subs[0] : d);
                    Console.WriteLine($"  motion {id} (script {script}): {m.FrameCount + 1} frames; UV tracks: " + string.Join(", ", m.Uvs.Select(u => $"{u.Material}/{u.Unit}")));
                    if (a.Contains("--keys"))
                        foreach (var u in m.Uvs.Where(u => u.Unit == 0 && (u.Material.EndsWith("Eye") || u.Material == "Mouth")))
                            for (int c = 3; c <= 4; c++)
                                if (u.Channels[c] is GfMotion.Curve k && k.Animated)
                                    Console.WriteLine($"    {u.Material} {(c == 3 ? "U" : "V")}: " + (k.Frames == null ? $"constant {k.Constant}" : string.Join(" ", k.Frames.Select((f, i) => FormattableString.Invariant($"{f:0}:{k.Values[i]:0.###}/{k.Slopes[i]:0.###}")))));
                }
            }
            foreach (var (clip, script, offset, rows, eye, mouth) in UsumZClips.FaceRows(source, e, Console.WriteLine))
            {
                Console.WriteLine($"{clip} (script {script}, clip frame 0 = script frame {offset}, {rows.Length} frames; eye track {eye}, mouth track {mouth})");
                int from = 0;
                string Key(float[] r) => FormattableString.Invariant($"eye U {r[0] + 0f:0.###} V {r[1] + 0f:0.##} | mouth U {r[2] + 0f:0.###} V {r[3] + 0f:0.##}") + (r[4] != r[6] || r[5] != r[7] ? FormattableString.Invariant($" | L {r[4] + 0f:0.###} {r[5] + 0f:0.##} R {r[6] + 0f:0.###} {r[7] + 0f:0.##}") : "");
                for (int f = 1; f <= rows.Length; f++)
                    if (f == rows.Length || Key(rows[f]) != Key(rows[from]))
                    {
                        Console.WriteLine($"  clip {from,4}-{f - 1,4} (script {from + offset,4}-{f - 1 + offset,4}): {Key(rows[from])}");
                        from = f;
                    }
            }
            return 0;
        }
        if (a[0] == "ctr-ztrack") // ctr-ztrack <romfs> <a/0/8/7 id> <sub> <bone>: a bone's translation (cm) every 15 frames
        {
            using var res = new GarcFile(Path.Combine(a[1], "a", "0", "8", "7"));
            var d = res.Read(int.Parse(a[2]));
            var subs = GfMotion.IsMotion(d) ? null : CtrTrainer.Container(d);
            var m = GfMotion.Read(subs != null ? subs[int.Parse(a[3])] : d);
            var t = m.Bones.FirstOrDefault(b => b.Bone == a[4]);
            Console.WriteLine($"{m.FrameCount} frames; bones {string.Join(" ", m.Bones.Take(8).Select(b => b.Bone))}");
            if (t != null)
                for (int f = 0; f <= m.FrameCount; f += 15)
                    Console.WriteLine($"  {f}: t {CtrTrainer.Eval(t.Channels[6], f, float.NaN):0.0} {CtrTrainer.Eval(t.Channels[7], f, float.NaN):0.0} {CtrTrainer.Eval(t.Channels[8], f, float.NaN):0.0} r{(t.Euler ? "(euler)" : "(half axis)")} {CtrTrainer.Eval(t.Channels[3], f, float.NaN):0.000} {CtrTrainer.Eval(t.Channels[4], f, float.NaN):0.000} {CtrTrainer.Eval(t.Channels[5], f, float.NaN):0.000}");
            return 0;
        }
        if (a[0] == "ctr-zmaterials") // ctr-zmaterials <romfs> <a/0/8/7 id> [sub]: a motion's material tracks (UV units, constant colours) every 10 frames
        {
            using var res = new GarcFile(Path.Combine(a[1], "a", "0", "8", "7"));
            var d = res.Read(int.Parse(a[2]));
            var subs = GfMotion.IsMotion(d) ? null : CtrTrainer.Container(d);
            var m = GfMotion.Read(subs != null ? subs[a.Count > 3 ? int.Parse(a[3]) : 0] : d);
            Console.WriteLine($"{m.FrameCount} frames; {m.Uvs.Count} uv tracks, {m.Colors.Count} colour tracks, visibility {m.Visibility.Count}");
            foreach (var c in m.Colors)
            {
                Console.WriteLine($"  colour {c.Material} constant {c.Index}");
                for (int f = 0; f <= m.FrameCount; f += 10)
                    Console.WriteLine($"    {f}: {string.Join(" ", Enumerable.Range(0, 4).Select(k => CtrTrainer.Eval(c.Channels[k], f, float.NaN).ToString("0.00")))}");
            }
            foreach (var u in m.Uvs)
                Console.WriteLine($"  uv {u.Material} unit {u.Unit}: {string.Join(" | ", Enumerable.Range(0, 5).Select(k => u.Channels[k] == null || !u.Channels[k].Animated ? "-" : $"{CtrTrainer.Eval(u.Channels[k], 0, 0):0.00}..{CtrTrainer.Eval(u.Channels[k], m.FrameCount, 0):0.00}"))}");
            return 0;
        }
        if (a[0] == "ctr-zskel") // ctr-zskel <romfs>: the battle player's skeleton (a/1/7/4 entry 0), name / parent / rest
        {
            using var bodies = new GarcFile(Path.Combine(a[1], "a", "1", "7", "4"));
            var parts = CtrTrainer.Container(bodies.Read(0));
            var pack = GfModelPack.Read(parts != null && parts.Count > 0 ? parts[0] : bodies.Read(0));
            foreach (var b in pack.Models[0].Bones.Where(b => a.Count < 3 || a.Skip(2).Contains(b.Name)).Take(12)) Console.WriteLine($"{b.Name} <- {b.Parent}: t {b.Translation} r {b.Rotation}");
            return 0;
        }
        if (a[0] == "ctr-pokemon") // ctr-pokemon <romfs> <dex> [form] [--female] [--shiny] [--z <Showdown species>] --out <dir>: an Ultra Sun/Moon Pokemon as its own model (CtrPokemon): model.glb + actor.json
        {
            using var src = UsumZClips.Source.TryOpen(a[1]);
            int dex = int.Parse(a[2]), form = a.Count > 3 && int.TryParse(a[3], out int f) ? f : 0;
            var (stats, types) = CtrPokemon.Personal(src, dex, form);
            int entry = CtrPokemon.Entry(src, dex, form, a.Contains("--female") ? 1 : 0);
            Console.WriteLine($"#{dex} form {form}: entry {entry} model {CtrPokemon.HasModel(src, entry)} stats {(stats == null ? "-" : string.Join("/", stats))} types {(types == null ? "-" : string.Join("/", types))}");
            int li = a.IndexOf("--light");
            if (li >= 0) { var l = a[li + 1].Split(',').Select(x => float.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray(); CtrTev.DefaultPrimary = new Vector4(l[0], l[0], l[0], 1); CtrTev.DefaultSecondary = new Vector4(l[1], l[1], l[1], l.Length > 2 ? l[2] : 1); }
            int zi = a.IndexOf("--z");
            var extend = zi >= 0 ? src.ExtendFor(a[zi + 1], Console.WriteLine) : null;
            var r = CtrPokemon.Export(src, dex, form, a.Contains("--female") ? 1 : 0, a.Contains("--shiny"), null, extend, Console.WriteLine);
            if (r == null) { Console.WriteLine("no model"); return 1; }
            string dir = a[a.IndexOf("--out") + 1];
            Directory.CreateDirectory(dir);
            File.WriteAllBytes(Path.Combine(dir, "model.glb"), r.Glb);
            File.WriteAllText(Path.Combine(dir, "actor.json"), r.ActorManifest);
            Console.WriteLine($"{r.ModelName}: {r.Model.Nodes.Count} nodes, {r.Model.Meshes.Count} meshes, clips {string.Join(" ", r.Model.Animations.Select(c => c.Name + "(" + c.FrameCount + ")"))}, {r.Glb.Length / 1024} KB");
            return 0;
        }
        if (a[0] == "ctr-zmodels") // ctr-zmodels <romfs>: a/0/9/4's model entries (the ones holding a gfmodel): entry, name, bones
        {
            using var g = new GarcFile(Path.Combine(a[1], "a", "0", "9", "4"));
            var watch = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < g.Count; i++)
            {
                byte[] d;
                try { d = g.Read(i); } catch (Exception) { continue; }
                var subs = CtrTrainer.Container(d);
                if (subs == null || subs.Count == 0) continue;
                try
                {
                    var p = GfModelPack.FromBlobs("?", new[] { subs[0] });
                    if (p.Models.Count == 0) continue;
                    var m = p.Models[0];
                    string name = m.Bones.Count > 0 ? m.Bones[0].Name : "?";
                    Console.WriteLine($"{i} {name} {m.Bones.Count} subs {subs.Count}");
                }
                catch (Exception) { }
            }
            Console.Error.WriteLine($"{g.Count} entries in {watch.ElapsedMilliseconds} ms");
            return 0;
        }
        if (a[0] == "ctr-zmatch") // ctr-zmatch <romfs>: per exclusive Z script, the a/0/9/4 models whose bones hold every bone its Pokemon motions key
        {
            var models = new List<(int Entry, string Name, HashSet<string> Bones)>();
            using (var g = new GarcFile(Path.Combine(a[1], "a", "0", "9", "4")))
                for (int i = 0; i < g.Count; i++)
                {
                    try
                    {
                        var subs = CtrTrainer.Container(g.Read(i));
                        if (subs == null || subs.Count == 0) continue;
                        var p = GfModelPack.FromBlobs("?", new[] { subs[0] });
                        if (p.Models.Count == 0 || p.Models[0].Bones.Count == 0) continue;
                        models.Add((i, p.Models[0].Bones[0].Name, new HashSet<string>(p.Models[0].Bones.Select(b => b.Name))));
                    }
                    catch (Exception) { }
                }
            using var seqs = new GarcFile(Path.Combine(a[1], "a", "0", "8", "8"));
            using var res = new GarcFile(Path.Combine(a[1], "a", "0", "8", "7"));
            for (int s = a.Count > 2 ? int.Parse(a[2]) : 966; s <= (a.Count > 3 ? int.Parse(a[3]) : 1009); s++)
            {
                var seq = Sesd.Read(seqs.Read(s));
                var bones = new HashSet<string>();
                foreach (var r in seq.Records.Where(r => r.Command == 15 && r.Variant == 20))
                {
                    var m = GfMotion.Read(res.Read(r.Int(1)));
                    foreach (var b in m.Bones) bones.Add(b.Bone);
                }
                var fit = models.Where(m => bones.Count > 0 && bones.IsSubsetOf(m.Bones)).OrderBy(m => m.Bones.Count).Select(m => $"{m.Name}@{m.Entry}({m.Bones.Count})");
                Console.WriteLine($"script {s} ({bones.Count} bones): {string.Join(" ", fit.Take(12))}");
            }
            return 0;
        }
        if (a[0] == "ctr-zlist") // ctr-zlist <romfs> [first last]: the exclusive Z scripts' Pokemon motions (command 15) and models (69)
        {
            using var seqs = new GarcFile(Path.Combine(a[1], "a", "0", "8", "8"));
            using var res = new GarcFile(Path.Combine(a[1], "a", "0", "8", "7"));
            int first = a.Count > 2 ? int.Parse(a[2]) : 966, last = a.Count > 3 ? int.Parse(a[3]) : 1009;
            for (int s = first; s <= last; s++)
            {
                var seq = Sesd.Read(seqs.Read(s));
                Console.WriteLine($"script {s}: {seq.Length} frames");
                foreach (var r in seq.Records.Where(r => r.Command == 15 || r.Command == 161 || r.Command == 18))
                {
                    string extra = "";
                    if (r.Command == 15)
                    {
                        var d = res.Read(r.Int(1));
                        var subs = CtrTrainer.Container(d);
                        var m = GfMotion.IsMotion(d) ? GfMotion.Read(d) : subs != null && subs.Count > 0 && GfMotion.IsMotion(subs[0]) ? GfMotion.Read(subs[0]) : null;
                        extra = m == null ? " (not a motion)" : $" [{m.FrameCount + 1} f, {m.Bones.Count} bones: {string.Join(" ", m.Bones.Select(b => b.Bone).Take(400))}]";
                    }
                    Console.WriteLine("  " + r + extra);
                }
            }
            return 0;
        }
        if (a[0] == "ctr-zfind") // ctr-zfind <GARC file> <text>...: entries whose first sub-file (or the entry) holds the text (a/0/9/4's model entries by name)
        {
            var garc = Garc.Read(a[1]);
            var needles = a.Skip(2).Select(t => System.Text.Encoding.ASCII.GetBytes(t)).ToList();
            for (int i = 0; i < garc.Count; i++)
            {
                byte[] d;
                try { d = Garc.File0(garc, i); } catch (Exception) { continue; }
                if (d == null) continue;
                var subs = CtrTrainer.Container(d);
                var first = subs != null && subs.Count > 0 ? subs[0] : d;
                for (int k = 0; k < needles.Count; k++)
                    if (first.AsSpan().IndexOf(needles[k]) >= 0) Console.WriteLine($"{a[2 + k]} {i}");
            }
            return 0;
        }
        return 1;
    }

    // ctr-zretarget <romfs> <model entry> <motion,motion...> --dex <n> [--form f] --out <dir>: <dir>/usum.glb (the 3DS model with
    // its motions, rest pose fixed to X-first Euler), <dir>/usum_face.json (its eye / mouth UV offsets per frame), and
    // <dir>/sv/model.glb + actor.json (the Scarlet/Violet model as the game converts it, plus each motion as "usum_<id>"
    // on its bones: same rig, so tracks renamed by structure; eyes / mouth baked from the UV atlases onto SV's face bones).
    static int Retarget(List<string> a, string gameFolder, string oodlePath)
    {
        string romfs = a[1];
        var (pack, rest) = UsumPokemon(romfs, int.Parse(a[2]));
        // Clips: a motion id (a/0/8/7), or "s<script>" for a battle script's Pokemon motions in sequence (command 15: each
        // plays from its record's frame until the next starts; held on its last frame, or looped when flagged), near side.
        var tokens = a[3].Split(',');
        string outDir = Path.GetFullPath(a[a.IndexOf("--out") + 1]);
        Directory.CreateDirectory(outDir);
        var motionGarc = Garc.Read(Path.Combine(romfs, "a", "0", "8", "7"));
        var scriptGarc = tokens.Any(t => t.StartsWith("s")) ? Garc.Read(Path.Combine(romfs, "a", "0", "8", "8")) : null;
        var motionCache = new Dictionary<int, GfMotion>();
        GfMotion Motion(int id) => motionCache.TryGetValue(id, out var m) ? m : motionCache[id] = GfMotion.Read(Garc.File0(motionGarc, id));

        // ---- USUM: the model, rest fixed, its clips ----
        var gf = pack.Models[0];
        var us = GfModelConvert.ToModel(gf, pack, out _);
        for (int i = 0; i < gf.Bones.Count; i++) us.Nodes[i].Rotation = XFirst(gf.Bones[i].Rotation);
        var skeleton = new ModelData();
        foreach (var n in us.Nodes) skeleton.Nodes.Add(n);

        // The face: per frame, the eye / mouth atlas offsets (unit 0 translate U / V) and the openness read from them. The
        // 3DS applies the offset before the scale (uv' = (uv + t) * s, U mirrored, V repeated: the eyes' U offset 1 vs 0.5
        // then swaps the atlas's columns). The eye atlas (Pikachu's and Lycanroc's alike), cells by (column, V offset = row
        // from the bottom): usual eyes (U 1): 0 open, 0.25 half shut, 0.5 shut, 0.75 shut; the other column (U 0.5): 0 open
        // and narrowed (determined / angry), 0.25 shut (smiling), 0.5 open looking aside, 0.75 unused. The mouth (U 1): 0
        // shut, 0.25 / 0.5 open, 0.75 shut. Other species' atlases may differ (their art): check by eye.
        float[][] FaceRows(GfMotion m)
        {
            var le = m.Uvs.FirstOrDefault(u => u.Material.EndsWith("Eye") && u.Unit == 0);
            var mo = m.Uvs.FirstOrDefault(u => u.Material == "Mouth" && u.Unit == 0);
            var rows = new float[m.FrameCount + 1][];
            for (int f = 0; f < rows.Length; f++)
                rows[f] = new[] { CtrTrainer.Eval(le?.Channels[3], f, 1), Snap(CtrTrainer.Eval(le?.Channels[4], f, 0)), CtrTrainer.Eval(mo?.Channels[3], f, 1), Snap(CtrTrainer.Eval(mo?.Channels[4], f, 0)) };
            return rows;
        }
        bool HasEye(GfMotion m) => m.Uvs.Any(u => u.Material.EndsWith("Eye") && u.Unit == 0);
        bool HasMouth(GfMotion m) => m.Uvs.Any(u => u.Material == "Mouth" && u.Unit == 0);

        var clips = new List<AnimationData>();
        var faceRows = new Dictionary<string, float[][]>();
        var faceKinds = new Dictionary<string, (bool Eye, bool Mouth)>();
        foreach (var token in tokens)
        {
            if (!token.StartsWith("s"))
            {
                int id = int.Parse(token);
                var clip = CtrTrainer.Bake("usum_" + id, Motion(id), rest, restXFirst: true);
                clips.Add(clip); faceRows[clip.Name] = FaceRows(Motion(id)); faceKinds[clip.Name] = (HasEye(Motion(id)), HasMouth(Motion(id)));
                continue;
            }
            int script = int.Parse(token.Substring(1));
            var seq = Sesd.Read(Garc.File0(scriptGarc, script));
            var plays = seq.Records.Where(r => r.Command == 15 && (r.Variant == 0 || r.Variant == 20)).OrderBy(r => r.Start)
                .Select(r => (r.Start, Id: r.Int(1), Loop: r.Bool(2))).ToList();
            Console.WriteLine($"script {script}: {seq.Length} frames, motions " + string.Join(", ", plays.Select(p => $"{p.Id}@{p.Start}{(p.Loop ? " loop" : "")} ({Motion(p.Id).FrameCount + 1} frames)")));
            var ids = plays.Select(p => p.Id).Distinct().ToList();
            var baked = ids.ToDictionary(id => id, id => CtrTrainer.Bake("m", Motion(id), rest, restXFirst: true));
            var rows = ids.ToDictionary(id => id, id => FaceRows(Motion(id)));
            int frames = Math.Max(1, seq.Length);
            var outClip = new AnimationData { Name = "usum_s" + script, FramesPerSecond = 30, FrameCount = frames, Loop = false };
            var pick = new (int Id, int T)[frames];
            for (int f = 0; f < frames; f++)
            {
                var p = plays[0];
                foreach (var x in plays) if (x.Start <= f) p = x;
                int len = Motion(p.Id).FrameCount + 1, t = Math.Max(0, f - p.Start);
                pick[f] = (p.Id, p.Loop ? t % Math.Max(1, len - 1) : Math.Min(t, len - 1));
            }
            var times = Enumerable.Range(0, frames).Select(i => (float)i).ToArray();
            foreach (string bone in baked.Values.SelectMany(c => c.Tracks.Select(t => t.Bone)).Distinct())
            {
                var node = skeleton.Nodes.First(n => n.Name == bone);
                var tr = new Vector3[frames]; var ro = new Quaternion[frames]; var sc = new Vector3[frames];
                for (int f = 0; f < frames; f++)
                {
                    var track = baked[pick[f].Id].Tracks.FirstOrDefault(t => t.Bone == bone);
                    int k = pick[f].T;
                    tr[f] = track != null ? track.Translation.Values[Math.Min(k, track.Translation.Values.Length - 1)] : node.Translation;
                    ro[f] = track != null ? track.Rotation.Values[Math.Min(k, track.Rotation.Values.Length - 1)] : node.Rotation;
                    sc[f] = track != null ? track.Scale.Values[Math.Min(k, track.Scale.Values.Length - 1)] : node.Scale;
                    if (f > 0 && Quaternion.Dot(ro[f], ro[f - 1]) < 0) ro[f] = Quaternion.Negate(ro[f]);
                }
                outClip.Tracks.Add(new BoneTrackData
                {
                    Bone = bone,
                    Translation = new Keys<Vector3> { Times = times, Values = tr },
                    Rotation = new Keys<Quaternion> { Times = (float[])times.Clone(), Values = ro },
                    Scale = new Keys<Vector3> { Times = (float[])times.Clone(), Values = sc },
                });
            }
            clips.Add(outClip);
            faceRows[outClip.Name] = Enumerable.Range(0, frames).Select(f => rows[pick[f].Id][Math.Min(pick[f].T, rows[pick[f].Id].Length - 1)]).ToArray();
            faceKinds[outClip.Name] = (ids.Any(id => HasEye(Motion(id))), ids.Any(id => HasMouth(Motion(id))));
        }
        us.Animations.AddRange(clips);
        var textures = new Dictionary<string, byte[]>();
        foreach (var t in pack.Textures) if (t.Rgba != null) textures[t.Name] = Png.Encode(t.Rgba, t.Width, t.Height);
        File.WriteAllBytes(Path.Combine(outDir, "usum.glb"), GlbWriter.Write(us, textures, mat => { var map = MaterialMapping.Default(mat); map.Unlit = true; map.DoubleSided = true; return map; }));

        var faces = new Dictionary<string, (float[] Eye, float[] Mouth)>();
        string Row(float[] r) => FormattableString.Invariant($"[{r[0]:0.###},{r[1]:0.###},{r[2]:0.###},{r[3]:0.###}]");
        File.WriteAllText(Path.Combine(outDir, "usum_face.json"), "{" + string.Join(",", faceRows.Select(kv => "\"" + kv.Key + "\":[" + string.Join(",", kv.Value.Select(Row)) + "]")) + "}");
        foreach (var kv in faceRows)
        {
            var eye = kv.Value.Select(r =>
            {
                bool other = MathF.Abs(r[0] - 0.5f) < 0.25f;
                float ev = r[1];
                return !other ? (ev < 0.1f ? 1f : ev < 0.35f ? 0.5f : 0f) : (ev < 0.1f ? 1f : ev < 0.35f ? 0f : ev < 0.6f ? 1f : 0f);
            }).ToArray();
            var mouth = kv.Value.Select(r => r[3] > 0.1f && r[3] < 0.6f ? 1f : 0f).ToArray();
            faces[kv.Key] = (eye, mouth);
        }

        // ---- SV: the model as the game converts it, plus the motions on its bones ----
        int dex = Opt(a, "--dex", 25), form = Opt(a, "--form", 0);
        using var exporter = new SvExporter(SvExporter.FindArc(gameFolder), oodlePath);
        var result = exporter.Export(dex, form, 0, new SvExporter.Options
        {
            ExtraImages = false, MainClipSetOnly = true, OtherSetsMoving = true,
            Extend = (sv, controller) =>
            {
                var map = PokeModelExporter.Sword.SwshImport.StructuralMap(sv, skeleton, unit: 1f);
                Console.WriteLine($"structural map: {map.Count} of {skeleton.Nodes.Count} USUM nodes have an SV partner: " + string.Join(", ", map.Select(kv => kv.Key + "->" + kv.Value)));
                Console.WriteLine("USUM nodes without a partner: " + string.Join(", ", skeleton.Nodes.Select(n => n.Name).Where(n => !map.ContainsKey(n))));
                var mapped = new HashSet<string>(map.Values);
                Console.WriteLine("SV nodes without a partner: " + string.Join(", ", sv.Nodes.Where(n => !n.IsLocator && !mapped.Contains(n.Name)).Select(n => n.Name)));
                foreach (var clip in clips)
                {
                    var o = new AnimationData { Name = clip.Name, FramesPerSecond = clip.FramesPerSecond, FrameCount = clip.FrameCount, Loop = clip.Loop };
                    foreach (var t in clip.Tracks)
                        if (map.TryGetValue(t.Bone, out var svBone))
                            o.Tracks.Add(new BoneTrackData { Bone = svBone, Translation = t.Translation, Rotation = t.Rotation, Scale = t.Scale });
                    var kinds = faceKinds[clip.Name];
                    string eyes = kinds.Eye ? PokeModelExporter.Sword.SwshImport.BakeFace(sv, controller, o, "eye", faces[clip.Name].Eye) : "no eye track (left to the face layer)";
                    string mouthNote = kinds.Mouth ? PokeModelExporter.Sword.SwshImport.BakeFace(sv, controller, o, "mouth", faces[clip.Name].Mouth) : "no mouth track (the motion's own jaw, if any)";
                    Console.WriteLine($"{o.Name}: {o.Tracks.Count} of {clip.Tracks.Count} tracks on SV bones; eyes {eyes}; mouth {mouthNote}");
                    // How far each mapped joint lands from where the USUM model puts it, over the whole clip.
                    float worst = 0; string who = null; int when = 0;
                    var svIx = sv.Nodes.Select((n, i) => (n.Name, i)).GroupBy(x => x.Name).ToDictionary(g => g.Key, g => g.First().i);
                    for (int f = 0; f < clip.FrameCount; f++)
                    {
                        var uw = SwshRetarget.World(skeleton, SwshRetarget.Pose(skeleton, clip, f));
                        var vw = SwshRetarget.World(sv, SwshRetarget.Pose(sv, o, f));
                        for (int i = 0; i < skeleton.Nodes.Count; i++)
                            if (map.TryGetValue(skeleton.Nodes[i].Name, out var sn) && svIx.TryGetValue(sn, out int k))
                            {
                                float d = Vector3.Distance(uw[i].P, vw[k].P);
                                if (d > worst) { worst = d; who = sn; when = f; }
                            }
                    }
                    Console.WriteLine($"{o.Name}: largest joint distance from USUM's {worst * 1000:0.##} mm ({who}, frame {when})");
                    sv.Animations.Add(o);
                    if (controller != null) controller.ClipFlags[o.Name] = new List<string> { "blink_disable", "lookat_disable" };
                }
                return null;
            },
        });
        string svDir = Path.Combine(outDir, "sv");
        Directory.CreateDirectory(svDir);
        File.WriteAllBytes(Path.Combine(svDir, "model.glb"), result.Glb);
        File.WriteAllText(Path.Combine(svDir, "actor.json"), result.ActorManifest);
        Console.WriteLine($"-> {outDir}");
        return 0;
    }

    // A 3DS (and Sword/Shield) bone name in Scarlet/Violet's spelling: L/R -> left_/right_, numbers -> _01, the limbs by
    // role (Arm -> arm_01, ForeArm -> arm_02, Thigh -> leg_01, Leg -> leg_02), CamelCase -> snake case. Null for skins.
    static string SnakeName(string n)
    {
        if (n.EndsWith("Skin") || n.StartsWith("pm")) return null;
        string side = "";
        if (n.Length > 1 && (n[0] == 'L' || n[0] == 'R') && char.IsUpper(n[1])) { side = n[0] == 'L' ? "left_" : "right_"; n = n.Substring(1); }
        var roles = new Dictionary<string, string> { ["Arm"] = "arm_01", ["ForeArm"] = "arm_02", ["Thigh"] = "leg_01", ["Leg"] = "leg_02", ["Origin"] = "origin" };
        if (roles.TryGetValue(n, out var r)) return side + r;
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < n.Length; i++)
        {
            char c = n[i];
            if (char.IsDigit(c))
            {
                int j = i; while (j < n.Length && char.IsDigit(n[j])) j++;
                sb.Append('_').Append(int.Parse(n.Substring(i, j - i)).ToString("00"));
                i = j - 1; continue;
            }
            if (char.IsUpper(c) && i > 0) sb.Append('_');
            sb.Append(char.ToLowerInvariant(c));
        }
        return side + sb.ToString().Replace("_a_0", "_a_0");
    }

    static float Snap(float v) => MathF.Round(v * 4) / 4;

    static Quaternion XFirst(Vector3 e) =>
        Quaternion.CreateFromAxisAngle(Vector3.UnitZ, e.Z) * Quaternion.CreateFromAxisAngle(Vector3.UnitY, e.Y) * Quaternion.CreateFromAxisAngle(Vector3.UnitX, e.X);

    static int Opt(List<string> a, string name, int fallback) => a.IndexOf(name) is int i && i >= 0 ? int.Parse(a[i + 1]) : fallback;

    // A Pokemon of a/0/9/4: entry n = the model container (sub 0 the model, nested containers of shaders), n + 1 its
    // textures. Returns the pack and the bones' rest values (for baking motions).
    public static (GfModelPack Pack, Dictionary<string, GfModelPack.Bone> Bones) UsumPokemon(string romfs, int entry)
    {
        var garc = Garc.Read(Path.Combine(romfs, "a", "0", "9", "4"));
        var blobs = new List<byte[]>();
        void Add(byte[] d)
        {
            if (d == null) return;
            var subs = CtrTrainer.Container(d);
            if (subs == null) { blobs.Add(d); return; }
            foreach (var s in subs) Add(s);
        }
        Add(Garc.File0(garc, entry));
        Add(Garc.File0(garc, entry + 1));
        var pack = GfModelPack.FromBlobs("usum_" + entry, blobs);
        // The shadow / outline model comes second when there are several: the body is the one with the most bones.
        pack.Models.Sort((x, y) => y.Bones.Count.CompareTo(x.Bones.Count));
        var rest = new Dictionary<string, GfModelPack.Bone>();
        foreach (var b in pack.Models[0].Bones) rest[b.Name] = b;
        return (pack, rest);
    }

    public static ModelData SvModel(string gameFolder, string oodlePath, int dex, int form, bool skeletonOnly)
    {
        var oodle = new Oodle(oodlePath);
        var archive = new TrinityArchive(SvExporter.FindArc(gameFolder), oodle);
        var catalog = SvCatalog.Open(archive.Read);
        var personal = new SvPersonal(archive.Read(SvPersonal.Path), SvPersonal.FieldShift(catalog?.Game));
        var entry = catalog.Find(personal.CatalogSpecies(dex, form), form, 0);
        string folder = entry.DataRoot + entry.Folder;
        Func<string, byte[]> read = n => archive.Read(folder + n);
        string trmdl = entry.ModelPath.Substring(entry.Folder.Length);
        return skeletonOnly ? TrinityModelReader.ReadSkeletonOnly(trmdl, read) : TrinityModelReader.Read(trmdl, read, locatorFiles: entry.LocatorFiles());
    }

    static void Dump(string title, ModelData m)
    {
        var w = SwshRetarget.World(m, m.Nodes.Select(n => (n.Translation, n.Rotation, n.Scale)).ToArray());
        Console.WriteLine($"== {title}: {m.Nodes.Count} nodes");
        for (int i = 0; i < m.Nodes.Count; i++)
        {
            var n = m.Nodes[i];
            int depth = 0; for (int p = n.Parent; p >= 0; p = m.Nodes[p].Parent) depth++;
            var e = Euler(n.Rotation);
            Console.WriteLine($"{new string(' ', depth)}{n.Name}{(n.IsLocator ? " [loc]" : "")}  t({n.Translation.X:0.###},{n.Translation.Y:0.###},{n.Translation.Z:0.###}) r({e.X:0},{e.Y:0},{e.Z:0}) s({n.Scale.X:0.##}) world({w[i].P.X:0.###},{w[i].P.Y:0.###},{w[i].P.Z:0.###})");
        }
    }

    // Degrees, for reading only (XYZ, as Blender shows them).
    static Vector3 Euler(Quaternion q)
    {
        var m = Matrix4x4.CreateFromQuaternion(q);
        float y = MathF.Asin(Math.Clamp(-m.M13, -1, 1));
        float x = MathF.Atan2(m.M23, m.M33), z = MathF.Atan2(m.M12, m.M11);
        return new Vector3(x, y, z) * (180 / MathF.PI);
    }
}
