"""LEARN_COUNCIL_HOOK_01: the council shadow in fit_learn_all (tools/ai/learn_council_hook.py).

Plan pending/LEARN_COUNCIL_HOOK_01_PLAN_02.md (a9b0d02e), Fable GO (43cc4b65). Order and stamp file: Fable 1f6b1f29, O1-O5.
The tests follow plan section 8. Test 5 (SKIP) and test 6's snapshot leg do not exist in this order: the council commits after A's
write, so a crash there is a GAP (test_crash_after_snapshot_write_is_a_gap). Nothing runs before the Leader's slot word.
"""
import contextlib
import copy
import io
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
import time
import unittest

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, "..", "ai"))
sys.path.insert(0, HERE)
import fit_learn_all as fit  # noqa: E402
import learn_council_hook as lch  # noqa: E402
import learn_council_resp as lcr  # noqa: E402
import learn_council_bc as bc  # noqa: E402
import learn_council_r as lr  # noqa: E402
import test_learn_council_resp as tr  # noqa: E402  (the Fixture of the slope tests; its TestCases are not collected here)

FITTER = os.path.join(HERE, "..", "ai", "fit_learn_all.py")
KNOBS = ("army.engage_line_permille", "crawl.parity_floor_pct")
FACTIONS = ("f0", "f1", "f2")
PERSONALITIES = ("rush", "turtle")
REPORT = {}


def report(name, value):
    REPORT[name] = value


def tearDownModule():
    sys.stdout.write("\nHOOK REPORT\n" + json.dumps(REPORT, indent=1, sort_keys=True) + "\n")


class Lcg:
    def __init__(self, seed):
        self.x = (seed * 0x9E3779B97F4A7C15 + 0x632BE59BD9B4E019) % (1 << 64)

    def below(self, n):
        self.x = (6364136223846793005 * self.x + 1442695040888963407) % (1 << 64)
        return (self.x >> 33) % n


def game(game_id, seq, seed, seats=4, signal=True):
    """(records, read rows) of one game: seats over two personalities (two targets in one game, Fable N6) and two knobs, every seat
    with events and an end-phase read proof (value 1000, unchanged, no clamp), so slope, B and C rows all form."""
    rng = Lcg(seed)
    records, rows = [], []
    for i in range(seats):
        own, enemy = FACTIONS[rng.below(3)], FACTIONS[rng.below(3)]
        knobs = []
        for knob in KNOBS:
            value = (rng.below(1801) - 900) / 1000 if signal else None
            knobs.append({"knob": knob, "signal": value, "events": 1 + rng.below(3)})
            rows.append({"phase": "end", "game_id": game_id, "seat": "s%d" % i, "kind": "knob", "key": knob, "read": True,
                         "value": 1000, "value_changed": False, "clamp_hit": False})
        records.append({"game_id": game_id, "seq": seq, "seat": "s%d" % i, "personality": PERSONALITIES[i % 2], "own_faction": own,
                        "main_target": enemy, "main_target_style": None, "enemies": [{"faction": enemy, "weight": 1}],
                        "knobs": knobs})
    return records, rows


