using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using PokeModelExporter.Export;
using PokeModelExporter.Formats;

namespace PokeModelExporter.Scarlet
{
    // Turns one move's effect folder (effect/battle_ew/ew<move>/) into a self-contained JSON description an
    // engine can rebuild the effect from: timeline variants (objects + timed commands) and particle recipes
    // (emitter parameters, texture names, primitive ids). Nothing of the game's art is included: textures and
    // meshes are referenced by name only, for the engine to draw with its own.
    //
    // Variants: ew<move>.trtml, or one per hit (_1 first, _2 following hits) or per Tera type (_00..); named ones
    // for other moments: "attack" = the release turn of a charge move (Solar Beam, Dig, Fly...; the plain timeline is
    // the charge turn), "turn" = end-of-turn damage of trapping moves, "back" = sent back (Roar, U-turn)...
    // Conditions: groups that can't happen in a trainer's singles battle are dropped; the ones that depend on
    // the Pokemon involved (size class, Tera type, target count, perspective) are kept for the engine to check.
    public static class SvMoveFx
    {
        // Experiments (swsh-movefx --allshaders): every emitter carries its own translated program, not only custom shader 1.
        public static bool AllShaders;

        // Sword/Shield (SwshMoveFx sets these while it writes):
        // - BeyondCombiner: an emitter whose compiled fragment program reads the shader-parameter inputs (fragment attributes
        //   5-7: the emitter's shader parameters, an erosion step, an edge band in colour 1) carries its own translated
        //   program: PokeSim's combiner has none of that (Pyro Ball's halo, ring_wind_red, came out as thin red strokes).
        //   Custom shader 1 stays with the combiner there (its records' lengths are in centimetres).
        // - RawAlphaAdd: texture alphas added together aren't clamped before the alpha combiner (the programs ADD them and
        //   saturate only the result: Pyro Ball's embers, tubu, need circle + cloud > 1 to show at all). Scarlet/Violet's
        //   programs do the same; its emitters keep the clamp until the owner has seen what changes (96 emitters).
        public static bool Swsh, BeyondCombiner, RawAlphaAdd;
        // (z69) Scarlet/Violet's own BeyondCombiner: a custom-shader-0 emitter whose compiled fragment program reads the shader-parameter
        // inputs (an erosion step over texture 2, an edge band in colour 1, texture 1 in the colour only) carries its translated program.
        // The combiner multiplied all three textures' alphas and its alpha test removed nearly every pixel: Flare Blitz's flame rings
        // (mazzle / bullet "muzzle", hit "ring_wind": cpm_wavering) and the flame tongues on the ground ("Fire_under_typeB") hardly
        // showed where Violet draws crisp orange flames with a bright edge. Moves and battle effects only (as z54's program.local).
        // RESEARCH, OFF by default (z69): SV_BEYOND_COMBINER=erosion = only programs with the erosion step (a saturated floor, FLR.SAT:
        // 233 emitters in 100 files), =all = every program reading those inputs (2,041 emitters in 447 files, their other uses unchecked).
        // On, Flare Blitz's mazzle rings / ring_wind / flame tongues show as in Violet, but its bullet's trailing "muzzle" rings stay
        // whole and stack into a dense tunnel (tl 110-134) where Violet shows a few eroded arcs: off until that is understood.
        public static string SvBeyondCombiner = Environment.GetEnvironmentVariable("SV_BEYOND_COMBINER") ?? "0";
        // (z73) Scarlet/Violet's shader set 2 (customShader 2) programs recognised by hash too ("glitter": Tera Blast's beam core,
        // read from its compiled fragment program); until then every set-2 core ran Hyper Beam's formula.
        // (z82) Scarlet/Violet volumes carry "shapeAxis", "arc" and "sweepRandomStart" as Sword/Shield's do (the sphere's arc type:
        // 0 = the longitude sweep, 1 = the latitude cap about the axis). Data only: read by PokeSim's SwshResearch.SvSphereShape.
        // SV_SHAPE_ARC=0 = not written, as before.
        public static bool SvShapeArc = Environment.GetEnvironmentVariable("SV_SHAPE_ARC") != "0";
        // (z79) Scarlet/Violet emitters carry their xz speed (the start speed out from the emitter's Y axis), their record's random
        // seed and the record's centre offset (EmitterStatic 208 / 212: the particle programs add 0.5 x it to the mesh / quad's x, y)
        // as Sword/Shield's do. Read from Violet's GPU capture of Glaciate's crown (ice_mawari: every crystal's birth velocity is
        // 0.02 out + 0.015 up, the three layers sub / normal / add with seed 18 hold identical particles, the crystal mesh drawn about
        // its own origin with centre (0, 0)). Data only: read by PokeSim's SwshResearch.SvXzSpeed / SvSharedSeed / SvRecordCentre.
        // (z85, wave 13) Scarlet/Violet emitters carry their convergence field (FCOV) as Sword/Shield's do ("convergenceField": the
        // particle pulled its ratio of the way to a point each frame; Chloroblast's charge line_fly 0.075, Flare Blitz's charge fire_Copy1
        // 0.07, both at the emitter's origin: the streaks that close in on the charge in Violet) and an equal-division sphere's table
        // index (volume 5 / 6, record byte 0x83c / 0x83d: "sphereDivIndex"; Blood Moon's moon flash rays, index 3). Data only: read by
        // PokeSim's SwshResearch.SvConvergence / SvSphereDivisions. (The default since GameData 61: its switch SV_FIELDS_Z85 removed.)
        // (z88, wave 14) Scarlet/Violet emitters carry their draw path ("drawPath", EmitterInfo's word after the random seed): the pass
        // Violet draws the emitter in [emulator: GPU captures of Blood Moon / Chloroblast / Flare Blitz / Electro Drift / Thunder / Trick
        // Room, the z88 emulator session]. Data only: read by PokeSim's SwshResearch.SvDrawPasses. (The default since GameData 61:
        // its switch SV_DRAW_PATH removed.) SV_RECORD_HEADS=1 (research, never in the cache): every emitter's first record bytes
        // ("recHead") for matching a capture's draws to emitters.
        // (z88: a texture slot's scroll / rotate / scale values each by its own switch. RESEARCH, off by default: it changes values
        // the combiner reads with no runtime switch (643 combiner emitters' texture entries in ~250 moves), so it waits for the same
        // per-switch survey as the runtime rules it belongs with (SwshResearch's z88 block). "1" = on.)
        public static bool SvUvFeatures = Environment.GetEnvironmentVariable("SV_UV_FEATURES") == "1";
        static readonly bool SvRecordHeads = Environment.GetEnvironmentVariable("SV_RECORD_HEADS") == "1";
        // (z88) Scarlet/Violet's divided circles / lines (volume 2 / 13): "divisionEmit" = how the record emits over the divisions
        // (0x874: 0 = a particle on EVERY division each emission, whatever the rate; 1 = `rate` particles on random divisions; 2 = on
        // the divisions in turn), "lineDivisions" (a line's own count, 0x888: "divisions" is the circle's, 0x880, whatever the
        // volume) and "divisionRandom" (%, 0x884 / 0x88c: an emission leaves up to that share of the divisions out). Violet's GPU
        // captures: 12 type-0 emitters of Chloroblast, Flare Blitz, Electro Drift and Thunder hold exactly `divisions` particles per
        // birth time at rates 1-6. 1,668 emitters in 442 moves (1,479 type 0, 96 type 1, 93 type 2). (The default since GameData 61:
        // its switch SV_DIVISION_FIELDS removed.)
        static readonly System.Text.RegularExpressions.Regex ErosionStep = new System.Text.RegularExpressions.Regex(@"\bFLR(?:\.[A-Z0-9]+)*\.SAT\b", System.Text.RegularExpressions.RegexOptions.Compiled);
        // (z88, 2026-11-27) SV_BEYOND_COMBINER=proven = the erosion programs checked against Violet's own frames only: Flare Blitz
        // 394's flame rings (mazzle / bullet "muzzle", hit "ring_wind") and floor flames ("Fire_under_typeB"), four programs, five
        // emitters in two moves (Raging Bull 862 shares the muzzle ring's). What kept z69's switch off, the bullet's ring tunnel,
        // was the missing emission by distance ("emitByDistance", z88, for Scarlet/Violet's emitters too). The all-78 survey with every erosion program on (=erosion) showed
        // two more that are NOT right yet: Thunderous Kick 823's "Bom_many" and Seismic Toss 69's "earth_main", sphere primitives
        // that come out whole (a 7 m white / brown cloud over the frame where Violet shows small puffs / rocks). So =erosion and
        // =all stay research.
        static readonly HashSet<string> ProvenErosion = new HashSet<string> { "b309cdfd4a39ddd2", "16ea202348bd8835", "fcce60c78fe44463", "86f8e07d4f586c10" };
        static bool SvOwnProgram(VfxbFile file, VfxbEmitter e) =>
            SvBeyondCombiner != "0" && MovesAndBattle && ReadsShaderParameters(file, e) && (SvBeyondCombiner == "all" || ErosionStep.IsMatch(file.FragmentProgram(e.ShaderIndex) ?? ""))
            && (SvBeyondCombiner != "proven" || ProvenErosion.Contains(SvShaderGen.Key(file, e) ?? ""));
        public static bool MovesAndBattle = true; // (z54: set per file by the movefx command: false for the Tera / raid / Mega / evolution / picnic scenes)
        static readonly System.Text.RegularExpressions.Regex SphereSignature = new System.Text.RegularExpressions.Regex(
            @"MAX\.F\.SAT \S+\.z, \S+, \{0\.200000003[^\n]*\n(?:[^\n]*\n){0,24}?DIV\.F32 \S+, \{2, 0, 0, 0\}\.x", System.Text.RegularExpressions.RegexOptions.Compiled);
        static bool SphereMapped(string vertexProgram) => vertexProgram != null && SphereSignature.IsMatch(vertexProgram);
        // The texture slot the sphere-mapped coordinates feed: the output written as "result.attrib[k].x = R + 0.5" after the
        // signature, and the fragment program's TEX of fragment.attrib[k] with its handle loaded from the texture block
        // (LDC.U64 D0.x, bufN[8 x slot]). Null when the programs don't say it that way.
        static int? SphereSlot(string vertexProgram, string fragmentProgram)
        {
            if (vertexProgram == null || fragmentProgram == null) return null;
            var sig = SphereSignature.Match(vertexProgram);
            if (!sig.Success) return null;
            var output = SphereOutput.Match(vertexProgram, sig.Index);
            if (!output.Success) return null;
            string attrib = output.Groups[1].Value;
            foreach (System.Text.RegularExpressions.Match t in SphereTex.Matches(fragmentProgram))
                if (t.Groups[2].Value == attrib && int.TryParse(t.Groups[1].Value, out int offset) && offset % 8 == 0 && offset / 8 <= 2) return offset / 8;
            return null;
        }
        static readonly System.Text.RegularExpressions.Regex SphereOutput = new System.Text.RegularExpressions.Regex(
            @"ADD\.F32 result\.attrib\[(\d+)\]\.x, \S+, \{0\.5, ", System.Text.RegularExpressions.RegexOptions.Compiled);
        static readonly System.Text.RegularExpressions.Regex SphereTex = new System.Text.RegularExpressions.Regex(
            @"LDC\.U64 D0\.x, buf\d+\[(\d+)\];\s+TEX\.F \S+, fragment\.attrib\[(\d+)\],", System.Text.RegularExpressions.RegexOptions.Compiled);
        // Emitters drawn with their own translated program whatever their custom shader (SwshMoveFx: Sword/Shield's blend 5
        // without shader type 1, whose shape is in their program: Eternabeam's storm plates and cloud ring).
        public static readonly HashSet<VfxbEmitter> OwnProgram = new HashSet<VfxbEmitter>();
        static readonly string[] SwshFieldBlocks = { "FRND", "FRN1", "FMAG", "FSPN", "FCOL", "FCOV", "FPAD", "FCLN", "FCSF" };

