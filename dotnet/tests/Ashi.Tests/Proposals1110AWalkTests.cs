using System.Globalization;
using System.Text.Json.Nodes;
using Ashi.Core;
using Ashi.Legs;

namespace Ashi.Tests;

/// <summary>tests/proposals-1110-a.test.ts のうち、step (walk.ts) を通す部分 (P13)</summary>
[TestClass]
public sealed class Proposals1110AWalkTests
{
    public TestContext TestContext { get; set; } = null!;

    private static readonly DateTimeOffset Now = DateTimeOffset.Parse("2026-11-10T03:00:00Z", CultureInfo.InvariantCulture);

    private static string At(int h) => $"2026-10-24T{h:D2}:39:00.000Z";

    private static ChatEntry Entry(int h, string reply) => new() { At = At(h), By = "p", Question = $"問い {h}", Reply = reply, Usd = 0.01 };

    // 内省で見える 500 字より長い返事。訂正は末尾にある
    private static readonly string Long = string.Concat(Enumerable.Repeat("前置きの文。", 120)) + "svelte-check の条件とパーサ同梱の訂正を、ここで伝えた。";

    // 持ち主との対話は材料として数えるので、歩く前に地図を書き直す頼みが来る
    private static FakeHead Walker() => new(new()
    {
        ["profile"] = _ => Json.Obj("""{ "owner": "持ち主の地図", "new_questions": [] }"""),
        ["explore"] = _ => Helpers.Explore(),
    });

    private Task<StepOutcome> StepOnce(Store store, FakeHead head) =>
        Walking.Step(new WalkLegs { Store = store, Head = head, Tools = [], Now = () => Now, Rng = () => 0.9, Env = _ => null }, TestContext.CancellationToken);

    [TestMethod(DisplayName = "持ち主に言ったことの確かめには、返事の全文を渡す(P13) / 歩く頭に、元の返事とそれより後の返事を全文で渡す。自己記述は今まで通り渡す")]
    public async Task OwnerDebtGetsFullReplies()
    {
        var store = Helpers.FreshStore();
        store.SaveSelf("直しはまだ持ち主に渡していない。");
        store.AppendChat(Entry(9, "古い返事。"));
        store.AppendChat(Entry(10, "svelte-check はパーサを同梱している(記憶で)。"));
        store.AppendChat(Entry(16, Long));
        var debt = Helpers.Q(x => x with
        {
            Id = "deb70001",
            Text = "「svelte-check はパーサを同梱している」は本当か(持ち主に言ったこと)",
            Theme = "確かめること",
            Verify = true,
            Source = "chat",
            CreatedAt = At(10),
        });
        store.SaveQuestions([debt]);
        var head = Walker();
        await StepOnce(store, head);
        var call = head.Calls.FirstOrDefault(c => c.Task == "explore");
        Assert.IsNotNull(call);
        Assert.Contains("この返事の全文だけで決めてください。自己記述の「まだ渡していない」「伝えた」のような行では決めないこと", call.Prompt);
        Assert.Contains("(問い deb70001 が生まれた返事)", call.Prompt);
        // 500 字で切らず、末尾の訂正まで渡す
        Assert.Contains("svelte-check の条件とパーサ同梱の訂正を、ここで伝えた。", call.Prompt);
        // 問いより前の返事は渡さない
        Assert.DoesNotContain("古い返事。", call.Prompt);
        // 対照にはしない
        Assert.Contains("直しはまだ持ち主に渡していない。", call.System);
    }

    [TestMethod(DisplayName = "持ち主に言ったことの確かめには、返事の全文を渡す(P13) / 持ち主への借りでなければ、返事は渡さない")]
    public async Task NonOwnerDebtGetsNoReplies()
    {
        var store = Helpers.FreshStore();
        store.AppendChat(Entry(10, "持ち主への返事。"));
        store.SaveQuestions([Helpers.Q(x => x with { Id = "feed0001", Verify = true, Source = "stranger", Via = "fake:海洋" })]);
        var head = Walker();
        await StepOnce(store, head);
        var call = head.Calls.FirstOrDefault(c => c.Task == "explore");
        // TS は call?.prompt に not.toContain なので、呼ばれていなくても通る。ここでも同じに
        Assert.DoesNotContain("持ち主への返事。", call?.Prompt ?? "");
        Assert.DoesNotContain("この返事の全文だけで決めて", call?.Prompt ?? "");
    }
}
