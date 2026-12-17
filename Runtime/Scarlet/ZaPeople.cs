using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text.RegularExpressions;
using PokeModelExporter.Export;
using PokeModelExporter.Model;
using PokeModelExporter.Sword;

namespace PokeModelExporter.Scarlet
{
    // Legends Z-A's people (owner 2026-11-30: "convert them all the human models and map them here ... remember we got map
    // the eyes / mouth uv animation for expression too"; "ensure they port with their motions"; Z-A after Scarlet/Violet,
    // Sword/Shield and Ultra Sun/Moon), for PokeSim's trainer bodies. Trinity files like Scarlet/Violet's (TrinityModelReader):
    //   ik_chara/model_uq/<folder>/<id>.trmdl     the named characters (tr0003_00 the hotel's manager ... tr1001_01), whole models
    //   ik_chara/model_cc_ir/<folder>/<id>.trmdl  the rivals (tr0001_00, tr0002_00) and two more (tr0030_00, tr0031_00), whole too
    //   ik_chara/model_cc_base/<body>/<body>_base.trmdl   the people's bodies (bu the child, dm, em, fm, gm, rv the rivals'): a
    //                                             skeleton alone (no mesh: the dress, face and hair parts of model_cc_vr hang on it)
    // One rig for all: Scarlet/Violet's own bone names (waist, spine_01-03, neck, head, left_arm_01 ...; hips the pelvis, the
    // legs' parent) with "look" between the neck and the head, 78 bones, plus the face's bones (eyebrows a-c, upper / lower
    // eyelids a-c, cheeks, upper / lower jaw, lips, teeth), roll / sub helpers, hair, cloth. It RESTS IN AN A-POSE (the upper
    // arms 48 degrees under the shoulders, the fingers curled, the legs leaning back 4 degrees), where Scarlet/Violet's rests
    // in a T: Mecanim reads muscles against the pose its avatar is built in, so the exported skeletons stand in a T-pose
    // (TPose) and the meshes keep the bind the game made them in (ModelData.BindWorld).
    // Faces: no blend shapes. Every clip keys the face's bones and the eyes' UVs (the eye materials' UVScaleOffset: the iris
    // texture slid by its offset and scaled about UVCenter0: a blink squashes the iris down, a fright shrinks it).
    // Motions: a named character's clips are whole (ik_chara/motion_uq/<folder>/<id>_<number>_<part>.tranm, .tracm for the
    // eyes); a rival's body clips are the rivals' body's (ik_chara/motion_cc_base/rv/tr0001_00_rival_f/tr0001_00_...) and
    // its face, hair and cloth its own (ik_chara/motion_cc_ir/<folder>/<id>_...: the same clip names); the people's ten
    // sets are bodies alone (ik_chara/motion_cc_base/<body>/cc00NN_<kind>/cc00NN_00_...). The battle's clips: battlewait01
    // (start / loop / end), btl01_idle01, ballthrow01, order01, advent01 (and the rivals' advent02), lose01 (lose02), the
    // Mega Evolution's mg_transform02 (start / loop / end / end_loop), ballreturn01 (07460-07462: the stance's first frame
    // with one arm moving), and the blink eyeblink01.
    // ExportBody: the model as a GLB (meshes, skin, textures baked like a Legends Z-A Pokemon's: SvMaterialBaker's IkCharacter
    // layers; the eyes baked whole, iris and highlight, at the iris map's size, their rest UV transform in the material's
    // extras floats "FaceSTx/y/z/w" as Sword/Shield's people have it). ExportSet: the skeleton alone with the battle clips
    // under Scarlet/Violet's part names (Parts), plus per clip the bones it moves (Moving) and the other channels at 30 fps
    // (Channels: "uv:<material>@u/@v" the eyes' _ST offset and "@su/@sv" its scale, "vis:<mesh>", and the plain face
    // "eye_l/eye_r:eye_close", "mouth:mouth_a" for an avatar wearing the set): the shape PokeSim converts Sword/Shield's sets
    // from (SwshPeople.Set).
    public static class ZaPeople
    {
        // The output's version (PokeSim's ZaTrainerBodies / TrainerMotions stamps): bump when either export changes.
        // 3 (zfx1): the eyes' UV slide subtracted, as the game's program does (their gaze was mirrored: up for down, right
        // for left); the eyes' lid-shadow map (EyelidShadowMaskMap) and iris depth (ParallaxMap) shipped, their highlight
        // no longer baked into the iris but its own map at its own UV slide (UVScaleOffset1 about UVCenter1: "#h" channels).
        // 4 (grs1): the props the person's visoff01_loop clip hides (Grisham's teapot and cup) hidden at rest (HideProps).
        // 5 (zab2): the trainer classes' presets assembled from their parts (ZaPresets: "ik_chara/sav_cc_vr/<template>/
        // <template>_raNN.ccdata"), their sets with the parts' own halves (the dress's cloth bones, the face's blink).
        public const int Version = 5;

        public const string RivalBody = "ik_chara/motion_cc_base/rv/tr0001_00_rival_f", RivalPrefix = "tr0001_00";

        // Where a set's clips are.
        public sealed class Source
        {
            public string Model;                    // the skeleton they are sampled on (the person's own model, or a body's)
            public string Folder, Prefix;           // <Folder>/<Prefix>_<number>_<part>.tranm
            public string OtherFolder, OtherPrefix; // a rival's own half (face, hair, cloth and the eyes' .tracm), or null
            public string Name;                     // the clips' prefix in the output ("tr0021_00")