        // Whether an emitter's compiled fragment program reads the inputs the combiner can't model.
        static bool ReadsShaderParameters(VfxbFile file, VfxbEmitter e)
        {
            string fp = file.FragmentProgram(e.ShaderIndex);
            return fp != null && (fp.Contains("fragment.attrib[5]") || fp.Contains("fragment.attrib[6]") || fp.Contains("fragment.attrib[7]"));
        }

        // Condition values that hold in a normal trainer singles battle (None always holds).
        static readonly Dictionary<string, string[]> Static = new Dictionary<string, string[]>
        {
            ["Mode"] = new[] { "Trainer", "NoRaid", "NoWild", "NoNushi", "NoDanBoss" },
            ["Rule"] = new[] { "Single", "NoDouble" },
            ["BattleMode"] = new[] { "CommandBattle" },
            ["Camera"] = new[] { "BattleCamera" },
            ["DanBoss"] = new[] { "AtkNoDanCar", "AtkNoDanPoke", "DefNoDanCar", "DefNoDanPoke" },
            ["PokeNushi"] = new[] { "AtkNoNushi", "DefNoNushi" },
            ["UUUType"] = new[] { "NoUUU" },
            ["PokeAnimeState"] = new[] { "Poke1Ground", "Poke2Ground" },
            ["PokeRare"] = new[] { "Poke1NoRare" },
            ["PlayerRide"] = new[] { "NoRide" }, // the Terastal cinematic: the trainer on foot (not riding Koraidon / Miraidon)
            // Legends Z-A's Mega Evolution cinematic: the player's own trainer, a Pokemon of normal size (not an alpha).
            ["PlayerType"] = new[] { "Tr1Player" },
            ["PokeType"] = new[] { "AtkNormal", "DefNormal" },
        };

        // Legends Z-A names some commands differently from Scarlet/Violet (gfa/ camera commands, no Title/ prefix on blend
        // colours, post effects and fades, fade colours 0..1): rewritten to the names and units the engine reads.
        // AttachObj (an object the timeline pins to the attacker's origin) frames the attacker.
        public static void ToSvNames(TimelineCommand c)
        {
            string t = c.Type;
            if (t == "gfa/CompositionCamera/CompositionCamera")
            {
                // Z-A frames on a -1..1 screen (0 = centre: its sub-target limits run -1..1), Scarlet/Violet on 0..1.
                c.Type = "Title/Battle/CompositionCamera";
                foreach (var axis in new[] { "RatioX", "RatioY" })
                    if (c.Parameters.TryGetValue(axis, out var r) && r is float f) c.Parameters[axis] = (f + 1) / 2;
            }
            else if (t == "gfa/CompositionCamera/CompositionCameraTargetReset") c.Type = "Title/Battle/ResetBattleCamera";
            else if (t == "gfa/AdjustScale/AdjustScaleTarget") c.Type = "Title/Battle/AdjustScaleTarget";
            else if (t == "gfa/FieldCamera/CameraShake")
            {
                // Pattern 1 is a faint rumble (amplitude 0.005), 4 a jolt (amplitude 1): mapped onto SV's ShakeValue range.
                c.Type = "Title/Battle/CameraShake";
                float amp = c.Parameters.TryGetValue("ValueAmplitude", out var a) && a is float f ? f : 0;
                int pattern = c.Parameters.TryGetValue("ShakePattern", out var sp) && sp is int i ? i : 1;
                c.Parameters["ShakeValue"] = pattern == 1 ? amp * 4 : amp * 0.06f;
            }
            else if (t.StartsWith("BlendColor/", StringComparison.Ordinal) || t.StartsWith("PostEffect/", StringComparison.Ordinal)) c.Type = "Title/" + t;
            else if (t.StartsWith("Fade/", StringComparison.Ordinal))
            {
                c.Type = "Title/" + t;
                if (c.Parameters.TryGetValue("FadeColor", out var col) && col is Vector3 v) c.Parameters["FadeColor"] = v * 255;
                if (c.Parameters.TryGetValue("Alpha", out var al) && al is float af) c.Parameters["Alpha"] = af * 255;
            }
            if (c.Parameters.TryGetValue("Target", out var target) && target as string == "AttachObj") c.Parameters["Target"] = "ATK";
        }

        // Checked by the engine per use.
        // TargetPosition: which way the camera sees a Pokemon (AttackerBack = the user from behind, i.e. on the player's
        // side; AttackerForward = the opponent; Defender... the same for the target). Amnesia's "?" smoke turns to face it.
        static readonly HashSet<string> Runtime = new HashSet<string> { "PokeSizeCategory", "TargetMulti", "SelfOther", "PokeGem", "PokeGemType", "TargetPosition" };

        // (z79) Physics/CastRay (422 commands in the timelines): a ray from the object down that puts it on the ground (Glaciate's
        // crown on the floor in Violet's GPU capture). Kept since z79 (dropped before).

        // Command types worth replaying (the camera too: CompositionCamera* framings, ResetBattleCamera); the rest drive
        // SV's UI, collision and debugging.
        static bool Keep(string type) =>
            type == "Physics/CastRay" ||
            type.StartsWith("Particle/", StringComparison.Ordinal) ||
            type.StartsWith("GameObject/", StringComparison.Ordinal) && type != "GameObject/DisableCulling" && type != "GameObject/DisableOcclusion" ||
            type.StartsWith("Audio/PostEvent", StringComparison.Ordinal) ||
            type.StartsWith("Title/BlendColor/", StringComparison.Ordinal) ||
            type.StartsWith("Title/Fade/", StringComparison.Ordinal) ||
            type.StartsWith("Title/PostEffect/", StringComparison.Ordinal) ||
            type.StartsWith("Light/", StringComparison.Ordinal) ||
            type.StartsWith("Model/", StringComparison.Ordinal) ||
            type == "Title/Battle/GaugeDamage" || type == "Title/Battle/AttackMotion" || type == "Title/Battle/CameraShake" ||
            type == "Title/Battle/CameraShakeFade" || type.StartsWith("Title/Battle/CompositionCamera", StringComparison.Ordinal) ||
            type == "Title/Battle/ResetBattleCamera" || type == "Title/Battle/AdjustScale" || type == "Title/Battle/AdjustScaleTarget" ||
            type == "Title/Battle/ResetPosition" || type == "Title/Battle/SetCenterPosition" || type == "Title/Battle/MigawariVisible" || type == "Title/Battle/TameVisible" ||
            type == "Animation/SetTrigger" || type == "Animation/SetInt" || type == "Animation/SetMasterSpeed" ||
            // The Terastal cinematic: camera cuts (.trcma, exported under "cameras"), the crystal skin and crown scale,
            // the battle camera handed over for the sequence.
            type == "CameraAnimation/Load" || type == "CameraAnimation/Play" || type == "Camera/SelectThis" ||
            type == "Title/Battle/ChangeGem" || type == "Title/Battle/GemLightEnable" || type == "Title/Battle/GemSRT" ||
            type == "Title/Battle/CameraControlEnable"; // (GaugeDispAll, the HUD, is in 705 moves: the stage hides the HUD itself)

