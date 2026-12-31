#!/usr/bin/env python3
"""replay-orders.py - count the orders in an OpenRA replay, so a bot match can be judged.

Why this exists
---------------
There is no other reliable record of what a bot did. CA's `AIUtils.BotDebug`
writes to the INGAME NOTIFICATION STREAM, not to debug.log, so `Debug.BotDebug=true`
produces no file evidence at all; and `--replay-metadata` records only
client-backed players, so map-defined bots are invisible there. The order stream
inside the `.orarep` is the only thing that says what happened.

Orders are serialised as a marker byte `0xff`, a single length byte, then the
order name in ASCII (`ff 0a AttackMove`). Scanning for that shape is exact enough
to count orders by name and to separate real orders from the lobby yaml, the
handshake and the sync blocks that share the file.

Two things it is careful about:
- A SUPPORT POWER order carries the power's `OrderName`, so the powers a bot
  actually fired appear here by name. Anything not in the engine's own order
  vocabulary is reported as a support power / custom order rather than dropped.
- Frame numbers are printed for the custom orders as a sanity signal, read from a
  fixed offset before the marker. Treat them as indicative, not exact; the counts
  and names are the evidence.

Reading the length byte rather than scraping printable runs also fixes a
miscount. `strings`-style extraction reports `AttackMove` and `AttackMoveA` as two
different orders, because the byte after a 10-character `AttackMove` is `0x41`,
the first byte of the order's payload, and it happens to be printable.

Usage:
  py tools/replay-orders.py                       # newest replay
  py tools/replay-orders.py path/to/file.orarep
  py tools/replay-orders.py --all                 # every order name, not just a summary
  py tools/replay-orders.py --json out.json
"""

from __future__ import annotations

import argparse
import collections
import json
import os
import pathlib
import re
import struct
import sys

REPLAY_DIR = pathlib.Path(os.environ.get("APPDATA", "")) / "OpenRA" / "Replays"

# Orders the engine issues for ordinary play. Anything else with the same wire
# shape is a mod-defined order, which for our purposes means a support power.
ENGINE_ORDERS = {
    "AttackMove", "AttackMoveA", "AssaultMove", "Move", "Stop", "Guard", "Scatter",
    "Attack", "ForceAttack", "Enter", "EnterTransport", "Deliver", "Harvest",
    "ReturnToBase", "Repair", "RepairBuilding", "Sell", "PowerDown", "PlaceBuilding",
    "LineBuild", "PlacePlug", "StartProduction", "PauseProduction", "CancelProduction",
    "SetRallyPoint", "SetUnitStance", "DeployTransform", "Unload", "Chat", "TeamChat",
    "HandshakeResponse", "SyncInfo", "CreateGroup", "SelectGroup", "Disconnected",
    "PauseGame", "SaveGame", "Surrender", "DevEnableTech", "SetStance", "GrantUpgrade",
    "BeginMinefield", "PlaceBeacon", "Land", "ReturnToBaseCA", "Nudge", "Demolish",
    "Capture", "Infiltrate", "C4", "SetBaseBuilder", "Wait", "TakeOff",
    # Protocol and lobby traffic, not gameplay. Listed so they stop crowding the
    # custom-order section, which exists to make support powers easy to spot.
    "SyncConnectionQuality", "SyncLobbyClients", "SyncLobbyInfo", "StartGame",
    "Command", "ForceDock", "PauseGame", "Ping", "Pong",
}

ORDER_RE = re.compile(rb"\xff(?P<len>[\x03-\x40])(?P<name>[A-Za-z][A-Za-z0-9_.@]{2,63})")


def scan(path: pathlib.Path):
    data = path.read_bytes()
    hits = []
    for m in ORDER_RE.finditer(data):
        name = m.group("name")[: m.group("len")[0]]
        if len(name) != m.group("len")[0]:
            continue
        # The four bytes eight back from the marker are the frame number the
        # engine wrote for this packet.
        frame = None
        if m.start() >= 8:
            frame = struct.unpack_from("<I", data, m.start() - 8)[0]
            if frame > 10_000_000:
                frame = None
        hits.append((name.decode("ascii"), frame))
    return data, hits


def main() -> int:
    ap = argparse.ArgumentParser(
        description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("replay", nargs="?", type=pathlib.Path)
    ap.add_argument("--all", action="store_true", help="list every order name")
    ap.add_argument("--json", type=pathlib.Path)
    args = ap.parse_args()

    path = args.replay
    if path is None:
        candidates = sorted(REPLAY_DIR.rglob("*.orarep"),
                            key=lambda p: p.stat().st_mtime, reverse=True)
        if not candidates:
            print(f"no replays under {REPLAY_DIR}", file=sys.stderr)
            return 1
        path = candidates[0]

    data, hits = scan(path)
    counts = collections.Counter(n for n, _ in hits)
    engine = {n: c for n, c in counts.items() if n in ENGINE_ORDERS}
    custom = {n: c for n, c in counts.items() if n not in ENGINE_ORDERS}

    print(f"{path.name}  ({len(data):,} bytes, {len(hits)} orders)\n")

    print("engine orders")
    for n, c in sorted(engine.items(), key=lambda kv: -kv[1]):
        print(f"  {c:5}x  {n}")

    print(f"\nsupport power / custom orders  ({len(custom)} distinct)")
    if not custom:
        print("  none")
    for n, c in sorted(custom.items(), key=lambda kv: -kv[1]):
        frames = [f for nm, f in hits if nm == n and f is not None]
        at = f"  frames {', '.join(str(f) for f in frames[:6])}" if frames else ""
        print(f"  {c:5}x  {n}{at}")

    if args.all:
        print("\nall names")
        for n, c in sorted(counts.items()):
            print(f"  {c:5}x  {n}")

    if args.json:
        args.json.parent.mkdir(parents=True, exist_ok=True)
        args.json.write_text(json.dumps({
            "replay": path.name, "bytes": len(data),
            "engine": engine, "custom": custom,
        }, indent=2), encoding="utf-8")
        print(f"\nwrote {args.json}")

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
