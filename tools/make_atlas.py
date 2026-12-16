#!/usr/bin/env python3
"""Draws ItemMarkers_Atlas.png and writes Atlas.cs (its sprite table) beside the mod's sources.

Every sprite is white or grey where the game tints it with a marker colour and black where it stays dark, on straight
(not premultiplied) alpha: Meitou's UI painter multiplies an ImageBox's texels by its "Colour" property and blends with
SrcAlpha / OneMinusSrcAlpha. Frames are drawn to be nine-sliced (ImageBorder): their corners hold every ornament and
their edges are uniform along the edge, so a frame of any size keeps crisp corners.

Nine-sliced sprites are drawn at 2/3 (720p), 1x (1080p) and 2x (1440p and up), stars and badges at 1x and 2x, ramps once. Shapes are area-sampled (5 x 5 per pixel); glyphs are
rendered in the game's own font (Exo 2 Bold, SIL Open Font Licence) at 8x and box-filtered down.

Run from anywhere: python3 tools/make_atlas.py [--font PATH] [--preview PATH]
"""
from __future__ import annotations

import argparse
import hashlib
import math
import struct
import zlib
from pathlib import Path

from PIL import Image, ImageDraw, ImageFilter, ImageFont

ROOT = Path(__file__).resolve().parent.parent
ATLAS_NAME = "ItemMarkers_Atlas.png"
DEFAULT_FONT = Path("/mnt/e/SteamLibrary/steamapps/common/Kenshi/data/gui/fonts/Exo2-Bold.ttf")
SUB = 5            # area samples per pixel axis
STRETCHED = ("Rise", "Diagonal")   # sprites stretched whole, not nine-sliced
GUTTER = 2         # transparent pixels around every sprite (bilinear sampling reads half a texel past the edge)
DARK = 0.0         # outline grey: stays dark after the tint
INK = 0.08         # chip glyph grey

# ---------------------------------------------------------------- shapes (logical pixels; density scales them)

def rr_depth(x: float, y: float, w: float, h: float, r: float) -> float:
    """Distance inward from the edge of the rounded rectangle [0,w]x[0,h] (negative outside)."""
    qx = abs(x - w / 2) - (w / 2 - r)
    qy = abs(y - h / 2) - (h / 2 - r)
    outside = math.hypot(max(qx, 0.0), max(qy, 0.0))
    inside = min(max(qx, qy), 0.0)
    return -(outside + inside - r)


def triangle_depth(x: float, y: float, pts) -> float:
    """Signed distance inward from the edges of a convex triangle (positive inside)."""
    best = 1e9
    n = len(pts)
    for i in range(n):
        ax, ay = pts[i]
        bx, by = pts[(i + 1) % n]
        ex, ey = bx - ax, by - ay
        length = math.hypot(ex, ey)
        # inward normal for a clockwise (screen-space) polygon
        nx, ny = -ey / length, ex / length
        best = min(best, (x - ax) * nx + (y - ay) * ny)
    return best


