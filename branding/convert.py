"""Zox branding conversion - derives WPF-ready assets from the canonical SVGs.

Master assets (NEVER modified):
    branding/favicon.svg    single-letter Zox mark
    branding/wordmark.svg   Zox wordmark

Derived outputs (safe to regenerate):
    branding/zox.ico                                 multi-resolution exe icon
    src/Zox.App/Assets/Branding/ZoxBrand.xaml        StreamGeometry resources
                                                     (runtime-recolorable)

Usage:  python branding/convert.py

Requires only Google Chrome (headless rendering). No Python packages needed.

Format notes (why BMP entries):
  Windows only supports PNG-compressed entries for the 256x256 slot.
  Everything 128px and below MUST be a 32bpp BMP/DIB or Explorer shows a
  blank icon. So: BMP entries for 16..128, PNG for 256.

Every rendered image is pixel-verified (non-transparent content required)
before being packed, so a silent render failure can never produce an
"empty" icon again.
"""

import base64
import re
import struct
import subprocess
import sys
import traceback
import zlib
from pathlib import Path

ROOT = Path(__file__).resolve().parent
APP_BRANDING = ROOT.parent / "src" / "Zox.App" / "Assets" / "Branding"
CHROME_CANDIDATES = [
    Path(r"C:\Program Files\Google\Chrome\Application\chrome.exe"),
    Path(r"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe"),
    Path(r"C:\Program Files\Chromium\Application\chrome.exe"),
]
# BMP/DIB entries below 256, PNG entry for 256 (Vista+ official support)
BMP_SIZES = [16, 32, 48, 64, 128]
PNG_SIZES = [256]


def find_chrome() -> Path:
    for p in CHROME_CANDIDATES:
        if p.exists():
            return p
    sys.exit("Google Chrome not found - needed to rasterize the SVGs.")


def read_svg(svg: Path) -> tuple[float, float, float, float, list[str]]:
    """Return (viewBox x, y, w, h, [path data strings])."""
    text = svg.read_text(encoding="utf-8")
    vb = re.search(r'viewBox="([\d\.\s\-eE+]+)"', text)
    if not vb:
        sys.exit(f"no viewBox in {svg.name}")
    x, y, w, h = (float(v) for v in vb.group(1).split())
    datas = re.findall(r'<path[^>]*?\bd="([^"]+)"', text)
    if not datas:
        sys.exit(f"no <path> data in {svg.name}")
    return x, y, w, h, datas


# ------------------------------------------------------------------ PNG decode
def _paeth(a: int, b: int, c: int) -> int:
    p = a + b - c
    pa, pb, pc = abs(p - a), abs(p - b), abs(p - c)
    if pa <= pb and pa <= pc:
        return a
    if pb <= pc:
        return b
    return c


def decode_png_rgba(data: bytes) -> tuple[int, int, bytes]:
    """Minimal PNG decoder: 8-bit RGB/RGBA, non-interlaced -> (w, h, RGBA bytes)."""
    if data[:8] != b"\x89PNG\r\n\x1a\n":
        raise ValueError("not a PNG")
    pos, idat, meta = 8, bytearray(), None
    while pos + 8 <= len(data):
        length, ctype = struct.unpack(">I4s", data[pos:pos + 8])
        chunk = data[pos + 8:pos + 8 + length]
        if ctype == b"IHDR":
            w, h, depth, color = struct.unpack(">IIBB", chunk[:10])
            if depth != 8 or color not in (2, 6):
                raise ValueError(f"unsupported PNG depth={depth} color={color}")
            meta = (w, h, color)
        elif ctype == b"IDAT":
            idat += chunk
        elif ctype == b"IEND":
            break
        pos += 12 + length
    if meta is None:
        raise ValueError("PNG missing IHDR")
    w, h, color = meta
    bpp = 4 if color == 6 else 3
    raw = zlib.decompress(bytes(idat))
    stride = w * bpp
    out = bytearray(w * h * 4)
    prev = bytearray(stride)
    src = 0
    for y in range(h):
        ftype = raw[src]
        src += 1
        line = bytearray(raw[src:src + stride])
        src += stride
        if ftype == 1:                      # Sub
            for i in range(bpp, stride):
                line[i] = (line[i] + line[i - bpp]) & 0xFF
        elif ftype == 2:                    # Up
            for i in range(stride):
                line[i] = (line[i] + prev[i]) & 0xFF
        elif ftype == 3:                    # Average
            for i in range(stride):
                left = line[i - bpp] if i >= bpp else 0
                line[i] = (line[i] + ((left + prev[i]) >> 1)) & 0xFF
        elif ftype == 4:                    # Paeth
            for i in range(stride):
                left = line[i - bpp] if i >= bpp else 0
                ul = prev[i - bpp] if i >= bpp else 0
                line[i] = (line[i] + _paeth(left, prev[i], ul)) & 0xFF
        elif ftype != 0:
            raise ValueError(f"bad PNG filter {ftype}")
        row_base = y * w * 4
        if bpp == 4:
            for x in range(w):
                s, d = x * 4, row_base + x * 4
                out[d] = line[s]
                out[d + 1] = line[s + 1]
                out[d + 2] = line[s + 2]
                out[d + 3] = line[s + 3]
        else:
            for x in range(w):
                s, d = x * 3, row_base + x * 4
                out[d] = line[s]
                out[d + 1] = line[s + 1]
                out[d + 2] = line[s + 2]
                out[d + 3] = 255
        prev = line
    return w, h, bytes(out)


