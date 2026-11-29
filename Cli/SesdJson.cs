using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

// sesd <GARC a/0/8/8> <index> --json <out.json>: an Ultra Sun/Moon battle sequence as a timeline (research): every command
// with its frames, what it is as far as it has been decoded (Docs/usum-research.md; PokeSim's CtrSequencePlayer), its
// typed arguments, and per frame which commands start, run and end. Labels are our reading of the format, not the game's.
static class SesdJson
{
    // Command -> what it does ("?" where only its argument layout is known).
    static readonly Dictionary<int, string> Names = new Dictionary<int, string>
    {
        [1] = "Pokemon placed in the scene's frame (who, offset cm)",
        [2] = "move a Pokemon (who, target, point, offset, rate, mirror, scale, rotate)",
        [3] = "Pokemon back to its place",
        [4] = "all Pokemon back to their places",
        [5] = "scale a Pokemon",
        [6] = "turn a Pokemon (who, degrees, relative, mirror)",
        [7] = "turn a Pokemon to face a target's point",
        [10] = "Pokemon shown / hidden",
        [12] = "all Pokemon shown / hidden",
        [13] = "second visibility switch (unused by us)",
        [14] = "Pokemon's own motion (who, motion: 16 = damage reaction, loop)",
        [15] = "Pokemon's own motion from a/0/8/7 (exclusive Z: the chained clip)",
        [18] = "the move's attack motion",
        [19] = "Pokemon motion speed (0 holds the pose)",
        [22] = "Pokemon colour blend (from RGBA, to RGBA)",
        [23] = "Z-Power aura",
        [25] = "sine offset back to 0",
        [26] = "sine offset (who, amplitude, phase, axis)",
        [27] = "Pokemon at its model's own size (1 / battle size factor)",
        [33] = "camera move in the field's frame (eye, look-at cm, fov, easing, relative)",
        [34] = "camera move (target, point, eye, look-at, fov, easing)",
        [36] = "default battle camera, tweened",
        [40] = "camera shake",
        [41] = "camera clip (environment, camera motion, target, point...)",
        [42] = "camera clip in the scene's frame",
        [43] = "camera clip attached to a node",
        [45] = "camera released (T: holds the clip's pose, F: back to the pose before it)", [48] = "camera clip speed (0 holds it)",
        [50] = "particle start (SPBD resource, emitter set)",
        [51] = "particle stop emitting",
        [53] = "particle position (group 1 effects: in front of the camera; others: field cm, T relative), tweened",
        [54] = "particle placed at a Pokemon (rate %, tweened over the record)",
        [57] = "particle scale",
        [58] = "particle turn",
        [59] = "particle facing a target's point",
        [61] = "particle on a scene model's joint",
        [62] = "particle follows a Pokemon",
        [63] = "particle on a named node",
        [69] = "load scene model (a/0/8/7 resource, layer)",
        [71] = "remove scene model",
        [72] = "scene model position (cm)",
        [73] = "scene model placed at a Pokemon (rate %, tweened over the record)",
        [75] = "scene model scale",
        [76] = "scene model turn",
        [79] = "scene model shown / hidden",
        [80] = "scene model on another model's joint",
        [81] = "scene model follows a Pokemon",
        [82] = "scene model attached to a node",
        [86] = "scene model material constant (material, index, RGB, alpha)",
        [87] = "scene light's direction (vector, mirrored on the far side, who)",
        [88] = "scene model motion (resource, loop, start frame)", [90] = "scene model motion speed (speed, 0; 0 holds)",
        [91] = "move name title card",
        [96] = "sound (id, start, volume, pan, pitch...)",
        [97] = "sound slot volume ramp",
        [98] = "sound slot pan ramp",
        [99] = "sound slot ramp",
        [104] = "sound placed in the scene",
        [101] = "Pokemon's cry (who)",
        [105] = "stop sound slot (fade frames)",
        [110] = "sound position (ignored by us)",
        [111] = "Pokemon's cry (who, volume, pitch, flag)",
        [112] = "voice by id (who, voice id, volume, pitch)",
        [118] = "damage moment: HP gauge drains",
        [120] = "defender recoil",
        [122] = "background fade (on, RGB, alpha) at once",
        [123] = "background fade colour over the record",
        [124] = "battle background on / off",
        [125] = "screen fade back in",
        [126] = "screen fade out to a colour",
        [131] = "Pokemon's own light",
        [133] = "model cluster start",
        [135] = "cluster position", [136] = "cluster at a Pokemon", [137] = "cluster offset", [138] = "cluster scale",
        [139] = "cluster turn", [140] = "cluster at a Pokemon's point + height", [141] = "cluster velocity from a centre",
        [142] = "cluster velocity along a direction", [143] = "cluster steering", [144] = "cluster random scale",
        [145] = "cluster random turn", [146] = "cluster scale curve", [147] = "cluster turn curve", [148] = "cluster floor",
        [149] = "cluster emission end",
        [152] = "trainer placed in the scene's frame",
        [154] = "trainer turned",
        [155] = "trainer shown",
        [156] = "every trainer shown / hidden",
        [159] = "trainer back to its own motion",
        [161] = "trainer scripted motion (resource, loop)",
        [162] = "trainer motion speed",
    };

