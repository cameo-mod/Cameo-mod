"""make-flat-map.py <map.bin> <width> <height>: the flat, empty ground of a scripted test map (tileset RA_TEMPERAT, all clear, no resources)."""
import struct
import sys


def render_bin(w, h):
    out = bytearray()
    out += struct.pack("<BHHIII", 2, w, h, 17, 0, 17 + 3 * w * h)
    for _x in range(w):
        for _y in range(h):
            out += struct.pack("<HB", 255, 0)  # template 255 = Clear, index 0
    out += b"\x00\x00" * (w * h)  # resources: none
    return bytes(out)


if __name__ == "__main__":
    with open(sys.argv[1], "wb") as f:
        f.write(render_bin(int(sys.argv[2]), int(sys.argv[3])))
