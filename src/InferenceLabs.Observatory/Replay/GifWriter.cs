namespace InferenceLabs.Observatory.Replay;

/// <summary>
/// Writes an animated GIF (GIF89a, looping) from BGRA frames, as they come: each frame is mapped to one 256-colour
/// palette, cropped to the rectangle that changed since the previous frame, and LZW-compressed at once, so only
/// compressed bytes are kept. Made for screen captures of Observe: flat colours, a dark background, text. The palette
/// holds the colours the caller names (the app's own), a coarse colour cube and greys, so colours that appear only in
/// later frames still land near, and the first frame's most used colours in the rest. Index 255 is transparent: inside a
/// later frame's rectangle, a pixel that didn't change shows the frame below, so scattered changes compress well.
/// </summary>
public sealed class GifWriter : IDisposable
{
    readonly Stream _out;
    readonly int _width, _height;
    byte[]? _palette;                 // 256 × RGB
    byte[]? _lookup;                  // 15-bit colour → palette index
    byte[]? _previous;                // the last frame's indices
    int _frames;
    bool _finished;

    readonly List<(byte R, byte G, byte B)> _keep;

    public GifWriter(Stream output, int width, int height, IEnumerable<(byte R, byte G, byte B)>? keep = null)
    {
        _keep = (keep ?? []).Distinct().Take(64).ToList();
        if (width <= 0 || height <= 0 || width > 65535 || height > 65535) throw new ArgumentOutOfRangeException(nameof(width));
        _out = output;
        _width = width;
        _height = height;
    }

    public int Frames => _frames;
    const int Transparent = 255;

    /// <summary>Adds a frame of <c>width × height</c> BGRA pixels (rows of <paramref name="stride"/> bytes), shown for
    /// <paramref name="delayCentiseconds"/>.</summary>
    public void AddFrame(ReadOnlySpan<byte> bgra, int stride, int delayCentiseconds)
    {
        if (_finished) throw new InvalidOperationException("The GIF is finished.");
        if (stride < _width * 4 || bgra.Length < stride * (_height - 1) + _width * 4) throw new ArgumentException("The frame is smaller than the GIF.");
        if (_palette is null) Begin(bgra, stride);

        var indices = new byte[_width * _height];
        for (int y = 0; y < _height; y++)
        {
            var row = bgra.Slice(y * stride, _width * 4);
            int o = y * _width;
            for (int x = 0; x < _width; x++)
            {
                int b = row[x * 4], g = row[x * 4 + 1], r = row[x * 4 + 2];
                indices[o + x] = _lookup![((r >> 3) << 10) | ((g >> 3) << 5) | (b >> 3)];
            }
        }

        // Only the rectangle that changed; an unchanged frame still keeps its time on screen as a 1×1 patch.
        int x0 = 0, y0 = 0, x1 = _width - 1, y1 = _height - 1;
        if (_previous is not null && !Changed(indices, ref x0, ref y0, ref x1, ref y1)) { x0 = y0 = x1 = y1 = 0; }
        int w = x1 - x0 + 1, h = y1 - y0 + 1;
        var patch = new byte[w * h];
        bool see = _previous is not null;
        for (int y = 0; y < h; y++)
        {
            int src = (y0 + y) * _width + x0;
            Array.Copy(indices, src, patch, y * w, w);
            if (see)
                for (int x = 0; x < w; x++)
                    if (_previous![src + x] == indices[src + x]) patch[y * w + x] = Transparent;
        }

        // Graphic control extension: disposal 1 (keep the frame), the delay, and index 255 transparent after the first.
        int delay = Math.Clamp(delayCentiseconds, 2, 65535);
        _out.Write([0x21, 0xF9, 0x04, (byte)(see ? 0x05 : 0x04), (byte)delay, (byte)(delay >> 8), Transparent, 0x00]);
        // Image descriptor, no local colour table.
        _out.WriteByte(0x2C);
        WriteShort(x0); WriteShort(y0); WriteShort(w); WriteShort(h);
        _out.WriteByte(0x00);
        Lzw(patch);
        _previous = indices;
        _frames++;
    }

    bool Changed(byte[] now, ref int x0, ref int y0, ref int x1, ref int y1)
    {
        var prev = _previous!;
        int minX = _width, minY = _height, maxX = -1, maxY = -1;
        for (int y = 0; y < _height; y++)
        {
            int o = y * _width;
            var a = prev.AsSpan(o, _width);
            var b = now.AsSpan(o, _width);
            if (a.SequenceEqual(b)) continue;
            int first = a.CommonPrefixLength(b);
            int last = _width - 1;
            while (last > first && a[last] == b[last]) last--;
            if (first < minX) minX = first;
            if (last > maxX) maxX = last;
            if (y < minY) minY = y;
            maxY = y;
        }
        if (maxX < 0) return false;
        x0 = minX; y0 = minY; x1 = maxX; y1 = maxY;
        return true;
    }

