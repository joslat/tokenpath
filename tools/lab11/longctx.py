#!/usr/bin/env python3
"""Lab 11: long prompts on one GPU. What a prompt's length does to its first token, to every later token, and to the
other users of the same server.

Usage:
  python3 tools/lab11/longctx.py --port 8000 --model Qwen/Qwen3-1.7B --out runs/lab11/chunked/<time> [--long 15000]
          [--bandwidth 448] [--parts kv,ttft,decode,stall]

Prompts are random token ids sent to /v1/completions: their length is exact, and no two share their first block of
tokens, so vLLM's prefix cache never hits and every prompt is prefilled from scratch. Only the standard library is
used, so the system python3 runs it.

Parts:
  kv      the KV cache one token needs, from the model's config.json in the Hugging Face cache
  ttft    time to first token at 512 ... --long prompt tokens, one user, three tries each, and a fit
          TTFT = a + b*L + c*L^2: the L^2 part is attention, where each prompt token looks at every token before it
  decode  inter-token latency with a short prompt, then with 4,096 and --long tokens of context, against the time to
          read that much KV cache at --bandwidth
  stall   one user decoding while a second sends a --long prompt: the first user's longest pause between two tokens,
          three tries

Lines starting "result" are for the app's report; the others are for you. Everything printed is also in
<out>/longctx.json.
"""
import argparse
import glob
import http.client
import json
import os
import random
import statistics
import sys
import threading
import time

VOCAB_LO, VOCAB_HI = 1000, 150000   # ordinary tokens: Qwen3's special tokens start at 151,643


def ids(n, seed):
    """n random token ids. A different seed gives a different first block, so the prefix cache can't help."""
    r = random.Random(seed)
    return [r.randrange(VOCAB_LO, VOCAB_HI) for _ in range(n)]


def stream(port, body, on_chunk=None, timeout=900):
    """POST /v1/completions with stream on. Returns (time sent, the time of each chunk, usage)."""
    conn = http.client.HTTPConnection("127.0.0.1", port, timeout=timeout)
    t0 = time.perf_counter()
    conn.request("POST", "/v1/completions", json.dumps(body), {"Content-Type": "application/json"})
    resp = conn.getresponse()
    if resp.status != 200:
        raise RuntimeError(f"HTTP {resp.status}: {resp.read()[:300].decode('utf-8', 'replace')}")
    times, usage = [], None
    while True:
        line = resp.readline()
        if not line:
            break
        line = line.strip()
        if not line.startswith(b"data:"):
            continue
        data = line[5:].strip()
        if data == b"[DONE]":
            break
        ev = json.loads(data)
        if ev.get("usage"):
            usage = ev["usage"]
        if ev.get("choices"):
            t = time.perf_counter()
            times.append(t)
            if on_chunk:
                on_chunk(t)
    conn.close()
    return t0, times, usage


def request(model, prompt, max_tokens):
    return {"model": model, "prompt": prompt, "max_tokens": max_tokens, "temperature": 0, "ignore_eos": True,
            "stream": True, "stream_options": {"include_usage": True}}


def max_model_len(port, model):
    conn = http.client.HTTPConnection("127.0.0.1", port, timeout=30)
    conn.request("GET", "/v1/models")
    data = json.loads(conn.getresponse().read())
    conn.close()
    for m in data.get("data", []):
        if m.get("id") == model and m.get("max_model_len"):
            return int(m["max_model_len"])
    return None


def config_of(model):
    if os.path.isdir(model):
        paths = [os.path.join(model, "config.json")]
    else:
        home = os.environ.get("HF_HOME", os.path.expanduser("~/.cache/huggingface"))
        paths = sorted(glob.glob(os.path.join(home, "hub", "models--" + model.replace("/", "--"), "snapshots", "*", "config.json")))
    for p in paths:
        if os.path.exists(p):
            with open(p, encoding="utf-8") as f:
                return json.load(f)
    return None


def kv_part(model, long, out):
    c = config_of(model)
    if not c:
        print(f"kv: no config.json for {model} in the Hugging Face cache, skipped")
        return None
    layers, kv_heads = c["num_hidden_layers"], c.get("num_key_value_heads", c["num_attention_heads"])
    head_dim = c.get("head_dim") or c["hidden_size"] // c["num_attention_heads"]
    per = 2 * layers * kv_heads * head_dim * 2          # K and V, 2 bytes each (BF16, vLLM's default KV cache dtype)
    print(f"kv per token: {layers} layers x {kv_heads} KV heads x {head_dim} dims x 2 (K and V) x 2 bytes = {per:,} bytes ({per / 1024:.1f} KiB)")
    print(f"  {long:,} tokens of context: {per * long / 1e9:.2f} GB, read again at every decode step")
    print(f"result kv: {per / 1024:.1f} KiB per token, {per * long / 1e9:.2f} GB at {long} tokens")
    out["kv"] = {"layers": layers, "kv_heads": kv_heads, "head_dim": head_dim, "bytes_per_token": per}
    return per


