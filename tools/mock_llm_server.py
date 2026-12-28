"""
A tiny OpenAI-compatible LLM server with *known* physics, for calibrating AIPerf.

Why it exists
-------------
Before you measure an unknown system, you check your instrument against a known
one. This server lets you set the "truth" (fixed overhead, prefill speed, decode
speed, how decode slows down as the batch grows, early stops, a rate limit) and
then see whether AIPerf recovers those numbers. If it does, you can trust it on
the real endpoint. If it does not, you learn where measurement error comes from.

Model of a GPU server (deliberately simple)
-------------------------------------------
  TTFT = base_ms + time waiting for the "GPU" + prompt_tokens / prefill_tok_per_s
         (prefills run one at a time, like a single GPU doing them in order)
  ITL  = itl_ms * (1 + batch_slope * (active_decodes - 1))   (+/- jitter)
         (each decode step gets a bit slower for every extra user in the batch)

Standard library only: it runs on any Python 3.8+, no install needed.
Token counting uses tiktoken's o200k_base when it is importable (it is inside the
aiperf venv), which is exactly what `aiperf --tokenizer builtin` uses, so client
and server agree on token counts. Otherwise it approximates 1 token = 4 chars.
"""
from __future__ import annotations

import argparse
import json
import random
import socket
import threading
import time
import uuid
from collections import deque
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

try:
    import tiktoken

    _ENC = tiktoken.get_encoding("o200k_base")

    def count_tokens(text: str) -> int:
        return len(_ENC.encode(text, disallowed_special=()))
