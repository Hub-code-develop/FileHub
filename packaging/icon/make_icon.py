#!/usr/bin/env python3
"""Renders the FileHub .app icon set.

The icon is not final yet, so this script draws a neutral placeholder: a squircle with the
app's blue/teal gradient and a white folder silhouette. Drop a 1024x1024 PNG named
AppIcon-1024.png next to this script and re-run to use real artwork instead — the .icns is
generated the same way either way.

Usage: python3 make_icon.py [output-directory]
Requires Pillow and macOS's iconutil.
"""
import os
import subprocess
import sys

from PIL import Image, ImageDraw

SIZE = 1024
HERE = os.path.dirname(os.path.abspath(__file__))
ARTWORK = os.path.join(HERE, "AppIcon-1024.png")

# macOS Big Sur and later place icon content on an 824/1024 grid inside the canvas.
INSET = 100
RADIUS = 185
TOP = (58, 112, 222)
BOTTOM = (30, 168, 178)


def gradient(size: int) -> Image.Image:
    image = Image.new("RGB", (1, size))
    draw = ImageDraw.Draw(image)
    for y in range(size):
        t = y / max(size - 1, 1)
        draw.point((0, y), fill=tuple(round(TOP[i] + (BOTTOM[i] - TOP[i]) * t) for i in range(3)))
    return image.resize((size, size))


def placeholder() -> Image.Image:
    canvas = Image.new("RGBA", (SIZE, SIZE), (0, 0, 0, 0))

    mask = Image.new("L", (SIZE, SIZE), 0)
    ImageDraw.Draw(mask).rounded_rectangle(
        [INSET, INSET, SIZE - INSET, SIZE - INSET], radius=RADIUS, fill=255
    )
    canvas.paste(gradient(SIZE), (0, 0), mask)

    draw = ImageDraw.Draw(canvas)

    # Folder: a back plate with a tab, a soft fold line, then the front plate slightly wider and
    # lower. The step at the top-left plus the fold is what makes the silhouette read as a folder
    # rather than a blank card, including at 16 px.
    draw.rounded_rectangle([250, 320, 790, 720], radius=52, fill=(255, 255, 255, 255))
    draw.rounded_rectangle([250, 286, 512, 380], radius=40, fill=(255, 255, 255, 255))
    draw.rounded_rectangle([248, 366, 792, 392], radius=12, fill=(40, 60, 120, 46))
    draw.rounded_rectangle([226, 384, 796, 744], radius=54, fill=(255, 255, 255, 255))

    # A thin accent line inside the plate keeps the icon from looking like a blank sheet.
    draw.rounded_rectangle([330, 560, 640, 596], radius=18, fill=(58, 112, 222, 90))
    draw.rounded_rectangle([330, 628, 566, 664], radius=18, fill=(58, 112, 222, 60))
    return canvas


def main() -> int:
    output = sys.argv[1] if len(sys.argv) > 1 else HERE
    os.makedirs(output, exist_ok=True)

    if os.path.exists(ARTWORK):
        base = Image.open(ARTWORK).convert("RGBA").resize((SIZE, SIZE), Image.LANCZOS)
    else:
        base = placeholder()

    iconset = os.path.join(output, "AppIcon.iconset")
    os.makedirs(iconset, exist_ok=True)

    # The sizes iconutil requires, as (file suffix, pixel size) pairs.
    variants = [
        ("icon_16x16.png", 16), ("icon_16x16@2x.png", 32),
        ("icon_32x32.png", 32), ("icon_32x32@2x.png", 64),
        ("icon_128x128.png", 128), ("icon_128x128@2x.png", 256),
        ("icon_256x256.png", 256), ("icon_256x256@2x.png", 512),
        ("icon_512x512.png", 512), ("icon_512x512@2x.png", 1024),
    ]
    for name, pixels in variants:
        base.resize((pixels, pixels), Image.LANCZOS).save(os.path.join(iconset, name))

    icns = os.path.join(output, "AppIcon.icns")
    subprocess.run(["iconutil", "-c", "icns", iconset, "-o", icns], check=True)
    print(icns)
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
