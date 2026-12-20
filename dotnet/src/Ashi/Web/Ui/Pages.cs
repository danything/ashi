using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Ashi.Core;
using Ashi.Legs;

namespace Ashi.Web.Ui;

/// <summary>画面の道 (src/routes の +page.server.ts・+server.ts)。描くのは Slices/Pages の Razor</summary>
public static partial class Pages
{
    private static Task<IResult> Done(IResult r) => Task.FromResult(r);

    private static Task<ActionResult> Ok(JsonObject? data = null) => Task.FromResult(ActionResult.Ok(data));

    public static void MapPages(this WebApplication app)
    {
        app.MapPage("/login", (http, _) =>
        {
            var to = Auth.SafeTo(http.Request.Query["to"]);
            if (http.User() is not null) return Done(AuthEndpoints.Status303(to));
            return Done(Slices.Pages.Login.Create(new LoginModel(Chrome.For(http), to, http.Service<Auth>().Configured())));
        });

        app.MapPage("/", Home, new Dictionary<string, PageAction>
        {
            ["wake"] = (http, _) =>
            {
                http.Service<Runtime>().WakeNow();
                return Ok(new JsonObject { ["woke"] = true });
            },
            // 費用を抑えるために止める / 再開する
            ["pause"] = (http, _) =>
            {
                http.Service<Runtime>().SetPaused(true, http.UserName());
                return Ok(new JsonObject { ["paused"] = true });
            },
            ["resume"] = (http, _) =>
            {
                http.Service<Runtime>().SetPaused(false, http.UserName());
                return Ok(new JsonObject { ["resumed"] = true });
            },
        });

        app.MapPage("/chat", (http, _) => Done(Slices.Pages.Chat.Create(ChatLoad(http))));
        app.MapPost("/api/chat", (Func<HttpContext, Task<IResult>>)ApiChat);

        app.MapPage("/notes", (http, _) => Done(Slices.Pages.Notes.Create(NotesLoad(http))));
        app.MapPage("/notes/{id}", (http, _) => Done(Slices.Pages.NotePage.Create(NoteLoad(http))));
        // 日記はノートの画面に並べた
        app.MapRedirectPage("/diary", "/notes");
        app.MapGet("/diary/{day}", (string day) => AuthEndpoints.Status303($"/notes?day={Uri.EscapeDataString(day)}"));

        app.MapPage("/questions", (http, form) => Done(Slices.Pages.Questions.Create(QuestionsLoad(http, form))), new Dictionary<string, PageAction>
        {
            // 未測定の棚から戻す (新しい探し場所を思いついたときなど)。見つからなかった回数も 0 に
            ["reopen"] = (http, form) =>
            {
                var id = Kit.Field(form, "id");
                http.Service<Store>().UpdateQuestions(qs => qs.Select(q => q.Id == id ? q with { Status = "open", Misses = 0 } : q).ToList());
                return Ok();
            },
        });

        app.MapPage("/map", (http, _) =>
        {
            var store = http.Service<Store>();
            var map = Map.BuildThoughtMap(store.Questions(), store.Notes(), store.BridgeIdeas(), Guard.OwnerHandles(store.Config()));
            return Done(Slices.Pages.MapPage.Create(new MapModel(Chrome.For(http), map)));
        });

        MapContext(app);
        MapProposals(app);
        MapSettings(app);
        MapX(app);

    }

    // ---- いま (+page.server.ts) ----

    private static Task<IResult> Home(HttpContext http, JsonObject? form)
    {
        var store = http.Service<Store>();
        var runtime = http.Service<Runtime>();
        var cfg = store.Config();
        var questions = store.Questions();
        var open = questions.Where(q => q.Status == "open").ToList();
        var notes = store.Notes();
        var recent = notes.TakeLast(6).ToList();
        recent.Reverse();
        return Done(Slices.Pages.Home.Create(new HomeModel(
            Chrome.For(http),
            form,
            store.Walk(),
            runtime.IsWalking(),
            runtime.IsPaused(),
            store.Budget(Time.LocalDay(Time.Now())),
            cfg,
            new HomeCounts(open.Count, open.Count(q => q.Track == "owner"), open.Count(q => q.Track == "self"), questions.Count(q => q.Status == "answered"), notes.Count),
            open.Select(q => new ScoredQuestion(q, Select.Score(q))).OrderByDescending(s => s.Score).Take(6).ToList(),
            recent,
            store.RecentLog(12))));
    }

