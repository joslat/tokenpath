"""Renders the screenshots in docs/tour and draws the numbered overlays on them.

    python tools/docshots/make_shots.py --runs <runs folder>            # every shot
    python tools/docshots/make_shots.py --runs <runs folder> --only labs-step,observe

Each shot in shots.json opens one page of the app in its snapshot mode (no window, nothing saved), which also writes
where every named control sits (the Calculator's x:Names, and the "Tour..." names on the other pages). The overlays are drawn from those positions, so they follow the layout
when it changes: a mark whose control isn't on the page is an error, not a box in the wrong place.

The runs are copied to a temporary folder first and scrubbed: your Windows and Ubuntu user names become "you", in
paths and on their own, and the copy is checked for them again before anything is rendered. Build the app first
(dotnet build src/InferenceLabs); the screenshots use whatever build is in bin/Debug.
"""
import argparse
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
from pathlib import Path

from PIL import Image, ImageDraw, ImageFilter, ImageFont

ROOT = Path(__file__).resolve().parents[2]
HERE = Path(__file__).resolve().parent
EXE = ROOT / "src" / "InferenceLabs" / "bin" / "Debug" / "net10.0" / "InferenceLabs.exe"
# Files the scrub leaves alone (pictures and archives). Everything else is scrubbed and re-checked as bytes,
# whatever its extension or encoding.
BINARY_EXT = {".png", ".jpg", ".jpeg", ".gif", ".ico", ".gz", ".zip", ".tar", ".bin", ".pt", ".safetensors", ".pdf", ".whl"}
# Names that are also ordinary words or keys in the runs ("max" is an AIPerf stat): only their paths are scrubbed.
COMMON_WORDS = {"max", "min", "mean", "avg", "std", "test", "user", "admin", "data", "home", "dev", "run", "runs", "lab",
                "model", "server", "client", "token", "you", "root", "ubuntu", "vllm", "main", "local", "guest", "owner"}
KEY_RX = re.compile(rb"nvapi-[A-Za-z0-9_\-]{20,}|hf_[A-Za-z0-9]{30,}|sk-[A-Za-z0-9]{20,}")

MARK = (255, 194, 51)        # amber: stands apart from the app's own green
MARK_INK = (24, 20, 8)
RING = (12, 14, 10)


# ---------------------------------------------------------------- scrubbing

def user_names():
    """Your Windows user name, profile folder and Ubuntu user name (from the distro the app uses)."""
    names = set()
    for v in (os.environ.get("USERNAME"), os.environ.get("USER"), Path.home().name):
        if v:
            names.add(v)
            names.add(v.split(".")[0])  # name.DOMAIN, name.000
    distro = os.environ.get("INFERENCELABS_WSL_DISTRO") or "Ubuntu-24.04"
    try:
        out = subprocess.run(["wsl.exe", "-d", distro, "--exec", "whoami"], capture_output=True, text=True, timeout=90)
        if out.returncode == 0 and out.stdout.strip():
            names.add(out.stdout.strip())
        else:
            print(f"warning: couldn't read your Ubuntu user name from {distro}: /home/<name> paths are still scrubbed")
    except (OSError, subprocess.TimeoutExpired):
        print(f"warning: couldn't reach {distro} for your Ubuntu user name: /home/<name> paths are still scrubbed")
    return {n for n in names if n and n.lower() not in {"root", "you", "user", "vllm", "ubuntu"}}


def root_forms():
    """The repo's path as runs record it, each with its neutral stand-in: Windows (\\, / and JSON's \\\\) and WSL."""
    win = str(ROOT)
    drive, rest = win[0].lower(), win[2:].replace("\\", "/")
    return [(win.replace("\\", "\\\\"), "C:\\\\tokenpath"), (win, "C:\\tokenpath"), (win.replace("\\", "/"), "C:/tokenpath"),
            (f"/mnt/{drive}{rest}", "/mnt/c/tokenpath")]