except Exception:
    _ENC = None

    def count_tokens(text: str) -> int:
        return max(1, len(text) // 4)


# Short, common words: each " word" is one token in o200k_base.
WORDS = (
    "the of and to in is it that for on with as was at by be this are from "
    "or an not but have they which one you all were we can there their more "
    "time about would will so when what out up if some them other into than "
    "then now only its also new two way may day use man first could people"
).split()


class Physics:
    def __init__(self, a: argparse.Namespace):
        self.a = a
        self.prefill_lock = threading.Lock()
        self.lock = threading.Lock()
        self.active_decodes = 0
        self.running = 0
        self.requests_total = 0
        self.rejected_total = 0
        self.prompt_tokens_total = 0
        self.generation_tokens_total = 0
        self.recent: deque[float] = deque()

    def step_seconds(self) -> float:
        with self.lock:
            n = max(1, self.active_decodes)
        ms = self.a.itl_ms * (1.0 + self.a.batch_slope * (n - 1))
        if self.a.jitter:
            ms *= random.uniform(1 - self.a.jitter, 1 + self.a.jitter)
        return ms / 1000.0

    def admit(self) -> bool:
        """Rate limiter: False means 'reject with 429'."""
        if self.a.rate_limit_rpm <= 0:
            return True
        now = time.monotonic()
        with self.lock:
            while self.recent and now - self.recent[0] > 60:
                self.recent.popleft()
            if len(self.recent) >= self.a.rate_limit_rpm:
                self.rejected_total += 1
                return False
            self.recent.append(now)
            return True


def prompt_text(body: dict) -> str:
    parts = []
    for m in body.get("messages", []) or []:
        c = m.get("content", "")
        if isinstance(c, list):
            c = " ".join(p.get("text", "") for p in c if isinstance(p, dict))
        parts.append(str(c))
    if "prompt" in body:
        parts.append(str(body["prompt"]))
    return "\n".join(parts)


class Handler(BaseHTTPRequestHandler):
    protocol_version = "HTTP/1.1"
    server_version = "mock-llm/1.0"
    P: Physics  # set on the class in main()

    def setup(self) -> None:
        super().setup()
        # Send every small write immediately. Without this, Nagle's algorithm plus
        # delayed ACKs can bunch tokens together and fake a near-zero ITL.
        self.connection.setsockopt(socket.IPPROTO_TCP, socket.TCP_NODELAY, 1)

    def log_message(self, fmt, *args) -> None:  # keep the console quiet
        pass

    # ---- helpers -------------------------------------------------------
    def _json(self, status: int, obj: dict) -> None:
        data = json.dumps(obj).encode()
        self.send_response(status)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(data)))
        self.end_headers()
        self.wfile.write(data)

    def _chunk(self, data: bytes) -> None:
        self.wfile.write(f"{len(data):x}\r\n".encode() + data + b"\r\n")
        self.wfile.flush()

    def _sse(self, obj) -> None:
        payload = obj if isinstance(obj, bytes) else json.dumps(obj).encode()
        self._chunk(b"data: " + payload + b"\n\n")

    # ---- routes --------------------------------------------------------
    def do_GET(self) -> None:
        P = self.P
        if self.path.startswith("/v1/models"):
            self._json(200, {"object": "list", "data": [{"id": "mock-llm", "object": "model", "owned_by": "inferencelabs"}]})
        elif self.path.startswith("/health"):
            self._json(200, {"status": "ok"})
        elif self.path.startswith("/metrics"):
            text = "\n".join([
                "# HELP mock_requests_running Requests being served right now.",
                "# TYPE mock_requests_running gauge",
                f"mock_requests_running {P.running}",
                "# HELP mock_active_decodes Requests in the decode loop right now (the batch).",
                "# TYPE mock_active_decodes gauge",
                f"mock_active_decodes {P.active_decodes}",
                "# TYPE mock_requests_total counter",
                f"mock_requests_total {P.requests_total}",
                "# TYPE mock_rejected_total counter",
                f"mock_rejected_total {P.rejected_total}",
                "# TYPE mock_prompt_tokens_total counter",
                f"mock_prompt_tokens_total {P.prompt_tokens_total}",
                "# TYPE mock_generation_tokens_total counter",
                f"mock_generation_tokens_total {P.generation_tokens_total}",
            ]) + "\n"
            data = text.encode()
            self.send_response(200)
            self.send_header("Content-Type", "text/plain; version=0.0.4")
            self.send_header("Content-Length", str(len(data)))
            self.end_headers()
            self.wfile.write(data)
        else:
            self._json(404, {"error": {"message": "not found"}})

    def do_POST(self) -> None:
        P, a = self.P, self.P.a
        if not self.path.startswith("/v1/chat/completions"):
            self._json(404, {"error": {"message": "only /v1/chat/completions is served"}})
            return
        length = int(self.headers.get("Content-Length") or 0)
        try:
            body = json.loads(self.rfile.read(length) or b"{}")
        except json.JSONDecodeError:
            self._json(400, {"error": {"message": "invalid JSON"}})
            return

        model = body.get("model", "mock-llm")
        max_tokens = int(body.get("max_completion_tokens") or body.get("max_tokens") or 64)
        ignore_eos = bool(body.get("ignore_eos", False))
        stream = bool(body.get("stream", False))
        include_usage = bool((body.get("stream_options") or {}).get("include_usage", False))

        if a.network_ms:
            time.sleep(a.network_ms / 1000)
        if not P.admit():
            self._json(429, {"error": {"message": "Too Many Requests (mock rate limit)", "code": 429}})
            return

        prompt_tokens = count_tokens(prompt_text(body))
        with P.lock:
            P.requests_total += 1
            P.running += 1
            P.prompt_tokens_total += prompt_tokens
        cid = "chatcmpl-" + uuid.uuid4().hex[:12]
        try:
            # Prefill: fixed overhead, then wait for the single "GPU" and read the prompt.
            time.sleep(a.base_ms / 1000)
            with P.prefill_lock:
                time.sleep(prompt_tokens / a.prefill_tok_per_s)

            n_out = max_tokens
            if not ignore_eos and a.eos_prob > 0:
                for i in range(1, max_tokens + 1):
                    if random.random() < a.eos_prob:
                        n_out = i
                        break
            finish = "length" if n_out >= max_tokens else "stop"
            usage = {"prompt_tokens": prompt_tokens, "completion_tokens": n_out, "total_tokens": prompt_tokens + n_out}

            with P.lock:
                P.active_decodes += 1
            try:
                if not stream:
                    words = []
                    for i in range(n_out):
                        if i:
                            time.sleep(P.step_seconds())
                        words.append(" " + random.choice(WORDS))
                    with P.lock:
                        P.generation_tokens_total += n_out
                    self._json(200, {
                        "id": cid, "object": "chat.completion", "created": int(time.time()), "model": model,
                        "choices": [{"index": 0, "message": {"role": "assistant", "content": "".join(words)}, "finish_reason": finish}],
                        "usage": usage,
                    })
                    return

                self.send_response(200)
                self.send_header("Content-Type", "text/event-stream")
                self.send_header("Cache-Control", "no-cache")
                self.send_header("Transfer-Encoding", "chunked")
                self.end_headers()
                base = {"id": cid, "object": "chat.completion.chunk", "created": int(time.time()), "model": model}
                for i in range(n_out):
                    if i:
                        time.sleep(P.step_seconds())
                    delta = {"content": " " + random.choice(WORDS)}
                    if i == 0:
                        delta["role"] = "assistant"
                    self._sse({**base, "choices": [{"index": 0, "delta": delta, "finish_reason": None}]})
                    with P.lock:
                        P.generation_tokens_total += 1
                self._sse({**base, "choices": [{"index": 0, "delta": {}, "finish_reason": finish}]})
                if include_usage:
                    self._sse({**base, "choices": [], "usage": usage})
                self._sse(b"[DONE]")
                self.wfile.write(b"0\r\n\r\n")
                self.wfile.flush()
            finally:
                with P.lock:
                    P.active_decodes -= 1
        except (BrokenPipeError, ConnectionResetError):
            pass  # the client went away (cancelled run); nothing to do
        finally:
            with P.lock:
                P.running -= 1


