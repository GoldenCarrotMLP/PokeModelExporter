using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PokeModelExporter.Formats;

namespace PokeModelExporter.Sword
{
    // The player's own extracted Sword/Shield RomFS (Documents/PokeSim/Games/sword-shield/<base|update>/bin/...): files by
    // their path under bin/ (the update's copy first), the Pokemon catalog (pokemon/table/poke_resource_table.gfbpmcatalog:
    // species, form, gender -> archive/pokemon/<model>.gfpak; the archives are not named by Dex number), the level-up
    // learnsets (pml/waza_oboe/wazaoboe_total.bin: per personal entry 0x104 bytes of u16 move, u16 level pairs ended by
    // 0xFFFF; personal entries past the Dex are the formes: pml/personal/personal_total.bin, 0xB0 bytes each, u16 at 0x1E
    // the first forme's entry, u8 at 0x20 the forme count) and each model's archive (SwshPack).
    public sealed class SwshGame : IDisposable
    {
        readonly List<string> _roots; // <game>/update/bin, <game>/base/bin (or <game>/bin, <game>/romfs/bin)
        public readonly Oodle Oodle;

        public sealed class Model
        {
            public int Species, Form, Gender;
            public bool Shiny;
            public string Archive; // bin-relative path of its .gfpak
            public string Name => Path.GetFileNameWithoutExtension(Archive); // e.g. pm0956_00_00
        }

        public readonly List<Model> Models = new List<Model>();
        // The Gigantamax models (pokemon/table/gpoke_resource_table.gfbpmcatalog, the same layout): species and the form
        // they Gigantamax from (Toxtricity's two forms and Alcremie's nine share one model; Urshifu's two have one each).
        // Eternatus's entry here is Eternamax (pm0940_81_00), which the main catalog lists as its form 1 too.
        public readonly List<Model> GmaxModels = new List<Model>();

        SwshGame(List<string> roots, Oodle oodle)
        {
            _roots = roots;
            Oodle = oodle;
            ReadCatalog(Read("pokemon/table/poke_resource_table.gfbpmcatalog"), Models);
            var gmax = Read("pokemon/table/gpoke_resource_table.gfbpmcatalog");
            if (gmax != null) ReadCatalog(gmax, GmaxModels);
        }

        // gfbpmcatalog (PokeDocs SWSH Archive/gfbpmcatalog.fbs): { version, models: [{ meta { species, form, gender,
        // shiny }, model path, config path, archive path, clips }] }.
        static void ReadCatalog(byte[] catalog, List<Model> into)
        {
            var root = FbTable.Root(catalog);
            var models = root.Vector(1);
            for (int i = 0; i < models.Length; i++)
            {
                var m = models.Table(i);
                var meta = m.Table(0);
                string archive = m.String(3) ?? "";
                if (archive.StartsWith("bin/")) archive = archive.Substring(4);
                into.Add(new Model { Species = meta.U16(0), Form = meta.U16(1), Gender = meta.U8(2), Shiny = meta.U8(3) != 0, Archive = archive });
            }
        }

        // The Gigantamax model of a species' form (null: none).
        public Model FindGmax(int species, int form, int gender) =>
            GmaxModels.FirstOrDefault(m => m.Species == species && m.Form == form && m.Gender == gender && !m.Shiny)
            ?? GmaxModels.FirstOrDefault(m => m.Species == species && m.Form == form && !m.Shiny);

        // A species' form's base stats in the game's personal table (HP, Atk, Def, SpA, SpD, Spe: Showdown's order), null
        // when the game doesn't have it. Entries 0xB0 bytes: stats at 0..5 as HP, Atk, Def, Spe, SpA, SpD; u16 at 0x1E the
        // first forme's entry, u8 at 0x20 the forme count (as Learners reads them).
        public int[] Stats(int species, int form)
        {
            var personal = _personal ??= Read("pml/personal/personal_total.bin") ?? new byte[0];
            int entries = personal.Length / 0xB0;
            if (species <= 0 || species >= entries) return null;
            int index = species;
            if (form > 0)
            {
                int first = BitConverter.ToUInt16(personal, species * 0xB0 + 0x1E), count = personal[species * 0xB0 + 0x20];
                if (first == 0 || form >= count || first + form - 1 >= entries) return null;
                index = first + form - 1;
            }
            int p = index * 0xB0;
            return new int[] { personal[p], personal[p + 1], personal[p + 2], personal[p + 4], personal[p + 5], personal[p + 3] };
        }
        byte[] _personal;