# ------------------------------------------------------------------ rendering
def render_rgba(chrome: Path, svg: Path, width: int, height: int) -> tuple[int, int, bytes]:
    """Rasterize the SVG via headless Chrome and return verified RGBA pixels.

    The SVG is inlined as a data URI (no file:// fetch -> no load race) and
    --virtual-time-budget makes Chrome paint before shooting. The result is
    pixel-checked: an all-transparent render aborts the build.
    """
    svg_b64 = base64.b64encode(svg.read_bytes()).decode("ascii")
    html = (
        '<html><body style="margin:0;background:transparent">'
        f'<img style="display:block;width:{width}px;height:{height}px" '
        f'src="data:image/svg+xml;base64,{svg_b64}"></body></html>'
    )
    with tempfile_dir() as td:
        html_file = Path(td) / "r.html"
        shot = Path(td) / "r.png"
        html_file.write_text(html, encoding="utf-8")
        subprocess.run(
            [str(chrome), "--headless=new", "--disable-gpu", "--hide-scrollbars",
             "--run-all-compositor-stages-before-draw",
             "--virtual-time-budget=5000",
             "--default-background-color=00000000",
             f"--screenshot={shot}", f"--window-size={width},{height}",
             html_file.as_uri()],
            check=True, capture_output=True, timeout=90,
        )
        if not shot.exists():
            sys.exit(f"Chrome did not produce a screenshot at {width}x{height}")
        w, h, rgba = decode_png_rgba(shot.read_bytes())
        if (w, h) != (width, height):
            sys.exit(f"render {width}x{height}: Chrome returned {w}x{h}")

    visible = sum(1 for i in range(3, len(rgba), 4) if rgba[i] > 8)
    if visible == 0:
        sys.exit(f"render {width}x{height} is EMPTY (all transparent) - aborting")
    return w, h, rgba


class tempfile_dir:
    def __init__(self):
        import tempfile
        self._td = tempfile.TemporaryDirectory()
    def __enter__(self) -> str:
        return self._td.name
    def __exit__(self, *a):
        self._td.cleanup()


