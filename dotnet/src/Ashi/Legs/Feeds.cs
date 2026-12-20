using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Ashi.Core;

namespace Ashi.Legs;

public sealed record FeedItem
{
    /// <summary>重ねて取り込まないための鍵 (記事の URL・イベントの id など)</summary>
    public string Key { get; set; } = "";
    public string Title { get; set; } = "";
    public string? Url { get; set; }
    public string Body { get; set; } = "";
    public string? At { get; set; }

    public bool Equals(FeedItem? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

/// <summary>crawlRequested の 1 件 ({ id, added, error? })</summary>
public sealed record CrawlResult(string Id, int Added, string? Error = null)
{
    public bool Equals(CrawlResult? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => RuntimeHelpers.GetHashCode(this);
}

/// <summary>
/// 持ち主の足跡 (ブログ・GitHub・X) を読みに行く (legs/feeds.ts)。どれを・いつ読むかは頭が決め (歩みの答えの crawl)、
/// 足は ashi.json に人が書いた先だけを、間隔の下限を守って GET で読む。読んだものは持ち主の材料 (sources) になる。
/// </summary>
public static partial class Feeds
{
    private const int SeenMax = 1000;
    /// <summary>1 回で取り込む数の上限 (初回に何百件も材料にしない)</summary>
    private const int ItemsMax = 20;

    // ---- 読む

    [GeneratedRegex(@"<!\[CDATA\[([\s\S]*?)\]\]>")]
    private static partial Regex Cdata();

    private static string UnCdata(string s) => Cdata().Replace(s, "$1");

    private static readonly ConcurrentDictionary<string, Regex> TagPatterns = new();

    private static string? Tag(string xml, string name)
    {
        var re = TagPatterns.GetOrAdd(name, n => new Regex(
            $"<{n}(?:[{WebJs.S}][^>]*)?>([\\s\\S]*?)</{n}>",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant));
        var m = re.Match(xml);
        return m.Success && m.Groups[1].Value != "" ? WebJs.Trim(UnCdata(m.Groups[1].Value)) : null;
    }

    [GeneratedRegex(@"<(item|entry)[" + WebJs.S + @">][\s\S]*?</\1>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Blocks();

    [GeneratedRegex("<link[^>]*href=\"([^\"]+)\"", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LinkHref();

    /// <summary>RSS 2.0 と Atom の記事。雑でよい (読むのは頭)</summary>
    public static List<FeedItem> ParseFeed(string xml) =>
        Blocks().Matches(xml).Select(bm =>
        {
            var b = bm.Value;
            var hm = LinkHref().Match(b);
            var href = hm.Success ? hm.Groups[1].Value : null;
            var url = href ?? Tag(b, "link");
            var body = Tag(b, "content:encoded") ?? Tag(b, "content") ?? Tag(b, "description") ?? Tag(b, "summary") ?? "";
            var title = Tools.HtmlToText(Tag(b, "title") ?? "無題");
            return new FeedItem
            {
                Key = Tag(b, "guid") ?? Tag(b, "id") ?? url ?? title,
                Title = title,
                Url = url,
                Body = WebJs.Slice(Tools.HtmlToText(body), 0, 8000),
                At = Tag(b, "pubDate") ?? Tag(b, "updated") ?? Tag(b, "published"),
            };
        }).ToList();

    private static string FirstLine(string s) => s.Split('\n')[0];

    /// <summary>GitHub の公開イベントを 1 行ずつの文に。スターも興味の手がかりになる</summary>
    public static string? DescribeGithubEvent(JsonNode e)
    {
        var r = WebJs.Tpl(WebJs.Get(e["repo"] ?? throw new InvalidOperationException("Cannot read properties of undefined (reading 'name')"), "name"), missing: true);
        var p = e["payload"];
        string Opt(JsonNode? n) => WebJs.Tpl(n, missing: true);
        string Body(JsonNode? n) => WebJs.Has(n) ? WebJs.Tpl(n) : "";
        switch (WebJs.Str(e["type"]))
        {
            case "PushEvent":
                var commits = WebJs.Get(p, "commits") as JsonArray ?? [];
                return $"{r} に push: {string.Join(" / ", commits.Select(c => FirstLine(WebJs.Tpl(WebJs.Get(c, "message"), missing: true))))}";
            case "PullRequestEvent":
                return $"{r} の PR を {Opt(WebJs.Get(p, "action"))}: {Opt(WebJs.Get(WebJs.Get(p, "pull_request"), "title"))}\n{WebJs.Slice(Body(WebJs.Get(WebJs.Get(p, "pull_request"), "body")), 0, 1500)}";
            case "IssuesEvent":
                return $"{r} の issue を {Opt(WebJs.Get(p, "action"))}: {Opt(WebJs.Get(WebJs.Get(p, "issue"), "title"))}\n{WebJs.Slice(Body(WebJs.Get(WebJs.Get(p, "issue"), "body")), 0, 1500)}";
            case "IssueCommentEvent":
                return $"{r} の「{Opt(WebJs.Get(WebJs.Get(p, "issue"), "title"))}」にコメント: {WebJs.Slice(Body(WebJs.Get(WebJs.Get(p, "comment"), "body")), 0, 1000)}";
            case "WatchEvent":
                return $"{r} にスターを付けた";
            case "ForkEvent":
                return $"{r} を fork した";
            case "CreateEvent":
                return WebJs.Str(WebJs.Get(p, "ref_type")) == "repository" ? $"{r} を作った" : null;
            case "ReleaseEvent":
                var rel = WebJs.Get(p, "release");
                var name = WebJs.Get(rel, "name");
                return $"{r} を {Opt(WebJs.Truthy(name) ? name : WebJs.Get(rel, "tag_name"))} としてリリース";
            default:
                return null;
        }
    }

    /// <summary>Forgejo の動きを 1 行ずつの文に。content は種類ごとに形が違う (push は JSON、issue は "番号|題")</summary>
    public static string? DescribeForgejoActivity(JsonNode a)
    {
        var r = WebJs.Has(WebJs.Get(WebJs.Get(a, "repo"), "full_name")) ? WebJs.Tpl(WebJs.Get(WebJs.Get(a, "repo"), "full_name")) : "?";
        var content = WebJs.Str(a["content"]);
        string After(string? s)
        {
            s ??= "";
            return s[(s.IndexOf('|', StringComparison.Ordinal) + 1)..];
        }
        switch (WebJs.Str(a["op_type"]))
        {
            case "commit_repo":
                var c = Json.TryParse(content ?? "{}");
                if (c is null) return null;
                var msgs = (WebJs.Get(c, "Commits") as JsonArray ?? [])
                    .Select(x => FirstLine(WebJs.Str(WebJs.Get(x, "Message")) ?? ""))
                    .Where(m => m != "")
                    .ToList();
                return msgs.Count > 0 ? $"{r} に push: {string.Join(" / ", msgs)}" : null;
            case "create_pull_request":
                return $"{r} に PR: {After(content)}";
            case "merge_pull_request":
                return $"{r} の PR をマージ: {After(content)}";
            case "create_issue":
                return $"{r} に issue: {After(content)}";
            case "comment_issue":
            case "comment_pull":
                var body = WebJs.Get(WebJs.Get(a, "comment"), "body");
                return $"{r} にコメント: {WebJs.Slice(WebJs.Has(body) ? WebJs.Tpl(body) : After(content), 0, 1000)}";
            case "create_repo":
                return $"{r} を作った";
            case "star_repo":
                return $"{r} にスターを付けた";
            case "publish_release":
                var refName = WebJs.Get(a, "ref_name");
                return $"{r} をリリース: {(WebJs.Has(refName) ? WebJs.Tpl(refName) : "")}";
            default:
                return null;
        }
    }

    /// <summary>GitHub のイベント API を読む上限</summary>
    private const int GithubMaxBytes = 5_000_000;

    private static JsonArray ParseArray(string body) =>
        JsonNode.Parse(body) as JsonArray ?? throw new InvalidOperationException("JSON の配列ではない");

    public static async Task<List<FeedItem>> CrawlFeed(Feed feed, Config cfg, GetDeps? deps = null, Func<string, string?>? env = null, CancellationToken ct = default)
    {
        env ??= Environment.GetEnvironmentVariable;
        switch (feed.Kind)
        {
            case "rss":
                {
                    var r = await Tools.SafeGet(feed.Target, cfg, deps, ct: ct);
                    if (r.Status != 200) throw new InvalidOperationException($"{r.Status} {WebJs.Href(r.Url)}");
                    return ParseFeed(r.Body);
                }
            case "github":
                {
                    var headers = new Dictionary<string, string> { ["accept"] = "application/vnd.github+json" };
                    if (env("GITHUB_TOKEN") is { Length: > 0 } gh) headers["authorization"] = $"Bearer {gh}";
                    // イベント 100 件は、push や PR の本文で 20 万バイト (fetch.maxBytes) を超えることがあり、
                    // 途中で切れて JSON が読めなかった (2026-10-02)。API の応答なので、上限を広げて読む
                    var maxBytes = Math.Max(cfg.Fetch.MaxBytes, GithubMaxBytes);
                    var r = await Tools.SafeGet(
                        $"https://api.github.com/users/{WebJs.EncodeURIComponent(feed.Target)}/events/public?per_page=100",
                        cfg with { Fetch = cfg.Fetch with { MaxBytes = maxBytes } },
                        deps,
                        headers,
                        ct: ct);
                    if (r.Status != 200) throw new InvalidOperationException($"GitHub {r.Status}");
                    if (Encoding.UTF8.GetByteCount(r.Body) >= maxBytes)
                        throw new InvalidOperationException($"GitHub の応答が {maxBytes} バイトを超えて途中で切れた");
                    return ParseArray(r.Body).SelectMany(e =>
                    {
                        var text = e is null ? throw new InvalidOperationException("null のイベント") : DescribeGithubEvent(e);
                        return text is not null
                            ? new[] { new FeedItem { Key = $"gh:{WebJs.Tpl(e["id"], missing: true)}", Title = FirstLine(text), Body = text, At = ToStr(e["created_at"]) } }
                            : [];
                    }).ToList();
                }
            case "forgejo":
                {
                    // 宛先は人が決めた FORGEJO_URL (クラスタの中の Service)。非公開の動きも読むので鍵が要る
                    var baseUrl = env("FORGEJO_URL") is { } u ? TrailingSlashes().Replace(u, "") : null;
                    var token = env("FORGEJO_TOKEN");
                    if (string.IsNullOrEmpty(baseUrl) || string.IsNullOrEmpty(token))
                        throw new InvalidOperationException("FORGEJO_URL か FORGEJO_TOKEN が無い");
                    var r = await Tools.SafeGet(
                        $"{baseUrl}/api/v1/users/{WebJs.EncodeURIComponent(feed.Target)}/activities/feeds?limit=50&only-performed-by=true",
                        cfg,
                        deps,
                        new Dictionary<string, string> { ["authorization"] = $"token {token}", ["accept"] = "application/json" },
                        true,
                        ct);
                    if (r.Status != 200) throw new InvalidOperationException($"Forgejo {r.Status}");
                    return ParseArray(r.Body).SelectMany(a =>
                    {
                        var text = a is null ? throw new InvalidOperationException("null の動き") : DescribeForgejoActivity(a);
                        return text is not null
                            ? new[] { new FeedItem { Key = $"fj:{WebJs.Tpl(a["id"], missing: true)}", Title = FirstLine(text), Body = text, At = ToStr(a["created"]) } }
                            : [];
                    }).ToList();
                }
            case "x":
                {
                    // X は公式 API しか読まない (ページの取り込みは規約に反する)。読むには有料の API の鍵が要る
                    var token = env("X_BEARER_TOKEN");
                    if (string.IsNullOrEmpty(token)) throw new InvalidOperationException("X_BEARER_TOKEN が無い");
                    var headers = new Dictionary<string, string> { ["authorization"] = $"Bearer {token}" };
                    var u = await Tools.SafeGet($"https://api.x.com/2/users/by/username/{WebJs.EncodeURIComponent(feed.Target)}", cfg, deps, headers, ct: ct);
                    if (u.Status != 200) throw new InvalidOperationException($"X {u.Status}");
                    var idNode = WebJs.Get(WebJs.Get(JsonNode.Parse(u.Body), "data"), "id");
                    if (!WebJs.Truthy(idNode)) throw new InvalidOperationException("X のユーザーが見つからない");
                    var id = WebJs.Tpl(idNode);
                    var t = await Tools.SafeGet($"https://api.x.com/2/users/{id}/tweets?max_results=50&tweet.fields=created_at", cfg, deps, headers, ct: ct);
                    if (t.Status != 200) throw new InvalidOperationException($"X {t.Status}");
                    var tweets = WebJs.Get(JsonNode.Parse(t.Body), "data") as JsonArray ?? [];
                    return tweets.Select(tw =>
                    {
                        var text = WebJs.Tpl(WebJs.Get(tw, "text"), missing: true);
                        var twId = WebJs.Tpl(WebJs.Get(tw, "id"), missing: true);
                        return new FeedItem
                        {
                            Key = $"x:{twId}",
                            Title = WebJs.Slice(text, 0, 60),
                            Url = $"https://x.com/{feed.Target}/status/{twId}",
                            Body = text,
                            At = ToStr(WebJs.Get(tw, "created_at")),
                        };
                    }).ToList();
                }
            default:
                throw new InvalidOperationException($"知らない足跡の種類: {feed.Kind}");
        }
    }

    [GeneratedRegex("/+\\z")]
    private static partial Regex TrailingSlashes();

    private static string? ToStr(JsonNode? n) => WebJs.Has(n) ? WebJs.Tpl(n) : null;

    // ---- 取り込む

    /// <summary>前回から間を空けたか。短い間隔で何度も叩かない (足のガードレール)</summary>
    public static bool Crawlable(FeedState? state, Config cfg, DateTimeOffset now)
    {
        if (string.IsNullOrEmpty(state?.LastCrawledAt)) return true;
        return Time.Ms(now) - WebJs.ParseDateMs(state.LastCrawledAt) >= cfg.FeedMinHours * 3600_000;
    }

    /// <summary>
    /// 頭が読みたいと言ったフィードを読み、新しいものを材料にする。
    /// 知らない id・間隔の下限に届かないもの・1 歩の上限を超えるものは足が落とす
    /// </summary>
    public static async Task<List<CrawlResult>> CrawlRequested(
        Store store,
        IReadOnlyList<string> requested,
        DateTimeOffset now,
        GetDeps? deps = null,
        Func<string, string?>? env = null,
        Func<string, Task>? notify = null,
        CancellationToken ct = default)
    {
        var cfg = store.Config();
        var states = store.FeedStates();
        var feeds = requested.Distinct()
            .Select(id => ActiveFeeds(cfg).FirstOrDefault(f => f.Id == id))
            .Where(f => f is not null && Crawlable(states.GetValueOrDefault(f.Id), cfg, now))
            .Select(f => f!)
            .Take(3)
            .ToList();
        var output = new List<CrawlResult>();
        foreach (var feed in feeds)
        {
            var prev = states.GetValueOrDefault(feed.Id) ?? new FeedState { LastNew = 0, Seen = [] };
            try
            {
                var items = await CrawlFeed(feed, cfg, deps, env, ct);
                var seen = prev.Seen.ToHashSet();
                var fresh = items.Where(i => !seen.Contains(i.Key)).Take(ItemsMax).ToList();
                Ingest(store, feed, fresh, now);
                var keys = prev.Seen.Concat(items.Select(i => i.Key)).Distinct().ToList();
                store.SaveFeedState(feed.Id, new FeedState
                {
                    LastCrawledAt = Time.Iso(now),
                    LastNew = fresh.Count,
                    Seen = keys.Skip(Math.Max(0, keys.Count - SeenMax)).ToList(),
                });
                output.Add(new CrawlResult(feed.Id, fresh.Count));
                Blockers.ResolveBlockers(store, $"feed:{feed.Id}", now);
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                var error = e.Message;
                // 失敗しても間隔は空ける (壊れた先を毎歩叩かない)
                store.SaveFeedState(feed.Id, prev with { LastCrawledAt = Time.Iso(now), LastNew = 0, LastError = error });
                output.Add(new CrawlResult(feed.Id, 0, error));
                // 人が鍵を足すか設定を直すまで進めないので、知らせる
                await Blockers.RaiseBlocker(store, "feed", Blockers.FeedBlockage(feed, error), now, notify);
            }
        }
        if (output.Count > 0)
            store.Log("crawled", new JsonObject
            {
                ["results"] = new JsonArray(output.Select(o =>
                {
                    var j = new JsonObject { ["id"] = o.Id, ["added"] = o.Added };
                    if (o.Error is not null) j["error"] = o.Error;
                    return (JsonNode)j;
                }).ToArray()),
            });
        return output;
    }

    [GeneratedRegex(@"\n+")]
    private static partial Regex Newlines();

    /// <summary>ブログは 1 記事 1 件、GitHub と X は 1 回の巡回をまとめて 1 件の材料にする</summary>
    private static void Ingest(Store store, Feed feed, List<FeedItem> items, DateTimeOffset now)
    {
        if (items.Count == 0) return;
        var at = Time.Iso(now);
        if (feed.Kind == "rss")
        {
            foreach (var i in items)
                store.AddSource(
                    new Source { Kind = "feed", FeedId = feed.Id, CreatedAt = at, Id = Store.NewId(), Title = i.Title, Url = i.Url },
                    $"# {i.Title}\n\n{i.At ?? ""}\n\n{i.Body}");
            return;
        }
        var label = feed.Kind switch { "github" => "GitHub", "x" => "X", "forgejo" => "Forgejo", _ => feed.Kind };
        var body = string.Join("\n", items.Select(i => $"- {i.At ?? ""} {Newlines().Replace(i.Body, " ")}"));
        store.AddSource(
            new Source { Kind = "feed", FeedId = feed.Id, CreatedAt = at, Id = Store.NewId(), Title = $"{label} の動き({items.Count} 件)" },
            body);
    }

    /// <summary>
    /// いま読める足跡。X を止めている (x.enabled が false) ときは X の足跡も読まない。読むのは別の鍵
    /// (X_BEARER_TOKEN) なので、アカウントの接続を外しても 1 回最大 50 件の読みが課金され続けた (2026-10-03)
    /// </summary>
    private static List<Feed> ActiveFeeds(Config cfg) => cfg.Feeds.Where(f => f.Kind != "x" || cfg.X.Enabled).ToList();

    /// <summary>頭に見せるフィードの様子</summary>
    public static string FeedStatus(Store store, DateTimeOffset now)
    {
        var cfg = store.Config();
        var feeds = ActiveFeeds(cfg);
        if (feeds.Count == 0) return "(登録されていない)";
        var states = store.FeedStates();
        return string.Join("\n", feeds.Select(f =>
        {
            var s = states.GetValueOrDefault(f.Id);
            var last = !string.IsNullOrEmpty(s?.LastCrawledAt)
                ? $"{WebJs.RoundText((Time.Ms(now) - WebJs.ParseDateMs(s.LastCrawledAt)) / 3600_000)} 時間前に見た、そのとき新しいもの {s.LastNew} 件{(!string.IsNullOrEmpty(s.LastError) ? $"、失敗: {s.LastError}" : "")}"
                : "まだ見ていない";
            var ok = Crawlable(s, cfg, now) ? "" : $"({WebJs.Number(cfg.FeedMinHours)} 時間空くまで見られない)";
            return $"- {f.Id} [{f.Kind}] {f.Title ?? f.Target}: {last}{ok}";
        }));
    }
}
