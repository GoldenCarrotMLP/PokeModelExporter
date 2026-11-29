using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using PokeModelExporter.Export;

namespace PokeModelExporter.Sword
{
    // Sword/Shield's signature-move cinematics: the sequences it plays instead of a move's usual one when the user is the
    // move's own Pokemon (bin/battle/waza/sequence/ewNNN[_n]_poke_only.bseq: Pyro Ball's ew780_poke_only plays Cinderace's
    // ba50_wideuse01, a 5 s clip with the fireball on its foot). The game's own table of which Pokemon that is isn't in
    // the RomFS (it isn't in battle/data_table or the pml tables: it's in the program), so the owner is found from the data:
    //   the Pokemon that learn the move by level-up (pml/waza_oboe) and, when the sequence plays a clip of the user, whose
    //   model has that clip. Pyro Ball: learnt by #815 only, whose pm0956_00_00 has ba50_wideuse01 -> Cinderace.
    // Moves no Pokemon learns by level-up come from a form change, which is the program's too: Zacian and Zamazenta
    // learn Iron Head (442) at 33 in both forms (wazaoboe entries 888 / 1185, 889 / 1186), and the Crowned form's Iron
    // Head becomes Behemoth Blade / Bash (Showdown's battle.ts does the same swap). Those owners are ours (FormChange);
    // the clip check below still applies (only the Crowned archives pm0938_12_00 / pm0939_12_00 have ba50_wideuse01).
    // ewNNN numbers are the moves' own (ew780 = move 780).
    public static class SwshSignatures
    {
        public sealed class Entry
        {
            public int Move;
            public string Sequence;                 // e.g. ew780_poke_only
            public int Length;                      // frames, 60 fps (the clips' clock)
            public List<(int Frame, string Clip)> Clips = new List<(int, string)>();
            public List<SwshSequence.Effect> Effects = new List<SwshSequence.Effect>();
            public List<(int Frame, string Event, int Side)> Sounds = new List<(int, string, int)>();
            public List<int> Syncs = new List<int>();
            public List<(int Species, int Form)> Owners = new List<(int, int)>();
            public List<string> OwnerModels = new List<string>(); // their archives' model names
            public bool ClipMissing;                // the owners' models lack the clip it plays (the effects alone)
        }

        // move -> the forms that get it by a form change (not in the files' learnsets).
        static readonly Dictionary<int, (int Species, int Form)[]> FormChange = new Dictionary<int, (int, int)[]>
        {
            // (the game loads ew781 when Zacian-Crowned uses Behemoth Blade: read in the emulator, 2026-11-17; the two
            // were the other way round here until then)
            [781] = new[] { (888, 1) }, // Behemoth Blade: Zacian-Crowned
            [782] = new[] { (889, 1) }, // Behemoth Bash: Zamazenta-Crowned
        };

        // move -> its owners when the learnsets name the wrong one (Pokemon Sword/Shield never plays the version itself). Water
        // Shuriken (594): only Accelgor learns it by level-up in Shield, but Accelgor's Water Shuriken reads the plain ew594
        // (emu1 2026-11-28, Shield in the research emulator: session 20261128-133010-sigA, cap_ew594_1, 3 hits, no blue flash);
        // ew594_poke_only is never read, and Greninja, whose version it is (the Battle Bond / Ash form's), isn't in Sword/Shield.
        // zs2 gave it to Greninja in every form (base, Bond, Ash). (zs6 2026-11-28, owner: "Actually its only greninja-ash who can
        // use the special animation since its the only model with shuriken on its back") Only Ash-Greninja: and it plays Ultra
        // Sun/Moon's own Water Shuriken (usg2: script 1057, UsumZClips.Signatures), so with those on, Shield's ew594_poke_only has
        // no owner again, as in Shield, and base / Battle Bond Greninja play the plain move. (Ultra Sun/Moon's signatures off:
        // Ash-Greninja keeps Shield's, effects only.)
        static readonly Dictionary<int, (int Species, int Form)[]> OwnerOverride = new Dictionary<int, (int, int)[]>
        {
            [594] = new[] { (658, 2) },
        };

        static readonly System.Text.RegularExpressions.Regex Name = new System.Text.RegularExpressions.Regex(@"^ew(\d+)(_\d+)?(_but)?_poke_only\.bseq$");