class Canvas:
    """Straight-alpha RGBA in floats; layers are composited 'over' in the order painted."""

    def __init__(self, w: int, h: int):
        self.w, self.h = w, h
        self.g = [[0.0] * w for _ in range(h)]   # grey (tint multiplies it)
        self.a = [[0.0] * w for _ in range(h)]

    def paint(self, coverage, grey, alpha: float = 1.0):
        """coverage(x, y) -> 0..1 at a logical sample point, in pixels of this canvas; grey: a number or grey(x, y)."""
        inv = 1.0 / (SUB * SUB)
        for py in range(self.h):
            for px in range(self.w):
                total = 0.0
                gsum = 0.0
                for sy in range(SUB):
                    y = py + (sy + 0.5) / SUB
                    for sx in range(SUB):
                        x = px + (sx + 0.5) / SUB
                        c = coverage(x, y)
                        if c > 0:
                            total += c
                            gsum += c * (grey(x, y) if callable(grey) else grey)
                if total <= 0:
                    continue
                sa = total * inv * alpha
                sg = gsum / total
                da, dg = self.a[py][px], self.g[py][px]
                oa = sa + da * (1 - sa)
                self.g[py][px] = (sg * sa + dg * da * (1 - sa)) / oa if oa > 0 else 0.0
                self.a[py][px] = oa

    def paint_mask(self, mask: Image.Image, grey: float, alpha: float = 1.0, at=(0, 0)):
        """An 'L' mask (already at this canvas's resolution) composited at a pixel offset."""
        mw, mh = mask.size
        data = mask.load()
        for my in range(mh):
            for mx in range(mw):
                px, py = mx + at[0], my + at[1]
                if not (0 <= px < self.w and 0 <= py < self.h):
                    continue
                sa = data[mx, my] / 255.0 * alpha
                if sa <= 0:
                    continue
                da, dg = self.a[py][px], self.g[py][px]
                oa = sa + da * (1 - sa)
                self.g[py][px] = (grey * sa + dg * da * (1 - sa)) / oa
                self.a[py][px] = oa

    def bleed(self, rounds: int = 4):
        """Gives fully transparent texels the grey of their visible neighbours, so bilinear filtering does not pull edges toward black."""
        known = [[self.a[y][x] > 0.004 for x in range(self.w)] for y in range(self.h)]
        for _ in range(rounds):
            updates = []
            for y in range(self.h):
                for x in range(self.w):
                    if known[y][x]:
                        continue
                    s = n = 0
                    for dy in (-1, 0, 1):
                        for dx in (-1, 0, 1):
                            yy, xx = y + dy, x + dx
                            if 0 <= yy < self.h and 0 <= xx < self.w and known[yy][xx]:
                                s += self.g[yy][xx]
                                n += 1
                    if n:
                        updates.append((x, y, s / n))
            for x, y, g in updates:
                self.g[y][x] = g
                known[y][x] = True

    def image(self) -> Image.Image:
        im = Image.new("RGBA", (self.w, self.h))
        px = im.load()
        for y in range(self.h):
            for x in range(self.w):
                g = max(0, min(255, round(self.g[y][x] * 255)))
                a = max(0, min(255, round(self.a[y][x] * 255)))
                px[x, y] = (g, g, g, a)
        return im


# ---------------------------------------------------------------- sprite specs

# Nine-sliced sprites. Every bend, gem and inner line lies inside the border, so the stretched bands are uniform.
PLATE_SIZE, PLATE_BORDER, CORNER = 30, 12, 8.0
PLATE_DENSITIES = (2 / 3, 1, 2)   # compact (720p, Steam Deck), 1080p, 1440p and up
# The dark and the light tone of each grade's background (grey: the tint makes them one hue) and how solid backgrounds are.
LO = [0.10, 0.11, 0.13, 0.14, 0.15, 0.16]
HI = [0.34, 0.36, 0.52, 0.58, 0.62, 0.78]
BACKGROUND_ALPHA = 0.94
OUTSIDE = 0.03                    # the dark outside a background's shape
RAMP = 48                         # texels of a stretched ramp along its gradient

PIP_SIZE, PIP_STEP = 9, 7   # five-pointed stars, one per grade step
CHIP_SIZE, OVERFLOW_WIDTH = 11, 15
TRIANGLE_W, TRIANGLE_H = 14, 13   # a triangle covers half its box: drawn larger so it weighs as much as a square badge
CHIP_GLYPHS = ["!", "U", "K", "M", "B", "S"]   # order = the overlay's StatusKind
KIND_SIZE = 14     # blueprint kind icons: a silhouette in a 13-pixel box plus its dark rim
KIND_NAMES = ["weapon", "armour", "crossbow", "robotics", "building", "item", "backpack",
              "defence", "power", "farming", "mining", "workshop", "medicine", "food", "ammo"]   # order = the overlay's BlueprintKind


def shape_depth(g: int, x: float, y: float, w: float, h: float, c: float) -> float:
    """Distance inward from the edge of grade g's outline (negative outside): square, square, rounded, cut, stepped, scooped."""
    cx, cy = min(x, w - x), min(y, h - y)
    r = min(cx, cy)
    if g <= 1:
        return r
    if g == 2:
        return c - math.hypot(c - cx, c - cy) if cx < c and cy < c else r
    if g == 3:
        return min(r, (cx + cy - c) / math.sqrt(2))
    if g == 4:
        k = c * 0.68
        return max(min(cx - k, cy), min(cx, cy - k))
    return min(r, math.hypot(cx, cy) - c * 0.95)


def gem_depth(x: float, y: float, w: float, h: float, c: float) -> float:
    m = c * 0.40
    return m - (abs(min(x, w - x) - m) + abs(min(y, h - y) - m))


def sample(w: int, h: int, texel) -> Canvas:
    """texel(x, y) -> (grey, alpha), area-sampled."""
    canvas = Canvas(w, h)
    for py in range(h):
        for px in range(w):
            ga = aa = 0.0
            for sy in range(SUB):
                for sx in range(SUB):
                    g, a = texel(px + (sx + 0.5) / SUB, py + (sy + 0.5) / SUB)
                    ga += g * a
                    aa += a
            if aa > 0:
                canvas.g[py][px] = ga / aa
                canvas.a[py][px] = aa / (SUB * SUB)
    return canvas


