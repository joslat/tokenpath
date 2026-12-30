#!/usr/bin/env python3
"""Lab 10: what a JSON schema costs, and what it buys, on an OpenAI-compatible vLLM server.

Standard library only, so any python3 works:

  python3 tools/lab10/structured.py --port 8000 --model Qwen/Qwen3-1.7B --out runs/lab10/xgrammar/<time>

The task is extracting an order from 20 short customer messages (tools/lab10/orders.json) into a JSON object. Five
kinds of request, each at one user and at eight:

  free        the schema is in the prompt only: the model is asked for JSON, nothing enforces it. Greedy (temperature 0).
  schema      the same prompt, plus response_format json_schema: the server compiles the schema into a grammar once,
              caches it, and masks every token that would break it.
  fresh       the same, but every request carries a slightly different schema, so every request compiles its own.
  free hot    free, but sampled: temperature 1 with no top-k or top-p, a fixed seed per request.
  schema hot  schema, sampled the same way: the mask applies before sampling, so even unlikely picks keep the shape.

For each answer: is it JSON as sent, does it match the schema, and are its contents right (priority, refund, total
quantity, checked against the expected values). Times come from streaming: TTFT to the first content, ITL as the
time between the first and last content over the tokens after the first.

Prints one line per kind and level, plus "result ..." lines the report reads, and saves every answer in
<out>/structured.json.
"""
import argparse
import concurrent.futures
import copy
import http.client
import json
import os
import re
import statistics
import sys
import time
import uuid

HERE = os.path.dirname(os.path.abspath(__file__))

SCHEMA = {
    "type": "object",
    "properties": {
        "customer": {"type": "string"},
        "items": {
            "type": "array",
            "items": {
                "type": "object",
                "properties": {"name": {"type": "string"}, "quantity": {"type": "integer"}},
                "required": ["name", "quantity"],
                "additionalProperties": False,
            },
        },
        "priority": {"type": "string", "enum": ["low", "normal", "urgent"]},
        "refund_requested": {"type": "boolean"},
        "summary": {"type": "string"},
    },
    "required": ["customer", "items", "priority", "refund_requested", "summary"],
    "additionalProperties": False,
}

SYSTEM = (
    "You turn customer messages into orders. Reply with only a JSON object, no other text, that matches this JSON "
    "schema:\n" + json.dumps(SCHEMA) + "\n"
    "customer: the customer's name. items: only what the customer wants sent now, each with a whole-number quantity; "
    "an empty list if nothing. priority: urgent if they need it today, tomorrow or as soon as possible; low if they "
    "say there's no hurry; otherwise normal. refund_requested: true if they ask for money back for anything. "
    "summary: one short sentence."
)


# ------------------------------------------------------------------ a small JSON-schema check (what SCHEMA uses)

def matches(value, schema):
    """True when value matches schema: type, properties, required, additionalProperties false, enum and items."""
    t = schema.get("type")
    if "enum" in schema and value not in schema["enum"]:
        return False
    if t == "object":
        if not isinstance(value, dict):
            return False
        props = schema.get("properties", {})
        if any(k not in value for k in schema.get("required", [])):
            return False
        if schema.get("additionalProperties") is False and any(k not in props for k in value):
            return False
        return all(matches(value[k], s) for k, s in props.items() if k in value)
    if t == "array":
        return isinstance(value, list) and all(matches(v, schema.get("items", {})) for v in value)
    if t == "string":
        return isinstance(value, str)
    if t == "integer":
        return isinstance(value, int) and not isinstance(value, bool)
    if t == "number":
        return isinstance(value, (int, float)) and not isinstance(value, bool)
    if t == "boolean":
        return isinstance(value, bool)
    if t == "null":
        return value is None
    return True


def lenient(text):
    """The JSON object inside text, if the model wrapped it in code fences or words: from the first { to the last }."""
    i, j = text.find("{"), text.rfind("}")
    if i < 0 or j <= i:
        return None
    try:
        return json.loads(text[i:j + 1])
    except ValueError:
        return None


def fields_right(obj, order):
    """Of three checks (priority, refund, total quantity), how many the answer got right."""
    if not isinstance(obj, dict):
        return 0
    right = int(obj.get("priority") == order["priority"]) + int(obj.get("refund_requested") is order["refund"])
    try:
        total = sum(int(i.get("quantity", 0)) for i in obj.get("items") or [] if isinstance(i, dict))
        right += int(total == order["quantity"])
    except (TypeError, ValueError):
        pass
    return right


# ------------------------------------------------------------------ requests

GREEDY = {"temperature": 0}
HOT = {"temperature": 1.0, "top_p": 1.0, "top_k": -1}


