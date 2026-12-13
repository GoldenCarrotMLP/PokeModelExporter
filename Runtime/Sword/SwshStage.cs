using System;
using PokeModelExporter.Formats;

namespace PokeModelExporter.Sword
{
    // Sword/Shield's own battle stage, read from the player's files (Docs/swsh-vfx-research.md "SwSh stage frame"):
    //   battle/default_placement/battle_default_placement_data.bin (FlatBuffers, no schema in the RomFS; read by layout):
    //     root[0] Pokemon placements: per battle layout (0 single, 1 double, 2 / 3 the seven-slot Max Raid ones)
    //       { [0] slots: each { [0] six { x, y, z } (cm) by size column }, [1] each slot's facing (degrees about y, an int) }
    //       columns 0-2 = the Pokemon's size class (its gfbpokecfg's field 7: 0 small, 1 medium, 2 large), 3-5 the same
    //       Dynamaxed. A single battle: the player's Pokemon at (0, 0, +200 / +220 / +250) facing 180, the foe's at
    //       (0, 0, -200 / -220 / -250) facing 0; Dynamaxed +-1660.
    //     root[1] trainer placements (two columns), root[2] the waiting camera per layout: eye [0] and look [1] by
    //       (the player's column, the foe's column), the lens [2] (30 degrees for ordinary sizes), near 16, far 200000.
    //   So: centimetres, y up, the field's origin between the two sides, +z towards the player's side, right-handed
    //   (the waiting camera's eye (155, 30, 380) looking at (-63, 50, -40) has the player's Pokemon at its left, as the
    //   game shows it, only when x grows to the right of someone looking from the player's side to the foe's).
    //   <model>.gfbpokecfg: field 7 the size class (a byte), 8 the model's height, 9 the battle's (SwshPack.BattleSize).
    public sealed class SwshStage
    {
        public struct Place { public float X, Y, Z, Facing; }

        readonly FbTable _root;

        SwshStage(FbTable root) { _root = root; }

        public static SwshStage TryRead(SwshGame game) => game == null ? null : TryRead(game.Read);

        // (stages1a) The same from any reader of the files under bin/ (SwshStages: the engine's "swsh:" reads).
        public static SwshStage TryRead(Func<string, byte[]> read)
        {
            var d = read?.Invoke("battle/default_placement/battle_default_placement_data.bin");
            if (d == null) return null;
            try { var s = new SwshStage(FbTable.Root(d)); s.Pokemon(0, 0, 0); return s; }
            catch (Exception) { return null; }
        }

        // A Pokemon's place in metres: layout (0 single), slot (single: 0 the player's, 1 the foe's), column (the size
        // class, + 3 when Dynamaxed).
        public Place Pokemon(int layout, int slot, int column)
        {
            var l = _root.Vector(0).Table(layout);
            var p = l.Vector(0).Table(slot).Vector(0).Table(column);
            return new Place { X = p.F32(0) * 0.01f, Y = p.F32(1) * 0.01f, Z = p.F32(2) * 0.01f, Facing = l.Vector(1).I32(slot) };
        }

        // How many Pokemon places a layout has (single 2, double 4, the raid layouts 7).
        public int Slots(int layout) => _root.Vector(0).Table(layout).Vector(0).Length;

        // A trainer's place in metres (root[1]: per layout, per trainer, two columns that are alike in every layout read)
        // and facing: single (-0.5, 0, 5.8) facing 180 / (0.5, 0, -5.8) facing 0.
        public Place Trainer(int layout, int slot)
        {
            var l = _root.Vector(1).Table(layout);
            var p = l.Vector(0).Table(slot).Vector(0).Table(0);
            int facing = 0;
            try { var f = l.Vector(1); if (slot < f.Length) facing = f.I32(slot); } catch (Exception) { }
            return new Place { X = p.F32(0) * 0.01f, Y = p.F32(1) * 0.01f, Z = p.F32(2) * 0.01f, Facing = facing };
        }

        // The waiting camera of a layout for the two sides' columns: eye, look (metres), lens (degrees).
        public (float[] Eye, float[] Look, float Fov) WaitCamera(int layout, int playerColumn, int foeColumn)
        {
            var l = _root.Vector(2).Table(layout);
            float[] At(int field)
            {
                var p = l.Vector(field).Table(playerColumn).Vector(0).Table(foeColumn);
                return new[] { p.F32(0) * 0.01f, p.F32(1) * 0.01f, p.F32(2) * 0.01f };
            }
            return (At(0), At(1), l.Vector(2).Table(playerColumn).Vector(0).F32(foeColumn));
        }

        // A species' form in the battle: its size class (0-2), its model's height and the height the battle shows it at
        // (metres); null when the game has no such model.
        // A species' box in the battle (gfbpokecfg fields 11-16: min x, y, z and max x, y, z in the model's centimetres),
        // here in metres at the battle's size: its centre and its size; null when unknown. The box's centre is what the
        // sequences' anchor 15 ("home") stands for in a shot on Sword/Shield's own stage (MoveFxPlayer.SwshStageHomeCentre).
        public static (float[] Centre, float[] Extent)? Box(SwshGame game, int species, int form)
        {
            var m = game.Find(species, form, 0);
            var pack = m != null ? game.OpenPack(m) : null;
            var d = pack?.ReadNamed(pack.Model + ".gfbpokecfg");
            if (d == null) return null;
            try
            {
                var t = FbTable.Root(d);
                if (!t.Has(14) && !t.Has(15) && !t.Has(16) || t.F32(8) <= 0) return null;
                float k = t.F32(9) / t.F32(8) * 0.01f;
                return (new[] { (t.F32(11) + t.F32(14)) * 0.5f * k, (t.F32(12) + t.F32(15)) * 0.5f * k, (t.F32(13) + t.F32(16)) * 0.5f * k },
                        new[] { (t.F32(14) - t.F32(11)) * k, (t.F32(15) - t.F32(12)) * k, (t.F32(16) - t.F32(13)) * k });
            }
            catch (Exception) { return null; }
        }

        public static (int SizeClass, float Model, float Battle)? Size(SwshGame game, int species, int form)
        {
            var m = game.Find(species, form, 0) ?? game.Find(species, form, 1) ?? game.Find(species, form, 2);
            var pack = m != null ? game.OpenPack(m) : null;
            var d = pack?.ReadNamed(pack.Model + ".gfbpokecfg");
            if (d == null) return null;
            try { var t = FbTable.Root(d); return (t.U8(7), t.F32(8) * 0.01f, t.F32(9) * 0.01f); }
            catch (Exception) { return null; }
        }
    }
}
