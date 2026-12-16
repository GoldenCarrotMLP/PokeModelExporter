using System;
using System.Collections.Generic;
using System.IO;
using PokeModelExporter.Formats;

namespace PokeModelExporter.Ctr
{
    // Ultra Sun/Moon's trainers (the extracted RomFS's GARCs) with their names and classes from the game's English text, in
    // PokeSim's trainer format (PokeSim's Assets/Scripts/Battle/Core/BossRush/GameTrainers.cs is its one definition; written by
    // the caller as trainers-usum.json). Our own reader, from looking at the files (PokeSim's Docs/usum-research.md
    // "Trainers"):
    //
    //   a/1/0/5  trainer classes, one 20-byte record per class (223)
    //   a/1/0/6  trainer data, one 20-byte record per trainer (653; 0 is empty):
    //            0x00 u8 class, 0x03 u8 Pokemon count, 0x04 u16[4] items the trainer uses, 0x0C u32 AI flags, 0x11 u8 prize
    //            multiplier (bytes 0x01-0x02, 0x0E-0x10 and 0x12-0x13 are zero in every record)
    //   a/1/0/7  trainer Pokemon, one file per trainer, 32 bytes per Pokemon. NOT LZ11 even when the first byte is 0x11 (a
    //            Pokemon with ability slot 1 and gender 1): read raw.
    //            0x00 u8 gender (low nibble: 0 the species' own, 1 male, 2 female) | ability (high nibble: 0 the game picks,
    //            1 first, 2 second, 3 hidden); 0x01 u8 nature (0 Hardy .. 24 Quirky); 0x02 u8[6] EVs (HP, Atk, Def, SpA, SpD, Spe); 0x08 u32 IVs, 5 bits
    //            each (HP, Atk, Def, SpA, SpD, Spe from the low bits; bit 30 set on one trainer's team only, meaning unknown); 0x0E u16 level; 0x10 u16 species (National Dex);
    //            0x12 u16 form; 0x14 u16 held item; 0x18 u16[4] moves (all zero: the game's level-up moves)
    //   a/0/1/7  personal data (0x54 per entry): abilities u8[3] at 0x18, the forms' first entry u16 at 0x1C, form count at 0x20
    //   a/0/3/2  English game text (GameText's format, no label tables): 40 items, 101 abilities, 109 trainer battle lines,
    //            110 trainer names, 111 class names
    //
    // Trainer ids are "tr<number>" (the record's index, three digits: tr023 is Hala's grand trial). The battle lines (file 109)
    // are not linked to trainers by any table in the files (the field scripts pick them), so the caller may pass a list of
    // line numbers per trainer (BattleLines, e.g. PokeSim's Assets/Data/BossRush/usum.json "lines"): lose = a line of the
    // trainer text (a/0/3/<language> file 109), start = (file, line) of the story text (a/0/4/<language>). The words are
    // decoded here from the player's own files; the list holds numbers only. Without one, "lines" stays empty. scene = the
    // talk right before the battle (owner 2026-12-16: "Read bosses lines for every boss that applies"): story file and the
    // boss's own lines in it, in the order said (the field scripts show them by line number), -> lines.startScene.
    public sealed class UsumTrainerImport
    {
        public const string ClassGarc = "a/1/0/5", DataGarc = "a/1/0/6", PokeGarc = "a/1/0/7", PersonalGarc = "a/0/1/7", TextGarc = "a/0/3/2";
        public const int ItemText = 40, AbilityText = 101, LineText = 109, NameText = 110, ClassText = 111;
        public const string StoryGarc = "a/0/4/2";

        // A trainer's battle lines by number (see the header): Lose a line of file 109, Start (story file, line); -1 = none.
        public sealed class BattleLine
        {
            public int Lose = -1, StartFile = -1, StartLine = -1, SceneFile = -1;
            public readonly List<int> SceneLines = new List<int>();
        }

        // Trainer index -> its lines (null: none known).
        public Dictionary<int, BattleLine> BattleLines;

        static readonly string[] Natures =
        {
            "Hardy", "Lonely", "Brave", "Adamant", "Naughty", "Bold", "Docile", "Relaxed", "Impish", "Lax",
            "Timid", "Hasty", "Serious", "Jolly", "Naive", "Modest", "Mild", "Quiet", "Bashful", "Rash",
            "Calm", "Gentle", "Sassy", "Careful", "Quirky",
        };

