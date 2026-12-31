"""run-pytest.py <copy> <result.json> <jsonl> | compare <before.json> <after.json>. The test modules unittest finds no test in (exit 5 in the result file
of run-tools-tests.py) are written for pytest; this runs them with it, one process per module.
"""
import concurrent.futures
import json
import os
import pathlib
import re
import subprocess
import sys


def one(copy, name):
    env = dict(os.environ, PYTHONDONTWRITEBYTECODE="1", PYTHONUTF8="1", GIT_TERMINAL_PROMPT="0", GCM_INTERACTIVE="never", ALSOFT_DRIVERS="null")
    if env.get("TRACE_DIR"):
        env["TRACE_OUT"] = str(pathlib.Path(env["TRACE_DIR"]) / (name + ".txt"))
    try:
        r = subprocess.run(["py", "-3.12", "-B", "-m", "pytest", "-q", "-p", "no:cacheprovider", "-rfE", "tools/tests/" + name], cwd=str(copy),
                           capture_output=True, text=True, encoding="utf-8", errors="replace", timeout=900, env=env, stdin=subprocess.DEVNULL,
                           creationflags=subprocess.CREATE_NO_WINDOW | subprocess.BELOW_NORMAL_PRIORITY_CLASS)
    except subprocess.TimeoutExpired:
        return name, {"exit": "timeout", "passed": 0, "failed": [], "skipped": 0}
    count = lambda word: sum(int(x) for x in re.findall(r"(\d+) %s\b" % word, (r.stdout.strip().split("\n") or [""])[-1]))
    return name, {"exit": r.returncode, "passed": count("passed"), "skipped": count("skipped"),
                  "failed": sorted(set(re.findall(r"^(?:FAILED|ERROR) ([^ ]+)", r.stdout, re.M)))}


def main():
    if sys.argv[1] == "compare":
        a, b = (json.loads(pathlib.Path(x).read_text("utf-8")) for x in sys.argv[2:4])
        for label, d in (("before", a), ("after", b)):
            print("%s: %d modules, %d passed, %d failed, %d skipped, %d without any test, %d did not finish" % (
                label, len(d), sum(x["passed"] for x in d.values()), sum(len(x["failed"]) for x in d.values()), sum(x["skipped"] for x in d.values()),
                sum(x["exit"] == 5 for x in d.values()), sum(x["exit"] == "timeout" for x in d.values())))
        fa, fb = ({t for x in d.values() for t in x["failed"]} for d in (a, b))
        print("only before: %d %s\nonly after: %d %s" % (len(fa - fb), sorted(fa - fb), len(fb - fa), sorted(fb - fa)))
        return
    copy = pathlib.Path(sys.argv[1]).resolve()
    rows = [json.loads(x) for x in pathlib.Path(sys.argv[3]).read_text("utf-8").splitlines() if x.strip()]
    names = sorted(x["module"] for x in rows if x["exit"] == 5 and not x["ran"])
    if len(sys.argv) > 4:
        names = [n for n in names if n in set(pathlib.Path(sys.argv[4]).read_text("utf-8").split())]
    with concurrent.futures.ThreadPoolExecutor(8) as pool:
        got = dict(pool.map(lambda n: one(copy, n), names))
    pathlib.Path(sys.argv[2]).write_text(json.dumps(got, indent=1), "utf-8")
    print("%d pytest modules run" % len(got), flush=True)


main()