# A Windows profile folder, up to the name: "C:\\Users\\", "c:/users/", JSON's "C:\\\\Users\\\\", "/mnt/c/Users/".
# Lowercase "users" counts only after a drive ("c:", WSL's "/mnt/c/", Git Bash's "/c/"); after any other slash
# only "Users" does, so a URL's "/api/users/x" is left alone.
SEP = r"(?:\\\\|[\\/])"
USERS = rf"(?:[A-Za-z]:{SEP}+(?i:users)|/mnt/[A-Za-z]/(?i:users)|/[A-Za-z]/(?i:users)|{SEP}Users){SEP}+"


def scrub_copy(src, dst, names):
    """Copies src to dst, replacing the repo's path and the user names in every text file. Returns how many files changed."""
    # Not the app's working files: an open window's lock, an import's stage, the backups.
    shutil.copytree(src, dst, ignore=shutil.ignore_patterns(".app-*.lock", ".import-*", "backups"))
    pats = [(re.compile(re.escape(f), re.I), rep.replace("\\", "\\\\")) for f, rep in root_forms()]
    # The verification harness's output folder (tools/verify), shown as the app's own runs folder.
    pats.append((re.compile(r"/tmp/il-v/r\d+/"), "runs/"))
    # Known names first, whole, so a name with a space ("Users\John Smith") goes in one piece. "\\?/" also
    # matches JSON's escaped slash ("\/home\/name").
    for n in sorted(names, key=len, reverse=True):
        e = re.escape(n)
        pats += [(re.compile(rf"(\\?/home\\?/){e}(?=[\\/\s\"']|$)", re.I), r"\1you"),
                 (re.compile(rf"({USERS}){e}(?=[\\/\s\"']|$)", re.I), r"\1you")]
    # Then any home or profile folder, whoever it belongs to: these are safe to replace at any length.
    # Service accounts (vllm in a NIM's --home-dir, root) aren't people: they stay.
    pats += [(re.compile(r"(\\?/home\\?/)(?!(?:you|vllm|root|nobody)(?=[/\\\s\"'$]|$))[^/\\\s\"'$]+", re.I), r"\1you"),
             (re.compile(rf"({USERS})(?!you\b|Public\b|Default\b)[^\\/\s\"']+"), r"\1you")]
    bare = [n for n in names if len(n) >= 3 and n.lower() not in COMMON_WORDS]
    for n in sorted(names - set(bare)):
        print(f"note: '{n}' is short or an ordinary word: only paths with it are scrubbed, not the bare word")
    for n in sorted(bare, key=len, reverse=True):
        pats.append((re.compile(rf"\b{re.escape(n)}\b", re.I), "you"))
    changed = 0
    for p in Path(dst).rglob("*"):
        if not p.is_file() or p.suffix.lower() in BINARY_EXT or p.stat().st_size > 256 * 1024 * 1024:
            continue
        raw = p.read_bytes()
        # surrogateescape round-trips any byte, so a file that isn't valid UTF-8 is still scrubbed, not skipped.
        s = raw.decode("utf-8", "surrogateescape")
        t = s
        for rx, rep in pats:
            t = rx.sub(rep, t)
        if t != s:
            p.write_bytes(t.encode("utf-8", "surrogateescape"))  # bytes: line endings stay as they were
            changed += 1
    # Check again: nothing may still carry a name, or the folders above the repo, in a text file or in a file name.
    # Every file, as bytes, whatever its extension: a name, a folder above the repo, a key or this PC's name.
    left = []
    common = {"git", "src", "code", "repos", "source", "projects", "dev", "work", "users", "home", "documents"}
    parents = [p for p in ROOT.parent.parts[1:] if len(p) >= 3 and p.lower() not in common]
    words = [n for n in bare] + parents + [h for h in [os.environ.get("COMPUTERNAME")] if h and len(h) >= 3]
    paths = [rf"/home\\?/{re.escape(n)}\b" for n in names] + [rf"Users(?:\\\\|[\\/])+{re.escape(n)}\b" for n in names]
    # A name with a space: its parts on their own are checked too ("Smith" left behind by a half-scrubbed path).
    words += [part for n in names if " " in n for part in n.split() if len(part) >= 3 and part.lower() not in COMMON_WORDS]
    # A name glued to other letters ("alicia_dev", "aliciasmith") isn't replaced: a guess could mangle ordinary text.
    # It stops the run instead, for names of 5 letters or more (shorter ones hide inside too many ordinary words).
    glued = [rf"{re.escape(n)}" for n in bare if len(n) >= 5]
    pattern = "|".join([rf"\b{re.escape(w)}\b" for w in words] + paths + glued)
    rx = re.compile(pattern.encode(), re.I) if pattern else None
    for p in Path(dst).rglob("*"):
        if rx and rx.search(p.name.encode("utf-8", "surrogateescape")):
            left.append(f"{p} (its name)")
        elif p.is_file() and p.suffix.lower() not in BINARY_EXT:
            raw = p.read_bytes()
            if rx and rx.search(raw):
                left.append(str(p))
            elif KEY_RX.search(raw):
                left.append(f"{p} (something that looks like a key)")
    if left:
        sys.exit(f"scrub failed: {len(left)} files still carry a name, a key or this PC's name, e.g. {left[0]}")
    return changed