        readonly string _romfs;
        readonly Func<int, int, string> _speciesName;  // national dex, form -> Showdown species name (null = unknown)
        readonly Func<int, string> _moveName;          // move number -> Showdown move name (null = unknown)
        readonly Func<string, string> _itemName;       // the game's English item name -> Showdown item name (null = unknown)
        readonly Func<string, string> _abilityName;    // the game's English ability name -> Showdown ability name (null = unknown)
        readonly Func<string, bool> _isMegaStone;      // a Showdown item name -> it is a Mega stone
        public readonly List<string> Log = new List<string>();

        public UsumTrainerImport(string romfs, Func<int, int, string> speciesName, Func<int, string> moveName, Func<string, string> itemName,
            Func<string, string> abilityName, Func<string, bool> isMegaStone = null)
        {
            _romfs = romfs;
            _speciesName = speciesName;
            _moveName = moveName;
            _itemName = itemName;
            _abilityName = abilityName;
            _isMegaStone = isMegaStone ?? (_ => false);
        }

        // The extracted RomFS in a games folder that holds the trainer GARCs (<games>/ultra-sun-moon/[update|base]/RomFS), or null.
        public static string FindRomFs(string games)
        {
            if (games == null) return null;
            string root = Path.Combine(games, "ultra-sun-moon");
            foreach (var sub in new[] { "update", "base", "" })
                foreach (var romfs in new[] { Path.Combine(root, sub, "RomFS"), Path.Combine(root, sub, "romfs"), Path.Combine(root, sub) })
                    if (File.Exists(Garc(romfs, DataGarc)) && File.Exists(Garc(romfs, PokeGarc)) && File.Exists(Garc(romfs, TextGarc))) return romfs;
            return null;
        }

        static string Garc(string romfs, string path) => Path.Combine(romfs, path.Replace('/', Path.DirectorySeparatorChar));

        // A GARC's entries' first sub-files, raw (no LZ11 guess: trainer Pokemon files can start with 0x11).
        List<byte[]> Entries(string path)
        {
            var list = new List<byte[]>();
            foreach (var subs in Ctr.Garc.Read(Garc(_romfs, path))) list.Add(subs.Count > 0 ? subs[0] : Array.Empty<byte>());
            return list;
        }

        // One English text file's lines (empty when it doesn't read).
        static List<string> Text(List<List<byte[]>> text, int file)
        {
            var lines = new List<string>();
            if (file >= text.Count || text[file].Count == 0) return lines;
            try { foreach (var l in GameText.Read(Lz11.Maybe(text[file][0]), null)) lines.Add(l.Text ?? ""); }
            catch (Exception) { }
            return lines;
        }

        // The decoded text files the reader uses (tests and the research notes check them).
        public sealed class Texts
        {
            public List<string> Items, Abilities, Lines, Names, Classes;
        }

        public Texts ReadTexts()
        {
            var text = Ctr.Garc.Read(Garc(_romfs, TextGarc));
            return new Texts
            {
                Items = Text(text, ItemText), Abilities = Text(text, AbilityText), Lines = Text(text, LineText),
                Names = Text(text, NameText), Classes = Text(text, ClassText),
            };
        }

