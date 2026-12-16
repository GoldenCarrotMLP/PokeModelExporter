using System;
using System.Collections.Generic;
using System.Linq;

namespace PokeModelExporter.Wwise
{
    // A Wwise interactive-music theme as one stretch of audio with a loop (PokeSim's Boss Rush themes: Scarlet/Violet's and
    // Legends Z-A's battle music). Written from the public bank layout (bank version 140, as wwiser documents it):
    //   event -> Play -> a music switch container (12): its decision tree picks a node by the game's states / switches
    //   -> a music playlist container (13): a tree of playlist items (segment, child count, loop count; 0 = for ever) in
    //      preorder at the object's end, 30 bytes each
    //   -> music segments (10): their music tracks (11), a duration and markers (the entry cue first, the exit cue last;
    //      the part before the entry cue overlaps what came before, the part after the exit cue what comes after)
    //   -> music tracks: sources and their clips (44 bytes each: sub-track, source, event, play-at, begin trim, end trim,
    //      the source's duration; times in milliseconds).
    // The playlist plays its items in order; an item looping for ever is the loop (an inner group loops its children in
    // order). MusicPlan lays the segments one after another (each one's entry cue on the last one's exit cue) and lists every
    // clip on that line, with the loop's start and end; Mix makes the samples once each source is decoded (vgmstream).
    public sealed partial class WwiseSounds
    {
        // One source playing on the theme's line: from At (ms on the line) for Length ms, starting From ms into the source.
        public sealed record MusicClip(Media Media, double At, double From, double Length);

        public sealed class MusicPlan
        {
            public readonly List<MusicClip> Clips = new List<MusicClip>();
            public double LoopStart, LoopEnd;           // ms; LoopEnd is where the theme's data ends (it goes round to LoopStart)
            public readonly List<string> Notes = new List<string>();
            public IEnumerable<Media> Sources => Clips.Select(c => c.Media).Distinct();
        }

        const double MaxLoopMs = 150_000;
        static readonly uint EntryCue = 43573010u, ExitCue = 1539036744u; // the markers Wwise names "Entry Cue" / "Exit Cue"

        // An event's theme with these states / switches (by name), as one plan; null when it plays no music. chain: more
        // switch sets after the first, each one's playlist played once through (intro and one pass of its loop) before the
        // next; the last one's loop is the theme's loop unless loopFromFirst (then the line goes round to the first loop's
        // start: a battle whose music builds up, played as a whole).
        public MusicPlan Music(string bankName, string eventName, IReadOnlyList<string[]> chain, bool loopFromFirst = false)
        {
            var bank = LoadBank(bankName);
            if (bank == null || !bank.Objects.TryGetValue(Hash(eventName), out var ev) || ev.Type != 4) return null;
            uint target = 0;
            var r = new Reader(bank.Data, ev.Offset + 4);
            int actions = (int)r.VarUInt();
            for (int i = 0; i < actions && target == 0; i++)
            {
                if (!bank.Objects.TryGetValue(r.U32(), out var action) || action.Type != 3) continue;
                var a = new Reader(bank.Data, action.Offset + 4);
                if (a.U16() == 0x0403) target = a.U32();
            }
            if (target == 0) return null;
            var plan = new MusicPlan();
            double at = 0, firstLoop = -1;
            var sets = chain != null && chain.Count > 0 ? chain : new[] { new string[0] };
            for (int k = 0; k < sets.Count; k++)
            {
                uint node = Pick(bank, target, sets[k].Select(Hash).ToArray());
                if (node == 0) { plan.Notes.Add($"switches {string.Join(",", sets[k])}: no path"); return null; }
                var (intro, loop) = Expand(bank, node);
                if (intro.Count == 0 && loop.Count == 0) return null;
                bool last = k == sets.Count - 1;
                // A long loop of several segments (Scarlet/Violet's Team Star bosses: A B A C, 5.6 minutes) goes round after
                // its shortest start that the game itself follows with the loop's first segment (A B: B goes on to A there),
                // so the theme stays a few minutes long.
                double Span(uint s) => bank.Objects.TryGetValue(s, out var o) && SegmentInfo(bank, o, s) is var (_, _, en, ex) ? ex - en : 0;
                if (loop.Sum(Span) > MaxLoopMs)
                    for (int p = 1; p < loop.Count; p++)
                        if (loop[p] == loop[0]) { plan.Notes.Add($"loop cut to its first {p} of {loop.Count} segments"); loop = loop.Take(p).ToList(); break; }
                foreach (var seg in intro) at = Lay(bank, seg, at, plan);
                double start = at;
                if (firstLoop < 0) firstLoop = start;
                foreach (var seg in loop) at = Lay(bank, seg, at, plan);
                if (last)
                {
                    plan.LoopStart = loopFromFirst ? firstLoop : start;
                    plan.LoopEnd = at;
                    if (loop.Count == 0) plan.LoopStart = 0; // (nothing loops: the whole of it goes round)
                }
            }
            // What sounds past the loop's end (a segment's tail after its exit cue) is heard again from the loop's start, and
            // the loop's first segment's lead-in before the loop's start again before its end: as the game's next time round.
            var wrapped = new List<MusicClip>();
            double len = plan.LoopEnd - plan.LoopStart;
            if (len > 1)
                foreach (var c in plan.Clips)
                {
                    if (c.At + c.Length > plan.LoopEnd + 0.5)
                    {
                        double cut = Math.Max(c.At, plan.LoopEnd);
                        wrapped.Add(new MusicClip(c.Media, cut - len, c.From + (cut - c.At), c.At + c.Length - cut));
                    }
                }
            plan.Clips.AddRange(wrapped);
            return plan;
        }

