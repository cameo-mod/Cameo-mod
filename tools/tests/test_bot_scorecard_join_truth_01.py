"""SC-1 frozen inputs and explicit decision keys. No captured files."""
import contextlib
import hashlib
import io
import json
import pathlib
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[1] / "ai"))
import bot_scorecard as bs  # noqa: E402


class JoinTruthTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = pathlib.Path(tmp.name)
        self.logs = self.root / "Logs"
        self.logs.mkdir()
        self.manifest = self.root / "SHA256SUMS.txt"
        self.decision = self.logs / "cameo-bot-decision-m.jsonl"
        self.truth = self.logs / ("cameo-ai-truth-" + hashlib.sha256(b"g").hexdigest() + ".jsonl")
        self.fixture = b'{"kind":"header","game_uid":"g","t":0}\n'
        self.decision.write_bytes(self.fixture)
        self.truth.write_bytes(b'{"schema":"cameo-truth","game_uid":"g"}\n')

    def freeze(self, *files):
        lines = []
        for path in files:
            name = path.relative_to(self.root).as_posix().replace("/", chr(92))
            lines.append(f"{hashlib.sha256(path.read_bytes()).hexdigest()}  {name}\n")
        data = "".join(lines).encode()
        self.manifest.write_bytes(data)
        return hashlib.sha256(data).hexdigest()

    def verify(self):
        return bs.verify_receipt_manifest([self.logs], self.manifest)

    def test_verifies_consumed_files_and_rejects_unlisted_side_streams(self):
        digest = self.freeze(self.decision, self.truth)
        self.assertEqual(self.verify(), digest)
        self.decision.write_bytes(b"changed")
        with self.assertRaisesRegex(ValueError, "hash mismatch"):
            self.verify()
        self.decision.unlink()
        with self.assertRaisesRegex(ValueError, "declared scorecard input is missing"):
            self.verify()
        self.decision.write_bytes(self.fixture)
        (self.logs / "debug.log").write_bytes(b"unlisted")
        with self.assertRaisesRegex(ValueError, "absent from frozen manifest"):
            self.verify()

    def test_present_truth_must_be_declared_and_unchanged(self):
        self.freeze(self.decision)
        with self.assertRaisesRegex(ValueError, "absent from frozen manifest"):
            self.verify()
        self.freeze(self.decision, self.truth)
        self.truth.write_bytes(b"changed")
        with self.assertRaisesRegex(ValueError, "hash mismatch"):
            self.verify()
        self.truth.unlink()
        with self.assertRaisesRegex(ValueError, "declared scorecard input is missing"):
            self.verify()

    def test_every_directory_needs_its_own_nonempty_truth(self):
        other = self.root / "second"
        other.mkdir()
        decision = other / self.decision.name
        decision.write_bytes(b"fixture")
        self.freeze(self.decision, self.truth, decision)
        with self.assertRaisesRegex(ValueError, "MISSING truth"):
            bs.verify_receipt_manifest([self.root, other], self.manifest)
        self.truth.write_bytes(b"")
        self.freeze(self.decision, self.truth)
        with self.assertRaisesRegex(ValueError, "MISSING truth"):
            self.verify()

    def test_one_truth_cannot_cover_three_games(self):
        files = [self.decision, self.truth]
        for uid in ("second", "third"):
            path = self.logs / f"cameo-bot-decision-{uid}.jsonl"
            path.write_text(json.dumps(dict(kind="header", game_uid=uid, t=0)), encoding="utf-8")
            files.append(path)
        self.freeze(*files)
        with self.assertRaisesRegex(ValueError, "MISSING truth for decision game"):
            self.verify()
        for uid in ("second", "third"):
            key = hashlib.sha256(uid.encode("utf-8")).hexdigest()
            path = self.logs / f"cameo-ai-truth-{key}.jsonl"
            path.write_text(json.dumps(dict(game_uid=uid)), encoding="utf-8")
            files.append(path)
        digest = self.freeze(*files)
        self.assertEqual(self.verify(), digest)

    def test_bad_file_isolated_only_in_diagnostics(self):
        path = self.logs / "cameo-bot-decision-empty.jsonl"
        path.write_bytes(b"")
        cfg = bs.load_config(bs.DEFAULT_CONFIG)
        stderr = io.StringIO()
        with contextlib.redirect_stderr(stderr):
            games, _ = bs.collect([self.logs], cfg)
        self.assertEqual([g["uid"] for g in games], ["g"])
        self.assertIn("MISSING game_uid", stderr.getvalue())
        with self.assertRaisesRegex(ValueError, "MISSING game_uid"):
            bs.collect([self.logs], cfg, strict_decisions=True)
        self.freeze(self.decision, self.truth, path)
        with self.assertRaisesRegex(ValueError, "MISSING game_uid"):
            self.verify()

    def read(self, *rows):
        self.decision.write_text("".join(json.dumps(r) + "\n" for r in rows), encoding="utf-8")
        return bs.read_decision_log(self.decision, 10)

    def test_explicit_zero_and_unmanifested_diagnostics(self):
        self.truth.unlink()
        game = self.read(dict(kind="header", game_uid="g", t=0), dict(kind="series", t=0, seat=1, us=2))
        self.assertEqual(game["uid"], "g")
        self.assertEqual(game["acc"][1]["series"][0]["t"], 0)

    def test_tick_must_be_an_explicit_nonnegative_integer(self):
        header = dict(kind="header", game_uid="g", t=0)
        for values in ({}, {"t": None}, {"t": False}, {"t": -1}, {"t": "0"}, {"t": 0.0}):
            with self.subTest(values=values), self.assertRaisesRegex(ValueError, "MISSING decision tick"):
                self.read(header, dict(kind="series", seat=1, **values))

    def test_missing_game_never_uses_filename(self):
        with self.assertRaisesRegex(ValueError, "MISSING game_uid"):
            self.read(dict(kind="series", seat=1, t=11))
        for values in ({}, {"game_uid": ""}, {"game_uid": " "}, {"game_uid": 7}, {"game_uid": None}):
            with self.subTest(values=values), self.assertRaisesRegex(ValueError, "MISSING game_uid"):
                self.read(dict(kind="header", t=0, **values))

    def test_second_header_cannot_relabel_rows(self):
        with self.assertRaisesRegex(ValueError, "duplicate decision header"):
            self.read(dict(kind="header", t=0, game_uid="one"),
                      dict(kind="series", t=11, seat=1), dict(kind="header", t=0, game_uid="two"))


if __name__ == "__main__":
    unittest.main()
