"""Print an Observe recording's timeline, to write a story's cards from; optionally write a story file to fill in.

    python tools/observe/story_timeline.py SESSION.jsonl
    python tools/observe/story_timeline.py SESSION.jsonl --skeleton

Times are the recording's own (the `t` of its events), which is what a story card's `clock_s` reads in a replay.
The replay itself skips the quiet time before the first run: it starts 1 s before it.

The timeline lists each metrics poll (what vLLM reported: running, waiting, KV cache, and how many prompt tokens and
prefix-cache hits were added since the poll before), each agent call (its prompt as the agent estimated it), its first
token (TTFT), when it ended (tokens, as the server counted them, and the time per token after the first), tool steps,
and the run's start and end.

--skeleton writes SESSION.story.json beside the session (never over an existing one), with a card for the run's start,
its first token and its end. Fill in the title, the about line and the texts, add cards where the timeline shows
something worth saying, and see CONTRIBUTING.md, "Writing a story".
"""
import json
import math
import sys
from pathlib import Path

LEAD_IN = 1.0   # SessionPlayer.LeadIn: a replay starts this long before the first run


def load(path):
    with open(path, encoding="utf-8") as f:
        lines = [json.loads(line) for line in f if line.strip()]
    if not lines or lines[0].get("kind") != "inference-labs.observe.session":
        sys.exit(f"{path}: not an Observe session (its first line should be the session header)")
    return lines[0], lines[1:]


def timeline(events):
    calls, first_tok, last_tok, rows = {}, {}, {}, []
    prev = None
    for e in events:
        kind, t = e.get("e"), e.get("t", 0.0)
        if kind == "metrics":
            m = e.get("m") or {}
            text = f"vLLM: {m.get('running', 0):.0f} running, {m.get('waiting', 0):.0f} waiting, KV cache {100 * (m.get('kv') or 0):.0f}%"
            if (m.get("at") or 0) < 0:
                text += " (the last poll before the recording started)"
            if prev is not None and m.get("prompt") is not None and prev.get("prompt") is not None:
                dp = m["prompt"] - prev["prompt"]
                dq = (m.get("pq") or 0) - (prev.get("pq") or 0)
                dh = (m.get("ph") or 0) - (prev.get("ph") or 0)
                if dp:
                    text += f"; +{dp:,.0f} prompt tokens"
                if dq > 0:
                    pct = 100 * dh / dq
                    # Never round a miss up to 100% or a hit down to 0%: 8,208 of 8,248 is 99.5%, 9,999 of 10,000 99.9%.
                    shown = ("100%" if dh == dq else "0%" if dh == 0
                             else f"{math.floor(pct * 10) / 10:.1f}%" if pct > 99 else f"{math.ceil(pct * 10) / 10:.1f}%" if pct < 1
                             else f"{pct:.0f}%")
                    text += f"; prefix cache: {dh:,.0f} of {dq:,.0f} looked up were hits ({shown})"
            if m.get("pre"):
                text += f"; {m['pre']:.0f} preemptions so far"
            prev = m
            rows.append((t, text))
        elif kind == "batch":
            rows.append((t, f"run starts: {e.get('agents')} agents"))
        elif kind == "end_batch":
            rows.append((t, "run ends"))
        elif kind == "call":
            calls[e["id"]] = e
            rows.append((t, f"agent {e['agent']}: {e['step']} call {e['id']} sent, about {e.get('prompt', 0):,} prompt tokens"))
        elif kind == "tok":
            i = e.get("id")
            last_tok[i] = t
            if i not in first_tok and i in calls:
                first_tok[i] = t
                rows.append((t, f"call {i}: first token, TTFT {1000 * (t - calls[i]['t']):.0f} ms"))
        elif kind == "done":
            i = e.get("id")
            u = e.get("usage") or {}
            n = u.get("completion")
            text = f"call {i}: done"
            if n:
                text += f", {n} tokens out of {u.get('prompt', 0):,} in"
                if n > 1 and i in first_tok:
                    text += f", {1000 * (last_tok[i] - first_tok[i]) / (n - 1):.1f} ms per token after the first"
            rows.append((t, text))
        elif kind == "tool":
            rows.append((t, f"agent {e['agent']}: tool starts"))
        elif kind == "agent_done":
            rows.append((t, f"agent {e['agent']}: {e.get('status', 'done')}" + (f" ({e['error']})" if e.get("error") else "")))
    return rows


def skeleton(header):
    about = f"Recorded {header.get('recorded_at', '')[:10]} on {header.get('gpu') or 'a GPU'}, {header.get('model', '')} in {header.get('server', 'vLLM')}: TODO what happens."
    return {
        "title": "TODO a short title",
        "about": about,
        "general": False,
        "cues": [
            {"id": "start", "when": "batch_started", "target": "TourAgentPane", "pause": True,
             "title": "TODO what starts", "text": "TODO the situation, and what to watch."},
            {"id": "first-token", "when": "first_token", "target": "TourSpans", "pause": True,
             "title": "First token after {ttft_ms:0} ms", "text": "TODO why it took that long."},
            {"id": "done", "when": "batch_finished", "target": "TourSplit", "pause": True,
             "title": "TODO what it shows",
             "text": "The run took {batch_s:0.0} s, and {queue_pct:0}% of the agents' time went to waiting for a first token. TODO the lesson."},
        ],
    }


def main(argv):
    args = [a for a in argv if not a.startswith("--")]
    flags = [a for a in argv if a.startswith("--")]
    if len(args) != 1 or any(f != "--skeleton" for f in flags):
        sys.exit(__doc__)
    path = Path(args[0])
    header, events = load(path)
    print(f"{path.name}: {header.get('mode')} · {header.get('agents')} agents · {header.get('model')} · "
          f"{header.get('server')} · {header.get('gpu')} · {header.get('duration_s', 0):.1f} s · {header.get('events')} events")
    batches = [e["t"] for e in events if e.get("e") == "batch"]
    if batches:
        print(f"The replay starts at t = {max(0.0, batches[0] - LEAD_IN):.2f} s: {LEAD_IN:.0f} s before the first run, "
              "or at the recording's start if that is sooner.")
    for t, text in timeline(events):
        print(f"{t:7.2f}  {text}")
    if "--skeleton" in argv:
        story = path.with_name(path.name[: -len(".jsonl")] + ".story.json") if path.name.endswith(".jsonl") else None
        if story is None:
            sys.exit("--skeleton needs a .jsonl session file")
        if story.exists():
            sys.exit(f"{story} exists: not overwritten")
        with open(story, "w", encoding="utf-8", newline="\n") as f:
            json.dump(skeleton(header), f, ensure_ascii=False, indent=2)
            f.write("\n")
        print(f"wrote {story}: fill in every TODO")


if __name__ == "__main__":
    sys.stdout.reconfigure(encoding="utf-8")
    main(sys.argv[1:])
