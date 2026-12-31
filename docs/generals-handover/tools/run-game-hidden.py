#!/usr/bin/env python3
"""Start the game (or any program) on a HIDDEN DESKTOP, so that no window ever appears on the visible one. Windows only.

`CreateDesktopW` makes a desktop that is never shown and takes no input. The program is started with that desktop, so every window it opens belongs to it. The
game still renders, ticks, and writes replays, logs and in-game screenshots.

    py run-game-hidden.py --seconds 60 --cwd <engine dir> -- <exe> <args...>      run, close after 60 s (graceful close, then kill after --grace)
    py run-game-hidden.py --until-exit --seconds 120 ...                          wait for the program to exit by itself, kill after the limit
    py run-game-hidden.py --check | --self-test

It prints one line `RESULT {json}`: pid, exit_code, exited_early, seconds, hidden_windows, visible_windows (must be 0). Exit code 0, 2 when the program could not
be started, 3 when a visible window of it was seen. Environment: ALSOFT_DRIVERS=null is always set (no sound). Set CAMEO_ENGINE to the engine folder for --check.
With RGH_CAP_FROM_LOADED=1 and RGH_HARD_LIMIT=<s>, --seconds counts from the moment the world has loaded (read from RGH_PERF_LOG).
"""
from __future__ import annotations

import argparse
import ctypes
import ctypes.wintypes as wt
import json
import os
import subprocess
import sys
import time

if os.name != "nt":
    sys.exit("run-game-hidden.py is Windows only")

user32 = ctypes.WinDLL("user32", use_last_error=True)
kernel32 = ctypes.WinDLL("kernel32", use_last_error=True)

GENERIC_ALL = 0x10000000
CREATE_UNICODE_ENVIRONMENT = 0x00000400
WAIT_OBJECT_0 = 0
WM_CLOSE = 0x0010
STILL_ACTIVE = 259
SILENT_ENV = {"ALSOFT_DRIVERS": "null"}
ENGINE = os.environ.get("CAMEO_ENGINE", r"<repo>\engine")


class STARTUPINFOW(ctypes.Structure):
    _fields_ = [("cb", wt.DWORD), ("lpReserved", wt.LPWSTR), ("lpDesktop", wt.LPWSTR), ("lpTitle", wt.LPWSTR), ("dwX", wt.DWORD), ("dwY", wt.DWORD),
                ("dwXSize", wt.DWORD), ("dwYSize", wt.DWORD), ("dwXCountChars", wt.DWORD), ("dwYCountChars", wt.DWORD), ("dwFillAttribute", wt.DWORD),
                ("dwFlags", wt.DWORD), ("wShowWindow", wt.WORD), ("cbReserved2", wt.WORD), ("lpReserved2", ctypes.c_void_p), ("hStdInput", wt.HANDLE),
                ("hStdOutput", wt.HANDLE), ("hStdError", wt.HANDLE)]


class PROCESS_INFORMATION(ctypes.Structure):
    _fields_ = [("hProcess", wt.HANDLE), ("hThread", wt.HANDLE), ("dwProcessId", wt.DWORD), ("dwThreadId", wt.DWORD)]


user32.CreateDesktopW.argtypes = [wt.LPCWSTR, wt.LPCWSTR, ctypes.c_void_p, wt.DWORD, wt.DWORD, ctypes.c_void_p]
user32.CreateDesktopW.restype = wt.HANDLE
user32.CloseDesktop.argtypes = [wt.HANDLE]
user32.CloseDesktop.restype = wt.BOOL
WNDENUMPROC = ctypes.WINFUNCTYPE(wt.BOOL, wt.HWND, wt.LPARAM)
user32.EnumDesktopWindows.argtypes = [wt.HANDLE, WNDENUMPROC, wt.LPARAM]
user32.EnumDesktopWindows.restype = wt.BOOL
user32.EnumWindows.argtypes = [WNDENUMPROC, wt.LPARAM]
user32.EnumWindows.restype = wt.BOOL
user32.GetWindowThreadProcessId.argtypes = [wt.HWND, ctypes.POINTER(wt.DWORD)]
user32.GetWindowThreadProcessId.restype = wt.DWORD
user32.PostMessageW.argtypes = [wt.HWND, wt.UINT, wt.WPARAM, wt.LPARAM]
user32.PostMessageW.restype = wt.BOOL
kernel32.CreateProcessW.argtypes = [wt.LPCWSTR, wt.LPWSTR, ctypes.c_void_p, ctypes.c_void_p, wt.BOOL, wt.DWORD, ctypes.c_void_p, wt.LPCWSTR,
                                    ctypes.POINTER(STARTUPINFOW), ctypes.POINTER(PROCESS_INFORMATION)]
