# Scripts for HANDOVER-test-games.md

Placeholders: `<repo>` the built repository, `<out>` a scratch folder. Each script's head says how to call it.

`run-game-hidden.py`, `make-bot-match.py` (the map and script of section 3, taken out of our match runner), `make-flat-map.py` (the flat ground of section 2,
taken out of our showcase-map tool), `check-bot-life.py` with `a154-bots/study/read-orders.py`, `replay-decode.py` with `replay-orders.py`, `link_guard.py`,
`scratch/ScriptedTunnelProbe.cs`, `scratch/BombNet.cs`, `scratch/NetHost/Program.cs` with `NetHost.csproj`, `scratch/run-tools-tests.py`, `scratch/run-pytest.py`.

Left out, because they cannot be cleaned without rewriting them:

- `match-gate.ps1`, `boot-gate.ps1`: tied to our installed copy of the mod and the tools that swap it.
- `sidebar-gate.py`: a proof harness for one sidebar feature; the network test used its build step.
- `realmatch.py`, `smoke.py`: built around our own runner scaffolding (section 3 and `make-bot-match.py` give the recipe).
- `netgame.py`: reads a local packaging copy of ours (section 4 gives the steps, `NetHost` and `BombNet.cs` are here).
- `scene.py`: loads two older scene scripts of ours (section 2 gives the steps, the trait is here).
- `make-scale-showcase-map.py`: builds a showcase map from our unit tables; only its flat ground is needed.

`NetHost.csproj` was written for this folder and has not been built in this form yet.
