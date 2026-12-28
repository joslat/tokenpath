"""What a container image asks of the GPU driver, read from its config, against what this driver offers.

Usage: python3 needs.py image.json DRIVER_CUDA   (DRIVER_CUDA as nvidia-smi prints it, e.g. 12.6)
image.json is `docker buildx imagetools inspect IMAGE --format '{{json .Image}}'`: the image's config, without its layers.
"""
import json
import re
import sys

img = json.load(open(sys.argv[1]))
cfg = (img.get("linux/amd64") or img)["config"]
env = dict(e.split("=", 1) for e in cfg.get("Env", []) if "=" in e)
# NVIDIA_REQUIRE_CUDA is checked by the NVIDIA Container Toolkit before the container starts.
# Space-separated alternatives: "cuda>=X" or "brand=B,driver>=N,driver<M" (a data-centre driver plus the forward-compatibility package).
req = env.get("NVIDIA_REQUIRE_CUDA", "").split()
need = next((r for r in req if r.startswith("cuda>=")), None)
print("image is built on CUDA", env.get("CUDA_VERSION", "?"))
if need is None:
    print("image states no CUDA requirement")
    print("summary: the image states no CUDA requirement, so Docker starts it and NIM judges the card")
    print("verdict: new enough")
    sys.exit(0)
print("image needs:", need)
branches = sorted({m.group(1) for r in req for m in [re.search(r"driver>=(\d+)", r)] if m})
if branches:
    print("exceptions: data-centre driver branches", ", ".join(branches), "with NVIDIA's forward-compatibility package, which GeForce cards can't use")
drv = sys.argv[2] if len(sys.argv) > 2 else ""
print("your driver supports CUDA", drv or "?")


def ver(s):
    return tuple(int(x) for x in re.findall(r"\d+", s))


want = need[len("cuda>="):]
if drv and ver(drv) >= ver(want):
    print(f"summary: my driver offers CUDA {drv}, enough for the image's {want}, so Docker starts it and NIM judges the card")
    print("verdict: new enough")
else:
    print(f"summary: Docker refuses to start it, because the image needs CUDA {want} and my driver offers {drv or 'less'}")
    print(f"verdict: too old (Docker would stop with: unsatisfied condition: {need})")