def ask(port, model, message, schema=None, max_tokens=400, timeout=180, sampling=None, seed=None):
    """One streamed chat request. Returns its text, times and token count, or an error."""
    body = {
        "model": model,
        "messages": [{"role": "system", "content": SYSTEM}, {"role": "user", "content": message}],
        **(sampling or GREEDY),
        "max_tokens": max_tokens,
        "stream": True,
        "stream_options": {"include_usage": True},
        "chat_template_kwargs": {"enable_thinking": False},
    }
    if seed is not None:
        body["seed"] = seed
    if schema is not None:
        body["response_format"] = {"type": "json_schema", "json_schema": {"name": "order", "schema": schema, "strict": True}}
    conn = http.client.HTTPConnection("127.0.0.1", port, timeout=timeout)
    t0 = time.perf_counter()
    first = last = None
    text, tokens, finish, error = [], None, None, None
    try:
        conn.request("POST", "/v1/chat/completions", json.dumps(body), {"Content-Type": "application/json"})
        r = conn.getresponse()
        if r.status != 200:
            error = f"HTTP {r.status}: {r.read().decode(errors='replace')[:300]}"
        else:
            for raw in r:
                line = raw.decode("utf-8", errors="replace").strip()
                if not line.startswith("data:"):
                    continue
                data = line[5:].strip()
                if data == "[DONE]":
                    break
                chunk = json.loads(data)
                if chunk.get("usage"):
                    tokens = chunk["usage"].get("completion_tokens")
                for c in chunk.get("choices") or []:
                    piece = (c.get("delta") or {}).get("content") or ""
                    if piece:
                        now = time.perf_counter()
                        first = first or now
                        last = now
                        text.append(piece)
                    if c.get("finish_reason"):
                        finish = c["finish_reason"]
    except (OSError, ValueError, http.client.HTTPException) as e:
        error = f"{type(e).__name__}: {e}"
    finally:
        conn.close()
    # Gaps between text chunks: one fewer than the tokens with text. A stop token is counted in usage but streams none.
    gaps = (tokens - (2 if finish == "stop" else 1)) if tokens else 0
    out = {"text": "".join(text), "tokens": tokens, "finish": finish, "error": error,
           "ttft_ms": (first - t0) * 1000 if first else None,
           "itl_ms": (last - first) * 1000 / gaps if first and last and gaps > 0 else None}
    return out


def fresh_schema(i):
    """SCHEMA with one extra optional property whose name is new every time: the server's grammar cache misses."""
    s = copy.deepcopy(SCHEMA)
    s["properties"][f"note_{i}_{uuid.uuid4().hex[:8]}"] = {"type": "string"}
    return s


def run(port, model, orders, kind, users):
    """Every order once (and the first ones again, to keep eight users busy), at the given concurrency."""
    jobs = list(range(len(orders)))
    if users > 1:
        jobs += jobs[: (users - len(jobs) % users) % users]
    hot = kind.endswith(" hot")
    base = kind.removesuffix(" hot")
    def one(n):
        k = jobs[n]
        schema = None if base == "free" else SCHEMA if base == "schema" else fresh_schema(n)
        r = ask(port, model, orders[k]["text"], schema, sampling=HOT if hot else None, seed=1000 + n if hot else None)
        r["order"] = k
        r["sent"] = schema
        return r
    with concurrent.futures.ThreadPoolExecutor(max_workers=users) as pool:
        return list(pool.map(one, range(len(jobs))))


def p50(values):
    v = [x for x in values if x is not None]
    return statistics.median(v) if v else None


def judge(results, orders):
    strict = lenient_ok = valid = right = cut = errors = 0
    for r in results:
        if r["error"]:
            errors += 1
            continue
        if r["finish"] == "length":
            cut += 1
        try:
            obj = json.loads(r["text"])
            strict += 1
        except ValueError:
            obj = None
        loose = obj if obj is not None else lenient(r["text"])
        lenient_ok += loose is not None
        r["json"] = obj is not None
        r["schema_ok"] = obj is not None and matches(obj, r.get("sent") or SCHEMA)   # a fresh schema allows its own note_ field
        valid += r["schema_ok"]
        r["right"] = fields_right(loose, orders[r["order"]])
        right += r["right"]
    return {"n": len(results), "json": strict, "lenient": lenient_ok, "schema": valid, "right": right,
            "cut": cut, "errors": errors,
            "ttft": p50(r["ttft_ms"] for r in results), "itl": p50(r["itl_ms"] for r in results),
            "tokens": p50(r["tokens"] for r in results)}


def fmt(x, f):
    if x is None:
        return "n/a"
    s = format(x, f)
    return format(0.0, f) if float(s) == 0 else s     # -0.04 rounds to "-0.0": print "+0.0" or "0.0" instead


