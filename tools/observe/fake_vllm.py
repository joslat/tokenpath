"""
A fake vLLM for testing the Observe page's live HTTP path without a GPU.

It speaks just enough of vLLM 0.19's surface:
  GET  /v1/models              one model, owned_by "vllm"
  GET  /version                {"version": "0.19.1-fake"}
  GET  /metrics                Prometheus text with vLLM V1 metric names (counters, gauges, histograms,
                               vllm:cache_config_info)
  POST /v1/chat/completions    streaming SSE (data: {...} lines, a usage chunk when
                               stream_options.include_usage is true, then data: [DONE])
  GET  /debug/last             the last chat request body, so a test can check what the client sent
With --nim it pretends to be a NIM: /v1/metadata answers and the metrics move to /v1/metrics,
without the "vllm:" prefix.

Timing model (deliberately simple): TTFT = 15 ms + uncached prompt tokens / 20,000 tok/s, then one
token every --itl-ms. At most --max-running requests decode at once; the rest wait (and show up in
vllm:num_requests_waiting). Prefix caching: prompts are cut into 64-character blocks, and leading
blocks seen before count as hits.

Standard library only. Run it with:  python -I tools/observe/fake_vllm.py --port 8000
It binds to 127.0.0.1 by default (--host to change it): point Observe at http://127.0.0.1:<port>.
Like vLLM (uvicorn), it keeps connections alive (HTTP/1.1); a streamed answer closes its connection at the end.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import sys
import threading
import time
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

MODEL = "Qwen/Qwen3-0.6B"
TTFT_BUCKETS = [0.001, 0.005, 0.01, 0.02, 0.04, 0.06, 0.08, 0.1, 0.25, 0.5, 0.75, 1.0, 2.5, 5.0, 7.5, 10.0]
ITL_BUCKETS = [0.01, 0.025, 0.05, 0.075, 0.1, 0.15, 0.2, 0.3, 0.4, 0.5, 0.75, 1.0, 2.5]
E2E_BUCKETS = [0.3, 0.5, 0.8, 1.0, 1.5, 2.0, 2.5, 5.0, 10.0, 15.0, 20.0, 30.0, 60.0]
WORDS = ("the engine reads every weight once per step so a bigger batch shares that cost and the "
         "time per token stays close to the floor until the KV cache fills").split()


class Histogram:
    def __init__(self, bounds):
        self.bounds = bounds
        self.counts = [0] * (len(bounds) + 1)
        self.sum = 0.0
        self.count = 0

    def observe(self, v):
        i = 0
        while i < len(self.bounds) and v > self.bounds[i]:
            i += 1
        self.counts[i] += 1
        self.sum += v
        self.count += 1

    def render(self, out, name, labels):
        out.append(f"# HELP {name} fake histogram")
        out.append(f"# TYPE {name} histogram")
        cum = 0
        for i, b in enumerate(self.bounds + [float("inf")]):
            cum += self.counts[i]
            le = "+Inf" if b == float("inf") else repr(b)
            out.append(f'{name}_bucket{{{labels},le="{le}"}} {float(cum)}')
        out.append(f"{name}_count{{{labels}}} {float(self.count)}")
        out.append(f"{name}_sum{{{labels}}} {self.sum}")


class State:
    def __init__(self, args):
        self.args = args
        self.lock = threading.Lock()
        self.slots = threading.Semaphore(args.max_running)
        self.running = 0
        self.waiting = 0
        self.prompt_tokens = 0
        self.generation_tokens = 0
        self.prefix_queries = 0
        self.prefix_hits = 0
        self.success = {"stop": 0, "length": 0, "abort": 0}
        self.ttft = Histogram(TTFT_BUCKETS)
        self.itl = Histogram(ITL_BUCKETS)
        self.e2e = Histogram(E2E_BUCKETS)
        self.blocks = set()
        self.last_request = None
        self.kv_blocks = 1250

    def metrics_text(self):
        p = "" if self.args.nim else "vllm:"
        labels = f'engine="0",model_name="{MODEL}"'
        out = []
        with self.lock:
            kv = min(1.0, (self.running * 140) / self.kv_blocks)

            def gauge(n, v):
                out.append(f"# TYPE {p}{n} gauge")
                out.append(f"{p}{n}{{{labels}}} {float(v)}")

            def counter(n, v):
                out.append(f"# TYPE {p}{n}_total counter")
                out.append(f"{p}{n}_total{{{labels}}} {float(v)}")
                out.append(f"{p}{n}_created{{{labels}}} 1.7e9")

            gauge("num_requests_running", self.running)
            gauge("num_requests_waiting", self.waiting)
            gauge("kv_cache_usage_perc", kv)
            counter("prompt_tokens", self.prompt_tokens)
            counter("generation_tokens", self.generation_tokens)
            counter("prefix_cache_queries", self.prefix_queries)
            counter("prefix_cache_hits", self.prefix_hits)
            counter("num_preemptions", 0)
            out.append(f"# TYPE {p}request_success_total counter")
            for reason, v in self.success.items():
                out.append(f'{p}request_success_total{{engine="0",finished_reason="{reason}",model_name="{MODEL}"}} {float(v)}')
            self.ttft.render(out, f"{p}time_to_first_token_seconds", labels)
            self.itl.render(out, f"{p}inter_token_latency_seconds", labels)
            self.e2e.render(out, f"{p}e2e_request_latency_seconds", labels)
            out.append(f"# TYPE {p}cache_config_info gauge")
            out.append(f'{p}cache_config_info{{block_size="16",enable_prefix_caching="True",engine="0",num_gpu_blocks="{self.kv_blocks}"}} 1.0')
        out.append("# TYPE python_gc_objects_collected_total counter")
        out.append('python_gc_objects_collected_total{generation="0"} 1234.0')
        return "\n".join(out) + "\n"

    def prefix(self, prompt: str):
        """Leading 64-character blocks seen before are hits; 4 characters ~ 1 token."""
        hits = 0
        h = hashlib.sha1()
        new = []
        matching = True
        for i in range(0, len(prompt) - len(prompt) % 64, 64):
            h.update(prompt[i:i + 64].encode("utf-8"))
            d = h.hexdigest()
            if matching and d in self.blocks:
                hits += 1
            else:
                matching = False
                new.append(d)
        return hits * 16, new


class Handler(BaseHTTPRequestHandler):
    server_version = "fake-vllm/0.19.1"
    # Keep-alive, like uvicorn: metrics polls and probes reuse one connection instead of a new one each time.
    protocol_version = "HTTP/1.1"

    def log_message(self, fmt, *a):  # quiet
        pass

    @property
    def st(self) -> State:
        return self.server.state  # type: ignore[attr-defined]

    def send_json(self, obj, code=200):
        body = json.dumps(obj).encode("utf-8")
        self.send_response(code)
        self.send_header("Content-Type", "application/json")
        self.send_header("Content-Length", str(len(body)))
        self.end_headers()
        self.wfile.write(body)

    def do_GET(self):
        nim = self.st.args.nim
        if self.path == "/v1/models":
            self.send_json({"object": "list", "data": [{"id": MODEL, "object": "model", "owned_by": "system" if nim else "vllm", "root": MODEL, "max_model_len": 4096}]})
        elif self.path == "/version" and not nim:
            self.send_json({"version": "0.19.1-fake"})
        elif self.path == "/v1/metadata" and nim:
            self.send_json({"modelInfo": [{"modelUrl": MODEL}], "assetInfo": []})
        elif (self.path == "/metrics" and not nim) or (self.path == "/v1/metrics" and nim):
            body = self.st.metrics_text().encode("utf-8")
            self.send_response(200)
            self.send_header("Content-Type", "text/plain; version=0.0.4")
            self.send_header("Content-Length", str(len(body)))
            self.end_headers()
            self.wfile.write(body)
        elif self.path == "/debug/last":
            self.send_json(self.st.last_request or {})
        else:
            self.send_json({"error": {"message": "not found"}}, 404)

    def do_POST(self):
        # Read the body first, whatever the path: on a kept-alive connection, unread bytes would become the next request.
        length = int(self.headers.get("Content-Length", "0"))
        raw = self.rfile.read(length) if length > 0 else b""
        if self.path != "/v1/chat/completions":
            self.send_json({"error": {"message": "not found"}}, 404)
            return
        try:
            req = json.loads(raw or b"{}")
        except json.JSONDecodeError:
            self.send_json({"error": {"message": "bad json"}}, 400)
            return
        st = self.st
        st.last_request = req
        messages = req.get("messages") or []
        prompt = "".join(f"<|im_start|>{m.get('role')}\n{m.get('content')}<|im_end|>\n" for m in messages)
        prompt_tokens = max(1, len(prompt) // 4)
        max_tokens = int(req.get("max_tokens") or 16)
        include_usage = bool((req.get("stream_options") or {}).get("include_usage"))
        t0 = time.monotonic()
        with st.lock:
            st.waiting += 1
            cached, new_blocks = st.prefix(prompt)
            st.prefix_queries += prompt_tokens
            st.prefix_hits += min(cached, prompt_tokens)
        st.slots.acquire()
        with st.lock:
            st.waiting -= 1
            st.running += 1
            st.blocks.update(new_blocks)
        try:
            self.stream(req, prompt_tokens, cached, max_tokens, include_usage, t0)
        finally:
            with st.lock:
                st.running -= 1
            st.slots.release()

    def stream(self, req, prompt_tokens, cached, max_tokens, include_usage, t0):
        st = self.st
        args = st.args
        rid = f"chatcmpl-fake-{int(t0 * 1e6)}"
        time.sleep(0.015 + max(0, prompt_tokens - cached) / 20000.0)
        with st.lock:
            st.prompt_tokens += prompt_tokens
        if not req.get("stream"):
            text = " ".join(WORDS[i % len(WORDS)] for i in range(max_tokens))
            with st.lock:
                st.generation_tokens += max_tokens
                st.success["length"] += 1
            self.send_json({"id": rid, "object": "chat.completion", "model": MODEL,
                            "choices": [{"index": 0, "message": {"role": "assistant", "content": text}, "finish_reason": "length"}],
                            "usage": {"prompt_tokens": prompt_tokens, "completion_tokens": max_tokens, "total_tokens": prompt_tokens + max_tokens}})
            return
        # SSE has no Content-Length: the end of the stream is the end of the connection.
        self.close_connection = True
        self.send_response(200)
        self.send_header("Content-Type", "text/event-stream")
        self.send_header("Cache-Control", "no-cache")
        self.send_header("Connection", "close")
        self.end_headers()

        def send(obj):
            self.wfile.write(b"data: " + json.dumps(obj).encode("utf-8") + b"\n\n")
            self.wfile.flush()

        def chunk(delta, finish=None):
            return {"id": rid, "object": "chat.completion.chunk", "created": int(t0), "model": MODEL,
                    "choices": [{"index": 0, "delta": delta, "logprobs": None, "finish_reason": finish}]}

        try:
            send(chunk({"role": "assistant", "content": ""}))
            first = time.monotonic()
            with st.lock:
                st.ttft.observe(first - t0)
            last = first
            n = min(max_tokens, args.output_tokens)
            for i in range(n):
                if i > 0:
                    time.sleep(args.itl_ms / 1000.0)
                    now = time.monotonic()
                    with st.lock:
                        st.itl.observe(now - last)
                    last = now
                send(chunk({"content": ("" if i == 0 else " ") + WORDS[i % len(WORDS)]}))
                with st.lock:
                    st.generation_tokens += 1
            reason = "length" if n >= max_tokens else "stop"
            send(chunk({}, reason))
            if include_usage:
                send({"id": rid, "object": "chat.completion.chunk", "created": int(t0), "model": MODEL, "choices": [],
                      "usage": {"prompt_tokens": prompt_tokens, "total_tokens": prompt_tokens + n, "completion_tokens": n}})
            self.wfile.write(b"data: [DONE]\n\n")
            self.wfile.flush()
            with st.lock:
                st.success[reason] += 1
                st.e2e.observe(time.monotonic() - t0)
        except (BrokenPipeError, ConnectionResetError, ConnectionAbortedError):   # Windows reports a client abort as WinError 10053
            with st.lock:
                st.success["abort"] += 1


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--host", default="127.0.0.1", help="address to bind (default 127.0.0.1)")
    ap.add_argument("--port", type=int, default=8000, help="0 picks a free port")
    ap.add_argument("--itl-ms", type=float, default=5.0)
    ap.add_argument("--output-tokens", type=int, default=10_000, help="stop after this many tokens even below max_tokens")
    ap.add_argument("--max-running", type=int, default=8)
    ap.add_argument("--nim", action="store_true", help="pretend to be a NIM (/v1/metadata, /v1/metrics, no vllm: prefix)")
    args = ap.parse_args()
    ThreadingHTTPServer.request_queue_size = 128   # the default listen backlog (5) refuses a burst of 16 agents
    srv = ThreadingHTTPServer((args.host, args.port), Handler)
    srv.daemon_threads = True
    srv.state = State(args)  # type: ignore[attr-defined]
    print(f"listening on http://{args.host}:{srv.server_address[1]}", flush=True)
    try:
        srv.serve_forever()
    except KeyboardInterrupt:
        pass
    sys.exit(0)


if __name__ == "__main__":
    main()
