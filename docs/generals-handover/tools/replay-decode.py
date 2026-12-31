#!/usr/bin/env python3
"""replay-decode.py - decode an OpenRA replay's order stream INCLUDING payloads.

Why this exists
---------------
`tools/replay-orders.py` scans for the order-name marker and counts names. That
answers "did the bot produce anything" and nothing more: a promotion purchase and
a rifleman purchase are both one `StartProduction`. Every question left open
after Round 25 needs the payload instead of the count:

  - WHICH buildings a bot placed        -> `PlaceBuilding` TargetString
  - WHICH items a bot queued            -> `StartProduction` TargetString
  - WHETHER a bot bought a promotion    -> a `StartProduction` whose TargetString
                                           is a `*_promotion_*` / `*_upgrade_*` id

This walks the real container and decodes each order the way the engine does, so
the payload strings are read rather than guessed.

Wire format, from the engine source (paths relative to the archive root):

  Container  engine/OpenRA.Game/Network/ReplayConnection.cs:44-56
    repeat { int32 clientId; int32 packetLen; byte[packetLen] packet }
    until clientId == ReplayMetadata.MetaStartMarker (-1),
    which is where the metadata block begins.

  Packet     engine/OpenRA.Game/Network/OrderIO.cs:189-210
    int32 frame, then orders back to back until the packet is consumed.

  Order      engine/OpenRA.Game/Network/Order.cs:95-208
    byte OrderType. 0xFF Fields, 0xFE Handshake, 0x65 SyncHash (13 bytes total),
    0xBF Disconnect (5 bytes total), 0x10 Ack, 0x20 Ping, 0x76 TickScale.
    Fields = string order, int16 flags, then only the fields the flags name:
      Subject 0x80 uint32; Target 0x01 (see TargetType); TargetString 0x04 string;
      ExtraActors 0x02 int32 count + count*uint32; ExtraLocation 0x10 int32;
      ExtraData 0x20 uint32; Grouped 0x100 int32 count + count*uint32.
    Queued 0x08 and TargetIsCell 0x40 carry no bytes of their own; TargetIsCell
    changes how a Terrain target is read.

  Strings are .NET BinaryReader strings: a 7-bit-encoded-int length, then UTF-8.

CAVEAT ON ATTRIBUTION. The clientId in the container is the client that SENT the
packet, and a map-defined bot is run by the host, so every bot's orders arrive
under the host's id. This tool therefore does not claim to say WHICH bot issued
an order. It reports the subject actor id, which separates producers from each
other within a match, and it reports the lobby `SyncInfo` yaml verbatim under
--lobby so the slot/faction table can be read directly.

Cross-check: --verify re-runs `replay-orders.py`'s marker scan over the same file
and reports any order name whose count differs between the two methods. They are
independent implementations, so agreement is real evidence that both are right.

Usage:
  py tools/replay-decode.py                                  # newest replay
  py tools/replay-decode.py path/to/file.orarep
  py tools/replay-decode.py --orders StartProduction,PlaceBuilding
  py tools/replay-decode.py --json <out>/replay-decode.json
  py tools/replay-decode.py --lobby                          # dump the SyncInfo yaml
  py tools/replay-decode.py --verify                         # agree with replay-orders.py?
"""

from __future__ import annotations

import argparse
import collections
import io
import json
import os
import pathlib
import struct
import sys

REPLAY_DIR = pathlib.Path(os.environ.get("APPDATA", "")) / "OpenRA" / "Replays"

META_START_MARKER = -1

ORDER_FIELDS = 0xFF
ORDER_HANDSHAKE = 0xFE
ORDER_SYNCHASH = 0x65
ORDER_DISCONNECT = 0xBF
ORDER_ACK = 0x10
ORDER_PING = 0x20
ORDER_TICKSCALE = 0x76

F_TARGET = 0x01
F_EXTRA_ACTORS = 0x02
F_TARGET_STRING = 0x04
F_QUEUED = 0x08
F_EXTRA_LOCATION = 0x10
F_EXTRA_DATA = 0x20
F_TARGET_IS_CELL = 0x40
F_SUBJECT = 0x80
F_GROUPED = 0x100