class Workdir:
    """One snapshot and its folders; run() is one fitter call (exit code, stdout + stderr)."""

    def __init__(self, council=True, snapshot_name="learn_all.yaml"):
        self.tmp = tempfile.TemporaryDirectory()
        self.snapshot = os.path.join(self.tmp.name, snapshot_name)
        self.council = council

    @property
    def folder(self):
        return lch.folder_for(self.snapshot)

    def logs(self, name):
        folder = os.path.join(self.tmp.name, name, "Logs")
        os.makedirs(folder, exist_ok=True)
        return folder

    def run(self, game_id, seq, seed=1, signal=True, records=None, council=None, dry_run=False, read_proof=True, name=None,
            script=False):
        folder = self.logs(name or game_id)
        if records is None:
            records, rows = game(game_id, seq, seed, signal=signal)
        else:
            rows = []
        exposure = os.path.join(folder, "learn_all_exposure_%s.jsonl" % game_id)
        with open(exposure, "w", encoding="utf-8", newline="\n") as handle:
            for rec in records:
                handle.write(json.dumps(rec) + "\n")
        receipt = os.path.join(folder, "learn_all_receipt.json")
        with open(receipt, "w", encoding="utf-8", newline="\n") as handle:
            json.dump({"receipt": "learn_all_game", "version": 1, "game_id": game_id, "seq": seq}, handle)
        argv = ["--snapshot", self.snapshot, "--receipt", receipt, "--exposures", exposure]
        if dry_run:
            argv.append("--dry-run")
        if self.council if council is None else council:
            argv.append("--council")
            if read_proof:
                proof = os.path.join(folder, "read_proof_%s.jsonl" % game_id)
                with open(proof, "w", encoding="utf-8", newline="\n") as handle:
                    for row in rows:
                        handle.write(json.dumps(row) + "\n")
                argv += ["--read-proof", proof]
        if script:
            # Fable H2: production runs the fitter as __main__ (the hook's import loads a second fit_learn_all module); no console
            flags = getattr(subprocess, "CREATE_NO_WINDOW", 0) if os.name == "nt" else 0
            done = subprocess.run([sys.executable, FITTER] + argv, capture_output=True, text=True, creationflags=flags, timeout=300)
            return done.returncode, done.stdout + done.stderr
        out, err = io.StringIO(), io.StringIO()
        with contextlib.redirect_stdout(out), contextlib.redirect_stderr(err):
            code = fit.main(argv)
        return code, out.getvalue() + err.getvalue()

    def text(self):
        with open(self.snapshot, encoding="utf-8") as handle:
            return handle.read()

    def council_bytes(self):
        """{name: bytes} of every file in the council folder ({} when it does not exist)."""
        if not os.path.isdir(self.folder):
            return {}
        out = {}
        for name in sorted(os.listdir(self.folder)):
            with open(os.path.join(self.folder, name), "rb") as handle:
                out[name] = handle.read()
        return out

    def log(self, name):
        path = os.path.join(self.logs(name), "learn_all_fit.log")
        if not os.path.exists(path):
            return ""
        with open(path, encoding="utf-8") as handle:
            return handle.read()

    def council_lines(self, name):
        return [line.split("\t", 2)[2] for line in self.log(name).split("\n") if "\tCOUNCIL_" in line]

    def close(self):
        self.tmp.cleanup()


GAMES = [("g1", 1, 11, True), ("g2", 2, 12, True), ("g3", 3, 13, False), ("g4", 4, 14, True), ("g5", 5, 15, True)]


class Base(unittest.TestCase):
    def setUp(self):
        self.on = Workdir(council=True)
        self.off = Workdir(council=False)

    def tearDown(self):
        self.on.close()
        self.off.close()

    def both(self, game_id, seq, seed=1, signal=True):
        a = self.on.run(game_id, seq, seed, signal)
        b = self.off.run(game_id, seq, seed, signal)
        self.assertEqual(a[0], b[0], (game_id, a[1], b[1]))
        self.assertEqual(self.on.text(), self.off.text(), game_id)
        return a


