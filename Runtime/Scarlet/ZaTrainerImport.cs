using System;
using System.Collections.Generic;
using System.Linq;
using PokeModelExporter.Formats;

namespace PokeModelExporter.Scarlet
{
    // Legends Z-A's trainers (world/ik_data/trainer/trdata, the same FlatBuffers layout as Scarlet/Violet's trdata, decoded
    // with its own .bfbs schema) with their names, classes and losing lines from the game's English text (ik_message/), in
    // PokeSim's trainer format (the one SvTrainerImport writes; PokeSim's Docs/boss-rush-plan.md, "Readers: Legends Z-A"):
    //
    //   format: 1, game: "legends-za"
    //   trainers: [ { id (trdata's trid, e.g. Ev_m05_3000, za_rank_x_01), name ("" when the game names the trainer only
    //                 in its event scripts: a boss list gives its trname label, resolved through `names` below),
    //                 nameLabel (the trid itself when trname has a line for it, else ""), classId / class (trtype, the
    //                 class the game shows a male player: hashed in trdata, matched by FNV-1a 64 of trtype's labels),
    //                 classIdFemale / classFemale (trtype2: the class shown to a female player), battle ("single": Z-A has
    //                 no doubles; "_multi" trids are the player's partners or one of two foes), tera (false), mega (the
    //                 trainer Mega Evolves: megEvolution), strong (false: Z-A has no isStrong), lastHand (lastHand),
    //                 ai ("basic high expert"), zaRank (Z..A, "Infinite" or ""), place (the battle's own event area, e.g.
    //                 "t1/bae_Ev_m05_3000_", from the hash list's event battle scenes; "" for the open-world fights),
    //                 asset (the field trainer's look, za_trainer_data's assetId; "" for event trainers), bgm, intro (""),
    //                 lines: { lose, loseFemale (the line a female player hears when it differs) },
    //                 team: [ { species, national, form, level, gender, shiny, alpha (isOybn), scale (scaleValue),
    //                           moves [Showdown names; empty = by level], plusMoves [the moves' places 0-3 Z-A marks as
    //                           Plus Moves], item, ability ("" = PokeSim picks: Z-A sets none), abilitySlot, nature ("" =
    //                           unset: the table's default, Hardy, is read as unset), ivs [6] (null = random), evs [6],
    //                           teraType (""), ball } ] } ]
    //   names: { trname label: text } (every trainer name the game has, for the boss lists' labels)
    //
    // Stats run hp, atk, def, spa, spd, spe. Empty slots (no devId) and the test row (00_test_data) are left out.
    public sealed class ZaTrainerImport
    {
        public const string TrdataPath = "world/ik_data/trainer/trdata/trdata_array.bin";
        public const string ZaTrainerDataPath = "world/ik_data/field/npc/za_trainer_data/za_trainer_data/za_trainer_data_array.bin";
        public const string MessageRoot = "ik_message/dat/";

        readonly Func<string, byte[]> _read;
        readonly Func<int, int, string> _speciesName;  // national dex, form -> Showdown species name (null = unknown)
        readonly Func<int, int> _national;             // the game's internal species number (devId) -> national dex (0 = none)
        readonly Func<int, string> _moveName;          // move number -> Showdown move name (null = unknown)
        readonly Func<string, string> _itemName;       // the game's English item name -> Showdown item name (null = unknown)
        readonly Func<string, string> _abilityName;    // the game's English ability name -> Showdown ability name (null = unknown)
        readonly SvPersonal _personal;
        readonly IEnumerable<string> _fileNames;       // the hash list's file names (for the event battle areas); may be empty
        readonly Func<string, bool> _megaStone;      // Showdown item name -> it is a Mega Stone
        readonly string _language;
        public readonly List<string> Log = new List<string>();

        static readonly string[] StatKeys = { "hp", "atk", "def", "spAtk", "spDef", "agi" };

        // The natures (seikaku) by their Japanese names in the games' order (Hardy 0 .. Quirky 24). Z-A spells Hasty
        // SEKKATI where Scarlet/Violet has SEKKACHI; both are taken.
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

        public ZaTrainerImport(Func<string, byte[]> read, SvPersonal personal, Func<int, int> national, Func<int, int, string> speciesName,
            Func<int, string> moveName, Func<string, string> itemName, Func<string, string> abilityName, IEnumerable<string> fileNames = null,
            Func<string, bool> megaStone = null, string language = "English")
        {
            _read = read;
            _personal = personal;
            _national = national;
            _speciesName = speciesName;
            _moveName = moveName;
            _itemName = itemName;
            _abilityName = abilityName;
            _fileNames = fileNames ?? Array.Empty<string>();
            _megaStone = megaStone ?? (item => false);
            _language = language;
        }

        // FNV-1a 64 of a label's UTF-8 bytes, as trdata stores its trainer classes (signed, as the schema's long).
        public static long Hash(string s)
        {
            ulong h = TrinityArchive.FnvOffset;
            foreach (byte b in System.Text.Encoding.UTF8.GetBytes(s)) { h ^= b; h *= TrinityArchive.FnvPrime; }
            return unchecked((long)h);
        }

