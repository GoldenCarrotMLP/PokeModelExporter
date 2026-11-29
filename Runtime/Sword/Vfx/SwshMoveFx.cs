using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using PokeModelExporter.Export;
using PokeModelExporter.Formats;
using PokeModelExporter.Scarlet;

namespace PokeModelExporter.Sword.Vfx
{
    // Turns Sword/Shield's battle sequences (.bseq, SwshSequence) of one move into the same MoveFx JSON Scarlet/Violet's
    // timelines become (SvMoveFx), so the engine's MoveFxPlayer plays them: variants of objects with timed commands, and
    // the particle recipes (VFXB, the same version as SV's) of every effect they name. Our own mapping of the commands
    // decoded in Docs/swsh-vfx-research.md, checked frame by frame against the game (Pyro Ball, Surging Strikes).
    //
    // Variants: ew<move> -> "", ew<move>_poke_only -> "poke_only", ew<move>_attack -> "attack", ew<move>_<n> -> "<n>".
    // A sequence the game plays in parts (command 265: segment frames, e.g. Surging Strikes' three hits 0-348, 350-420,
    // 422-510; the battle pauses for the hit's messages between them) becomes one variant per part: "<name>_1", "_2"...
    //
    // Units: Sword/Shield works in centimetres, Scarlet/Violet (and these files) in metres. Sequence offsets are scaled
    // here, and each emitter's lengths (sizes, speeds, emission shapes, gravity, translation animation) too, so the
    // engine draws both games' effects the same way.
    //
    // Commands written (besides SV's names where the meaning is the same):
    //   Particle/Emit (Link), Particle/Stop (Fade | Kill), GameObject/SetTranslation, SetScale, SetRotation,
    //   SetRotationtoTarget, AttachTransform (Node = the SwSh bone, e.g. EffWideUse01), GameObject/Shake,
    //   Title/Battle/AttackMotion, GaugeDamage, CameraShake, Title/PostEffect/ChromaticAberation*, RadialBlur*,
    //   Audio/PostEventGlobal, and Sword/Shield's own:
    //   Swsh/PlayClip {Clip}                         the user's clip (a signature move's, "to_ba50_wideuse01" = ba50_wideuse01)
    //   Swsh/MotionSpeed {Mode 0 set / 1 restore, Speed}  slow motion of one Pokemon's animation
    //   Swsh/Reaction {Motion}                       a Pokemon's motion by the game's table (command 18, main 0x8f62a80):
    //                                                0 / 6 = to_ba10_waitA01 (its battle wait), 16 = the damage motion
    //   Swsh/Tint {From, To} (rgba)                  the Pokemon's colour multiplied, tweened over the range
    //   Swsh/Camera {Target, Node, Eye, Look (m, in the Pokemon's facing), Fov (0 keep), Ease}  explicit camera pose
    //   Swsh/CameraRoll {Angle}                      degrees about the view axis
    //   Swsh/Home {HomeEase}                         a Pokemon back to its place (command 5)
    //   Swsh/ScreenBlur {Center, Strength, Amount, Mode, BlurEase, Off} the screen's zoom blur (334 / 335)
    //   Swsh/FieldDim {On}                           the background dims for the move (command 235: 0 on, 1 off; "SwshLegacy" since
    //                                                wave 1: 235 is Swsh/TrainerVisible {Visible}, the dim is the mask)
    //   Swsh/Mask {On | Off, Color, Value, Model, Tween}  the screen mask (332 on / off, 333 colour and value tweened);
    //   Swsh/MaskLayer {Entries (kind, first, last) x 4 | Off} (340 / 341); Swsh/CameraShake {From, To (m), Cycles, Axis,
    //                                                Eye, Look} (57)
    //   Swsh/ModelShake {From, To (m), Phase0, Phase1 (cycles), Axis, Mirror, RawEnd}  a Pokemon's sine shake (32, wave 2)
    //   Swsh/SoundBank {Bank}
    //   Swsh/ColorGradeEnable {Enable}, Swsh/ColorGrade {Gain, Lift, Gamma, Kelvin, Negative}   commands 347 / 348
    // Any command can carry "Side": 1 = only when the user is on the player's side, 2 = on the foe's (condition key 1).
    public static partial class SwshMoveFx
    {
        public const float Unit = 0.01f; // centimetres -> metres
        const int DimTintAfter = 105;
        public static float XSign = Environment.GetEnvironmentVariable("SWSH_XSIGN") == "-1" ? -1 : 1; // (research toggle: -1 negates x)
        // Key 1 = 3 / 4 (the first target on the player's side / not) kept as Side 3 / 4 (wave 7, wildfire; WriteVariant).
        public static bool TargetSides = Environment.GetEnvironmentVariable("SWSH_TARGETSIDE") != "0";
        // The battle height (metres) of a species' form, for the form changes the sequences make (command 267: Eternabeam's
        // Eternatus becomes Eternamax, 66 m): set by the caller that has the game open (SwshGame.BattleHeight); null = unknown.
        public static Func<int, int, float> BattleHeightOf;

        // sequences: stem ("ew780", "ew780_poke_only") -> the decoded file. readParticle: an effect name ("ew780_ball") ->
        // its VFXB bytes (null when missing). source: an effect name -> the path textures/primitives are recorded under.
        public static string Export(int move, IReadOnlyDictionary<string, SwshSequence> sequences, Func<string, byte[]> readParticle,
            Func<string, string> source, out int emitterCount, Action<string, string, int, int> onTexture = null,
            Action<string, string, BfresPrimitives.Primitive> onPrimitive = null)
        {
            var w = new JsonWriter(indent: false);
            var effects = new SortedSet<string>(StringComparer.Ordinal);
            w.BeginObject().Name("version").Value(1).Name("move").Value(move).Name("fps").Value(60).Name("game").Value("sword-shield");
            w.Name("variants").BeginArray();
            // A Max Move's own sequences (eg<move>*) replace the empty ew<move> stubs (10 frames, one record) the game keeps
            // for the move numbers 743 and 757-774.
            bool max = sequences.Keys.Any(k => k.StartsWith("eg", StringComparison.Ordinal));
            var known = new Dictionary<string, bool>(StringComparer.Ordinal);
            _exists = n => known.TryGetValue(n, out var k) ? k : known[n] = readParticle(n) != null;
            foreach (var kv in sequences.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                bool eg = kv.Key.StartsWith("eg", StringComparison.Ordinal);
                if (max && !eg) continue;
                string stem = (eg ? "eg" : "ew") + move;
                string name = kv.Key.Length > stem.Length ? kv.Key.Substring(stem.Length).TrimStart('_') : "";
                // ew713_1_poke_only -> "poke_only_1" (the engine's name for a signature version's hits)
                var hit = System.Text.RegularExpressions.Regex.Match(name, @"^(\d+)_(poke_only.*)$");
                if (hit.Success) name = hit.Groups[2].Value + "_" + hit.Groups[1].Value;
                // eg757_0006 -> "gmax0006" (Charizard's G-Max Wildfire: the Max Move of its type, the species' number in the
                // file's name), eg765_0009_turn -> "gmax0009_turn"; the "gmax" keeps them out of the plain hits (MoveFxData.Variant)
                if (eg && name.Length >= 4 && char.IsDigit(name[0])) name = "gmax" + name;
                _sequence = kv.Key;
                foreach (var profile in Profiles(kv.Value, eg))
                    foreach (var (suffix, from, to) in Segments(kv.Value))
                    {
                        string n = suffix == null ? name : (name.Length > 0 ? name + "_" : "") + suffix;
                        if (profile.suffix.Length > 0) n = n.Length > 0 ? n + "_" + profile.suffix : profile.suffix;
                        WriteVariant(w, n, kv.Value, from, to, effects, profile.keys);
                    }
            }
            w.EndArray();
            w.Name("effects").BeginObject();
            emitterCount = WriteEffects(w, effects, readParticle, source, onTexture, onPrimitive);
            w.EndObject().EndObject();
            return w.ToString();
        }

        // The effects' emitters (name -> [emitters]) into an open "effects" object; the count written.
        static int WriteEffects(JsonWriter w, IEnumerable<string> effects, Func<string, byte[]> readParticle, Func<string, string> source,
            Action<string, string, int, int> onTexture, Action<string, string, BfresPrimitives.Primitive> onPrimitive)
        {
            int emitterCount = 0;
            // Sword/Shield's own rules while its emitters are written (SvMoveFx.Swsh: programs for what the combiner can't
            // model, unclamped texture alpha sums, records in centimetres).
            bool swsh = SvMoveFx.Swsh, beyond = SvMoveFx.BeyondCombiner, rawAdd = SvMoveFx.RawAlphaAdd;
            float recordUnit = SvShaderGen.RecordUnit;
            bool absPow = NvToHlsl.AbsPow;
            SvMoveFx.Swsh = SvMoveFx.BeyondCombiner = SvMoveFx.RawAlphaAdd = true;
            SvShaderGen.RecordUnit = Unit;
            NvToHlsl.AbsPow = true; // POW as the game's compiled programs do it (Docs/swsh-vfx-research.md, shaders vs dumps)
            try
            {
            foreach (var name in effects)
            {
                var data = readParticle(name);
                if (data == null) continue;
                var file = VfxbFile.Read(data);
                string path = source(name);
                w.Name(name).BeginArray();
                foreach (var e in file.Sets.SelectMany(s => s.Emitters))
                {
                    ScaleUnits(e, Unit);
                    emitterCount += SvMoveFx.Emitter(w, e, file, child: false);
                    if (onTexture != null) SvMoveFx.ReportTextures(e, file, path, onTexture);
                    if (onPrimitive != null) SvMoveFx.ReportPrimitives(e, file, path, onPrimitive);
                }
                w.EndArray();
            }
            }
            finally
            {
                SvMoveFx.Swsh = swsh;
                SvMoveFx.BeyondCombiner = beyond;
                SvMoveFx.RawAlphaAdd = rawAdd;
                SvShaderGen.RecordUnit = recordUnit;
                NvToHlsl.AbsPow = absPow;
            }
            return emitterCount;
        }

        // The Dynamax storm (wave 7, storm; Docs/swsh-vfx-research.md "Wave 7 (storm)"): archive/g_effect/g_effect.gfpak, the
        // resources the code loads into one holder while a battle is set up (0x98b0870 with the battle's flag, its loaded callback
        // 0x98b0f30 [code]): the particles eg_cmn_G_Storm (the sky's vortex), eg_cmn_G_Thunder (its bolts) and eg_cmn_G_under_light
        // (light under a giant), the red cloud model eg_cmn_cloud01 with its clip (a giant's EffGcloud01 locator) and
        // projection_effect_col.bntx. Written as a MoveFx file with no variants (swsh_gstorm.json; the stage plays the sets
        // itself, MoveFxLibrary.GStorm) and the model's path, which the engine converts like a scene model (SwshEffectModel,
        // entries of the archive by name).
        public const string StormArchive = "archive/g_effect/g_effect.gfpak";
        public static readonly string[] StormEffects = { "eg_cmn_G_Storm", "eg_cmn_G_Thunder", "eg_cmn_G_under_light" };
        public const string StormCloud = "eg_cmn_cloud01";
        public static string StormPath(string name) => $"{StormArchive}/{name}.ptcl";

        public static string ExportStorm(Func<string, byte[]> readParticle, Func<string, string> source, out int emitterCount,
            Action<string, string, int, int> onTexture = null, Action<string, string, BfresPrimitives.Primitive> onPrimitive = null)
        {
            var w = new JsonWriter(indent: false);
            w.BeginObject().Name("version").Value(1).Name("move").Value(0).Name("fps").Value(60).Name("game").Value("sword-shield");
            w.Name("cloud").Value($"swsh:{StormArchive}/{StormCloud}.gfbmdl");
            w.Name("variants").BeginArray().EndArray();
            w.Name("effects").BeginObject();
            emitterCount = WriteEffects(w, StormEffects, readParticle, source, onTexture, onPrimitive);
            w.EndObject().EndObject();
            return w.ToString();
        }