    // ---- 話す (chat/+page.server.ts・api/chat/+server.ts) ----

    /// <summary>画面に出す前回までの対話の数</summary>
    private const int Past = 30;

    private static ChatModel ChatLoad(HttpContext http)
    {
        var store = http.Service<Store>();
        var past = store.RecentChats(Past);
        past.Reverse();
        return new ChatModel(
            Chrome.For(http),
            past.Select(c => new ChatPast(c.At, c.Question, c.Reply, Markdown.Md(c.Reply), c.Added ?? [])).ToList(),
            Chat.ChatInFlight(http.UserName()),
            Guard.UnsaidFixes(store.Walk().OwnerCorrections));
    }

    public static JsonObject UnsaidNode((int Count, string? Oldest) u)
    {
        var o = new JsonObject { ["count"] = u.Count };
        if (u.Oldest is not null) o["oldest"] = u.Oldest;
        return o;
    }

    private static async Task<IResult> ApiChat(HttpContext http)
    {
        JsonObject? body;
        try { body = await JsonNode.ParseAsync(http.Request.Body) as JsonObject; }
        catch (JsonException) { body = null; }
        if (body?["message"] is not JsonValue mv || mv.GetValueKind() != JsonValueKind.String)
            return Kit.JsonText(new JsonObject { ["message"] = "message が要る" }, 400);
        var history = body["history"] is JsonArray arr
            ? arr.OfType<JsonObject>().Select(t => new Turn(t.Str("role"), t.Str("text"))).ToList()
            : [];
        var store = http.Service<Store>();
        var runtime = http.Service<Runtime>();
        try
        {
            var r = await Chat.Talk(new ChatContext { Store = store, Head = runtime.GetHead(), Tools = runtime.GetTools() }, http.UserName(), history, mv.GetValue<string>());
            return Kit.JsonText(new JsonObject
            {
                ["reply"] = r.Reply,
                ["html"] = Markdown.Md(r.Reply),
                ["added"] = new JsonArray([.. r.Added.Select(a => (JsonNode?)a)]),
                ["usd"] = r.Usd,
                // この返事で伝えた分を引いた、まだ伝えていない訂正の数
                ["unsaid"] = UnsaidNode(Guard.UnsaidFixes(store.Walk().OwnerCorrections)),
            });
        }
        catch (ChatRefusedException e)
        {
            return Kit.JsonText(new JsonObject { ["message"] = e.Message }, 429);
        }
        catch (Exception e)
        {
            Console.Error.WriteLine(e);
            return Kit.JsonText(new JsonObject { ["message"] = $"頭が答えられなかった: {e.Message}" }, 502);
        }
    }

    // ---- ノート (notes/+page.server.ts・notes/[id]) ----

    /// <summary>ノートと日記を並べる (歩いて分かったことと、その日の振り返りを見比べられるように)</summary>
    private static NotesModel NotesLoad(HttpContext http)
    {
        var store = http.Service<Store>();
        var q = (http.Request.Query["q"].FirstOrDefault() ?? "").Trim().ToLowerInvariant();
        var questions = new Dictionary<string, Question>();
        foreach (var x in store.Questions()) questions[x.Id] = x;
        var notes = store.Notes()
            .Where(n => q == "" || new[] { n.Title, n.Summary, n.Theme }.Any(s => s.ToLowerInvariant().Contains(q, StringComparison.Ordinal)))
            .ToList();
        notes.Reverse();
        return new NotesModel(
            Chrome.For(http),
            notes.Select(n => new NoteRow(n, questions.GetValueOrDefault(n.QuestionId)?.Track ?? "self")).ToList(),
            q,
            Views.Diary(store, http.Request.Query["day"].FirstOrDefault()));
    }

