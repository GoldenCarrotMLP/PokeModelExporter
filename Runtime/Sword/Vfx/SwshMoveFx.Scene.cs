using System;
using System.Collections.Generic;
using System.Linq;

namespace PokeModelExporter.Sword.Vfx
{
    // Wave 5 (2026-11-18, scenemodels): the sequences' scene models (command 120) and the commands that move, animate and
    // colour them, read from their handlers (S\w5\sweep-a\report.md section 2 / 6, S\audit\handlers_b2/b3.json) [code]:
    //   120 (0x8f6af00): a .gfbmdl as a scene model in group = the record's slot (ctx+0x640[slot]), made at the field's
    //       origin; +256 one per target (singles: one); a range of 2+ frames tears it down after trunc(d / 2) game frames
    //       (0x8eb3ba0 / 0x8edf170); +260 render mode, +268 / +272 light and shading sets (not played).
    //   An object "m<slot>" per 120 ("model": "swsh:<path under bin/>"; a cmn_locator has none: its only bones, Top /
    //   Origin / locator, sit at its own transform). The twins of the effect-slot commands on it:
    //   124 = 98 (Swsh/EffectMove), 125 = 99 (the placement), 126 = 100 (a side's place), 128 = 104 (SetScale),
    //   129 = 105 (SetRotation), 130 = 106 (face a Pokemon), 132 = 108 (Swsh/EffectTurn), 155 = 118 (Swsh/EffectBob),
    //   136 = 111 (rides a Pokemon's anchor), 137 = 112 (rides a Pokemon's bone), 134 shown / hidden (Model/SetVisibility),
    //   148 binds an animation set (its config's motion, named as the config: Animation/SetTrigger {Clip}), 151 plays a
    //   motion by name, 150 its speed, 144 / 145 a material's colour / number, set or tweened linearly (Swsh/ModelMaterial), 123 every
    //   scene model of the slot gone (and the Pokemon riding them let go).
    //   110 (0x8ecd150 -> 0x8eccec0): effect instance i of the record's slot rides bone `name` of scene model i of slot +0,
    //       +36 follow position, +40 follow rotation, +44 a third flag (scale, partial: not played), +48 offset (cm),
    //       +60 turn (degrees); -1 lets go (Swsh/AttachModel). Before wave 5 played as the locator's 125 copied onto the effect.
    //   30 (0x8f639f0 -> 0x8ecd150): a Pokemon rides a scene model's bone: who, group (-1 lets go), bone (32), +40 / +44 / +48
    //       follow flags, +52 offset (cm), +64 turn (Swsh/RideModel: Moongeist Beam's Lunala on its locator 0-78).
    // SceneModels = false (SWSH_SCENEMODELS=0): as before wave 5 (no models; 110 as the 125 copy, 125 on a stand-in).
    public static partial class SwshMoveFx
    {
        public static bool SceneModels = Environment.GetEnvironmentVariable("SWSH_SCENEMODELS") != "0";

        sealed class SceneCtx
        {
            public List<SwshSequence.Record> Records;
            public List<Obj> Objects;
            public Func<string, Obj> Named;
            public Func<Obj, SwshSequence.Record, string, bool, Cmd> Add;
            public Func<SwshSequence.Record, List<Obj>> ParticlesOf;
            public Action<Obj, SwshSequence.Record, int> Position;
            public int From, To;
        }

        // The model a 120 names, as the engine asks for it ("swsh:battle/waza/model/x/x.gfbmdl"); null for a locator.
        static string ScenePath(SwshSequence.Record r)
        {
            string p = r.Text(0, 256).Replace('\\', '/');
            int bin = p.IndexOf("/bin/", StringComparison.Ordinal);
            if (bin >= 0) p = p.Substring(bin + 5);
            if (p.Length == 0 || !p.EndsWith(".gfbmdl", StringComparison.OrdinalIgnoreCase)) return null;
            return p;
        }