def main() -> None:
    ap = argparse.ArgumentParser(description="Mock OpenAI-compatible LLM server with known physics.")
    ap.add_argument("--host", default="127.0.0.1")
    ap.add_argument("--port", type=int, default=8765)
    ap.add_argument("--base-ms", type=float, default=40.0, help="fixed server overhead per request (ms)")
    ap.add_argument("--prefill-tok-per-s", type=float, default=20000.0, help="prefill speed (prompt tokens per second)")
    ap.add_argument("--itl-ms", type=float, default=8.0, help="decode time per token at batch 1 (ms)")
    ap.add_argument("--batch-slope", type=float, default=0.08, help="extra decode time per extra active request (fraction)")
    ap.add_argument("--jitter", type=float, default=0.05, help="random +/- fraction on every decode step")
    ap.add_argument("--eos-prob", type=float, default=0.0, help="chance per token of stopping early (ignored with ignore_eos)")
    ap.add_argument("--rate-limit-rpm", type=int, default=0, help="reject with HTTP 429 above this many requests a minute (0 = off)")
    ap.add_argument("--network-ms", type=float, default=0.0, help="artificial delay before the server starts work (ms)")
    a = ap.parse_args()

    Handler.P = Physics(a)
    srv = ThreadingHTTPServer((a.host, a.port), Handler)
    srv.daemon_threads = True

    print("mock-llm physics (the ground truth AIPerf should recover):", flush=True)
    print(f"  base overhead    {a.base_ms:g} ms", flush=True)
    print(f"  prefill speed    {a.prefill_tok_per_s:g} tokens/s  ({1000 / a.prefill_tok_per_s:.3f} ms per prompt token)", flush=True)
    print(f"  decode ITL       {a.itl_ms:g} ms at batch 1, +{a.batch_slope * 100:g}% per extra active request", flush=True)
    print(f"  early EOS        {a.eos_prob:g} per token    rate limit {a.rate_limit_rpm or 'off'} rpm", flush=True)
    print(f"  tokenizer        {'tiktoken o200k_base (matches --tokenizer builtin)' if _ENC else 'len/4 approximation'}", flush=True)
    print(f"mock-llm listening on http://{a.host}:{a.port}", flush=True)
    try:
        srv.serve_forever(poll_interval=0.2)
    except KeyboardInterrupt:
        pass


if __name__ == "__main__":
    main()