        // The node a music switch's decision tree gives for these values (the path whose every set key is wanted, the most
        // matches first); a node that isn't a switch is itself.
        uint Pick(Bank bank, uint id, uint[] wanted)
        {
            for (int depth = 0; depth < 8; depth++)
            {
                if (!bank.Objects.TryGetValue(id, out var obj) || obj.Type != 12) return bank.Objects.ContainsKey(id) ? id : 0;
                if (!(Decisions(bank, obj) is (uint[] _, List<(uint[] Path, uint Node)> leaves))) return 0;
                var pick = leaves.Where(l => l.Node != 0 && l.Path.All(k => k == 0 || wanted.Contains(k)))
                    .OrderByDescending(l => l.Path.Count(k => k != 0)).FirstOrDefault();
                if (pick.Path == null) return 0;
                id = pick.Node;
            }
            return 0;
        }

        // A playlist item: its segment (0 for a group), how many items under it, how many times it plays (0 = for ever).
        sealed class Item
        {
            public uint Segment;
            public int Loop;
            public readonly List<Item> Children = new List<Item>();
        }

        // A node's segments in play order: the ones before its loop, and the loop's (empty: nothing loops for ever).
        (List<uint> Intro, List<uint> Loop) Expand(Bank bank, uint node)
        {
            var intro = new List<uint>();
            var loop = new List<uint>();
            if (!bank.Objects.TryGetValue(node, out var obj)) return (intro, loop);
            if (obj.Type == 10) { loop.Add(node); return (intro, loop); }
            if (obj.Type != 13 || !(PlaylistTree(bank, obj) is Item root)) return (intro, loop);
            void Once(Item it, List<uint> into)
            {
                for (int n = 0; n < Math.Max(1, it.Loop); n++)
                {
                    if (it.Segment != 0 && bank.Objects.TryGetValue(it.Segment, out var s) && s.Type == 10) into.Add(it.Segment);
                    foreach (var c in it.Children) Once(c, into);
                }
            }
            bool looping = false;
            foreach (var child in root.Children)
            {
                if (child.Loop == 0)
                {
                    var once = new Item { Segment = child.Segment, Loop = 1 };
                    once.Children.AddRange(child.Children);
                    Once(once, loop);
                    looping = true;
                    break;
                }
                Once(child, intro);
            }
            if (!looping && root.Loop == 0) { loop.AddRange(intro); intro.Clear(); } // (the whole list goes round)
            return (intro, loop);
        }