def fit(points):
    """Least squares for y = a + b x + c x^2 (x in thousands of tokens). Returns (a, b, c)."""
    s = [[0.0] * 3 for _ in range(3)]
    r = [0.0] * 3
    for x, y in points:
        v = [1.0, x, x * x]
        for i in range(3):
            r[i] += v[i] * y
            for j in range(3):
                s[i][j] += v[i] * v[j]
    for i in range(3):                                   # Gaussian elimination with partial pivoting
        p = max(range(i, 3), key=lambda k: abs(s[k][i]))
        s[i], s[p], r[i], r[p] = s[p], s[i], r[p], r[i]
        for k in range(i + 1, 3):
            f = s[k][i] / s[i][i]
            for j in range(i, 3):
                s[k][j] -= f * s[i][j]
            r[k] -= f * r[i]
    x = [0.0] * 3
    for i in (2, 1, 0):
        x[i] = (r[i] - sum(s[i][j] * x[j] for j in range(i + 1, 3))) / s[i][i]
    return x


def ttft_part(port, model, long, out, seed):
    lengths = sorted({n for n in (512, 1024, 2048, 4096, 8192, long) if n <= long})
    rows, medians = {}, []
    for n in lengths:
        tries = []
        for k in range(3):
            t0, times, usage = stream(port, request(model, ids(n, seed + 1000 * n + k), 1))
            got = (usage or {}).get("prompt_tokens", n)
            tries.append((times[0] - t0) * 1000)
        p50 = statistics.median(tries)
        rows[n] = {"ttft_ms": tries, "prompt_tokens": got}
        medians.append((n / 1000, p50))
        print(f"ttft {n:,} tokens: p50 {p50:,.1f} ms (tries: {', '.join(f'{t:,.1f}' for t in tries)}), {n / p50 * 1000:,.0f} prompt tokens/s")
        print(f"result ttft {n}: {p50:.1f} ms")
    print(f"result ttft long: {dict(medians)[long / 1000]:.1f} ms")   # the report's last row, whatever the length
    a, b, c = fit(medians)
    xl = long / 1000
    whole = a + b * xl + c * xl * xl
    share = max(0.0, c * xl * xl / whole * 100) if whole > 0 else 0.0
    short = [(x, y) for x, y in medians if x <= 4.096]
    lin = None
    if len(short) >= 2:                                   # a straight line through the short prompts, extended
        mx = statistics.mean(x for x, _ in short); my = statistics.mean(y for _, y in short)
        sl = sum((x - mx) * (y - my) for x, y in short) / sum((x - mx) ** 2 for x, _ in short)
        lin = my + sl * (xl - mx)
    print(f"fit: TTFT = {a:.1f} ms + {b:.1f} ms per 1,000 tokens + {c:.2f} ms per (1,000 tokens)^2")
    print(f"  at {long:,} tokens the squared part, attention, is {share:.0f}% of the TTFT")
    if lin:
        print(f"  a straight line through 512-4,096 tokens predicts {lin:,.0f} ms at {long:,}; measured {dict(medians)[xl]:,.0f} ms")
    print(f"result fit: a {a:.1f} ms, b {b:.1f} ms, c {c:.3f} ms, attention {share:.0f}%, line {lin or 0:.0f} ms")
    out["ttft"] = {"by_length": rows, "fit": {"a_ms": a, "b_ms_per_1k": b, "c_ms_per_1k2": c, "attention_share_pct": share, "line_ms": lin}}


def itl_of(port, model, n, tokens, seed):
    t0, times, usage = stream(port, request(model, ids(n, seed), tokens))
    done = (usage or {}).get("completion_tokens", len(times))
    return (times[-1] - times[0]) / max(1, done - 1) * 1000


def decode_part(port, model, long, per, bandwidth, out, seed):
    res = {}
    for label, n in (("short", 64), ("4096", 4096), ("long", long)):
        tries = [itl_of(port, model, n, 200, seed + 7 * n + k) for k in range(2)]
        res[label] = statistics.median(tries)
        print(f"itl with {n:,} tokens of context: {res[label]:.2f} ms")
    plus = res["long"] - res["short"]
    pred = per * long / (bandwidth * 1e9) * 1000 if per and bandwidth else None
    if pred:
        print(f"  reading {long:,} tokens of KV cache ({per * long / 1e9:.2f} GB) at {bandwidth:g} GB/s takes {pred:.1f} ms a step; measured +{plus:.1f} ms")
    print(f"result itl: short {res['short']:.2f} ms, 4096 {res['4096']:.2f} ms, long {res['long']:.2f} ms, plus {plus:.2f} ms, read {pred or 0:.2f} ms")
    out["decode"] = {"itl_ms": res, "plus_ms": plus, "kv_read_ms": pred}


