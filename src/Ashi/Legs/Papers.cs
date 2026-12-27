using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Ashi.Core;

namespace Ashi.Legs;

/// <summary>
/// 論文を探して読む道具。読むだけで、鍵も要らない (legs/papers.ts)。
///   find_papers: Europe PMC と OpenAlex で題・語・DOI から探し、要旨と無料で読める先を返す
///   read_paper:  PMCID なら PMC の本文 (Europe PMC → NCBI BioC → PMC の画面)、URL なら公開版の本文 (PDF も) を読む
/// </summary>
public static partial class Papers
{
    private const string Epmc = "https://www.ebi.ac.uk/europepmc/webservices/rest";
    private const string OpenAlex = "https://api.openalex.org";
    private const string Bioc = "https://www.ncbi.nlm.nih.gov/research/bionlp/RESTful/pmcoa.cgi/BioC_json";

    [GeneratedRegex("^(?:0|[1-9][0-9]*)\\z")]
    private static partial Regex ArrayIndex();

    /// <summary>OpenAlex は要旨を「語 → 位置」の形で返すので、文に戻す</summary>
    public static string InvertedToText(JsonNode? inv)
    {
        if (inv is not JsonObject o) return "";
        // Object.entries の順: 配列の添字に見える鍵が数の順で先、残りは入れた順
        var entries = o.Where(kv => ArrayIndex().IsMatch(kv.Key) && kv.Key.Length < 10)
            .OrderBy(kv => long.Parse(kv.Key, System.Globalization.CultureInfo.InvariantCulture))
            .Concat(o.Where(kv => !(ArrayIndex().IsMatch(kv.Key) && kv.Key.Length < 10)));
        var words = new SortedDictionary<int, string>();
        foreach (var (w, ps) in entries)
        {
            if (ps is not JsonArray arr) continue;
            foreach (var p in arr)
                if (p is JsonValue pv && pv.GetValueKind() == JsonValueKind.Number && pv.GetValue<double>() is var d && d >= 0 && d == Math.Floor(d) && d < int.MaxValue)
                    words[(int)d] = w;
        }
        return string.Join(" ", words.Values.Where(w => w != ""));
    }

    private static string Clip(string s, int n) => s.Length > n ? $"{s[..n]}…" : s;

