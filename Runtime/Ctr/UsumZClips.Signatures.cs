using System;
using System.Collections.Generic;
using System.Linq;
using PokeModelExporter.Export;

namespace PokeModelExporter.Ctr
{
    // Ultra Sun/Moon's Pokemon-specific signature scenes that neither Sword/Shield nor Scarlet/Violet has (usg1's research,
    // Docs/usum-research.md "Pokemon-specific move animations"): Battle.cro 0x39574 picks another script for these users. Each
    // script plays the Pokemon's own battle slots with command 14 (who, slot, loop); here they are chained on the script's frames
    // as one clip ("usum_sig<move>", like the exclusive Z-Moves' command 15 motions) on the target model and registered in
    // actor.json "usumSignatures" (ModelManifest reads them into Moves first, game "ultra-sun-moon", signature): PokeSim plays
    // the script with CtrSequencePlayer as the move's UsumSignature version.
    //   Water Shuriken, Ash-Greninja (pm0725_13): 1057, slot 12 (rangeattack01: the back shuriken into the hand); its own model.
    //   Dragon Ascent, Mega Rayquaza (pm0384_51): 1052, slots 12 then 13; onto Legends Z-A's model: 75 joints by name, the
    //     streamers by chain (the 3DS's LFeelerA01-29 on the head = Z-A's left_feeler_a + left_feeler_b_01-28; LFeelerB01-15 =
    //     left_feeler_c_01-15; the tail's LFeelerC01-11 = left_feeler_e_01-11; Z-A's own left_feeler_d and eyelids stay).
    // Necrozma Dusk Mane / Dawn Wings (1062 / 1063) take their clips from Sword/Shield instead (SwshSource.UsumSignatureClips:
    // Shield carries their own ba50_wideuse01, the same motions at 60 fps; owner 2026-11-28 "Lets do B, more faithful").
    public static partial class UsumZClips
    {
        public const string SignaturePrefix = "usum_sig";

        // Command 18's motion codes (the move kind's motion) as battle slots, as far as read: 41 (Flamethrower, Hyper Beam, Shadow
        // Ball, Water Shuriken) = slot 12, rangeattack01 (usg1: Ash-Greninja's slot 12 grabs the back shuriken, the 1057 motion).
        static readonly Dictionary<int, int> MotionCodeSlot = new Dictionary<int, int> { [41] = 12 };

        // Off: no signature clips (the models as before; part of their stamp: GameModels' " usumsig").
        public static bool SignaturesOn = true;

        static Dictionary<string, string> RayquazaStreamers()
        {
            var d = new Dictionary<string, string>();
            foreach (var (u, s) in new[] { ("L", "left"), ("R", "right") })
            {
                d[u + "FeelerA01"] = s + "_feeler_a";
                for (int i = 2; i <= 29; i++) d[$"{u}FeelerA{i:00}"] = $"{s}_feeler_b_{i - 1:00}";
                for (int i = 1; i <= 15; i++) d[$"{u}FeelerB{i:00}"] = $"{s}_feeler_c_{i:00}";
                for (int i = 1; i <= 11; i++) d[$"{u}FeelerC{i:00}"] = $"{s}_feeler_e_{i:00}";
            }
            return d;
        }

        public static readonly Entry[] Signatures =
        {
            new Entry(594, "Water Shuriken", "Greninja-Ash", "pm0725_13", 8227, 1057, null),
            new Entry(620, "Dragon Ascent", "Rayquaza-Mega", "pm0384_51", 4906, 1052, RayquazaStreamers()),
        };

        // (zs7 2026-11-28, owner: "use mega rayquaza dragon ascend from usum on the normal rayquaza?") A TEST, off by default (the
        // owner's call; Shield's own Dragon Ascent is base Rayquaza's version): base Rayquaza plays script 1052 too, with ITS OWN
        // Ultra Sun/Moon battle slots 12 / 13 (pm0384_00, a/0/9/4 entry 4897: 80 / 80 frames; Mega's are 80 / 90), which the game
        // never plays in 1052 (Battle.cro picks 1052 for form 1 only). PokeSim: SwshResearch.UsumBaseRayquaza (USUM_RAYQUAZA_BASE=1).
        public static bool BaseRayquaza = false;
        static readonly Entry BaseRayquazaEntry = new Entry(620, "Dragon Ascent", "Rayquaza", "pm0384_00", 4897, 1052, null);

        public static Entry SignatureFor(string species) =>
            !SignaturesOn ? null
            : BaseRayquaza && string.Equals(species, BaseRayquazaEntry.Species, StringComparison.OrdinalIgnoreCase) ? BaseRayquazaEntry
            : Signatures.FirstOrDefault(e => string.Equals(e.Species, species, StringComparison.OrdinalIgnoreCase));

        // The version of these clips (GameModels' stamp part " usumsig <n>").
        public const int SignatureVersion = 1;

        // actor.json "usumSignatures": { "<move>": { game, sequence (the script), clip, clipFrame (the script frame it starts at),
        // frames, fps 30, impact, signature, speedBaked (command 19's holds are in the clip: the player doesn't apply them) } }.
        public static Action<JsonWriter> SignatureManifest(Built b) => w =>
        {
            if (b == null || b.Attack == null) return;
            WriteSignature(w, b.Entry.Move, b.Entry.AttackScript, b.Attack, 0, b.AttackFrames, 30, b.Impact, speedBaked: true);
        };

        public static void WriteSignature(JsonWriter w, int move, int script, string clip, int clipFrame, int frames, int fps, int impact, bool speedBaked)
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            w.Name("usumSignatures").BeginObject()
                .Name(move.ToString(inv)).BeginObject()
                .Name("game").Value(Game).Name("sequence").Value(script.ToString(inv))
                .Name("clip").Value(clip).Name("clipFrame").Value(clipFrame).Name("frames").Value(frames).Name("fps").Value(fps)
                .Name("impact").Value(impact).Name("signature").Value(true).Name("speedBaked").Value(speedBaked)
                .EndObject().EndObject();
        }
    }
}
