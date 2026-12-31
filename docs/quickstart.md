# Quickstart

From a Windows PC with an NVIDIA GPU to your first measurement. About an hour, mostly downloads.
Every detail, and what to do when something goes wrong: [getting-started.md](getting-started.md).
On Linux, skip WSL and start with `./start-labs.sh`: [the Linux notes](getting-started.md#on-linux) say what else changes.

## 1 · Install

| What | How | It worked if… |
|---|---|---|
| NVIDIA driver | A current Windows driver from nvidia.com (nothing to install inside Linux) | |
| WSL + Ubuntu 24.04 | `wsl --install -d Ubuntu-24.04` in a Windows terminal. Restart if asked, then open Ubuntu once and create your Linux user | `wsl -d Ubuntu-24.04 -- nvidia-smi` shows your GPU (not found? update the driver, then `wsl --update`) |
| Git | `winget install Git.Git` in a Windows terminal, or [git-scm.com](https://git-scm.com/download/win) | `git --version` prints a version |
| .NET 10 SDK | [dotnet.microsoft.com/download](https://dotnet.microsoft.com/download) | `dotnet --list-sdks` shows a `10.` line |
| Docker Desktop *(Labs 5 and 9 only)* | Install [Docker Desktop](https://www.docker.com/products/docker-desktop/), then turn on WSL integration for Ubuntu-24.04 | `docker version` in Ubuntu shows a Server section |

## 2 · Two free keys

| Windows user variable | Get it from |
|---|---|
| `NVIDIA_API_KEY` (`nvapi-…`) | [build.nvidia.com](https://build.nvidia.com): sign in, **Get API Key** |
| `HF_TOKEN` (`hf_…`) | [huggingface.co/settings/tokens](https://huggingface.co/settings/tokens): a Read token |

Start menu → **Edit environment variables for your account** → **New**. Never paste a key into a terminal or a chat. (Lab 1's **Set keys…** is the other way: it stores them in Ubuntu, readable only by you.)

## 3 · Get the code and start

```powershell
git clone https://github.com/joslat/tokenpath.git
cd tokenpath
.\start-labs.cmd
```

It builds the app, then opens it. The first build takes about a minute. Press **? Tour** (or F1) on any page for a guided tour.

<img src="tour/img/app-map.png" width="820" alt="Tokenpath's window: the sidebar, the status chips and the page">

[What each part of the window does →](tour/README.md)

## 4 · Check Setup

<img src="tour/img/setup.png" width="820" alt="The Setup page">

1. **Verdict:** whether you're ready. **Check again** runs the local checks; **Run all checks, online too** also tests your keys.
2. **A group of checks:** each row says what it found and how to fix it.
3. **Your keys:** shown by length and prefix only, never the value.
4. **Your GPU:** the card Setup found. If it's wrong, or Setup couldn't see it, pick yours here: the labs take its bandwidth and bus width from it.

Fix anything red. On a new PC the verdict stays amber, **Ready to start Lab 1: its steps 2–3 install uv and AIPerf**. That's expected: press **Start Lab 1 →**.

## 5 · Lab 1

<img src="tour/img/quick-lab1.png" width="820" alt="A Lab 1 step: predict, then run">

1. **Predict:** write your guess first.
2. **Run:** the measured value lands beside your guess.

Then follow **Start here**: it always shows the lab to do next.

**Next:** [the tour](tour/README.md) · [Labs](tour/labs.md) · [Calculator](tour/calculator.md) · [Observe](tour/observe.md)
