using System.Globalization;
using Ashi.Legs;

namespace Ashi.Tests;

/// <summary>tests/proposals-1024.test.ts のうち、step (walk.ts) を通す部分</summary>
[TestClass]
public sealed class Proposals1024WalkTests
{
    public TestContext TestContext { get; set; } = null!;

    // TS はローカル時刻で書いている。ここでは UTC に置く (日の境目に掛からない時刻)
    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-10-24T12:00:00Z", CultureInfo.InvariantCulture);

    [TestMethod(DisplayName = "書き損じの答えはノートにせず、問いも閉じない")]
    public async Task BlankAnswerIsNotANote()
    {
        var store = Helpers.FreshStore();
        var target = Helpers.Q(x => x with { Track = "owner", Promised = 2 });
        store.SaveQuestions([target]);
        var head = new FakeHead(new()
        {
            ["explore"] = _ => Helpers.Explore(new() { ["title"] = "x", ["summary"] = "x", ["findings"] = "x", ["answered"] = true }),
        });
        var o = await Walking.Step(new WalkLegs { Store = store, Head = head, Tools = [], Now = () => Now, Rng = () => 0.1, Env = _ => null }, TestContext.CancellationToken);
        Assert.AreEqual("failed", o.Kind);
        Assert.IsEmpty(store.Notes());
        var after = store.Questions().FirstOrDefault(x => x.Id == target.Id);
        Assert.IsNotNull(after);
        Assert.AreEqual("open", after.Status);
        Assert.AreEqual(1, after.BlankNotes);
        Assert.IsNull(after.Promised);
    }
}