        // Null when the folder holds no Sword/Shield files. oodlePath: the player's oo2core DLL (some archives use Oodle).
        public static SwshGame TryOpen(string gameFolder, string oodlePath)
        {
            if (gameFolder == null || !Directory.Exists(gameFolder)) return null;
            var roots = new List<string>();
            foreach (var sub in new[] { "update/bin", "base/bin", "romfs/bin", "bin" })
            {
                string p = Path.Combine(gameFolder, sub);
                if (Directory.Exists(p)) roots.Add(p);
            }
            if (!roots.Any(r => File.Exists(Path.Combine(r, "pokemon", "table", "poke_resource_table.gfbpmcatalog")))) return null;
            return new SwshGame(roots, oodlePath != null && File.Exists(oodlePath) ? new Oodle(oodlePath) : null);
        }

        // A file by its path under bin/ (null when missing).
        public byte[] Read(string path)
        {
            string p = FindFile(path);
            return p != null ? File.ReadAllBytes(p) : null;
        }

        public string FindFile(string path)
        {
            foreach (var r in _roots)
            {
                string p = Path.Combine(r, path);
                if (File.Exists(p)) return p;
            }
            return null;
        }

        // Every file of a folder under bin/ (the update's copy of a name wins): name -> full path.
        public SortedDictionary<string, string> Folder(string path, string pattern)
        {
            var files = new SortedDictionary<string, string>(StringComparer.Ordinal);
            foreach (var r in _roots)
            {
                string d = Path.Combine(r, path);
                if (!Directory.Exists(d)) continue;
                foreach (var f in Directory.GetFiles(d, pattern))
                    if (!files.ContainsKey(Path.GetFileName(f))) files[Path.GetFileName(f)] = f;
            }
            return files;
        }

        // A data stamp for caches made from these files: the catalog's and the sequences folder's size and date.
        public string Stamp
        {
            get
            {
                var fi = new FileInfo(FindFile("pokemon/table/poke_resource_table.gfbpmcatalog"));
                return $"{fi.Length}-{fi.LastWriteTimeUtc.Ticks}";
            }
        }

        // The model of a species, form and gender (not shiny: SwSh's shiny models share the archive and skeleton).
        public Model Find(int species, int form, int gender) =>
            Models.FirstOrDefault(m => m.Species == species && m.Form == form && m.Gender == gender && !m.Shiny)
            ?? Models.FirstOrDefault(m => m.Species == species && m.Form == form && !m.Shiny);

        public SwshPack OpenPack(Model model)
        {
            var data = Read(model.Archive);
            return data == null ? null : SwshPack.Open(data, model.Name, Oodle);
        }

        // The height (metres) the battle shows a species' form at, from its model's config (SwshPack.BattleSize); 0 when
        // unknown. Eternamax (890 form 1): 66 m, which Eternabeam's own scene frames.
        public float BattleHeight(int species, int form)
        {
            var m = Find(species, form, 0);
            return m != null ? OpenPack(m)?.BattleSize.Battle ?? 0 : 0;
        }

        // Which Pokemon learn each move by level-up: move -> (species, form) list (forms from the personal table's formes).
        Dictionary<int, List<(int Species, int Form)>> _learners;

        public IReadOnlyDictionary<int, List<(int Species, int Form)>> Learners
        {
            get
            {
                if (_learners != null) return _learners;
                _learners = new Dictionary<int, List<(int, int)>>();
                var learn = Read("pml/waza_oboe/wazaoboe_total.bin");
                var personal = Read("pml/personal/personal_total.bin");
                if (learn == null || personal == null) return _learners;
                int entries = Math.Min(learn.Length / 0x104, personal.Length / 0xB0);
                // Formes: entry FormStatsIndex + (form - 1) for form >= 1.
                var formOf = new Dictionary<int, (int, int)>();
                for (int sp = 1; sp < entries; sp++)
                {
                    int first = BitConverter.ToUInt16(personal, sp * 0xB0 + 0x1E), count = personal[sp * 0xB0 + 0x20];
                    if (first == 0 || first <= sp) continue;
                    for (int f = 1; f < count && first + f - 1 < entries; f++) formOf[first + f - 1] = (sp, f);
                }
                for (int i = 1; i < entries; i++)
                {
                    var who = formOf.TryGetValue(i, out var sf) ? sf : (i, 0);
                    for (int p = i * 0x104; p + 4 <= (i + 1) * 0x104; p += 4)
                    {
                        int move = BitConverter.ToInt16(learn, p);
                        if (move == -1) break;
                        if (!_learners.TryGetValue(move, out var list)) _learners[move] = list = new List<(int, int)>();
                        if (!list.Contains(who)) list.Add(who);
                    }
                }
                return _learners;
            }
        }

