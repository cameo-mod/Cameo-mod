"""Frame, order name and target string of every order in a replay (read only).

Format from engine/OpenRA.Game/Network/ReplayConnection.cs (client int32, length int32, packet; packet = frame int32 + orders)
and Order.cs Deserialize (type byte; 0xFF fields: name, flags, subject, target, targetString, ...).
"""
import io
import struct
import sys


def read_string(r):
    n = shift = 0
    while True:
        b = r.read(1)[0]
        n |= (b & 0x7F) << shift
        if b < 0x80:
            break
        shift += 7
    return r.read(n).decode("utf-8", "replace")


def i32(r):
    return struct.unpack("<i", r.read(4))[0]


def orders_of(r, end):
    while r.tell() < end:
        kind = r.read(1)[0]
        if kind == 0xFE:
            name = read_string(r)
            read_string(r)
            yield name, None, None
            continue
        if kind != 0xFF:
            return
        name = read_string(r)
        flags = struct.unpack("<h", r.read(2))[0]
        subject = None
        if flags & 0x80:
            subject = struct.unpack("<I", r.read(4))[0]
        if flags & 0x01:
            target = r.read(1)[0]
            # OpenRA TargetType: Invalid 0, Actor 1, Terrain 2, FrozenActor 3
            if target == 1:
                r.read(8)
            elif target == 3:
                r.read(8)
            elif target == 2:
                if flags & 0x40:
                    r.read(5)
                else:
                    r.read(12)
                    count = struct.unpack("<h", r.read(2))[0]
                    if count != -1:
                        r.read(12 * count)
        text = read_string(r) if flags & 0x04 else None
        if flags & 0x02:
            r.read(4 * i32(r))
        if flags & 0x10:
            r.read(4)
        if flags & 0x20:
            r.read(4)
        if flags & 0x100:
            r.read(4 * i32(r))
        yield name, subject, text


def read(path):
    data = open(path, "rb").read()
    r = io.BytesIO(data)
    out, last, bad = [], 0, 0
    while r.tell() + 8 <= len(data):
        client = i32(r)
        if client == -1:
            break
        length = i32(r)
        packet = r.read(length)
        if len(packet) < 5:
            continue
        frame = struct.unpack_from("<i", packet)[0]
        last = max(last, frame)
        if packet[4] not in (0xFF, 0xFE):
            continue
        p = io.BytesIO(packet)
        p.read(4)
        try:
            for name, subject, text in orders_of(p, len(packet)):
                out.append((frame, name, subject, text))
        except (IndexError, struct.error):
            bad += 1
    return out, last, bad


if __name__ == "__main__":
    out, last, bad = read(sys.argv[1])
    print(f"orders {len(out)} last_frame {last} unreadable_packets {bad}")
    for frame, name, subject, text in out:
        if name in ("StartProduction", "PlaceBuilding"):
            print(frame, name, subject, text)
