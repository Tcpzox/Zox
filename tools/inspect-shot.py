#!/usr/bin/env python3
"""Measure a captured Zox window without looking at it.

Reads a PNG (pure stdlib - no PIL, no numpy on this machine) and reports the
things that have actually gone wrong in this codebase before:

  * did the skin background load, or is the window a handful of flat colours
  * is the violet accent present at all
  * where are the card edges, and do the fills match DESIGN.md
  * is there text-sized detail at all, or did a template silently render nothing

    pwsh -NoProfile -File tools/capture-window.ps1
    python tools/inspect-shot.py reference/shots/*.png
    python tools/inspect-shot.py shot.png --map        # ASCII luminance map
    python tools/inspect-shot.py shot.png --rect 20,300,600,60

Why not just open the image: "has anyone actually looked at this screen"
is the open question in PHASES.md, and eyeballing a screenshot is exactly the
step that keeps getting skipped or done from memory. This prints numbers.
"""

import argparse
import collections
import sys
import zlib


# --------------------------------------------------------------------- decode

def read_png(path):
    """Return (width, height, pixels) where pixels is a flat bytearray of RGBA."""
    data = open(path, "rb").read()
    if data[:8] != b"\x89PNG\r\n\x1a\n":
        raise ValueError("not a PNG: %s" % path)

    pos = 8
    width = height = depth = ctype = None
    idat = bytearray()
    palette = None
    trns = None

    while pos < len(data):
        length = int.from_bytes(data[pos:pos + 4], "big")
        ctag = data[pos + 4:pos + 8]
        body = data[pos + 8:pos + 8 + length]
        pos += 12 + length                       # 4 len + 4 tag + body + 4 crc

        if ctag == b"IHDR":
            width = int.from_bytes(body[0:4], "big")
            height = int.from_bytes(body[4:8], "big")
            depth = body[8]
            ctype = body[9]
            if body[12] != 0:
                raise ValueError("interlaced PNG not supported")
        elif ctag == b"PLTE":
            palette = body
        elif ctag == b"tRNS":
            trns = body
        elif ctag == b"IDAT":
            idat += body
        elif ctag == b"IEND":
            break

    if depth != 8:
        raise ValueError("only 8-bit PNGs supported (this one is %d-bit)" % depth)

    channels = {0: 1, 2: 3, 3: 1, 4: 2, 6: 4}[ctype]
    raw = zlib.decompress(bytes(idat))
    stride = width * channels

    # undo the per-scanline filters (PNG spec 9.2)
    out = bytearray(width * height * 4)
    prev = bytearray(stride)
    src = 0
    for y in range(height):
        f = raw[src]
        src += 1
        line = bytearray(raw[src:src + stride])
        src += stride
        if f == 1:                              # Sub
            for i in range(channels, stride):
                line[i] = (line[i] + line[i - channels]) & 0xFF
        elif f == 2:                            # Up
            for i in range(stride):
                line[i] = (line[i] + prev[i]) & 0xFF
        elif f == 3:                            # Average
            for i in range(stride):
                a = line[i - channels] if i >= channels else 0
                line[i] = (line[i] + ((a + prev[i]) >> 1)) & 0xFF
        elif f == 4:                            # Paeth
            for i in range(stride):
                a = line[i - channels] if i >= channels else 0
                b = prev[i]
                c = prev[i - channels] if i >= channels else 0
                p = a + b - c
                pa, pb, pc = abs(p - a), abs(p - b), abs(p - c)
                pr = a if (pa <= pb and pa <= pc) else (b if pb <= pc else c)
                line[i] = (line[i] + pr) & 0xFF
        elif f != 0:
            raise ValueError("bad filter %d on row %d" % (f, y))

        # expand to RGBA
        base = y * width * 4
        for x in range(width):
            s = x * channels
            d = base + x * 4
            if ctype == 6:
                out[d:d + 4] = line[s:s + 4]
            elif ctype == 2:
                out[d:d + 3] = line[s:s + 3]
                out[d + 3] = 255
            elif ctype == 0:
                v = line[s]
                out[d:d + 4] = bytes((v, v, v, 255))
            elif ctype == 4:
                v = line[s]
                out[d:d + 4] = bytes((v, v, v, line[s + 1]))
            else:                                # palette
                idx = line[s]
                out[d:d + 3] = palette[idx * 3:idx * 3 + 3]
                out[d + 3] = trns[idx] if trns and idx < len(trns) else 255
        prev = line

    return width, height, out


# ----------------------------------------------------------------------- utils

def px(pix, w, x, y):
    i = (y * w + x) * 4
    return pix[i], pix[i + 1], pix[i + 2], pix[i + 3]


def luma(r, g, b):
    return 0.2126 * r + 0.7152 * g + 0.0722 * b


def srgb(c):
    """WPF renders into an sRGB surface; the bytes are already sRGB-encoded."""
    return c


def hexs(r, g, b):
    return "#%02X%02X%02X" % (r, g, b)


def rel_lum(r, g, b):
    def ch(v):
        v /= 255.0
        return v / 12.92 if v <= 0.04045 else ((v + 0.055) / 1.055) ** 2.4
    return 0.2126 * ch(r) + 0.7152 * ch(g) + 0.0722 * ch(b)


def contrast(a, b):
    la, lb = rel_lum(*a), rel_lum(*b)
    hi, lo = max(la, lb), min(la, lb)
    return (hi + 0.05) / (lo + 0.05)


# --------------------------------------------------------------------- reports

