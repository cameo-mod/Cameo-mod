"""Offline arena checks. The Lua tests use a timer/actor stub, never OpenRA."""
from argparse import Namespace
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / "balance"))
import unit_arena as arena


CASES = [["a", 1, "b", 1, 4, 1, 100, 100], ["a", 1, "b", 1, 12, -1, 100, 100]]
PROOF = [
    "ARENA_CLEAN 1,0,0",
    "ARENA 1,42,1,0,70,0,8,9",
    "ARENA_CLEAN 2,0,0",
    "ARENA 2,1250,1,1,65,80,11,10",
    "ARENA_CLEAN 3,0,0",
]


class ArenaEvidenceTest(unittest.TestCase):
    def test_ordered_proof_preserves_rows(self):
        rows = arena.read_results("\nother log entry\n".join(PROOF), CASES)
        self.assertEqual([r["outcome"] for r in rows], ["won", "unresolved"])
        self.assertEqual((rows[1]["orientation"], rows[1]["hp"], rows[1]["enemy_hp"]), (-1, 65, 80))

    def test_missing_repeated_and_reordered_records(self):
        for i, record in enumerate(PROOF):
            with self.subTest(missing=i), self.assertRaises(ValueError):
                arena.read_results("\n".join(PROOF[:i] + PROOF[i + 1:]), CASES)
            with self.subTest(repeated=i), self.assertRaises(ValueError):
                arena.read_results("\n".join(PROOF[:i] + [record] + PROOF[i:]), CASES)
        for i, j in ((0, 2), (1, 3), (2, 3), (2, 4)):
            lines = PROOF.copy()
            lines[i], lines[j] = lines[j], lines[i]
            with self.subTest(swapped=(i, j)), self.assertRaises(ValueError):
                arena.read_results("\n".join(lines), CASES)

    def test_uncleared_malformed_or_legacy_evidence(self):
        for record in ("ARENA_CLEAN 2,1,0", "ARENA_CLEAN 2,0,1", "ARENA_CLEAN 2,0",
                       "ARENA_CLEAN 2,0,0,0", "ARENA_UNCLEARED 2,1,1", "ARENA_UNKNOWN 2"):
            with self.subTest(record=record), self.assertRaises(ValueError):
                arena.read_results("\n".join(PROOF[:2] + [record] + PROOF[3:]), CASES)
        with self.assertRaises(ValueError):
            arena.read_results("\n".join(PROOF + ["ARENA_UNCLEARED 3,1,0"]), CASES)
        with self.assertRaises(ValueError):
            arena.read_results(PROOF[1] + "\nRESIDUAL 2,vice,30000\n" + PROOF[3], CASES)
        for record in ("RESIDUAL 2,td_nod_chemicalwarrior,56000", "  ARENA_UNCLEARED 2,1,1"):
            with self.subTest(record=record), self.assertRaises(ValueError):
                arena.read_results("\n".join(PROOF[:3] + [record] + PROOF[3:]), CASES)

    def test_bad_terminal_proof_never_writes_csv(self):
        with tempfile.TemporaryDirectory() as temp, patch.dict(arena.os.environ):
            root = Path(temp)
            logs = root / "support" / "Logs"
            logs.mkdir(parents=True)
            (logs / "server.log").write_text("DEV SEED pinned - RandomSeed=7")
            (logs / "lua.log").write_text("\n".join(PROOF[:-1] + ["ARENA_UNCLEARED 3,2,1"]))
            args = Namespace(out=root / "out", factions=["scrin", "td_gdi"], seed=7, dry_run=False)
            with (patch.object(arena, "fixtures", return_value=CASES),
                  patch.object(arena, "fingerprints", return_value=("rules", "dll")),
                  patch.object(arena.runner, "prepare_match_support", return_value=logs.parent),
                  patch.object(arena.runner, "run_match", return_value=(0, "", "ok")),
                  patch.object(arena.runner, "output_tail", return_value="")):
                with self.assertRaisesRegex(ValueError, "cleanup failed"):
                    arena.run(args)
            self.assertFalse((args.out / "duels.csv").exists())


