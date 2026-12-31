namespace InferenceLabs.Observatory.Model;

/// <summary>One layer of the serving stack, as Lab 5 draws it (top to bottom). <see cref="Short"/> is for narrow slabs.</summary>
public sealed record StackLayer(string Id, string Label, string Role, string Explain, string? Short = null)
{
    public string ShortLabel => Short ?? Label;
}

/// <summary>The eight layers of "your own NIM, one layer at a time", top to bottom.</summary>
public static class StackLayers
{
    public const string Client = "aiperf";
    public const string Api = "api";
    public const string Nim = "nim";
    public const string Engine = "eng";
    public const string Docker = "dock";
    public const string Wsl = "wsl";
    public const string Windows = "win";
    public const string Gpu = "gpu";

    public static readonly IReadOnlyList<StackLayer> All =
    [
        new(Client, "AIPerf / client", "load generator: sends requests, times every token",
            "Whoever sends the requests. Here that is the demo agent (and AIPerf when a lab runs a sweep). The client sees only two moments per request: when the first token arrives (TTFT) and the gaps between the next ones (ITL).", "Client"),
        new(Api, "OpenAI API :8000", "/v1/chat/completions, streaming",
            "The HTTP front end. It turns the messages into a prompt with the model's chat template, counts its tokens, and streams each new token back as a server-sent event (data: {...} lines, then data: [DONE]).", "OpenAI API"),
        new(Nim, "NIM container", "checks the GPU, picks a profile, health",
            "NVIDIA's packaging around an engine: on start it checks the GPU and driver, picks a pre-built profile (engine, precision, parallelism) and exposes health and metrics. On this PC the NIM can't start (driver too old), so the server is plain vLLM and this layer is bypassed.", "NIM"),
        new(Engine, "vLLM engine", "continuous batching, KV cache",
            "The scheduler. At every step it decodes one token for every running sequence and admits waiting requests when there is room in the KV cache and in the step's token budget. Prefill computes the prompt's keys and values; blocks already in the prefix cache are reused instead."),
        new(Docker, "Docker + GPU toolkit", "passes the GPU into containers",
            "The NVIDIA Container Toolkit maps the GPU device and the driver's user-space libraries into the container (docker run --gpus all). It adds no work per token: kernels go straight through. In these labs only the NIM (Lab 5) runs in Docker; vLLM runs from ~/.venvs/vllm straight in WSL, so for vLLM this layer is not in the path.", "Docker + toolkit"),
        // On Linux the same two layers are the machine's own kernel and NVIDIA's Linux driver (ids unchanged).
        OperatingSystem.IsWindows()
            ? new(Wsl, "WSL2 Ubuntu", "a real Linux kernel inside Windows",
                "A real Linux kernel in a lightweight VM. CUDA inside WSL talks to the GPU through /dev/dxg, a paravirtualised GPU device, and the Windows driver's libraries mounted at /usr/lib/wsl/lib.")
            : new(Wsl, "Linux", "this machine's own kernel",
                "The machine's own Linux kernel. CUDA talks to the GPU through the NVIDIA kernel module's devices, /dev/nvidia0 and /dev/nvidiactl, with no virtual machine in between."),
        OperatingSystem.IsWindows()
            ? new(Windows, "Windows + NVIDIA driver", "one driver serves Windows and WSL",
                "One NVIDIA driver (WDDM) schedules the GPU for Windows and WSL alike. Its version caps the CUDA version available inside WSL, which is why a NIM that needs CUDA 13 refuses an older driver.", "Windows driver")
            : new(Windows, "NVIDIA driver", "the kernel module and its libraries",
                "NVIDIA's Linux driver: a kernel module and user-space libraries such as libcuda. Its version caps the CUDA version programs can use, which is why a NIM that needs CUDA 13 refuses an older driver.", "Driver"),
        new(Gpu, "GPU memory", "weights + KV cache + activations",
            "Every decode step reads all the weights once, plus each sequence's KV cache, so memory bandwidth (448 GB/s on an RTX 3070, 3,350 GB/s on an H100) sets the floor of the time per token. vLLM reserves most of the remaining memory for the KV cache up front. \"GPU busy\" is nvidia-smi's utilization: the share of time at least one kernel was running, not how much of the GPU is in use. Decode can read 100% busy while it mostly waits for memory; the bandwidth floor (weights ÷ the card's bandwidth) is the number that matters."),
    ];

    public static StackLayer Get(string id) => All.FirstOrDefault(l => l.Id == id) ?? throw new ArgumentException($"Unknown layer '{id}'.", nameof(id));

    public static int IndexOf(string id)
    {
        for (int i = 0; i < All.Count; i++) if (All[i].Id == id) return i;
        return -1;
    }
}
