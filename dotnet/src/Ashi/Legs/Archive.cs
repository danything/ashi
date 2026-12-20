using System.Text.Json;
using System.Text.Json.Nodes;
using Ashi.Core;

namespace Ashi.Legs;

/// <summary>
/// 本物のページが読めないとき、公開のアーカイブにある写しを読む道具。読むだけで、鍵も要らない (legs/archive.ts)。
///   1. available API で、いちばん新しい写しの時刻を探す。空なら CDX API (写しの一覧) で、状態が 200 のいちばん新しいものを引き直す
///   2. `&lt;時刻&gt;id_/&lt;URL&gt;` の形で読む (id_ を付けると、Wayback の枠を足さない元のままの本文が返る)
/// 写しが無ければ、国立国会図書館の WARP (官公庁のサイトを集めている) の検索先を返す。
/// </summary>
public static class Archive
{
    private const string Wayback = "https://archive.org/wayback/available";
    private const string Cdx = "https://web.archive.org/cdx/search/cdx";

    /// <summary>写しの時刻 (YYYYMMDDhhmmss) を読みやすくする</summary>
    public static string SnapshotDate(string ts) =>
        ts.Length >= 8 ? $"{ts[..4]}-{ts[4..6]}-{ts[6..8]}" : ts;

    /// <summary>いちばん新しい写しの時刻。無ければ null</summary>
    private static async Task<string?> LatestSnapshot(string url, Config cfg, GetDeps? deps, CancellationToken ct)
    {
        try
        {
            var r = await Tools.SafeGet($"{Wayback}?{WebJs.SearchParams(("url", url))}", cfg, deps, ct: ct);
            var c = WebJs.Get(WebJs.Get(JsonNode.Parse(r.Body), "archived_snapshots"), "closest");
            var ts = WebJs.Get(c, "timestamp");
            var available = WebJs.Get(c, "available");
            var notFalse = !(available is JsonValue av && av.GetValueKind() == JsonValueKind.False);
            if (WebJs.Truthy(ts) && notFalse) return WebJs.Tpl(ts);
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            // CDX で引き直す
        }
        try
        {
            var r = await Tools.SafeGet(
                $"{Cdx}?{WebJs.SearchParams(("url", url), ("output", "json"), ("limit", "-1"), ("filter", "statuscode:200"), ("fl", "timestamp"))}",
                cfg, deps, ct: ct);
            // 先頭の行は見出し (["timestamp"])
            if (JsonNode.Parse(r.Body) is JsonArray rows && rows.Count > 1)
            {
                var v = WebJs.At(rows[^1], 0);
                return WebJs.Has(v) ? WebJs.Tpl(v) : null;
            }
            return null;
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            return null;
        }
    }

    public static string WarpSearchUrl(string url) => $"https://warp.ndl.go.jp/search/?{WebJs.SearchParams(("url", url))}";

    private static readonly JsonObject Schema = Json.Obj("""
        {"type":"object","properties":{"url":{"type":"string","description":"読めなかったページの URL"}},"required":["url"],"additionalProperties":false}
        """);

    /// <param name="onCopy">写しが読めたとき (その先の「弾かれた」を片づける。写しで足りたので持ち主の手は要らない)</param>
    public static Tool ArchiveTool(Config cfg, GetDeps? deps = null, Action<string>? onCopy = null) => new()
    {
        Name = "archived_copy",
        Description = "ページがロボットの締め出し(403 など)で読めないとき、Internet Archive(Wayback Machine)にある写しを読む。いちばん新しい写しの日付と本文を返す。写しは古いことがあるので、日付を確かめてから使う。",
        InputSchema = (JsonObject)Schema.DeepClone(),
        Run = async (input, ct) =>
        {
            var raw = WebJs.Trim(WebJs.Arg(input, "url"));
            var target = WebJs.ParseUrl(raw);
            if (target is null) return "URL として読めない";
            if (target.Scheme != "http" && target.Scheme != "https") return "http と https だけ";
            var href = WebJs.Href(target);
            var ts = await LatestSnapshot(href, cfg, deps, ct);
            if (string.IsNullOrEmpty(ts))
                return $"Wayback Machine に写しが無い。官公庁のページなら国立国会図書館の WARP にあるかもしれない: {WarpSearchUrl(href)}";
            var r = await Tools.SafeGet($"https://web.archive.org/web/{ts}id_/{href}", cfg, deps, ct: ct);
            if (r.Status < 400) onCopy?.Invoke(WebJs.Hostname(target));
            var head = $"写し {SnapshotDate(ts)}({r.Status})元: {href}";
            if (r.Pdf is not null)
                return $"{head}\n\n{WebJs.Slice(await Tools.PdfToText(r.Pdf), 0, cfg.Fetch.MaxBytes)}";
            if (r.Body == "") return $"{head}\n\n({r.Type}: 文字ではないので読まない)";
            var text = r.Type.Contains("html", StringComparison.Ordinal) ? Tools.HtmlToText(r.Body) : r.Body;
            return $"{head}\n\n{text}";
        },
    };
}
