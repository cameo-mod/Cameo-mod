# The picture and sound tools

What each step needs and how to run it: `../HANDOVER-pictures-and-sounds.md`, whose last table lists the scripts, what they do and what they load. Test-game
scripts in this folder are described in `README-test-games.md`.

These are copies of the working scripts, cleaned of one machine's folders and internal notes. Each compiles; none was run again from this folder.

Before running:

- The scripts expect `tools/` and `roster/` side by side. The tables are here under `roster/`; move that folder up beside this one, with `tools.audit`
  (`tools/audit/miniyaml.py`) from the mod repository.
- Set the folders, as environment variables or where a script says `<set this: ...>`: `BLENDER_EXE`, `BLENDER_SCRIPTS`, `GENERALS_INSTALLS`,
  `GENERALS_DIR`, `ZERO_HOUR_DIR`, `GENERALS_INI` (extracted INI), `GENERALS_SOURCES`, `CAMEO_REPO`.
- `scratch/muzzle-game-1224.py` is a stand-in for a module that makes long renders wait until the computer is free. Put your own rule there.
- Some scripts read working folders of ours (`roster/_work/...`) that their earlier steps write. Expect to adjust those paths.

Tables: `roster/actor-model-overrides.json` keeps names only (our notes and another mod's entries removed; the Toxin Rebel points to their own object).
Left out because your install makes them again: `generals-objects.json` (`parse-generals-objects.py`) and `actor-model-map.json`
(`map-actors-to-models.py`). No file of the original game, picture, sound or font is here.
