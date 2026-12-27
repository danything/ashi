using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using Ashi.Core;

namespace Ashi.Legs;

/// <summary>足 (歩みに要るもの)。TS の Legs (legs/walk.ts)</summary>
public sealed record WalkLegs
{
    public required Store Store { get; init; }
    public required IHead Head { get; init; }
    public IReadOnlyList<Tool> Tools { get; init; } = [];
    public Func<DateTimeOffset>? Now { get; init; }
    public Func<double>? Rng { get; init; }
    /// <summary>足跡を読むとき・X に書くときの通信 (テストで差し替える)</summary>
    public GetDeps? Net { get; init; }
    public Func<string, string?>? Env { get; init; }
    /// <summary>弾かれたことの知らせ先 (既定は NOTIFY_WEBHOOK_URL)</summary>
    public Func<string, Task>? Notify { get; init; }
    /// <summary>よそ者の話し相手 (頭と別のモデル)。無ければ話さない</summary>
    public IHead? Stranger { get; init; }

    public bool Equals(WalkLegs? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

/// <summary>
/// 1 歩の結果。Kind: walked / seeded / asleep / broke / failed / core-changed / paused。
/// 項目は Kind ごとに TS の StepOutcome と同じものだけ埋める (core-changed は WakeAt も無い)
/// </summary>
public sealed record StepOutcome
{
    public required string Kind { get; init; }
    public DateTimeOffset? WakeAt { get; init; }
    /// <summary>walked: 歩いた問い</summary>
    public string? QuestionId { get; init; }
    /// <summary>walked: score / detour / echo / verify / promised。broke: usd / steps</summary>
    public string? Reason { get; init; }
    public string? NoteId { get; init; }
    /// <summary>seeded: 探させた系統</summary>
    public string? Track { get; init; }
    /// <summary>seeded: 足した問いの数</summary>
    public int Added { get; init; }
    public bool Profiled { get; init; }
    public bool Reflected { get; init; }
    public string? Error { get; init; }

    public bool Equals(StepOutcome? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

/// <summary>
/// 足の 1 歩。状態を読み、行き先を選び、頭に考えさせ、ガードレールを通して書き戻し、休む。
/// 1 歩の中の順番: (頭が前の歩みで頼んだ足跡の巡回) → (持ち主の地図の書き直し) → 問いを歩く or 問いを探す → (内省)
/// (legs/walk.ts。Ashi.Core.Walk (状態の型) とぶつからないように Walking と呼ぶ)
/// </summary>
public static partial class Walking
{
    /// <summary>自己記述を渡さずに歩くとき、自己記述の欄に置く文</summary>
    public const string BlindSelf =
        "(この歩みでは、足が自己記述を渡していない。自分がどういう者かを思い出さずに、問いとコア原則だけで歩く。対照のための歩み)";

    /// <summary>疲れがこれ以上なら、内省の順番を待たずに立ち止まる</summary>
    private const double Tired = 0.8;
    /// <summary>訂正がどの返事を指すかを引くときに見る、持ち主への返事の数 (新しいほうから)</summary>
    private const int ChatsForCorrections = 300;
    /// <summary>地図を書くときに読む材料の上限 (文字)</summary>
    private const int MaterialChars = 60_000;

    /// <summary>X で確かめずに言ったことの問いのうち、まだ元の会話に返していないもの (古い順、10 件まで)</summary>
    public static List<Question> UnreturnedPromises(IReadOnlyList<Question> qs) =>
        qs.Where(q => q.Origin is not null && string.IsNullOrEmpty(q.RepliedAt) && q.Status != "dropped")
            .OrderBy(q => q.CreatedAt, StringComparer.Ordinal)
            .Take(10)
            .ToList();

    /// <summary>元の会話に返したと印を付ける (内省にもう見せない)</summary>
    private static void MarkReplied(Store store, string id, DateTimeOffset now) =>
        store.UpdateQuestions(qs => qs.Select(q => q.Id == id ? q with { RepliedAt = Time.Iso(now) } : q).ToList());

    /// <summary>
    /// 歩いた確かめの問いの結果。checked に書いてあればそれ、訂正を書いたなら外れ、答えが出たなら合う、
    /// 見つからなかったなら読めなかった。どれでもなければ決めない。
    /// 新しく確かめられず束ね直しただけの歩み (incomplete) は、何を書いていても読めなかった扱い
    /// </summary>
    public static string? MainVerifyResult(Question q, JsonNode? output)
    {
        if (Js.IsTrue(Js.Get(output, "incomplete"))) return "unreadable";
        var own = Js.Get(Js.Arr(Js.Get(output, "checked")).FirstOrDefault(c => Js.Str(Js.Get(c, "id")) == q.Id), "result");
        if (Select.IsVerifyResult(own)) return Js.Str(own);
        if (Js.Str(Js.Get(output, "correction")) is { } c && Js.Trim(c) != "") return "wrong";
        if (Js.IsTrue(Js.Get(output, "answered"))) return "holds";
        if (Js.Str(Js.Get(output, "found")) == "none") return "unreadable";
        return null;
    }

    /// <summary>頭が知らせてきた「弾かれた」を、形を確かめて 1 歩 3 件まで</summary>
    public static List<Blockage> ReportedBlocks(JsonNode? v) =>
        Js.Arr(v)
            .Where(x => Js.Str(Js.Get(x, "target")) is { } t && Js.Trim(t) != "" && Js.Str(Js.Get(x, "needed")) is not null)
            .Take(3)
            .Select(x =>
            {
                var target = Js.Slice(Js.Trim(Js.Str(Js.Get(x, "target"))!), 0, 100);
                return new Blockage
                {
                    Key = $"report:{target.ToLowerInvariant()}",
                    Title = $"{target} に入れなかった",
                    Detail = Js.Slice(Js.String(Js.Get(x, "reason")), 0, 500),
                    Remedy = Js.Slice(Js.Str(Js.Get(x, "needed"))!, 0, 1000),
                };
            })
            .ToList();

    /// <summary>頭の crawl を受け取る形に。id の照合と間隔の下限は巡回するときに足が見る</summary>
    public static List<string> CrawlIds(JsonNode? v) =>
        Js.Arr(v).Select(Js.Str).OfType<string>().Take(10).ToList();

    /// <summary>持ち主の材料。新しいものから上限まで、古い順に並べ直して渡す</summary>
    public static List<Material> GatherMaterials(Store store)
    {
        var chats = store.RecentChats(200).Select(c => new Material { Kind = "chat", Title = c.At, Body = c.Question }).ToList();
        var sources = Js.Slice(store.Sources(), -30).AsEnumerable().Reverse()
            .Select(s => new Material { Kind = "source", Title = s.Title, Body = Js.Slice(store.SourceBody(s.Id) ?? "", 0, 8_000) })
            .ToList();
        var output = new List<Material>();
        var total = 0;
        // 文章と対話を交互に取り、片方で上限を使い切らない
        for (var i = 0; i < Math.Max(chats.Count, sources.Count); i++)
        {
            foreach (var m in new[] { i < sources.Count ? sources[i] : null, i < chats.Count ? chats[i] : null })
            {
                if (m is null || total + m.Body.Length > MaterialChars) continue;
                output.Add(m);
                total += m.Body.Length;
            }
        }
        output.Reverse();
        return output;
    }

    private static List<T> Unique<T>(IEnumerable<T> xs, Func<T, string> key)
    {
        var seen = new HashSet<string>();
        return xs.Where(x => seen.Add(key(x))).ToList();
    }

    private static HttpClient? Http(WalkLegs legs) => legs.Net?.Handler is { } h ? new HttpClient(h, false) : null;

    public static async Task<StepOutcome> Step(WalkLegs legs, CancellationToken ct = default)
    {
        var store = legs.Store;
        var head = legs.Head;
        var now = legs.Now?.Invoke() ?? Time.Now();
        var rng = legs.Rng ?? Core.Rng.Default;
        var notify = legs.Notify ?? Blockers.WebhookNotify;
        var cfg = store.Config();
        var walk = store.Walk();
        var core = store.Core();
        DateTimeOffset Minutes(double m) => Time.FromMs(Time.Ms(now) + m * 60_000);

        // 持ち主が止めているあいだは何もしない (頭を呼ばない)。再開されると起こされる
        if (walk.Paused is not null) return new StepOutcome { Kind = "paused", WakeAt = Minutes(30) };

        if (Store.HashText(core) != walk.CoreHash)
        {
            store.Log("core-changed");
            return new StepOutcome { Kind = "core-changed" };
        }
        if (Time.Parse(walk.SleepingUntil) is { } until && until > now)
            return new StepOutcome { Kind = "asleep", WakeAt = until };

        var today = Time.LocalDay(now);
        var left = Guard.Allowance(store.Budget(today), cfg);
        DateTimeOffset SleepUntil(DateTimeOffset wakeAt)
        {
            store.UpdateWalk(ww => ww with { SleepingUntil = Time.Iso(wakeAt) });
            return wakeAt;
        }
        if (left <= 0)
        {
            store.Log("broke", new JsonObject { ["spentUsd"] = store.Budget(today).SpentUsd });
            return new StepOutcome { Kind = "broke", Reason = "usd", WakeAt = SleepUntil(Guard.NextMidnight(now)) };
        }
        if ((store.Budget(today).Steps ?? 0) >= cfg.MaxStepsPerDay)
        {
            store.Log("broke", new JsonObject { ["steps"] = cfg.MaxStepsPerDay });
            return new StepOutcome { Kind = "broke", Reason = "steps", WakeAt = SleepUntil(Guard.NextMidnight(now)) };
        }

        // 前の歩みで頭が読みたいと言った足跡を読む (GET だけ。頭は呼ばないので予算は使わない)
        if (walk.CrawlRequests.Count > 0)
        {
            store.UpdateWalk(ww => ww with { CrawlRequests = [] });
            await Feeds.CrawlRequested(store, walk.CrawlRequests, now, legs.Net, legs.Env, notify, ct);
        }
        // 観測の順番が来た URL も同じく GET だけ
        await Observations.Run(store, cfg, now, legs.Net, ct);

        // 読み取り専用の道具しか頭に渡さない
        var tools = legs.Tools.Where(t => t.ReadOnly).ToList();
        var spent = Usage.None();
        // 頭が答えたら、頭の側で弾かれていたこと (鍵・課金) は片づいている
        var thought = false;
        void Charge(Usage u)
        {
            thought = true;
            spent = Usage.Add(spent, u);
            left -= u.CostUsd;
            Blockers.ResolveBlockers(store, "head:", now);
        }
        string Sys() => Prompts.System(core, store.Self(), store.Owner());

        try
        {
            // 持ち主の材料が増えていたら、順番が来たとき (初めてなら今すぐ) 地図を書き直す
            var profiled = false;
            var materials = store.MaterialCount();
            if (materials > walk.ProfiledMaterials && (walk.LastProfileStep == 0 || walk.Steps - walk.LastProfileStep >= cfg.ProfileEvery))
            {
                var (output, usage) = await head.ThinkJson(new ThinkRequest
                {
                    Task = "profile",
                    System = Sys(),
                    Prompt = Prompts.ProfilePrompt(GatherMaterials(store), store.Questions()),
                    Schema = Prompts.ProfileSchema,
                    MaxCostUsd = left,
                }, ct);
                Charge(usage);
                var owner = Guard.AcceptSelf(Js.Get(output, "owner"), 8000);
                if (owner is not null) store.SaveOwner(owner);
                // 地図から出た問いは先回りの系統に固定する
                var raw = RawQuestion.ListOf(Js.Get(output, "new_questions"), "owner");
                var added = 0;
                store.UpdateQuestions(qs =>
                {
                    var got = Guard.AcceptNewQuestions(raw, qs, cfg, null, now, new QuestionFrom("profile"));
                    added = got.Count;
                    return Guard.TrimOpenQuestions([.. qs, .. got], cfg);
                });
                store.UpdateWalk(ww => ww with { LastProfileStep = Math.Max(1, walk.Steps), ProfiledMaterials = materials });
                store.Log("profiled", new JsonObject
                {
                    ["ownerUpdated"] = !string.IsNullOrEmpty(owner),
                    ["added"] = added,
                    ["usd"] = usage.CostUsd,
                });
                profiled = true;
            }

            var questions = store.Questions();
            var pick = left > 0 ? Select.SelectQuestion(questions, walk.RecentThemes, cfg, rng, now, walk.RecentTracks ?? []) : null;
            var choice = pick as Choice;
            var resting = Select.RestingThemes(walk.RecentThemes, cfg);
            WalkContext Ctx() => new()
            {
                Notes = store.Notes(),
                Questions = store.Questions(),
                Feeds = Feeds.FeedStatus(store, now),
                Intentions = store.Walk().Intentions ?? [],
                Bridges = Js.Slice(store.BridgeIdeas(), -10).Select(b => new BridgeView { ToTheme = b.ToTheme, Idea = b.Idea }).ToList(),
                RecentThemes = walk.RecentThemes.Where(t => t != Select.Seeding).ToList(),
                Resting = resting,
                MaxOpenPerTheme = cfg.MaxOpenPerTheme,
            };
            StepOutcome outcome;
            double tiredness = 0;

            if (left <= 0)
            {
                // 地図を書いたところで予算が尽きた
                outcome = new StepOutcome { Kind = "broke", Reason = "usd", WakeAt = Guard.NextMidnight(now) };
            }
            else if (choice is null)
            {
                // さいころで決めた系統に歩ける問いが無い (尽きた、または同じテーマが続いて休ませている)。
                // その系統の問いを頭に出させる
                var track = pick is SeedNeeded s ? s.Seed : "self";
                var (output, usage) = await head.ThinkJson(new ThinkRequest
                {
                    Task = "seed",
                    System = Sys(),
                    Prompt = Prompts.SeedPrompt(track, Ctx()),
                    Schema = Prompts.SeedSchema,
                    MaxCostUsd = left,
                }, ct);
                Charge(usage);
                List<string> added = [];
                store.UpdateQuestions(qs =>
                {
                    // 頭が別の系統を付けてきても、探させた系統に揃える
                    var raw = RawQuestion.ListOf(Js.Get(output, "new_questions"), track);
                    var got = Guard.AcceptNewQuestions(raw, qs, cfg, null, now, new QuestionFrom("seed"));
                    // 休ませているテーマは、頭がまた出してきても受け取らない
                    got = got.Where(q => !resting.Contains(q.Theme)).ToList();
                    added = got.Select(q => q.Text).ToList();
                    return Guard.TrimOpenQuestions([.. qs, .. got], cfg);
                });
                // 問いを考えただけの歩みも 1 歩。テーマの連続はここで切れる
                store.UpdateWalk(ww => ww with
                {
                    Steps = walk.Steps + 1,
                    RecentThemes = [.. new[] { Select.Seeding }.Concat(walk.RecentThemes).Take(20)],
                    RecentTracks = [.. new[] { track }.Concat(walk.RecentTracks ?? []).Take(20)],
                    CrawlRequests = CrawlIds(Js.Get(output, "crawl")),
                });
                store.Log("seeded", new JsonObject { ["track"] = track, ["added"] = Js.JArr(added), ["usd"] = usage.CostUsd });
                tiredness = Guard.Unit(Js.Get(output, "tiredness"));
                outcome = new StepOutcome
                {
                    Kind = "seeded",
                    Track = track,
                    Added = added.Count,
                    Profiled = profiled,
                    WakeAt = Minutes(Guard.ClampSleep(Js.Get(output, "sleep_minutes"), cfg)),
                };
            }
            else
            {
                (outcome, tiredness) = await WalkQuestion(legs, cfg, walk, core, choice, profiled, resting, Ctx, Sys, Charge, () => left, now, notify, ct);
            }

            // X のメンションへの返事は歩みとは別 (legs/converse.ts、サーバーのタイマーから)

            // 内省。順番が来たか、疲れていたら。予算が残っていなければ次へ持ち越す
            var w = store.Walk();
            if (outcome.Kind != "broke" && (w.Steps - w.LastReflectStep >= cfg.ReflectEvery || tiredness >= Tired) && left > 0)
            {
                await Reflect(legs, cfg, w, today, rng, Sys, Charge, () => left, now, notify, ct);
                if (outcome.Kind is "walked" or "seeded") outcome = outcome with { Reflected = true };
            }

            // 疲れていたら上限まで休む
            if (tiredness >= Tired && outcome.WakeAt is { } wa)
            {
                var longRest = Minutes(cfg.Sleep.MaxMinutes);
                if (wa < longRest) outcome = outcome with { WakeAt = longRest };
            }
            if (outcome.WakeAt is { } at) SleepUntil(at);
            return outcome;
        }
        // 止められたときは何も書かずに抜ける (log の failed・sleepingUntil を、終わる途中で書かない)
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            if (e is HeadException he)
            {
                thought = true;
                spent = Usage.Add(spent, he.Usage);
            }
            // サブスクの上限に当たったら、戻るまで何度叩いても同じなので上限まで休む
            var rest = cfg.Sleep.MinMinutes;
            if (e is HeadAccessException hae)
            {
                await Blockers.RaiseBlocker(store, "head", hae.Blockage, now, notify);
                if (hae.Blockage.Key == "head:subscription-limit") rest = cfg.Sleep.MaxMinutes;
            }
            var error = e.Message;
            store.Log("failed", new JsonObject { ["error"] = error, ["usd"] = spent.CostUsd });
            return new StepOutcome { Kind = "failed", Error = error, WakeAt = SleepUntil(Minutes(rest)) };
        }
        finally
        {
            // 失敗した歩みの分も必ず数える。頭を呼んだら 1 歩
            store.Charge(today, spent, thought);
        }
    }

    /// <summary>X に投稿する (訂正・内省の posts)。失敗は弾かれたことに積む</summary>
    private static async Task<bool> TryPost(WalkLegs legs, string text, DateTimeOffset now, XReplyTo? to, Func<string, Task> notify)
    {
        try
        {
            await X.PostToX(legs.Store, text, now, to, legs.Env, Http(legs));
            return true;
        }
        catch (Exception e)
        {
            await Blockers.RaiseBlocker(legs.Store, "x", X.XBlockage(e), now, notify);
            return false;
        }
    }

    /// <summary>問いを歩く (step の 3 つ目の枝)</summary>
    private static async Task<(StepOutcome Outcome, double Tiredness)> WalkQuestion(
        WalkLegs legs, Config cfg, Core.Walk walk, string core, Choice choice, bool profiled, List<string> resting, Func<WalkContext> ctx, Func<string> sys,
        Action<Usage> charge, Func<double> left, DateTimeOffset now, Func<string, Task> notify, CancellationToken ct)
    {
        var store = legs.Store;
        var q = choice.Question;
        // 個性の系統を selfBlindEvery 回歩くごとに 1 回、自己記述を渡さずに歩く (対照のため)。
        // 見つけた型が世界の側のものか、自己記述が探させたものかを、内省でノートを並べて見比べる
        var selfWalks = (store.Walk().SelfWalks ?? 0) + (q.Track == "self" ? 1 : 0);
        var blind = q.Track == "self" && cfg.SelfBlindEvery > 0 && selfWalks % cfg.SelfBlindEvery == 0;
        if (q.Track == "self") store.UpdateWalk(ww => ww with { SelfWalks = selfWalks });
        // よそ者の会話から出た確かめの問いは、同じ分野の確かめの問いを束ねて 1 歩で確かめる
        // 内省で一緒に歩く組にした問い。確かめの問いは checked で、ほかは also_answered で返させる
        var mates = Guard.GroupMates(q, store.Walk().WalkGroups, store.Questions());
        var siblings = Unique(Select.VerifySiblings(q, store.Questions(), cfg.VerifyBatch).Concat(mates.Where(x => x.Verify == true)), x => x.Id);
        // 確かめの問いと近い、開いている問い。同じ資料で答えが出るなら一緒に
        var related = Unique(Guard.RelatedOpen(q, store.Questions()).Concat(mates.Where(x => x.Verify != true)), x => x.Id);
        // 持ち主に言ったことの確かめの問いには、そのときの返事とそれより後の返事を全文で渡す。持ち主に
        // 届いたかを、自己記述の行ではなく送った返事で決めさせる (束ねた問いに持ち主への借りがあるときも)
        var ownerReplies = store.ChatsAround(
            new[] { q }.Concat(siblings).Where(x => x.Verify == true && x.Source == "chat" && x.Origin is null).Select(x => x.CreatedAt).ToList(),
            Prompts.OwnerRepliesMax);
        // 前提の PR・issue の状態を取り直して渡す。確かめの借りは、前提が変わっても手放さない
        var premises = await Premises.Look(Premises.RefsOf(q, store), cfg, legs.Net, ct);
        var debt = q.Verify == true || q.Origin is not null;
        var observable = Observations.Allowed(q, store.Questions(), cfg);
        // 道具の不調 (応答なし・429・5xx) を数える。道具は並んで呼ばれることがある
        var trouble = 0;
        var (output, usage) = await legs.Head.ThinkJson(new ThinkRequest
        {
            Task = "explore",
            System = blind ? Prompts.System(core, BlindSelf, store.Owner()) : sys(),
            Prompt = Prompts.ExplorePrompt(q, choice.Reason, ctx() with { Premises = premises, Observe = observable ? cfg.Observe : null }, siblings, related, ownerReplies),
            Schema = Prompts.ExploreSchema,
            Tools = Stalls.Count(legs.Tools.Where(t => t.ReadOnly), () => Interlocked.Increment(ref trouble)),
            AllowWeb = cfg.AllowWeb,
            MaxToolRounds = cfg.MaxToolRounds,
            MaxCostUsd = left(),
        }, ct);
        charge(usage);

        var findings = Js.Trim(Js.String(Js.Get(output, "findings")));
        // 書き損じ (本文が空・埋め草) はノートにせず、問いも閉じない。歩いた回数だけ足して約束の印を消し
        // (同じ問いを先回しで何度も引かない)、失敗として残す
        var blank = Guard.BlankNote(Js.Str(Js.Get(output, "title")), Js.Str(Js.Get(output, "summary")), findings);
        // 前提が崩れていた問い。書き直しは 1 回まで、2 回目か受け取れる書き直しが無ければ手放す
        var broken = premises.Count > 0 && !debt && Js.IsTrue(Js.Get(Js.Get(output, "premise"), "broken"))
            && (blank is not null || !Js.IsTrue(Js.Get(output, "answered")));
        var rewrite = broken && q.PremiseNote is null ? Guard.AcceptRewrite(Js.Get(Js.Get(output, "premise"), "rewrite"), q, store.Questions()) : null;
        Question Repremise(Question x) => !broken ? x : x with
        {
            Text = rewrite ?? x.Text,
            Status = rewrite is not null ? "open" : "dropped",
            Promised = null,
            RetryAfter = null,
            Watch = null,
            PremiseNote = string.Join("、", premises.Select(p => $"{p.Ref}: {p.State}")),
        };
        if (broken)
        {
            store.Log("premise", new JsonObject
            {
                ["questionId"] = q.Id,
                ["question"] = q.Text,
                ["premises"] = Js.JArr(premises.Select(p => $"{p.Ref}: {p.State}")),
                ["rewrite"] = rewrite ?? "",
            });
        }
        // 調べずに終えた (ノートを書いていない) なら、問いを直すだけの歩み
        if (broken && blank is not null)
        {
            store.UpdateQuestions(qs => qs.Select(x => x.Id == q.Id ? Repremise(x) with { LastVisitedAt = Time.Iso(now) } : x).ToList());
            store.UpdateWalk(ww => ww with
            {
                Steps = walk.Steps + 1,
                RecentThemes = [.. new[] { q.Theme }.Concat(walk.RecentThemes).Take(20)],
                RecentTracks = [.. new[] { q.Track }.Concat(walk.RecentTracks ?? []).Take(20)],
            });
            return (new StepOutcome
            {
                Kind = "walked",
                QuestionId = q.Id,
                Reason = choice.Reason,
                Profiled = profiled,
                WakeAt = Time.FromMs(Time.Ms(now) + Guard.ClampSleep(Js.Get(output, "sleep_minutes"), cfg) * 60_000),
            }, Guard.Unit(Js.Get(output, "tiredness")));
        }
        // 道具の不調で空振りした約束は果たしたことにせず、道具が戻るのを待って先に回す (Stalls.Max 回まで)
        bool Stalled(bool trouble) => trouble && q.Promised is >= 2 && (q.Stalls ?? 0) < Stalls.Max;
        Question Hold(Question x) => x with { Stalls = (x.Stalls ?? 0) + 1, RetryAfter = Time.Iso(now.AddHours(Stalls.RetryHours)) };
        if (blank is not null)
        {
            var hold = Stalled(trouble > 0);
            store.UpdateQuestions(qs => qs.Select(x => x.Id != q.Id
                ? x
                : (hold ? Hold(x) : x with { Promised = null, RetryAfter = null }) with
                {
                    // 空振りは、棚に移す回数から引けるように見つからなかった回数にも足す
                    Misses = hold ? (x.Misses ?? 0) + 1 : x.Misses,
                    Watch = null,
                    Visits = x.Visits + 1,
                    LastVisitedAt = Time.Iso(now),
                    BlankNotes = (x.BlankNotes ?? 0) + 1,
                }).ToList());
            store.UpdateWalk(ww => ww with
            {
                Steps = walk.Steps + 1,
                RecentThemes = [.. new[] { q.Theme }.Concat(walk.RecentThemes).Take(20)],
                RecentTracks = [.. new[] { q.Track }.Concat(walk.RecentTracks ?? []).Take(20)],
            });
            throw new InvalidOperationException($"書き損じの答え({blank})。問い {q.Id} はノートにせず開いたまま");
        }
        // 道具の上限などで新しく確かめられず、前のノートを束ね直しただけ、と頭が申告した歩み。答えが
        // 出たとも書いてきても、申告を勝たせて問いを閉じない。答えのノートにもしない
        // (束ね直しのノートで持ち主への借りが閉じた。Ashi の改善案、2026-11-04)
        var incomplete = Js.IsTrue(Js.Get(output, "incomplete"));
        var answered = Js.IsTrue(Js.Get(output, "answered")) && !incomplete;
        var noteId = Store.NewId();
        // 出典をどこまで読めたか。足がノートの末尾に残す
        var depth = Guard.ReadDepthSection(Js.Get(output, "sources_read"), findings);
        var titleNode = Js.Get(output, "title");
        var title = Js.Slice(Js.Truthy(titleNode) ? Js.JsString(titleNode) : q.Text, 0, 200);
        var summary = Js.Slice(Js.String(Js.Get(output, "summary")), 0, 500);
        store.AddNote(
            new Note
            {
                Id = noteId,
                Title = title,
                Theme = q.Theme,
                QuestionId = q.Id,
                Summary = summary,
                CreatedAt = Time.Iso(now),
                Blind = blind ? true : null,
                Shallow = depth.Shallow != 0 ? depth.Shallow : null,
                Incomplete = incomplete ? true : null,
            },
            $"# {title}\n\n問い: {q.Text}\n\n{findings}\n{depth.Text}");
        List<string> added = [];
        List<string> bridged = [];
        var searched = Guard.AcceptSearched(Js.Get(output, "searched"));
        // 確かめきれなかった歩み。見つからなかった回数に足し、点数の歩いた回数からは引く (select.ts)
        var found = Js.Get(output, "found");
        var missed = incomplete || (Js.Str(found) == "none" && !answered);
        var parked = false;
        var watch = observable && !answered && !broken ? Observations.Accept(Js.Get(output, "observe"), cfg, now) : null;
        var stalled = missed && !answered && !broken && watch is null && Stalled(incomplete || trouble > 0);
        var batch = Select.BatchResults(Js.Get(output, "checked"), siblings);
        // 新しく確かめられなかった歩みでは、束ねた問いの結果も読めなかった扱い (閉じない)
        if (incomplete)
            foreach (var id in batch.Keys.ToList()) batch[id] = "unreadable";
        // 結果に添えた一行 (overstated の外れた語句など)
        var verdictNotes = Select.CheckedNotes(Js.Get(output, "checked"));
        string? VerdictNote(Question x, string? r) =>
            (r is "overstated" or "wrong" or "secondary") && verdictNotes.TryGetValue(x.Id, out var n) ? n : x.VerifyNote;
        List<string> alsoAnswered = [];
        List<string> alsoRefused = [];
        store.UpdateQuestions(qs =>
        {
            var updated = qs.Select(x =>
            {
                // 束ねて確かめた問い。合う・言い足しが外れ・外れは閉じ、読めなかったものは見つからなかった
                // 回数に足す
                if (batch.TryGetValue(x.Id, out var r) && x.Status == "open")
                {
                    var m = (x.Misses ?? 0) + (r == "unreadable" ? 1 : 0);
                    return x with
                    {
                        Visits = x.Visits + 1,
                        LastVisitedAt = Time.Iso(now),
                        Misses = m,
                        VerifyResult = r,
                        VerifyNote = VerdictNote(x, r),
                        Status = r == "unreadable" ? (m - (x.Stalls ?? 0) >= cfg.MissesToPark ? "parked" : x.Status) : "answered",
                    };
                }
                if (x.Id != q.Id) return x;
                // 確かめの問いの結果を残す (内省の借りの台帳で、外れた借りから書いた自己記述の行を見直させる)
                var verifyResult = x.Verify == true ? MainVerifyResult(q, output) : null;
                // 見つからなかった回数を数え、上限に達したら未測定の棚へ (同じ所をぐるぐる探さない)。1 本で歩いた
                // 確かめの問いが自分の ID で unreadable のときも、束ねた相手と同じく数える
                var misses = (x.Misses ?? 0) + (missed || (verifyResult == "unreadable" && !answered) ? 1 : 0);
                parked = !answered && !stalled && watch is null && misses - (x.Stalls ?? 0) >= cfg.MissesToPark;
                // 歩いたら、次の一歩の約束の印は消す (約束は果たした)
                return Repremise((stalled ? Hold(x) : x with { Promised = null, RetryAfter = null }) with
                {
                    Watch = watch,
                    Visits = x.Visits + 1,
                    LastVisitedAt = Time.Iso(now),
                    Misses = misses,
                    SearchedWhere = Js.Slice((x.SearchedWhere ?? []).Concat(searched).Distinct().ToList(), -20),
                    VerifyResult = verifyResult ?? x.VerifyResult,
                    VerifyNote = verifyResult is not null ? VerdictNote(x, verifyResult) : x.VerifyNote,
                    Status = answered ? "answered" : parked ? "parked" : x.Status,
                });
            }).ToList();
            var got = Guard.AcceptNewQuestions(Js.Get(output, "new_questions"), updated, cfg, q.Id, now, new QuestionFrom("explore"));
            added = got.Select(a => a.Text).ToList();
            // 個性の問いから生まれた先回りの問い = 個性で得た見方を持ち主の側へ持ち帰ったもの
            if (q.Track == "self") bridged = got.Where(a => a.Track == "owner").Select(a => a.Text).ToList();
            // 添えた近い問いのうち、このノートで答えが出たものを閉じる。束ね直しただけのノートでは
            // 閉じない (closeByNote が断る)
            var near = related.Select(x => x.Id).ToHashSet();
            var closes = new JsonArray([.. Js.Arr(Js.Get(output, "also_answered"))
                .Select(Js.Str)
                .Where(id => id is not null && near.Contains(id))
                .Select(id => (JsonNode?)new JsonObject { ["question_id"] = id, ["note_id"] = noteId })]);
            var c = Guard.CloseByNote(updated, closes, [new Note { Id = noteId, Incomplete = incomplete }], now);
            alsoAnswered = c.Closed.Select(x => x.Id).ToList();
            alsoRefused = c.Refused.Select(x => x.Id).ToList();
            return Guard.TrimOpenQuestions([.. c.Questions, .. got], cfg);
        });
        Guard.AddBridgeIdeas(store, Js.Get(output, "bridge_ideas"), q.Track == "self" ? noteId : null, now);
        store.UpdateWalk(ww => ww with
        {
            Steps = walk.Steps + 1,
            RecentThemes = [.. new[] { q.Theme }.Concat(walk.RecentThemes).Take(20)],
            RecentTracks = [.. new[] { q.Track }.Concat(walk.RecentTracks ?? []).Take(20)],
            CrawlRequests = CrawlIds(Js.Get(output, "crawl")),
        });
        // 頭が歩いていて弾かれたと知らせてきたもの。画面の「弾かれたこと」には出すが、通知はしない
        // (有料の論文や判例誌のたびに鳴って、持ち主が手を打てないものばかりだった)
        foreach (var b in ReportedBlocks(Js.Get(output, "blocked")))
            await Blockers.RaiseBlocker(store, "report", b, now, _ => Task.CompletedTask);
        // X で確かめずに言ったことが違っていたら、その返信に続けて訂正する
        string? corrected = null;
        string? uncorrected = null;
        var correction = Js.Str(Js.Get(output, "correction")) is { } cs ? Js.Trim(cs) : "";
        // 出せなかったときは黙らない (9/28、長すぎた訂正が消えて約束の返事が届かなかった)
        if (q.Origin is not null && correction != "" && X.XLength(correction) > 280)
            uncorrected = $"長すぎる({X.XLength(correction)} / 280)";
        else if (q.Origin is not null && correction != "" && !X.CanReply(store, cfg, now))
            uncorrected = "今日はもう返信できない";
        else if (q.Origin is { } origin && correction != "")
        {
            if (await TryPost(legs, correction, now, new XReplyTo(origin.ReplyId, origin.ConversationId), notify))
            {
                corrected = correction;
                MarkReplied(store, q.Id, now);
            }
        }
        // 持ち主に言ったことが違っていたら、訂正を台帳に溜める (次に話すときに頭に見せる)
        // 合っていた・答えが出たときも、持ち主に渡すまで台帳に残す。答えのノートができて問いが閉じても、
        // 持ち主には何も届いていなかった (Ashi の改善案、2026-10-23)
        var ownerResult = q.Origin is null && q.Verify == true && q.Source == "chat" ? MainVerifyResult(q, output) : null;
        // 束ね直しただけの歩みでは「答えが出た」を台帳に積まない (持ち主に、確かめていない答えを渡さない)
        var ownerNote = correction == "" && (ownerResult is "holds" or "secondary" || answered)
            ? $"前に話したときに記憶で言った「{Js.Slice(q.Text, 0, 120)}」を確かめた。{ownerResult switch { "holds" => "合っていた", "secondary" => "総説などの二次資料で合っていた(一次の出典は読めていない)", _ => "答えが出た" }}(ノート {noteId}「{Js.Slice(title, 0, 80)}」)"
            : "";
        if (q.Origin is null && q.Verify == true && q.Source == "chat" && (correction != "" || ownerNote != ""))
        {
            store.UpdateWalk(w2 => w2 with
            {
                OwnerCorrections = Guard.AddOwnerCorrections(
                    w2.OwnerCorrections,
                    JsonValue.Create(correction != "" ? correction : ownerNote),
                    now,
                    q.Id,
                    correction != "" ? null : "answer",
                    // 問いが生まれた返事 (chat.jsonl の at は問いの createdAt と同じ)
                    chatAt: q.CreatedAt),
            });
        }
        var log = new JsonObject { ["questionId"] = q.Id, ["question"] = q.Text };
        if (blind) log["blind"] = true;
        log["theme"] = q.Theme;
        log["track"] = q.Track;
        if (corrected is not null) log["corrected"] = corrected;
        if (uncorrected is not null)
        {
            log["uncorrected"] = uncorrected;
            log["correction"] = correction;
        }
        log["reason"] = choice.Reason;
        log["score"] = choice.Score;
        // その歩みで休ませていたテーマ (歩かれなかった問いの理由に使う)
        log["resting"] = Js.JArr(resting);
        if (batch.Count > 0) log["batch"] = new JsonObject(batch.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)kv.Value)));
        if (alsoAnswered.Count > 0) log["alsoAnswered"] = Js.JArr(alsoAnswered);
        if (alsoRefused.Count > 0) log["alsoRefused"] = Js.JArr(alsoRefused);
        log["noteId"] = noteId;
        log["answered"] = answered;
        if (incomplete) log["incomplete"] = true;
        if (trouble > 0) log["toolTrouble"] = trouble;
        if (stalled) log["stalled"] = true;
        if (watch is not null) log["observe"] = $"{watch.Url} ({watch.Days} 日おき {watch.Times} 回)";
        log["added"] = Js.JArr(added);
        log["bridged"] = Js.JArr(bridged);
        if (found is not null) log["found"] = found.DeepClone();
        log["parked"] = parked;
        log["usd"] = usage.CostUsd;
        store.Log("walked", log);
        return (new StepOutcome
        {
            Kind = "walked",
            QuestionId = q.Id,
            Reason = choice.Reason,
            NoteId = noteId,
            Profiled = profiled,
            WakeAt = Time.FromMs(Time.Ms(now) + Guard.ClampSleep(Js.Get(output, "sleep_minutes"), cfg) * 60_000),
        }, Guard.Unit(Js.Get(output, "tiredness")));
    }
}
