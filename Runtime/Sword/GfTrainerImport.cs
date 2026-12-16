using System;
using System.Collections.Generic;
using PokeModelExporter.Formats;

namespace PokeModelExporter.Sword
{
    // Sword/Shield's and Let's Go Pikachu / Eevee's trainers (bin/trainer/: loose fixed-size records, no schema) with their
    // names, classes and battle lines from the game's English text (GameText), in PokeSim's trainer format (PokeSim's
    // Assets/Scripts/Battle/Core/BossRush/GameTrainers.cs is its one definition; Boss Rush). Our own reading of the files,
    // checked against teams whose contents are known (Leon, the Gym Leaders, Giovanni, Blue); public format notes
    // (Project Pokemon's Gen 8 trainer research) only for orientation.
    //
    // Both games keep one record per trainer index, the index naming the trainer through trainer_id_hash_table.tbl (an AHTB
    // label table: index i = "TRID_<NAME>", e.g. TRID_CHAMPION_01, TRID_ROCKETBOSS_02):
    //   trainer/trainer_data/trainer_data_NNN.bin   the trainer: 20 bytes (Sword/Shield), 23 bytes (Let's Go)
    //     0x00 u8  class (the trtype text line; Sword/Shield's trainer_type/trainer_type_NNN.bin: its intro effect at 0x98)
    //     0x02 u8  battle: 0 single, 1 double
    //     0x03 u8  Pokemon count
    //     0x04 u16 x4 the items the trainer uses (Full Restore 23...)
    //     0x0C u16 AI flags
    //     0x11 u8  prize money factor
    //     (Let's Go 0x14..0x16: three more bytes, a rank by trainer kind; not read)
    //   trainer/trainer_poke/trainer_poke_NNN.bin   the team: count x 32 bytes (Sword/Shield) or x 40 bytes (Let's Go)
    //     Sword/Shield                                   Let's Go
    //     0x00 u8  gender (low 4 bits: 0 the game's, 1 M,   0x00 u8  gender (0 the game's, 1 M, 2 F)
    //              2 F), ability (high 4 bits: 0 the game's,  0x01 u8  nature (Hardy 0 .. Quirky 24)
    //              1 first, 2 second, 3 hidden)            0x02 u8 x6 EVs (always 0)
    //     0x01 u8  nature (Hardy 0 .. Quirky 24)          0x08 u8 x6 AVs (Awakening Values, 0-200)
    //     0x02 u8 x6 EVs                                  0x10 u32 IVs, as Sword/Shield's (bit 31: the Mega Evolver)
    //     0x08 u8  Dynamax level (0-10)                   0x14 u8  Mega Evolution: 0 none, 1 Mega / Mega X, 2 Mega Y
    //     0x09 u8  Gigantamaxes (1)                       0x16 u16 level
    //     0x0A u16 level                                  0x18 u16 species (National Dex)
    //     0x0C u16 species (National Dex)                 0x1A u16 form
    //     0x0E u16 form                                   0x1C u16 held item (never set)
    //     0x10 u16 held item (itemname line)              0x20 u16 x4 moves (0 = none)
    //     0x12 u16 x4 moves (0 = none)
    //     0x1C u32 IVs, 5 bits each from bit 0; bit 31: the one that Dynamaxes (the ace)
    // EVs, IVs and AVs run HP, Atk, Def, SpA, SpD, Spe (Showdown's order; told apart by spreads whose sense is plain: Hop's
    // Sassy Pincurchin's IVs 25/25/25/25/25/5, the EV trainers' Modest Rotoms' 252s on HP+SpA, SpA+Spe and HP+Spe; Giovanni's
    // and Sabrina's IVs on their fast Pokemon). Neither game stores shininess for trainers' Pokemon.
    //
    // The text: message/<language>/common/trname (Sword/Shield: labelled by the trainer's name without TRID_, its later
    // copies "_2" by the first's; Let's Go: line i = trainer i), trtype (line = class), trmsg (TRID_<NAME>_TRMSG_FIGHT_START /
    // _LOSE / _AFTER), itemname (line = item number), tokusei (line = ability number). Abilities: Sword/Shield's personal
    // table (pml/personal/personal_total.bin, 0xB0 bytes per row, u16 x3 at 0x18 first / second / hidden; forms from the row
    // at u16 0x1E, the form count at u8 0x20). Let's Go's trainers have no abilities.
    //
    // The talk right before a boss's battle (lines.startScene; PokeSim's owner 2026-12-16: "Read bosses lines for every boss
    // that applies") is script text: message/<language>/script/<file> (.dat + .tbl), shown by the event scripts (64-bit Pawn
    // AMX: Sword/Shield's script/amx/*.amx, Let's Go's archive/script_amx.gfpak) by label hash. The scripts start a battle
    // without naming its lines, and a stadium battle's trainer is set apart from them, so which lines are whose is the
    // caller's list (Scenes: trainer id -> the script text file and its labels, e.g. PokeSim's Assets/Data/BossRush/swsh.json
    // "lines"); the words are decoded here from the player's own files. Let's Go's script lines open a speaker's turn with
    // "NAME: "; that prefix is dropped (the face-off names the speaker).
    public sealed class GfTrainerImport
    {
        public enum Game { SwordShield, LetsGo }