kernel32.CreateProcessW.restype = wt.BOOL
kernel32.WaitForSingleObject.argtypes = [wt.HANDLE, wt.DWORD]
kernel32.WaitForSingleObject.restype = wt.DWORD
kernel32.GetExitCodeProcess.argtypes = [wt.HANDLE, ctypes.POINTER(wt.DWORD)]
kernel32.GetExitCodeProcess.restype = wt.BOOL
kernel32.TerminateProcess.argtypes = [wt.HANDLE, wt.UINT]
kernel32.TerminateProcess.restype = wt.BOOL
kernel32.CloseHandle.argtypes = [wt.HANDLE]
kernel32.CloseHandle.restype = wt.BOOL


def _windows_of(pid: int, hdesk=None) -> list:
    """Window handles owned by pid on the given desktop, or on the visible desktop of this process when hdesk is None."""
    found = []

    def cb(hwnd, _lp):
        p = wt.DWORD(0)
        user32.GetWindowThreadProcessId(hwnd, ctypes.byref(p))
        if p.value == pid:
            found.append(hwnd)
        return True

    fn = WNDENUMPROC(cb)
    if hdesk is None:
        user32.EnumWindows(fn, 0)
    else:
        user32.EnumDesktopWindows(hdesk, fn, 0)
    return found


def _quote(a: str) -> str:
    return subprocess.list2cmdline([a])


def run_hidden(cmd, cwd=None, seconds=60.0, until_exit=False, grace=8.0, env=None, desktop_name=None) -> dict:
    """Run cmd (a list) on a hidden desktop. Returns the result dict described in the module docstring."""
    if os.path.basename(str(cmd[0])).lower() == "openra.exe":
        alive = "\n".join(p for p in process_lines() if p.lower().startswith('"openra.exe"'))
        _flt = os.environ.get("OPENRA_TREE_FILTER", "")
        if _flt and "openra.exe" in alive.lower():
            _n = subprocess.run(["powershell.exe", "-NoProfile", "-Command", "@(Get-CimInstance Win32_Process -Filter \"Name='OpenRA.exe'\" | Where-Object { $_.CommandLine -like '*%s*' }).Count" % _flt.replace("'", "''")],
                                capture_output=True, text=True, creationflags=subprocess.CREATE_NO_WINDOW).stdout.strip()
            alive = alive if _n not in ("", "0") else ""
        if "openra.exe" in alive.lower():
            return {"started": False, "error": "another OpenRA.exe is already running (the one-game rule): " + " ".join(alive.split())[:120]}
    name = desktop_name or "CameoHidden%d" % os.getpid()
    hdesk = user32.CreateDesktopW(name, None, None, 0, GENERIC_ALL, None)
    if not hdesk:
        return {"started": False, "error": "CreateDesktopW failed: %d" % ctypes.get_last_error()}
    si = STARTUPINFOW()
    si.cb = ctypes.sizeof(si)
    si.lpDesktop = "WinSta0\\" + name
    pi = PROCESS_INFORMATION()
    # the game starts with its audio on a silent backend: OpenAL Soft reads ALSOFT_DRIVERS, and "null" plays nothing while the sound code still runs
    merged = dict(os.environ)
    merged.update(SILENT_ENV)
    # support dir (fresh settings.yaml, no Sound.Device, no logs where the gates read them): both boot gate runs and the match gate failed. The profile is taken from APPDATA.
    _ad = (merged.get("APPDATA") or "").rstrip("\\/")
    if os.path.basename(_ad) == "Roaming":
        merged["USERPROFILE"] = os.path.dirname(os.path.dirname(_ad))
    if env:
        merged.update(env)
    envblock = ctypes.create_unicode_buffer("\0".join("%s=%s" % kv for kv in merged.items()) + "\0\0")
    cmdline = ctypes.create_unicode_buffer(" ".join(_quote(a) for a in cmd))
    ok = kernel32.CreateProcessW(None, cmdline, None, None, False, CREATE_UNICODE_ENVIRONMENT, envblock, cwd, ctypes.byref(si), ctypes.byref(pi))
    if not ok:
        err = ctypes.get_last_error()
        user32.CloseDesktop(hdesk)
        return {"started": False, "error": "CreateProcessW failed: %d" % err}
    pid = pi.dwProcessId
    t0 = time.time()
    _hard = float(os.environ.get("RGH_HARD_LIMIT", "0") or 0)
    _from_loaded = os.environ.get("RGH_CAP_FROM_LOADED") == "1" and _hard > 0
    _perf = os.environ.get("RGH_PERF_LOG") or os.path.join(os.environ.get("APPDATA", ""), "OpenRA", "Logs", "perf.log")
    _t_loaded = None
    _next_poll = 0.0

    visible = 0
    hidden_max = 0
    closed_by_us = False
    exited = False
    try:
        while True:
            visible = max(visible, len(_windows_of(pid)))
            hidden_max = max(hidden_max, len(_windows_of(pid, hdesk)))
            if kernel32.WaitForSingleObject(pi.hProcess, 300) == WAIT_OBJECT_0:
                exited = True
                break
            _now = time.time()
            if _from_loaded and _t_loaded is None and _now >= _next_poll:
                _next_poll = _now + 2.0
                try:
                    if os.path.getmtime(_perf) >= t0 - 1:
                        with open(_perf, encoding="utf-8", errors="replace") as fh:
                            if "MusicPlaylist.PostWorldLoaded" in fh.read():
                                _t_loaded = _now
                except OSError:
                    pass
            if _from_loaded:
                if (_t_loaded is not None and _now - _t_loaded >= seconds) or _now - t0 >= _hard:
                    break
            elif _now - t0 >= seconds:
                break
        if not exited:
            closed_by_us = True
            for hwnd in _windows_of(pid, hdesk):
                user32.PostMessageW(hwnd, WM_CLOSE, 0, 0)
            end = time.time() + grace
            while time.time() < end:
                visible = max(visible, len(_windows_of(pid)))
                if kernel32.WaitForSingleObject(pi.hProcess, 200) == WAIT_OBJECT_0:
                    exited = True
                    break
            if not exited:
                kernel32.TerminateProcess(pi.hProcess, 1)
                kernel32.WaitForSingleObject(pi.hProcess, 5000)
        code = wt.DWORD(0)
        kernel32.GetExitCodeProcess(pi.hProcess, ctypes.byref(code))
        res = {"started": True, "pid": pid, "exit_code": (None if closed_by_us else code.value), "closed_by_us": closed_by_us,
               "exited_early": (not closed_by_us) and (time.time() - t0 < seconds) and not until_exit,
               "seconds": round(time.time() - t0, 1), "hidden_windows": hidden_max, "visible_windows": visible,
               "world_loaded_after": (round(_t_loaded - t0, 1) if _t_loaded else None), "cap_from_loaded": _from_loaded}
        return res
    finally:
        kernel32.CloseHandle(pi.hProcess)
        kernel32.CloseHandle(pi.hThread)
        user32.CloseDesktop(hdesk)


