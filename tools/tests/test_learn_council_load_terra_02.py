"""LEARN_COUNCIL load contract (tools/ai/learn_council_load.py): the load_state wiring of Fable N1 on c682d079.

A missing side file is the first-use case (a new state, nothing written); a refused one exits 5 and a damaged one 6, each with the file left
byte-identical and NO new empty state returned; a refusal is caught before the damaged case.
Run: python -I tools/tests/test_learn_council_load.py
"""
import os
import sys
import tempfile
import unittest

HERE = os.path.dirname(os.path.abspath(__file__))
sys.path.insert(0, os.path.join(HERE, "..", "ai"))
import learn_council_resp as lcr  # noqa: E402
import learn_council_r as lr  # noqa: E402
import learn_council_bc as bc  # noqa: E402
import learn_council_load as load  # noqa: E402

CONTRACT1 = (("m", 0, 1000, 0),)
CONTRACT_ID = {"version": 1, "sha256": "synthetic-contract"}


def make_state(contract):
    return lcr.CouncilState(contract, CONTRACT_ID if contract else None)


def write_all(folder, contract=CONTRACT1, r_contract=None, bc_contract=None):
    """The three side files: the council state under `contract`, R and B/C under their own contracts (default the same)."""
    paths = load.side_file_paths(folder)
    cstate = make_state(contract)
    lcr.save_state(paths[0], cstate)
    lr.save_r_state(paths[1], lr.RState.for_council(make_state(contract if r_contract is None else r_contract)))
    bc.save_bc_state(paths[2], bc.BCState.for_council(make_state(contract if bc_contract is None else bc_contract)))
    return paths


def read_bytes(paths):
    out = []
    for p in paths:
        with open(p, "rb") as handle:
            out.append(handle.read())
    return out


class TestLoadCouncil(unittest.TestCase):
    def assert_refused(self, paths, code, which, contract=CONTRACT1):
        before = read_bytes(paths)
        with self.assertRaises(load.CouncilLoadError) as ctx:
            load.load_council(*paths, contract=contract, contract_hash=CONTRACT_ID if contract else None)
        self.assertEqual(ctx.exception.exit_code, code)
        self.assertEqual(ctx.exception.path, paths[which])
        self.assertEqual(load.exit_code_of(ctx.exception), code)
        self.assertEqual(read_bytes(paths), before)

    def test_missing_files_are_the_first_use_case_and_nothing_is_written(self):
        with tempfile.TemporaryDirectory() as folder:
            cstate, rstate, bcstate = load.load_council(*load.side_file_paths(folder), contract=CONTRACT1, contract_hash=CONTRACT_ID)
            self.assertEqual(os.listdir(folder), [])
            self.assertEqual(cstate.contract, lcr.CouncilState(CONTRACT1).contract)
            self.assertEqual(lr.r_state_to_text(rstate), lr.r_state_to_text(lr.RState.for_council(cstate)))
            self.assertEqual(bc.bc_state_to_text(bcstate), bc.bc_state_to_text(bc.BCState.for_council(cstate)))

    def test_valid_files_load_unchanged(self):
        with tempfile.TemporaryDirectory() as folder:
            paths = write_all(folder)
            before = read_bytes(paths)
            cstate, rstate, bcstate = load.load_council(*paths, contract=CONTRACT1, contract_hash=CONTRACT_ID)
            texts = [lcr.state_to_text(cstate), lr.r_state_to_text(rstate), bc.bc_state_to_text(bcstate)]
            self.assertEqual([t.encode("utf-8") for t in texts], before)

    def test_refusals_exit_5_and_leave_every_byte(self):
        with tempfile.TemporaryDirectory() as folder:
            self.assert_refused(write_all(folder), load.REFUSE_EXIT_CODE, 0, contract=())  # the council state: another phi contract
        with tempfile.TemporaryDirectory() as folder:
            self.assert_refused(write_all(folder, r_contract=()), load.REFUSE_EXIT_CODE, 1)  # R: another FeatureContract
        with tempfile.TemporaryDirectory() as folder:
            self.assert_refused(write_all(folder, bc_contract=()), load.REFUSE_EXIT_CODE, 2)  # B/C: another phi contract
        with tempfile.TemporaryDirectory() as folder:
            paths = write_all(folder)
            text = read_bytes(paths)[1].decode("utf-8")
            self.assertIn('"version": 1', text)
            with open(paths[1], "w", encoding="utf-8", newline="\n") as handle:
                handle.write(text.replace('"version": 1', '"version": 2', 1))
            self.assert_refused(paths, load.REFUSE_EXIT_CODE, 1)  # R: another format version
        with tempfile.TemporaryDirectory() as folder:
            paths = write_all(folder)
            r_bytes = read_bytes(paths)[1]
            with open(paths[2], "wb") as handle:
                handle.write(r_bytes)
            self.assert_refused(paths, load.REFUSE_EXIT_CODE, 2)  # B/C: R's file under B/C's name (another root)
        with tempfile.TemporaryDirectory() as folder:
            paths = write_all(folder)
            bc_bytes = read_bytes(paths)[2]
            with open(paths[0], "wb") as handle:
                handle.write(bc_bytes)
            self.assert_refused(paths, load.REFUSE_EXIT_CODE, 0)  # the council state: B/C's file under its name (another root)
        with tempfile.TemporaryDirectory() as folder:
            paths = write_all(folder)
            state_bytes = read_bytes(paths)[0]
            with open(paths[1], "wb") as handle:
                handle.write(state_bytes)
            self.assert_refused(paths, load.REFUSE_EXIT_CODE, 1)  # R: the council state's file under R's name (another root)

    def test_damaged_files_exit_6_and_leave_every_byte(self):
        for which in range(3):
            for junk in (b"not a side file\n", b"\xff\xfe\x00"):
                with tempfile.TemporaryDirectory() as folder:
                    paths = write_all(folder)
                    with open(paths[which], "wb") as handle:
                        handle.write(junk)
                    self.assert_refused(paths, load.DAMAGED_EXIT_CODE, which)

    def test_a_refusal_is_caught_before_the_damaged_case(self):
        self.assertTrue(issubclass(bc.BCStateRefused, lcr.StateError) and issubclass(bc.BCStateRefused, lcr.StateRefused))
        self.assertTrue(issubclass(lr.RStateRefused, lr.RStateError) and issubclass(lr.RStateRefused, lcr.StateRefused))
        source = open(os.path.join(HERE, "..", "ai", "learn_council_load.py"), encoding="utf-8").read()
        self.assertLess(source.index("except lcr.StateRefused"), source.index("except DAMAGED"))

    def test_other_exceptions_are_not_exit_codes(self):
        with self.assertRaises(KeyError):
            load.exit_code_of(KeyError("bug"))


if __name__ == "__main__":
    unittest.main()