def relink(runs):
    """Points every run in the copied notebooks at its folder in the copy, as runs/<lab>/<step>/<time> (relative to the
    root the app is given), so the screenshots show short paths and never the folder the runs came from."""
    rx = re.compile(r"[\\/](lab\d+)[\\/]([^\\/]+)[\\/]([^\\/]+)[\\/]?$")
    fixed = 0
    for nbf in Path(runs).glob("lab*/notebook.json"):
        nb = json.loads(nbf.read_text(encoding="utf-8"))
        for r in nb.get("Runs", []):
            m = rx.search(r.get("RunDir") or "")
            if m and (Path(runs) / m[1] / m[2] / m[3]).is_dir():
                rel = f"runs/{m[1]}/{m[2]}/{m[3]}"
                if r["RunDir"] != rel:
                    r["RunDir"] = rel
                    fixed += 1
        nbf.write_text(json.dumps(nb, ensure_ascii=False, indent=1), encoding="utf-8")
    return fixed


# ---------------------------------------------------------------- rendering

def render(shot, root, runs, out_png, out_layout):
    args = [str(EXE), "--root", str(root), "--runs", str(runs), "--lab", shot["page"],
            "--width", str(shot.get("width", 1500)), "--height", str(shot.get("height", 1000)),
            "--snapshot", str(out_png), "--layout", str(out_layout)]
    # "checks": "local" runs Setup's local checks first, so its rows and its card are today's, not a saved file's.
    for key in ("tab", "scroll", "ready", "replay", "pin", "observe", "calc", "tour", "checks"):
        if shot.get(key) not in (None, ""):
            args += [f"--{key}", str(shot[key])]
    r = subprocess.run(args, capture_output=True, text=True, timeout=600)
    # Exit code 2: the picture was taken but an option (a pin, a replay, a calculator step) wasn't applied.
    if r.returncode != 0 or not out_png.exists():
        sys.exit(f"{shot['id']}: the app's snapshot failed ({r.returncode}): {r.stderr.strip()[-400:]}")
    return json.loads(out_layout.read_text(encoding="utf-8"))


# ---------------------------------------------------------------- drawing

def font(size, bold=True):
    names = (["segoeuib.ttf", "arialbd.ttf", "DejaVuSans-Bold.ttf"] if bold else ["segoeui.ttf", "arial.ttf", "DejaVuSans.ttf"])
    for n in names:
        for d in (Path(os.environ.get("WINDIR", "C:/Windows")) / "Fonts", Path("/usr/share/fonts/truetype/dejavu")):
            if (d / n).exists():
                return ImageFont.truetype(str(d / n), size)
    return ImageFont.load_default()


