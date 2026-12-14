# PokeModelExporter

Converts Pokémon models from **your own extracted game files** into glTF binary (`.glb`) plus a JSON sidecar: meshes, skeleton, textures, materials, every animation clip and its extra data. It also finds the game's sounds (Wwise events: battle sounds, cries) for decoding. It reads **Scarlet/Violet**, **Legends Z-A**, **Sword/Shield** and **Ultra Sun/Moon** (see Supported games). Scarlet/Violet has the most complete support; the other games were added to fill what it lacks.

The tool never touches encryption or console keys. You give it an already-extracted RomFS folder; how you get that from your own copy is up to you.

## Download

Every commit to `main` is built and published on the [latest release](https://github.com/GoldenCarrotMLP/PokeModelExporter/releases/latest); no .NET install is needed to run it.

- Windows: `pokemodelexporter.exe`
- Linux: `pokemodelexporter-linux-x64` (run `chmod +x` on it after downloading; Oodle on Linux goes through linoodle, see `docs/linux.md`)

Oodle is not included: the Switch games still need your own `oo2core_9_win64.dll` (see Requirements). Run it like `dotnet run --project Cli --` below, with `pokemodelexporter` in place of that prefix.

## Supported games

Each game wants its own extracted RomFS. Commands that read Scarlet/Violet, Legends Z-A or Sword/Shield also need Oodle (see Requirements); Let's Go and Ultra Sun/Moon don't.

| Game | Point it at | Pokémon (by National Dex) | People | Sounds |
|---|---|---|---|---|
| Scarlet/Violet | `--game <folder>`: the RomFS holding `arc/data.trpfd` + `arc/data.trpfs` (or a folder with it in `update/`). The default is `Documents/PokeSim/Games/scarlet-violet`. | `glb`, `actor` | `person`, `chara` | `audio`, `audiotree` |
| Legends Z-A | `--game <folder>`: its RomFS (same Trinity layout, `arc/` inside, or in `update/`) | `glb`, `actor` (Mega forms by form number, e.g. `actor 448 1` = Mega Lucario) | `za-person` | `audio` (same Wwise layout; cries are `PLAY_PV_<dex>`) |
| Sword/Shield | first argument: the folder holding `bin/` (or `update/bin`, `base/bin`, `romfs/bin`) with `bin/pokemon/table/poke_resource_table.gfbpmcatalog` | `swsh-model <folder> <dex> [form] [--gmax] [--shiny] --out <dir>` | `swsh-person` | `swsh-sound` (takes its `sound/NX64/wwise/bank` folder) |
| Let's Go Pikachu / Eevee | first argument: the folder holding `bin/` (or `romFS/bin`, `romfs/bin`, `update/bin`, `base/bin`) with `bin/pokemon/table/poke_resource_table.gfbpmcatalog`. Under `Documents/PokeSim/Games` the folder may be named `lets go pikachu`, `lets go eevee`, `lets-go` or anything starting with "lets go" | `lgpe-model <folder> <dex> [form] [--female] [--shiny] [--all-clips] --out <dir>`: Kanto's 151 with their Alolan, Mega and female forms, and the partners Pikachu-Starter / Eevee-Starter from their own models; `lgpe-catalog` lists what the game has | `lgpe-person <folder> <id> [--all-clips] --out <dir>`, `lgpe-people` (its 106 people: bodies, battle motions, faces) | not yet |
| Ultra Sun/Moon (3DS) | first argument: the RomFS holding `a/0/9/4` (or a folder with it in `update/RomFS`, `base/RomFS`) | `usum-model <RomFS> <dex> [form] [gender] [--shiny] [--zmoves <species name>] --out <dir>` | `usum-person` | `ctrvoice` (cries), `ctrsound` (`data/sound/niji_sound.bcsar`) |
| Pokémon Masters EX (mobile) | first argument: the folder holding the extracted `Trainers/<actor>/` folders (`ch0091_00_shirona`...), or a games folder holding it (named `Masters EX`, `masters-ex` or anything starting with "masters") | not yet | `masters-person <folder> <actor> [--clips idle,join] [--set] --out <dir>` (the body with the named motions; `--set`: the battle set too), `masters-actors` (every actor) | not yet |

`actor`, `swsh-model`, `lgpe-model` and `usum-model` all write `model.glb` + `actor.json` in the same layout, so a game engine can import them the same way. A species or form the game has no model for prints an error and writes nothing.

### Let's Go: every animation (`--all-clips`)

By default `lgpe-model` and `lgpe-person` write what PokeSim uses: a chosen set of clips renamed to Scarlet/Violet's names. For another engine (Unreal, Godot, Blender), `--all-clips` exports every animation the game has, under the game's own names:

| Command | Writes |
|---|---|
| `lgpe-model <folder> <dex> [form] --out <dir>` | `model.glb` (mesh, skeleton, baked textures) with PokeSim's clips (battle wait / idle / land / roar / attacks / damage / faint, field wait / walk / run, two emotes, the face clips), renamed (`00030_walk01_loop`...), root motion of walk / run pinned in place; `actor.json` (PokeSim's manifest) |
| `lgpe-model ... --all-clips --out <dir>` | the same `model.glb` with **every** clip of the Pokémon's archive under its own name (`ba*` battle, `fi*` field, `kw*` emotes / sleeping / eating, `ri*` being ridden, `ev*` events, `eye01`, `mouth01`; the partners also `gg*`, `zz*`, the shoulder and touch clips), loop flags and events (`Pokemon/EffectStart`, `Pokemon/SEStart`...) as the files have them, root motion kept; `actor.json`; `face.json` (below). Lapras: 28 clips instead of 14, Pikachu 42 instead of 16, the partner Pikachu (`lgpe-model ... 25 8`) 208 |
| `lgpe-person <folder> <id> --out <dir>` | `<id>.glb` (the body, no clips), `<id>_set.glb` (the skeleton alone with PokeSim's battle clips, renamed), `<id>_channels.txt` |
| `lgpe-person ... --all-clips --out <dir>` | the same three, plus `<id>_all.glb`: the body **with every clip** of the person on it under the game's names (the battle list `ba*`, the field list `fi*` (wait, walk, run, turns, sitting, talking, riding `ri*`...), `ev*` event motions, the hero's and heroine's `sally01/02`, the face clips `zz9999_eye01` / `mouth01`), and `<id>_face.json`. Chase (`tr0001_00_hero`): 98 clips; Brock (`tr0008_00_rock`): 23 |

Clips play at the game's own rate (30 or 60 fps; Blender resamples to its scene rate). Bone translations are in metres. Animation extras carry `loop`, `events` (seconds), `materialTracks`, `visibilityTracks`. The people's skeletons get helper nodes named `<bone>_ssc` (the games' segment-scale compensation, rebuilt for glTF), so `<id>_all.glb`'s node list can differ from `<id>.glb`'s: use the `_all` file's own skeleton.

**Faces.** Eyes and mouths are cells of a texture atlas chosen by the material's UV offset (no blend shapes; the people's face has only jaw and lip bones). A plain glTF importer shows the rest face (the people's eye materials carry it as `KHR_texture_transform`) but not the blinks and expressions: those are in `face.json` / `<id>_face.json`, per clip at 30 fps:

```
{ "fps": 30,
  "materials": { "EyeL": { "scale": [1, 1], "offset": [-1, 0] } },          // the rest transform
  "clips": { "eye01": { "frames": 81,
                        "uv": { "EyeL": [[-1, 0], [-1, 0], ... ] },        // per frame: the base colour texture's offset
                        "visible": { "<mesh>": [1, 1, ...] } } } }         // per frame: mesh shown (1) / hidden (0)
```

The offset is a `KHR_texture_transform` offset (glTF's v down) used with the material's `scale`: `uv' = uv * scale + offset`. In Blender that is a Mapping node in front of the image (location `(u, 1 - scale_v - v)`, scale `scale`); in Unreal a material parameter (a texture-coordinate offset) set from the clip's curve or an anim notify. Offsets hold until the next change (the cells step, they don't blend). `eye01` / `mouth01` (`zz9999_*` for people) are libraries of the face's cells in order (open, half, shut...), not a playable animation.

Research tools for format work (they take raw files or archive entries, not a Dex number): `ctrmodel`, `ctrmotion`, `ctrmouth`, `ctrtex`, `ctrfind`, `ctrraw`, `ctr-z*`, `spbd`, `spbdtex`, `sesd`, the other `swsh-*` commands (`swsh-inspect`, `swsh-compare`, `swsh-glb`, `swsh-import`, `swsh-ptcl`, `swsh-bseq`...), and most Scarlet/Violet commands after `info` in the list below.

## Requirements

- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- An extracted RomFS of a supported game (see the table above). For Scarlet/Violet and Legends Z-A use the RomFS with the latest update applied; DLC Pokémon are in the update.
- For Scarlet/Violet, Legends Z-A and Sword/Shield: `oo2core_9_win64.dll` (Oodle decompression; it can't be redistributed). Unreal Engine 5.7+ ships it in `Engine/Binaries/DotNET/AutomationTool/`. Pass it with `--oodle`; without it the tool takes the newest `oo2core_*_win64.dll` in `Documents/PokeSim/Games`.

## Usage

```
dotnet run --project Cli -- glb 654 --game <RomFS folder> --oodle <oo2core_9_win64.dll> --out braixen.glb
```

The release program runs the same commands without `dotnet run --project Cli --` (`pokemodelexporter.exe` on Windows, `./pokemodelexporter-linux-x64` on Linux). Let's Go, for example:

```
pokemodelexporter.exe lgpe-model ".\lets-go" 25 --out ".\exports\pikachu"
pokemodelexporter.exe lgpe-model ".\lets-go" 131 --all-clips --out ".\exports\lapras"
pokemodelexporter.exe lgpe-person ".\lets-go" tr0001_00_hero --all-clips --out ".\exports\chase"
pokemodelexporter.exe lgpe-people ".\lets-go"
```

`--all-clips` exports every animation the Pokémon or person has, under the game's own names, instead of the set PokeSim uses (for a person: an extra `<id>_all.glb`, the body with every clip on it), plus a `face.json` for the eye and mouth animations: see [Let's Go: every animation](#lets-go-every-animation---all-clips). `lgpe-people` lists the people's ids.

Pokémon Masters EX reads the extracted trainer folders (`Trainers/<actor>/`: `ActorConfig.json`, `Models/` with the `.lmd` model, `.material` files and ETC2 `.ktx` textures, `Motions/` with `.animseq` and `.lmd` clips). `masters-person` writes `<actor>.glb`: the skeleton (resting in a T-pose, glTF's axes), the skin, the meshes, the materials with their textures decoded to PNG (the colour as the base colour; the light mask, the matcap and a rim mask as extra maps in the material's extras) and the motions named with `--clips` as glTF animations, by the end of their file names in the actor's `ActorConfig.json` (`idle`, `join`, `start_battle`, `direct`, `switch_out`, `222_pose_03_battlefin`...) or by animation id (`10`, `30`). The face's cell is the face material's rest `_ST` in its extras (`FaceSTx`-`w`). `--set` also writes `<actor>_set.glb`, the battle set a game would convert (`MastersPeople.ExportSet`): the skeleton with the battle clips under Scarlet/Violet's names (`110_idle` as `battlewait01_loop`, `110_start_battle` as `advent01_start` held as its loop, `110_join` as `advent01_end` and `ballthrow01`, `110_direct` as `order01`, `110_switch_out` as `ballreturn01_start` held as its loop and end, `222_pose_03_battlefin` as `win01_start` held as its loop, `310_uv_01` as `eye_blink01`), and `<actor>_channels.txt`, each clip's non-bone channels: the face atlas's cell (`uv:<material>@u/@v`, Unity's `_ST` offset (-u, +v) of the file's, held key to key), the eyes shut where the face shows the blink's shut cell, the mouth's opening from the jaw. The camera clips are not written.

```
pokemodelexporter.exe masters-person ".\Masters EX" ch0091_00_shirona --clips idle,join --set --out ".\exports\cynthia"
pokemodelexporter.exe masters-actors ".\Masters EX"
pokemodelexporter.exe masters-lmd ".\Masters EX\Trainers\ch0091_00_shirona\Motions\ch0091_00_shirona_110_idle.lmd"
pokemodelexporter.exe masters-ktx ".\Masters EX\Trainers\ch0091_00_shirona\Models\ch0091_00_shirona.fbm\ch0091_00_shirona_co.ktx" --out co.png
```

Pokémon are chosen by **National Dex number** (plus optional form and gender numbers). The game keys its catalog by its own internal species numbers, which differ from the Dex for most of Gen 9; the game's species table (`personal_array.bin`) links the two (Tinkaton #959 is internal 1002), and the catalog then gives the model folder (Braixen #654 lives in `pm0718`). The mapping was verified by base stats for all 733 species in the game, and `SvPersonal.Stats` lets callers check it against their own data.

| Option | Effect |
|---|---|
| `--shiny` | shiny materials |
| `--lods` | also write the lower-detail meshes as `<name>_lod1.glb`, `_lod2.glb`... (off by default) |
| `--no-anims` | skip animation clips |
| `--no-sidecar` | skip the JSON sidecar |
| `--hashes <hashes_inside_fd.txt>` | full file list ([PokeDocs](https://github.com/pkZukan/PokeDocs) `SV/Hashlists/FileSystem`): lets the sidecar and extra images cover every file in the model folder |
| `--schemas <dir>` | a local PokeDocs `SV/Flatbuffers` folder; otherwise the needed schemas are downloaded once from PokeDocs into `%LOCALAPPDATA%/PokeModelExporter/schemas` |

Other commands:

| Command | Does |
|---|---|
| `actor <dex> [form] [gender] [--shiny] --out <dir>` | `model.glb` + `actor.json` the way a game imports them (battle use: clip events, visibility/material tracks, locators, size) |
| `audio <BANK> <EVENT>... --out <dir> [--switch INDEX,FORM00] [--vgmstream <vgmstream-cli.exe>]` | the sounds a Wwise event plays, as `.wem` (and `.wav` through [vgmstream](https://github.com/vgmstream/vgmstream)); e.g. `audio BATTLE_SYSTEM PLAY_BA_SYS_HIT_M`, or a cry: `audio PM_VOICE PLAY_PV_0718 --switch INDEX` (internal species number) |

and `info`, `catalog [dex...]`, `model <dex> [--params]`, `events <dex>`, `audit <dex>`, `bones <dex>`, `materials <trmtr path>`, `extract <path> <out>`, `texture <file.bntx> <out.png>`, `scan`, `has <path>...`.

`Cli/Blender/render_preview.py` renders a GLB (optionally posed at a clip/frame) from the command line for quick checks:
`blender --background --factory-startup --python Cli/Blender/render_preview.py -- model.glb out.png [clip] [frame] [--show-ao]`

## What's in the output

**GLB**
- Skinned meshes (full detail), skeleton, and effect locators (`eff_mouth01`, `eff_rangeattack01`... as nodes with `extras.locator`).
- Materials: base color, normal map, roughness/metallic, ambient occlusion (its own texture). Layered materials (eyes, flames) are baked from their layer masks and per-layer colors, including the eye highlight; unlit shaders use `KHR_materials_unlit`. All original material parameters are kept in `material.extras`.
- Every texture the materials, icons or folder hold that has no glTF role (subsurface masks, second normal maps, displacement, icons...) as images with `extras.role = "unreferenced"`.
- Every animation clip, plus in `animation.extras`: `events` (notifies: cries, sound effects, effect-start triggers, with times in seconds), `materialTracks` (e.g. eye UV offsets), `visibilityTracks` (meshes shown/hidden over time) and `morphTracks`. Meshes hidden by default use `KHR_node_visibility`.

**JSON sidecar** (`<name>.json`)
Everything glTF can't hold: the catalog entry, the animation controller (state machine, layers, parameters, look-at, spine, slope, motion detector), the Pokémon's config (size class, camera framing), the material table and every material set (normal, rare, edit). Files with a PokeDocs schema are decoded to JSON; files without one are stored as base64.

Most viewers (Blender included) ignore the custom extras; they're there for engines and tools that read them.

## Sounds

Scarlet/Violet's audio is a loose folder next to `arc/`: `audio/wwise/bin/Switch/` with Wwise soundbanks (`BATTLE_SYSTEM.bnk`, `PM_VOICE.bnk` cries, `PM_SKILLS.bnk` move sounds...) and packages (`Stream.pck`...). `WwiseSounds` resolves an event name (Wwise IDs are the FNV-1 hash of the lowercase name) through its Play actions and switch containers to the audio data in a bank or package. The audio is Wwise Vorbis or Platinum ADPCM; vgmstream decodes both. Event names: the community list [wwiser-utils](https://github.com/bnnm/wwiser-utils) `wwnames/Pokemon Scarlet + Violet (Switch).txt`.

## Game data

Besides models and sounds, the tool converts the data a game needs to replay battles and fill a world: move effects, overworld behaviour, Tera Raids, who lives where, and the message text. Each command writes JSON (formats described in the code that makes them, under `Runtime/Scarlet`, `Runtime/Sword` and `Runtime/Ctr`).

| Command | Writes |
|---|---|
| `behaviour --hashes <list> --dex <dex.json> --out <dir>` | the overworld AI (Scarlet/Violet's tables): `species/`, `trees/`, `actions/`, `conditions/`, `wild.json`, `partner.json`, `timing.json` |
| `raids --dex <dex.json> --out <raids.json> [--frames <raidframes.json>]` | the Tera Raid bosses; `--frames`: each raid move's length on its own too |
| `spawns --dex <dex.json> --out <spawns.json>` | where the wild Pokémon live: biome tags, media, which biomes border which |
| `trainers --dex <dex.json> --out <trainers-sv.json>` | every Scarlet/Violet trainer (`world/data/trainer/trdata` with its `trtype` classes): id, name, class, single or double battle, whether they Terastallize, battle lines and team (species, level, moves, item, ability, nature, IVs, EVs, Tera type, gender, shiny) in Showdown's names. Names, classes and lines come from the game's own English text (`trname`, `trtype`, `trmsg`; the start line from the battle's talk table `trenv`: its StartCheck event's text in `script/btl_talk`), items and abilities through `itemname` / `tokusei` and the personal table. Format: `Runtime/Scarlet/SvTrainerImport.cs`. Example: `pokemodelexporter trainers --dex dex.json --out trainers-sv.json` |
| `trainers-swsh` / `trainers-lgpe --dex <dex.json> --out <file.json> [--swsh <folder> \| --lgpe <folder>]` | every Sword/Shield or Let's Go Pikachu / Eevee trainer in the same format as `trainers` (game `swsh` / `lgpe`), read from the loose records under `bin/trainer/` (`trainer_data`, `trainer_poke`, named by `trainer_id_hash_table.tbl`; the record layouts are in `Runtime/Sword/GfTrainerImport.cs`): id, name, class, single or double battle, battle lines and team (species and form, level, moves, item, ability, nature, gender, IVs, EVs). Sword/Shield adds each Pokémon's Dynamax: `gimmick` `dynamax` or `gmax` on the one that Dynamaxes, and `dynamaxLevel`; Let's Go adds `avs` (Awakening Values) and `gimmick` `mega` on the one that Mega Evolves, with its Mega Stone as the held item (Charizard's X or Y). Names, classes and lines from the game's English text (`trname`, `trtype`, `trmsg`), items and abilities through `itemname` / `tokusei` and Sword/Shield's personal table. The game folder defaults to `<games>/sword-shield` or the Let's Go folder under `<games>`. Example: `pokemodelexporter trainers-swsh --dex dex.json --out trainers-swsh.json` |
| `za-trainers --hashes <legends-za hashes_inside_fd.txt> --dex <dex.json> --out <trainers-za.json>` (with `--game <legends-za folder>`) | every Legends Z-A trainer in the same format as `trainers` (game `za`), read from `world/ik_data/trainer/trdata` (Scarlet/Violet's table layout, decoded with its own `.bfbs`): id, class (`trtype` / `trtype2`, stored as FNV-1a 64 hashes of the class labels: the class a male / female player sees), team (species and form, level, moves and which are Plus Moves, item, gender, shiny, alpha, IVs, EVs) and `gimmick` `mega` on the one holding a Mega Stone; the trainer's `tera` is its Mega Evolution flag. Z-A has no doubles and no start lines in `trmsg`: names, classes and lines come from the game's English text under `ik_message/` (`trname`, `trtype`, `trmsg`'s losing lines, the event scripts' `msg_<event>_btl..` lines as start lines). trdata names nobody, so the reader finds who each trainer is from the trid itself (the Z-A Royale's ranked trainers), the speaker code of its event's battle lines (`namelist`'s line), a short table of ids in the code, and the same faction and ace as a named team. Also per trainer: `zaRank`, `place` (the event battle area the hash list names for it, `<area>/bae_<event>_`), `asset` (the field trainer's look, `za_trainer_data`); and a `names` table of every trainer name label. Format: `Runtime/Scarlet/ZaTrainerImport.cs`. Example: `pokemodelexporter --game "<games>/legends-za" za-trainers --hashes hashes_inside_fd.txt --dex dex.json --out trainers-za.json` |
| `trainers-usum --dex <dex.json> --out <trainers-usum.json> [--usum <RomFS folder>] [--lines <list.json>]` | every Ultra Sun / Ultra Moon trainer in the same format as `trainers` (game `usum`), read from an extracted RomFS's GARCs: `a/1/0/6` the trainers (class, Pokémon count, battle items, AI flags), `a/1/0/7` their Pokémon (32 bytes each), `a/1/0/5` the classes, `a/0/1/7` the personal table (abilities by slot). Each trainer: id (`tr` + the record's index), name, class and team (species and form, level, moves, item, ability, nature, gender, IVs, EVs); a Z-Crystal or Mega Stone is the held item and sets `gimmick` `z` / `mega`. Names, classes, items and abilities come from the game's English text (`a/0/3/2`), decoded by the same reader as the other games' text. The record layouts and what isn't in them (single or double, the battle background, which battle line is whose: the field scripts decide those) are in `Runtime/Ctr/UsumTrainerImport.cs`. The game links no battle line to its trainer in data (its field scripts choose them), so `--lines` takes a list of line numbers per trainer: any JSON whose objects carry `"lines": { "tr023": { "lose": 32, "start": [127, 8] } }` (`lose`: a line of the trainer text, file 109 of `a/0/3/<language>`; `start`: file and line of the story text, `a/0/4/<language>`); the command decodes those lines from the game's own text into each trainer's `lines`. The RomFS defaults to `<games>/ultra-sun-moon/[update|base]/RomFS`; without one the command writes nothing. Example: `pokemodelexporter trainers-usum --dex dex.json --out trainers-usum.json` |
| `messages --hashes <list> [--lang English] --out <dir>` | the message text as JSON, one file per table plus `index.json` |
| `movefx --hashes <list> --out <dir> [move numbers...]` | every move's effects as `<move, 4 digits>.json` (and its other moments, `<move>_<suffix>.json`), the battle's own effects (`es`, `ee`, `etb`, `eb` + number: entries, exits, ball throws...), `tera.json`, `tera_down.json`, `raid.json`, `picnic.json`, `evolution.json`, the particles' `textures.json` and `primitives.json` (which archive files they use), `battlecamera.json` and `pokesizes.json`. With `--game <Legends Z-A>` and its hash list it adds `mega.json` and `rogue.json` (Mega Evolution) and merges its textures and primitives into the same files |
| `pokesizes --out <dir>` | every model's size class alone (`movefx` writes it too) |
| `swsh-movefx [--swsh <Sword/Shield folder>] --out <dir> [moves...]` | Sword/Shield's move sequences as `swsh<move>.json` in the same format, plus `swsh_gstorm.json` and `swsh_dmaxland.json`; their particles join `textures.json` / `primitives.json` |
| `swsh-dynamax <Sword/Shield folder> --out <file.json>` | every species' Dynamax scale and column, with the stage's places and waiting cameras |

- `--hashes` is the game's file list ([PokeDocs](https://github.com/pkZukan/PokeDocs) `SV/Hashlists/FileSystem`, `hashes_inside_fd.txt`; Legends Z-A has its own). `--dex` is a species list in Pokémon Showdown's dex format (names by National Dex number and form).
- `--games <folder>`: where the games are (every command): Scarlet/Violet = `<folder>/scarlet-violet`, Sword/Shield = `<folder>/sword-shield`, Oodle = the newest `oo2core_*` in the folder. `--game` and `--oodle` still override one.
- `--svshaders <dir>` (`movefx`, `swsh-movefx`): also translate the particles' compiled custom shaders into Unity shaders there, and name each emitter's shader by key in the JSON. `--keys-only`: name the keys in the JSON without writing the shaders (for a program that serves the JSON and has its shaders from elsewhere); the JSON is the same either way.
- On Linux the same commands run with linoodle (`docs/linux.md`).
- Run the commands in the order of the table when you want all of it: `raids --frames` and `movefx` write into the same folder, `movefx` for Legends Z-A and `swsh-movefx` add to Scarlet/Violet's `textures.json` / `primitives.json`.

**From your own program.** Compile `Cli/GameData/*.cs`, `Cli/SwshMoveFxCommand.cs` and `Runtime/**` into it and call `GameDataCommands.Run(args)` with the same arguments as the command line (`GameDataCommands.Handles(command)` says which commands it takes). Run one command per process, e.g. by starting your own program again with an argument that routes to it: the converters keep state for the whole process (the shaders already made, per-run options).

## Battle stages

Sword/Shield's battle areas (`battle/data_table/background.prmb`: 71 areas) convert to one static GLB each with `SwshField.Export` (`Runtime/Sword/SwshField.cs`), and to a stage list with `SwshStages` (`Runtime/Sword/SwshStages.cs`).

| Command | Writes |
|---|---|
| `swsh-stages <sword-shield folder> [--out <stages.json>]` | every battle area: id, area, ground kind, the move Nature Power becomes there, the place's English name, its light preset (`fel_NNN`, from the area's placement), its models and their shaders, whether every material is one the field shaders below translate (`drawable`), the battle's centre and turn, and the floor measured under every place a battle uses (single, double, the Dynamax giants', the trainers'). Format: `SwshStages.ToJson`. Example: `pokemodelexporter swsh-stages "<games>/sword-shield" --out stages.json` |

**What a field GLB holds** (`SwshField`): the area's models (`field/model/<area>/`) moved so the battle's centre is the origin, its textures (`archive/field/area/texture/<area>.gfpak`), the resident sky dome and clouds, and in each material's `extras` the game's own parameters (values, colours, static switches, texture slots). The root's `extras.blobs` carries what an engine needs to draw the area as the game does: the light probes (`cube-rgb-f32`), the area's light presets at its five times of day and the Dynamax one (`light-json`), the Dynamax landing cameras (`camera-json`), and since version 12 the backdrop's cubes (`cube-bc`: the first mip's blocks per face as stored, `format` = the BNTX format code).

**The field shaders**, read from each material's compiled program in the area's shader pack (`archive/field/area/shader/<area>.gfpak`, `<material>.bnsh_fsh` keeps the NV assembly text). `SwshField.DrawnShaders` lists the ones translated:
- `FieldDefaultShader`: the fields' lit material (GGX direct light, the area's diffuse and specular probes, rim light, cloud-shadow projection, second base colour, baked multiply map). `SwshField.ProgramAlpha` reads what each program writes to alpha.
- `SkyDefaultShader`: the area's painted backdrop, a dome round the area. Its picture is a cube (`SkyMap`, BC6H) looked up along the direction from `CenterPosition` (the area's centimetres); `ShadingMode` 1 lights it: `SkyIntensity x (sky x ambient x AmbientMultiplier + sky x light x DirectionalMultiplier x saturate(-light.y) / pi)`, `ShadingMode` 0 draws the picture as it is. Its alpha, `MaskMap` (a BC4 cube) or the picture's r + g + b, is tested against `DiscardValue`, so the resident sky shows through the cut-outs. The GLB keeps `CenterPosition` from the battle's centre as `centreLocalX/Y/Z`.
- `WaterShader`: `FieldDefaultShader`'s lighting on `BaseColor0Constant`, with F0 from `SpecularColor0`, roughness `RoughnessConstant` and the ambient x `AmbientMultiplier`. The normal is `lerp(NormalMap1, NormalMap0, LayerMaskScale x BaseColor1Alpha)` in world space, each map on its own UV transform (the GLB leaves the water's first UV set as stored). With a `Flowmap`, the normal and specular maps move along `FlowPower x (1 - 2 x flow.xy)`: two samples at phases `frac(t x FlowSpeed)` and `frac(t x FlowSpeed + 0.5)`, blended by `|1 - 2 x phase|`. Water is opaque (`BlendMode` 0).
- `LocalLightShader`: a light volume (a 1 cm cube scaled to the light's reach) that reads the scene depth and multiplies what is drawn by `1 + LocalLightColor x LocalLightIntensity x saturate(1 - (d2 / r2)^AttenuationFactor)^2 / d2`, with `d2 = max(distance^2, (MinDistance / 100)^2)` in metres (blend 4: destination x source).
- `GrassBillboardShader`: `BaseColorMap` cards (alpha tested) lit by `light x saturate(-light.y) / pi + DiffuseProbe(up) x ProbeIntensity / pi + ambient`, plus `light x RimColor x RimIntensity x (1 - view.y)^RimPower`.

`Formats/Bntx.CubeBlocks` reads a block-compressed cube's faces without decoding them.

Since version 13 a field whose preset was fitted for a signature move (`SwshLightPreset.AreaPresets`) also carries its area's own placement preset, with a `presets` blob (`presets-json`: `{"field": <the fitted one>, "own": <the placement's>}`), so an engine can draw the area as a battle stage on its own light; the stage list names the placement's preset for every area (`SwshStages` 5).

**Let's Go Pikachu / Eevee's battle backgrounds** (`archive/background/btl_<N|F>_<name>.gfpak`, listed by `battle/data_table/beluga_background.prmb`) convert with `LgpeStage` (`Runtime/Sword/LgpeStage.cs`):

| Command | Writes |
|---|---|
| `lgpe-stage <lets go folder> <background> --out <file.glb>` | one background as a static GLB: its model through its bones, every texture slot as an image, the game's material parameters in each material's `extras` (as the field GLBs), and `lightX/Y/Z`: the direction of the light set the material names (`LightSetNo`), from `field/draw_env/default/EnvDirLight<n>.gfblt`. UVs stay as stored. Example: `pokemodelexporter lgpe-stage "<games>" btl_N_nibi --out nibi.glb` |
| `lgpe-stages <lets go folder> [--out <stages.json>] [--all]` | the stage list in `swsh-stages`' format with `"game": "lgpe"` and ids `lgpe:<archive>` (the Gyms, the Elite Four, the Champion and Silph Co.; `--all`: every archive), plus the background table's rows (which archive each row names) |

What the files hold, as read:
- The background is centred on its own origin; there is no per-background placement or camera.
- Let's Go has no time-of-day presets. `field/draw_env/<default|dungeon|room|test>/` holds four light sets (`EnvDirLight0-3`, `EnvAmbLight0-3`), each a direction, a colour and an intensity (`LgpeStage.ReadLight`).
- `beluga_background.prmb`: two lists of 45 rows (the battle backgrounds, then the `btl_F_*` field variants). Each row has a name hash, a Japanese label, and its archive, model and clip-config paths (`LgpeStage.Rows`).
- The materials are toon shaders (FieldObjectShader and its `_room` / `_Emission` variants, FieldDefaultShader, FieldBattleShader01, FieldCliffShader01, FieldRockShader, FieldGrassShader01/02/05, FieldTreeShader01/04, FieldWaterShader01/02). Their light is baked in the vertex colours and in a toon table (`ShadowToonTable` / `lightToonTable`) sampled by `dot(N, -L) x 0.5 + 0.5`, lerping from `Shadow_Color` to white; there are no probes. Each material's compiled program is in the archive (`<material>.bnsh_fsh`, NV text).
- The formulas as translated:
  - **FieldObjectShader** (and `_room`, `_Emission`, FieldDefaultShader): colour = `Texture01` x light x vertex colour. TextureBlendType 1 adds `Texture02` x its alpha; type 2 multiplies by `lerp(1, Texture02, its alpha)`. `_Emission` adds `HighlightMap.r` x `Reflection_tex`, looked up from the view direction. The rim is `saturate((saturate(1 - N.V) - Min) / (Max - Min))` x `Strength` x `RimColor`.
  - **FieldBattleShader01** (the battle ground): two grounds, each `lerp(Tex01, Tex02, BlendTex(uv x 0.3))` plus its rim x its `HighlightMap` alpha, mixed by the vertex alpha.
  - **FieldTreeShader04** (additive, no vertex colour): the leaves plus a dark shading map on the second UV set, plus the rim, plus `Shadow_Color x (1 - a view-and-light term)`.
- Every colour ends as `lerp(c, c x OnGameColor, OnGameColorVal)`. Alpha = the texture alpha x the vertex alpha x `Transparent` x `OnGameAlpha`, discarded at or under `DiscardValuie`.

## Code

- `Runtime/`: engine-independent C# library (no dependencies, C# 9 / .NET Standard 2.1 compatible). Also usable as a Unity package (`package.json`). Entry points: `SvExporter` (Dex number -> GLB + actor manifest, in one call), `SvPersonal` (species mapping), `WwiseSounds` (event -> sound data). Other games: `Runtime/Sword` (Sword/Shield: `SwshGame`, `SwshModelExport`; Let's Go Pikachu / Eevee, read with Sword/Shield's readers: `LgpeGame`, `LgpeModelExport`, `LgpePeople`), `Runtime/Ctr` (Ultra Sun/Moon: `CtrPokemon`, `UsumPeople`, `CtrSound`, `UsumTrainerImport`), `Runtime/Scarlet/ZaPeople` (Legends Z-A people; its Pokémon go through `SvExporter`), `Runtime/Masters` (Pokémon Masters EX's trainers: `MastersGame`, `Lmd`, `MastersPeople`; its textures through `Runtime/Formats/Ktx` and `Etc2`).
- `Cli/`: the command-line tool. It builds into `.build/` (Unity ignores dot-folders; `bin/` inside the package would be imported as a plugin).

Formats are implemented from public research: the [PokeDocs](https://github.com/pkZukan/PokeDocs) FlatBuffer schemas and hash lists, the published BC7 specification (tables as in Rich Geldreich's bc7decomp, MIT/public domain) and the Tegra X1 block-linear layout. ETC2 / EAC and KTX 1.1 come from the Khronos specifications; Pokémon Masters EX's LMD and SFF files from our own reading of the files (no schema is public).

## Legal

Game assets belong to Nintendo / Game Freak / The Pokémon Company. Only convert files from copies you own, and don't share the output. The tool reads already-extracted files only: it has no keys and does no decryption, for any game.

The code is under the MIT license (`LICENSE`); that covers this tool's code, not the games' files or anything converted from them.
