using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PokeModelExporter.Formats;

namespace PokeModelExporter.Sword
{
    // The player's own extracted Let's Go Pikachu / Eevee RomFS (Documents/PokeSim/Games/lets go pikachu/romFS/bin/...; lgpe1
    // 2026-12-08, owner: "lets add support for lets go games the same way others are set"). The same archive family as
    // Sword/Shield's (GFLXPACK archives, FlatBuffers models and clips: SwshPack, SwshModelReader, SwshReaders read them; LZ4
    // only, no Oodle); where Let's Go differs (our own reading of the files, lgpe1):
    //   - the catalog pokemon/table/poke_resource_table.gfbpmcatalog keeps its models in field 0 (Sword/Shield: 1), each flat:
    //     { species u16 (0), form u16 (1), gender u8 (2), shiny u8 (3), model path (4), config path (5), archive path (6),
    //     clip lists [{ name, gfbanmcfg path }] (7) } (Sword/Shield: a meta table at 0). The shiny model is a second .gfbmdl
    //     in the same archive (<model>_rare.gfbmdl), its textures <name>_rare.
    //   - the personal table pokelib/personal/personal_total.bin has Gen 7's rows: 0x54 bytes, stats 0..5 HP, Atk, Def, Spe,
    //     SpA, SpD, types at 6 / 7, the first forme's row u16 at 0x1C, the forme count at 0x20.
    //   - the partners (Pikachu-Starter, Eevee-Starter: the catalog's Pikachu form 8 / Eevee form 1 point at the plain
    //     pm0025_00 / pm0133_00 archives) are the partner models of archive/chara/data/bd/ (bd0001_00_pikachu,
    //     bd0002_00_eievui; one model with both tails: <id>_00_tailSkin_vis the male's, <id>_01_tailSkin_vis the female's heart
    //     tip; bd0001_01_pikachu / bd0002_01_eievui hold the female's own battle clips, not used: the male's play on her).
    public sealed class LgpeGame
    {
        // The cache folder's name and the game's name in logs, actor.json "game".
        public const string Game = "lets-go";

        readonly List<string> _roots; // <game>/romFS/bin (or romfs/bin, RomFS/bin, bin)

        public sealed class Model
        {
            public int Species, Form, Gender;
            public bool Shiny;
            public string Archive;       // bin-relative path of its .gfpak
            public string ModelName;     // the .gfbmdl's name without its extension: "pm0019_00", "pm0019_00_rare", "bd0001_00"
            public bool Partner;         // a partner model (archive/chara/data/bd)
            public string Name => Path.GetFileNameWithoutExtension(Archive); // "pm0019_00", "bd0001_00_pikachu"
            public string Short => Partner ? Name.Substring(0, 9) : Name;     // the clips' and textures' prefix
        }

        public readonly List<Model> Models = new List<Model>();

        // The partners: Showdown's Pikachu-Starter is Pikachu's form 8, Eevee-Starter Eevee's form 1 (the games' numbering).
        public static readonly (int Species, int Form, string Archive)[] Partners =
        {
            (25, 8, "archive/chara/data/bd/bd0001_00_pikachu.gfpak"),
            (133, 1, "archive/chara/data/bd/bd0002_00_eievui.gfpak"),
        };

        LgpeGame(List<string> roots)
        {
            _roots = roots;
            var root = FbTable.Root(Read("pokemon/table/poke_resource_table.gfbpmcatalog"));
            var models = root.Vector(0);
            for (int i = 0; i < models.Length; i++)
            {
                var m = models.Table(i);
                string archive = m.String(6) ?? "", model = m.String(4) ?? "";
                if (archive.StartsWith("bin/", StringComparison.Ordinal)) archive = archive.Substring(4);
                Models.Add(new Model
                {
                    Species = m.U16(0), Form = m.U16(1), Gender = m.U8(2), Shiny = m.U8(3) != 0, Archive = archive,
                    ModelName = Path.GetFileNameWithoutExtension(model),
                });
            }
        }

