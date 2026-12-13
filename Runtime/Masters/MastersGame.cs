using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace PokeModelExporter.Masters
{
    // The player's own extracted Pokemon Masters EX files (mtr1 2026-12-13; Docs/masters-research.md): the owner's
    // Documents/PokeSim/Games/Masters EX (the server's /mnt/data/pokesim/Games/masters-ex) holding Trainers/<actor>/, one
    // folder per actor ("ch0091_00_shirona": character 0091, outfit 00, the Japanese name; a "_01" folder is the EX recolour):
    //   ActorConfig.json      "SerializableResourceJsonFormat" JSON: Animations = [id, "s:Actors/<actor>/Motions/<name>.animseq",
    //                         ...] (an outfit plays its base outfit's motions through these paths: Actors/<base>/...)
    //   Models/<actor>.model  SFF (DeModel): the .lmd and the material files it draws with (an EX folder without an .lmd of
    //                         its own points at its base's), Models/<actor>.figure (NaFigure: the face material the UV clips
    //                         drive), Models/Materials/*.material (DeMaterial: the shader and the textures, u_texture0 the
    //                         colour, 1 the light mask, 2 the matcap, 3 a rim mask), Models/<actor>.fbm/*.ktx (ETC2)
    //   Motions/<name>.animseq  SFF (NaAnimSeqInstance): the body clip .lmd and its face clip _uv.lmd, the ball's attach
    // Paths in the files read "Actors/<actor>/..." for Trainers/<actor>/... SFF files are read for their strings only (each
    // string length-prefixed and NUL-terminated); their binary layout is not decoded. Nothing here decrypts anything: it
    // reads extracted files.
    public sealed class MastersGame
    {
        // The cache folder's name and the game's name in logs.
        public const string Game = "masters-ex";

        public readonly string Folder;   // the game folder (holding Trainers/)
        public readonly string Trainers; // <Folder>/Trainers

        MastersGame(string folder)
        {
            Folder = folder;
            Trainers = Path.Combine(folder, "Trainers");
        }

        // The game's folder under the games folder: the owner's "Masters EX", the server's "masters-ex", or any folder whose
        // name without spaces, dashes, underscores and apostrophes starts with "masters" or "pokemonmasters". Null: none.
        public static string FindFolder(string games)
        {
            if (games == null || !Directory.Exists(games)) return null;
            foreach (var preferred in new[] { "Masters EX", "masters-ex", "masters ex", "Pokemon Masters EX", "masters" })
                if (Directory.Exists(Path.Combine(games, preferred, "Trainers"))) return Path.Combine(games, preferred);
            foreach (var dir in Directory.GetDirectories(games).OrderBy(d => d, StringComparer.Ordinal))
            {
                string n = new string(Path.GetFileName(dir).ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
                if ((n.StartsWith("masters", StringComparison.Ordinal) || n.StartsWith("pokemonmasters", StringComparison.Ordinal))
                    && Directory.Exists(Path.Combine(dir, "Trainers"))) return dir;
            }
            return null;
        }

        // The game folder itself (holding Trainers/), or a games folder holding it (FindFolder). Null: no Masters EX files.
        public static MastersGame TryOpen(string folder)
        {
            if (folder == null || !Directory.Exists(folder)) return null;
            if (Directory.Exists(Path.Combine(folder, "Trainers"))) return new MastersGame(folder);
            string found = FindFolder(folder);
            return found != null ? new MastersGame(found) : null;
        }

        // Every actor folder's name.
        public IEnumerable<string> Actors() =>
            Directory.Exists(Trainers) ? Directory.GetDirectories(Trainers).Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal) : Enumerable.Empty<string>();

        public bool Has(string actor) => actor != null && Directory.Exists(Path.Combine(Trainers, actor));

        // Whether the actor has a model to convert (its .lmd in the files): a folder with motions only has none (Cheren's).
        public bool HasModel(string actor) => Cached(_hasModel, actor, a => Has(a) && Model(a).Lmd is string lmd && Resolve(lmd) != null);

        // Whether the actor has a battle set (MastersPeople.ExportSet): a model, and its idle and join clips in the files (the
        // NPC-only models, Professor Bellis and the staff, have neither). What a host lists for its players to fetch.
        public bool HasBattleSet(string actor) => Cached(_hasSet, actor, a => HasModel(a) && ClipInFiles(a, "idle") && ClipInFiles(a, "join"));

        bool ClipInFiles(string actor, string clip) => FindAnimation(actor, clip) is string seq && ReadSequence(seq).Body is string body && Resolve(body) != null;

        readonly Dictionary<string, bool> _hasModel = new Dictionary<string, bool>(StringComparer.Ordinal), _hasSet = new Dictionary<string, bool>(StringComparer.Ordinal);

        static bool Cached(Dictionary<string, bool> cache, string actor, Func<string, bool> find)
        {
            if (actor == null) return false;
            lock (cache) if (cache.TryGetValue(actor, out bool have)) return have;
            bool found = find(actor);
            lock (cache) cache[actor] = found;
            return found;
        }

        // A path as the files write it ("Actors/ch0091_00_shirona/Motions/x.lmd") on disk, or null when it isn't there.
        public string Resolve(string actorPath)
        {
            if (string.IsNullOrEmpty(actorPath)) return null;
            string p = actorPath.Replace('\\', '/');
            if (p.StartsWith("Actors/", StringComparison.Ordinal)) p = p.Substring(7);
            string full = Path.Combine(Trainers, p.Replace('/', Path.DirectorySeparatorChar));
            return File.Exists(full) ? full : null;
        }

        public byte[] Read(string actorPath)
        {
            string p = Resolve(actorPath);
            return p != null ? File.ReadAllBytes(p) : null;
        }

        // A data stamp for caches made from these files: the actor folders' count and the newest ActorConfig's date (read once:
        // a scan of every actor folder).
        public string Stamp
        {
            get
            {
                if (_stamp != null) return _stamp;
                var configs = Directory.Exists(Trainers) ? Directory.GetFiles(Trainers, "ActorConfig.json", SearchOption.AllDirectories) : new string[0];
                long newest = configs.Length == 0 ? 0 : configs.Max(f => File.GetLastWriteTimeUtc(f).Ticks);
                return _stamp = $"{configs.Length}-{newest}";
            }
        }
        string _stamp;

        // ---- ActorConfig.json ----

        static readonly Regex AnimationsList = new Regex("\"Animations\"\\s*:\\s*\\[(?<list>[^\\]]*)\\]", RegexOptions.Compiled);
        static readonly Regex AnimationEntry = new Regex("(?<id>\\d+)\\s*,\\s*\"s:(?<path>[^\"]+)\"", RegexOptions.Compiled);

        // The actor's animations: id (10 the idle, 30 the join, 10001 the battle start...) -> the .animseq path as the
        // files write it (in the order the file lists them).
        public List<(int Id, string Path)> Animations(string actor)
        {
            var list = new List<(int, string)>();
            string file = Path.Combine(Trainers, actor ?? "", "ActorConfig.json");
            if (!File.Exists(file)) return list;
            var m = AnimationsList.Match(File.ReadAllText(file, Encoding.UTF8));
            if (!m.Success) return list;
            foreach (Match e in AnimationEntry.Matches(m.Groups["list"].Value))
                list.Add((int.Parse(e.Groups["id"].Value), e.Groups["path"].Value));
            return list;
        }

        // A clip of the actor by its name's end ("idle" -> ..._110_idle.animseq, "start_battle", "222_pose_03_battlefin")
        // or its id ("10", "30"): the .animseq path (the lowest id when several match), or null.
        public string FindAnimation(string actor, string clip)
        {
            var all = Animations(actor);
            if (int.TryParse(clip, out int id)) return all.Where(a => a.Id == id).Select(a => a.Path).FirstOrDefault();
            string suffix = "_" + clip + ".animseq";
            return all.Where(a => a.Path.EndsWith(suffix, StringComparison.Ordinal)).OrderBy(a => a.Id).Select(a => a.Path).FirstOrDefault();
        }

        // ---- SFF files: their strings ----

        // Every string an SFF file holds (each length-prefixed and NUL-terminated; printable ASCII runs of 2 or more).
        public static List<string> SffStrings(byte[] sff)
        {
            var list = new List<string>();
            if (sff == null) return list;
            int start = -1;
            for (int i = 0; i <= sff.Length; i++)
            {
                bool printable = i < sff.Length && sff[i] >= 0x20 && sff[i] < 0x7F;
                if (printable) { if (start < 0) start = i; continue; }
                if (start >= 0 && i - start >= 2) list.Add(Encoding.ASCII.GetString(sff, start, i - start));
                start = -1;
            }
            return list;
        }

        // What an .animseq plays: the body clip (.lmd) and its face clip (_uv.lmd), as the files write their paths; and the
        // models it attaches (the Poke Ball on REffBall / LEffBall: "bone=figure").
        public sealed class Sequence
        {
            public string Body, Face;
            public readonly List<string> Attached = new List<string>();
        }

        public Sequence ReadSequence(string animseqPath)
        {
            var seq = new Sequence();
            var strings = SffStrings(Read(animseqPath));
            foreach (var raw in strings)
            {
                string s = Clean(raw);
                if (!s.EndsWith(".lmd", StringComparison.Ordinal)) continue;
                // (a face clip: the body clip's own "<clip>_uv.lmd", or an expression "<actor>_310_uv_03.lmd" the sequence
                // plays beside its body clip, as 222_pose_03_battlefin does)
                if (s.EndsWith("_uv.lmd", StringComparison.Ordinal) || Regex.IsMatch(s, "_uv_[0-9]+\\.lmd$")) seq.Face ??= s;
                else seq.Body ??= s;
            }
            for (int i = 0; i + 1 < strings.Count; i++)
                if ((strings[i] == "REffBall" || strings[i] == "LEffBall" || strings[i].EndsWith("EffBall", StringComparison.Ordinal)) && strings[i + 1].Contains(".figure"))
                    seq.Attached.Add(strings[i] + "=" + Clean(strings[i + 1]));
            return seq;
        }

        // An SFF string as a path: from "Actors/" on (the length byte before it reads as a character when printable).
        static string Clean(string s)
        {
            int a = s.IndexOf("Actors/", StringComparison.Ordinal);
            return a > 0 ? s.Substring(a) : s;
        }

        // ---- The model ----

        // The actor's model: its .lmd and its material files in the order the .model lists them (Models/<actor>.model;
        // without one, Models/<actor>.lmd and Models/Materials/*.material).
        public sealed class ModelFiles
        {
            public string Lmd;
            public readonly List<string> Materials = new List<string>();
            public string FaceMaterial; // the material the face clips' "uv0" drives (the .figure's), or null
        }

        public ModelFiles Model(string actor)
        {
            var files = new ModelFiles();
            string models = Path.Combine(Trainers, actor, "Models");
            var model = Path.Combine(models, actor + ".model");
            if (File.Exists(model))
            {
                foreach (var raw in SffStrings(File.ReadAllBytes(model)))
                {
                    string s = Clean(raw);
                    if (s.EndsWith(".lmd", StringComparison.Ordinal)) files.Lmd ??= s;
                    else if (s.EndsWith(".material", StringComparison.Ordinal) && s.StartsWith("Actors/", StringComparison.Ordinal)) files.Materials.Add(s);
                }
            }
            if (files.Lmd == null && File.Exists(Path.Combine(models, actor + ".lmd"))) files.Lmd = $"Actors/{actor}/Models/{actor}.lmd";
            if (files.Materials.Count == 0 && Directory.Exists(Path.Combine(models, "Materials")))
                foreach (var m in Directory.GetFiles(Path.Combine(models, "Materials"), "*.material").OrderBy(f => f, StringComparer.Ordinal))
                    files.Materials.Add($"Actors/{actor}/Models/Materials/{Path.GetFileName(m)}");
            var figure = Path.Combine(models, actor + ".figure");
            if (File.Exists(figure))
            {
                var strings = SffStrings(File.ReadAllBytes(figure)).Select(Clean).ToList();
                int uv = strings.IndexOf("uv0");
                // (a name of 32 or more characters has a printable length byte in front: the name from "M_" on)
                int at = uv > 0 ? strings[uv - 1].IndexOf("M_", StringComparison.Ordinal) : -1;
                if (at >= 0 && at <= 1) files.FaceMaterial = strings[uv - 1].Substring(at);
            }
            return files;
        }

        // (mtr4) The actor's spring deformation (.deform, NaDynamicsDeformation: MastersDynamics) as the files write its path: the
        // one its .figure names, else Models/<actor>.deform; null when there is none.
        public string DeformOf(string actor)
        {
            if (!Has(actor)) return null;
            string models = Path.Combine(Trainers, actor, "Models");
            var figure = Path.Combine(models, actor + ".figure");
            if (File.Exists(figure))
                foreach (var raw in SffStrings(File.ReadAllBytes(figure)))
                {
                    string s = Clean(raw);
                    if (s.EndsWith(".deform", StringComparison.Ordinal) && s.StartsWith("Actors/", StringComparison.Ordinal) && Resolve(s) != null) return s;
                }
            return File.Exists(Path.Combine(models, actor + ".deform")) ? $"Actors/{actor}/Models/{actor}.deform" : null;
        }

        // A .material file: its shader (the GLSL pair's path without extension) and its textures by slot (u_texture0..3 ->
        // the .ktx path as the files write it).
        public sealed class MaterialFile
        {
            public string Name, Shader;
            public readonly SortedDictionary<int, string> Textures = new SortedDictionary<int, string>();
            // (mtr8) The material's render state as the game draws it (its FlexBuffer's render-state list, mtr8 reading:
            // [.., 6] cull on, [.., 7] the face culled, 2 = back; constant over all 2,377 of the owner's materials, so the
            // game culls back faces everywhere): whether back faces are culled; null when the list isn't there.
            public bool? CullBack;
        }

        public MaterialFile ReadMaterial(string materialPath)
        {
            var data = Read(materialPath);
            if (data == null) return null;
            var mat = new MaterialFile { Name = Path.GetFileNameWithoutExtension(materialPath) };
            var strings = SffStrings(data);
            for (int i = 0; i < strings.Count; i++)
            {
                string s = Clean(strings[i]);
                if (s.Contains("/Shaders/") && mat.Shader == null) mat.Shader = s;
                var slot = Regex.Match(strings[i], "^u_texture(\\d)$");
                if (slot.Success && i + 1 < strings.Count)
                {
                    string tex = Clean(strings[i + 1]);
                    if (tex.EndsWith(".ktx", StringComparison.Ordinal)) mat.Textures[int.Parse(slot.Groups[1].Value)] = tex;
                }
            }
            try
            {
                // (the tree's own lists: the uniforms' list, then the render state, the one of over 20 values)
                var tree = Formats.FlexBuffer.List(Formats.FlexBuffer.At(Formats.FlexBuffer.At(Formats.FlexBuffer.Read(data), 0), 2));
                var state = tree?.OfType<List<object>>().FirstOrDefault(l => l.Count > 20);
                if (state != null) mat.CullBack = Formats.FlexBuffer.Flag(state[6]) && Formats.FlexBuffer.Integer(state[7]) == 2;
            }
            catch (Exception) { }
            return mat;
        }

        // Whether a material's fragment program writes its alpha (the blended family: glasses, scarves, mantles); the others
        // force alpha to 1.
        public bool ShaderBlends(string shaderPath)
        {
            var fsh = Read(shaderPath + ".fsh");
            return fsh != null && Encoding.ASCII.GetString(fsh).Contains("o_color0.w = s_answer.w");
        }

        // Whether a material's fragment program samples only its colour (the unlit family: mouths, eye whites).
        public bool ShaderUnlit(string shaderPath)
        {
            var fsh = Read(shaderPath + ".fsh");
            return fsh != null && !Encoding.ASCII.GetString(fsh).Contains("u_texture1");
        }
    }
}
