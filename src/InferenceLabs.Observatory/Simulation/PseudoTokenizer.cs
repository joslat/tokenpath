using System.Text;
using InferenceLabs.Observatory.Sources;

namespace InferenceLabs.Observatory.Simulation;

/// <summary>
/// A stand-in for the model's tokenizer, close enough to Qwen's for sizing: a word of up to seven
/// letters (with its leading space) is one token, longer words take more, every digit is its own
/// token (Qwen splits numbers into digits), and each punctuation mark or newline is one. It also cuts
/// the prompt into KV blocks and chains a hash over them, the way vLLM's prefix cache names a block
/// by its contents and everything before it.
/// </summary>
public static class PseudoTokenizer
{
    /// <summary>The prompt as the chat template would lay it out (role markers count as tokens too).</summary>
    public static string Render(IReadOnlyList<ChatMessage> messages)
    {
        var sb = new StringBuilder();
        foreach (var m in messages) sb.Append("<|im_start|>").Append(m.Role).Append('\n').Append(m.Content).Append("<|im_end|>\n");
        sb.Append("<|im_start|>assistant\n");
        return sb.ToString();
    }

    public static int Count(string text) => Tokenize(text, 16, null);

    public static int Count(IReadOnlyList<ChatMessage> messages) => Count(Render(messages));

    /// <summary>Token count, and the chained hash of every full block of <paramref name="blockSize"/> tokens.</summary>
    public static (int Tokens, ulong[] BlockHashes) Blocks(string text, int blockSize)
    {
        var hashes = new List<ulong>();
        int n = Tokenize(text, blockSize, hashes);
        return (n, hashes.ToArray());
    }

    static int Tokenize(string text, int blockSize, List<ulong>? hashes)
    {
        const ulong Offset = 1469598103934665603UL, Prime = 1099511628211UL;
        int tokens = 0, inBlock = 0, i = 0, n = text.Length;
        ulong chain = Offset, block = Offset;
        while (i < n)
        {
            int start = i;
            char c = text[i];
            if (char.IsLetter(c) || (c == ' ' && i + 1 < n && char.IsLetter(text[i + 1])))
            {
                if (c == ' ') i++;
                int letters = 0;
                while (i < n && char.IsLetter(text[i]) && letters < 7) { i++; letters++; }
            }
            else if (c is ' ' or '\t')
            {
                while (i < n && text[i] is ' ' or '\t') i++;
            }
            else i++;

            tokens++;
            if (hashes is null) continue;
            for (int k = start; k < i; k++) block = (block ^ text[k]) * Prime;
            if (++inBlock == blockSize)
            {
                chain = (chain ^ block) * Prime + 0x9E3779B97F4A7C15UL;
                hashes.Add(chain);
                block = Offset;
                inBlock = 0;
            }
        }
        return tokens;
    }
}