        // The game's folder under the games folder: the owner's "lets go pikachu", or "lets go eevee", "lets-go", "letsgo"...:
        // any folder whose name without spaces, dashes, underscores and apostrophes starts with "letsgo". Null: none.
        public static string FindFolder(string games)
        {
            if (games == null || !Directory.Exists(games)) return null;
            foreach (var preferred in new[] { "lets go pikachu", "lets go eevee", "lets-go" })
                if (Directory.Exists(Path.Combine(games, preferred))) return Path.Combine(games, preferred);
            foreach (var dir in Directory.GetDirectories(games).OrderBy(d => d, StringComparer.Ordinal))
            {
                string n = new string(Path.GetFileName(dir).ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
                if (n.StartsWith("letsgo", StringComparison.Ordinal)) return dir;
            }
            return null;
        }

        // Null when the folder holds no Let's Go files (its catalog under one of the bin folders).
        public static LgpeGame TryOpen(string gameFolder)
        {
            if (gameFolder == null || !Directory.Exists(gameFolder)) return null;
            var roots = new List<string>();
            foreach (var sub in new[] { "romFS/bin", "romfs/bin", "RomFS/bin", "update/bin", "base/bin", "bin" })
            {
                string p = Path.Combine(gameFolder, sub);
                if (Directory.Exists(p) && !roots.Any(r => string.Equals(Path.GetFullPath(r), Path.GetFullPath(p), StringComparison.OrdinalIgnoreCase))) roots.Add(p);
            }
            if (!roots.Any(r => File.Exists(Path.Combine(r, "pokemon", "table", "poke_resource_table.gfbpmcatalog")))) return null;
            return new LgpeGame(roots);
        }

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

        // Every file of a folder under bin/: name -> full path.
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

        // A data stamp for caches made from these files: the catalog's and the personal table's size and date.
        public string Stamp
        {
            get
            {
                var c = new FileInfo(FindFile("pokemon/table/poke_resource_table.gfbpmcatalog"));
                string personal = FindFile("pokelib/personal/personal_total.bin");
                var p = personal != null ? new FileInfo(personal) : null;
                return $"{c.Length}-{c.LastWriteTimeUtc.Ticks}" + (p != null ? $"-{p.Length}" : "");
            }
        }

        // The model of a species' form and gender (the partners' own for Pikachu-Starter / Eevee-Starter), shiny or not; null:
        // none. A gender without a model of its own takes the other's.
        public Model Find(int species, int form, int gender, bool shiny = false)
        {
            foreach (var (s, f, archive) in Partners)
                if (s == species && f == form)
                    return FindFile(archive) == null ? null : new Model
                    {
                        Species = s, Form = f, Gender = gender, Shiny = false, Archive = archive, Partner = true,
                        ModelName = Path.GetFileNameWithoutExtension(archive).Substring(0, 9),
                    };
            return Models.FirstOrDefault(m => m.Species == species && m.Form == form && m.Gender == gender && m.Shiny == shiny)
                ?? Models.FirstOrDefault(m => m.Species == species && m.Form == form && m.Shiny == shiny);
        }

        // Whether a species' form has a female model of its own (its own archive, or a partner's female tail).
        public bool HasFemale(int species, int form)
        {
            if (Partners.Any(p => p.Species == species && p.Form == form)) return true;
            var male = Find(species, form, 0);
            var female = Models.FirstOrDefault(m => m.Species == species && m.Form == form && m.Gender == 1 && !m.Shiny);
            return male != null && female != null && female.Archive != male.Archive;
        }

        // Gen 7's personal rows (0x54 bytes).
        const int Row = 0x54;
        byte[] _personal;
        static readonly string[] TypeNames = { "Normal", "Fighting", "Flying", "Poison", "Ground", "Rock", "Bug", "Ghost", "Steel", "Fire", "Water", "Grass", "Electric", "Psychic", "Ice", "Dragon", "Dark", "Fairy" };

        int PersonalRow(int species, int form)
        {
            var personal = _personal ??= Read("pokelib/personal/personal_total.bin") ?? new byte[0];
            int rows = personal.Length / Row;
            if (species <= 0 || species >= rows) return -1;
            if (form == 0) return species;
            int first = BitConverter.ToUInt16(personal, species * Row + 0x1C), count = personal[species * Row + 0x20];
            if (first == 0 || form >= count || first + form - 1 >= rows) return -1;
            return first + form - 1;
        }

        // A species' form's base stats in Showdown's order (HP, Atk, Def, SpA, SpD, Spe), null when the game hasn't it.
        public int[] Stats(int species, int form)
        {
            int row = PersonalRow(species, form);
            if (row < 0) return null;
            int p = row * Row;
            return new int[] { _personal[p], _personal[p + 1], _personal[p + 2], _personal[p + 4], _personal[p + 5], _personal[p + 3] };
        }

        // Its types as Showdown names them (one when both are the same), null when the game hasn't it.
        public string[] Types(int species, int form)
        {
            int row = PersonalRow(species, form);
            if (row < 0) return null;
            int a = _personal[row * Row + 6], b = _personal[row * Row + 7];
            if (a >= TypeNames.Length || b >= TypeNames.Length) return null;
            return a == b ? new[] { TypeNames[a] } : new[] { TypeNames[a], TypeNames[b] };
        }

        // A model's archive with its clips from every clip list it has (SwshPack: battle, field, capture, app...), the
        // partners' face clips under the Pokemon's names (ClipKey).
        public SwshPack OpenPack(Model model, Action<string> warn = null)
        {
            var data = Read(model.Archive);
            if (data == null) return null;
            var pack = SwshPack.Open(data, model.Short, null, warn);
            foreach (var key in pack.Clips.Keys.ToList())
                if (ClipKey(key) != key && !pack.Clips.ContainsKey(ClipKey(key))) pack.Clips[ClipKey(key)] = pack.Clips[key];
            return pack;
        }

        // The partners' clips are named as the people's: "zz9999_eye01" for the Pokemon's "eye01".
        public static string ClipKey(string clip) =>
            clip == "zz9999_eye01" ? "eye01" : clip == "zz9999_mouth01" ? "mouth01" : clip;
    }
}
