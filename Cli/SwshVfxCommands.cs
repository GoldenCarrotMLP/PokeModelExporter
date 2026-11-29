// Sword/Shield move effect research commands (Docs/swsh-vfx-research.md):
//   swsh-bseq <file.bseq> [--raw]                  a battle sequence as a timeline (frame range, slot, conditions, command)
//                                                  and a summary per slot (particle, bone, position, scale, sounds, camera)
//   swsh-bseq-survey <battle/waza/sequence folder> every file parsed; per command: uses, size, slots, one example
//   swsh-sound <sound/NX64/wwise/bank folder> <bank> <event>... --out <dir>   a move's Wwise event through our reader (.wem)
//   swsh-ptcl-survey <archive/battle/effect folder>  every effect: VFXB version, emitters whose layout fits, shader text found
//   swsh-ptcl <effect.gfpak | file.ptcl> [--programs [--out <dir>]]  VFXB header, sections, textures, emitters
//                                                  (+ each shader variation's NV assembly, written to <dir>)

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PokeModelExporter.Formats;
using PokeModelExporter.Sword.Vfx;

static class SwshVfxCommands
{
    public static bool Handles(string command) =>
        command == "swsh-bseq" || command == "swsh-bseq-survey" || command == "swsh-ptcl" || command == "swsh-sound" || command == "swsh-ptcl-survey";

    public static int Run(List<string> rest, string oodlePath)
    {
        switch (rest[0])
        {
            case "swsh-bseq": return Bseq(rest[1], rest.Contains("--raw"));
            case "swsh-bseq-survey": return Survey(rest[1]);
            case "swsh-sound": return Sound(rest);
            case "swsh-ptcl-survey": return PtclSurvey(rest[1], oodlePath);
            case "swsh-ptcl":
                int o = rest.IndexOf("--out");
                return Ptcl(rest[1], oodlePath, rest.Contains("--programs"), o >= 0 ? rest[o + 1] : null);
        }
        return 1;
    }

    static int Bseq(string path, bool raw)
    {
        var s = SwshSequence.Read(File.ReadAllBytes(path));
        Console.WriteLine($"{Path.GetFileName(path)}: SESD version {s.Version}, {s.Length} frames, {s.Records.Count} records, {s.Types.Count} command types");
        Console.WriteLine("frames     slot  needs     command");
        foreach (var r in s.Records)
        {
            string args = raw ? BitConverter.ToString(r.Args).Replace("-", "") : SwshSequenceCommands.Format(r);
            Console.WriteLine($"{r.Start,4}-{r.End,-4}  {r.Slot,4}  {r.ConditionText(),-8}  {SwshSequenceCommands.Name(r.Command)} [{r.Command}]  {args}");
        }
        Console.WriteLine();
        Console.WriteLine("per slot:");
        foreach (var g in s.Records.GroupBy(r => r.Slot).OrderBy(g => g.Min(r => r.Start)))
        {
            var names = g.Select(r => SwshSequenceCommands.Name(r.Command)).Distinct();
            Console.WriteLine($"  slot {g.Key,3} frames {g.Min(r => r.Start)}-{g.Max(r => r.End)}: {string.Join(", ", names)}");
            foreach (var r in g.Where(r => r.Command == 95 || r.Command == 157 || r.Command == 19 || r.Command == 112))
                Console.WriteLine($"      {r.Start}-{r.End} {r.ConditionText(),-5} {SwshSequenceCommands.Name(r.Command)}: {SwshSequenceCommands.Format(r).Split(' ')[0]}{(r.Command == 112 ? " " + SwshSequenceCommands.Format(r) : "")}");
        }
        return 0;
    }