def over(below, grey, alpha):
    g, a = below
    out = alpha + a * (1 - alpha)
    return ((grey * alpha + g * a * (1 - alpha)) / out if out > 0 else 0.0, out)


def plate_size(d: float):
    return round(PLATE_SIZE * d), CORNER * d, max(1.0, d)


def draw_outline(d: float, g: int, corners: bool) -> Canvas:
    """Grade g's line; corners: only its corner parts (grade 0's are shorter than grade 1's). Grade 0's full line has open sides."""
    n, c, key = plate_size(d)
    stroke = key * (1.0 if g < 4 else 1.25) * (1.4 if corners and g < 4 else 1.0)
    arm = (5.0 if g == 0 else 10.5) * d if corners else (8.0 * d if g == 0 else 1e9)
    edge = key * 0.9
    inner = edge + stroke + 1.4 * d

    def texel(x, y):
        out = (0.0, 0.0)
        if max(min(x, n - x), min(y, n - y)) >= arm:
            return out
        depth = shape_depth(g, x, y, n, n, c)
        if -edge <= depth < edge:
            out = over(out, DARK, 0.85)
        if edge <= depth < edge + stroke:
            out = over(out, 1.0, 1.0 if g >= 2 else 0.85)
        if g >= 4 and inner <= depth < inner + max(0.9, 0.8 * d):
            out = over(out, 1.0, 0.62)
        return out
    return sample(n, n, texel)


def draw_gems(d: float) -> Canvas:
    n, c, key = plate_size(d)

    def texel(x, y):
        depth = gem_depth(x, y, n, n, c)
        out = over((0.0, 0.0), DARK, 0.9) if depth >= -key * 0.8 else (0.0, 0.0)
        return over(out, 1.0 if min(y, n - y) < c * 0.40 else 0.74, 1.0) if depth >= 0 else out
    return sample(n, n, texel)


def draw_matte(d: float, g: int) -> Canvas:
    n, c, _ = plate_size(d)
    return sample(n, n, lambda x, y: (OUTSIDE, 1.0) if shape_depth(g, x, y, n, n, c) < 0 else (OUTSIDE, 0.0))


def draw_glow(d: float, g: int, square: bool) -> Canvas:
    """Bright at the edge, dark in the middle. The fade follows the shape in the corners and the straight edge by the border, where it ends."""
    n, c, key = plate_size(d)
    start, end = key + key * (1.0 if g < 4 else 1.25), PLATE_BORDER * d

    def texel(x, y):
        depth = shape_depth(1 if square else g, x, y, n, n, c)
        if depth < 0:
            return OUTSIDE, 1.0
        cx, cy = min(x, n - x), min(y, n - y)
        u = max(0.0, min(1.0, (max(cx, cy) - 0.6 * end) / (0.4 * end)))
        u = u * u * (3 - 2 * u)
        e = depth * (1 - u) + min(cx, cy) * u
        t = max(0.0, min(1.0, 1 - (e - start) / (end - start))) ** 1.7
        return LO[g] + (HI[g] - LO[g]) * t, BACKGROUND_ALPHA
    return sample(n, n, texel)


def draw_ramp(g: int, diagonal: bool) -> Canvas:
    w, h = (RAMP, RAMP) if diagonal else (4, RAMP)

    def texel(x, y):
        if diagonal:
            t = max(0.0, min(1.0, 1 - (0.5 * x / w + 0.5 * y / h) * 1.15)) ** 1.1
        else:
            t = (y / h) ** 1.25
        return LO[g] + (HI[g] - LO[g]) * t, BACKGROUND_ALPHA
    return sample(w, h, texel)


def star_depth(x: float, y: float, cx: float, cy: float, outer: float, inner: float) -> float:
    """Signed distance inward from the edge of a five-pointed star pointing up (positive inside)."""
    pts = []
    for k in range(10):
        a = -math.pi / 2 + k * math.pi / 5
        r = outer if k % 2 == 0 else inner
        pts.append((cx + r * math.cos(a), cy + r * math.sin(a)))
    best, inside = 1e9, False
    for i in range(10):
        ax, ay = pts[i]
        bx, by = pts[(i + 1) % 10]
        ex, ey = bx - ax, by - ay
        t = max(0.0, min(1.0, ((x - ax) * ex + (y - ay) * ey) / (ex * ex + ey * ey)))
        best = min(best, math.hypot(x - ax - t * ex, y - ay - t * ey))
        if (ay > y) != (by > y) and x < ax + (y - ay) * ex / ey:
            inside = not inside
    return best if inside else -best