        public Dictionary<string, object> Run()
        {
            var classes = Entries(ClassGarc);
            var data = Entries(DataGarc);
            var pokes = Entries(PokeGarc);
            var personal = Entries(PersonalGarc);
            var t = ReadTexts();
            // (a sanity check on the text files' places: a different dump or region could number them differently)
            if (t.Abilities.Count < 2 || t.Abilities[1] != "Stench") Log.Add($"text {AbilityText} isn't the ability names (line 1: {(t.Abilities.Count > 1 ? t.Abilities[1] : "none")})");
            if (t.Items.Count < 2 || t.Items[1] != "Master Ball") Log.Add($"text {ItemText} isn't the item names");
            if (t.Names.Count != data.Count) Log.Add($"text {NameText} has {t.Names.Count} names for {data.Count} trainers");
            if (t.Classes.Count != classes.Count) Log.Add($"text {ClassText} has {t.Classes.Count} classes for {classes.Count} class records");

            var trainers = new List<object>();
            int pokemon = 0, unknownSpecies = 0, unknownMoves = 0, unknownItems = 0, unknownAbilities = 0;
            var unknownItemNames = new SortedSet<string>(StringComparer.Ordinal);
            for (int i = 1; i < data.Count; i++)
            {
                var d = data[i];
                if (d.Length < 20) continue;
                int count = d[3];
                var p = i < pokes.Count ? pokes[i] : Array.Empty<byte>();
                var team = new List<object>();
                for (int k = 0; k < count && (k + 1) * 32 <= p.Length; k++)
                {
                    int o = k * 32;
                    int national = U16(p, o + 0x10), form = U16(p, o + 0x12), level = U16(p, o + 0x0E);
                    if (national <= 0) continue;
                    string species = _speciesName(national, form);
                    if (species == null) { unknownSpecies++; Log.Add($"tr{i:000}: unknown species {national} form {form}"); continue; }
                    var moves = new List<object>();
                    for (int m = 0; m < 4; m++)
                    {
                        int move = U16(p, o + 0x18 + 2 * m);
                        if (move == 0) continue;
                        string moveName = _moveName(move);
                        if (moveName == null) { unknownMoves++; Log.Add($"tr{i:000}: unknown move {move}"); continue; }
                        moves.Add(moveName);
                    }
                    string item = "";
                    int itemNo = U16(p, o + 0x14);
                    if (itemNo > 0)
                    {
                        string english = itemNo < t.Items.Count ? t.Items[itemNo] : null;
                        item = english != null ? _itemName(english) : null;
                        if (item == null) { unknownItems++; unknownItemNames.Add($"{itemNo}={english}"); item = ""; }
                    }
                    int flags = p[o];
                    int slot = flags >> 4 & 0xF;
                    string slotKey = slot == 1 ? "0" : slot == 2 ? "1" : slot == 3 ? "H" : "";
                    string ability = "";
                    if (slotKey != "")
                    {
                        int abilityNo = Ability(personal, national, form, slot - 1);
                        string english = abilityNo > 0 && abilityNo < t.Abilities.Count ? t.Abilities[abilityNo] : null;
                        ability = english != null ? _abilityName(english) : null;
                        if (ability == null) { unknownAbilities++; Log.Add($"tr{i:000}: unknown ability {abilityNo} ({english})"); ability = ""; }
                    }
                    int nature = p[o + 1];
                    uint iv = U32(p, o + 0x08);
                    // (IVs and EVs in the format's order already: hp, atk, def, spa, spd, spe; the IVs' spread patterns show it: an
                    // attacker's 30s sit in atk and spe)
                    int Iv(int n) => (int)(iv >> (5 * n) & 31);
                    var gimmick = item.EndsWith(" Z", StringComparison.Ordinal) ? "z" : item.Length > 0 && _isMegaStone(item) ? "mega" : null;
                    var mon = new Dictionary<string, object>
                    {
                        ["species"] = species, ["national"] = (long)national, ["form"] = (long)form, ["level"] = (long)level,
                        ["gender"] = (flags & 0xF) == 1 ? "M" : (flags & 0xF) == 2 ? "F" : "",
                        ["shiny"] = false,
                        ["moves"] = moves, ["item"] = item, ["ability"] = ability, ["abilitySlot"] = slotKey,
                        ["nature"] = nature < Natures.Length ? Natures[nature] : "",
                        ["ivs"] = new List<object> { (long)Iv(0), (long)Iv(1), (long)Iv(2), (long)Iv(3), (long)Iv(4), (long)Iv(5) },
                        ["evs"] = new List<object> { (long)p[o + 2], (long)p[o + 3], (long)p[o + 4], (long)p[o + 5], (long)p[o + 6], (long)p[o + 7] },
                        ["teraType"] = "",
                        ["ball"] = "",
                    };
                    if (gimmick != null) mon["gimmick"] = gimmick;
                    team.Add(mon);
                    pokemon++;
                }
                if (team.Count == 0) continue;

                int cls = d[0];
                string name = i < t.Names.Count ? Plain(t.Names[i]) : "";
                var trainer = new Dictionary<string, object>
                {
                    ["id"] = $"tr{i:000}",
                    ["name"] = name,
                    ["nameLabel"] = name, // (the game has no name labels: the decoded name ties a person's teams together, Hau's eighteen)
                    ["classId"] = cls.ToString(),
                    ["class"] = cls < t.Classes.Count ? Plain(t.Classes[cls]) : "",
                    ["battle"] = "single", // (no record says: the field scripts choose doubles)
                    ["tera"] = false,
                    ["strong"] = false,
                    ["ai"] = "flags 0x" + U32(d, 0x0C).ToString("X"),
                    ["bgm"] = "",
                    ["intro"] = "",
                    ["lines"] = LinesOf(i, t.Lines),
                    ["team"] = team,
                };
                // Battle items the trainer uses (Hala's Super Potion), for the log readers; the format ignores unknown fields.
                var bag = new List<object>();
                for (int b = 0; b < 4; b++)
                {
                    int itemNo = U16(d, 4 + 2 * b);
                    if (itemNo > 0 && itemNo < t.Items.Count) bag.Add(_itemName(t.Items[itemNo]) ?? t.Items[itemNo]);
                }
                if (bag.Count > 0) trainer["bag"] = bag;
                trainers.Add(trainer);
            }
            Log.Add($"trdata: {trainers.Count} trainers, {pokemon} Pokemon ({unknownSpecies} unknown species, {unknownMoves} unknown moves, {unknownItems} unknown items, {unknownAbilities} unknown abilities)");
            if (unknownItemNames.Count > 0) Log.Add("items Showdown doesn't know: " + string.Join(", ", unknownItemNames));
            return new Dictionary<string, object> { ["format"] = 1L, ["game"] = "usum", ["trainers"] = trainers };
        }

