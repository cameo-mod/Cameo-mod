# How our scripted games and the two-player test work, and the traps

For someone who has the mod repository. The scripts named here are ours and are not in the repository yet; the list at the end says what each one loads.
The game runner and the hidden desktop are Windows only. Placeholders: `<repo>` the mod repository built as usual, `<tools>` our scripts, `<out>` a scratch folder.

## 1. A hidden, silent game

`run-game-hidden.py` creates a Windows desktop that is never shown (`CreateDesktopW`) and starts the game on it, so no window ever appears. The game still
renders, ticks, and writes replays and logs there.

    py <tools>/run-game-hidden.py --until-exit --seconds 600 --cwd <repo>/engine -- <repo>/engine/bin/OpenRA.exe
        Game.Mod=cameo Engine.EngineDir=.. Engine.ModSearchPaths=../mods,./mods Engine.SupportDir=<out>/support
        Launch.Map=<map folder name> Graphics.Mode=Windowed

- **Silent:** set the environment variable `ALSOFT_DRIVERS=null`. The engine then finds no sound device of the name in the settings and uses the empty one.
- **No picture needed:** `Game.Platform=Null` instead of the graphics settings (the repository has `OpenRA.Platforms.Null`). It uses under half the memory and is
  right for anything about rules, orders and sync. Missing or wrong pictures only show in a drawn game.
- **Its own support folder, always:** a copy of `settings.yaml` with a neutral player name, and a folder link to the installed game content. A game that uses the
  real support folder writes its command-line settings back into the player's settings.
- **How it ends:** `--seconds` closes it whatever it does; `--until-exit` waits for the game to leave by itself (a test trait calls `Game.Exit`). Our match runners
  also read the tick from the log, close the game at the tick they want, give up when no tick comes for some minutes, and close it when free memory drops under
  3 GB.
- The last line, `RESULT {...}`, has `exit_code`, `exited_early`, `seconds`, `world_loaded_after` and `visible_windows`, which must be 0.

A world takes one to two minutes to load. A drawn three-player match peaked near 6 GB of memory, one without graphics near 3 GB.

## 2. A scripted scene on a small map

A test map is a folder with `map.yaml`, `rules.yaml` and `map.bin`, put in `<out>/support/maps/cameo/{DEV_VERSION}/<name>/`, so nothing in the repository changes.
`make-flat-map.py` writes a flat `map.bin`. In `map.yaml`: a playable human slot, one or two more players with `Enemies:`, the actors with owner and cell.
In `rules.yaml`: take out the victory conditions, set fog or explored map as the scene needs, give money, and add the script.

The script is either a Lua file or a small C# world trait compiled into the module of a **copy** of the tree (never into a change that goes up). Ours read a list of
steps such as `10 click <unit> <tunnel>`, `210 order <actor> UnloadShared`, `610 capture <actor> <player>`, `850 report`. A "click" asks the unit's order targeters
in priority order what the cursor would do and issues that order, as a player's click would. The trait writes one line per step and per report to the debug log
(`Log.Write("debug", "TP: tick ...")`): who is where, who is inside, what a building is doing, what a power's level is, and a final `END` line. A run without
`END` is not a result.

Run the same scene on the code **without** your change. If the old code does not show the fault, the scene proves nothing.

## 3. A bot match, and how to read it

`make-bot-match.py <repo> <support dir> <name>` takes a lobby map (an `.oramap` is a zip), turns three spawn points into three hard computer players (USA, China,
GLA) with their command centers, adds a playable slot that nobody plays (hidden in a corner), and adds a Lua script that prints `<tick>` every 25 ticks, counts
actors per side and moves the camera from side to side so that their pictures are drawn. Fastest speed, 100,000 cash. Start it with `run-game-hidden.py` on that
support folder with `Launch.Map=<name>`. We ended at tick 9,000 (about 8 minutes) by watching `lua.log` and closing the game; that watcher is not in the folder,
so write one or give `--seconds` enough time.

Read, in this order:

1. `exception-*.log` in the support folder: a crash. There must be none.
2. `sound.log`, `debug.log`, `lua.log` for "does not exist", "missing", "not found", "lua-error". A few announcer sounds without a file show in most matches;
   compare with a match on master.
3. Whether the thing you changed happened at all. A replay names what was ordered: search the `.orarep` bytes for the actor names. In one match the computer GLA
   player built no tunnel, so the match said nothing about tunnels.
4. `replay-decode.py` prints the order traffic of a replay.

One match proves little. Computer players do not repeat themselves from run to run; play several starts and report each.

## 4. The two-player network test

This checks that two computers that see different things stay in step. It runs on one PC: `NetHost` (a small console program that references the engine and starts a
dedicated server on the loopback address with the test map, chosen by title) and two hidden games started with `Launch.Connect=127.0.0.1:<port>`, each with its own
support folder. The first client to join is the admin and runs the computer players, so start it a minute before the second.

`run-game-hidden.py` refuses to start a second `OpenRA.exe`. For two clients give each a path of its own and set `OPENRA_TREE_FILTER` in the runner's own
environment (not with `--env`) to the part that only that client's command line has; then only a game with that part counts. In bash:

    OPENRA_TREE_FILTER='\net1\' py <tools>/run-game-hidden.py ... Engine.SupportDir=<out>\net1\support Launch.Connect=127.0.0.1:<port>
    OPENRA_TREE_FILTER='\net2\' py <tools>/run-game-hidden.py ... Engine.SupportDir=<out>\net2\support Launch.Connect=127.0.0.1:<port>

