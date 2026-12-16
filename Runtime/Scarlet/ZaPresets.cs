using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Text;
using System.Text.RegularExpressions;
using PokeModelExporter.Formats;
using PokeModelExporter.Model;

namespace PokeModelExporter.Scarlet
{
    // Legends Z-A's side characters as one model (zab2 2026-12-16, owner: "Yes, use the assembler to create the NPCs. Teach the
    // exporter to build them so they can be used like everybody else."). The game has no model of its own for a trainer
    // class's people (the Furfrou League, the Z-A Royale's promotion matches, Mani, Josee, Asami, the Backpacker ...): it
    // builds each from the class's parts:
    //   ik_chara/sav_cc_vr/<class>_faNN/<class>_faNN.ccdata   the recipe (a flatbuffer, read by structure):
    //       root f0  [part]    { f0 kind ("default" the body, "drs" dress, "face", "hrs" hair), f2 its .trmdl, f3 its .trmmt
    //                            (relative: "../../model_cc_vr/drs/gf_drs0002_00_veteran_f/gf_drs0002_00.trmdl"), f5 the
    //                            material set ("normal"), f6 its motion files (.tracn: where its clips are) }
    //            f3  [colour] { f0 "raNN", f1 [ { f0 kind, f1 set, f2 [ { f0 switch ("color_drs_ra"), f1 value } ] } ] }
    //   ik_chara/model_cc_base/<body>/<body>_base.trmdl          the skeleton alone (bu, dm, em, fm, gm: 74 skinning bones;
    //                                                           the women's parts (df, gf) hang on dm / gm)
    //   ik_chara/model_cc_vr/{drs,face,hrs}/<part>/<part>.trmdl  the parts: meshes, materials and a small .trskl of their own
    //                                                           bones (skirts, the face's eyelids, brows, jaw, lips ...; hair
    //                                                           often none)
    // A part's vertices name joints by one numbering shared with the body: below the body's bone count the body's own rig
    // indices, from the part skeleton's offset (trskl field 4: a face's 164, a dress's 204) the part's own bones in their
    // order; a part bone without a parent in its file hangs on the body bone its effect_node field names ("hips", "head").
    // So the model is the body's nodes, then each part's (SkinIndex = its rig + the offset), the parts' meshes and materials
    // as they are; every joint a vertex weighs is checked to land on a bone, and each bone's rest against the inverse bind
    // matrix its own file stores (Checks: the largest gap, in metres).
    // Colours: each part's table (.trmmt) has material sets (the recipe's part names one: "normal", or e.g. Mani's dress
    // "tex_00", whose own material file em_drs0001_00_01.trmtr lays the DYN4MO print over the plain dress's materials) and,
    // per set, switches: what each switch value sets (Legends Z-A's layout: switch field 10 = { f0 count, f1 [ { f0 material,
    // f1 floats, f3 colours (RGBA), f4 ints: [ { f0 name, f1 [value per switch value] } ] } ], f2 [ { f0 mesh, f1 [shown per
    // value] } ] }); the recipe's colour preset raNN gives each part's switch its value (0 for a switch it leaves out). The
    // ints pick the colour table's columns (BaseColorIndexN: ZaPeople.ColorTables reads the colours), the colours set the
    // eyes' and brows' layers directly, a mesh a value hides is left out. A preset is named in PokeSim's tables by a path of our own beside the recipe,
    // "ik_chara/sav_cc_vr/tr0050_00_fa01/tr0050_00_fa01_ra03.ccdata" (PresetPath): the file name is the person's id.
    public static class ZaPresets
    {
        static readonly Regex PresetPathPattern = new Regex(@"^ik_chara/sav_cc_vr/(tr\d{4}_\d{2}_fa\d{2})/\1_(ra\d{2})\.ccdata$");
        static readonly Regex PresetIdPattern = new Regex(@"^(tr\d{4}_\d{2}_fa\d{2})_(ra\d{2})$");

        // Whether a model path (or id, "tr0050_00_fa01_ra03") is a preset.
        public static bool IsPreset(string pathOrId) =>
            pathOrId != null && (PresetPathPattern.IsMatch(pathOrId) || PresetIdPattern.IsMatch(pathOrId));

