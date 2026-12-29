"""Draws the roadmap timeline: a token path snaking through Now, Next and Later, lighting each item as a token passes.

python tools/docshots/make_roadmap.py   (from the repo root; needs Pillow)

Writes docs/img/roadmap-timeline.gif (animated) and docs/img/roadmap-timeline.png (the last frame, full colour).
The items mirror docs/roadmap.md: change both together.
"""

import math
import os
from pathlib import Path

from PIL import Image, ImageDraw, ImageFilter, ImageFont

ROOT = Path(__file__).resolve().parents[2]
OUT = ROOT / "docs" / "img"

W, H, S = 1280, 800, 2          # picture size; everything is drawn at S× and scaled down, for smooth edges

BG, CARD, LINE = "#0b0e0a", "#121a0c", "#2a3622"
INK, SOFT, DIM = "#edf3e6", "#a5b29d", "#6f7b69"
LIME, BLUE, ORANGE = "#9be01c", "#3d98f5", "#f07a2a"   # the logo's GPU, token and prompt colours

PHASES = [  # (label, colour, items: (title, effort))
    ("NOW · P1", LIME, [
        ("GPU profiles for any card", "M"),
        ("AIPerf dashboards", "S–M"),
        ("CI and a second-PC test", "S"),
        ("A docs site", "S"),
        ("Review leftovers", "S"),
    ]),
    ("NEXT · P2", BLUE, [
        ("Observe: simulated GPUs, scenarios, assist mode", "M"),
        ("Energy and cost per token", "S"),
        ("New labs: quantization, long context, engines", "M–L"),
        ("Share a card's results", "S"),
    ]),
    ("LATER · P3", ORANGE, [
        ("AMD, Intel and Apple", "L"),
        ("Native Linux, macOS, releases", "M"),
        ("Learning features", "S–M"),
        ("Observe extras", "M"),
        ("Accessibility and polish", "M"),
    ]),
]
EFFORT = {"S": "hours", "M": "days", "L": "weeks", "S–M": "a day or two", "M–L": "days to weeks"}

ROWS = (262, 482, 702)          # the path's three straight runs
XL, XR = 112, 1168              # where the runs turn
R = (ROWS[1] - ROWS[0]) / 2     # turn radius
CARD_H = 92

FONT_DIR = Path(os.environ.get("WINDIR", "C:/Windows")) / "Fonts"


def font(weight, size):
    names = {"regular": ["segoeui.ttf", "arial.ttf", "DejaVuSans.ttf"],
             "semibold": ["seguisb.ttf", "segoeuib.ttf", "arialbd.ttf", "DejaVuSans-Bold.ttf"],
             "bold": ["segoeuib.ttf", "arialbd.ttf", "DejaVuSans-Bold.ttf"]}[weight]
    for n in names:
        for d in (FONT_DIR, Path("/usr/share/fonts/truetype/dejavu")):
            if (d / n).exists():
                return ImageFont.truetype(str(d / n), size * S)
    return ImageFont.load_default()


def rgba(hex_, a=255):
    hex_ = hex_.lstrip("#")
    return tuple(int(hex_[i:i + 2], 16) for i in (0, 2, 4)) + (a,)


# ---- the path: a polyline sampled finely, with the distance along it

def build_path():
    pts = []

    def line(x0, x1, y, n=160):
        for i in range(n):
            pts.append((x0 + (x1 - x0) * i / n, y))

    def turn(cx, cy, side, n=90):  # side +1: on the right, going down; -1: on the left, going down
        for i in range(n):
            a = -math.pi / 2 + math.pi * i / n
            pts.append((cx + side * R * math.cos(a), cy + R * math.sin(a)))

    line(56, XR, ROWS[0])
    turn(XR, (ROWS[0] + ROWS[1]) / 2, +1)
    line(XR, XL, ROWS[1])
    turn(XL, (ROWS[1] + ROWS[2]) / 2, -1)
    line(XL, 1206, ROWS[2])
    pts.append((1206, ROWS[2]))
    dist = [0.0]
    for (x0, y0), (x1, y1) in zip(pts, pts[1:]):
        dist.append(dist[-1] + math.hypot(x1 - x0, y1 - y0))
    return pts, dist


PTS, DIST = build_path()
TOTAL = DIST[-1]


def at(d):
    d = max(0.0, min(TOTAL, d))
    lo, hi = 0, len(DIST) - 1
    while lo < hi:
        mid = (lo + hi) // 2
        if DIST[mid] < d:
            lo = mid + 1
        else:
            hi = mid
    return PTS[lo]


def dist_of(x, y):
    best = min(range(len(PTS)), key=lambda i: (PTS[i][0] - x) ** 2 + (PTS[i][1] - y) ** 2)
    return DIST[best]


def phase_at(d):
    """The phase colour of the path at distance d: each run, and the turn after it, belongs to one phase."""
    turn1 = dist_of(XR, ROWS[1])
    turn2 = dist_of(XL, ROWS[2])
    return PHASES[0][1] if d < turn1 else PHASES[1][1] if d < turn2 else PHASES[2][1]


