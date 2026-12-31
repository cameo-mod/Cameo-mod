# How original pictures and sounds become ours

For someone who has the mod repository and an installed copy of Command & Conquer Generals and Zero Hour. The scripts named here are ours and are not in the
repository yet; the list at the end says which ones each step needs. Several have their folders written as constants near the top (the game installs, Blender,
the tools folder): set those first. Placeholders: `<repo>` the mod repository, `<tools>` our scripts, `<zh>` the Zero Hour install, `<out>` a scratch folder.

## 1. What you need

- Blender 5.2 and the OpenSAGE plugin for W3D models (`blender --command extension install-file -r user_default <io_mesh_w3d.zip>`).
- Python 3.12 with Pillow, NumPy and psutil. Node, for the archive extractor.
- `<repo>/tools/audit/miniyaml.py` to read the mod's rules. Never read them line by line.

## 2. Find out what the original draws

Read the retail INI, Zero Hour first (`INIZH.big`, `Data/INI/Object/`). The object's `Draw` block gives the model (`Model = ...`), the skeleton and the
animation per condition state. `ObjectReskin <New> <Parent>` is inheritance. Zero Hour redefines many Generals objects and wins. We parse all objects once
into a table (`roster/generals-objects.json`: primary model, animations, textures) and map each mod image to a retail object
(`roster/actor-model-overrides.json`).

    py <tools>/retail_big.py --count
    py <tools>/retail_big.py --extract INIZH.big "Data\INI\Object\<file>.ini" <out>\<file>.ini
    node <tools>/extract-w3d-unit.mjs --unit <model> --list
    node <tools>/extract-w3d-unit.mjs --unit <model> --out <out> --variants

## 3. Render

`batch-render-sprites.py` extracts, renders each facing, renders a second pass that holds only the player-color parts (the mask), and finishes a sheet.

    py <tools>/batch-render-sprites.py --category infantry --image <image> --check
    py <tools>/batch-render-sprites.py --category infantry --all-confidence --image <image> --run --force

Settings, by environment variable:

| Setting | Value | What it does |
|---|---|---|
| `GENERALS_ACTOR_MAP` | a JSON file | which model, skeleton and animations an image draws |
| `GENERALS_RENDER_OUT` | `<out>` | render elsewhere than the installed sheets |
| `GENERALS_UNIT_MODEL_PX` | `1.846` | screen pixels per model unit, one size rule for every unit |
| `GENERALS_RENDER_RES` | `{"<image>": 3.0}` | renders larger; the sheet is then installed at the matching smaller size |
| `GENERALS_STRUCTURE_RES` | `{"<image>": n}` | the same for buildings |
| `GENERALS_SCREEN_TRUE`, `GENERALS_LINEAR_FACINGS` | `1` | facings point where the screen shows them |

