using System.Net;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Ashi.Core;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace Ashi.Legs;

/// <summary>名前を IP の列にする (node:dns の lookup)</summary>
public delegate Task<IReadOnlyList<string>> Resolve(string host);

/// <summary>ガードレールで止めた (プライベートアドレス)</summary>
public sealed class PrivateNetworkException(string message) : Exception(message);

/// <summary>外を読む下回り。テストでは偽の HttpMessageHandler と名前引きを渡す</summary>
public sealed record GetDeps
{
    /// <summary>fetch。転送は自分で追うので、自動で追わない handler を渡す</summary>
    public HttpMessageHandler? Handler { get; init; }
    public Resolve? Resolve { get; init; }

    public bool Equals(GetDeps? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this);
}

public sealed record SheetBytes(string Kind, byte[] Bytes);

public sealed record GetResult
{
    public int Status { get; init; }
    public required Uri Url { get; init; }
    public string Type { get; init; } = "";
    public string Body { get; init; } = "";
    /// <summary>PDF のときだけ中身のバイト列 (文字にするのは PdfToText)</summary>
    public byte[]? Pdf { get; init; }
    /// <summary>xlsx・ods のときだけ中身のバイト列 (要約にするのは Sheets.SheetToText)</summary>
    public SheetBytes? Sheet { get; init; }

    public bool Equals(GetResult? other) => ReferenceEquals(this, other);
    public override int GetHashCode() => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(this);
}

/// <summary>fetch_url の結果を足に知らせる口 (弾かれたら持ち主に知らせ、通ったら片づける)</summary>
public sealed class FetchWatch
{
    /// <summary>status が null なら "private" (手元のネットワークで止めた)</summary>
    public required Action<string, int?> Blocked { get; init; }
    public required Action<string> Ok { get; init; }
    /// <summary>401・403。持ち主に知らせず、記録だけ残す</summary>
    public Action<string, int>? Denied { get; init; }
}