        // Kept in Ogerpon's Terastal cinematic only (ej_transform01_mask): the moment its body becomes the mask's form (FormChange),
        // the crown shown with it (SetGemObjectVisible) and the mask's own state (Animation/SetBool rearparts_hide_enabled: its
        // rear vines held back, the clip loop02_loop that hides the fxgrass mesh, from 452 to 577).
        static readonly HashSet<string> MaskCommands = new HashSet<string> { "Title/Battle/FormChange", "Title/Battle/SetGemObjectVisible", "Animation/SetBool" };

        // timelines: file stem ("ew0085", "ew0024_1") -> .trtml bytes; sceneObjects: stem -> .trsot bytes (may lack some);
        // readParticles: archive path -> bytes (null when missing).
        public static string Export(int move, IReadOnlyDictionary<string, byte[]> timelines, IReadOnlyDictionary<string, byte[]> sceneObjects,
            Func<string, byte[]> readParticles, out int emitterCount, Action<string, string, int, int> onTexture = null,
            Action<string, string, BfresPrimitives.Primitive> onPrimitive = null, string folder = null,
            IReadOnlyDictionary<string, IReadOnlyList<byte[]>> extraScenes = null, IReadOnlyDictionary<string, TrinityAnimationReader.CameraClip> cameras = null,
            IEnumerable<string> extraParticles = null, IReadOnlyDictionary<string, string> renameObjects = null,
            Func<string, string> looseEffect = null)
        {
            // renameObjects: timeline objects (and command targets) renamed to the ones the engine knows (the evolution
            // scene's TARGET_1 / TARGET_2 = ATK / DEF). looseEffect: the particle file for an object no scene file names
            // (the evolution's "eff.charge_01" is sd9110_charge_01.ptcl in its folder), null = none.
            // extraParticles: particle files to include as effects by their own name though no scene names them (the
            // overworld's mood icons, effect/field/icon/ef_icon, which the game starts from code).
            // extraScenes: more scene files per timeline (the Terastal cinematic's per-type objects live in 19 more);
            // cameras: camera cuts by file stem, written under "cameras".
            // The effect's folder and file stem: a move's (effect/battle_ew/ew0085) or a battle system effect's
            // (effect/battle_es/es008: stat up, heal...).
            folder ??= $"effect/battle_ew/ew{move:D4}";
            string stem = folder.Substring(folder.LastIndexOf('/') + 1);
            var w = new JsonWriter(indent: false);
            var effects = new SortedDictionary<string, string>(StringComparer.Ordinal); // effect name -> archive path
            w.BeginObject().Name("version").Value(1).Name("move").Value(move).Name("fps").Value(60);
            w.Name("variants").BeginArray();
            // Effects without a timeline (the field's weather): the game starts every effect of the scene from code.
            foreach (var path in extraParticles ?? Enumerable.Empty<string>()) effects[System.IO.Path.GetFileNameWithoutExtension(path)] = path;
            if (timelines.Count == 0)
                foreach (var sot in sceneObjects.Values)
                    foreach (var paths in SvSceneObjects.Read(sot).Values)
                        foreach (var path in paths) effects[System.IO.Path.GetFileNameWithoutExtension(path)] = path;
            foreach (var kv in timelines.OrderBy(k => k.Key, StringComparer.Ordinal))
            {
                var timeline = SvMoveTimeline.Read(kv.Value);
                var objects = sceneObjects.TryGetValue(kv.Key, out var sot) ? SvSceneObjects.Read(sot) : new Dictionary<string, List<string>>();
                var models = sot != null ? SvSceneObjects.Models(sot) : new Dictionary<string, string>();
                var nested = sot != null ? SvSceneObjects.NestedObjects(sot) : new Dictionary<string, SvSceneObjects.Nested>();
                if (extraScenes != null && extraScenes.TryGetValue(kv.Key, out var more))
                    foreach (var extra in more)
                    {
                        foreach (var o in SvSceneObjects.Read(extra)) if (!objects.ContainsKey(o.Key)) objects[o.Key] = o.Value;
                        foreach (var m in SvSceneObjects.Models(extra)) if (!models.ContainsKey(m.Key)) models[m.Key] = m.Value;
                        foreach (var n in SvSceneObjects.NestedObjects(extra)) if (!nested.ContainsKey(n.Key)) nested[n.Key] = n.Value;
                    }
                // Every effect of the scene, also those no timeline object plays: the game starts some from code
                // (Transform's start_charge / end_impact around the model swap).
                foreach (var paths in objects.Values)
                    foreach (var path in paths) effects[System.IO.Path.GetFileNameWithoutExtension(path)] = path;
                // (Ogerpon's Terastal cinematic, ej_transform01_mask: its form change, the crown shown and the mask's rear vines)
                bool maskScene = kv.Key == "ej_transform01_mask";
                w.BeginObject().Name("name").Value(kv.Key == "ej_transform02" ? "others" : kv.Key.Substring(stem.Length).TrimStart('_')).Name("frames").Value(timeline.Frames);
                w.Name("objects").BeginArray();
                foreach (var group in timeline.Groups)
                {
                    if (!Possible(group)) continue;
                    foreach (var c in group.Tracks.SelectMany(t => t.Commands)) ToSvNames(c);
                    if (renameObjects != null)
                    {
                        if (renameObjects.TryGetValue(group.Object, out var renamed)) group.Object = renamed;
                        foreach (var c in group.Tracks.SelectMany(t => t.Commands))
                            if (c.Parameters.TryGetValue("Target", out var tg) && tg is string ts && renameObjects.TryGetValue(ts, out var rt)) c.Parameters["Target"] = rt;
                    }
                    if (!objects.ContainsKey(group.Object) && looseEffect?.Invoke(group.Object) is string loose)
                        objects[group.Object] = new List<string> { loose };
                    var commands = group.Tracks.SelectMany(t => t.Commands).Where(c => Keep(c.Type) || maskScene && MaskCommands.Contains(c.Type)).OrderBy(c => c.Start).ToList();
                    if (commands.Count == 0) continue;
                    w.BeginObject().Name("name").Value(group.Object);
                    var runtime = group.Conditions.Where(c => c.Value != "None" && Runtime.Contains(c.Key)).ToList();
                    if (runtime.Count > 0)
                    {
                        w.Name("if").BeginObject();
                        foreach (var c in runtime) w.Name(c.Key).Value(c.Value);
                        w.EndObject();
                    }
                    if (objects.TryGetValue(group.Object, out var paths))
                    {
                        w.Name("effects").BeginArray();
                        foreach (var path in paths)
                        {
                            string name = System.IO.Path.GetFileNameWithoutExtension(path);
                            effects[name] = path;
                            w.Value(name);
                        }
                        w.EndArray();
                    }
                    if (models.TryGetValue(group.Object, out var model)) w.Name("model").Value(model); // effect model (.trmdl)
                    // Its place is the scene's alone (no command gives it one): on the object it's inside of, the Tera Orb's light on its jewel.
                    if (nested.TryGetValue(group.Object, out var on) && !commands.Any(c => c.Type == "GameObject/SetTranslation" || c.Type == "GameObject/AttachTransform"))
                    {
                        w.Name("under").BeginObject().Name("object").Value(on.In);
                        if (!string.IsNullOrEmpty(on.Node)) w.Name("node").Value(on.Node);
                        Floats(w, "scale", new[] { on.Scale.X, on.Scale.Y, on.Scale.Z });
                        Floats(w, "turn", new[] { Degrees(on.Turn.X), Degrees(on.Turn.Y), Degrees(on.Turn.Z) });
                        Floats(w, "at", new[] { on.At.X, on.At.Y, on.At.Z });
                        w.EndObject();
                    }
                    w.Name("commands").BeginArray();
                    foreach (var c in commands)
                    {
                        w.BeginObject().Name("type").Value(c.Type).Name("start").Value(c.Start);
                        if (c.Ranged) w.Name("end").Value(c.End);
                        foreach (var p in c.Parameters) { w.Name(p.Key); Value(w, p.Value); }
                        w.EndObject();
                    }
                    w.EndArray().EndObject();
                }
                w.EndArray().EndObject();
            }
            w.EndArray();

            // Camera cuts: per key [frame, values...]; translation and aim (the look-at point) in metres, rotation as a
            // quaternion x y z w, fov in radians. Local to the object the timeline attaches the camera to.
            if (cameras != null && cameras.Count > 0)
            {
                w.Name("cameras").BeginObject();
                foreach (var cam in cameras.OrderBy(c => c.Key, StringComparer.Ordinal))
                {
                    var c = cam.Value;
                    w.Name(cam.Key).BeginObject().Name("frames").Value(c.FrameCount).Name("fps").Raw(N(c.FramesPerSecond));
                    if (c.Translation != null) Track(w, "translation", c.Translation.Times, c.Translation.Values.Select(v => new[] { v.X, v.Y, v.Z }));
                    if (c.Rotation != null) Track(w, "rotation", c.Rotation.Times, c.Rotation.Values.Select(q => new[] { q.X, q.Y, q.Z, q.W }));
                    if (c.Fov != null) Track(w, "fov", c.Fov.Times, c.Fov.Values.Select(v => new[] { v }));
                    if (c.Unknown3 != null) Track(w, "aim", c.Unknown3.Times, c.Unknown3.Values.Select(v => new[] { v.X, v.Y, v.Z }));
                    w.EndObject();
                }
                w.EndObject();
            }

            emitterCount = 0;
            w.Name("effects").BeginObject();
            foreach (var kv in effects)
            {
                // Some scene files name a folder that doesn't exist (Stellar Tera Blast: ew0851_18/): the file
                // is in the move's own folder.
                string path = kv.Value;
                var data = readParticles(path);
                if (data == null) data = readParticles(path = $"{folder}/{System.IO.Path.GetFileName(kv.Value)}");
                if (data == null) continue;
                var file = VfxbFile.Read(data);
                w.Name(kv.Key).BeginArray();
                foreach (var e in file.Sets.SelectMany(s => s.Emitters))
                {
                    emitterCount += Emitter(w, e, file, child: false);
                    if (onTexture != null) ReportTextures(e, file, path, onTexture);
                    if (onPrimitive != null) ReportPrimitives(e, file, path, onPrimitive);
                }
                w.EndArray();
            }
            w.EndObject().EndObject();
            return w.ToString();
        }

