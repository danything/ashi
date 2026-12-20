using System.Globalization;
using Ashi.Legs;

namespace Ashi.Tests;

/// <summary>tests/proposals-1011.test.ts のうち、step (walk.ts) を通す部分</summary>
[TestClass]
public sealed class Proposals1011WalkTests
{
    public TestContext TestContext { get; set; } = null!;

    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-10-11T03:00:00Z", CultureInfo.InvariantCulture);

    [TestMethod(DisplayName = "確かめの問いと近い問い / 確かめの問いを歩いて、添えた近い問いにこのノートで答えが出たら閉じる")]
    public async Task AlsoAnsweredClosesRelated()
    {
        var store = Helpers.FreshStore();
        store.SaveQuestions(
        [
            Helpers.Q(x => x with
            {
                Id = "aaaaaaa1",
                Track = "self",
                Verify = true,
                Text = "「ゼンメルワイスの二つの病棟の死亡率」は本当か",
                CreatedAt = "2026-10-01T00:00:00Z",
            }),
            Helpers.Q(x => x with
            {
                Id = "aaaaaaa2",
                Track = "owner",
                Text = "ゼンメルワイスの二つの病棟の死亡率の差はどこから来たか",
            }),
        ]);
        var head = new FakeHead(new()
        {
            ["explore"] = req =>
            {
                Assert.Contains("- aaaaaaa2: ゼンメルワイス", req.Prompt);
                return Helpers.Explore(new() { ["also_answered"] = new System.Text.Json.Nodes.JsonArray("aaaaaaa2", "zzzzzzzz") });
            },
        });
        await Walking.Step(new WalkLegs { Store = store, Head = head, Tools = [], Now = () => Now, Rng = () => 0.99, Env = _ => null }, TestContext.CancellationToken);
        var closed = store.Questions().FirstOrDefault(x => x.Id == "aaaaaaa2");
        Assert.IsNotNull(closed);
        Assert.AreEqual("answered", closed.Status);
        var note = store.Notes().FirstOrDefault();
        Assert.IsNotNull(note);
        Assert.AreEqual(note.Id, closed.AnsweredBy);
    }
}