class TestShadow(Base):
    def test_1_council_off_writes_no_council_file_and_no_council_line(self):
        for g, s, seed, signal in GAMES:
            self.assertEqual(self.off.run(g, s, seed, signal)[0], 0)
            self.assertEqual(self.off.council_lines(g), [])
        self.assertFalse(os.path.exists(self.off.folder))

    def test_2_snapshot_bytes_and_exit_codes_equal_with_the_council_on(self):
        """Two personalities and two knobs per game (N6), a no-signal game (g3), then a replay of g2."""
        for g, s, seed, signal in GAMES:
            self.assertEqual(self.both(g, s, seed, signal)[0], 0)
        self.assertEqual(self.on.council_lines("g1")[0].split(" ")[0], "COUNCIL_FIRST_USE")
        for g, _s, _seed, _signal in GAMES[1:]:
            self.assertEqual(self.on.council_lines(g)[0].split(" ")[0], "COUNCIL_OK", self.on.council_lines(g))
        self.assertEqual(sorted(self.on.council_bytes()), sorted(lch.GENERATION + (lch.SHADOW_FILE,)))
        before = self.on.council_bytes()
        self.assertEqual(self.both("g2", 2, 12)[0], 0)
        self.assertEqual(self.on.council_bytes(), before, "a replay leaves every council file byte-unchanged (test 8)")
        self.assertEqual(self.on.council_lines("g2")[-1], "COUNCIL_REPLAY")

    def test_shadow_records_each_seat_before_the_game_updates_experts(self):
        def step_with_updated_experts(*args, **kwargs):
            phase.append("step")
            return original(*args, **kwargs)

        def prediction(*args, **kwargs):
            self.assertNotIn("step", phase)
            phase.append("prediction")
            return {"value": None, "reasons": ["kappa_unmeasured"]}

        phase = []
        original, original_b = bc.apply_game_bc, bc.evaluate_b
        bc.apply_game_bc, bc.evaluate_b = step_with_updated_experts, prediction
        try:
            self.both("g1", 1, 11)
        finally:
            bc.apply_game_bc, bc.evaluate_b = original, original_b

        data = self.on.council_bytes()[lch.SHADOW_FILE]
        rows = [json.loads(line) for line in data.splitlines()]
        self.assertEqual(len(rows), len(KNOBS) * 4)
        self.assertEqual({(r["knob"], r["seat"]) for r in rows}, {(k, "s%d" % i) for k in KNOBS for i in range(4)})
        self.assertTrue(all(r["a"] == r["shadow_blend"] == 1000 and r["authority"] == 0 for r in rows))
        self.assertTrue(all(r["b"] is None and r["c"] is None and not r["kappa_measured"] for r in rows))
        self.assertEqual(phase.count("step"), len(KNOBS))

    def test_shadow_append_resumes_a_prefix_once_and_refuses_a_foreign_tail(self):
        self.both("g1", 1, 11)
        before = self.on.council_bytes()
        texts = {name: before[name].decode("utf-8") for name in lch.GENERATION}
        batch = '{"game_id":"g2","seq":2}\n'
        texts[lch.SHADOW_FILE] = batch
        shadow_path = os.path.join(self.on.folder, lch.SHADOW_FILE)
        original = lch.recover

        def torn(folder):
            with open(shadow_path, "ab") as handle:
                handle.write(batch[:5].encode("ascii"))
            raise OSError("interrupted shadow append")
        lch.recover = torn
        try:
            with self.assertRaises(OSError):
                lch.commit(self.on.folder, "g2", 2, texts)
        finally:
            lch.recover = original

        planted = self.on.council_bytes()
        self.assertTrue(lch.recover(self.on.folder, dry_run=True)[1])
        self.assertEqual(self.on.council_bytes(), planted)
        with open(shadow_path, "ab") as handle:
            handle.write(b"!")
        corrupt = self.on.council_bytes()
        with self.assertRaises(lch.CouncilRefused):
            lch.recover(self.on.folder)
        self.assertEqual(self.on.council_bytes(), corrupt)
        with open(shadow_path, "wb") as handle:
            handle.write(planted[lch.SHADOW_FILE])

        lch.recover(self.on.folder)
        self.assertEqual(lch.recover(self.on.folder), (None, False))
        self.assertEqual(self.on.council_bytes()[lch.SHADOW_FILE], before[lch.SHADOW_FILE] + batch.encode("ascii"))

    def test_8_replay_of_a_closed_game_leaves_the_files_byte_unchanged(self):
        """Plan test 8 (Fable N1 on b5300f64): a closed game replayed (here after a later game) changes no council file and no
        snapshot byte; the one line is COUNCIL_REPLAY."""
        self.both("g1", 1, 11)
        self.both("g2", 2, 12)
        before, snapshot = self.on.council_bytes(), self.on.text()
        self.assertEqual(self.both("g1", 1, 11)[0], 0)
        self.assertEqual(self.on.council_bytes(), before)
        self.assertEqual(self.on.text(), snapshot)
        self.assertEqual(self.on.council_lines("g1")[-1], "COUNCIL_REPLAY")

    def test_script_mode_equals_the_in_process_run(self):
        """Fable H2 (b5300f64): fit_learn_all.py as a child process with --council gives the in-process run's snapshot bytes, exit
        code, COUNCIL_ lines (without the elapsed ms) and council files."""
        child = Workdir(council=True)

        def stable(lines):
            return [re.sub(r" ms=\d+", "", line) for line in lines]
        try:
            for g, s, seed, signal in GAMES[:3]:
                code_in, _out = self.on.run(g, s, seed, signal)
                code_child, out = child.run(g, s, seed, signal, script=True)
                self.assertEqual(code_child, code_in, out)
                self.assertEqual(child.text(), self.on.text(), g)
                self.assertEqual(stable(child.council_lines(g)), stable(self.on.council_lines(g)), g)
            self.assertEqual(child.council_bytes(), self.on.council_bytes())
        finally:
            child.close()

    def test_2_a_planted_difference_in_the_clone_writes_nothing(self):
        original = lr.apply_game_r

        def planted(rstate, cstate, table, game_id, knob, seats, **kw):
            changed = original(rstate, cstate, table, game_id, knob, seats, **kw)
            table.applied.add("planted|any|%s" % knob)
            return changed
        lr.apply_game_r = planted
        try:
            code, _out = self.both("g1", 1, 11)
        finally:
            lr.apply_game_r = original
        self.assertEqual(code, 0)
        self.assertTrue(self.on.council_lines("g1")[0].startswith("COUNCIL_ERROR CloneMismatch"), self.on.council_lines("g1"))
        self.assertEqual(self.on.council_bytes(), {})

    def test_3_damage_refusal_and_exception_keep_a_and_the_council_bytes(self):
        """Per case: plant the damage, run a game (A steps, exit 0, the council is refused and its bytes stay), restore the folder; the
        next council run then lags the snapshot by that one game: GAP 1."""
        self.both("g1", 1, 11)

        def damaged_side():
            with open(os.path.join(self.on.folder, lch.lcl.BC_STATE_FILE), "ab") as handle:
                handle.write(b"junk\n")
            return "hash_mismatch"

        def lost_file():
            os.remove(os.path.join(self.on.folder, lch.lcl.R_STATE_FILE))
            return "lost_file"

        def stamp_version():
            path = os.path.join(self.on.folder, lch.STAMP_FILE)
            with open(path, "rb") as handle:
                obj = json.loads(handle.read().decode("utf-8"))
            obj["version"] = 99
            with open(path, "wb") as handle:
                handle.write(lch._canonical(obj).encode("utf-8"))
            return "exit=5"
        for n, plant in enumerate((damaged_side, lost_file, stamp_version)):
            g, r = "d%d" % n, "r%d" % n
            keep = self.on.folder + ".keep"
            shutil.copytree(self.on.folder, keep)
            marker = plant()
            planted = self.on.council_bytes()
            self.assertEqual(self.both(g, 10 + 2 * n, 20 + n)[0], 0)
            line = self.on.council_lines(g)[0]
            self.assertTrue(line.startswith("COUNCIL_REFUSED") and marker in line, line)
            self.assertEqual(self.on.council_bytes(), planted, "a refused folder is left as it is")
            shutil.rmtree(self.on.folder)
            shutil.move(keep, self.on.folder)
            self.assertEqual(self.both(r, 11 + 2 * n, 40 + n)[0], 0)
            self.assertTrue(self.on.council_lines(r)[0].startswith("COUNCIL_GAP n=1 "), self.on.council_lines(r))
        original = bc.apply_game_bc

        def broken(*args, **kw):
            raise RuntimeError("planted")
        bc.apply_game_bc = broken
        try:
            before = self.on.council_bytes()
            code, _out = self.both("x1", 100, 99)
        finally:
            bc.apply_game_bc = original
        self.assertEqual(code, 0)
        self.assertTrue(self.on.council_lines("x1")[0].startswith("COUNCIL_ERROR RuntimeError planted"))
        self.assertEqual(self.on.council_bytes(), before)

    def test_3_an_oserror_in_the_council_commit_is_council_error_and_a_writes(self):
        """Fable N1: an OSError inside the commit ends as COUNCIL_ERROR; A's snapshot is written, exit 0."""
        original = lch.commit

        def failing(folder, game_id, seq, texts):
            raise OSError("disk full (planted)")
        lch.commit = failing
        try:
            code, _out = self.both("g1", 1, 11)
        finally:
            lch.commit = original
        self.assertEqual(code, 0)
        self.assertTrue(self.on.council_lines("g1")[0].startswith("COUNCIL_ERROR OSError"))

    def test_4_runs_without_council_between_council_runs_are_a_gap(self):
        self.both("g1", 1, 11)
        self.assertEqual(self.on.run("g2", 2, 12, council=False)[0], 0)
        self.assertEqual(self.off.run("g2", 2, 12)[0], 0)
        self.both("g3", 3, 13)
        line = self.on.council_lines("g3")[0]
        self.assertTrue(line.startswith("COUNCIL_GAP n=1 "), line)
        self.assertEqual(fit.parse_text_strict(self.on.text()).games, {"g1": 1, "g2": 2, "g3": 3}, "the snapshot keeps every game")
        self.assertEqual(lch.council_counts(os.path.join(self.on.logs("g3"), "learn_all_fit.log"), "g3")["gap"], 1)

    def test_first_commit_crash_is_reported_without_replaying_the_closed_game(self):
        original = lch.commit

        def crash(*args, **kwargs):
            raise OSError("crash before the council journal")

        lch.commit = crash
        try:
            self.both("g1", 1, 11)
        finally:
            lch.commit = original

        self.both("g1", 1, 11)
        self.assertNotIn(lch.SHADOW_FILE, self.on.council_bytes())
        self.both("g2", 2, 12)
        self.assertIn("snapshot_games=1", self.on.council_lines("g2")[0])
        rows = [json.loads(raw) for raw in self.on.council_bytes()[lch.SHADOW_FILE].splitlines()]
        self.assertTrue(rows)
        self.assertTrue(all(row["game_id"] == "g2" and row["earlier_games_missing_from_council"] == 1 for row in rows))

    def test_crash_after_snapshot_write_is_a_gap(self):
        """Fable C1 effect in this order: the council commit fails after A's write; the next game runs with GAP 1 and the council files
        equal those of a council that never saw that game."""
        self.both("g1", 1, 11)
        original = lch.commit

        def crash(*_args, **_kw):
            raise OSError("crash (planted)")
        lch.commit = crash
        try:
            self.both("g2", 2, 12)
        finally:
            lch.commit = original
        self.both("g3", 3, 13)
        never = Workdir(council=True)
        try:
            never.run("g1", 1, 11)
            never.run("g2", 2, 12, council=False)
            never.run("g3", 3, 13)
            self.assertEqual(self.on.council_bytes(), never.council_bytes())
        finally:
            never.close()

    def test_6_recovery_at_each_replace_point_equals_the_uninterrupted_commit(self):
        self.both("g1", 1, 11)
        texts = {}
        for name in lch.GENERATION:
            with open(os.path.join(self.on.folder, name), encoding="utf-8") as handle:
                texts[name] = handle.read()
        texts[lch.STAMP_FILE] = texts[lch.STAMP_FILE].replace('"seq":1', '"seq":7')  # a new generation (content need not be a game)

        def files(folder):
            out = {}
            for n in sorted(os.listdir(folder)):
                with open(os.path.join(folder, n), "rb") as handle:
                    out[n] = handle.read()
            return out
        clean = os.path.join(tempfile.mkdtemp(), "c")
        try:
            os.makedirs(clean)
            shutil.copyfile(os.path.join(self.on.folder, lch.SHADOW_FILE), os.path.join(clean, lch.SHADOW_FILE))
            lch.commit(clean, "g7", 7, texts)
            want = files(clean)
        finally:
            shutil.rmtree(os.path.dirname(clean))
        self.assertEqual(sorted(want), sorted(lch.GENERATION + (lch.SHADOW_FILE,)))
        old = files(self.on.folder)
        # The commit's renames: first the journal temp (the commit point, Fable H1), then the four files. stop 0: the crash is at the
        # journal rename, so the commit never happened and recovery keeps the old generation. stop 1..4: at the k-th file rename.
        # stop 5: after every rename, before the journal is deleted.
        for stop in range(len(lch.GENERATION) + 2):
            root = tempfile.mkdtemp()
            folder = os.path.join(root, "c")
            try:
                shutil.copytree(self.on.folder, folder)
                calls = []
                real_replace, real_remove = os.replace, os.remove

                def crashing_replace(src, dst):
                    if len(calls) == stop:
                        raise OSError("crash at replace (planted)")
                    calls.append(1)
                    real_replace(src, dst)

                def crashing_remove(path):
                    raise OSError("crash before the journal delete (planted)")
                os.replace = crashing_replace
                if stop == len(lch.GENERATION) + 1:
                    os.remove = crashing_remove
                try:
                    with self.assertRaises(OSError):
                        lch.commit(folder, "g7", 7, texts)
                finally:
                    os.replace, os.remove = real_replace, real_remove
                committed = stop > 0
                self.assertEqual(os.path.exists(os.path.join(folder, lch.JOURNAL_FILE)), committed, stop)
                note, pending = lch.recover(folder)
                self.assertFalse(pending)
                if committed:
                    self.assertTrue(note.startswith("recovered game=g7 seq=7"), note)
                    self.assertEqual(files(folder), want, stop)
                else:
                    self.assertEqual(note, "stale_next_removed=%d" % (len(lch.GENERATION) + 1))
                    self.assertEqual(files(folder), old, stop)
            finally:
                shutil.rmtree(root, ignore_errors=True)

    def test_6_a_torn_journal_write_is_never_a_journal(self):
        """Fable H1: a crash while the journal is written leaves a torn temp, never a torn journal; recovery deletes it with the .next
        files and the old generation stays (no REFUSED 6 on later games)."""
        self.both("g1", 1, 11)
        old = self.on.council_bytes()
        for name in lch.GENERATION:
            with open(os.path.join(self.on.folder, name + lch.NEXT_SUFFIX), "w", encoding="utf-8") as handle:
                handle.write("next of %s" % name)
        with open(os.path.join(self.on.folder, lch.JOURNAL_FILE + lch.TMP_SUFFIX), "w", encoding="utf-8") as handle:
            handle.write('{"files":[["learn_council_st')  # torn
        self.assertEqual(lch.recover(self.on.folder), ("stale_next_removed=%d" % (len(lch.GENERATION) + 1), False))
        self.assertEqual(self.on.council_bytes(), old)
        self.assertEqual(self.both("g2", 2, 12)[0], 0)
        self.assertTrue(self.on.council_lines("g2")[0].startswith("COUNCIL_OK"), self.on.council_lines("g2"))

    def test_6_next_files_without_a_journal_are_removed_and_a_damaged_journal_touches_nothing(self):
        self.both("g1", 1, 11)
        before = self.on.council_bytes()
        with open(os.path.join(self.on.folder, lch.lcl.STATE_FILE + lch.NEXT_SUFFIX), "w") as handle:
            handle.write("partial")
        note, _pending = lch.recover(self.on.folder)
        self.assertEqual(note, "stale_next_removed=1")
        self.assertEqual(self.on.council_bytes(), before)
        hashes = [(n, "0" * 64) for n in lch.GENERATION]
        with open(os.path.join(self.on.folder, lch.JOURNAL_FILE), "w") as handle:
            handle.write(lch.journal_text("g9", 9, hashes))
        with open(os.path.join(self.on.folder, lch.STAMP_FILE + lch.NEXT_SUFFIX), "w") as handle:
            handle.write("not the listed bytes")
        planted = self.on.council_bytes()
        with self.assertRaises(lch.CouncilRefused) as ctx:
            lch.recover(self.on.folder)
        self.assertEqual(ctx.exception.exit_code, 6)
        self.assertEqual(self.on.council_bytes(), planted, "nothing touched")

    def test_7_stamp_not_in_snapshot_is_refused_and_a_steps(self):
        """O4: an operator-restored snapshot (older than the council) leaves a stamp the snapshot does not hold."""
        self.both("g1", 1, 11)
        with open(self.on.snapshot, encoding="utf-8") as handle:
            after_g1 = handle.read()
        self.both("g2", 2, 12)
        with open(self.on.snapshot, "w", encoding="utf-8", newline="\n") as handle:
            handle.write(after_g1)
        with open(self.off.snapshot, "w", encoding="utf-8", newline="\n") as handle:
            handle.write(after_g1)
        before = self.on.council_bytes()
        self.assertEqual(self.both("g3", 3, 13)[0], 0)
        line = self.on.council_lines("g3")[0]
        self.assertTrue(line.startswith("COUNCIL_REFUSED exit=6 stamp_not_in_snapshot"), line)
        self.assertEqual(self.on.council_bytes(), before)

    def test_9_a_folder_next_to_another_snapshot_name_is_not_read(self):
        self.both("g1", 1, 11)
        other = Workdir(council=True, snapshot_name="other.yaml")
        try:
            shutil.copy(self.on.snapshot, other.snapshot)
            shutil.copytree(self.on.folder, os.path.join(other.tmp.name, "learn_all.yaml" + lch.FOLDER_SUFFIX))
            self.assertEqual(other.run("g2", 2, 12)[0], 0)
            self.assertTrue(other.council_lines("g2")[0].startswith("COUNCIL_FIRST_USE seq=2 snapshot_games=1"))
            self.assertNotEqual(other.folder, os.path.join(other.tmp.name, "learn_all.yaml" + lch.FOLDER_SUFFIX))
        finally:
            other.close()

    def test_10_seat_and_record_order_change_no_file(self):
        records, rows = game("g1", 1, 11, seats=6)
        a, b = Workdir(), Workdir()
        try:
            for wd, recs, proof in ((a, records, rows), (b, records[::-1], rows[::-1])):
                folder = wd.logs("g1")
                exposure = os.path.join(folder, "learn_all_exposure_g1.jsonl")
                with open(exposure, "w", encoding="utf-8", newline="\n") as handle:
                    handle.write("".join(json.dumps(r) + "\n" for r in recs))
                receipt = os.path.join(folder, "learn_all_receipt.json")
                with open(receipt, "w", encoding="utf-8", newline="\n") as handle:
                    json.dump({"receipt": "learn_all_game", "version": 1, "game_id": "g1", "seq": 1}, handle)
                path = os.path.join(folder, "proof.jsonl")
                with open(path, "w", encoding="utf-8", newline="\n") as handle:
                    handle.write("".join(json.dumps(r) + "\n" for r in proof))
                with contextlib.redirect_stdout(io.StringIO()), contextlib.redirect_stderr(io.StringIO()):
                    self.assertEqual(fit.main(["--snapshot", wd.snapshot, "--receipt", receipt, "--exposures", exposure,
                                               "--council", "--read-proof", path]), 0)
            self.assertEqual(a.text(), b.text())
            self.assertEqual(a.council_bytes(), b.council_bytes())
        finally:
            a.close()
            b.close()

    def test_11_dry_run_writes_no_file_and_prints_council_dry(self):
        code, out = self.on.run("g1", 1, 11, dry_run=True)
        self.assertEqual(code, 0)
        self.assertFalse(os.path.exists(self.on.snapshot))
        self.assertFalse(os.path.exists(self.on.folder))
        self.assertIn("COUNCIL_DRY mode=FIRST_USE gap=0", out)
        self.assertEqual(self.on.log("g1"), "")

    def test_11_dry_run_reports_a_pending_journal_and_replays_nothing(self):
        """Fable N2."""
        self.both("g1", 1, 11)
        with open(os.path.join(self.on.folder, lch.STAMP_FILE), "rb") as handle:
            stamp = handle.read()
        os.rename(os.path.join(self.on.folder, lch.STAMP_FILE), os.path.join(self.on.folder, lch.STAMP_FILE + lch.NEXT_SUFFIX))
        hashes = []
        for n in lch.GENERATION:
            data = stamp if n == lch.STAMP_FILE else open(os.path.join(self.on.folder, n), "rb").read()
            hashes.append((n, lch.sha256_bytes(data)))
        with open(os.path.join(self.on.folder, lch.JOURNAL_FILE), "w", encoding="utf-8", newline="\n") as handle:
            handle.write(lch.journal_text("g1", 1, hashes))
        planted = self.on.council_bytes()
        code, out = self.on.run("g2", 2, 12, dry_run=True)
        self.assertEqual(code, 0)
        self.assertIn("COUNCIL_DRY pending_journal game=g1 seq=1", out)
        self.assertEqual(self.on.council_bytes(), planted)

    def test_12_budget_200_mixed_games(self):
        """Per-game time with the council on and off, and the side-file bytes (design 02 section 10: 10 s per game, 50 MB)."""
        worst_on = worst_off = 0.0
        for n in range(1, 201):
            g = "b%03d" % n
            started = time.perf_counter()
            self.assertEqual(self.on.run(g, n, 1000 + n, signal=n % 7 != 0)[0], 0)
            worst_on = max(worst_on, time.perf_counter() - started)
            started = time.perf_counter()
            self.assertEqual(self.off.run(g, n, 1000 + n, signal=n % 7 != 0)[0], 0)
            worst_off = max(worst_off, time.perf_counter() - started)
            self.assertTrue(self.on.council_lines(g)[0].split(" ")[0] in ("COUNCIL_OK", "COUNCIL_FIRST_USE"), self.on.council_lines(g))
        self.assertEqual(self.on.text(), self.off.text())
        total = sum(len(v) for v in self.on.council_bytes().values())
        self.assertLess(worst_on, 10.0)
        self.assertLess(total, 50 * 1024 * 1024)
        report("Budget: 200 games (worst seconds per game on / off, council bytes)", [round(worst_on, 3), round(worst_off, 3), total])


