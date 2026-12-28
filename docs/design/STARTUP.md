# Faster Cameo startup

The goal is a responsive menu within 30 seconds of a repeat process launch on the same installation and profile. Test the menu, live background and a playable game separately. Cameo startup requires [cameo-mod/OpenRA#126](https://github.com/cameo-mod/OpenRA/pull/126). `mod.config` pins its merge commit `3835f7a8216347b304c64228ecd1167f7e461319`. Earlier engine versions cannot compile these mod sources.

## Starting normally

The Cameo logo appears at full brightness and holds for four seconds while loading continues. By default, the menu uses a black background and skips the shellmap world, simulation and artwork. The splash logo and menu music remain available. You can navigate, open Settings and quit while the catalog loads. Destinations that depend on the catalog or a world wait for their data. Use Back or **Cancel request** to withdraw a pending choice.

To opt into a live background, enable **Show the live menu shellmap** in Advanced settings. A static image covers the scene while it loads. Choosing Skirmish during catalog loading, rule loading or music preparation can skip the scene. A late request can interrupt private shellmap actor creation. Shared rules callbacks and any world construction already in progress finish before entering the lobby. Cancelling a request keeps the menu active. Leaving the lobby resumes the scene on the current submenu.

During interactive startup and when resuming skipped scenery, the menu waits for about 350 ms without input before showing the live scene. A direct post-match reload bypasses this wait. The wait ends on an explicit request and is capped at two seconds so continuous input cannot hold the scene indefinitely. The first render can still delay a frame. Menu music uses the installed tracks and current playback settings.

The shellmap decodes sprite files as it needs them, so the menu can use considerably less memory before a match. A new animation can cause a short delay the first time its art appears. Normal matches, replays and the editor still prepare their full sprite sets. The first match can take longer to load.

## Settings → Advanced → Startup and storage

| Control | Effect |
| --- | --- |
| Show the live menu shellmap | Off by default. Applies the next time the menu loads. Turn it on for a live battle behind the menu. The music browser and color chooser still work. The color preview uses a swatch without a world. The asset browser needs a live world. |
| Load menu artwork as needed | On by default. Turn it off to preload the full sprite set during a live menu load. |
| Startup cache limit | 512 MiB by default. Choose 256 or 512 MiB, 1, 2 or 4 GiB, or Disabled. Reducing the limit evicts older entries. Disabled clears generated entries and turns off reads and writes. Cache controls pause during cleanup. You can leave Settings while it runs. |
| Clear Cache | Removes generated startup data and suspends caching until the next launch or limit change. Does not clear installed content, game saves, replay files, personal settings or launch history. |
| Offer recovery after a crash | Shows a manual action to restore a local setup or reopen a saved editor map after an interrupted session. There is no automatic crash retry. |
| Show launch tools | Off by default. Adds **Singleplayer → Launch tools** for local developer shortcuts. |
| Forget history | Confirms before removing local launch choices and the recovery hint. Cache files, ordinary skirmish preferences, replays and saved maps remain. |

The corresponding switches include `Game.ShowShellmap=True`, `Game.LoadShellmapSpritesOnDemand=False`, `Game.StartupCacheMiB=0`, `Game.OfferCrashRecovery=False` and `Game.ShowDeveloperLaunchMenu=True`. Game preferences can persist in the selected profile.

The startup cache limit controls disk space only. **Settings → Display → Reuse game artwork for faster loads** keeps previously loaded game art available to speed up later matches. This can keep memory high after a match, even on a black menu. To release game atlases between maps, turn off reuse and restart. The equivalent switch is `Graphics.CrossMapSpriteCache=False`. With reuse off, a live menu can still load its own art as needed after a match, and every new match reloads its game art.

## Local developer launches

Use **Singleplayer → Launch tools** or append an option to the normal `Game.Mod=cameo` invocation. The command line also works with the tools menu hidden. Omitting these arguments keeps normal startup. Finish any first-run prompts before the requested action runs. A shortcut that needs missing history stays disabled.

| Argument | Destination |
| --- | --- |
| `Launch.Startup=Setup` | Reopen the last local skirmish setup in an editable lobby. |
| `Launch.Startup=Rematch` | Start another local game with the last played map, seed, player slots, factions, bots, colors, teams, handicaps, spawn choices and game options. Each game gets a new ID. |
| `Launch.Startup=Editor` | Reopen the last installed map opened or saved in the editor. Only saved content survives. |
| `Launch.Scenario=<UID>` | Start a local scenario by its installed map ID. An exact, unique package filename such as `"Launch.Scenario=Border Duel.oramap"` also works. `Launch.Startup=Scenario` may be supplied with it. |

Existing direct map, replay, connection and benchmark arguments keep their own launch paths. These shortcuts never read a command, connection or arbitrary path from history. Generated maps are excluded. A missing or ambiguous target produces a prompt. Local skirmish choices are validated against the installed map before being applied. An invalid setup can fall back to an editable lobby. A rematch starts automatically only when the actual lobby still matches and map validation reports exactly Playable. Rematch uses the rules loaded by the current process. After editing YAML, restart and use Rematch to test the edit. The same settings can produce a different outcome under new rules.

Scenarios start locally with one player in the first playable slot. Choose an installed lobby or mission map that requires no additional players. The connection can be cancelled. If the local game cannot start within 15 seconds, the menu reports the failure. The timeout covers the connection and lobby, excluding the subsequent world load.

If an automatic attempt is interrupted, the next launch suppresses the shortcut. Manual recovery restores setup choices or a saved map. It cannot restore simulation state, an online session or unsaved editor changes. A normal exit clears the interruption marker. Disabling the prompt still allows explicit developer launches.

## Generated files and invalidation

The paths below start at the active OpenRA support directory. On Windows, check `%APPDATA%\OpenRA`, the older `Documents\OpenRA` profile, an installation-local `Support` directory or your explicit `Engine.SupportDir`. The mod ID replaces `cameo` for other variants.

* `Cache/cameo/startup/` contains disposable parser and pixel data. Clearing it regenerates only the entries the next launch or map needs.
* `History/cameo/local-game.json` holds local choices, including a map ID and interruption flags. Use **Forget history** or remove this file with the game closed. Existing skirmish preferences in `settings.yaml` remain independent.
* `mapindex/cameo/maps.index` is the engine's pre-existing, rebuildable map ID index. It remains separate from the new disk budget.

To remove the new data manually, close all clients using the profile and remove only `Cache/cameo/startup/` and `History/cameo/`. The parent profile can contain other mods and user data. Each store has a single writer. An empty lock file may remain after shutdown. Only an active client holds the lock. A second client using the same profile runs without the unavailable store. The next owner checks the size limit at startup and removes abandoned temporary cache writes older than one day. Files held open by other programs may need another cleanup attempt.

The cache hashes source bytes selected by the mounted filesystem. Identical timestamps and lengths cannot conceal an edit between launches. Keys include the engine game assembly revision and a format tag. Edited YAML invalidates that source, and current include order, map overrides and inheritance still apply. Cached content consists of parsed nodes, never live trait instances. A merge can reuse an inherited subtree only if the parent chain still permits it. The startup merge prefix is released before sprite loading.

Map previews cache parsed map YAML and validate archive content before reusing an indexed ID. Loose maps use the normal component-based ID computation. For qualifying PNG sheets, only the unpacked pixels are cached, compressed with Brotli. The source supplies palettes, frame metadata and offsets again. Smaller files, other formats, oversized images and entries that do not compress enough follow the standard decode path. Some misses on an unchanged launch are expected. Files are checksummed and published by atomic rename. Cache corruption falls back to the selected source. Source errors still surface. Treat the local profile as trusted. Restart to pick up development edits. This feature does not add live asset reload.

## Verification

1. Use matching Release binaries and content, then start a new process with the same installation and profile for every repeat. Separate an empty startup cache from the first-use prompts and from an operating-system cold start.
2. Observe a real click on Singleplayer, the resulting submenu and Back. Open Settings while the catalog loads. Test a queued skirmish, cancellation and a match reaching both a rendered frame and advancing simulation ticks. Verify Quit during both catalog and sprite work.
3. Check `debug.log` for `Startup.MenuPresented`, `Startup.CatalogReady` and `Startup.ShellmapReady` or `Startup.StandaloneMenuReady`. The numbers are elapsed engine milliseconds. Measure input response from the process launch to the first rendered state change after input. Log flush time can lag the event. `Startup.Cache` reports accepted entries over attempted reads and the indexed size in bytes. `Startup.ShellmapRulesInterrupted` marks a cancelled shellmap rules load. `Startup.SkippedShellmap` records a later exit before creating a world. `Startup.ShellmapIdleWait` records a handoff delay over 32 ms. `perf.log` reports deferred file use and texture capacity at shellmap readiness and disposal. Use a process sampler for working set and private bytes.
4. Change an active rule and a map in a disposable installation while preserving size and timestamps. Inspect the actual resolved values and map ID. Damage representative entries in a test profile and check fallback, regeneration, limit reduction and clearing. For sprite edits, compare frame bytes, palette, sizes and offsets.
5. Save a new local editor map, reopen it, test a non-default skirmish and rematch, then check stale settings and interrupted shortcuts. Check that a new match gets a fresh ID. Repeat with the optional live shellmap and with caching disabled.
6. With the same scene, compare memory at the first usable menu, the first live frame and three minutes later. Measure the peak separately. Start a match, return and repeat with cross-map reuse disabled. Exercise Pause and Stop through the lobby return.
7. Replay a known recording with the original assets on both builds. Compare ordered synchronization hashes, then check an actual multiplayer session before release.

The engine keeps rendering, input, sound and world construction on the main thread. A below-normal-priority worker owns the initial map catalog. CPU and sprite work yields to menu input at safe points. Very long individual operations can still delay a frame. Background collection requests during sprite preparation limit transient memory. Regular matches keep their usual collection and simulation paths.
