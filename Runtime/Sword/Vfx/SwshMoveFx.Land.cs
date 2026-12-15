using System;
using System.Collections.Generic;
using System.Linq;
using PokeModelExporter.Export;
using PokeModelExporter.Formats;

namespace PokeModelExporter.Sword.Vfx
{
    // Wave 7 (dmaxland, 2026-11-19): the Dynamax landing as the game plays it. A trainer battle's Dynamax runs
    // battle/waza/sequence/eg_ball01.bseq (the owner's emulator session: eg_land01.bseq is never read), 1248 frames: the
    // trainer's throw (0-447), then the landing it embeds from 447, picked by condition key 9: 123 / 126 land01, 124 land02,
    // 125 / 127 land03 (a trainer battle: land03 [trace]). Written as swsh_dmaxland.json, one variant per land ("land01",
    // "land02", "land03") through the moves' own writer (WriteVariant), so the engine plays it like any sequence: 16 every
    // Pokemon hidden at 0 and 14 the user shown at 502 / 16 all shown at 978 (the foe out of the way), command 8's stepped
    // scale (450-680), the scale-up glows (95: eg_land_scale_up01 / 03 at 504-634), 28's dark-red tint, 19 the user's
    // to_ba01_land_state held by 24 (speed 0, 450-643), the screen mask's pink pulses (332 / 333 / 340), the fades (197 /
    // 196), the shots after the landing (50 / 52 at 978), its sounds (157, bank eg_ball01).
    // Command 39 (641 / 649; start handler 0x8f648f0 [code]) has no reading in the moves' writer: it makes a task (0x8ebb5d0,
    // update 0x8ebb7d0, a 10-state machine) on who with word 8 = 36 frames, whose preload (0x8f1f250, matched by 39's hash in
    // the preload switch 0x8f1c57c) loads eg_cmn_land_smoke_g and eg_land_shout_wind01 for the user; its update reads the
    // Pokemon's adjustLandFrame / adjustAnimSpeed, plays to_ba01_landC01, then to_ba02_roar01 with eg_land_shout_wind01 on
    // its Waist [code: strings referenced at 0x8ebc2a8 / 0x8ebc31c / 0x8ebced8 / 0x8ebc524 / 0x8ebd5b8 / 0x8ebd868]. Written as
    // an object "landTask" with one command "Swsh/LandTask" (start, Frames, Who) that the engine plays itself (StagePresenter.
    // DmaxLand), and the two effects in "effects". eg_land01.bseq is written too as the variant "land01seq": its roar (19 at
    // 348) and its shout wind (95 / 99 / 104 / 96 on slot 10, 401-517, scale 25 -> 35) are what the engine lines the task's
    // wind up with (the task's own timing is not read).
    // Calyrex's Dynamax (calyrex1, 2026-12-14; a player: "Dynamax Calyrex is Blue"): the game plays a blue copy of the Dynamax set for
    // species 898, every form [code, Shield 1.3.2 main: `cmp w8, #0x382` before eg_down_ball_crw.bseq (0x8ea3c98), eg_down_switch_crw.bseq
    // (0x8ea4410), eg_power_up_crw.bseq (0x8e7cb98), the ball sequences (0x8ea80a4), the storm's handles (0x98a8058 / 0x98a8280 /
    // 0x98a86d0)]: eg_ball01_crw.bseq is eg_ball01 with the particles' "_crw" copies (eg_land_scale_up01 / 03, recoloured pink -> blue)
    // and the screen mask's colour (0.3, 0.8, 1) for (1, 0.3, 0.8) (333 at 525-536) [data]; the land task's wind is
    // eg_land_shout_wind01_crw [code: 0x8f1f450 / 0x8f1f474 in its preload]. Written as the variants "<land>_crw" beside the others.
    public static partial class SwshMoveFx
    {
        public const string LandSequence = "eg_ball01", LandOldSequence = "eg_land01", LandCrownSequence = "eg_ball01_crw";
        public static readonly (string name, uint key9)[] LandVariants = { ("land01", 123), ("land02", 124), ("land03", 125) };
        public static readonly string[] LandTaskEffects = { "eg_cmn_land_smoke_g", "eg_land_shout_wind01" };
        public const string CrownSuffix = "_crw";
        static readonly string[] LandTaskEffectsCrown = { "eg_cmn_land_smoke_g", "eg_land_shout_wind01" + CrownSuffix };