        // The preset's path in PokeSim's tables: "tr0050_00_fa01", "ra03" -> "ik_chara/sav_cc_vr/tr0050_00_fa01/tr0050_00_fa01_ra03.ccdata".
        public static string PresetPath(string template, string colour) => $"ik_chara/sav_cc_vr/{template}/{template}_{colour}.ccdata";

        // A preset path's recipe file and colour ("ik_chara/sav_cc_vr/tr0050_00_fa01/tr0050_00_fa01.ccdata", "ra03"); false
        // when it isn't one.
        public static bool Split(string presetPath, out string recipe, out string colour)
        {
            recipe = colour = null;
            var m = PresetPathPattern.Match(presetPath ?? "");
            if (!m.Success) return false;
            recipe = $"ik_chara/sav_cc_vr/{m.Groups[1].Value}/{m.Groups[1].Value}.ccdata";
            colour = m.Groups[2].Value;
            return true;
        }

        // The person's id ("tr0050_00_fa01_ra03") for a preset path.
        public static string IdOf(string presetPath)
        {
            var m = PresetPathPattern.Match(presetPath ?? "");
            return m.Success ? m.Groups[1].Value + "_" + m.Groups[2].Value : null;
        }

        public sealed class Part
        {
            public string Kind;   // "default" (the body), "drs", "face", "hrs"
            public string Model;  // archive path of its .trmdl
            public string Table;  // archive path of its .trmmt, or null
            public string Set;    // the material set ("normal")
        }

        public sealed class Recipe
        {
            public string Base;                                   // the body's .trmdl
            public List<Part> Parts = new List<Part>();           // drs, face, hrs (the body not included)
            // colour preset -> (part kind, switch) -> value
            public Dictionary<string, Dictionary<(string kind, string sw), int>> Colours = new Dictionary<string, Dictionary<(string, string), int>>(StringComparer.Ordinal);
            public string BodySet;                                // the people's set it most likely plays ("cc0008_tal_f"), or null
            public List<string> BodySets = new List<string>();    // every people's set the recipe names
            // The parts' motion folders and the prefix of the clips there: the face's own ("gf_1000_00": the blink and the
            // eyes' curves); the dress's and hair's null (cloth bones, under the worn set's prefix: "cc0008_00").
            public List<(string kind, string folder, string prefix)> Motions = new List<(string, string, string)>();
        }

        // The people's sets with battle clips (ZaPeople's ten).
        static readonly string[] BattleSets = ZaPeople.PeopleSets.ToArray();

        static string Resolve(string folder, string relative) =>
            string.IsNullOrEmpty(relative) ? null : TrinityArchive.Normalize(folder + relative);