def draw_pips(d: int, n: int) -> Canvas:
    """n stars in a row; the dark outline is one logical pixel, the upper half bright and the lower half darker after the tint."""
    w, h = (PIP_STEP * (n - 1) + PIP_SIZE) * d, PIP_SIZE * d
    c = Canvas(w, h)
    outer, inner = 3.9 * d, 1.85 * d
    cy = (PIP_SIZE / 2 + 0.35) * d     # a star's mass sits low: nudge it to look centred
    centres = [((PIP_SIZE / 2 + PIP_STEP * i) * d, cy) for i in range(n)]

    def best(x, y):
        return max(star_depth(x, y, cx, cy, outer, inner) for cx, cy in centres if abs(x - cx) < outer + 2 * d)

    def facet(x, y):
        return 1.0 if y < cy else 0.72

    c.paint(lambda x, y: 1.0 if best(x, y) >= -0.75 * d else 0.0, DARK, 0.85)
    c.paint(lambda x, y: 1.0 if best(x, y) >= 0 else 0.0, facet, 1.0)
    return c


def glyph_mask(text: str, font_path: Path, d: int, box_w: float, box_h: float, cap_px: float, dx: float = 0.0, dy: float = 0.0) -> Image.Image:
    """The glyphs centred in a box_w x box_h logical box, as an 'L' mask at density d (rendered at 8x, box-filtered)."""
    k = 8
    W, H = round(box_w * d * k), round(box_h * d * k)
    big = Image.new("L", (W, H), 0)
    draw = ImageDraw.Draw(big)
    # size the font so a capital letter is cap_px logical pixels tall
    probe = ImageFont.truetype(str(font_path), 200)
    cap = probe.getbbox("H")
    em = 200 * cap_px / (cap[3] - cap[1])
    font = ImageFont.truetype(str(font_path), max(1, round(em * d * k)))
    bbox = draw.textbbox((0, 0), text, font=font)
    tw, th = bbox[2] - bbox[0], bbox[3] - bbox[1]
    x = (W - tw) / 2 - bbox[0] + dx * d * k
    y = (H - th) / 2 - bbox[1] + dy * d * k
    draw.text((x, y), text, font=font, fill=255)
    return big.reduce(k)


def draw_chip(d: int, glyph: str, font: Path, width: int = CHIP_SIZE, triangle: bool = False, cap: float = 6.4) -> Canvas:
    if triangle:
        width = TRIANGLE_W
    w, h = width * d, (TRIANGLE_H if triangle else CHIP_SIZE) * d
    c = Canvas(w, h)
    if triangle:
        pts = [(w / 2, 0.3 * d), (w - 0.3 * d, h - 0.5 * d), (0.3 * d, h - 0.5 * d)]
        c.paint(lambda x, y: 1.0 if triangle_depth(x, y, pts) >= 0 else 0.0, DARK, 0.85)
        c.paint(lambda x, y: 1.0 if triangle_depth(x, y, pts) >= 1.0 * d else 0.0, 1.0, 1.0)
        mask = glyph_mask(glyph, font, d, TRIANGLE_W, TRIANGLE_H, 7.0, dy=1.6)
    else:
        r = 2.6 * d
        c.paint(lambda x, y: 1.0 if rr_depth(x, y, w, h, r) >= 0 else 0.0, DARK, 0.85)
        c.paint(lambda x, y: 1.0 if rr_depth(x, y, w, h, r) >= 1.0 * d else 0.0, 1.0, 1.0)
        mask = glyph_mask(glyph, font, d, width, CHIP_SIZE, cap)
    c.paint_mask(mask, INK, 1.0)
    return c