Build the server against your built engine and run it with the engine's dependency file:

    dotnet build scratch/NetHost/NetHost.csproj -c Release -p:CameoEngine=<repo>/engine -o <out>/nethost
    dotnet exec --depsfile <repo>/engine/bin/OpenRA.deps.json --runtimeconfig <out>/nethost/NetHost.runtimeconfig.json <out>/nethost/NetHost.dll
        Engine.EngineDir=<repo>/engine Engine.SupportDir=<out>/server Game.Mod=cameo Server.ListenPort=<port> "NetHost.Map=<map title>"

with `MOD_SEARCH_PATHS=<repo>/mods,<repo>/engine/mods` in its environment, and the engine's libraries from `engine/bin` copied beside `NetHost.dll`.

A test trait (`BombNet.cs` for the Bomb Truck) gives each client its scripted orders, and writes the world's sync hash every 100 ticks and one line per state of the
things under test. It passes only when all of these hold:

- no `syncreport-*.log`, no exception, no visible window;
- the sync hash of both clients is equal on every common tick up to the end, and the state lines are equal line for line;
- every scripted order was given and every event you wanted was seen;
- the two clients saw **different** things where they should (the USA client is fooled by the enemy's disguise, the GLA client is not). Without this, a test in
  which nobody is fooled passes too.

**Run the control before believing a pass.** The second client gets a copy of the rules with one value changed (the disguise takes 90 ticks, not 60). That game
**must** go out of step. If it stays in step, the test cannot see a difference.

Give it memory: two games and a server together; we asked for 15 GB free with one client drawing. A single replay played back with `Launch.Replay=<file>` also
checks the sync hash of every recorded frame and writes a syncreport on a mismatch.

## 5. The tests that run without a game

**Python (`tools/tests`), compared with master.** Many tests fail on master already, so only names that fail on one side and not the other count.

- Make two copies of the tree, one on master and one with the change, **without folder links and without `.git`**: tests write into the tree.
- `run-tools-tests.py run <copy> <result.jsonl>` runs one `unittest` process per file. A file that ends with exit code 5 and 0 tests is written for pytest: run
  those with `run-pytest.py`. Skipping this step silently runs nothing for them.
- `run-tools-tests.py compare <master.jsonl> <change.jsonl>` prints the names that differ.
- Some files take far longer than the others (`test_learn_council_resp*`): a 15-minute limit cuts them off, 40 minutes does not. A file that did not finish on
  one side cannot be compared. All 456 files took about an hour with 8 at a time.

**C#.** `dotnet test` on `OpenRA.Mods.Cameo.Test` and on `OpenRA.Mods.Generals.Test`, the Cameo one by its project (`CameoMod.sln` does not build it).

- Many Cameo tests compare lines of source **word for word**, some with spaces squeezed out. Before changing a shared line, search the test project for it. Add a
  line of your own beside theirs instead of rewriting theirs.
- A Generals test reads the compiled module for draws from the synced random generator; a new drawing class has to be listed or moved to the cosmetic one.
- Delete old result files before a run: a failed compile leaves the last results in place and they look green.

**Rules.** `OpenRA.Utility cameo --check-yaml <a map>` on master and on the change, and compare the error lines; `--resolved-rules <actor>` shows what the game
really loads for one actor. Run both sides with the same built engine.

## 6. The traps that cost the most time

1. **A game that never ticks.** A test map with a wrong actor name, or rules that fail to load, leaves the hidden game in the menu with no tick line. A map with
   no enemy is won at once and stops ticking. Both look like a hang.
2. **Removal lines.** `-SomeTrait:` for a trait that is not there stops the game at load. Two requests that each remove the same trait do this to each other.
3. **A check that cannot fail.** A replay or sync check that has never gone red on a broken build proves nothing; so does a fog test in which the other side was
   visible all along (a player with no building has its units revealed to enemies).
4. **"Ready" is not a button.** A support power without `Prerequisites` has level 0: the power manager says ready and the sidebar draws nothing. Log the level.
5. **Old libraries in a test copy.** After laying other source over a built copy, build again. Ours once ran new rules on old libraries ("Cannot locate type").
6. **The engine closes a shared tunnel** while a unit steps in and reopens only the one where the last unit arrives. Orders queued on the others wait forever
   (the tunnel request opens them itself).
7. **Lists in `content.yaml`.** Where two files set the same value the later line wins. A line-by-line merge of two requests can put a rules file under another
   heading; check the sections after a merge and load the rules.
8. **Unit tests can be green while the game is wrong**, and one scripted scene can pass while a match shows the fault. We now play one real match per request.

## Scripts these steps use

Paths are relative to our tools folder. "Loads" are other files of ours it runs or imports; standard library and psutil are left out.

| Script | What it does | Loads |
|---|---|---|
| `run-game-hidden.py` | starts a program on a hidden desktop | none |
| `make-bot-match.py` | writes the three-player test match of section 3 | none |
| `make-flat-map.py` | writes a flat `map.bin` | none |
| `link_guard.py` | refuses a write or delete that would go through a folder link | none |
| `check-bot-life.py` | did each computer player build and order anything | `a154-bots/study/read-orders.py` |
| `replay-decode.py` | orders of a replay | `replay-orders.py` |
| `scratch/ScriptedTunnelProbe.cs`, `scratch/BombNet.cs` | the test traits of sections 2 and 4, for a test copy of the module | none |
| `scratch/NetHost/Program.cs`, `scratch/NetHost/NetHost.csproj` | the server of section 4 | the engine's `OpenRA.Game.dll` |
| `scratch/run-tools-tests.py`, `scratch/run-pytest.py` | the Python comparison | none |

Left out: our match gates (`make-bot-match.py`, `run-game-hidden.py` and a look for `exception-*.log` do their job), our match and network runners (the watcher
that ends a game at a tick and the script that starts server and clients and compares their logs must be written new, from sections 3 and 4), and our scene and
test-copy builders (copy the tree, add the trait, build, and put the map in the support folder by hand, as in section 2).
