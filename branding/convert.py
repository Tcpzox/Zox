"""Zox branding conversion — derives WPF-ready assets from the canonical SVGs.

Master assets (NEVER modified):
    branding/favicon.svg    single-letter Zox mark
    branding/wordmark.svg   Zox wordmark

Derived outputs (safe to regenerate):
    branding/zox.ico                                 multi-resolution exe icon
    src/Zox.App/Assets/Branding/ZoxBrand.xaml        StreamGeometry resources
                                                     (runtime-recolorable)

Usage:  python branding/convert.py
Requires: Google Chrome (headless SVG rendering). No other dependencies.
"""

import re
import struct
import subprocess
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent
APP_BRANDING = ROOT.parent / "src" / "Zox.App" / "Assets" / "Branding"
CHROME_CANDIDATES = [
    Path(r"C:\Program Files\Google\Chrome\Application\chrome.exe"),
    Path(r"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe"),
]
ICO_SIZES = [16, 32, 48, 64, 128, 256]


def find_chrome() -> Path:
    for p in CHROME_CANDIDATES:
        if p.exists():
            return p
    sys.exit("Google Chrome not found — needed to rasterize the SVGs.")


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


# ---------------------------------------------------------------- geometry
def write_geometry_xaml() -> None:
    """Convert SVG path data to StreamGeometry resources.

    SVG path mini-language == WPF geometry mini-language, so the `d` strings
    carry over verbatim. Fill is applied at the use site -> runtime theming.
    """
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


# ---------------------------------------------------------------- ico
def render_png(chrome: Path, svg: Path, width: int, height: int, out: Path) -> None:
    """Headless Chrome: rasterize an SVG to a transparent PNG at exact size."""
    html = out.with_suffix(".html")
    html.write_text(
        '<html><body style="margin:0;background:transparent">'
        f'<img src="file:///{svg.as_posix()}" style="display:block;'
        f'width:{width}px;height:{height}px"></body></html>',
        encoding="utf-8",
    )
    subprocess.run(
        [str(chrome), "--headless=new", "--disable-gpu", "--hide-scrollbars",
         "--default-background-color=00000000",
         f"--screenshot={out}", f"--window-size={width},{height}",
         html.as_uri()],
        check=True, capture_output=True, timeout=60,
    )
    html.unlink(missing_ok=True)


def png_dimensions(data: bytes) -> tuple[int, int]:
    w, h = struct.unpack(">II", data[16:24])
    return w, h


def build_ico(chrome: Path) -> None:
    """favicon.svg -> zox.ico with PNG-compressed entries.

    PNG entries are the standard modern ICO format (same as browsers emit);
    Windows 10/11 and the WPF shell icon pipeline render them natively.
    The glyph keeps its aspect ratio, centered on a transparent square.
    """
    svg = ROOT / "favicon.svg"
    _, _, vw, vh, _ = read_svg(svg)
    aspect = vw / vh  # width per unit height

    with tempfile.TemporaryDirectory() as td:
        blobs: list[tuple[int, bytes]] = []
        for size in ICO_SIZES:
            full_w = size
            full_h = max(1, round(size / aspect))
            raw = Path(td) / f"{size}.png"
            render_png(chrome, svg, full_w, full_h, raw)

            # center the glyph on a transparent square canvas
            canvas = Path(td) / f"{size}_sq.png"
            html = canvas.with_suffix(".html")
            html.write_text(
                '<html><body style="margin:0;background:transparent">'
                f'<img src="file:///{raw.as_posix()}" style="display:block;'
                f'position:absolute;left:0;top:{(size - full_h) // 2}px"></body></html>',
                encoding="utf-8",
            )
            subprocess.run(
                [str(chrome), "--headless=new", "--disable-gpu", "--hide-scrollbars",
                 "--default-background-color=00000000",
                 f"--screenshot={canvas}", f"--window-size={size},{size}",
                 html.as_uri()],
                check=True, capture_output=True, timeout=60,
            )
            html.unlink(missing_ok=True)

            data = canvas.read_bytes()
            w, h = png_dimensions(data)
            if (w, h) != (size, size):
                sys.exit(f"render {size}: got {w}x{h}, expected {size}x{size}")
            blobs.append((size, data))

        # ICO container: ICONDIR + ICONDIRENTRYs + image blobs
        header = struct.pack("<HHH", 0, 1, len(blobs))
        offset = 6 + 16 * len(blobs)
        entries, body = b"", b""
        for size, data in blobs:
            dim = 0 if size >= 256 else size  # 0 means 256
            entries += struct.pack(
                "<BBBBHHII", dim, dim, 0, 0, 1, 32, len(data), offset)
            body += data
            offset += len(data)

        out = ROOT / "zox.ico"
        out.write_bytes(header + entries + body)
        print(f"  wrote {out.relative_to(ROOT.parent)} "
              f"({out.stat().st_size // 1024} KB, {len(blobs)} sizes)")


def main() -> None:
    chrome = find_chrome()
    print("Zox branding conversion")
    print("geometry -> StreamGeometry XAML:")
    write_geometry_xaml()
    print("favicon -> zox.ico:")
    build_ico(chrome)
    print("done.")


if __name__ == "__main__":
    main()
