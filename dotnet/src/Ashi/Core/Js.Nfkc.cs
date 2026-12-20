using System.Globalization;
using System.Text;

namespace Ashi.Core;

internal static partial class Js
{
    /// <summary>
    /// String.prototype.normalize("NFKC")。InvariantGlobalization (実行イメージに ICU が無い) では
    /// string.Normalize が何もしないので、Bun の normalize から書き出した表 (nfkc.txt、dotnet/tests/golden/gen-nfkc-table.ts) で組む:
    /// 1 字ずつ NFKC の写像に置き換え、隣り合う字を正準の合成の組 (半角カナの濁点・半濁点、アクセントなど) と
    /// ハングルの式でまとめる。結合文字の並べ替え (結合クラス) と、間に別の結合文字を挟んだ合成はしない
    /// (bigram を取る日本語・英語の文では出てこない)
    /// </summary>
    public static string Nfkc(string s)
    {
        var plain = true;
        foreach (var ch in s)
            if (ch >= '\u00a0') { plain = false; break; }
        if (plain) return s;
        var t = NfkcTable.Value;
        var cps = new List<int>(s.Length);
        for (var i = 0; i < s.Length; i++)
        {
            int cp;
            if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
            {
                cp = char.ConvertToUtf32(s[i], s[i + 1]);
                i++;
            }
            else cp = s[i];
            if (t.Map.TryGetValue(cp, out var m))
                foreach (var x in m) Compose(cps, x, t);
            else Compose(cps, cp, t);
        }
        var sb = new StringBuilder(s.Length);
        foreach (var cp in cps)
        {
            if (cp < 0x10000) sb.Append((char)cp);
            else sb.Append(char.ConvertFromUtf32(cp));
        }
        return sb.ToString();
    }

    private const int SBase = 0xAC00, LBase = 0x1100, VBase = 0x1161, TBase = 0x11A7;
    private const int LCount = 19, VCount = 21, TCount = 28, NCount = VCount * TCount, SCount = LCount * NCount;

    private static void Compose(List<int> output, int cp, NfkcData t)
    {
        if (output.Count > 0)
        {
            var last = output[^1];
            // ハングル: L + V → LV、LV + T → LVT
            if (last >= LBase && last < LBase + LCount && cp >= VBase && cp < VBase + VCount)
            {
                output[^1] = SBase + ((last - LBase) * VCount + (cp - VBase)) * TCount;
                return;
            }
            if (last >= SBase && last < SBase + SCount && (last - SBase) % TCount == 0 && cp > TBase && cp < TBase + TCount)
            {
                output[^1] = last + (cp - TBase);
                return;
            }
            if (t.Pairs.TryGetValue(((long)last << 21) | (uint)cp, out var c))
            {
                output[^1] = c;
                return;
            }
        }
        output.Add(cp);
    }

    private sealed record NfkcData(Dictionary<int, int[]> Map, Dictionary<long, int> Pairs);

    private static readonly Lazy<NfkcData> NfkcTable = new(LoadNfkc);

    private static NfkcData LoadNfkc()
    {
        using var stream = typeof(Js).Assembly.GetManifestResourceStream("nfkc.txt")
            ?? throw new InvalidOperationException("nfkc.txt が埋め込まれていない");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        var map = new Dictionary<int, int[]>();
        var pairs = new Dictionary<long, int>();
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0 || line[0] == '#') continue;
            var f = line.Split(' ');
            var n = f.Skip(1).Select(x => int.Parse(x, NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToArray();
            if (f[0] == "M") map[n[0]] = n[1..];
            else if (f[0] == "C") pairs[((long)n[0] << 21) | (uint)n[1]] = n[2];
        }
        return new NfkcData(map, pairs);
    }
}