def report(path):
    w, h, pix = read_png(path)
    n = w * h
    print("=" * 68)
    print("%s" % path)
    print("  %dx%d  (%d px)" % (w, h, n))

    # ---- palette: the single most diagnostic number on this screen
    exact = collections.Counter()
    quant = collections.Counter()
    for i in range(0, n * 4, 4):
        r, g, b = pix[i], pix[i + 1], pix[i + 2]
        exact[(r, g, b)] += 1
        quant[(r >> 3, g >> 3, b >> 3)] += 1

    print("\n  distinct exact colours : %d" % len(exact))
    print("  distinct quantised     : %d  (5-bit/channel buckets)" % len(quant))

    if len(quant) > 400:
        print("  -> a photographic or gradient background IS present")
    elif len(quant) > 150:
        print("  -> smooth large-scale variation: a scrimmed background image")
    elif len(quant) > 60:
        print("  -> some gradient/texture, but no full image")
    else:
        print("  -> FLAT: no background artwork rendered")

    print("\n  top 10 exact colours:")
    for (r, g, b), c in exact.most_common(10):
        print("    %-9s %5.1f%%" % (hexs(r, g, b), 100.0 * c / n))

    # ---- accent presence. DESIGN.md: violet #6C5CE7, icon #9C8CFF
    violet = sum(c for (r, g, b), c in exact.items()
                 if b > 120 and b - r > 25 and b - g > 55)
    print("\n  violet-family pixels   : %d (%.2f%%)" % (violet, 100.0 * violet / n))
    if violet == 0:
        print("  -> NO VIOLET ANYWHERE: the accent did not resolve")
    elif violet / n < 0.002:
        print("  -> violet is present but nearly invisible")

    # ---- the accent should be a violet HUE, not just any blue-ish pixel.
    # Report the MOST COMMON colour near each spec value: min() here reports
    # the rarest match and reads as "the accent is missing" when the accent
    # is in fact rendering in bulk.
    if violet:
        for target, want in (("#6C5CE7 accent", (0x6C, 0x5C, 0xE7)),
                             ("#9C8CFF icon", (0x9C, 0x8C, 0xFF))):
            near = [(c, rgb) for rgb, c in exact.items()
                    if abs(rgb[0] - want[0]) < 26 and abs(rgb[1] - want[1]) < 26
                    and abs(rgb[2] - want[2]) < 26]
            if near:
                c, rgb = max(near)
                exact_hit = [k for k in exact if k == want]
                print("    %-16s most common near: %s (%d px); exact %s hits: %d"
                      % (target, hexs(*rgb), c, target.split()[0],
                         exact[want] if want in exact else 0))

    # ---- luminance range: catches "everything is the same grey"
    lums = [luma(pix[i], pix[i + 1], pix[i + 2]) for i in range(0, n * 4, 4)]
    print("\n  luma  min %.1f  max %.1f  mean %.1f"
          % (min(lums), max(lums), sum(lums) / len(lums)))

    # ---- edge energy per band: which horizontal strips have any structure
    print("\n  horizontal structure (fraction of pixels differing from their")
    print("  left neighbour, per 40px band - text and borders show up here):")
    for y0 in range(0, h, 40):
        y1 = min(y0 + 40, h)
        diff = 0
        cnt = 0
        for y in range(y0, y1):
            for x in range(1, w):
                i = (y * w + x) * 4
                j = (y * w + x - 1) * 4
                if (abs(pix[i] - pix[j]) + abs(pix[i + 1] - pix[j + 1])
                        + abs(pix[i + 2] - pix[j + 2])) > 12:
                    diff += 1
                cnt += 1
        pct = 100.0 * diff / max(cnt, 1)
        bar = "#" * int(pct / 1.2)
        print("    y %3d-%3d  %5.2f%%  %s" % (y0, y1, pct, bar))
    return w, h, pix


def ascii_map(w, h, pix, cols=78, rows=44):
    print("\n  ASCII luma map (%dx%d buckets):" % (cols, rows))
    ramp = " .:-=+*#%@"
    for ry in range(rows):
        line = []
        for rx in range(cols):
            x0, x1 = rx * w // cols, max(rx * w // cols + 1, (rx + 1) * w // cols)
            y0, y1 = ry * h // rows, max(ry * h // rows + 1, (ry + 1) * h // rows)
            tot = 0.0
            cnt = 0
            for y in range(y0, y1, max(1, (y1 - y0) // 3)):
                for x in range(x0, x1, max(1, (x1 - x0) // 3)):
                    r, g, b, _ = px(pix, w, x, y)
                    tot += luma(r, g, b)
                    cnt += 1
            v = tot / max(cnt, 1) / 255.0
            line.append(ramp[min(len(ramp) - 1, int(v * len(ramp)))])
        print("    |" + "".join(line) + "|")


def sample(w, h, pix, rect):
    x, y, cw, chh = rect
    print("\n  samples in rect (%d,%d %dx%d):" % (x, y, cw, chh))
    for yy in range(y, min(y + chh, h), max(1, chh // 4)):
        row = []
        for xx in range(x, min(x + cw, w), max(1, cw // 6)):
            r, g, b, _ = px(pix, w, xx, yy)
            row.append("%s" % hexs(r, g, b))
        print("    y%-4d %s" % (yy, "  ".join(row)))


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("paths", nargs="+")
    ap.add_argument("--map", action="store_true", help="ASCII luma map")
    ap.add_argument("--rect", help="x,y,w,h to sample")
    args = ap.parse_args()

    for p in args.paths:
        w, h, pix = report(p)
        if args.map:
            ascii_map(w, h, pix)
        if args.rect:
            x, y, cw, ch = [int(v) for v in args.rect.split(",")]
            sample(w, h, pix, (x, y, cw, ch))
        print()


if __name__ == "__main__":
    sys.exit(main())
