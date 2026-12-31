"""make-bot-match.py <repo> <support dir> <name>: writes the three computer player test match (USA, China, GLA, hard) from the lobby map Threeway into
<support dir>/maps/cameo/{DEV_VERSION}/<name>/. Start it with run-game-hidden.py, Engine.SupportDir=<support dir> and Launch.Map=<name>. The script prints
the tick to lua.log every 25 ticks, counts each side and moves the camera from side to side; end the game at the tick you want (we used 9,000)."""
import pathlib
import re
import sys
import zipfile

MAP = "Threeway.oramap"
SIDES = ("usa", "china", "gla")

LUA = """local BOTS = { "Bot0", "Bot1", "Bot2" }
local turn = 0

local function step()
\tlocal t = DateTime.GameTime
\tlocal line = ""
\tlocal ok, err = pcall(function()
\t\tturn = turn + 1
\t\tfor i, n in ipairs(BOTS) do
\t\t\tlocal actors = Player.GetPlayer(n).GetActors()
\t\t\tlocal kinds, count, k = {}, 0, 0
\t\t\tfor _, a in ipairs(actors) do
\t\t\t\tif a.IsInWorld then
\t\t\t\t\tcount = count + 1
\t\t\t\t\tif not kinds[a.Type] then kinds[a.Type] = true k = k + 1 end
\t\t\t\tend
\t\t\tend
\t\t\tline = line .. " | " .. n .. " actors " .. count .. " kinds " .. k
\t\t\t-- the view goes over one side after another, a different thing each time
\t\t\tif turn % 2 == 1 and i == (turn % 3) + 1 and count > 0 then
\t\t\t\tlocal want, seen = (turn * 7) % count, 0
\t\t\t\tfor _, a in ipairs(actors) do
\t\t\t\t\tif a.IsInWorld then
\t\t\t\t\t\tif seen == want then pcall(function() Camera.Position = a.CenterPosition end) break end
\t\t\t\t\t\tseen = seen + 1
\t\t\t\t\tend
\t\t\t\tend
\t\t\tend
\t\tend
\tend)
\tprint(t .. "\\ttick" .. (turn % 20 == 0 and line or ""))
\tif not ok then print(t .. "\\tlua-error " .. tostring(err)) end
\tTrigger.AfterDelay(25, step)
end

WorldLoaded = function() Trigger.AfterDelay(1, step) end
"""


def player(name, faction, extra, allies, enemies):
    return ["\tPlayerReference@%s:" % name, "\t\tName: %s" % name, "\t\tFaction: %s" % faction, "\t\tLockFaction: True", *extra,
            *(["\t\tAllies: %s" % allies] if allies else []), *(["\t\tEnemies: %s" % enemies] if enemies else [])]


def build_map(tree, support, name):
    z = zipfile.ZipFile(tree / "mods/cameo/maps" / MAP)
    folder = support / "maps/cameo/{DEV_VERSION}" / name
    y = z.read("map.yaml").decode("utf-8-sig").replace("\r", "")
    body = y[y.index("\nActors:\n") + 9:]
    end = re.search(r"(?m)^\S", body)
    rest = body[end.start():] if end else ""
    body = body[:end.start()] if end else body
    spawns, keep = [], []
    for block in re.split(r"(?m)^(?=\t[^\t\n])", body):
        if not block.strip():
            continue
        if re.match(r"\t[^:]+: mpspawn", block):
            m = re.search(r"Location: (\d+),(\d+)", block)
            spawns.append((int(m[1]), int(m[2])))
        else:
            keep.append(block.rstrip() + "\n")
    assert len(spawns) >= 3, spawns
    bounds = re.search(r"(?m)^Bounds: (\d+),(\d+),(\d+),(\d+)", y)
    corner = (int(bounds[1]) + 2, int(bounds[2]) + 2)
    head = y[:y.index("Players:\n")]
    head = re.sub(r"(?m)^Title: .*$", "Title: Real match %s" % name, head)
    head = re.sub(r"(?m)^(Visibility|Categories|LockPreview): .*\n\n?", "", head)
    head += "Visibility: MissionSelector\n\nCategories: Testing\n\nLockPreview: True\n\n"
    bots = ["Bot0", "Bot1", "Bot2"]
    players = ["Players:", "\tPlayerReference@Neutral:", "\t\tName: Neutral", "\t\tOwnsWorld: True", "\t\tNonCombatant: True", "\t\tFaction: Random",
               "\tPlayerReference@Creeps:", "\t\tName: Creeps", "\t\tNonCombatant: True", "\t\tFaction: Random", "\t\tEnemies: %s" % ", ".join(bots)]
    players += player("Human", "td_gdi", ["\t\tPlayable: True", "\t\tRequired: True", "\t\tAllowBots: False"], "", "")
    for i, f in enumerate(SIDES):
        players += player(bots[i], f, ["\t\tBot: hard", "\t\tHomeLocation: %d,%d" % spawns[i]], "", ", ".join([b for b in bots if b != bots[i]] + ["Creeps"]))
    actors = ["Actors:", "".join(keep).rstrip("\n"), "\tHumanSpawn: mpspawn", "\t\tOwner: Neutral", "\t\tLocation: %d,%d" % corner]
    for i, f in enumerate(SIDES):
        actors += ["\tstart%d: %s" % (i, f + "_commandcenter"), "\t\tOwner: %s" % bots[i], "\t\tLocation: %d,%d" % spawns[i]]
    folder.mkdir(parents=True)
    for item in z.namelist():
        if item != "map.yaml" and not item.endswith("/"):
            (folder / item).parent.mkdir(parents=True, exist_ok=True)
            (folder / item).write_bytes(z.read(item))
    rules = ("World:\n\tLuaScript:\n\t\tScripts: realmatch.lua\n\tMapOptions:\n\t\tGameSpeed: fastest\n\nPlayer:\n\tPlayerResources:\n\t\tDefaultCash: 100000\n"
             "\tCameoMissionObjectives:\n\t\tGameOverDelay: 999999999\n\tShroud:\n\t\tFogCheckboxEnabled: False\n\t\tExploredMapCheckboxEnabled: True\n")
    (folder / "realmatch.yaml").write_text(rules, encoding="utf-8", newline="\n")
    (folder / "realmatch.lua").write_text(LUA, encoding="utf-8", newline="\n")
    text = head + "\n".join(players) + "\n" + "\n".join(actors) + "\n\n" + rest
    if re.search(r"(?m)^Rules: ", text):
        text = re.sub(r"(?m)^Rules: (.*)$", r"Rules: \1, realmatch.yaml", text, count=1)
    else:
        text += "\nRules: realmatch.yaml\n"
    assert "LuaScript" not in z.read("map.yaml").decode("utf-8-sig")
    (folder / "map.yaml").write_text(text, encoding="utf-8", newline="\n")
    return folder


if __name__ == "__main__":
    build_map(pathlib.Path(sys.argv[1]).resolve(), pathlib.Path(sys.argv[2]).resolve(), sys.argv[3])
