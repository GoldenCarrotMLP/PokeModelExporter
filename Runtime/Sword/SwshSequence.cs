using System;
using System.Collections.Generic;
using System.Text;

namespace PokeModelExporter.Sword
{
    // A Sword/Shield battle sequence (bin/battle/waza/sequence/*.bseq: a move's or a battle event's timeline). The same
    // SESD container as Ultra Sun/Moon's (Ctr.Sesd) in a version 4 that describes its own commands:
    //   'SESD', u32 version (4), u32 0, u32 length in frames (60 fps, the clips' clock), u32 0x20, u32 command count N,
    //   N x { u64 command hash, u32 argument bytes },
    //   records to the end: { u32 start frame, u32 end frame, u32 track,
    //                         32 x { u64 condition hash, u32 value } (0 = always; the side's condition: 1 ally, 2 foe),
    //                         u64 command hash, its argument bytes }.
    // The 1551 files of the 1.3.2 update parse exactly to 4 bytes before their end with this layout. Commands are known
    // only by hash; the ones read here were told apart by their arguments (Pyro Ball's ew780 / ew780_poke_only):
    // PlayMotion (who, 64-byte clip name such as "to_ba50_wideuse01"), Particle (a .ptcl path), AttachBone (who, ?, bone
    // name), Scale (x, y, z), Sound (a Wwise event), SoundBank, Sync (no arguments: where the generic sequences wait on
    // the attack clip, at the launch and the hit). The particles and the camera are another reader's (Sword/Vfx).
    public sealed class SwshSequence
    {
        public const ulong PlayMotion = 0x68635af341683b71, Particle = 0x99efa49307842047, AttachBone = 0xa74e4439fa6e1b8c,
            Scale = 0x71b02a272bb2685f, Sound = 0xbb9ee9aca2e5b1a9, SoundBank = 0xd0115e953148e587, Sync = 0xf477b7533f88eea7,
            MotionPhase = 0x9ceb1f8df3987562, Camera = 0xd12d3f0217f5b73a;

        public sealed class Record
        {
            public int Start, End, Track;
            public ulong Command;
            public byte[] Args;
            public List<(ulong Hash, uint Value)> Conditions = new List<(ulong, uint)>(); // the set ones only

            public string Text(int offset, int max)
            {
                if (Args == null || offset >= Args.Length) return "";
                int end = offset;
                while (end < Args.Length && end < offset + max && Args[end] != 0) end++;
                return Encoding.ASCII.GetString(Args, offset, end - offset);
            }

            public uint U32(int offset) => Args != null && offset + 4 <= Args.Length ? BitConverter.ToUInt32(Args, offset) : 0;
            public float F32(int offset) => Args != null && offset + 4 <= Args.Length ? BitConverter.ToSingle(Args, offset) : 0;
            // 1 = played when the user is on the player's side, 2 = on the foe's, 0 = either.
            public int Side
            {
                get
                {
                    foreach (var (h, v) in Conditions) if ((h & 0xFFFF) == 51) return (int)v; // (the side condition's hash ends in 0x0033)
                    return 0;
                }
            }
        }

        public int Version, Length;
        public readonly Dictionary<ulong, int> Commands = new Dictionary<ulong, int>();
        public readonly List<Record> Records = new List<Record>();

        public static bool IsSesd4(byte[] d) => d != null && d.Length >= 0x18 && d[0] == 'S' && d[1] == 'E' && d[2] == 'S' && d[3] == 'D' && BitConverter.ToInt32(d, 4) == 4;

        public static SwshSequence Read(byte[] d)
        {
            if (!IsSesd4(d)) throw new System.IO.InvalidDataException("not a Sword/Shield sequence (SESD 4)");
            var s = new SwshSequence { Version = 4, Length = BitConverter.ToInt32(d, 12) };
            int count = BitConverter.ToInt32(d, 20), p = 0x18;
            for (int i = 0; i < count; i++, p += 12) s.Commands[BitConverter.ToUInt64(d, p)] = BitConverter.ToInt32(d, p + 8);
            const int Header = 12 + 32 * 12 + 8;
            while (p + Header <= d.Length)
            {
                var r = new Record { Start = BitConverter.ToInt32(d, p), End = BitConverter.ToInt32(d, p + 4), Track = BitConverter.ToInt32(d, p + 8) };
                p += 12;
                for (int i = 0; i < 32; i++, p += 12)
                {
                    uint v = BitConverter.ToUInt32(d, p + 8);
                    if (v != 0) r.Conditions.Add((BitConverter.ToUInt64(d, p), v));
                }
                r.Command = BitConverter.ToUInt64(d, p);
                p += 8;
                if (!s.Commands.TryGetValue(r.Command, out int size) || p + size > d.Length)
                    throw new System.IO.InvalidDataException($"unknown command {r.Command:x16} at {p - 8:x}");
                r.Args = new byte[size];
                Array.Copy(d, p, r.Args, 0, size);
                p += size;
                s.Records.Add(r);
            }
            return s;
        }

        // The clips it plays on the user: (frame, clip name without "to_", e.g. "ba50_wideuse01").
        public IEnumerable<(int Frame, string Clip)> Clips()
        {
            foreach (var r in Records)
                if (r.Command == PlayMotion && r.Text(4, 64) is string name && name.Length > 0)
                    yield return (r.Start, name.StartsWith("to_") ? name.Substring(3) : name);
        }

        // Its particles: name (file name without .ptcl), frames, track, and the bone it hangs on (an AttachBone record on
        // the same track at its start), null when it's placed at a point instead.
        public sealed class Effect
        {
            public string Name, Bone;
            public int Start, End, Track, Side;
            public float Scale = 1;
        }

        public List<Effect> Effects()
        {
            var list = new List<Effect>();
            foreach (var r in Records)
            {
                if (r.Command != Particle) continue;
                string path = r.Text(0, r.Args.Length);
                int slash = path.LastIndexOf('/');
                string name = path.Substring(slash + 1);
                if (name.EndsWith(".ptcl")) name = name.Substring(0, name.Length - 5);
                var e = new Effect { Name = name, Start = r.Start, End = r.End, Track = r.Track, Side = r.Side };
                foreach (var o in Records)
                {
                    if (o.Track != r.Track || o.Start != r.Start || o.Side != r.Side) continue;
                    if (o.Command == AttachBone) e.Bone = o.Text(8, 56);
                    else if (o.Command == Scale) e.Scale = o.F32(0);
                }
                list.Add(e);
            }
            return list;
        }

        // Its Wwise events: (frame, event name, side).
        public IEnumerable<(int Frame, string Event, int Side)> Sounds()
        {
            foreach (var r in Records)
                if (r.Command == Sound) yield return (r.Start, r.Text(0, r.Args.Length), r.Side);
        }

        public IEnumerable<int> Syncs()
        {
            foreach (var r in Records) if (r.Command == Sync) yield return r.Start;
        }
    }
}