    static int Survey(string folder)
    {
        var uses = new Dictionary<int, int>();
        var slots = new Dictionary<int, HashSet<int>>();
        var example = new Dictionary<int, string>();
        var conditions = new Dictionary<int, SortedSet<uint>>();
        int files = 0, failed = 0, records = 0;
        SwshSequence last = null;
        foreach (var f in Directory.GetFiles(folder, "*.bseq").OrderBy(x => x, StringComparer.Ordinal))
        {
            SwshSequence s;
            try { s = SwshSequence.Read(File.ReadAllBytes(f)); }
            catch (Exception x) { failed++; Console.WriteLine($"FAILED {Path.GetFileName(f)}: {x.Message}"); continue; }
            files++; if (last == null || s.Records.Count > 0) last = s; records += s.Records.Count;
            foreach (var r in s.Records)
            {
                uses[r.Command] = uses.TryGetValue(r.Command, out var n) ? n + 1 : 1;
                if (!slots.TryGetValue(r.Command, out var set)) slots[r.Command] = set = new HashSet<int>();
                set.Add(r.Slot);
                if (!example.ContainsKey(r.Command)) example[r.Command] = $"{Path.GetFileName(f)} {r.Start}-{r.End}: {SwshSequenceCommands.Format(r)}";
                for (int k = 0; k < r.Conditions.Length; k++)
                    if (r.Conditions[k] != 0)
                    {
                        if (!conditions.TryGetValue(k, out var v)) conditions[k] = v = new SortedSet<uint>();
                        v.Add(r.Conditions[k]);
                    }
            }
        }
        Console.WriteLine($"{files} files read exactly, {failed} failed, {records} records, {uses.Count} of {last?.Types.Count} command types used");
        Console.WriteLine("conditions (key index: values seen):");
        foreach (var c in conditions.OrderBy(c => c.Key))
            Console.WriteLine($"  {c.Key,2} (hash {last.ConditionKeys[c.Key]:x16}): {string.Join(" ", c.Value)}");
        foreach (var u in uses.OrderBy(u => u.Key))
        {
            string ex = example[u.Key];
            if (ex.Length > 200) ex = ex.Substring(0, 200) + "...";
            Console.WriteLine($"[{u.Key,3}] {SwshSequenceCommands.Name(u.Key),-22} size {last.Types[u.Key].Size,3}  uses {u.Value,5}  slots {slots[u.Key].Count,3}  e.g. {ex}");
        }
        return failed == 0 ? 0 : 1;
    }

    static int Ptcl(string path, string oodlePath, bool programs, string dir)
    {
        using (var oodle = oodlePath != null ? new Oodle(oodlePath) : null)
        {
            var d = SwshParticles.Load(path, oodle);
            Console.Write(SwshParticles.Describe(d));
            if (programs)
            {
                var list = SwshParticles.Programs(d);
                for (int i = 0; i < list.Count; i++)
                {
                    var (vp, fp) = list[i];
                    Console.WriteLine($"  shader variation {i}: vertex {vp?.Length ?? 0} chars, fragment {fp?.Length ?? 0} chars of NV assembly");
                    if (dir != null)
                    {
                        Directory.CreateDirectory(dir);
                        string stem = Path.Combine(dir, Path.GetFileNameWithoutExtension(path) + "_" + i);
                        if (vp != null) File.WriteAllText(stem + ".vert.txt", vp);
                        if (fp != null) File.WriteAllText(stem + ".frag.txt", fp);
                    }
                }
            }
        }
        return 0;
    }

    static int Sound(List<string> rest)
    {
        int o = rest.IndexOf("--out");
        string outDir = o >= 0 ? rest[o + 1] : "audio";
        Directory.CreateDirectory(outDir);
        var sounds = new PokeModelExporter.Wwise.WwiseSounds(rest[1]);
        for (int i = 3; i < rest.Count && !rest[i].StartsWith("--"); i++)
        {
            var media = sounds.Resolve(rest[2], rest[i], 0, out int variants);
            Console.WriteLine($"{rest[i]}: {media.Count} sound(s), {variants} variant(s)");
            foreach (var m in media)
            {
                string wem = Path.Combine(outDir, $"{rest[i]}_{m.Id}.wem");
                File.WriteAllBytes(wem, sounds.Read(m));
                Console.WriteLine($"  media {m.Id} in {m.Source}, {m.Size} bytes -> {wem}");
            }
        }
        return 0;
    }

