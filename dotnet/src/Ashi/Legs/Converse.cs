using System.Text.Json.Nodes;
using Ashi.Core;

namespace Ashi.Legs;

/// <summary>CheckMentions に渡すもの (TS の ctx)</summary>
public sealed record CheckMentionsContext
{
    public required Store Store { get; init; }
    public required IHead Head { get; init; }
    public Func<DateTimeOffset>? Now { get; init; }
    public Func<string, string?>? Env { get; init; }
    public HttpClient? Http { get; init; }
    public Func<string, Task>? Notify { get; init; }
    /// <summary>見に行く間隔 (分)。ストリームが張れている間は長く、張れないときは短く</summary>
    public double? PollMinutes { get; init; }
}

/// <summary>CheckMentions の結果 (読んだ数・返した文・返さなかった数)</summary>
public sealed record MentionsResult(int Fetched, List<string> Replied, int Skipped);

/// <summary>
/// X のメンションを読み、届いていたら返すかを頭に決めさせる。歩みとは別に、サーバーのタイマーから回す。
///
/// 歩みの中で読んでいた頃は、休んでいる間と 60 分の間隔の分だけ返事が遅れ、リプライに 1〜2 時間
/// 返らなかった (2026-09-25、持ち主の初回ツイートへのリプライ)。読むのは届いた件数ぶんしか
/// 課金されないので短い間隔で見に行き、頭 (サブスク) を使うのは届いたときだけにする
/// </summary>
public static class Converse
{
    public static async Task<MentionsResult?> CheckMentions(CheckMentionsContext ctx)
    {
        var store = ctx.Store;
        var head = ctx.Head;
        var now = ctx.Now?.Invoke() ?? Time.Now();
        var cfg = store.Config();
        var env = XShared.Env(ctx.Env);
        var http = ctx.Http ?? X.DefaultHttp;
        var notify = ctx.Notify ?? Blockers.WebhookNotify;
        if (!X.XReady(store, cfg, now)) return null;

        int fetched;
        try
        {
            fetched = await X.FetchMentions(store, cfg, now, env, http, ctx.PollMinutes ?? cfg.X.MentionsEveryMinutes);
            if (fetched > 0) store.Log("mentions", new JsonObject { ["count"] = fetched });
            // 見に行けたら片づくのは見に行く側のものだけ (x:stream はストリームがつながったときに片づける)
            foreach (var key in new[] { "x:auth", "x:limit", "x:billing", "x:error" })
                Blockers.ResolveBlockers(store, key, now);
        }
        catch (Exception e)
        {
            await Blockers.RaiseBlocker(store, "x", X.XBlockage(e), now, notify);
            return new MentionsResult(0, [], 0);
        }

        // リンクだけの無関係な返信は、頭を呼ばずに返さないと決める
        foreach (var c in X.PendingConversations(store))
        {
            var junk = c.Messages.Where(m => c.Pending.Contains(m.Id) && X.LooksUnrelated(m.Text)).Select(m => m.Id).ToList();
            if (junk.Count > 0)
            {
                X.Settle(store, c.Id, junk);
                store.Log("conversed", new JsonObject
                {
                    ["replied"] = new JsonArray(),
                    ["skipped"] = new JsonArray([.. junk.Select(id => (JsonNode?)new JsonObject
                    {
                        ["id"] = id,
                        ["why"] = "リンクだけの無関係な返信",
                    })]),
                });
            }
        }
        var pending = X.PendingConversations(store);
        var waiting = pending.Skip(Math.Max(0, pending.Count - 5)).ToList();
        // 誰と話して生まれた問いか (持ち主と話したものを数えるため)
        var talkedWith = string.Join(",", waiting
            .SelectMany(c => c.Messages.Where(m => c.Pending.Contains(m.Id)).Select(m => m.Username))
            .Distinct());
        var today = Time.LocalDay(now);
        var left = Guard.Allowance(store.Budget(today), cfg);
        if (waiting.Count == 0 || !X.CanReply(store, cfg, now) || left <= 0)
            return new MentionsResult(fetched, [], 0);

        var remaining = cfg.X.MaxRepliesPerDay - (store.Budget(today).XReplies ?? 0);
        JsonNode? output;
        try
        {
            var r = await head.ThinkJson(new ThinkRequest
            {
                Task = "converse",
                System = Prompts.System(store.Core(), store.Self(), store.Owner()),
                Prompt = Prompts.ConversePrompt(waiting.Select(ConversationView.Of).ToList(), remaining, News.NewsBlock(store.News().Items)),
                Schema = Prompts.ConverseSchema,
                MaxCostUsd = left,
            });
            store.Charge(today, r.Usage);
            Blockers.ResolveBlockers(store, "head:", now);
            output = r.Output;
        }
        catch (Exception e)
        {
            if (e is HeadException he) store.Charge(today, he.Usage);
            if (e is HeadAccessException ha) await Blockers.RaiseBlocker(store, "head", ha.Blockage, now, notify);
            store.Log("failed", new JsonObject { ["error"] = e.Message, ["task"] = "converse" });
            return new MentionsResult(fetched, [], 0);
        }

        var replied = new List<string>();
        var skipped = new List<(string Id, string Why)>();
        foreach (var r in XShared.Arr(output?["replies"]))
        {
            var mentionId = XShared.JsString(r?["mention_id"]);
            var conv = waiting.FirstOrDefault(c => c.Pending.Contains(mentionId));
            if (conv is null) continue;
            var text = XShared.Str(r?["text"]) is { } s ? XShared.Trim(s) : "";
            if (XShared.IsTrue(r?["reply"]) && text != "" && X.XLength(text) <= 280 && X.CanReply(store, cfg, now))
            {
                try
                {
                    var replyId = await X.PostToX(store, text, now, new XReplyTo(mentionId, conv.Id), env, http);
                    replied.Add(text);
                    // 確かめずに言った事実は、確かめる問いにして控える (違っていたら歩いたときに訂正する)
                    var username = conv.Messages.FirstOrDefault(m => m.Id == mentionId)?.Username ?? "?";
                    var claims = r?["unverified"] is JsonArray
                        ? XShared.Arr(r["unverified"]).Select(XShared.Str).Where(x => x is not null && XShared.Trim(x) != "").Select(x => x!).Take(3).ToList()
                        : [];
                    if (claims.Count > 0)
                    {
                        store.UpdateQuestions(qs =>
                        {
                            var got = Guard.AcceptNewQuestions(
                                claims.Select(claim => new RawQuestion
                                {
                                    Text = $"「{XShared.Slice(XShared.Trim(claim), 0, 200)}」は本当か(X で @{username} さんに言ったこと)",
                                    Theme = Select.VerifyTheme,
                                    Track = "self",
                                    Interest = 0.7,
                                    Importance = 0.9,
                                    Feasibility = 0.8,
                                }).ToList(),
                                qs, cfg, null, now, new QuestionFrom("x", username))
                                .Select((q, i) => q with
                                {
                                    Verify = true,
                                    Origin = new QuestionOrigin
                                    {
                                        ConversationId = conv.Id,
                                        ReplyId = replyId,
                                        Username = username,
                                        Claim = i < claims.Count ? XShared.Trim(claims[i]) : "",
                                    },
                                }).ToList();
                            return Guard.TrimOpenQuestions([.. qs, .. got], cfg);
                        });
                    }
                }
                catch (Exception e)
                {
                    await Blockers.RaiseBlocker(store, "x", X.XBlockage(e), now, notify);
                    break;
                }
            }
            else
            {
                skipped.Add((mentionId, XShared.Slice(XShared.JsStringOr(r?["why"], ""), 0, 200)));
            }
            X.Settle(store, conv.Id, [mentionId]);
        }
        // 来客から生まれた問いは個性の材料
        store.UpdateQuestions(qs =>
        {
            var raw = XShared.RawQuestions(output?["new_questions"], "self");
            return Guard.TrimOpenQuestions(
                [.. qs, .. Guard.AcceptNewQuestions(raw, qs, cfg, null, now, new QuestionFrom("x", talkedWith))],
                cfg);
        });
        store.Log("conversed", new JsonObject
        {
            ["replied"] = XShared.JArr(replied),
            ["skipped"] = new JsonArray([.. skipped.Select(s => (JsonNode?)new JsonObject { ["id"] = s.Id, ["why"] = s.Why })]),
        });
        return new MentionsResult(fetched, replied, skipped.Count);
    }
}
