using InferenceSizer.Core;
using Xunit;

namespace InferenceSizer.Tests;

/// <summary>Every expected value is the published answer of the matching sizing drill.</summary>
public class SizingTests
{
    static readonly Catalog C = Catalog.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "catalog.json")));
    static ModelSpec M(string n) => C.Models.First(m => m.Name.StartsWith(n));
    static GpuSpec G(string n) => C.Gpus.First(g => g.Name == n);
    static readonly Workload Chatbot = new() { Model = M("Llama 3.1 70B"), Gpu = G("H100") };

    [Fact]
    public void Drill1_Weights()
    {
        Assert.Equal(140, new Sizing(Chatbot with { Weights = Precision.Bf16 }).WeightsGb);
        Assert.Equal(70, new Sizing(Chatbot).WeightsGb);
        Assert.Equal(405, new Sizing(Chatbot with { Model = M("Llama 3.1 405B") }).WeightsGb);
        Assert.Equal(171, new Sizing(Chatbot with { Model = M("Llama 3.1 405B"), Tp = 8 }).FreeGb, 6);
        Assert.Equal(2, new Sizing(Chatbot with { Tp = 1 }).FreeGb, 6);
    }

    [Fact]
    public void Drill2_KvCache()
    {
        var w = Chatbot with { InputTokens = 3696, OutputTokens = 400 };
        var bf16 = new Sizing(w);
        var fp8 = new Sizing(w with { Kv = Precision.Fp8 });
        Assert.Equal(327_680, bf16.KvBytesPerToken);
        Assert.Equal(74, bf16.FreeGb, 6);
        Assert.Equal(55, bf16.RequestsThatFit);
        Assert.Equal(110, fp8.RequestsThatFit);
    }

    [Theory]
    [InlineData("Llama 3.1 8B", "L40S", 2.0, 1, 54)]
    [InlineData("Llama 3.1 8B", "H100", 2.0, 1, 209)]
    [InlineData("Llama 3.1 8B", "H200", 2.0, 1, 300)]
    [InlineData("Llama 3.1 70B", "H100", 1.0, 1, 48)]
    [InlineData("Llama 3.1 70B", "H100", 1.0, 2, 96)]
    public void Drill3_DecodeFloor(string model, string gpu, double bytes, int tp, double tokensPerSecond)
    {
        var s = new Sizing(Chatbot with { Model = M(model), Gpu = G(gpu), Weights = Precision.Weights.First(p => p.Bytes == bytes), Tp = tp });
        Assert.Equal(tokensPerSecond, 1000 / s.DecodeFloorMs, 0.5);
    }

    [Theory]
    [InlineData(64, 77)]
    [InlineData(40, 51)]
    [InlineData(10, 15)]
    public void Drill5_Peak(double average, int peak) => Assert.Equal(peak, Sizing.PoissonP95(average));

    [Fact]
    public void Drills6And7_ChatbotEndToEnd()
    {
        var s = new Sizing(Chatbot);
        Assert.Equal(10.475, s.StaySeconds, 6);
        Assert.Equal(534, s.InFlight, 0.5);
        Assert.Equal((12, 24, 3), (s.Copies, s.Gpus, s.Servers));
        Assert.Equal(45, s.InFlightPerCopy, 0.5);
    }

    [Theory]
    [InlineData(40, 2, 14)]
    [InlineData(25, 4, 10)]
    public void Drill8_TensorParallelChoice(double target, int tp, double serverLoad)
    {
        var best = TpMeasurement.Best([new(1, 0, 0), new(2, 3.5, 38), new(4, 5, 22), new(8, 6, 14)], target);
        Assert.Equal(tp, best!.Tp);
        Assert.Equal(serverLoad, best.ServerLoad);
    }

    [Fact]
    public void Drill8_NothingMeetsTheTarget() =>
        Assert.Null(TpMeasurement.Best([new(1, 0, 0), new(2, 3.5, 38)], 10));

    [Theory]
    [InlineData(1, 5.8, .1)]
    [InlineData(2, 2.9, .05)]
    [InlineData(4, 1.5, .05)]
    [InlineData(8, .75, .02)]
    public void Drill9_LongPromptPrefill(int tp, double seconds, double tolerance) =>
        Assert.Equal(seconds, new Sizing(Chatbot with { InputTokens = 32_000, Tp = tp }).PrefillWithAttention, tolerance);

    [Theory]
    [InlineData(3, 2.5)]
    [InlineData(2, 1.67)]
    public void Drill11_SpeculativeDecoding(double kept, double speedUp) =>
        Assert.Equal(speedUp, new Sizing(Chatbot with { TokensKept = kept }).DraftSpeedUp, .01);

    [Theory]
    [InlineData(60, 0.93)]
    [InlineData(100, 0.56)]
    public void Drill12_Cost(double busy, double cost)
    {
        // The drill gives 1,500 tokens/s per GPU: 7.5 req/s per copy × 400 tokens ÷ 2 GPUs.
        var s = new Sizing(Chatbot with { CopyLoad = 7.5, BusyPercent = busy });
        Assert.Equal(1500, s.TokensPerSecondPerGpu);
        Assert.Equal(cost, s.CostPerMillion, .005);
    }

    [Fact]
    public void ModelThatDoesNotFit_ServesNobody()
    {
        var s = new Sizing(Chatbot with { Model = M("Llama 3.1 405B"), Tp = 1 });
        Assert.True(s.FreeGb < 0);
        Assert.Equal(0, s.RequestsThatFit);
    }

    [Fact]
    public void MixtureOfExperts_StoresAllButReadsOnlyActive()
    {
        var s = new Sizing(Chatbot with { Model = M("Qwen3"), Gpu = G("H200"), Tp = 4 });
        Assert.Equal((235, 22), (s.WeightsGb, s.ReadGb));
    }

    [Fact]
    public void Catalog_RejectsZeroValues() =>
        Assert.Throws<InvalidDataException>(() => Catalog.Parse("""{"models":[{"name":"x"}],"gpus":[{"name":"y"}]}"""));
}
