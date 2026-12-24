"""Wrap an MGFX v10/11 Vulkan effect into an uncompressed XNB (EffectReader)."""
import struct, sys

reader = "Microsoft.Xna.Framework.Content.EffectReader, MonoGame.Framework, Version=3.8.3.1, Culture=neutral, PublicKeyToken=null"

def write_7bit(value):
    out = bytearray()
    while True:
        b = value & 0x7F
        value >>= 7
        if value:
            out.append(b | 0x80)
        else:
            out.append(b)
            return bytes(out)

def wrap(mgfx):
    if mgfx[:4] != b"MGFX":
        raise SystemExit("not an MGFX payload")
    rs = reader.encode("utf-8")
    payload = bytearray()
    payload += write_7bit(1)
    payload += write_7bit(len(rs)) + rs
    payload += struct.pack("<i", 0)
    payload += write_7bit(0)
    payload += write_7bit(1)
    payload += struct.pack("<i", len(mgfx))
    payload += mgfx
    total = 10 + len(payload)
    header = b"XNBw" + bytes([5, 0x01]) + struct.pack("<i", total)
    return bytes(header) + bytes(payload)

if __name__ == "__main__":
    src, dst = sys.argv[1], sys.argv[2]
    data = open(src, "rb").read()
    out = wrap(data)
    open(dst, "wb").write(out)
    print(f"{src} ({len(data)} B) -> {dst} ({len(out)} B)")
