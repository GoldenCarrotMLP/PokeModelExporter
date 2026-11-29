using System;
using System.Collections.Generic;
using System.Text;

namespace PokeModelExporter.Sword.Vfx
{
    // What the decoded .bseq commands are, by their index in the files' command type table (the same 385 types in
    // every file; the names are only stored as hashes, so these are our own names from reading the moves).
    // Layout letters: i int, f float, v three floats, c four floats (a colour), sN a string of N bytes, ? an unread word.
    // "who" is 0 the user, 1 the target (other values: partners, the whole side; not mapped yet). Positions are in
    // centimetres from an anchor of who (anchor ids: 0, 2, 5, 13, 15, 31 seen; 5 = the body centre, 13 = the feet?).
    // Confidence: "sure" = read off names/paths/strings, "likely" = fits every file looked at, "guess" = a hypothesis.
    public static class SwshSequenceCommands
    {
        public sealed class Info
        {
            public string Name, Layout, Note, Confidence;
        }

        public static readonly Dictionary<int, Info> Known = new Dictionary<int, Info>
        {
            [5] = I("pokemon home", "ii", "(who, easing): place, facing, scale 1, pivot and offsets 0, set or tweened (0x8e753b0)", "sure"),
            [10] = I("turn to face", "iiifi", "(who turns, who faced, anchor, extra yaw, easing): yaw toward the anchor within 180 degrees (0x8f61420)", "sure"),
            [14] = I("object state", "ii", "(who, value) at start / end", "guess"),
            [15] = I("bystanders visible", "i", "(visible): every Pokemon but the user and its targets (0x8f62150)", "sure"),
            [18] = I("reaction motion", "ii", "(who, motion id): 16 at the hit frame = the target's damage motion", "likely"),
            [19] = I("play clip", "is64i", "(who, clip name e.g. to_ba50_wideuse01, ?)", "sure"),
            [23] = I("attack motion", "ii", "(who, motion id): Flamethrower 0 41, Pyro Ball 0 34; SV's AttackMotion", "likely"),
            [24] = I("motion speed", "iif", "(who, mode, value): 0.1 freezes the user's kick, 1 restores", "guess"),
            [28] = I("model tint", "icc", "(who, colour from, colour to) over the record's frames; alpha = strength", "likely"),
            [32] = I("model shake", "iffffii", "(who, amplitude x, y, z?, frequency, ?, ?) over the record", "likely"),
            [42] = I("motion config", "is256", "(who, .gfbanmcfg path) for a scene model", "sure"),
            [50] = I("camera move", "iivvfiiiiiiiiiiii", "(who, anchor, eye cm, target cm, fov or 0, 100, ..., easing) over the record", "likely"),
            [52] = I("camera begin", "i", "", "guess"),
            [53] = I("camera end", "i", "", "guess"),
            [57] = I("rumble?", "fffiii", "slot of its own; peaks at impacts", "guess"),
            [58] = I("camera roll?", "ffiii", "(angle, ?, ...) beside camera moves", "guess"),
            [59] = I("camera clip", "s256s256?", "(.gfbcam, .gfbcama)", "sure"),
            [60] = I("camera clip", "s256s256?", "(.gfbcam, .gfbcama)", "sure"),
            [61] = I("camera clip", "is256s256", "(who, .gfbcam settings, .gfbcama keyed animation)", "sure"),
            [85] = I("camera clip", "is256s256", "(who, .gfbcam, .gfbcama)", "sure"),
            [95] = I("particle", "s256iiiiii", "(data:/bin/battle/waza/particle/<set>/<name>.ptcl, ..., 6, ...) alive start..end", "sure"),
            [96] = I("particle stop", "", "stops the slot's particle (emitters fade out)", "likely"),
            [98] = I("particle params", "fiiiiiiii", "(100 = rate %?, ...)", "guess"),
            [99] = I("position", "iiviiiiiiiiii", "(who, anchor, offset cm, 100, ..., easing): set, or move start..end", "likely"),
            [104] = I("scale", "vii", "(scale xyz, ?, ?), tweened over the record", "likely"),
            [105] = I("rotation", "vii", "(degrees xyz, ?, ?)", "guess"),
            [106] = I("face toward", "iiiii", "(who, anchor, ?, 1, ?)", "guess"),
            [112] = I("attach to bone", "iis32viii", "(follow, who, bone e.g. EffWideUse01, offset cm, ...)", "sure"),
            [120] = I("scene model", "s256iiiii", "(.gfbmdl path, ...)", "sure"),
            [144] = I("material colour", "s32s32fff", "(mesh, parameter e.g. RimColor, rgb)", "sure"),
            [145] = I("material value", "s32s32f", "(mesh, parameter e.g. RimPower, value)", "sure"),
            [148] = I("model motion config", "s256", "(.gfbanmcfg path)", "sure"),
            [157] = I("sound event", "s128", "Wwise event (Play_ew780_Ally / _EM by the user's side)", "sure"),
            [162] = I("sound bank", "s128", "Wwise bank to load (ew780, ew780_poke_only)", "sure"),
            [168] = I("sound event", "s128", "Wwise event on a sound slot (Play_eg_...)", "sure"),
            [183] = I("hit signal?", "iii", "(who, 1, 0) a few frames before the hit", "guess"),
            [185] = I("hit signal 2?", "ii", "(who, ?) at the hit", "guess"),
            [187] = I("reaction flag?", "ii", "(who, 1) at the hit", "guess"),
            [239] = I("trainer motion", "is64i", "(who, clip e.g. speak)", "likely"),
            [332] = I("camera shake on/off", "iiiiii", "(1 on / 0 off, ...)", "likely"),
            [333] = I("camera shake", "fffff", "(amplitude x, y, z, frequency?, ?) tweened over the record", "likely"),
            [334] = I("screen filter on/off", "ii", "", "likely"),
            [335] = I("screen colour", "ffffiii", "(r, g, b, amount, blend?, ...) tweened over the record", "likely"),
            [336] = I("screen effect 2 on/off", "ii", "", "guess"),
            [337] = I("screen effect 2", "fffffffff", "(strength, ...) radial blur or bloom?", "guess"),
            [340] = I("camera override begin", "iiiiiiiiiiii", "", "guess"),
            [341] = I("camera override end", "", "", "guess"),
            [349] = I("screen effect 3 on/off", "ii", "", "guess"),
            [350] = I("screen effect 3", "ffff", "(two small strengths): vignette / blur?", "guess"),
        };

