using InferenceLabs.Observatory.Simulation;
using Xunit;

namespace InferenceLabs.Observatory.Tests;

public class ImaginaryCardTests
{
    [Fact]
    public void A_card_like_the_3070_predicts_the_3070s_step_and_more_bandwidth_meets_the_fixed_cost()
    {
        var baseline = new SimSpec();
        var like = ImaginaryCard.Make(448, 8, SimSpec.BaselineBf16Tflops);
        Assert.Equal(ImaginaryCard.Id, like.Id);
        Assert.True(like.Spec.Imaginary);
        var lines = ImaginaryCard.Explain(like.Spec, baseline);
        // 1.2 GB ÷ 448 GB/s = 2.68 ms, + 1.05 ms fixed = 3.73 ms per token.
        Assert.Contains("2.68 ms reading 1.2 GB of weights + 1.05 ms fixed = 3.73 ms per token", lines[0]);
        Assert.Contains("1.0× the RTX 3070 at one user, for 1.0× its bandwidth", lines[1]);
        Assert.Contains("memory still sets the pace", lines[2]);

        // 20 TB/s: 0.06 ms of reading against 1.05 ms fixed, 3.4× faster for 45× the bandwidth.
        var fast = ImaginaryCard.Explain(ImaginaryCard.Make(20_000, 80, 1_000).Spec, baseline);
        Assert.Contains("the fixed cost dominates", fast[2]);
        Assert.Contains("for 44.6× its bandwidth", fast[1]);
    }

    [Fact]
    public void Numbers_outside_the_ranges_are_clamped_and_memory_sets_the_KV_room()
    {
        var tiny = ImaginaryCard.Make(1, 1, 1);
        Assert.Equal(ImaginaryCard.MinBandwidthGbs * 1e9, tiny.Spec.BandwidthBytesPerSecond, 3);
        Assert.Equal(ImaginaryCard.MinMemoryGb * 1024 * 1024 * 1024, tiny.Spec.GpuMemoryBytes, 3);
        var big = ImaginaryCard.Make(3_000, 192, 2_000);
        Assert.True(big.Spec.KvCapacityTokens > 10 * tiny.Spec.KvCapacityTokens);
        Assert.Contains("192 GB", big.Label);
    }
}
