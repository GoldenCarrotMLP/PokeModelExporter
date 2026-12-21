// PokeModelExporter command-line tool. Reads a player's own extracted game files (Scarlet/Violet
// RomFS for now) and exports Pokemon models as GLB (+ JSON sidecar), plus inspection commands.
//   pokemodelexporter glb <national dex> [form] [gender] [--shiny] [--lods] --out <file.glb>
//   pokemodelexporter info | catalog [dex...] | model <dex> [--params] | events <dex> | audit <dex> | ...
// Game files: --game <folder with arc/data.trpfd> (default Documents/PokeSim/Games/scarlet-violet).
// Oodle: --oodle <oo2core_*_win64.dll> (default: the newest in the game folder's parent).

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PokeModelExporter.Formats;
using PokeModelExporter.Export;
using PokeModelExporter.Model;
using PokeModelExporter.Scarlet;

// The game-data commands (behaviour, raids, spawns, messages, movefx, pokesizes, swsh-movefx, swsh-dynamax): Cli/GameData
if (GameDataCommands.Handles(GameDataCommands.Command(args))) return GameDataCommands.Run(args);

string games = GameDataCommands.DefaultGames, gameFolder = null, oodlePath = null;
var rest = new List<string>();
for (int i = 0; i < args.Length; i++)
{
    if (args[i] == "--game") gameFolder = args[++i];
    else if (args[i] == "--oodle") oodlePath = args[++i];
    else if (args[i] == "--games") games = args[++i];
    else rest.Add(args[i]);
}
gameFolder ??= Path.Combine(games, "scarlet-violet");
oodlePath ??= Oodle.FindDll(games);
if (rest.Count == 0)
{
    Console.WriteLine("commands: info | packs <text> | pack <pack name> | has <path>...");
    return 1;
}

if (rest[0] == "swsh-fxmodel") return SwshFxModelCommand.Run(rest, rest.Contains("--swsh") ? rest[rest.IndexOf("--swsh") + 1] : Path.Combine(games, "sword-shield"), oodlePath); // a move scene model as GLB (Cli/SwshFxModelCommand.cs)
if (SwshVfxCommands.Handles(rest[0])) return SwshVfxCommands.Run(rest, oodlePath); // Sword/Shield move effects (Cli/SwshVfxCommands.cs)
if (CtrZRetarget.Handles(rest[0])) return CtrZRetarget.Run(rest, gameFolder, oodlePath); // USUM motions on SV skeletons (Cli/CtrZRetarget.cs, research)
if (rest[0].StartsWith("swsh-")) return SwshCommands.Run(rest, gameFolder, oodlePath); // Sword/Shield research (Cli/SwshCommands.cs)
if (LgpeCommands.Handles(rest[0])) return LgpeCommands.Run(rest); // Let's Go's Pokemon and people (Cli/LgpeCommands.cs)
if (MastersCommands.Handles(rest[0])) return MastersCommands.Run(rest); // Pokemon Masters EX's trainers (Cli/MastersCommands.cs)
if (rest[0] == "usum-stage" || rest[0] == "usum-stages" || rest[0] == "usum-bgs" || rest[0] == "usum-loop") return UsumCommands.Stage(rest); // Ultra Sun/Moon's battle backgrounds (UsumStage; Cli/UsumCommands.cs)
if (rest[0] == "usum-model") return UsumCommands.Model(rest); // usum-model <ultra-sun-moon RomFS> <dex> [form] [gender] [--shiny] --out <dir>: model.glb + actor.json (Cli/UsumCommands.cs)
if (rest[0] == "usum-person") // usum-person <ultra-sun-moon RomFS> <a/1/7/4 entry> --out <dir>: <model>.glb (the body) + <model>_set.glb + <model>_channels.txt (UsumPeople)
{
    using var source = PokeModelExporter.Ctr.UsumPeople.Source.Open(rest[1]) ?? throw new InvalidOperationException("no a/1/7/4 in " + rest[1]);
    int entry = int.Parse(rest[2]);
    string dir = rest[rest.IndexOf("--out") + 1], name = PokeModelExporter.Ctr.UsumPeople.ModelName(source, entry) ?? "e" + entry;
    Directory.CreateDirectory(dir);
    var body = PokeModelExporter.Ctr.UsumPeople.ExportBody(source, entry) ?? throw new InvalidOperationException("no model in entry " + entry);
    File.WriteAllBytes(Path.Combine(dir, name + ".glb"), body.Glb);
    foreach (var n in body.Notes) Console.WriteLine("body: " + n);
    Console.WriteLine($"{name}: body {body.Glb.Length / 1024} KB");
    var set = PokeModelExporter.Ctr.UsumPeople.ExportSet(source, entry);
    if (set == null) { Console.WriteLine("no battle set"); return 0; }
    File.WriteAllBytes(Path.Combine(dir, name + "_set.glb"), set.Glb);
    using var w = new StreamWriter(Path.Combine(dir, name + "_channels.txt"));
    foreach (var kv in set.Channels) w.WriteLine($"{kv.Key}\t{kv.Value.Frames}\t{string.Join(",", kv.Value.Names)}");
    foreach (var n in set.Notes) Console.WriteLine("set: " + n);
    Console.WriteLine($"set {set.Glb.Length / 1024} KB, {set.Channels.Count} clips: {string.Join(", ", set.Channels.Keys)}");
    return 0;
}

if (rest[0] == "texture") // texture <file.bntx> <out.png> [--normal]: decode a local BNTX file (no game folder needed)
{
    var tex = Bntx.Read(File.ReadAllBytes(rest[1]), normalMap: rest.Contains("--normal"));
    File.WriteAllBytes(rest[2], Png.Encode(tex.Rgba, tex.Width, tex.Height));
    Console.WriteLine($"{tex.Width}x{tex.Height} format 0x{tex.Format:X4} -> {rest[2]}");
    return 0;
}

if (rest[0] == "audio") // audio <bank> <EVENT_NAME>... --out <dir> [--switch INDEX,FORM00] [--variant N] [--vgmstream <vgmstream-cli.exe>]: an event's sounds as .wem (+ .wav)
{
    string folder = PokeModelExporter.Wwise.WwiseSounds.FindFolder(gameFolder);
    if (folder == null) { Console.Error.WriteLine($"No audio/wwise/bin/Switch/Init.bnk under {gameFolder}"); return 1; }
    int o = rest.IndexOf("--out"), v = rest.IndexOf("--vgmstream"), sw = rest.IndexOf("--switch"), vr = rest.IndexOf("--variant");
    int variant = vr >= 0 ? int.Parse(rest[vr + 1]) : 0;
    var switches = sw >= 0 ? rest[sw + 1].Split(',') : new string[0];
    string outDir = Path.GetFullPath(o >= 0 ? rest[o + 1] : "audio");
    Directory.CreateDirectory(outDir);
    var sounds = new PokeModelExporter.Wwise.WwiseSounds(folder);
    var watch = System.Diagnostics.Stopwatch.StartNew();
    for (int i = 2; i < rest.Count && !rest[i].StartsWith("--"); i++)
    {
        var media = sounds.Resolve(rest[1], rest[i], variant, out int variants, switches);
        Console.WriteLine($"{rest[i]} (id {PokeModelExporter.Wwise.WwiseSounds.Hash(rest[i])}): {media.Count} sound(s), variant {variant} of {variants}");
        foreach (var m in media)
        {
            string wem = Path.Combine(outDir, $"{rest[i]}_{m.Id}.wem");
            File.WriteAllBytes(wem, sounds.Read(m));
            Console.WriteLine($"  media {m.Id} in {m.Source} @ {m.Offset}, {m.Size} bytes -> {Path.GetFileName(wem)}");
            if (v < 0) continue;
            var run = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(rest[v + 1], $"-o \"{Path.ChangeExtension(wem, ".wav")}\" \"{wem}\"")
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true });
            run.StandardOutput.ReadToEnd();
            run.WaitForExit();
            Console.WriteLine($"  vgmstream exit {run.ExitCode} -> {Path.GetFileName(Path.ChangeExtension(wem, ".wav"))}");
        }
    }
    Console.WriteLine($"{watch.ElapsedMilliseconds} ms");
    return 0;
}

if (rest[0] == "music") // music <bank> <EVENT> [--switch A,B[;C,D...]] [--from-first] [--plan] --out <file.wav> --vgmstream <vgmstream-cli.exe>: an interactive-music theme (WwiseSounds.Music) as one WAV with its loop (printed; a smpl chunk too)
{
    string folder = PokeModelExporter.Wwise.WwiseSounds.FindFolder(gameFolder);
    if (folder == null) { Console.Error.WriteLine($"No audio/wwise/bin/Switch/Init.bnk under {gameFolder}"); return 1; }
    int o = rest.IndexOf("--out"), v = rest.IndexOf("--vgmstream"), sw = rest.IndexOf("--switch");
    var chain = sw >= 0 ? rest[sw + 1].Split(';').Select(s => s.Split(',')).ToList() : new List<string[]>();
    var sounds = new PokeModelExporter.Wwise.WwiseSounds(folder);
    var plan = sounds.Music(rest[1], rest[2], chain, rest.Contains("--from-first"));
    Console.WriteLine(rest.Contains("--plan") ? PokeModelExporter.Wwise.WwiseSounds.Describe(plan) : plan == null ? "no music" : $"loop {plan.LoopStart:0} .. {plan.LoopEnd:0} ms, {plan.Clips.Count} clips, {plan.Sources.Count()} sources");
    if (plan == null || o < 0 || v < 0) return plan == null ? 1 : 0;
    string temp = Path.Combine(Path.GetTempPath(), "pokesim-music-" + Guid.NewGuid().ToString("N").Substring(0, 8));
    Directory.CreateDirectory(temp);
    try
    {
        var mixed = PokeModelExporter.Wwise.WwiseSounds.Mix(plan, m =>
        {
            string wem = Path.Combine(temp, m.Id + ".wem"), wav = Path.ChangeExtension(wem, ".wav");
            File.WriteAllBytes(wem, sounds.Read(m));
            var run = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(rest[v + 1], $"-o \"{wav}\" \"{wem}\"")
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true });
            run.StandardOutput.ReadToEnd();
            run.WaitForExit();
            return File.Exists(wav) ? PokeModelExporter.Wwise.WwiseSounds.ReadWav16(File.ReadAllBytes(wav)) : null;
        });
        if (mixed == null) { Console.Error.WriteLine("a source didn't decode"); return 1; }
        var (data, ch, rate, ls, le) = mixed.Value;
        using var w = new BinaryWriter(File.Create(rest[o + 1]));
        w.Write(System.Text.Encoding.ASCII.GetBytes("RIFF")); w.Write(36 + data.Length * 2 + 68); w.Write(System.Text.Encoding.ASCII.GetBytes("WAVEfmt "));
        w.Write(16); w.Write((short)1); w.Write((short)ch); w.Write(rate); w.Write(rate * ch * 2); w.Write((short)(ch * 2)); w.Write((short)16);
        w.Write(System.Text.Encoding.ASCII.GetBytes("smpl")); w.Write(60); w.Write(new byte[28]); w.Write(1); w.Write(0);
        w.Write(0); w.Write(0); w.Write(ls); w.Write(le - 1); w.Write(0); w.Write(0);
        w.Write(System.Text.Encoding.ASCII.GetBytes("data")); w.Write(data.Length * 2);
        var bytes = new byte[data.Length * 2];
        Buffer.BlockCopy(data, 0, bytes, 0, bytes.Length);
        w.Write(bytes);
        Console.WriteLine($"{ch} ch {rate} Hz, {data.Length / ch} frames, loop {ls} .. {le} -> {rest[o + 1]}");
    }
    finally { try { Directory.Delete(temp, true); } catch (IOException) { } }
    return 0;
}

if (rest[0] == "audiotree") // audiotree <bank> <EVENT_NAME>... [--names <wwnames .txt>]: every switch entry, take and media an event can play
{
    string folder = PokeModelExporter.Wwise.WwiseSounds.FindFolder(gameFolder);
    if (folder == null) { Console.Error.WriteLine($"No audio/wwise/bin/Switch/Init.bnk under {gameFolder}"); return 1; }
    int nm = rest.IndexOf("--names");
    var names = new Dictionary<uint, string>();
    if (nm >= 0)
        foreach (var line in File.ReadLines(rest[nm + 1]))
        {
            string n = line.Trim();
            if (n.Length == 0 || n.StartsWith("#")) continue;
            names[PokeModelExporter.Wwise.WwiseSounds.Hash(n)] = n;
        }
    var sounds = new PokeModelExporter.Wwise.WwiseSounds(folder);
    for (int i = 2; i < rest.Count && !rest[i].StartsWith("--"); i++)
    {
        Console.WriteLine(rest[i]);
        foreach (var line in sounds.Tree(rest[1], rest[i], names)) Console.WriteLine("  " + line);
    }
    return 0;
}

if (rest[0] == "ctrvoice") // ctrvoice <RomFS> <voice id (hex) | mons:form:type>... [--code <code.bin>] --out <dir>: Ultra Sun/Moon voices (a/0/7/3) to WAV
{
    int cb = rest.IndexOf("--code");
    var voices = new PokeModelExporter.Ctr.CtrVoices(rest[1], cb >= 0 ? File.ReadAllBytes(rest[cb + 1]) : null);
    int o = rest.IndexOf("--out");
    string dir = o >= 0 ? rest[o + 1] : ".";
    Directory.CreateDirectory(dir);
    foreach (var a in rest.Skip(2).TakeWhile(x => !x.StartsWith("--")))
    {
        int id;
        if (a.Contains(':')) { var p = a.Split(':'); id = voices.VoiceOf(int.Parse(p[0]), int.Parse(p[1]), int.Parse(p[2])); }
        else id = int.Parse(a.StartsWith("0x") ? a.Substring(2) : a, System.Globalization.NumberStyles.HexNumber);
        var pcm = id != 0 ? voices.Render(id) : null;
        float peak = pcm == null ? 0 : pcm.Select(Math.Abs).DefaultIfEmpty(0).Max();
        string name = a.Replace(':', '_');
        Console.WriteLine($"{a} -> voice 0x{id:x8} {(id != 0 ? voices.Label(id) : "")}: {(pcm == null ? "not rendered" : $"{pcm.Length / 2 / 48000.0:0.000} s, peak {peak:0.00}")}");
        if (pcm != null) File.WriteAllBytes(Path.Combine(dir, $"voice_{name}_{id:x8}.wav"), PokeModelExporter.Ctr.CtrSoundArchive.Wav(pcm));
    }
    return 0;
}

if (rest[0] == "ctrsound") // ctrsound <bcsar> <index or script id>... --out <dir>: Ultra Sun/Moon sounds rendered to WAV
{
    var sar = new PokeModelExporter.Ctr.CtrSoundArchive(rest[1]);
    if (rest.Contains("--notes")) PokeModelExporter.Ctr.CtrSoundArchive.Debug = Console.WriteLine;
    int cb = rest.IndexOf("--code"); // --code <ExeFS/code.bin>: the game's sound id tables
    if (cb >= 0) sar.UseIdTables(File.ReadAllBytes(rest[cb + 1]));
    int o = rest.IndexOf("--out");
    string dir = o >= 0 ? rest[o + 1] : ".";
    Directory.CreateDirectory(dir);
    if (rest.Contains("--labels")) { for (int i = 0; i < sar.SoundCount; i++) Console.WriteLine($"{i} {sar.Label(i)}"); return 0; }
    int wv = rest.IndexOf("--wave"); // --wave <warc> <index>: one wave as decoded
    if (wv >= 0)
    {
        var s = sar.WaveSamples(int.Parse(rest[wv + 1], System.Globalization.NumberStyles.HexNumber), int.Parse(rest[wv + 2]), out int wr);
        Console.WriteLine($"wave: {s?.Length} samples at {wr}: " + (s == null ? "" : string.Join(" ", s.Take(10).Select(x => x.ToString("0.000")))));
        return 0;
    }
    foreach (var a in rest.Skip(2).TakeWhile(x => !x.StartsWith("--")))
    {
        int index = sar.IndexOf(int.Parse(a));
        float[] pcm = null;
        try { pcm = sar.Render(index); } catch (Exception e) { Console.WriteLine($"{a}: {e.GetType().Name} {e.Message}"); }
        float peak = pcm == null ? 0 : pcm.Select(Math.Abs).DefaultIfEmpty(0).Max();
        Console.WriteLine($"{a} -> sound {index} {sar.Label(index)}: {(pcm == null ? "not rendered" : $"{pcm.Length / 2 / 48000.0:0.00} s, peak {peak:0.00}")}");
        if (pcm != null) File.WriteAllBytes(Path.Combine(dir, $"{index}_{sar.Label(index)}.wav"), PokeModelExporter.Ctr.CtrSoundArchive.Wav(pcm));
    }
    return 0;
}

if (rest[0] == "spbd") // spbd <GARC a/0/8/7> <index> [--out <dir>]: an Ultra Sun/Moon particle resource as effect JSON + texture PNGs
{
    var garc = PokeModelExporter.Ctr.Garc.Read(rest[1]);
    int index = int.Parse(rest[2]);
    var sp = PokeModelExporter.Ctr.Spbd.Read(PokeModelExporter.Ctr.Garc.File0(garc, index), "usum" + index);
    foreach (var set in sp.Sets)
    {
        Console.WriteLine($"set {set.Name}: {set.Emitters.Count} emitters");
        foreach (var e in set.Emitters)
        {
            var j = e.Json;
            Console.WriteLine($"  {e.Name} type {e.Type}: start {j["start"]} dur {j["duration"]} rate {j["rate"]} int {j["interval"]} life {j["life"]} shape {j["shape"]} billboard {j["billboard"]} blend {j["blend"]} " +
                $"tex {string.Join("/", e.Textures.Where(x => x != null).Select(x => $"{x.Width}x{x.Height} {PokeModelExporter.Ctr.PicaTexture.Name(x.Format)}"))} | tev {e.Pica.GetValueOrDefault("pica.tev")} blend {e.Pica.GetValueOrDefault("pica.blend")} depth {e.Pica.GetValueOrDefault("pica.depth")}");
        }
    }
    int o = rest.IndexOf("--out");
    if (o >= 0)
    {
        Directory.CreateDirectory(rest[o + 1]);
        File.WriteAllText(Path.Combine(rest[o + 1], $"usum{index}.json"), sp.ToJson());
        foreach (var t in sp.Textures.Values) File.WriteAllBytes(Path.Combine(rest[o + 1], t.Name + ".png"), sp.Png(t));
    }
    return 0;
}

