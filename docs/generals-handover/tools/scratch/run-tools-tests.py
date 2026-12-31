"""run-tools-tests.py run <copy> <result.jsonl> [jobs] [list] | compare <before.jsonl> <after.jsonl> [list]. The tests of tools/tests/test_*.py, one
unittest process per module, on a copy of the repository without folder links and without .git (tests write into the tree). compare prints the failing
test names that are in only one of the two runs. A run picks up where it stopped. A list file limits a run or a compare to those modules.
"""
import concurrent.futures
import json
import os
import pathlib
import re
import subprocess
import sys
import time

sys.dont_write_bytecode = True
LIMIT = 2400


STARTED = {}  # module -> its process, for the memory ceiling


def one(copy, name):
    began = time.time()
    env = dict(os.environ, PYTHONDONTWRITEBYTECODE="1", PYTHONUTF8="1", GIT_TERMINAL_PROMPT="0", GCM_INTERACTIVE="never", ALSOFT_DRIVERS="null")
    if env.get("TRACE_DIR"):
        env["TRACE_OUT"] = str(pathlib.Path(env["TRACE_DIR"]) / (name + ".txt"))
    proc = subprocess.Popen(["py", "-3.12", "-B", "-m", "unittest", "discover", "-s", "tools/tests", "-p", name], cwd=str(copy),
                            stdout=subprocess.PIPE, stderr=subprocess.PIPE, text=True, encoding="utf-8", errors="replace", env=env,
                            creationflags=subprocess.CREATE_NO_WINDOW | subprocess.BELOW_NORMAL_PRIORITY_CLASS, stdin=subprocess.DEVNULL)
    STARTED[name] = proc
    try:
        out, err = proc.communicate(timeout=LIMIT)
        text, code = out + err, proc.returncode
    except subprocess.TimeoutExpired:
        stop_tree(proc.pid)
        proc.communicate(timeout=120)
        text, code = "TIMEOUT", "timeout"
    bad = sorted(set(re.findall(r"^(?:FAIL|ERROR): (.+?)\s*$", text, re.M)))
    ran = re.findall(r"^Ran (\d+) tests? in", text, re.M)
    skipped = re.findall(r"skipped=(\d+)", text)
    why = [x for x in text.split("\n") if re.match(r"^[A-Za-z.]*(Error|Exception):", x)][:3]
    return {"module": name, "exit": code, "ran": int(ran[-1]) if ran else 0, "skipped": int(skipped[-1]) if skipped else 0, "bad": bad,
            "why": [x[:300] for x in why], "seconds": round(time.time() - began, 1)}


def stop_tree(pid):
    import psutil
    try:
        root = psutil.Process(pid)
        for p in root.children(recursive=True) + [root]:
            try:
                p.kill()
            except psutil.NoSuchProcess:
                pass
    except psutil.NoSuchProcess:
        pass


def memory():
    """MB held by everything this run has started."""
    import psutil
    total = 0
    for p in psutil.Process().children(recursive=True):
        try:
            total += p.memory_info().rss
        except psutil.NoSuchProcess:
            pass
    return total // (1 << 20)


def ceiling():
    f = pathlib.Path(__file__).resolve().parent / "CAP"
    if f.is_file():
        mb, until = f.read_text("utf-8").split()
        if time.strftime("%H:%M") < until:
            return int(mb)
    return 9000


def processors():
    import psutil
    return len(psutil.Process().cpu_affinity())


def jobs_now(jobs):
    f = pathlib.Path(__file__).resolve().parent / "JOBS"
    try:
        return int(f.read_text("utf-8").strip())
    except (OSError, ValueError):
        return jobs


def load(path):
    path = pathlib.Path(path)
    rows = [json.loads(x) for x in path.read_text("utf-8").splitlines() if x.strip()] if path.is_file() else []
    return {x["module"]: x for x in rows}


def failing(rows):
    out = set()
    for m, x in rows.items():
        if x["exit"] == 0 or (x["exit"] == 5 and not x["ran"]):  # 5: unittest found no test in the module (pytest-style: run-pytest.py)
            continue
        out |= {(m, b) for b in x["bad"]} or {(m, "module did not finish: exit %s" % x["exit"])}
    return out


