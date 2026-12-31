# Labs

Every lab works the same way: **predict → measure → explain**.

## 1 · The top of a lab

<img src="img/lab-top.png" width="900" alt="The top of Lab 2">

1. **Run · Report · Glossary:** the steps, your report, and every term.
2. **Predict first:** when it's on, each measured step asks for your guess.
3. **Why this lab:** words in green explain themselves on hover.
4. **What it teaches and needs:** time, outcome, and a ✓ for each need.

Further down, the **Parameters** card fills the commands. Some values follow your card: the bus width and bandwidth
from its spec, and on a card with more memory, the plan for its size (Lab 3's prefix pool, Lab 5's sweep). A green
line under the box says where a value comes from. On 16 GB and more, Lab 2 also offers a bigger model with a
**Use it** button.

## 2 · A step

<img src="img/lab-step.png" width="900" alt="A lab step with its command, console and bubbles">

1. **Your prediction:** the hint gives you the arithmetic.
2. **Hover any part:** every chip of the command explains itself.
3. **What it does:** the chip you hovered. Click a chip to pin it.
4. **Run it:** it runs in Ubuntu. Locked until the step it needs is ready.
5. **Live output:** as it happens.
6. **Bubbles:** they point at the lines that matter as they arrive.

A step can also carry **link buttons** (↗) under its text. They open a web page, such as a model's page on Hugging
Face before you decide to download it, and the tooltip shows the address first.

Below the bubbles: the results, and checks for errors, output length, tokenizer and sample size.

## 3 · Explain it back

<img src="img/lab-recall.png" width="900" alt="Three explain-it-back questions before the report">

1. **A question:** answer in your own words, as if explaining it to a colleague.
2. **Then the report:** compare with what a good answer covers, or skip.

<a id="the-report"></a>

## 4 · The report

<img src="img/lab-report.png" width="900" alt="Lab 2's report">

1. **Save or copy:** as Markdown.
2. **Explain it back:** your answers, and what a good answer covers, stay with the report.
3. **What it cost:** tokens used, as counted by the server.
4. **The physics, checked:** the floor your GPU's bandwidth predicts, against what you measured: tiles, a table and a chart.

Further down: your guesses beside the measurements, a one-sentence summary, and what the run can't tell you.

**Share your card's result (Lab 2).** Once both BF16 models are measured, the report offers a small JSON: the card,
driver and vLLM version, the fixed cost per token, the effective bandwidth, each model's ITL and the sweep's peak. No
names, paths or keys. *Save for a pull request* writes it to `community/results/`, where it joins the
[community table](https://github.com/joslat/tokenpath/blob/main/community/README.md) of decode floors, card by card.
Labs 3 and 5 offer theirs the same way, into `community/results/lab3/` and `lab5/`: prefix caching's TTFT speed-up
and hit rates, and the serving curve's ITL, peak throughput and knee. Lab 5's counts only for a sweep against vLLM.

**AIPerf's own dashboard.** Under the title, *Open in AIPerf's dashboard* starts `aiperf plot --dashboard` in WSL
over the lab's runs, each under its step's name, and opens it in your browser:
- the runs compared, each step or sweep level a point;
- every request of one run over time.

*What it runs* shows the script. Stop, or closing the app, ends it. On your own GPU the benchmarks also record GPU
readings (`--gpu-telemetry pynvml`), which fill its per-GPU charts.

**Watch a run live.** Each AIPerf step has a *Watch live in AIPerf's dashboard* switch. With it on, the run serves
AIPerf's own live page, which opens in your browser about 12 s in and closes when the run ends. The console then also
shows a metrics block every 5 s.

**Energy and cost per token.** With those readings, the report adds the GPU's power, energy per output token and
tokens per joule for each run. It also shows what a million output tokens cost in electricity and on a cloud GPU, at
prices you set. For a sweep it picks the cheapest number of users that still meets your latency targets, and sends it
to the Calculator.

[← Setup](setup.md) · [Calculator →](calculator.md)
