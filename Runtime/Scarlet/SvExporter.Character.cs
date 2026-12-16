using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using PokeModelExporter.Export;
using PokeModelExporter.Formats;
using PokeModelExporter.Model;

namespace PokeModelExporter.Scarlet
{
    public sealed partial class SvExporter
    {
        // A person's skeleton and clips (PokeSim retargets the trainer's motions onto players' VRM avatars): the model
        // (Scarlet/Violet's player body chara/model_pc_base/model/p0_base.trmdl is the skeleton alone, 75 bones, no
        // meshes) with the clips its motion folder's resource file lists (chara/motion_pc/base/p0_base.tracr) that the
        // filter keeps (by clip name: p0_00_01320_ballthrow01), each with its notifies (.traef). Root motion is left in
        // (a throw's step, a hop), segment scale compensation applied like on Pokemon. Null when the model isn't there.
        // resource: the motion folder's resource file by name when it isn't the model's (an NPC body playing the
        // player's clips: "p0_base").
        public static byte[] ExportCharacter(Func<string, byte[]> readArchive, string modelPath, string motionFolder, Func<string, bool> filter, out List<string> clips, string resource = null)
        {
            clips = new List<string>();
            int slash = modelPath.LastIndexOf('/');
            string folder = modelPath.Substring(0, slash + 1), file = modelPath.Substring(slash + 1);
            Func<string, byte[]> read = f => readArchive(folder + f);
            if (read(file) == null) return null;
            var model = TrinityModelReader.Read(file, read);
            if (!motionFolder.EndsWith("/")) motionFolder += "/";
            string named = resource ?? model.Name;
            var tracr = readArchive(motionFolder + named + ".tracr") ?? readArchive(motionFolder + named + "_base.tracr");
            var files = tracr != null ? TrinityAnimationReader.ClipNamesFromResource(tracr) : new List<string>();
            foreach (var clipFile in files)
            {
                string name = Path.GetFileNameWithoutExtension(clipFile);
                if (filter != null && !filter(name)) continue;
                var data = readArchive(motionFolder + Path.GetFileName(clipFile));
                if (data == null) continue;
                AnimationData anim;
                try { anim = TrinityAnimationReader.Read(data, name); }
                catch (Exception) { continue; }
                var traef = readArchive(motionFolder + Path.ChangeExtension(Path.GetFileName(clipFile), ".traef"));
                if (traef != null) try { anim.Events = TrinityAnimationReader.ReadEvents(traef); } catch (Exception) { }
                model.Animations.Add(anim);
                clips.Add(name);
            }
            ScaleCompensation.Apply(model);
            var baked = SvMaterialBaker.Bake(model, read);
            return GlbWriter.Write(model, baked.Textures, m => baked.Mappings[m.Name], null);
        }

        // A person's body for PokeSim's trainers (owner 2026-11-30: Scarlet/Violet's named characters and trainer classes as
        // the Showdown foes' bodies): the model (chara/model_uq/<set>/<id>.trmdl, chara/model_tr/...) with its skeleton (the
        // 74-bone cc_base rig every person shares, plus hair / cloth bones), meshes, textures baked like a Pokemon's
        // (engine maps on: PokeSim's SvMaterials draws them) and the face's blend shapes as glTF morph targets named
        // "region:shape" (TrinityModelReader morphs). No clips: the game plays the person's motion set as Humanoid curves
        // (TrainerMotions), the clips' __blendShape weights travelling with them. Null when the model isn't there.
        // PersonVersion: bump when this output changes (PokeSim's cache stamps the converted bodies with it).
        public const int PersonVersion = 3; // 3 (face1): the person's look-at (<id>.tralk) in the root extras "pokesimGaze"; 2: colour-only materials keep their colour (the eyelashes)

        // The GLB root extras' member with the person's look-at (face1; PokeSim's HumanoidFigure gaze reads it).
        public const string GazeKey = "pokesimGaze";

        // {"lookAt":{"bones":[{"name","yawLeft","yawRight","up","down"}...],"eyes":[{"bone","material",...}]}} from the
        // person's .tralk, or null without one.
        static string GazeJson(Func<string, byte[]> readArchive, string folder, string file)
        {
            string id = System.IO.Path.GetFileNameWithoutExtension(file);
            string motion = folder.Replace("/model_", "/motion_");
            byte[] tralk = null;
            foreach (var candidate in new[] { motion + id + ".tralk", motion + id + "_base.tralk", folder + id + ".tralk", folder + id + "_base.tralk" })
                if ((tralk = readArchive(candidate)) != null) break;
            var look = SvAnimController.ReadLookAtFile(tralk);
            if (look == null) return null;
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            string F(float v) => v.ToString("0.###", inv);
            string Q(string v) => "\"" + (v ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
            var bones = string.Join(",", look.Bones.Select(b => $"{{\"name\":{Q(b.Name)},\"yawLeft\":{F(b.YawLeft)},\"yawRight\":{F(b.YawRight)},\"up\":{F(b.Up)},\"down\":{F(b.Down)}}}"));
            var eyes = string.Join(",", look.Eyes.Select(e => $"{{\"bone\":{Q(e.Bone)},\"material\":{Q(e.Material)},\"yawLeft\":{F(e.YawLeft)},\"yawRight\":{F(e.YawRight)},\"up\":{F(e.Up)},\"down\":{F(e.Down)}}}"));
            return $"{{\"lookAt\":{{\"fade\":{F(look.MaxAngle)},\"bones\":[{bones}],\"eyes\":[{eyes}]}}}}";
        }

        public static byte[] ExportPerson(Func<string, byte[]> readArchive, string modelPath)
        {
            int slash = modelPath.LastIndexOf('/');
            string folder = modelPath.Substring(0, slash + 1), file = modelPath.Substring(slash + 1);
            Func<string, byte[]> read = f => readArchive(folder + f);
            if (read(file) == null) return null;
            var model = TrinityModelReader.Read(file, read, morphs: true);
            if (SvMaterialBaker.Layer5)
                try { TrinityModelReader.ReadIntParameters(file, read, model, uvIndices: true); }
                catch (Exception) { }
            ScaleCompensation.Apply(model);
            var baked = SvMaterialBaker.Bake(model, read, engineMaps: true);
            // (face1) its look-at: the person's own file beside its motion set (chara/motion_uq/<set>/<id>.tralk for a named
            // character, chara/motion_tr/<set>/ for a class): the head chain's and the eyeballs' limits, for PokeSim's gaze
            string gaze = GazeJson(readArchive, folder, file);
            if (gaze != null) (model.RootExtras ??= new Dictionary<string, string>())[GazeKey] = gaze;
            // A material painted by a colour alone (the eyelashes: no maps, BaseColor 0.01) keeps it (else it drew white).
            return GlbWriter.Write(model, baked.Textures, m =>
            {
                var map = baked.Mappings[m.Name];
                if (map.BaseColorFactor == null && !m.Textures.ContainsKey("BaseColorMap") && m.Colors.TryGetValue("BaseColor", out var c))
                    map.BaseColorFactor = new[] { c.X, c.Y, c.Z, c.W };
                return map;
            }, null);
        }
    }
}