        // The parts the game plays one at a time (command 265's frame pairs); one part = the whole file.
        static List<(string suffix, int from, int to)> Segments(SwshSequence s)
        {
            var list = new List<(string, int, int)>();
            var seg = s.Records.FirstOrDefault(r => r.Command == 265);
            if (seg != null)
            {
                for (int i = 0; i + 8 <= seg.Args.Length; i += 8)
                {
                    int a = seg.Int(i), b = seg.Int(i + 4);
                    if (b <= a) break;
                    list.Add(((list.Count + 1).ToString(), a, b));
                }
            }
            if (list.Count <= 1) return new List<(string, int, int)> { (null, 0, s.Length) };
            return list;
        }

        // A length in metres from the files' centimetres, in the game's own axes: the engine mirrors x (FxSpace) as for
        // Scarlet/Violet, whose models and Sword/Shield's clips on them are mirrored the same way (Pyro Ball's ball rides
        // Cinderace's EffWideUse01 at its local +x and the game's shot at 162 shows it over the viewer's left; with x
        // negated it showed on the right).
        static float[] Metres(SwshSequence.Record r, int at) => new[] { XSign * r.Float(at) * Unit, r.Float(at + 4) * Unit, r.Float(at + 8) * Unit };

        // Who (0x8e750e0, jump table 0xa559554) [code, re-read from the dump in wave 5]: 0 the user (ctx+0x16fc), 1 every target
        // in turn (ctx+0x1704 + 4i; singles: the one), 2 ctx+0x1700 (the main target, set beside the user slot: singles' DEF),
        // 3 battle slot 0 (the table's entry jumps past `mov w0, #0xff` to the `ret` with w0 = 0 already set), 4-9 slots 1, 2, 3,
        // 4, 5, 6 in order (entries 8 / 9 land on `mov w0, #5` / `#6`: the code's order is 6 then 5, the table swaps them back);
        // > 9 nobody (0xff). Even slots the player's side, odd the foe's (0x8e74400). In a single battle only slots 0 and 1 hold
        // a Pokemon: who 3 = "SLOT0" (the player's side's), who 4 = "SLOT1" (the foe's side's); 5-9 are doubles' slots. (Wave 4
        // read 3 as nobody and 4-9 as 1, 2, 3, 4, 6, 5; wave 5's two readings disagreed, settled from the table's words.)
        public static bool WhoSlots = Environment.GetEnvironmentVariable("SWSH_WHOSLOTS") != "0"; // (research: "0" = only 0 / 1, as before wave 4)
        public static bool GaugeAt185 = Environment.GetEnvironmentVariable("SWSH_GAUGE185") != "0"; // (wave 5: the HP gauge at the first 185, the hit; "0" = at the first damage motion, as before)
        public static bool Wave5Cameras = Environment.GetEnvironmentVariable("SWSH_CAMERAS5") != "0"; // (wave 5: 47's relative / axes, 48 as read, 51, 54; "0" = as before)
        public static bool Wave5Grade = Environment.GetEnvironmentVariable("SWSH_GRADE5") != "0"; // (wave 5: 348 tweened with its easing, its defaults flag; "0" = at once, as before)
        public static bool WhoMain = Environment.GetEnvironmentVariable("SWSH_WHO23") != "0"; // (research: "0" = who 2 / 3 dropped, as before wave 5)
        static string Who(int who) => who == 0 ? "ATK" : who == 1 ? "DEF" : who == 2 && WhoMain ? "DEF" : who == 3 && WhoMain && WhoSlots ? "SLOT0"
            : who == 4 && WhoSlots ? "SLOT1" : null;

        // The sequence's anchor ids -> a point on the Pokemon (SV's locator names; MoveFxPlayer.Point falls back to the
        // nearest anchor). Measured from how the moves use them (Docs/swsh-vfx-research.md "Anchors").
        public static string Anchor(int id) => id switch
        {
            0 => "origin", 1 => "origin", 13 => "origin", 14 => "origin", 16 => "origin",
            15 => "home", // where the stage put the Pokemon, not where the sequence has moved it (Surging Strikes' camera)
            2 => "eff_rangeattack01", 3 => "eff_attack01", 4 => "eff_headcenter01", 5 => "eff_center01",
            // 6, 11, 12 by Sword/Shield's own bone (SwshImport adds them to the model; MoveFxPlayer.Point falls back to
            // SV's eff_overhead01 / eff_attack01 / eff_attack02 on a model without them). 11 / 12 as the two hands is read
            // from Surging Strikes' five jabs alternating them; the bones' parents are the model's own.
            6 => "EffOverHead01", 7 => "eff_eye01", 8 => "eff_mouth01",
            11 => "EffHand01", 12 => "EffHand02",
            _ => "eff_center01",
        };

        // The game's own anchor table (main.nss 0x8ecb4d0 / 0x8ecf970, the point resolver 0x8e84300 that the camera (50) and
        // the effect position (99, through 0x8e84d50) share; Ryubing-research RESEARCH.md "Points (code)") [code]: the
        // locator each id names. 1 / 2 (per form, not decoded) and 31-34 (box points) keep Anchor's names. Written for the
        // commands that came without a name before (111: an effect riding an anchor).
        public static string CodeAnchor(int id) => id switch
        {
            0 => "origin", 16 => "origin", 1 => Anchor(1), 2 => Anchor(2),
            4 => "EffOverHead01", 5 => "EffFront01", 30 => "EffFront01", 6 => "EffHeadCenter01", 7 => "EffEye01", 8 => "EffMouth01",
            9 => "EffHorn01", 10 => "EffTail01", 11 => "EffHand01", 12 => "EffHand02", 13 => "EffFoot01", 14 => "EffFoot02",
            _ => id >= 31 && id <= 34 ? Anchor(id) : "EffCenter01",
        };

        // Sword/Shield's effect bones -> SV's locators (a bone the model carries itself, EffWideUse01, stays as it is).
        public static string Bone(string swsh) => swsh switch
        {
            "EffCenter01" => "eff_center01", "EffHeadCenter01" => "eff_headcenter01", "EffOverHead01" => "eff_overhead01",
            "EffMouth01" => "eff_mouth01", "EffEye01" => "eff_eye01", "EffEye02" => "eff_eye02", "EffFront01" => "eff_front01",
            "EffHand01" => "eff_attack01", "EffHand02" => "eff_attack02", "EffFoot01" => "eff_attack01", "EffFoot02" => "eff_attack02",
            "EffAttack01_01" => "eff_attack01", "EffShoot01_01" => "eff_rangeattack01", "EffShoot02_01" => "eff_rangeattack02",
            _ => swsh,
        };

        // An ordinary battle's value of the condition keys whose meaning the files show (Behemoth Blade, 2026-11-17):
        //   0 = 6 only with the raid's four sides (1=4: Behemoth Blade's 344 / 345) and the Max Moves' raid shots: a Max Raid;
        //       never the usual case (MaxRaid); 0 = 1, 2, 4, 7 stay as before (their smallest value);
        //   4 = 62 / 63: 62 frames a big target (Behemoth Blade's shots of the target at 34 m under 62, 16 m under 63,
        //       the same 34 m as 23=172), so 63 = an ordinary-size target;
        //   5 = 64 / 65: 132 of the 137 particles under 64 are eg_cmn_G_Wall (the raid boss's barrier), none under 65;
        //   23 = 170 / 172 / 173, only in Dynamax Cannon, Behemoth Blade / Bash (the moves that hit Dynamax harder),
        //       eg757 and eg_special_action: 172 = the target Dynamaxed (the far shots, `_g` hits), 173 = the special
        //       battle against Eternamax (with 4 for its size), 170 = an ordinary target.
        // Before this the smallest value won for every key: Behemoth Blade drew the raid barrier and the Dynamax-size shots.
        const uint MaxRaid = 6;
        // (wave 5, scenemodels: 12 = 60 / 61 only in Dragon Darts (ew720: 60 loads ew720_bullet_poke_rare, the shiny Dreepy; 61
        // ew720_bullet_poke) and the ball sequences (61): 61 = not shiny, the usual case; the smallest value took the shiny one)
        static readonly Dictionary<int, uint> Normal = new Dictionary<int, uint> { [4] = 63, [5] = 65, [12] = 61, [23] = 170 };

        // The battles a sequence is written for (Max Moves, 2026-11-17). Key 23 in the Max Moves' own sequences (eg757 and
        // the 23-keyed ew moves) is 172 or 173, never 170: 172 = a Dynamax battle (someone on the field is Dynamaxed: the
        // Max Move's user; Behemoth Blade's Dynamaxed target), 173 = the special battle against Eternamax (anchor 31 shots,
        // `eg757`'s cmd110 locators), 170 = nobody Dynamaxed. Key 4 = 62 the target is big (Dynamaxed), 63 ordinary.
        //   ""     the usual battle: ew 23 = 170, eg (the user Dynamaxed) 23 = 172; an ordinary target (4 = 63);
        //   "big"  the target Dynamaxed (4 = 62, 23 = 172): written when the file has records under 4 = 62 or 23 = 172;
        //   "raid" a Max Raid against a Dynamaxed boss with no barrier up (0 = 6, 4 = 62, 5 = 65): eg files with 0 = 6 records
        //          beyond the side-less signal 345 (not played in our battles; the owner's G-Max Volt Crash footage is one).
        static IEnumerable<(string suffix, Dictionary<int, uint> keys)> Profiles(SwshSequence s, bool eg)
        {
            yield return ("", new Dictionary<int, uint>(Normal) { [23] = eg ? 172u : 170u });
            bool Has(int key, uint value) => s.Records.Any(r => r.Conditions[key] == value);
            if (Has(4, 62) || Has(23, 172))
                yield return ("big", new Dictionary<int, uint> { [4] = 62, [5] = 65, [23] = 172 });
            if (eg && s.Records.Any(r => r.Conditions[0] == MaxRaid && r.Command != 345))
                yield return ("raid", new Dictionary<int, uint> { [0] = MaxRaid, [4] = 62, [5] = 65, [23] = 172 });
        }

        // How the game's clock runs through a sequence where the data doesn't say, fitted to the owner's footage (frames at 60 fps):
        //   Lead: the frames the game runs before the move shows, all at once (the first frame shown is Lead's; the
        //         clip, the field's fade and the particles start there);
        //   Holds: the sequence's clock stops for that many frames at that frame while the rest plays on;
        //   End: the move hands back to the battle there (the frames after it never show).
        // Behemoth Blade (owner 2026-11-17: "frames 0-166 are a wait"): its first camera shot shows at 166 with the clip at its
        // start; 1:1 with the footage from there to the target shots (449 / 457 within 4 video frames); the 517 cut 19
        // frames late and the white fade (197 at 565, its 24 / 24 / 30 frames exactly) 67 late: holds at the hit signals 183
        // (514) and 185 (529), the HP gauge draining from r207 to r250; the battle comes back under the fade back (613), the
        // 607-749 shot never shows. 751 frames -> 166 + 447 + 67 = about 8.6 s shown, the clip's 8.57 s.
        static readonly Dictionary<string, (int Lead, (int At, int Frames)[] Holds, int End)> Timing = new Dictionary<string, (int, (int, int)[], int)>
        {
            // (empty since 2026-11-17: the Behemoth Blade entry was fitted to Behemoth Bash's file, ew782; Behemoth Blade is
            // ew781 and runs straight, its cuts on the data's frames: see swsh-vfx-research.md "Command 50 read from the game's code")
        };
        [ThreadStatic] static string _sequence;
        [ThreadStatic] static Func<string, bool> _exists; // an effect file exists (95's _g copies)

        sealed class Cmd
        {
            public string Type;
            public int Start, End = -1;
            public readonly List<(string, object)> Params = new List<(string, object)>();
            public Cmd P(string k, object v) { Params.Add((k, v)); return this; }
        }

        sealed class Obj
        {
            public string Name;
            public string Effect;
            public int Slot, Start, Side;
            public string Model; // a scene model's file (wave 5: SwshMoveFx.Scene.cs), "swsh:<path under bin/>"
            public bool Scene;   // a scene model's object (m<slot>; a locator has no Model)
            public readonly List<Cmd> Commands = new List<Cmd>();
        }