        // The playlist items at a playlist container's end (a count, then 30 bytes each: segment, item id, child count,
        // random/sequence type, loop, loop min, loop max, weight, avoid-repeat count, using weight, shuffle), as a tree.
        static Item PlaylistTree(Bank bank, (byte Type, int Offset, int Length) obj)
        {
            var d = bank.Data;
            int end = obj.Offset + obj.Length;
            for (int n = 1; n < 512; n++)
            {
                int p = end - 4 - 30 * n;
                if (p < obj.Offset + 4) break;
                if (BitConverter.ToUInt32(d, p) != n) continue;
                var flat = new List<(uint Segment, int Children, int Loop)>();
                for (int i = 0; i < n; i++)
                {
                    int q = p + 4 + 30 * i;
                    flat.Add((BitConverter.ToUInt32(d, q), (int)BitConverter.ToUInt32(d, q + 8), BitConverter.ToInt16(d, q + 16)));
                }
                int at = 0;
                Item Read()
                {
                    var (seg, kids, loop) = flat[at++];
                    var it = new Item { Segment = seg, Loop = loop };
                    for (int c = 0; c < kids && at < flat.Count; c++) it.Children.Add(Read());
                    return it;
                }
                if (flat[0].Children <= 0) continue;
                return Read();
            }
            return null;
        }

        // One segment laid on the line with its entry cue at `at`; returns where its exit cue falls (the next one's entry).
        double Lay(Bank bank, uint segment, double at, MusicPlan plan)
        {
            if (!bank.Objects.TryGetValue(segment, out var obj) || !(SegmentInfo(bank, obj, segment) is var (tracks, duration, entry, exit))) return at;
            double zero = at - entry; // the segment's own time 0 on the line
            foreach (uint t in tracks)
                if (bank.Objects.TryGetValue(t, out var track) && track.Type == 11)
                    foreach (var (media, playAt, begin, endTrim, sourceDuration) in TrackClips(bank, track))
                    {
                        double length = sourceDuration + endTrim - begin;
                        if (length <= 0) continue;
                        plan.Clips.Add(new MusicClip(media, zero + playAt + begin, begin, length));
                    }
            return at + Math.Max(0, exit - entry);
        }

