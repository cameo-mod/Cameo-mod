"""Play a seeded, headless DEV duel twice, swapping starts. Use a fresh output directory."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import time

from paired_duels import check_series, read_pair, require

ROOT = Path(__file__).resolve().parents[2]
DEV = ROOT / "artifacts" / "dev-bin"
sys.path.insert(0, str(ROOT / "tools" / "ai"))
import run_ai_match_batch as runner


def fingerprints(dev):
    """Use the handoff YAML fingerprint and record executable identity separately."""
    yaml = hashlib.sha256()
    mod = ROOT / "mods" / "cameo"
    for path in sorted(mod.rglob("*.yaml")):
        relative = path.relative_to(mod)
        data = path.read_bytes()
        require((dev / "mods" / "cameo" / relative).read_bytes() == data, f"Stale DEV copy of {relative}")
        yaml.update(relative.as_posix().encode() + b"\0" + data)
    binaries = hashlib.sha256()
    for path in sorted(dev.glob("OpenRA*.dll")):
        binaries.update(path.name.encode() + b"\0" + path.read_bytes())
    return yaml.hexdigest()[:16], binaries.hexdigest()


def run(args):
    out = args.out.resolve()
    require(not out.exists(), f"Output already exists: {out}")
    require(not out.is_relative_to(ROOT), "Choose an output directory outside the checkout")
    require(0 < args.seed <= 2147483647, "Use a positive 32-bit seed")
    require(args.factions[0] != args.factions[1], "Choose different factions")
    for name in [*args.factions, args.bot]:
        require(re.fullmatch(r"[a-zA-Z0-9_-]+", name), f"Invalid faction or bot id: {name}")
    source = args.map.resolve()
    require(source.is_file() and source.suffix == ".oramap", "Choose a two-player .oramap")
    matches = [m for m in runner.build_matchups(args.factions, [args.bot], [args.bot], 2)
               if m["side_a"]["faction"] != m["side_b"]["faction"]]
    require(len(matches) == 2, "Expected two orientations")
    exe = DEV / ("OpenRA.exe" if os.name == "nt" else "OpenRA")
    if not args.dry_run:
        for file in (exe, DEV / "OpenRA.Mods.Cameo.Dev.dll", DEV / "OpenRA.Platforms.Null.dll",
                     DEV / "mods/cameo-dev/mod.yaml"):
            require(file.is_file(), f"Build the DEV target first. Missing {file}")
        rules, binaries = fingerprints(DEV)
    out.mkdir(parents=True)
    variants = out / "variants"
    for m in matches:
        runner.write_variant(source, variants / m["variant"], {"side_a": m["side_a"], "side_b": m["side_b"]}, 1)
        print(m["variant"], args.seed, flush=True)
    if args.dry_run:
        return

    revision = subprocess.check_output(["git", "rev-parse", "HEAD"], cwd=ROOT, text=True).strip()
    setup = dict(cameo_commit=revision, rules_hash=rules, dll_hash=binaries, map=source.name,
                 bot=args.bot, time_limit=1, seed=args.seed)
    (out / "setup.json").write_text(json.dumps(setup), encoding="utf-8")
    os.environ["CAMEO_DEV_SEED"] = str(args.seed)
    for i, m in enumerate(matches, 1):
        require(fingerprints(DEV) == (rules, binaries), "Rules or DLLs changed before launch")
        folder = runner.prepare_match_support(out, variants, m["variant"], i, m["repeat"], 1, "pair")
        logs = folder / "Logs"
        launch = ["Game.Mod=cameo-dev", "Game.Platform=Null", "Sound.Device=none",
                  f"Engine.EngineDir={DEV}", f"Engine.ModSearchPaths={DEV / 'mods'}",
                  f"Engine.SupportDir={folder}", f"Launch.Map={m['variant']}",
                  f"Launch.Benchmark={runner.BENCHMARK_PREFIX}", "Graphics.VSync=False"]
        start = time.monotonic()
        code, output, status = runner.run_match(exe, DEV, launch, 6600, stall_log=logs / "debug.log",
                                                stall_timeout=400)
        row = dict(variant=m["variant"], repeat=m["repeat"], attempt=1, folder=str(folder),
                   status=status, exit_code=code, seconds=int(time.monotonic() - start),
                   crash_logs=[p.name for p in logs.glob("exception-*.log")],
                   records=runner.read_appended_records(logs / runner.MATCH_LOG, 0))
        with (out / "results.jsonl").open("a", encoding="utf-8") as stream:
            stream.write(json.dumps(row) + "\n")
        require(status == "ok" and code == 0 and not row["crash_logs"] and len(row["records"]) == 2,
                f"Game failed in {folder}. {runner.output_tail(output)}")
        require(fingerprints(DEV) == (rules, binaries), "Rules or DLLs changed during play")
    _, results = check_series([read_pair(out)])
    print(results)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--factions", nargs=2, required=True)
    parser.add_argument("--seed", type=int, required=True)
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--map", type=Path, default=runner.DEFAULT_MAP)
    parser.add_argument("--bot", default="hard")
    parser.add_argument("--dry-run", action="store_true", help="Generate map variants only")
    try:
        run(parser.parse_args())
    except (OSError, ValueError) as exc:
        parser.error(str(exc))