        static float Degrees(float radians) => (float)(radians * 180 / Math.PI);

        static void Track(JsonWriter w, string name, float[] times, IEnumerable<float[]> values)
        {
            w.Name(name).BeginArray();
            int i = 0;
            foreach (var v in values)
            {
                w.BeginArray().Raw(N(times[i++]));
                foreach (var x in v) w.Raw(N(x));
                w.EndArray();
            }
            w.EndArray();
        }

        // Each texture an emitter (or its children) uses, with the flipbook grid it's cut into.
        internal static void ReportTextures(VfxbEmitter e, VfxbFile file, string path, Action<string, string, int, int> onTexture)
        {
            for (int i = 0; i < 3; i++)
            {
                var s = e.Samplers[i];
                if (!s.Used || !file.TextureNames.TryGetValue(s.TextureId, out var name)) continue;
                var div = e.Scrolls[i].UVDivisions;
                onTexture(path, name, Math.Max(1, (int)div[0]), Math.Max(1, (int)div[1]));
            }
            foreach (var c in e.Children) ReportTextures(c, file, path, onTexture);
        }

        internal static void ReportPrimitives(VfxbEmitter e, VfxbFile file, string path, Action<string, string, BfresPrimitives.Primitive> onPrimitive)
        {
            if (e.PrimitiveId != ulong.MaxValue && file.Primitives.TryGetValue(e.PrimitiveId, out var prim) && prim.Positions != null)
                onPrimitive(path, prim.Name, prim);
            if (Swsh && e.VolumeType == 15 && file.TryVolumePrimitive(e.VolumePrimitiveId, out var volume) && volume.Positions != null) // (z86: PRMA's too)
                onPrimitive(path, volume.Name, volume);
            foreach (var c in e.Children) ReportPrimitives(c, file, path, onPrimitive);
        }

        // A program decoded by hand is recognized by its operation sequence (opcode, constant-buffer slots and literal
        // constants of each line before the output stage, registers ignored), hashed: only an exact match uses the
        // decoded formula. (A looser signature also caught rock models, smoke and meteors that compute other things.)
        static readonly Dictionary<string, string> Programs = new Dictionary<string, string>
        {
            ["a0b7812329521b250fbc27d99fd842f8"] = "jewel", // effect/battle_ej/ej_transform_start/ej_transform01_c03_crystal02 core*
            ["02e4abb1ab6e6ca4ac2ec0d2c2355293"] = "sheen", // its surface* children
            // (z73) shader set 2: effect/battle_ew/ew0851/ew0851_00_beam beam_core (also ew0851_18_beam and
            // ew0906_*_at_beam): colour 1 -> 0 by texture 0 pushed by texture 1.r x csdp56, the edge colour x weight where
            // sat(csdp52 x (1 - V.N)^csdp48) is low, + texture 2.r^csdp60 x alpha 1 (Tera Blast's gold beam and its glitter)
            ["547d73ea20d7251f3d1833bac20095b0"] = "glitter",
            // (z81) shader set 2: effect/battle_ew/ew0901/ew0901_beam beam_core / beam_core_Copy1 (Blood Moon): colour 1 -> 0 by texture
            // 0 squared (its UVs pushed by texture 2.r squared x csdp60) where sat(csdp52 x (1 - V.N)^csdp48) is high, the edge colour x
            // weight where it is low, + the edge colour x csdp56 where floor((texture 1.a + 1) x (1 - V.N) x alpha 1) >= 1 (CSDP bytes)
            ["58355b32b364be38d65aac3c304ef410"] = "edgecore",
            // (2026-12-15, the owner: "Sludge bomb particles looks white") shader set 2: effect/battle_ew/ew0188 bullet core / out and
            // hit bubles (also ew0858_water out / core / tubu_s and ew0903_bullet(_r) core / out): d = N.V (view block 256), w =
            // (0.5866 d)^csdp56; the body colour 0 x (texture 0 + 1) / 2 + the edge colour (csdp 64..72) x sat(csdp60 x w), towards
            // colour 1 by sat(csdp52 x (1 - d)^csdp48) x w; alpha = step(alpha 0 + texture 1.r > 1) x alpha 1. Drawn by the
            // combiner's set-2 "Lit" before, whose texture 0 x (... + csdp60) x csdp56 term (x 50 here) washed the balls white.
            ["64ebd3e069c3ae342ca816446f4320fe"] = "orb",
        };