        readonly Game _game;
        readonly Func<string, byte[]> _read;            // a file by its path under bin/ (null = missing)
        readonly Func<int, int, string> _speciesName;   // national dex, form -> Showdown species name (null = unknown)
        readonly Func<int, string> _moveName;           // move number -> Showdown move name (null = unknown)
        readonly Func<string, string> _itemName;        // the game's English item name -> Showdown item name (null = unknown)
        readonly Func<string, string> _abilityName;     // the game's English ability name -> Showdown ability name (null = unknown)
        readonly Func<string, string> _megaStone;       // a Mega's Showdown species name -> its stone's Showdown name (null = none)
        readonly string _language;
        public readonly List<string> Log = new List<string>();

        // A boss's scripted pre-battle talk (see the header): the script text file and its labels in the order said.
        public sealed class Scene
        {
            public string File = "";
            public readonly List<string> Labels = new List<string>();
        }

        // Trainer id (lower case, without TRID_) -> its scene (null: none known).
        public Dictionary<string, Scene> Scenes;
        readonly Dictionary<string, Dictionary<string, string>> _scriptText = new Dictionary<string, Dictionary<string, string>>(StringComparer.Ordinal);

        static readonly string[] Natures =
        {
            "Hardy", "Lonely", "Brave", "Adamant", "Naughty", "Bold", "Docile", "Relaxed", "Impish", "Lax",
            "Timid", "Hasty", "Serious", "Jolly", "Naive", "Modest", "Mild", "Quiet", "Bashful", "Rash",
            "Calm", "Gentle", "Sassy", "Careful", "Quirky",
        };

        public GfTrainerImport(Game game, Func<string, byte[]> read, Func<int, int, string> speciesName, Func<int, string> moveName,
            Func<string, string> itemName, Func<string, string> abilityName, Func<string, string> megaStone = null, string language = "English")
        {
            _game = game;
            _read = read;
            _speciesName = speciesName;
            _moveName = moveName;
            _itemName = itemName;
            _abilityName = abilityName;
            _megaStone = megaStone;
            _language = language;
        }

        public string GameId => _game == Game.SwordShield ? "swsh" : "lgpe";
        int TrainerSize => _game == Game.SwordShield ? 20 : 23;
        int PokeSize => _game == Game.SwordShield ? 32 : 40;

        List<GameText.Line> Lines(string file)
        {
            string prefix = $"message/{_language}/common/{file}";
            var dat = _read(prefix + ".dat");
            if (dat == null) { Log.Add($"no {prefix}.dat"); return new List<GameText.Line>(); }
            return GameText.Read(dat, _read(prefix + ".tbl"));
        }

