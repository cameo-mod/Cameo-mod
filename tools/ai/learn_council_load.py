"""LEARN_COUNCIL: the one load contract for the three DEV council side files (the load_state wiring; Fable N1 on c682d079, 12-19).

Every caller that runs the council (the fitter hook, a replay tool, a test driver) loads its side files through load_council and maps
CouncilLoadError.exit_code to its process exit code. Nothing calls it from fit_learn_all yet (MEASURE_HOLD; the fitter hook is its own
reviewed step). Read only: no file is written, created or removed here.

Per file, in the order council state, R state, B/C state (R and B/C carry the council state's phi contract, C6):
- missing: the one first-use case, a new empty state (as fit_learn_all treats a missing snapshot);
- refused (another root, format version, structural constants, phi contract, contract hash or trend flag): learn_council_resp.StateRefused,
  which learn_council_r.RStateRefused and learn_council_bc.BCStateRefused also are -> exit_code REFUSE_EXIT_CODE (5). It is caught
  BEFORE the damaged case, since a refusal is also a StateError / RStateError;
- damaged or unreadable (a parse error, an OSError, bytes that are not UTF-8) -> exit_code DAMAGED_EXIT_CODE (6, fit_learn_all's code
  for an existing file that is not valid).
An existing file that is refused or damaged NEVER falls back to a new empty state: load_council raises and returns nothing, so the caller
cannot write a state over the file. The file is left byte-identical.
"""
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import learn_council_resp as lcr  # noqa: E402
import learn_council_r as lr  # noqa: E402
import learn_council_bc as bc  # noqa: E402

STATE_FILE = "learn_council_state.yaml"
R_STATE_FILE = lr.R_STATE_FILE
BC_STATE_FILE = bc.BC_STATE_FILE
REFUSE_EXIT_CODE = lcr.REFUSE_EXIT_CODE
DAMAGED_EXIT_CODE = 6
DAMAGED = (lcr.StateError, lr.RStateError, OSError, UnicodeDecodeError)


class CouncilLoadError(Exception):
    """A side file that may not be used: exit_code is REFUSE_EXIT_CODE (refused) or DAMAGED_EXIT_CODE (damaged); path names the file."""

    def __init__(self, exit_code, path, message):
        Exception.__init__(self, "%s: %s" % (path, message))
        self.exit_code = exit_code
        self.path = path


def _guarded(path, load):
    try:
        return load()
    except lcr.StateRefused as exc:  # first: every refusal is also a StateError or an RStateError
        raise CouncilLoadError(REFUSE_EXIT_CODE, path, "refused, the file is untouched (%s)" % exc)
    except DAMAGED as exc:
        raise CouncilLoadError(DAMAGED_EXIT_CODE, path, "damaged or unreadable, the file is untouched (%s)" % exc)


def side_file_paths(folder):
    """The three side files of one DEV run folder, in load order."""
    return tuple(os.path.join(folder, name) for name in (STATE_FILE, R_STATE_FILE, BC_STATE_FILE))


def load_council(state_path, r_path, bc_path, contract=(), contract_hash=None, trend=lcr.TREND_DEFAULT):
    """(council state, R state, B/C state) for this run, or CouncilLoadError (see the module text). Read only."""
    identity = lcr.contract_identity(contract_hash)
    if contract and (identity is None or identity[0] is None):
        raise CouncilLoadError(REFUSE_EXIT_CODE, state_path, "non-empty feature contract requires a versioned expected identity")
    cstate = _guarded(state_path, lambda: lcr.load_state(state_path, contract, contract_hash, trend))
    rstate = _guarded(r_path, lambda: lr.load_r_state(r_path, cstate))
    bcstate = _guarded(bc_path, lambda: bc.load_bc_state_for(bc_path, cstate))
    return cstate, rstate, bcstate


def exit_code_of(exc):
    """The process exit code for an exception raised by load_council (CouncilLoadError only; anything else is a bug, re-raised)."""
    if isinstance(exc, CouncilLoadError):
        return exc.exit_code
    raise exc
