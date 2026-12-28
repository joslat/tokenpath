"""Count a model's weights from its safetensors headers, without loading them, and work out its decode floor.

Usage: python3 weights.py <Org/Name> [bandwidth in GB/s]

A safetensors file starts with 8 bytes giving the length of a JSON header, and that header lists every tensor's
name, number type and shape. So the parameter count needs no GPU and no reading of the weights themselves.
"""
import json
import os
import pathlib
import struct
import sys

BYTES = {"BF16": 2, "F16": 2, "F32": 4, "F64": 8, "F8_E4M3": 1, "F8_E5M2": 1, "I8": 1, "U8": 1, "I16": 2, "I32": 4, "I64": 8}

model = sys.argv[1]
bandwidth = float(sys.argv[2]) if len(sys.argv) > 2 else 0.0
hub = pathlib.Path(os.environ.get("HF_HOME", pathlib.Path.home() / ".cache" / "huggingface")) / "hub"
snapshots = sorted((hub / ("models--" + model.replace("/", "--")) / "snapshots").glob("*"), key=lambda p: p.stat().st_mtime)
files = sorted(snapshots[-1].glob("*.safetensors")) if snapshots else []
if not files:
    print(f"weights not downloaded yet: station 6 downloads {model}. A 0.6B model in BF16 is about 1.2 GB.")
    sys.exit(0)

tensors = {}
for f in files:
    with open(f, "rb") as fh:
        length = struct.unpack("<Q", fh.read(8))[0]
        header = json.loads(fh.read(length))
    for name, t in header.items():
        if name == "__metadata__":
            continue
        count = 1
        for d in t["shape"]:
            count *= d
        tensors[name] = (count, BYTES.get(t["dtype"], 2), t["dtype"])

config = json.loads((snapshots[-1] / "config.json").read_text())
tied = bool(config.get("tie_word_embeddings")) and "lm_head.weight" in tensors and "model.embed_tokens.weight" in tensors
used = {n: v for n, v in tensors.items() if not (tied and n == "lm_head.weight")}
params = sum(c for c, _, _ in used.values())
nbytes = sum(c * b for c, b, _ in used.values())
on_disk = sum(f.stat().st_size for f in files)

print(f"{len(files)} weights file(s), {on_disk / 1e9:.2f} GB on disk, {len(tensors)} tensors in {', '.join(sorted({d for _, _, d in tensors.values()}))}")
if tied:
    c, b, _ = tensors["lm_head.weight"]
    print(f"lm_head.weight is in the file too ({c * b / 1e9:.2f} GB), but tie_word_embeddings is true: "
          "the output layer reuses the embedding matrix, so the engine keeps it once")
print(f"parameters: {params / 1e9:.3f} B, weights in GPU memory: {nbytes / 1e9:.2f} GB")
if bandwidth > 0:
    ms = nbytes / 1e9 / bandwidth * 1000
    print(f"decode floor: {nbytes / 1e9:.2f} GB / {bandwidth:.0f} GB/s = {ms:.2f} ms per token, at most {1000 / ms:.0f} tokens/s for one user")
