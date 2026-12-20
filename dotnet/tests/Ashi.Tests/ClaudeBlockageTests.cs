using System.Text.Json.Nodes;
using Ashi.Heads;

namespace Ashi.Tests;

/// <summary>tests/blockers.test.ts の claudeBlockage の部分</summary>
[TestClass]
public sealed class ClaudeBlockageTests
{
    /// <summary>Anthropic.APIError.generate(status, { error: { message } }, message, headers) と同じ形</summary>
    private static ClaudeApiException Err(int status, string message) =>
        new(status, new JsonObject { ["error"] = new JsonObject { ["message"] = message } }.ToJsonString());

    [TestMethod(DisplayName = "鍵・残高・web 検索・権限を、人が直せる形に")]
    public void Kinds()
    {
        Assert.AreEqual("head:auth", ClaudeHead.ClaudeBlockage(Err(401, "invalid x-api-key"))!.Key);
        Assert.AreEqual("head:billing", ClaudeHead.ClaudeBlockage(Err(400, "Your credit balance is too low"))!.Key);
        Assert.AreEqual("head:web-search", ClaudeHead.ClaudeBlockage(Err(400, "web search is not enabled for this organization"))!.Key);
        Assert.AreEqual("head:permission", ClaudeHead.ClaudeBlockage(Err(403, "model not allowed"))!.Key);
        Assert.IsNull(ClaudeHead.ClaudeBlockage(Err(500, "overloaded")));
        Assert.IsNull(ClaudeHead.ClaudeBlockage(new InvalidOperationException("x")));
    }

    [TestMethod(DisplayName = "サブスクのトークンが入っていたら、そう言う")]
    public void SubscriptionToken()
    {
        var prev = Environment.GetEnvironmentVariable("ANTHROPIC_API_KEY");
        Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY", "sk-ant-oat01-xxxx");
        try
        {
            var e = new ClaudeApiException(401, """{"error":{"message":"API key is invalid."}}""");
            var b = ClaudeHead.ClaudeBlockage(e);
            Assert.IsNotNull(b);
            Assert.Contains("サブスク", b.Title);
        }
        finally
        {
            Environment.SetEnvironmentVariable("ANTHROPIC_API_KEY", prev);
        }
    }
}