        // A segment's tracks, duration and cues: its children (the music node's child list), then the meter (22 bytes), a
        // flag, the stingers (a count, 24 bytes each), the duration (f64) and the markers (a count; id, position f64, a
        // zero-ended name).
        static (uint[] Tracks, double Duration, double Entry, double Exit)? SegmentInfo(Bank bank, (byte Type, int Offset, int Length) obj, uint self)
        {
            var d = bank.Data;
            int end = obj.Offset + obj.Length;
            uint[] tracks = new uint[0];
            int p = -1;
            for (int k = obj.Offset + 4; k + 4 <= end && p < 0; k++)
            {
                uint n = BitConverter.ToUInt32(d, k);
                if (n == 0 || n > 64 || k + 4 + 4L * n > end) continue;
                var ids = new uint[n];
                bool ok = true;
                for (int c = 0; c < n && ok; c++)
                {
                    ids[c] = BitConverter.ToUInt32(d, k + 4 + 4 * c);
                    ok = ids[c] != self && bank.Objects.TryGetValue(ids[c], out var child) && child.Type == 11;
                }
                if (ok && ids.Distinct().Count() == ids.Length && Tail(k + 4 + 4 * (int)n) is int found) { tracks = ids; p = found; }
            }
            // (no tracks: an empty segment, a silence; its count is 0)
            if (p < 0)
                for (int k = obj.Offset + 4; k + 4 <= end && p < 0; k++)
                    if (BitConverter.ToUInt32(d, k) == 0 && Tail(k + 4) is int found) p = found;
            if (p < 0) return null;
            double duration = BitConverter.ToDouble(d, p);
            int markers = (int)BitConverter.ToUInt32(d, p + 8);
            int q = p + 12;
            var marks = new List<(uint Id, double Pos)>();
            for (int i = 0; i < markers && q + 12 <= end; i++)
            {
                marks.Add((BitConverter.ToUInt32(d, q), BitConverter.ToDouble(d, q + 4)));
                q += 12;
                while (q < end && d[q] != 0) q++;
                q++;
            }
            // (the entry cue is the first marker and the exit cue the last; by their ids when they carry them)
            double entry = marks.Any(m => m.Id == EntryCue) ? marks.First(m => m.Id == EntryCue).Pos : marks.Count > 0 ? marks[0].Pos : 0;
            double exit = marks.Any(m => m.Id == ExitCue) ? marks.First(m => m.Id == ExitCue).Pos : marks.Count > 1 ? marks[marks.Count - 1].Pos : duration;
            return (tracks, duration, entry, exit);

            // From just after the child list: meter, flag, stingers; then the duration and markers must end the object.
            int? Tail(int at)
            {
                int s = at + 22 + 1;
                if (s + 4 > end) return null;
                uint stingers = BitConverter.ToUInt32(d, s);
                if (stingers > 64) return null;
                s += 4 + 24 * (int)stingers;
                if (s + 12 > end) return null;
                double dur = BitConverter.ToDouble(d, s);
                if (!(dur >= 0 && dur < 3_600_000)) return null;
                uint m = BitConverter.ToUInt32(d, s + 8);
                int q = s + 12;
                for (int i = 0; i < m; i++)
                {
                    if (q + 12 > end) return null;
                    q += 12;
                    while (q < end && d[q] != 0) q++;
                    q++;
                }
                return q == end ? s : (int?)null;
            }
        }

        // A track's clips on its sub-track 0 (a random / sequence / switch track plays one of its sub-tracks: the first).
        List<(Media Media, double PlayAt, double Begin, double EndTrim, double SourceDuration)> TrackClips(Bank bank, (byte Type, int Offset, int Length) obj)
        {
            var clips = new List<(Media, double, double, double, double)>();
            var d = bank.Data;
            int p = obj.Offset + 5, end = obj.Offset + obj.Length;
            if (p + 4 > end) return clips;
            uint sources = BitConverter.ToUInt32(d, p);
            p += 4;
            var media = new Dictionary<uint, Media>();
            for (int i = 0; i < sources && sources <= 16 && p + 14 <= end; i++)
            {
                uint plugin = BitConverter.ToUInt32(d, p);
                byte stream = d[p + 4];
                uint id = BitConverter.ToUInt32(d, p + 5);
                p += 14;
                if ((plugin & 0x0F) == 2 && p + 4 <= end) p += 4 + (int)BitConverter.ToUInt32(d, p);
                var m = stream == 0 ? bank.Embedded(id) : FindStreamed(id) ?? bank.Embedded(id);
                if (m != null) media[id] = m;
            }
            if (p + 4 > end) return clips;
            uint items = BitConverter.ToUInt32(d, p);
            p += 4;
            for (int i = 0; i < items && items < 1024 && p + 44 <= end; i++, p += 44)
            {
                uint sub = BitConverter.ToUInt32(d, p), source = BitConverter.ToUInt32(d, p + 4);
                if (sub != 0 || !media.TryGetValue(source, out var m)) continue;
                clips.Add((m, BitConverter.ToDouble(d, p + 12), BitConverter.ToDouble(d, p + 20), BitConverter.ToDouble(d, p + 28), BitConverter.ToDouble(d, p + 36)));
            }
            return clips;
        }