        // The recipe of a .ccdata (path: its archive path, for its relative names). Null when it isn't one.
        public static Recipe ReadRecipe(byte[] data, string path)
        {
            if (data == null || data.Length < 16) return null;
            string folder = path.Substring(0, path.LastIndexOf('/') + 1);
            var root = FbTable.Root(data);
            var recipe = new Recipe();
            var parts = root.Vector(0);
            for (int i = 0; i < parts.Length; i++)
            {
                var p = parts.Table(i);
                string kind = p.String(0), model = Resolve(folder, p.String(2));
                if (kind == null || model == null) continue;
                if (kind == "default") { recipe.Base = model; continue; }
                recipe.Parts.Add(new Part { Kind = kind, Model = model, Table = Resolve(folder, p.String(3)), Set = p.String(5) ?? "normal" });
            }
            var colours = root.Vector(3);
            for (int i = 0; i < colours.Length; i++)
            {
                var c = colours.Table(i);
                string name = c.String(0);
                if (name == null) continue;
                var values = new Dictionary<(string, string), int>();
                var byPart = c.Vector(1);
                for (int k = 0; k < byPart.Length; k++)
                {
                    var bp = byPart.Table(k);
                    var switches = bp.Vector(2);
                    for (int s = 0; s < switches.Length; s++)
                    {
                        var sw = switches.Table(s);
                        if (sw.String(0) != null) values[(bp.String(0), sw.String(0))] = sw.I32(1, 0);
                    }
                }
                recipe.Colours[name] = values;
            }
            // (the motion files: their paths are plain strings in the recipe. The body's name the people's sets its clips come
            // from, several (by place: a man's recipe names the women's too); BodySet is the first of those with battle clips
            // for the dress's sex (its folder's "_m" / "_f", else df / gf = a woman's))
            string text = Encoding.ASCII.GetString(data);
            var dress = recipe.Parts.FirstOrDefault(p => p.Kind == "drs")?.Model ?? "";
            var sexOf = Regex.Match(dress, @"/[a-z]{2}_drs\d{4}_\d{2}_[a-z0-9_]*?_([mf])/");
            char sex = sexOf.Success ? sexOf.Groups[1].Value[0] : Regex.IsMatch(dress, @"/(df|gf)_drs") ? 'f' : 'm';
            foreach (Match m in Regex.Matches(text, @"(?:\.\./)+(motion_cc_(?:base|vr)/[a-z0-9_/]+)\.tracn"))
            {
                string file = Resolve(folder, m.Value);
                int slash = file.LastIndexOf('/');
                string motionFolder = file.Substring(0, slash), name = file.Substring(slash + 1);
                var body = Regex.Match(file, @"motion_cc_base/[a-z]+/(cc\d{4}_[a-z]+_([a-z]))/");
                if (body.Success)
                {
                    if (!recipe.BodySets.Contains(body.Groups[1].Value)) recipe.BodySets.Add(body.Groups[1].Value);
                    if (recipe.BodySet == null && body.Groups[2].Value[0] == sex && Array.IndexOf(BattleSets, body.Groups[1].Value) >= 0) recipe.BodySet = body.Groups[1].Value;
                    continue;
                }
                var part = Regex.Match(file, @"motion_cc_vr/(drs|face|hrs)/");
                if (!part.Success) continue;
                string kind = part.Groups[1].Value;
                // (a face's clips carry its file's prefix, "gf_1000_00_face.tracn" -> "gf_1000_00"; a dress's and hair's cloth
                // clips the worn set's, "cc0008_00": ZaPeople.ReadClips)
                string prefix = kind == "face" ? Regex.Replace(name, @"_face\.tracn$", "") : null;
                if (!recipe.Motions.Any(x => x.kind == kind && x.folder == motionFolder)) recipe.Motions.Add((kind, motionFolder, prefix));
            }
            return recipe.Base == null ? null : recipe;
        }

        // The recipe a preset path names, or null (not a preset, or not in the game files).
        public static Recipe RecipeOf(Func<string, byte[]> readArchive, string presetPath, out string colour)
        {
            colour = null;
            if (!Split(presetPath, out string file, out colour)) return null;
            return ReadRecipe(readArchive(file), file);
        }

        // ---- The model ----