    private static NoteModel NoteLoad(HttpContext http)
    {
        var store = http.Service<Store>();
        var id = http.Request.RouteValues["id"] as string ?? "";
        var note = store.Notes().FirstOrDefault(n => n.Id == id);
        var body = note is null ? null : store.NoteBody(note.Id);
        if (note is null || body is null) throw new HttpError(404, "ノートが無い");
        var question = store.Questions().FirstOrDefault(q => q.Id == note.QuestionId);
        return new NoteModel(Chrome.For(http), note, question, Markdown.Md(body));
    }

    // ---- 問い (questions/+page.server.ts) ----

    private static QuestionsModel QuestionsLoad(HttpContext http, JsonObject? form)
    {
        var store = http.Service<Store>();
        var all = store.Questions();
        var handles = Guard.OwnerHandles(store.Config());
        var pull = Guard.OwnerPull(all, handles);
        var landing = Guard.StrangerLanding(all, Guard.OwnerHandles(store.Config()));
        var byId = new Dictionary<string, Question>();
        foreach (var q in all) byId[q.Id] = q;
        var qs = all.Select(q =>
        {
            var parent = q.ParentId is { Length: > 0 } pid ? byId.GetValueOrDefault(pid) : null;
            // 個性の問いから生まれた先回りの問い (橋渡し)。どこから来たかを見せる
            var bridgedFrom = q.Track == "owner" && parent?.Track == "self" ? parent.Text : null;
            return new ScoredQuestion(q, Select.Score(q), bridgedFrom);
        }).ToList();
        return new QuestionsModel(
            Chrome.For(http),
            form,
            qs.Where(s => s.Q.Status == "open").OrderByDescending(s => s.Score).ToList(),
            pull,
            landing,
            qs.Where(s => s.Q.Status == "parked").ToList(),
            qs.Where(s => s.Q.Status is "answered" or "dropped")
                .OrderByDescending(s => s.Q.LastVisitedAt ?? s.Q.CreatedAt, StringComparer.Ordinal)
                .Take(100)
                .ToList());
    }

    // ---- 頭の中 (context/+page.server.ts) と持ち主の地図の送り先 (owner/+page.server.ts) ----

    private const int MaxBody = 100_000;

    /// <summary>頭が毎回受け取っているもの。コア原則・自己記述・持ち主の地図と、それを束ねた system</summary>
    private static Task<IResult> Context(HttpContext http, JsonObject? form)
    {
        var store = http.Service<Store>();
        var runtime = http.Service<Runtime>();
        var core = store.Core();
        var walk = store.Walk();
        var bridges = store.BridgeIdeas();
        bridges.Reverse();
        return Done(Slices.Pages.Context.Create(new ContextModel(
            Chrome.For(http),
            form,
            Markdown.Md(core),
            Store.HashText(core) == walk.CoreHash,
            Markdown.Md(store.Self()),
            Prompts.System(core, store.Self(), store.Owner()),
            Pretty2(Json.Node(store.Config(), StateJson.Default.Config)),
            walk.Intentions ?? [],
            // 渡した印の付いたものは出さない (次の内省で一度見せてから落とす)
            (walk.OwnerCorrections ?? []).Where(c => string.IsNullOrEmpty(c.DeliveredAt)).ToList(),
            bridges,
            store.Config().Stranger,
            store.RecentDialogues(5),
            runtime.IsStepping(),
            Views.Owner(store),
            new ContextCounts(store.Questions().Count, store.Notes().Count, walk.Steps))));
    }

    private static readonly JsonSerializerOptions TwoSpaces = new()
    {
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true,
        IndentSize = 2,
    };

    /// <summary>JSON.stringify(v, null, 2)</summary>
    public static string Pretty2(JsonNode? node) => node?.ToJsonString(TwoSpaces) ?? "null";