def find(layout, target, shot_id):
    """A control's [x, y, w, h] in the window; a list of names gives the box around all of them."""
    items = layout.get("items", {})
    names = target if isinstance(target, list) else [target]
    boxes = []
    for t in names:
        if t not in items:
            stem = t.split("_")[0]
            near = ", ".join(sorted(k for k in items if k.startswith(stem))[:10])
            sys.exit(f"{shot_id}: no control named '{t}' on this page" + (f" (on the page: {near})" if near else ""))
        boxes.append(items[t])
    x0 = min(b[0] for b in boxes); y0 = min(b[1] for b in boxes)
    x1 = max(b[0] + b[2] for b in boxes); y1 = max(b[1] + b[3] for b in boxes)
    return [x0, y0, x1 - x0, y1 - y0]


def annotate(raw_png, layout, shot, out_path):
    img = Image.open(raw_png).convert("RGB")
    # Crop first, to a control or a rectangle, so a detail shot keeps the app's own size.
    ox, oy = 0, 0
    if c := shot.get("crop"):
        if isinstance(c, dict):
            x, y, w, h = find(layout, c["target"], shot["id"])
            pad = c.get("pad", 28)
            x, y, w, h = x - pad, y - pad - c.get("top", 0), w + 2 * pad, h + 2 * pad + c.get("top", 0) + c.get("bottom", 0)
        else:
            x, y, w, h = c
        x0, y0 = max(0, int(x)), max(0, int(y))
        x1, y1 = min(img.width, int(x + w)), min(img.height, int(y + h))
        img = img.crop((x0, y0, x1, y1))
        ox, oy = x0, y0
    scale = min(1.0, shot.get("out_width", img.width) / img.width)
    if scale < 1:
        img = img.resize((round(img.width * scale), round(img.height * scale)), Image.LANCZOS)

    def box(target):
        x, y, w, h = find(layout, target, shot["id"])
        return [(x - ox) * scale, (y - oy) * scale, (x - ox + w) * scale, (y - oy + h) * scale]

    marks = shot.get("marks", [])
    boxes = [box(m["target"]) for m in marks]
    for b, m in zip(boxes, marks):  # a mark must sit in the picture, not pinned to its edge
        if b[2] <= 0 or b[3] <= 0 or b[0] >= img.width or b[1] >= img.height:
            sys.exit(f"{shot['id']}: mark {m['n']} ({m['target']}) is outside the picture")
    pad = 5

    # Dim what isn't marked, so the marked parts read first.
    if (dim := shot.get("dim", 0.3)) > 0 and boxes:
        dark = Image.new("RGB", img.size, (0, 0, 0))
        shade = Image.blend(img, dark, dim)
        hole = Image.new("L", img.size, 0)
        hd = ImageDraw.Draw(hole)
        for b, m in zip(boxes, marks):
            if not m.get("no_box"):
                hd.rounded_rectangle([b[0] - pad, b[1] - pad, b[2] + pad, b[3] + pad], radius=10, fill=255)
        img = Image.composite(img, shade, hole)

    d = ImageDraw.Draw(img)
    f_num, f_lab = font(19), font(16)
    r = 15
    # Boxes first, then every badge and label on top, so no outline crosses a label.
    for b, m in zip(boxes, marks):
        if not m.get("no_box"):
            d.rounded_rectangle([b[0] - pad, b[1] - pad, b[2] + pad, b[3] + pad], radius=10, outline=MARK, width=3)
    for b, m in zip(boxes, marks):
        x0, y0, x1, y1 = b[0] - pad, b[1] - pad, b[2] + pad, b[3] + pad
        # The badge sits on the box's corner (or where the mark says), kept inside the picture.
        corner = m.get("at", "tl")
        cx = {"tl": x0, "tr": x1, "bl": x0, "br": x1, "l": x0, "r": x1}.get(corner, x0)
        cy = {"tl": y0, "tr": y0, "bl": y1, "br": y1, "l": (y0 + y1) / 2, "r": (y0 + y1) / 2}.get(corner, y0)
        cx = min(max(cx, r + 3), img.width - r - 3)
        cy = min(max(cy, r + 3), img.height - r - 3)
        d.ellipse([cx - r - 2, cy - r - 2, cx + r + 2, cy + r + 2], fill=RING)
        d.ellipse([cx - r, cy - r, cx + r, cy + r], fill=MARK)
        n = str(m["n"])
        d.text((cx, cy + 1), n, font=f_num, fill=MARK_INK, anchor="mm")
        if label := m.get("label"):
            # The label runs along the edge into the box: rightwards from a left corner, leftwards from a right one,
            # so it covers the box's own margin, not its neighbour. "side": "out" puts it just outside the edge instead.
            tw = d.textlength(label, font=f_lab)
            right = corner in ("tr", "br", "r")
            lx = cx - r - 6 - tw - 18 if right else cx + r + 6
            if lx < 4 or lx + tw + 18 > img.width - 4:
                lx = cx + r + 6 if right else cx - r - 6 - tw - 18
            ly = cy - 13
            if m.get("side") == "out":
                if corner in ("l", "r"):    # beside the box, outward
                    lx = cx + r + 6 if right else cx - r - 6 - tw - 18
                else:                       # above or below the box, along its edge
                    ly = y0 - 30 if corner in ("tl", "tr") else y1 + 4
                    lx = x1 - tw - 18 if right else x0
            ly += m.get("dy", 0)
            d.rounded_rectangle([lx, ly, lx + tw + 18, ly + 26], radius=13, fill=RING)
            d.rounded_rectangle([lx + 1, ly + 1, lx + tw + 17, ly + 25], radius=12, fill=MARK)
            d.text((lx + 9, ly + 13), label, font=f_lab, fill=MARK_INK, anchor="lm")
    out_path.parent.mkdir(parents=True, exist_ok=True)
    # 256 colours, no dithering: a third of the size, and screenshots of a flat UI look the same.
    img.convert("RGB").quantize(colors=256, method=Image.Quantize.MEDIANCUT, dither=Image.Dither.NONE).save(out_path, optimize=True)
    return img.size