LUA = shutil.which("lua5.1") or shutil.which("lua")
STUB = """
local pending, ended, created = nil, false, {}
Map = { ActorsInWorld = {} }
DateTime = { GameTime = 0 }
CPos = { New = function(x,y) return {x,y} end }
Player = { GetPlayer = function()
    return { AddPrimaryObjective = function() return 1 end,
             MarkFailedObjective = function() ended=true end }
end }
Trigger = { AfterDelay = function(delay,fn)
    assert(not pending and not ended and delay>0)
    pending={delay,fn}
end }
local function step()
    assert(pending and not ended)
    local timer=pending
    pending=nil
    DateTime.GameTime=DateTime.GameTime+timer[1]
    timer[2]()
end
local function actor(name)
    local u = { Type=name, Health=100, MaxHealth=100, IsInWorld=true, IsDead=false }
    u.HasProperty=function(prop) return prop=="Health" end
    u.AttackMove=function() end
    u.Stop=function() u.stopped=true end
    u.Destroy=function()
        assert(u.stopped, "Destroy without Stop")
        u.stopped=false
        u.queued=true  -- removal is deliberately NOT immediate
    end
    table.insert(Map.ActorsInWorld,u)
    return u
end
Actor = { Create = function(name)
    local u=actor(name)
    table.insert(created,u)
    return u
end }
-- Map markers and dead actors must never receive orders.
table.insert(Map.ActorsInWorld,{IsInWorld=true,IsDead=false,HasProperty=function() return false end})
table.insert(Map.ActorsInWorld,{IsInWorld=true,IsDead=true})
"""


@unittest.skipUnless(LUA, "Lua interpreter required to exercise arena callbacks")
class ArenaCleanupTest(unittest.TestCase):
    def run_script(self, scenario):
        with tempfile.TemporaryDirectory() as temp:
            folder = Path(temp) / "arena"
            arena.make_map(folder, ["scrin", "td_gdi"], CASES)
            source = (folder / "test.lua").read_text(encoding="utf-8")
        proc = subprocess.run([LUA, "-"], input=STUB + source + "\n" + scenario, text=True,
                              capture_output=True, timeout=5)
        self.assertEqual(proc.returncode, 0, proc.stderr)
        return proc.stdout

    def test_queued_survivor_and_late_spawn_delay_next_round(self):
        log = self.run_script("""
WorldLoaded()
step()
assert(#created==0)
step()
assert(#created==2 and DateTime.GameTime==10)
step()
created[2].IsDead=true
local extra=actor("vice")
Tick()
assert(created[1].queued and extra.queued)
extra.IsInWorld=false
-- A survivor is still in the world at the first delayed scan.
created[1].queued=false
step()
assert(created[1].queued and #created==2)
created[1].IsInWorld=false
step() -- first empty scan
local spawned=actor("td_nod_chemicalwarrior")
step() -- a late spawn must reset the empty scan count
assert(spawned.queued and #created==2)
spawned.IsInWorld=false
step()
assert(#created==2)
step()
assert(#created==4)
step()
created[3].IsDead=true
Tick()
assert(created[4].queued)
created[4].IsInWorld=false
local finish=DateTime.GameTime
step()
assert(not ended)
step()
assert(ended and not pending and DateTime.GameTime==finish+250)
""")
        self.assertEqual([r["outcome"] for r in arena.read_results(log, CASES)], ["won", "lost"])

    def test_persistent_actor_prevents_spawn_and_stops_retries(self):
        log = self.run_script("""
WorldLoaded()
local stuck=actor("scrin_reactor")
for i=1,25 do
    if not pending then break end
    step()
end
assert(stuck.queued and ended and not pending and #created==0)
assert(DateTime.GameTime<=110)
""")
        self.assertIn("ARENA_UNCLEARED 1,1,1", log)
        with self.assertRaisesRegex(ValueError, "cleanup failed"):
            arena.read_results(log, CASES)

    def test_one_empty_scan_at_final_retry_does_not_certify_cleanup(self):
        log = self.run_script("""
WorldLoaded()
step()
step()
step()
created[2].IsDead=true
Tick()
created[1].IsInWorld=false
step()
step()
step()
created[4].IsDead=true
Tick()
local finish=DateTime.GameTime
for i=1,21 do step() end
created[3].IsInWorld=false
step()
assert(ended and not pending and #created==4 and DateTime.GameTime==finish+350)
""")
        self.assertIn("ARENA_UNCLEARED 3,1,0", log)
        self.assertNotIn("ARENA_CLEAN 3", log)
        with self.assertRaisesRegex(ValueError, "cleanup failed"):
            arena.read_results(log, CASES)


if __name__ == "__main__":
    unittest.main()
