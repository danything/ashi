using System.Text.Json.Nodes;

namespace Ashi.Tests;

/// <summary>Bun 版から書き出した golden (tests/golden/gen-*.ts) を読む</summary>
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