            // This set's clips on another model's skeleton, with that model's own folder for what the set lacks (its blink):
            // a person without battle clips wearing a people's set, or its other outfit's (PokeSim's ZaTrainerTable.Wears).
            // A preset (ZaPresets) adds its parts' halves when its clips are read (ReadClips: the recipe names them).
            public Source WornBy(string modelPath)
            {
                if (ZaPresets.IsPreset(modelPath))
                    return new Source { Model = modelPath, Folder = Folder, Prefix = Prefix, OtherFolder = OtherFolder, OtherPrefix = OtherPrefix, Name = ZaPresets.IdOf(modelPath) };
                var own = SourceFor(modelPath);
                if (own == null) return null;
                bool rival = own.OtherFolder != null;
                return new Source { Model = modelPath, Folder = Folder, Prefix = Prefix, OtherFolder = rival ? own.OtherFolder : own.Folder, OtherPrefix = own.Name, Name = own.Name };
            }
        }

        // A model's own set: a named character's folder, a rival's two halves. (Whether it has battle clips: HasBattleSet.)
        public static Source SourceFor(string modelPath)
        {
            var m = Regex.Match(modelPath ?? "", @"^ik_chara/model_(uq|cc_ir)/([a-z0-9_]+)/(tr\d{4}_\d{2})\.trmdl$");
            if (!m.Success) return null;
            string folder = m.Groups[2].Value, id = m.Groups[3].Value;
            if (m.Groups[1].Value == "uq") return new Source { Model = modelPath, Folder = "ik_chara/motion_uq/" + folder, Prefix = id, Name = id };
            return new Source { Model = modelPath, Folder = RivalBody, Prefix = RivalPrefix, OtherFolder = "ik_chara/motion_cc_ir/" + folder, OtherPrefix = id, Name = id };
        }

        // One of the people's sets ("cc0003_adl_m") on its body's skeleton.
        static readonly (string set, string folder, string body)[] People =
        {
            ("cc0001_kid_m", "bu", "bu"), ("cc0002_kid_f", "bu", "bu"), ("cc0003_adl_m", "dm", "dm"), ("cc0004_adl_f", "df", "dm"),
            ("cc0005_cla_m", "dm", "dm"), ("cc0006_cla_f", "df", "dm"), ("cc0007_tal_m", "gm", "gm"), ("cc0008_tal_f", "gf", "gm"),
            ("cc0009_fat_m", "em", "em"), ("cc0010_msl_m", "fm", "fm"),
        };
        public static IEnumerable<string> PeopleSets => People.Select(p => p.set);

        public static Source PeopleSource(string set)
        {
            foreach (var (name, folder, body) in People)
                if (name == set)
                    return new Source
                    {
                        Model = $"ik_chara/model_cc_base/{body}/{body}_base.trmdl", Folder = $"ik_chara/motion_cc_base/{folder}/{set}",
                        Prefix = set.Substring(0, 6) + "_00", Name = set.Substring(0, 6) + "_00",
                    };
            return null;
        }

        // The game's battle clip -> the part PokeSim's trainer code asks for (Scarlet/Violet's names; TrainerMotions.Part).
        // The Mega Evolution's pose keeps its own name. damage01 (a hit taken on the street) has no place in a battle here.
        public static readonly (string clip, string part)[] Parts =
        {
            ("01000_battlewait01_start", "battlewait01_start"), ("01001_battlewait01_loop", "battlewait01_loop"), ("01002_battlewait01_end", "battlewait01_end"),
            ("01011_btl01_idle01", "battle_idle01"), ("01020_ballthrow01", "ballthrow01"), ("01030_order01", "order01"),
            ("01053_mg_transform02_start", "mg_transform02_start"), ("01054_mg_transform02_loop", "mg_transform02_loop"),
            ("01055_mg_transform02_end", "mg_transform02_end"), ("01056_mg_transform02_end_loop", "mg_transform02_end_loop"),
            ("01060_advent01_start", "advent01_start"), ("01061_advent01_loop", "advent01_loop"), ("01062_advent01_end", "advent01_end"),
            ("01063_advent02_start", "advent02_start"), ("01064_advent02_loop", "advent02_loop"), ("01065_advent02_end", "advent02_end"),
            ("01080_lose01_start", "lose01_start"), ("01081_lose01_loop", "lose01_loop"), ("01082_lose01_end", "lose01_end"),
            ("01083_lose02_start", "lose02_start"), ("01084_lose02_loop", "lose02_loop"), ("01085_lose02_end", "lose02_end"),
            ("07460_ballreturn01_start", "ballreturn01_start"), ("07461_ballreturn01_loop", "ballreturn01_loop"), ("07462_ballreturn01_end", "ballreturn01_end"),
            ("08000_eyeblink01", "eye_close01"),
        };

        // (faces2 2026-12-17) The face library every person's folder holds, the same ids meaning the same on every body: the
        // whole faces face01-11 and the mouth layers face12-18 (held loops), the talking loops mouth01-04 (as talk01-04_loop:
        // speak01_loop is the people's talking gesture a set is asked for). eye01-11 are left out: the same files as face01-11.
        // In the set only (ExportSet): the body (ExportBody's scale helpers) is made from the battle clips as before.
        public static readonly (string clip, string part)[] FaceParts =
        {
            ("08201_face01", "face01_loop"), ("08202_face02", "face02_loop"), ("08203_face03", "face03_loop"), ("08204_face04", "face04_loop"),
            ("08205_face05", "face05_loop"), ("08206_face06", "face06_loop"), ("08207_face07", "face07_loop"), ("08208_face08", "face08_loop"),
            ("08209_face09", "face09_loop"), ("08210_face10", "face10_loop"), ("08211_face11", "face11_loop"), ("08212_face12", "face12_loop"),
            ("08213_face13", "face13_loop"), ("08214_face14", "face14_loop"), ("08215_face15", "face15_loop"), ("08216_face16", "face16_loop"),
            ("08217_face17", "face17_loop"), ("08218_face18", "face18_loop"),
            ("08101_mouth01", "talk01_loop"), ("08102_mouth02", "talk02_loop"), ("08103_mouth03", "talk03_loop"), ("08104_mouth04", "talk04_loop"),
        };