        static bool IsLocator(string path) => path != null && System.IO.Path.GetFileNameWithoutExtension(path) == "cmn_locator";

        // One object per 120 (before the record loop, so every later command finds it).
        static void CreateScenes(SceneCtx x)
        {
            var count = new Dictionary<int, int>();
            foreach (var r in x.Records.Where(r => r.Command == 120))
            {
                string path = ScenePath(r);
                if (path == null) continue;
                count[r.Slot] = count.TryGetValue(r.Slot, out var n) ? n + 1 : 1;
                var o = new Obj { Name = count[r.Slot] == 1 ? "m" + r.Slot : $"m{r.Slot}_{count[r.Slot]}", Slot = r.Slot, Start = r.Start, Side = (int)r.Conditions[1], Scene = true };
                if (!IsLocator(path)) o.Model = "swsh:" + path;
                x.Objects.Add(o);
                // (made at the field's origin in the field's frame [code: 0x8edee20]; Swsh/SceneInit on the engine's side)
                x.Add(o, r, "Swsh/SceneInit", false);
                if (o.Model != null) x.Add(o, r, "Model/SetVisibility", false).P("Visibility", true);
                if (r.End - r.Start >= 2)
                {
                    int gone = r.Start + 2 * ((r.End - r.Start) / 2);
                    if (gone <= x.To) Gone(x, o, r, gone);
                }
            }
        }

        // A scene model torn down at `frame` (its range's end, 123): hidden, and whatever rides it let go.
        static void Gone(SceneCtx x, Obj o, SwshSequence.Record r, int frame)
        {
            var c = new Cmd { Type = o.Model != null ? "Model/SetVisibility" : "Swsh/SceneInit", Start = frame - x.From };
            if (o.Model != null) c.P("Visibility", false); else c.P("Gone", true);
            if (r.Conditions[1] != 0) c.P("Side", (int)r.Conditions[1]);
            o.Commands.Add(c);
            var gone = new Cmd { Type = "Swsh/SceneGone", Start = frame - x.From }.P("Model", o.Name);
            if (r.Conditions[1] != 0) gone.P("Side", (int)r.Conditions[1]);
            x.Named("Screen").Commands.Add(gone);
        }

        // The scene objects a slot's command belongs to: the latest made by then (of the same side).
        static List<Obj> ScenesOf(SceneCtx x, SwshSequence.Record r, int slot)
        {
            int side = (int)r.Conditions[1];
            var mine = x.Objects.Where(o => o.Scene && o.Slot == slot && (side == 0 || o.Side == 0 || o.Side == side)).ToList();
            if (mine.Count == 0) return mine;
            int start = mine.Where(o => o.Start <= r.Start).Select(o => o.Start).DefaultIfEmpty(mine.Min(o => o.Start)).Max();
            return mine.Where(o => o.Start == start).ToList();
        }