        static Info I(string name, string layout, string note, string confidence) =>
            new Info { Name = name, Layout = layout, Note = note, Confidence = confidence };

        public static string Name(int command) => Known.TryGetValue(command, out var i) ? i.Name : $"cmd{command}";

        // The arguments as text: by the known layout, else as words (a word that reads as a float prints as one).
        public static string Format(SwshSequence.Record r)
        {
            string layout = Known.TryGetValue(r.Command, out var info) ? info.Layout : null;
            var sb = new StringBuilder();
            var a = r.Args;
            int p = 0;
            if (layout != null)
            {
                for (int k = 0; k < layout.Length && p < a.Length; k++)
                {
                    char t = layout[k];
                    if (sb.Length > 0) sb.Append(' ');
                    if (t == 's')
                    {
                        int n = 0;
                        while (k + 1 < layout.Length && char.IsDigit(layout[k + 1])) n = n * 10 + (layout[++k] - '0');
                        sb.Append('"').Append(r.Text(p, Math.Min(n, a.Length - p))).Append('"');
                        p += n;
                    }
                    else if (t == 'v' || t == 'c')
                    {
                        int n = t == 'v' ? 3 : 4;
                        sb.Append('(');
                        for (int j = 0; j < n; j++) sb.Append(j > 0 ? "," : "").Append(Num(r.Float(p + 4 * j)));
                        sb.Append(')');
                        p += 4 * n;
                    }
                    else if (t == 'f') { sb.Append(Num(r.Float(p))); p += 4; }
                    else { sb.Append(r.Int(p)); p += 4; }
                }
            }
            for (; p + 4 <= a.Length; p += 4) // the rest (or all of an unknown command) as words
            {
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(Word(a, p));
            }
            return sb.ToString();
        }

        static string Word(byte[] a, int p)
        {
            uint u = BitConverter.ToUInt32(a, p);
            if (u == 0) return "0";
            if (u < 0x100000 || u >= 0xFFF00000) return ((int)u).ToString();
            float f = BitConverter.ToSingle(a, p);
            if (Math.Abs(f) > 1e-4 && Math.Abs(f) < 1e7) return Num(f) + "f";
            return "0x" + u.ToString("x8");
        }

        static string Num(float f) => f.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
    }
}