def main():
    ap = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    ap.add_argument("--port", type=int, default=8000)
    ap.add_argument("--model", required=True)
    ap.add_argument("--out", required=True)
    ap.add_argument("--users", type=int, default=8, help="the second concurrency level (the first is 1)")
    a = ap.parse_args()
    with open(os.path.join(HERE, "orders.json"), encoding="utf-8") as f:
        orders = json.load(f)
    os.makedirs(a.out, exist_ok=True)

    # Warm the server without a grammar, so the first measured request pays only for its own schema.
    for o in orders[:2]:
        w = ask(a.port, a.model, o["text"])
        if w["error"]:
            print(f"structured output failed: the server didn't answer: {w['error']}")
            sys.exit(1)
    print("warm-up: 2 requests without a schema")

    saved, summary = {}, {}
    for kind in ("free", "schema", "fresh", "free hot", "schema hot"):
        for users in (1, a.users):
            key = f"{kind} c{users}"
            res = run(a.port, a.model, orders, kind, users)
            j = judge(res, orders)
            if kind == "schema" and users == 1:
                j["first_ttft"] = res[0]["ttft_ms"]
            saved[key], summary[key] = res, j
            n = j["n"]
            line = (f"{key}: {n} requests · valid JSON {j['json']}/{n} ({j['lenient']} with the code fences and words "
                    f"around it removed) · matches the schema {j['schema']}/{n} · fields right {j['right']}/{3 * n} · "
                    f"cut off {j['cut']}")
            print(line + (f" · errors {j['errors']}" if j["errors"] else ""))
            print(f"{key}: TTFT p50 {fmt(j['ttft'], '.1f')} ms · ITL p50 {fmt(j['itl'], '.2f')} ms · "
                  f"{fmt(j['tokens'], '.0f')} output tokens per answer")
            print(f"result {key}: json {j['json']}/{n}, schema {j['schema']}/{n}, fields {j['right']}/{3 * n}, "
                  f"cut {j['cut']}, errors {j['errors']}, ttft {fmt(j['ttft'], '.1f')} ms, itl {fmt(j['itl'], '.2f')} ms, "
                  f"tokens {fmt(j['tokens'], '.0f')}")
            if j["errors"]:
                bad = next(r for r in res if r["error"])
                print(f"structured output failed: {bad['error']}")
            sys.stdout.flush()

    # A grammar guarantees the shape only if the answer is allowed to finish.
    cut = ask(a.port, a.model, orders[1]["text"], SCHEMA, max_tokens=20)
    try:
        json.loads(cut["text"])
        whole = "yes"
    except ValueError:
        whole = "no"
    print(f"cut-off test: max_tokens 20 with the schema -> finish_reason {cut['finish']}, valid JSON: {whole} "
          f"({cut['text'][:48]!r}…)")

    def change(a_, b_):
        return (b_ - a_) / a_ * 100 if a_ and b_ is not None else None
    s = summary
    itl1 = change(s["free c1"]["itl"], s["schema c1"]["itl"])
    itl8 = change(s[f"free c{a.users}"]["itl"], s[f"schema c{a.users}"]["itl"])
    compile_ms = (s["fresh c1"]["ttft"] - s["schema c1"]["ttft"]) if s["fresh c1"]["ttft"] and s["schema c1"]["ttft"] else None
    print(f"schema ITL change at 1 user: {fmt(itl1, '+.1f')}% · at {a.users} users: {fmt(itl8, '+.1f')}%")
    first = s["schema c1"].get("first_ttft")
    print(f"first request with a schema since the server started: TTFT {fmt(first, '.0f')} ms (the grammar engine sets "
          f"itself up for this model's vocabulary, once)")
    print(f"a new schema every request: TTFT p50 {fmt(s['fresh c1']['ttft'], '.0f')} ms against "
          f"{fmt(s['schema c1']['ttft'], '.0f')} ms cached ({fmt(compile_ms, '+.0f')} ms)")
    fh, sh = s["free hot c1"], s["schema hot c1"]
    print(f"sampled at temperature 1: matches the schema {fh['schema']}/{fh['n']} free, {sh['schema']}/{sh['n']} with it; "
          f"fields right {fh['right']}/{3 * fh['n']} free, {sh['right']}/{3 * sh['n']} with it")
    print(f"result change: itl1 {fmt(itl1, '+.1f')}%, itl{a.users} {fmt(itl8, '+.1f')}%, compile {fmt(compile_ms, '+.0f')} ms, "
          f"first {fmt(first, '.0f')} ms")

    with open(os.path.join(a.out, "structured.json"), "w", encoding="utf-8") as f:
        json.dump({"model": a.model, "summary": summary, "cutoff": cut, "answers": saved}, f, indent=1)


if __name__ == "__main__":
    main()
