"""Import shim for tools/run-blender-hidden.py (a hyphenated file name cannot be imported): `import run_blender_hidden as rbh; rc, out, err = rbh.run(script, args, timeout=600)`."""
import importlib.util
import pathlib

_p = pathlib.Path(__file__).resolve().parent / "run-blender-hidden.py"
_s = importlib.util.spec_from_file_location("run_blender_hidden_impl", _p)
_m = importlib.util.module_from_spec(_s)
_s.loader.exec_module(_m)
run = _m.run
blender_processes = _m.blender_processes
BLENDER = _m.BLENDER
install_guard = _m.install_guard
