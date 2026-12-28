"""One streamed chat request, timed token by token: what TTFT and ITL mean, measured by hand.

Usage: python3 stream.py <base-url> <model> [prompt]
Prints when each piece of text arrived, then TTFT, the average gap between tokens (ITL) and the token counts.
Standard library only: no key is needed for a local server.
"""
import json
import sys
import time
import urllib.error
import urllib.request

base, model = sys.argv[1].rstrip("/"), sys.argv[2]
prompt = sys.argv[3] if len(sys.argv) > 3 else "In two sentences: what does the KV cache store, and why does it grow with every token?"
body = {
    "model": model,
    "messages": [{"role": "user", "content": prompt}],
    "max_tokens": 64,
    "stream": True,
    "stream_options": {"include_usage": True},
    # Qwen3 thinks out loud by default; this lab times the answer itself.
    "chat_template_kwargs": {"enable_thinking": False},
}
req = urllib.request.Request(base + "/v1/chat/completions", data=json.dumps(body).encode(), headers={"Content-Type": "application/json"})

t0 = time.perf_counter()
arrivals, text, usage = [], [], None
try:
    resp = urllib.request.urlopen(req, timeout=120)
except urllib.error.URLError as e:
    print(f"No server answered at {base}: {getattr(e, 'reason', e)}. Start one in station 6 first, and wait until it's ready.")
    sys.exit(1)
with resp:
    for raw in resp:
        line = raw.decode("utf-8", "replace").strip()
        if not line.startswith("data:"):
            continue
        data = line[5:].strip()
        if data == "[DONE]":
            break
        chunk = json.loads(data)
        if chunk.get("usage"):
            usage = chunk["usage"]
        for choice in chunk.get("choices", []):
            piece = (choice.get("delta") or {}).get("content") or ""
            if piece:
                arrivals.append(time.perf_counter() - t0)
                text.append(piece)

if not arrivals:
    print("no text came back")
    sys.exit(1)

print("sent the request at 0 ms")
for i, (t, piece) in enumerate(zip(arrivals, text)):
    if i < 5 or i == len(arrivals) - 1:
        print(f"  piece {i + 1:>3} after {t * 1000:7.1f} ms  {piece!r}")
    elif i == 5:
        print("  ...")
tokens = (usage or {}).get("completion_tokens") or len(arrivals)
ttft = arrivals[0] * 1000
itl = (arrivals[-1] - arrivals[0]) * 1000 / max(1, tokens - 1)
print(f"TTFT {ttft:.1f} ms: queue + prefill + the first decode step, plus HTTP")
print(f"ITL {itl:.2f} ms on average over {tokens} tokens: one decode step each")
if usage:
    print(f"prompt {usage.get('prompt_tokens')} tokens, completion {usage.get('completion_tokens')} tokens")
print("text: " + "".join(text).replace("\n", " ")[:300])