/// <summary>
/// 頭に渡す道具。どれも読むだけで、外の世界にも状態ディレクトリにも書き込まない (legs/tools.ts)。
/// 書き込む道具はここに足さないこと (読み取り専用の制約)
/// </summary>
public static partial class Tools
{
    /// <summary>手元のネットワークや自分自身を覗かせない</summary>
    public static bool IsPrivateAddress(string ip)
    {
        var v = WebJs.IsIP(ip);
        if (v == 4)
        {
            var parts = ip.Split('.');
            var a = int.Parse(parts[0], System.Globalization.CultureInfo.InvariantCulture);
            var b = int.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture);
            return a == 0 ||
                a == 10 ||
                a == 127 ||
                (a == 100 && b >= 64 && b <= 127) ||
                (a == 169 && b == 254) ||
                (a == 172 && b >= 16 && b <= 31) ||
                (a == 192 && b == 168) ||
                (a == 198 && (b == 18 || b == 19)) ||
                a >= 224;
        }
        if (v == 6)
        {
            var s = ip.ToLowerInvariant();
            // IPv4 を包んだ形は中の v4 で判定する
            var mapped = MappedV4().Match(s);
            if (mapped.Success) return IsPrivateAddress(mapped.Groups[1].Value);
            return s == "::" ||
                s == "::1" ||
                s.StartsWith("fc", StringComparison.Ordinal) ||
                s.StartsWith("fd", StringComparison.Ordinal) ||
                s.StartsWith("fe8", StringComparison.Ordinal) ||
                s.StartsWith("fe9", StringComparison.Ordinal) ||
                s.StartsWith("fea", StringComparison.Ordinal) ||
                s.StartsWith("feb", StringComparison.Ordinal) ||
                s.StartsWith("ff", StringComparison.Ordinal);
        }
        return true;
    }

    [GeneratedRegex(@"^::ffff:([0-9]+\.[0-9]+\.[0-9]+\.[0-9]+)\z")]
    private static partial Regex MappedV4();

    private static Uri TrustedUrl(string raw)
    {
        var url = WebJs.ParseUrl(raw) ?? throw new UriFormatException($"Invalid URL: {raw}");
        if (url.Scheme != "http" && url.Scheme != "https") throw new InvalidOperationException("http と https だけ読める");
        return url;
    }

    private static async Task<IReadOnlyList<string>> ResolveAll(string host) =>
        (await Dns.GetHostAddressesAsync(host)).Select(a => a.ToString()).ToList();

    /// <summary>URL が外の公開された http(s) を指しているか。駄目なら理由を投げる</summary>
    public static async Task<Uri> AssertPublicUrl(string raw, Resolve? resolve = null)
    {
        var url = WebJs.ParseUrl(raw) ?? throw new InvalidOperationException($"URL として読めない: {raw}");
        if (url.Scheme != "http" && url.Scheme != "https") throw new InvalidOperationException("http と https だけ読める");
        if (url.UserInfo != "") throw new InvalidOperationException("認証情報の付いた URL は読まない");
        var host = WebJs.Hostname(url).TrimStart('[').TrimEnd(']');
        var addrs = WebJs.IsIP(host) != 0 ? [host] : await (resolve ?? ResolveAll)(host);
        if (addrs.Count == 0 || addrs.Any(IsPrivateAddress))
            throw new PrivateNetworkException($"手元のネットワークは読まない: {host}");
        return url;
    }

    /// <summary>中身ごと落とす要素。閉じずに終わるものは最後まで落とす</summary>
    [GeneratedRegex(@"<(script|style|noscript|svg)(?![A-Za-z0-9_])[\s\S]*?(?:</\1[" + WebJs.S + @"]*>|\z)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DroppedBlock();

    /// <summary>タグ。HTML の生の `&lt;` は必ずタグの始まりなので、閉じずに終わるものも落とす</summary>
    [GeneratedRegex(@"<[^>]*(?:>|\z)")]
    private static partial Regex Tag();

    [GeneratedRegex(@"<br[" + WebJs.S + @"]*/?>|</(p|div|li|h[1-6]|tr)>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Breaks();

    [GeneratedRegex("[ \t]+")]
    private static partial Regex SpacesTabs();

    [GeneratedRegex(@"\n[" + WebJs.S + @"]*\n+")]
    private static partial Regex BlankLines();

    /// <summary>
    /// 変わらなくなるまで消す。一度だけだと `&lt;scr&lt;script&gt;ipt&gt;` のように、
    /// 消したあとの継ぎ目に新しいタグができることがある
    /// </summary>
    private static string RemoveUntilStable(string text, Regex pattern)
    {
        var output = text;
        string previous;
        do
        {
            previous = output;
            output = pattern.Replace(output, "");
        } while (output != previous);
        return output;
    }

    /// <summary>HTML から本文らしい文字だけを残す (雑でよい。読むのは頭)</summary>
    public static string HtmlToText(string html)
    {
        var withoutBlocks = RemoveUntilStable(html, DroppedBlock());
        var breaks = Breaks().Replace(withoutBlocks, "\n");
        var t = RemoveUntilStable(breaks, Tag())
            .Replace("&nbsp;", " ", StringComparison.Ordinal)
            .Replace("&lt;", "<", StringComparison.Ordinal)
            .Replace("&gt;", ">", StringComparison.Ordinal)
            .Replace("&quot;", "\"", StringComparison.Ordinal)
            .Replace("&#39;", "'", StringComparison.Ordinal)
            .Replace("&amp;", "&", StringComparison.Ordinal);
        t = SpacesTabs().Replace(t, " ");
        t = BlankLines().Replace(t, "\n\n");
        return WebJs.Trim(t);
    }

    /// <summary>PDF は大きいので、文字の上限とは別に持つ</summary>
    private const int PdfMaxBytes = 30_000_000;

    [GeneratedRegex(@"\.pdf\z", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PdfExt();

    private static bool IsPdf(string type, Uri url) =>
        type.Contains("pdf", StringComparison.Ordinal) ||
        (type.Contains("octet-stream", StringComparison.Ordinal) && PdfExt().IsMatch(WebJs.Pathname(url)));

    /// <summary>JS の [^\S\n] (改行を除く JS の空白)</summary>
    [GeneratedRegex(@"[\t\v\f\r \u00a0\u1680\u2000-\u200a\u2028\u2029\u202f\u205f\u3000\ufeff]+")]
    private static partial Regex NonNewlineSpaces();

    [GeneratedRegex(" ?\n ?")]
    private static partial Regex SpacedNewline();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex ManyNewlines();

    /// <summary>PDF の文字を取り出す (PdfPig。unpdf の extractText(mergePages) と同じ整え方)</summary>
    public static Task<string> PdfToText(byte[] bytes)
    {
        using var doc = PdfDocument.Open(bytes);
        var texts = doc.GetPages().Select(p => ContentOrderTextExtractor.GetText(p)).ToList();
        // normalizeMergedText: 改行は残して空白を詰め、空行は 1 つまで
        var text = string.Join("\n", texts);
        text = NonNewlineSpaces().Replace(text, " ");
        text = SpacedNewline().Replace(text, "\n");
        text = ManyNewlines().Replace(text, "\n\n");
        return Task.FromResult($"(PDF {doc.NumberOfPages} ページ)\n\n{text}");
    }

    private static readonly HttpMessageHandler DefaultHandler = new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        AutomaticDecompression = DecompressionMethods.All,
        UseCookies = false,
    };

    private const string Accept =
        "text/*, application/json, application/xml, application/pdf, application/vnd.openxmlformats-officedocument.spreadsheetml.sheet, */*;q=0.5";

    private static string? Header(HttpResponseMessage res, string name)
    {
        if (res.Headers.TryGetValues(name, out var v)) return string.Join(", ", v);
        if (res.Content.Headers.TryGetValues(name, out var c)) return string.Join(", ", c);
        return null;
    }

    /// <summary>本文を上限まで読む (上限を超えた分は読まない。返すのは最大 limit バイト)</summary>
    private static async Task<byte[]> ReadUpTo(HttpResponseMessage res, long limit, CancellationToken ct)
    {
        await using var s = await res.Content.ReadAsStreamAsync(ct);
        using var ms = new MemoryStream();
        var buf = new byte[81920];
        while (ms.Length < limit)
        {
            var want = (int)Math.Min(buf.Length, limit - ms.Length);
            var n = await s.ReadAsync(buf.AsMemory(0, want), ct);
            if (n == 0) break;
            ms.Write(buf, 0, n);
        }
        return ms.ToArray();
    }

    /// <summary>
    /// 公開された先を GET で読む。足が外を読むのは全部ここを通す (頭の fetch_url も、持ち主の足跡の巡回も)。
    /// 転送先も 1 回ずつ確かめる (公開の URL から手元へ飛ばされないように)。文字でないものは読まない。
    /// trusted: 人が環境変数で決めた宛先 (クラスタの中の Forgejo など)。プライベートアドレスでも読むが、
    /// 転送は追わない (鍵を付けたまま別の先へ飛ばされないように)。頭が選んだ URL には使わない
    /// </summary>
    public static async Task<GetResult> SafeGet(
        string raw,
        Config cfg,
        GetDeps? deps = null,
        IReadOnlyDictionary<string, string>? headers = null,
        bool trusted = false,
        CancellationToken ct = default)
    {
        deps ??= new GetDeps();
        using var client = new HttpClient(deps.Handler ?? DefaultHandler, disposeHandler: false)
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
        var url = trusted ? TrustedUrl(raw) : await AssertPublicUrl(raw, deps.Resolve);
        for (var hop = 0; hop <= 5; hop++)
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(cfg.Fetch.TimeoutMs);
            var all = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["user-agent"] = "ashi (+https://github.com/danything/ashi)",
                ["accept"] = Accept,
            };
            if (headers is not null)
                foreach (var (k, v) in headers) all[k] = v;
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            foreach (var (k, v) in all) req.Headers.TryAddWithoutValidation(k, v);
            using var res = await client.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            var status = (int)res.StatusCode;
            var loc = Header(res, "location");
            if (status >= 300 && status < 400 && !string.IsNullOrEmpty(loc))
            {
                if (trusted) throw new InvalidOperationException($"{WebJs.Host(url)} が別の先へ転送した({status})");
                url = await AssertPublicUrl(WebJs.Href(new Uri(url, loc)), deps.Resolve);
                continue;
            }
            var type = Header(res, "content-type") ?? "";
            // 表計算のファイル (xlsx・ods) はバイト列のまま。上限はここと SheetToText で見る
            var kind = Sheets.SheetKind(type, url);
            if (kind is "xlsx" or "ods")
            {
                var bytes = await ReadUpTo(res, Sheets.SheetMaxBytes + 1L, cts.Token);
                if (bytes.Length > Sheets.SheetMaxBytes) return new GetResult { Status = status, Url = url, Type = type, Body = "" };
                return new GetResult { Status = status, Url = url, Type = type, Body = "", Sheet = new SheetBytes(kind, bytes) };
            }
            if (IsPdf(type, url))
            {
                var pdf = await ReadUpTo(res, PdfMaxBytes + 1L, cts.Token);
                if (pdf.Length > PdfMaxBytes) return new GetResult { Status = status, Url = url, Type = type, Body = "" };
                return new GetResult { Status = status, Url = url, Type = type, Body = "", Pdf = pdf };
            }
            if (!TextLike().IsMatch(type)) return new GetResult { Status = status, Url = url, Type = type, Body = "" };
            var buf = await ReadUpTo(res, cfg.Fetch.MaxBytes, cts.Token);
            return new GetResult { Status = status, Url = url, Type = type, Body = WebJs.DecodeUtf8(buf) };
        }
        throw new InvalidOperationException("転送が多すぎる");
    }

    [GeneratedRegex("text|json|xml")]
    private static partial Regex TextLike();

    /// <summary>ロボットを締め出す論文の共有サイト。弾かれても「弾かれたこと」に積まない</summary>
    [GeneratedRegex(@"(^|\.)(researchgate\.net|academia\.edu)\z")]
    public static partial Regex Walled();

    private static readonly JsonObject UrlSchema = Json.Obj("""
        {"type":"object","properties":{"url":{"type":"string","description":"http(s) の URL"}},"required":["url"],"additionalProperties":false}
        """);

    private static string Text(GetResult r) => r.Type.Contains("html", StringComparison.Ordinal) ? HtmlToText(r.Body) : r.Body;

    public static Tool FetchUrlTool(Config cfg, GetDeps? deps = null, FetchWatch? watch = null) => new()
    {
        Name = "fetch_url",
        Description = "公開されている web ページや PDF を GET で読み、本文の文字を返す。表計算のファイル(xlsx・ods・csv)は、シートごとに列名・先頭の行・列ごとの件数と平均の要約にして返す。POST やフォームの送信はできない。長いページは途中で切れる。",
        InputSchema = (JsonObject)UrlSchema.DeepClone(),
        Run = async (input, ct) =>
        {
            var raw = WebJs.Arg(input, "url");
            GetResult r;
            try
            {
                r = await SafeGet(raw, cfg, deps, ct: ct);
            }
            catch (PrivateNetworkException)
            {
                watch?.Blocked("", null);
                throw;
            }
            var host = WebJs.Hostname(r.Url);
            var href = WebJs.Href(r.Url);
            // 論文の共有サイトは、ロボットにはいつも 403 を返し、Wayback にも写しがほとんど無い。持ち主にも
            // 手の打ちようが無いので「弾かれた」に積まず、公開版を探す道に戻す
            if (r.Status >= 400 && Walled().IsMatch(host))
                return $"{r.Status} {href}\n\n({host} はロボットに読ませない。論文なら、題か DOI で find_papers を引いて公開版(PMC・リポジトリ・著者版)を read_paper で読む)";
            // ログインや締め出しの 401・403 も、持ち主には手の打ちようが無い (Ashi はログインしない) ので、
            // 「弾かれたこと」に積まずに別の道を示す
            if (r.Status is 401 or 403)
            {
                watch?.Denied?.Invoke(host, r.Status);
                return $"{r.Status} {href}\n\n({host} に締め出された。論文なら find_papers で公開版を探して read_paper で読む。それ以外のページは archived_copy で Wayback の写しを探す)\n\n{WebJs.Slice(r.Body != "" ? Text(r) : "", 0, 2000)}";
            }
            if (r.Status >= 400) watch?.Blocked(host, r.Status);
            else watch?.Ok(host);
            if (r.Pdf is not null)
                return $"{r.Status} {href}\n\n{WebJs.Slice(await PdfToText(r.Pdf), 0, cfg.Fetch.MaxBytes)}";
            // 表計算のファイルは、列のある表の要約にする
            if (r.Sheet is not null)
                return $"{r.Status} {href}\n\n{await Sheets.SheetToText(r.Sheet.Kind, r.Sheet.Bytes)}";
            if (r.Body != "" && Sheets.SheetKind(r.Type, r.Url) == "csv")
                return $"{r.Status} {href}\n\n{await Sheets.SheetToText("csv", r.Body)}\n\n## 元の文字(先頭)\n{WebJs.Slice(r.Body, 0, 4000)}";
            if (r.Body == "") return $"({r.Status} {r.Type}: 文字ではないので読まない)";
            return $"{r.Status} {href}\n\n{Text(r)}";
        },
    };

    [GeneratedRegex(@"[" + WebJs.S + @"、,。]+")]
    private static partial Regex TermSplit();

    /// <summary>
    /// ノートを語で探す。語は空白・読点で区切り、当たった語の数で並べる (題・要約・テーマは本文の 3 倍)。
    /// 語が 1 つも丸ごと当たらないときのために、文字の近さ (bigram) も少し足す
    /// </summary>
    public static List<Note> SearchNotes(Store store, string query, int limit = 10)
    {
        var terms = TermSplit().Split(query.ToLowerInvariant()).Where(t => t.Length > 0).ToList();
        if (terms.Count == 0) return [];
        var qg = Guard.Bigrams(query);
        return store.Notes()
            .Select(n =>
            {
                var head = string.Join(" ", n.Title, n.Summary, n.Theme).ToLowerInvariant();
                var body = (store.NoteBody(n.Id) ?? "").ToLowerInvariant();
                double score = 0;
                foreach (var t in terms)
                {
                    if (head.Contains(t, StringComparison.Ordinal)) score += 3;
                    else if (body.Contains(t, StringComparison.Ordinal)) score += 1;
                }
                score += Guard.Jaccard(qg, Guard.Bigrams($"{n.Title} {n.Summary}")) * 2;
                return (n, score);
            })
            .Where(x => x.score >= 1)
            .OrderByDescending(x => x.score)
            .ThenByDescending(x => x.n.CreatedAt, StringComparer.Ordinal)
            .Take(limit)
            .Select(x => x.n)
            .ToList();
    }

    private static readonly JsonObject QuerySchema = Json.Obj("""
        {"type":"object","properties":{"query":{"type":"string","description":"語を空白で区切って(例: 稼働表 偽装請負 裁判例)"}},"required":["query"],"additionalProperties":false}
        """);

    private static readonly JsonObject IdSchema = Json.Obj("""
        {"type":"object","properties":{"id":{"type":"string"}},"required":["id"],"additionalProperties":false}
        """);

    public static List<Tool> NoteTools(Store store) =>
    [
        new()
        {
            Name = "search_notes",
            Description = "これまでに書いた知識のノートを探す。語を空白で区切って並べると、多く当たるもの・題と要約に当たるものほど上に出る。古いノートにも届く(最近のノートの一覧に出るのは 10 件だけ)。id・日付・テーマ・題・要約を返す。本文は id で読む。",
            InputSchema = (JsonObject)QuerySchema.DeepClone(),
            Run = (input, _) =>
            {
                var q = WebJs.Trim(WebJs.Arg(input, "query"));
                if (q == "") return Task.FromResult("語が空");
                var hits = SearchNotes(store, q);
                return Task.FromResult(hits.Count > 0
                    ? string.Join("\n", hits.Select(n =>
                        $"[{n.Id}] {WebJs.Slice(Time.LocalStamp(n.CreatedAt), 0, 10)} ({n.Theme}) {n.Title}\n  {WebJs.Slice(n.Summary, 0, 160)}"))
                    : "見つからない");
            },
        },
        new()
        {
            Name = "read_note",
            Description = "ノートの本文を id で読む。",
            InputSchema = (JsonObject)IdSchema.DeepClone(),
            Run = (input, _) =>
            {
                var id = WebJs.Arg(input, "id");
                return Task.FromResult(store.NoteBody(id) ?? $"{id} というノートは無い");
            },
        },
    ];
}
