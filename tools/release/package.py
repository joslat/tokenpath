"""Builds Tokenpath ready to run on Windows or Linux: the app published self-contained (no .NET install needed), with
the content, the lab tools and the community folder beside it, in one archive.

    python tools/release/package.py                         # dist/tokenpath-0.0.0-dev-win-x64.zip
    python tools/release/package.py --version 0.3.0         # dist/tokenpath-0.3.0-win-x64.zip
    python tools/release/package.py --rid linux-x64         # dist/tokenpath-0.0.0-dev-linux-x64.tar.gz
    python tools/release/package.py --out C:/somewhere

The release workflow (.github/workflows/release.yml) runs this same script, so a local build and a release match.
A Linux package can be built on Windows too: the publish is cross-platform, and the archive sets the executable bits.

The archive holds one folder:
    Tokenpath.cmd      the launcher on Windows (Tokenpath calculator, Tokenpath observe, Tokenpath lab5 open a page)
    tokenpath.sh       the launcher on Linux (./tokenpath.sh calculator, and so on)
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
import tarfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
PROJECT = ROOT / "src" / "InferenceLabs" / "InferenceLabs.csproj"
RIDS = ("win-x64", "linux-x64")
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
LINUX_LAUNCHER = r"""#!/bin/sh
# Tokenpath (LLM Inference Performance Lab), ready to run: no .NET install needed.
#
#   ./tokenpath.sh               opens Start here (Setup first while something blocks Lab 1)
#   ./tokenpath.sh calculator    opens the Calculator
#   ./tokenpath.sh observe       opens Observe
#   ./tokenpath.sh lab5          opens a lab: lab1 ... lab12 (or setup)
# It opens the window in a session of its own (setsid -f) and returns: closing this terminal or pressing Ctrl-C in it
# leaves the app open. The app reads nothing from the terminal (with the terminal as its input, .NET would adjust it
# whenever a lab starts a command, and an app in the background is stopped for that). Its messages, if it fails to
# start, go to runs/tokenpath.log.
here=$(dirname -- "$(readlink -f -- "$0")")
app="$here/app/InferenceLabs"
# Already open, by you? (The folder's name is escaped: pgrep reads a regular expression.)
pat=$(printf '%s' "$app" | sed 's/[][\.*^$(){}+?|]/\\&/g')
if pgrep -u "$(id -u)" -f -x -- "$pat( .*)?" >/dev/null 2>&1; then
  echo "Tokenpath is already open: use that window."
  exit 0
fi
page=$1
[ "$page" = observatory ] && page=observe
mkdir -p "$here/runs"
log="$here/runs/tokenpath.log"
echo "--- $(date '+%Y-%m-%d %H:%M:%S') ./tokenpath.sh $page" >> "$log"
if [ -n "$page" ]; then
  setsid -f "$app" --lab "$page" < /dev/null >> "$log" 2>&1
else
  setsid -f "$app" < /dev/null >> "$log" 2>&1