        // The set's own version (PokeSim's set stamp only, not the bodies'): bump when ExportSet's output changes and ExportBody's
        // doesn't. 1 (faces2): the face loops and talking loops kept.
        public const int SetVersion = 1;

        const string Stance = "01001_battlewait01_loop";

        public static bool HasBattleSet(Func<string, byte[]> readArchive, Source source) =>
            source != null && readArchive($"{source.Folder}/{source.Prefix}_{Stance}.tranm") != null
            && (source.OtherFolder == null || readArchive($"{source.OtherFolder}/{source.OtherPrefix}_{Stance}.tranm") != null);

        static Func<string, byte[]> Folder(Func<string, byte[]> readArchive, string modelPath, out string file)
        {
            int slash = modelPath.LastIndexOf('/');
            string folder = modelPath.Substring(0, slash + 1);
            file = modelPath.Substring(slash + 1);
            return f => readArchive(folder + f);
        }

        // ---- The body ----

        // The person's model as a GLB (null when the game has none there). set: its own battle set, when it has one (the
        // helper nodes the clips' scales need, the same as the set's skeleton gets).
        public static SwshPeople.Body ExportBody(Func<string, byte[]> readArchive, string modelPath, Source set = null)
        {
            var result = new SwshPeople.Body();
            ModelData model;
            Func<string, byte[]> read;
            if (ZaPresets.IsPreset(modelPath))
            {
                // (a trainer class's preset: its parts on its body, the colour preset in the materials' Ints; textures by
                // archive path)
                model = ZaPresets.Assemble(readArchive, modelPath, result.Notes);
                if (model == null) return null;
                read = readArchive;
                try { ColorTables(model, read, m => m.Ints, result.Notes); }
                catch (Exception e) { result.Notes.Add("colour tables: " + e.Message); }
            }
            else
            {
                read = Folder(readArchive, modelPath, out string file);
                if (read(file) == null) return null;
                model = TrinityModelReader.Read(file, read);
                try { TrinityModelReader.ReadIntParameters(file, read, model, uvIndices: true); }
                catch (Exception) { }
                try { ColorTables(file, read, model, result.Notes); }
                catch (Exception e) { result.Notes.Add("colour tables: " + e.Message); }
            }
            if (set != null) model.Animations.AddRange(ReadClips(readArchive, set, model, result.Notes).Select(c => c.Clip));
            HideProps(readArchive, modelPath, model, result.Notes);
            ScaleCompensation.Apply(model);
            model.Animations.Clear();
            model.BindWorld = GlbWriter.WorldMatrices(model); // (the game's A-pose: what the meshes are bound in)
            TPose(model);
            var eyes = EyeMaterials(model);
            var baked = SvMaterialBaker.Bake(model, read, engineMaps: true, baseSize: true, highlightMaps: false, baseColor: true, eyelidShadows: true);
            foreach (var m in eyes)
            {
                var st = ST(m, Rest(m));
                m.Floats["FaceSTx"] = st.X; m.Floats["FaceSTy"] = st.Y; m.Floats["FaceSTz"] = st.Z; m.Floats["FaceSTw"] = st.W;
                // (zfx1) the highlight's own rest transform (UVScaleOffset1 about UVCenter1)
                var hst = ST(m, RestHighlight(m), "UVCenter1");
                m.Floats["FaceHSTx"] = hst.X; m.Floats["FaceHSTy"] = hst.Y; m.Floats["FaceHSTz"] = hst.Z; m.Floats["FaceHSTw"] = hst.W;
            }
            result.Glb = GlbWriter.Write(model, baked.Textures, m =>
            {
                var map = baked.Mappings[m.Name];
                // (a material painted by a colour alone keeps it: SvExporter.ExportPerson)
                if (map.BaseColorFactor == null && !m.Textures.ContainsKey("BaseColorMap") && m.Colors.TryGetValue("BaseColor", out var c))
                    map.BaseColorFactor = new[] { c.X, c.Y, c.Z, c.W };
                // (a map without layers isn't baked: its BaseColor as the glTF factor; a layered one has it in its bake)
                else if (map.BaseColorFactor == null && map.BaseColorTexture != null && !map.BaseColorTexture.EndsWith("_color.png", StringComparison.Ordinal)
                    && m.Colors.TryGetValue("BaseColor", out var tint) && (tint.X != 1 || tint.Y != 1 || tint.Z != 1))
                    map.BaseColorFactor = new[] { tint.X, tint.Y, tint.Z, 1f };
                // See-through parts as the game blends them (a pair of glasses' lenses: IkCharacterTransparent, alpha type Blend),
                // cut-out ones (EnableAlphaTest with a DiscardValue) as glTF masks.
                string type = m.AlphaType ?? "";
                if (type == "Blend" || type == "BlendPreMultiAlpha" || type == "Add" || type == "Mul" || (m.Shader ?? "").IndexOf("Transparent", StringComparison.Ordinal) >= 0) map.AlphaBlend = true;
                else if (m.ShaderOptions.TryGetValue("EnableAlphaTest", out var test) && test == "True" && m.Floats.TryGetValue("DiscardValue", out float cut) && cut > 0 && cut < 1) map.AlphaCutoff = cut;
                return map;
            }, null);
            return result;
        }