def totals(rows):
    return "%d modules, %d tests, %d failing tests in %d modules, %d skipped" % (
        len(rows), sum(x["ran"] for x in rows.values()), len(failing(rows)), len({m for m, _ in failing(rows)}),
        sum(x["skipped"] for x in rows.values()))


def building():
    import psutil
    for p in psutil.process_iter(["name", "cmdline"]):
        name = (p.info["name"] or "").lower()
        if name == "testhost.exe" or (name == "dotnet.exe" and {"build", "test"} & set(p.info["cmdline"] or [])):
            return True
    return False


def main():
    if sys.argv[1] == "compare":
        a, b = load(sys.argv[2]), load(sys.argv[3])
        if len(sys.argv) > 4:
            only = set(pathlib.Path(sys.argv[4]).read_text("utf-8").split())
            missing = sorted(only - (set(a) & set(b)))
            a, b = {m: x for m, x in a.items() if m in only}, {m: x for m, x in b.items() if m in only}
            print("listed: %d modules, not run on both sides: %d %s" % (len(only), len(missing), missing[:5]))
        print("before: " + totals(a))
        print("after:  " + totals(b))
        for label, rows in (("only before", failing(a) - failing(b)), ("only after", failing(b) - failing(a))):
            print("%s: %d" % (label, len(rows)))
            for m, t in sorted(rows):
                print("  %s | %s" % (m, t))
        return
    copy, result = pathlib.Path(sys.argv[2]).resolve(), pathlib.Path(sys.argv[3]).resolve()
    jobs = int(sys.argv[4]) if len(sys.argv) > 4 else 3
    done = load(result)
    names = [p.name for p in sorted((copy / "tools/tests").glob("test_*.py")) if p.name not in done]
    if len(sys.argv) > 5:
        only = set(pathlib.Path(sys.argv[5]).read_text("utf-8").split())
        names = [n for n in names if n in only]
    print("%s %d modules to run, %d already in %s" % (time.strftime("%T"), len(names), len(done), result.name), flush=True)
    stop = pathlib.Path(__file__).resolve().parent / "STOP"
    with concurrent.futures.ThreadPoolExecutor(jobs) as pool:
        todo, ahead, i = list(names), {}, 0
        looked, cores, again, peak = 0, 0, set(), 0
        while todo or ahead:
            if time.time() - looked > 30:
                now = processors()
                if now != cores:
                    print("%s on %d processors" % (time.strftime("%T"), now), flush=True)
                looked, cores = time.time(), now
            used, cap = memory(), ceiling()
            peak = max(peak, used)
            limit = jobs_now(jobs)
            if building() and limit > 1:
                limit //= 2
            running = [n for n in ahead.values() if n not in again]
            if used > cap and len(ahead) - len(again & set(ahead.values())) > 1:
                youngest = [n for n in ahead.values() if n not in again][-1]
                again.add(youngest)
                stop_tree(STARTED[youngest].pid)
                print("%s %d MB over the ceiling %d: stopped %s, runs again later" % (time.strftime("%T"), used, cap, youngest), flush=True)
            elif len(running) > limit:
                again.add(running[-1])
                stop_tree(STARTED[running[-1]].pid)
                print("%s %d at once allowed: stopped %s, runs again later" % (time.strftime("%T"), limit, running[-1]), flush=True)
            elif todo and len(ahead) < limit and used < cap * 0.6 and not stop.exists():
                name = todo.pop(0)
                ahead[pool.submit(one, copy, name)] = name  # one new module a pass, so that its memory shows before the next
            if not ahead:
                if stop.exists() or not todo:
                    break
                time.sleep(5)
            done_now, _ = concurrent.futures.wait(list(ahead), timeout=2, return_when=concurrent.futures.FIRST_COMPLETED)
            for f in done_now:
                name = ahead.pop(f)
                row = f.result()
                if name in again:
                    again.discard(name)
                    todo.append(name)
                    continue
                i += 1
                with open(result, "a", encoding="utf-8", newline="\n") as h:
                    h.write(json.dumps(row) + "\n")
                if i % 25 == 0 or row["seconds"] > 300:
                    print("%s %d of %d (%s %s s), %d running, peak %d MB" % (time.strftime("%T"), i, len(names), name, row["seconds"], len(ahead), peak), flush=True)
    print("%s %s" % (time.strftime("%T"), totals(load(result))), flush=True)
    print("PYTESTS-END", flush=True)


main()