    static int PtclSurvey(string folder, string oodlePath)
    {
        int files = 0, failed = 0, emitters = 0, fit = 0, variations = 0, withText = 0, primitives = 0, textures = 0;
        var versions = new Dictionary<int, int>();
        var prefixes = new Dictionary<string, int>();
        int translated = 0, pluginUsers = 0;
        var slots = new SortedSet<int>();
        var inputs = new SortedSet<string>(StringComparer.Ordinal);
        var problems = new Dictionary<string, int>();
        using (var oodle = oodlePath != null ? new Oodle(oodlePath) : null)
            foreach (var f in Directory.GetFiles(folder, "*.gfpak").OrderBy(x => x, StringComparer.Ordinal))
            {
                try
                {
                    var d = SwshParticles.Load(f, oodle);
                    int v = BitConverter.ToUInt16(d, 0x0A);
                    versions[v] = versions.TryGetValue(v, out var n) ? n + 1 : 1;
                    var file = VfxbFile.Read(d);
                    files++;
                    void Count(VfxbEmitter e) { emitters++; if (e.ParsedSize == e.BinarySize) fit++; if (e.PrimitiveId != 0 && e.PrimitiveId != ulong.MaxValue) primitives++; foreach (var c in e.Children) Count(c); }
                    foreach (var set in file.Sets) foreach (var e in set.Emitters) Count(e);
                    foreach (var name in file.TextureNames.Values)
                    {
                        textures++;
                        int u = name.IndexOf('_');
                        string pre = u > 0 ? name.Substring(0, u) : name;
                        prefixes[pre] = prefixes.TryGetValue(pre, out var m) ? m + 1 : 1;
                    }
                    var programs = SwshParticles.Programs(d);
                    for (int i = 0; i < programs.Count; i++)
                    {
                        var (vp, fp) = programs[i];
                        variations++;
                        if (vp == null || fp == null) continue;
                        withText++;
                        try
                        {
                            var tv = NvToHlsl.Translate(vp, "Sv_V");
                            var tf = NvToHlsl.Translate(fp, "Sv_F");
                            translated++;
                            foreach (int slot in tf.Textures.Concat(tv.Textures)) slots.Add(slot);
                        }
                        catch (Exception x) { string k = x.Message.Length > 60 ? x.Message.Substring(0, 60) : x.Message; problems[k] = problems.TryGetValue(k, out var c) ? c + 1 : 1; }
                        var refl = file.Reflection(i);
                        if (refl != null) { bool plugin = false; foreach (var (name, slot) in refl.Vertex[0]) { inputs.Add(name); plugin |= name.StartsWith("sysEmitterPlugin", StringComparison.Ordinal); } if (plugin) pluginUsers++; }
                    }
                }
                catch (Exception x) { failed++; Console.WriteLine($"FAILED {Path.GetFileName(f)}: {x.Message}"); }
            }
        Console.WriteLine($"{files} effects read, {failed} failed; versions {string.Join(", ", versions.Select(v => $"{v.Key}: {v.Value}"))}");
        Console.WriteLine($"{emitters} emitters, {fit} with the exact Scarlet/Violet layout size, {primitives} drawing a primitive");
        Console.WriteLine($"{variations} shader variations, {withText} with vertex + fragment NV assembly");
        Console.WriteLine($"{translated} translate to HLSL with NvToHlsl; texture slots {string.Join(" ", slots)}; vertex inputs {string.Join(" ", inputs)}; {pluginUsers} variations read emitter plugin inputs");
        foreach (var p in problems.OrderByDescending(p => p.Value).Take(10)) Console.WriteLine($"  not translated x{p.Value}: {p.Key}");
        Console.WriteLine($"{textures} texture references; name prefixes: {string.Join(", ", prefixes.OrderByDescending(p => p.Value).Take(12).Select(p => $"{p.Key} {p.Value}"))}");
        return failed == 0 ? 0 : 1;
    }
}
