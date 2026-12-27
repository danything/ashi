using System.Text.Json;
using System.Text.Json.Nodes;
using Ashi.Core;
using Ashi.Legs;
using static Ashi.Tests.WalkTestsCKit;

namespace Ashi.Tests;

/// <summary>確かめの借り (Ashi の改善案、2026-12-27): 言った文の引用・束ね・二次資料で合う</summary>
[TestClass]
public sealed class DebtTests
{
    private static readonly DateTimeOffset Now = Date("2026-12-27T12:00:00");

    private const string Ring = "土星の環は氷の粒でできている";
    private const string Moon = "衛星の重力が環の隙間を保っている";
    private const string Both = "土星の環は氷の粒でできていて、衛星の重力が環の隙間を保っている";

    [TestMethod(DisplayName = "同じ返事の中で、別の主張を含む複合文は、含まれる主張の結果で閉じる。引用が主張と同じなら付けない")]
    public void Compound()
    {
        List<string> replies = [$"{Ring}。{Moon}。", "つまり、" + Both + "、という話です。"];
        // 別の返事の複合文は束ねない
        Assert.HasCount(3, Guard.BundleClaims([Both, Ring, Moon], replies));
        var got = Guard.BundleClaims([Both, Ring, Moon], [string.Concat(replies)]);
        Assert.AreSequenceEqual(new[] { Ring, Moon }, got.Select(b => b.Claim).ToList());
        Assert.AreSequenceEqual(new[] { Both }, got.SelectMany(b => b.Covers).ToList());
        Assert.IsNull(got[0].Quote);
    }

    [TestMethod(DisplayName = "同じ文から作った主張は 1 本に。どの文からか分からない主張と、前の発言を取り消す文は束ねない")]
    public void SameSentence()
    {
        const string said = "土星の環は、たぶん氷の粒が集まったものです。";
        var got = Guard.BundleClaims(["土星の環は主に氷の粒だと報告されている", "土星の環は氷の粒"], [said]);
        Assert.HasCount(1, got);
        Assert.AreEqual("土星の環は氷の粒", got[0].Claim);
        Assert.AreEqual(said, got[0].Quote);
        Assert.AreSequenceEqual(new[] { "土星の環は主に氷の粒だと報告されている" }, got[0].Covers);

        var apart = Guard.BundleClaims([Ring, "木星の衛星は 90 を超える", $"さっきの{Ring}は言い過ぎ"], [$"{Ring}。さっきの{Ring}は言い過ぎでした。"]);
        Assert.HasCount(3, apart);
        Assert.IsTrue(apart.All(b => b.Covers.Count == 0));
        Assert.IsNull(apart[1].Quote);
    }

    [TestMethod(DisplayName = "言った文に無い強い語に印を付け、歩く頭と内省の台帳に見せる")]
    public async Task Stronger()
    {
        var q = Helpers.Q(q => q with
        {
            Id = "aaaaaaaa",
            Text = "「土星の環は主に氷だと報告されている」は本当か(持ち主に言ったこと)",
            Theme = Select.VerifyTheme,
            Verify = true,
            Quote = "土星の環は氷だったと思う。",
            Covers = [Both],
            CreatedAt = At("2026-12-26T09:00:00"),
        });
        Assert.AreSequenceEqual(new[] { "主に", "報告されて" }, Guard.StrongerWords(q));
        Assert.IsEmpty(Guard.StrongerWords(q with { Quote = null }));
        // 「持ち主に」の「主に」は数えない (問いの後ろの説明でも、主張の中でも)
        Assert.IsEmpty(Guard.StrongerWords(q with { Text = "「持ち主に土星の環の話をした」は本当か(持ち主に言ったこと)" }));
        var prompt = Prompts.ExplorePrompt(q, "verify", new WalkContext());
        Assert.Contains("言った文: 「土星の環は氷だったと思う。」(問いの「主に」「報告されて」はこの文に無い", prompt);
        Assert.Contains($"「{Both}」", prompt);

        var store = Helpers.FreshStore();
        store.UpdateQuestions(_ => [q, Helpers.Q(x => x with { Text = Distinct(1), Interest = 1 })]);
        var w = store.Walk();
        store.SaveWalk(w with { Steps = w.LastReflectStep + 4 });
        var head = new FakeHead(new() { ["explore"] = _ => Helpers.Explore(), ["reflect"] = _ => new JsonObject() });
        await Step(store, head, Now, 0.99);
        Assert.Contains("、言った文に無い強い語: 主に・報告されて、ほかの言い方 1 件も一緒に閉じる)", head.Calls.First(c => c.Task == "reflect").Prompt);
    }

