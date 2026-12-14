using System;
using System.Collections.Generic;
using System.Linq;
using PokeModelExporter.Formats;

namespace PokeModelExporter.Scarlet
{
    // Scarlet/Violet's trainers (world/data/trainer/trdata, decoded with its .bfbs schema; their classes from trtype) with
    // their names, classes and battle lines from the game's English text, in PokeSim's trainer format (PokeSim's
    // Docs/reference/battle.md, "Boss Rush"): one plain object, written by the caller as trainers.json.
    //
    //   format: 1, game: "sv" (Boss Rush's game id)
    //   trainers: [ { id (trdata's trid, e.g. gym_mushi_leader_01), name ("Katy"; "" without one), nameLabel (TRNAME_KAEDE:
    //                 the same person across teams), classId (trdata's trainerType, e.g. leader_mushi), class ("Gym Leader"),
    //                 battle (single | double), tera (the trainer Terastallizes: changeGem), strong (isStrong),
    //                 ai ("basic high expert double raid weak": the AI flags set), bgm (the class's battle music event),
    //                 intro (its intro demo), lines: { start, lose, after, popup } (raw text with the game's tokens, as the
    //                 messages step writes them; only the non-empty ones),
    //                 team: [ { species (Showdown name), national, form, level, gender (M | F | ""), shiny, moves [Showdown
    //                           names; empty = the game picks by level-up], item (Showdown name, "" for none), ability
    //                           (Showdown name), abilitySlot (0 | 1 | H; "" = the game picks), nature (Showdown name, "" =
    //                           random), ivs [6] (null = random), evs [6], teraType (Showdown type; "" = the species' first),
    //                           ball (the game's ball enum name) } ] } ]
    //
    // Stats run hp, atk, def, spa, spd, spe. Empty slots (no devId) and test rows (00_test_data, test*) are left out.
    public sealed class SvTrainerImport
    {
        public const string TrdataPath = "world/data/trainer/trdata/trdata_array.bin";
        public const string TrtypePath = "world/data/trainer/trtype/trtype_array.bin";
        public const string TrenvPath = "world/data/trainer/trenv/trenv_array.bin";

        readonly Func<string, byte[]> _read;
        readonly Func<int, int, string> _speciesName;  // national dex, form -> Showdown species name (null = unknown)
        readonly Func<int, int> _national;             // the game's internal species number (trdata's devId) -> national dex (0 = none)
        readonly Func<int, string> _moveName;          // move number -> Showdown move name (null = unknown)
        readonly Func<string, string> _itemName;       // the game's English item name -> Showdown item name (null = unknown)
        readonly Func<string, string> _abilityName;    // the game's English ability name -> Showdown ability name (null = unknown)
        readonly SvPersonal _personal;
        readonly string _language;
        public readonly List<string> Log = new List<string>();

        // The game's Tera / type names (trdata's gemType) -> Showdown's types. NIJI (rainbow) is Stellar.
        static readonly Dictionary<string, string> GemTypes = new Dictionary<string, string>
        {
            ["NORMAL"] = "Normal", ["KAKUTOU"] = "Fighting", ["HIKOU"] = "Flying", ["DOKU"] = "Poison", ["JIMEN"] = "Ground",
            ["IWA"] = "Rock", ["MUSHI"] = "Bug", ["GHOST"] = "Ghost", ["HAGANE"] = "Steel", ["HONOO"] = "Fire", ["MIZU"] = "Water",
            ["KUSA"] = "Grass", ["DENKI"] = "Electric", ["ESPER"] = "Psychic", ["KOORI"] = "Ice", ["DRAGON"] = "Dragon",
            ["AKU"] = "Dark", ["FAIRY"] = "Fairy", ["NIJI"] = "Stellar",
        };

        // The natures (trdata's seikaku) by their Japanese names, in the games' nature order (Hardy 0 .. Quirky 24).
        static readonly string[] NatureKeys =
        {
            "GANBARIYA", "SAMISHIGARI", "YUUKAN", "IJIPPARI", "YANCHA", "ZUBUTOI", "SUNAO", "NONKI", "WANPAKU", "NOUTENKI",
            "OKUBYOU", "SEKKACHI", "MAJIME", "YOUKI", "MUJYAKI", "HIKAEME", "OTTORI", "REISEI", "TEREYA", "UKKARIYA",
            "ODAYAKA", "OTONASHII", "NAMAIKI", "SINNTYOU", "KIMAGURE",
        };
        static readonly string[] Natures =
        {
            "Hardy", "Lonely", "Brave", "Adamant", "Naughty", "Bold", "Docile", "Relaxed", "Impish", "Lax",
            "Timid", "Hasty", "Serious", "Jolly", "Naive", "Modest", "Mild", "Quiet", "Bashful", "Rash",
            "Calm", "Gentle", "Sassy", "Careful", "Quirky",
        };
        static readonly string[] StatKeys = { "hp", "atk", "def", "spAtk", "spDef", "agi" };

