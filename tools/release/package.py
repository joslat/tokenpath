"""Builds Tokenpath ready to run on Windows: the app published self-contained (no .NET install needed), with the
content, the lab tools and the community folder beside it, in one zip.

    python tools/release/package.py                       # dist/tokenpath-0.0.0-dev-win-x64.zip
    python tools/release/package.py --version 0.3.0       # dist/tokenpath-0.3.0-win-x64.zip
    python tools/release/package.py --out C:/somewhere

The release workflow (.github/workflows/release.yml) runs this same script, so a local build and a release match.

The zip holds one folder:
    Tokenpath.cmd      the launcher (Tokenpath calculator, Tokenpath observe, Tokenpath lab5 open a page)
    app/               the published app; it finds content/ by walking up from its own folder
    content/ tools/ community/ docs/ README.md CONTRIBUTING.md LICENSE NOTICE
Only files git tracks are copied, as they are in your working tree, so untracked files (your saved results, notes,
caches) never end up in the download; it warns about uncommitted changes, including the app's sources in src/,
which are built as they are. It needs git and a clone.
Your runs and notebooks go to runs/ in that folder, as in a clone.
"""
import argparse
import re
import shutil
import subprocess
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
PROJECT = ROOT / "src" / "InferenceLabs" / "InferenceLabs.csproj"
RID = "win-x64"
# tools/ for building and checking the repo, not for running labs: left out of the download.
DEV_TOOLS = {"labgen", "docshots", "ci", "release", "verify"}
LAUNCHER = r"""@echo off
rem Tokenpath (LLM Inference Performance Lab), ready to run: no .NET install needed.
rem
rem   Tokenpath                opens Start here (Setup first while something blocks Lab 1)
rem   Tokenpath calculator     opens the Calculator
rem   Tokenpath observe        opens Observe
rem   Tokenpath lab5           opens a lab: lab1 ... lab12 (or setup)
setlocal
cd /d "%~dp0"
set "PAGE=%~1"
if /i "%PAGE%"=="observatory" set "PAGE=observe"
if defined PAGE (
  start "" "app\InferenceLabs.exe" --lab %PAGE%
) else (
  start "" "app\InferenceLabs.exe"
)
"""


def version_ok(v: str) -> bool:
    return re.fullmatch(r"\d+\.\d+\.\d+(-[0-9A-Za-z.]+)?", v) is not None


def copy_tracked(folder: str, stage: Path, skip_top: set[str] = frozenset()) -> None:
    """The files git tracks under folder (minus its top-level entries in skip_top), copied into stage."""
    r = subprocess.run(["git", "-C", str(ROOT), "ls-files", "-z", "--", folder], capture_output=True, check=True)
    for rel in filter(None, r.stdout.decode("utf-8").split("\0")):
        parts = Path(rel).parts
        if len(parts) > 1 and parts[1] in skip_top:
            continue
        src = ROOT / rel
        if not src.is_file():
            continue                             # deleted in the working tree but not yet committed
        dst = stage / rel
        dst.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(src, dst)


SHIPPED = ["content", "community", "docs", "tools", "README.md", "CONTRIBUTING.md", "LICENSE", "NOTICE"]
# The app is published from the working tree's sources: their changes ship too.
CHECKED = [*SHIPPED, "src"]


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--version", default="0.0.0-dev", help="semantic version, such as 0.3.0 (default 0.0.0-dev)")
    ap.add_argument("--out", default=str(ROOT / "dist"), help="folder for the zip (default dist/ in the repo)")
    a = ap.parse_args()
    if not version_ok(a.version):
        print(f"--version must look like 0.3.0 or 0.3.0-rc.1, not {a.version!r}")
        return 2

    try:
        st = subprocess.run(["git", "-C", str(ROOT), "status", "--porcelain", "--", *CHECKED], capture_output=True, text=True)
    except OSError:
        print("git isn't on PATH: this ships only the files git tracks, so it needs git and a clone of the repository.")
        return 2
    if st.returncode != 0:
        print("git couldn't read this folder (it ships only the files git tracks, so it needs a clone): " + st.stderr.strip())
        return 2
    dirty = st.stdout.strip()
    if dirty:
        # Untracked files under src/ are compiled into the app; elsewhere they're left out of the zip.
        print("Note: uncommitted changes. Under src/ they're built into the app; other tracked files ship as they are now;"
              " untracked files (??) outside src/ stay out of the zip:\n  " + dirty.replace("\n", "\n  "))

    out = Path(a.out).resolve()
    name = f"tokenpath-{a.version}-{RID}"
    stage = out / name
    if stage.exists():
        shutil.rmtree(stage)                     # only this build's own folder inside --out
    out.mkdir(parents=True, exist_ok=True)

    print(f"Publishing the app for {RID}, self-contained...")
    r = subprocess.run(["dotnet", "publish", str(PROJECT), "-c", "Release", "-r", RID, "--self-contained", "true",
                        f"-p:Version={a.version}", "-p:DebugType=none", "-p:SatelliteResourceLanguages=en",
                        "-o", str(stage / "app"), "-nologo", "-v", "q"])
    if r.returncode != 0:
        print("dotnet publish failed: its errors are above.")
        return r.returncode

    for folder in ("content", "community", "docs"):
        copy_tracked(folder, stage)
    copy_tracked("tools", stage, skip_top=DEV_TOOLS)
    for f in ("README.md", "CONTRIBUTING.md", "LICENSE", "NOTICE"):
        shutil.copy2(ROOT / f, stage / f)
    (stage / "Tokenpath.cmd").write_bytes(LAUNCHER.replace("\n", "\r\n").encode("ascii"))

    # Everything a lab's command runs from tools/ must be in the download.
    missing = []
    for lab in sorted((ROOT / "content" / "labs").glob("*.json")):
        for ref in set(re.findall(r"tools/[A-Za-z0-9_./-]*[A-Za-z0-9_]", lab.read_text(encoding="utf-8"))):
            if not (stage / ref).exists():
                missing.append(f"{lab.name}: {ref}")
    for must in ("app/InferenceLabs.exe", "content/labs/catalog.json", "Tokenpath.cmd"):
        if not (stage / must).exists():
            missing.append(must)
    # And everything the README links to, so its links work in the unzipped folder.
    for link in re.findall(r"\]\(([^)\s]+)\)", (ROOT / "README.md").read_text(encoding="utf-8")):
        target = link.split("#")[0]
        if target and not re.match(r"[a-z]+:", target) and not (stage / target).exists():
            missing.append(f"README.md links to {target}")
    if missing:
        print("Missing from the package:\n  " + "\n  ".join(missing))
        return 1

    zip_path = Path(shutil.make_archive(str(out / name), "zip", root_dir=out, base_dir=name))
    shutil.rmtree(stage)
    print(f"{zip_path} ({zip_path.stat().st_size / 1e6:.0f} MB)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