        public static List<Entry> Build(SwshGame game, Action<string> log = null)
        {
            var result = new List<Entry>();
            foreach (var kv in game.Folder("battle/waza/sequence", "*_poke_only.bseq"))
            {
                var m = Name.Match(kv.Key);
                if (!m.Success) continue;
                SwshSequence seq;
                try { seq = SwshSequence.Read(File.ReadAllBytes(kv.Value)); }
                catch (Exception e) { log?.Invoke($"{kv.Key}: {e.Message}"); continue; }
                var entry = new Entry
                {
                    Move = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture),
                    Sequence = Path.GetFileNameWithoutExtension(kv.Key),
                    Length = seq.Length,
                    Clips = seq.Clips().Distinct().ToList(),
                    Effects = seq.Effects(),
                    Sounds = seq.Sounds().ToList(),
                    Syncs = seq.Syncs().ToList(),
                };
                if (OwnerOverride.TryGetValue(entry.Move, out var given) && entry.Clips.Count == 0)
                {
                    // (usg2 2026-11-28) Ash-Greninja plays Ultra Sun/Moon's own Water Shuriken (script 1057, UsumZClips.Signatures)
                    // instead (UsumZClips.SignaturesOn off: Shield's, as before)
                    if (entry.Move == 594 && PokeModelExporter.Ctr.UsumZClips.SignaturesOn) given = given.Where(o => o != (658, 2)).ToArray();
                    foreach (var who in given) { entry.Owners.Add(who); entry.OwnerModels.Add(game.Find(who.Species, who.Form, 0)?.Name ?? "(not in Sword/Shield)"); }
                    result.Add(entry);
                    log?.Invoke($"{entry.Sequence}: move {entry.Move}, {entry.Length} frames, owners [{string.Join(", ", entry.Owners.Select(o => "#" + o.Species + (o.Form > 0 ? "-" + o.Form : "")))}] (our table)");
                    continue;
                }
                game.Learners.TryGetValue(entry.Move, out var learners);
                if ((learners == null || learners.Count == 0) && FormChange.TryGetValue(entry.Move, out var formChange))
                    learners = formChange.ToList();
                var found = new List<((int, int) Who, SwshGame.Model Model, bool HasClips)>();
                foreach (var who in learners ?? new List<(int, int)>())
                    if (game.Find(who.Species, who.Form, 0) is SwshGame.Model model)
                        found.Add((who, model, entry.Clips.All(c => game.HasClip(model, c.Clip))));
                // A sequence that plays the user's clip belongs to the learners whose model has it; when none has it (the
                // game's Overdrive asks Toxtricity for a ba50_wideuse01 it doesn't have), to every learner, effects only.
                bool any = found.Exists(f => f.HasClips);
                entry.ClipMissing = entry.Clips.Count > 0 && !any;
                foreach (var f in found)
                    if (f.HasClips || !any)
                    {
                        entry.Owners.Add(f.Who);
                        entry.OwnerModels.Add(f.Model.Name);
                    }
                result.Add(entry);
                log?.Invoke($"{entry.Sequence}: move {entry.Move}, {entry.Length} frames, clips [{string.Join(", ", entry.Clips.Select(c => c.Clip + "@" + c.Frame))}], " +
                    $"owners [{string.Join(", ", entry.Owners.Select(o => "#" + o.Species + (o.Form > 0 ? "-" + o.Form : "")))}]{(entry.ClipMissing ? " (their models lack the clip)" : "")} (learnt by {learners?.Count ?? 0})");
            }
            return result;
        }

        public static string ToJson(List<Entry> entries, string stamp)
        {
            var w = new JsonWriter();
            w.BeginObject().Name("version").Value(1).Name("stamp").Value(stamp).Name("moves").BeginArray();
            foreach (var e in entries)
            {
                w.BeginObject().Name("move").Value(e.Move).Name("sequence").Value(e.Sequence).Name("frames").Value(e.Length).Name("fps").Value(60);
                w.Name("clips").BeginArray();
                foreach (var c in e.Clips) w.BeginObject().Name("frame").Value(c.Frame).Name("clip").Value(c.Clip).EndObject();
                w.EndArray();
                w.Name("owners").BeginArray();
                for (int i = 0; i < e.Owners.Count; i++)
                    w.BeginObject().Name("species").Value(e.Owners[i].Species).Name("form").Value(e.Owners[i].Form).Name("model").Value(e.OwnerModels[i]).EndObject();
                w.EndArray();
                if (e.ClipMissing) w.Name("clipMissing").Value(true);
                WriteTimeline(w, e);
                w.EndObject();
            }
            w.EndArray().EndObject();
            return w.ToString();
        }

        // The move's timeline as PokeSim reads it (actor.json's "moves", the index): frames at 60 fps.
        public static void WriteTimeline(JsonWriter w, Entry e)
        {
            w.Name("effects").BeginArray();
            foreach (var f in e.Effects)
            {
                w.BeginObject().Name("name").Value(f.Name).Name("start").Value(f.Start).Name("end").Value(f.End).Name("track").Value(f.Track);
                if (f.Bone != null) w.Name("bone").Value(f.Bone);
                if (f.Side != 0) w.Name("side").Value(f.Side);
                if (Math.Abs(f.Scale - 1) > 1e-4f) w.Name("scale").Value(f.Scale);
                w.EndObject();
            }
            w.EndArray();
            w.Name("sounds").BeginArray();
            foreach (var s in e.Sounds)
            {
                w.BeginObject().Name("frame").Value(s.Frame).Name("event").Value(s.Event);
                if (s.Side != 0) w.Name("side").Value(s.Side);
                w.EndObject();
            }
            w.EndArray();
            w.Name("syncs").BeginArray();
            foreach (var s in e.Syncs) w.Value(s);
            w.EndArray();
        }
    }
}
