"""proc_tree.py: which processes are below one process, and a kill that takes only those.

Returns the noted pids. Nothing outside root's tree is touched. py -I tools/proc_tree.py --selftest starts two hidden `ping` processes, one below a
helper and one apart, kills the helper's tree and prints which ping is left (expect only the one apart)"""
import ctypes
import subprocess
import sys
import time

NW = getattr(subprocess, "CREATE_NO_WINDOW", 0)


class _PE32(ctypes.Structure):
    _fields_ = [("dwSize", ctypes.c_ulong), ("cntUsage", ctypes.c_ulong), ("th32ProcessID", ctypes.c_ulong), ("th32DefaultHeapID", ctypes.c_size_t), ("th32ModuleID", ctypes.c_ulong),
                ("cntThreads", ctypes.c_ulong), ("th32ParentProcessID", ctypes.c_ulong), ("pcPriClassBase", ctypes.c_long), ("dwFlags", ctypes.c_ulong), ("szExeFile", ctypes.c_char * 260)]


def procs():
    k = ctypes.windll.kernel32
    k.CreateToolhelp32Snapshot.restype = ctypes.c_void_p
    h = ctypes.c_void_p(k.CreateToolhelp32Snapshot(2, 0))
    e = _PE32()
    e.dwSize = ctypes.sizeof(_PE32)
    out = []
    ok = k.Process32First(h, ctypes.byref(e))
    while ok:
        out.append((e.th32ProcessID, e.th32ParentProcessID, e.szExeFile.decode("mbcs", "replace").lower()))
        ok = k.Process32Next(h, ctypes.byref(e))
    k.CloseHandle(h)
    return out


def tree_pids(root):
    kids = {}
    for pid, ppid, exe in procs():
        kids.setdefault(ppid, []).append((pid, exe))
    out, todo, seen = [], [int(root)], {int(root)}
    while todo:
        for pid, exe in kids.get(todo.pop(), []):
            if pid not in seen:
                seen.add(pid)
                out.append((pid, exe))
                todo.append(pid)
    return out


def kill_tree(root, names=("blender.exe",)):
    noted = [pid for pid, exe in tree_pids(root) if exe in names]
    subprocess.run(["taskkill", "/T", "/F", "/PID", str(int(root))], capture_output=True, creationflags=NW)
    alive = {pid for pid, _pp, exe in procs() if exe in names}
    for pid in noted:
        if pid in alive:
            subprocess.run(["taskkill", "/F", "/PID", str(pid)], capture_output=True, creationflags=NW)
    return noted


def _selftest():
    apart = subprocess.Popen(["ping", "-n", "40", "127.0.0.1"], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, stdin=subprocess.DEVNULL, creationflags=NW)
    helper = subprocess.Popen([sys.executable, "-I", "-c", "import subprocess,time; subprocess.Popen(['ping','-n','40','127.0.0.1'], stdout=subprocess.DEVNULL, stderr=subprocess.DEVNULL, stdin=subprocess.DEVNULL, creationflags=%d); time.sleep(40)" % NW],
                              stdin=subprocess.DEVNULL, creationflags=NW)
    try:
        time.sleep(3)
        below = tree_pids(helper.pid)
        print("below the helper (pid %d): %s" % (helper.pid, below))
        print("the ping apart: pid %d" % apart.pid)
        noted = kill_tree(helper.pid, names=("ping.exe",))
        time.sleep(1)
        left = sorted(pid for pid, _pp, exe in procs() if exe == "ping.exe" and pid in set(noted) | {apart.pid})
        ok = len(noted) == 1 and left == [apart.pid] and helper.poll() is not None
        print("noted and killed: %s; of the two pings still alive: %s; helper ended: %s" % (noted, left, helper.poll() is not None))
        print("selftest: %s" % ("PASS (only the helper's tree was killed)" if ok else "FAIL"))
        return 0 if ok else 1
    finally:
        for p in (apart, helper):
            if p.poll() is None:
                p.kill()


if __name__ == "__main__":
    sys.exit(_selftest() if "--selftest" in sys.argv else (print(__doc__) or 0))
