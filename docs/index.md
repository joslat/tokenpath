<p align="center">
  <img src="brand/tokenpath-logo.png" width="520" alt="Tokenpath: LLM Inference Performance Lab">
</p>

<p align="center">
  <b>Follow a token from prompt to GPU and back.</b><br>
  Learn how LLMs are served, what makes them fast, and how NVIDIA's serving stack fits together: measured on your own
  GPU where one GPU can show it, predicted or simulated where it can't.
</p>

<table>
  <tr>
    <td align="center"><a href="tour/labs/"><img src="tour/img/hero-labs.png" height="200" alt="A lab step: the command explained chip by chip, live output and bubbles"></a></td>
    <td align="center"><a href="tour/calculator/"><img src="tour/img/hero-calculator.png" height="200" alt="The Calculator: eleven sizing formulas on one hand"></a></td>
    <td align="center"><a href="tour/observe/"><img src="tour/img/hero-observe.png" height="200" alt="Observe: the serving stack, layer by layer"></a></td>
  </tr>
  <tr>
    <td align="center"><b>Twelve labs</b><br>predict · measure · explain</td>
    <td align="center"><b>Calculator</b><br>traffic in, GPUs out</td>
    <td align="center"><b>Observe</b><br>watch the server work</td>
  </tr>
</table>

## Start

1. Install WSL, the .NET 10 SDK and two free keys.
2. Clone [the repo](https://github.com/joslat/tokenpath) and run `.\start-labs.cmd` in its folder.
3. Follow **Start here** in the app.

[Quickstart](quickstart.md) · [Tour of the app](tour/README.md) · [Full setup guide](getting-started.md) · [Roadmap](roadmap.md)

Labs 2–5 and 10–12 run on one consumer NVIDIA GPU with 8 GB or more; Lab 1 uses NVIDIA's free hosted endpoint; Labs 6–9
need no GPU.

!!! note "Independent project"
    Tokenpath is an independent learning project. It is not affiliated with, sponsored or endorsed by NVIDIA. NVIDIA,
    NIM, Dynamo, TensorRT-LLM and AIPerf are trademarks of NVIDIA Corporation.