        // (grs1 2026-11-30, owner: "Grisham has objects on his hands that are supposed to be hidden") The props a person carries
        // only in some scenes are meshes of the model itself, all shown by the model (Grisham's teapot and cup on his pot / cup
        // bones, Griselle's tray and cup, Lysandre's hood up beside her hood down). The game hides them by clip: its field
        // clips key them off (Grisham's turn / walk / sit ...: pot and cup "never"), its cafe clips on, and its battle clips
        // don't key them at all; each such person has a pair of switch clips, 07800_visoff01_loop (the props off: the rest)
        // and 07801_vison01_loop (on). The meshes visoff01 hides start hidden (glTF node extras "hidden": HumanoidFigure's
        // _swHiddenAtRest; a clip that keys them still shows them). 3 of the 26 people have one: tr0004_00 (hair_vis_a,
        // hood_vis_a), tr0009_00 (obj_pot, obj_cup), tr0010_00 (obj, cup).
        static void HideProps(Func<string, byte[]> readArchive, string modelPath, ModelData model, List<string> notes)
        {
            var own = SourceFor(modelPath);
            if (own == null) return;
            string folder = own.OtherFolder ?? own.Folder, prefix = own.OtherPrefix ?? own.Prefix;
            var data = readArchive($"{folder}/{prefix}_07800_visoff01_loop.tracm");
            if (data == null) return;
            var curves = new AnimationData { Name = prefix + "_07800_visoff01_loop" };
            try { TrinityCurveReader.Read(data, curves); }
            catch (Exception e) { notes.Add("visoff01: " + e.Message); return; }
            var hidden = new List<string>();
            foreach (var v in curves.VisibilityTracks)
            {
                bool shown = v.Fixed ?? (v.Keys != null && v.Keys.Values.Length > 0 && v.Keys.Values[0]);
                if (shown || string.IsNullOrEmpty(v.Mesh)) continue;
                foreach (var mesh in model.Meshes)
                    if (mesh.Name == v.Mesh && !mesh.Hidden) { mesh.Hidden = true; hidden.Add(mesh.Name); }
            }
            if (hidden.Count > 0) notes.Add("hidden at rest (visoff01): " + string.Join(", ", hidden));
        }

        // A material with a colour table (EnableColorTableMap: many faces, the people's parts) keeps its layers' colours in a
        // small texture instead of BaseColorLayerN (ColorTableMap, "<id>_face_90_alb": ColorTableDivideNumber columns, the
        // upper half the layer's colour, the lower its shadowing colour; BaseColorIndexN = layer N's column, from 1): Naveen's
        // skin is his table's one colour over a pale base map, the Rust Syndicate's faces pick theirs from the shared skin
        // table's eight. Read into the BaseColorLayerN / ShadowingColorLayerN the bake mixes (linear, as the others; the
        // texture is sRGB), where the material doesn't give one itself. Not drawn: the vertex-colour sub layers
        // (EnableVertexSubLayer, BaseColorSubLayerN) and the custom layers (IkLayerMaskMap1-3: black on every model here).
        static void ColorTables(string file, Func<string, byte[]> read, ModelData model, List<string> notes)
        {
            if (!model.Materials.Any(m => m.ShaderOptions.TryGetValue("EnableColorTableMap", out var on) && on == "True")) return;
            var ints = TrinityModelReader.Read(file, read, lod: -1);
            TrinityModelReader.ReadIntParameters(file, read, ints);
            ColorTables(model, read, m => ints.Materials.FirstOrDefault(x => x.Name == m.Name)?.Ints, notes);
        }

        // (zab2) The same with each material's integer parameters given (a preset's: its colour preset already in them).
        static void ColorTables(ModelData model, Func<string, byte[]> read, Func<MaterialData, Dictionary<string, int>> intsOf, List<string> notes)
        {
            foreach (var m in model.Materials)
            {
                if (!m.ShaderOptions.TryGetValue("EnableColorTableMap", out var on) || on != "True" || !m.Textures.TryGetValue("ColorTableMap", out var tableFile)) continue;
                var bytes = read(tableFile);
                if (bytes == null) { notes.Add($"{m.Name}: no colour table {tableFile}"); continue; }
                var table = Formats.Bntx.Read(bytes);
                var values = intsOf(m) ?? new Dictionary<string, int>();
                int columns = Math.Max(1, values.TryGetValue("ColorTableDivideNumber", out int d) ? d : 1);
                for (int layer = 1; layer <= 4; layer++)
                {
                    int column = Math.Min(columns - 1, Math.Max(0, (values.TryGetValue("BaseColorIndex" + layer, out int at) ? at : layer) - 1));
                    int x = Math.Min(table.Width - 1, (int)((column + 0.5f) * table.Width / columns));
                    Vector4 At(float v)
                    {
                        int y = Math.Min(table.Height - 1, (int)(v * table.Height)), p = (y * table.Width + x) * 4;
                        return new Vector4(Linear(table.Rgba[p]), Linear(table.Rgba[p + 1]), Linear(table.Rgba[p + 2]), 0);
                    }
                    if (!m.Colors.ContainsKey("BaseColorLayer" + layer)) m.Colors["BaseColorLayer" + layer] = At(0.25f);
                    if (!m.Colors.ContainsKey("ShadowingColorLayer" + layer)) m.Colors["ShadowingColorLayer" + layer] = At(0.75f);
                }
            }
        }

        static float Linear(byte value)
        {
            float c = value / 255f;
            return c <= 0.04045f ? c / 12.92f : (float)Math.Pow((c + 0.055f) / 1.055f, 2.4);
        }

        // ---- The set ----