        static void WriteVariant(JsonWriter w, string name, SwshSequence s, int from, int to, SortedSet<string> effects, Dictionary<int, uint> keys)
        {
            // Conditions other than the user's side (key 1): the keys read from what they hold (survey of all 1551 files) take
            // the battle's value (keys: Profiles), even when the file has no record for it; the other keys their smallest value in
            // the file. Key 1 = 3 / 4 is the target's side, not doubles' (wave 7, wildfire [code: the record matcher 0x8e7f660's
            // key-1 jump table: 1 / 2 = the user (ctx+0x16fc) on the player's side / not, 3 / 4 = the first target (ctx+0x1704,
            // filled by 0x8e7b3c0) on the player's side / not]): kept as "Side" 3 / 4 (MoveFxPlayer.OnThisSide). G-Max Wildfire's
            // fire column (eg757_0006_01_bullet_fire, 194-289 under 1 = 4) was dropped with them. SWSH_TARGETSIDE=0 drops them again.
            var usual = new Dictionary<int, uint>(keys);
            foreach (var r in s.Records)
                for (int k = 0; k < r.Conditions.Length; k++)
                    if (k != 1 && !keys.ContainsKey(k) &&r.Conditions[k] != 0 && !(k == 0 && r.Conditions[k] == MaxRaid) && (!usual.TryGetValue(k, out var u) || r.Conditions[k] < u)) usual[k] = r.Conditions[k];
            bool Possible(SwshSequence.Record r)
            {
                if (r.Start < from || r.Start > to) return false;
                if (r.Conditions[1] > (TargetSides ? 4u : 2u)) return false;
                for (int k = 0; k < r.Conditions.Length; k++)
                    if (k != 1 && r.Conditions[k] != 0 && (!usual.TryGetValue(k, out var v) || r.Conditions[k] != v)) return false;
                return true;
            }
            var records = s.Records.Where(Possible).ToList();
            var objects = new List<Obj>();
            Obj Named(string n)
            {
                var o = objects.Find(x => x.Name == n && x.Effect == null);
                if (o == null) objects.Add(o = new Obj { Name = n });
                return o;
            }
            Cmd Add(Obj o, SwshSequence.Record r, string type, bool ranged = false)
            {
                var c = new Cmd { Type = type, Start = r.Start - from, End = ranged && r.End > r.Start ? Math.Min(r.End, to) - from : -1 };
                if (r.Conditions[1] != 0) c.P("Side", (int)r.Conditions[1]);
                o.Commands.Add(c);
                return c;
            }
            // Particles first: each its own object, which the slot's other commands then move, scale, attach and stop.
            int count = 0;
            foreach (var r in records.Where(r => r.Command == 95))
            {
                string effect = System.IO.Path.GetFileNameWithoutExtension(r.Text(0, 256).Replace('\\', '/'));
                if (string.IsNullOrEmpty(effect)) continue;
                // Per-target copies (+260) [code: 95's creation 0x8f65c10, 0x8ed99f0]: one emitter set per target of the move,
                // each loading <name>_g.ptcl instead when that target is Dynamaxed. Singles have one target, so one set; on the
                // "big" profile (the target Dynamaxed) the _g file where it exists (wave 4).
                bool perTarget = r.Int(260) != 0;
                if (perTarget && keys.TryGetValue(4, out var big) && big == 62 && _exists != null && _exists(effect + "_g")) effect += "_g";
                effects.Add(effect);
                var o = new Obj { Name = $"p{r.Slot}_{++count}", Effect = effect, Slot = r.Slot, Start = r.Start, Side = (int)r.Conditions[1] };
                objects.Add(o);
                var emit = Add(o, r, "Particle/Emit").P("Link", true);
                // The pre-roll (+272) [code: nonzero -> instance+0x4c0; the instance's next update 0x8ee0ea0 steps the set that
                // many frames at once (0x8b94fe0 -> 0x9dd9d90, N steps of 1.0), then -1] (wave 4)
                if (r.Int(272) > 0) emit.P("PreRoll", r.Int(272));
                if (perTarget) emit.P("PerTarget", true);
                // The render group (+264; +276 its alternate) [code: 0x8ee0890 binds the set to [renderer+0x3c0] + 0x410 for 0,
                // 0x418 for 1, 0x408 for 2, 0x420 for 3, 0x428 for 4] (wave 1, 2026-11-18): group 2 holds the background-like
                // effects (Eternabeam's storm and cloud, Max Hailstorm's cloud, rain backdrops, the darkness under a Pokemon).
                if (r.Int(264) != 0) emit.P("RenderGroup", r.Int(264));
                if (r.Int(276) != 0) emit.P("RenderGroupAlt", true);
                // The emit record's end (2026-11-18): not a kill. Behemoth Blade's ew781_sword01 ends at 147, yet its blue sparks
                // (kona_Copy1_Copy1: born 71-75, life 160, alpha fade on stop) still drift along the blade at 164-182 in the
                // footage, and its gogogo cover sphere (ends 212, life to 250) is the black void the tunnel's lines show on.
                // Written as RecordEnd; the engine leaves the effect to play out (MoveFxPlayer.SwshEndKills = the old kill).
                // Since wave 1 (2026-11-18), read from the code: a range of 2+ frames schedules a task that kills the emitter set at
                // its end, particles and all (main 0x8eb3d70 -> 0x8b98740 -> 0x9dda880); a shorter range has none. "SwshKill"
                // says which (MoveFxPlayer.SwshEndKills plays it; off, the fitted play-out above).
                if (r.End > r.Start && r.End <= to) o.Commands.Add(new Cmd { Type = "Particle/Stop", Start = r.End - from }.P("RecordEnd", true).P("SwshKill", r.End - r.Start >= 2));
            }
            // The particle object a slot's command belongs to: the latest one started by then (of the same side).
            List<Obj> ParticlesOf(SwshSequence.Record r)
            {
                int side = (int)r.Conditions[1];
                var mine = objects.Where(o => o.Effect != null && o.Slot == r.Slot && (side == 0 || o.Side == 0 || o.Side == side)).ToList();
                if (mine.Count == 0) return mine;
                int start = mine.Where(o => o.Start <= r.Start).Select(o => o.Start).DefaultIfEmpty(mine.Min(o => o.Start)).Max();
                return mine.Where(o => o.Start == start).ToList();
            }
            // A position record (99, and a locator's 125 in the same layout): who, anchor, offset (cm), % of the range the move
            // takes, follow, ..., easing; on o from frame `at` (a locator's move copied onto an effect that took it up later).
            void Position(Obj o, SwshSequence.Record r, int at)
            {
                string target = Who(r.Int(0));
                if (target == null) return;
                int percent = r.Int(20), follow = r.Int(24), ease = r.Int(44);
                var c = Add(o, r, "GameObject/SetTranslation", ranged: true).P("Target", target).P("Node", Anchor(r.Int(4)))
                    .P("Translation", Metres(r, 8)).P("TransformType", follow != 0 ? 0 : 1).P("SwshEase", ease).P("Moved", true)
                // (the id as the record has it: on Sword/Shield's own stage the engine resolves it by the game's table,
                // MoveFxPlayer.SwshCodeAnchors; the name above stays for our stage)
                .P("Anchor", r.Int(4));
                // The placement's flags as its handler reads them (99 0x8f67510 -> 0x8e84d50 -> the resolver 0x8e84300, wave 1
                // 2026-11-18) [code]: the point is sampled once and tweened, never followed; +24 mirrors the offset's x by the
                // side (the word TransformType above took as "follow"), +28 scales the offset by the Pokemon's scale, +32 copies
                // the Pokemon's turn onto the effect, +36 turns the offset by its facing, +48..+56 which axes it sets; the share
                // (+20) is of the distance over the whole range (can pass 100). The shortened range below is the old reading.
                c.P("SwshMirror", follow != 0).P("SwshSized", r.Int(28) != 0).P("SwshCopyRotation", r.Int(32) != 0).P("SwshOwnFrame", r.Int(36) != 0);
                if (r.Args.Length >= 60 && (r.Int(48) == 0 || r.Int(52) == 0 || r.Int(56) == 0))
                    c.P("SwshAxes", new[] { r.Int(48) != 0 ? 1f : 0f, r.Int(52) != 0 ? 1f : 0f, r.Int(56) != 0 ? 1f : 0f });
                if (percent > 0 && percent != 100) c.P("SwshShare", percent / 100f);
                if (c.End > c.Start) c.P("RawEnd", c.End);
                if (c.End > c.Start && percent > 0 && percent < 100) c.End = c.Start + Math.Max(1, (int)Math.Round((c.End - c.Start) * percent / 100.0));
                if (at > r.Start) { c.Start = at - from; if (c.End >= 0 && c.End <= c.Start) c.End = -1; }
            }
            // 336 / 347 / 349 switched on with a range of 2+ frames switch themselves off at its end [code: their handlers 0x8f77810 /
            // 0x8f7a1d0 / 0x8f7a770 start a delayed task (0x8f8c480) of trunc(d / 2) game frames] (wave 4: Behemoth Bash's warm grade
            // 533-607 stayed on to the end, its last shot dark green)
            void AutoOff(SwshSequence.Record r, string type)
            {
                if (r.Int(0) != 0 && r.End - r.Start >= 2 && r.Start + 2 * ((r.End - r.Start) / 2) <= to)
                    Named("Screen").Commands.Add(new Cmd { Type = type, Start = r.Start + 2 * ((r.End - r.Start) / 2) - from }.P("Enable", false).P("AutoOff", true));
            }
            // (wave 5: the scene models, SwshMoveFx.Scene.cs)
            var scene = new SceneCtx { Records = records, Objects = objects, Named = Named, Add = Add, ParticlesOf = ParticlesOf, Position = Position, From = from, To = to };
            if (SceneModels) CreateScenes(scene);
            bool damaged = false;
            foreach (var r in records)
            {
                if (SceneModels && SceneCommand(scene, r)) continue;
                switch (r.Command)
                {
                    case 96: // particle stop
                        foreach (var o in ParticlesOf(r)) Add(o, r, "Particle/Stop").P("Fade", true);
                        break;
                    case 99: // position: who, anchor, offset (cm), % of the range the move takes, follow, ..., easing
                        foreach (var o in ParticlesOf(r)) Position(o, r, r.Start);
                        break;
                    case 110: // the effect rides a locator (Max Moves, 2026-11-17): the slot of a `cmn_locator` scene model (command
                              // 120) placed and moved by command 125, its bone "Origin" (the name, 32 bytes); -1 lets go (it stays where
                              // it is). Read from the 168 uses: the word is always -1 or a slot holding a cmn_locator (eg767's falling
                              // stars ride slots 10 / 12 / 15, moved 55-89 from 80 m up down to the target), and 125 has the position
                              // command's layout. Played as the locator's placements copied onto the effect until it lets go.
                    {
                        int slot = r.Int(0);
                        if (slot < 0) break;
                        int side = (int)r.Conditions[1];
                        int release = records.Where(x => x.Command == 110 && x.Slot == r.Slot && x.Int(0) < 0 && x.Start > r.Start
                            && (side == 0 || x.Conditions[1] == 0 || x.Conditions[1] == side)).Select(x => x.Start).DefaultIfEmpty(int.MaxValue).Min();
                        var placed = records.Where(x => x.Command == 125 && x.Slot == slot && (side == 0 || x.Conditions[1] == 0 || x.Conditions[1] == side)).ToList();
                        var before = placed.Where(x => x.Start <= r.Start).OrderBy(x => x.Start).LastOrDefault();
                        foreach (var o in ParticlesOf(r))
                            foreach (var x in placed.Where(x => x == before || x.Start > r.Start && x.Start < release))
                                Position(o, x, Math.Max(x.Start, r.Start));
                        break;
                    }
                    case 8: // a Pokemon's size for the shot: who, ?, restore (1), xyz, ... (only under 4 = 62: a Dynamaxed target
                            // drawn at 0.55-0.85 while effects play round it, 1 1 1 with the restore flag after)
                    {
                        string target = Who(r.Int(0));
                        if (target == null) break;
                        // (wave 3, 2026-11-18, handler 0x8f60b80 [code]: +4 the anchor it scales about (not played: about the
                        // origin), +8 reset, +24 relative to the scale now, +28 the game's easing over trunc(d / 2) frames)
                        var sc = Add(Named(target), r, "Swsh/Scale", ranged: true).P("Scale", new[] { r.Float(12), r.Float(16), r.Float(20) })
                            .P("Relative", r.Int(24) == 1).P("SwshGameEase", r.Int(28));
                        // (wave 4 [code: 0x8f60b80]: the pivot: d = anchor(+4) - origin (anchor 35, 0's identity locator); the
                        // pivot offset +0x430 += d x (1 - new / now) per axis, which keeps the anchor in place; +32 puts that
                        // shift into the model's position +0x3d0 instead; +8 tweens the pivot offset back to 0)
                        sc.P("Pivot", r.Int(4)).P("PivotNode", CodeAnchor(r.Int(4))).P("PivotReset", r.Int(8) != 0).P("PivotToPlace", r.Int(32) != 0);
                        break;
                    }
                    // Wave 3 (2026-11-18), the effect-slot transforms read from their handlers [code; words: coverage.json]:
                    case 98: // the slot's effects slide (handler 0x8f67120): xyz (cm) to the object's position (+0x3d0), +12 relative
                             // (added to where it is), +16 own frame (turned by the object's yaw), +20 easing, +24..+32 the axes
                             // it moves (0 = keeps that one); tweened over trunc(d / 2) game frames
                        foreach (var o in ParticlesOf(r))
                            Add(o, r, "Swsh/EffectMove", ranged: true).P("Translation", Metres(r, 0)).P("Relative", r.Int(12) != 0)
                                .P("OwnFrame", r.Int(16) != 0).P("SwshGameEase", r.Int(20)).P("Axes", new float[] { r.Int(24) != 0 ? 1 : 0, r.Int(28) != 0 ? 1 : 0, r.Int(32) != 0 ? 1 : 0 });
                        break;
                    case 108: // a second rotation (+0x460, degrees; handler 0x8f692b0): xyz, +12 relative, +16 easing
                        foreach (var o in ParticlesOf(r))
                            Add(o, r, "Swsh/EffectTurn", ranged: true).P("Rotation", new[] { r.Float(0), XSign * r.Float(4), XSign * r.Float(8) })
                                .P("Relative", r.Int(12) != 0).P("SwshGameEase", r.Int(16));
                        break;
                    case 118: // a sine bob on the attach offset (+0x3e0; handler 0x8f6ab80): amplitude from / to (cm), phase from / to
                              // (turns), axis mode (0 x, 1 y, 2 z, 3 / 4 x / z in the object's own yaw)
                        foreach (var o in ParticlesOf(r))
                            Add(o, r, "Swsh/EffectBob", ranged: true).P("From", r.Float(0) * Unit).P("To", r.Float(4) * Unit)
                                .P("Phase0", r.Float(8)).P("Phase1", r.Float(12)).P("Axis", r.Int(16));
                        break;
                    case 103: // the slot's effects to another particle group's first effect (handler 0x8f68150 [code], wave 4): the group
                              // (a slot), offset (cm), +16 own frame (the offset turned by that effect's yaw, and its yaw added to
                              // this effect's turn), +20 easing; the reference's position (+0x3d0) sampled at the start, tweened
                        foreach (var o in ParticlesOf(r))
                            Add(o, r, "Swsh/EffectAt", ranged: true).P("Group", r.Int(0)).P("Offset", Metres(r, 4)).P("OwnFrame", r.Int(16) != 0).P("SwshGameEase", r.Int(20));
                        break;
                    case 101: // the slot's effects to a bone of another group's scene models (handler 0x8f67d50 [code], wave 4): the
                              // scene-model group (a slot of 120), the bone (32), +36 easing; particle i to model i's bone, sampled
                              // at the start (a snapshot, not an attachment). We hold no scene models but the places command 125
                              // gives them: the bone is taken as that model's origin ("Model" = its stand-in object, case 125)
                    {
                        int group = r.Int(0);
                        string bone = r.Text(4, 32);
                        foreach (var o in ParticlesOf(r))
                            Add(o, r, "Swsh/EffectAt", ranged: true).P("Model", "m" + group).P("Bone", bone).P("SwshGameEase", r.Int(36));
                        break;
                    }
                    case 125: // a scene model's place (the position command's layout): kept on a stand-in object for 101 (wave 4)
                        if (records.Any(x => x.Command == 101 && x.Int(0) == r.Slot)) Position(Named("m" + r.Slot), r, r.Start);
                        break;
                    case 115: // pinned to the camera (handler 0x8f6a580): distance in front (cm), an offset in the camera's frame
                              // (cm), +16 the override camera (else the main one); faces the screen
                        foreach (var o in ParticlesOf(r))
                            Add(o, r, "Swsh/PinToCamera", ranged: true).P("Distance", r.Float(0) * Unit).P("Offset", Metres(r, 4)).P("Override", r.Int(16) != 0);
                        // (wave 4 [code]: its task 0x8eb4b10 / 0x8eb4c00 updates every game frame of the record, after the camera, so
                        // ranged; after the range the effect stays where it was last put; +16 the override camera is 0 in all 119 uses)
                        break;
                    case 53: // the camera back to the neutral view from the Pokemon on the field (handler 0x8f65620 -> 0x8e74400),
                             // easing +0, over trunc(d / 2) game frames: the end of most moves
                        Add(Named("Camera"), r, "Swsh/CameraNeutral", ranged: true).P("NeutralEase", r.Int(0));
                        break;
                    case 104: // scale (xyz, relative to the object's scale now when the next word is 1: Pyro Ball's ball 0.3 then x 5
                              // in flight = 1.5; read as absolute it was a 5 m red blob filling the shot)
                        foreach (var o in ParticlesOf(r))
                            Add(o, r, "GameObject/SetScale", ranged: true).P("Scale", new[] { r.Float(0), r.Float(4), r.Float(8) }).P("isRelative", r.Int(12) == 1).P("SwshEase", 0).P("SwshGameEase", r.Int(16)); // (+16 the game's easing [code: 0x8f685d0], wave 3)
                        break;
                    case 105: // rotation (degrees); the word after xyz: 0 = the field's own turn (side variants carry 180 degrees about y:
                              // 11 of 11 pairs), 1 = on top of the effect's own (pairs alike or mirrored); "SwshRelative", used on
                              // Sword/Shield's own stage (MoveFxPlayer.SwshStage)
                        foreach (var o in ParticlesOf(r))
                            Add(o, r, "GameObject/SetRotation", ranged: true).P("Rotation", new[] { r.Float(0), XSign * r.Float(4), XSign * r.Float(8) }).P("SwshEase", 0).P("SwshRelative", r.Int(12) == 1).P("SwshGameEase", r.Int(16)); // (with x negated, turns about y and z go the other way; +16 the game's easing [code: 0x8f688c0], wave 3)
                        break;
                    case 106: // face toward who's anchor
                    {
                        string target = Who(r.Int(0));
                        if (target == null) break;
                        // (wave 3, handler 0x8f68b90 [code]: who, anchor, +8 a yaw offset (degrees), +12 pitch too (else only the
                        // yaw), +16 the game's easing; the turn computed once at the start and tweened over trunc(d / 2) frames)
                        foreach (var o in ParticlesOf(r)) Add(o, r, "GameObject/SetRotationtoTarget", ranged: true).P("Target", target).P("Node", Anchor(r.Int(4)))
                            .P("SwshYaw", r.Float(8)).P("SwshPitch", r.Int(12) != 0).P("SwshGameEase", r.Int(16));
                        break;
                    }
                    case 111: // the effect rides a Pokemon's anchor (2026-11-18, read from its handler 0x8f69c90 [code]): on (1) /
                              // let go (0: 0x8ecb5a0 per effect), who, anchor id, offset (cm, three floats), two flags handed to
                              // the attach call 0x8ecd550 (stored beside the anchor; not decoded; 0 0 in Eternabeam). The offset
                              // goes to the effect's +0x3e0. 123 sequences use it; dropped before: Eternabeam's ew795_vernier
                              // (the boost round Eternatus as it flies up, 172-329) rides its anchor 15 (EffCenter01) 30 cm back.
                    {
                        string target = Who(r.Int(4));
                        foreach (var o in ParticlesOf(r))
                        {
                            if (r.Int(0) == 0) { Add(o, r, "GameObject/AttachTransform").P("Release", true); continue; }
                            if (target == null) continue;
                            Add(o, r, "GameObject/AttachTransform").P("Target", target).P("Node", CodeAnchor(r.Int(8))).P("Anchor", r.Int(8))
                                .P("SwshAnchorOffset", Metres(r, 12)).P("Moved", true);
                        }
                        break;
                    }
                    case 100: // an effect placed on a side (2026-11-18, read from its handler 0x8f67bb0 and 0x8e85320 / 0x8e855a0 /
                              // 0x8e85890 [code]): mode (0 the centre of the user's side's places, 1 the other side's, 2 every
                              // Pokemon's), offset (cm), a flag (a side lookup, not decoded), turn the offset (and the effect) by
                              // the side's facing; tweened over the range when it has one. 33 sequences use it; dropped before:
                              // Eternabeam's wishing stars (ew795_negaiboshi01, 84) and thunder (331) 40 m over Eternatus's side.
                        foreach (var o in ParticlesOf(r))
                            Add(o, r, "GameObject/SetTranslation", ranged: true).P("Target", r.Int(0) == 1 ? "DEF" : "ATK").P("Node", "origin")
                                .P("Translation", Metres(r, 4)).P("TransformType", 1).P("SwshEase", 0).P("Moved", true)
                                .P("SwshSide", r.Int(0)).P("SwshSideTurn", r.Int(20) != 0);
                        break;
                    case 112: // attach to a bone: follow, who, bone (32), offset
                    {
                        string target = Who(r.Int(4));
                        if (target == null) break;
                        // (the game's code reads, after the name, an offset (cm) and three flags it hands to the attach call,
                        // 0x8ecd760; across the 83 uses the flags are 0 0 0, 0 0 1 or 1 0 1. The first is taken as "turn with
                        // the bone" (not read in the attach function; fitted to Behemoth Blade: its ew781_sword01 is a copy of
                        // the sword's mesh on FeelerI, which lies over the sword only when it turns with it), with the offset
                        // in the bone's frame then.)
                        foreach (var o in ParticlesOf(r))
                        {
                            var attach = Add(o, r, "GameObject/AttachTransform").P("Target", target).P("Node", Bone(r.Text(8, 32))).P("Moved", true);
                            if (r.Int(52) != 0) attach.P("SwshTurnWithBone", true).P("SwshBoneOffset", new[] { XSign * r.Float(40) * Unit, r.Float(44) * Unit, r.Float(48) * Unit });
                            // (wave 7) [code: 0x8ecd550 stores flag 1 / 2 / 3 at +0x19 / +0x1a / +0x1b of the attach; the transform update
                            // 0x8ec9abc takes the rotation from the bone when +0x1b is set, else the target's when +0x19 is; the offset is
                            // added at +0x3e0 in the field's axes whatever the flags] Carried for every record: the offset when not zero
                            // (eg759's FeelerB7 -5 m, eg765's RHand 3 m, ew819 / ew824's Waist +10-20 cm were dropped) and flag 3.
                            if (r.Float(40) != 0 || r.Float(44) != 0 || r.Float(48) != 0) attach.P("SwshAttachOffset", new[] { XSign * r.Float(40) * Unit, r.Float(44) * Unit, r.Float(48) * Unit });
                            if (r.Int(60) != 0) attach.P("SwshAttachTurn", true);
                        }
                        break;
                    }
                    case 2: // a Pokemon's place: who, offset (cm) from where the stage put it, ..., easing; along the field, so
                            // the foe's side has it negated (Surging Strikes steps Urshifu 2.5 m back for its dash: +250 / -250)
                    {
                        string target = Who(r.Int(0));
                        if (target == null) break;
                        float sign = r.Conditions[1] == 2 || r.Conditions[1] == 3 ? 1 : -1; // (3: the target on the player's side, so the user on the foe's)
                        var offset = new[] { XSign * r.Float(4) * Unit, r.Float(8) * Unit, sign * r.Float(12) * Unit };
                        Add(Named(target), r, "GameObject/SetTranslation", ranged: true).P("Target", target).P("Node", "home")
                            .P("Translation", offset).P("TransformType", 1).P("SwshEase", r.Int(28))
                            // (the record as it is, for the Sword/Shield stage frame, MoveFxPlayer.SwshStage: metres. The two
                            // words after xyz: 0 0 = a place on the field (the side variants negate x and z: Surging Strikes'
                            // (0, 0, 250) / (0, 0, -250) is Urshifu's own default place, moved only in doubles); 0 1 = a place
                            // from the Pokemon's own, along its facing (no side variants: Eternabeam's (0, 3500, -1500) puts
                            // Eternamax 35 m up and 15 m behind its place, on the line its shot from below looks along); 1 x =
                            // a move from where the Pokemon is)
                            .P("SwshPlace", new[] { r.Float(4) * Unit, r.Float(8) * Unit, r.Float(12) * Unit }).P("SwshAbsolute", r.Int(16) == 0).P("SwshHome", r.Int(20) == 1);
                        // (wave 5, its handler 0x8f5fd20 [code, sweep-b]: +24 mirrors x for a Pokemon on the player's side (the test
                        // 0x8e841e0, vfunc +0x748), +32 / +36 / +40 which field axes it sets (0 = that one stays where the Pokemon is:
                        // Max Quake's f0 moves both Pokemon to the centre along x only). "SwshMirror" also tells the engine the
                        // record carries its flags (MoveFxPlayer.SwshCmd2Flags).)
                        var placeCmd = Named(target).Commands[Named(target).Commands.Count - 1];
                        placeCmd.P("SwshMirror", r.Int(24) != 0);
                        if (r.Args.Length >= 44 && (r.Int(32) == 0 || r.Int(36) == 0 || r.Int(40) == 0))
                            placeCmd.P("SwshAxes", new[] { r.Int(32) != 0 ? 1f : 0f, r.Int(36) != 0 ? 1f : 0f, r.Int(40) != 0 ? 1f : 0f });
                        break;
                    }
                    case 3: // a Pokemon moved to a point: who, whose point, anchor, offset (cm, in that Pokemon's facing), % of the
                            // range the move takes, ..., easing (word 11): the position command's layout (99) with the Pokemon in
                            // front. Read across its 166 sequences ("1 1 0 0 0 -30": the target knocked back 30 cm; "0 1 5 0 0 4850":
                            // the user to the target's centre). Its "home" stays (KeepHome): Eternabeam lifts Eternatus 60 m from
                            // its origin over 172-298 while the footage's shot on its home holds still.
                    {
                        string target = Who(r.Int(0)), point = Who(r.Int(4));
                        if (target == null || point == null) break;
                        int percent = r.Int(24);
                        var c = Add(Named(target), r, "GameObject/SetTranslation", ranged: true).P("Target", point).P("Node", Anchor(r.Int(8)))
                            .P("Translation", Metres(r, 12)).P("TransformType", 1).P("SwshEase", r.Int(44)).P("KeepHome", true);
                        // (its flags, 99's placement on a Pokemon [code, wave 1]: +28 mirror, +32 copy the point Pokemon's turn,
                        // +36 own frame, +48..+56 axes; written for the engine's later use, not played yet)
                        c.P("SwshMirror", r.Int(28) != 0).P("SwshCopyRotation", r.Int(32) != 0).P("SwshOwnFrame", r.Int(36) != 0);
                        if (r.Args.Length >= 60 && (r.Int(48) == 0 || r.Int(52) == 0 || r.Int(56) == 0))
                            c.P("SwshAxes", new[] { r.Int(48) != 0 ? 1f : 0f, r.Int(52) != 0 ? 1f : 0f, r.Int(56) != 0 ? 1f : 0f });
                        // (wave 5 [code: 0x8e84d50, cmd3-mask]: the share is of the distance over the whole range, any value,
                        // negatives too (-100 = the mirror point); written as 99's. The range shortened by it below stays for our
                        // own stage; on Sword/Shield's stage RawEnd gives the whole range back, MoveFxPlayer.SwshFullRange.)
                        if (percent != 0 && percent != 100) c.P("SwshShare", percent / 100f);
                        if (c.End > c.Start) c.P("RawEnd", c.End);
                        if (c.End > c.Start && percent > 0 && percent < 100) c.End = c.Start + Math.Max(1, (int)Math.Round((c.End - c.Start) * percent / 100.0));
                        break;
                    }
                    case 5: // a Pokemon back to its place: who, an int (0 in 939 of 1745 uses; 6 / 3 otherwise: likely the easing).
                            // (the game's code: the slot's place and facing are read, 0x8e6b970, then set or tweened over the
                            // range onto the model's position.) At the end of most sequences, and in Behemoth Blade at 209: its
                            // leap (189-204, 15 m out) is undone before the run's shots on its place at 210 (before this the run
                            // was shot 15 m away from Zacian: only the tunnel showed).
                    {
                        string target = Who(r.Int(0));
                        if (target == null) break;
                        Add(Named(target), r, "Swsh/Home", ranged: true).P("HomeEase", r.Int(4)).P("SwshFull", true);
                        break;
                    }
                    // Wave 5 (2026-11-18), from sweep-a's reading of the handlers [code]:
                    case 6: // every Pokemon back to its place (0x8e753b0 for all 7 slots), easing +0: as 5 on both
                        foreach (var who in new[] { "ATK", "DEF" })
                            Add(Named(who), r, "Swsh/Home", ranged: true).P("HomeEase", r.Int(0)).P("SwshFull", true);
                        break;
                    case 9: // a Pokemon's turn (0x8f61150): who, xyz degrees (+4), relative (+16: added to its turn now), mirror (+20:
                            // all three negated on the player's side, relative only), easing (+24); linear in degrees (1080 = 3 spins)
                    case 13: // the same about a pivot anchor (0x8f61b50): who, pivot anchor (+4), xyz (+8), relative, mirror, easing
                    {
                        string target = Who(r.Int(0));
                        if (target == null) break;
                        int o = r.Command == 13 ? 8 : 4;
                        var turn = Add(Named(target), r, "Swsh/Turn", ranged: true).P("Rotation", new[] { r.Float(o), r.Float(o + 4), r.Float(o + 8) })
                            .P("Relative", r.Int(o + 12) != 0).P("Mirror", r.Int(o + 16) != 0).P("SwshGameEase", r.Int(o + 20)).P("RawEnd", Math.Max(r.End, r.Start) - from);
                        if (r.Command == 13 && r.Int(4) != 0 && r.Int(4) != 35 && r.Int(4) != 16) turn.P("Pivot", r.Int(4)).P("PivotNode", CodeAnchor(r.Int(4)));
                        break;
                    }
                    case 10: // a Pokemon turns to face another's anchor (0x8f61420 -> 0x8e85ba0): who, faced, anchor, yaw (+12), easing
                             // (+16); the yaw from the turner's place to the point, within 180 degrees of its turn now
                    {
                        string target = Who(r.Int(0)), toward = Who(r.Int(4));
                        if (target == null || toward == null) break;
                        Add(Named(target), r, "Swsh/FaceToward", ranged: true).P("Toward", toward).P("Anchor", r.Int(8)).P("Node", CodeAnchor(r.Int(8)))
                            .P("Yaw", r.Float(12)).P("SwshGameEase", r.Int(16)).P("RawEnd", Math.Max(r.End, r.Start) - from);
                        break;
                    }
                    // (15, the Pokemon other than the user and its targets (0x8f62150): none in singles, not written)
                    case 16: // every Pokemon shown / hidden (0x8f626c0, all 7 slots); a 14 the same frame after it shows the user again
                        foreach (var who in new[] { "ATK", "DEF" })
                            Add(Named(who), r, "Model/SetVisibility").P("Visibility", r.Int(0) != 0).P("SwshAll", true);
                        break;
                    case 7: // a Pokemon's scale: who, xyz (factors of its battle size), ?, a mode (0 / 2 / 3; not read). Eternabeam's
                            // Eternamax at 0.7; elsewhere squashes (1, 0.95, 1) and stretches (1, 1.1, 1); 1 1 1 puts it back.
                    {
                        string target = Who(r.Int(0));
                        if (target == null) break;
                        // (wave 3, handler 0x8f608e0 [code]: +16 relative to the scale now, +20 the game's easing)
                        Add(Named(target), r, "Swsh/Scale", ranged: true).P("Scale", new[] { r.Float(4), r.Float(8), r.Float(12) })
                            .P("Relative", r.Int(16) == 1).P("SwshGameEase", r.Int(20));
                        break;
                    }
                    case 14: // a Pokemon shown (1) or hidden (0): who, visible. Read across its 343 sequences: hide / show pairs around
                             // the shots that leave a Pokemon out (Pyro Ball hides Cinderace from its target-side shot at 215 to the
                             // end; Surging Strikes the target from 0 until its hit shot at 278).
                    {
                        string target = Who(r.Int(0));
                        if (target == null) break;
                        Add(Named(target), r, "Model/SetVisibility").P("Visibility", r.Int(4) != 0);
                        break;
                    }
                    case 267: // a form change: who, species, form (Eternabeam's Eternatus into Eternamax at 300). The form's battle
                              // height comes along: a model without the form keeps its look at that size.
                    {
                        string target = Who(r.Int(0));
                        if (target == null) break;
                        float height = BattleHeightOf?.Invoke(r.Int(4), r.Int(8)) ?? 0;
                        Add(Named(target), r, "Swsh/FormChange").P("Species", r.Int(4)).P("Form", r.Int(8)).P("BattleHeight", height);
                        break;
                    }
                    case 191: // the field (its scenery and their shadows) off (0) / on (word 0 != 0) (wave 7, apply7) [trace + code, the
                              // emulator session: handler 0x8f76390 -> 0x8e895e0(ctx, word 0, 2), the mask setter 0x8b04830 clears / sets
                              // render-node bit 4 on the field's nodes; word 1 unused]. Read as the HP gauges until wave 7.
                        Add(Named("Screen"), r, "Swsh/StageField").P("On", r.Int(0) != 0);
                        break;
                    case 286: // display groups on / off for the range (word 0 the group, word 1 on): group 2 = the same field nodes as 191
                              // [trace, wave 7]; the other groups not read. Kept as a reading (Group): the engine doesn't play it by default.
                        if (r.Int(0) == 2) Add(Named("Screen"), r, "Swsh/StageField").P("On", r.Int(4) != 0).P("Group", true);
                        break;
                    case 353: // the field hidden (last word 0) and shown again (1), paired with the dim (235) round whole scenes in 69
                              // sequences (Seismic Toss's flight 53-137; Eternabeam's black void 20-965). Read from its handler
                              // since (0x8f7b090, wave 1 2026-11-18) [code]: an environment effect (fog-like, 354's parameters)
                              // switched off, or (+8) back to the stage's own settings; the black is the screen mask (332 / 333).
                              // The engine plays the code's reading (MoveFxPlayer.SwshLegacyMask = the old field hide).
                        Add(Named("Screen"), r, "Swsh/FieldHide").P("Hidden", r.Int(8) == 0);
                        break;
                    case 19: // play a clip on who
                    {
                        string target = Who(r.Int(0));
                        string clip = r.Text(4, 64);
                        if (target == null || clip.Length == 0) break;
                        Add(Named(target), r, "Swsh/PlayClip").P("Clip", clip.StartsWith("to_") ? clip.Substring(3) : clip);
                        break;
                    }
                    case 23: // attack motion (who, id). The game's start handler reads both words and does nothing: a preload pass
                             // (0x8f1c7b0) loads the motion (wave 3 [code]); "SwshPreload" marks it (MoveFxPlayer.SwshPreloadOnly)
                        if (r.Int(0) == 0) Add(Named("ATK"), r, "Title/Battle/AttackMotion").P("MotionType", 1).P("SwshMotion", r.Int(4)).P("SwshPreload", true);
                        break;
                    case 18: // reaction motion (who, id): 16 = damage, 0 = back to the battle wait (Surging Strikes' 278)
                    {
                        string target = Who(r.Int(0));
                        if (target == null) break;
                        Add(Named(target), r, "Swsh/Reaction").P("Motion", r.Int(4));
                        if (!GaugeAt185 && target == "DEF" && r.Int(4) == 16 && !damaged) { damaged = true; Add(Named("gauge"), r, "Title/Battle/GaugeDamage"); }
                        break;
                    }
                    case 185: // the hit (wave 5, its handler 0x8f74f80 [code, sweep-b]): the HP gauge drains (0x8e0cbb0) over trunc((end -
                              // start) / 2) game frames (20 when the range is under 2), and with the bool +4 = 0 the hit sound by the
                              // effectiveness (Play_Ba_sys_hit_m / _h / _l) plays; +4 = 1 is silent (wave 3's note had it the other
                              // way). The first one is the move's hit (Behemoth Blade's at 201, 96 frames after its first damage
                              // motion, which is where the gauge dropped before). GaugeAt185 = false (SWSH_GAUGE185=0) = as before.
                        if (GaugeAt185 && !damaged)
                        {
                            damaged = true;
                            int n = r.End - r.Start < 2 ? 20 : (r.End - r.Start) / 2;
                            Add(Named("gauge"), r, "Title/Battle/GaugeDamage").P("DrainFrames", 2 * n).P("Silent", r.Int(4) != 0);
                        }
                        break;
                    case 24: // motion speed (mode 0 set / 1 restore, who, speed)
                    {
                        string target = Who(r.Int(4));
                        if (target == null) break;
                        Add(Named(target), r, "Swsh/MotionSpeed").P("Mode", r.Int(0)).P("Speed", r.Float(8));
                        break;
                    }
                    case 28: // model tint (who, rgba from, rgba to)
                    {
                        string target = Who(r.Int(0));
                        if (target == null) break;
                        Add(Named(target), r, "Swsh/Tint", ranged: true)
                            .P("From", new[] { r.Float(4), r.Float(8), r.Float(12), r.Float(16) })
                            .P("To", new[] { r.Float(20), r.Float(24), r.Float(28), r.Float(32) });
                        break;
                    }
                    case 32: // model shake (who, amplitude x, y (cm), ?, frequency)
                    {
                        string target = Who(r.Int(0));
                        if (target == null) break;
                        float amp = Math.Max(Math.Abs(r.Float(4)), Math.Abs(r.Float(8))) * Unit * 2;
                        Add(Named(target), r, "GameObject/Shake", ranged: true).P("StartRate", amp).P("EndRate", 0f).P("ShakeAxis", 1).P("SwshLegacy", true);
                        // (wave 2, 2026-11-18, its handler 0x8f63f00 -> task 0x8f89020 / update 0x8eb4900 [code]: +4 / +8 the
                        // amplitude at the start / end (cm), +12 / +16 the phase at the start / end (cycles), +20 the axis mode
                        // (0 x, 1 y, 2 z, 3 / 4 in the Pokemon's own facing), +24 half a cycle more on both phases for a
                        // Pokemon the side test mirrors, modes 0 / 3 only; offset = lerp(a0, a1, u) sin(360 lerp(p0, p1, u)) over
                        // trunc(d / 2) game frames. The "SwshLegacy" shake above is the reading before (-swshshake 0).)
                        Add(Named(target), r, "Swsh/ModelShake", ranged: true).P("From", r.Float(4) * Unit).P("To", r.Float(8) * Unit)
                            .P("Phase0", r.Float(12)).P("Phase1", r.Float(16)).P("Axis", r.Int(20)).P("Mirror", r.Int(24) != 0)
                            .P("RawEnd", Math.Max(r.End, r.Start) - from);
                        break;
                    }
                    case 50: // camera: who, anchor, eye (cm), target (cm), fov (degrees, a float; 0 keep), % of the range the move
                             // takes (an integer), flags, ..., easing
                    {
                        string target = Who(r.Int(0));
                        if (target == null) break;
                        // The share works as the position command's (Surging Strikes' 110-126 at 80 %: done by 123).
                        int percent = r.Int(36);
                        var c = Add(Named("Camera"), r, "Swsh/Camera", ranged: true).P("Target", target).P("Node", Anchor(r.Int(4)))
                            .P("Eye", Metres(r, 8)).P("Look", Metres(r, 20)).P("Fov", r.Float(32)).P("SwshEase", r.Int(56));
                        // Read from the game's own camera (the emulator's logs, 2026-11-17; Docs/swsh-vfx-research.md "The game's
                        // camera, logged"), for Sword/Shield's own stage: the anchor's number (13 is the clip's own bone,
                        // EffWideUse01: Pyro Ball's 50-81 stands on the pebble); the share is how far towards the pose the
                        // move goes, over its whole range (Surging Strikes' 110-126 at 80 % ends 80 % of the way at 126; the
                        // shortened range below was the earlier fit to footage, still what our own stage plays); the second
                        // flag scales the pose's offsets by (1 + the Pokemon's battle height in metres) / 2 (Urshifu 1.45,
                        // Nickit 0.92, to the log's digit).
                        // Since read from the game's code (Docs/swsh-vfx-research.md "Command 50 read from the game's code"): 40
                        // mirrors the offset's x for a Pokemon on the player's side, 44 scales it by the Pokemon's scale, 48
                        // turns it by the Pokemon's facing, 60-80 say which of the eye's and the look point's x / y / z the
                        // pose sets (0 = that one stays as the camera has it). Written where they differ from the usual
                        // (mirror and facing on, every axis set).
                        c.P("Anchor", r.Int(4));
                        if (r.Int(44) != 0) c.P("Sized", true);
                        if (r.Int(40) == 0) c.P("Unmirrored", true);
                        if (r.Int(48) == 0) c.P("Unfaced", true);
                        if (r.Args.Length >= 84 && Enumerable.Range(0, 6).Any(i => r.Int(60 + 4 * i) == 0))
                            c.P("Axes", Enumerable.Range(0, 6).Select(i => r.Int(60 + 4 * i) != 0 ? 1f : 0f).ToArray());
                        if (r.End > r.Start) c.P("RawEnd", r.End - from);
                        if (c.End > c.Start && percent > 0 && percent < 100) { c.P("Share", percent / 100f); c.P("FullEnd", c.End); }
                        if (c.End > c.Start && percent > 0 && percent < 100) c.End = c.Start + Math.Max(1, (int)Math.Round((c.End - c.Start) * percent / 100.0));
                        break;
                    }
                    case 47: // a camera pose without a Pokemon (1051 uses in 189 sequences; Max Moves, 2026-11-17): eye xyz, look xyz
                             // (cm), fov (0 keep), easing, then flags. Read: the side variants negate x and z (G-Max Volt Crash
                             // 153-266: eye (0, 1, 8) / (0, 1, -8) m for the user on the player's / the foe's side), so it is in the
                             // field's frame, +z towards the player's side; eye and look all 0 changes only the lens (Max Guard's
                             // 93-115 to 55 degrees). Fitted (Volt Crash's footage, 3.5-5 s): the frame's origin at the target (its
                             // 4 = 62 shots look at (0, 8, 0) m: the Dynamaxed Wishiwashi's body from its front).
                    {
                        var eye = Metres(r, 0);
                        var look = Metres(r, 12);
                        var c = Add(Named("Camera"), r, "Swsh/Camera", ranged: true).P("Target", "DEF").P("Node", "origin").P("Field", true)
                            .P("Eye", eye).P("Look", look).P("Fov", r.Float(24)).P("SwshEase", r.Int(28));
                        // (wave 5, its handler 0x8f5b9e0 [code, sweep-b]: +32 relative (the offsets added to the camera's eye and
                        // look point when it starts), +36..+56 which of eye x / y / z and look x / y / z it sets (0 = kept); a range
                        // of at most a frame is a cut. All zero is the lens only when relative or every axis set: the Max Moves'
                        // _shock ends set eye y and look y to 0 alone, the camera dropping to the ground.)
                        bool relative = r.Args.Length >= 36 && r.Int(32) != 0;
                        if (relative) c.P("Relative", true);
                        bool allAxes = true;
                        if (r.Args.Length >= 60 && Enumerable.Range(0, 6).Any(i => r.Int(36 + 4 * i) == 0))
                        {
                            allAxes = false;
                            c.P("Axes", Enumerable.Range(0, 6).Select(i => r.Int(36 + 4 * i) != 0 ? 1f : 0f).ToArray());
                        }
                        if (r.End > r.Start) c.P("RawEnd", r.End - from);
                        if (eye.All(v => v == 0) && look.All(v => v == 0))
                        {
                            if (relative || allAxes || !Wave5Cameras) c.P("FovOnly", true);
                            else c.P("ZeroPose", true); // (our own stage plays it as the lens only, as before)
                        }
                        break;
                    }
                    case 48: // a camera pose on a Pokemon's origin, in its facing: who, eye xyz, look xyz (cm), fov, easing (one use in
                             // the Max Moves: Max Guard's swing round its user, 1-92; 15 uses elsewhere). The layout is 47's with who
                             // first; the frame (who's facing, from its origin) is a guess.
                    {
                        // (wave 5, its handler 0x8f5bd80 [code, sweep-b]: who is 2 (the main target) when the word is 1 or 2, else
                        // the user; only the Pokemon's yaw is taken (0x8e85890), not its position: the pose is from the field's
                        // origin, turned by that yaw (+40), mirrored on the player's side (+36), relative (+44), axes (+48..+68).)
                        if (Wave5Cameras && r.Args.Length >= 72)
                        {
                            var c48 = Add(Named("Camera"), r, "Swsh/Camera", ranged: true).P("Target", r.Int(0) == 1 || r.Int(0) == 2 ? "DEF" : "ATK").P("Node", "origin")
                                .P("Eye", Metres(r, 4)).P("Look", Metres(r, 16)).P("Fov", r.Float(28)).P("SwshEase", r.Int(32))
                                .P("Field", true).P("FieldTurned", true).P("FieldMirror", r.Int(36) != 0).P("FieldFaced", r.Int(40) != 0);
                            if (r.Int(44) != 0) c48.P("Relative", true);
                            if (Enumerable.Range(0, 6).Any(i => r.Int(48 + 4 * i) == 0))
                                c48.P("Axes", Enumerable.Range(0, 6).Select(i => r.Int(48 + 4 * i) != 0 ? 1f : 0f).ToArray());
                            if (r.End > r.Start) c48.P("RawEnd", r.End - from);
                            break;
                        }
                        string target = Who(r.Int(0));
                        if (target == null) break;
                        Add(Named("Camera"), r, "Swsh/Camera", ranged: true).P("Target", target).P("Node", "origin")
                            .P("Eye", Metres(r, 4)).P("Look", Metres(r, 16)).P("Fov", r.Float(28)).P("SwshEase", r.Int(32));
                        break;
                    }
                    case 52: // a camera begins: level (Surging Strikes' target shot at 278 after the dash's 10 degrees: the
                             // footage's horizon is level there)
                        // and with the game's own lens: a shot after it giving fov 0 ("keep") takes 40 degrees, as the move's first
                        // shot does (Eternabeam's target shot at 773 framed Abra 2.3 times too small with the 80 degrees before it;
                        // in Pyro Ball and Surging Strikes every shot after a begin names its fov)
                        // (the game's code: to the waiting camera's pose and lens, the roll 0, eased by its argument over its
                        // range; Sword/Shield's own stage plays that)
                        Add(Named("Camera"), r, "Swsh/CameraRoll").P("Angle", 0f).P("Begin", true).P("BeginEase", r.Int(0)).P("RawEnd", Math.Max(r.End, r.Start) - from);
                        break;
                    case 58: // camera roll (degrees)
                    {
                        // (the game's code: angle, relative (added to the roll it has), mirror (the angle negated for a
                        // Pokemon on the foe's side), who, easing)
                        var roll = Add(Named("Camera"), r, "Swsh/CameraRoll", ranged: true).P("Angle", r.Float(0)).P("RollEase", r.Int(16)).P("RollWho", Who(r.Int(12)) ?? "ATK");
                        if (r.Int(4) != 0) roll.P("Relative", true);
                        if (r.Int(8) != 0) roll.P("Mirror", true);
                        break;
                    }
                    // Wave 5 (2026-11-18), the cameras sweep-a read [code]:
                    case 51: // a camera pose on a field place (0x8f655b0 -> 0x8f5cde0, the place 0x8e855a0): place (0 the mean of the
                             // user's side, its facing; 1 the other side's, + 180; 2 the targets' mean, + 180), eye (+4), look (+16)
                             // (cm), fov (+28, 0 keeps), mirror (+32), turn the offsets by the place's facing (+36), easing (+40)
                        if (Wave5Cameras)
                            Add(Named("Camera"), r, "Swsh/Camera", ranged: true).P("Target", "ATK").P("Node", "origin").P("Place", r.Int(0))
                                .P("Eye", Metres(r, 4)).P("Look", Metres(r, 16)).P("Fov", r.Float(28)).P("SwshEase", r.Int(40))
                                .P("PlaceMirror", r.Int(32) != 0).P("PlaceTurn", r.Int(36) != 0).P("RawEnd", Math.Max(r.End, r.Start) - from);
                        break;
                    case 54: // the camera swung round its look point (0x8f65680 -> 0x8f5d1a0, task 0x8eb52d0): angle (degrees, an int), +8
                             // mirror (the angle negated when who (+12) is NOT on the player's side), easing (+16); eye and look taken at
                             // the start, the eye on a level circle round the look point
                        if (Wave5Cameras)
                            Add(Named("Camera"), r, "Swsh/CameraOrbit", ranged: true).P("Angle", (float)r.Int(0)).P("Mirror", r.Int(8) != 0)
                                .P("MirrorWho", Who(r.Int(12)) ?? "ATK").P("SwshGameEase", r.Int(16)).P("RawEnd", Math.Max(r.End, r.Start) - from);
                        break;
                    // Wave 5 (2026-11-18), sweep-b's readings [code]:
                    case 187: // knock-back (0x8f75390, task 0x8eb7f60 / 0x8eb7fd0): who, mode. 0 = pushed 60 cm back along its facing over 6
                              // game frames (easing 8) and held; else a recoil: 60 cm back over 3, linear, and home over 11 (Pyro Ball
                              // 192 / 262, Surging Strikes' three kicks, Dragon Ascent 249)
                    {
                        string target = Who(r.Int(0));
                        if (target == null) break;
                        // (ranged over its own task's frames, 6 / 14 game frames, for the engine's per-frame update)
                        var kb = Add(Named(target), r, "Swsh/KnockBack").P("Mode", r.Int(4));
                        kb.End = Math.Min(kb.Start + (r.Int(4) == 0 ? 12 : 28), to - from);
                        break;
                    }
                    case 179: // a cry (0x8f73f80): who, the suffix, ...; posted on the slot's sound object (Play_PV_Btl_<dex>_<form>_<suffix>)
                              // when the word +12 is 0 (Sunsteel Strike 124, Moongeist Beam 56)
                    {
                        string target = Who(r.Int(0));
                        if (target == null || (r.Args.Length >= 16 && r.Int(12) != 0)) break;
                        Add(Named(target), r, "Swsh/Cry").P("Suffix", r.Int(4));
                        break;
                    }
                    case 114: // an effect turned along its motion (0x8f6a410, update 0x8ec9860): on (+0); each update its +y points along
                              // where it moved since the last (pitch from the vertical, yaw from dx / dz); still = no turn (Dragon Darts)
                        foreach (var o in ParticlesOf(r))
                            Add(o, r, "Swsh/FaceMotion").P("On", r.Int(0) != 0);
                        break;
                    case 333: // the screen mask's colour and value tweened (wave 1, 2026-11-18, its handler 0x8f75d90 [code]): rgb
                              // (0-1), the value (its alpha: black at 0.5-0.8 is a move's dark background, 1 Eternabeam's
                              // void), the mask model (+16: 0 ctx+0x800, 1 +0x808); linear over trunc((end - start) / 2) game
                              // frames, at once without a range. (Read before as a camera shake: kept as "SwshLegacy" for the
                              // research hook MoveFxPlayer.SwshLegacyMask.)
                    {
                        Add(Named("Screen"), r, "Swsh/Mask", ranged: true).P("Tween", true).P("Color", new[] { r.Float(0), r.Float(4), r.Float(8) })
                            .P("Value", r.Float(12)).P("Model", r.Int(16)).P("RawEnd", Math.Max(r.End, r.Start) - from);
                        float amp = Math.Max(Math.Abs(r.Float(0)), Math.Max(Math.Abs(r.Float(4)), Math.Abs(r.Float(8))));
                        if (amp <= 0) break;
                        Add(Named("Camera"), r, "Title/Battle/CameraShake", ranged: true).P("ShakeValue", amp * 0.25f).P("SwshLegacy", true);
                        break;
                    }
                    case 332: // the screen mask on / off (its handler 0x8f758e0 [code]): on, rgb, value, the mask model (+20). The
                              // mask model's material M_Mask takes the colour and value; it draws on render layer 5, under what
                              // 340 lifts to layer 7. On with a range of 2+ frames switches itself off after trunc(d / 2).
                    {
                        bool maskOn = r.Int(0) != 0;
                        Add(Named("Screen"), r, "Swsh/Mask").P("On", maskOn).P("Color", new[] { r.Float(4), r.Float(8), r.Float(12) })
                            .P("Value", r.Float(16)).P("Model", r.Int(20));
                        if (maskOn && r.End - r.Start >= 2 && r.Start + 2 * ((r.End - r.Start) / 2) <= to)
                            Named("Screen").Commands.Add(new Cmd { Type = "Swsh/Mask", Start = r.Start + 2 * ((r.End - r.Start) / 2) - from }.P("On", false).P("Off", true).P("Model", r.Int(20)));
                        break;
                    }
                    case 340: // what draws over the mask (its handler 0x8f78170 [code]): four entries of (kind, first, last): 1 the
                              // Pokemon, 2 the 7 objects at ctx+0x580 (the trainers, likely), 3 scene-model slots, 4 effect slots
                              // (first..last), 0 unused. 341 ends it.
                    {
                        var entries = new List<float>();
                        for (int i = 0; i < 4; i++) entries.AddRange(new float[] { r.Int(12 * i), r.Int(12 * i + 4), r.Int(12 * i + 8) });
                        Add(Named("Screen"), r, "Swsh/MaskLayer").P("Entries", entries.ToArray());
                        break;
                    }
                    case 57: // the camera shake (its handler 0x8f656b0 -> 0x8f5d930 [code], wave 1 2026-11-18): amplitude at the
                             // start and the end (cm, linear), the number of cycles over the range, the axis (0 x, 1 y, 2 z; 3 / 4 x
                             // / z with the other cleared), on the eye (+16) and / or the look point (+20). Each game frame the
                             // offset's component = lerp(a0, a1, u) sin(360 cycles u), u over trunc(d / 2) steps; it keeps its
                             // last value after.
                        Add(Named("Camera"), r, "Swsh/CameraShake", ranged: true).P("From", r.Float(0) * Unit).P("To", r.Float(4) * Unit)
                            .P("Cycles", r.Float(8)).P("Axis", r.Int(12)).P("Eye", r.Int(16) != 0).P("Look", r.Int(20) != 0).P("RawEnd", Math.Max(r.End, r.Start) - from);
                        break;
                    case 335: // the screen's zoom blur: centre x, y (-1..1, y down), strength, amount, an int, easing, a bool
                        // (the game's code: 4 floats, 2 ints, 1 bool into the post-effect block at +0xa4..+0xb4, enable at
                        // +0xa1; the second int is the tween's easing; the bool picks the second post object, never set.
                        // What the floats do is read from the footage: Behemoth Blade's 382 (strength 0.2, centre (0, -0.5))
                        // smears Zacian at the bottom of the picture towards the explosion above; before 2026-11-17 this
                        // was read as an rgb screen colour, which painted Behemoth Blade's run green and its explosion pink.)
                        Add(Named("Screen"), r, "Swsh/ScreenBlur", ranged: true).P("Center", new[] { r.Float(0), r.Float(4) }).P("Strength", r.Float(8))
                            .P("Amount", r.Float(12)).P("Mode", r.Int(16)).P("BlurEase", r.Int(20));
                        break;
                    case 334: // the zoom blur off (its enable byte cleared)
                        if (r.Int(0) == 0) Add(Named("Screen"), r, "Swsh/ScreenBlur").P("Off", true);
                        break;
                    case 347: // colour grade on / off (Surging Strikes: on at 0, off at 52)
                        Add(Named("Screen"), r, "Swsh/ColorGradeEnable").P("Enable", r.Int(0) != 0);
                        AutoOff(r, "Swsh/ColorGradeEnable");
                        break;
                    case 348: // colour grade: gain rgb, lift rgb, gamma rgb, white point (K, 6500 neutral), ..., negative (word 11)
                        // (Read across all 158 uses: the neutral grade is 1 1 1 / 0 0 0 / 1 1 1 / 6500; word 11 is set on 7
                        // neutral ones and Surging Strikes' negative flash at 48-51.)
                    {
                        var grade = Add(Named("Screen"), r, "Swsh/ColorGrade", ranged: Wave5Grade)
                            .P("Gain", new[] { r.Float(0), r.Float(4), r.Float(8) }).P("Lift", new[] { r.Float(12), r.Float(16), r.Float(20) })
                            .P("Gamma", new[] { r.Float(24), r.Float(28), r.Float(32) }).P("Kelvin", r.Float(36)).P("Negative", r.Int(44) != 0);
                        // (wave 5, its handler 0x8f7a400 [code, sweep-b]: gain -> +0x64, lift -> +0x4c, +24 / +28 / +32 -> +0x60 /
                        // +0x58 / +0x5c (which of them is red is not read: MoveFxPlayer.SwshGammaOrder), K -> +0x74, +40 -> +0x70, the
                        // negative byte +0x80 at once; +48 the easing, the rest tweened from where the grade is over trunc(d / 2)
                        // game frames; +56 = the stage's own (neutral) grade instead of the record's)
                        if (Wave5Grade && r.Args.Length >= 60)
                        {
                            grade.P("SwshGameEase", r.Int(48)).P("RawEnd", Math.Max(r.End, r.Start) - from);
                            if (r.Int(56) != 0) grade.P("Defaults", true);
                        }
                        break;
                    }
                    case 68: // the camera's ground check (wave 5, its handler 0x8f65860 [code, sweep-a]): the main camera's byte +0xc1
                             // ("checkGround", default on): while set the view raises eye and look point to at least the near plane's
                             // height over the field (0x8e95330); Behemoth Blade switches it off 210-499, Behemoth Bash from 0
                        Add(Named("Camera"), r, "Swsh/CameraGround").P("On", r.Int(0) != 0);
                        break;
                    case 349: // chromatic aberration on / off
                        Add(Named("Screen"), r, "Title/PostEffect/ChromaticAberationEnable").P("Enable", r.Int(0) != 0);
                        AutoOff(r, "Title/PostEffect/ChromaticAberationEnable");
                        break;
                    case 350: // its strength
                        // (wave 5, its handler 0x8f7a9a0 [code, sweep-b]: two channels A -> +0x1b0, B -> +0x1b4, tweened from where
                        // they are with the easing +8; it doesn't switch the effect on (349 does, and every use lies inside a 349
                        // window). Our post has one strength: max(A, B), with the game's easing; the forced enable kept as the
                        // research reading "SwshForced" (MoveFxPlayer.SwshAberrationForced).)
                        Add(Named("Screen"), r, "Title/PostEffect/ChromaticAberationEnable").P("Enable", true).P("SwshForced", true);
                        Add(Named("Screen"), r, "Title/PostEffect/ChromaticAberationParam", ranged: true).P("Intensity", Math.Max(r.Float(0), r.Float(4)) * 20)
                            .P("A", r.Float(0)).P("B", r.Float(4)).P("SwshGameEase", r.Int(8)).P("RawEnd", Math.Max(r.End, r.Start) - from);
                        break;
                    case 336: // radial blur on / off
                        Add(Named("Screen"), r, "Title/PostEffect/RadialBlurEnable").P("Enable", r.Int(0) != 0);
                        AutoOff(r, "Title/PostEffect/RadialBlurEnable");
                        break;
                    case 337: // its strength
                        Add(Named("Screen"), r, "Title/PostEffect/RadialBlurEnable").P("Enable", true);
                        Add(Named("Screen"), r, "Title/PostEffect/RadialBlurParam", ranged: true).P("Intensity", r.Float(0) * 0.6f).P("EnableTarget", true).P("Target", "DEF");
                        break;
                    case 235: // (wave 1, 2026-11-18, its handler 0x8f7f9a0 [code]: the 7 objects at ctx+0x580, likely the trainers, and
                              // two more shown (1) / hidden (0); no colour: the dim is the mask, 332 / 333.) Kept as "SwshLegacy", the
                              // old reading: the background dims for the move (0) and comes back (1)
                    {
                        bool on = r.Int(0) == 0;
                        Add(Named("Screen"), r, "Swsh/TrainerVisible").P("Visible", !on);
                        Add(Named("Screen"), r, "Swsh/FieldDim").P("On", on).P("SwshLegacy", true);
                        // Then it takes the move's type colour (Pyro Ball red, Surging Strikes blue), about 105 frames in on
                        // both reference videos; no command of the sequence matches that moment (engine-side, a guess).
                        if (on && r.Start + DimTintAfter < to)
                            Named("Screen").Commands.Add(new Cmd { Type = "Swsh/FieldDim", Start = r.Start + DimTintAfter - from }.P("On", true).P("Tint", true).P("SwshLegacy", true));
                        break;
                    }
                    case 341: // the camera handed back: the background comes back with it (Pyro Ball at 278, before its 235 off at 359)
                              // (its handler 0x8f78b50 [code]: the end of 340's override; SwshLegacy for the dim)
                        Add(Named("Screen"), r, "Swsh/MaskLayer").P("Off", true);
                        if (records.Any(x => x.Command == 235)) Add(Named("Screen"), r, "Swsh/FieldDim").P("On", false).P("SwshLegacy", true);
                        break;
                    case 157:
                    case 168: // sound events, named with the sequence's bank for the engine ("swsh:<bank>/<event>", GameSounds)
                    {
                        string ev = r.Text(0, 128);
                        string bank = records.Where(x => x.Command == 162 && x.Start <= r.Start && (x.Conditions[1] == 0 || r.Conditions[1] == 0 || x.Conditions[1] == r.Conditions[1]))
                            .Select(x => x.Text(0, 128)).LastOrDefault() ?? s.Records.Where(x => x.Command == 162).Select(x => x.Text(0, 128)).FirstOrDefault();
                        if (ev.Length > 0) Add(Named("Sound"), r, "Audio/PostEventGlobal").P("EventName", bank != null ? $"swsh:{bank}/{ev}" : ev);
                        break;
                    }
                    case 355: // a material colour tweened on who: who, 1, 0, the parameter's name (32), rgb from, rgb to, easing, flags
                    case 357: // a material number tweened: who, ..., name, from, to, easing, flags (read across their 133 uses:
                              // RimColor / RimColorShadow / OutLineColor / RimPower / OnGameColor; Behemoth Blade's rim (0,0,0) ->
                              // (16,2,1) with RimPower 20 over 130-250, back to the model's own by 356 / 358 at 607)
                    case 356: // the colour back to the model's own (who, ..., name)
                    case 358: // the number back to the model's own
                    {
                        string target = Who(r.Int(0)), param = r.Text(12, 32);
                        // Only the rim maps onto our models (ActorFx's rim); the shadow side's rim colour and the outline aren't drawn.
                        // (RimColorShadow too since 2026-11-18: Behemoth Blade sets it with RimColor, so its rim is the same on the
                        // shadow side)
                        if (target == null || (param != "RimColor" && param != "RimPower" && param != "RimColorShadow")) break;
                        var c = Add(Named(target), r, "Swsh/Rim", ranged: true).P("Param", param);
                        if (r.Command == 355) c.P("From", new[] { r.Float(44), r.Float(48), r.Float(52) }).P("To", new[] { r.Float(56), r.Float(60), r.Float(64) }).P("SwshEase", r.Int(68));
                        else if (r.Command == 357) c.P("From", new[] { r.Float(44) }).P("To", new[] { r.Float(48) }).P("SwshEase", r.Int(52));
                        else c.P("Reset", true);
                        break;
                    }
                    case 197: // the screen fades to a colour (rgba 0-255) over the range: read across its 293 uses (ee312 at its end,
                              // 122-130; Behemoth Blade's white 565-589, the footage's white-out before the field comes back)
                        Add(Named("Screen"), r, "Swsh/ScreenFade", ranged: true).P("Color", new[] { r.Float(0) / 255f, r.Float(4) / 255f, r.Float(8) / 255f }).P("Alpha", r.Float(12) / 255f);
                        break;
                    case 196: // and back from it over the range (ee312 at its start, 0-15; Behemoth Blade 613-643)
                        Add(Named("Screen"), r, "Swsh/ScreenFade", ranged: true).P("Alpha", 0f);
                        break;
                    case 162: // sound bank
                    {
                        string bank = r.Text(0, 128);
                        if (bank.Length > 0) Add(Named("Sound"), r, "Swsh/SoundBank").P("Bank", bank);
                        break;
                    }
                }
            }
            // No damage motion (status moves, misses): the hit signal, else the end.
            if (!damaged)
            {
                var hit = records.FirstOrDefault(r => r.Command == 185) ?? records.FirstOrDefault(r => r.Command == 183);
                if (hit != null) Add(Named("gauge"), hit, "Title/Battle/GaugeDamage");
            }

            // The game's clock against the sequence's frames, fitted to the footage where no command says it (Timing).
            if (from == 0 && _sequence != null && Timing.TryGetValue(_sequence, out var timing))
            {
                var clock = Named("Clock");
                if (timing.Lead > 0) clock.Commands.Add(new Cmd { Type = "Swsh/Lead", Start = 0 }.P("Frames", timing.Lead));
                foreach (var (at, frames) in timing.Holds) clock.Commands.Add(new Cmd { Type = "Swsh/Hold", Start = at }.P("Frames", frames));
                if (timing.End > 0 && timing.End < to) clock.Commands.Add(new Cmd { Type = "Swsh/End", Start = timing.End });
            }

            w.BeginObject().Name("name").Value(name).Name("frames").Value(to - from);
            w.Name("objects").BeginArray();
            foreach (var o in objects)
            {
                if (o.Commands.Count == 0) continue;
                w.BeginObject().Name("name").Value(o.Name);
                if (o.Effect != null) w.Name("effects").BeginArray().Value(o.Effect).EndArray();
                if (o.Model != null) w.Name("model").Value(o.Model);
                w.Name("commands").BeginArray();
                foreach (var c in o.Commands.OrderBy(c => c.Start))
                {
                    w.BeginObject().Name("type").Value(c.Type).Name("start").Value(c.Start);
                    if (c.End > c.Start) w.Name("end").Value(c.End);
                    foreach (var (k, v) in c.Params)
                    {
                        w.Name(k);
                        switch (v)
                        {
                            case int i: w.Value(i); break;
                            case float f: w.Raw(N(f)); break;
                            case bool b: w.Value(b); break;
                            case string str: w.Value(str); break;
                            case float[] a: w.BeginArray(); foreach (var x in a) w.Raw(N(x)); w.EndArray(); break;
                            default: w.Null(); break;
                        }
                    }
                    w.EndObject();
                }
                w.EndArray().EndObject();
            }
            w.EndArray().EndObject();
        }