def kind_masks(kind: str, d: int):
    """A blueprint kind's silhouette and its dark inner lines, as 'L' masks at density d (drawn at 8x, box-filtered)."""
    k = 8
    s = d * k
    W = H = KIND_SIZE * s
    fill = Image.new("L", (W, H), 0)
    lines = Image.new("L", (W, H), 0)
    f, l = ImageDraw.Draw(fill), ImageDraw.Draw(lines)

    def P(pts):
        return [((x + 0.5) * s, (y + 0.5) * s) for x, y in pts]

    def rect(draw, x0, y0, x1, y1, value=255):
        draw.rectangle(P([(x0, y0), (x1, y1)]), fill=value)

    if kind == "weapon":
        # a sword pointing up and right
        c, a = 6.5, math.radians(45)

        def rot(pts):
            return [(c + x * math.cos(a) - y * math.sin(a), c + x * math.sin(a) + y * math.cos(a)) for x, y in pts]
        f.polygon(P(rot([(-1.05, 1.3), (-1.05, -5.2), (0, -6.9), (1.05, -5.2), (1.05, 1.3)])), fill=255)
        f.polygon(P(rot([(-3.0, 1.3), (3.0, 1.3), (3.0, 2.6), (-3.0, 2.6)])), fill=255)
        f.polygon(P(rot([(-0.75, 2.6), (0.75, 2.6), (0.75, 4.9), (-0.75, 4.9)])), fill=255)
        px, py = rot([(0, 5.6)])[0]
        f.ellipse(P([(px - 1.2, py - 1.2), (px + 1.2, py + 1.2)]), fill=255)
        l.line(P(rot([(0, 0.6), (0, -5.0)])), fill=255, width=max(1, round(0.55 * s)))
    elif kind == "armour":
        # a breastplate with shoulders and a neck notch
        f.polygon(P([(1.0, 2.6), (4.6, 1.2), (6.5, 3.2), (8.4, 1.2), (12.0, 2.6), (12.0, 5.4), (10.2, 6.2), (10.2, 11.2),
                     (6.5, 12.4), (2.8, 11.2), (2.8, 6.2), (1.0, 5.4)]), fill=255)
        l.line(P([(6.5, 4.4), (6.5, 11.6)]), fill=255, width=max(1, round(0.55 * s)))
        l.line(P([(3.4, 8.2), (9.6, 8.2)]), fill=255, width=max(1, round(0.55 * s)))
    elif kind == "crossbow":
        # a bow across the top of a stock, with a bolt's head
        f.line(P([(0.8, 6.2), (2.6, 3.6), (6.5, 2.4), (10.4, 3.6), (12.2, 6.2)]), fill=255, width=round(1.7 * s), joint="curve")
        rect(f, 5.6, 2.0, 7.4, 12.4)
        f.polygon(P([(6.5, 0.2), (8.2, 2.4), (4.8, 2.4)]), fill=255)
        f.line(P([(1.0, 6.4), (6.5, 8.6), (12.0, 6.4)]), fill=255, width=max(1, round(0.75 * s)))
        f.polygon(P([(5.6, 9.6), (7.4, 9.6), (8.6, 12.4), (6.0, 12.4)]), fill=255)
    elif kind == "robotics":
        # a cog with eight teeth and a hole
        cx = cy = 6.5
        f.ellipse(P([(cx - 4.4, cy - 4.4), (cx + 4.4, cy + 4.4)]), fill=255)
        for t in range(8):
            ang = t * math.pi / 4
            pts = []
            for dx, dy in [(-1.05, 3.6), (1.05, 3.6), (0.85, 6.2), (-0.85, 6.2)]:
                pts.append((cx + dx * math.cos(ang) - dy * math.sin(ang), cy + dx * math.sin(ang) + dy * math.cos(ang)))
            f.polygon(P(pts), fill=255)
        f.ellipse(P([(cx - 1.9, cy - 1.9), (cx + 1.9, cy + 1.9)]), fill=0)
    elif kind == "building":
        # a house: roof, walls and a door
        f.polygon(P([(0.3, 6.6), (6.5, 0.6), (12.7, 6.6)]), fill=255)
        rect(f, 2.4, 6.0, 10.6, 12.4)
        rect(f, 5.4, 8.4, 7.6, 12.4, 0)
    elif kind == "item":
        # a crate with a lid line
        rect(f, 1.6, 2.2, 11.4, 12.0)
        l.line(P([(1.6, 5.0), (11.4, 5.0)]), fill=255, width=max(1, round(0.7 * s)))
        l.line(P([(5.2, 6.6), (7.8, 6.6)]), fill=255, width=max(1, round(0.7 * s)))
    elif kind == "backpack":
        # a wide pack with a domed top, a small carry loop, side straps and a front pocket with its flap (a tall loop on a narrow body
        # reads as a padlock at 720p; a bedroll on top reads as the breastplate)
        # (the round dome and the heavy straps keep it apart from the crate, which has the same footprint, at 1x)
        f.rounded_rectangle(P([(1.4, 2.4), (11.6, 12.4)]), radius=4.6 * s, fill=255)
        rect(f, 1.4, 7.0, 11.6, 12.4)
        f.rounded_rectangle(P([(4.8, 0.6), (8.2, 2.8)]), radius=1.0 * s, fill=255)
        rect(f, 5.8, 1.5, 7.2, 2.8, 0)
        l.rectangle(P([(3.6, 7.2), (9.4, 12.4)]), outline=255, width=max(1, round(0.6 * s)))
        l.line(P([(3.6, 9.0), (9.4, 9.0)]), fill=255, width=max(1, round(0.6 * s)))
        l.line(P([(3.0, 3.8), (3.0, 12.4)]), fill=255, width=max(1, round(0.7 * s)))
        l.line(P([(10.0, 3.8), (10.0, 12.4)]), fill=255, width=max(1, round(0.7 * s)))
    elif kind == "defence":
        # a tower with battlements and a gate
        rect(f, 2.2, 4.2, 10.8, 12.4)
        for x0 in (1.4, 5.4, 9.4):
            rect(f, x0, 1.2, x0 + 2.2, 4.6)
        f.rounded_rectangle(P([(5.3, 8.2), (7.7, 12.6)]), radius=1.2 * s, fill=0)
        l.line(P([(2.2, 4.4), (10.8, 4.4)]), fill=255, width=max(1, round(0.6 * s)))
    elif kind == "power":
        # a lightning bolt
        f.polygon(P([(8.6, 0.4), (2.4, 7.4), (6.0, 7.4), (4.4, 12.6), (10.6, 5.2), (7.0, 5.2), (9.4, 0.4)]), fill=255)
    elif kind == "farming":
        # a sprout: a stem with two broad leaves (an ear of wheat is a blob at 720p)
        f.line(P([(6.5, 5.0), (6.5, 12.6)]), fill=255, width=round(1.4 * s))
        f.ellipse(P([(0.6, 1.6), (6.6, 6.6)]), fill=255)
        f.ellipse(P([(6.4, 0.2), (12.4, 5.2)]), fill=255)
        l.line(P([(2.0, 2.8), (6.2, 6.0)]), fill=255, width=max(1, round(0.55 * s)))
        l.line(P([(11.0, 1.4), (6.8, 4.6)]), fill=255, width=max(1, round(0.55 * s)))
        f.rounded_rectangle(P([(3.0, 10.4), (10.0, 12.6)]), radius=1.0 * s, fill=255)
    elif kind == "mining":
        # a pickaxe leaning left (the sword leans right; upright it read as the crossbow at 1x)
        c, a = 6.5, math.radians(-40)

        def rot(pts):
            return [(c + x * math.cos(a) - y * math.sin(a), c + x * math.sin(a) + y * math.cos(a)) for x, y in pts]
        f.line(P(rot([(0, -3.6), (0, 6.4)])), fill=255, width=round(1.5 * s))
        f.line(P(rot([(-6.0, -2.4), (-3.6, -4.6), (0, -5.6), (3.6, -4.6), (6.0, -2.4)])), fill=255, width=round(1.8 * s), joint="curve")
        f.polygon(P(rot([(-6.6, -0.8), (-6.4, -3.4), (-4.6, -3.8)])), fill=255)
        f.polygon(P(rot([(6.6, -0.8), (6.4, -3.4), (4.6, -3.8)])), fill=255)
    elif kind == "workshop":
        # an anvil: a face with a horn, a waist and a foot
        f.polygon(P([(0.4, 3.0), (11.8, 3.0), (11.8, 5.6), (4.0, 5.6), (0.4, 4.0)]), fill=255)
        rect(f, 4.6, 5.4, 9.4, 8.6)
        f.polygon(P([(3.0, 12.4), (4.4, 8.4), (9.6, 8.4), (11.0, 12.4)]), fill=255)
    elif kind == "medicine":
        # a thick cross
        rect(f, 4.6, 1.2, 8.4, 11.8)
        rect(f, 1.2, 4.6, 11.8, 8.4)
    elif kind == "food":
        # a bowl heaped with rice
        f.ellipse(P([(3.0, 2.2), (10.0, 8.6)]), fill=255)
        f.chord(P([(0.8, 1.6), (12.2, 12.4)]), 0, 180, fill=255)
        rect(f, 4.6, 11.2, 8.4, 12.6)
        l.line(P([(1.0, 7.0), (12.0, 7.0)]), fill=255, width=max(1, round(0.6 * s)))
    elif kind == "ammo":
        # three crossbow bolts, heads up
        for x in (3.0, 6.5, 10.0):
            f.line(P([(x, 3.4), (x, 12.4)]), fill=255, width=round(0.9 * s))
            f.polygon(P([(x - 1.5, 3.8), (x, 0.4), (x + 1.5, 3.8)]), fill=255)
            f.polygon(P([(x - 1.4, 12.6), (x - 1.4, 10.0), (x, 11.0), (x + 1.4, 10.0), (x + 1.4, 12.6), (x, 11.8)]), fill=255)
    else:
        raise ValueError(kind)
    rim = fill.filter(ImageFilter.MaxFilter(2 * s + 1))
    return fill.reduce(k), lines.reduce(k), rim.reduce(k)