        // The preset as one model: the body's skeleton with each part's bones, meshes and materials, the colour preset applied
        // (materials' Ints set; ZaPeople.ColorTables then reads the colour tables). meshes false: the skeleton and the
        // materials only (a set's conversion: the eyes' rest). Null when the game files lack it. Texture names are archive
        // paths (the parts sit in different folders): read textures with the archive's own reader.
        public static ModelData Assemble(Func<string, byte[]> readArchive, string presetPath, List<string> notes, bool meshes = true)
        {
            var recipe = RecipeOf(readArchive, presetPath, out string colour);
            if (recipe == null) return null;
            if (!recipe.Colours.TryGetValue(colour, out var preset))
            {
                notes.Add($"the recipe has no colour preset {colour} (has {string.Join(", ", recipe.Colours.Keys)}): the parts' own colours");
                preset = new Dictionary<(string, string), int>();
            }
            var model = new ModelData { Name = IdOf(presetPath) };
            var bodyFolder = Folder(readArchive, recipe.Base, out string bodyFile);
            if (bodyFolder(bodyFile) == null) return null;
            var body = TrinityModelReader.ReadSkeletonOnly(bodyFile, bodyFolder);
            if (body.Nodes.Count == 0) { notes.Add("the body has no skeleton: " + recipe.Base); return null; }
            model.Nodes.AddRange(body.Nodes);
            var bodyBind = InverseBinds(bodyFolder, bodyFile, out int bodyBones);
            var binds = new Dictionary<int, Matrix4x4>(); // node -> the inverse bind matrix its own file stores
            for (int i = 0; i < model.Nodes.Count; i++)
                if (model.Nodes[i].SkinIndex >= 0 && bodyBind.TryGetValue(model.Nodes[i].SkinIndex, out var ib)) binds[i] = ib;
            var bodyIndex = new Dictionary<string, int>();
            for (int i = 0; i < model.Nodes.Count; i++) if (!bodyIndex.ContainsKey(model.Nodes[i].Name)) bodyIndex[model.Nodes[i].Name] = i;

            foreach (var part in recipe.Parts)
            {
                var read = Folder(readArchive, part.Model, out string file);
                if (read(file) == null) { notes.Add($"{part.Kind}: missing {part.Model}"); continue; }
                string folder = part.Model.Substring(0, part.Model.LastIndexOf('/') + 1);
                var piece = TrinityModelReader.Read(file, read, lod: meshes ? 0 : -1);
                try { TrinityModelReader.ReadIntParameters(file, read, piece, uvIndices: true); } catch (Exception) { }
                try { TrinityModelReader.ReadIntParameters(file, read, piece); } catch (Exception) { }

                // Its bones: after the body's, their rig index moved by the part skeleton's offset.
                int first = model.Nodes.Count, offset = PartOffset(read, file, out var parents);
                var partBind = InverseBinds(read, SkeletonOf(read, file), out _);
                for (int i = 0; i < piece.Nodes.Count; i++)
                {
                    var n = piece.Nodes[i];
                    if (n.Parent >= 0 && n.Parent < piece.Nodes.Count) n.Parent += first;
                    else if (i < parents.Count && parents[i] != null && bodyIndex.TryGetValue(parents[i], out int at)) n.Parent = at;
                    else { notes.Add($"{part.Kind}: bone {n.Name} hangs on '{(i < parents.Count ? parents[i] : null)}', which the body lacks: on the root"); n.Parent = 0; }
                    int rig = n.SkinIndex;
                    if (rig >= 0)
                    {
                        if (partBind.TryGetValue(rig, out var ib)) binds[model.Nodes.Count] = ib;
                        n.SkinIndex = rig + offset;
                    }
                    if (bodyIndex.ContainsKey(n.Name)) notes.Add($"{part.Kind}: bone {n.Name} is the body's too");
                    model.Nodes.Add(n);
                }
                if (piece.Nodes.Count > 0 && offset < bodyBones) notes.Add($"{part.Kind}: its bones start at {offset}, inside the body's {bodyBones}");

                // Its material set (a set other than "normal" may bring material files of its own: Mani's DYN4MO print,
                // set "tex_00" = em_drs0001_00_01.trmtr, over the plain dress's), its colour preset (the set's switches at the
                // recipe's values, 0 where the preset gives none) and which meshes the set shows; then its materials and
                // meshes, the names kept unless another part has them already.
                byte[] table = part.Table != null ? readArchive(part.Table) : null;
                if (table != null)
                {
                    OverlayMaterials(read, file, MaterialFiles(table, part.Set), piece, part, notes);
                    ApplySwitches(table, part, preset, piece, notes);
                }
                PaintOver(piece, notes); // (before the textures become archive paths: the white map is relative too)
                var renamed = new Dictionary<string, string>();
                foreach (var m in piece.Materials)
                {
                    string name = m.Name;
                    if (model.Materials.Any(x => x.Name == name)) { name = part.Kind + "_" + m.Name; renamed[m.Name] = name; notes.Add($"{part.Kind}: material {m.Name} -> {name}"); }
                    m.Name = name;
                    foreach (var key in m.Textures.Keys.ToList()) m.Textures[key] = TrinityArchive.Normalize(folder + m.Textures[key]);
                    model.Materials.Add(m);
                }
                foreach (var mesh in piece.Meshes)
                {
                    foreach (var sub in mesh.SubMeshes) if (sub.Material != null && renamed.TryGetValue(sub.Material, out var r)) sub.Material = r;
                    if (model.Meshes.Any(x => x.Name == mesh.Name)) mesh.Name = part.Kind + "_" + mesh.Name;
                    model.Meshes.Add(mesh);
                }
            }
            Check(model, binds, bodyBones, notes);
            return model;
        }

