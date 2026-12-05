"""Writes DinoPet.ico (PNG-in-ICO, 16-256 px) from the dino sprite. No dependencies."""
import struct, zlib, sys
ROWS = [
 "........................","........................","............ooooooo.....","...........ogggggggo....",
 "..........ogggggggggo...",".........sogggggwkggo...","........ssogggggwkgggo..",".........sogggggggggggo.",
 "........ssoggggppgggggo.",".........sogggggggggmgo.","........ssogggggggoooo..",".........soggggggo......",
 "..o.....sogggllgggo.....","..oo...soggglllgggoo....","..ogo.soggggllllggggo...","..oggooggggglllgggdo....",
 "...odggggggglllggggo....","....oddgggggglllgggo....","......oddggggggggggo....",".......oddggggggggo.....",
 "........oggo..oggo......","........oggo..oggo......",".......ooooo.ooooo......","........................"]
PAL = {'o':0x1B3A1F,'g':0x6CC24A,'d':0x3F8F35,'l':0xD7F0A0,'w':0xFFFFFF,'k':0x151515,'p':0xFF9FB0,'s':0xFFB43B,'m':0x7A2E2E}
BG1, BG2 = (0x1E,0x2A,0x4A), (0x3B,0x2A,0x5C)

def png(size):
    unit = size / 32.0
    raw = bytearray()
    r = size * 0.06; rad = (size - 2*r) * 0.22
    for y in range(size):
        raw.append(0)
        for x in range(size):
            # rounded-square gradient background
            inside = r <= x < size - r and r <= y < size - r
            if inside:
                cx = min(max(x, r + rad), size - r - rad); cy = min(max(y, r + rad), size - r - rad)
                inside = (x - cx) ** 2 + (y - cy) ** 2 <= rad * rad
            px = (0, 0, 0, 0)
            if inside:
                t = (x + y) / (2.0 * size)
                px = tuple(int(BG1[i] + (BG2[i] - BG1[i]) * t) for i in range(3)) + (255,)
            gx, gy = int(x / unit) - 4, int(y / unit) - 3
            if 0 <= gx < 24 and 0 <= gy < 24 and ROWS[gy][gx] in PAL:
                v = PAL[ROWS[gy][gx]]; px = ((v >> 16) & 255, (v >> 8) & 255, v & 255, 255)
            raw += bytes(px)
    def chunk(t, d): return struct.pack(">I", len(d)) + t + d + struct.pack(">I", zlib.crc32(t + d) & 0xffffffff)
    return b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", struct.pack(">IIBBBBB", size, size, 8, 6, 0, 0, 0)) + \
           chunk(b"IDAT", zlib.compress(bytes(raw), 9)) + chunk(b"IEND", b"")

sizes = [16, 24, 32, 48, 64, 128, 256]
imgs = [png(s) for s in sizes]
out = struct.pack("<HHH", 0, 1, len(sizes))
off = 6 + 16 * len(sizes)
for s, d in zip(sizes, imgs):
    out += struct.pack("<BBBBHHII", s % 256, s % 256, 0, 0, 1, 32, len(d), off); off += len(d)
out += b"".join(imgs)
open(sys.argv[1] if len(sys.argv) > 1 else "DinoPet.ico", "wb").write(out)