    void Begin(ReadOnlySpan<byte> bgra, int stride)
    {
        // The palette: the colours to keep, a 4×4×4 cube, 16 greys, then the first frame's most used 15-bit colours
        // (a UI has few), each averaged within its bucket.
        _palette = new byte[256 * 3];
        int n = 0;
        void Add(int r, int g, int b) { _palette[n * 3] = (byte)r; _palette[n * 3 + 1] = (byte)g; _palette[n * 3 + 2] = (byte)b; n++; }
        foreach (var (r, g, b) in _keep) Add(r, g, b);
        for (int r = 0; r < 4; r++) for (int g = 0; g < 4; g++) for (int b = 0; b < 4; b++) Add(r * 85, g * 85, b * 85);
        for (int i = 1; i < 15; i++) Add(i * 17, i * 17, i * 17);
        var count = new int[32768];
        var sumR = new long[32768]; var sumG = new long[32768]; var sumB = new long[32768];
        for (int y = 0; y < _height; y++)
        {
            var row = bgra.Slice(y * stride, _width * 4);
            for (int x = 0; x < _width; x++)
            {
                int b = row[x * 4], g = row[x * 4 + 1], r = row[x * 4 + 2];
                int k = ((r >> 3) << 10) | ((g >> 3) << 5) | (b >> 3);
                count[k]++; sumR[k] += r; sumG[k] += g; sumB[k] += b;
            }
        }
        foreach (int k in Enumerable.Range(0, 32768).Where(k => count[k] > 0).OrderByDescending(k => count[k]).Take(Transparent - n).ToList())
            Add((int)(sumR[k] / count[k]), (int)(sumG[k] / count[k]), (int)(sumB[k] / count[k]));
        while (n < 256) Add(0, 0, 0);       // the last slot is the transparent index, never a colour
        _lookup = new byte[32768];
        for (int k = 0; k < 32768; k++)
        {
            int r = ((k >> 10) & 31) * 8 + 4, g = ((k >> 5) & 31) * 8 + 4, b = (k & 31) * 8 + 4;
            int best = 0, bestD = int.MaxValue;
            for (int p = 0; p < Transparent; p++)
            {
                int dr = r - _palette[p * 3], dg = g - _palette[p * 3 + 1], db = b - _palette[p * 3 + 2];
                int d = 3 * dr * dr + 4 * dg * dg + 2 * db * db;
                if (d < bestD) { bestD = d; best = p; if (d == 0) break; }
            }
            _lookup[k] = (byte)best;
        }

        // Header, logical screen with a 256-colour global table, and loop forever.
        _out.Write("GIF89a"u8);
        WriteShort(_width); WriteShort(_height);
        _out.Write([0xF7, 0x00, 0x00]);
        _out.Write(_palette);
        _out.Write([0x21, 0xFF, 0x0B]);
        _out.Write("NETSCAPE2.0"u8);
        _out.Write([0x03, 0x01, 0x00, 0x00, 0x00]);
    }

    void WriteShort(int v) { _out.WriteByte((byte)v); _out.WriteByte((byte)(v >> 8)); }

    // GIF's variable-width LZW: 8-bit pixels, codes from 9 to 12 bits, a clear code when the table is full.
    void Lzw(byte[] pixels)
    {
        const int MinCodeSize = 8, Clear = 256, EndOfInfo = 257, MaxCode = 4095;
        _out.WriteByte(MinCodeSize);
        var block = new byte[256];
        int blockLen = 0;
        int bitBuffer = 0, bitCount = 0;
        void Flush()
        {
            if (blockLen == 0) return;
            _out.WriteByte((byte)blockLen);
            _out.Write(block, 0, blockLen);
            blockLen = 0;
        }
        void Emit(int code, int size)
        {
            bitBuffer |= code << bitCount;
            bitCount += size;
            while (bitCount >= 8)
            {
                block[blockLen++] = (byte)bitBuffer;
                if (blockLen == 255) Flush();
                bitBuffer >>= 8;
                bitCount -= 8;
            }
        }

        var table = new short[4096 * 256];   // (prefix code, next byte) → code, 0 = none
        int codeSize = MinCodeSize + 1, next = EndOfInfo + 1;
        Emit(Clear, codeSize);
        int prefix = pixels[0];
        for (int i = 1; i < pixels.Length; i++)
        {
            int c = pixels[i];
            int key = (prefix << 8) | c;
            int found = table[key];
            if (found != 0) { prefix = found; continue; }
            Emit(prefix, codeSize);
            if (next <= MaxCode)
            {
                table[key] = (short)next;
                if (next == (1 << codeSize) && codeSize < 12) codeSize++;
                next++;
            }
            else
            {
                Emit(Clear, codeSize);
                Array.Clear(table);
                codeSize = MinCodeSize + 1;
                next = EndOfInfo + 1;
            }
            prefix = c;
        }
        Emit(prefix, codeSize);
        // The decoder adds an entry after reading that last code and may widen its codes: the end code must match.
        if (next <= MaxCode && next == (1 << codeSize) && codeSize < 12) codeSize++;
        Emit(EndOfInfo, codeSize);
        if (bitCount > 0) Emit(0, 8 - bitCount);
        Flush();
        _out.WriteByte(0x00);
    }

    /// <summary>Writes the trailer. Nothing is written for a GIF without frames.</summary>
    public void Finish()
    {
        if (_finished) return;
        _finished = true;
        if (_frames > 0) _out.WriteByte(0x3B);
        _out.Flush();
    }

    public void Dispose() => Finish();
}