# ---- where the items sit

def item_layout():
    out = []
    xs = [[222, 447, 672, 897, 1110], [1046, 760, 474, 220], [222, 447, 672, 897, 1110]]
    widths = [206, 252, 206]
    for p, (label, colour, items) in enumerate(PHASES):
        for (title, effort), x in zip(items, xs[p]):
            y = ROWS[p]
            out.append({"x": x, "y": y, "w": widths[p], "title": title, "effort": effort, "colour": colour,
                        "d": dist_of(x, y), "n": len(out) + 1})
    return out


ITEMS = item_layout()


def wrap(text, f, width):
    words, lines, cur = text.split(), [], ""
    for w in words:
        trial = (cur + " " + w).strip()
        if f.getlength(trial) <= width:
            cur = trial
        else:
            lines.append(cur)
            cur = w
    lines.append(cur)
    return lines


# ---- layers, drawn once

def base_layer():
    im = Image.new("RGBA", (W * S, H * S), rgba(BG))
    d = ImageDraw.Draw(im)
    # title
    ft, fs = font("bold", 40), font("regular", 18)
    x = 56 * S
    d.text((x, 28 * S), "Token", font=ft, fill=rgba(INK))
    x += ft.getlength("Token")
    d.text((x, 28 * S), "path", font=ft, fill=rgba(LIME))
    x += ft.getlength("path ")
    d.text((x, 28 * S), "roadmap", font=ft, fill=rgba(INK))
    d.text((56 * S, 84 * S), "What could come next, in priority order. Priorities, not dates.", font=fs, fill=rgba(SOFT))
    # the path, dim, under everything
    for (x0, y0), (x1, y1), dd in zip(PTS, PTS[1:], DIST):
        d.line([(x0 * S, y0 * S), (x1 * S, y1 * S)], fill=rgba(LINE), width=10 * S)
    # arrow head at the end
    ex, ey = PTS[-1]
    d.polygon([((ex + 18) * S, ey * S), ((ex - 4) * S, (ey - 14) * S), ((ex - 4) * S, (ey + 14) * S)], fill=rgba(LINE))
    # phase badges, under the start of each run
    fb = font("semibold", 14)
    for (label, colour, _), (bx, by, anchor) in zip(PHASES, [(56, ROWS[0] + 24, "l"), (XR, ROWS[1] + 24, "r"), (XL - 56, ROWS[2] + 24, "l")]):
        tw = fb.getlength(label) / S
        x0 = bx if anchor == "l" else bx - tw - 24
        d.rounded_rectangle([x0 * S, by * S, (x0 + tw + 24) * S, (by + 26) * S], radius=13 * S, outline=rgba(colour), width=2 * S)
        d.text(((x0 + 12) * S, (by + 3) * S), label, font=fb, fill=rgba(INK))
    # footer: what S, M and L mean
    ff = font("regular", 14)
    d.text((56 * S, (H - 34) * S), "Effort:  S hours  ·  M days  ·  L weeks", font=ff, fill=rgba(DIM))
    tail = "docs/roadmap.md"
    d.text(((W - 56) * S - ff.getlength(tail), (H - 34) * S), tail, font=ff, fill=rgba(DIM))
    return im


def card_layer(it):
    """One item's card, with its stem down to the path, on a transparent layer the size of the picture."""
    im = Image.new("RGBA", (W * S, H * S), (0, 0, 0, 0))
    d = ImageDraw.Draw(im)
    w, x, y = it["w"], it["x"], it["y"]
    x0, y1 = x - w / 2, y - 26
    y0 = y1 - CARD_H
    d.line([(x * S, y1 * S), (x * S, (y - 10) * S)], fill=rgba(it["colour"], 200), width=2 * S)
    d.rounded_rectangle([x0 * S, y0 * S, (x0 + w) * S, y1 * S], radius=12 * S, fill=rgba(CARD), outline=rgba(it["colour"], 170), width=2 * S)
    fn, ft, fe = font("semibold", 13), font("semibold", 16), font("regular", 13)
    d.text(((x0 + 14) * S, (y0 + 10) * S), f"{it['n']:02d}", font=fn, fill=rgba(it["colour"]))
    lines = wrap(it["title"], ft, (w - 28) * S)[:2]
    for i, ln in enumerate(lines):
        d.text(((x0 + 14) * S, (y0 + 28 + i * 21) * S), ln, font=ft, fill=rgba(INK))
    eff = f"{it['effort']} · {EFFORT[it['effort']]}"
    ew = fe.getlength(eff) / S
    d.text(((x0 + w - 14 - ew) * S, (y0 + 10) * S), eff, font=fe, fill=rgba(SOFT))
    return im