    [TestMethod(DisplayName = "よそ者との会話の借りに、引用と束ねた言い方を持たせる。束ねたどれかに付く印を引き継ぐ")]
    public async Task FromStranger()
    {
        var store = Helpers.FreshStore();
        var head = new FakeHead(new()
        {
            ["dialogue"] = _ => new JsonObject { ["reply"] = $"{Ring}と思います。でも、{Both}のは必ずです。" },
            ["dialogue-final"] = _ => new JsonObject
            {
                ["reply"] = "またね",
                ["new_questions"] = new JsonArray(),
                ["takeaway"] = "t",
                ["unverified"] = new JsonArray(Ring, $"必ず{Both}"),
                ["accepted"] = new JsonArray(),
                ["about_self"] = new JsonArray(),
                ["pushed_back"] = new JsonArray(),
                ["spot_check"] = "",
            },
        });
        var stranger = new FakeHead(new() { ["stranger"] = _ => new JsonObject { ["reply"] = "環の話をしましょう" } });
        await Stranger.TalkWithStranger(new StrangerOptions { Store = store, Head = head, Stranger = stranger, Turns = 2, Now = Now, Rng = () => 0.99 });
        var q = store.Questions().Single(x => x.Verify == true);
        Assert.StartsWith($"「{Ring}」は本当か", q.Text);
        Assert.AreEqual("sweeping", q.VerifyKind);
        Assert.AreEqual($"{Ring}と思います。", q.Quote);
        Assert.AreSequenceEqual(new[] { $"必ず{Both}" }, q.Covers ?? []);
        Assert.AreEqual(1, LogOf(store, "stranger")!["covered"]!.GetValue<int>());
    }

    [TestMethod(DisplayName = "二次資料で合う: 閉じて、一次の出典が見つかれば読み直す棚に出し、内省の内訳に数える")]
    public async Task Secondary()
    {
        var store = Helpers.FreshStore();
        var q = Helpers.Q(q => q with { Id = "aaaaaaaa", Text = $"「{Ring}」は本当か(持ち主に言ったこと)", Theme = Select.VerifyTheme, Verify = true, Source = "chat" });
        store.UpdateQuestions(_ => [q, Helpers.Q(x => x with { Id = "bbbbbbbb", Text = Distinct(1), Theme = "u" })]);
        var w = store.Walk();
        store.SaveWalk(w with { Steps = w.LastReflectStep + 3 });
        var head = new FakeHead(new()
        {
            ["explore"] = _ => Helpers.Explore(new JsonObject
            {
                ["answered"] = true,
                ["checked"] = new JsonArray(new JsonObject { ["id"] = "aaaaaaaa", ["result"] = "secondary", ["note"] = "総説 A。一次は B (有料)" }),
            }),
            ["reflect"] = _ => new JsonObject(),
        });
        await Step(store, head, Now, 0.99);
        var done = store.Questions().First(x => x.Id == "aaaaaaaa");
        Assert.AreEqual("answered", done.Status);
        Assert.AreEqual("secondary", done.VerifyResult);
        Assert.AreEqual("総説 A。一次は B (有料)", done.VerifyNote);
        Assert.Contains("二次資料で合っていた", store.Walk().OwnerCorrections!.Single().Text);

        await Step(store, head, Now.AddHours(8), 0.99);
        Assert.Contains($"二次資料だけで閉じた借り", head.Calls.Last(c => c.Task == "explore").Prompt);
        Assert.Contains("総説 A。一次は B (有料)", head.Calls.Last(c => c.Task == "explore").Prompt);
        Assert.Contains("二次資料で合う(一次は未読) 1 本", head.Calls.Last(c => c.Task == "reflect").Prompt);
    }

    [TestMethod(DisplayName = "今までの問いはそのまま読め、足した項目は書いて読み直しても残る")]
    public void OldState()
    {
        const string old = """[{"id":"aaaaaaaa","text":"古い問い","theme":"t","track":"self","interest":0.5,"importance":0.5,"feasibility":0.5,"status":"answered","visits":1,"createdAt":"2026-10-01T00:00:00.000Z","verify":true,"verifyResult":"holds"}]""";
        var store = Helpers.FreshStore();
        File.WriteAllText(Path.Combine(store.Home, "questions.json"), old);
        var q = store.Questions().Single();
        Assert.IsNull(q.Quote);
        Assert.IsNull(q.Covers);
        store.UpdateQuestions(qs => qs);
        var raw = File.ReadAllText(Path.Combine(store.Home, "questions.json"));
        Assert.DoesNotContain("quote", raw);
        Assert.DoesNotContain("covers", raw);
        store.UpdateQuestions(qs => [.. qs.Select(x => x with { Quote = "文", Covers = ["別の言い方"] })]);
        Assert.AreEqual("別の言い方", store.Questions().Single().Covers!.Single());
    }
}