        // crown: eg_ball01_crw.bseq (Calyrex's), written as "land01_crw" ...; null leaves them out.
        public static string ExportLand(SwshSequence ball, SwshSequence land, Func<string, byte[]> readParticle, Func<string, string> source,
            out int emitterCount, Action<string, string, int, int> onTexture = null, Action<string, string, BfresPrimitives.Primitive> onPrimitive = null,
            SwshSequence crown = null)
        {
            var w = new JsonWriter(indent: false);
            var effects = new SortedSet<string>(StringComparer.Ordinal);
            var known = new Dictionary<string, bool>(StringComparer.Ordinal);
            _exists = n => known.TryGetValue(n, out var k) ? k : known[n] = readParticle(n) != null;
            w.BeginObject().Name("version").Value(1).Name("move").Value(0).Name("fps").Value(60).Name("game").Value("sword-shield");
            w.Name("variants").BeginArray();
            var lands = LandVariants.Select(v => (v.name, v.key9, ball, LandTaskEffects)).ToList();
            if (crown != null) lands.AddRange(LandVariants.Select(v => (v.name + CrownSuffix, v.key9, crown, LandTaskEffectsCrown)));
            foreach (var (name, key9, seq, taskEffects) in lands)
            {
                _sequence = LandSequence; // (the crown copy keeps eg_ball01's records and clock)
                var keys = new Dictionary<int, uint>(Normal) { [23] = 172u, [9] = key9 };
                var one = new JsonWriter(indent: false);
                one.BeginArray();
                WriteVariant(one, name, seq, 0, seq.Length, effects, keys);
                one.EndArray();
                string json = one.ToString();
                json = json.Substring(1, json.Length - 2); // the variant object
                // The task of command 39 for this land (who, word 8 = its frames) spliced in as one more object.
                var task = seq.Records.FirstOrDefault(r => r.Command == 39 && r.Conditions[9] == key9);
                if (task != null && json.EndsWith("]}", StringComparison.Ordinal))
                {
                    var t = new JsonWriter(indent: false);
                    t.BeginObject().Name("name").Value("landTask").Name("commands").BeginArray()
                        .BeginObject().Name("type").Value("Swsh/LandTask").Name("start").Value(task.Start)
                        .Name("Who").Value(Who(task.Int(0)) ?? "ATK").Name("Mode").Value(task.Int(4)).Name("Frames").Value(task.Int(8))
                        .Name("Smoke").Value(taskEffects[0]).Name("Wind").Value(taskEffects[1])
                        .Name("LandClip").Value("ba01_landC01").Name("RoarClip").Value("ba02_roar01").Name("WindBone").Value("Waist")
                        .EndObject();
                    // The camera commands the moves' writer leaves out, for this land: 59 the landing's camera clip (its file's
                    // stem), 64 the waiting camera (word 0) [data]; key 27 (the camera's variants under land01) at its smallest.
                    uint k27 = seq.Records.Where(r => r.Conditions[9] == key9 && r.Conditions[27] != 0).Select(r => r.Conditions[27]).DefaultIfEmpty(0u).Min();
                    bool Mine(SwshSequence.Record r) => (r.Conditions[9] == 0 || r.Conditions[9] == key9) && (r.Conditions[27] == 0 || r.Conditions[27] == k27) && r.Conditions[1] <= 2;
                    foreach (var r in seq.Records.Where(r => (r.Command == 59 || r.Command == 64) && r.Start >= task.Start - 200 && Mine(r)).OrderBy(r => r.Start))
                    {
                        t.BeginObject().Name("type").Value(r.Command == 59 ? "Swsh/LandCamera" : "Swsh/WaitCamera").Name("start").Value(r.Start);
                        if (r.Conditions[1] != 0) t.Name("Side").Value((int)r.Conditions[1]);
                        if (r.Command == 59) t.Name("Clip").Value(System.IO.Path.GetFileNameWithoutExtension(r.Text(0, 256).Replace('\\', '/')));
                        else t.Name("Value").Value(r.Int(0));
                        t.EndObject();
                    }
                    t.EndArray().EndObject();
                    json = json.Substring(0, json.Length - 2) + (json.EndsWith("[]}", StringComparison.Ordinal) ? "" : ",") + t + "]}";
                }
                w.Raw(json);
            }
            if (land != null)
            {
                _sequence = LandOldSequence;
                WriteVariant(w, "land01seq", land, 0, land.Length, effects, new Dictionary<int, uint>(Normal) { [23] = 172u });
            }
            _sequence = null;
            w.EndArray();
            foreach (var e in LandTaskEffects) effects.Add(e);
            if (crown != null) foreach (var e in LandTaskEffectsCrown) effects.Add(e);
            w.Name("effects").BeginObject();
            emitterCount = WriteEffects(w, effects, readParticle, source, onTexture, onPrimitive);
            w.EndObject().EndObject();
            return w.ToString();
        }
    }
}