def draw_kind(d: int, kind: str) -> Canvas:
    """A blueprint kind icon: a dark rim, a white silhouette (the tint gives it the kind's colour) and dark inner lines."""
    w = KIND_SIZE * d
    c = Canvas(w, w)
    fill, lines, rim = kind_masks(kind, d)
    c.paint_mask(rim, DARK, 0.85)
    c.paint_mask(fill, 1.0, 1.0)
    inner = Image.composite(lines, Image.new("L", lines.size, 0), fill)   # lines only inside the silhouette
    c.paint_mask(inner, INK + 0.12, 0.9)
    return c


# ---------------------------------------------------------------- packing and output

def build(font: Path):
    sprites = []   # (group, index, density, canvas, border_logical, logical_w, logical_h)
    for d in PLATE_DENSITIES:
        border = round(PLATE_BORDER * d)

        def plate(group, index, canvas):
            sprites.append((group, index, d, canvas, border, PLATE_SIZE, PLATE_SIZE))
        for g in range(6):
            plate("Outline", g, draw_outline(d, g, False))
            plate("Corners", g, draw_outline(d, g, True))
            plate("Glow", g, draw_glow(d, g, False))
            if g >= 2:
                plate("Matte", g - 2, draw_matte(d, g))
                plate("SquareGlow", g - 2, draw_glow(d, g, True))
        plate("Gems", 0, draw_gems(d))
    for g in range(6):
        sprites.append(("Rise", g, 1, draw_ramp(g, False), 0, 4, RAMP))
        sprites.append(("Diagonal", g, 1, draw_ramp(g, True), 0, RAMP, RAMP))
    for d in (1, 2):
        for n in range(1, 6):
            sprites.append(("Pips", n - 1, d, draw_pips(d, n), 0, PIP_STEP * (n - 1) + PIP_SIZE, PIP_SIZE))
        for i, g in enumerate(CHIP_GLYPHS):
            tri = g == "!"
            sprites.append(("Chips", i, d, draw_chip(d, g, font, triangle=tri), 0, TRIANGLE_W if tri else CHIP_SIZE, TRIANGLE_H if tri else CHIP_SIZE))
        for i, kind in enumerate(KIND_NAMES):
            sprites.append(("Kinds", i, d, draw_kind(d, kind), 0, KIND_SIZE, KIND_SIZE))
        for k in range(1, 6):
            sprites.append(("Overflow", k - 1, d, draw_chip(d, f"+{k}", font, OVERFLOW_WIDTH, cap=5.8), 0, OVERFLOW_WIDTH, CHIP_SIZE))
    for s in sprites:
        s[3].bleed()

    # shelf packing, tallest first, into a 512-wide power-of-two atlas
    width = 512
    order = sorted(range(len(sprites)), key=lambda i: (-sprites[i][3].h, -sprites[i][3].w, i))
    x = y = shelf = 0
    places = {}
    for i in order:
        cw, ch = sprites[i][3].w + 2 * GUTTER, sprites[i][3].h + 2 * GUTTER
        if x + cw > width:
            x, y, shelf = 0, y + shelf, 0
        places[i] = (x + GUTTER, y + GUTTER)
        x += cw
        shelf = max(shelf, ch)
    height = 1
    while height < y + shelf:
        height *= 2

    atlas = Image.new("RGBA", (width, height), (0, 0, 0, 0))
    for i, s in enumerate(sprites):
        px, py = places[i]
        im = s[3].image()
        # gutter: transparent, in the sprite's own colours; a stretched ramp's repeats its edge texels, alpha included, or linear filtering
        # (the painter does not inset the source) would fade the plate's edges
        pad = Image.new("RGBA", (im.width + 2 * GUTTER, im.height + 2 * GUTTER), (0, 0, 0, 0))
        edge = im.copy()
        if s[0] not in STRETCHED:
            edge.putalpha(0)
        for oy in range(pad.height):
            for ox in range(pad.width):
                pad.putpixel((ox, oy), edge.getpixel((min(max(ox - GUTTER, 0), im.width - 1), min(max(oy - GUTTER, 0), im.height - 1))))
        pad.paste(im, (GUTTER, GUTTER))
        atlas.paste(pad, (px - GUTTER, py - GUTTER))
    return sprites, places, atlas