        List<List<byte[]>> _story;
        readonly Dictionary<int, List<string>> _storyFiles = new Dictionary<int, List<string>>();

        // A trainer's start / lose lines from BattleLines, decoded from the player's text (only the ones that exist).
        Dictionary<string, object> LinesOf(int trainer, List<string> loseLines)
        {
            var said = new Dictionary<string, object>();
            if (BattleLines == null || !BattleLines.TryGetValue(trainer, out var b)) return said;
            if (b.Lose >= 0)
            {
                if (b.Lose < loseLines.Count && !string.IsNullOrEmpty(loseLines[b.Lose])) said["lose"] = loseLines[b.Lose];
                else Log.Add($"tr{trainer:000}: lose line {b.Lose} isn't in text {LineText} ({loseLines.Count} lines)");
            }
            if (b.StartFile >= 0)
            {
                if (_story == null) _story = Ctr.Garc.Read(Garc(_romfs, StoryGarc));
                if (!_storyFiles.TryGetValue(b.StartFile, out var file)) _storyFiles[b.StartFile] = file = Text(_story, b.StartFile);
                if (b.StartLine >= 0 && b.StartLine < file.Count && !string.IsNullOrEmpty(file[b.StartLine])) said["start"] = file[b.StartLine];
                else Log.Add($"tr{trainer:000}: start line {b.StartFile}:{b.StartLine} isn't in the story text");
            }
            if (b.SceneFile >= 0 && b.SceneLines.Count > 0)
            {
                if (_story == null) _story = Ctr.Garc.Read(Garc(_romfs, StoryGarc));
                if (!_storyFiles.TryGetValue(b.SceneFile, out var file)) _storyFiles[b.SceneFile] = file = Text(_story, b.SceneFile);
                var scene = new List<object>();
                foreach (int n in b.SceneLines)
                {
                    if (n >= 0 && n < file.Count && !string.IsNullOrEmpty(file[n])) scene.Add(file[n]);
                    else Log.Add($"tr{trainer:000}: scene line {b.SceneFile}:{n} isn't in the story text");
                }
                if (scene.Count > 0) said["startScene"] = scene;
            }
            return said;
        }

        // The ability number in one slot of a species' form (the personal table's form entries follow the base species').
        static int Ability(List<byte[]> personal, int national, int form, int slot)
        {
            if (national >= personal.Count) return 0;
            var entry = personal[national];
            if (entry.Length < 0x21) return 0;
            if (form > 0 && form < entry[0x20])
            {
                int at = U16(entry, 0x1C);
                if (at > 0 && at + form - 1 < personal.Count && personal[at + form - 1].Length >= 0x1B) entry = personal[at + form - 1];
            }
            return entry[0x18 + slot];
        }

        // A name with the game's placeholders (an unused trainer's "[VAR BDFF(..)]") left out.
        static string Plain(string s) => string.IsNullOrEmpty(s) || s.StartsWith("[VAR", StringComparison.Ordinal) ? "" : s;

        static int U16(byte[] b, int o) => o + 1 < b.Length ? b[o] | b[o + 1] << 8 : 0;
        static uint U32(byte[] b, int o) => o + 3 < b.Length ? (uint)(b[o] | b[o + 1] << 8 | b[o + 2] << 16 | b[o + 3] << 24) : 0;
    }
}