        // Whether a model's archive has a clip file (by its name hash, without reading the clips).
        public bool HasClip(Model model, string clip)
        {
            string path = FindFile(model.Archive);
            if (path == null) return false;
            var hashes = SwshPack.NameHashes(path);
            return hashes.Contains(Gfpak.Hash(model.Name + "_" + clip + ".gfbanm"));
        }

        public void Dispose() => Oodle?.Dispose();
    }

    // One Pokemon model's archive: its skeleton (gfbmdl), materials' textures and clips by name (the battle, field and
    // camp .gfbanmcfg lists).
    public sealed class SwshPack
    {
        public Gfpak Archive;
        public string Model;               // e.g. pm0956_00_00
        public List<SwshReaders.Bone> Bones;
        public byte[] ModelFile;
        public List<(string Name, string File)> Resources = new List<(string, string)>();
        public int Configs;
        public Dictionary<string, Gfpak.Entry> Clips = new Dictionary<string, Gfpak.Entry>();

        public static SwshPack Open(byte[] data, string model, Oodle oodle, Action<string> warn = null)
        {
            var pak = new Gfpak(data, oodle);
            var pack = new SwshPack { Archive = pak, Model = model };
            foreach (var e in pak.Entries)
            {
                byte[] d;
                try { d = pak.Read(e); } catch (Exception x) { warn?.Invoke($"entry {e.Index}: {x.Message}"); continue; }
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

        public byte[] ReadClip(string name) => Clips.TryGetValue(name, out var e) ? Archive.Read(e) : null;

        // A file of the archive by name (textures: "<model>_Eye_col.bntx"), null when missing.
        public byte[] ReadNamed(string name)
        {
            var e = Archive.Find(name);
            return e != null ? Archive.Read(e) : null;
        }

        // The model's own height and the height the battle shows it at, in metres ((0, 0) = unknown): fields 8 and 9 of its
        // config <model>.gfbpokecfg, in centimetres. The battle draws the model at battle / model of its size: about the
        // Pokedex's size for most (Urshifu 190 / 225 cm, Cinderace 145 / 179), far smaller for the giants (Eternatus 320 of
        // its 2231 cm model). The sequences' shots on a Pokemon's "home" are measured in that frame (MoveFxPlayer.DisplayScale).
        public (float Model, float Battle) BattleSize
        {
            get
            {
                var d = ReadNamed(Model + ".gfbpokecfg");
                if (d == null) return (0, 0);
                try { var t = FbTable.Root(d); return t.Has(8) && t.Has(9) ? (t.F32(8) * 0.01f, t.F32(9) * 0.01f) : (0, 0); }
                catch (Exception) { return (0, 0); }
            }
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

        // The name hashes of an archive's files, read from its header only (Gfpak's layout: the folder tables).
        public static HashSet<ulong> NameHashes(string path)
        {
            // The whole archive is read: GFLXPACK keeps its tables at the front but their offsets anywhere; archives are a
            // few MB and this runs once per species when the signature index is made.
            var pak = new Gfpak(File.ReadAllBytes(path));
            return new HashSet<ulong>(pak.Entries.Select(e => e.NameHash));
        }

        // The materials (gfbmdl field 6, PokeDocs SWSH Model/Material.fbs: name 0, ..., textures 11 [Texture { sampler
        // name, texture index }]) and their texture files (field 2): material -> (sampler -> texture name).
        public Dictionary<string, Dictionary<string, string>> MaterialTextures()
        {
            var result = new Dictionary<string, Dictionary<string, string>>();
            if (ModelFile == null) return result;
            var root = FbTable.Root(ModelFile);
            var files = root.Vector(2);
            var mats = root.Vector(6);
            for (int i = 0; i < mats.Length; i++)
            {
                var m = mats.Table(i);
                var map = new Dictionary<string, string>();
                var tex = m.Vector(11);
                for (int k = 0; k < tex.Length; k++)
                {
                    var t = tex.Table(k);
                    int index = (int)t.U32(1);
                    if (index >= 0 && index < files.Length) map[t.String(0) ?? k.ToString()] = files.String(index);
                }
                result[m.String(0) ?? i.ToString()] = map;
            }
            return result;
        }
    }
}
