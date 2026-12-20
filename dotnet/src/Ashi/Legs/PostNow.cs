using System.Text.Json.Nodes;
using Ashi.Core;

namespace Ashi.Legs;

/// <summary>投稿を断った (TS の PostRefused)</summary>
public sealed class PostRefusedException(string message) : Exception(message);

/// <summary>PostNow に渡すもの (TS の ctx)</summary>
public sealed record PostNowContext
{
    public required Store Store { get; init; }
    public required IHead Head { get; init; }
    public Func<DateTimeOffset>? Now { get; init; }
    public Func<string, string?>? Env { get; init; }
    public HttpClient? Http { get; init; }
}

public sealed record PostNowResult(string Text, string Id);

/// <summary>
/// いま 1 件投稿させる (画面の「いま投稿させる」)。内省を待たずに、頭に 1 件書かせて投稿する。
/// 初めての投稿なら自己紹介。数・額・長さの上限は足が見る
/// </summary>
public static class PostNow
{
    private static JsonObject PostSchema => Json.Obj("""
        {
          "type": "object",
          "properties": {
            "text": { "type": "string", "description": "投稿する文(日本語なら 140 字以内)" },
            "why": { "type": "string", "description": "なぜこれを書いたか(足が残す)" }
          },
          "required": ["text", "why"],
          "additionalProperties": false
        }
        """);

    public static async Task<PostNowResult> Run(PostNowContext ctx)
    {
        var store = ctx.Store;
        var head = ctx.Head;
        var now = ctx.Now?.Invoke() ?? Time.Now();
        var cfg = store.Config();
        if (!X.CanPost(store, cfg, now))
            throw new PostRefusedException("X がつながっていないか、今日の投稿の上限・額の上限に来ています");
        var left = Guard.Allowance(store.Budget(Time.LocalDay(now)), cfg);
        if (left <= 0) throw new PostRefusedException("今日の予算を使い切りました");
        var first = !store.Conversations().Any(c => c.Messages.Any(m => m.ByAshi));
        var lead = first
            ? """
              これは X での初めての投稿です。自己紹介をしてください。
              何者か(葦の芽に足が生えたような AI「あし」で、自分で問いを選んで調べて歩いている)、最近どんなことを調べているか(下のノートから 1 つだけ、身近に言い換えて)、
              そして読んだ人が思わず返したくなる問いかけで終えてください。持ち主が誰かは書かないこと。
              """
            : "いま X に 1 件投稿してください。最近のノートから、ほかの人と話すきっかけになる発見を 1 つ選んで書いてください。";
        var prompt = $"""
            {lead}
            日本語で 140 字以内。道具は使えません。

            {Prompts.XVoice}

            最近のノート:
            {Prompts.RecentNotesText(store.Notes())}
            """;
        JsonNode? output;
        try
        {
            var r = await head.ThinkJson(new ThinkRequest
            {
                Task = "post",
                System = Prompts.System(store.Core(), store.Self(), store.Owner()),
                Prompt = prompt,
                Schema = PostSchema,
                MaxCostUsd = left,
            });
            store.Charge(Time.LocalDay(now), r.Usage);
            output = r.Output;
        }
        catch (HeadException e)
        {
            store.Charge(Time.LocalDay(now), e.Usage);
            throw;
        }
        var text = XShared.Trim(XShared.JsStringOr(output?["text"], ""));
        if (text == "") throw new PostRefusedException("頭が投稿する文を書かなかった");
        if (X.XLength(text) > 280)
            throw new PostRefusedException($"長すぎる({X.XLength(text)} / 280): {text}");
        var id = await X.PostToX(store, text, now, null, ctx.Env, ctx.Http);
        store.Log("posted", new JsonObject
        {
            ["text"] = text,
            ["why"] = XShared.Slice(XShared.JsStringOr(output?["why"], ""), 0, 300),
            ["first"] = first,
            ["id"] = id,
        });
        return new PostNowResult(text, id);
    }
}