def stall_part(port, model, long, out, seed, tries=3):
    rows = []
    for k in range(tries):
        times, ready = [], threading.Event()

        def note(t):
            times.append(t)
            if len(times) >= 100:
                ready.set()

        th = threading.Thread(target=lambda: stream(port, request(model, ids(64, seed + 31 * k), 800), note))
        th.start()
        if not ready.wait(120):
            raise RuntimeError("the decoding user didn't reach 100 tokens in 2 minutes")
        b_sent = time.perf_counter()
        _, b_times, _ = stream(port, request(model, ids(long, seed + 37 * k + 1), 1))
        b_first = b_times[0]
        th.join()
        gaps = [(times[i] - times[i - 1], times[i]) for i in range(1, len(times))]
        before = [g for g, end in gaps if end < b_sent][5:]
        after = [g for g, end in gaps if end >= b_sent]
        p50 = statistics.median(before)
        slow = [g for g in after if g > 3 * p50]
        row = {"itl_ms": p50 * 1000, "max_gap_ms": max(after) * 1000, "slow_steps": len(slow),
               "extra_ms": sum(g - p50 for g in slow) * 1000, "long_ttft_ms": (b_first - b_sent) * 1000,
               "overlapped": b_first < times[-1]}
        rows.append(row)
        print(f"try {k + 1}: the first user's tokens came every {row['itl_ms']:.1f} ms; while the {long:,}-token prompt was prefilled, "
              f"its longest pause was {row['max_gap_ms']:,.0f} ms, {row['slow_steps']} slow steps, {row['extra_ms']:,.0f} ms lost; "
              f"the long prompt's TTFT {row['long_ttft_ms']:,.0f} ms" + ("" if row["overlapped"] else " (it ended after the first user: make the answer longer)"))
    med = {key: statistics.median(r[key] for r in rows) for key in ("itl_ms", "max_gap_ms", "slow_steps", "extra_ms", "long_ttft_ms")}
    print(f"result stall: itl {med['itl_ms']:.1f} ms, max gap {med['max_gap_ms']:.0f} ms, slow steps {med['slow_steps']:.0f}, "
          f"extra {med['extra_ms']:.0f} ms, long ttft {med['long_ttft_ms']:.0f} ms")
    out["stall"] = {"tries": rows, "median": med}


def main():
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    ap.add_argument("--port", type=int, default=8000)
    ap.add_argument("--model", required=True)
    ap.add_argument("--out", required=True)
    ap.add_argument("--long", type=int, default=15000, help="the long prompt, in tokens")
    ap.add_argument("--bandwidth", type=float, default=448, help="the card's peak memory bandwidth, GB/s")
    ap.add_argument("--parts", default="kv,ttft,decode,stall")
    ap.add_argument("--seed", type=int, default=int(time.time()))
    a = ap.parse_args()
    parts = set(a.parts.split(","))
    os.makedirs(a.out, exist_ok=True)
    out = {"model": a.model, "long": a.long}

    limit = max_model_len(a.port, a.model)
    if limit and a.long + 1000 > limit:
        a.long = limit - 1000
        print(f"the server takes at most {limit:,} tokens per request: the long prompt is {a.long:,} tokens")
    out["long"] = a.long
    print(f"result long: {a.long} tokens")
    for n in (256, 4096):                                   # warm-up: the first requests pay one-time costs
        stream(a.port, request(a.model, ids(min(n, a.long), a.seed - n), 8))
    print(f"warm-up done; prompts are random token ids, so the prefix cache can't help")

    per = kv_part(a.model, a.long, out) if "kv" in parts else None
    if per is None and "decode" in parts:
        c = config_of(a.model)
        per = c and 2 * c["num_hidden_layers"] * c.get("num_key_value_heads", c["num_attention_heads"]) * (c.get("head_dim") or c["hidden_size"] // c["num_attention_heads"]) * 2
    if "ttft" in parts:
        ttft_part(a.port, a.model, a.long, out, a.seed)
    if "decode" in parts:
        decode_part(a.port, a.model, a.long, per, a.bandwidth, out, a.seed + 1)
    if "stall" in parts:
        stall_part(a.port, a.model, a.long, out, a.seed + 2)
    with open(os.path.join(a.out, "longctx.json"), "w", encoding="utf-8") as f:
        json.dump(out, f, indent=2)


if __name__ == "__main__":
    try:
        main()
    except (OSError, RuntimeError) as e:
        print(f"error: {e}", file=sys.stderr)
        sys.exit(1)
