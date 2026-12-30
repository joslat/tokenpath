using InferenceLabs.Observatory.Replay;
using Xunit;

namespace InferenceLabs.Observatory.Tests;

/// <summary>The GIF encoder, checked with a small decoder written from the GIF89a spec.</summary>
public class GifWriterTests
{
    // A frame of BGRA pixels from a function of (x, y, frame).
    static byte[] Frame(int w, int h, Func<int, int, (byte R, byte G, byte B)> px)
    {
        var b = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                var (r, g, bl) = px(x, y);
                int o = (y * w + x) * 4;
                b[o] = bl; b[o + 1] = g; b[o + 2] = r; b[o + 3] = 255;
            }
        return b;
    }

    internal sealed record Decoded(int Width, int Height, byte[] Palette, List<(int X, int Y, int W, int H, int Delay, byte[] Indices)> Frames, bool Loops, List<int?> TransparentIndex)
    {
        /// <summary>The picture after frame <paramref name="k"/>, as palette indices: each frame drawn over the last.</summary>
        public byte[] Composite(int k)
        {
            var screen = new byte[Width * Height];
            for (int f = 0; f <= k; f++)
            {
                var (x0, y0, w, h, _, idx) = Frames[f];
                for (int y = 0; y < h; y++)
                    for (int x = 0; x < w; x++)
                    {
                        byte v = idx[y * w + x];
                        if (TransparentIndex[f] == v) continue;
                        screen[(y0 + y) * Width + x0 + x] = v;
                    }
            }
            return screen;
        }
    }

    internal static Decoded Decode(byte[] gif)
    {
        int p = 0;
        Assert.Equal("GIF89a", System.Text.Encoding.ASCII.GetString(gif, 0, 6));
        p = 6;
        int Short() { int v = gif[p] | (gif[p + 1] << 8); p += 2; return v; }
        int w = Short(), h = Short();
        int flags = gif[p]; p += 3;
        Assert.True((flags & 0x80) != 0);
        int tableSize = 2 << (flags & 7);
        var palette = gif[p..(p + tableSize * 3)]; p += tableSize * 3;
        var frames = new List<(int, int, int, int, int, byte[])>();
        var transparent = new List<int?>();
        bool loops = false;
        int delay = 0;
        int? clear = null;
        while (true)
        {
            int b = gif[p++];
            if (b == 0x3B) break;
            if (b == 0x21)
            {
                int label = gif[p++];
                var data = new List<byte>();
                while (gif[p] != 0) { int n = gif[p++]; data.AddRange(gif[p..(p + n)]); p += n; }
                p++;
                if (label == 0xF9) { delay = data[1] | (data[2] << 8); clear = (data[0] & 1) != 0 ? data[3] : null; }
                if (label == 0xFF && System.Text.Encoding.ASCII.GetString(data.ToArray(), 0, 11) == "NETSCAPE2.0") loops = true;
                continue;
            }
            Assert.Equal(0x2C, b);
            int x = Short(), y = Short(), fw = Short(), fh = Short();
            p++;   // no local table
            int min = gif[p++];
            var lzw = new List<byte>();
            while (gif[p] != 0) { int n = gif[p++]; lzw.AddRange(gif[p..(p + n)]); p += n; }
            p++;
            frames.Add((x, y, fw, fh, delay, Lzw(lzw.ToArray(), min, fw * fh)));
            transparent.Add(clear);
        }
        return new Decoded(w, h, palette, frames, loops, transparent);
    }

    // The standard GIF LZW decoder.
    static byte[] Lzw(byte[] data, int min, int count)
    {
        int clear = 1 << min, eoi = clear + 1;
        var prefix = new int[4096]; var suffix = new byte[4096]; var length = new int[4096];
        for (int i = 0; i < clear; i++) { suffix[i] = (byte)i; length[i] = 1; prefix[i] = -1; }
        var output = new List<byte>(count);
        int size = min + 1, next = eoi + 1, old = -1, bitPos = 0;
        byte First(int code) { while (prefix[code] >= 0) code = prefix[code]; return suffix[code]; }
        void Write(int code)
        {
            var tmp = new byte[length[code]];
            for (int i = tmp.Length - 1; i >= 0; i--) { tmp[i] = suffix[code]; code = prefix[code]; }
            output.AddRange(tmp);
        }
        while (true)
        {
            int code = 0;
            for (int i = 0; i < size; i++, bitPos++) code |= ((data[bitPos >> 3] >> (bitPos & 7)) & 1) << i;
            if (code == clear) { size = min + 1; next = eoi + 1; old = -1; continue; }
            if (code == eoi) break;
            if (old < 0) { Write(code); old = code; continue; }
            if (code < next) { Write(code); if (next < 4096) { prefix[next] = old; suffix[next] = First(code); length[next] = length[old] + 1; next++; } }
            else { Assert.Equal(next, code); prefix[next] = old; suffix[next] = First(old); length[next] = length[old] + 1; next++; Write(code); }
            if (next == (1 << size) && size < 12) size++;
            old = code;
        }
        Assert.Equal(count, output.Count);
        return output.ToArray();
    }

    [Fact]
    public void Frames_round_trip_through_a_spec_decoder_with_only_the_changed_rectangle()
    {
        const int W = 120, H = 80;
        // Bands of a few UI-like colours, and noise in one corner so LZW passes the 4,096-code table and clears.
        (byte, byte, byte) Ui(int x, int y) => x < 60 ? ((byte)11, (byte)14, (byte)10) : y < 40 ? ((byte)118, (byte)185, (byte)0) : ((byte)237, (byte)243, (byte)230);
        var rnd = new Random(1);
        var noise = new (byte, byte, byte)[W * H];
        for (int i = 0; i < noise.Length; i++) noise[i] = ((byte)(rnd.Next(4) * 60), (byte)(rnd.Next(4) * 60), (byte)(rnd.Next(4) * 60));
        var f1 = Frame(W, H, (x, y) => x >= 80 && y >= 50 ? noise[y * W + x] : Ui(x, y));
        // The second frame changes a 10×6 box only; the third is the same as the second.
        var f2 = Frame(W, H, (x, y) => x is >= 20 and < 30 && y is >= 10 and < 16 ? ((byte)240, (byte)192, (byte)80) : x >= 80 && y >= 50 ? noise[y * W + x] : Ui(x, y));

        using var ms = new MemoryStream();
        using (var gif = new GifWriter(ms, W, H, keep: [(240, 192, 80)]))
        {
            gif.AddFrame(f1, W * 4, 12);
            gif.AddFrame(f2, W * 4, 12);
            gif.AddFrame(f2, W * 4, 50);
            Assert.Equal(3, gif.Frames);
        }
        var d = Decode(ms.ToArray());
        Assert.Equal((W, H), (d.Width, d.Height));
        Assert.True(d.Loops);
        Assert.Equal(3, d.Frames.Count);
        Assert.Equal((0, 0, W, H, 12), (d.Frames[0].X, d.Frames[0].Y, d.Frames[0].W, d.Frames[0].H, d.Frames[0].Delay));
        Assert.Equal((20, 10, 10, 6), (d.Frames[1].X, d.Frames[1].Y, d.Frames[1].W, d.Frames[1].H));
        Assert.Equal((1, 1, 50), (d.Frames[2].W, d.Frames[2].H, d.Frames[2].Delay));

        // Every pixel of the first frame comes back as its own colour (the frame has fewer colours than the palette's
        // free slots).
        var first = d.Frames[0].Indices;
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                int i = first[y * W + x], o = (y * W + x) * 4;
                Assert.True(Math.Abs(d.Palette[i * 3] - f1[o + 2]) <= 4 && Math.Abs(d.Palette[i * 3 + 1] - f1[o + 1]) <= 4 && Math.Abs(d.Palette[i * 3 + 2] - f1[o]) <= 4,
                    $"pixel ({x},{y})");
            }
        // The changed box decodes to the amber it was painted: a kept colour, though the first frame had none of it.
        Assert.Null(d.TransparentIndex[0]);
        Assert.Equal(255, d.TransparentIndex[1]);
        int amber = d.Frames[1].Indices[0];
        Assert.Equal(d.Composite(0)[..], d.Composite(2)[..].Select((v, i) => (i % W) is >= 20 and < 30 && (i / W) is >= 10 and < 16 ? d.Composite(0)[i] : v).ToArray());
        Assert.Equal(new byte[] { 240, 192, 80 }, d.Palette[(amber * 3)..(amber * 3 + 3)]);
    }

    [Fact]
    public void A_colour_new_in_a_later_frame_lands_near_through_the_cube()
    {
        var f1 = Frame(8, 8, (_, _) => (11, 14, 10));
        var f2 = Frame(8, 8, (_, _) => (200, 40, 120));
        using var ms = new MemoryStream();
        using (var gif = new GifWriter(ms, 8, 8)) { gif.AddFrame(f1, 32, 10); gif.AddFrame(f2, 32, 10); }
        var d = Decode(ms.ToArray());
        int i = d.Composite(1)[0];
        // A 4-level cube (0, 85, 170, 255) is at most about 43 away on each channel.
        Assert.InRange(Math.Abs(d.Palette[i * 3] - 200), 0, 45);
        Assert.InRange(Math.Abs(d.Palette[i * 3 + 1] - 40), 0, 45);
        Assert.InRange(Math.Abs(d.Palette[i * 3 + 2] - 120), 0, 45);
    }

    [Fact]
    public void Unchanged_pixels_inside_the_rectangle_are_transparent_and_the_composite_is_exact()
    {
        // Two dots change at opposite corners: the rectangle is the whole frame, but only two pixels carry colour.
        var f1 = Frame(64, 48, (x, y) => ((byte)(x * 3), (byte)(y * 5), (byte)40));
        var f2 = Frame(64, 48, (x, y) => (x, y) is (0, 0) or (63, 47) ? ((byte)240, (byte)192, (byte)80) : ((byte)(x * 3), (byte)(y * 5), (byte)40));
        using var ms = new MemoryStream();
        using (var gif = new GifWriter(ms, 64, 48, keep: [(240, 192, 80)])) { gif.AddFrame(f1, 256, 10); gif.AddFrame(f2, 256, 10); }
        var d = Decode(ms.ToArray());
        Assert.Equal((64, 48), (d.Frames[1].W, d.Frames[1].H));
        Assert.Equal(64 * 48 - 2, d.Frames[1].Indices.Count(v => v == 255));
        var after = d.Composite(1);
        Assert.Equal(d.Composite(0)[1..^1], after[1..^1]);
        Assert.Equal(new byte[] { 240, 192, 80 }, d.Palette[(after[0] * 3)..(after[0] * 3 + 3)]);
    }

    [Fact]
    public void A_second_GIF_in_the_same_second_gets_its_own_name()
    {
        string folder = Path.Combine(Path.GetTempPath(), "observe-tests", "gifnames-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var now = new DateTime(2026, 12, 30, 9, 15, 7);
            string first = InferenceLabs.Observatory.Controls.GifCapture.NewPath(folder, "run", now);
            Assert.Equal(Path.Combine(folder, "run-20261230-091507.gif"), first);
            File.WriteAllBytes(first, [1]);
            string second = InferenceLabs.Observatory.Controls.GifCapture.NewPath(folder, "run", now);
            Assert.Equal(Path.Combine(folder, "run-20261230-091507-2.gif"), second);
            File.WriteAllBytes(second, [1]);
            Assert.EndsWith("-3.gif", InferenceLabs.Observatory.Controls.GifCapture.NewPath(folder, "run", now));
        }
        finally { Directory.Delete(folder, true); }
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(16, 16)]     // 256 pixels of distinct values: the code width changes right at the end
    [InlineData(253, 1)]
    [InlineData(254, 1)]
    [InlineData(255, 1)]
    public void Any_length_ends_with_an_end_code_the_decoder_reads(int w, int h)
    {
        var f = Frame(w, h, (x, y) => ((byte)((x * 7 + y * 13) % 256), (byte)((x * 3) % 256), (byte)((y * 5 + x) % 256)));
        using var ms = new MemoryStream();
        using (var gif = new GifWriter(ms, w, h)) gif.AddFrame(f, w * 4, 10);
        var d = Decode(ms.ToArray());
        Assert.Equal(w * h, d.Frames[0].Indices.Length);
    }
}