        // A scene command; false when it isn't one (or there's no scene model for it: the record loop's own cases then).
        static bool SceneCommand(SceneCtx x, SwshSequence.Record r)
        {
            switch (r.Command)
            {
                case 120: return true; // (CreateScenes)
                case 110:
                {
                    int slot = r.Int(0);
                    if (slot < 0)
                    {
                        foreach (var o in x.ParticlesOf(r)) x.Add(o, r, "Swsh/AttachModel", false).P("Release", true);
                        return true;
                    }
                    var models = ScenesOf(x, r, slot);
                    if (models.Count == 0) return false;
                    foreach (var o in x.ParticlesOf(r))
                    {
                        var m = models.FirstOrDefault(s => s.Side == 0 || o.Side == 0 || s.Side == o.Side) ?? models[0];
                        x.Add(o, r, "Swsh/AttachModel", false).P("Model", m.Name).P("Bone", r.Text(4, 32))
                            .P("FollowPosition", r.Int(36) != 0).P("FollowRotation", r.Int(40) != 0).P("FollowScale", r.Int(44) != 0)
                            .P("Offset", Metres(r, 48)).P("Rotation", new[] { r.Float(60), XSign * r.Float(64), XSign * r.Float(68) });
                    }
                    return true;
                }
                case 30:
                {
                    string who = Who(r.Int(0));
                    if (who == null) return true;
                    int group = r.Int(4);
                    if (group < 0) { x.Add(x.Named(who), r, "Swsh/RideModel", false).P("Release", true); return true; }
                    var models = ScenesOf(x, r, group);
                    if (models.Count == 0) return true;
                    x.Add(x.Named(who), r, "Swsh/RideModel", false).P("Model", models[0].Name).P("Bone", r.Text(8, 32))
                        .P("FollowPosition", r.Int(40) != 0).P("FollowRotation", r.Int(44) != 0).P("FollowScale", r.Int(48) != 0)
                        .P("Offset", Metres(r, 52)).P("Rotation", new[] { r.Float(64), XSign * r.Float(68), XSign * r.Float(72) });
                    return true;
                }
                case 123:
                    foreach (var o in x.Objects.Where(o => o.Scene && o.Slot == r.Slot && o.Start <= r.Start).ToList()) Gone(x, o, r, r.Start);
                    return true;
                case 124: case 125: case 126: case 128: case 129: case 130: case 132: case 134: case 136: case 137:
                case 144: case 145: case 148: case 150: case 151: case 155:
                    break;
                default:
                    return false;
            }
            var scenes = ScenesOf(x, r, r.Slot);
            if (scenes.Count == 0) return r.Command != 125; // (125 on no scene model: the record loop's stand-in for 101)
            foreach (var o in scenes)
            {
                switch (r.Command)
                {
                    case 124: // = 98 [code 0x8f6ca50]: xyz (cm), +12 relative, +16 easing, +20..+28 the axes it moves
                        x.Add(o, r, "Swsh/EffectMove", true).P("Translation", Metres(r, 0)).P("Relative", r.Int(12) != 0).P("OwnFrame", false)
                            .P("SwshGameEase", r.Int(16)).P("Axes", new float[] { r.Int(20) != 0 ? 1 : 0, r.Int(24) != 0 ? 1 : 0, r.Int(28) != 0 ? 1 : 0 });
                        break;
                    case 125: // = 99, the placement on a Pokemon's anchor
                        x.Position(o, r, r.Start);
                        break;
                    case 126: // = 100 [code]: field place id, offset, +20 own frame
                        x.Add(o, r, "GameObject/SetTranslation", true).P("Target", r.Int(0) == 1 ? "DEF" : "ATK").P("Node", "origin")
                            .P("Translation", Metres(r, 4)).P("TransformType", 1).P("SwshEase", 0).P("Moved", true)
                            .P("SwshSide", r.Int(0)).P("SwshSideTurn", r.Int(20) != 0);
                        break;
                    case 128: // = 104 [code 0x8f6d5d0]: xyz, +12 relative, +16 easing
                        x.Add(o, r, "GameObject/SetScale", true).P("Scale", new[] { r.Float(0), r.Float(4), r.Float(8) }).P("isRelative", r.Int(12) == 1)
                            .P("SwshEase", 0).P("SwshGameEase", r.Int(16));
                        break;
                    case 129: // = 105 [code 0x8f6d8c0]: degrees, +12 relative, +16 easing
                        x.Add(o, r, "GameObject/SetRotation", true).P("Rotation", new[] { r.Float(0), XSign * r.Float(4), XSign * r.Float(8) })
                            .P("SwshEase", 0).P("SwshRelative", r.Int(12) == 1).P("SwshGameEase", r.Int(16));
                        break;
                    case 130: // = 106: who, anchor, +8 yaw (degrees), +12 pitch too, +16 easing
                    {
                        string target = Who(r.Int(0));
                        if (target == null) break;
                        x.Add(o, r, "GameObject/SetRotationtoTarget", true).P("Target", target).P("Node", Anchor(r.Int(4)))
                            .P("SwshYaw", r.Float(8)).P("SwshPitch", r.Int(12) != 0).P("SwshGameEase", r.Int(16));
                        break;
                    }
                    case 132: // = 108 [code 0x8f6e2b0]: the second rotation (degrees), +12 relative, +16 easing
                        x.Add(o, r, "Swsh/EffectTurn", true).P("Rotation", new[] { r.Float(0), XSign * r.Float(4), XSign * r.Float(8) })
                            .P("Relative", r.Int(12) != 0).P("SwshGameEase", r.Int(16));
                        break;
                    case 155: // = 118 [code 0x8f70f40]: the sine bob on the attach offset
                        x.Add(o, r, "Swsh/EffectBob", true).P("From", r.Float(0) * Unit).P("To", r.Float(4) * Unit)
                            .P("Phase0", r.Float(8)).P("Phase1", r.Float(12)).P("Axis", r.Int(16));
                        break;
                    case 134: // shown / hidden [code 0x8f6e970]
                        if (o.Model != null) x.Add(o, r, "Model/SetVisibility", false).P("Visibility", r.Int(0) != 0);
                        break;
                    case 136: // = 111 [code 0x8ecd550]: on / off, who, anchor id, offset (cm), two follow flags
                    {
                        if (r.Int(0) == 0) { x.Add(o, r, "GameObject/AttachTransform", false).P("Release", true); break; }
                        string target = Who(r.Int(4));
                        if (target == null) break;
                        x.Add(o, r, "GameObject/AttachTransform", false).P("Target", target).P("Node", CodeAnchor(r.Int(8))).P("Anchor", r.Int(8))
                            .P("SwshAnchorOffset", Metres(r, 12)).P("Moved", true);
                        break;
                    }
                    case 137: // = 112 [code 0x8ecd760]: on / off, who, the Pokemon's bone (32), offset (cm), two follow flags
                    {
                        if (r.Int(0) == 0) { x.Add(o, r, "GameObject/AttachTransform", false).P("Release", true); break; }
                        string target = Who(r.Int(4));
                        if (target == null) break;
                        var attach = x.Add(o, r, "GameObject/AttachTransform", false).P("Target", target).P("Node", Bone(r.Text(8, 32))).P("Moved", true);
                        if (r.Int(52) != 0) attach.P("SwshTurnWithBone", true).P("SwshBoneOffset", Metres(r, 40));
                        break;
                    }
                    case 144: // a material's colour (vec3), set or tweened linearly [code]
                    case 145: // a material's number
                    {
                        var c = x.Add(o, r, "Swsh/ModelMaterial", true).P("Material", r.Text(0, 32)).P("Param", r.Text(32, 32));
                        if (r.Command == 144) c.P("Color", new[] { r.Float(64), r.Float(68), r.Float(72) }); else c.P("Value", r.Float(64));
                        break;
                    }
                    case 148: // the animation set: its config's motion (each of battle/waza/model/anm's configs names one, as itself)
                    {
                        string set = System.IO.Path.GetFileNameWithoutExtension(r.Text(0, 256).Replace('\\', '/'));
                        if (!string.IsNullOrEmpty(set)) x.Add(o, r, "Animation/SetTrigger", false).P("Clip", set);
                        break;
                    }
                    case 150: // the motion's speed [code 0x8f70a10 -> 0x8aa0550: anim player +0x40c]; data 0.1-3
                        x.Add(o, r, "Animation/SetMasterSpeed", false).P("Speed", r.Float(0));
                        break;
                    case 151: // a motion by name
                    {
                        string motion = r.Text(0, 64);
                        if (motion.Length > 0) x.Add(o, r, "Animation/SetTrigger", false).P("Clip", motion);
                        break;
                    }
                }
            }
            return true;
        }
    }
}