class Reader:
    """A BinaryReader over bytes, with .NET's string and 7-bit-int encodings."""

    def __init__(self, data: bytes, pos: int = 0):
        self.data = data
        self.pos = pos

    def eof(self) -> bool:
        return self.pos >= len(self.data)

    def take(self, n: int) -> bytes:
        if self.pos + n > len(self.data):
            raise EOFError(f"want {n} bytes at {self.pos}, have {len(self.data) - self.pos}")
        b = self.data[self.pos:self.pos + n]
        self.pos += n
        return b

    def u8(self) -> int:
        return self.take(1)[0]

    def i16(self) -> int:
        return struct.unpack("<h", self.take(2))[0]

    def i32(self) -> int:
        return struct.unpack("<i", self.take(4))[0]

    def u32(self) -> int:
        return struct.unpack("<I", self.take(4))[0]

    def leb(self) -> int:
        """.NET BinaryWriter.Write7BitEncodedInt, little-endian base 128."""
        value = 0
        shift = 0
        while True:
            b = self.u8()
            value |= (b & 0x7F) << shift
            if not b & 0x80:
                return value
            shift += 7
            if shift > 35:
                raise ValueError("7-bit encoded int too long")

    def string(self) -> str:
        return self.take(self.leb()).decode("utf-8", errors="replace")


def decode_order(r: Reader) -> dict | None:
    """Decode one order. Returns None at a type this format does not carry."""
    kind = r.u8()

    if kind == ORDER_FIELDS:
        name = r.string()
        flags = r.i16() & 0xFFFF
        out = {"order": name}

        if flags & F_SUBJECT:
            out["subject"] = r.u32()

        if flags & F_TARGET:
            target_type = r.u8()
            if target_type == 1:            # Actor
                out["target_actor"] = r.u32()
                r.i32()                     # generation
            elif target_type == 3:          # FrozenActor
                r.u32()
                r.u32()
            elif target_type == 2:          # Terrain
                if flags & F_TARGET_IS_CELL:
                    out["target_cell"] = r.i32()
                    r.u8()                  # subcell
                else:
                    out["target_pos"] = (r.i32(), r.i32(), r.i32())
                    count = r.i16()
                    if count != -1:
                        for _ in range(count):
                            r.i32(); r.i32(); r.i32()
            # target_type 0 (Invalid) carries nothing.

        if flags & F_TARGET_STRING:
            out["target_string"] = r.string()

        if flags & F_QUEUED:
            out["queued"] = True

        if flags & F_EXTRA_ACTORS:
            for _ in range(r.i32()):
                r.u32()

        if flags & F_EXTRA_LOCATION:
            out["extra_location"] = r.i32()

        if flags & F_EXTRA_DATA:
            out["extra_data"] = r.u32()

        if flags & F_GROUPED:
            for _ in range(r.i32()):
                r.u32()

        return out

    if kind == ORDER_HANDSHAKE:
        name = r.string()
        return {"order": name, "target_string": r.string(), "handshake": True}

    if kind == ORDER_SYNCHASH:
        r.take(12)                          # 13 bytes total including the type
        return None

    if kind == ORDER_DISCONNECT:
        r.take(4)                           # 5 bytes total
        return None

    if kind in (ORDER_ACK, ORDER_PING, ORDER_TICKSCALE):
        # Not written into replays by the engine; if one appears, stop this packet
        # rather than misread the rest of it.
        raise ValueError(f"unexpected order type 0x{kind:02x} in a replay")

    raise ValueError(f"unknown order type 0x{kind:02x}")


def decode(path: pathlib.Path):
    data = path.read_bytes()
    r = Reader(data)
    orders = []          # (frame, client, decoded)
    packets = 0
    truncated = []

    while not r.eof():
        if r.pos + 8 > len(data):
            break
        client = r.i32()
        if client == META_START_MARKER:
            break
        length = r.i32()
        if length < 0 or r.pos + length > len(data):
            truncated.append(f"packet at {r.pos} claims {length} bytes")
            break
        packet = r.take(length)
        packets += 1

        if len(packet) < 4:
            continue
        pr = Reader(packet)
        frame = pr.i32()
        while not pr.eof():
            try:
                o = decode_order(pr)
            except (EOFError, ValueError) as exc:
                truncated.append(f"frame {frame}, client {client}: {exc}")
                break
            if o is not None:
                orders.append((frame, client, o))

    return {
        "replay": path.name,
        "path": str(path),
        "bytes": len(data),
        "packets": packets,
        "orders": orders,
        "problems": truncated,
    }


def marker_scan_counts(path: pathlib.Path) -> collections.Counter:
    """Re-run replay-orders.py's independent marker scan, for --verify."""
    sys.path.insert(0, str(pathlib.Path(__file__).resolve().parent))
    import importlib.util
    spec = importlib.util.spec_from_file_location(
        "replay_orders", pathlib.Path(__file__).resolve().parent / "replay-orders.py")
    mod = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(mod)
    _, hits = mod.scan(path)
    return collections.Counter(n for n, _ in hits)