        // A set (null: no battle clips there).
        public static SwshPeople.Set ExportSet(Func<string, byte[]> readArchive, Source source)
        {
            if (source == null) return null;
            var result = new SwshPeople.Set();
            ModelData model;
            if (ZaPresets.IsPreset(source.Model))
            {
                // (a preset: its assembled skeleton, the parts' bones included, and materials)
                model = ZaPresets.Assemble(readArchive, source.Model, result.Notes, meshes: false);
                if (model == null) return null;
            }
            else
            {
                var read = Folder(readArchive, source.Model, out string file);
                if (read(file) == null) return null;
                model = TrinityModelReader.Read(file, read, lod: -1); // (the skeleton and the materials: the eyes' rest)
            }
            var clips = ReadClips(readArchive, source, model, result.Notes, faces: true);
            if (!clips.Any(c => c.Clip.Name.EndsWith("_battlewait01_loop", StringComparison.Ordinal))) return null;
            var eyes = EyeMaterials(model);
            foreach (var c in clips)
            {
                result.Channels[c.Clip.Name] = Sample(c.Clip, c.Curves, eyes);
                model.Animations.Add(c.Clip);
            }
            ScaleCompensation.Apply(model);
            var blink = clips.Select(c => c.Clip).FirstOrDefault(c => c.Name.EndsWith("_eye_close01", StringComparison.Ordinal));
            foreach (var c in clips)
            {
                result.Moving[c.Clip.Name] = SwshPeople.Moving(model, c.Clip); // (against the game's rest: before TPose)
                AddPlainFace(result.Channels[c.Clip.Name], model, c.Clip, blink);
            }
            TPose(model);
            model.Meshes.Clear();
            model.Materials.Clear();
            result.Glb = GlbWriter.Write(model, new Dictionary<string, byte[]>(), null, null);
            return result;
        }

        sealed class ClipData
        {
            public AnimationData Clip;
            public AnimationData Curves; // (its .tracm: the eyes' UVs, meshes shown or hidden)
        }

        // The set's battle clips under PokeSim's names, a rival's two halves joined, with only the model's bones.
        static List<ClipData> ReadClips(Func<string, byte[]> readArchive, Source source, ModelData model, List<string> notes, bool faces = false)
        {
            var bones = new HashSet<string>(model.Nodes.Select(n => n.Name));
            var list = new List<ClipData>();
            // The other halves: a rival's own; a preset's parts' (zab2: the face's own clips, its blink and the eyes' curves,
            // under its own prefix; the dress's and hair's cloth bones under the worn set's prefix, where the game has them).
            var halves = new List<(string folder, string prefix)>();
            if (source.OtherFolder != null) halves.Add((source.OtherFolder, source.OtherPrefix));
            if (ZaPresets.IsPreset(source.Model) && ZaPresets.RecipeOf(readArchive, source.Model, out _) is ZaPresets.Recipe recipe)
                foreach (var (kind, folder, prefix) in recipe.Motions)
                    halves.Add((folder, kind == "face" ? prefix : source.Prefix));
            foreach (var (clipName, part) in faces ? Parts.Concat(FaceParts) : Parts)
            {
                string number = clipName.Substring(0, 5), name = $"{source.Name}_{number}_{part}";
                var body = readArchive($"{source.Folder}/{source.Prefix}_{clipName}.tranm");
                var others = halves.Select(h => readArchive($"{h.folder}/{h.prefix}_{clipName}.tranm")).Where(x => x != null).ToList();
                if (body == null && others.Count == 0) continue;
                AnimationData clip;
                try
                {
                    clip = TrinityAnimationReader.Read(body ?? others[0], name);
                    var have = new HashSet<string>(clip.Tracks.Select(t => t.Bone));
                    foreach (var other in others)
                    {
                        if (body == null && other == others[0]) continue;
                        var more = TrinityAnimationReader.Read(other, name);
                        foreach (var t in more.Tracks) if (have.Add(t.Bone)) clip.Tracks.Add(t);
                        clip.FrameCount = Math.Max(clip.FrameCount, more.FrameCount);
                    }
                }
                catch (Exception e) { notes.Add($"{clipName}: {e.Message}"); continue; }
                clip.Tracks.RemoveAll(t => !bones.Contains(t.Bone));
                clip.Loop = part.EndsWith("_loop", StringComparison.Ordinal);
                clip.Events.Clear();
                var curves = new AnimationData { Name = name };
                // (the eyes' curves: its own half's where it has one, else the body clip's)
                var tracm = halves.Select(h => readArchive($"{h.folder}/{h.prefix}_{clipName}.tracm")).FirstOrDefault(x => x != null)
                    ?? readArchive($"{source.Folder}/{source.Prefix}_{clipName}.tracm");
                if (tracm != null)
                    try { TrinityCurveReader.Read(tracm, curves); }
                    catch (Exception e) { notes.Add($"{clipName}.tracm: {e.Message}"); }
                if (part == "eye_close01") ToMostShut(clip, model);
                list.Add(new ClipData { Clip = clip, Curves = curves });
            }
            return list;
        }

        // The blink (eyeblink01: shut and open again) cut where the eyes are most shut, so it ends shut (PokeSim weighs that
        // pose up and down between the motions, as Sword/Shield's eye_close01).
        static void ToMostShut(AnimationData clip, ModelData model)
        {
            var lid = clip.Tracks.FirstOrDefault(t => t.Bone == UpperLids[0].bone && t.Translation != null && t.Translation.Values.Length > 1)
                ?? clip.Tracks.Where(t => t.Bone.Contains("upper_eyelid") && t.Translation != null && t.Translation.Values.Length > 1)
                    .OrderByDescending(t => t.Translation.Values.Max(v => (v - t.Translation.Values[0]).Length())).FirstOrDefault();
            if (lid == null) return;
            int best = 0;
            float far = 0;
            for (int i = 0; i < lid.Translation.Values.Length; i++)
            {
                float d = (lid.Translation.Values[i] - lid.Translation.Values[0]).Length();
                if (d > far) { far = d; best = i; }
            }
            float frame = lid.Translation.Times[best];
            if (frame < 1) return;
            foreach (var t in clip.Tracks)
            {
                t.Rotation = Cut(t.Rotation, frame, (a, b, k) => Quaternion.Slerp(a, b, k));
                t.Translation = Cut(t.Translation, frame, (a, b, k) => Vector3.Lerp(a, b, k));
                t.Scale = Cut(t.Scale, frame, (a, b, k) => Vector3.Lerp(a, b, k));
            }
            clip.FrameCount = (int)Math.Ceiling(frame) + 1;
        }