        (object root, BfbsSchema schema) Decode(string binPath)
        {
            var data = _read(binPath);
            var bfbs = _read(binPath.Substring(0, binPath.Length - 4) + ".bfbs");
            if (data == null || bfbs == null) return (null, null);
            var schema = new BfbsSchema(bfbs);
            return (schema.Decode(data), schema);
        }

        List<GameText.Line> Lines(string file)
        {
            string prefix = $"{MessageRoot}{_language}/common/{file}";
            var dat = _read(prefix + ".dat");
            if (dat == null) { Log.Add($"no {prefix}.dat"); return new List<GameText.Line>(); }
            return GameText.Read(dat, _read(prefix + ".tbl"));
        }

        Dictionary<string, string> Text(string file)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var line in Lines(file))
                if (!string.IsNullOrEmpty(line.Label) && !result.ContainsKey(line.Label)) result[line.Label] = line.Text;
            return result;
        }

        static List<object> Values(object root) => root is Dictionary<string, object> d && d.TryGetValue("values", out var v) && v is List<object> l ? l : new List<object>();
        static Dictionary<string, object> Obj(object o, string key) => o is Dictionary<string, object> d && d.TryGetValue(key, out var v) ? v as Dictionary<string, object> : null;
        static string Str(Dictionary<string, object> d, string key) => d != null && d.TryGetValue(key, out var v) ? v?.ToString() : null;
        static long Num(Dictionary<string, object> d, string key) => d != null && d.TryGetValue(key, out var v) && v != null && long.TryParse(v.ToString(), out long n) ? n : 0;
        static bool Bool(Dictionary<string, object> d, string key) => d != null && d.TryGetValue(key, out var v) && v is bool b && b;
        static string Numbered(List<GameText.Line> lines, long number) =>
            number >= 0 && number < lines.Count && !string.IsNullOrEmpty(lines[(int)number].Text) ? lines[(int)number].Text : null;

        // The event battle areas: world/ik_scene/field/area/<area>/sub_scene/<area>_event_battle_area/bae_<event>_/... ->
        // event id (Ev_m05_3000; "_start" dropped: Ev_sys_rest1) -> "<area>/bae_<event>_".
        Dictionary<string, string> BattleAreas()
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            var pattern = new System.Text.RegularExpressions.Regex(@"^world/ik_scene/field/area/([^/]+)/sub_scene/[^/]*event_battle_area/bae_(Ev_[A-Za-z0-9_]+?)_/");
            foreach (var name in _fileNames)
            {
                var m = pattern.Match(name);
                if (!m.Success) continue;
                string ev = m.Groups[2].Value;
                if (ev.EndsWith("_start", StringComparison.Ordinal)) ev = ev.Substring(0, ev.Length - "_start".Length);
                if (!result.ContainsKey(ev)) result[ev] = $"{m.Groups[1].Value}/bae_{m.Groups[2].Value}_";
            }
            return result;
        }

        // The battle area of a trainer: the longest event id that is the trid or a prefix of it ending at an underscore.
        static string PlaceOf(string trid, Dictionary<string, string> areas)
        {
            string best = null, place = "";
            foreach (var kv in areas)
                if ((trid == kv.Key || trid.StartsWith(kv.Key + "_", StringComparison.Ordinal)) && (best == null || kv.Key.Length > best.Length)) { best = kv.Key; place = kv.Value; }
            return place;
        }

        // The events' battle lines from the script text (msg_<event>_btl..., e.g. msg_Ev_m05_3000_btl01): event id -> its
        // lines in label order, each with its speaker (the namelist line the trailing [VAR 0114(nnnn)] names; -1 = none).
        static readonly System.Text.RegularExpressions.Regex BattleLabel = new System.Text.RegularExpressions.Regex(@"^msg_(Ev_[A-Za-z0-9]+_[0-9]+(?:_[0-9]+)?)_btl");
        static readonly System.Text.RegularExpressions.Regex Speaker = new System.Text.RegularExpressions.Regex(@"\[VAR 0114\(([0-9A-F]{4})\)\]");
        Dictionary<string, List<(string label, string text, int speaker)>> BattleLines()
        {
            var result = new Dictionary<string, List<(string label, string text, int speaker)>>(StringComparer.Ordinal);
            string prefix = $"{MessageRoot}{_language}/";
            foreach (var name in _fileNames.Where(n => n.StartsWith(prefix, StringComparison.Ordinal) && n.EndsWith(".dat", StringComparison.Ordinal)
                && !n.StartsWith(prefix + "common/", StringComparison.Ordinal)).Distinct().OrderBy(n => n, StringComparer.Ordinal))
            {
                var dat = _read(name);
                if (dat == null) continue;
                foreach (var line in GameText.Read(dat, _read(name.Substring(0, name.Length - 4) + ".tbl")))
                {
                    var m = BattleLabel.Match(line.Label ?? "");
                    if (!m.Success || string.IsNullOrEmpty(line.Text)) continue;
                    var sp = Speaker.Matches(line.Text);
                    int speaker = sp.Count > 0 ? Convert.ToInt32(sp[sp.Count - 1].Groups[1].Value, 16) : -1;
                    if (!result.TryGetValue(m.Groups[1].Value, out var list)) result[m.Groups[1].Value] = list = new List<(string label, string text, int speaker)>();
                    list.Add((line.Label, line.Text, speaker));
                }
            }
            foreach (var list in result.Values) list.Sort((a, b) => string.CompareOrdinal(a.label, b.label));
            return result;
        }

        // The longest key that is the trid or a prefix of it ending at an underscore (null = none).
        static string EventOf<T>(string trid, Dictionary<string, T> byEvent)
        {
            string best = null;
            foreach (var key in byEvent.Keys)
                if ((trid == key || trid.StartsWith(key + "_", StringComparison.Ordinal)) && (best == null || key.Length > best.Length)) best = key;
            return best;
        }

        // Trainers whose battle lines name no speaker (or who have none), by trid -> trname label. Ids only,
        // found from the scripts' context (the lines around each battle, the losing lines, the teams); PokeSim's
        // Docs/boss-rush-plan.md "Readers: Legends Z-A" says how. The rival (Team MZ's starter teams, _hono / _kusa / _mizu)
        // is rival_01 (Taunie, a male player's rival; a female player meets rival_02, Urbain, with the same teams).
        public static readonly Dictionary<string, string> KnownPeople = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Ev_m03_0125"] = "detective",     // the Detective class's first battle (Emma; her later team, Ev_m08_4010, names her)
            ["Ev_m04_5010"] = "executive01",   // DYN4MO's Excadrill team: the DLC's tag line msg_Ev_d00_1000_btl_ta_01 asks about Excadrill's Mega
            ["Ev_m07_5510"] = "boss04",        // SBC's last battle (the grunt before it, Ev_m07_4810, names its leader)
            ["Ev_m07_1100"] = "kimono",        // the Furisode Girl class's battle (Asami; the class and the name share the label)
            ["Ev_m08_boss_0121_multi"] = "friend_02",  // Team MZ's Starmie teams are Lida's (msg_Ev_m07_0021_talk_17: "Lida, isn't your partner still a Staryu?")
            ["Ev_m09_1135_multi_01"] = "friend_02",
            ["Ev_m09_1135_multi_02"] = "friend_01",    // and the Scrafty teams Naveen's (msg_Ev_m06_2600_talk_10, his speaker code)
            ["Ev_d00_2100_multi"] = "friend_02",
            ["Ev_d04_1100"] = "friend_02",
            // The Furfrou Elite Four and their Champion (side quest 61): trname's sub_061_01..05 in the order of their trids
            // (Ev_sub_061_210's losing line names Diamant, sub_061_03).
            ["Ev_sub_061_010"] = "sub_061_01", ["Ev_sub_061_110"] = "sub_061_02", ["Ev_sub_061_210"] = "sub_061_03",
            ["Ev_sub_061_310"] = "sub_061_04", ["Ev_sub_061_410"] = "sub_061_05",
        };

        public Dictionary<string, object> Run()
        {
            var (root, schema) = Decode(TrdataPath);
            if (root == null) throw new InvalidOperationException("no " + TrdataPath + " (or its .bfbs) in the game files");
            var names = Text("trname");
            var classes = Text("trtype");
            var msgs = Text("trmsg");
            var items = Lines("itemname");
            var abilities = Lines("tokusei");
            var classByHash = new Dictionary<long, string>();
            foreach (var label in classes.Keys) classByHash[Hash(label)] = label;
            var areas = BattleAreas();

            // The field trainers' looks (za_trainer_data: trainerId -> assetId).
            var assets = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var row in Values(Decode(ZaTrainerDataPath).root))
                if (Obj(row, "root") == null && row is Dictionary<string, object> r && r.TryGetValue("root", out var list) && list is List<object> entries)
                    foreach (var e in entries)
                        if (e is Dictionary<string, object> d && Str(d, "trainerId") is string tid && !assets.ContainsKey(tid)) assets[tid] = Str(d, "assetId") ?? "";

            var trainers = new List<object>();
            int pokemon = 0, unknownSpecies = 0, unknownMoves = 0, unknownItems = 0, unknownClasses = 0, placed = 0, named = 0;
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
                    if (!schema.TryFieldEnumNumber("devId", dev, out long internalNo) || internalNo <= 0) { unknownSpecies++; Log.Add($"{id}: unknown species {dev}"); continue; }
                    long national = _national((int)internalNo);
                    if (national <= 0) { unknownSpecies++; Log.Add($"{id}: no national number for {dev} ({internalNo})"); continue; }
                    int form = (int)Num(p, "formId");
                    string species = _speciesName((int)national, form);
                    if (species == null) { unknownSpecies++; Log.Add($"{id}: unknown species {dev} form {form}"); continue; }

                    var moves = new List<object>();
                    var plus = new List<object>();
                    for (int m = 1; m <= 4; m++)
                    {
                        var w = Obj(p, "waza" + m);
                        string waza = Str(w, "wazaId");
                        if (string.IsNullOrEmpty(waza) || waza == "WAZA_NULL") continue;
                        if (!schema.TryFieldEnumNumber("wazaId", waza, out long moveNo) || moveNo <= 0) continue;
                        string move = _moveName((int)moveNo);
                        if (move == null) { unknownMoves++; Log.Add($"{id}: unknown move {waza} ({moveNo})"); continue; }
                        if (Bool(w, "isPlusWaza")) plus.Add((long)moves.Count);
                        moves.Add(move);
                    }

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
                    var numbers = slotKey == "" ? null : _personal?.Abilities((int)national, form);
                    if (numbers != null)
                    {
                        string english = Numbered(abilities, numbers[slotKey == "0" ? 0 : slotKey == "1" ? 1 : 2]);
                        ability = (english != null ? _abilityName(english) : null) ?? "";
                    }

                    string seikaku = Str(p, "seikaku");
                    if (seikaku == "SEKKATI") seikaku = "SEKKACHI";
                    int natureAt = seikaku == null ? -1 : Array.IndexOf(NatureKeys, seikaku);
                    var ivs = Obj(p, "talentValue");
                    var mon = new Dictionary<string, object>
                    {
                        ["species"] = species, ["national"] = national, ["form"] = (long)form, ["level"] = Num(p, "level"),
                        ["gender"] = Str(p, "sex") switch { "MALE" => "M", "FEMALE" => "F", _ => "" },
                        ["shiny"] = Str(p, "rareType") == "RARE",
                        ["alpha"] = Bool(p, "isOybn"),
                        ["scale"] = Num(p, "scaleValue"),
                        ["moves"] = moves, ["plusMoves"] = plus, ["item"] = item, ["ability"] = ability, ["abilitySlot"] = slotKey,
                        ["nature"] = natureAt > 0 ? Natures[natureAt] : "",
                        ["ivs"] = ivs != null && ivs.Count > 0 ? Stats(ivs) : null,
                        ["evs"] = Stats(Obj(p, "effortValue")),
                        ["teraType"] = "",
                        ["ball"] = Str(p, "ballId") ?? "",
                    };
                    if (item != "" && _megaStone(item)) mon["gimmick"] = "mega";
                    team.Add(mon);
                    pokemon++;
                }
                if (team.Count == 0) continue;

                string ClassLabel(string key)
                {
                    long hash = Num(t, key);
                    if (classByHash.TryGetValue(hash, out var label)) return label;
                    if (hash != 0) unknownClasses++;
                    return "";
                }
                string classLabel = ClassLabel("trtype"), classLabelF = ClassLabel("trtype2");
                string Short(string label) => label.StartsWith("MSG_TRTYPE_", StringComparison.Ordinal) ? label.Substring("MSG_TRTYPE_".Length).ToLowerInvariant() : label;

                // The losing lines: TRID_<ID>_LOSE, else its first numbered one (_LOSE_01), else the male player's (_LOSE_m)
                // with the female player's beside it when it differs.
                string key = "TRID_" + id.ToUpperInvariant() + "_LOSE";
                var said = new Dictionary<string, object>();
                string lose = msgs.TryGetValue(key, out var l0) ? l0 : msgs.TryGetValue(key + "_01", out var l1) ? l1 : msgs.TryGetValue(key + "_m", out var lm) ? lm : null;
                if (!string.IsNullOrEmpty(lose)) said["lose"] = lose;
                if (msgs.TryGetValue(key + "_f", out var lf) && !string.IsNullOrEmpty(lf) && lf != lose) said["loseFemale"] = lf;

                var ai = new List<string>();
                foreach (var (flag, word) in new[] { ("aiBasic", "basic"), ("aiHigh", "high"), ("aiExpert", "expert") })
                    if (Bool(t, flag)) ai.Add(word);
                string place = PlaceOf(id, areas);
                if (place != "") placed++;
                trainers.Add(new Dictionary<string, object>
                {
                    ["id"] = id,
                    ["name"] = "",
                    ["nameLabel"] = "",
                    ["classId"] = Short(classLabel),
                    ["class"] = classes.TryGetValue(classLabel, out var cls) ? cls : "",
                    ["classIdFemale"] = Short(classLabelF),
                    ["classFemale"] = classes.TryGetValue(classLabelF, out var clsF) ? clsF : "",
                    ["battle"] = "single",
                    ["tera"] = Bool(t, "megEvolution"), // (the format's "uses the game's gimmick": Mega Evolution here)
                    ["mega"] = Bool(t, "megEvolution"),
                    ["strong"] = false,
                    ["lastHand"] = Bool(t, "lastHand"),
                    ["ai"] = string.Join(" ", ai),
                    ["zaRank"] = Str(t, "zaRank") ?? "",
                    ["place"] = place,
                    ["asset"] = assets.TryGetValue(id, out var asset) ? asset : "",
                    ["bgm"] = "",
                    ["intro"] = "",
                    ["lines"] = said,
                    ["team"] = team,
                });
            }

            // Who each trainer is (trdata names nobody; the game says it in its event scripts):
            //   1. a trid trname has a line for (the Z-A Royale's ranked trainers, za_rank_x_01: "Lenny");
            //   2. the speaker of its event's battle lines (one speaker only: [VAR 0114(nnnn)] = namelist line nnnn, whose
            //      label is the trname label: msg_Ev_m05_2610_btl01 ... (0012) = executive02, Gwynn); the first of them
            //      becomes the trainer's start line;
            //   3. KnownPeople below, for the bosses whose lines name no speaker, and the rival: Team MZ's teams that follow
            //      the player's starter (_hono / _kusa / _mizu) are rival_01 (Taunie, a male player's rival; a female player
            //      meets rival_02, Urbain, with the same teams);
            //   4. People's other teams: the same faction (class, a female variant's _f dropped) and the same ace (the Pokemon
            //      holding a Mega Stone, the last of them, else the last) as a team named above (za_inf_strong_09 = Ev_m05_2610's
            //      Chandelure team); the DLC's tag teams (class tag_nn) by their Mega ace alone when only one person has it.
            var battleLines = BattleLines();
            var namelist = Lines("namelist");
            int byId = 0, bySpeaker = 0, byTeam = 0, byTable = 0, starts = 0;
            var all = trainers.Cast<Dictionary<string, object>>().ToList();
            static string Label(Dictionary<string, object> tr) => (string)tr["nameLabel"];
            static bool Ranked(string id) => id.StartsWith("dim_rank_", StringComparison.Ordinal) || id.StartsWith("za_rank_", StringComparison.Ordinal);
            static Dictionary<string, object> AceOf(Dictionary<string, object> tr)
            {
                var team = ((List<object>)tr["team"]).Cast<Dictionary<string, object>>().ToList();
                return team.LastOrDefault(m => m.ContainsKey("gimmick")) ?? team.LastOrDefault();
            }
            static string Faction(Dictionary<string, object> tr) { string c = (string)tr["classId"]; return c.EndsWith("_f", StringComparison.Ordinal) ? c.Substring(0, c.Length - 2) : c; }
            foreach (var tr in all)
            {
                string id = (string)tr["id"];
                if (names.ContainsKey(id) && !string.IsNullOrEmpty(names[id])) { tr["nameLabel"] = id; byId++; }
                string ev = EventOf(id, battleLines);
                if (ev == null) continue;
                var lines = battleLines[ev];
                var speakers = lines.Where(l => l.speaker >= 0 && l.speaker < namelist.Count).Select(l => namelist[l.speaker].Label).Distinct().ToList();
                if (Label(tr) == "" && speakers.Count == 1 && names.ContainsKey(speakers[0])) { tr["nameLabel"] = speakers[0]; bySpeaker++; }
            }
            foreach (var tr in all)
            {
                if (Label(tr) != "") continue;
                string id = (string)tr["id"];
                KnownPeople.TryGetValue(id, out string label);
                if (label == null && (string)tr["classId"] == "star_f_mz" && (id.EndsWith("_hono", StringComparison.Ordinal) || id.EndsWith("_kusa", StringComparison.Ordinal) || id.EndsWith("_mizu", StringComparison.Ordinal)))
                    label = "rival_01";
                // A side quest's trainer: trname's sub_<quest> (Ev_sub_004_010 = sub_004) when the quest has one name.
                var quest = System.Text.RegularExpressions.Regex.Match(id, @"^Ev_sub_(\d{3})_");
                if (label == null && quest.Success && names.ContainsKey("sub_" + quest.Groups[1].Value)) label = "sub_" + quest.Groups[1].Value;
                if (label != null && names.ContainsKey(label)) { tr["nameLabel"] = label; byTable++; }
            }
            var byFactionAce = new Dictionary<(string, string), string>();
            var byMegaAce = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
            foreach (var tr in all)
            {
                if (Label(tr) == "" || Ranked((string)tr["id"])) continue;
                var ace = AceOf(tr);
                string species = (string)ace["species"];
                if (!byFactionAce.ContainsKey((Faction(tr), species))) byFactionAce[(Faction(tr), species)] = Label(tr);
                if (ace.ContainsKey("gimmick"))
                {
                    if (!byMegaAce.TryGetValue(species, out var people)) byMegaAce[species] = people = new HashSet<string>(StringComparer.Ordinal);
                    people.Add(Label(tr));
                }
            }
            foreach (var tr in all)
            {
                if (Label(tr) != "" || Ranked((string)tr["id"])) continue;
                var ace = AceOf(tr);
                string species = (string)ace["species"];
                if (byFactionAce.TryGetValue((Faction(tr), species), out var label)
                    || ((string)tr["classId"]).StartsWith("tag_", StringComparison.Ordinal) && ace.ContainsKey("gimmick") && byMegaAce.TryGetValue(species, out var people) && people.Count == 1 && (label = people.First()) != null)
                { tr["nameLabel"] = label; byTeam++; }
            }
            foreach (var tr in all)
                if (names.TryGetValue(Label(tr), out var nm)) { tr["name"] = nm; named++; }
            // The start line: the trainer's own first battle line when its event's lines name them, else the event's first
            // (the male player's version of a pair).
            foreach (var tr in all)
            {
                string ev = EventOf((string)tr["id"], battleLines);
                if (ev == null) continue;
                var lines = battleLines[ev];
                var own = lines.Where(l => l.speaker >= 0 && l.speaker < namelist.Count && namelist[l.speaker].Label == Label(tr)).ToList();
                if (own.Count == 0) own = lines;
                var first = own.FirstOrDefault(l => !l.label.EndsWith("_f", StringComparison.Ordinal));
                if (first.text == null) first = own.FirstOrDefault();
                if (first.text != null) { ((Dictionary<string, object>)tr["lines"])["start"] = first.text; starts++; }
            }

            int scenes = 0;
            try { scenes = Scenes(all, namelist.Select(l => l.Text).ToList()); }
            catch (Exception e) { Log.Add("event scenes: " + e.GetBaseException().Message); } // (the teams and table lines stand without them)

            var nameTable = new SortedDictionary<string, object>(StringComparer.Ordinal);
            foreach (var kv in names)
                if (!string.IsNullOrEmpty(kv.Value) && !kv.Key.StartsWith("msg_", StringComparison.Ordinal)) nameTable[kv.Key] = kv.Value;
            Log.Add($"trdata: {trainers.Count} trainers, {pokemon} Pokemon ({unknownSpecies} unknown species, {unknownMoves} unknown moves, {unknownItems} unknown items, {unknownClasses} unknown classes); {named} named ({byId} by their id, {bySpeaker} by their lines' speaker, {byTeam} by a named team's ace, {byTable} by KnownPeople), {starts} start lines, {placed} with an event battle area ({areas.Count} areas)");
            if (unknownItemNames.Count > 0) Log.Add("items Showdown doesn't know: " + string.Join(", ", unknownItemNames));
            return new Dictionary<string, object>
            {
                ["format"] = 1L, ["game"] = "za", ["trainers"] = trainers,
                ["names"] = nameTable.ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal),
            };
        }

        // The talk right before a battle (owner 2026-12-16: "Read bosses lines for every boss that applies"), from the event
        // scripts (EventScenes; script/lua/bin/release/event_ik/event_ik.blua). A trainer's event is the longest prefix of its
        // trid with talk lines (msg_<event>_talk_NN: Ev_sub_061_010 for Mie); its functions that show them start the battle
        // at the "VS ready" sound (EV_CMN_VS_READY_0n / SYS_SE_BLOCK_VS_READY), else at their end (the battle follows the
        // event); a function that plays the battle's end sound (EV_CMN_VS_END) before its first line and has no "VS ready" is
        // the event after a battle and is skipped. The in-battle lines (_btl) aren't the talk before it. A tag battle's
        // event serves both partners, each their own lines. -> lines.startScene / startSceneFemale (Team MZ's _m / _f).
        // Lines the scenes leave out (2026-12-16 review), by label: Taunie's Mega Evolution tutorial before her second battle
        // (its next line names a button and goes by the icon rule).
        static readonly HashSet<string> SkipLines = new HashSet<string>(StringComparer.Ordinal) { "msg_Ev_m04_0030_talk_01" };

        int Scenes(List<Dictionary<string, object>> trainers, IList<string> namelist)
        {
            var data = _read(string.Format(EventScenes.SvChunk, "event_ik"));
            if (data == null) { Log.Add("event scenes: no event_ik chunk"); return 0; }
            var functions = LuaChunk.Read(data).All().Select(f => new EventScenes.Flow(f)).ToList();
            string root = $"{MessageRoot}{_language}/";
            // (every folder but common/: script/ for the story, sk/ for the DLC)
            var files = _fileNames.Where(n => n.StartsWith(root, StringComparison.Ordinal) && !n.StartsWith(root + "common/", StringComparison.Ordinal) && n.EndsWith(".dat", StringComparison.Ordinal))
                .Select(n => n.Substring(root.Length, n.Length - root.Length - 4)).Distinct().ToList();
            var text = EventScenes.ScriptText(_read, root, files, namelist);
            var talk = new System.Text.RegularExpressions.Regex(@"^msg_(Ev_.+?)_talk_");
            var events = new HashSet<string>(text.Keys.Select(k => talk.Match(k)).Where(m => m.Success).Select(m => m.Groups[1].Value), StringComparer.Ordinal);
            var byEvent = new Dictionary<string, List<EventScenes.Flow>>(StringComparer.Ordinal);
            foreach (var f in functions)
                foreach (var ev in f.F.Constants.OfType<string>().Select(s => talk.Match(s)).Where(m => m.Success).Select(m => m.Groups[1].Value).Distinct())
                    (byEvent.TryGetValue(ev, out var l) ? l : byEvent[ev] = new List<EventScenes.Flow>()).Add(f);
            static bool IsReturn(uint i) => LuaChunk.OpOf(i) == LuaChunk.Op.RETURN || LuaChunk.OpOf(i) == LuaChunk.Op.RETURN0 || LuaChunk.OpOf(i) == LuaChunk.Op.RETURN1;

            int found = 0, staged = 0;
            var encounters = Encounters();
            foreach (var tr in trainers)
            {
                string id = (string)tr["id"], name = (string)tr["name"];
                if (string.IsNullOrEmpty(name)) continue;
                string ev = EventOf(id, byEvent);
                if (ev == null) continue;
                string prefix = "msg_" + ev + "_";
                EventScenes.Text Line(string label) =>
                    label.StartsWith(prefix, StringComparison.Ordinal) && label.IndexOf("_btl", prefix.Length - 1, StringComparison.Ordinal) < 0 && text.TryGetValue(label, out var t) ? t : null;
                var me = new HashSet<string>(StringComparer.Ordinal) { name };
                EventScenes.Scene best = null;
                EventScenes.Flow bestFlow = null;
                int bestAnchor = -1;
                foreach (var f in byEvent[ev])
                {
                    int ready = -1, end = -1, first = -1;
                    for (int pc = 0; pc < f.F.Code.Length; pc++)
                        foreach (var s in f.Strings(pc))
                        {
                            if (ready < 0 && (s.StartsWith("EV_CMN_VS_READY", StringComparison.Ordinal) || s == "SYS_SE_BLOCK_VS_READY")) ready = pc;
                            if (end < 0 && s == "EV_CMN_VS_END") end = pc;
                            if (first < 0 && s.StartsWith(prefix, StringComparison.Ordinal)) first = pc;
                        }
                    if (ready < 0 && end >= 0 && end < first) continue;
                    int anchor = ready >= 0 ? ready : Array.FindLastIndex(f.F.Code, IsReturn);
                    if (anchor < 0 || !f.Reachable(anchor)) continue;
                    var scene = EventScenes.Before(f, anchor, Line, me, false, SkipLines);
                    if (best == null || scene.Lines.Count > best.Lines.Count) { best = scene; best.Where = $"{ev}, function at line {f.F.LineDefined}, anchor {anchor}"; bestFlow = f; bestAnchor = anchor; }
                }
                if (best == null || best.Lines.Count == 0) continue;
                EventScenes.Put((Dictionary<string, object>)tr["lines"], best);
                found++;
                if (Staging(bestFlow, bestAnchor, best, prefix, encounters) is Dictionary<string, object> staging) { tr["staging"] = staging; staged++; }
            }
            Log.Add($"event scenes: {found} trainers with their pre-battle talk ({functions.Count} script functions, {events.Count} events with talk), {staged} with their event's staging");
            return found;
        }

        // The event's engine calls a staging reads (the hashed names Haxe gave them; ids only, seen in the Furfrou League's
        // events: Docs/battle-talk-plan.md "The Furfrou League's staging"): an NPC placed (name, x, y, z, yaw in degrees), a
        // camera cut (seconds to move there, {x, y, z}, {pitch, yaw, roll} in degrees, field of view), a talk line (_, label,
        // file, the NPC who says it), one NPC looking at another, an effect loaded (path, its name) and shown (name).
        const string CallWarp = "S96D48505638D0B7B", CallCamera = "S193CA4819E97D746", CallTalk = "S55C1C1048729E0BB",
            CallLookAt = "S40EF2C952E68310B", CallEffectLoad = "S217848E44DF635AC", CallEffectShow = "SDF260BA2433E91E7";

        // The NPC Pokemon the field places (world/ik_data/field: the spawner's id -> its encounter, the encounter -> species
        // and form): what stands beside a boss in their event.
        Dictionary<string, (long dev, long form)> Encounters()
        {
            var result = new Dictionary<string, (long, long)>(StringComparer.Ordinal);
            var byEncounter = new Dictionary<string, (long, long)>(StringComparer.Ordinal);
            // (both tables: values -> root -> the rows)
            static IEnumerable<object> Rows(object table) => Values(table).SelectMany(v => v is Dictionary<string, object> d && d.TryGetValue("root", out var l) && l is List<object> rows ? rows : new List<object> { v });
            foreach (var row in Rows(DecodeTable(PokemonDataPath)))
                if (row is Dictionary<string, object> d && Str(d, "id") is string id) byEncounter[id] = (Num(d, "devNo"), Num(d, "formNo"));
            foreach (var row in Rows(DecodeTable(NpcSpawnerPath)))
                if (row is Dictionary<string, object> d && Str(d, "id") is string id && Str(d, "encountId") is string enc && byEncounter.TryGetValue(enc, out var mon))
                    result[id] = mon;
            return result;
        }
        public const string PokemonDataPath = "world/ik_data/field/pokemon/pokemon_data/pokemon_data/pokemon_data_array.bin";
        public const string NpcSpawnerPath = "world/ik_data/field/npc_spawner/placement_npc_spawner_data/placement_npc_spawner_data/placement_npc_spawner_data_array.bin";
        object DecodeTable(string path)
        {
            var data = _read(path);
            var bfbs = _read(path.Substring(0, path.Length - 4) + ".bfbs");
            return data == null || bfbs == null ? null : new BfbsSchema(bfbs).Decode(data);
        }

        // A boss's pre-battle staging from their event (owner 2026-12-16, "Make it faithful": the Furfrou League), when the
        // event places a Pokemon of theirs beside them looking at the player: where it stands and the camera's cuts, all in
        // the boss's frame (the boss's first place in the event at the origin, facing +z; the game's own axes, right-handed:
        // PokeSim mirrors x), and from which scene line on the "concentration lines" effect shows. Null: no such staging.
        //   { pokemon: { national, form, x, z, yaw }, cuts: [ { line (the scene line it comes before), time (seconds to move
        //     there; 0 = a cut), x, y, z, pitch, yaw, roll, fov } ], lines: <scene line, or -1>, effect: "<particle stem>" }
        static Dictionary<string, object> Staging(EventScenes.Flow f, int anchor, EventScenes.Scene scene, string prefix, Dictionary<string, (long dev, long form)> encounters)
        {
            if (f == null) return null;
            // (only what every way to the battle passes: a branch the player can take instead, declining, isn't the staging)
            var calls = f.CallsWithArgs().Where(c => c.pc < anchor && f.Dominates(c.start, anchor)).ToList();
            static double? D(object o) => o is double d ? d : (double?)null;
            static string S(object o) => o as string;
            // The boss's NPC: who says the scene's lines.
            string boss = calls.Where(c => c.name == CallTalk && c.args.Count >= 4 && S(c.args[1])?.StartsWith(prefix, StringComparison.Ordinal) == true && S(c.args[3]) != null)
                .GroupBy(c => S(c.args[3])).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
            if (boss == null) return null;
            var warps = calls.Where(c => c.name == CallWarp && c.args.Count >= 5 && S(c.args[0]) != null && D(c.args[1]) != null && D(c.args[3]) != null).ToList();
            var bossAt = warps.FirstOrDefault(w => S(w.args[0]) == boss);
            if (bossAt.name == null) return null;
            double bx = D(bossAt.args[1]).Value, by = D(bossAt.args[2]) ?? 0, bz = D(bossAt.args[3]).Value, byaw = D(bossAt.args[4]) ?? 0;
            double r = byaw * Math.PI / 180, fx = Math.Sin(r), fz = Math.Cos(r), sx = Math.Cos(r), sz = -Math.Sin(r);
            (double x, double z) Rel(double x, double z) { double dx = x - bx, dz = z - bz; return (dx * sx + dz * sz, dx * fx + dz * fz); }
            static double Wrap(double a) { a %= 360; return a > 180 ? a - 360 : a < -180 ? a + 360 : a; }
            // Their Pokemon: an NPC Pokemon placed within 1.5 m of them that looks at the player (its last place before the battle).
            var looking = new HashSet<string>(calls.Where(c => c.name == CallLookAt && c.args.Count >= 2 && S(c.args[1]) == "Player").Select(c => S(c.args[0])).Where(n => n != null), StringComparer.Ordinal);
            var mon = warps.Where(w => S(w.args[0]).StartsWith("npc_pokemon", StringComparison.Ordinal) && looking.Contains(S(w.args[0]))).LastOrDefault();
            if (mon.name == null || !encounters.TryGetValue(S(mon.args[0]), out var kind)) return null;
            var (mx, mz) = Rel(D(mon.args[1]).Value, D(mon.args[3]).Value);
            if (mx * mx + mz * mz > 1.5 * 1.5) return null;
            int LineOf(int pc) => scene.Pcs.Count(p => p < pc);
            var cuts = new List<object>();
            foreach (var c in calls.Where(c => c.name == CallCamera && c.args.Count >= 4 && c.args[1] is List<object> pos && pos.Count == 3 && c.args[2] is List<object> rot && rot.Count == 3))
            {
                var pos = (List<object>)c.args[1];
                var rot = (List<object>)c.args[2];
                var (cx, cz) = Rel(D(pos[0]) ?? 0, D(pos[2]) ?? 0);
                cuts.Add(new Dictionary<string, object>
                {
                    ["line"] = (long)LineOf(c.pc), ["time"] = D(c.args[0]) ?? 0, ["x"] = Math.Round(cx, 3), ["y"] = Math.Round((D(pos[1]) ?? 0) - by, 3), ["z"] = Math.Round(cz, 3),
                    ["pitch"] = D(rot[0]) ?? 0, ["yaw"] = Math.Round(Wrap((D(rot[1]) ?? 0) - byaw), 3), ["roll"] = D(rot[2]) ?? 0, ["fov"] = D(c.args[3]) ?? 40,
                });
            }
            // The "concentration lines" (the event loads the particle under a name, then shows that name).
            var loaded = calls.Where(c => c.name == CallEffectLoad && c.args.Count >= 2 && S(c.args[0])?.IndexOf("concentration", StringComparison.Ordinal) >= 0 && S(c.args[1]) != null)
                .ToDictionary(c => S(c.args[1]), c => S(c.args[0]));
            var shown = calls.FirstOrDefault(c => c.name == CallEffectShow && c.args.Count >= 1 && S(c.args[0]) != null && loaded.ContainsKey(S(c.args[0])));
            return new Dictionary<string, object>
            {
                ["pokemon"] = new Dictionary<string, object> { ["dev"] = kind.dev, ["form"] = kind.form, ["x"] = Math.Round(mx, 3), ["z"] = Math.Round(mz, 3), ["yaw"] = Math.Round(Wrap((D(mon.args[4]) ?? 0) - byaw), 3) },
                ["cuts"] = cuts,
                ["lines"] = shown.name != null ? (long)LineOf(shown.pc) : -1L,
                ["effect"] = shown.name != null ? System.IO.Path.GetFileNameWithoutExtension(loaded[S(shown.args[0])]) : "",
            };
        }

        static List<object> Stats(Dictionary<string, object> d)
        {
            var list = new List<object>();
            foreach (var key in StatKeys) list.Add(Num(d, key));
            return list;
        }
    }
}