def lit_path_layer(d_to):
    """The path in its phase colours, up to distance d_to."""
    im = Image.new("RGBA", (W * S, H * S), (0, 0, 0, 0))
    d = ImageDraw.Draw(im)
    for (x0, y0), (x1, y1), dd in zip(PTS, PTS[1:], DIST):
        if dd > d_to:
            break
        d.line([(x0 * S, y0 * S), (x1 * S, y1 * S)], fill=rgba(phase_at(dd)), width=6 * S)
    if d_to >= TOTAL - 1:  # the token has arrived: light the arrow head too
        ex, ey = PTS[-1]
        d.polygon([((ex + 18) * S, ey * S), ((ex - 4) * S, (ey - 14) * S), ((ex - 4) * S, (ey + 14) * S)], fill=rgba(PHASES[2][1]))
    return im


def down(im):
    return im.resize((W, H), Image.LANCZOS)


def dot(canvas, it, lit):
    d = ImageDraw.Draw(canvas)
    x, y, r = it["x"], it["y"], 9
    if lit:
        d.ellipse([x - r - 4, y - r - 4, x + r + 4, y + r + 4], fill=rgba(it["colour"], 70))
        d.ellipse([x - r, y - r, x + r, y + r], fill=rgba(it["colour"]), outline=rgba(INK), width=2)
    else:
        d.ellipse([x - r, y - r, x + r, y + r], fill=rgba(BG), outline=rgba(DIM), width=2)


def bead_sprite():
    size = 64
    im = Image.new("RGBA", (size * S, size * S), (0, 0, 0, 0))
    d = ImageDraw.Draw(im)
    c = size * S / 2
    d.ellipse([c - 22 * S, c - 22 * S, c + 22 * S, c + 22 * S], fill=rgba(BLUE, 90))
    im = im.filter(ImageFilter.GaussianBlur(7 * S))
    d = ImageDraw.Draw(im)
    d.ellipse([c - 9 * S, c - 9 * S, c + 9 * S, c + 9 * S], fill=rgba("#d6eaff"), outline=rgba(BLUE), width=3 * S)
    return im.resize((size, size), Image.LANCZOS)


def main():
    OUT.mkdir(parents=True, exist_ok=True)
    base = down(base_layer())
    cards = [down(card_layer(it)) for it in ITEMS]
    bead = bead_sprite()

    frames, durations = [], []
    n_move, fade = 78, 6
    lit_cache = {}
    settle = 8  # frames after the token arrives, so the last cards finish fading in
    steps = [None] + list(range(n_move + 1 + settle))  # a first frame with nothing lit
    for k in steps:
        if k is None:
            dist = -1.0
        else:
            t = min(1.0, k / n_move)
            dist = TOTAL * (0.5 - 0.5 * math.cos(math.pi * t))  # ease in and out
            if k > n_move:  # settling: keep fading the last cards in
                dist = TOTAL + (k - n_move) * TOTAL / n_move
        canvas = base.copy()
        key = int(min(dist, TOTAL) // 6) + (1 if dist >= TOTAL - 1 else 0) * 100000
        if dist > 0:
            if key not in lit_cache:
                lit_cache[key] = down(lit_path_layer(min(dist, TOTAL)))
            canvas.alpha_composite(lit_cache[key])
        for it, card in zip(ITEMS, cards):
            passed = dist >= it["d"]
            if passed:
                # fade in over the next few frames: how far past the item the token is, in frames' worth of path
                frac = 1.0 if k == steps[-1] else min(1.0, (dist - it["d"]) / (TOTAL / n_move * fade) + 0.25)
                layer = card if frac >= 1 else Image.blend(Image.new("RGBA", card.size, (0, 0, 0, 0)), card, frac)
                canvas.alpha_composite(layer)
            dot(canvas, it, passed)
        if k is not None:
            bx, by = at(dist)  # past the end it rests at the arrow
            canvas.alpha_composite(bead, (int(bx - bead.width / 2), int(by - bead.height / 2)))
        frames.append(canvas)
        durations.append(700 if k is None else 3600 if k == steps[-1] else 42)

    final = frames[-1].convert("RGB")
    final.save(OUT / "roadmap-timeline.png", optimize=True)
    # One palette for every frame (taken from the last frame, plus the bead), so the GIF doesn't flicker.
    probe = final.copy()
    probe.paste(bead.convert("RGB"), (0, 0))
    pal = probe.quantize(colors=255, method=Image.Quantize.MEDIANCUT)
    gif = [f.convert("RGB").quantize(palette=pal, dither=Image.Dither.NONE) for f in frames]
    gif[0].save(OUT / "roadmap-timeline.gif", save_all=True, append_images=gif[1:], duration=durations, loop=0,
                optimize=True, disposal=1)
    for name in ("roadmap-timeline.png", "roadmap-timeline.gif"):
        p = OUT / name
        print(f"{p.relative_to(ROOT)}  {p.stat().st_size / 1024:.0f} KB")


if __name__ == "__main__":
    main()