    [GeneratedRegex(@"^https?://(dx\.)?doi\.org/", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DoiPrefix();

    private static string NormDoi(string d) => DoiPrefix().Replace(d, "", 1).ToLowerInvariant();

    [GeneratedRegex(@"^(https?://(dx\.)?doi\.org/)?10\.[0-9]{4,}/", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DoiLike();

    [GeneratedRegex(@"^PMC[0-9]+\z")]
    private static partial Regex PmcId();

    private static async Task<JsonNode?> GetJson(string url, Config cfg, GetDeps? deps, CancellationToken ct)
    {
        var r = await Tools.SafeGet(url, cfg, deps, new Dictionary<string, string> { ["accept"] = "application/json" }, ct: ct);
        // 相手の不調は、見つからない (404 など) と分ける
        if (r.Status == 429 || r.Status >= 500) throw new HttpRequestException($"{r.Status} が返った");
        if (r.Status != 200 || r.Body == "") return null;
        return Json.TryParse(r.Body);
    }

    private static readonly HashSet<string> DroppedSections = ["REF", "COMP_INT", "AUTH_CONT", "ACK_FUND"];

    /// <summary>NCBI の BioC (本文を節に分けた JSON) を、節の見出し付きの文字にする</summary>
    public static string BiocToText(JsonNode? json)
    {
        var root = json is JsonArray a ? Js.At(a, 0) : json;
        var passages = Js.Get(Js.At(Js.Get(root, "documents"), 0), "passages") as JsonArray ?? [];
        var last = "";
        var output = new List<string>();
        foreach (var p in passages)
        {
            var section = Js.Str(Js.Get(Js.Get(p, "infons"), "section_type")) ?? "";
            var text = Js.Get(p, "text");
            // 参考文献は長いだけなので落とす
            if (DroppedSections.Contains(section) || !Js.Truthy(text)) continue;
            if (section != "" && section != last)
            {
                output.Add($"\n## {section}");
                last = section;
            }
            output.Add(Js.Tpl(text));
        }
        return Js.Trim(string.Join("\n", output));
    }

    private static async Task<GetResult?> TryGet(string url, Config cfg, GetDeps? deps, CancellationToken ct)
    {
        try { return await Tools.SafeGet(url, cfg, deps, ct: ct); }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested) { return null; }
    }

    /// <summary>
    /// PMC の本文を読む。Europe PMC の API は著者稿を返さないことがあり (500)、NCBI の BioC → PMC の画面の順に当たる
    /// </summary>
    private static async Task<string> ReadPmc(string id, Config cfg, GetDeps? deps, CancellationToken ct)
    {
        var tried = new List<string>();
        var epmc = await TryGet($"{Epmc}/{id}/fullTextXML", cfg, deps, ct);
        if (epmc is { Status: 200 } && epmc.Body != "")
            return $"{id} の本文(Europe PMC)\n\n{Js.Slice(Tools.HtmlToText(epmc.Body), 0, cfg.Fetch.MaxBytes)}";
        tried.Add($"Europe PMC {Status(epmc)}");
        var bioc = await TryGet($"{Bioc}/{id}/unicode", cfg, deps, ct);
        if (bioc is { Status: 200 } && bioc.Body != "")
        {
            // 形が違えば (JSON でなければ) 次へ
            var text = BiocToText(Json.TryParse(bioc.Body));
            if (text != "")
                return $"{id} の本文(NCBI BioC)\n\n{Js.Slice(text, 0, cfg.Fetch.MaxBytes)}";
        }
        tried.Add($"NCBI BioC {Status(bioc)}");
        var page = await TryGet($"https://pmc.ncbi.nlm.nih.gov/articles/{id}/", cfg, deps, ct);
        if (page is { Status: 200 } && page.Body != "")
            return $"{id} の本文(PMC の画面)\n\n{Js.Slice(Tools.HtmlToText(page.Body), 0, cfg.Fetch.MaxBytes)}";
        tried.Add($"PMC {Status(page)}");
        return $"{id} の本文は読めなかった({string.Join("、", tried)})。find_papers の公開版の URL を試す";
    }

    private static string Status(GetResult? r) => r is null ? "失敗" : r.Status.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>a ?? b (JSON の null と無い値を飛ばす)</summary>
    private static JsonNode? Nn(params JsonNode?[] xs) => xs.FirstOrDefault(Js.Has);

    private static string Or(JsonNode? n, string fallback) => Js.Has(n) ? Js.Tpl(n) : fallback;

    private static readonly JsonObject FindSchema = Json.Obj("""
        {"type":"object","properties":{"query":{"type":"string","description":"題・著者・語(英語のほうが見つかりやすい)。DOI を知っていれば DOI だけでよい"}},"required":["query"],"additionalProperties":false}
        """);

    private static readonly JsonObject ReadSchema = Json.Obj("""
        {"type":"object","properties":{"pmcid":{"type":"string","description":"PMC で始まる ID。無ければ空"},"url":{"type":"string","description":"公開版の URL。pmcid があれば空でよい"}},"required":["pmcid","url"],"additionalProperties":false}
        """);

    /// <summary>{ pmcid = "" } = input の読み方 (無ければ ""、文字でなければ JS と同じく trim で落ちる)</summary>
    private static string StrArg(JsonElement input, string key)
    {
        if (input.ValueKind != JsonValueKind.Object || !input.TryGetProperty(key, out var v)) return "";
        return v.ValueKind == JsonValueKind.String
            ? v.GetString() ?? ""
            : throw new InvalidOperationException($"{key}.trim is not a function");
    }

    public static List<Tool> PaperTools(Config cfg, GetDeps? deps = null) =>
    [
        new()
        {
            Name = "find_papers",
            Description = "論文を探す(Europe PMC と OpenAlex)。題・語・DOI から、要旨と無料で読める版(PMC・リポジトリ・著者版)の場所を返す。出版社のページが 403 や有料で読めないときは、まずこれで公開版を探す。",
            InputSchema = (JsonObject)FindSchema.DeepClone(),
            Run = async (input, ct) =>
            {
                var q = Js.Trim(Js.Arg(input, "query"));
                if (q == "") return "語が空";
                var doi = DoiLike().IsMatch(q) ? NormDoi(q) : null;
                var epmcQuery = doi is not null ? $"DOI:\"{doi}\"" : q;
                var failed = 0;
                async Task<JsonNode?> Safe(string url)
                {
                    try { return await GetJson(url, cfg, deps, ct); }
                    catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
                    {
                        Interlocked.Increment(ref failed);
                        return null;
                    }
                }
                var epmcTask = Safe($"{Epmc}/search?{Js.SearchParams(("query", epmcQuery), ("format", "json"), ("resultType", "core"), ("pageSize", "5"))}");
                var oaTask = Safe(doi is not null
                    ? $"{OpenAlex}/works/doi:{Js.EncodeURIComponent(doi)}"
                    : $"{OpenAlex}/works?{Js.SearchParams(("search", q), ("per-page", "5"))}");
                await Task.WhenAll(epmcTask, oaTask);
                var epmc = epmcTask.Result;
                var oa = oaTask.Result;
                // どちらからも返事が無いのは、見つからないのとは違う
                if (failed == 2) throw new HttpRequestException("論文検索(Europe PMC・OpenAlex)から返事が無い。見つからなかったのではないので、結論にしない");
                var lines = new List<string>();
                var results = Js.Get(Js.Get(epmc, "resultList"), "result") as JsonArray ?? [];
                foreach (var r in results)
                {
                    var pmcid = Js.Get(r, "pmcid");
                    var rdoi = Js.Get(r, "doi");
                    var links = new[]
                    {
                        Js.Truthy(pmcid) ? $"本文: read_paper に pmcid \"{Js.Tpl(pmcid)}\"" : "",
                        Js.Truthy(rdoi) ? $"https://doi.org/{Js.Tpl(rdoi)}" : "",
                    }.Where(s => s != "").ToList();
                    var author = Js.Get(r, "authorString");
                    var abs = Js.Get(r, "abstractText");
                    var journal = Nn(Js.Get(Js.Get(Js.Get(r, "journalInfo"), "journal"), "title"), Js.Get(r, "journalTitle"));
                    var free = Js.Str(Js.Get(r, "isOpenAccess")) == "Y" ? "はい" : Js.Truthy(pmcid) ? "PMC に本文あり(著者稿のことも)" : "不明";
                    lines.Add(string.Join("\n", new[]
                    {
                        $"■ {Or(Js.Get(r, "title"), "(題なし)")}({Or(Js.Get(r, "pubYear"), "?")}、{Or(journal, "?")})",
                        Js.Truthy(author) ? $"著者: {Clip(Js.Tpl(author), 120)}" : "",
                        $"DOI: {Or(rdoi, "-")} / PMID: {Or(Js.Get(r, "pmid"), "-")} / PMCID: {Or(pmcid, "-")} / 無料で読める: {free}",
                        Js.Truthy(abs) ? $"要旨: {Clip(Tools.HtmlToText(Js.Tpl(abs)), 1500)}" : "",
                        links.Count > 0 ? $"先: {string.Join(" / ", links)}" : "",
                    }.Where(s => s != "")));
                }
                var oaResults = Js.Get(oa, "results");
                IEnumerable<JsonNode?> works = Js.Has(oaResults)
                    ? oaResults as JsonArray ?? []
                    : Js.Truthy(Js.Get(oa, "title")) ? [oa] : [];
                var seen = results.Select(r => Js.Truthy(Js.Get(r, "doi")) ? NormDoi(Js.Tpl(Js.Get(r, "doi"))) : "").ToHashSet();
                foreach (var w in works)
                {
                    var wdoi = Js.Get(w, "doi");
                    var best = Js.Get(w, "best_oa_location");
                    var openAccess = Js.Get(w, "open_access");
                    if (Js.Truthy(wdoi) && seen.Contains(NormDoi(Js.Tpl(wdoi))))
                    {
                        // 同じ論文なら、無料で読める先だけ足す
                        var oaUrl1 = Nn(Js.Get(best, "pdf_url"), Js.Get(openAccess, "oa_url"));
                        if (Js.Truthy(oaUrl1))
                            lines.Add($"↳ {Or(Js.Get(w, "title"), "")} の公開版: {Js.Tpl(oaUrl1)}(read_paper に url で渡す)");
                        continue;
                    }
                    var abs = InvertedToText(Js.Get(w, "abstract_inverted_index"));
                    var oaUrl = Nn(Js.Get(best, "pdf_url"), Js.Get(openAccess, "oa_url"), Js.Get(best, "landing_page_url"));
                    lines.Add(string.Join("\n", new[]
                    {
                        $"■ {Or(Js.Get(w, "title"), "(題なし)")}({Or(Js.Get(w, "publication_year"), "?")}、{Or(Js.Get(Js.Get(Js.Get(w, "primary_location"), "source"), "display_name"), "?")})",
                        $"DOI: {(Js.Truthy(wdoi) ? NormDoi(Js.Tpl(wdoi)) : "-")} / 無料で読める: {(Js.Truthy(Js.Get(openAccess, "is_oa")) ? "はい" : "いいえ・不明")}",
                        abs != "" ? $"要旨: {Clip(abs, 1500)}" : "",
                        Js.Truthy(oaUrl) ? $"公開版: {Js.Tpl(oaUrl)}(read_paper に url で渡す)" : "",
                    }.Where(s => s != "")));
                }
                return lines.Count > 0
                    ? string.Join("\n\n", lines)
                    : "見つからない。語を英語にする、題の一部だけにする、DOI で探す、を試す";
            },
        },
        new()
        {
            Name = "read_paper",
            Description = "論文の本文を読む。pmcid(PMC で始まる)なら Europe PMC の本文を、url なら find_papers が返した公開版(PDF も読める)を読む。",
            InputSchema = (JsonObject)ReadSchema.DeepClone(),
            Run = async (input, ct) =>
            {
                var pmcid = StrArg(input, "pmcid");
                var url = StrArg(input, "url");
                var id = Js.Trim(pmcid).ToUpperInvariant();
                if (PmcId().IsMatch(id)) return await ReadPmc(id, cfg, deps, ct);
                if (Js.Trim(url) == "") return "pmcid か url のどちらかが要る";
                var r = await Tools.SafeGet(Js.Trim(url), cfg, deps, ct: ct);
                if (r.Pdf is not null)
                    return $"{r.Status} {Js.Href(r.Url)}\n\n{Js.Slice(await Tools.PdfToText(r.Pdf), 0, cfg.Fetch.MaxBytes)}";
                if (r.Status >= 400) return $"{r.Status} で読めなかった。ほかの公開版を find_papers で探す";
                if (r.Body == "") return $"({r.Status} {r.Type}: 文字ではないので読まない)";
                return $"{r.Status} {Js.Href(r.Url)}\n\n{(r.Type.Contains("html", StringComparison.Ordinal) ? Tools.HtmlToText(r.Body) : r.Body)}";
            },
        },
    ];
}
