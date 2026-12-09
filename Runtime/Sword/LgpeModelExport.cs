using System;
using System.Collections.Generic;
using System.Linq;
using PokeModelExporter.Model;
using PokeModelExporter.Scarlet;

namespace PokeModelExporter.Sword
{
    // A Let's Go Pikachu / Eevee Pokemon as its own model (lgpe1 2026-12-08, owner: Let's Go between Sword/Shield and Ultra
    // Sun/Moon, for what the others lack: Rattata, Raticate and their Alola and female forms, Spearow, Fearow, Paras, Parasect,
    // and the partners Pikachu-Starter / Eevee-Starter from their own bd models), written as Sword/Shield's are
    // (SwshModelExport: a GLB + actor.json, clips renamed to Scarlet/Violet's names) with what differs (LgpeGame's reading):
    //   - joint numbers count every bone (palette 2, as Sword/Shield's people: Let's Go's bones carry no is_skin field and
    //     Rattata's tail tip, bone 56 of 62, is joint 56);
    //   - the eyes are an atlas of lids and whites with see-through holes over an iris layer (Eye_col over Iris_col, the
    //     material's SwitchPriority): the iris is baked into each cell of the kept atlas (SwshMaterials.Bake faceLayers);
    //   - the partners' dress-up meshes (hair00-07: the hats' hair, <id>_00 / _01_tailSkin_vis: the male's / female's tail)
    //     are hidden at rest and their visibility taken out of the clips (the game sets them from the save, not the clips:
    //     every battle clip keys both tails on); the key's gender shows its tail;
    //   - no battle heights (the config's fields 8 / 9 aren't Sword/Shield's model / battle heights here).
    // allClips (export-all 2026-12-09, owner: a user making his own game in Unreal needs every animation): every clip of the
    // archive under the game's own name (ba*, fi*, kw*, ri*, ev*, eye01 / mouth01...), loops and events as the files say,
    // on the same skeleton in the same model.glb (SwshModelExport.Dialect.AllClips); false: PokeSim's curated set, unchanged.
    // Version: the output's (PokeSim's GameModels.LgpeStamp: Let's Go's models reconvert when it changes).
    public static class LgpeModelExport
    {
        public const int Version = 2; // (2, padnon1: the iris under every cell at its rest place: Lapras's and Rattata's right eye)

        public static SwshModelExport.Result Export(LgpeGame game, LgpeGame.Model model, int species, int form, int gender, bool shiny, Action<string> log = null, bool allClips = false)
        {
            var pack = game.OpenPack(model, log) ?? throw new InvalidOperationException(model.Archive + " missing");
            string own = model.Short.Substring(0, 6), tail = gender == 1 ? own + "_01_tailSkin_vis" : own + "_00_tailSkin_vis";
            bool Dressup(string mesh) => model.Partner && mesh != null && mesh.EndsWith("_vis", StringComparison.Ordinal);
            var dialect = new SwshModelExport.Dialect
            {
                Game = LgpeGame.Game,
                ModelKey = "lgpeModel",
                Palette = 2,
                FaceLayers = true,
                Heights = false,
                AllClips = allClips,
                Shiny = shiny && !model.Partner,
                ClipVisibility = mesh => !Dressup(mesh),
                HiddenAtRest = mesh => Dressup(mesh) && mesh != tail,
                Faces = model.Partner ? m => PartnerEyes(m, species) : (Func<ModelData, IEnumerable<SvAnimController.FaceLayer>>)null,
            };
            return SwshModelExport.Export(pack, species, form, gender, shiny, log, null, dialect);
        }

        // A partner's eye clip (zz9999_eye01, 401 frames at 60 fps) is a library of held poses in 20-frame blocks, not a blink:
        // its lids' bones and eyelid meshes per block, the same nine faces on both (renders of each block, lgpe1:
        // H:\PokeSimWork\lgpe1\proof\pika\pika_blocks.png, eevee\eevee_blocks.png; 0-19 open, then 20-39 half-lidded on
        // Pikachu, 40-59 gently shut, 60-79 squeezed, 80-99 angry on Pikachu, 100-119 happy ^^, 120-139 worried, 140-159 shut flat,
        // 160-179 half-lidded on Eevee, 180-199 angry). The face layer takes open, half-lidded and the flat shut; the blink holds
        // the shut block (from its first frame to its last) and goes back to open.
        static readonly Dictionary<int, (int Open, int Half, int Shut)> PartnerEyeBlocks = new Dictionary<int, (int, int, int)>
        {
            [25] = (10, 30, 150),
            [133] = (10, 170, 150),
        };

        static IEnumerable<SvAnimController.FaceLayer> PartnerEyes(ModelData model, int species)
        {
            var clip = model.Animations.FirstOrDefault(a => a.Name == "08000_eye01") ?? model.Animations.FirstOrDefault(a => a.Name == "eye01");
            if (clip == null || !PartnerEyeBlocks.TryGetValue(species, out var b)) yield break;
            float n = Math.Max(1, clip.FrameCount - 1);
            var eye = new SvAnimController.FaceLayer { Name = "eye01", Clip = clip.Name, Parameter = "eye_int" };
            eye.Poses.Add(new SvAnimController.FacePose { Name = "open", Value = 1, Time = b.Open / n });
            eye.Poses.Add(new SvAnimController.FacePose { Name = "halfclose", Value = 2, Time = b.Half / n });
            eye.Poses.Add(new SvAnimController.FacePose { Name = "close", Value = 3, Time = b.Shut / n });
            eye.Blink.Add(new SvAnimController.FaceSegment { From = (b.Shut - 9) / n, To = (b.Shut + 9) / n, Speed = 2.5f });
            yield return eye;
        }
    }
}