def write_png(image: Image.Image, path: Path):
    """PNG written without ancillary chunks, so the file is byte-identical on every machine (the checks compare its hash)."""
    raw = bytearray()
    px = image.load()
    for y in range(image.height):
        raw.append(0)
        for x in range(image.width):
            raw.extend(px[x, y])

    def chunk(tag: bytes, data: bytes) -> bytes:
        return struct.pack(">I", len(data)) + tag + data + struct.pack(">I", zlib.crc32(tag + data) & 0xFFFFFFFF)

    header = struct.pack(">IIBBBBB", image.width, image.height, 8, 6, 0, 0, 0)
    data = b"\x89PNG\r\n\x1a\n" + chunk(b"IHDR", header) + chunk(b"IDAT", zlib.compress(bytes(raw), 9)) + chunk(b"IEND", b"")
    path.write_bytes(data)
    return hashlib.sha256(data).hexdigest()


def write_cs(sprites, places, atlas: Image.Image, digest: str, path: Path):
    groups = ["Outline", "Corners", "Gems", "Matte", "Glow", "SquareGlow", "Rise", "Diagonal", "Pips", "Chips", "Overflow", "Kinds"]
    lines = [
        "// <auto-generated> by tools/make_atlas.py from its sprite specs. Do not edit: run the script, which writes this file",
        "// and ItemMarkers_Atlas.png together.</auto-generated>",
        "namespace ItemMarkers;",
        "",
        "/// <summary>A sprite of the atlas: its pixel rectangle, its nine-slice border in atlas pixels, its size in logical (1080p) pixels, and the screen pixels per logical pixel it was drawn for.</summary>",
        "readonly record struct AtlasSprite(int X, int Y, int Width, int Height, int Border, int LogicalWidth, int LogicalHeight, float Density);",
        "",
        "static class Atlas",
        "{",
        f'    public const string File = "{ATLAS_NAME}";',
        f"    public const int Width = {atlas.width}, Height = {atlas.height};",
        f'    public const string Sha256 = "{digest}";',
        "",
    ]
    for group in groups:
        densities = sorted({s[2] for s in sprites if s[0] == group})
        names = ", ".join("compact (2/3)" if d < 1 else f"{d}x" for d in densities)
        lines.append(f"    /// <summary>{group} sprites: [density][index], densities {names}.</summary>")
        lines.append(f"    public static readonly AtlasSprite[][] {group} =")
        lines.append("    [")
        for d in densities:
            entries = sorted((s for s in sprites if s[0] == group and s[2] == d), key=lambda s: s[1])
            lines.append("        [")
            for s in entries:
                i = sprites.index(s)
                x, y = places[i]
                lines.append(f"            new({x}, {y}, {s[3].w}, {s[3].h}, {s[4]}, {s[5]}, {s[6]}, {d:.6f}f),")
            lines.append("        ],")
        lines.append("    ];")
        lines.append("")
    lines[-1:] = ["}", ""]
    path.write_text("\n".join(lines), encoding="utf-8", newline="\n")


