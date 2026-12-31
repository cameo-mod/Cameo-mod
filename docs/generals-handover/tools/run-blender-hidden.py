"""Cause of that popup: a bare PowerShell launch of blender.exe whose argument list came out empty, so Blender started WITHOUT -b and opened its window.
This launcher cannot do that: - `-b` (background, no window) is always put on the command line by this file; a caller cannot leave it out or replace
it; - a script is required (`-P`), so a call with no work to do refuses instead of starting Blender; - no shell, creationflags CREATE_NO_WINDOW |
CREATE_NEW_PROCESS_GROUP, stdin closed, stdout and stderr captured; - a hard timeout (default 300 s, never above 1800 s); on expiry the whole process
tree is killed and the exit code is 124; - one Blender at a time: refuses to start while another blender.exe runs (RUN_BLENDER_PARALLEL=1 lifts it,
for a batch that has been sized for it); - BLENDER_USER_SCRIPTS is set to the folder that holds the W3D add-on (the Work account redirects HOME, so
Blender would not find it); - after the run it lists the processes named blender* and prints the result.

As a command:
    py -I tools/run-blender-hidden.py --script tools/probe-w3d-objects.py [--out FILE] [--timeout 300] -- --model M.w3d --frames 1,99
As a module (what the other tools use):
    import run_blender_hidden   # tools/ is on sys.path; the file is run-blender-hidden.py, so load it with importlib or use tools/run_blender_hidden.py (a one-line shim)
    rc, out, err = run_blender_hidden.run(script, ["--model", m], timeout=600, out="log.txt")"""
import argparse
import os
import pathlib
import subprocess
import sys

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
import proc_tree  # noqa: E402  (the kill that takes only the process tree this run started; BUG-SWEEP F8)

BLENDER = pathlib.Path(__import__("os").environ.get("BLENDER_EXE", "<set this: BLENDER_EXE>"))
ADDON_SCRIPTS = __import__("os").environ.get("BLENDER_SCRIPTS", "<set this: BLENDER_SCRIPTS>")
NW = subprocess.CREATE_NO_WINDOW | subprocess.CREATE_NEW_PROCESS_GROUP
MAX_TIMEOUT = 1800


def blender_processes():
    """names and pids of every process called blender*: the answer to 'is a Blender alive'"""
    r = subprocess.run(["tasklist", "/FO", "CSV", "/NH"], capture_output=True, text=True, creationflags=subprocess.CREATE_NO_WINDOW)
    out = []
    for line in r.stdout.splitlines():
        parts = [p.strip('"') for p in line.split('","')]
        if parts and parts[0].lower().startswith("blender"):
            out.append("%s pid %s" % (parts[0], parts[1] if len(parts) > 1 else "?"))
    return out


def _is_blender(args):
    first = args if isinstance(args, (str, bytes, os.PathLike)) else (args[0] if args else "")
    return os.path.basename(str(first).strip('"')).lower() == "blender.exe"


def install_guard(max_seconds=MAX_TIMEOUT):
    """Make every subprocess call in THIS Python process that starts blender.exe obey the hidden-launch rules (the tools that run Blender themselves call this at import):
    REFUSED (RuntimeError) without `-b`/`--background`, without a script (`-P`/`--python`/`--python-expr`) or as a shell string; creationflags CREATE_NO_WINDOW | CREATE_NEW_PROCESS_GROUP; stdin closed;
    BLENDER_USER_SCRIPTS set; a watchdog kills the process after max_seconds. Not installed inside Blender's own Python (bpy). Safe to call twice."""
    if "bpy" in sys.modules or getattr(subprocess.Popen, "_rbh_guard", False):
        return
    import threading
    base = subprocess.Popen

    class Guarded(base):
        _rbh_guard = True

        def __init__(self, args, *a, **kw):
            if _is_blender(args):
                if isinstance(args, (str, bytes)) or kw.get("shell"):
                    raise RuntimeError("REFUSED: blender.exe is never started through a shell string")
                items = [str(x) for x in args]
                if not ("-b" in items or "--background" in items):
                    raise RuntimeError("REFUSED: blender.exe without -b would open a window: %s" % " ".join(items[:6]))
                if not any(x in items for x in ("-P", "--python", "--python-expr")):
                    raise RuntimeError("REFUSED: blender.exe with no script to run: %s" % " ".join(items[:6]))
                kw["creationflags"] = kw.get("creationflags", 0) | NW
                kw.setdefault("stdin", subprocess.DEVNULL)
                env = dict(kw.get("env") or os.environ)
                env.setdefault("BLENDER_USER_SCRIPTS", ADDON_SCRIPTS)
                kw["env"] = env
                super().__init__(args, *a, **kw)
                t = threading.Timer(max_seconds, lambda p=self: p.poll() is None and p.kill())
                t.daemon = True
                t.start()
                return
            super().__init__(args, *a, **kw)

    subprocess.Popen = Guarded


def run(script, args=(), timeout=300, out=None, cwd=None, env_extra=None):
    """Start Blender in the background on SCRIPT with ARGS (placed after `--`). Returns (returncode, stdout, stderr). 124 = killed at the timeout."""
    script = pathlib.Path(script)
    if not script.is_file():
        sys.exit("REFUSED: no script %s (a Blender start with nothing to run is never made)" % script)
    if not BLENDER.is_file():
        sys.exit("REFUSED: %s not found" % BLENDER)
    timeout = min(float(timeout), MAX_TIMEOUT)
    live = blender_processes()
    if live and os.environ.get("RUN_BLENDER_PARALLEL") != "1":
        sys.exit("REFUSED: another Blender is running (%s); one at a time" % ", ".join(live))
    threads = os.environ.get("RUN_BLENDER_THREADS", "")
    cmd = [str(BLENDER), "-b", *(["-t", str(int(threads))] if threads else []), "-P", str(script.resolve()), "--", *[str(a) for a in args]]
    env = dict(os.environ, BLENDER_USER_SCRIPTS=ADDON_SCRIPTS, **(env_extra or {}))
    p = subprocess.Popen(cmd, cwd=cwd, env=env, stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True, stdin=subprocess.DEVNULL, creationflags=NW, shell=False)
    try:
        so, se = p.communicate(timeout=timeout)
        rc = p.returncode
    except subprocess.TimeoutExpired:
        proc_tree.kill_tree(p.pid, names=("blender.exe",))
        try:
            so, se = p.communicate(timeout=30)
        except subprocess.TimeoutExpired:
            p.kill()
            so, se = p.communicate()
        rc = 124
        so = so or ""
        se = (se or "") + "\nKILLED at the %g s timeout (pid %d and its children only)" % (timeout, p.pid)
    if out:
        pathlib.Path(out).write_text(so + "\n--STDERR--\n" + se, encoding="utf-8")
    return rc, so, se


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--script", required=True)
    ap.add_argument("--out")
    ap.add_argument("--timeout", type=float, default=300)
    ap.add_argument("rest", nargs=argparse.REMAINDER)
    a = ap.parse_args()
    rest = a.rest[1:] if a.rest[:1] == ["--"] else a.rest
    rc, so, se = run(a.script, rest, a.timeout, a.out)
    if not a.out:
        sys.stdout.write(so)
    print("blender rc %d, %d stdout lines%s" % (rc, len(so.splitlines()), ", output in " + a.out if a.out else ""))
    alive = blender_processes()
    print("blender* processes after the run: %s" % (", ".join(alive) if alive else "none"))
    return rc


if __name__ == "__main__":
    sys.exit(main())