        static Keys<T> Cut<T>(Keys<T> keys, float frame, Func<T, T, float, T> mix)
        {
            if (keys == null || keys.Times.Length == 0 || keys.Times[keys.Times.Length - 1] <= frame) return keys;
            var times = new List<float>();
            var values = new List<T>();
            for (int i = 0; i < keys.Times.Length; i++)
            {
                if (keys.Times[i] <= frame) { times.Add(keys.Times[i]); values.Add(keys.Values[i]); continue; }
                if (i > 0 && keys.Times[i - 1] < frame)
                {
                    float span = keys.Times[i] - keys.Times[i - 1];
                    times.Add(frame);
                    values.Add(span <= 1e-6f ? keys.Values[i] : mix(keys.Values[i - 1], keys.Values[i], (frame - keys.Times[i - 1]) / span));
                }
                break;
            }
            if (times.Count == 0) { times.Add(0); values.Add(keys.Values[0]); }
            return new Keys<T> { Times = times.ToArray(), Values = values.ToArray() };
        }

        // ---- The eyes ----

        // The eye materials (IkCharacter with EnableEyeOptions): their colour map is the iris, slid and scaled by UVScaleOffset.
        static List<MaterialData> EyeMaterials(ModelData model) =>
            model.Materials.Where(m => m.ShaderOptions.TryGetValue("EnableEyeOptions", out var on) && on == "True" && m.Textures.ContainsKey("BaseColorMap")).ToList();

        static Vector4 Rest(MaterialData m) => m.Colors.TryGetValue("UVScaleOffset", out var st) ? st : new Vector4(1, 1, 0, 0);
        static Vector4 RestHighlight(MaterialData m) => m.Colors.TryGetValue("UVScaleOffset1", out var st) ? st : new Vector4(1, 1, 0, 0);

        // The game samples the iris at (uv - centre - offset) x scale + centre (UVCenter0; the mesh's UVs with v up, as Unity's;
        // read from Legends Z-A's own program, ik_character.bnsh variation 1218, the eye's: u = (u - C.x - o.x) s.x + C.x,
        // its texture row 1 - ((v - C.y - o.y) s.y + C.y), zfx1 2026-11-30): Unity's _ST (scale x, y, offset x, y) for a
        // UVScaleOffset value. (zap1 added the offset: every gaze came out mirrored, Taunie looking up-right where the game
        // has her looking down-left.)
        // (The highlight (HighlightMaskMap, layer 5) the same way with UVScaleOffset1 about UVCenter1, not moved by the iris depth.)
        static Vector4 ST(MaterialData m, Vector4 scaleOffset, string centreName = "UVCenter0")
        {
            var c = m.Colors.TryGetValue(centreName, out var centre) ? centre : new Vector4(0.5f, 0.5f, 0, 0);
            return new Vector4(scaleOffset.X, scaleOffset.Y, c.X * (1 - scaleOffset.X) - scaleOffset.Z * scaleOffset.X, c.Y * (1 - scaleOffset.Y) - scaleOffset.W * scaleOffset.Y);
        }

        static SwshPeople.Channels Sample(AnimationData clip, AnimationData curves, List<MaterialData> eyes)
        {
            float sourceFps = clip.FramesPerSecond > 0 ? clip.FramesPerSecond : 60;
            float seconds = clip.FrameCount > 1 ? (clip.FrameCount - 1) / sourceFps : 0;
            int frames = Math.Max(2, (int)Math.Ceiling(seconds * SwshPeople.Channels.Fps) + 1);
            var names = new List<string>();
            var columns = new List<Func<float, float>>(); // source frame -> value
            foreach (var m in eyes.OrderBy(x => x.Name, StringComparer.Ordinal))
            {
                var track = curves.MaterialTracks.FirstOrDefault(t => t.Material == m.Name && t.Parameter == "UVScaleOffset");
                if (track == null) continue;
                var rest = Rest(m);
                var material = m;
                Vector4 At(float f) => ST(material, new Vector4(Linear(track.R, f, rest.X), Linear(track.G, f, rest.Y), Linear(track.B, f, rest.Z), Linear(track.A, f, rest.W)));
                names.Add($"uv:{m.Name}@u"); columns.Add(f => At(f).Z);
                names.Add($"uv:{m.Name}@v"); columns.Add(f => At(f).W);
                names.Add($"uv:{m.Name}@su"); columns.Add(f => At(f).X);
                names.Add($"uv:{m.Name}@sv"); columns.Add(f => At(f).Y);
            }
            // (zfx1) the highlight's own slide: "uv:<material>#h@u/@v/@su/@sv"
            foreach (var m in eyes.OrderBy(x => x.Name, StringComparer.Ordinal))
            {
                var track = curves.MaterialTracks.FirstOrDefault(t => t.Material == m.Name && t.Parameter == "UVScaleOffset1");
                if (track == null) continue;
                var rest = RestHighlight(m);
                var material = m;
                Vector4 At(float f) => ST(material, new Vector4(Linear(track.R, f, rest.X), Linear(track.G, f, rest.Y), Linear(track.B, f, rest.Z), Linear(track.A, f, rest.W)), "UVCenter1");
                names.Add($"uv:{m.Name}#h@u"); columns.Add(f => At(f).Z);
                names.Add($"uv:{m.Name}#h@v"); columns.Add(f => At(f).W);
                names.Add($"uv:{m.Name}#h@su"); columns.Add(f => At(f).X);
                names.Add($"uv:{m.Name}#h@sv"); columns.Add(f => At(f).Y);
            }
            foreach (var v in curves.VisibilityTracks)
            {
                if (string.IsNullOrEmpty(v.Mesh) || names.Contains("vis:" + v.Mesh)) continue;
                var vis = v;
                names.Add("vis:" + v.Mesh);
                columns.Add(f => vis.Fixed.HasValue ? (vis.Fixed.Value ? 1 : 0) : Step(vis.Keys, f) ? 1 : 0);
            }
            var result = new SwshPeople.Channels { Frames = frames, Names = names.ToArray(), Values = new float[frames * names.Count] };
            for (int f = 0; f < frames; f++)
            {
                float source = Math.Min(f / SwshPeople.Channels.Fps * sourceFps, Math.Max(0, clip.FrameCount - 1));
                for (int c = 0; c < names.Count; c++) result.Values[f * names.Count + c] = columns[c](source);
            }
            return result;
        }