def main() -> int:
    ap = argparse.ArgumentParser(
        description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("replay", nargs="?", type=pathlib.Path)
    ap.add_argument("--orders", help="comma-separated order names to list in full")
    ap.add_argument("--json", type=pathlib.Path)
    ap.add_argument("--lobby", action="store_true", help="dump the SyncInfo lobby yaml")
    ap.add_argument("--verify", action="store_true",
                    help="cross-check counts against replay-orders.py's marker scan")
    args = ap.parse_args()

    path = args.replay
    if path is None:
        candidates = sorted(REPLAY_DIR.rglob("*.orarep"),
                            key=lambda p: p.stat().st_mtime, reverse=True)
        if not candidates:
            print(f"no replays under {REPLAY_DIR}", file=sys.stderr)
            return 1
        path = candidates[0]

    result = decode(path)
    orders = result["orders"]
    counts = collections.Counter(o["order"] for _, _, o in orders)
    last_frame = max((f for f, _, _ in orders), default=0)

    print(f"{path.name}  ({result['bytes']:,} bytes, {result['packets']:,} packets, "
          f"{len(orders):,} orders, last frame {last_frame:,})\n")

    if result["problems"]:
        print(f"decode problems ({len(result['problems'])}):")
        for p in result["problems"][:10]:
            print(f"  {p}")
        print()

    print("order counts")
    for n, c in sorted(counts.items(), key=lambda kv: -kv[1]):
        print(f"  {c:6}x  {n}")

    # The payload questions this tool exists for.
    payload_orders = ("StartProduction", "PlaceBuilding", "PlacePlug", "LineBuild")
    produced = collections.Counter()
    placed = collections.Counter()
    for _, _, o in orders:
        ts = o.get("target_string")
        if ts is None:
            continue
        if o["order"] == "StartProduction":
            produced[ts] += o.get("extra_data", 1) or 1
        elif o["order"] in ("PlaceBuilding", "PlacePlug", "LineBuild"):
            placed[ts] += 1

    print(f"\nitems queued via StartProduction  ({len(produced)} distinct, "
          f"{sum(produced.values())} total)")
    if not produced:
        print("  none")
    for n, c in sorted(produced.items(), key=lambda kv: (-kv[1], kv[0])):
        print(f"  {c:6}x  {n}")

    print(f"\nbuildings placed  ({len(placed)} distinct, {sum(placed.values())} total)")
    if not placed:
        print("  none")
    for n, c in sorted(placed.items(), key=lambda kv: (-kv[1], kv[0])):
        print(f"  {c:6}x  {n}")

    if args.orders:
        wanted = {s.strip() for s in args.orders.split(",") if s.strip()}
        print(f"\nfull detail for {', '.join(sorted(wanted))}")
        for frame, client, o in orders:
            if o["order"] in wanted:
                extra = {k: v for k, v in o.items() if k != "order"}
                print(f"  frame {frame:7}  client {client:3}  {o['order']}  {extra}")

    if args.lobby:
        for _, _, o in orders:
            if o["order"] == "SyncInfo" and o.get("target_string"):
                print("\nlobby SyncInfo")
                print(o["target_string"])
                break
        else:
            print("\nno SyncInfo order found")

    if args.verify:
        scan_counts = marker_scan_counts(path)
        names = set(counts) | set(scan_counts)
        disagreements = [(n, counts.get(n, 0), scan_counts.get(n, 0))
                         for n in sorted(names) if counts.get(n, 0) != scan_counts.get(n, 0)]
        print(f"\nverify against replay-orders.py marker scan: "
              f"{len(names) - len(disagreements)}/{len(names)} names agree")
        for n, a, b in disagreements:
            print(f"  {n}: decode {a}, scan {b}")

    if args.json:
        args.json.parent.mkdir(parents=True, exist_ok=True)
        args.json.write_text(json.dumps({
            "replay": result["replay"],
            "bytes": result["bytes"],
            "packets": result["packets"],
            "orders": len(orders),
            "last_frame": last_frame,
            "counts": dict(counts),
            "produced": dict(produced),
            "placed": dict(placed),
            "problems": result["problems"],
        }, indent=2), encoding="utf-8")
        print(f"\nwrote {args.json}")

    return 0


if __name__ == "__main__":
    raise SystemExit(main())
