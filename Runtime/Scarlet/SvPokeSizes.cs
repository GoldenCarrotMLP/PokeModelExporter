using System;
using System.Collections.Generic;
using System.Linq;
using PokeModelExporter.Export;

namespace PokeModelExporter.Scarlet
{
    // Every model's size class (.trpokecfg field 0, SpeciesSize: 0 S, 1 M, 2 L, 3 XL) by National Dex number and form, as
    // PokeSim's pokesizes.json (beside the move effects): the class the game picks its size-dependent move-effect objects
    // (PokeSizeCategory AtkSizeL / DefNoSizeLL ...) and its waiting views (waitCamera data_<own><foe>) by.
    //   { "version": 1, "game": "scarlet-violet", "sizes": { "<national>_<form>": 0..3, "<national>_<form>_<gender>": 0..3 } }
    // A gender key only where that gender's model differs from the form's. The field is left out of the file when it is
    // M: the files' writer drops a field at its schema default, and the game's default is 1 (no file of 972 stores a 1;
    // 348 store 0, 144 store 2, 50 store 3, 430 leave it out: Showdown heights median 0.5 / 1.8 / 3.0 m for 0 / 2 / 3 and
    // 1.1 m for the files without it). Violet's waiting view for Charizard vs Tropius (both 2) is data_22 (yaw 34, pitch
    // -6.5, read from memory in z47's sv-cam-1).
    public static class SvPokeSizes
    {
        public const int Version = 1;

        // The class a .trpokecfg gives (1 = M when the field is left out; -1 when there's no file).
        public static int SizeIndex(byte[] config)
        {
            if (config == null) return -1;
            var t = Formats.FbTable.Root(config);
            return t.FieldPosition(0) != 0 ? t.U8(0) : 1;
        }

        // read: archive path -> bytes or null. personal: the National Dex numbers (null: the catalog's own numbers).
        public static string Build(SvCatalog catalog, SvPersonal personal, Func<string, byte[]> read, string game)
        {
            var national = new Dictionary<int, int>();
            if (personal != null)
                for (int n = 1; n <= 1025; n++) { int s = personal.CatalogSpecies(n, 0); if (!national.ContainsKey(s)) national[s] = n; }
            var sizes = new SortedDictionary<string, int>(StringComparer.Ordinal);
            foreach (var e in catalog.Entries.OrderBy(e => e.Gender))
            {
                int size = SizeIndex(read(e.DataRoot + e.ConfigPath));
                if (size < 0) continue;
                int num = national.TryGetValue(e.Species, out int nat) ? nat : e.Species;
                string key = $"{num}_{e.Form}";
                if (!sizes.TryGetValue(key, out int formSize)) sizes[key] = size;
                else if (formSize != size) sizes[$"{key}_{e.Gender}"] = size;
            }
            var w = new JsonWriter();
            w.BeginObject();
            w.Name("version").Value(Version);
            w.Name("game").Value(game);
            w.Name("sizes").BeginObject();
            foreach (var kv in sizes) w.Name(kv.Key).Value(kv.Value);
            w.EndObject();
            w.EndObject();
            return w.ToString();
        }
    }
}
