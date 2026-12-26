#!/usr/bin/env python3
"""
Clean-room MIT generator for the CtrlShiftEsc layered 3-band waveform card icon.
Generates:
  - assets/icons/app-icon.svg
  - src/CtrlShiftEsc.App/Assets/CtrlShiftEsc.ico (16, 24, 32, 48, 64, 128, 256)
  - src/CtrlShiftEsc.App/Assets/CtrlShiftEsc.icns (macOS iconset via iconutil when on macOS)
"""

from __future__ import annotations

import math
import shutil
import subprocess
import tempfile
from pathlib import Path
from PIL import Image, ImageDraw

REPO_ROOT = Path(__file__).resolve().parent.parent
ICO_PATH = REPO_ROOT / "src" / "CtrlShiftEsc.App" / "Assets" / "CtrlShiftEsc.ico"
ICNS_PATH = REPO_ROOT / "src" / "CtrlShiftEsc.App" / "Assets" / "CtrlShiftEsc.icns"
SVG_PATH = REPO_ROOT / "assets" / "icons" / "app-icon.svg"


def eval_cubic(p0: tuple[float, float], p1: tuple[float, float], p2: tuple[float, float], p3: tuple[float, float], steps: int = 32) -> list[tuple[float, float]]:
    pts: list[tuple[float, float]] = []
    for i in range(1, steps + 1):
        t = i / steps
        mt = 1.0 - t
        x = mt**3 * p0[0] + 3 * mt**2 * t * p1[0] + 3 * mt * t**2 * p2[0] + t**3 * p3[0]
        y = mt**3 * p0[1] + 3 * mt**2 * t * p1[1] + 3 * mt * t**2 * p2[1] + t**3 * p3[1]
        pts.append((x, y))
    return pts


def build_wave_polygon(curves: list[tuple[tuple[float, float], tuple[float, float], tuple[float, float], tuple[float, float]]], start_pt: tuple[float, float], lead_pt: tuple[float, float], right_y: float, w: float, h: float) -> list[tuple[float, float]]:
    pts = [(0.0, start_pt[1]), lead_pt]
    cur = lead_pt
    for p1, p2, p3 in curves:
        pts.extend(eval_cubic(cur, p1, p2, p3, steps=40))
        cur = p3
    pts.append((32.0, right_y))
    pts.append((32.0, 24.0))
    pts.append((0.0, 24.0))
    return [(x / 32.0 * w, y / 24.0 * h) for x, y in pts]


def render_card(card_w: int, card_h: int, corner_radius_frac: float = 0.055) -> Image.Image:
    """Renders the 4:3 layered 3-band blue waveform card at high resolution (4x supersampled)."""
    ss = 4
    w = card_w * ss
    h = card_h * ss

    # 1. Top cobalt blue band (#0766B7 -> #065EAD)
    base = Image.new("RGBA", (w, h), (0, 0, 0, 0))
    grad_top = Image.new("RGBA", (1, h))
    for y in range(h):
        t = y / max(1, h - 1)
        r = int(round(7 * (1 - t) + 5 * t))
        g = int(round(104 * (1 - t) + 92 * t))
        b = int(round(186 * (1 - t) + 174 * t))
        grad_top.putpixel((0, y), (r, g, b, 255))
    base = grad_top.resize((w, h), Image.Resampling.BILINEAR)

    # 2. Middle cyan-blue wave band (#23A9E8 -> #1797DF)
    mid_poly = build_wave_polygon(
        start_pt=(0.0, 10.2),
        lead_pt=(3.8, 10.2),
        curves=[
            ((5.0, 10.2), (6.0, 4.2), (8.2, 4.2)),
            ((10.4, 4.2), (13.8, 12.0), (16.5, 12.0)),
            ((19.0, 12.0), (19.8, 4.2), (22.0, 4.2)),
            ((24.2, 4.2), (25.0, 8.2), (26.5, 8.2)),
        ],
        right_y=8.2,
        w=w,
        h=h,
    )
    mid_mask = Image.new("L", (w, h), 0)
    ImageDraw.Draw(mid_mask).polygon(mid_poly, fill=255)
    mid_grad = Image.new("RGBA", (1, h))
    for y in range(h):
        t = y / max(1, h - 1)
        r = int(round(36 * (1 - t) + 22 * t))
        g = int(round(172 * (1 - t) + 148 * t))
        b = int(round(234 * (1 - t) + 224 * t))
        mid_grad.putpixel((0, y), (r, g, b, 255))
    mid_img = mid_grad.resize((w, h), Image.Resampling.BILINEAR)
    base.paste(mid_img, (0, 0), mid_mask)

    # 3. Bottom ice-sky blue wave band (#B3E6FF -> #7ED2FF)
    bot_poly = build_wave_polygon(
        start_pt=(0.0, 16.2),
        lead_pt=(4.4, 16.2),
        curves=[
            ((5.8, 16.2), (6.4, 9.8), (8.3, 9.8)),
            ((10.2, 9.8), (13.8, 18.0), (16.5, 18.0)),
            ((19.0, 18.0), (19.8, 9.6), (22.0, 9.6)),
            ((24.2, 9.6), (25.0, 14.2), (26.5, 14.2)),
        ],
        right_y=14.2,
        w=w,
        h=h,
    )
    bot_mask = Image.new("L", (w, h), 0)
    ImageDraw.Draw(bot_mask).polygon(bot_poly, fill=255)
    bot_grad = Image.new("RGBA", (1, h))
    for y in range(h):
        t = max(0.0, min(1.0, (y / max(1, h - 1) - 0.35) / 0.65))
        r = int(round(182 * (1 - t) + 126 * t))
        g = int(round(232 * (1 - t) + 210 * t))
        b = int(round(255 * (1 - t) + 255 * t))
        bot_grad.putpixel((0, y), (r, g, b, 255))
    bot_img = bot_grad.resize((w, h), Image.Resampling.BILINEAR)
    base.paste(bot_img, (0, 0), bot_mask)

    # Rounded card clip mask
    radius = max(2, int(round(w * corner_radius_frac)))
    clip = Image.new("L", (w, h), 0)
    ImageDraw.Draw(clip).rounded_rectangle([0, 0, w - 1, h - 1], radius=radius, fill=255)
    base.putalpha(clip)

    return base.resize((card_w, card_h), Image.Resampling.LANCZOS)


