#!/usr/bin/env python3
"""Generate the multi-resolution Windows shortcut icon for Glizz Chat."""
from __future__ import annotations

import argparse
from pathlib import Path
from PIL import Image, ImageDraw, ImageFont


def make_icon(size: int) -> Image.Image:
    image = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    pixels = image.load()
    stops = [(184, 166, 255), (116, 145, 244), (109, 207, 221)]
    for y in range(size):
        for x in range(size):
            t = max(0.0, min(1.0, (x / max(1, size - 1) * 0.56) + (y / max(1, size - 1) * 0.44)))
            if t < 0.55:
                left, right, local = stops[0], stops[1], t / 0.55
            else:
                left, right, local = stops[1], stops[2], (t - 0.55) / 0.45
            rgb = tuple(round(a + (b - a) * local) for a, b in zip(left, right))
            pixels[x, y] = (*rgb, 255)

    mask = Image.new("L", (size, size), 0)
    ImageDraw.Draw(mask).rounded_rectangle(
        (1, 1, size - 2, size - 2), radius=round(size * 0.25), fill=255
    )
    image.putalpha(mask)

    draw = ImageDraw.Draw(image)
    font = None
    candidates = (
        "C:/Windows/Fonts/seguisb.ttf",
        "C:/Windows/Fonts/arialbd.ttf",
        "/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf",
    )
    for candidate in candidates:
        try:
            font = ImageFont.truetype(candidate, round(size * 0.59))
            break
        except OSError:
            continue
    if font is None:
        font = ImageFont.load_default()
    bounds = draw.textbbox((0, 0), "G", font=font)
    width, height = bounds[2] - bounds[0], bounds[3] - bounds[1]
    position = (
        (size - width) / 2 - bounds[0],
        (size - height) / 2 - bounds[1] - size * 0.015,
    )
    draw.text(position, "G", font=font, fill=(255, 255, 255, 255))
    return image


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--output", type=Path, required=True)
    args = parser.parse_args()
    args.output.parent.mkdir(parents=True, exist_ok=True)
    make_icon(256).save(
        args.output,
        format="ICO",
        sizes=[(16, 16), (24, 24), (32, 32), (48, 48), (64, 64), (128, 128), (256, 256)],
    )
    print(f"Created {args.output}")


if __name__ == "__main__":
    main()