    private static void MapContext(WebApplication app)
    {
        app.MapPage("/context", Context, new Dictionary<string, PageAction>
        {
            // 学びを白紙に戻す。打ち間違いで押さないよう「リセット」と打たせる
            ["reset"] = (http, form) =>
            {
                if (Kit.Field(form, "confirm").Trim() != "リセット")
                    return Task.FromResult(ActionResult.Fail(400, new JsonObject { ["resetMessage"] = "確かめの欄に「リセット」と入れてください" }));
                var r = http.Service<Runtime>().ResetLearning();
                if (!r.Ok) return Task.FromResult(ActionResult.Fail(409, new JsonObject { ["resetMessage"] = r.Message }));
                return Ok(new JsonObject { ["archive"] = r.Message });
            },
            // 並んでいる訂正を、持ち主が読んだ。渡した印を付ける (印を付けるのは画面に出ていた ID だけ)
            ["read"] = (http, form) =>
            {
                var store = http.Service<Store>();
                var ids = new JsonArray([.. (form.TryGetValue("id", out var v) ? v : default).Select(x => (JsonNode?)(x ?? ""))]);
                var w = store.Walk();
                var told = Guard.MarkDelivered(w.OwnerCorrections, ids, Time.Now(), "read");
                if (told.Delivered.Count > 0)
                {
                    store.SaveWalk(w with { OwnerCorrections = told.Ledger });
                    store.Log("corrections-read", new JsonObject { ["delivered"] = new JsonArray([.. told.Delivered.Select(d => (JsonNode?)d)]) });
                }
                return Ok(new JsonObject { ["read"] = told.Delivered.Count });
            },
        });

        // 持ち主の地図は「頭の中」の画面に、自分と並べた。ここに残すのはフォームの送り先 (actions) だけ
        app.MapRedirectPage("/owner", "/context", new Dictionary<string, PageAction>
        {
            // 持ち主の書いたものを貼り付けて渡す
            ["paste"] = (http, form) =>
            {
                var title = Fmt.Slice(Kit.Field(form, "title").Trim(), 0, 200) is { Length: > 0 } t ? t : "無題";
                var body = Kit.Field(form, "body").Trim();
                if (body == "") return Task.FromResult(ActionResult.Fail(400, new JsonObject { ["message"] = "本文が空です" }));
                if (body.Length > MaxBody)
                    return Task.FromResult(ActionResult.Fail(400, new JsonObject { ["message"] = $"長すぎます({Fmt.Grouped(MaxBody)} 文字まで)" }));
                http.Service<Store>().AddSource(new Source { Id = Store.NewId(), Title = title, Kind = "paste", CreatedAt = Time.Iso(Time.Now()) }, body);
                return Ok(new JsonObject { ["added"] = title });
            },
            // 持ち主の書いたページ (ブログなど) を読み込んで渡す。読むのは頭の道具と同じ fetch_url
            ["url"] = async (http, form) =>
            {
                var store = http.Service<Store>();
                var url = Kit.Field(form, "url").Trim();
                try
                {
                    using var input = JsonDocument.Parse(new JsonObject { ["url"] = url }.ToJsonString());
                    var text = await Tools.FetchUrlTool(store.Config()).Run(input.RootElement.Clone(), http.RequestAborted);
                    var title = Kit.Field(form, "title").Trim() is { Length: > 0 } t ? t : url;
                    store.AddSource(new Source { Id = Store.NewId(), Title = title, Kind = "url", Url = url, CreatedAt = Time.Iso(Time.Now()) }, text);
                    return ActionResult.Ok(new JsonObject { ["added"] = title });
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    return ActionResult.Fail(400, new JsonObject { ["message"] = e.Message });
                }
            },
            ["remove"] = (http, form) =>
            {
                http.Service<Store>().RemoveSource(Kit.Field(form, "id"));
                return Ok();
            },
            // 頭の判断を待たず、次の 1 歩で足跡を全部読みに行かせる (間隔の下限は守る)
            ["crawl"] = (http, _) =>
            {
                var store = http.Service<Store>();
                store.SaveWalk(store.Walk() with { CrawlRequests = store.Config().Feeds.Select(f => f.Id).ToList() });
                http.Service<Runtime>().WakeNow();
                return Ok(new JsonObject { ["crawl"] = true });
            },
            // 材料が増えていなくても、次の 1 歩で地図を書き直させる
            ["reprofile"] = (http, _) =>
            {
                var store = http.Service<Store>();
                store.SaveWalk(store.Walk() with { LastProfileStep = 0, ProfiledMaterials = -1 });
                http.Service<Runtime>().WakeNow();
                return Ok(new JsonObject { ["reprofile"] = true });
            },
        }, Context);
    }