if (rest[0] == "spbdtex") // spbdtex <GARC a/0/8/7> <index> --out <dir>: every emitter texture decoded as each PICA format of its size (research)
{
    var garc = PokeModelExporter.Ctr.Garc.Read(rest[1]);
    var d = PokeModelExporter.Ctr.Garc.File0(garc, int.Parse(rest[2]));
    string dir = rest[rest.IndexOf("--out") + 1];
    Directory.CreateDirectory(dir);
    int texBlock = BitConverter.ToInt32(d, 0x14), strings = BitConverter.ToInt32(d, 0x10);
    int set = 0x48, n = BitConverter.ToInt32(d, set + 0x10), table = BitConverter.ToInt32(d, set + 0x14);
    var done = new HashSet<int>();
    for (int k = 0; k < n; k++)
    {
        int e = BitConverter.ToInt32(d, table + 8 * k);
        for (int slot = 0; slot < 2; slot++)
        {
            int t = e + 0x40 + 0x7C * slot;
            int w = BitConverter.ToUInt16(d, t), h = BitConverter.ToUInt16(d, t + 2), code = BitConverter.ToInt32(d, t + 0x6C), size = BitConverter.ToInt32(d, t + 0x70), off = BitConverter.ToInt32(d, t + 0x74);
            if (w == 0 || !done.Add(off)) continue;
            int bpp = size * 8 / (w * h);
            foreach (int f in new[] { 0x02, 0x03, 0x04, 0x16, 0x17, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, 0x29, 0x2A, 0x2B })
            {
                if (PokeModelExporter.Ctr.PicaTexture.BitsPerPixel(f) != bpp) continue;
                var rgba = PokeModelExporter.Ctr.PicaTexture.Decode(d, texBlock + off, w, h, f);
                File.WriteAllBytes(Path.Combine(dir, $"c{code:X2}_e{k}s{slot}_{PokeModelExporter.Ctr.PicaTexture.Name(f)}.png"), Png.Encode(rgba, w, h));
            }
            Console.WriteLine($"emitter {k} slot {slot}: {w}x{h} code 0x{code:X2} {bpp} bpp at 0x{texBlock + off:X}");
        }
    }
    return 0;
}

if (rest[0] == "ctrtex") // ctrtex <GARC> <index> --out <dir>: a loose GF texture entry, every language copy it holds (sub-file k -> <name>_<k>.png) (research)
{
    var garc = PokeModelExporter.Ctr.Garc.Read(rest[1]);
    var subs = garc[int.Parse(rest[2])];
    string dir = rest[rest.IndexOf("--out") + 1];
    Directory.CreateDirectory(dir);
    for (int k = 0; k < subs.Count; k++)
    {
        var d = subs[k];
        d = PokeModelExporter.Ctr.Lz11.Maybe(d);
        if (!PokeModelExporter.Ctr.GfTexture.IsTexture(d)) { Console.WriteLine($"{k}: not a texture ({d?.Length ?? 0} bytes)"); continue; }
        var t = PokeModelExporter.Ctr.GfTexture.Read(d);
        if (t.Rgba == null) { Console.WriteLine($"{k}: {t.Name} format {t.Format} not decoded"); continue; }
        File.WriteAllBytes(Path.Combine(dir, $"{Path.GetFileNameWithoutExtension(t.Name)}_{k}.png"), Png.Encode(t.Rgba, t.Width, t.Height));
        Console.WriteLine($"{k}: {t.Name} {t.Width}x{t.Height}");
    }
    return 0;
}

if (rest[0] == "sesd") // sesd <GARC a/0/8/8> <index>: an Ultra Sun/Moon battle sequence's commands with typed arguments
{
    var garc = PokeModelExporter.Ctr.Garc.Read(rest[1]);
    var seq = PokeModelExporter.Ctr.Sesd.Read(PokeModelExporter.Ctr.Garc.File0(garc, int.Parse(rest[2])));
    if (rest.Count > 4 && rest[3] == "--json") { SesdJson.Write(seq, int.Parse(rest[2]), rest[4]); Console.WriteLine(rest[4]); return 0; } // a timeline (Cli/SesdJson.cs)
    Console.WriteLine($"version {seq.Version}, {seq.Length} frames, {seq.Records.Count} commands");
    foreach (var r in seq.Records) Console.WriteLine(r);
    return 0;
}

if (rest[0] == "ctrfind") // ctrfind <romfs> <text>: every GARC entry (unpacked, and its container's sub-files) that contains the text (research)
{
    var needle = System.Text.Encoding.ASCII.GetBytes(rest[2]);
    bool Has(byte[] d) => d != null && d.AsSpan().IndexOf(needle) >= 0;
    foreach (var file in Directory.EnumerateFiles(rest[1], "*", SearchOption.AllDirectories))
    {
        List<List<byte[]>> garc;
        try { garc = PokeModelExporter.Ctr.Garc.Read(file); } catch (Exception) { continue; }
        for (int i = 0; i < garc.Count; i++)
        {
            byte[] d;
            try { d = PokeModelExporter.Ctr.Garc.File0(garc, i); } catch (Exception) { continue; }
            if (d == null) continue;
            var subs = PokeModelExporter.Ctr.CtrTrainer.Container(d);
            if (subs == null) { if (Has(d)) Console.WriteLine($"{Path.GetRelativePath(rest[1], file)} {i}"); continue; }
            for (int k = 0; k < subs.Count; k++) if (Has(subs[k])) Console.WriteLine($"{Path.GetRelativePath(rest[1], file)} {i} sub {k}");
        }
    }
    return 0;
}

if (rest[0] == "ctrmouth") // ctrmouth <RomFS> <a/0/8/7 index> [--sub n] [--body k]: the trainer's mouth bones per frame, head space, minus their rest (cm) (research)
{
    int sub = rest.IndexOf("--sub") is int si && si >= 0 ? int.Parse(rest[si + 1]) : 0;
    int bodyIndex = rest.IndexOf("--body") is int bi && bi >= 0 ? int.Parse(rest[bi + 1]) : sub;
    var bodyGarc = PokeModelExporter.Ctr.Garc.Read(Path.Combine(rest[1], "a", "1", "7", "4"));
    var motGarc = PokeModelExporter.Ctr.Garc.Read(Path.Combine(rest[1], "a", "0", "8", "7"));
    var pts = PokeModelExporter.Ctr.CtrTrainer.MouthPoints(PokeModelExporter.Ctr.Garc.File0(bodyGarc, bodyIndex), PokeModelExporter.Ctr.Garc.File0(motGarc, int.Parse(rest[2])), sub, out var restPts);
    if (pts == null) { Console.WriteLine("no mouth"); return 0; }
    if (rest.Contains("--summary"))
    {
        // corner up / out, the lips' gap and the jaw's drop against their rest (cm)
        // and the expression (smile / open / teeth) against the motions' rest, taken over the Z dances (a/0/8/7 1299-1318)
        var m = PokeModelExporter.Ctr.CtrTrainer.MouthMeasures(pts, restPts);
        var all = new List<(float[], float[], float[], float[])> { m };
        for (int d = 1299; d <= 1318; d++)
            if (PokeModelExporter.Ctr.CtrTrainer.MouthPoints(PokeModelExporter.Ctr.Garc.File0(bodyGarc, bodyIndex), PokeModelExporter.Ctr.Garc.File0(motGarc, d), sub, out var rp) is { } p)
                all.Add(PokeModelExporter.Ctr.CtrTrainer.MouthMeasures(p, rp));
        var mr = PokeModelExporter.Ctr.CtrTrainer.MouthRest(all);
        var (smile, open, teeth) = PokeModelExporter.Ctr.CtrTrainer.MouthFace(m, mr);
        Console.WriteLine($"rest: up {mr.up * 100:0.00} out {mr.outward * 100:0.00} gap {mr.gap * 100:0.00} drop {mr.drop * 100:0.00} (cm, over {all.Count} clips)");
        var (up, outw, gap, drop) = m;
        for (int f = 0; f < up.Length; f++) Console.WriteLine($"f{f}: up {up[f] * 100:0.00} out {outw[f] * 100:0.00} gap {gap[f] * 100:0.00} drop {drop[f] * 100:0.00} | smile {smile[f]:0.00} open {open[f]:0.00} teeth {teeth[f]:0.00}");
        return 0;
    }
    foreach (var kv in restPts) Console.WriteLine($"rest {kv.Key}: {kv.Value * 100:0.00}");
    int frames = pts.Values.First().Length;
    for (int f = 0; f < frames; f++)
        Console.WriteLine($"f{f}: " + string.Join(" ", pts.Select(kv => { var d = (kv.Value[f] - restPts[kv.Key]) * 100; return $"{kv.Key}({d.X:0.00},{d.Y:0.00},{d.Z:0.00})"; })));
    return 0;
}

if (rest[0] == "ctrmotion") // ctrmotion <GARC file> <index> [--out <file.json>]: an Ultra Sun/Moon (3DS) GF motion pack as JSON
{
    var garc = PokeModelExporter.Ctr.Garc.Read(rest[1]);
    var data = PokeModelExporter.Ctr.Garc.File0(garc, int.Parse(rest[2]));
    if (!PokeModelExporter.Ctr.GfMotion.IsMotion(data) && PokeModelExporter.Ctr.CtrTrainer.Container(data) is { } subs)
    {
        // A container (the trainer's motions: one per player body, sometimes more): each sub-file's tracks, or --sub n alone.
        int pick = rest.IndexOf("--sub") is int si && si >= 0 ? int.Parse(rest[si + 1]) : -1;
        Console.WriteLine($"container: {subs.Count} sub-files");
        for (int i = 0; i < subs.Count; i++)
        {
            if (pick >= 0 && i != pick) continue;
            if (!PokeModelExporter.Ctr.GfMotion.IsMotion(subs[i])) { Console.WriteLine($"sub {i}: {subs[i].Length} bytes, not a motion ({(subs[i].Length >= 4 ? System.Text.Encoding.ASCII.GetString(subs[i], 0, 4) : "")})"); continue; }
            var sm = PokeModelExporter.Ctr.GfMotion.Read(subs[i]);
            Console.WriteLine($"sub {i}: {sm.FrameCount} frames: {sm.Bones.Count} bone tracks, {sm.Uvs.Count} UV tracks, {sm.Colors.Count} colour tracks" + (sm.OtherSections.Count > 0 ? ", unread sections " + string.Join(",", sm.OtherSections) : ""));
            foreach (var u in sm.Uvs) Console.WriteLine($"  uv {u.Material} unit {u.Unit}: " + string.Join(" ", u.Channels.Select((c, k) => !c.Animated ? "-" : c.Frames == null ? c.Constant.ToString("0.###") : $"{c.Frames.Length} keys")));
            if (pick >= 0)
                foreach (var u in sm.Uvs)
                    for (int k = 0; k < u.Channels.Length; k++)
                        if (u.Channels[k]?.Frames is { } fr)
                            Console.WriteLine($"  uv {u.Material} channel {k}: " + string.Join(" ", fr.Select((f, i) => $"f{f:0.#}={u.Channels[k].Values[i]:0.####}")));
            if (pick >= 0)
                foreach (var c in sm.Colors)
                    for (int k = 0; k < c.Channels.Length; k++)
                        if (c.Channels[k] is { } ch && ch.Animated)
                            Console.WriteLine($"  colour {c.Material} constant {c.Index} channel {"RGBA"[k]}: " + (ch.Frames == null ? ch.Constant.ToString("0.####") : string.Join(" ", ch.Frames.Select((f, i) => $"f{f:0.#}={ch.Values[i]:0.####}"))));
            if (pick >= 0)
                foreach (var (mesh, shown) in sm.Visibility)
                    Console.WriteLine($"  visibility {mesh}: " + string.Join("", shown.Select(x => x ? '1' : '0')));
            if (pick >= 0) Console.WriteLine("  bones: " + string.Join(", ", sm.Bones.Select(b => b.Bone)));
        }
        return 0;
    }
    if (!PokeModelExporter.Ctr.GfMotion.IsMotion(data)) { Console.Error.WriteLine("not a GF motion pack"); return 1; }
    var mot = PokeModelExporter.Ctr.GfMotion.Read(data);
    Console.WriteLine($"{mot.FrameCount} frames{(mot.Loop ? ", loop" : "")}: {mot.Bones.Count} bone tracks, {mot.Uvs.Count} UV tracks, {mot.Colors.Count} colour tracks" +
        (mot.OtherSections.Count > 0 ? ", unread sections " + string.Join(",", mot.OtherSections) : ""));
    foreach (var u in mot.Uvs) Console.WriteLine($"  uv {u.Material} unit {u.Unit}: " + string.Join(" ", u.Channels.Select((c, i) => !c.Animated ? "-" : c.Frames == null ? c.Constant.ToString("0.###") : $"{c.Frames.Length} keys")));
    foreach (var c in mot.Colors) Console.WriteLine($"  colour {c.Material} constant {c.Index}: " + string.Join(" ", c.Channels.Select(x => !x.Animated ? "-" : x.Frames == null ? x.Constant.ToString("0.###") : $"{x.Frames.Length} keys")));
    foreach (var c in mot.Cameras) Console.WriteLine($"  camera {c.Name}: " + string.Join(" ", c.Channels.Select(x => !x.Animated ? "-" : x.Frames == null ? x.Constant.ToString("0.###") : $"{x.Frames.Length} keys")));
    foreach (var l in mot.Lights) Console.WriteLine($"  light {l.Name} type {l.Type}/{l.Unknown} colour {l.Color:X8}: " + string.Join(" ", l.Channels.Select(x => !x.Animated ? "-" : x.Frames == null ? x.Constant.ToString("0.###") : $"{x.Frames.Length} keys")));
    int o = rest.IndexOf("--out");
    if (o >= 0) File.WriteAllText(rest[o + 1], mot.ToJson());
    return 0;
}

if (rest[0] == "ctrmodel") // ctrmodel <GARC file> <index> --out <file.glb>: an Ultra Sun/Moon (3DS) GF model pack as GLB
{
    var garc = PokeModelExporter.Ctr.Garc.Read(rest[1]);
    var data = PokeModelExporter.Ctr.Garc.File0(garc, int.Parse(rest[2]));
    // A container (the trainers' bodies: a/1/7/4): its sub-file (--sub n, default 0).
    if (!PokeModelExporter.Ctr.GfModelPack.IsPack(data) && PokeModelExporter.Ctr.CtrTrainer.Container(data) is { } parts)
        data = parts[rest.IndexOf("--sub") is int si && si >= 0 ? int.Parse(rest[si + 1]) : 0];
    if (!PokeModelExporter.Ctr.GfModelPack.IsPack(data)) { Console.Error.WriteLine("not a GF model pack"); return 1; }
    var pack = PokeModelExporter.Ctr.GfModelPack.Read(data);
    int o = rest.IndexOf("--out");
    int tx = rest.IndexOf("--textures"); // --textures <dir>: every decoded texture as PNG (reference only)
    if (tx >= 0)
    {
        Directory.CreateDirectory(rest[tx + 1]);
        foreach (var t in pack.Textures.Where(t => t.Rgba != null))
            File.WriteAllBytes(Path.Combine(rest[tx + 1], t.Name + ".png"), Png.Encode(t.Rgba, t.Width, t.Height));
    }
    foreach (var t in pack.Textures)
        Console.WriteLine($"texture {t.Name} {t.Width}x{t.Height} {PokeModelExporter.Ctr.PicaTexture.Name(t.Format)} mips {t.Mips}{(t.Rgba == null ? " (not decoded)" : "")}");
    foreach (var m in pack.Models)
    {
        Console.WriteLine($"model {m.Name}: {m.Bones.Count} bones, {m.Materials.Count} materials, {m.Meshes.Count} meshes");
        foreach (var mat in m.Materials)
            Console.WriteLine($"  material {mat.Name} ({mat.FragmentShader}): " + string.Join(", ", mat.TexCoords.Select(t =>
                $"unit {t.Unit} {t.Texture} map {t.Mapping} scale {t.Scale} rot {t.Rotation:0.##} off {t.Translation} wrap {t.WrapU}/{t.WrapV}")));
        var md = PokeModelExporter.Ctr.GfModelConvert.ToModel(m, pack, out var warnings);
        foreach (var mm in md.Materials) { var so = mm.ShaderOptions; Console.WriteLine("  " + mm.Name + ": tev " + so.GetValueOrDefault("pica.tev") + " | buffer " + so.GetValueOrDefault("pica.tevBuffer") + " | colorOp " + so["pica.colorOp"] + " blend " + so["pica.blend"] + " alpha " + so["pica.alphaTest"] + " depth " + so["pica.depth"] + " cull " + so["pica.cull"] + " const0 " + mm.Colors["Constant0"]); }
        foreach (var w in warnings) Console.WriteLine("  warning: " + w);
        foreach (var mesh in md.Meshes) Console.WriteLine($"  mesh {mesh.Name}: {mesh.Positions.Length} vertices, {mesh.SubMeshes.Sum(s => s.Indices.Length) / 3} triangles, uv sets {mesh.TexCoords.Count}{(mesh.Colors != null ? ", colours" : "")}");
        if (rest.Contains("--bones"))
        {
            foreach (var b in m.Bones) Console.WriteLine($"  bone {b.Name} <- {b.Parent} flags {b.Flags} s {b.Scale} r {b.Rotation} t {b.Translation}");
            foreach (var gm in m.Meshes) Console.WriteLine($"  gfmesh {gm.Name}: bones/vertex {gm.BoneIndicesPerVertex}, box {gm.BoxMin} .. {gm.BoxMax}, sub-mesh bones " + string.Join(" | ", gm.SubMeshes.Select(s => string.Join(",", s.BoneIndices))));
            foreach (var mesh in md.Meshes)
            {
                var min = new System.Numerics.Vector3(float.MaxValue); var max = new System.Numerics.Vector3(float.MinValue);
                foreach (var v in mesh.Positions) { min = System.Numerics.Vector3.Min(min, v); max = System.Numerics.Vector3.Max(max, v); }
                Console.WriteLine($"  positions {mesh.Name}: {min} .. {max}, joints used " + string.Join(",", mesh.Joints.Where((j, i) => mesh.Weights[i] > 0).Distinct()));
            }
        }
    }
    if (o >= 0)
    {
        var glbs = PokeModelExporter.Ctr.CtrGlb.FromPack(pack);
        foreach (var (name, glb) in glbs)
        {
            string file = glbs.Count == 1 ? rest[o + 1] : Path.ChangeExtension(rest[o + 1], null) + "_" + name + ".glb";
            File.WriteAllBytes(file, glb);
            Console.WriteLine("  -> " + file);
        }
    }
    return 0;
}

