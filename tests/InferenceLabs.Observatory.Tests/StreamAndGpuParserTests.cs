using System.Text.Json;
using InferenceLabs.Observatory.Sources;

namespace InferenceLabs.Observatory.Tests;

public class SseParserTests
{
    static (List<string> Events, bool Done) FeedAll(string stream)
    {
        var p = new SseParser();
        var events = new List<string>();
        foreach (var line in stream.Replace("\r\n", "\n").Split('\n'))
            if (p.Feed(line) is { } e) events.Add(e);
        if (p.Flush() is { } last) events.Add(last);
        return (events, p.IsDone);
    }

    [Fact]
    public void ReadsAVllmStreamWithTheUsageChunkAndDone()
    {
        // What vLLM sends for stream=true with stream_options.include_usage=true.
        const string stream = """
            data: {"id":"chatcmpl-1","object":"chat.completion.chunk","created":1,"model":"Qwen/Qwen3-0.6B","choices":[{"index":0,"delta":{"role":"assistant","content":""},"logprobs":null,"finish_reason":null}]}

            data: {"id":"chatcmpl-1","object":"chat.completion.chunk","created":1,"model":"Qwen/Qwen3-0.6B","choices":[{"index":0,"delta":{"content":"Decode"},"logprobs":null,"finish_reason":null}]}

            data: {"id":"chatcmpl-1","object":"chat.completion.chunk","created":1,"model":"Qwen/Qwen3-0.6B","choices":[{"index":0,"delta":{"content":" is"},"logprobs":null,"finish_reason":null}]}

            data: {"id":"chatcmpl-1","object":"chat.completion.chunk","created":1,"model":"Qwen/Qwen3-0.6B","choices":[{"index":0,"delta":{"content":""},"logprobs":null,"finish_reason":"length","stop_reason":null}]}

            data: {"id":"chatcmpl-1","object":"chat.completion.chunk","created":1,"model":"Qwen/Qwen3-0.6B","choices":[],"usage":{"prompt_tokens":1290,"total_tokens":1292,"completion_tokens":2,"prompt_tokens_details":{"cached_tokens":1264}}}

            data: [DONE]

            """;
        var (events, done) = FeedAll(stream);
        Assert.True(done);
        Assert.Equal(5, events.Count);
        var chunks = events.Select(ChatChunkParser.Parse).ToList();
        Assert.Equal("Decode is", string.Concat(chunks.Select(c => c.Content)));
        Assert.Equal("length", chunks[3].FinishReason);
        var usage = chunks[4].Usage!;
        Assert.Equal(1290, usage.PromptTokens);
        Assert.Equal(2, usage.CompletionTokens);
        Assert.Equal(1264, usage.CachedTokens);
    }

    [Fact]
    public void IgnoresCommentsAndOtherFieldsAndJoinsMultiLineData()
    {
        const string stream = ": keep-alive\nevent: message\nid: 7\nretry: 100\ndata: {\"a\":\ndata: 1}\n\ndata:{\"b\":2}";
        var (events, done) = FeedAll(stream);
        Assert.False(done);
        Assert.Equal(2, events.Count);
        Assert.Equal("{\"a\":\n1}", events[0]);
        Assert.Equal("{\"b\":2}", events[1]);                   // last event without the blank line, no space after the colon
        Assert.Equal(1, JsonDocument.Parse(events[0]).RootElement.GetProperty("a").GetInt32());
    }

    [Fact]
    public void ChunkParserIsTolerant()
    {
        Assert.Equal(default, ChatChunkParser.Parse("not json"));
        Assert.Equal(default, ChatChunkParser.Parse("[1,2]"));
        var thinking = ChatChunkParser.Parse("""{"choices":[{"delta":{"reasoning_content":"hmm"}}]}""");
        Assert.Equal("hmm", thinking.Reasoning);
        Assert.Null(thinking.Content);
        var err = ChatChunkParser.Parse("""{"error":{"message":"model not found","code":404}}""");
        Assert.Equal("model not found", err.Error);
        var noCached = ChatChunkParser.Parse("""{"choices":[],"usage":{"prompt_tokens":10,"completion_tokens":3}}""");
        Assert.Null(noCached.Usage!.CachedTokens);              // vLLM leaves it out unless --enable-prompt-tokens-details
    }