Camera (in `blender_render_facings.py`): orthographic, pitch 40 degrees (the engine's own tilt, do not change it), 8 facings for soldiers and 32 for most
vehicles, yaw offset 90, padding 1.15, transparent film. Soldiers are posed from their stance clip, then walk, attack, death and idle clips; the original's
models load as a T-pose otherwise. A turret is a second pass (`--only-bone`), the body is rendered with it hidden (`--hide-bone`), both turning about the
same point. Buildings take their yaw from the object's `PlacementViewAngle` and their size from its footprint at 48 pixels a cell.

One cell is 48 pixels, 1024 world units. A sheet pixel `p` is drawn at `Scale * (p - size/2 + Offset)` from the actor's middle. The engine counts facings
counter-clockwise: engine facing = (1024 - clockwise facing) mod 1024.

## 4. Palette, player color and scale

- A sheet is an 8-bit indexed PNG with its palette inside and the text chunks `FrameSize` ("W,H") and `FrameAmount`, one horizontal strip.
- Indices 176 to 191 are the player color (`PlayerColorPalette RemapIndex`). Nothing else may land there. A full-color PNG can never be player-colored.
- Vehicles and buildings share one 239-color table (`finish-sprite-sheet-239.py`, `roster/data/generals-palette-239.json`).
- Soldiers each have their own 238 colors, embedded in the sheet (`PaletteFromEmbeddedSpritePalette`), so their texture colors survive. Their color is the
  original texture's: a gain per model, the mean texture color (meshes weighted by area) over the mean rendered color (`soldier-gain-1225.py`).
- We keep the original's brightness. Soldiers look darker than vehicles because their textures are darker.
- Exclude every new palette from the water palette rotation (`RotationPaletteEffect` in `rules/palettes.yaml`), or parts of the picture pulse.
- Keep the drawn size when you re-render at higher resolution: `install-keep-scale.py` computes the new `Scale` from the old opaque height.

## 5. Shadows

Cast from the model, down and to the right like the mod's own buildings:

    blender -b -P <tools>/blender_render_facings.py -- --model <file.w3d> --out <out> <same camera arguments> --samples 8 --shadow-only=0.218,-0.590,-0.777,0

The first three numbers are the light's direction, the fourth the sun's width (0 = hard edge). Downscale with a box filter and count a pixel as shadow from
102 of 255. Draw it black at alpha 140 (soldier sheets: palette index 192). Render on a wider canvas than the picture and refuse the result if shadow touches
a border. A first pass without `--shadow-only` must equal the recorded frames; that proves camera and pose match. No ground shadow on parachute or rope
pictures. A parachute picture made from a standing one needs index 192 cleared. Building pads and wreck slabs cast footprints: drop flat low faces
(`--shadow-drop-flat 4`, `--shadow-drop-low 5`).

Soldier chain, in order: render, `soldier-shadow-render-1225.py`, `soldier-shadow2-1226.py`, `soldier-assemble-1225.py <side> <image>`,
`soldiers-row-build-1226.py` (writes sheets, sequences and rules to a row folder), `fix-soldiers-1226.py --apply` (and `--revert`). A soldier with no
earlier render goes through `soldier-new-two-1226.py` and `soldier-new-prep-1226.py` first.

## 6. Sounds

Events are in `SoundEffects.ini`, `Voice.ini`, `Speech.ini` and `Eva.ini`; defaults in `Default/` (Volume 100, Limit 4). Clips are in the `Audio*` and
`Speech*` archives of both installs, found by base file name. Extracted speech is 16-bit mono wav; the engine reads the header, so the same bytes work
under the file name the mod asks for.

    py <tools>/retail_big.py --list SpeechEnglishZH.big
    py <tools>/audit-retail-audio.py                      (what the original plays, per unit, against what the mod resolves)
    py <tools>/wire-generals-eva.py --check | --apply | --verify

- Our copy of a clip is `bits/generals/generals_<clip>`. Never edit a shared voice set: define `Generals_<set>` with the names replaced and point the actor's
  `Voiced: VoiceSet` at it.
- Retail voice classes to mod voice sets: Select, Move, Attack as named; Create is Build; TaskComplete is CaptureComplete; Fear is Feedback.
- Loudness: retail `Volume` reads as linear loudness around 90, the median unit voice. In decibels, 33.2 x log10(Volume / 90). The mod's `Volume` and
  `SoundVolume` are amplitude: (Volume / 90) ^ 1.661. Before scaling a clip, check that no yaml already lowers it, and that the file does not also serve a
  louder event (then put the volume on the weapon).
- An `AmbientSound` with no `Interval` loops.
- Proof without speakers: run with `ALSOFT_DRIVERS=null`. The stock engine logs only missing files (`sound.log`). We build a test engine that also logs every
  sound asked for (`build-sfxbin.py`).

## 7. Proving a picture or a sound

Run a hidden game on a small map with the units placed, take screenshots (the module's `ShowcaseScreenshots` trait), and look at them at game size. Then one
real match with computer players: our single scenes passed while other things only showed in a match. To force one animation for a picture, clone the actor
with `WithInfantryBody: StandSequences: <name>`.

## 8. The traps that cost the most time

1. A name tells you nothing about the model. The Crusader draws `AVLeopard`, the Scorpion `UVLiteTank`; the files that look right are used by nothing. The
   Toxin Rebel has their own model (`UIRGrdTOX_SKN`) and we drew them with the plain Rebel's until the last day. Read the object.
2. A sequence you do not write is inherited. Soldiers showed another game's pictures under our colors (garbled shapes) in the second standing pose and under
   the parachute, only when chance picked it. Vehicles showed an old turret floating on them. Resolve every sequence the traits can play and check each one
   draws your file.
3. Values come from parents. A tool that reads the merged rules and then edits text must edit the node where it is declared, or it writes nothing and says
   nothing. Count what you planned against what you wrote.
4. A test map with no unit on the enemy side is won at once: the game stops ticking and takes no pictures, for as long as you wait.
5. A weapon override for a warhead no parent defines merges into a node with no type and the game crashes on load.
6. Shadows render cut off at the picture's own border and nothing complains. Check the border pixels of the render.
7. "The original has no sound for this" was wrong more than once. Search by the retail code name, in all archives of both installs, weapon effects and death
   modules included, before saying so.
8. Player color lives in the indices. A mask rendered with another turning point puts the color beside the trim; judge it in blue on a light ground, in every
   damage state.

## Scripts these steps use

Paths are relative to our tools folder. "Loads" are other scripts of ours it runs or imports; standard library modules are left out.

| Script | What it does | Loads and needs |
|---|---|---|
| `retail_big.py` | reads the game archives | none |
| `extract-w3d-unit.mjs` | pulls a model, its clips and textures | `extract-big.mjs` (Node) |
| `batch-render-sprites.py` | extract, render, mask, finish | `blender_render_facings.py`, `finish-sprite-sheet.py`, `retail-scale-table.py`, `run_blender_hidden.py`; Pillow, NumPy, miniyaml |
| `blender_render_facings.py` | renders facings, masks, shadows | Blender, io_mesh_w3d |
| `run_blender_hidden.py` | starts Blender with no window | `run-blender-hidden.py` |
| `finish-sprite-sheet.py`, `finish-sprite-sheet-239.py` | crop, anchor, index, strip | Pillow, NumPy |
| `build-generals-palette.py` | the shared color table | `finish-sprite-sheet.py` |
| `retail-scale-table.py` | the original's model sizes | `make-comparison-png.py` |
| `install-generals-sprites.py`, `install-keep-scale.py` | copy sheets in, write sequences | `find-dangling-node-removals.py`, miniyaml |
| `audit-team-masks.py`, `audit-pixel-density.py`, `check-heading-tables.py` | checks | `audit-cut-sheets.py`, `resolved_cache.py`, miniyaml |
| `scratch/soldier-new-two-1226.py`, `scratch/soldier-new-prep-1226.py` | a soldier with no render yet | `batch-render-sprites.py`, `scratch/soldier-gain-1225.py`, `scratch/stage-soldiers-1222.py`, `scratch/muzzle-game-1224.py` |
| `scratch/stage-soldiers-1222.py`, `scratch/soldier-gain-1225.py` | full-color pictures and color gain | `scratch/soldier-colour-funcs-1222.py`, `scratch/palette-fit-finished-1222.py`, `scratch/refinish-239-1222.py` |
| `scratch/soldier-shadow-render-1225.py`, `scratch/soldier-shadow2-1226.py` | soldier shadows | `blender_render_facings.py`, `run-blender-hidden.py`, `scratch/muzzle-game-1224.py` |
| `scratch/soldier-assemble-1225.py` | one color table per soldier, sheets | `scratch/soldier-palette-1225.py`, `scratch/soldier-shadow-render-1225.py` |
| `scratch/soldiers-row-build-1226.py`, `fix-soldiers-1226.py` | rules and sequences; apply and undo | `promotion_model_1221.py`, `backup_key.py` |
| `scratch/vehicle-headings-build-1226.py`, `fix-vehicle-headings-1226.py`, `wire-screen-true-parts-1226.py` | vehicle facings, turret and fire port places | `scratch/battleship-sheet-1224.py`, `own_files_1222.py`, `promotion_model_1221.py` |
| `scratch/emp-masks-1226.py`, `scratch/emp-row-build-1226.py` | the EMP sparks | `blender_render_facings.py`, `promotion_model_1221.py` |
| `promotion_model_1221.py` | resolves the mod's rules with our changes | miniyaml, `find-dangling-node-removals.py` |
| `audit-retail-audio.py`, `audit-generals-audio.py` | what plays, what is missing | miniyaml |
| `wire-generals-eva.py` | announcer lines | `audit-generals-audio.py`, `eva-retail-table.py`, `retail_big.py` |
| `wire-retail-voice-gaps.py`, `wire-retail-ambient-loops.py`, `wire-retail-music.py` | voices, loops, music | `audit-retail-audio.py`, `fix-fidelity-outliers.py`, `wire-weapon-fire-sounds.py` |
| `wire-weapon-fire-sounds.py`, `wire-retail-impact-sounds.py` | weapon and impact sounds | `audit-armor-vs-retail.py`, `fix-armor-overrides.py`, `audit-retail-fx-sounds.py` |
| `fix-generals-sound-mix-1222.py` | loudness | `wire-radio-squelch.py` |
| `build-sfxbin.py` (kept with the sound work) | test engine that logs every sound | the engine source |