        public SvTrainerImport(Func<string, byte[]> read, SvPersonal personal, Func<int, int> national, Func<int, int, string> speciesName, Func<int, string> moveName,
            Func<string, string> itemName, Func<string, string> abilityName, string language = "English")
        {
            _read = read;
            _personal = personal;
            _speciesName = speciesName;
            _national = national;
            _moveName = moveName;
            _itemName = itemName;
            _abilityName = abilityName;
            _language = language;
        }

        (object root, BfbsSchema schema) Decode(string binPath)
        {
            var data = _read(binPath);
            var bfbs = _read(binPath.Substring(0, binPath.Length - 4) + ".bfbs");
            if (data == null || bfbs == null) return (null, null);
            var schema = new BfbsSchema(bfbs);
            return (schema.Decode(data), schema);
        }

        // One common message file's lines by label (empty when the game lacks it).
        Dictionary<string, string> Text(string file)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var line in Lines(file))
                if (!string.IsNullOrEmpty(line.Label) && !result.ContainsKey(line.Label)) result[line.Label] = line.Text;
            return result;
        }

        // One common message file's lines in order (empty when the game lacks it).
        List<GameText.Line> Lines(string file)
        {
            string prefix = $"message/dat/{_language}/" + (file.Contains("/") ? file : "common/" + file);
            var dat = _read(prefix + ".dat");
            if (dat == null) { Log.Add($"no {prefix}.dat"); return new List<GameText.Line>(); }
            return GameText.Read(dat, _read(prefix + ".tbl"));
        }

        static List<object> Values(object root) => root is Dictionary<string, object> d && d.TryGetValue("values", out var v) && v is List<object> l ? l : new List<object>();
        static Dictionary<string, object> Obj(object o, string key) => o is Dictionary<string, object> d && d.TryGetValue(key, out var v) ? v as Dictionary<string, object> : null;
        static string Str(Dictionary<string, object> d, string key) => d != null && d.TryGetValue(key, out var v) ? v?.ToString() : null;
        static long Num(Dictionary<string, object> d, string key) => d != null && d.TryGetValue(key, out var v) && v != null && long.TryParse(v.ToString(), out long n) ? n : 0;
        static bool Bool(Dictionary<string, object> d, string key) => d != null && d.TryGetValue(key, out var v) && v is bool b && b;

        // A numbered name (an item's, an ability's) by its line: line n names number n. By position, not by label: the
        // labels skip a number where the game's don't (tokusei has no TOKUSEI_307, so Terapagos' Tera Shift, ability 307,
        // is the line labelled TOKUSEI_308).
        static string Numbered(List<GameText.Line> lines, long number) =>
            number >= 0 && number < lines.Count && !string.IsNullOrEmpty(lines[(int)number].Text) ? lines[(int)number].Text : null;

        public Dictionary<string, object> Run()
        {
            var (root, schema) = Decode(TrdataPath);
            if (root == null) throw new InvalidOperationException("no " + TrdataPath + " (or its .bfbs) in the game files");
            var names = Text("trname");
            var classes = Text("trtype");
            var lines = Text("trmsg");
            var openers = Openers();
            var items = Lines("itemname");
            var abilities = Lines("tokusei");

            // The trainer classes: trtype's nameLabel -> (its class text label, battle music, intro demo).
            var types = new Dictionary<string, Dictionary<string, object>>(StringComparer.Ordinal);
            foreach (var row in Values(Decode(TrtypePath).root))
                if (row is Dictionary<string, object> t && Str(t, "nameLabel") is string label && !types.ContainsKey(label)) types[label] = t;

            var trainers = new List<object>();
            int pokemon = 0, unknownSpecies = 0, unknownMoves = 0, unknownItems = 0, unknownAbilities = 0;
            var unknownItemNames = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var row in Values(root))
            {
                if (!(row is Dictionary<string, object> t)) continue;
                string id = Str(t, "trid");
                if (string.IsNullOrEmpty(id) || id.StartsWith("00_test", StringComparison.Ordinal) || id.StartsWith("test", StringComparison.Ordinal)) continue;
                var team = new List<object>();
                for (int slot = 1; slot <= 6; slot++)
                {
                    var p = Obj(t, "poke" + slot);
                    string dev = Str(p, "devId");
                    if (p == null || string.IsNullOrEmpty(dev) || dev == "DEV_NULL") continue;
                    // (devId is the game's internal species number: the National Dex's for the older species, not for most of
                    // Gen 9: Katy's Nymble is DEV_BATTA1 = 920, Lokix's national number)
                    if (!schema.TryFieldEnumNumber("devId", dev, out long internalNo) || internalNo <= 0) { unknownSpecies++; continue; }
                    long national = _national((int)internalNo);
                    if (national <= 0) { unknownSpecies++; Log.Add($"{id}: no national number for {dev} ({internalNo})"); continue; }
                    int form = (int)Num(p, "formId");
                    string species = _speciesName((int)national, form);
                    if (species == null) { unknownSpecies++; Log.Add($"{id}: unknown species {dev} form {form}"); continue; }
                    var moves = new List<object>();
                    for (int m = 1; m <= 4; m++)
                    {
                        string waza = Str(Obj(p, "waza" + m), "wazaId");
                        if (string.IsNullOrEmpty(waza) || waza == "WAZA_NULL") continue;
                        if (!schema.TryFieldEnumNumber("wazaId", waza, out long moveNo) || moveNo <= 0) continue;
                        string move = _moveName((int)moveNo);
                        if (move == null) { unknownMoves++; Log.Add($"{id}: unknown move {waza} ({moveNo})"); continue; }
                        moves.Add(move);
                    }
                    if (Str(p, "wazaType") != "MANUAL") moves.Clear(); // (DEFAULT: the game's level-up moves; PokeSim picks)

                    string item = "";
                    string itemId = Str(p, "item");
                    if (!string.IsNullOrEmpty(itemId) && itemId != "ITEMID_NONE" && schema.TryFieldEnumNumber("item", itemId, out long itemNo) && itemNo > 0)
                    {
                        string english = Numbered(items, itemNo);
                        item = english != null ? _itemName(english) : null;
                        if (item == null) { unknownItems++; unknownItemNames.Add($"{itemId}={english}"); item = ""; }
                    }

                    string slotKey = Str(p, "tokusei") switch { "SET_1" => "0", "SET_2" => "1", "SET_3" => "H", _ => "" };
                    string ability = "";
                    var numbers = _personal?.Abilities((int)national, form);
                    if (numbers != null && slotKey != "")
                    {
                        string english = Numbered(abilities, numbers[slotKey == "0" ? 0 : slotKey == "1" ? 1 : 2]);
                        ability = english != null ? _abilityName(english) : null;
                        if (ability == null) { unknownAbilities++; Log.Add($"{id}: unknown ability {english}"); ability = ""; }
                    }

                    string seikaku = Str(p, "seikaku");
                    int natureAt = seikaku == null ? -1 : Array.IndexOf(NatureKeys, seikaku);
                    string gem = Str(p, "gemType");
                    var mon = new Dictionary<string, object>
                    {
                        ["species"] = species, ["national"] = national, ["form"] = (long)form, ["level"] = Num(p, "level"),
                        ["gender"] = Str(p, "sex") switch { "MALE" => "M", "FEMALE" => "F", _ => "" },
                        ["shiny"] = Str(p, "rareType") == "RARE",
                        ["moves"] = moves, ["item"] = item, ["ability"] = ability, ["abilitySlot"] = slotKey,
                        ["nature"] = natureAt >= 0 ? Natures[natureAt] : "",
                        ["ivs"] = Str(p, "talentType") == "VALUE" ? Stats(Obj(p, "talentValue")) : null,
                        ["evs"] = Stats(Obj(p, "effortValue")),
                        ["teraType"] = gem != null && GemTypes.TryGetValue(gem, out var tera) ? tera : "",
                        ["ball"] = Str(p, "ballId") ?? "",
                    };
                    team.Add(mon);
                    pokemon++;
                }
                if (team.Count == 0) continue;

                string nameLabel = Str(t, "trNameLabel") ?? "";
                string classId = Str(t, "trainerType") ?? "";
                types.TryGetValue(classId, out var type);
                string classLabel = Str(type, "msgLabel");
                var said = new Dictionary<string, object>();
                foreach (var (key, suffix) in new[] { ("start", "FIGHT_START"), ("lose", "FIGHT_LOSE"), ("after", "FIGHT_AFTER"), ("popup", "FIGHT_POPUP") })
                    if (lines.TryGetValue($"TRID_{id.ToUpperInvariant()}_TRMSG_{suffix}", out var line) && !string.IsNullOrEmpty(line)) said[key] = line;
                // (trmsg has no start line for the bosses: their opener is the battle's own talk, below)
                if (!said.ContainsKey("start") && Opener(openers, id) is string opener) said["start"] = opener;
                var ai = new List<string>();
                foreach (var (flag, word) in new[] { ("aiBasic", "basic"), ("aiHigh", "high"), ("aiExpert", "expert"), ("aiDouble", "double"), ("aiRaid", "raid"), ("aiWeak", "weak") })
                    if (Bool(t, flag)) ai.Add(word);
                trainers.Add(new Dictionary<string, object>
                {
                    ["id"] = id,
                    ["name"] = names.TryGetValue(nameLabel, out var name) ? name : "",
                    ["nameLabel"] = nameLabel,
                    ["classId"] = classId,
                    ["class"] = classLabel != null && classes.TryGetValue(classLabel, out var cls) ? cls : "",
                    ["battle"] = Str(t, "battleType") == "_2vs2" ? "double" : "single",
                    ["tera"] = Bool(t, "changeGem"),
                    ["strong"] = Bool(t, "isStrong"),
                    ["ai"] = string.Join(" ", ai),
                    ["bgm"] = Str(type, "bgmEventName") ?? "",
                    ["intro"] = Str(type, "introTml") ?? "",
                    ["lines"] = said,
                    ["team"] = team,
                });
            }
            Log.Add($"trdata: {trainers.Count} trainers, {pokemon} Pokemon ({unknownSpecies} unknown species, {unknownMoves} unknown moves, {unknownItems} unknown items, {unknownAbilities} unknown abilities)");
            if (unknownItemNames.Count > 0) Log.Add("items Showdown doesn't know: " + string.Join(", ", unknownItemNames));
            return new Dictionary<string, object> { ["format"] = 1L, ["game"] = "sv", ["trainers"] = trainers };
        }

        // The line a trainer says as their battle starts (owner 2026-12-13, "Use a pre-battle line"): the battle's talk table
        // (world/data/trainer/trenv: per battle id its talk events, each with the condition that plays it) names an event
        // ee_bk_<x> for StartCheck, the battle's start; its text is msg_btl_talk_<x> in the script text btl_talk. By battle
        // id -> the line; the ids match the trainers' (gym_mushi_leader_01), or add "_01" (rival_07_hono_01), or lose
        // "_strong" (sister_01_03_strong's), or split the starter (rival_02_01kusa -> rival_02_01_kusa). Silent elsewhere.
        Dictionary<string, string> Openers()
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            var talk = Text("script/btl_talk");
            foreach (var row in Values(Decode(TrenvPath).root))
            {
                if (!(row is Dictionary<string, object> t) || !(Str(t, "trEnvId") is string env)) continue;
                foreach (var kv in t.Where(k => k.Key.StartsWith("talkData", StringComparison.Ordinal))
                    .OrderBy(k => int.TryParse(k.Key.Substring(8), out int n) ? n : 99))
                {
                    var data = kv.Value as Dictionary<string, object>;
                    string ev = Str(data, "eventName");
                    if (Str(data, "category") != "StartCheck" || ev == null || !ev.StartsWith("ee_bk_", StringComparison.Ordinal)) continue;
                    if (talk.TryGetValue("msg_btl_talk_" + ev.Substring(6), out var line) && !string.IsNullOrEmpty(line)) result[env] = line;
                    break;
                }
            }
            Log.Add($"trenv: {result.Count} battle openers");
            return result;
        }

        static string Opener(Dictionary<string, string> openers, string id)
        {
            var split = System.Text.RegularExpressions.Regex.Replace(id, @"(\d)(kusa|hono|mizu)$", "$1_$2");
            foreach (var key in new[] { id, id + "_01", id.EndsWith("_strong", StringComparison.Ordinal) ? id.Substring(0, id.Length - 7) : null, split })
                if (key != null && openers.TryGetValue(key, out var line)) return line;
            return null;
        }

        static List<object> Stats(Dictionary<string, object> d)
        {
            var list = new List<object>();
            foreach (var key in StatKeys) list.Add(Num(d, key));
            return list;
        }
    }
}