def render_square_icon(size: int, margin_frac: float = 0.0) -> Image.Image:
    """Centers the 4:3 card on a transparent square canvas (for .ico and .icns)."""
    canvas = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    usable = max(8, int(round(size * (1.0 - 2.0 * margin_frac))))
    card_w = usable
    card_h = max(6, int(round(usable * 23.0 / 32.0)))
    card = render_card(card_w, card_h, corner_radius_frac=0.065 if size >= 32 else 0.08)
    x = (size - card_w) // 2
    y = (size - card_h) // 2
    canvas.paste(card, (x, y), card)
    return canvas


def write_svg() -> None:
    SVG_PATH.parent.mkdir(parents=True, exist_ok=True)
    svg = """<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 32 24" width="32" height="24">
  <defs>
    <clipPath id="card-clip">
      <rect x="0" y="0" width="32" height="24" rx="1.8" ry="1.8" />
    </clipPath>
    <linearGradient id="top-band" x1="0" y1="0" x2="0" y2="1">
      <stop offset="0%" stop-color="#0768BA" />
      <stop offset="100%" stop-color="#055CAE" />
    </linearGradient>
    <linearGradient id="mid-band" x1="0" y1="0" x2="0" y2="1">
      <stop offset="0%" stop-color="#24ACEA" />
      <stop offset="100%" stop-color="#1694E0" />
    </linearGradient>
    <linearGradient id="bot-band" x1="0" y1="0.35" x2="0" y2="1">
      <stop offset="0%" stop-color="#B6E8FF" />
      <stop offset="100%" stop-color="#7ED2FF" />
    </linearGradient>
  </defs>
  <g clip-path="url(#card-clip)">
    <rect x="0" y="0" width="32" height="24" fill="url(#top-band)" />
    <path d="M 0,10.2 L 3.8,10.2 C 5.0,10.2 6.0,4.2 8.2,4.2 C 10.4,4.2 13.8,12.0 16.5,12.0 C 19.0,12.0 19.8,4.2 22.0,4.2 C 24.2,4.2 25.0,8.2 26.5,8.2 L 32,8.2 L 32,24 L 0,24 Z" fill="url(#mid-band)" />
    <path d="M 0,16.2 L 4.4,16.2 C 5.8,16.2 6.4,9.8 8.3,9.8 C 10.2,9.8 13.8,18.0 16.5,18.0 C 19.0,18.0 19.8,9.6 22.0,9.6 C 24.2,9.6 25.0,14.2 26.5,14.2 L 32,14.2 L 32,24 L 0,24 Z" fill="url(#bot-band)" />
  </g>
</svg>
"""
    SVG_PATH.write_text(svg, encoding="utf-8")


def main() -> None:
    write_svg()

    # 1. Windows multi-resolution .ico (0% margin for crisp 16..256 taskbar & titlebar rendering)
    ICO_PATH.parent.mkdir(parents=True, exist_ok=True)
    ico_sizes = [16, 24, 32, 48, 64, 128, 256]
    images = [render_square_icon(s, margin_frac=0.0) for s in ico_sizes]
    images[-1].save(
        ICO_PATH,
        format="ICO",
        sizes=[(s, s) for s in ico_sizes],
        append_images=images[:-1],
    )
    print(f"Wrote {ICO_PATH} ({ICO_PATH.stat().st_size} bytes)")

    # 2. macOS .icns (using iconutil when available)
    if shutil.which("iconutil"):
        with tempfile.TemporaryDirectory() as tmp:
            iconset = Path(tmp) / "CtrlShiftEsc.iconset"
            iconset.mkdir()
            specs = [
                ("icon_16x16.png", 16),
                ("icon_16x16@2x.png", 32),
                ("icon_32x32.png", 32),
                ("icon_32x32@2x.png", 64),
                ("icon_128x128.png", 128),
                ("icon_128x128@2x.png", 256),
                ("icon_256x256.png", 256),
                ("icon_256x256@2x.png", 512),
                ("icon_512x512.png", 512),
                ("icon_512x512@2x.png", 1024),
            ]
            for name, sz in specs:
                # 6% breathing margin inside macOS icon grid for visual balance in Dock
                render_square_icon(sz, margin_frac=0.06).save(iconset / name)
            subprocess.run(["iconutil", "-c", "icns", str(iconset), "-o", str(ICNS_PATH)], check=True)
            print(f"Wrote {ICNS_PATH} ({ICNS_PATH.stat().st_size} bytes)")

    print(f"Wrote {SVG_PATH}")


if __name__ == "__main__":
    main()