        static Func<string, byte[]> Folder(Func<string, byte[]> readArchive, string modelPath, out string file)
        {
            int slash = modelPath.LastIndexOf('/');
            string folder = modelPath.Substring(0, slash + 1);
            file = modelPath.Substring(slash + 1);
            return f => readArchive(folder + f);
        }

        static string SkeletonOf(Func<string, byte[]> read, string trmdl)
        {
            var data = read(trmdl);
            if (data == null) return null;
            var s = FbTable.Root(data).Table(2);
            return s.IsNull ? null : s.String(0);
        }

        // A part skeleton's rig offset (trskl field 4) and each node's body bone for a node without a parent in the file
        // (field 6, effect_node). 0 and none without a skeleton (hair weighed on the body's bones alone).
        static int PartOffset(Func<string, byte[]> read, string trmdl, out List<string> parents)
        {
            parents = new List<string>();
            string skeleton = SkeletonOf(read, trmdl);
            var data = skeleton != null ? read(skeleton) : null;
            if (data == null) return 0;
            var skl = FbTable.Root(data);
            var nodes = skl.Vector(1);
            for (int i = 0; i < nodes.Length; i++)
            {
                string p = nodes.Table(i).String(6);
                parents.Add(string.IsNullOrEmpty(p) ? null : p);
            }
            return skl.I32(4, 0);
        }

        // The inverse bind matrices a skeleton stores, by rig index (joint_info field 2: a table of four Vec3 rows x, y, z, w).
        static Dictionary<int, Matrix4x4> InverseBinds(Func<string, byte[]> read, string fileOrModel, out int count)
        {
            var result = new Dictionary<int, Matrix4x4>();
            count = 0;
            if (fileOrModel == null) return result;
            string skeleton = fileOrModel.EndsWith(".trmdl", StringComparison.Ordinal) ? SkeletonOf(read, fileOrModel) : fileOrModel;
            var data = skeleton != null ? read(skeleton) : null;
            if (data == null) return result;
            var bones = FbTable.Root(data).Vector(2);
            count = bones.Length;
            for (int i = 0; i < bones.Length; i++)
            {
                var m = bones.Table(i).Table(2); // { x, y, z, w: Vec3 } (absent: the identity's row)
                if (m.IsNull) continue;
                var rows = new Vector3[4];
                for (int r = 0; r < 4; r++)
                {
                    int p = m.InlineStruct(r);
                    rows[r] = p == 0 ? (r == 0 ? Vector3.UnitX : r == 1 ? Vector3.UnitY : r == 2 ? Vector3.UnitZ : Vector3.Zero)
                        : new Vector3(BitConverter.ToSingle(data, p), BitConverter.ToSingle(data, p + 4), BitConverter.ToSingle(data, p + 8));
                }
                result[i] = new Matrix4x4(rows[0].X, rows[0].Y, rows[0].Z, 0, rows[1].X, rows[1].Y, rows[1].Z, 0, rows[2].X, rows[2].Y, rows[2].Z, 0, rows[3].X, rows[3].Y, rows[3].Z, 1);
            }
            return result;
        }

        // Every joint a vertex weighs lands on a bone, and every bone's rest (the body's A-pose) agrees with the inverse bind
        // matrix its own file stores: the parts hang where the game skins them.
        static void Check(ModelData model, Dictionary<int, Matrix4x4> binds, int bodyBones, List<string> notes)
        {
            var skin = new HashSet<int>(model.Nodes.Where(n => n.SkinIndex >= 0).Select(n => n.SkinIndex));
            foreach (var mesh in model.Meshes)
            {
                if (mesh.Joints == null || mesh.Weights == null) continue;
                var lost = new SortedSet<int>();
                for (int i = 0; i < mesh.Joints.Length; i++)
                    if (mesh.Weights[i] > 0 && !skin.Contains(mesh.Joints[i])) lost.Add(mesh.Joints[i]);
                if (lost.Count > 0) notes.Add($"CHECK {mesh.Name}: joints without a bone: {string.Join(" ", lost)}");
            }
            var world = Export.GlbWriter.WorldMatrices(model);
            float worst = 0;
            string worstName = null;
            int compared = 0;
            foreach (var kv in binds)
            {
                if (!Matrix4x4.Invert(kv.Value, out var bind)) continue;
                float d = (bind.Translation - world[kv.Key].Translation).Length();
                compared++;
                if (d > worst) { worst = d; worstName = model.Nodes[kv.Key].Name; }
            }
            notes.Add($"skeleton: {model.Nodes.Count} bones ({bodyBones} the body's), {compared} rests checked against their bind matrices, the largest gap {worst * 100:0.###} cm{(worstName != null ? " (" + worstName + ")" : "")}");
            if (worst > 0.01f) notes.Add($"CHECK the rest pose differs from the bind by {worst * 100:0.#} cm at {worstName}");
        }