        static float Linear(Keys<float> k, float f, float fallback)
        {
            if (k == null || k.Values.Length == 0) return fallback;
            if (f <= k.Times[0]) return k.Values[0];
            for (int i = 1; i < k.Times.Length; i++)
                if (f <= k.Times[i])
                {
                    float span = k.Times[i] - k.Times[i - 1];
                    return span <= 1e-6f ? k.Values[i] : k.Values[i - 1] + (k.Values[i] - k.Values[i - 1]) * (f - k.Times[i - 1]) / span;
                }
            return k.Values[k.Values.Length - 1];
        }

        static bool Step(Keys<bool> k, float f)
        {
            if (k == null || k.Values.Length == 0) return false;
            int i = 0;
            while (i + 1 < k.Times.Length && k.Times[i + 1] <= f + 1e-3f) i++;
            return k.Values[i];
        }

        // ---- The plain face (for an avatar wearing the set) ----

        static readonly (string side, string bone)[] UpperLids = { ("eye_l", "left_upper_eyelid_b"), ("eye_r", "right_upper_eyelid_b") };

        // "eye_l / eye_r:eye_close": how far each upper lid has travelled from rest towards where the blink shuts it;
        // "mouth:mouth_a": the lower jaw's turn from rest over 15 degrees (as SwshPeople's, by this rig's bones).
        static void AddPlainFace(SwshPeople.Channels into, ModelData model, AnimationData clip, AnimationData blink)
        {
            NodeData Node(string name) => model.Nodes.FirstOrDefault(n => n.Name == name);
            BoneTrackData Track(AnimationData c, string bone) => c?.Tracks.FirstOrDefault(t => t.Bone == bone);
            float sourceFps = clip.FramesPerSecond > 0 ? clip.FramesPerSecond : 60;
            var names = new List<string>();
            var columns = new List<Func<float, float>>();
            foreach (var (side, bone) in UpperLids)
            {
                var rest = Node(bone);
                var shut = Track(blink, bone)?.Translation;
                var mine = Track(clip, bone)?.Translation;
                if (rest == null || shut == null || mine == null || shut.Values.Length == 0 || mine.Values.Length == 0) continue;
                var closed = shut.Values.OrderByDescending(v => (v - rest.Translation).Length()).First() - rest.Translation;
                float reach = closed.LengthSquared();
                if (reach < 1e-8f) continue;
                names.Add(side + ":eye_close");
                columns.Add(f => Math.Max(0, Math.Min(1, Vector3.Dot(LinearV(mine, f) - rest.Translation, closed) / reach)));
            }
            var jaw = Node("lower_jaw");
            var jawTrack = Track(clip, "lower_jaw")?.Rotation;
            if (jaw != null && jawTrack != null && jawTrack.Values.Length > 0)
            {
                names.Add("mouth:mouth_a");
                columns.Add(f =>
                {
                    var q = Quaternion.Normalize(Nearest(jawTrack, f));
                    float angle = 2 * (float)Math.Acos(Math.Min(1, Math.Abs(Quaternion.Dot(q, jaw.Rotation)))) * 180 / (float)Math.PI;
                    return Math.Max(0, Math.Min(1, (angle - 2) / 15));
                });
            }
            if (names.Count == 0) return;
            int n = into.Names.Length, m = n + names.Count;
            var values = new float[into.Frames * m];
            for (int f = 0; f < into.Frames; f++)
            {
                Array.Copy(into.Values, f * n, values, f * m, n);
                float source = Math.Min(f / SwshPeople.Channels.Fps * sourceFps, Math.Max(0, clip.FrameCount - 1));
                for (int c = 0; c < names.Count; c++) values[f * m + n + c] = columns[c](source);
            }
            into.Names = into.Names.Concat(names).ToArray();
            into.Values = values;
        }

        static Vector3 LinearV(Keys<Vector3> k, float f)
        {
            if (f <= k.Times[0]) return k.Values[0];
            for (int i = 1; i < k.Times.Length; i++)
                if (f <= k.Times[i])
                {
                    float span = k.Times[i] - k.Times[i - 1];
                    return span <= 1e-6f ? k.Values[i] : Vector3.Lerp(k.Values[i - 1], k.Values[i], (f - k.Times[i - 1]) / span);
                }
            return k.Values[k.Values.Length - 1];
        }