class TestGrammar(unittest.TestCase):
    def test_counts_and_summary_line(self):
        with tempfile.TemporaryDirectory() as tmp:
            path = os.path.join(tmp, "learn_all_fit.log")
            with open(path, "w", encoding="utf-8", newline="\n") as handle:
                for game_id, line in (("g1", "COUNCIL_FIRST_USE seq=1"), ("g2", "COUNCIL_OK seq=2"), ("g3", "COUNCIL_GAP n=1 closed=0"),
                                      ("g3", "APPLIED seq=3"), ("g4", "COUNCIL_REFUSED exit=6 lost_file: x"), ("g5", "COUNCIL_ERROR OSError x"),
                                      ("g2", "COUNCIL_REPLAY"), ("g6", "COUNCIL_OKAY not a kind")):
                    handle.write("2026-12-19T00:00:00Z\t%s\t%s\n" % (game_id, line))
            counts = lch.council_counts(path)
            self.assertEqual(counts, {"ok": 1, "first": 1, "gap": 1, "replay": 1, "refused": 1, "error": 1})
            self.assertEqual(lch.council_counts(path, "g2"), {"ok": 1, "first": 0, "gap": 0, "replay": 1, "refused": 0, "error": 0})
            self.assertEqual(lch.summary_line(counts), "council: ok=1 first=1 gap=1 replay=1 refused=1 error=1")
            self.assertEqual(lch.council_counts(os.path.join(tmp, "none.log"))["ok"], 0)

    def test_folder_is_derived_from_the_snapshot_path(self):
        self.assertEqual(lch.folder_for(os.path.join("a", "b", "s.yaml")), os.path.abspath(os.path.join("a", "b", "s.yaml.council")))

    def test_contract_file_is_d0_and_loads(self):
        self.assertEqual(lch.load_contract(), ((), None, False))

    def test_stamp_round_trip_and_damage(self):
        hashes = [(n, "a" * 64) for n in lch.SIDE_FILES]
        text = lch.stamp_text("g1", 3, hashes)
        self.assertEqual(lch.parse_stamp(text.encode("utf-8")), ("g1", 3, dict(hashes), 0))
        for bad in (b"{", text.replace('"seq":3', '"seq":-1').encode("utf-8"), text.replace("\n", " \n").encode("utf-8")):
            with self.assertRaises(lch.CouncilRefused) as ctx:
                lch.parse_stamp(bad)
            self.assertEqual(ctx.exception.exit_code, 6)