        // A layered material that doesn't multiply its colour map (BaseColorMultiply False: Marta's pink and Brill's pale
        // blond hair, whose grey strand maps darkened them to salmon and khaki when multiplied) painted all over by its first
        // layer (the shared full-red layer mask, sh_red_lym): its layer colour as the game shows it, laid over a white map
        // (SvMaterialBaker multiplies every IkCharacter layer; it is the Pokemon's too, so its formula stays). The strands
        // keep their normal map, occlusion and lighting.
        static void PaintOver(ModelData piece, List<string> notes)
        {
            foreach (var m in piece.Materials)
            {
                if (!m.ShaderOptions.TryGetValue("BaseColorMultiply", out var multiply) || multiply != "False") continue;
                if (!m.Textures.TryGetValue("LayerMaskMap", out var mask) || !mask.EndsWith("/sh_red_lym.bntx", StringComparison.Ordinal)) continue;
                if (m.Floats.TryGetValue("LayerMaskScale1", out float scale) && scale <= 0) continue;
                if (!m.Textures.ContainsKey("BaseColorMap")) continue;
                m.Textures["BaseColorMap"] = "../../../share/common/sh_white_msk/sh_white_msk.bntx";
                notes.Add($"{m.Name}: not multiplied (BaseColorMultiply False): its layer colour over white");
            }
        }

        // ---- The material set ----

        // The material files a part's set names (.trmmt set field 1), or none.
        static List<string> MaterialFiles(byte[] table, string set)
        {
            try { return SvMaterialSwitch.Read(table, out _).FirstOrDefault(s => s.Name == set)?.MaterialFiles ?? new List<string>(); }
            catch (Exception) { return new List<string>(); }
        }

        // The set's material files over the part's own: each material they have replaces the same-named one (its textures,
        // values and integer parameters); the others stay (Mani's print file has no obj_drs_01).
        static void OverlayMaterials(Func<string, byte[]> read, string trmdl, List<string> files, ModelData piece, Part part, List<string> notes)
        {
            if (files.Count == 0) return;
            var own = FbTable.Root(read(trmdl)).Vector(3);
            if (own.Length == 0) return;
            string first = own.String(0);
            foreach (var file in files)
            {
                var data = read(file);
                if (data == null) { notes.Add($"{part.Kind}: set {part.Set}'s {file} is missing"); continue; }
                var names = new HashSet<string>();
                var list = FbTable.Root(data).Vector(1);
                for (int i = 0; i < list.Length; i++) if (list.Table(i).String(0) is string n) names.Add(n);
                // (read as the part's own material file: TrinityModelReader reads every value as it does for the part)
                Func<string, byte[]> mapped = f => f == first ? data : read(f);
                var over = TrinityModelReader.Read(trmdl, mapped, lod: -1);
                try { TrinityModelReader.ReadIntParameters(trmdl, mapped, over, uvIndices: true); } catch (Exception) { }
                try { TrinityModelReader.ReadIntParameters(trmdl, mapped, over); } catch (Exception) { }
                int replaced = 0;
                foreach (var m in over.Materials)
                {
                    if (!names.Contains(m.Name)) continue;
                    int at = piece.Materials.FindIndex(x => x.Name == m.Name);
                    if (at >= 0) piece.Materials[at] = m; else piece.Materials.Add(m);
                    replaced++;
                }
                notes.Add($"{part.Kind}: set {part.Set}: {replaced} material(s) from {file}");
            }
        }

