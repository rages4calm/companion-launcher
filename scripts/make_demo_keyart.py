"""Draws the demo's synthetic key art (samples/Companion.Demo/Assets/keyart.jpg).

Original procedural art, no game content: a dusk sky, a low sun and layered ridges with a lone
tower, in the demo theme's teal and amber. Re-run to regenerate: python scripts/make_demo_keyart.py
"""
import math
import random
import sys
from pathlib import Path

from PIL import Image, ImageDraw, ImageFilter

W, H = 2400, 1200
OUT = Path(__file__).resolve().parent.parent / "samples" / "Companion.Demo" / "Assets" / "keyart.jpg"


def lerp(a, b, t):
    return tuple(int(a[i] + (b[i] - a[i]) * t) for i in range(3))


def ridge(seed, base, amplitude, roughness):
    rng = random.Random(seed)
    octaves = [(rng.uniform(0, math.tau), 2 ** k, amplitude / (1.9 ** k)) for k in range(7)]
    points = []
    for x in range(0, W + 8, 6):
        u = x / W
        y = base
        for phase, freq, amp in octaves:
            y -= amp * (math.sin(u * freq * math.tau * roughness + phase) * .5 + .5)
        points.append((x, y))
    return points


def main():
    rng = random.Random(7)
    sky_top, sky_mid, horizon = (9, 22, 30), (30, 58, 66), (242, 170, 84)
    img = Image.new("RGB", (W, H))
    px = img.load()
    for y in range(H):
        t = y / H
        colour = lerp(sky_top, sky_mid, min(1, t / .45)) if t < .45 else lerp(sky_mid, horizon, min(1, (t - .45) / .25))
        for x in range(W):
            px[x, y] = colour

    sun_x, sun_y = int(W * .70), int(H * .50)
    glow = Image.new("L", (W, H), 0)
    ImageDraw.Draw(glow).ellipse((sun_x - 520, sun_y - 520, sun_x + 520, sun_y + 520), fill=150)
    glow = glow.filter(ImageFilter.GaussianBlur(220))
    img = Image.composite(Image.new("RGB", (W, H), (255, 196, 110)), img, glow)
    draw = ImageDraw.Draw(img)
    halo = Image.new("L", (W, H), 0)
    ImageDraw.Draw(halo).ellipse((sun_x - 150, sun_y - 150, sun_x + 150, sun_y + 150), fill=200)
    halo = halo.filter(ImageFilter.GaussianBlur(60))
    img = Image.composite(Image.new("RGB", (W, H), (255, 214, 140)), img, halo)
    draw = ImageDraw.Draw(img)
    draw.ellipse((sun_x - 84, sun_y - 84, sun_x + 84, sun_y + 84), fill=(255, 236, 190))

    for _ in range(220):
        x, y = rng.randrange(W), rng.randrange(int(H * .38))
        b = rng.randrange(120, 235)
        r = rng.choice((1, 1, 1, 2))
        draw.ellipse((x - r, y - r, x + r, y + r), fill=(b, b, min(255, b + 15)))

    layers = [  # base height, amplitude, roughness, top colour, foot colour: far (hazy, warm) to near (dark teal)
        (.74, 120, .9, (214, 150, 98), (150, 96, 76)),
        (.80, 160, 1.2, (138, 92, 78), (70, 56, 58)),
        (.87, 200, .8, (62, 66, 68), (30, 38, 42)),
        (.95, 230, 1.4, (30, 44, 48), (16, 24, 28)),
        (1.06, 260, .7, (14, 22, 26), (9, 14, 17)),
    ]
    for index, (base, amp, rough, top, foot) in enumerate(layers):
        points = ridge(100 + index, H * base, amp, rough)
        mask = Image.new("L", (W, H), 0)
        ImageDraw.Draw(mask).polygon(points + [(W, H), (0, H)], fill=255)
        if index < 2:
            mask = mask.filter(ImageFilter.GaussianBlur(2.5 - index))   # far ridges sit in haze
        crest = int(min(y for _, y in points))
        fill = Image.new("RGB", (W, H), foot)
        ImageDraw.Draw(fill).rectangle((0, 0, W, crest), fill=top)
        fd = ImageDraw.Draw(fill)
        for y in range(crest, H):
            fd.line([(0, y), (W, y)], fill=lerp(top, foot, min(1, (y - crest) / (H * .35))))
        img = Image.composite(fill, img, mask)
        draw = ImageDraw.Draw(img)
        colour = foot if index == 3 else top
        if index == 3:
            # A lone tower on the near ridge, right of centre, against the glow.
            tx = int(W * .80)
            ty = int(min(y for x, y in points if abs(x - tx) < 40))
            colour = (16, 25, 29)
            draw.rectangle((tx - 22, ty - 170, tx + 22, ty + 10), fill=colour)
            draw.polygon([(tx - 34, ty - 170), (tx + 34, ty - 170), (tx, ty - 236)], fill=colour)
            draw.rectangle((tx - 5, ty - 130, tx + 5, ty - 108), fill=(255, 205, 120))

    for _ in range(9):  # a few birds
        bx, by, s = rng.randrange(int(W * .52), int(W * .9)), rng.randrange(int(H * .2), int(H * .45)), rng.randrange(8, 16)
        draw.line([(bx - s, by), (bx, by + s // 2), (bx + s, by)], fill=(20, 28, 32), width=3)

    OUT.parent.mkdir(parents=True, exist_ok=True)
    img.save(OUT, quality=88, optimize=True, progressive=True)
    print(OUT, OUT.stat().st_size)


if __name__ == "__main__":
    sys.exit(main())
