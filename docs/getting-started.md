# Getting started with Tokenpath

From a Windows PC with an NVIDIA GPU to every page of Tokenpath working: about an hour, most of it downloads. Each part says how to check it worked. The app's **Setup** page checks the same things and offers a fix for most of them. On a Linux machine, read [On Linux](#on-linux) first: most of this guide still applies, without WSL.

## 1. What you need

- Windows 10 (22H2) or Windows 11, with virtualisation enabled in the BIOS (WSL needs it).
- An NVIDIA GPU with 8 GB or more, and a current Windows driver from nvidia.com. Nothing to install inside Linux: WSL shares the Windows driver.
  - The labs are tested on an RTX 3070 (8 GB) with driver 560.94. vLLM 0.19.1 works with that; NIM containers (Lab 5) need driver 580 or later.
  - On another card, Setup recognises it: Labs 2, 11 and 12 take its memory bandwidth from it, and Labs 2 and 5 its bus width. For a card Setup doesn't know, type the bus width into Labs 2 and 5 and the bandwidth into Labs 2, 11 and 12 (the defaults are the 3070's: 256 bits, 448 GB/s). If Setup can't see your card, or found the wrong one, pick yours under *Your GPU* on the Setup page.
- Free disk: about 40 GB on the drive that holds Ubuntu's disk (vLLM, models, the uv cache), plus about 20 GB on C: if you use Docker Desktop for Lab 5's NIM image.
- An internet connection for the first downloads.
- Git, to get the code: `winget install Git.Git` in a Windows terminal, or [git-scm.com](https://git-scm.com/download/win).

## On Linux

Tokenpath runs on Linux (x64) too. The labs then run in your own bash instead of WSL, so the guide changes in a few places:

- **Skip part 2 (WSL).** Install NVIDIA's Linux driver instead (your distribution's driver package, or nvidia.com) and check that `nvidia-smi` lists your card.
- **Docker (Labs 5 and 9):** Docker Engine and the [NVIDIA Container Toolkit](https://docs.nvidia.com/datacenter/cloud-native/container-toolkit/latest/install-guide.html) instead of Docker Desktop, and your user in the `docker` group (or rootless Docker), so the labs can run `docker` without sudo. To check: `docker run --rm --gpus all ubuntu nvidia-smi` prints your GPU. Lab 9 also needs kubectl: its first step installs one, checked against its published SHA-256, when none is found.
- **Keys:** export them in the environment you start Tokenpath from (in `~/.profile`, for example), or use **Set keys…**, which stores them in `~/.inferencelabs.env`, readable only by you.
- **Start it:** `./start-labs.sh` in the repo folder builds and opens the app (it needs the .NET 10 SDK), or unpack a release's `tokenpath-…-linux-x64.tar.gz` and run `./tokenpath.sh` in the folder it makes. Either opens the window in a session of its own, so you can close the terminal. The app needs a desktop session (X11, or Wayland through XWayland); if no window appears, `runs/tokenpath.log` says why.
- **Disk:** the labs' tools and models go to your home folder; Lab 5's NIM image goes where Docker keeps its images (`docker info` calls it Docker Root Dir; usually `/var/lib/docker`).

Setup's first group is then **This Linux machine**, and Lab 5's check step looks for the Linux driver instead of WSL's shared one. The labs' text still describes the WSL layer where it explains Windows; on Linux that layer is simply your kernel. Tested so far by running the Linux build inside WSL, which uses the same code path as a Linux machine; reports from real Linux machines are welcome.

## 2. WSL and Ubuntu 24.04

In a Windows terminal (PowerShell):

```powershell
wsl --install -d Ubuntu-24.04
```

Restart if it asks, then open Ubuntu from the Start menu and create your Linux user. To check it worked:

```powershell
wsl -d Ubuntu-24.04 -- nvidia-smi
```

It should print your GPU. If it says the command isn't found, update the Windows NVIDIA driver and run `wsl --update`. (Type `--`, not `--exec`: `--` runs the command through Ubuntu's shell, which finds `nvidia-smi`; with `--exec`, WSL starts it directly and says it doesn't exist.)

To use a distribution with another name, set the Windows user variable `INFERENCELABS_WSL_DISTRO` to its name.

### If Ubuntu is slow to start

Stock Ubuntu images under WSL can wait forever on two services, `snapd` and `landscape-client`. You notice it as a 20-second pause before the first command after a break, and as "Failed to start the systemd user session" in the output. Setup shows it as **Ubuntu's start-up: never finishes**. If you don't use snaps (`snap list` says none are installed), switch both off in an Ubuntu terminal:

```bash
sudo systemctl disable --now landscape-client.service snapd.service snapd.socket snapd.seeded.service
```

Then `wsl --shutdown` in Windows, and open Ubuntu again: it should answer in a second or two.

## 3. The .NET 10 SDK

Install it from https://dotnet.microsoft.com/download (the SDK, not only the runtime). To check: `dotnet --list-sdks` shows a line starting with `10.`.

## 4. Keys

You need two, both free:

| Key | Where | Used by |
|---|---|---|
| NVIDIA API key (`nvapi-…`) | build.nvidia.com: sign in, then "Get API Key" | Lab 1's hosted model; NIM images in Lab 5 |
| Hugging Face read token (`hf_…`) | huggingface.co, Settings, Access Tokens, a "Read" token | tokenizers and model downloads |

Set them as **Windows user environment variables**: Start menu, "Edit environment variables for your account", New. Use the names `NVIDIA_API_KEY` and `HF_TOKEN` (the app also accepts `HUGGING_FACE_INFERENCE_LABS_READ` for the token). Don't paste keys into a chat or a command line. (Lab 1's **Set keys…** is the other way: it stores them in Ubuntu, readable only by you.)