class TestGapRestart(unittest.TestCase):
    """Fable C3 and 1f6b1f29 item 3: the slope sums a gap and N later games add equal the sums a fresh state gets from the same N games."""

    @staticmethod
    def cells(state):
        out = {}
        for knob, ks in state.knobs.items():
            for g, gs in ks.groups.items():
                for b, cell in gs.cells.items():
                    out[(knob, g, b)] = (cell[0], cell[1], {den: tuple(nums) for den, nums in cell[2].items()})
            out[(knob, "m1")] = dict(ks.m1_games)
        return out

    @staticmethod
    def minus(after, before):
        out = {}
        for key, value in after.items():
            old = before.get(key)
            if key[1] == "m1":
                diff = {b: n - (old or {}).get(b, 0) for b, n in value.items()}
                out[key] = {b: n for b, n in diff.items() if n}
                continue
            if old is None:
                old = (0, 0, {})  # one rule for both sides: a cell can hold only foreign bins (count 0, record_point=False)
            bins = {}
            for den, nums in value[2].items():
                prev = old[2].get(den, (0,) * len(nums))
                d = tuple(x - y for x, y in zip(nums, prev))
                if any(d):
                    bins[den] = d
            if value[0] - old[0] or value[1] - old[1] or bins:
                out[key] = (value[0] - old[0], value[1] - old[1], bins)
        return out

    def test_gap_then_n_games_equals_fresh_state_and_the_same_n_games(self):
        fx = tr.Fixture("duel3", 3, kappa_pm=tr.KAPPA_TRUE, sd=200)
        fx.run(80)
        council = fx.state
        fx.state = lcr.CouncilState()  # 6 games A steps without the council: the gap
        fx.run(86)
        fx.state = council
        closed = lcr.gap_restart(council)
        self.assertGreater(closed, 0)
        self.assertEqual(lcr.state_to_text(lcr.state_from_text(lcr.state_to_text(council))), lcr.state_to_text(council), "K1 holds")
        before = self.cells(council)
        fresh = lcr.CouncilState()
        table = copy.deepcopy(fx.table)  # the fixture records no Games sequence, so the strict parser would refuse its text
        fx.keep_seats = True
        start = fx.t
        fx.run(start + 60)
        for t, seats in zip(range(start, start + 60), fx.seats_log):
            lcr.apply_game_council(fresh, table, "g%d_%d" % (fx.seed, t), tr.KNOB, seats, seq=t)
        self.assertEqual(fit.write_text(table), fit.write_text(fx.table))
        self.assertEqual(self.minus(self.cells(council), before), self.minus(self.cells(fresh), {}))
        self.assertGreater(len(self.cells(fresh)), 1, "the 60 games finish points")


if __name__ == "__main__":
    unittest.main()
