#!/usr/bin/env python3
from __future__ import annotations

import math
import subprocess
from pathlib import Path

from PIL import Image, ImageDraw, ImageFilter, ImageFont


ROOT = Path(__file__).resolve().parent.parent
RESOURCES = ROOT / "Resources"
ICONSET = RESOURCES / "AppIcon.iconset"
MASTER = RESOURCES / "AppIcon-1024.png"


def lerp(a: float, b: float, t: float) -> int:
    return int(round(a + (b - a) * t))


def gradient(size: int) -> Image.Image:
    image = Image.new("RGBA", (size, size))
    pixels = image.load()
    left = (255, 173, 72)
    right = (255, 53, 91)
    for y in range(size):
        for x in range(size):
            t = max(0.0, min(1.0, (x * 0.62 + y * 0.38) / (size - 1)))
            pixels[x, y] = (lerp(left[0], right[0], t), lerp(left[1], right[1], t), lerp(left[2], right[2], t), 255)
    return image


def rounded_mask(size: int, box: tuple[int, int, int, int], radius: int) -> Image.Image:
    mask = Image.new("L", (size, size), 0)
    ImageDraw.Draw(mask).rounded_rectangle(box, radius=radius, fill=255)
    return mask


def rotate_point(x: int, y: int, center: tuple[int, int], degrees: float) -> tuple[int, int]:
    cx, cy = center
    theta = math.radians(degrees)
    dx, dy = x - cx, y - cy
    return (int(round(cx + dx * math.cos(theta) - dy * math.sin(theta))),
            int(round(cy + dx * math.sin(theta) + dy * math.cos(theta))))


def draw_spark(draw: ImageDraw.ImageDraw, cx: int, cy: int, radius: int, color: tuple[int, int, int, int]) -> None:
    points = []
    for index in range(8):
        angle = -math.pi / 2 + index * math.pi / 4
        r = radius if index % 2 == 0 else radius * 0.24
        points.append((cx + math.cos(angle) * r, cy + math.sin(angle) * r))
    draw.polygon(points, fill=color)


def make_icon() -> Image.Image:
    size = 1024
    canvas = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    body_mask = rounded_mask(size, (58, 58, 966, 966), 218)
    gradient_image = gradient(size)
    canvas.paste(gradient_image, (0, 0), body_mask)

    # Soft inner highlight.
    glow = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    glow_draw = ImageDraw.Draw(glow, "RGBA")
    glow_draw.ellipse((560, -150, 1080, 370), fill=(255, 255, 255, 42))
    glow_draw.ellipse((-240, 580, 310, 1130), fill=(255, 255, 255, 28))
    glow = glow.filter(ImageFilter.GaussianBlur(36))
    glow.putalpha(Image.composite(glow.getchannel("A"), Image.new("L", (size, size), 0), body_mask))
    canvas.alpha_composite(glow)
    draw = ImageDraw.Draw(canvas, "RGBA")

    cream = (255, 247, 231, 255)
    ink = (69, 42, 31, 255)
    orange = (255, 123, 36, 255)

    # Expansion puffs.
    for angle in (-58, -31, -4):
        theta = math.radians(angle)
        x1 = 206 - math.cos(theta) * 66
        y1 = 260 + math.sin(theta) * 66
        x2 = 206 - math.cos(theta) * 122
        y2 = 260 + math.sin(theta) * 122
        draw.line((x1, y1, x2, y2), fill=(255, 247, 231, 220), width=22)
        r = 11
        draw.ellipse((x2 - r, y2 - r, x2 + r, y2 + r), fill=(255, 247, 231, 240))
    for angle in (122, 149, 176):
        theta = math.radians(angle)
        x1 = 818 - math.cos(theta) * 66
        y1 = 760 + math.sin(theta) * 66
        x2 = 818 - math.cos(theta) * 122
        y2 = 760 + math.sin(theta) * 122
        draw.line((x1, y1, x2, y2), fill=(255, 247, 231, 220), width=22)
        r = 11
        draw.ellipse((x2 - r, y2 - r, x2 + r, y2 + r), fill=(255, 247, 231, 240))

    # Shadow of the package.
    shadow = Image.new("RGBA", (size, size), (0, 0, 0, 0))
    ImageDraw.Draw(shadow).rounded_rectangle((252, 238, 772, 802), radius=94, fill=(83, 24, 32, 95))
    shadow = shadow.filter(ImageFilter.GaussianBlur(24))
    canvas.alpha_composite(shadow, (0, 22))
    draw = ImageDraw.Draw(canvas, "RGBA")

    # Main cream package.
    draw.rounded_rectangle((242, 206, 782, 760), radius=100, fill=cream)
    # Top folder lip.
    draw.rounded_rectangle((266, 158, 758, 300), radius=76, fill=(255, 236, 201, 255))
    draw.rounded_rectangle((242, 206, 782, 760), radius=100, fill=cream)
    draw.arc((266, 170, 758, 350), start=184, end=356, fill=(255, 226, 180, 255), width=25)

    # Zipper: center seam and alternating teeth.
    draw.rounded_rectangle((492, 286, 532, 626), radius=20, fill=ink)
    for index, y in enumerate(range(332, 592, 44)):
        if index % 2 == 0:
            draw.rounded_rectangle((472, y, 512, y + 18), radius=9, fill=(255, 247, 231, 255))
        else:
            draw.rounded_rectangle((512, y, 552, y + 18), radius=9, fill=(255, 247, 231, 255))

    # Zipper pull.
    draw.rounded_rectangle((466, 586, 558, 704), radius=38, fill=orange)
    draw.rounded_rectangle((489, 610, 535, 650), radius=20, fill=cream)
    draw.rounded_rectangle((496, 650, 528, 686), radius=16, fill=(255, 203, 120, 255))

    # ZIP label.
    draw.rounded_rectangle((302, 642, 456, 706), radius=28, fill=ink)
    try:
        font = ImageFont.truetype("/System/Library/Fonts/Supplemental/Arial Rounded Bold.ttf", 46)
    except OSError:
        font = ImageFont.load_default()
    text_box = draw.textbbox((0, 0), "ZIP", font=font)
    text_w = text_box[2] - text_box[0]
    text_h = text_box[3] - text_box[1]
    draw.text((379 - text_w / 2, 674 - text_h / 2 - text_box[1]), "ZIP", font=font, fill=cream)

    # Sparkles.
    draw_spark(draw, 185, 154, 38, (255, 250, 225, 255))
    draw_spark(draw, 836, 158, 28, (255, 250, 225, 245))
    draw_spark(draw, 874, 646, 36, (255, 250, 225, 255))
    draw_spark(draw, 164, 720, 25, (255, 250, 225, 240))

    return canvas


def main() -> None:
    RESOURCES.mkdir(parents=True, exist_ok=True)
    ICONSET.mkdir(parents=True, exist_ok=True)
    master = make_icon()
    master.save(MASTER)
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
    for name, pixels in specs:
        master.resize((pixels, pixels), Image.Resampling.LANCZOS).save(ICONSET / name)
    subprocess.run(["iconutil", "-c", "icns", str(ICONSET), "-o", str(RESOURCES / "AppIcon.icns")], check=True)


if __name__ == "__main__":
    main()