# ------------------------------------------------------------------ ICO parts
def rgba_to_dib(w: int, h: int, rgba: bytes) -> bytes:
    """32bpp BMP/DIB entry (BI_RGB, bottom-up BGRA + empty AND mask)."""
    header = struct.pack(
        "<IiiHHIIiiII", 40, w, h * 2, 1, 32, 0,
        w * h * 4, 0, 0, 0, 0)
    xor = bytearray(w * h * 4)
    for y in range(h):                      # bottom-up rows
        src_row = (h - 1 - y) * w * 4
        dst_row = y * w * 4
        for x in range(w):
            s = src_row + x * 4
            d = dst_row + x * 4
            xor[d] = rgba[s + 2]            # B
            xor[d + 1] = rgba[s + 1]        # G
            xor[d + 2] = rgba[s]            # R
            xor[d + 3] = rgba[s + 3]        # A
    mask_row = ((w + 31) // 32) * 4
    and_mask = bytes(mask_row * h)
    return header + bytes(xor) + and_mask


def center_on_square(w: int, h: int, rgba: bytes, size: int) -> tuple[int, int, bytes]:
    """Paste the rendered glyph (w x h) centered on a transparent size x square.
    The glyph's height rounds up 1px past the canvas at small sizes (e.g.
    16/0.894 = 17.9 -> 18), so it's cropped to fit by copying only the rows
    that land inside the canvas - visually lossless at these sizes."""
    if h > size:
        h = size                              # crop overflow rows
    if w > size:
        raise ValueError(f"glyph width {w} exceeds canvas {size}")
    canvas = bytearray(size * size * 4)
    y_off = (size - h) // 2
    x_off = (size - w) // 2
    for y in range(h):
        src = y * w * 4
        dst = ((y + y_off) * size + x_off) * 4
        canvas[dst:dst + w * 4] = rgba[src:src + w * 4]
    return size, size, bytes(canvas)


def build_ico(chrome: Path) -> None:
    svg = ROOT / "favicon.svg"
    _, _, vw, vh, _ = read_svg(svg)
    aspect = vw / vh  # width per unit height (0.894 for the Zox mark)

    entries: list[tuple[int, int, bytes]] = []   # (size, bytesInRes, image)
    for size in BMP_SIZES + PNG_SIZES:
        # render the glyph at natural aspect, then center on a square canvas
        gw = size
        gh = max(1, round(size / aspect))
        w, h, rgba = render_rgba(chrome, svg, gw, gh)
        w, h, rgba = center_on_square(w, h, rgba, size)
        if size in PNG_SIZES:
            png = encode_png_rgba(w, h, rgba)
            entries.append((size, len(png), png))
        else:
            dib = rgba_to_dib(w, h, rgba)
            entries.append((size, len(dib), dib))
        # visible-pixel report
        vis = sum(1 for i in range(3, len(rgba), 4) if rgba[i] > 8)
        print(f"    {size:>3}px rendered - {vis} visible pixels OK")

    header = struct.pack("<HHH", 0, 1, len(entries))
    offset = 6 + 16 * len(entries)
    dir_entries, body = b"", b""
    for size, nbytes, image in entries:
        dim = 0 if size >= 256 else size
        dir_entries += struct.pack(
            "<BBBBHHII", dim, dim, 0, 0, 1, 32, nbytes, offset)
        body += image
        offset += nbytes

    out = ROOT / "zox.ico"
    out.write_bytes(header + dir_entries + body)
    print(f"  wrote {out.relative_to(ROOT.parent)} "
          f"({out.stat().st_size // 1024} KB, {len(entries)} entries)")


def encode_png_rgba(w: int, h: int, rgba: bytes) -> bytes:
    """Minimal PNG encoder (color type 6, filter 0 rows)."""
    def chunk(ctype: bytes, payload: bytes) -> bytes:
        return (struct.pack(">I", len(payload)) + ctype + payload
                + struct.pack(">I", zlib.crc32(ctype + payload) & 0xFFFFFFFF))

    stride = w * 4
    raw = bytearray()
    for y in range(h):
        raw.append(0)                       # filter type None
        raw += rgba[y * stride:(y + 1) * stride]
    ihdr = struct.pack(">IIBBBBB", w, h, 8, 6, 0, 0, 0)
    return (b"\x89PNG\r\n\x1a\n"
            + chunk(b"IHDR", ihdr)
            + chunk(b"IDAT", zlib.compress(bytes(raw), 9))
            + chunk(b"IEND", b""))


# ------------------------------------------------------------------ geometry
def write_geometry_xaml() -> None:
    """SVG path data -> StreamGeometry resources (mini-languages are
    compatible, so `d` strings carry over verbatim). Fill applied at the
    use site for runtime theming."""
    _, _, _, _, fav = read_svg(ROOT / "favicon.svg")
    _, _, _, _, wm = read_svg(ROOT / "wordmark.svg")

    xaml = (
        '<ResourceDictionary\n'
        '    xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"\n'
        '    xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">\n'
        '  <!-- GENERATED from branding/favicon.svg + branding/wordmark.svg.\n'
        '       Do not edit by hand - run branding/convert.py to regenerate. -->\n'
        f'  <StreamGeometry x:Key="ZoxFaviconGeometry">{fav[0]}</StreamGeometry>\n'
        f'  <StreamGeometry x:Key="ZoxWordmarkGeometry">{" ".join(wm)}</StreamGeometry>\n'
        '</ResourceDictionary>\n'
    )
    APP_BRANDING.mkdir(parents=True, exist_ok=True)
    out = APP_BRANDING / "ZoxBrand.xaml"
    out.write_text(xaml, encoding="utf-8", newline="\n")
    print(f"  wrote {out.relative_to(ROOT.parent)}")


def main() -> None:
    chrome = find_chrome()
    print("Zox branding conversion")
    print("geometry -> StreamGeometry XAML:")
    write_geometry_xaml()
    print("favicon -> zox.ico:")
    build_ico(chrome)
    print("done.")


if __name__ == "__main__":
    try:
        main()
    except SystemExit:
        raise
    except Exception:
        print("\nCONVERSION FAILED:")
        traceback.print_exc()
    finally:
        if sys.stdin.isatty() and sys.stdout.isatty():
            try:
                input("\nPress Enter to close...")
            except (EOFError, KeyboardInterrupt):
                pass