    // ---- 直すこと (proposals/+page.server.ts) と弾かれたことの送り先 (blocked/+page.server.ts) ----

    /// <summary>
    /// GitHub の新しい issue の画面を、題と本文を入れた状態で開く URL。
    /// **issue を作るのは持ち主** (Ashi は外に書き込まない。鍵も要らない)
    /// </summary>
    private static string NewIssueUrl(Proposal p)
    {
        var repo = Environment.GetEnvironmentVariable("ASHI_REPO") is { Length: > 0 } r ? r : "danything/ashi";
        var body = $"## 困ったこと\n\n{p.Why}\n\n## こうすればよさそう\n\n{p.Idea}\n\n---\nAshi の内省から({p.Count} 回出た)";
        return $"https://github.com/{repo}/issues/new?{Auth.FormEncode([("title", p.Title), ("body", body), ("labels", "ashi-proposal")])}";
    }

    private static void SetStatus(Store store, string id, string status, string? issueUrl = null) =>
        store.SaveProposals(store.Proposals().Select(p => p.Id == id ? p with { Status = status, IssueUrl = issueUrl ?? p.IssueUrl } : p).ToList());

    private static void MapProposals(WebApplication app)
    {
        app.MapPage("/proposals", (http, form) =>
        {
            var store = http.Service<Store>();
            var all = store.Proposals()
                .OrderByDescending(p => p.Count)
                .ThenByDescending(p => p.LastAt, StringComparer.Ordinal)
                .Select(p => new ProposalRow(p, Markdown.Md(p.Why), Markdown.Md(p.Idea), NewIssueUrl(p)))
                .ToList();
            return Done(Slices.Pages.Proposals.Create(new ProposalsModel(
                Chrome.For(http),
                form,
                all.Where(p => p.P.Status == "open").ToList(),
                all.Where(p => p.P.Status != "open").Take(50).ToList(),
                // 弾かれたことを並べる (どちらも「Ashi が進めなかったこと」なので見比べて直す)
                Views.Blocked(store))));
        }, new Dictionary<string, PageAction>
        {
            ["filed"] = (http, form) =>
            {
                var url = Kit.Field(form, "issueUrl").Trim();
                SetStatus(http.Service<Store>(), Kit.Field(form, "id"), "filed", url.StartsWith("https://github.com/", StringComparison.Ordinal) ? url : null);
                return Ok();
            },
            ["done"] = (http, form) =>
            {
                SetStatus(http.Service<Store>(), Kit.Field(form, "id"), "done");
                return Ok();
            },
            ["dismiss"] = (http, form) =>
            {
                SetStatus(http.Service<Store>(), Kit.Field(form, "id"), "dismissed");
                return Ok();
            },
            ["reopen"] = (http, form) =>
            {
                SetStatus(http.Service<Store>(), Kit.Field(form, "id"), "open");
                return Ok();
            },
        });

        // 弾かれたことは「直すこと」の画面に、改善案と並べた。ここに残すのはフォームの送り先 (actions) だけ
        app.MapRedirectPage("/blocked", "/proposals", new Dictionary<string, PageAction>
        {
            // 権限を足した・気にしない。同じことがまた起きたら、また知らせる
            ["resolve"] = (http, form) =>
            {
                var store = http.Service<Store>();
                var key = Kit.Field(form, "key");
                var all = store.Blockers();
                if (all.TryGetValue(key, out var b) && Blockers.IsOpen(b))
                {
                    all[key] = b with { ResolvedAt = Time.Iso(Time.Now()) };
                    store.SaveBlockers(all);
                }
                return Ok();
            },
        });
    }

    // ---- 設定 (settings/+page.server.ts) ----

    private sealed class SettingsForm(IFormCollection form) : ConfigRules.IForm
    {
        public string? Get(string name) => form.TryGetValue(name, out var v) && v.Count > 0 ? v[0] : null;

        public IReadOnlyList<string> GetAll(string name) => form.TryGetValue(name, out var v) ? [.. v.Select(x => x ?? "")] : [];

        public bool Has(string name) => form.ContainsKey(name);
    }

