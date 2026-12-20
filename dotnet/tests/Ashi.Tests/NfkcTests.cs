using System.Text.Json;
using Ashi.Core;

namespace Ashi.Tests;

/// <summary>Js.Nfkc が JS の normalize("NFKC") と同じか (golden/nfkc は tests/golden/gen-nfkc.ts で Bun から書き出す)</summary>
[TestClass]
public sealed class NfkcTests
{
    [TestMethod]
    public void BunのNormalizeと同じ()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "golden", "nfkc", "cases.json");
        var cases = JsonSerializer.Deserialize<string[][]>(File.ReadAllText(path))!;
        Assert.IsGreaterThan(5000, cases.Length);
        var wrong = cases.Where(c => Js.Nfkc(c[0]) != c[1])
            .Select(c => $"{string.Join(' ', c[0].EnumerateRunes().Select(r => $"U+{r.Value:X4}"))} → {Js.Nfkc(c[0])} (JS: {c[1]})")
            .Take(20)
            .ToList();
        Assert.IsEmpty(wrong, string.Join("\n", wrong));
    }
}