        static Dictionary<string, string> ByLabel(List<GameText.Line> lines)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var l in lines) if (!string.IsNullOrEmpty(l.Label) && !d.ContainsKey(l.Label)) d[l.Label] = l.Text;
            return d;
        }

        // A trainer's scene from Scenes, decoded from the player's script text (the labels that exist, in order).
        List<object> SceneOf(string trainer)
        {
            var result = new List<object>();
            if (Scenes == null || !Scenes.TryGetValue(trainer, out var scene)) return result;
            if (!_scriptText.TryGetValue(scene.File, out var text))
            {
                string prefix = $"message/{_language}/script/{scene.File}";
                var dat = _read(prefix + ".dat");
                _scriptText[scene.File] = text = dat != null ? ByLabel(GameText.Read(dat, _read(prefix + ".tbl"))) : new Dictionary<string, string>();
                if (dat == null) Log.Add($"{trainer}: no script text {prefix}.dat");
            }
            foreach (var label in scene.Labels)
            {
                if (text.TryGetValue(label, out var line) && !string.IsNullOrEmpty(line)) result.Add(_game == Game.LetsGo ? Speaker.Replace(line, "") : line);
                else Log.Add($"{trainer}: no line {label} in script text {scene.File}");
            }
            return result;
        }

        // Let's Go's speaker prefix at the start of a script line: "BROCK: ", "LT. SURGE: ", "???: ", the rival's "[VAR 01CD(0001)]: ".
        static readonly System.Text.RegularExpressions.Regex Speaker =
            new System.Text.RegularExpressions.Regex(@"^(?:\[VAR [^\]]+\]|\?\?\?|[A-Z][A-Z0-9 .'\u2019&-]*): ");

        static string Line(List<GameText.Line> lines, int n) => n >= 0 && n < lines.Count && !string.IsNullOrEmpty(lines[n].Text) ? lines[n].Text : null;
        static int U16(byte[] b, int o) => b[o] | b[o + 1] << 8;
        static uint U32(byte[] b, int o) => (uint)(b[o] | b[o + 1] << 8 | b[o + 2] << 16 | b[o + 3] << 24);

        public Dictionary<string, object> Run()
        {
            var labels = GameText.ReadLabels(_read("trainer/trainer_id_hash_table.tbl") ?? throw new InvalidOperationException("no trainer/trainer_id_hash_table.tbl in the game files"));
            var nameLines = Lines("trname");
            var names = ByLabel(nameLines);
            var classes = Lines("trtype");
            var said = ByLabel(Lines("trmsg"));
            var items = Lines("itemname");
            var abilities = Lines("tokusei");
            var personal = _game == Game.SwordShield ? _read("pml/personal/personal_total.bin") : null;

            var trainers = new List<object>();
            int pokemon = 0, unknownSpecies = 0, unknownMoves = 0, unknownItems = 0, flagMismatch = 0;
            for (int index = 1; index < labels.Count; index++)
            {
                string label = labels[index];
                if (!label.StartsWith("TRID_", StringComparison.Ordinal)) continue;
                string key = label.Substring(5);
                if (key.StartsWith("TEST", StringComparison.Ordinal)) continue;
                var td = _read($"trainer/trainer_data/trainer_data_{index:000}.bin");
                var tp = _read($"trainer/trainer_poke/trainer_poke_{index:000}.bin");
                if (td == null || td.Length < TrainerSize || tp == null) continue;

                var team = new List<object>();
                bool gimmick = false;
                for (int o = 0; o + PokeSize <= tp.Length && team.Count < 6; o += PokeSize)
                {
                    var mon = _game == Game.SwordShield ? SwshMon(tp, o, key, items, abilities, personal, ref unknownSpecies, ref unknownMoves, ref unknownItems, ref flagMismatch)
                                                        : LgpeMon(tp, o, key, items, ref unknownSpecies, ref unknownMoves, ref unknownItems);
                    if (mon == null) continue;
                    if (mon.ContainsKey("gimmick")) gimmick = true;
                    team.Add(mon);
                    pokemon++;
                }
                if (team.Count == 0) continue;

                // The name: Sword/Shield's by the label (its "_2" copies by the first's), Let's Go's by the trainer's index.
                string name = _game == Game.SwordShield
                    ? (names.TryGetValue(key, out var n) ? n : key.EndsWith("_2", StringComparison.Ordinal) && names.TryGetValue(key.Substring(0, key.Length - 2), out n) ? n : "")
                    : Line(nameLines, index) ?? "";
                int classNo = td[0];
                string classLabel = classNo < classes.Count ? classes[classNo].Label ?? "" : "";
                string classId = classLabel.Replace("MSG_TRTYPE_", "").Replace("TRTYPE_", "").ToLowerInvariant();
                // The same person across teams: the name, except Let's Go's "Rival", who is two people (PRIVAL: Pikachu's, ERIVAL: Eevee's).
                string person = name == "Rival" ? "Rival " + key.Split('_')[0] : name;
                var lines = new Dictionary<string, object>();
                foreach (var (k, suffix) in new[] { ("start", "FIGHT_START"), ("lose", "FIGHT_LOSE"), ("after", "FIGHT_AFTER") })
                    if (said.TryGetValue($"{label}_TRMSG_{suffix}", out var line) && !string.IsNullOrEmpty(line)) lines[k] = line;
                var scene = SceneOf(key.ToLowerInvariant());
                if (scene.Count > 0) lines["startScene"] = scene;
                string intro = "";
                if (_game == Game.SwordShield && _read($"trainer/trainer_type/trainer_type_{classNo:000}.bin") is byte[] tt && tt.Length > 0xA0)
                {
                    int end = 0x98;
                    while (end < tt.Length && end < 0x98 + 32 && tt[end] >= 0x21 && tt[end] < 0x7F) end++;
                    intro = System.Text.Encoding.ASCII.GetString(tt, 0x98, end - 0x98);
                }
                trainers.Add(new Dictionary<string, object>
                {
                    ["id"] = key.ToLowerInvariant(),
                    ["name"] = name,
                    ["nameLabel"] = person,
                    ["classId"] = classId,
                    ["class"] = Line(classes, classNo) ?? "",
                    ["battle"] = td[2] == 1 ? "double" : "single",
                    ["tera"] = gimmick,
                    ["strong"] = false,
                    ["ai"] = "flags " + U16(td, 0x0C),
                    ["bgm"] = "",
                    ["intro"] = intro,
                    ["lines"] = lines,
                    ["team"] = team,
                });
            }
            Log.Add($"{GameId}: {trainers.Count} trainers, {pokemon} Pokemon ({unknownSpecies} unknown species, {unknownMoves} unknown moves, {unknownItems} unknown items"
                + (_game == Game.SwordShield ? $", {flagMismatch} Dynamax flags without a level or levels without the flag" : "") + ")");
            return new Dictionary<string, object> { ["format"] = 1L, ["game"] = GameId, ["trainers"] = trainers };
        }

        Dictionary<string, object> SwshMon(byte[] p, int o, string trainer, List<GameText.Line> items, List<GameText.Line> abilities, byte[] personal,
            ref int unknownSpecies, ref int unknownMoves, ref int unknownItems, ref int flagMismatch)
        {
            int national = U16(p, o + 0x0C), form = U16(p, o + 0x0E);
            if (national == 0) return null;
            string species = _speciesName(national, form);
            if (species == null) { unknownSpecies++; Log.Add($"{trainer}: unknown species {national} form {form}"); return null; }
            uint ivWord = U32(p, o + 0x1C);
            int dynamaxLevel = p[o + 0x08];
            bool dynamax = (ivWord & 0x80000000u) != 0, gmax = p[o + 0x09] == 1;
            if (dynamax != (dynamaxLevel > 0)) flagMismatch++;

            int abilityKey = p[o] >> 4;
            string slot = abilityKey switch { 1 => "0", 2 => "1", 3 => "H", _ => "" };
            string ability = "";
            if (slot != "" && SwshAbility(personal, national, form, abilityKey - 1) is int abilityNo && Line(abilities, abilityNo) is string english)
            {
                ability = _abilityName(english) ?? "";
                if (ability == "") Log.Add($"{trainer}: unknown ability {english}");
            }
            var mon = Mon(species, national, form, U16(p, o + 0x0A), p[o] & 0x0F, p[o + 1], p, o + 0x12, items, U16(p, o + 0x10), trainer, ref unknownMoves, ref unknownItems);
            mon["ability"] = ability;
            mon["abilitySlot"] = slot;
            mon["ivs"] = Ivs(ivWord);
            mon["evs"] = Six(p, o + 0x02);
            if (dynamax) mon["gimmick"] = gmax ? "gmax" : "dynamax";
            if (dynamaxLevel > 0) mon["dynamaxLevel"] = (long)dynamaxLevel; // (not in the shared format: read by nothing yet)
            return mon;
        }

        Dictionary<string, object> LgpeMon(byte[] p, int o, string trainer, List<GameText.Line> items, ref int unknownSpecies, ref int unknownMoves, ref int unknownItems)
        {
            int national = U16(p, o + 0x18), form = U16(p, o + 0x1A);
            if (national == 0) return null;
            string species = _speciesName(national, form);
            if (species == null) { unknownSpecies++; Log.Add($"{trainer}: unknown species {national} form {form}"); return null; }
            var mon = Mon(species, national, form, U16(p, o + 0x16), p[o], p[o + 1], p, o + 0x20, items, U16(p, o + 0x1C), trainer, ref unknownMoves, ref unknownItems);
            mon["ivs"] = Ivs(U32(p, o + 0x10));
            mon["evs"] = Six(p, o + 0x02);
            mon["avs"] = Six(p, o + 0x08); // (not in the shared format: Let's Go's Awakening Values, read by nothing yet)
            int mega = p[o + 0x14];
            if (mega > 0)
            {
                mon["gimmick"] = "mega";
                // The Mega it becomes (Charizard: 1 X, 2 Y) through its stone as the held item, which is how Showdown knows.
                string megaSpecies = _speciesName(national, mega);
                string stone = megaSpecies != null ? _megaStone?.Invoke(megaSpecies) : null;
                if (stone != null && (string)mon["item"] == "") mon["item"] = stone;
                else if (stone == null) Log.Add($"{trainer}: no stone for {species}'s Mega ({mega})");
            }
            return mon;
        }

        Dictionary<string, object> Mon(string species, int national, int form, int level, int gender, int nature, byte[] p, int moveAt,
            List<GameText.Line> items, int itemNo, string trainer, ref int unknownMoves, ref int unknownItems)
        {
            var moves = new List<object>();
            for (int m = 0; m < 4; m++)
            {
                int move = U16(p, moveAt + m * 2);
                if (move == 0) continue;
                string name = _moveName(move);
                if (name == null) { unknownMoves++; Log.Add($"{trainer}: unknown move {move}"); continue; }
                moves.Add(name);
            }
            string item = "";
            if (itemNo > 0)
            {
                string english = Line(items, itemNo);
                item = english != null ? _itemName(english) : null;
                if (item == null) { unknownItems++; Log.Add($"{trainer}: item {itemNo} ({english}) unknown to Showdown"); item = ""; }
            }
            return new Dictionary<string, object>
            {
                ["species"] = species, ["national"] = (long)national, ["form"] = (long)form, ["level"] = (long)level,
                ["gender"] = gender == 1 ? "M" : gender == 2 ? "F" : "",
                ["shiny"] = false,
                ["moves"] = moves, ["item"] = item, ["ability"] = "", ["abilitySlot"] = "",
                ["nature"] = nature < Natures.Length ? Natures[nature] : "",
                ["teraType"] = "", ["ball"] = "",
            };
        }

        // Sword/Shield's ability number (slot 0 first, 1 second, 2 hidden) of a species' form, or null.
        static int? SwshAbility(byte[] personal, int species, int form, int slot)
        {
            const int Row = 0xB0;
            if (personal == null || (species + 1) * Row > personal.Length) return null;
            int row = species;
            if (form > 0)
            {
                int first = U16(personal, species * Row + 0x1E), count = personal[species * Row + 0x20];
                if (first > 0 && form < count) row = first + form - 1;
            }
            if ((row + 1) * Row > personal.Length) return null;
            int n = U16(personal, row * Row + 0x18 + slot * 2);
            return n > 0 ? n : (int?)null;
        }

        static List<object> Ivs(uint word)
        {
            var list = new List<object>();
            for (int k = 0; k < 6; k++) list.Add((long)((word >> (5 * k)) & 31));
            return list;
        }

        static List<object> Six(byte[] p, int at)
        {
            var list = new List<object>();
            for (int k = 0; k < 6; k++) list.Add((long)p[at + k]);
            return list;
        }
    }
}