def process_lines():
    """'"name","pid"' of every running process, through psutil: tasklist can hang for minutes"""
    import psutil
    return ['"%s","%d"' % (p.info["name"] or "", p.info["pid"]) for p in psutil.process_iter(["name", "pid"])]


def game_processes():
    return [l for l in (x.lower() for x in process_lines()) if "openra" in l or "cameomod" in l]


def check() -> int:
    ok = True
    h = user32.CreateDesktopW("CameoHiddenCheck%d" % os.getpid(), None, None, 0, GENERIC_ALL, None)
    print("hidden desktop can be created: %s" % ("yes" if h else "NO (error %d)" % ctypes.get_last_error()))
    if h:
        user32.CloseDesktop(h)
    else:
        ok = False
    exe = os.path.join(ENGINE, "bin", "OpenRA.exe")
    print("engine present: %s" % ("yes" if os.path.exists(exe) else "NO " + exe))
    ok = ok and os.path.exists(exe)
    g = game_processes()
    print("game processes running: %d" % len(g))
    return 0 if ok else 1


def self_test() -> int:
    winver = os.path.join(os.environ.get("SystemRoot", r"C:\Windows"), "System32", "winver.exe")
    r = run_hidden([winver], seconds=4.0, until_exit=False, grace=3.0)
    print("self-test result: " + json.dumps(r))
    good = r.get("started") and r["hidden_windows"] >= 1 and r["visible_windows"] == 0
    print("self-test: %s (winver opened %s window(s) on the hidden desktop and %s on the visible one)" % ("OK" if good else "FAILED", r.get("hidden_windows"), r.get("visible_windows")))
    return 0 if good else 1


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--check", action="store_true")
    ap.add_argument("--self-test", action="store_true")
    ap.add_argument("--seconds", type=float, default=60.0)
    ap.add_argument("--until-exit", action="store_true", help="the game is expected to end by itself; --seconds is the limit")
    ap.add_argument("--grace", type=float, default=8.0)
    ap.add_argument("--cwd", default=None)
    ap.add_argument("--env", action="append", default=[], help="KEY=VALUE added to the environment")
    ap.add_argument("--result", default=None, help="also write the RESULT json to this file")
    ap.add_argument("cmd", nargs=argparse.REMAINDER)
    a = ap.parse_args()
    if a.check:
        return check()
    if a.self_test:
        return self_test()
    cmd = a.cmd[1:] if a.cmd and a.cmd[0] == "--" else a.cmd
    if not cmd:
        ap.error("no command (put it after --)")
    env = dict(kv.split("=", 1) for kv in a.env) or None
    r = run_hidden(cmd, cwd=a.cwd, seconds=a.seconds, until_exit=a.until_exit, grace=a.grace, env=env)
    line = "RESULT " + json.dumps(r)
    print(line)
    if a.result:
        open(a.result, "w", encoding="utf-8").write(json.dumps(r))
    if not r.get("started"):
        return 2
    return 3 if r["visible_windows"] else 0


if __name__ == "__main__":
    sys.exit(main())