    // Commands PokeSim's CtrSequencePlayer acts on (the rest are read and skipped).
    static readonly HashSet<int> Played = new HashSet<int>
    {
        1, 2, 3, 4, 5, 6, 7, 10, 12, 14, 15, 18, 19, 22, 23, 25, 26, 27, 33, 34, 36, 40, 41, 42, 43, 45, 48, 50, 51, 53, 54, 57, 58, 59, 61,
        62, 63, 69, 71, 72, 73, 75, 76, 79, 80, 81, 82, 86, 88, 90, 91, 96, 97, 98, 99, 101, 104, 105, 111, 112, 118, 120, 122, 123, 124, 125, 126,
        131, 133, 135, 136, 137, 138, 139, 140, 141, 142, 143, 144, 145, 146, 147, 148, 149, 152, 154, 155, 156, 159, 161, 162,
    };

    // The record's variant (b): when it plays.
    static string When(int variant) => variant switch
    {
        0 => "always", 10 => "singles", 11 => "doubles", 13 => "doubles", 20 => "attacker on the player's side",
        21 => "attacker on the foe's side", 23 => "defender on the foe's side", 60 => "attacker shiny", _ => "variant " + variant,
    };

    public static void Write(PokeModelExporter.Ctr.Sesd seq, int index, string path)
    {
        var recs = seq.Records.Select((r, i) => (r, i)).OrderBy(x => x.r.Start).ThenBy(x => x.i).ToList();
        using var stream = File.Create(path);
        using var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });
        w.WriteStartObject();
        w.WriteNumber("script", index);
        w.WriteNumber("version", seq.Version);
        w.WriteNumber("frames", seq.Length);
        w.WriteNumber("fps", 30);
        w.WriteString("note", "Labels are PokeSim's reading of the format (Docs/usum-research.md). 'played' = PokeSim's CtrSequencePlayer acts on it. Slot a = the model / particle / sound slot the command works on.");
        w.WriteStartArray("commands");
        foreach (var (r, i) in recs)
        {
            w.WriteStartObject();
            w.WriteNumber("id", i);
            w.WriteNumber("start", r.Start);
            w.WriteNumber("end", r.End);
            w.WriteNumber("cmd", r.Command);
            w.WriteString("what", Names.TryGetValue(r.Command, out var n) ? n : "?");
            w.WriteBoolean("played", Played.Contains(r.Command));
            w.WriteNumber("slot", r.Slot);
            w.WriteString("when", When(r.Variant));
            w.WriteNumber("flag", r.Flag);
            w.WriteStartArray("args");
            foreach (var a in r.Args)
            {
                switch (a)
                {
                    case float[] v: w.WriteStartArray(); foreach (var f in v) w.WriteNumberValue(f); w.WriteEndArray(); break;
                    case float f: w.WriteNumberValue(f); break;
                    case int k: w.WriteNumberValue(k); break;
                    case bool b: w.WriteBooleanValue(b); break;
                    case string s: w.WriteStringValue(s); break;
                    default: w.WriteNullValue(); break;
                }
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        w.WriteEndArray();

        // Per frame: what starts, what ends, and what is running (ids into "commands"). Only frames where something changes.
        w.WriteStartArray("timeline");
        int last = System.Math.Max(seq.Length, recs.Count == 0 ? 0 : recs.Max(x => x.r.End));
        string prev = null;
        for (int f = 0; f <= last; f++)
        {
            var starts = recs.Where(x => x.r.Start == f).Select(x => x.i).ToList();
            var ends = recs.Where(x => x.r.End == f && x.r.End != x.r.Start).Select(x => x.i).ToList();
            var running = recs.Where(x => x.r.Start <= f && f < x.r.End).Select(x => x.i).ToList();
            string key = string.Join(",", running);
            if (starts.Count == 0 && ends.Count == 0 && key == prev) continue;
            prev = key;
            w.WriteStartObject();
            w.WriteNumber("frame", f);
            w.WriteStartArray("starts");
            foreach (var x in starts) w.WriteStringValue($"{x}: cmd {seq.Records[x].Command} {Label(seq.Records[x])}");
            w.WriteEndArray();
            w.WriteStartArray("ends");
            foreach (var x in ends) w.WriteNumberValue(x);
            w.WriteEndArray();
            w.WriteStartArray("running");
            foreach (var x in running) w.WriteNumberValue(x);
            w.WriteEndArray();
            w.WriteEndObject();
        }
        w.WriteEndArray();
        w.WriteEndObject();
    }

    static string Label(PokeModelExporter.Ctr.Sesd.Record r) =>
        (Names.TryGetValue(r.Command, out var n) ? n : "?") + (Played.Contains(r.Command) ? "" : " [not played]") + (r.Variant != 0 ? $" ({When(r.Variant)})" : "");
}