        // Every clip mixed into interleaved 16-bit samples (stereo when any source is; a source with more channels gives
        // its first two, a mono one both sides), the loop in sample frames. decoded: a source's samples (interleaved, as
        // vgmstream writes them: 16-bit), its channels and rate; null when it can't be decoded (the theme is then null).
        public static (short[] Data, int Channels, int Rate, int LoopStart, int LoopEnd)? Mix(MusicPlan plan, Func<Media, (short[] Data, int Channels, int Rate)?> decoded)
        {
            if (plan == null || plan.Clips.Count == 0 || plan.LoopEnd <= 0) return null;
            var sources = new Dictionary<Media, (short[] Data, int Channels, int Rate)>();
            foreach (var m in plan.Sources)
            {
                if (!(decoded(m) is var (data, ch, rate)) || data == null || ch <= 0 || rate <= 0) return null;
                sources[m] = (data, ch, rate);
            }
            int outRate = sources.Values.First().Rate, outCh = sources.Values.Any(s => s.Channels > 1) ? 2 : 1;
            int Frame(double ms) => (int)Math.Round(ms * outRate / 1000.0);
            int frames = Frame(plan.LoopEnd);
            var mix = new int[frames * outCh];
            foreach (var c in plan.Clips)
            {
                var (data, ch, rate) = sources[c.Media];
                int start = Frame(c.At), count = Frame(c.At + c.Length) - start;
                double step = (double)rate / outRate, from = c.From * rate / 1000.0;
                int total = data.Length / ch;
                for (int i = 0; i < count; i++)
                {
                    int o = start + i;
                    if (o < 0 || o >= frames) continue;
                    int s = (int)(from + i * step);
                    if (s < 0 || s >= total) continue;
                    int l = data[s * ch], r = ch > 1 ? data[s * ch + 1] : l;
                    if (outCh == 2) { mix[o * 2] += l; mix[o * 2 + 1] += r; }
                    else mix[o] += l;
                }
            }
            var result = new short[mix.Length];
            for (int i = 0; i < mix.Length; i++) result[i] = (short)Math.Max(short.MinValue, Math.Min(short.MaxValue, mix[i]));
            return (result, outCh, outRate, Frame(plan.LoopStart), frames);
        }
        // A 16-bit PCM WAV's samples (vgmstream's output), channels and rate; null when it isn't one.
        public static (short[] Data, int Channels, int Rate)? ReadWav16(byte[] wav)
        {
            if (wav == null || wav.Length < 12 || System.Text.Encoding.ASCII.GetString(wav, 0, 4) != "RIFF") return null;
            int channels = 0, rate = 0, bits = 0;
            for (int o = 12; o + 8 <= wav.Length;)
            {
                string id = System.Text.Encoding.ASCII.GetString(wav, o, 4);
                int size = BitConverter.ToInt32(wav, o + 4), body = o + 8;
                if (size < 0) return null;
                if (id == "fmt " && body + 16 <= wav.Length)
                {
                    channels = BitConverter.ToInt16(wav, body + 2);
                    rate = BitConverter.ToInt32(wav, body + 4);
                    bits = BitConverter.ToInt16(wav, body + 14);
                }
                else if (id == "data" && channels > 0 && bits == 16)
                {
                    int n = (int)(Math.Min(size, wav.Length - body) / 2);
                    var data = new short[n];
                    Buffer.BlockCopy(wav, body, data, 0, n * 2);
                    return (data, channels, rate);
                }
                o = body + size + (size & 1);
            }
            return null;
        }

        // A plan's text for research: the loop and every clip.
        public static string Describe(MusicPlan plan) => plan == null ? "no music" : $"loop {plan.LoopStart:0} .. {plan.LoopEnd:0} ms, {plan.Clips.Count} clips"
            + string.Concat(plan.Clips.Select(c => $"\n  media {c.Media.Id} at {c.At:0} from {c.From:0} for {c.Length:0}"))
            + string.Concat(plan.Notes.Select(n => "\n  " + n));
    }
}