    [Fact]
    public void RequestBodyAsksForUsageAndNoThinking()
    {
        var body = OpenAiBackend.BuildRequestBody(new ChatRequest("Qwen/Qwen3-0.6B", [new ChatMessage("system", "s"), new ChatMessage("user", "u")], 80), disableThinking: true);
        using var doc = JsonDocument.Parse(body);
        var r = doc.RootElement;
        Assert.True(r.GetProperty("stream").GetBoolean());
        Assert.True(r.GetProperty("stream_options").GetProperty("include_usage").GetBoolean());
        Assert.False(r.GetProperty("chat_template_kwargs").GetProperty("enable_thinking").GetBoolean());
        Assert.Equal(80, r.GetProperty("max_tokens").GetInt32());
        Assert.Equal(2, r.GetProperty("messages").GetArrayLength());
    }

    [Theory]
    // "localhost" becomes 127.0.0.1: on Windows, .NET tries ::1 first and an IPv4-only server costs ~2 s per connection.
    [InlineData("http://localhost:8000", "http://127.0.0.1:8000")]
    [InlineData("localhost:8000/", "http://127.0.0.1:8000")]
    [InlineData("http://127.0.0.1:8000/v1", "http://127.0.0.1:8000")]
    [InlineData("  http://localhost:8000/v1/  ", "http://127.0.0.1:8000")]
    public void NormalisesEndpoints(string input, string expected) => Assert.Equal(expected, OpenAiBackend.NormaliseEndpoint(input));
}

public class NvidiaSmiParserTests
{
    [Fact]
    public void ParsesTheCsvLine()
    {
        var g = NvidiaSmiMonitor.ParseLine("NVIDIA GeForce RTX 3070, 13, 3266, 8192, 20.04, 220.00", 1.5)!;
        Assert.Equal("NVIDIA GeForce RTX 3070", g.Name);
        Assert.Equal(13, g.UtilizationPercent);
        Assert.Equal(3266, g.MemoryUsedMiB);
        Assert.Equal(8192, g.MemoryTotalMiB);
        Assert.Equal(20.04, g.PowerW);
        Assert.Equal(220, g.PowerLimitW);
        Assert.Equal(1.5, g.At);
        Assert.False(g.Simulated);
    }

    [Fact]
    public void NotAvailableFieldsBecomeUnknown()
    {
        var g = NvidiaSmiMonitor.ParseLine("NVIDIA GeForce RTX 3070 Laptop GPU, 0, 512, 8192, [N/A], [N/A]", 0)!;
        Assert.Null(g.PowerW);
        Assert.Null(g.PowerLimitW);
        Assert.Equal(512, g.MemoryUsedMiB);
    }

    [Theory]
    [InlineData("")]
    [InlineData("NVIDIA-SMI has failed because it couldn't communicate with the NVIDIA driver.")]
    [InlineData("name, [N/A], [N/A], [N/A], [N/A], [N/A]")]
    public void RejectsNonData(string line) => Assert.Null(NvidiaSmiMonitor.ParseLine(line, 0));

    [Fact]
    public void QueryIsTheReadOnlyOne() =>
        Assert.Equal("--query-gpu=name,utilization.gpu,memory.used,memory.total,power.draw,power.limit --format=csv,noheader,nounits -lms 500", NvidiaSmiMonitor.Arguments);

    [Fact]
    public void AMissingNvidiaSmiIsReportedNotThrown()
    {
        var hub = new Model.ObservatoryHub();
        using var m = new NvidiaSmiMonitor(hub) { FileName = "nvidia-smi-that-does-not-exist-" + Guid.NewGuid().ToString("N") };
        m.Start();
        Assert.False(m.Running);
        Assert.Contains("not found", hub.GpuStatus);
        Assert.Null(hub.Gpu);
    }

    [Fact]
    public async Task ReadsTheRealNvidiaSmiAndStopsIt()
    {
        var hub = new Model.ObservatoryHub();
        using var m = new NvidiaSmiMonitor(hub);
        m.Start();
        if (!m.Running) Assert.Skip("nvidia-smi is not available here: " + hub.GpuStatus);
        for (int i = 0; i < 60 && hub.Gpu is null; i++) await Task.Delay(100, TestContext.Current.CancellationToken);
        var g = hub.Gpu;
        Assert.NotNull(g);
        Assert.False(g!.Simulated);
        Assert.True(g.MemoryTotalMiB > 0);
        m.Stop();
        Assert.False(m.Running);
    }
}
