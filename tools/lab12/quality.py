#!/usr/bin/env python3
"""Lab 12's quality check: how much a quantized model's predictions moved, against the same model in BF16.

Runs against an OpenAI-compatible vLLM server (standard library only, so any python3 works):

  python3 tools/lab12/quality.py --port 8000 --model Qwen/Qwen3-1.7B --out runs/lab12/bf16/<time>
  python3 tools/lab12/quality.py --port 8000 --model <quantized> --out <run dir> --reference runs/lab12/bf16

Three measurements, each saved in <out>/quality.json and printed as one line:

  perplexity        exp(mean negative log-probability) of every token of tools/lab12/eval_text.txt, as the model
                    reads it. Lower is better; a quantized model is usually a little higher than its BF16 original.
  top-1 agreement   at each of those positions, does the model's most likely next token match the BF16 run's?
  answers           20 short questions (tools/lab12/questions.json), greedy: how many are right, and how many
                    answers match the BF16 run's token for token.

--reference is a step's runs folder: the newest run in it with a quality.json is used. Without it (the BF16 step
itself), the run becomes the reference for the others.
"""
import argparse
import json
import math
import os
import re
import sys
import urllib.error
import urllib.request

HERE = os.path.dirname(os.path.abspath(__file__))


def right_answer(text, accepted):
    """True when one of the accepted answers appears as a whole word or number: "12" in "It is 12." but not in "120",
    "7" not in "17", "Au" not in "Austen"."""
    low = text.lower()
    return any(re.search(r"(?<![0-9a-z])" + re.escape(x.lower()) + r"(?![0-9a-z])", low) for x in accepted)


def post(port, body, timeout=120):
    req = urllib.request.Request(f"http://127.0.0.1:{port}/v1/completions", data=json.dumps(body).encode(),
                                 headers={"Content-Type": "application/json"})
    with urllib.request.urlopen(req, timeout=timeout) as r:
        return json.load(r)


def passages(path):
    with open(path, encoding="utf-8") as f:
        text = f.read()
    return [p.strip() for p in text.split("\n\n") if p.strip()]


def score_passage(port, model, text):
    """Log-probability of each token after the first, and the model's top token at each position."""
    r = post(port, {"model": model, "prompt": text, "max_tokens": 1, "temperature": 0, "prompt_logprobs": 1,
                    "return_token_ids": True})
    c = r["choices"][0]
    ids = c.get("prompt_token_ids") or []
    lps, tops = [], []
    for i, entry in enumerate(c.get("prompt_logprobs") or []):
        if not entry:            # the first token has no prediction
            continue
        top = next((tid for tid, e in entry.items() if e.get("rank") == 1), None)
        # Each position lists the actual token and, when it isn't the most likely one, the top token too.
        actual = str(ids[i]) if i < len(ids) else None
        if actual not in entry:
            others = [tid for tid in entry if tid != top]
            actual = others[0] if others else top
        if actual is not None:
            lps.append(entry[actual]["logprob"])
        tops.append(int(top) if top is not None else -1)
    return lps, tops


def newest_reference(folder):
    if not folder or not os.path.isdir(folder):
        return None
    runs = sorted((d for d in os.listdir(folder) if os.path.isfile(os.path.join(folder, d, "quality.json"))), reverse=True)
    if not runs:
        return None
    with open(os.path.join(folder, runs[0], "quality.json"), encoding="utf-8") as f:
        return json.load(f)


def main():
    ap = argparse.ArgumentParser(description=__doc__.split("\n")[0])
    ap.add_argument("--port", type=int, default=8000)
    ap.add_argument("--model", required=True)
    ap.add_argument("--out", required=True, help="the run folder: quality.json goes there")
    ap.add_argument("--reference", help="the BF16 step's runs folder, to compare with")
    ap.add_argument("--text", default=os.path.join(HERE, "eval_text.txt"))
    ap.add_argument("--questions", default=os.path.join(HERE, "questions.json"))
    a = ap.parse_args()

    try:
        lps, tops, per = [], [], []
        for p in passages(a.text):
            l, t = score_passage(a.port, a.model, p)
            lps += l
            tops += t
            per.append(len(t))
        with open(a.questions, encoding="utf-8") as f:
            questions = json.load(f)
        answers = []
        for q in questions:
            r = post(a.port, {"model": a.model, "prompt": f"Question: {q['q']}\nAnswer:", "max_tokens": 24, "temperature": 0,
                              "stop": ["\n"], "return_token_ids": True})
            c = r["choices"][0]
            text = c.get("text", "")
            ok = right_answer(text, q["a"])
            answers.append({"q": q["q"], "text": text, "ids": c.get("token_ids") or [], "ok": ok})
    except (urllib.error.URLError, OSError, KeyError, ValueError) as e:
        print(f"quality check failed: {e}", file=sys.stderr)
        return 1

    if not lps:
        print("quality check failed: the server returned no prompt log-probabilities", file=sys.stderr)
        return 1
    ppl = math.exp(-sum(lps) / len(lps))
    right = sum(x["ok"] for x in answers)
    result = {"model": a.model, "tokens": len(lps), "perplexity": ppl, "tops": tops, "passages": per,
              "answers": answers, "right": right, "questions": len(answers)}
    print(f"perplexity: {ppl:.3f} over {len(lps):,} tokens of the evaluation text")
    print(f"answers: {right} of {len(answers)} right")

    ref = newest_reference(a.reference)
    if ref is not None:
        if ref.get("passages") != per:
            print("top-1 agreement: not comparable (the reference read the text in other pieces: another tokenizer?)")
        else:
            same = sum(1 for x, y in zip(tops, ref["tops"]) if x == y)
            result["top1_agreement"] = 100 * same / len(tops)
            print(f"top-1 agreement with the reference: {result['top1_agreement']:.1f}% of {len(tops):,} positions")
        ra = {x["q"]: x for x in ref.get("answers", [])}
        # Token ids when the server returned them, else the text.
        same_ans = sum(1 for x in answers if x["q"] in ra and (x["ids"], x["text"]) == (ra[x["q"]]["ids"], ra[x["q"]]["text"]))
        result["answers_identical"] = same_ans
        print(f"answers identical to the reference: {same_ans} of {len(answers)}, token for token")
        result["reference_perplexity"] = ref.get("perplexity")
        if ref.get("perplexity"):
            result["perplexity_change"] = 100 * (ppl - ref["perplexity"]) / ref["perplexity"]
            print(f"perplexity change against the reference: {result['perplexity_change']:+.2f}%")
    elif a.reference:
        print("no reference yet: run the BF16 step first to compare against it")

    os.makedirs(a.out, exist_ok=True)
    with open(os.path.join(a.out, "quality.json"), "w", encoding="utf-8") as f:
        json.dump(result, f)
    return 0


if __name__ == "__main__":
    sys.exit(main())