def write_preview(sprites, places, atlas: Image.Image, path: Path):
    """An enlarged sheet of every 1x sprite tinted gold on the game's cell brown (for review; not shipped)."""
    gold = (240, 198, 60)
    sheet = Image.new("RGBA", (atlas.width * 4, atlas.height * 4), (59, 49, 39, 255))
    big = atlas.resize((atlas.width * 4, atlas.height * 4), Image.NEAREST)
    r, g, b, a = big.split()
    tinted = Image.merge("RGBA", (r.point(lambda v: v * gold[0] // 255), g.point(lambda v: v * gold[1] // 255), b.point(lambda v: v * gold[2] // 255), a))
    sheet.alpha_composite(tinted)
    sheet.save(path)


def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--font", type=Path, default=DEFAULT_FONT)
    ap.add_argument("--preview", type=Path, default=None)
    args = ap.parse_args()
    if not args.font.is_file():
        raise SystemExit(f"font not found: {args.font} (pass --font PATH to Exo2-Bold.ttf)")
    sprites, places, atlas = build(args.font)
    digest = write_png(atlas, ROOT / ATLAS_NAME)
    write_cs(sprites, places, atlas, digest, ROOT / "Atlas.cs")
    if args.preview:
        write_preview(sprites, places, atlas, args.preview)
    print(f"{ATLAS_NAME}: {atlas.width}x{atlas.height}, {len(sprites)} sprites, sha256 {digest}")


if __name__ == "__main__":
    main()