        static string Program(string fp)
        {
            if (fp == null) return null;
            var lines = new List<string>();
            foreach (var raw in fp.Split('\n'))
            {
                string l = raw.Trim();
                if (l.Length == 0 || l.StartsWith("#") || l.StartsWith("OPTION") || l.StartsWith("CBUFFER") || l.StartsWith("ATTRIB") || l.StartsWith("TEMP")
                    || l.StartsWith("LONG") || l.StartsWith("SHORT") || l.StartsWith("OUTPUT") || l.StartsWith("!!")) continue;
                if (l.StartsWith("REP.S")) break;
                var parts = new List<string> { l.Split(' ')[0] };
                foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(l, @"buf\d+\[\d+\]")) parts.Add(m.Value);
                foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(l, @"\{[^}]*\}")) parts.Add(m.Value);
                lines.Add(parts[0] + " " + string.Join(" ", parts.Skip(1))); // "OP " when nothing follows, as hashed
            }
            using var md5 = System.Security.Cryptography.MD5.Create();
            string hash = BitConverter.ToString(md5.ComputeHash(System.Text.Encoding.UTF8.GetBytes(string.Join("\n", lines)))).Replace("-", "").ToLowerInvariant();
            return Programs.TryGetValue(hash, out var name) ? name : null;
        }

        static bool Possible(TimelineGroup group)
        {
            foreach (var c in group.Conditions)
            {
                if (c.Value == "None" || Runtime.Contains(c.Key)) continue;
                if (!Static.TryGetValue(c.Key, out var ok) || Array.IndexOf(ok, c.Value) < 0) return false;
            }
            return true;
        }

        static void Value(JsonWriter w, object v)
        {
            switch (v)
            {
                case int i: w.Value(i); break;
                case float f: w.Raw(N(f)); break;
                case bool b: w.Value(b); break;
                case string s: w.Value(s); break;
                case Vector3 x: w.BeginArray().Raw(N(x.X)).Raw(N(x.Y)).Raw(N(x.Z)).EndArray(); break;
                case Vector4 x: w.BeginArray().Raw(N(x.X)).Raw(N(x.Y)).Raw(N(x.Z)).Raw(N(x.W)).EndArray(); break; // (Z-A's colours: r, g, b, a)
                default: w.Null(); break;
            }
        }

        // Compact numbers: 4 decimals is plenty for effect parameters.
        static string N(float f) => float.IsNaN(f) || float.IsInfinity(f) ? "0" : Math.Round(f, 4).ToString("0.####", CultureInfo.InvariantCulture);

        static void Floats(JsonWriter w, string name, float[] v)
        {
            w.Name(name).BeginArray();
            foreach (var f in v) w.Raw(N(f));
            w.EndArray();
        }

        static void FloatsIf(JsonWriter w, string name, float[] v, float fallback)
        {
            if (v.Any(f => Math.Abs(f - fallback) > 1e-6f)) Floats(w, name, v);
        }

        static void Keys(JsonWriter w, string name, VfxbKey[] keys, int components)
        {
            if (keys == null || keys.Length == 0) return;
            w.Name(name).BeginArray(); // [time, x(, y, z)] per key
            foreach (var k in keys)
            {
                w.BeginArray().Raw(N(k.Time)).Raw(N(k.X));
                if (components > 1) w.Raw(N(k.Y)).Raw(N(k.Z));
                w.EndArray();
            }
            w.EndArray();
        }

        // The light an emitter's particles cast, from its CUDP block (2026-12-15, research over every move particle file: 1005
        // emitters carry the block, 241 with real settings: the 180 "light" emitters, invisible ones riding Torch Song's bird,
        // Flare Blitz's ball or Morning Sun, and 61 visible ones such as Ember's fireball or Draco Meteor's core; every other
        // block holds the neutral white, intensity 1, range 1 m). Floats: the colour at 8-10; the intensity at 45 and the range
        // (metres) at 82, each 8 keys of (value x3, time 0..1 of the particle's life), used while their times rise; float 117
        // the most particles lit at once (1 on the light emitters; 3, 5 or 10 on some others). Null when neutral (no light).
        // Read from the stored bytes, never rescaled. [inferred from the data: the colours match each move's type (Hydro Cannon
        // blue, Leaf Blade green, Torch Song orange), Morning Sun's intensity fades 0, 1.5, 1.5, 0 and Torch Song's flickers]
        internal static (float[] color, List<float[]> intensity, List<float[]> range, int max)? ParticleLight(byte[] block)
        {
            if (block == null || block.Length < 126 * 4) return null;
            float F(int i) => BitConverter.ToSingle(block, i * 4);
            var color = new[] { F(8), F(9), F(10) };
            List<float[]> Keys(int at)
            {
                var keys = new List<float[]>();
                float last = -1;
                for (int i = 0; i < 8; i++)
                {
                    float t = F(at + 4 * i + 3);
                    if (i > 0 && t <= last) break;
                    keys.Add(new[] { t, F(at + 4 * i) });
                    last = t;
                }
                return keys;
            }
            var intensity = Keys(45);
            var range = Keys(82);
            bool neutral = color[0] == 1 && color[1] == 1 && color[2] == 1
                && intensity.Count == 1 && intensity[0][1] == 1 && range.Count == 1 && range[0][1] == 1;
            if (neutral) return null;
            return (color, intensity, range, Math.Max(1, (int)F(117)));
        }

        internal static int Emitter(JsonWriter w, VfxbEmitter e, VfxbFile file, bool child)
        {
            int count = 1;
            w.BeginObject().Name("name").Value(e.Name);
            if (child)
            {
                // A child emitter emits from each of its parent's particles and may take over some of its state.
                w.Name("inherit").BeginObject().Name("velocity").Value(e.InheritVelocity).Name("scale").Value(e.InheritScale)
                    .Name("rotate").Value(e.InheritRotate).Name("color0").Value(e.InheritColor0).Name("color1").Value(e.InheritColor1)
                    .Name("alpha0").Value(e.InheritAlpha0).Name("alpha1").Value(e.InheritAlpha1)
                    .Name("velocityRate").Raw(N(e.InheritVelocityRate)).Name("scaleRate").Raw(N(e.InheritScaleRate)).EndObject();
                // On a child: whether its parent draws its own particles (Growl's "null" parents only spawn rings).
                if (!e.EnableEmitterParticle) w.Name("showParent").Value(false);
            }
            if (!e.Draw) w.Name("draw").Value(false); // only spawns its children
            // Emission (frames at 60 fps)
            w.Name("oneTime").Value(e.OneTime).Name("start").Value(e.EmitStart).Name("duration").Value(e.EmitDuration)
                .Name("rate").Raw(N(e.Rate)).Name("interval").Value(e.Interval);
            if (e.RateRandom != 0) w.Name("rateRandom").Raw(N(e.RateRandom));
            if (e.IntervalRandom != 0) w.Name("intervalRandom").Raw(N(e.IntervalRandom));
            w.Name("life").Value(e.Life);
            if (e.LifeRandom != 0) w.Name("lifeRandom").Value(e.LifeRandom);
            if (e.InfiniteLife) w.Name("infiniteLife").Value(true);
            w.Name("follow").Value(e.FollowType); // 0 all (SRT), 1 none (world), 2 translation only
            if (e.FadeOnEmitEnd) w.Name("fadeOnStop").Value(true);
            // Particle/Stop with Fade: emission stops (fadeOnStop) and, with these flags, alpha / scale go to 0 over
            // alphaFadeTime frames instead of the particles living out their life.
            if (e.AlphaFadeOnFade) w.Name("alphaFadeOnStop").Value(true);
            if (e.ScaleFadeOnFade) w.Name("scaleFadeOnStop").Value(true);
            if (e.AlphaFadeTime != 0) w.Name("alphaFadeTime").Value(e.AlphaFadeTime);
            if (e.AlphaFadeIn) w.Name("alphaFadeIn").Value(e.FadeInTime);
            if (e.ScaleFadeIn) w.Name("scaleFadeIn").Value(e.FadeInTime);
            // Emitter transform
            FloatsIf(w, "translate", e.Translate, 0); FloatsIf(w, "translateRandom", e.TranslateRandom, 0);
            FloatsIf(w, "rotate", e.Rotate, 0); FloatsIf(w, "rotateRandom", e.RotateRandom, 0);
            FloatsIf(w, "scale", e.Scale, 1);
            FloatsIf(w, "emitterColor0", e.EmitterColor0, 1); FloatsIf(w, "emitterColor1", e.EmitterColor1, 1);
            // Shape: 0 point, 1 circle, 2 circle (divided), 3 circle (filled), 4 sphere, 5 sphere (div), 6 sphere (div64),
            // 7 sphere (filled), 8 cylinder, 9 cylinder (filled), 10 box, 11 box (filled), 12 line, 13 line (div), 14 rectangle, 15 primitive
            w.Name("shape").Value(e.VolumeType);
            if (e.VolumeType != 0)
            {
                Floats(w, "radius", e.VolumeRadius);
                FloatsIf(w, "shapeScale", e.VolumeFormScale, 1);
                // Volume 15: particles are born on the vertices of a primitive (Surging Strikes' kick droplets on the
                // band's mesh). Written for Sword/Shield only: Scarlet/Violet's 124 such emitters keep emitting from a
                // point until the owner says otherwise (no SV move changes without an OK).
                if (Swsh && e.VolumeType == 15 && e.VolumePrimitiveId != ulong.MaxValue)
                    w.Name("shapePrimitive").Value(file.TryVolumePrimitive(e.VolumePrimitiveId, out var volume) ? volume.Name : e.VolumePrimitiveId.ToString("X16")) // (z86: a PRMA mesh is named by its id the same way)
                        .Name("shapePrimitiveOrder").Value(e.VolumePrimitiveEmitType);
                if (Math.Abs(e.SweepLongitude - 2 * Math.PI) > 1e-3) w.Name("sweep").Raw(N(e.SweepLongitude));
                if (e.SweepStart != 0) w.Name("sweepStart").Raw(N(e.SweepStart));
                if (e.CaliberRatio != 1) w.Name("caliber").Raw(N(e.CaliberRatio));
                if (e.VolumeType == 12 || e.VolumeType == 13) w.Name("lineLength").Raw(N(e.LineLength)).Name("lineCenter").Raw(N(e.LineCenter));
                if (e.CircleDivisions > 1) w.Name("divisions").Value(e.CircleDivisions);
                if (!Swsh && (e.VolumeType == 2 || e.VolumeType == 13)) // (z88)
                {
                    w.Name("divisionEmit").Value(e.VolumePrimitiveEmitType);
                    if (e.VolumeType == 13) w.Name("lineDivisions").Value(e.LineDivisions);
                    int divisionRandom = e.VolumeType == 13 ? e.LineDivisionRandom : e.CircleDivisionRandom;
                    if (divisionRandom != 0) w.Name("divisionRandom").Value(divisionRandom);
                }
                if (!Swsh && (e.VolumeType == 5 || e.VolumeType == 6)) w.Name("sphereDivIndex").Value(e.VolumeType == 5 ? e.SphereDivIndex : e.SphereDiv64Index); // (z85)
                if (Math.Abs(e.SweepLatitude - Math.PI) > 1e-3) w.Name("latitude").Raw(N(e.SweepLatitude));
                // Sword/Shield: what the game's own spawning reads (FxEmitterAnimator's game spawn): the cap's axis, the arc
                // type and a random sweep start.
                // (z82) Scarlet/Violet's spheres too (SvShapeArc): PokeSim's SV sphere shapes (SwshResearch.SvSphereShape) read
                // which of the two the record sweeps, the longitude or the latitude cap.
                if (Swsh || SvShapeArc) { w.Name("shapeAxis").Value(e.VolumeAxis).Name("arc").Value(e.ArcType); if (e.SweepRandomStart) w.Name("sweepRandomStart").Value(true); }
            }
            // Velocity (units per frame), gravity (per frame^2), air resistance (per-frame velocity multiplier)
            if (e.AllDirection != 0) w.Name("speed").Raw(N(e.AllDirection));
            if (e.DirectionalScale != 0) { w.Name("dirSpeed").Raw(N(e.DirectionalScale)); Floats(w, "direction", e.Direction); }
            if (e.DiffusionAngle != 0) w.Name("diffusion").Raw(N(e.DiffusionAngle));
            // Two more starting velocities (after the direction in the record): a speed away from the emitter's Y axis,
            // in its XZ plane, and a random one per axis. Surging Strikes' burst (ew818_impact / splahs_under: 0.25 up,
            // 0.25 out) fans its spikes out with the first; its droplets (dust: +-2.1, 2.1, 0.7) scatter with the second.
            // Written for Sword/Shield only for now (Scarlet/Violet's emitters carry them too: 0 here keeps its moves).
            // Emission by distance (the flag beside one-time; then unit, min, max, margin, particle limit): one particle for
            // every `unit` the emitter itself travels, a frame's travel held between min and max, instead of by time.
            // Surging Strikes' jab rings (ring_slide: unit 2 cm, max 3 cm a frame, sliding 70 cm in 3 frames) are the
            // four or five rings laid along that slide, not a loop of 5 every 2 frames. Sword/Shield only for now.
            // (z88) Scarlet/Violet's too [emulator: Flare Blitz's captured frames, S\w10\z88 in the wave-14 scratch]: the bullet's flame
            // rings "muzzle" (unit 0.12, min 0.01, max 0.05; rate 2, interval 0) are 2, 5, 7 and 8 at the set's frames 12, 26, 38 and
            // 48, one per 0.12 of a travel held to 0.05 a game frame, not 2 a frame; the charge streams' child flames "fire_tips"
            // (unit 0.02, max 0.1) are 4, 9, 14 ... 64 at their parent's ages 2, 4, 6 ... 26, five a game frame, and "core" (unit 0.05,
            // max 0.04) 0.8 a frame, each by its PARENT PARTICLE's travel. By time they were a tunnel of rings and thin streams.
            // (z88: Scarlet/Violet's emitters too; the default since GameData 61.)
            if (e.EmitByDistance) Floats(w, "emitByDistance", new[] { e.EmitDistance[0], e.EmitDistance[1], e.EmitDistance[2], e.EmitDistance[3] });
            // (2026-12-25) The size of such an emitter's particle pool: a birth beyond it takes the oldest one's place [Violet's frames of
            // Spicy Extract, limit 3: its big balls are gone at full size two or three game frames after their birth]. 100 is the default and
            // left out; 144 of 406 emitters by distance (212 of the files our effects come from) have their own, from 2 to 5000.
            if (e.EmitByDistance && e.EmitLimit != 100) w.Name("emitLimit").Value(e.EmitLimit);
            if (e.XZDiffusion != 0) w.Name("xzSpeed").Raw(N(e.XZDiffusion));
            if (!Swsh && e.RandomSeed != 0) w.Name("svSeed").Value((long)e.RandomSeed); // (z79: Scarlet/Violet's crown fields)
            // The emitter's fixed random seed (0 = a new one each play): two emitters with the same seed draw the same
            // randoms for their n-th particle. Surging Strikes' kick band (kiseki, translated program) and its white sweep
            // (slash, the combiner) both carry seed 1, one particle each: the same random turn about the band's length.
            if (Swsh && e.RandomSeed != 0) w.Name("randomSeed").Value((long)e.RandomSeed);
            if (Swsh) FloatsIf(w, "spread", e.Diffusion, 0);
            if (e.VelocityRandom != 0) w.Name("speedRandom").Raw(N(e.VelocityRandom));
            if (e.PositionRandom != 0) w.Name("positionRandom").Raw(N(e.PositionRandom));
            FloatsIf(w, "gravity", e.Gravity, 0);
            if (e.AirResistance != 1) w.Name("air").Raw(N(e.AirResistance));
            if (e.MomentumRandom != 0) w.Name("momentumRandom").Raw(N(e.MomentumRandom));
            if (e.EmitterVelocityInherit != 0) w.Name("emitterVelocity").Raw(N(e.EmitterVelocityInherit));
            // Drawing: billboard 0 camera, 1 plate XY, 2 plate XZ, 3 Y-directional, 4 directional polygon, 5 stripe,
            // 6 complex stripe, 7 primitive, 8 Y-billboard. Blend 0 alpha, 1 additive, 2 subtractive, 3 multiply, 4 screen.
            w.Name("billboard").Value(e.BillboardType).Name("pivot").Value(e.OffsetType).Name("blend").Value(e.BlendType);
            if (!e.DepthTest) w.Name("noDepthTest").Value(true);
            // Sword/Shield: blending off (the record's render state): drawn opaque, as the game's GPU capture shows Behemoth
            // Blade's smoke, rocks, platw and tunnel surface (bb-3, 2026-11-18).
            if (Swsh && !e.BlendEnabled) w.Name("blendOff").Value(true);
            if (e.DisplaySide != 0) w.Name("side").Value(e.DisplaySide);
            // Alpha test: the fragment programs discard pixels failing alpha <func> threshold, whatever the blend
            // (screen-blended bubbles are shaped only by it). func: GL order, 4 = greater.
            if (e.AlphaTest) w.Name("alphaTest").BeginArray().Value(e.AlphaFunc).Raw(N(e.AlphaThreshold)).EndArray();
            if (e.SortType != 0) w.Name("sort").Value(e.SortType);
            if (!Swsh) w.Name("drawPath").Value((long)e.DrawPath); // (z88, see "drawPath" above)
            // (z88, see "drawPath") the record's render state as Violet's draws have it: blending off (an opaque, alpha-tested draw:
            // Flare Blitz's fire rings and floor flames, Blood Moon's beam core) and the depth write (Chloroblast's smoke puffs)
            if (!Swsh && !e.BlendEnabled) w.Name("blendOff").Value(true);
            if (!Swsh && e.DepthWrite) w.Name("depthWrite").Value(true);
            if (SvRecordHeads && e.Record != null) w.Name("recHead").Value(Convert.ToBase64String(e.Record, 0, Math.Min(e.Record.Length, 0x2c0)));
            if (SvRecordHeads && e.Record != null && e.Record.Length >= 0x8c0) w.Name("recTail").Value(Convert.ToBase64String(e.Record, 0x700, e.Record.Length - 0x700));
            w.Name("colorCombiner").Value(e.ColorCombiner).Name("alphaCombiner").Value(e.AlphaCombiner);
            // Colour intensity: multiplies colour 0 and 1 (often far above 1: the game blooms them into white-hot light).
            if (e.ColorScale != 1) w.Name("colorScale").Raw(N(e.ColorScale));
            // The game's particle shader set: 0 the standard combiner, 1 SV's own, which compiles to the same combiner
            // unless its CSDP alpha gain is set ("slash": erosion, alpha gain, edge colour), 2 rare. CSDP = that
            // shader's per-emitter constants (alpha gain at 48, texture add at 52, edge colour + weight at 64..76,
            // found in its compiled fragment programs).
            w.Name("customShader").Value(e.CustomShaderIndex);
            // Programs of SV's own shader (custom 1) told apart by their compiled fragment program (not by CSDP, laid out
            // the same for all): "jewel" (the Terastal crystals: two normal-offset samples of texture 0 lerp texture 1 x a0
            // toward c0, times (texture 2 + a1); facing^P.x keeps the body, c1 x (1-facing)^P.y lights the edges; opaque)
            // and "sheen" (light flowing over them: texture 1 x lerp(c1, c0, texture 0.r), UVs pushed by texture 2 and a
            // camera fresnel). P = CSDP bytes 48..60.
            if ((e.CustomShaderIndex == 1 || e.CustomShaderIndex == 2 && !Swsh) && Program(file.FragmentProgram(e.ShaderIndex)) is string program) w.Name("program").Value(program);
            // The emitter's own compiled shader translated for Unity (SvShaderGen, only when asked for): the shader's key
            // and the record its programs read as their static uniform block (base64).
            // Sword/Shield: every emitter (2026-11-18). Its translated programs match the game's binaries bit for bit (the
            // emulator dumps, Docs/swsh-vfx-research.md section 9), so the program is the game's look and the combiner only an
            // approximation of it; stripes still fail here (their plugin inputs) and stay with the combiner.
            bool ownProgram = AllShaders || Swsh || (e.CustomShaderIndex == 1 && !Swsh) || (BeyondCombiner && ReadsShaderParameters(file, e)) || OwnProgram.Contains(e)
                || !Swsh && SvOwnProgram(file, e); // (z69)
            if (ownProgram && SvShaderGen.For(file, e) is string svShader)
            {
                w.Name("svShader").Value(svShader).Name("svRecord").Value(SvShaderGen.Record(e));
                // Sword/Shield: its vertex program moves the particle itself (velocity, air resistance, gravity over its age):
                // the engine hands it the particle's spawn values and lets it (FxSvParticles.GameMotion).
                if (Swsh && SvShaderGen.Moves(svShader)) w.Name("svMoves").Value(true);
                // Sword/Shield: its program outputs premultiplied colour (colour x alpha, alpha; custom shader 1's programs).
                if (Swsh && SvShaderGen.Premultiplies(svShader)) w.Name("svPremul").Value(true);
                // (2026-12-21) its program's texture roles, for the browser's fallback (Docs/browser-fallback-plan.md)
                if (SvShaderGen.Roles(svShader) is string roles && roles.Length > 0) w.Name("svRoles").Value(roles);
                // Its CSDP payload is the custom shader's reserved block (buffer 10: powers, edge colours... at 48 on).
                if (e.AttributeData.TryGetValue("CSDP", out var block))
                {
                    var raw = new byte[block.Length * 4];
                    Buffer.BlockCopy(block, 0, raw, 0, raw.Length);
                    w.Name("svCustom").Value(Convert.ToBase64String(raw));
                }
            }
            // Stripes (emitter plugins EP02 "stripe", EP03 "super stripe"): each particle draws a ribbon through its last
            // `history` frames of positions instead of its own quad (String Shot's threads, trails behind projectiles).
            // EP02 = 4 enums, a float, then the history length; EP03 = 6 enums, then the history length.
            // Sword/Shield: the stripe plugin's own floats, for its programs' block 9 (the alpha at the head and tail at 7 / 8;
            // FxSvStripes). EP02 = 4 enums, a float, the history length, then the alphas.
            if (Swsh && e.AttributeData.TryGetValue("EP02", out var plugin)) Floats(w, "stripePlugin", plugin);
            if (e.AttributeData.TryGetValue("EP02", out var ep02) && ep02.Length > 5) w.Name("stripe").BeginArray().Value(2).Raw(N(ep02[5])).EndArray();
            else if (e.AttributeData.TryGetValue("EP03", out var ep03) && ep03.Length > 6) w.Name("stripe").BeginArray().Value(3).Raw(N(ep03[6])).EndArray();
            // EP04: drawn in front of the camera (Blizzard's white-out, Tera Blast's screen fire): distance = -float 10.
            if (e.AttributeData.TryGetValue("EP04", out var ep04) && ep04.Length > 10) w.Name("camera").Raw(N(Math.Abs(ep04[10])));
            // Sword/Shield's custom action 1 (CADP, wave 6; research6 [code 0x9467580 -> 0x9dd80b0 / 0x9dd85e0, emulated]): word 0
            // bit 0 = the emitter's local rotation applied in the camera's world frame every frame (Behemoth Blade's 76-106 beams in
            // the screen plane), bit 1 = the set turned about y to point its +Z at the eye; 4 = nothing.
            if (Swsh && e.AttributeData.TryGetValue("CADP", out var cadp) && cadp.Length > 0)
            {
                int action = BitConverter.SingleToInt32Bits(cadp[0]) & 3;
                if (action != 0) w.Name("swshCustomAction").Value(action);
            }
            // FSPN (spin field): particles turn around the emitter's axis (int at 4: 0 X, 1 Y, 2 Z) at radians per frame (0)
            // and drift outward per frame (8); keyed curves follow (count at 24 and 172, then { x, y, z, time } keys), not
            // used yet. Confusion's chicks: 0.026 rad/frame around Y.
            if (e.AttributeData.TryGetValue("FSPN", out var fspn) && fspn.Length >= 3 && (fspn[0] != 0 || fspn[2] != 0))
                w.Name("spinField").BeginArray().Raw(N(fspn[0])).Value(BitConverter.SingleToInt32Bits(fspn[1])).Raw(N(fspn[2])).EndArray();
            // Sword/Shield's FCOV (convergence field): each frame the particle moves its ratio of the way to a point. Int at 0
            // the point's kind (0: one in the emitter's frame), floats 4-12 the point (metres here), 16 the ratio, int 20 "the
            // ratio by a curve over the life" (keys from 32; not carried: Behemoth Blade's gogogo debris only, which keeps
            // Unity's motion for its spin field). Behemoth Blade's charge streaks (ew781_sword01 kona: 0.13, at the origin).
            if (e.AttributeData.TryGetValue("FCOV", out var fcov) && fcov.Length >= 5)
                w.Name("convergenceField").BeginArray().Value(BitConverter.SingleToInt32Bits(fcov[0])).Raw(N(fcov[1])).Raw(N(fcov[2])).Raw(N(fcov[3])).Raw(N(fcov[4])).EndArray();
            // (z85) its ratio by a curve over the life (int at +20 on; +32 key count; keys from +40 { ratio, y, z, time }, time = age / the
            // record's life): Chloroblast's line_fly 0 -> 0.01 at 43 % -> 0.02 at 70 % -> 0.06, so its streaks fly in slowly, then faster.
            if (!Swsh && e.AttributeData.TryGetValue("FCOV", out var fcovc) && fcovc.Length >= 10 && BitConverter.SingleToInt32Bits(fcovc[5]) != 0)
            {
                int keys = Math.Min(BitConverter.SingleToInt32Bits(fcovc[8]), (fcovc.Length - 10) / 4);
                if (keys > 0)
                {
                    w.Name("convergenceCurve").BeginArray();
                    for (int k = 0; k < keys; k++) w.BeginArray().Raw(N(fcovc[10 + 4 * k + 3])).Raw(N(fcovc[10 + 4 * k])).EndArray();
                    w.EndArray();
                }
            }
            // Sword/Shield's field blocks as stored (base64 of the raw words, centimetres where they are lengths): the runtime
            // runs them as the game's CPU particle step does (FxGameSpawn.Fields, main 0x9de7630; 2026-11-18 wave 3). FCSF is
            // a game callback (no data the step reads), kept for the record.
            if (Swsh)
            {
                bool any = false;
                foreach (var magic in SwshFieldBlocks)
                    if (e.AttributeRaw.TryGetValue(magic, out var raw) && raw.Length > 0)
                    {
                        if (!any) { w.Name("swshFields").BeginObject(); any = true; }
                        w.Name(magic).Value(Convert.ToBase64String(raw));
                    }
                if (any) w.EndObject();
            }
            if (e.AttributeData.TryGetValue("CSDP", out var csdp) && csdp.Length >= 20)
                w.Name("csdp").BeginArray().Raw(N(csdp[12])).Raw(N(csdp[13])).Raw(N(csdp[16])).Raw(N(csdp[17])).Raw(N(csdp[18])).Raw(N(csdp[19]))
                    .Raw(N(csdp[14])).Raw(N(csdp[15])).EndArray(); // then 56, 60: shader set 2's lit-texture weight and its offset
            if (e.ParamKeys != null && e.ParamKeys.Length > 0)
                w.Name("param").BeginArray().Raw(N(e.ParamKeys[0].X)).Raw(N(e.ParamKeys[0].Y)).Raw(N(e.ParamKeys[0].Z)).EndArray();
            if (e.ShaderType != 0) w.Name("shaderType").Value(e.ShaderType);
            // (z54) Sphere-mapped texture coordinates (read from the compiled vertex programs: the vertex normal turned into view
            // space, reflected, uv = r.xy / (2 |r + (0, 0, 1)|) + 0.5): the colour texture is an environment picture over the
            // mesh, not laid on its UVs. Glaciate's ice (ice_mawari / ice_mannnaka: pale crystals with dark facets in Violet; laid
            // on the mesh UVs they drew dark blue). The slot: texture 1 when there are two or more (the programs read: Glaciate's
            // ice_mawari under shader type 2, Glacial Lance's loop_l_240 under type 0), else texture 0.
            // (2026-12-14, owner: "the clouds look like square textures") The slot is read off the programs where they say: the
            // vertex program's output the sphere result goes to (result.attrib[k] = r + 0.5), and the fragment program's sampler
            // that reads that input (its handle's offset in the texture block / 8). Thunder's cloud_center (shader type 2, three
            // textures) sphere-maps texture 2, its colour; the guess "texture 1" laid its smoke mask by the sphere map, which on
            // a plane facing the camera is one point of the mask: square clouds wherever the combiner draws them (the browser).
            if (MovesAndBattle && !Swsh && SphereMapped(file.VertexProgram(e.ShaderIndex)))
                w.Name("sphereUv").Value(SphereSlot(file.VertexProgram(e.ShaderIndex), file.FragmentProgram(e.ShaderIndex)) ?? (e.Samplers.Count(s => s.Used) >= 2 ? 1 : 0));
            // Shader type 2 distorts texture 1 by texture 0 (strength per u, v; times the param curve's X).
            // Blend 5 refracts the scene behind by texture 0 with the same strengths (compiled fragment programs).
            if (e.ShaderType == 2 || e.BlendType == 5) w.Name("distortion").BeginArray().Raw(N(e.DistortionStrength[0])).Raw(N(e.DistortionStrength[1])).EndArray();
            if (e.SoftParticle) w.Name("soft").Value(true);
            // (z69) The camera offset (EmitterStatic 216, metres in Scarlet/Violet): every particle program adds it to the view-space
            // depth before projecting (toward the eye); PokeSim's combiner reads it from here (the translated programs from the
            // record).
            if (!Swsh && MovesAndBattle && e.Record != null && e.Record.Length >= 220 && BitConverter.ToSingle(e.Record, 216) is float cameraOffset && cameraOffset != 0 && !float.IsNaN(cameraOffset))
                w.Name("cameraOffset").Raw(N(cameraOffset));
            // (z79: Scarlet/Violet's crown fields) the record's centre offset (x, y at EmitterStatic 208 / 212, beside the camera offset at 216)
            if (!Swsh && e.Record != null && e.Record.Length >= 216 && BitConverter.ToSingle(e.Record, 208) is float cx && BitConverter.ToSingle(e.Record, 212) is float cy
                && (cx != 0 || cy != 0) && !float.IsNaN(cx) && !float.IsNaN(cy))
                w.Name("recordCentre").BeginArray().Raw(N(cx)).Raw(N(cy)).EndArray();
            if (RawAlphaAdd) w.Name("rawAdd").Value(true);
            // Fresnel alpha (colour block flag, after soft): the compiled fragment programs multiply alpha by
            // smoothstep(sat((|N.V| - near) / (far - near))), near / far at EmitterStatic +1480 / +1484 (static tail 2, 3).
            // Bite's "_fre" jaws (near 1, far 0): clear where they face the camera, solid at their outline.
            if (e.FresnelAlpha && e.StaticTail != null && e.StaticTail.Length >= 4)
                w.Name("fresnel").BeginArray().Raw(N(e.StaticTail[2])).Raw(N(e.StaticTail[3])).EndArray();
            // Primitive meshes by model name (shapes in primitives.json).
            if (e.PrimitiveId != ulong.MaxValue)
                w.Name("primitive").Value(file.Primitives.TryGetValue(e.PrimitiveId, out var prim) ? prim.Name : e.PrimitiveId.ToString("X16"));
            if (e.Texture1ColorBlend != 0 || e.Texture2ColorBlend != 0 || e.Texture1AlphaBlend != 0 || e.Texture2AlphaBlend != 0)
                w.Name("textureBlend").BeginArray().Value(e.Texture1ColorBlend).Value(e.Texture2ColorBlend).Value(e.Texture1AlphaBlend).Value(e.Texture2AlphaBlend).EndArray();
            // What each texture slot feeds the combiner (from the compiled programs): colour 0 rgb, 1 one, 2 1 - rgb,
            // 3 alpha, 4 1 - alpha; alpha 0 alpha, 1 red, 2 one, 3 1 - alpha, 4 1 - red.
            if (e.TextureColorInput.Any(v => v != 0) || e.TextureAlphaInput.Any(v => v != 0))
            {
                w.Name("textureInput").BeginArray();
                foreach (var v in e.TextureColorInput) w.Value(v);
                foreach (var v in e.TextureAlphaInput) w.Value(v);
                w.EndArray();
            }
            w.Name("textures").BeginArray();
            for (int i = 0; i < 3; i++)
            {
                var s = e.Samplers[i];
                if (!s.Used) continue;
                w.BeginObject().Name("slot").Value(i)
                    .Name("name").Value(file.TextureNames.TryGetValue(s.TextureId, out var n) ? n : s.TextureId.ToString("X16"))
                    .Name("wrap").BeginArray().Value(s.WrapU).Value(s.WrapV).EndArray();
                var p = e.Patterns[i];
                var sc = e.Scrolls[i];
                var anim = e.TextureAnims[i];
                if (sc.UVDivisions[0] > 1 || sc.UVDivisions[1] > 1) Floats(w, "divisions", sc.UVDivisions);
                if (anim.PatternType != 0)
                {
                    w.Name("pattern").Value(anim.PatternType).Name("patternCount").Raw(N(p.Count)).Name("patternFrames").Raw(N(p.Frequency));
                    // (Sword/Shield: a life-fit flipbook with more frames than cells holds its last cell instead of starting
                    // over: Pyro Ball's fire003, 8 cells of a flame burning out over 12 frames, re-lit its densest cells for
                    // each puff's last third, a stream of red puffs the game doesn't show.)
                    if (RawAlphaAdd && anim.PatternType == 1 && p.Count > Math.Max(1, sc.UVDivisions[0]) * Math.Max(1, sc.UVDivisions[1])) w.Name("patternHold").Value(true);
                    if (p.CountRandom != 0) w.Name("patternRandom").Raw(N(p.CountRandom));
                    if (anim.PatternType == 3 || anim.PatternType == 4)
                    {
                        w.Name("patternTable").BeginArray();
                        for (int k = 0; k < Math.Max(1, (int)p.Count) && k < 32; k++) w.Value(p.Table[k]);
                        w.EndArray();
                    }
                }
                if (anim.Repeat != 0) w.Name("repeat").Value(anim.Repeat);
                // (2026-12-24: 955 textures of 462 emitters, a third of them Tera Blast's: a disc's rays came out as upright bars without it)
                if (!Swsh && anim.UvSet != 0) w.Name("uvSet").Value(anim.UvSet);
                // The texture's UV animation switches (scroll, rotate, scale): with any of them on, the game compiles
                // the emitter's shader with the full UV transform and uses every value (Whirlwind's windroll scrolls
                // with only "scale" on); with all three off it compiles the static path (the plain quad corner times
                // the repeat) and the scroll / rotation / scale values are never used (Grassy Terrain's circles carry
                // a scroll and rotation random they don't show).
                bool animated = anim.Scroll || anim.Rotate || anim.Scale;
                // (z88) Scarlet/Violet: each switch on its own. Violet's own static blocks (the emitter block of every captured draw
                // against its file record: 145 emitters x 3 slots of seven moves, S\w10\z88\uvblock.py in the wave-14 scratch) hold
                // the neutral value for a feature that is off, whatever the other two are: scroll add / value / random 0, rotation
                // add / value / random 0, scale add / random 0 and the scale 1 x 1; no exception in 435 slot blocks. So the program
                // does use every value it is handed (above), but the game's runtime hands it the file's value only for a feature
                // that is on: Chloroblast's beam_aura streak textures (scroll and scale on, rotate off) are not turned by their
                // 90 degrees, Blood Moon's glows (all off) not squashed to 0.48. SV_UV_FEATURES=0 = the rule above, as before.
                if (!Swsh && SvUvFeatures)
                {
                    if (anim.Scale)
                    {
                        FloatsIf(w, "uvScale", sc.Scale, 1);
                        FloatsIf(w, "uvScaleAdd", sc.ScaleAdd, 0);
                        FloatsIf(w, "uvScaleRandom", sc.ScaleRandom, 0);
                    }
                    if (anim.Scroll)
                    {
                        FloatsIf(w, "scrollAdd", sc.ScrollAdd, 0);
                        FloatsIf(w, "scroll", sc.Scroll, 0);
                        FloatsIf(w, "scrollRandom", sc.ScrollRandom, 0);
                    }
                    if (anim.Rotate && (sc.RotationAdd != 0 || sc.Rotation != 0 || sc.RotationRandom != 0))
                        w.Name("uvRotateAdd").Raw(N(sc.RotationAdd)).Name("uvRotate").Raw(N(sc.Rotation)).Name("uvRotateRandom").Raw(N(sc.RotationRandom));
                    animated = false; // (written above)
                }
                else FloatsIf(w, "uvScale", sc.Scale, 1);
                if (animated)
                {
                    FloatsIf(w, "uvScaleAdd", sc.ScaleAdd, 0);
                    FloatsIf(w, "uvScaleRandom", sc.ScaleRandom, 0);
                    FloatsIf(w, "scrollAdd", sc.ScrollAdd, 0);
                    FloatsIf(w, "scroll", sc.Scroll, 0);
                    FloatsIf(w, "scrollRandom", sc.ScrollRandom, 0);
                    if (sc.RotationAdd != 0 || sc.Rotation != 0 || sc.RotationRandom != 0)
                        w.Name("uvRotateAdd").Raw(N(sc.RotationAdd)).Name("uvRotate").Raw(N(sc.Rotation)).Name("uvRotateRandom").Raw(N(sc.RotationRandom));
                }
                if (anim.InvertRandomU || anim.InvertRandomV) w.Name("flipRandom").BeginArray().Value(anim.InvertRandomU).Value(anim.InvertRandomV).EndArray();
                w.EndObject();
            }
            w.EndArray();
            // Per-particle colour, alpha and scale: 0 constant, 1 random, 2 animated 8-key ("keys": [time 0..1 of life, x, y, z])
            w.Name("color0Type").Value(e.Color0Type); Floats(w, "color0", e.Color0); Keys(w, "color0Keys", e.Color0Keys, 3);
            w.Name("alpha0Type").Value(e.Alpha0Type).Name("alpha0").Raw(N(e.Alpha0)); Keys(w, "alpha0Keys", e.Alpha0Keys, 1);
            w.Name("color1Type").Value(e.Color1Type); Floats(w, "color1", e.Color1); Keys(w, "color1Keys", e.Color1Keys, 3);
            w.Name("alpha1Type").Value(e.Alpha1Type).Name("alpha1").Raw(N(e.Alpha1)); Keys(w, "alpha1Keys", e.Alpha1Keys, 1);
            Floats(w, "size", e.ParticleScale); FloatsIf(w, "sizeRandom", e.ParticleScaleRandom, 0); Keys(w, "sizeKeys", e.ScaleKeys, 3);
            // Rotation in radians (per frame for "spin")
            w.Name("rotationType").Value(e.RotationType);
            // (z88, see "drawPath") the axes the particle turns about (ParticleData +8..+10; left out = all three, as before)
            if (!Swsh && !(e.RotateAxis[0] && e.RotateAxis[1] && e.RotateAxis[2]))
                w.Name("rotateAxes").BeginArray().Value(e.RotateAxis[0]).Value(e.RotateAxis[1]).Value(e.RotateAxis[2]).EndArray();
            if (!Swsh && SvRecordHeads && (e.RotateDirRandom[0] || e.RotateDirRandom[1] || e.RotateDirRandom[2]))
                w.Name("rotateDirRandom").BeginArray().Value(e.RotateDirRandom[0]).Value(e.RotateDirRandom[1]).Value(e.RotateDirRandom[2]).EndArray();
            FloatsIf(w, "rotation", e.RotateInit, 0); FloatsIf(w, "rotationRandom", e.RotateInitRandom, 0);
            FloatsIf(w, "spin", e.RotateAdd, 0); FloatsIf(w, "spinRandom", e.RotateAddRandom, 0);
            if (e.RotateResistance != 1 && e.RotateResistance != 0) w.Name("spinResistance").Raw(N(e.RotateResistance));
            // (2026-12-15, effect lights) The particles' light, when the artist set one (ParticleLight).
            if (!Swsh && e.AttributeRaw.TryGetValue("CUDP", out var cudp) && ParticleLight(cudp) is var light && light.HasValue)
            {
                var (color, intensity, range, max) = light.Value;
                w.Name("light").BeginObject();
                Floats(w, "color", color);
                w.Name("intensity").BeginArray();
                foreach (var k in intensity) w.BeginArray().Raw(N(k[0])).Raw(N(k[1])).EndArray();
                w.EndArray().Name("range").BeginArray();
                foreach (var k in range) w.BeginArray().Raw(N(k[0])).Raw(N(k[1])).EndArray();
                w.EndArray().Name("max").Value(max).EndObject();
            }
            if (e.Animations.Count > 0)
            {
                // Emitter animations over the emitter's life: EASL scale, EATR translation, EARO? rotation, EAES emitter
                // shape scale, EAER emission rate, EAET particle life... (keys: [frame, x, y, z]).
                w.Name("emitterAnimations").BeginObject();
                foreach (var a in e.Animations.Where(a => a.Value.Enabled))
                {
                    w.Name(a.Key).BeginObject().Name("loop").Value(a.Value.Loop);
                    if (Swsh && a.Value.RandomStart) w.Name("randomStart").Value(true); // (Sword/Shield only, wave 1 2026-11-18: Scarlet/Violet's output unchanged)
                    Keys(w, "keys", a.Value.Keys, 3);
                    w.EndObject();
                }
                w.EndObject();
            }
            if (e.Children.Count > 0)
            {
                w.Name("children").BeginArray();
                foreach (var c in e.Children) count += Emitter(w, c, file, child: true);
                w.EndArray();
            }
            w.EndObject();
            return count;
        }
    }
}