        // ---- The colour preset ----

        // A part's switches at the preset's values: each material parameter the switch value sets (Legends Z-A's switch
        // layout, field 10). Parameters into the part's materials: ints (BaseColorIndexN ...), floats, colours.
        static void ApplySwitches(byte[] table, Part part, Dictionary<(string kind, string sw), int> preset, ModelData piece, List<string> notes)
        {
            try
            {
                var sets = FbTable.Root(table).Vector(2);
                FbTable set = default;
                for (int s = 0; s < sets.Length; s++) if (sets.Table(s).String(0) == part.Set) { set = sets.Table(s); break; }
                if (set.IsNull && sets.Length > 0) set = sets.Table(0);
                if (set.IsNull) return;
                var switches = set.Vector(3);
                for (int w = 0; w < switches.Length; w++)
                {
                    var sw = switches.Table(w);
                    string name = sw.String(0);
                    if (name == null) continue;
                    // (a switch the preset leaves out stands at 0: Mani's phone, vis_drs_00, stays in his pocket)
                    if (!preset.TryGetValue((part.Kind, name), out int value)) value = 0;
                    var values = sw.Table(10);
                    if (values.IsNull) { notes.Add($"{part.Kind}: switch {name} has no values"); continue; }
                    // Meshes shown by value (field 10's f2: [ { f0 mesh, f1 [shown per value] } ]): a mesh the value hides is
                    // left out (no clip of a battle set shows it again).
                    var shown = values.Vector(2);
                    int hidden = 0;
                    for (int i = 0; i < shown.Length; i++)
                    {
                        var e = shown.Table(i);
                        var v = e.Vector(1);
                        if (e.String(0) == null || v.Length == 0) continue;
                        bool on = v.U8(Math.Min(value, v.Length - 1)) != 0;
                        if (!on) hidden += piece.Meshes.RemoveAll(m => m.Name == e.String(0));
                    }
                    if (hidden > 0) notes.Add($"{part.Kind}: {name} = {value} hides {hidden} mesh(es)");
                    var materials = values.Vector(1);
                    int set_ = 0;
                    for (int i = 0; i < materials.Length; i++)
                    {
                        var entry = materials.Table(i);
                        var m = piece.Materials.FirstOrDefault(x => x.Name == entry.String(0));
                        if (m == null) continue;
                        var ints = entry.Vector(4);
                        for (int k = 0; k < ints.Length; k++)
                        {
                            var p = ints.Table(k);
                            var v = p.Vector(1);
                            if (p.String(0) != null && value < v.Length) { m.Ints[p.String(0)] = v.I32(value); set_++; }
                        }
                        var floats = entry.Vector(1);
                        for (int k = 0; k < floats.Length; k++)
                        {
                            var p = floats.Table(k);
                            var v = p.Vector(1);
                            if (p.String(0) != null && value < v.Length) { m.Floats[p.String(0)] = v.F32(value); set_++; }
                        }
                        var colours = entry.Vector(3);
                        for (int k = 0; k < colours.Length; k++)
                        {
                            var p = colours.Table(k);
                            var v = p.Vector(1);
                            if (p.String(0) == null || value >= v.Length) continue;
                            int at = v.StructAt(value, 16);
                            var b = v.Buffer;
                            m.Colors[p.String(0)] = new Vector4(BitConverter.ToSingle(b, at), BitConverter.ToSingle(b, at + 4), BitConverter.ToSingle(b, at + 8), BitConverter.ToSingle(b, at + 12));
                            set_++;
                        }
                        if (entry.Vector(2).Length > 0) notes.Add($"{part.Kind}: switch {name} on {m.Name} has {entry.Vector(2).Length} parameter(s) of a kind not read (field 2)");
                    }
                    if (materials.Length > 0) notes.Add($"{part.Kind}: {name} = {value}: {set_} parameter(s)");
                }
            }
            catch (Exception e) { notes.Add($"{part.Kind}: colour switches unreadable ({e.GetType().Name})"); }
        }
    }
}