# ---------------------------------------------------------------- main

def main():
    ap = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    ap.add_argument("--runs", default=str(ROOT / "runs"), help="runs folder to show (it is copied and scrubbed first)")
    ap.add_argument("--only", help="comma-separated shot ids")
    ap.add_argument("--keep", action="store_true", help="keep the temporary folder and the raw renders")
    a = ap.parse_args()
    if not EXE.exists():
        sys.exit(f"build the app first: {EXE} doesn't exist")
    shots = json.loads((HERE / "shots.json").read_text(encoding="utf-8"))
    if a.only:
        want = set(a.only.split(","))
        shots = [s for s in shots if s["id"] in want]
        if missing := want - {s["id"] for s in shots}:
            sys.exit(f"no shot named {', '.join(sorted(missing))}")
    tmp = Path(tempfile.mkdtemp(prefix="tokenpath-shots-"))
    try:
        names = user_names()
        changed = scrub_copy(a.runs, tmp / "runs", names)
        linked = relink(tmp / "runs")
        shutil.copytree(ROOT / "content", tmp / "content")
        print(f"runs copied and scrubbed ({changed} files changed, {linked} run folders relinked)")
        for s in shots:
            raw, lay = tmp / f"{s['id']}.raw.png", tmp / f"{s['id']}.layout.json"
            layout = render(s, tmp, tmp / "runs", raw, lay)
            out = ROOT / s["out"]
            w, h = annotate(raw, layout, s, out)
            print(f"{s['id']}: {out.relative_to(ROOT).as_posix()} ({w}×{h})")
    finally:
        if a.keep:
            print("kept", tmp)
        else:
            shutil.rmtree(tmp, ignore_errors=True)


if __name__ == "__main__":
    main()
