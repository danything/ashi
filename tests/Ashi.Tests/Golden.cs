using System.Text.Json.Nodes;

namespace Ashi.Tests;

/// <summary>golden (Ashi.Tests/golden) を読む。core と prompts は Bun 版から書き出したもの (書き出しの TS は Bun 版と一緒に消した。git の履歴にある)、nfkc は tests/golden/gen-nfkc.ts が書き出す</summary>
internal static class Golden
{
    public static JsonNode Read(string path) =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "golden", path)))!;

    /// <summary>JSON として同じか。違えば両方を出して落とす</summary>
    public static void AssertSame(JsonNode? expected, JsonNode? actual, string label)
    {
        if (JsonNode.DeepEquals(expected, actual)) return;
        Assert.Fail($"{label}\n期待: {expected?.ToJsonString()}\n実際: {actual?.ToJsonString()}");
    }
}