string arc = SvExporter.FindArc(gameFolder);
if (arc == null) { Console.Error.WriteLine($"No arc/data.trpfd under {gameFolder}"); return 1; }
if (oodlePath == null) { Console.Error.WriteLine($"No oo2core_*_win64.dll in {games} (README step 5b) and no --oodle given"); return 1; }

using var oodle = new Oodle(oodlePath);
using var archive = new TrinityArchive(arc, oodle);

switch (rest[0])
{
    case "actor": // actor <dex> [form] [gender] [--shiny] --out <dir>: model.glb + actor.json as a game imports them
    {
        int o = rest.IndexOf("--out");
        string outDir = Path.GetFullPath(o >= 0 ? rest[o + 1] : "actor");
        using var exporter = new SvExporter(arc, oodlePath);
        int species = int.Parse(rest[1]);
        int form = rest.Count > 2 && int.TryParse(rest[2], out int f) ? f : 0;
        int gender = rest.Count > 3 && int.TryParse(rest[3], out int g) ? g : 0;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var result = exporter.Export(species, form, gender, new SvExporter.Options { Shiny = rest.Contains("--shiny"), ExtraImages = false, MainClipSetOnly = true, OtherSetsMoving = true }); // (as GameModels converts)
        if (result == null) { Console.Error.WriteLine($"#{species} is not in this game's catalog"); return 1; }
        Directory.CreateDirectory(outDir);
        File.WriteAllBytes(Path.Combine(outDir, "model.glb"), result.Glb);
        File.WriteAllText(Path.Combine(outDir, "actor.json"), result.ActorManifest);
        Console.WriteLine($"{result.Folder}: {result.Glb.Length} bytes, {result.Model.Animations.Count} clips, size {result.Config?.SizeName}, {watch.ElapsedMilliseconds} ms -> {outDir}");
        if (result.MaterialNotes != null) foreach (var n in result.MaterialNotes) Console.WriteLine("  " + n);
        Console.WriteLine("  material variant: " + (exporter.MaterialVariant(species, form, gender, rest.Contains("--shiny")) ?? "none"));
        break;
    }

    case "info":
        Console.WriteLine($"arc:   {arc}");
        Console.WriteLine($"oodle: {oodlePath}");
        Console.WriteLine($"files: {archive.FileCount}, packs: {archive.PackNames.Count}, packs found in data.trpfs by FNV-1a 64: {archive.ResolvablePacks()}");
        foreach (var p in archive.PackNames.Take(8)) Console.WriteLine("  " + p);
        break;

    case "packs":
        foreach (var p in archive.PackNames.Where(p => p.Contains(rest[1], StringComparison.OrdinalIgnoreCase)))
            Console.WriteLine(p);
        break;

    case "has": // which of these paths exist (hashed with FNV-1a 64)
        foreach (var path in rest.Skip(1))
            Console.WriteLine($"{(archive.Contains(path) ? "yes" : " - ")}  {path}  {(archive.Contains(path) ? "(pack " + archive.PackOf(TrinityArchive.Hash(path)) + ")" : "")}");
        break;

    case "scan": // every pokemon/data/pmNNNN/pmNNNN_FF_VV/pmNNNN_FF_VV.trmdl that exists
    {
        int found = 0;
        for (int n = 0; n <= 1200; n++)
            for (int f = 0; f < 64; f++)
                for (int v = 0; v < 4; v++)
                {
                    string id = $"pm{n:0000}_{f:00}_{v:00}";
                    string path = $"{(archive.Contains("ik_pokemon/catalog/catalog/poke_resource_table.trpmcatalog") ? "ik_pokemon" : "pokemon")}/data/pm{n:0000}/{id}/{id}.trmdl";
                    if (!archive.Contains(path)) continue;
                    Console.WriteLine(id);
                    found++;
                }
        Console.Error.WriteLine($"{found} models");
        break;
    }

    case "unnamed": // files in the archive that a hash list doesn't name
    {
        var known = new HashSet<ulong>();
        foreach (var line in File.ReadLines(rest[1]))
            if (line.Length > 18 && ulong.TryParse(line.AsSpan(2, 16), System.Globalization.NumberStyles.HexNumber, null, out ulong h)) known.Add(h);
        var packs = new Dictionary<string, int>();
        int unnamed = 0;
        foreach (ulong h in archive.AllFileHashes())
        {
            if (known.Contains(h)) continue;
            unnamed++;
            string pack = archive.PackOf(h);
            packs[pack] = packs.TryGetValue(pack, out int c) ? c + 1 : 1;
        }
        Console.WriteLine($"{known.Count} names in list, {archive.FileCount} files in archive, {unnamed} unnamed");
        foreach (var kv in packs.OrderByDescending(kv => kv.Value).Take(15)) Console.WriteLine($"  {kv.Value,6}  {kv.Key}");
        break;
    }

    case "facial": // facial <dex> [form] [gender]: the animation controller's face layers, look-at and state flags
    {
        var entry = FindEntry(SvCatalog.Open(archive.Read), archive, rest);
        if (entry == null) { Console.Error.WriteLine("no model"); return 1; }
        string folder = entry.DataRoot + entry.Folder;
        string modelName = Path.GetFileNameWithoutExtension(entry.ModelPath);
        var controller = SvAnimController.Read(modelName, file => archive.Read(folder + file));
        Console.WriteLine($"{modelName}: {controller.Faces.Count} face layers, {controller.ClipFlags.Count} body clips with states");
        foreach (var face in controller.Faces)
        {
            Console.WriteLine($"  {face.Name}: clip {face.Clip}, parameter {face.Parameter ?? "-"}, trigger {face.Trigger ?? "-"}");
            foreach (var p in face.Poses) Console.WriteLine($"    {face.Parameter} = {p.Value}: {p.Name} at t {p.Time:0.###}");
            if (face.Blink.Count > 0) Console.WriteLine("    blink: " + string.Join(" -> ", face.Blink.Select(b => $"{b.From:0.##}..{b.To:0.##} x{b.Speed:0.#}")));
        }
        if (controller.LookAt is SvAnimController.LookAtInfo look)
        {
            Console.WriteLine($"  look-at: fade angle {look.MaxAngle} deg, {look.Bones.Count} bones, {look.Eyes.Count} eyes");
            foreach (var b in look.Bones) Console.WriteLine($"    bone {b.Name,-10} yaw {b.YawLeft}/{b.YawRight} pitch {b.Up}/{b.Down} smooth {b.Smooth}");
            foreach (var e in look.Eyes)
                Console.WriteLine($"    eye {e.Material,-8} on {e.Bone} mesh {e.Mesh} yaw {e.YawLeft}/{e.YawRight} pitch {e.Up}/{e.Down} smooth {e.Smooth} offset ({string.Join(", ", e.Offset.Select(v => v.ToString("0.###")))}) uv left ({e.Map[0]:0.###}, {e.Map[1]:0.###}) up ({e.Map[3]:0.###}, {e.Map[4]:0.###}) right ({e.Map[6]:0.###}, {e.Map[7]:0.###}) tracks {string.Join(" ", e.Tracks)}");
        }
        foreach (var kv in controller.ClipFlags.OrderBy(k => k.Key, StringComparer.Ordinal))
            Console.WriteLine($"  {kv.Key,-36} {string.Join(" ", kv.Value)}");
        break;
    }

    case "states": // states <dex> [form] [gender] | states <folder/> <model>: the body's state machine (how the game chains the clips)
    {
        string folder, modelName;
        if (rest.Count > 2 && rest[1].Contains('/'))
        {
            // A person's motion folder (chara/motion_pc/base/ p0: its p0_base.tracs).
            folder = rest[1].EndsWith("/") ? rest[1] : rest[1] + "/";
            modelName = rest[2];
        }
        else
        {
            var entry = FindEntry(SvCatalog.Open(archive.Read), archive, rest);
            if (entry == null) { Console.Error.WriteLine("no model"); return 1; }
            folder = entry.DataRoot + entry.Folder;
            modelName = Path.GetFileNameWithoutExtension(entry.ModelPath);
        }
        var controller = SvAnimController.Read(modelName, file => archive.Read(folder + file));
        if (controller.Body == null) { Console.Error.WriteLine("no body machine"); return 1; }
        static string Kind(uint type) => type switch { 1 => "entry", 2 => "exit", 3 => "any", 4 => "top", _ => "" };
        static string Func(uint f) => f switch { 0 => "", 1 => ">", 2 => "<", 3 => "!=", 4 => "==", 5 => ">=", 6 => "<=", _ => "f" + f };
        void Print(SvAnimController.State s, int depth)
        {
            string pad = new string(' ', depth * 2);
            string head = s.Clip != null ? $"{s.Leaf}  clip {s.Clip} x{s.Speed:0.##}" : $"{s.Leaf} {Kind(s.Type)}";
            if (s.Flags.Count > 0) head += "  [" + string.Join(" ", s.Flags) + "]";
            if (!string.IsNullOrEmpty(s.Tag)) head += "  tag " + s.Tag;
            Console.WriteLine(pad + head);
            foreach (var t in s.Transitions)
            {
                string conds = string.Join(" & ", t.Conditions.Select(c => c.func == 0 && c.value == 0 ? c.name : $"{c.name} {Func(c.func)} {c.value}"));
                string target = t.Path.StartsWith(s.Path.Substring(0, Math.Max(0, s.Path.LastIndexOf('/') + 1))) ? t.Path.Substring(s.Path.LastIndexOf('/') + 1) : t.Path;
                Console.WriteLine($"{pad}  -> {target}{(t.HasExitTime ? $" at {t.ExitTime:0.##}" : "")} blend {t.Duration:0.##}{(t.Offset != 0 ? $" offset {t.Offset:0.##}" : "")}{(t.CanInterrupt ? " interruptible" : "")}{(conds.Length > 0 ? " when " + conds : "")}{(t.Type != 0 ? " type " + t.Type : "")}");
            }
            foreach (var c in s.Children) Print(c, depth + 1);
        }
        Print(controller.Body, 0);
        break;
    }

    case "extract": // extract <path> <output file>
    {
        var data = archive.Read(rest[1]);
        if (data == null) { Console.Error.WriteLine("not found: " + rest[1]); return 1; }
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(rest[2])));
        File.WriteAllBytes(rest[2], data);
        Console.WriteLine($"{data.Length} bytes -> {rest[2]}");
        break;
    }

    case "extract-many": // extract-many <list file of archive paths> <output dir>: each file under its own name
    {
        Directory.CreateDirectory(rest[2]);
        int n = 0;
        foreach (var path in File.ReadAllLines(rest[1]).Where(l => l.Trim().Length > 0))
        {
            var data = archive.Read(path.Trim());
            if (data == null) continue;
            File.WriteAllBytes(Path.Combine(rest[2], Path.GetFileName(path.Trim())), data);
            n++;
        }
        Console.WriteLine($"{n} files -> {rest[2]}");
        break;
    }

    case "catalog": // catalog [species...]: the game's species -> model table (pokemon/catalog/.../poke_resource_table.trpmcatalog)
    {
        var cat = FbTable.Root(archive.Read(SvCatalog.Layouts.Select(l => l.Catalog).First(archive.Contains)));
        var entries = cat.Vector(1);
        var wanted = new HashSet<int>(rest.Skip(1).Select(int.Parse));
        Console.Error.WriteLine($"{entries.Length} catalog entries");
        for (int i = 0; i < entries.Length; i++)
        {
            var e = entries.Table(i);
            var sp = e.Table(0);
            int species = sp.U16(0), form = sp.U16(1), gender = sp.U8(2);
            if (wanted.Count > 0 && !wanted.Contains(species)) continue;
            Console.WriteLine($"#{species:0000} form {form} gender {gender}: {e.String(1)}  ({e.Vector(4).Length} anim sets)");
            if (wanted.Count > 0)
            {
                var anims = e.Vector(4); for (int k = 0; k < anims.Length; k++) Console.WriteLine($"     anim [{anims.Table(k).I16(0)}] {anims.Table(k).String(1)}");
                var locs = e.Vector(5); for (int k = 0; k < locs.Length; k++) Console.WriteLine($"     locator [{locs.Table(k).I16(0)}/{locs.Table(k).U8(1)}] {locs.Table(k).String(2)}");
                Console.WriteLine($"     material table {e.String(2)}, config {e.String(3)}, icon {e.String(6)}");
            }
        }
        break;
    }

    case "mmt": // mmt [catalog species...] [--values]: material tables (.trmmt) with switches: sets, switches, targets, key frames; --values: each track's RGBA per frame (SvMaterialSwitch, research)
    {
        var catalog = SvCatalog.Open(archive.Read);
        bool showValues = rest.Contains("--values");
        var wanted = new HashSet<int>(rest.Skip(1).Where(a => !a.StartsWith("--")).Select(int.Parse));
        var byTable = new Dictionary<string, List<SvCatalog.Entry>>();
        foreach (var e in catalog.Entries)
        {
            if (wanted.Count > 0 && !wanted.Contains(e.Species)) continue;
            if (string.IsNullOrEmpty(e.MaterialTablePath)) continue;
            string key = e.ModelPath + "|" + e.MaterialTablePath;
            if (!byTable.TryGetValue(key, out var list)) byTable[key] = list = new List<SvCatalog.Entry>();
            list.Add(e);
        }
        int withSwitches = 0;
        foreach (var kv in byTable.OrderBy(k => k.Value[0].Species))
        {
            var entries = kv.Value;
            var data = archive.Read(catalog.DataRoot + entries[0].MaterialTablePath);
            if (data == null) { if (wanted.Count > 0) Console.WriteLine($"{entries[0].MaterialTablePath}: missing"); continue; }
            var sets = SvMaterialSwitch.Read(data, out string error);
            if (error != null) { Console.WriteLine($"{entries[0].MaterialTablePath}: {error}"); continue; }
            if (!sets.Any(s => s.Switches.Count > 0) && wanted.Count == 0) continue;
            withSwitches++;
            string forms = string.Join(" ", entries.Select(e => $"{e.Species}_{e.Form}_{e.Gender}"));
            Console.WriteLine($"{entries[0].MaterialTablePath}  model {entries[0].ModelPath}  entries: {forms}");
            foreach (var s in sets)
            {
                Console.WriteLine($"  set {s.Name}: trmtr [{string.Join(", ", s.MaterialFiles)}], meshes [{string.Join(", ", s.Meshes)}]");
                foreach (var sw in s.Switches)
                {
                    var times = new SortedSet<float>();
                    foreach (var t in sw.Tracks) foreach (var k in new[] { t.R, t.G, t.B, t.A }) if (k != null) foreach (var x in k.Times) times.Add(x);
                    var targetSet = new HashSet<(string, string, string)>(sw.Targets);
                    int matched = sw.Tracks.Count(t => targetSet.Contains((t.Mesh, t.Material, t.Parameter)));
                    Console.WriteLine($"    switch {sw.Name}: f3 {sw.Field3} f5 {sw.Field5} f6 {sw.Field6}, {sw.Targets.Count} targets, {sw.Tracks.Count} tracks ({matched} match a target), key times [{string.Join(",", times)}]");
                    Console.WriteLine($"      params: {string.Join(", ", sw.Targets.Select(t => t.Item2 + "." + t.Item3).Distinct())}");
                    // which frames reproduce the .trmtr's own values (the model as converted before switches)?
                    try
                    {
                        var e0 = entries[0];
                        string folder = catalog.DataRoot + e0.Folder;
                        var model = TrinityModelReader.Read(e0.ModelPath.Substring(e0.Folder.Length), f => archive.Read(folder + f), shiny: s.Name.StartsWith("rare"));
                        var matches = new List<string>();
                        foreach (var f in times)
                        {
                            int same = 0, total = 0;
                            foreach (var t in sw.Tracks)
                            {
                                var mat = model.Materials.Find(m => m.Name == t.Material);
                                if (mat == null || !mat.Colors.TryGetValue(t.Parameter, out var c)) continue;
                                total++;
                                var ch = new[] { t.R, t.G, t.B, t.A }; var cv = new[] { c.X, c.Y, c.Z, c.W };
                                bool ok = true;
                                for (int k = 0; k < 4; k++) if (SvMaterialSwitch.Sample(ch[k], f) is float v && Math.Abs(v - cv[k]) > 1e-4f) ok = false;
                                if (ok) same++;
                            }
                            if (total > 0 && same == total) matches.Add(f.ToString());
                            else if (wanted.Count > 0) matches.Add($"({f}:{same}/{total})");
                        }
                        Console.WriteLine($"      frames equal to the .trmtr values: [{string.Join(",", matches)}]");
                    }
                    catch (Exception ex) { Console.WriteLine("      (model unreadable: " + ex.Message + ")"); }
                    // the same material + parameter keyed differently on two meshes?
                    foreach (var g in sw.Tracks.GroupBy(t => (t.Material, t.Parameter)).Where(g => g.Count() > 1))
                    {
                        string Sig(MaterialTrackData t) => string.Join(";", new[] { t.R, t.G, t.B, t.A }.Select(k => k == null ? "-" : string.Join(",", k.Values)));
                        bool same = g.Select(Sig).Distinct().Count() == 1;
                        Console.WriteLine($"      {g.Key.Material}.{g.Key.Parameter} on {g.Count()} meshes: {(same ? "same values" : "DIFFERENT values")}");
                    }
                    if (!showValues) continue;
                    foreach (var t in sw.Tracks)
                    {
                        Console.WriteLine($"      {t.Mesh} {t.Material}.{t.Parameter}:");
                        foreach (var f in times)
                            Console.WriteLine($"        {f,5}: " + string.Join(" ", new[] { t.R, t.G, t.B, t.A }.Select(k => SvMaterialSwitch.Sample(k, f) is float v ? v.ToString("0.###") : "-")));
                    }
                }
            }
        }
        Console.Error.WriteLine($"{byTable.Count} model+table pairs, {withSwitches} with switches");
        break;
    }

    case "personal": // personal [national]: every species/form of the game's personal table (raw fields for research), tab-separated
    {
        var entries = FbTable.Root(archive.Read(SvPersonal.Path)).Vector(0);
        var catalog = SvCatalog.Open(archive.Read);
        var models = new HashSet<(int, int)>(catalog.Entries.Select(c => (c.Species, c.Form)));
        Console.WriteLine("national	form	internal	present	model	stats	field:u8/u16 for f3..f32");
        for (int i = 0; i < entries.Length; i++)
        {
            var e = entries.Table(i);
            int p = e.InlineStruct(0);
            if (p == 0) continue;
            var b = e.Buffer;
            int index = BitConverter.ToUInt16(b, p), form = BitConverter.ToUInt16(b, p + 2), national = BitConverter.ToUInt16(b, p + 4);
            if (rest.Count > 1 && rest[1] != national.ToString()) continue;
            if (rest.Count > 1) // personal <national>: each field's position and its first 8 bytes
                for (int f = 0; f < 40; f++)
                    if (e.FieldPosition(f) is int fp && fp != 0)
                        Console.WriteLine($"  form {form} field {f} @ {fp}: {BitConverter.ToString(b, fp, Math.Min(8, b.Length - fp))}");
            int s = e.FieldPosition(22);
            string stats = s == 0 ? "-" : string.Join("/", Enumerable.Range(0, 6).Select(k => b[s + k]));
            string raw = string.Join(" ", Enumerable.Range(3, 30).Select(f => e.FieldPosition(f) == 0 ? $"{f}:-" : $"{f}:{e.U8(f)}/{e.U16(f)}"));
            Console.WriteLine($"{national}	{form}	{index}	{(e.Bool(1) ? 1 : 0)}	{(models.Contains((index, form)) ? 1 : 0)}	{stats}	{raw}");
        }
        break;
    }

    case "model": // model <national dex> [form] [gender] [--shiny]: load and summarize a Pokemon model
    {
        var model = LoadModel(archive, rest);
        Console.WriteLine($"model {model.Name}: {model.Nodes.Count} nodes ({model.Nodes.Count(n => n.SkinIndex >= 0)} skinned), {model.Meshes.Count} meshes, {model.Materials.Count} materials");
        foreach (var m in model.Meshes)
            Console.WriteLine($"  mesh {m.Name}: {m.Positions?.Length} verts, normals {m.Normals != null}, tangents {m.Tangents != null}, uv layers {m.TexCoords.Count}, colors {m.Colors != null}, skin {m.Joints != null}, " +
                string.Join(", ", m.SubMeshes.Select(sm => $"{sm.Material}:{sm.Indices.Length / 3} tris")));
        foreach (var mat in model.Materials)
        {
            Console.WriteLine($"  material {mat.Name} [{mat.Shader}] " + string.Join(" ", mat.Textures.Select(t => $"{t.Key}={t.Value}")));
            if (rest.Contains("--params"))
            {
                foreach (var o2 in mat.ShaderOptions) Console.WriteLine($"      option {o2.Key} = {o2.Value}");
                foreach (var c in mat.Colors) Console.WriteLine($"      color  {c.Key} = ({c.Value.X:0.###}, {c.Value.Y:0.###}, {c.Value.Z:0.###}, {c.Value.W:0.###})");
                foreach (var f2 in mat.Floats) Console.WriteLine($"      float  {f2.Key} = {f2.Value:0.###}");
            }
        }
        var root = model.Nodes.Count > 0 ? model.Nodes[0] : null;
        var allPos = model.Meshes.Where(m => m.Positions != null).SelectMany(m => m.Positions).ToList();
        if (allPos.Count > 0)
            Console.WriteLine($"  bounds: min ({allPos.Min(p => p.X):0.###}, {allPos.Min(p => p.Y):0.###}, {allPos.Min(p => p.Z):0.###}) max ({allPos.Max(p => p.X):0.###}, {allPos.Max(p => p.Y):0.###}, {allPos.Max(p => p.Z):0.###})");
        break;
    }

    case "glb": // glb <dex> [form] [gender] [--shiny] [--lods] [--no-anims] [--no-ssc] [--no-sidecar] [--hashes <list>] [--schemas <dir>] --out <file.glb>
    {
        int o = rest.IndexOf("--out");
        string outFile = Path.GetFullPath(o >= 0 ? rest[o + 1] : "model.glb");
        var catalog = SvCatalog.Open(archive.Read);
        var entry = FindEntry(catalog, archive, rest);
        var model = LoadModelFrom(archive, rest, out string folder);
        string dir = folder;
        Func<string, byte[]> read = file => archive.Read(dir + file);
        if (!rest.Contains("--no-anims")) LoadClips(archive, model, dir, rest);
        if (!rest.Contains("--no-ssc")) Console.Error.WriteLine($"scale compensation: {ScaleCompensation.Apply(model)} helper nodes");
        var folderFiles = FolderFiles(rest, folder);

        // Textures: plain maps decoded, layered materials (eyes, flames...) baked to color/emission;
        // everything else the materials, icons or folder hold kept as unreferenced images.
        var baked = SvMaterialBaker.Bake(model, read, unfoldAll: true);
        var extraNames = new List<string>();
        foreach (var mtr in new[] { "", "_rare", "_edit" }.Select(x => model.Name + x + ".trmtr"))
        {
            var data = read(mtr);
            if (data == null) continue;
            var mats = FbTable.Root(data).Vector(1);
            for (int i = 0; i < mats.Length; i++) { var tx = mats.Table(i).Vector(2); for (int k = 0; k < tx.Length; k++) extraNames.Add(tx.Table(k).String(1)); }
        }
        extraNames.Add(Path.GetFileName(entry.IconPath));
        extraNames.Add(Path.GetFileNameWithoutExtension(entry.IconPath) + "_big.bntx");
        if (folderFiles != null) extraNames.AddRange(folderFiles.Where(f => f.EndsWith(".bntx")));
        var extra = SvMaterialBaker.ExtraTextures(extraNames, read, baked);

        int dump = rest.IndexOf("--dump-textures");
        if (dump >= 0)
        {
            Directory.CreateDirectory(rest[dump + 1]);
            foreach (var kv in baked.Textures.Concat(extra)) File.WriteAllBytes(Path.Combine(rest[dump + 1], kv.Key.Replace(".bntx", ".png").Replace('/', '_')), kv.Value);
            foreach (var kv in baked.Mappings) Console.WriteLine($"  {kv.Key}: color={kv.Value.BaseColorTexture} emission={kv.Value.EmissiveTexture} unlit={kv.Value.Unlit}");
        }
        var glb = GlbWriter.Write(model, baked.Textures, m => baked.Mappings[m.Name], extra);
        Directory.CreateDirectory(Path.GetDirectoryName(outFile));
        File.WriteAllBytes(outFile, glb);
        Console.WriteLine($"{glb.Length} bytes -> {outFile}  ({extra.Count} extra images)");

        // Lower-detail meshes, only on request: same skeleton and materials, no clips.
        if (rest.Contains("--lods"))
        {
            int lods = TrinityModelReader.LodCount(archive.Read(entry.DataRoot + entry.ModelPath));
            for (int lod = 1; lod < lods; lod++)
            {
                var lodModel = TrinityModelReader.Read(Path.GetFileName(entry.ModelPath), read, shiny: rest.Contains("--shiny"), lod: lod, locatorFiles: entry.LocatorFiles());
                var lodBaked = SvMaterialBaker.Bake(lodModel, read);
                string lodFile = Path.Combine(Path.GetDirectoryName(outFile), Path.GetFileNameWithoutExtension(outFile) + $"_lod{lod}.glb");
                var lodGlb = GlbWriter.Write(lodModel, lodBaked.Textures, m => lodBaked.Mappings[m.Name]);
                File.WriteAllBytes(lodFile, lodGlb);
                Console.WriteLine($"{lodGlb.Length} bytes -> {lodFile}");
            }
        }

        // Sidecar: what glTF can't hold.
        if (!rest.Contains("--no-sidecar"))
        {
            var schemas = new SchemaCache(rest);
            string json = SvSidecar.Build(entry, catalog.Game, read, schemas.Get, folderFiles);
            string sidecar = Path.ChangeExtension(outFile, ".json");
            File.WriteAllText(sidecar, json);
            Console.WriteLine($"{json.Length} chars -> {sidecar}");
        }
        break;
    }

    case "locators": // locators <national dex>: every effect-locator node (name, local parent, effect_node bone, transform)
    {
        var catalog = SvCatalog.Open(archive.Read);
        var entry = FindEntry(catalog, archive, rest);
        foreach (var file in entry.LocatorFiles())
        {
            var data = archive.Read(entry.DataRoot + entry.Folder + file);
            Console.WriteLine($"{file}: {(data == null ? "missing" : "")}");
            if (data == null) continue;
            var nodes = FbTable.Root(data).Vector(1);
            for (int i = 0; i < nodes.Length; i++)
            {
                var n = nodes.Table(i);
                var t = n.Table(1);
                int p = t.InlineStruct(2);
                string pos = p == 0 ? "-" : $"{BitConverter.ToSingle(data, p):0.###} {BitConverter.ToSingle(data, p + 4):0.###} {BitConverter.ToSingle(data, p + 8):0.###}";
                Console.WriteLine($"  {i,2} {n.String(0),-22} parent {n.I32(4, -1),2}  effect_node {n.String(6) ?? "-",-20} pos {pos}");
            }
        }
        break;
    }
    case "bones": // bones <national dex> [names...]: stored bone matrices vs. our computed bind pose
    {
        var catalog = SvCatalog.Open(archive.Read);
        var entry = FindEntry(catalog, archive, rest);
        string folder = entry.DataRoot + entry.Folder;
        var mdl = FbTable.Root(archive.Read(entry.DataRoot + entry.ModelPath));
        var skl = FbTable.Root(archive.Read(folder + mdl.Table(2).String(0)));
        var nodes = skl.Vector(1);
        var bones = skl.Vector(2);
        Console.WriteLine($"{nodes.Length} nodes, {bones.Length} bones, rig_offset {skl.U32(4)}");
        // Check: our bind pose (rest transforms, Euler XYZ) inverted vs. the stored inverse bind matrices.
        var model = LoadModel(archive, rest.Take(2).ToList());
        var world = new System.Numerics.Matrix4x4[model.Nodes.Count];
        for (int i = 0; i < model.Nodes.Count; i++)
        {
            var nd = model.Nodes[i];
            var local = System.Numerics.Matrix4x4.CreateScale(nd.Scale) * System.Numerics.Matrix4x4.CreateFromQuaternion(nd.Rotation) * System.Numerics.Matrix4x4.CreateTranslation(nd.Translation);
            world[i] = nd.Parent >= 0 ? local * world[nd.Parent] : local; // parents come first in the node list
        }
        float worst = 0; string worstName = null;
        for (int i = 0; i < model.Nodes.Count; i++)
        {
            int rig = model.Nodes[i].SkinIndex;
            if (rig < 0 || rig >= bones.Length) continue;
            System.Numerics.Matrix4x4.Invert(world[i], out var ours);
            var mt = bones.Table(rig).Table(2);
            var b = mt.Buffer;
            float[] stored = new float[12];
            for (int c = 0; c < 4; c++) { int p = mt.InlineStruct(c); for (int k = 0; k < 3; k++) stored[c * 3 + k] = p == 0 ? 0 : BitConverter.ToSingle(b, p + 4 * k); }
            // stored columns x,y,z,w = rows 1..4 of a row-vector matrix (rotation rows + translation row)
            float[] mine = { ours.M11, ours.M12, ours.M13, ours.M21, ours.M22, ours.M23, ours.M31, ours.M32, ours.M33, ours.M41, ours.M42, ours.M43 };
            float diff = 0;
            for (int k = 0; k < 12; k++) diff = Math.Max(diff, Math.Abs(mine[k] - stored[k]));
            if (diff > worst) { worst = diff; worstName = model.Nodes[i].Name; }
        }
        Console.WriteLine($"bind pose check: largest difference {worst:0.######} ({worstName})");
        var filter = rest.Skip(2).ToList();
        for (int i = 0; i < nodes.Length; i++)
        {
            var n = nodes.Table(i);
            string name = n.String(0);
            int rig = n.I32(5, -1), parent = n.I32(4, -1);
            if (filter.Count > 0 && !filter.Any(f => name.Contains(f))) continue;
            string m = "";
            if (rig >= 0 && rig < bones.Length)
            {
                var mt = bones.Table(rig).Table(2);
                var b = mt.Buffer;
                for (int c = 0; c < 4; c++)
                {
                    int p = mt.InlineStruct(c);
                    m += p == 0 ? " [-]" : $" [{BitConverter.ToSingle(b, p):0.###} {BitConverter.ToSingle(b, p + 4):0.###} {BitConverter.ToSingle(b, p + 8):0.###}]";
                }
            }
            Console.WriteLine($"{i,3} {name,-28} parent {parent,3} rig {rig,3}{m}");
        }
        break;
    }

    case "camera": // camera <.trcma path in the archive> [--every N]: a camera animation's tracks (Terastal cinematic cuts)
    {
        var data = archive.Read(rest[1]);
        if (data == null) { Console.Error.WriteLine("not found: " + rest[1]); return 1; }
        var cam = TrinityAnimationReader.ReadCamera(data);
        int ev = rest.IndexOf("--every");
        int every = ev >= 0 ? int.Parse(rest[ev + 1]) : 10;
        Console.WriteLine($"{rest[1]}: '{cam.Name}' {cam.FrameCount} frames at {cam.FramesPerSecond} fps");
        string K<T>(string label, Keys<T> k) => k == null ? $"  {label}: -" : $"  {label}: {k.Values.Length} keys";
        Console.WriteLine(K("translation", cam.Translation) + K("rotation", cam.Rotation) + K("fov", cam.Fov) + K("clip", cam.ClipStart) + K("unk2", cam.Unknown2) + K("unk3", cam.Unknown3) + K("unk4", cam.Unknown4));
        T At<T>(Keys<T> k, float f) { if (k == null) return default; int i = 0; while (i + 1 < k.Times.Length && k.Times[i + 1] <= f) i++; return k.Values[i]; }
        for (int f = 0; f <= cam.FrameCount; f += every)
        {
            var q = At(cam.Rotation, f);
            var e = q == default ? System.Numerics.Vector3.Zero : QuatToEuler(q);
            Console.WriteLine($"  {f,4}  pos {At(cam.Translation, f)}  rot(deg xyz) ({e.X:0.0}, {e.Y:0.0}, {e.Z:0.0})  fov {At(cam.Fov, f):0.###}  unk2 {At(cam.Unknown2, f)}  unk3 {At(cam.Unknown3, f)}  unk4 {At(cam.Unknown4, f):0.###}");
        }
        break;
    }

    case "translate": // translate <dir with NV program .txt files> [--out <dir>]: each to HLSL (NvToHlsl); counts what isn't supported
    {
        int o2 = rest.IndexOf("--out");
        string outDir = o2 >= 0 ? Path.GetFullPath(rest[o2 + 1]) : null;
        if (outDir != null) Directory.CreateDirectory(outDir);
        var problems = new Dictionary<string, int>();
        int ok = 0, total = 0;
        foreach (var f in Directory.GetFiles(rest[1], "*.txt"))
        {
            total++;
            try
            {
                var r = NvToHlsl.Translate(File.ReadAllText(f), "Sv_" + Path.GetFileNameWithoutExtension(f).Replace('.', '_'));
                ok++;
                if (outDir != null) File.WriteAllText(Path.Combine(outDir, Path.GetFileNameWithoutExtension(f) + ".hlsl"), r.Code);
            }
            catch (NotSupportedException e) { problems[e.Message] = problems.TryGetValue(e.Message, out int n) ? n + 1 : 1; }
        }
        Console.WriteLine($"{ok}/{total} translated");
        foreach (var kv in problems.OrderByDescending(x => x.Value).Take(30)) Console.WriteLine($"  {kv.Value}  {kv.Key}");
        break;
    }

    case "svroles": // svroles <dir of translated .shader files> [keys... | @list file] [--trace]: each program's texture roles (SvTextureRoles), tab-separated; --trace prints each lane's sources
    {
        bool trace = rest.Contains("--trace");
        var keys = rest.Skip(2).Where(k => k != "--trace").SelectMany(k => k.StartsWith("@") ? File.ReadAllLines(k.Substring(1)) : new[] { k }).Where(k => k.Trim().Length > 0).Select(k => k.Trim()).ToList();
        if (keys.Count == 0) keys = Directory.GetFiles(rest[1], "*.shader").Select(Path.GetFileNameWithoutExtension).ToList();
        foreach (var key in keys)
        {
            string path = Path.Combine(rest[1], key + ".shader");
            if (!File.Exists(path)) { Console.WriteLine($"{key}	missing"); continue; }
            var f = SvTextureRoles.FragmentFunction(File.ReadAllText(path));
            Console.WriteLine($"{key}	{(f == null ? "no fragment" : SvTextureRoles.Analyse(f, trace ? Console.Out : null).ToString())}");
        }
        break;
    }

    case "shaderabi": // shaderabi <list file of .ptcl archive paths>: which slot each named input / sampler / uniform block takes, over every SV-custom variation
    {
        var seen = new SortedDictionary<string, SortedDictionary<int, int>>();
        string[] kinds = { "in", "out", "sampler", "block", "storage" };
        foreach (var path in File.ReadLines(rest[1]))
        {
            var data = archive.Read(path.Trim());
            if (data == null) continue;
            VfxbFile file;
            try { file = VfxbFile.Read(data); } catch { continue; }
            var done = new HashSet<int>();
            void Walk(IEnumerable<VfxbEmitter> list)
            {
                foreach (var e in list)
                {
                    if (e.CustomShaderIndex == 1 && done.Add(e.ShaderIndex) && file.Reflection(e.ShaderIndex) is VfxbShaderReflection r)
                        foreach (var (stage, kindsOf) in new[] { ("vs", r.Vertex), ("fs", r.Fragment) })
                            for (int i = 0; i < 5; i++)
                                foreach (var (name, slot) in kindsOf[i])
                                {
                                    string key = $"{stage} {kinds[i]} {name}";
                                    if (!seen.TryGetValue(key, out var slots)) seen[key] = slots = new SortedDictionary<int, int>();
                                    slots[slot] = slots.TryGetValue(slot, out int n) ? n + 1 : 1;
                                }
                    Walk(e.Children);
                }
            }
            foreach (var set in file.Sets) Walk(set.Emitters);
        }
        foreach (var kv in seen) Console.WriteLine($"{kv.Key}: " + string.Join(" ", kv.Value.Select(x => $"{x.Key}x{x.Value}")));
        break;
    }

    case "vprog": // vprog <.ptcl path> <variation> [frag]: one shader variation's compiled vertex (or fragment) program as NV text (research, z54)
    {
        var file = VfxbFile.Read(archive.Read(rest[1]) ?? throw new FileNotFoundException(rest[1]));
        int variation = int.Parse(rest[2]);
        Console.WriteLine(rest.Contains("frag") ? file.FragmentProgram(variation) : file.VertexProgram(variation));
        break;
    }

    case "programs": // programs <list file of .ptcl archive paths> --out <dir>: SV-custom emitters' fragment programs grouped by text
    {
        int o = rest.IndexOf("--out");
        string outDir = Path.GetFullPath(rest[o + 1]);
        Directory.CreateDirectory(outDir);
        var groups = new Dictionary<string, (string sample, List<string> users)>();
        foreach (var path in File.ReadLines(rest[1]))
        {
            var data = archive.Read(path.Trim());
            if (data == null) continue;
            VfxbFile file;
            try { file = VfxbFile.Read(data); } catch { continue; }
            void Walk(IEnumerable<VfxbEmitter> list)
            {
                foreach (var e in list)
                {
                    // (z73) PROGRAMS_CUSTOM=2: shader set 2's emitters instead (the solid lit cores: Hyper Beam's, Tera Blast's beam)
                    if (e.CustomShaderIndex == (Environment.GetEnvironmentVariable("PROGRAMS_CUSTOM") == "2" ? 2 : 1) && file.FragmentProgram(e.ShaderIndex) is string fp)
                    {
                        string key = Convert.ToHexString(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.ASCII.GetBytes(fp)))[..10];
                        if (!groups.TryGetValue(key, out var g)) groups[key] = g = (fp, new List<string>());
                        g.users.Add(Path.GetFileNameWithoutExtension(path) + "/" + e.Name);
                        // Each vertex program paired with it (they decide what its inputs hold), once per distinct text.
                        if (file.VertexProgram(e.ShaderIndex) is string vp)
                        {
                            string vk = Convert.ToHexString(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.ASCII.GetBytes(vp)))[..10];
                            string vpath = Path.Combine(outDir, key + ".vp." + vk + ".txt");
                            if (!File.Exists(vpath)) File.WriteAllText(vpath, vp);
                            if (file.Reflection(e.ShaderIndex) is VfxbShaderReflection refl)
                            {
                                string[] kinds = { "in", "out", "sampler", "block", "storage" };
                                var lines = new List<string>();
                                foreach (var (stage, kindList) in new[] { ("vs", refl.Vertex), ("fs", refl.Fragment) })
                                    for (int i = 0; i < 5; i++) foreach (var (n, slot) in kindList[i]) lines.Add($"{stage} {kinds[i]} {n} {slot}");
                                File.WriteAllLines(Path.ChangeExtension(vpath, ".refl"), lines);
                            }
                        }
                    }
                    Walk(e.Children);
                }
            }
            foreach (var set in file.Sets) Walk(set.Emitters);
        }
        foreach (var kv in groups)
        {
            File.WriteAllText(Path.Combine(outDir, kv.Key + ".txt"), kv.Value.sample);
            File.WriteAllLines(Path.Combine(outDir, kv.Key + ".users"), kv.Value.users);
        }
        Console.WriteLine($"{groups.Count} distinct SV-custom fragment programs, {groups.Values.Sum(g => g.users.Count)} emitters -> {outDir}");
        break;
    }

    case "skeletons": // skeletons: every catalog model's segment-scale-compensate flags (trskl bones[].inherit_position)
    {
        var catalog = SvCatalog.Open(archive.Read);
        var values = new Dictionary<int, int>();
        int models = 0, mixed = 0, none = 0;
        foreach (var path in catalog.Entries.Select(e => e.ModelPath).Distinct())
        {
            var mdlData = archive.Read(catalog.DataRoot + path);
            if (mdlData == null) continue;
            string dir = catalog.DataRoot + path.Substring(0, path.LastIndexOf('/') + 1);
            var sklData = archive.Read(dir + FbTable.Root(mdlData).Table(2).String(0));
            if (sklData == null) continue;
            var bones = FbTable.Root(sklData).Vector(2);
            int on = 0, off = 0;
            for (int k = 0; k < bones.Length; k++)
            {
                int v = bones.Table(k).U8(0);
                values[v] = values.TryGetValue(v, out int c) ? c + 1 : 1;
                if (v != 0) on++; else off++;
            }
            models++;
            if (on > 0 && off > 0) { mixed++; if (mixed <= 20) Console.WriteLine($"mixed {path}: {on} on, {off} off"); }
            if (on == 0) { none++; if (none <= 20) Console.WriteLine($"all off {path} ({off} bones)"); }
        }
        Console.WriteLine($"{models} models: {models - mixed - none} all on, {mixed} mixed, {none} all off; values " +
            string.Join(", ", values.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}: {kv.Value} bones")));
        break;
    }

    case "materials": // materials <file.trmtr path in the archive>: dump every material in one material file
    {
        var tmp = new ModelData();
        var data = archive.Read(rest[1]) ?? throw new FileNotFoundException(rest[1]);
        var mtr = FbTable.Root(data);
        var mats = mtr.Vector(1);
        for (int i = 0; i < mats.Length; i++)
        {
            var m = mats.Table(i);
            Console.WriteLine($"material {m.String(0)}");
            var sh = m.Vector(1);
            for (int k = 0; k < sh.Length; k++)
            {
                Console.WriteLine($"  shader {sh.Table(k).String(0)}");
                var vals = sh.Table(k).Vector(1);
                for (int v = 0; v < vals.Length; v++) Console.WriteLine($"    {vals.Table(v).String(0)} = {vals.Table(v).String(1)}");
            }
            var tx = m.Vector(2);
            for (int k = 0; k < tx.Length; k++) Console.WriteLine($"  texture {tx.Table(k).String(0)} = {tx.Table(k).String(1)}");
            // (z54) the other named parameter lists: floats (4) and the int / enum lists (5, 6, 8+, research)
            var fl = m.Vector(4);
            for (int k = 0; k < fl.Length; k++) Console.WriteLine($"  float {fl.Table(k).String(0)} = {fl.Table(k).F32(1):0.###}");
            foreach (int vf in new[] { 5, 6, 8, 9, 10, 11, 12 })
            {
                FbVector vv;
                try { vv = m.Vector(vf); } catch (Exception) { continue; }
                for (int k = 0; k < vv.Length; k++)
                {
                    try { var t = vv.Table(k); Console.WriteLine($"  [{vf}] {t.String(0)} = {t.I32(1, -999)} / u {t.U32(1)}"); } catch (Exception) { }
                }
            }
            var c4 = m.Vector(7);
            for (int k = 0; k < c4.Length; k++)
            {
                var e = c4.Table(k); int p = e.InlineStruct(1); var b = e.Buffer;
                var col = p == 0 ? "-" : $"({BitConverter.ToSingle(b, p):0.###}, {BitConverter.ToSingle(b, p + 4):0.###}, {BitConverter.ToSingle(b, p + 8):0.###}, {BitConverter.ToSingle(b, p + 12):0.###})";
                if (col != "(0, 0, 0, 0)") Console.WriteLine($"  color {e.String(0)} = {col}");
            }
        }
        break;
    }

    case "events": // events <national dex> [--clip part]: every clip's notifies (cries, sounds, VFX triggers)
    {
        var model = LoadModelFrom(archive, rest, out string folder);
        LoadClips(archive, model, folder, rest);
        foreach (var anim in model.Animations)
        {
            Console.WriteLine($"{anim.Name}  ({anim.FrameCount} frames @ {anim.FramesPerSecond} fps{(anim.Loop ? ", loop" : "")})");
            foreach (var e in anim.Events.OrderBy(e => e.StartFrame))
                Console.WriteLine($"   frame {e.StartFrame,4}{(e.DurationFrames > 0 ? $"-{e.StartFrame + e.DurationFrames}" : ""),-6} {e.Type,-32} " +
                    string.Join("  ", e.Parameters.Where(p => p.Value.Length > 0).Select(p => $"{p.Key}={p.Value}")));
        }
        break;
    }

    case "dump": // dump --hashes <hashes_inside_fd.txt> --out <dir> [path prefix...]: every data table with a .bfbs schema next to
                 // it, decoded to JSON (<dir>/<path>.json) beside the raw files, and <dir>/index.json (path, schema root, sizes)
    {
        int h = rest.IndexOf("--hashes"), o = rest.IndexOf("--out");
        if (h < 0 || o < 0) { Console.Error.WriteLine("dump --hashes <list> --out <dir> [prefix...]"); return 1; }
        string outDir = Path.GetFullPath(rest[o + 1]);
        var prefixes = rest.Where((a, i) => i > 0 && i != h && i != h + 1 && i != o && i != o + 1).ToList();
        var names = File.ReadLines(rest[h + 1]).Select(l => l.Split(' ')).Where(p => p.Length >= 2).Select(p => p[1].Trim())
            .Where(n => prefixes.Count == 0 || prefixes.Any(n.StartsWith)).ToList();
        // Data files: the same path as a schema but another extension (mostly .bin).
        var byStem = names.GroupBy(n => n.Substring(0, n.Length - Path.GetExtension(n).Length)).ToDictionary(g => g.Key, g => g.ToList());
        var index = new List<object>();
        int schemas = 0, decoded = 0, failed = 0;
        long bytes = 0;
        foreach (var bfbsPath in names.Where(n => n.EndsWith(".bfbs", StringComparison.Ordinal)))
        {
            var bfbs = archive.Read(bfbsPath);
            if (bfbs == null) continue;
            schemas++;
            string stem = bfbsPath.Substring(0, bfbsPath.Length - 5);
            BfbsSchema schema;
            try { schema = new BfbsSchema(bfbs); }
            catch (Exception e) { Console.Error.WriteLine($"schema {bfbsPath}: {e.Message}"); failed++; continue; }
            void Save(string path, byte[] data)
            {
                string file = Path.Combine(outDir, path.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                File.WriteAllBytes(file, data);
                bytes += data.Length;
            }
            Save(bfbsPath, bfbs);
            foreach (var dataPath in byStem.TryGetValue(stem, out var siblings) ? siblings.Where(s => s != bfbsPath) : Enumerable.Empty<string>())
            {
                var data = archive.Read(dataPath);
                if (data == null) continue;
                Save(dataPath, data);
                string json;
                try { json = BfbsSchema.ToJson(schema.Decode(data)); }
                catch (Exception e) { Console.Error.WriteLine($"decode {dataPath}: {e.Message}"); failed++; continue; }
                Save(dataPath + ".json", System.Text.Encoding.UTF8.GetBytes(json));
                decoded++;
                index.Add(new Dictionary<string, object> { ["path"] = dataPath, ["schema"] = schema.RootName ?? "", ["bytes"] = (long)data.Length, ["json"] = (long)json.Length });
            }
            if (schemas % 500 == 0) Console.WriteLine($"  {schemas} schemas, {decoded} decoded...");
        }
        Directory.CreateDirectory(outDir);
        File.WriteAllText(Path.Combine(outDir, "index.json"), BfbsSchema.ToJson(index));
        Console.WriteLine($"{schemas} schemas, {decoded} files decoded, {failed} failed, {bytes / 1048576.0:0.0} MB -> {outDir}");
        break;
    }

    case "rootmotion": // rootmotion <national dex> [--clip part]: bones near the skeleton's top whose translation travels over a clip
    {
        var model = LoadModelFrom(archive, rest, out string folder);
        LoadClips(archive, model, folder, rest);
        int Depth(int i) { int d = 0; while (i >= 0 && model.Nodes[i].Parent >= 0) { i = model.Nodes[i].Parent; d++; } return d; }
        var depth = model.Nodes.Select((n, i) => (n.Name, d: Depth(i))).GroupBy(x => x.Name).ToDictionary(g => g.Key, g => g.First().d);
        foreach (var anim in model.Animations)
        {
            Console.WriteLine($"{anim.Name}  ({anim.FrameCount} frames, {anim.Duration:0.00} s){(anim.RootSpeed > 0 ? $", root motion {anim.RootSpeed:0.00}/s pinned" : "")}");
            foreach (var t in anim.Tracks.Where(t => t.Translation != null && t.Translation.Values.Length > 1 && depth.TryGetValue(t.Bone, out int d) && d <= 4))
            {
                var v = t.Translation.Values;
                var move = v[v.Length - 1] - v[0];
                float span = v.Max(p => (p - v[0]).Length());
                if (span < 0.01f) continue;
                Console.WriteLine($"   {t.Bone,-20} depth {depth[t.Bone]}  first {v[0]:0.000}  last {v[v.Length - 1]:0.000}  travel {move.Length():0.000}  max {span:0.000}");
            }
        }
        break;
    }

    case "chara": // chara <model path> <motion folder> [--clips <regex>] [--resource <name>, e.g. p0_base for an NPC playing the player's clips] --out <file.glb>: a person's skeleton + clips (the trainer's motions)
    {
        int o = rest.IndexOf("--out"), c = rest.IndexOf("--clips"), rs = rest.IndexOf("--resource");
        var pattern = c >= 0 ? new System.Text.RegularExpressions.Regex(rest[c + 1]) : null;
        var glb = SvExporter.ExportCharacter(archive.Read, rest[1], rest[2], n => pattern == null || pattern.IsMatch(n), out var names, rs >= 0 ? rest[rs + 1] : null);
        if (glb == null) { Console.Error.WriteLine("not found: " + rest[1]); return 1; }
        string outFile = Path.GetFullPath(o >= 0 ? rest[o + 1] : "chara.glb");
        File.WriteAllBytes(outFile, glb);
        Console.WriteLine($"{names.Count} clips, {glb.Length / 1024} KB -> {outFile}");
        foreach (var n in names) Console.WriteLine("  " + n);
        break;
    }
    case "person": // person <model path, e.g. chara/model_uq/tr0040_friend/tr0040_00.trmdl> --out <file.glb>: a person's body with its face's blend shapes (PokeSim's Scarlet/Violet trainers)
    {
        int o = rest.IndexOf("--out");
        var glb = SvExporter.ExportPerson(archive.Read, rest[1]);
        if (glb == null) { Console.Error.WriteLine("not found: " + rest[1]); return 1; }
        string outFile = Path.GetFullPath(o >= 0 ? rest[o + 1] : "person.glb");
        File.WriteAllBytes(outFile, glb);
        Console.WriteLine($"{glb.Length / 1024} KB -> {outFile}");
        break;
    }
    case "za-person": // za-person <model path, e.g. ik_chara/model_uq/tr0021_00_co_boss/tr0021_00.trmdl | a class preset, e.g. ik_chara/sav_cc_vr/tr0050_00_fa01/tr0050_00_fa01_ra03.ccdata | a people's set, e.g. cc0003_adl_m> --out <dir> (with --game <legends-za>): <id>.glb (the body) + <id>_set.glb + <id>_channels.txt (ZaPeople; a preset wears the people's set its recipe names, ZaPresets)
    {
        string dir = rest[rest.IndexOf("--out") + 1];
        Directory.CreateDirectory(dir);
        bool preset = ZaPresets.IsPreset(rest[1]);
        var recipe = preset ? ZaPresets.RecipeOf(archive.Read, rest[1], out _) : null;
        if (preset && recipe?.BodySet == null) { Console.Error.WriteLine("no recipe (or no body set in it): " + rest[1]); return 1; }
        var source = preset ? ZaPeople.PeopleSource(recipe.BodySet)?.WornBy(rest[1]) : rest[1].EndsWith(".trmdl") ? ZaPeople.SourceFor(rest[1]) : ZaPeople.PeopleSource(rest[1]);
        if (source == null) { Console.Error.WriteLine("not a Legends Z-A person or set: " + rest[1]); return 1; }
        if (preset) Console.WriteLine($"{source.Name}: body {recipe.Base}, parts {string.Join(", ", recipe.Parts.Select(p => p.Model))}, wears {recipe.BodySet}, motion halves {string.Join(", ", recipe.Motions.Select(m => m.folder + "/" + m.prefix))}");
        bool own = preset || ZaPeople.HasBattleSet(archive.Read, source);
        if (preset || rest[1].EndsWith(".trmdl"))
        {
            var body = ZaPeople.ExportBody(archive.Read, rest[1], own ? source : null);
            if (body == null) { Console.Error.WriteLine("not found: " + rest[1]); return 1; }
            File.WriteAllBytes(Path.Combine(dir, source.Name + ".glb"), body.Glb);
            foreach (var n in body.Notes) Console.WriteLine("body: " + n);
            Console.WriteLine($"{source.Name}: body {body.Glb.Length / 1024} KB");
        }
        var set = own ? ZaPeople.ExportSet(archive.Read, source) : null;
        if (set == null) { Console.WriteLine("no battle set"); break; }
        File.WriteAllBytes(Path.Combine(dir, source.Name + "_set.glb"), set.Glb);
        using (var w = new StreamWriter(Path.Combine(dir, source.Name + "_channels.txt")))
            foreach (var kv in set.Channels) w.WriteLine($"{kv.Key}	{kv.Value.Frames}	{string.Join(",", kv.Value.Names)}	moving {(set.Moving.TryGetValue(kv.Key, out var mv) ? mv.Count : 0)}");
        foreach (var n in set.Notes) Console.WriteLine("set: " + n);
        Console.WriteLine($"set {set.Glb.Length / 1024} KB, {set.Channels.Count} clips: {string.Join(", ", set.Channels.Keys)}");
        break;
    }
    case "fxmodel": // fxmodel <model path in the archive> [--props] --out <file.glb>: a move's effect model (Earthquake's rocks...); --props: as PokeSim's HouseProps converts a field prop
    {
        int o = rest.IndexOf("--out");
        SvExporter.EffectScaleCompensate = Environment.GetEnvironmentVariable("SV_FX_MODEL_SSC") != "0"; // (z82: =0 as before)
        var glb = SvExporter.ExportEffectModel(archive.Read, rest[1], props: rest.Contains("--props"));
        if (glb == null) { Console.Error.WriteLine("not found: " + rest[1]); return 1; }
        string outFile = Path.GetFullPath(o >= 0 ? rest[o + 1] : "fxmodel.glb");
        File.WriteAllBytes(outFile, glb);
        Console.WriteLine($"{glb.Length / 1024} KB -> {outFile}");
        break;
    }
    case "rigidbind": // rigidbind <list file of effect .trmdl paths>: each rigid (unskinned) mesh's joint, both readings (model space / joint-relative) and the one chosen (research, z58)
    {
        SvExporter.RigidBindLog = Console.WriteLine;
        foreach (var path in File.ReadAllLines(rest[1]).Select(l => l.Trim()).Where(l => l.Length > 0))
            try { SvExporter.ExportEffectModel(archive.Read, path); } catch (Exception e) { Console.WriteLine($"{path}\tERROR {e.Message}"); }
        SvExporter.RigidBindLog = null;
        break;
    }
    case "roomparts": // roomparts <room model path> [--min-tris N]: each material's lumps with their bounds (choosing pieces to cut out)
    {
        int m = rest.IndexOf("--min-tris");
        int minTris = m >= 0 ? int.Parse(rest[m + 1]) : 1;
        foreach (var (material, lo, hi, n) in SvExporter.RoomParts(archive.Read, rest[1]))
            if (n >= minTris)
                Console.WriteLine($"{material}\t{n}\t{lo.X:0.00} {lo.Y:0.00} {lo.Z:0.00}\t{hi.X:0.00} {hi.Y:0.00} {hi.Z:0.00}\t{hi.X - lo.X:0.00} x {hi.Z - lo.Z:0.00} x {hi.Y - lo.Y:0.00}");
        break;
    }
    case "roompiece": // roompiece <room model path> <material,material...> <minX minY minZ maxX maxY maxZ> [--turn degrees] --out <file.glb>: a piece cut out
    {
        int o = rest.IndexOf("--out");
        var mats = new HashSet<string>(rest[2].Split(','));
        var f = rest.Skip(3).Take(6).Select(v => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        int tu = rest.IndexOf("--turn");
        float turn = tu >= 0 ? float.Parse(rest[tu + 1], System.Globalization.CultureInfo.InvariantCulture) : 0;
        var glb = SvExporter.ExportRoomPiece(archive.Read, rest[1], mats, new System.Numerics.Vector3(f[0], f[1], f[2]), new System.Numerics.Vector3(f[3], f[4], f[5]), turn);
        if (glb == null) { Console.Error.WriteLine("nothing cut"); return 1; }
        File.WriteAllBytes(Path.GetFullPath(rest[o + 1]), glb);
        Console.WriteLine($"{glb.Length / 1024} KB");
        break;
    }
    case "room": // room <room, e.g. a_pl11> [--no-events] [--out <dir>]: a field room as its scene places it (SvRoom): parts, points, courts; --out: room.json + each part's model as GLB (as a field prop)
    {
        var scene = SvRoom.Read(archive.Read, rest[1], events: !rest.Contains("--no-events"));
        foreach (var f in scene.Files) Console.WriteLine("scene " + f);
        foreach (var f in scene.Missing) Console.WriteLine("missing " + f);
        foreach (var p in scene.Parts) Console.WriteLine(FormattableString.Invariant($"part {p.Name}\t{p.Model}\tat ({p.World.M41:0.###}, {p.World.M42:0.###}, {p.World.M43:0.###})"));
        foreach (var p in scene.Points) Console.WriteLine(FormattableString.Invariant($"point {p.Name}\t{p.Template}\t({p.Position.X:0.###}, {p.Position.Y:0.###}, {p.Position.Z:0.###}) yaw {p.Yaw * 180 / Math.PI:0.#}\t{p.Scene}"));
        int o = rest.IndexOf("--out");
        if (o >= 0)
        {
            string outDir = Path.GetFullPath(rest[o + 1]);
            Directory.CreateDirectory(outDir);
            string Glb(string model) => Path.GetFileNameWithoutExtension(model) + ".glb";
            foreach (var model in scene.Parts.Select(p => p.Model).Distinct())
            {
                var glb = SvExporter.ExportEffectModel(archive.Read, model, props: true);
                if (glb == null) { Console.Error.WriteLine("not converted: " + model); continue; }
                File.WriteAllBytes(Path.Combine(outDir, Glb(model)), glb);
                Console.WriteLine($"{glb.Length / 1024} KB -> {Glb(model)}");
            }
            string main = scene.Parts.Select(p => p.Model).FirstOrDefault(m => Path.GetFileNameWithoutExtension(m) == rest[1]);
            File.WriteAllText(Path.Combine(outDir, "room.json"), SvRoom.ToJson(scene, Glb, main != null ? SvExporter.RoomParts(archive.Read, main) : null));
            Console.WriteLine("-> " + Path.Combine(outDir, "room.json"));
        }
        break;
    }
    case "scene": // scene <.trscn path> [--no-events]: any scene as SvRoom reads it (Legends Z-A's ik_scene battle areas too, with --game)
    {
        var scene = SvRoom.ReadPath(archive.Read, rest[1], events: !rest.Contains("--no-events"));
        foreach (var f in scene.Files) Console.WriteLine("scene " + f);
        foreach (var f in scene.Missing) Console.WriteLine("missing " + f);
        foreach (var p in scene.Parts) Console.WriteLine(FormattableString.Invariant($"part {p.Name}	{p.Model}	at ({p.World.M41:0.###}, {p.World.M42:0.###}, {p.World.M43:0.###})"));
        foreach (var p in scene.Points) Console.WriteLine(FormattableString.Invariant($"point {p.Name}	{p.Template}	({p.Position.X:0.###}, {p.Position.Y:0.###}, {p.Position.Z:0.###}) yaw {p.Yaw * 180 / Math.PI:0.#}	{p.Scene}"));
        break;
    }
    case "sv-stage": // sv-stage <battle room scene, e.g. battlebg_a_pl11 | za_ba_battle_area_0398_01 with --game <legends-za>> --out <file.glb>: a battle room as PokeSim's stage GLB (SvStage)
    {
        var glb = SvStage.Export(archive.Read, rest[1].StartsWith(SvStage.ZaPrefix) ? rest[1] : SvStage.AreaOf(rest[1]), Console.WriteLine);
        if (glb == null) { Console.Error.WriteLine("not converted: " + rest[1]); return 1; }
        string outFile = Path.GetFullPath(rest[rest.IndexOf("--out") + 1]);
        File.WriteAllBytes(outFile, glb);
        Console.WriteLine($"{glb.Length / 1024} KB -> {outFile}");
        break;
    }
    case "sv-stages": // sv-stages [--za] [--swsh <sword-shield folder>] --out <file.json>: the battle rooms as a stage list (SvStage.Build; places measured with Sword/Shield's table when given)
    {
        int sw = rest.IndexOf("--swsh");
        PokeModelExporter.Sword.SwshStage table = null;
        if (sw >= 0)
        {
            var swsh = PokeModelExporter.Sword.SwshGame.TryOpen(rest[sw + 1], oodlePath);
            table = PokeModelExporter.Sword.SwshStage.TryRead(swsh);
        }
        Dictionary<string, string> names = null;
        var dat = archive.Read("message/dat/English/common/place_name.dat");
        if (dat != null) { names = new Dictionary<string, string>(); foreach (var l in GameText.Read(dat, archive.Read("message/dat/English/common/place_name.tbl"))) if (l.Label != null) names[l.Label] = l.Text; }
        bool za = rest.Contains("--za"); // (Legends Z-A's arenas, with --game <legends-za>)
        var stages = SvStage.Build(archive.Read, table, za ? null : names, Console.WriteLine, za);
        string outFile = Path.GetFullPath(rest[rest.IndexOf("--out") + 1]);
        File.WriteAllText(outFile, PokeModelExporter.Sword.SwshStages.ToJson(stages, "cli", za ? "za" : "sv", SvStage.ListVersion, SvStage.IdOf));
        foreach (var s in stages) Console.WriteLine($"{s.Area}: {s.Name} drawable {s.Drawable}, {s.Triangles} floor tris, issues {string.Join(" ", s.Issues.Select(i => i.Kind + ":" + i.Place))}");
        break;
    }
    case "lightset": // lightset <.trlgt path> [hour]: a light set's groups and parameters (SvLightSet), each value at the hour (default 12)
    {
        var set = SvLightSet.Read(archive.Read(rest[1]) ?? throw new FileNotFoundException(rest[1]), rest[1]);
        float hour = rest.Count > 2 ? float.Parse(rest[2], System.Globalization.CultureInfo.InvariantCulture) : 12;
        foreach (var g in set.Groups)
        {
            Console.WriteLine($"{g.Name} ({g.Type})" + (g.Rotation != null ? FormattableString.Invariant($" rot ({g.Rotation[0]:0.###}, {g.Rotation[1]:0.###}, {g.Rotation[2]:0.###})") : ""));
            foreach (var p in g.Floats.Concat(g.Colors))
            {
                var v = new float[p.Value.Length];
                for (int c = 0; c < v.Length; c++) v[c] = p.Curves != null && c < p.Curves.Length ? SvLightSet.At(p.Curves[c], hour, p.Value[c]) : p.Value[c];
                Console.WriteLine($"  {p.Name} = {string.Join(", ", v.Select(x => x.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture)))}{(p.Curves != null ? "  (curve)" : "")}");
            }
            foreach (var kv in g.Strings) Console.WriteLine($"  {kv.Key} = {kv.Value}");
        }
        break;
    }
    case "roomlight": // roomlight <room, e.g. a_pl11> --out <dir>: the room's lightmaps, light sets and probes (SvRoomLight) as light.json + .f32 files
    {
        var scene = SvRoom.Read(archive.Read, rest[1], events: false);
        var res = SvRoomLight.Export(archive.Read, scene.Parts.Select(p => p.Model).Distinct(), SvRoomLight.DefaultSets(rest[1]), Console.WriteLine);
        string outDir = Path.GetFullPath(rest[rest.IndexOf("--out") + 1]);
        Directory.CreateDirectory(outDir);
        File.WriteAllText(Path.Combine(outDir, "light.json"), res.Json);
        foreach (var kv in res.Files) File.WriteAllBytes(Path.Combine(outDir, kv.Key), kv.Value);
        Console.WriteLine($"{res.Files.Count} textures, {res.Json.Length / 1024} KB json -> {outDir}");
        break;
    }
    case "sceneobjects": // sceneobjects <move number | .trsot path> [file suffix, default 0]: the move's scene object tree (.trsot): objects and their components
    {
        string path = rest[1].Contains('/') ? rest[1] : $"effect/battle_ew/ew{int.Parse(rest[1]):D4}/ew{int.Parse(rest[1]):D4}_{(rest.Count > 2 ? rest[2] : "0")}.trsot";
        var data = archive.Read(path);
        if (data == null) { Console.Error.WriteLine("not found: " + path); return 1; }
        foreach (var line in SvSceneObjects.Describe(data)) Console.WriteLine(line);
        break;
    }
    case "clipsets": // clipsets: over the catalog, each model's clips by set (0 standing, 1 swimming, 2 flying) and the set-change clips' lengths, tab-separated
    {
        var catalog = SvCatalog.Open(archive.Read);
        var personal = new SvPersonal(archive.Read(SvPersonal.Path), SvPersonal.FieldShift(catalog?.Game));
        var national = new Dictionary<int, int>();
        for (int n = 1; n <= 1025; n++) { int s = personal.CatalogSpecies(n, 0); if (!national.ContainsKey(s)) national[s] = n; }
        string[] watch = { "00150_jumpup01_start", "00151_jumpup01_loop", "00152_jumpdown01_start", "00153_jumpdown01_loop", "00155_land02",
                           "20150_jumpup01_start", "20151_jumpup01_loop", "20152_jumpdown01_start", "20153_jumpdown01_loop", "20155_land02" };
        Console.WriteLine("folder\tnational\tform\tset0\tset1\tset2\tground_move\tsky_move\tstate_change\t" + string.Join("\t", watch) + "\tothers");
        foreach (var entry in catalog.Entries.GroupBy(e => e.ModelPath).Select(g => g.First()))
        {
            string folder = entry.DataRoot + entry.Folder;
            Func<string, byte[]> read = file => archive.Read(folder + file);
            ModelData model;
            try { model = TrinityModelReader.ReadSkeletonOnly(entry.ModelPath.Substring(entry.Folder.Length), read); }
            catch (Exception) { continue; }
            if (model == null) continue;
            var tracr = read(model.Name + "_base.tracr");
            if (tracr == null) continue;
            var names = TrinityAnimationReader.ClipNamesFromResource(tracr)
                .Select(f => Path.GetFileNameWithoutExtension(f).Substring(model.Name.Length + 1)).Distinct().ToList();
            int Count(char d) => names.Count(n => n.Length > 5 && n[0] == d && char.IsDigit(n[1]));
            bool Moves(char d) => names.Contains(d + "0030_walk01_loop") || names.Contains(d + "0000_defaultwait01_loop");
            SvAnimController controller = null;
            try { controller = SvAnimController.Read(model.Name, read); } catch (Exception) { }
            bool change = false;
            void Find(SvAnimController.State s) { if (s == null) return; if (s.Leaf == "poke_state_change") change = true; foreach (var c in s.Children) Find(c); }
            Find(controller?.Body);
            var lengths = watch.Select(w =>
            {
                string file = TrinityAnimationReader.ClipNamesFromResource(tracr).FirstOrDefault(f => f.EndsWith("_" + w + ".tranm"));
                if (file == null) return "-";
                try { var a = TrinityAnimationReader.Read(read(file), w); return (a.FrameCount / a.FramesPerSecond).ToString("0.##"); } catch (Exception) { return "?"; }
            });
            var others = names.Where(n => (n.StartsWith("0") || n.StartsWith("2")) && System.Text.RegularExpressions.Regex.IsMatch(n, "fly|land|take|fall|air|glide|hover|jump|perch")).Where(n => !watch.Contains(n));
            Console.WriteLine($"{entry.Folder.TrimEnd('/')}\t{(national.TryGetValue(entry.Species, out int nat) ? nat : -entry.Species)}\t{entry.Form}\t{Count('0')}\t{Count('1')}\t{Count('2')}\t{Moves('0')}\t{Moves('2')}\t{change}\t{string.Join("\t", lengths)}\t{string.Join(",", others)}");
        }
        break;
    }

    case "clipfit": // clipfit [national dex...]: over the catalog (or these species), the clips the converter swaps for the one their state plays (aliases) or leaves out as made for another skeleton (SvExporter.Misfit)
    {
        var catalog = SvCatalog.Open(archive.Read);
        var personal = new SvPersonal(archive.Read(SvPersonal.Path), SvPersonal.FieldShift(catalog?.Game));
        var only = new HashSet<int>(rest.Skip(1).Where(a => int.TryParse(a, out _)).Select(a => personal.CatalogSpecies(int.Parse(a), 0)));
        int models = 0, clips = 0, aliased = 0, misfits = 0;
        foreach (var entry in catalog.Entries.GroupBy(e => e.ModelPath).Select(g => g.First()))
        {
            if (only.Count > 0 && !only.Contains(entry.Species)) continue;
            string folder = entry.DataRoot + entry.Folder;
            Func<string, byte[]> read = file => archive.Read(folder + file);
            ModelData model;
            try { model = TrinityModelReader.ReadSkeletonOnly(entry.ModelPath.Substring(entry.Folder.Length), read); }
            catch (Exception) { continue; }
            if (model == null) continue;
            var tracr = read(model.Name + "_base.tracr");
            if (tracr == null) continue;
            models++;
            SvAnimController controller = null;
            try { controller = SvAnimController.Read(model.Name, read); } catch (Exception) { }
            var files = TrinityAnimationReader.ClipNamesFromResource(tracr);
            foreach (var file in files)
            {
                string clip = Path.GetFileNameWithoutExtension(file).Substring(model.Name.Length + 1);
                if (controller != null && controller.ClipAliases.TryGetValue(clip, out string played))
                {
                    aliased++;
                    Console.WriteLine($"{folder}  {clip}: its state plays {played}{(files.Any(f => f.EndsWith(played + ".tranm")) ? "" : " (not listed: kept)")}; listed file {file}");
                }
                var data = read(file);
                if (data == null) continue;
                clips++;
                AnimationData anim;
                try { anim = TrinityAnimationReader.Read(data, clip); } catch (Exception) { continue; }
                string why = SvExporter.Misfit(model, anim);
                if (why == null) continue;
                misfits++;
                Console.WriteLine($"{folder}  {file}: misfit, {why}");
            }
        }
        Console.WriteLine($"{models} models, {clips} clips: {aliased} aliased, {misfits} misfits");
        break;
    }

    case "tranm": // tranm <clip path in the archive>...: a skeletal clip's tracks (frames, per bone the keyed channels and their ranges)
    {
        foreach (var path in rest.Skip(1).Where(a => !a.StartsWith("--")))
        {
            var data = archive.Read(path);
            if (data == null) { Console.Error.WriteLine("not found: " + path); return 1; }
            var anim = TrinityAnimationReader.Read(data, Path.GetFileNameWithoutExtension(path));
            Console.WriteLine($"{path}: {anim.FrameCount} frames @ {anim.FramesPerSecond} fps{(anim.Loop ? ", loop" : "")}");
            string Range(float[] v) => v.Length == 0 ? "-" : $"{v.Min():0.###}..{v.Max():0.###}";
            foreach (var t in anim.Tracks)
            {
                var parts = new List<string>();
                if (t.Translation != null && t.Translation.Times.Length > 1)
                    parts.Add($"T[{t.Translation.Times.Length}] x {Range(t.Translation.Values.Select(v => v.X).ToArray())} y {Range(t.Translation.Values.Select(v => v.Y).ToArray())} z {Range(t.Translation.Values.Select(v => v.Z).ToArray())}");
                if (t.Rotation != null && t.Rotation.Times.Length > 1)
                {
                    // The turn from the first key, in degrees, to see which bone moves and how far.
                    var q0 = t.Rotation.Values[0];
                    float most = 0;
                    foreach (var q in t.Rotation.Values)
                    {
                        float dot = Math.Abs(q.X * q0.X + q.Y * q0.Y + q.Z * q0.Z + q.W * q0.W);
                        most = Math.Max(most, (float)(2 * Math.Acos(Math.Min(1, dot)) * 180 / Math.PI));
                    }
                    parts.Add($"R[{t.Rotation.Times.Length}] up to {most:0.#} deg");
                    if (rest.Contains("--keys")) // every key: frame, angle from the first key and the turn's axis
                        for (int i = 0; i < t.Rotation.Times.Length; i++)
                        {
                            var q = t.Rotation.Values[i];
                            // q0^-1 * q
                            var d = new System.Numerics.Quaternion(q0.W * q.X - q0.X * q.W - q0.Y * q.Z + q0.Z * q.Y, q0.W * q.Y + q0.X * q.Z - q0.Y * q.W - q0.Z * q.X,
                                q0.W * q.Z - q0.X * q.Y + q0.Y * q.X - q0.Z * q.W, q0.W * q.W + q0.X * q.X + q0.Y * q.Y + q0.Z * q.Z);
                            float angle = (float)(2 * Math.Acos(Math.Min(1, Math.Abs(d.W))) * 180 / Math.PI);
                            float s = (float)Math.Sqrt(Math.Max(1e-12, 1 - d.W * d.W));
                            parts.Add($"\n      f{t.Rotation.Times[i]:0.#} {angle:0.#} deg axis ({d.X / s:0.##}, {d.Y / s:0.##}, {d.Z / s:0.##})");
                        }
                }
                if (t.Scale != null && t.Scale.Times.Length > 1)
                    parts.Add($"S[{t.Scale.Times.Length}] {Range(t.Scale.Values.Select(v => v.X).ToArray())}");
                if (parts.Count > 0) Console.WriteLine($"  {t.Bone,-24} {string.Join("  ", parts)}");
            }
        }
        break;
    }

    case "tracm": // tracm <clip path in the archive>...: a clip's non-skeletal tracks (material parameters, mesh visibility, blend shapes) with their keys
    {
        foreach (var path in rest.Skip(1).Where(a => !a.StartsWith("--")))
        {
            var data = archive.Read(path);
            if (data == null) { Console.Error.WriteLine("not found: " + path); return 1; }
            var anim = new AnimationData { Name = Path.GetFileNameWithoutExtension(path) };
            TrinityCurveReader.Read(data, anim);
            Console.WriteLine($"{path}: {anim.FrameCount} frames @ {anim.FramesPerSecond} fps");
            // "=" a key that goes on linearly to the next, "|" one held until the next (Keys.Linear false)
            string Keys<T>(Keys<T> k, Func<T, string> f) => k == null ? "-" : string.Join(" ", k.Times.Select((t, i) => $"f{t:0.#}{(k.Linear != null && !k.Linear[i] ? "|" : "=")}{f(k.Values[i])}"));
            string F(float v) => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
            foreach (var t in anim.MaterialTracks)
                Console.WriteLine($"  material {t.Mesh} / {t.Material} . {t.Parameter}\n    R {Keys(t.R, F)}\n    G {Keys(t.G, F)}\n    B {Keys(t.B, F)}\n    A {Keys(t.A, F)}");
            foreach (var t in anim.VisibilityTracks)
                Console.WriteLine($"  visible {t.Mesh}: {(t.Fixed.HasValue ? (t.Fixed.Value ? "always" : "never") : Keys(t.Keys, b => b ? "on" : "off"))}");
            foreach (var t in anim.MorphTracks)
                Console.WriteLine($"  shape {t.Mesh} / {t.Shape}: {Keys(t.Weight, F)}");
        }
        break;
    }

    case "faces": // faces <face motion folder> --hashes <hashes_inside_fd.txt> [--clips <regex>]: per clip, the blend shapes it moves (peak weight); then every shape's use count
    {
        string folder = rest.Skip(1).FirstOrDefault(a => !a.StartsWith("--"))?.TrimEnd('/') + "/";
        int h = rest.IndexOf("--hashes"), c = rest.IndexOf("--clips");
        if (h < 0) { Console.Error.WriteLine("faces needs --hashes"); return 1; }
        var pick = c >= 0 ? new System.Text.RegularExpressions.Regex(rest[c + 1]) : null;
        var files = File.ReadLines(rest[h + 1]).Select(l => l.Substring(l.IndexOf(' ') + 1).Trim())
            .Where(p => p.StartsWith(folder, StringComparison.Ordinal) && p.EndsWith(".tracm", StringComparison.Ordinal)).Distinct().OrderBy(p => p, StringComparer.Ordinal).ToList();
        var uses = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (var path in files)
        {
            string name = Path.GetFileNameWithoutExtension(path);
            if (pick != null && !pick.IsMatch(name)) continue;
            var data = archive.Read(path);
            if (data == null) continue;
            var anim = new AnimationData { Name = name };
            try { TrinityCurveReader.Read(data, anim); } catch (Exception e) { Console.WriteLine($"{name}: unreadable ({e.Message})"); continue; }
            var moved = anim.MorphTracks.Where(t => t.Weight != null && t.Weight.Values.Length > 0 && t.Weight.Values.Max() > 0.05f)
                .Select(t => (shape: t.Shape, peak: t.Weight.Values.Max(), last: t.Weight.Times.Max())).ToList();
            foreach (var m in moved) uses[m.shape] = uses.TryGetValue(m.shape, out int n) ? n + 1 : 1;
            int frames = anim.MorphTracks.Where(t => t.Weight != null).Select(t => (int)t.Weight.Times.DefaultIfEmpty(0).Max()).DefaultIfEmpty(0).Max();
            Console.WriteLine($"{name} ({frames} f): {string.Join(", ", moved.Select(m => $"{m.shape} {m.peak:0.##}"))}");
        }
        Console.WriteLine("\nshapes by clips using them:");
        foreach (var kv in uses.OrderByDescending(kv => kv.Value)) Console.WriteLine($"  {kv.Value,4}  {kv.Key}");
        break;
    }

    case "timeline": // timeline <move number | timeline path> [file suffix: attack, 1...] [--all-conditions]: a move's effect timeline (effect/battle_ew/ew<move>/ew<move>[_suffix].trtml)
    {
        string suffix = rest.Count > 2 && !rest[2].StartsWith("--") ? "_" + rest[2] : "";
        // A move number, or any timeline by archive path (effect/battle_es/es001/es001.trtml: the battle's system effects).
        string path = rest[1].Contains('/') ? rest[1] : $"effect/battle_ew/ew{int.Parse(rest[1]):D4}/ew{int.Parse(rest[1]):D4}{suffix}.trtml";
        var data = archive.Read(path);
        if (data == null) { Console.Error.WriteLine("not found: " + path); return 1; }
        var timeline = SvMoveTimeline.Read(data);
        Console.WriteLine($"{path}: {timeline.Frames} frames, {timeline.Groups.Count} groups");
        foreach (var group in timeline.Groups)
        {
            var conditions = group.Conditions.Where(c => rest.Contains("--all-conditions") || c.Value != "None");
            Console.WriteLine($"\n[{group.Object}]  {string.Join("  ", conditions.Select(c => $"{c.Key}={c.Value}"))}");
            foreach (var track in group.Tracks)
                foreach (var c in track.Commands.OrderBy(c => c.Start))
                    Console.WriteLine($"   {c.Start,4}-{c.End,-4} {track.Name,-12} {c.Type,-34} " +
                        string.Join("  ", c.Parameters.Select(p => $"{p.Key}={SvMoveTimeline.Format(p.Value)}")));
        }
        break;
    }

    case "timelines": // timelines: survey every move timeline (command types, parameters, conditions)
    {
        var types = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var conditionValues = new SortedDictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        int found = 0, failed = 0;
        for (int move = 0; move < 1000; move++)
        {
            var data = archive.Read($"effect/battle_ew/ew{move:D4}/ew{move:D4}.trtml");
            if (data == null) continue;
            found++;
            try
            {
                foreach (var group in SvMoveTimeline.Read(data).Groups)
                {
                    foreach (var c in group.Conditions)
                    {
                        if (!conditionValues.TryGetValue(c.Key, out var set)) conditionValues[c.Key] = set = new SortedSet<string>(StringComparer.Ordinal);
                        set.Add(c.Value);
                    }
                    foreach (var c in group.Tracks.SelectMany(t => t.Commands))
                    {
                        string key = c.Type + " (" + string.Join(", ", c.Parameters.Keys.OrderBy(k => k, StringComparer.Ordinal)) + ")";
                        types[key] = types.TryGetValue(key, out int n) ? n + 1 : 1;
                    }
                }
            }
            catch (Exception e) { failed++; Console.WriteLine($"ew{move:D4}: {e.Message}"); }
        }
        Console.WriteLine($"{found} timelines, {failed} failed\n\nconditions:");
        foreach (var c in conditionValues) Console.WriteLine($"  {c.Key}: {string.Join(", ", c.Value)}");
        Console.WriteLine("\ncommands:");
        foreach (var t in types.OrderByDescending(t => t.Value)) Console.WriteLine($"  {t.Value,6}  {t.Key}");
        break;
    }

    case "particles": // particles <ptcl path in the archive>...: every emitter of particle files (VFXB)
    {
        foreach (var path in rest.Skip(1).Where(a => !a.StartsWith("--")))
        {
            var data = archive.Read(path);
            if (data == null) { Console.Error.WriteLine("not found: " + path); return 1; }
            var ptcl = VfxbFile.Read(data);
            if (rest.Count > 2) Console.WriteLine($"file {path}");
            foreach (var set in ptcl.Sets)
            {
                Console.WriteLine($"set {set.Name}");
                foreach (var e in set.Emitters) PrintEmitter(e, ptcl, "  ");
            }
        }
        break;
    }

    case "texture-formats": // texture-formats <list file of .ptcl archive paths>: every texture's format and channel mapping, tab-separated (research: which are sRGB, type 6, and whose mapping crosses colour and alpha)
    {
        Console.WriteLine("file\ttexture\tsize\tformat\tsrgb\tchannels");
        foreach (var path in File.ReadAllLines(rest[1]).Select(l => l.Trim()).Where(l => l.Length > 0))
        {
            var data = archive.Read(path);
            if (data == null) { Console.Error.WriteLine("not found: " + path); continue; }
            var ptcl = VfxbFile.Read(data);
            if (ptcl.Bntx.Count == 0) continue;
            var bntx = ptcl.Bntx.ToArray();
            for (int i = 0; i < Bntx.Count(bntx); i++)
            {
                int brti = (int)BitConverter.ToInt64(bntx, (int)BitConverter.ToInt64(bntx, 0x28) + 8 * i);
                uint format = BitConverter.ToUInt32(bntx, brti + 0x1C);
                Console.WriteLine($"{path}\t{Bntx.Name(bntx, i)}\t{BitConverter.ToInt32(bntx, brti + 0x24)}x{BitConverter.ToInt32(bntx, brti + 0x28)}\t0x{format:X4}\t{((format & 0xFF) == 6 ? 1 : 0)}\t{bntx[brti + 0x58]},{bntx[brti + 0x59]},{bntx[brti + 0x5A]},{bntx[brti + 0x5B]}");
            }
        }
        break;
    }

    case "particle-textures": // particle-textures <ptcl path in the archive> <out dir>: the textures inside a particle file as PNG (reference only)
    {
        var ptcl = VfxbFile.Read(archive.Read(rest[1]));
        if (ptcl.Bntx.Count == 0) { Console.WriteLine("no textures"); break; }
        var bntx = ptcl.Bntx.ToArray();
        Directory.CreateDirectory(rest[2]);
        for (int i = 0; i < Bntx.Count(bntx); i++)
        {
            string name = Bntx.Name(bntx, i);
            try
            {
                var tex = Bntx.Read(bntx, i);
                File.WriteAllBytes(Path.Combine(rest[2], name + ".png"), Png.Encode(tex.Rgba, tex.Width, tex.Height));
                // (z73) + the mip count (BRTI 0x16): research
                int brti = (int)BitConverter.ToInt64(bntx, (int)BitConverter.ToInt64(bntx, 0x28) + 8 * i);
                Console.WriteLine($"{name}: {tex.Width}x{tex.Height} format 0x{tex.Format:X4} channels {string.Join(",", tex.Channels)} mips {BitConverter.ToUInt16(bntx, brti + 0x16)}");
            }
            catch (Exception e) { Console.WriteLine($"{name}: {e.Message}"); }
        }
        break;
    }

    case "textures": // textures <out dir> <.bntx path in the archive>...: each texture as PNG (reference only: lightmaps, light probes)
    {
        Directory.CreateDirectory(rest[1]);
        foreach (var path in rest.Skip(2))
        {
            var bntx = archive.Read(path);
            if (bntx == null) { Console.WriteLine($"{path}: missing"); continue; }
            for (int i = 0; i < Bntx.Count(bntx); i++)
            {
                string name = Bntx.Name(bntx, i);
                try
                {
                    var tex = Bntx.Read(bntx, i);
                    File.WriteAllBytes(Path.Combine(rest[1], name + ".png"), Png.Encode(tex.Rgba, tex.Width, tex.Height));
                    Console.WriteLine($"{name}: {tex.Width}x{tex.Height} format 0x{tex.Format:X4}");
                }
                catch (NotSupportedException) when ((BitConverter.ToUInt32(bntx, (int)BitConverter.ToInt64(bntx, (int)BitConverter.ToInt64(bntx, 0x28) + 8 * i) + 0x1C) >> 8) == 0x15)
                {
                    // RGBA16F cube (a Pokemon material's LocalSpecularProbe): its first mip's six faces side by side, x / (1 + x) toned, and its range
                    var cube = Bntx.ReadCubeFloat(bntx, i, out int size);
                    var faces = cube[0];
                    var strip = new byte[size * faces.Length * size * 4];
                    float max = 0; double sum = 0;
                    for (int f = 0; f < faces.Length; f++)
                        for (int y = 0; y < size; y++)
                            for (int x = 0; x < size; x++)
                                for (int c = 0; c < 4; c++)
                                {
                                    float v = c < 3 ? faces[f][3 * (y * size + x) + c] : 1;
                                    if (c < 3) { max = Math.Max(max, v); sum += v; }
                                    strip[4 * (y * size * faces.Length + f * size + x) + c] = (byte)(c < 3 ? Math.Round(255 * Math.Pow(Math.Max(0, v) / (1 + Math.Max(0, v)), 1 / 2.2)) : 255);
                                }
                    File.WriteAllBytes(Path.Combine(rest[1], name + ".cube.png"), Png.Encode(strip, size * faces.Length, size));
                    Console.WriteLine($"{name}: {size}x{size} RGBA16F cube, {faces.Length} faces, {cube.Length} mips, max {max:0.###}, mean {sum / (3.0 * size * size * faces.Length):0.###}");
                }
                catch (NotSupportedException)
                {
                    // BC6H (HDR): the raw blocks, "<w> <h>" in the name (decode with texture2ddecoder.decode_bc6).
                    var blocks = Bntx.Bc6Blocks(bntx, i, out int w, out int h);
                    File.WriteAllBytes(Path.Combine(rest[1], $"{name}.{w}x{h}.bc6"), blocks);
                    Console.WriteLine($"{name}: {w}x{h} BC6H (raw blocks)");
                }
                catch (Exception e) { Console.WriteLine($"{name}: {e.Message}"); }
            }
        }
        break;
    }

    case "particles-survey": // particles-survey --hashes <hashes_inside_fd.txt>: parse every move particle file, count what they use
    {
        int h = rest.IndexOf("--hashes");
        var paths = File.ReadLines(rest[h + 1]).Select(l => l.Substring(l.IndexOf(' ') + 1))
            .Where(p => p.StartsWith("effect/battle_ew/", StringComparison.Ordinal) && p.EndsWith(".ptcl", StringComparison.Ordinal)).ToList();
        var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        void Count(string key) => counts[key] = counts.TryGetValue(key, out int n) ? n + 1 : 1;
        var textures = new Dictionary<string, int>();
        var primNames = new Dictionary<string, int>();
        int files = 0, emitters = 0, bad = 0, failed = 0;
        void Visit(VfxbEmitter e, VfxbFile f, int depth)
        {
            emitters++;
            if (e.ParsedSize != e.BinarySize) { bad++; if (bad <= 5) Console.WriteLine($"size {e.ParsedSize} != {e.BinarySize}: {e.Name}"); }
            Count($"blend {e.BlendType}"); Count($"billboard {e.BillboardType}"); Count($"volume {e.VolumeType}");
            Count($"color0 type {e.Color0Type}"); Count($"alpha0 type {e.Alpha0Type}"); Count($"follow {e.FollowType}");
            Count($"colorCombiner {e.ColorCombiner}"); Count($"alphaCombiner {e.AlphaCombiner}"); Count($"shaderType {e.ShaderType}");
            Count($"customShader {e.CustomShaderIndex} type {e.ShaderRefType} user {e.UserShaderIndex1}/{e.UserShaderIndex2}");
            int used = e.Samplers.Count(s => s.Used);
            Count($"combine[{used} tex] blend c{e.Texture1ColorBlend}{e.Texture2ColorBlend} a{e.Texture1AlphaBlend}{e.Texture2AlphaBlend} in c{string.Join("", e.TextureColorInput)} a{string.Join("", e.TextureAlphaInput)}");
            Count($"textures used {e.Samplers.Count(s => s.Used)}"); Count($"child depth {depth}");
            if (e.PrimitiveId != ulong.MaxValue)
            {
                Count("uses primitive");
                if (!f.Primitives.TryGetValue(e.PrimitiveId, out var prim)) Count("primitive unresolved");
                else if (prim.Positions == null || prim.Indices == null) Count("primitive without mesh");
                else { Count("primitive decoded"); var key = System.Text.RegularExpressions.Regex.Replace(prim.Name, @"^(cpm|upm)_(ew\d+_)?", ""); primNames[key] = primNames.TryGetValue(key, out int pn) ? pn + 1 : 1; }
            }
            if (e.OneTime) Count("one time"); if (e.InfiniteLife) Count("infinite life");
            foreach (var a in e.Animations.Keys) Count("anim " + a);
            foreach (var a in e.Attributes) Count("attr " + a);
            foreach (var s in e.Samplers.Where(s => s.Used))
            {
                string name = f.TextureNames.TryGetValue(s.TextureId, out var n) ? n : "?";
                textures[name] = textures.TryGetValue(name, out int c) ? c + 1 : 1;
            }
            foreach (var c in e.Children) Visit(c, f, depth + 1);
        }
        foreach (var path in paths)
        {
            var data = archive.Read(path);
            if (data == null) continue;
            try
            {
                var f = VfxbFile.Read(data);
                files++;
                foreach (var e in f.Sets.SelectMany(s => s.Emitters)) Visit(e, f, 0);
            }
            catch (Exception ex) { failed++; if (failed <= 5) Console.WriteLine($"{path}: {ex.Message}"); }
        }
        Console.WriteLine($"{files}/{paths.Count} files, {failed} failed, {emitters} emitters, {bad} with a size mismatch, {textures.Count} distinct textures");
        foreach (var c in counts) Console.WriteLine($"  {c.Value,7}  {c.Key}");
        Console.WriteLine("\nprimitives by use:");
        foreach (var t in primNames.OrderByDescending(t => t.Value).Take(60)) Console.WriteLine($"  {t.Value,6}  {t.Key}");
        Console.WriteLine("\ntextures by use:");
        foreach (var t in textures.OrderByDescending(t => t.Value).Take(rest.Contains("--all") ? int.MaxValue : 80)) Console.WriteLine($"  {t.Value,6}  {t.Key}");
        break;
    }

    case "audit": // audit <national dex> --hashes <hashes_inside_fd.txt>: what the converter uses vs. leaves out
    {
        var model = LoadModelFrom(archive, rest, out string folder);
        LoadClips(archive, model, folder, rest);
        int h = rest.IndexOf("--hashes");
        string hashes = h >= 0 ? rest[h + 1] : Path.Combine("External", "hashlists", "scarlet-violet", "hashes_inside_fd.txt");
        var files = File.ReadLines(hashes).Select(l => l.Length > 19 ? l.Substring(19) : "").Where(f => f.StartsWith(folder)).Select(f => f.Substring(folder.Length)).OrderBy(f => f).ToList();
        Console.WriteLine($"{files.Count} files in {folder}");
        var used = new Dictionary<string, string>
        {
            [".trmdl"] = "converted", [".trmsh"] = "converted (LOD0 only)", [".trmbf"] = "converted (LOD0 only)",
            [".trskl"] = "converted (main skeleton + effect locators)", [".trmtr"] = "converted (normal / --shiny; _edit not)",
            [".bntx"] = "partly (see textures)", [".tranm"] = "converted", [".traef"] = "converted (notifies)",
            [".tracr"] = "clip names only", [".tracm"] = "converted (material / visibility / blend-shape tracks)",
        };
        foreach (var g in files.GroupBy(f => Path.GetExtension(f)).OrderBy(g => g.Key))
            Console.WriteLine($"  {g.Key,-10} {g.Count(),3}  {(used.TryGetValue(g.Key, out var u) ? u : "NOT converted")}");

        // Animation tracks whose bone isn't in the skeleton.
        var nodeNames = new HashSet<string>(model.Nodes.Select(n => n.Name));
        var missing = model.Animations.SelectMany(a => a.Tracks).Select(t => t.Bone).Where(b => b != null && !nodeNames.Contains(b)).Distinct().ToList();
        Console.WriteLine($"animation tracks: {model.Animations.Sum(a => a.Tracks.Count)} in {model.Animations.Count} clips; bones not in skeleton: {(missing.Count == 0 ? "none" : string.Join(", ", missing))}");

        // Textures referenced by materials vs. used in the GLB.
        var mapped = new HashSet<string>();
        foreach (var m in model.Materials) { var mm = MaterialMapping.Default(m); foreach (var t in new[] { mm.BaseColorTexture, mm.NormalTexture }) if (t != null) mapped.Add(t); }
        foreach (var m in model.Materials)
            foreach (var kv in m.Textures)
            {
                string use = kv.Key switch
                {
                    "BaseColorMap" or "NormalMap" or "RoughnessMap" or "AOMap" or "MetallicMap" or "LayerMaskMap" => "used",
                    _ => "NOT used (kept in extras)",
                };
                Console.WriteLine($"  {m.Name,-10} {kv.Key,-16} {kv.Value,-40} {use}");
            }

        // Mesh-level data the reader skips.
        var auditEntry = SvCatalog.Open(archive.Read).Find(int.Parse(rest[1]));
        var mdl = FbTable.Root(archive.Read(auditEntry.DataRoot + auditEntry.ModelPath));
        Console.WriteLine($"LOD mesh files: {mdl.Vector(1).Length} (exported: 1)");
        var msh = FbTable.Root(archive.Read(folder + mdl.Vector(1).Table(0).String(0)));
        var shapes = msh.Vector(1);
        for (int i = 0; i < shapes.Length; i++)
        {
            var sh = shapes.Table(i);
            int morphs = sh.Vector(14).IsNull ? 0 : sh.Vector(14).Length, vis = sh.Vector(11).IsNull ? 0 : sh.Vector(11).Length;
            if (morphs > 0 || vis > 0) Console.WriteLine($"  mesh {sh.String(0)}: {morphs} morph shapes, {vis} visibility shapes (NOT exported)");
        }
        break;
    }

    case "pack":
        foreach (var h in archive.FilesInPack(rest[1]))
            Console.WriteLine($"{h:x16}");
        break;

    default:
        Console.Error.WriteLine("unknown command " + rest[0]);
        return 1;
}
return 0;

// Degrees about X, Y, Z (applied X first) for printing.
static System.Numerics.Vector3 QuatToEuler(System.Numerics.Quaternion q)
{
    double sinx = 2 * (q.W * q.X + q.Y * q.Z), cosx = 1 - 2 * (q.X * q.X + q.Y * q.Y);
    double siny = Math.Clamp(2 * (q.W * q.Y - q.Z * q.X), -1, 1);
    double sinz = 2 * (q.W * q.Z + q.X * q.Y), cosz = 1 - 2 * (q.Y * q.Y + q.Z * q.Z);
    const double d = 180 / Math.PI;
    return new System.Numerics.Vector3((float)(Math.Atan2(sinx, cosx) * d), (float)(Math.Asin(siny) * d), (float)(Math.Atan2(sinz, cosz) * d));
}


static ModelData LoadModel(TrinityArchive archive, List<string> rest) => LoadModelFrom(archive, rest, out _);

static ModelData LoadModelFrom(TrinityArchive archive, List<string> rest, out string folder)
{
    var catalog = SvCatalog.Open(archive.Read);
    var entry = FindEntry(catalog, archive, rest);
    folder = entry.DataRoot + entry.Folder;
    Console.Error.WriteLine($"#{rest[1]} -> {folder}");
    string dir = folder;
    return TrinityModelReader.Read(entry.ModelPath.Substring(entry.Folder.Length), name => archive.Read(dir + name),
        shiny: rest.Contains("--shiny"), locatorFiles: entry.LocatorFiles());
}

// All skeletal clips listed in the model folder's animation resource file (*.tracr).
static void LoadClips(TrinityArchive archive, ModelData model, string folder, List<string> rest)
{
    int only = rest.IndexOf("--clip");
    SvExporter.LoadClips(model, file => archive.Read(folder + file), only >= 0 ? clip => clip.Contains(rest[only + 1]) : (Func<string, bool>)null);
    Console.Error.WriteLine($"{model.Animations.Count} clips");
}

// National Dex number -> the game's model number (they differ for most of Gen 9) -> catalog entry.
static SvCatalog.Entry FindEntry(SvCatalog catalog, TrinityArchive archive, List<string> rest)
{
    int species = int.Parse(rest[1]);
    int form = rest.Count > 2 && int.TryParse(rest[2], out int f) ? f : 0;
    int gender = rest.Count > 3 && int.TryParse(rest[3], out int g) ? g : 0;
    var personal = new SvPersonal(archive.Read(SvPersonal.Path), SvPersonal.FieldShift(SvCatalog.Open(archive.Read)?.Game));
    return catalog.Find(personal.CatalogSpecies(species, form), form, gender) ?? throw new InvalidOperationException($"#{species} is not in this game's catalog");
}

// Every file of the model folder, from a hash list (--hashes <hashes_inside_fd.txt>), relative to the folder.
static List<string> FolderFiles(List<string> rest, string folder)
{
    int h = rest.IndexOf("--hashes");
    if (h < 0) return null;
    return File.ReadLines(rest[h + 1]).Select(l => l.Length > 19 ? l.Substring(19) : "")
        .Where(f => f.StartsWith(folder)).Select(f => f.Substring(folder.Length)).OrderBy(f => f).ToList();
}

// PokeDocs schemas (no license; not bundled): read from --schemas <dir> (a PokeDocs SV/Flatbuffers folder),
// else downloaded once from GitHub into %LOCALAPPDATA%/PokeModelExporter/schemas/SV.
static void PrintEmitter(VfxbEmitter e, VfxbFile f, string indent)
{
    string F(float[] v) => "(" + string.Join(", ", v.Select(x => x.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture))) + ")";
    string K(VfxbKey[] keys) => keys.Length == 0 ? "-" : string.Join(" ", keys.Select(k => $"{k.Time:0.##}:{k.X:0.##},{k.Y:0.##},{k.Z:0.##}"));
    var tex = e.Samplers.Where(s => s.Used).Select(s => f.TextureNames.TryGetValue(s.TextureId, out var n) ? n : $"#{s.TextureId:X}");
    Console.WriteLine($"{indent}{e.Name}{(e.ParsedSize != e.BinarySize ? $"  !! parsed {e.ParsedSize} of {e.BinarySize} bytes" : "")}");
    Console.WriteLine($"{indent}  emit: {(e.OneTime ? "once" : "loop")} start {e.EmitStart} duration {e.EmitDuration} rate {e.Rate}±{e.RateRandom} interval {e.Interval}  life {e.Life}±{e.LifeRandom}{(e.InfiniteLife ? " infinite" : "")}  follow {e.FollowType}");
    Console.WriteLine($"{indent}  shape {e.VolumeType} radius {F(e.VolumeRadius)} sweep {e.SweepLongitude:0.##}  velocity all {e.AllDirection} dir {e.DirectionalScale}*{F(e.Direction)} diffusion {e.DiffusionAngle} random {e.VelocityRandom}  gravity {F(e.Gravity)} air {e.AirResistance}");
    Console.WriteLine($"{indent}  draw: billboard {e.BillboardType} offset {e.OffsetType} blend {e.BlendType} combiner {e.ColorCombiner}/{e.AlphaCombiner} shader {e.ShaderType} soft {e.SoftParticle} flags {e.StaticFlags[0]:X8} inherit-flags path {e.InheritDrawPath} pre {e.PreDraw} a0f {e.InheritAlpha0EachFrame} a1f {e.InheritAlpha1EachFrame} own {e.EnableEmitterParticle} alphatest {e.AlphaTest} {e.AlphaFunc} {e.AlphaThreshold} @{e.AlphaThresholdOffset} fluct@{e.FluctuationOffset} pdata@{e.ParticleDataOffset} [{string.Join(" ", e.Record.Skip(e.ParticleDataOffset).Take(16).Select(b => b.ToString("X2")))}] tanim [{string.Join(" ", e.Record.Skip(e.FluctuationOffset + 12 + 3 * 32).Take(48).Select(b => b.ToString("X2")))}] tail@{e.StaticTailOffset} [{string.Join(" ", e.StaticTail.Select(x => x.ToString("0.###")))}]  textures {string.Join(", ", tex)}{(e.PrimitiveId != ulong.MaxValue ? $"  primitive {e.PrimitiveId:X}" : "")}");
    Console.WriteLine($"{indent}  scale {F(e.ParticleScale)}±{F(e.ParticleScaleRandom)} keys {K(e.ScaleKeys)}  rotate init {F(e.RotateInit)}±{F(e.RotateInitRandom)} add {F(e.RotateAdd)}±{F(e.RotateAddRandom)}");
    Console.WriteLine($"{indent}  color0 [{e.Color0Type}] {F(e.Color0)} keys {K(e.Color0Keys)}  alpha0 [{e.Alpha0Type}] {e.Alpha0} keys {K(e.Alpha0Keys)}");
    Console.WriteLine($"{indent}  color1 [{e.Color1Type}] {F(e.Color1)} keys {K(e.Color1Keys)}  alpha1 [{e.Alpha1Type}] {e.Alpha1}  emitter color {F(e.EmitterColor0)} scale {F(e.Scale)} translate {F(e.Translate)}");
    if (e.Record != null && e.ShaderExtraOffset > 0 && e.ShaderExtraOffset + 60 <= e.Record.Length)
        Console.WriteLine($"{indent}  shader extra: {BitConverter.ToString(e.Record, e.ShaderExtraOffset, 60).Replace("-", " ")}");
    Console.WriteLine($"{indent}  shader {e.ShaderIndex} (type {e.ShaderRefType}, compute {e.ComputeShaderIndex}, user {e.UserShaderIndex1}/{e.UserShaderIndex2}, custom {e.CustomShaderIndex})  combine in c{string.Join("", e.TextureColorInput)} a{string.Join("", e.TextureAlphaInput)} blend c{e.Texture1ColorBlend}{e.Texture2ColorBlend} a{e.Texture1AlphaBlend}{e.Texture2AlphaBlend}");
    if (e.Patterns[0].Count > 1 || e.TextureAnims[0].Scroll) Console.WriteLine($"{indent}  tex0 pattern {e.Patterns[0].Count} every {e.Patterns[0].Frequency} type {e.TextureAnims[0].PatternType}  uv div {F(e.Scrolls[0].UVDivisions)} scroll {F(e.Scrolls[0].ScrollAdd)}");
    foreach (var a in e.Animations) Console.WriteLine($"{indent}  anim {a.Key}: {K(a.Value.Keys)}");
    Console.WriteLine($"{indent}  colorScale {e.ColorScale}");
    // (z73) each used sampler's undecoded tail (a flag, then the mip settings): research
    for (int si = 0; si < e.Samplers.Length; si++)
        if (e.Samplers[si].Used && e.Samplers[si].Rest != null)
            Console.WriteLine($"{indent}  sampler {si} wrap {e.Samplers[si].WrapU}/{e.Samplers[si].WrapV} filter {e.Samplers[si].Filter} rest [{string.Join(" ", e.Samplers[si].Rest.Select(b => b.ToString("X2")))}] floats {string.Join(" ", Enumerable.Range(0, 5).Select(k => BitConverter.ToSingle(e.Samplers[si].Rest, 1 + 4 * k).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)))}");
    foreach (var a in e.AttributeData) Console.WriteLine($"{indent}  attr {a.Key} ({a.Value.Length} floats): " + string.Join(" ", a.Value.Select((f, i) => $"[{i * 4}]{f:0.###}")));
    for (int i = 0; i < 3; i++)
        if (e.Samplers[i].Used)
        {
            var sc = e.Scrolls[i];
            Console.WriteLine($"{indent}  tex{i} scroll: add {F(sc.ScrollAdd)} start {F(sc.Scroll)} rnd {F(sc.ScrollRandom)} scaleAdd {F(sc.ScaleAdd)} scale {F(sc.Scale)} scaleRnd {F(sc.ScaleRandom)} rot {sc.RotationAdd} {sc.Rotation} {sc.RotationRandom} {sc.RotationType} div {F(sc.UVDivisions)} base {F(sc.Unused)}  pattern {e.Patterns[i].Count}/{e.Patterns[i].Frequency} repeat {e.TextureAnims[i].Repeat} anim scroll/rotate/scale {(e.TextureAnims[i].Scroll ? 1 : 0)}/{(e.TextureAnims[i].Rotate ? 1 : 0)}/{(e.TextureAnims[i].Scale ? 1 : 0)} wrap {e.Samplers[i].WrapU}/{e.Samplers[i].WrapV}");
        }
    foreach (var c in e.Children) PrintEmitter(c, f, indent + "    ");
}

sealed class SchemaCache
{
    const string Base = "https://raw.githubusercontent.com/pkZukan/PokeDocs/HEAD/SV/Flatbuffers/";
    readonly string _dir;
    readonly bool _download;
    readonly Dictionary<string, FbsSchema> _parsed = new Dictionary<string, FbsSchema>();

    public SchemaCache(List<string> rest)
    {
        int s = rest.IndexOf("--schemas");
        _download = s < 0;
        _dir = s >= 0 ? rest[s + 1] : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PokeModelExporter", "schemas", "SV");
    }

    public FbsSchema Get(string extension)
    {
        if (_parsed.TryGetValue(extension, out var cached)) return cached;
        FbsSchema schema = null;
        if (SvSidecar.SchemaPaths.TryGetValue(extension, out var rel))
        {
            string file = Path.Combine(_dir, rel.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(file) && _download)
            {
                try
                {
                    using var http = new System.Net.Http.HttpClient();
                    http.DefaultRequestHeaders.UserAgent.ParseAdd("PokeModelExporter");
                    var text = http.GetStringAsync(Base + rel).GetAwaiter().GetResult();
                    Directory.CreateDirectory(Path.GetDirectoryName(file));
                    File.WriteAllText(file, text);
                }
                catch (Exception e) { Console.Error.WriteLine($"schema {rel}: {e.Message}"); }
            }
            if (File.Exists(file))
            {
                try { schema = FbsSchema.Parse(File.ReadAllText(file)); }
                catch (Exception e) { Console.Error.WriteLine($"schema {rel}: {e.Message}"); }
            }
        }
        return _parsed[extension] = schema;
    }
}

