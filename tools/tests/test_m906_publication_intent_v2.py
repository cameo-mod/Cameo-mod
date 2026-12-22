"""Synthetic M9.06 controller-lock and durable-intent fixtures."""

import pathlib
import sys
import tempfile
import unittest
from dataclasses import replace
from unittest.mock import patch

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[1] / "ai"))
import m906_publication_intent_v2 as journal  # noqa: E402


def file_id(path):
    info = path.stat()
    return info.st_dev, info.st_ino


class PublicationIntentTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        root = pathlib.Path(tmp.name).resolve()
        self.lock = root / "publication.lock"
        self.path = root / "intent.jsonl"
        self.lock.write_bytes(b"M9.06 publication lock v1\n")
        self.path.write_bytes(b"")
        self.domain = journal.Domain(root, file_id(self.lock), file_id(self.path))
        self.intent = journal.FitIntent("campaign", "slot-1", "job-1",
                                       "33333333-4444-4555-8666-777777777777", 20,
                                       "11" * 32, "22" * 32, "33" * 32,
                                       "44" * 32, "55" * 32, "66" * 32)

    def test_records_chain_and_replay_returns_original_hash(self):
        second = replace(self.intent, job="job-2", slot="slot-2", seq=21,
                         game_uid="88888888-9999-4aaa-bbbb-cccccccccccc")
        with journal.publication_lock(self.domain) as locked:
            first_result = locked.record(self.intent)
            second_result = locked.record(second)
        original = self.path.read_bytes()
        with journal.publication_lock(self.domain) as locked:
            replay = locked.record(self.intent)
        self.assertTrue(first_result.appended)
        self.assertTrue(second_result.appended)
        self.assertFalse(replay.appended)
        self.assertEqual(replay.record_sha256, first_result.record_sha256)
        self.assertEqual(replay.head_sha256, second_result.record_sha256)
        self.assertEqual(self.path.read_bytes(), original)

    def test_conflicting_intent_or_reused_slot_game_or_seq_never_appends(self):
        with journal.publication_lock(self.domain) as locked:
            locked.record(self.intent)
            original = self.path.read_bytes()
            different = replace(self.intent, candidate_sha256="ff" * 32)
            with self.assertRaisesRegex(journal.Hold, "differs"):
                locked.record(different)
            distinct = replace(self.intent, job="job-2", slot="slot-2", seq=21,
                               game_uid="88888888-9999-4aaa-bbbb-cccccccccccc")
            for conflict in (replace(distinct, slot=self.intent.slot),
                             replace(distinct, seq=self.intent.seq),
                             replace(distinct, seq=self.intent.seq - 1),
                             replace(distinct, game_uid=self.intent.game_uid)):
                with self.assertRaisesRegex(journal.Hold, "conflicting"):
                    locked.record(conflict)
            self.assertEqual(self.path.read_bytes(), original)

    def test_torn_or_changed_record_holds(self):
        with journal.publication_lock(self.domain) as locked:
            locked.record(self.intent)
        original = self.path.read_bytes()
        for raw in (original[:-1], original.replace(b'"previous":"0', b'"previous":"f', 1)):
            self.path.write_bytes(raw)
            with journal.publication_lock(self.domain) as locked:
                with self.assertRaisesRegex(journal.Hold, "torn or divergent"):
                    locked.record(self.intent)
            self.assertEqual(self.path.read_bytes(), raw)

    def test_lock_excludes_a_second_open_and_closed_handle_cannot_append(self):
        with journal.publication_lock(self.domain) as locked:
            with self.assertRaises(journal.LockBusy):
                with journal.publication_lock(self.domain):
                    self.fail("overlapping lock taken")
        with self.assertRaisesRegex(journal.Hold, "closed"):
            locked.record(self.intent)
        self.assertEqual(self.path.read_bytes(), b"")

    def test_replaced_domain_file_is_refused_before_append(self):
        with journal.publication_lock(self.domain) as locked:
            # A changed registered identity is detected on the first handle check.
            with patch.object(journal, "_identity", return_value=(-1, -1)):
                with self.assertRaisesRegex(journal.Hold, "unregistered or replaced"):
                    locked.record(self.intent)
        self.assertEqual(self.path.read_bytes(), b"")

    def test_flush_error_is_never_an_acknowledgement(self):
        with journal.publication_lock(self.domain) as locked:
            with patch.object(journal.os, "fsync", side_effect=OSError("interrupted")):
                with self.assertRaisesRegex(OSError, "interrupted"):
                    locked.record(self.intent)
        # Reacquire only after exit and exercise the authorized resume path.
        with journal.publication_lock(self.domain) as locked:
            result = locked.record(self.intent)
        self.assertFalse(result.appended)

    def test_explicit_unlock_is_called_on_success_and_exception(self):
        real_unlock = journal._unlock_byte
        with patch.object(journal, "_unlock_byte", wraps=real_unlock) as release:
            with journal.publication_lock(self.domain):
                pass
            self.assertEqual(release.call_count, 1)
            with self.assertRaisesRegex(ValueError, "body failed"):
                with journal.publication_lock(self.domain):
                    raise ValueError("body failed")
            self.assertEqual(release.call_count, 2)