    private static readonly string[] SecretNames = ["ANTHROPIC_API_KEY", "CLAUDE_CODE_OAUTH_TOKEN", "X_BEARER_TOKEN", "GITHUB_TOKEN", "FORGEJO_TOKEN"];

    private static Task<IResult> Settings(HttpContext http, JsonObject? form)
    {
        var store = http.Service<Store>();
        var cfg = store.Config();
        var b = store.Budget(Time.LocalDay(Time.Now()));
        var history = store.BudgetHistory().TakeLast(7).ToList();
        history.Reverse();
        var phrases = Style.PhraseLedger(store);
        var owner = store.Sources().TakeLast(30)
            .Select(s => Fmt.Slice(store.SourceBody(s.Id) ?? "", 0, 8000))
            .Where(t => t.Length > 200)
            .ToList();
        return Done(Slices.Pages.Settings.Create(new SettingsModel(
            Chrome.For(http),
            form,
            cfg,
            Pretty2(Json.Node(cfg, StateJson.Default.Config)),
            [.. ConfigRules.Models],
            ConfigRules.FeedKinds,
            // 置き場所の環境変数 (秘密は名前だけ。設定はここには無い)
            SecretNames.Select(k => (k, !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(k)))).ToList(),
            new[] { "ASHI_CONFIG", "ASHI_FEEDS" }.Where(k => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(k))).ToList(),
            new SettingsToday(b.Steps ?? 0, b.InputTokens, b.OutputTokens),
            history,
            phrases,
            // 話し方を直す前と後で、返事 1 通あたりの癖の数を比べる
            Style.OpeningsAndClosings(store.RecentChats(200)),
            // 持ち主の文章 (渡された材料・ブログ) を基準線に
            Style.StyleComparison(store.RecentChats(2000), Style.PhraseLedger(store).Select(p => p.Text).ToList(), owner))));
    }

    [GeneratedRegex(@"\r?\n")]
    private static partial Regex Lines();

    [GeneratedRegex(@"\s*/\s*")]
    private static partial Regex Slash();

    private static void MapSettings(WebApplication app) =>
        app.MapPage("/settings", Settings, new Dictionary<string, PageAction>
        {
            // 冒頭と締めの文を見て、すり抜けた言い回しを 1 つ足す
            ["addPhrase"] = (http, form) =>
            {
                var store = http.Service<Store>();
                var raw = new JsonArray(new JsonObject { ["text"] = Kit.Field(form, "text").Trim(), ["kind"] = Kit.Field(form, "kind") });
                var added = Style.AddPhrases(store, raw, "edit", Time.Now());
                if (added.Count > 0)
                    store.Log("phrases", new JsonObject { ["by"] = http.UserName(), ["added"] = new JsonArray([.. added.Select(a => (JsonNode?)a)]) });
                return Ok(new JsonObject { ["phraseAdded"] = added.FirstOrDefault() ?? "" });
            },
            // 言い回しの台帳を 1 行 1 つで書き直す。前からある行は、いつ・誰が足したかを残す
            ["savePhrases"] = (http, form) =>
            {
                var store = http.Service<Store>();
                var text = Kit.Field(form, "phrases");
                var prev = new Dictionary<string, PhraseEntry>();
                foreach (var p in Style.PhraseLedger(store)) prev[p.Text] = p;
                var now = Time.Iso(Time.Now());
                var seen = new HashSet<string>();
                var entries = new List<PhraseEntry>();
                // 1 行に 1 つ。「語句 / 訳調」「語句 / 口ぐせ」で札を付けられる
                foreach (var line in Lines().Split(text))
                {
                    var parts = Slash().Split(line);
                    var t = Fmt.Slice(parts[0].Trim(), 0, 40);
                    var tail = parts.Length > 1 ? parts[1].Trim() : null;
                    if (t.Length < 2 || !seen.Add(t)) continue;
                    var kind = tail is "訳調" or "口ぐせ" ? tail : null;
                    var baseEntry = prev.GetValueOrDefault(t) ?? new PhraseEntry { Text = t, From = "edit", At = now };
                    entries.Add(baseEntry with { Kind = kind });
                }
                var lines = entries.Take(100).ToList();
                store.SavePhrases(lines);
                store.Log("phrases", new JsonObject { ["by"] = http.UserName(), ["count"] = lines.Count });
                return Ok(new JsonObject { ["phrasesSaved"] = true });
            },
            ["save"] = (http, form) =>
            {
                var store = http.Service<Store>();
                http.Service<Runtime>().SaveConfig(ConfigRules.ApplySettingsForm(store.Config(), new SettingsForm(form)), http.UserName());
                return Ok(new JsonObject { ["saved"] = true });
            },
            // 全項目を JSON で書く (画面に欄の無い項目も変えられる)
            ["saveJson"] = (http, form) =>
            {
                var text = Kit.Field(form, "json");
                JsonNode? raw;
                try
                {
                    raw = JsonNode.Parse(text);
                }
                catch (JsonException e)
                {
                    return Task.FromResult(ActionResult.Fail(400, new JsonObject { ["jsonError"] = $"JSON として読めない: {e.Message}", ["json"] = text }));
                }
                if (raw is not JsonObject)
                    return Task.FromResult(ActionResult.Fail(400, new JsonObject { ["jsonError"] = "オブジェクトで書く", ["json"] = text }));
                http.Service<Runtime>().SaveConfig(ConfigRules.Normalize(raw), http.UserName());
                return Ok(new JsonObject { ["saved"] = true });
            },
        });

    // ---- X (x/+page.server.ts・x/login・x/callback) ----

    private const string XLoginCookie = "ashi_x_login";

    private static Task<IResult> XPage(HttpContext http, JsonObject? form)
    {
        var store = http.Service<Store>();
        var cfg = store.Config();
        var a = store.XAccount();
        var b = store.Budget(Time.LocalDay(Time.Now()));
        XCleanupView? cleanup = null;
        if (store.XCleanup() is { } c)
        {
            // 残りを 15 分に 50 件で割った目安
            var etaMs = Math.Ceiling(c.Remaining.Count / (double)XCleanupLeg.CleanupBatch) * XCleanupLeg.CleanupEveryMs;
            cleanup = new XCleanupView(c.Total, c.Deleted, c.Remaining.Count, c.Failed.Count, c.LastRunAt, c.LastError,
                c.Remaining.Count > 0 ? Time.Iso(Time.Now().AddMilliseconds(etaMs)) : null);
        }
        return Done(Slices.Pages.XPage.Create(new XModel(
            Chrome.For(http),
            form,
            X.XConfigured(),
            cfg.X.Enabled,
            // トークンは画面に出さない
            a is null ? null : new XAccountView(a.Username, a.ConnectedAt, a.LastMentionsAt),
            cfg.X,
            new XToday(b.XUsd ?? 0, b.XPosts ?? 0, b.XReplies ?? 0),
            X.WriteUsd,
            cleanup,
            store.Conversations()
                .OrderByDescending(x => x.LastAt, StringComparer.Ordinal)
                .Take(20)
                // リンクだけの無関係な返信は、消さずに印を付けて畳んで見せる
                .Select(x => new XConversationView(x, x.Messages.Select(m => new XMessageView(m, !m.ByAshi && X.LooksUnrelated(m.Text))).ToList()))
                .ToList())));
    }

    private static Task<ActionResult> Fail(int status, string key, string message) =>
        Task.FromResult(ActionResult.Fail(status, new JsonObject { [key] = message }));

    private static void MapX(WebApplication app)
    {
        app.MapPage("/x", XPage, new Dictionary<string, PageAction>
        {
            // X のアーカイブの tweets.js を受け取り、Ashi をつなぐ前の投稿を消し始める
            ["cleanup"] = async (http, form) =>
            {
                var store = http.Service<Store>();
                var account = store.XAccount();
                if (account is null) return await Fail(400, "cleanupMessage", "先に Ashi のアカウントをつないでください");
                var file = form.Files.GetFile("archive");
                if (file is null || file.Length == 0) return await Fail(400, "cleanupMessage", "tweets.js を選んでください");
                try
                {
                    using var reader = new StreamReader(file.OpenReadStream());
                    var ids = XCleanupLeg.ParseArchive(await reader.ReadToEndAsync(http.RequestAborted), Time.Parse(account.ConnectedAt) ?? default, XCleanupLeg.AshiPostIds(store));
                    if (ids.Count == 0) return await Fail(400, "cleanupMessage", "消す投稿が見つかりませんでした");
                    XCleanupLeg.StartCleanup(store, ids, Time.Now());
                    http.Service<Runtime>().KickCleanup();
                    return ActionResult.Ok(new JsonObject { ["cleanupStarted"] = ids.Count });
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    return await Fail(400, "cleanupMessage", e.Message);
                }
            },
            // 消せなかった投稿を、もう一度消しにいく
            ["cleanupRetry"] = (http, _) =>
            {
                XCleanupLeg.RetryFailed(http.Service<Store>());
                http.Service<Runtime>().KickCleanup();
                return Ok();
            },
            ["cleanupStop"] = (http, _) =>
            {
                var store = http.Service<Store>();
                store.SaveXCleanup(null);
                store.Log("x-cleanup-stopped");
                return Ok();
            },
            // 内省を待たずに、いま 1 件投稿させる (初めてなら自己紹介)
            ["postNow"] = async (http, _) =>
            {
                try
                {
                    var r = await PostNow.Run(new PostNowContext { Store = http.Service<Store>(), Head = http.Service<Runtime>().GetHead() });
                    return ActionResult.Ok(new JsonObject { ["posted"] = r.Text, ["id"] = r.Id });
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    return ActionResult.Fail(e is PostRefusedException ? 409 : 502, new JsonObject { ["message"] = e.Message });
                }
            },
            ["disconnect"] = (http, _) =>
            {
                var store = http.Service<Store>();
                store.SaveXAccount(null);
                store.Log("x-disconnected");
                return Ok();
            },
        });

        // Ashi の X アカウント (bot) をつなぐ。持ち主がログインした状態で、X には bot のアカウントで入る
        app.MapGet("/x/login", (HttpContext http) =>
        {
            if (!X.XConfigured()) throw new HttpError(503, "X のアプリ(X_CLIENT_ID・X_CLIENT_SECRET)が設定されていません");
            var (url, pending) = X.XAuthorizeUrl($"{AuthEndpoints.Origin(http)}/x/callback");
            var auth = http.Service<Auth>();
            http.Response.Cookies.Append(XLoginCookie, auth.Seal(new JsonObject { ["state"] = pending.State, ["verifier"] = pending.Verifier }), new CookieOptions
            {
                Path = "/x",
                HttpOnly = true,
                SameSite = SameSiteMode.Lax,
                Secure = AuthEndpoints.IsHttps(http),
                MaxAge = TimeSpan.FromSeconds(600),
            });
            return AuthEndpoints.Status303(url);
        });

        app.MapGet("/x/callback", async (HttpContext http) =>
        {
            var sealedValue = http.Service<Auth>().Unseal(http.Request.Cookies[XLoginCookie]);
            var pending = sealedValue is null || sealedValue.Str("state") == "" ? null : new XPending(sealedValue.Str("state"), sealedValue.Str("verifier"));
            http.Response.Cookies.Delete(XLoginCookie, AuthEndpoints.Deleted(http, "/x"));
            var (code, verified) = XCallbackOf(http.Request.Query, pending);
            var store = http.Service<Store>();
            var account = await X.XFinishLogin(store, code, $"{AuthEndpoints.Origin(http)}/x/callback", verified, Time.Now());
            store.Log("x-connected", new JsonObject { ["username"] = account.Username });
            return AuthEndpoints.Status303("/x");
        });
    }

    /// <summary>X の戻りの問い合わせを確かめ、認可コードと、state の合ったログインの途中の値を返す (合わなければ 400)</summary>
    private static (string Code, XPending Pending) XCallbackOf(IQueryCollection q, XPending? pending)
    {
        if (!string.IsNullOrEmpty(q["error"])) throw new HttpError(400, $"X での許可が中断されました: {q["error"]}");
        var code = q["code"].ToString();
        if (code.Length == 0) throw new HttpError(400, "認可コードがありません");
        if (pending is null || !AuthEndpoints.SameState(q["state"].ToString(), pending.State))
            throw new HttpError(400, "state が一致しません。もう一度つないでください");
        return (code, pending);
    }
}