The app passes them into Ubuntu for each run itself. If you also want them in your own Ubuntu terminals, Setup has a "keys in a new Ubuntu terminal" check that explains the two lines it needs (`WSLENV` plus a block in `~/.bashrc` that exports `HF_TOKEN` and `NGC_API_KEY`).

Some labs use gated models (Meta's Llama tokenizer, for example): request access on the model's Hugging Face page. Until it's approved, the labs use an ungated copy with the same tokenizer.

## 5. Docker Desktop (Labs 5 and 9 only)

Install Docker Desktop, then in Settings, Resources, WSL integration, switch on `Ubuntu-24.04`. To check: `docker version` in Ubuntu shows a Server section. Lab 5's `docker login nvcr.io` step is yours to run: the lab shows the command.

## 6. Get the code and start the app

```powershell
git clone https://github.com/joslat/tokenpath.git
cd tokenpath
.\start-labs.cmd
```

`start-labs.cmd` builds the app (about a minute the first time, seconds afterwards) and opens it. `start-labs calculator`, `start-labs observe` or `start-labs lab5` open a page directly. If it says the app is already open, use that window, or close it so the script can rebuild.

No .NET SDK? Each [release](https://github.com/joslat/tokenpath/releases) has a ready-to-run zip for Windows instead:
unzip it and double-click `Tokenpath.cmd`. The app isn't code-signed, so Windows SmartScreen may warn the first
time (**More info → Run anyway**). Everything below is the same.

## 7. First run: Start here, Setup, then Lab 1

1. The app opens on **Start here**: what you'll learn, the route in four stages, and the lab to do next. It opens on **Setup** instead while something blocks Lab 1.
2. On **Setup**, press **Check again** (local checks) or **Run all checks, online too** (also tests your keys). Red rows block the labs; each has a button or a command to fix it.
3. Open **Lab 1**. Its card at the top says how long it takes and what it needs. Its steps 2 and 3 install `uv` (into `~/.local/bin`) and AIPerf (into `~/.venvs/inferencelabs`). You run them: read each command first, the chips explain every part.
4. Step 4 gives the app your keys. Steps 5–9 calibrate AIPerf against a small local mock server; the rest of Lab 1 benchmarks NVIDIA's hosted model. None of it needs the GPU.
5. When you open the **Report** tab, it first asks three explain-it-back questions. Answer them, or skip them, and the report opens.

## 8. Your GPU: vLLM

Labs 2 to 5, Labs 10 to 12 and Observe's Live mode serve models on your GPU with vLLM.

1. Install vLLM once: Lab 2's step "Install vLLM in its own venv", or **Install vLLM** on Observe's Road to Live (it runs the same step). It puts vLLM 0.19.1 in `~/.venvs/vllm`: a few minutes, about 11 GB on disk.
2. Download the models: Lab 2's "Download the weights" step, or **Download** on Observe's Road to Live (Lab 5's check step).
3. Before starting a server, close games, video and anything else that uses the GPU: vLLM only gets the memory Windows leaves free.

## 9. Observe, live

Open **Observe**. With no server it runs its simulator and says SIMULATED.

1. On **Road to Live**, press **Start vLLM**. It runs Lab 5's server step (Qwen3-0.6B on port 8000) and takes about a minute to load. Observe switches to Live by itself when it answers.
2. Pick 1, 4 or 16 agents and press **Run agents**. With 16, the queue forms: their prompts don't all fit in the KV cache at once.
3. **Stop server** frees the GPU. A server started from any lab (Lab 2's, say) works too: press Live.

### Moving to another machine

On **Start here**, **Export progress…** saves your progress in one `.zip`: every lab's notebook (predictions,
answers, the stations you've marked) and runs, the Calculator's state and Observe's recordings. The runs bring their
console and server logs, which can show this machine's paths and your user name. Setup's results, the card you picked
and the app's error log stay behind, because they describe this machine; Setup checks the new one. The export refuses
to write a file that holds a key (in its text or its name), and names the file to clean.

On the other machine, **Import progress…** shows what the file would change, lab by lab, before anything does:
- A lab in the file takes the file's notebook and runs. The runs already there stay on disk, but leave the lab's
  record. The card warns when the file has less of a lab done than this machine.
- Labs the file doesn't hold stay as they are.
- Commands you edited by hand come with the file and run when you press **Run**, so import only files you trust.

What the import replaces is saved first in `runs/backups/`, with a list of what it adds. Files already here, byte for
byte, are left alone, so importing the same file twice changes nothing.

- **Failures:** if anything fails part-way, everything is put back as it was. If Tokenpath is cut off mid-import (it
  crashes, or the machine stops), it puts things back the next time it starts, and Start here says so. If that fails
  too, it says where the files it had set aside are, under `runs/backups/`, and never tries again by itself.
- **Undo:** **Undo…** shows what the backup would put back and remove, and **Restore** does it. After a restore,
  **Undo…** offers to redo the import.
- **Backups:** **Import progress…** with a backup does the same later, but only from this machine's `runs/backups/`.
  Restoring removes files, so a backup sent from anywhere else is refused.
- **Timing:** stop running steps before importing, and close any other Tokenpath window: the import waits until it
  is the only one open, since a lab open elsewhere would save its old notebook over the imported one. Until the
  import ends, the other pages wait, and so does closing the window.
- **Disk space:** backups are never deleted by Tokenpath, nor are the folders a failed recovery leaves in
  `runs/backups/`. Each holds what it replaced: an undo on a new machine holds the whole import. Delete the ones you
  no longer need. An import first checks there is room for what it unpacks and for its backup.

## 10. When something goes wrong

| What you see | What it means | What to do |
|---|---|---|
| Setup's WSL row is red, or the app says "WSL's service has failed (Wsl/Service/E_UNEXPECTED)" | WSL's Windows service is in a bad state | `wsl --shutdown` in a Windows terminal (it closes open Ubuntu windows), then run the checks again |
| The first step after a pause takes 20 s; "Failed to start the systemd user session" in the output | Ubuntu's start-up never finishes (part 2) | Switch off `snapd` and `landscape-client` as shown in part 2 |
| Downloads from Hugging Face, GitHub or NVIDIA hang inside Ubuntu | A network path problem between WSL and those sites (often the MTU) | `wsl --shutdown` and try again; if it repeats, `sudo ip link set dev eth0 mtu 1400` in Ubuntu (until the next restart) |
| vLLM stops with "out of memory" or "No available memory for the cache blocks" | Another program holds GPU memory | Close it; Lab 5's `headroom` parameter leaves more for Windows |
| Lab 5's NIM step says "skipped on this machine" | NIM images need driver 580 or later | Update the driver, or use the lab's vLLM path, which works without it |
| Lab 5's disk check fails | Docker Desktop's disk is on C: | Free space on C:; Lab 5's last step removes the NIM image afterwards |
| `start-labs` says the app is already open | The open copy locks the build output | Close it, then run `start-labs` again |