fi
echo "Opening Tokenpath. If no window appears, see $log"
"""


def version_ok(v: str) -> bool:
    return re.fullmatch(r"\d+\.\d+\.\d+(-[0-9A-Za-z.]+)?", v) is not None


def copy_tracked(folder: str, stage: Path, skip_top: set[str] = frozenset(), executable: set[str] | None = None) -> None:
    """The files git tracks under folder (minus its top-level entries in skip_top), copied into stage. The ones git
    marks executable (mode 100755) are added to executable, as paths inside stage, for a Linux archive."""
    r = subprocess.run(["git", "-C", str(ROOT), "ls-files", "-s", "-z", "--", folder], capture_output=True, check=True)
    for entry in filter(None, r.stdout.decode("utf-8").split("\0")):
        meta, rel = entry.split("\t", 1)
        parts = Path(rel).parts
        if len(parts) > 1 and parts[1] in skip_top:
            continue
        src = ROOT / rel
        if not src.is_file():
            continue                             # deleted in the working tree but not yet committed
        dst = stage / rel
        dst.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(src, dst)
        if executable is not None and meta.startswith("100755"):
            executable.add(rel)


def write_tar(stage: Path, path: Path, executable: set[str]) -> None:
    """A .tar.gz of stage with Unix modes set here, not read from the disk (Windows keeps no executable bits)."""
    def mode(info: tarfile.TarInfo) -> tarfile.TarInfo:
        rel = info.name.split("/", 1)[1] if "/" in info.name else ""
        info.uid = info.gid = 0
        info.uname = info.gname = ""
        info.mode = 0o755 if info.isdir() or rel in executable else 0o644
        return info
    with tarfile.open(path, "w:gz") as tar:
        tar.add(stage, arcname=stage.name, filter=mode)


SHIPPED = ["content", "community", "docs", "tools", "README.md", "CONTRIBUTING.md", "LICENSE", "NOTICE"]
# The app is published from the working tree's sources: their changes ship too.
CHECKED = [*SHIPPED, "src"]


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__.splitlines()[0])
    ap.add_argument("--version", default="0.0.0-dev", help="semantic version, such as 0.3.0 (default 0.0.0-dev)")
    ap.add_argument("--out", default=str(ROOT / "dist"), help="folder for the archive (default dist/ in the repo)")
    ap.add_argument("--rid", default="win-x64", choices=RIDS, help="the platform to build for (default win-x64)")
    a = ap.parse_args()
    linux = a.rid.startswith("linux")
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
    name = f"tokenpath-{a.version}-{a.rid}"
    stage = out / name
    if stage.exists():
        shutil.rmtree(stage)                     # only this build's own folder inside --out
    out.mkdir(parents=True, exist_ok=True)

    print(f"Publishing the app for {a.rid}, self-contained...")
    r = subprocess.run(["dotnet", "publish", str(PROJECT), "-c", "Release", "-r", a.rid, "--self-contained", "true",
                        f"-p:Version={a.version}", "-p:DebugType=none", "-p:SatelliteResourceLanguages=en",
                        "-o", str(stage / "app"), "-nologo", "-v", "q"])
    if r.returncode != 0:
        print("dotnet publish failed: its errors are above.")
        return r.returncode

    executable: set[str] = {"tokenpath.sh", "app/InferenceLabs", "app/createdump"}
    for folder in ("content", "community", "docs"):
        copy_tracked(folder, stage, executable=executable)
    copy_tracked("tools", stage, skip_top=DEV_TOOLS, executable=executable)
    for f in ("README.md", "CONTRIBUTING.md", "LICENSE", "NOTICE"):
        shutil.copy2(ROOT / f, stage / f)
    launcher = "tokenpath.sh" if linux else "Tokenpath.cmd"
    if linux:
        (stage / launcher).write_bytes(LINUX_LAUNCHER.encode("ascii"))
    else:
        (stage / launcher).write_bytes(LAUNCHER.replace("\n", "\r\n").encode("ascii"))

    # Everything a lab's command runs from tools/ must be in the download.
    missing = []
    for lab in sorted((ROOT / "content" / "labs").glob("*.json")):
        for ref in set(re.findall(r"tools/[A-Za-z0-9_./-]*[A-Za-z0-9_]", lab.read_text(encoding="utf-8"))):
            if not (stage / ref).exists():
                missing.append(f"{lab.name}: {ref}")
    for must in ("app/InferenceLabs" if linux else "app/InferenceLabs.exe", "content/labs/catalog.json", launcher):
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

    if linux:
        archive = out / f"{name}.tar.gz"
        write_tar(stage, archive, executable)
    else:
        archive = Path(shutil.make_archive(str(out / name), "zip", root_dir=out, base_dir=name))
    shutil.rmtree(stage)
    print(f"{archive} ({archive.stat().st_size / 1e6:.0f} MB)")
    return 0


if __name__ == "__main__":
    sys.exit(main())