        static string N(float f) => float.IsNaN(f) || float.IsInfinity(f) ? "0" : Math.Round(f, 5).ToString("0.#####", CultureInfo.InvariantCulture);

        // Sword/Shield's emitters in centimetres -> metres: every length (not the multipliers: emitter scale, colour,
        // size curves, the sequence's own scale commands).
        public static void ScaleUnits(VfxbEmitter e, float k)
        {
            void Mul(float[] a) { if (a != null) for (int i = 0; i < a.Length; i++) a[i] *= k; }
            Mul(e.Translate); Mul(e.TranslateRandom); Mul(e.VolumeRadius); Mul(e.Gravity); Mul(e.ParticleScale);
            // A volume primitive's vertices are in centimetres like every Sword/Shield mesh; its form scale is a plain
            // factor, so the unit goes there (volume 15 only: the other volumes' lengths are their radius).
            if (e.VolumeType == 15 && e.VolumeFormScale != null) Mul(e.VolumeFormScale);
            if (e.EmitDistance != null) for (int i = 0; i < 4 && i < e.EmitDistance.Length; i++) e.EmitDistance[i] *= k; // unit, min, max, margin
            e.XZDiffusion *= k; Mul(e.Diffusion); // the outward and the random starting velocities, cm a frame too
            e.LineLength *= k; e.LineCenter *= k; e.AllDirection *= k; e.DirectionalScale *= k; e.PositionRandom *= k;
            // Emitter animations: scale (EASL), directional speed (EADV), the all-direction one (EAOV), the emitter's
            // translation (EAET) and gravity (EAGV) are kept in centimetres too (medians over every move: SwSh 30 / 10 /
            // 0.9 / 150 / 0.065 against SV's 0.5 / 0.09 / 0.03 / 1.2 / 0.001; before 2026-11-17 EAET was left out, read
            // as metres: Surging Strikes' jab rings slid 70 m instead of 0.7); the rest (EATR emission rate, EAES / EASS
            // multipliers, EAER degrees) read like SV's.
            foreach (var name in new[] { "EASL", "EADV", "EAOV", "EAET", "EAGV" })
                if (e.Animations.TryGetValue(name, out var anim) && anim.Keys != null)
                    for (int i = 0; i < anim.Keys.Length; i++) { anim.Keys[i].X *= k; anim.Keys[i].Y *= k; anim.Keys[i].Z *= k; }
            // EASL is the particle size itself, not a factor of it: its first key is the emitter's own size on 80 of
            // Sword/Shield's emitters with one (86 of Scarlet/Violet's), 1 on only 5 (19), and the same order as the size
            // on the rest (and it is in centimetres like the size). The runtime multiplies it by the size, so it's written
            // as that factor here (Surging Strikes' water: 0.76 -> 3.6 m, not 1.5 times that). Scarlet/Violet's reading
            // of it is the same flaw, left as it is until the owner decides.
            if (e.Animations.TryGetValue("EASL", out var easl) && easl.Keys != null && e.ParticleScale != null && e.ParticleScale.Length >= 3)
                for (int i = 0; i < easl.Keys.Length; i++)
                {
                    if (Math.Abs(e.ParticleScale[0]) > 1e-6f) easl.Keys[i].X /= e.ParticleScale[0];
                    if (Math.Abs(e.ParticleScale[1]) > 1e-6f) easl.Keys[i].Y /= e.ParticleScale[1];
                    if (Math.Abs(e.ParticleScale[2]) > 1e-6f) easl.Keys[i].Z /= e.ParticleScale[2];
                }
            if (e.AttributeData.TryGetValue("FSPN", out var fspn) && fspn.Length > 2) fspn[2] *= k;
            if (e.AttributeData.TryGetValue("FCOV", out var fcov) && fcov.Length > 3) { fcov[1] *= k; fcov[2] *= k; fcov[3] *= k; } // the convergence point
            if (e.AttributeData.TryGetValue("EP04", out var ep04) && ep04.Length > 10) ep04[10] *= k;
            // Sword/Shield marks its heat-haze / refraction emitters by shader type 1 (Surging Strikes' "dist" cylinders,
            // a normal map scrolling over them); Scarlet/Violet by blend 5, which is what the engine draws as refraction.
            // As plain quads they were grey slabs.
            if (e.ShaderType == 1 && e.BlendType == 0) e.BlendType = 5;
            // Blend 5 without shader type 1 is not refraction: shader type 1 is what every program that reads the frame
            // carries (Sword/Shield 42 of 42 such emitters with a program, Scarlet/Violet 126 of 126), while blend 5 without
            // it reads the frame in 1 of Sword/Shield's 49 (2 of Scarlet/Violet's 28). These 270 emitters (custom shader 1
            // nearly all: Eternabeam's storm ring and pink cloud, drawn as refraction they were pale sheets over the black
            // void) blend by their custom shader's state, which the files don't hold: additive here, a fit to Eternabeam's
            // glowing ring and cloud. (Scarlet/Violet's 43 alike are left as they are until the owner decides.)
            else if (e.BlendType == 5 && e.ShaderType != 1) { e.BlendType = 1; SvMoveFx.OwnProgram.Add(e); }
            // The depth-test flag reads as off on 28 % of Sword/Shield's emitters (1 % of SV's), on emitters SV's own copies
            // (Pyro Ball's) have it on: the bit isn't where SV keeps it in this older layout. On, as SV has them.
            e.DepthTest = true; // (wave 4: the game's render state takes 0x899 as the depth test [code: 0x9deb630]; the engine reads
                                // it from the record itself for Sword/Shield, FxSvParticles.SwshDepthTest; this flag stays for the combiner)
            foreach (var c in e.Children) ScaleUnits(c, k);
        }
    }
}