        static Quaternion Nearest(Keys<Quaternion> k, float f)
        {
            int i = 0;
            while (i + 1 < k.Times.Length && k.Times[i + 1] <= f + 0.5f) i++;
            return k.Values[i];
        }

        // ---- The T-pose ----

        // The rest pose turned into the T-pose Mecanim wants (its muscles are read against the pose the avatar is built in:
        // left in the game's A-pose, a set worn by another body held its arms 48 degrees too high): the upper arms, forearms
        // and hands along the shoulders' line (left = +X), the palms down (the index in front of the little finger), the four
        // fingers straight, the legs straight down with the feet as they stood. The spine, the neck, the shoulders and the
        // thumbs keep the model's own shape. Each bone is turned the least that brings it there, its children carried along
        // (the helpers, hair and cloth keep their place on their bones). Only the nodes' rest changes: clips key their own
        // poses, and a mesh keeps its bind (ModelData.BindWorld).
        public static void TPose(ModelData model)
        {
            int count = model.Nodes.Count;
            var index = new Dictionary<string, int>();
            for (int i = 0; i < count; i++)
                if (model.Nodes[i].Name != null && !index.ContainsKey(model.Nodes[i].Name)) index[model.Nodes[i].Name] = i;
            var pos = new Vector3[count];
            var rot = new Quaternion[count];
            void Update()
            {
                var done = new bool[count];
                void Get(int i, int depth)
                {
                    if (done[i]) return;
                    var n = model.Nodes[i];
                    int p = n.Parent;
                    if (p >= 0 && p < count && p != i && depth < 512)
                    {
                        Get(p, depth + 1);
                        rot[i] = Quaternion.Normalize(rot[p] * n.Rotation);
                        pos[i] = pos[p] + Vector3.Transform(n.Translation, rot[p]);
                    }
                    else { rot[i] = Quaternion.Normalize(n.Rotation); pos[i] = n.Translation; }
                    done[i] = true;
                }
                for (int i = 0; i < count; i++) Get(i, 0);
            }
            void Turn(int i, Quaternion delta) // (a turn in the world's axes; the children follow)
            {
                var n = model.Nodes[i];
                var parent = n.Parent >= 0 && n.Parent < count && n.Parent != i ? rot[n.Parent] : Quaternion.Identity;
                n.Rotation = Quaternion.Normalize(Quaternion.Inverse(parent) * delta * rot[i]);
                Update();
            }
            void Aim(string bone, string toward, Vector3 target)
            {
                if (!index.TryGetValue(bone, out int i) || !index.TryGetValue(toward, out int j)) return;
                var dir = pos[j] - pos[i];
                if (dir.LengthSquared() < 1e-10f) return;
                Turn(i, FromTo(Vector3.Normalize(dir), target, target));
            }
            Update();
            var stood = (Quaternion[])rot.Clone();
            foreach (var side in new[] { "left", "right" })
            {
                var out_ = side == "left" ? Vector3.UnitX : -Vector3.UnitX;
                Aim(side + "_arm_01", side + "_arm_02", out_);
                Aim(side + "_arm_02", side + "_hand", out_);
                Aim(side + "_hand", side + "_middle_01", out_);
                // The palm down: the index's knuckle straight in front of the little finger's.
                if (index.TryGetValue(side + "_hand", out int hand) && index.TryGetValue(side + "_index_01", out int fore)
                    && index.TryGetValue(side + "_pinky_01", out int little))
                {
                    var across = pos[fore] - pos[little];
                    across -= Vector3.Dot(across, out_) * out_;
                    if (across.LengthSquared() > 1e-10f) Turn(hand, FromTo(Vector3.Normalize(across), Vector3.UnitZ, out_));
                }
                foreach (var finger in new[] { "index", "middle", "ring", "pinky" })
                {
                    Aim($"{side}_{finger}_01", $"{side}_{finger}_02", out_);
                    Aim($"{side}_{finger}_02", $"{side}_{finger}_03", out_);
                    // (the tip has no child: its own long axis, x, which points along the finger on both sides)
                    if (index.TryGetValue($"{side}_{finger}_03", out int tip))
                    {
                        var along = Vector3.Transform(Vector3.UnitX, rot[tip]);
                        if (Vector3.Dot(along, out_) < 0) along = -along;
                        Turn(tip, FromTo(along, out_, Vector3.UnitZ));
                    }
                }
                Aim(side + "_leg_01", side + "_leg_02", -Vector3.UnitY);
                Aim(side + "_leg_02", side + "_foot", -Vector3.UnitY);
                if (index.TryGetValue(side + "_foot", out int foot)) Turn(foot, stood[foot] * Quaternion.Inverse(rot[foot]));
            }
        }

        // The least turn from a to b (unit vectors); about `around` when they are opposite.
        static Quaternion FromTo(Vector3 a, Vector3 b, Vector3 around)
        {
            float d = Vector3.Dot(a, b);
            var axis = Vector3.Cross(a, b);
            float length = axis.Length();
            if (length < 1e-6f)
            {
                if (d > 0) return Quaternion.Identity;
                var perpendicular = Vector3.Cross(a, Math.Abs(Vector3.Dot(a, around)) < 0.9f ? around : Vector3.UnitY);
                if (perpendicular.LengthSquared() < 1e-10f) perpendicular = Vector3.Cross(a, Vector3.UnitZ);
                // (opposite: half a turn about `around` when it is square to them, as the palm's about the arm)
                return Quaternion.CreateFromAxisAngle(Math.Abs(Vector3.Dot(a, around)) < 1e-3f ? Vector3.Normalize(around) : Vector3.Normalize(perpendicular), (float)Math.PI);
            }
            return Quaternion.CreateFromAxisAngle(axis / length, (float)Math.Atan2(length, d));
        }
    }
}
